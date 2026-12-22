// KineForge - KineForge.Engine.exe: real-time tracking host.
// Loop: inputs (OpenVR | simulation | replay) + network + camera -> pipeline -> outputs
//       (shared memory for the desktop & SteamVR driver, VRChat OSC, generic OSC).
// SPDX-License-Identifier: Apache-2.0
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <psapi.h>
#include <timeapi.h>

#include <atomic>
#include <chrono>
#include <cstdio>
#include <deque>
#include <filesystem>
#include <fstream>
#include <mutex>
#include <string>

#include "control_server.hpp"
#include "core/pipeline.hpp"
#include "diagnostics/replay.hpp"
#include "motion_tools.hpp"
#include "outputs/vmc/vmc.hpp"
#include "quality/motion_quality.hpp"
#include "engine/synchronization/shared_layout.hpp"
#include "inputs/openvr/openvr_input.hpp"
#include "inputs/simulation/simulator.hpp"
#include "outputs/vrchat-osc/vrchat_osc.hpp"

#pragma comment(lib, "psapi.lib")

namespace fs = std::filesystem;
using nlohmann::json;
using namespace kf;

namespace {

constexpr const char* kVersion = KF_VERSION;
std::atomic<bool> g_quit{false};

uint64_t nowNs() {
    static LARGE_INTEGER freq = [] { LARGE_INTEGER f; QueryPerformanceFrequency(&f); return f; }();
    LARGE_INTEGER c;
    QueryPerformanceCounter(&c);
    return uint64_t(c.QuadPart / freq.QuadPart) * 1'000'000'000ull +
           uint64_t((c.QuadPart % freq.QuadPart) * 1'000'000'000ull / freq.QuadPart);
}

fs::path exeDir() {
    wchar_t buf[MAX_PATH];
    GetModuleFileNameW(nullptr, buf, MAX_PATH);
    return fs::path(buf).parent_path();
}

fs::path dataDir() {
    fs::path exe = exeDir();
    wchar_t* local = nullptr;
    size_t n = 0;
    // KINEFORGE_DATA_DIR redirects all user data (tests, side-by-side installs); FBS_DATA_DIR is
    // the pre-rename name and still works. Same precedence as AppPaths.cs.
    for (const wchar_t* var : {L"KINEFORGE_DATA_DIR", L"FBS_DATA_DIR"}) {
        if (_wdupenv_s(&local, &n, var) == 0 && local && *local) {
            fs::path p(local);
            free(local);
            return p;
        }
        free(local);
        local = nullptr;
    }
    if (fs::exists(exe / "portable.flag")) return exe / "data";
    _wdupenv_s(&local, &n, L"LOCALAPPDATA");
    fs::path p = local ? fs::path(local) / "KineForge" : exe / "data";
    free(local);
    return p;
}

// ---------------------------------------------------------------- logging
class Log {
public:
    void open(const fs::path& dir) {
        std::error_code ec;
        fs::create_directories(dir, ec);
        path_ = dir / "engine.log";
        if (fs::exists(path_, ec) && fs::file_size(path_, ec) > 2 * 1024 * 1024) fs::rename(path_, dir / "engine.old.log", ec);
        f_.open(path_, std::ios::app);
    }
    void write(const char* level, const std::string& msg) {
        std::lock_guard lk(m_);
        SYSTEMTIME t; GetLocalTime(&t);
        char ts[32];
        std::snprintf(ts, sizeof ts, "%02d:%02d:%02d.%03d", t.wHour, t.wMinute, t.wSecond, t.wMilliseconds);
        std::string line = std::string(ts) + " [" + level + "] " + msg;
        if (f_) { f_ << line << "\n"; f_.flush(); }
        std::fprintf(stderr, "%s\n", line.c_str());
        if (std::string(level) != "info") {
            recent_.push_back(line);
            if (recent_.size() > 50) recent_.pop_front();
        }
    }
    json recent() { std::lock_guard lk(m_); return json(std::vector<std::string>(recent_.begin(), recent_.end())); }
    fs::path path() const { return path_; }
private:
    std::mutex m_;
    std::ofstream f_;
    fs::path path_;
    std::deque<std::string> recent_;
};
Log g_log;
void info(const std::string& m) { g_log.write("info", m); }
void warn(const std::string& m) { g_log.write("warn", m); }
void error(const std::string& m) { g_log.write("error", m); }

// ---------------------------------------------------------------- UDP
class UdpSender {
public:
    ~UdpSender() { close(); }
    bool open(const std::string& host, int port) {
        close();
        sockaddr_in a{};
        a.sin_family = AF_INET;
        a.sin_port = htons(uint16_t(port));
        std::string h = host == "localhost" ? "127.0.0.1" : host;
        if (port <= 0 || port > 65535 || inet_pton(AF_INET, h.c_str(), &a.sin_addr) != 1) return false;
        s_ = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
        if (s_ == INVALID_SOCKET) return false;
        addr_ = a;
        host_ = host; port_ = port;
        return true;
    }
    bool send(const uint8_t* d, size_t n) {
        if (s_ == INVALID_SOCKET) return false;
        int r = sendto(s_, reinterpret_cast<const char*>(d), int(n), 0, reinterpret_cast<sockaddr*>(&addr_), sizeof addr_);
        if (r < 0) { ++errors; return false; }
        ++packets; bytes += n;
        return true;
    }
    void close() { if (s_ != INVALID_SOCKET) { closesocket(s_); s_ = INVALID_SOCKET; } }
    bool isOpen() const { return s_ != INVALID_SOCKET; }
    bool matches(const std::string& h, int p) const { return isOpen() && h == host_ && p == port_; }
    uint64_t packets = 0, bytes = 0, errors = 0;
private:
    SOCKET s_ = INVALID_SOCKET;
    sockaddr_in addr_{};
    std::string host_;
    int port_ = 0;
};

class UdpReceiver {
public:
    ~UdpReceiver() { close(); }
    bool open(int port) {
        close();
        s_ = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
        if (s_ == INVALID_SOCKET) return false;
        sockaddr_in a{};
        a.sin_family = AF_INET;
        a.sin_port = htons(uint16_t(port));
        inet_pton(AF_INET, "127.0.0.1", &a.sin_addr);   // local only by design
        u_long nb = 1;
        ioctlsocket(s_, FIONBIO, &nb);
        if (bind(s_, reinterpret_cast<sockaddr*>(&a), sizeof a) != 0) { close(); return false; }
        port_ = port;
        return true;
    }
    template <typename F>
    int drain(F&& f, int maxPackets = 64) {
        if (s_ == INVALID_SOCKET) return 0;
        uint8_t buf[2048];
        int n = 0;
        for (; n < maxPackets; ++n) {
            int r = recv(s_, reinterpret_cast<char*>(buf), sizeof buf, 0);
            if (r <= 0) break;
            f(buf, size_t(r));
        }
        return n;
    }
    void close() { if (s_ != INVALID_SOCKET) { closesocket(s_); s_ = INVALID_SOCKET; } port_ = 0; }
    bool isOpen() const { return s_ != INVALID_SOCKET; }
    int port() const { return port_; }
private:
    SOCKET s_ = INVALID_SOCKET;
    int port_ = 0;
};

// ---------------------------------------------------------------- shared memory
template <typename Block>
struct Mapping {
    HANDLE h = nullptr;
    Block* p = nullptr;
    bool create(const wchar_t* name, size_t size) {
        h = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, DWORD(size), name);
        if (!h) return false;
        p = static_cast<Block*>(MapViewOfFile(h, FILE_MAP_ALL_ACCESS, 0, 0, size));
        return p != nullptr;
    }
    bool openRead(const wchar_t* name, size_t size) {
        h = OpenFileMappingW(FILE_MAP_READ, FALSE, name);
        if (!h) return false;
        p = static_cast<Block*>(MapViewOfFile(h, FILE_MAP_READ, 0, 0, size));
        if (!p) { CloseHandle(h); h = nullptr; }
        return p != nullptr;
    }
    void close() {
        if (p) UnmapViewOfFile(p);
        if (h) CloseHandle(h);
        p = nullptr; h = nullptr;
    }
    ~Mapping() { close(); }
};

// ---------------------------------------------------------------- engine
enum class Mode { Stopped, Live, Simulation, Replay };
const char* modeName(Mode m) {
    switch (m) { case Mode::Live: return "live"; case Mode::Simulation: return "simulation"; case Mode::Replay: return "replay"; default: return "stopped"; }
}

struct Stats {
    double estimateMsAvg = 0, estimateMsMax = 0, loopHz = 0, jitterMsMax = 0;
    double cpuPercent = 0, memoryMb = 0, oscPps = 0;
    uint64_t frames = 0, droppedDeadlines = 0;
};

struct TrackingEvent { double t; std::string joint, event; };

class Engine {
public:
    std::mutex mtx;
    Pipeline pipeline;
    ProfileConfig profile;
    OpenVrInput openvr;
    Simulator sim{1.70f};
    ReplayReader replay;
    Estimator replayEstimator;
    SkeletonFrame replayFrame;
    ReplayWriter recorder;
    json recordMeta;                       // sidecar of the running recording
    std::string recordPath;
    size_t replayCount = 0, replayPos = 0; // frames in the file / next frame to feed
    double replaySpeed = 1, replayClock = 0, replayRate = 90;
    bool replayPaused = false, replayOk = false;
    MotionQuality quality;
    uint32_t deviceJointsSeen = 0;
    UdpSender vrchatOut, genericOut, vmcOut;
    UdpReceiver netIn;
    Mapping<shm::PoseBlock> poseMap;
    Mapping<shm::CameraBlock> camMap;
    shm::CameraBlock camSnapshot{};
    bool camFresh = false;
    Mode mode = Mode::Live;
    std::string replayPath;
    Stats stats;
    std::deque<std::string> oscMonitor;   // bounded, last 40 messages (sampled)
    std::deque<TrackingEvent> events;     // bounded, last 200 loss / reacquire events
    std::array<bool, kJointCount> lastHadDevice{};
    uint64_t startNs = nowNs();
    double simTime = 0;
    fs::path dataPath;

    // Calibration state
    std::string calibType;          // "", "standing", "cameraPrecise"
    uint64_t calibUntilNs = 0;
    StandingCalibrator standing;
    json lastCalibration = json::object();

    void applyProfile(const ProfileConfig& p) {
        profile = p;
        pipeline.configure(p);
        sim = Simulator(p.body.height);
        if (p.vrchatTarget.enabled) {
            if (!vrchatOut.matches(p.vrchatTarget.host, p.vrchatTarget.port) && !vrchatOut.open(p.vrchatTarget.host, p.vrchatTarget.port))
                error("VRChat OSC: invalid target " + p.vrchatTarget.host + ":" + std::to_string(p.vrchatTarget.port));
        } else vrchatOut.close();
        if (p.genericTarget.enabled) {
            if (!genericOut.matches(p.genericTarget.host, p.genericTarget.port) && !genericOut.open(p.genericTarget.host, p.genericTarget.port))
                error("Generic OSC: invalid target");
        } else genericOut.close();
        if (p.vmcTarget.enabled) {
            if (!vmcOut.matches(p.vmcTarget.host, p.vmcTarget.port) && !vmcOut.open(p.vmcTarget.host, p.vmcTarget.port))
                error("VMC: invalid target");
        } else vmcOut.close();
        if (p.network.enabled) {
            if (netIn.port() != p.network.port && !netIn.open(p.network.port))
                error("Network input: cannot listen on UDP 127.0.0.1:" + std::to_string(p.network.port) + " (port in use?)");
        } else netIn.close();
    }

    void saveActiveProfile() {
        std::error_code ec;
        fs::create_directories(dataPath, ec);
        // Write-then-rename: a crash can never leave a half-written profile behind.
        const fs::path tmp = dataPath / "active-profile.json.tmp";
        { std::ofstream f(tmp); f << profileToJson(profile).dump(2); }
        fs::rename(tmp, dataPath / "active-profile.json", ec);
    }

    // ---- personalization (local file, user controlled)
    fs::path personalPath() const { return dataPath / "personalization.json"; }
    void loadPersonalization() {
        std::ifstream f(personalPath());
        if (!f) return;
        if (!pipeline.estimator().personalization().fromJson(json::parse(f, nullptr, false)))
            warn("personalization.json is invalid and was ignored");
    }
    void savePersonalization() {
        auto& m = pipeline.estimator().personalization();
        if (!m.learning || m.samples() == 0) return;
        std::ofstream f(personalPath());
        f << m.toJson().dump(2);
    }

    // ---- recording and replay
    bool startRecording(const std::string& file) {
        if (!recorder.open(file)) return false;
        recordPath = file;
        const auto t = std::chrono::system_clock::now().time_since_epoch();
        recordMeta = {{"format", "kineforge-recording"}, {"version", 1}, {"engine", kVersion},
                      {"createdUnix", std::chrono::duration_cast<std::chrono::seconds>(t).count()},
                      {"rateHz", profile.engineRateHz}, {"simulated", mode == Mode::Simulation}, {"profile", profileToJson(profile)},
                      {"personalization", pipeline.estimator().personalization().toJson()}, {"markers", json::array()}};
        motion::saveSidecar(file, recordMeta);
        return true;
    }
    size_t stopRecording() {
        if (!recorder.isOpen()) return 0;
        const size_t n = recorder.frames();
        recorder.close();
        recordMeta["frames"] = n;
        motion::saveSidecar(recordPath, recordMeta);
        return n;
    }
    bool openReplay(const std::string& file) {
        if (!replay.open(file)) return false;
        const json side = motion::loadSidecar(file);
        motion::configure(replayEstimator, motion::profileFor(side, profile), side);
        replayPath = file;
        replayCount = replay.count(); replayPos = 0; replayClock = 0; replaySpeed = 1; replayPaused = false;
        replayRate = side.value("rateHz", double(profile.engineRateHz));
        return true;
    }
    // Feeds recorded frames until `target` have been consumed. Recorded timestamps are used
    // as they are, so the result depends only on the file, never on speed or seeking.
    void replayTo(size_t target, EstimatorInput& in) {
        target = std::min(target, replayCount);
        if (target < replayPos) { replay.rewind(); replayPos = 0; replayEstimator.reset(); }
        while (replayPos < target && replay.next(in)) {
            replayOk = replayEstimator.update(in, replayFrame);
            replayFrame.frameIndex = ++replayPos;
        }
    }
    const Estimator& activeEstimator() const { return mode == Mode::Replay ? replayEstimator : pipeline.estimator(); }
    const SkeletonFrame& activeFrame() const { return mode == Mode::Replay ? replayFrame : pipeline.frame(); }

    // Everything the Studio overlays need for one frame.
    json overlay() {
        const Estimator& e = activeEstimator();
        const SkeletonFrame& f = activeFrame();
        auto v3 = [](const Vec3& v) { return json{v.x, v.y, v.z}; };
        json joints = json::array();
        for (int j = 0; j < kJointCount; ++j) {
            const auto& s = f.joints[j];
            const auto& fj = lastInput.fused[j];
            json o = {{"name", std::string(kJointNames[j])}, {"final", v3(s.position)}, {"valid", s.valid}, {"confidence", s.confidence},
                      {"source", std::string(sourceName(s.source))}, {"recovery", recoveryName(e.recovery(Joint(j)))},
                      {"estimate", v3(e.stages().estimate[j])}, {"constrained", v3(e.stages().constrained[j])},
                      {"predicted", v3(e.stages().predicted[j])}, {"raw", nullptr}, {"fused", nullptr}, {"sources", json::array()}};
            if (fj.hasPosition) o["fused"] = v3(fj.position);
            if (mode != Mode::Replay) {   // recordings hold the fused data, not each device
                Vec3 r;
                if (pipeline.fusion().raw(Joint(j), r)) o["raw"] = v3(r);
                for (const auto& a : pipeline.fusion().attribution(Joint(j)))
                    o["sources"].push_back({{"device", a.deviceId}, {"source", std::string(sourceName(a.source))}, {"positionShare", a.positionShare},
                                            {"rotationShare", a.rotationShare}, {"confidence", a.confidence}, {"reliability", a.reliability},
                                            {"ageMs", a.ageMs}, {"bufferMs", a.bufferMs}, {"intervalMs", a.intervalMs}, {"jitterMs", a.jitterMs},
                                            {"yawCorrectionDeg", a.yawCorrectionDeg}, {"glitches", a.glitches}, {"reordered", a.reordered},
                                            {"dropped", a.dropped}, {"stale", a.stale}});
            }
            joints.push_back(std::move(o));
        }
        json feet = json::array();
        for (int i = 0; i < 2; ++i) {
            const auto& c = e.contact(i);
            feet.push_back({{"state", contactName(c.state)}, {"locked", c.locked}, {"speed", c.speed}, {"correctionMm", c.correction * 1000}});
        }
        const auto& a = e.anatomy();
        return {{"ok", true}, {"mode", modeName(mode)}, {"frame", f.frameIndex}, {"pose", std::string(poseName(f.pose))},
                {"predictedMs", EstimatorStages::predictedMs}, {"joints", joints}, {"feet", feet},
                {"anatomy", {{"clamped", a.clamped}, {"conflicts", a.conflicts}, {"intersections", a.intersections}, {"maxLengthErrorMm", a.maxLengthError * 1000}}},
                {"replay", replayState()}};
    }
    json replayState() const {
        return {{"active", mode == Mode::Replay}, {"file", replayPath}, {"frame", replayPos}, {"frames", replayCount},
                {"rateHz", replayRate}, {"speed", replaySpeed}, {"paused", replayPaused}};
    }
    json replayControl(const json& req) {
        if (mode != Mode::Replay) return {{"ok", false}, {"error", "not in replay mode"}};
        const std::string a = req.value("action", "");
        if (a == "pause") replayPaused = true;
        else if (a == "play") { replayPaused = false; replayClock = double(replayPos); }
        else if (a == "speed") replaySpeed = std::clamp(req.value("speed", 1.0), 0.05, 8.0);
        else if (a == "seek" || a == "step") {
            const double to = a == "seek" ? req.value("frame", 0.0) : double(replayPos) + req.value("frames", 1);
            replayTo(size_t(std::clamp(to, 1.0, double(std::max<size_t>(1, replayCount)))), lastInput);
            replayClock = double(replayPos);
            if (a == "step") replayPaused = true;
        } else if (a != "state") return {{"ok", false}, {"error", "unknown action"}};
        return {{"ok", true}, {"replay", replayState()}};
    }

    void addOscMonitor(const char* dir, const uint8_t* d, size_t n) {
        osc::parse({d, n}, [&](const osc::Message& m) {
            std::string s = std::string(dir) + " " + m.address;
            char b[24];
            for (float v : m.floats) { std::snprintf(b, sizeof b, " %.3f", v); s += b; }
            oscMonitor.push_back(std::move(s));
            if (oscMonitor.size() > 40) oscMonitor.pop_front();
        });
    }

    json devicesJson() {
        json arr = json::array();
        for (const auto& d : openvr.devices()) {
            arr.push_back({{"index", d.index}, {"serial", d.serial}, {"model", d.model}, {"class", d.deviceClass},
                           {"role", d.role}, {"trackerRole", d.trackerRole}, {"connected", d.connected},
                           {"poseValid", d.poseValid}, {"virtual", d.isOwnVirtual}, {"assignedJoint", d.assignedJoint},
                           {"battery", d.battery}, {"position", {d.position.x, d.position.y, d.position.z}},
                           {"lastUpdateAgeMs", d.lastUpdateNs ? double(nowNs() - d.lastUpdateNs) / 1e6 : -1.0}});
        }
        return arr;
    }

    json status() {
        const auto& f = pipeline.frame();
        json joints = json::array();
        for (int j = 0; j < kJointCount; ++j) {
            const auto& s = f.joints[j];
            joints.push_back({{"name", std::string(kJointNames[j])}, {"valid", s.valid}, {"confidence", s.confidence},
                              {"source", std::string(sourceName(s.source))}});
        }
        const auto& cam = camSnapshot;
        json camera = {{"hostRunning", camMap.p != nullptr}, {"fresh", camFresh}, {"status", cam.status},
                       {"fps", cam.fps}, {"inferenceMs", cam.inferenceMs}, {"personDetected", cam.personDetected != 0},
                       {"width", cam.width}, {"height", cam.height}, {"cameraIndex", cam.cameraIndex},
                       {"aligned", pipeline.camera().config().aligned}, {"observations", pipeline.cameraObservationsLastStep()}};
        uint32_t driverHb = poseMap.p ? poseMap.p->driverHeartbeat : 0;
        return {
            {"ok", true}, {"version", kVersion}, {"mode", modeName(mode)}, {"profile", profile.name},
            {"uptimeSeconds", double(nowNs() - startNs) / 1e9},
            {"pose", std::string(poseName(f.pose))}, {"poseConfidence", f.poseConfidence},
            {"frame", f.frameIndex}, {"simulated", mode == Mode::Simulation},
            {"calibrated", profile.body.isCalibrated()}, {"height", profile.body.height},
            {"heightSource", int(profile.body.heightSource)},
            {"calibration", {{"active", calibType}, {"last", lastCalibration}}},
            {"openvr", {{"runtimeInstalled", openvr.runtimeInstalled()}, {"connected", openvr.connected()},
                        {"hmdPresent", openvr.hmdPresent()}, {"error", openvr.lastError()}}},
            {"camera", camera},
            {"network", {{"enabled", profile.network.enabled}, {"listening", netIn.isOpen()}, {"port", profile.network.port},
                         {"packets", pipeline.network().packets()}, {"rejected", pipeline.network().rejected()}}},
            {"outputs", {{"vrchatOsc", {{"enabled", profile.vrchatTarget.enabled}, {"open", vrchatOut.isOpen()},
                                        {"target", profile.vrchatTarget.host + ":" + std::to_string(profile.vrchatTarget.port)},
                                        {"slots", std::count_if(std::begin(profile.vrchat.slots), std::end(profile.vrchat.slots), [](const auto& s) { return s.enabled; })},
                                        {"packets", vrchatOut.packets}, {"errors", vrchatOut.errors}, {"packetsPerSecond", stats.oscPps}}},
                         {"genericOsc", {{"enabled", profile.genericTarget.enabled}, {"packets", genericOut.packets}, {"errors", genericOut.errors}}},
                         {"vmc", {{"enabled", profile.vmcTarget.enabled}, {"packets", vmcOut.packets}, {"errors", vmcOut.errors},
                                  {"target", profile.vmcTarget.host + ":" + std::to_string(profile.vmcTarget.port)}}},
                         {"steamvr", {{"enabled", profile.steamvrEnabled}, {"driverHeartbeat", driverHb},
                                      {"driverTrackers", poseMap.p ? poseMap.p->driverTrackers : 0}}}}},
            {"stats", {{"loopHz", stats.loopHz}, {"targetHz", profile.engineRateHz}, {"estimateMsAvg", stats.estimateMsAvg},
                       {"estimateMsMax", stats.estimateMsMax}, {"jitterMsMax", stats.jitterMsMax},
                       {"cpuPercent", stats.cpuPercent}, {"memoryMb", stats.memoryMb}, {"frames", stats.frames},
                       {"missedDeadlines", stats.droppedDeadlines}, {"lostJoints", pipeline.fusion().lostCount()}}},
            {"joints", joints},
            {"recording", recorder.isOpen()}, {"recordedFrames", recorder.isOpen() ? recorder.frames() : 0}, {"replay", replayState()},
            {"personalization", {{"enabled", profile.personalizationEnabled}, {"learning", profile.personalizationLearning},
                                 {"samples", pipeline.estimator().personalization().samples()}}},
            {"errors", g_log.recent()}};
    }

    json handle(const json& req) {
        std::lock_guard lk(mtx);
        std::string cmd = req.value("cmd", "");
        if (cmd == "ping") return {{"ok", true}, {"version", kVersion}};
        if (cmd == "status") return status();
        if (cmd == "devices") return {{"ok", true}, {"devices", devicesJson()}};
        if (cmd == "getProfile") return {{"ok", true}, {"profile", profileToJson(profile)}};
        if (cmd == "setProfile") {
            std::string warnings;
            ProfileConfig p = profileFromJson(req.value("profile", json::object()), &warnings);
            applyProfile(p);
            saveActiveProfile();
            info("Profile applied: " + p.name + (warnings.empty() ? "" : " (warnings: " + warnings + ")"));
            return {{"ok", true}, {"warnings", warnings}};
        }
        if (cmd == "setMode") {
            std::string m = req.value("mode", "live");
            if (m == "replay") {
                std::string file = req.value("file", "");
                if (!openReplay(file)) return {{"ok", false}, {"error", "Cannot open replay file (wrong format or missing)"}};
                mode = Mode::Replay;
            } else if (m == "simulation") {
                mode = Mode::Simulation;
                simTime = 0;
                std::string script = req.value("script", "cycle");
                const char* names[] = {"cycle", "standing", "walking", "crouching", "sitting", "lying", "running"};
                for (int i = 0; i < 7; ++i) if (script == names[i]) sim.setScript(SimScript(i));
            } else if (m == "stopped") mode = Mode::Stopped;
            else mode = Mode::Live;
            pipeline.reset();
            quality.reset(); deviceJointsSeen = 0;
            info(std::string("Mode -> ") + modeName(mode));
            return {{"ok", true}, {"mode", modeName(mode)}};
        }
        if (cmd == "record") {
            if (req.value("action", "start") == "stop") return {{"ok", true}, {"frames", stopRecording()}};
            if (mode == Mode::Replay) return {{"ok", false}, {"error", "Cannot record while replaying"}};
            std::string file = req.value("file", (dataPath / "recordings" / "recording.kfrec").string());
            std::error_code ec;
            fs::create_directories(fs::path(file).parent_path(), ec);
            stopRecording();
            if (!startRecording(file)) return {{"ok", false}, {"error", "Cannot create recording file"}};
            return {{"ok", true}, {"file", file}};
        }
        if (cmd == "marker") {
            // Annotation on the running recording.
            if (!recorder.isOpen()) return {{"ok", false}, {"error", "not recording"}};
            if (recordMeta["markers"].size() >= 1000) return {{"ok", false}, {"error", "too many markers"}};
            const double frame = double(recorder.frames());
            recordMeta["markers"].push_back({{"t", frame / profile.engineRateHz}, {"frame", recorder.frames()}, {"kind", req.value("kind", "note")},
                                             {"text", req.value("text", "").substr(0, 200)}, {"joint", ""}});
            return {{"ok", true}};
        }
        if (cmd == "overlay") return overlay();
        if (cmd == "replayControl") return replayControl(req);
        if (cmd == "quality") {
            json r = {{"ok", true}, {"mode", modeName(mode)}, {"quality", quality.report()}};
            if (req.value("reset", false)) { quality.reset(); deviceJointsSeen = 0; }
            return r;
        }
        if (cmd == "imuYawReset") {
            if (!lastInput.head.valid) return {{"ok", false}, {"error", "No HMD pose"}};
            const int n = pipeline.fusion().resetImuYaw(yawOf(lastInput.head.pose.rotation));
            return {{"ok", n > 0}, {"imus", n}, {"message", n ? "IMU yaw aligned to your facing direction." : "No IMU data received yet."}};
        }
        if (cmd == "personalization") {
            auto& m = pipeline.estimator().personalization();
            if (req.value("action", "get") == "delete") {
                m.reset();
                std::error_code ec;
                fs::remove(personalPath(), ec);
                info("Personalization data deleted by the user");
            }
            return {{"ok", true}, {"model", m.toJson()}, {"file", personalPath().string()}, {"samples", m.samples()}};
        }
        if (cmd == "calibrate") return calibrate(req);
        if (cmd == "assignTracker") {
            std::string serial = req.value("serial", ""), joint = req.value("joint", "");
            Joint jt;
            if (joint.empty()) profile.trackerAssignments.erase(serial);
            else if (!jointFromName(joint, jt)) return {{"ok", false}, {"error", "unknown joint"}};
            else profile.trackerAssignments[serial] = joint;
            pipeline.configure(profile);
            saveActiveProfile();
            return {{"ok", true}};
        }
        if (cmd == "submitObservation") {
            // Brokered device data (plugins / external tools). Never HMD or controller sources.
            Joint jt;
            if (!jointFromName(req.value("joint", ""), jt)) return {{"ok", false}, {"error", "unknown joint"}};
            Observation o;
            o.joint = jt;
            o.timestampNs = nowNs();
            o.source = req.value("source", "tracker") == "imu" ? TrackingSource::Imu : TrackingSource::PhysicalTracker;
            o.confidence = std::clamp(req.value("confidence", 0.8f), 0.0f, 1.0f);
            o.deviceId = 0x70000000u | uint32_t(std::hash<std::string>{}(req.value("device", "external")) & 0x0FFFFFFF);
            auto p = req.find("position");
            auto r = req.find("rotation");
            o.hasPosition = p != req.end() && p->is_array() && p->size() == 3 && o.source != TrackingSource::Imu;
            o.hasRotation = r != req.end() && r->is_array() && r->size() == 4;
            if (o.hasPosition) o.position = {(*p)[0].get<float>(), (*p)[1].get<float>(), (*p)[2].get<float>()};
            if (o.hasRotation) o.rotation = normalize(Quat{(*r)[0].get<float>(), (*r)[1].get<float>(), (*r)[2].get<float>(), (*r)[3].get<float>()});
            if (!o.hasPosition && !o.hasRotation) return {{"ok", false}, {"error", "position or rotation required"}};
            pipeline.submit(o);
            return {{"ok", true}};
        }
        if (cmd == "oscMonitor") return {{"ok", true}, {"messages", std::vector<std::string>(oscMonitor.begin(), oscMonitor.end())}};
        if (cmd == "trackingEvents") {
            json arr = json::array();
            for (const auto& e : events) arr.push_back({{"t", e.t}, {"joint", e.joint}, {"event", e.event}});
            return {{"ok", true}, {"events", arr}};
        }
        if (cmd == "sendTestOsc") {
            // Sends one clearly-named test message so users can verify the route without moving.
            uint8_t buf[128];
            osc::Writer w(buf, sizeof buf);
            w.messageString("/kineforge/test", "KineForge OSC test");
            bool ok = vrchatOut.send(w.data(), w.size());
            addOscMonitor("->", w.data(), w.size());
            return {{"ok", ok}};
        }
        if (cmd == "shutdown") { g_quit = true; return {{"ok", true}}; }
        return {{"ok", false}, {"error", "unknown command: " + cmd}};
    }

    json calibrate(const json& req) {
        std::string type = req.value("type", "");
        EstimatorInput cur = lastInput;
        auto result = [&](const CalibrationResult& r) {
            lastCalibration = {{"type", type}, {"ok", r.ok}, {"message", r.message}, {"time", double(nowNs() - startNs) / 1e9}};
            (r.ok ? info : warn)("Calibration " + type + ": " + r.message);
            if (r.ok) { pipeline.configure(profile); saveActiveProfile(); }
            return json{{"ok", r.ok}, {"message", r.message}};
        };
        if (type == "standing") {
            if (!cur.head.valid) return {{"ok", false}, {"message", "No HMD pose - start SteamVR and put on the headset."}};
            standing.reset();
            calibType = "standing";
            calibUntilNs = nowNs() + 1'500'000'000ull;
            return {{"ok", true}, {"message", "Stand straight and look ahead for 1.5 seconds..."}, {"pending", true}};
        }
        if (type == "height") {
            float h = req.value("height", 0.0f);
            if (h < 1.0f || h > 2.4f) return result({false, "Height must be between 1.00 and 2.40 m."});
            profile.body.deriveFromHeight(h);
            profile.body.heightSource = HeightSource::UserEntered;
            return result({true, "Height set to " + std::to_string(h).substr(0, 4) + " m (entered)."});
        }
        if (type == "floor") {
            const DevicePose* c = nullptr;
            if (cur.leftHand.valid) c = &cur.leftHand;
            if (cur.rightHand.valid && (!c || cur.rightHand.pose.position.y < c->pose.position.y)) c = &cur.rightHand;
            if (!c) return result({false, "No controller pose available."});
            float off = 0;
            CalibrationResult r = calibrateFloor(c->pose.position, req.value("controllerRadius", 0.05f), &off);
            if (r.ok) profile.estimation.floorOffset = off;
            return result(r);
        }
        if (type == "armspan") {
            if (!cur.leftHand.valid || !cur.rightHand.valid) return result({false, "Both controllers are required."});
            return result(calibrateArmSpan(cur.leftHand.pose.position, cur.rightHand.pose.position, profile.body));
        }
        if (type == "trackerOffsets") return result(calibrateTrackerOffsets(cur));
        if (type == "clearTrackerOffsets") { profile.trackerOffsets.clear(); return result({true, "Tracker offsets cleared."}); }
        if (type == "cameraFacing") {
            if (!cur.head.valid) return result({false, "No HMD pose."});
            Vec3 f = rotate(cur.head.pose.rotation, {0, 0, -1});
            pipeline.camera().alignFacing(std::atan2(-f.x, -f.z));
            profile.camera = pipeline.camera().config();
            return result({true, "Camera aligned to your facing direction."});
        }
        if (type == "cameraPrecise") {
            calibType = "cameraPrecise";
            calibUntilNs = nowNs() + 8'000'000'000ull;
            return {{"ok", true}, {"pending", true}, {"message", "Move both controllers slowly around your body for 8 seconds..."}};
        }
        if (type == "cancel") { calibType.clear(); return {{"ok", true}}; }
        return {{"ok", false}, {"message", "unknown calibration type"}};
    }

    CalibrationResult calibrateTrackerOffsets(const EstimatorInput& cur) {
        if (!cur.head.valid) return {false, "No HMD pose."};
        // Estimate the body from the HMD alone (no devices), then record tracker->joint offsets.
        Estimator tmp;
        EstimatorConfig c = profile.estimation; c.smoothing = 0;
        tmp.configure(c, profile.body, profile.pose);
        SkeletonFrame f;
        EstimatorInput in = cur;
        for (auto& fj : in.fused) fj = {};
        for (int i = 0; i < 45; ++i) { in.nowNs = cur.nowNs + uint64_t(i) * 11'111'111ull; tmp.update(in, f); }
        int n = 0;
        for (const auto& [serial, jointName] : profile.trackerAssignments) {
            Joint j; Transform t;
            if (!jointFromName(jointName, j) || !openvr.trackerPose(serial, t)) continue;
            profile.trackerOffsets[serial] = t.inverse() * Transform{f[j].position, f[j].rotation};
            ++n;
        }
        for (const auto& d : openvr.devices()) {   // trackers bound by SteamVR role
            if (d.assignedJoint.empty() || profile.trackerAssignments.count(d.serial)) continue;
            Joint j; Transform t;
            if (!jointFromName(d.assignedJoint, j) || !openvr.trackerPose(d.serial, t)) continue;
            profile.trackerOffsets[d.serial] = t.inverse() * Transform{f[j].position, f[j].rotation};
            ++n;
        }
        if (n == 0) return {false, "No assigned trackers with valid poses."};
        return {true, "Offsets recorded for " + std::to_string(n) + " tracker(s). Stand in a neutral pose when calibrating."};
    }

    EstimatorInput lastInput;

    void tickCalibration(const EstimatorInput& in) {
        if (calibType.empty()) return;
        uint64_t now = nowNs();
        if (calibType == "standing") {
            if (in.head.valid) standing.addSample(in.head.pose.position, in.head.pose.rotation, profile.estimation.floorOffset);
            if (now >= calibUntilNs) {
                float yaw = 0;
                CalibrationResult r = standing.finish(profile.body, &yaw);
                calibType.clear();
                lastCalibration = {{"type", "standing"}, {"ok", r.ok}, {"message", r.message}, {"time", double(now - startNs) / 1e9}};
                (r.ok ? info : warn)("Calibration standing: " + r.message);
                if (r.ok) { pipeline.configure(profile); saveActiveProfile(); }
            }
        } else if (calibType == "cameraPrecise") {
            if (camFresh && in.head.valid && in.leftHand.valid && in.rightHand.valid)
                pipeline.camera().addAlignmentSample(camSnapshot, in.head.pose.position, in.leftHand.pose.position, in.rightHand.pose.position);
            if (now >= calibUntilNs) {
                CalibrationResult r = pipeline.camera().solveAlignment();
                calibType.clear();
                if (r.ok) { profile.camera = pipeline.camera().config(); saveActiveProfile(); }
                lastCalibration = {{"type", "cameraPrecise"}, {"ok", r.ok}, {"message", r.message}, {"time", double(now - startNs) / 1e9}};
                (r.ok ? info : warn)("Camera alignment: " + r.message);
            }
        }
    }

    void trackLossEvents(const EstimatorInput& in) {
        double t = double(nowNs() - startNs) / 1e9;
        for (int j = 0; j < kJointCount; ++j) {
            bool has = in.fused[j].hasPosition || in.fused[j].hasRotation;
            if (has != lastHadDevice[j] && (has || in.fused[j].lost)) {
                events.push_back({t, std::string(kJointNames[j]), has ? "reacquired" : "lost"});
                if (events.size() > 200) events.pop_front();
            }
            lastHadDevice[j] = has;
        }
    }

    void publish(const SkeletonFrame& f, bool ok, double estimateMs, uint64_t inputNs) {
        if (!poseMap.p) return;
        Transform rawFromStanding;
        bool haveRaw = openvr.rawFromStanding(rawFromStanding);
        shm::writeLocked(poseMap.p, [&](shm::PoseBlock& b) {
            b.magic = shm::kPoseMagic; b.version = shm::kVersion; b.jointCount = kJointCount;
            b.frameIndex = f.frameIndex; b.timestampNs = f.timestampNs;
            b.engineState = mode == Mode::Simulation ? shm::Simulation : mode == Mode::Replay ? shm::Replay
                          : mode == Mode::Stopped ? shm::Stopped : (ok ? shm::Running : shm::NoInput);
            b.pose = uint32_t(f.pose); b.poseConfidence = f.poseConfidence;
            b.engineHz = float(stats.loopHz); b.estimateMs = float(estimateMs);
            b.pipelineLatencyMs = inputNs ? float(double(nowNs() - inputNs) / 1e6) : 0;
            b.flags = (mode == Mode::Simulation ? shm::FlagSimulated : 0) | (ok ? shm::FlagHmdValid : 0) |
                      (profile.body.isCalibrated() ? shm::FlagCalibrated : 0) | (camFresh ? shm::FlagCameraActive : 0) |
                      (openvr.connected() ? shm::FlagOpenVr : 0);
            // Virtual SteamVR trackers only from real tracking; never from simulation/replay.
            b.steamvrMask = (profile.steamvrEnabled && mode == Mode::Live && ok) ? profile.steamvrMask : 0;
            b.oscPacketsPerSec = float(stats.oscPps);
            b.lostJoints = uint32_t(pipeline.fusion().lostCount());
            if (haveRaw) {
                b.rawFromStandingPos[0] = rawFromStanding.position.x; b.rawFromStandingPos[1] = rawFromStanding.position.y;
                b.rawFromStandingPos[2] = rawFromStanding.position.z;
                b.rawFromStandingRot[0] = rawFromStanding.rotation.w; b.rawFromStandingRot[1] = rawFromStanding.rotation.x;
                b.rawFromStandingRot[2] = rawFromStanding.rotation.y; b.rawFromStandingRot[3] = rawFromStanding.rotation.z;
            }
            b.rawTransformValid = haveRaw ? 1 : 0;
            for (int j = 0; j < kJointCount; ++j) {
                const auto& s = f.joints[j];
                auto& r = b.joints[j];
                r = {s.position.x, s.position.y, s.position.z, s.rotation.w, s.rotation.x, s.rotation.y, s.rotation.z,
                     s.confidence, uint8_t(s.source), uint8_t(s.valid && ok ? 1 : 0), 0};
            }
        });
    }

    void heartbeat() {
        if (poseMap.p) std::atomic_ref<uint64_t>(poseMap.p->heartbeatNs).store(nowNs(), std::memory_order_release);
    }
};

BOOL WINAPI onCtrl(DWORD) { g_quit = true; return TRUE; }

}  // namespace

// --analyze <recording> <report.json>  |  --export <recording> <bvh|csv|json> <file>
// Runs next to a live engine: no mutex, devices, sockets or logging.
int offlineTool(int argc, wchar_t** argv) {
    auto arg = [&](int i) { return i < argc ? fs::path(argv[i]).string() : std::string(); };
    ProfileConfig prof;
    if (std::ifstream f(dataDir() / "active-profile.json"); f) prof = profileFromJson(json::parse(f, nullptr, false));
    json r;
    if (!wcscmp(argv[1], L"--analyze") && argc >= 4) {
        r = motion::analyze(arg(2), prof);
        std::ofstream out{fs::path(argv[3])};
        if (r["ok"] == true) { out << r.dump(1); if (!out.flush()) r = {{"ok", false}, {"error", "Cannot write the report"}}; }
        for (const char* k : {"timeline", "events", "quality"}) r.erase(k);
    } else if (!wcscmp(argv[1], L"--export") && argc >= 5) r = motion::exportMotion(arg(2), arg(3), arg(4), prof);
    else r = {{"ok", false}, {"error", "usage: --analyze <recording> <report.json> | --export <recording> <bvh|csv|json> <file>"}};
    std::printf("%s\n", r.dump().c_str());
    return r["ok"] == true ? 0 : 1;
}

int wmain(int argc, wchar_t** argv) {
    if (argc >= 2 && (!wcscmp(argv[1], L"--analyze") || !wcscmp(argv[1], L"--export"))) return offlineTool(argc, argv);
    if (argc >= 2 && !wcscmp(argv[1], L"--version")) { std::printf("%s\n", kVersion); return 0; }
    HANDLE single = CreateMutexW(nullptr, TRUE, L"Local\\KineForge.Engine.Instance");
    if (GetLastError() == ERROR_ALREADY_EXISTS) {
        std::fprintf(stderr, "KineForge.Engine is already running.\n");
        return 2;
    }
    SetConsoleCtrlHandler(onCtrl, TRUE);
    WSADATA wsa;
    WSAStartup(MAKEWORD(2, 2), &wsa);
    timeBeginPeriod(1);
    // Opt out of EcoQoS / timer-resolution throttling: this is a real-time tracking loop.
    PROCESS_POWER_THROTTLING_STATE pt{};
    pt.Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION;
    pt.ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED | PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION;
    pt.StateMask = 0;
    SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, &pt, sizeof pt);
    SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_ABOVE_NORMAL);

    Engine eng;
    eng.dataPath = dataDir();
    g_log.open(eng.dataPath / "logs");
    info(std::string("KineForge.Engine ") + kVersion + " starting; data dir " + eng.dataPath.string());

    double duration = 0;
    std::wstring profilePath, replayPath, recordPath;
    bool simulate = false;
    for (int i = 1; i < argc; ++i) {
        std::wstring a = argv[i];
        auto next = [&]() -> std::wstring { return i + 1 < argc ? argv[++i] : L""; };
        if (a == L"--simulate") simulate = true;
        else if (a == L"--profile") profilePath = next();
        else if (a == L"--replay") replayPath = next();
        else if (a == L"--record") recordPath = next();
        else if (a == L"--duration") duration = _wtof(next().c_str());
    }

    // Profile: explicit file > last active profile > defaults.
    ProfileConfig prof;
    fs::path pf = !profilePath.empty() ? fs::path(profilePath) : eng.dataPath / "active-profile.json";
    if (fs::exists(pf)) {
        try {
            std::ifstream f(pf);
            std::string warnings;
            prof = profileFromJson(json::parse(f), &warnings);
            info("Loaded profile '" + prof.name + "' from " + pf.string() + (warnings.empty() ? "" : " warnings: " + warnings));
        } catch (const std::exception& e) {
            error(std::string("Profile load failed, using defaults: ") + e.what());
        }
    }
    eng.applyProfile(prof);
    eng.loadPersonalization();
    if (simulate) eng.mode = Mode::Simulation;
    if (!replayPath.empty()) {
        std::string rp = fs::path(replayPath).string();
        if (eng.openReplay(rp)) eng.mode = Mode::Replay;
        else error("Cannot open replay " + rp);
    }
    if (!recordPath.empty()) eng.startRecording(fs::path(recordPath).string());

    if (!eng.poseMap.create(shm::kPoseName, shm::kPoseSize)) error("Cannot create pose shared memory");
    else { std::memset(eng.poseMap.p, 0, sizeof(shm::PoseBlock)); eng.poseMap.p->magic = shm::kPoseMagic; eng.poseMap.p->version = shm::kVersion; }

    ControlServer server;
    server.start([&](const json& r) { return eng.handle(r); });

    HANDLE timer = CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
    if (!timer) timer = CreateWaitableTimerW(nullptr, FALSE, nullptr);

    uint64_t start = nowNs();
    uint64_t nextTick = start;
    double oscAccum = 0, genAccum = 0, vmcAccum = 0;
    uint64_t personalSavedNs = start;
    uint64_t statWindowStart = start, statFrames = 0, statOscStart = 0;
    double estSum = 0, estMax = 0, jitterMax = 0;
    uint64_t lastTick = start;
    FILETIME ftIdle, ftKernel0, ftUser0, ftC, ftE;
    GetProcessTimes(GetCurrentProcess(), &ftC, &ftE, &ftKernel0, &ftUser0);
    (void)ftIdle;
    uint64_t camRetryNs = 0;

    info("Engine loop running");
    while (!g_quit) {
        double rate = std::clamp<double>(eng.profile.engineRateHz, 30, 144);
        uint64_t period = uint64_t(1e9 / rate);
        nextTick += period;
        uint64_t now = nowNs();
        if (nextTick > now) {
            // Coarse high-resolution wait to ~1 ms before the deadline, then yield-spin:
            // holds the target rate even when Windows coarsens timers for background apps.
            if (nextTick - now > 1'500'000ull) {
                LARGE_INTEGER due;
                due.QuadPart = -LONGLONG((nextTick - now - 1'000'000ull) / 100);
                SetWaitableTimer(timer, &due, 0, nullptr, nullptr, FALSE);
                WaitForSingleObject(timer, 50);
            }
            while (nowNs() < nextTick) SwitchToThread();
        } else if (now - nextTick > period * 4) {
            eng.stats.droppedDeadlines++;
            nextTick = now;   // never try to "catch up" with a burst
        }
        now = nowNs();
        jitterMax = std::max(jitterMax, std::fabs(double(now - lastTick) - double(period)) / 1e6);
        lastTick = now;
        if (duration > 0 && double(now - start) / 1e9 > duration) break;

        std::lock_guard lk(eng.mtx);
        // --- camera shared memory (camera host runs independently; never blocks us)
        if (!eng.camMap.p && now > camRetryNs) {
            eng.camMap.openRead(shm::kCameraName, shm::kCameraSize);
            camRetryNs = now + 2'000'000'000ull;
        }
        eng.camFresh = false;
        if (eng.camMap.p && shm::readLocked(eng.camMap.p, eng.camSnapshot)) {
            eng.camFresh = eng.camSnapshot.magic == shm::kCameraMagic && eng.camSnapshot.status == 1 &&
                           now > eng.camSnapshot.timestampNs && now - eng.camSnapshot.timestampNs < 500'000'000ull;
        }

        // --- inputs
        EstimatorInput in;
        in.nowNs = now;
        uint64_t inputNs = now;
        bool haveFrame = true;
        switch (eng.mode) {
            case Mode::Live:
                if (eng.profile.openvrEnabled && eng.openvr.tryConnect(now))
                    eng.openvr.poll(now, eng.profile, in, [&](const Observation& o) { eng.pipeline.submit(o); });
                break;
            case Mode::Simulation:
                eng.simTime += 1.0 / rate;
                eng.sim.sample(eng.simTime, now, in);
                break;
            case Mode::Replay: {
                in = eng.lastInput;
                if (!eng.replayPaused) {
                    eng.replayClock += eng.replaySpeed * eng.replayRate / rate;
                    if (eng.replayClock >= double(eng.replayCount) + 1) { eng.replayClock = 1; eng.replayTo(0, in); }   // loop
                    eng.replayTo(size_t(eng.replayClock), in);
                }
                haveFrame = eng.replayPos > 0;
                break;
            }
            default: haveFrame = false; break;
        }
        eng.netIn.drain([&](const uint8_t* d, size_t n) {
            eng.pipeline.submitNetworkPacket({d, n}, now);
            if (eng.oscMonitor.size() < 40 || (eng.stats.frames % 30) == 0) eng.addOscMonitor("<-", d, n);
        });

        bool ok = false;
        double estimateMs = 0;
        if (haveFrame) {
            auto t0 = nowNs();
            if (eng.mode == Mode::Replay) {
                // Replay feeds the recorded estimator inputs (fused data included) straight
                // into a dedicated estimator: deterministic, and never mixed with live devices.
                ok = eng.replayOk;
                estimateMs = double(nowNs() - t0) / 1e6;
                eng.publish(eng.replayFrame, ok, estimateMs, inputNs);
            } else {
                ok = eng.pipeline.step(in, eng.camFresh ? &eng.camSnapshot : nullptr);
                estimateMs = double(nowNs() - t0) / 1e6;
                if (eng.recorder.isOpen()) eng.recorder.write(in);
                eng.publish(eng.pipeline.frame(), ok, estimateMs, inputNs);
            }
            eng.lastInput = in;
            eng.tickCalibration(in);
            eng.trackLossEvents(in);
            if (!(eng.mode == Mode::Replay && eng.replayPaused)) {
                QualityFrame q;
                q.frame = &eng.activeFrame();
                for (int j = 0; j < kJointCount; ++j)
                    if (in.fused[j].hasPosition || in.fused[j].hasRotation) q.deviceJoints |= 1u << j;
                eng.deviceJointsSeen |= q.deviceJoints;
                q.expectedJoints = eng.deviceJointsSeen;
                for (int i = 0; i < 2; ++i) q.contact[i] = eng.activeEstimator().contact(i).state;
                q.calibrated = eng.profile.body.isCalibrated();
                if (eng.mode != Mode::Replay) q.latencyMs = float(double(nowNs() - inputNs) / 1e6);
                if (ok) eng.quality.add(q);
            }
        } else {
            eng.publish(eng.pipeline.frame(), false, 0, 0);
        }
        eng.heartbeat();

        // --- outputs at their own rates (only real or explicitly simulated frames)
        const SkeletonFrame& f = eng.mode == Mode::Replay ? eng.replayFrame : eng.pipeline.frame();
        oscAccum += eng.profile.vrchatTarget.rateHz / rate;
        if (oscAccum >= 1.0) {
            oscAccum -= std::floor(oscAccum);
            if (ok && eng.vrchatOut.isOpen()) {
                bool sample = (eng.stats.frames % 45) == 0;
                vrchat::encodeFrame(f, eng.profile.vrchat, [&](const uint8_t* d, size_t n) {
                    eng.vrchatOut.send(d, n);
                    if (sample) eng.addOscMonitor("->", d, n);
                });
            }
        }
        genAccum += eng.profile.genericTarget.rateHz / rate;
        if (genAccum >= 1.0) {
            genAccum -= std::floor(genAccum);
            if (ok && eng.genericOut.isOpen()) {
                uint8_t buf[2048];
                osc::Writer w(buf, sizeof buf);
                w.beginBundle();
                for (int j = 0; j < kJointCount; ++j) {
                    const auto& s = f.joints[j];
                    if (!s.valid) continue;
                    const float v[8] = {s.position.x, s.position.y, s.position.z, s.rotation.w, s.rotation.x, s.rotation.y, s.rotation.z, s.confidence};
                    std::string a = "/kineforge/joint/" + std::string(kJointNames[j]);
                    size_t p = w.beginElement(); w.message(a, v); w.endElement(p);
                }
                if (!w.overflowed()) eng.genericOut.send(w.data(), w.size());
            }
        }

        vmcAccum += eng.profile.vmcTarget.rateHz / rate;
        if (vmcAccum >= 1.0) {
            vmcAccum -= std::floor(vmcAccum);
            if (eng.vmcOut.isOpen())
                vmc::encodeFrame(f, eng.profile.body, float(double(now - start) / 1e9), ok, [&](const uint8_t* d, size_t n) { eng.vmcOut.send(d, n); });
        }
        if (now - personalSavedNs > 60'000'000'000ull) { personalSavedNs = now; eng.savePersonalization(); }

        // --- statistics (1 s window)
        ++statFrames;
        ++eng.stats.frames;
        estSum += estimateMs;
        estMax = std::max(estMax, estimateMs);
        if (now - statWindowStart >= 1'000'000'000ull) {
            double secs = double(now - statWindowStart) / 1e9;
            eng.stats.loopHz = statFrames / secs;
            eng.stats.estimateMsAvg = estSum / statFrames;
            eng.stats.estimateMsMax = estMax;
            eng.stats.jitterMsMax = jitterMax;
            eng.stats.oscPps = double(eng.vrchatOut.packets - statOscStart) / secs;
            statOscStart = eng.vrchatOut.packets;
            FILETIME k, u;
            GetProcessTimes(GetCurrentProcess(), &ftC, &ftE, &k, &u);
            auto ft = [](FILETIME x) { return (uint64_t(x.dwHighDateTime) << 32) | x.dwLowDateTime; };
            double cpu = double((ft(k) - ft(ftKernel0)) + (ft(u) - ft(ftUser0))) / 1e7;
            SYSTEM_INFO si; GetSystemInfo(&si);
            eng.stats.cpuPercent = 100.0 * cpu / secs / si.dwNumberOfProcessors;
            ftKernel0 = k; ftUser0 = u;
            PROCESS_MEMORY_COUNTERS pmc{};
            GetProcessMemoryInfo(GetCurrentProcess(), &pmc, sizeof pmc);
            eng.stats.memoryMb = pmc.WorkingSetSize / (1024.0 * 1024.0);
            statWindowStart = now; statFrames = 0; estSum = 0; estMax = 0; jitterMax = 0;
        }
    }

    info("Engine shutting down");
    server.stop();
    {
        std::lock_guard lk(eng.mtx);
        if (eng.poseMap.p) shm::writeLocked(eng.poseMap.p, [](shm::PoseBlock& b) { b.engineState = shm::Stopped; b.steamvrMask = 0; });
        eng.stopRecording();
        eng.savePersonalization();
        eng.openvr.shutdown();
        std::printf("frames=%llu loopHz=%.1f estimateMsAvg=%.4f\n", (unsigned long long)eng.stats.frames, eng.stats.loopHz, eng.stats.estimateMsAvg);
    }
    timeEndPeriod(1);
    WSACleanup();
    ReleaseMutex(single);
    CloseHandle(single);
    return 0;
}
