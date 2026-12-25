// SPDX-License-Identifier: Apache-2.0
#include "control_server.hpp"

#include <windows.h>
#include <sddl.h>

#include <string>

namespace kf {

bool ControlServer::start(Handler h) {
    handler_ = std::move(h);
    stopEvent_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    running_ = true;
    acceptThread_ = std::thread([this] { acceptLoop(); });
    return true;
}

void ControlServer::stop() {
    if (!running_.exchange(false)) return;
    SetEvent(stopEvent_);
    if (acceptThread_.joinable()) acceptThread_.join();
    // Client threads observe running_ and exit after their current read completes/fails.
    for (int i = 0; i < 50 && clients_.load() > 0; ++i) Sleep(20);
    CloseHandle(stopEvent_);
    stopEvent_ = nullptr;
}

namespace {
// Only the user running the engine (and SYSTEM) may open the pipe; the default descriptor would
// also give every local account read access.
struct PipeSecurity {
    SECURITY_ATTRIBUTES sa{sizeof(SECURITY_ATTRIBUTES), nullptr, FALSE};
    PipeSecurity() {
        HANDLE token = nullptr;
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) return;
        alignas(TOKEN_USER) unsigned char buf[256];
        DWORD n = 0;
        wchar_t* sid = nullptr;
        if (GetTokenInformation(token, TokenUser, buf, sizeof buf, &n) && ConvertSidToStringSidW(reinterpret_cast<TOKEN_USER*>(buf)->User.Sid, &sid)) {
            std::wstring sddl = L"D:P(A;;GA;;;" + std::wstring(sid) + L")(A;;GA;;;SY)";
            ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl.c_str(), SDDL_REVISION_1, &sa.lpSecurityDescriptor, nullptr);
            LocalFree(sid);
        }
        CloseHandle(token);
    }
    ~PipeSecurity() { if (sa.lpSecurityDescriptor) LocalFree(sa.lpSecurityDescriptor); }
    SECURITY_ATTRIBUTES* get() { return sa.lpSecurityDescriptor ? &sa : nullptr; }
};
}  // namespace

void ControlServer::acceptLoop() {
    PipeSecurity security;
    while (running_) {
        HANDLE pipe = CreateNamedPipeW(kPipeName, PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED,
                                       PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
                                       PIPE_UNLIMITED_INSTANCES, 64 * 1024, 64 * 1024, 0, security.get());
        if (pipe == INVALID_HANDLE_VALUE) { Sleep(250); continue; }
        OVERLAPPED ov{};
        ov.hEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        BOOL ok = ConnectNamedPipe(pipe, &ov);
        DWORD err = GetLastError();
        bool connected = false;
        if (!ok && err == ERROR_IO_PENDING) {
            HANDLE waits[2] = {ov.hEvent, stopEvent_};
            DWORD w = WaitForMultipleObjects(2, waits, FALSE, INFINITE);
            if (w == WAIT_OBJECT_0) { DWORD n; connected = GetOverlappedResult(pipe, &ov, &n, FALSE); }
            else CancelIo(pipe);
        } else if (ok || err == ERROR_PIPE_CONNECTED) {
            connected = true;
        }
        CloseHandle(ov.hEvent);
        if (!connected || !running_ || clients_.load() >= kMaxClients) {
            DisconnectNamedPipe(pipe);
            CloseHandle(pipe);
            continue;
        }
        ++clients_;
        std::thread([this, pipe] { serve(pipe); --clients_; }).detach();
    }
}

void ControlServer::serve(void* h) {
    HANDLE pipe = static_cast<HANDLE>(h);
    std::string buf;
    char chunk[4096];
    OVERLAPPED ov{};
    ov.hEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    while (running_) {
        DWORD n = 0;
        ResetEvent(ov.hEvent);
        BOOL ok = ReadFile(pipe, chunk, sizeof chunk, nullptr, &ov);
        if (!ok && GetLastError() != ERROR_IO_PENDING) break;
        HANDLE waits[2] = {ov.hEvent, stopEvent_};
        DWORD w = WaitForMultipleObjects(2, waits, FALSE, INFINITE);
        if (w != WAIT_OBJECT_0) { CancelIo(pipe); break; }
        if (!GetOverlappedResult(pipe, &ov, &n, FALSE) || n == 0) break;
        buf.append(chunk, n);
        if (buf.size() > 1024 * 1024) break;   // bounded: refuse absurd requests
        size_t nl;
        while ((nl = buf.find('\n')) != std::string::npos) {
            std::string line = buf.substr(0, nl);
            buf.erase(0, nl + 1);
            nlohmann::json reply;
            try {
                auto req = nlohmann::json::parse(line);
                reply = handler_(req);
                if (req.contains("id")) reply["id"] = req["id"];
            } catch (const std::exception& e) {
                reply = {{"ok", false}, {"error", std::string("bad request: ") + e.what()}};
            }
            std::string out = reply.dump() + "\n";
            DWORD written = 0;
            OVERLAPPED wov{};
            wov.hEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
            if (!WriteFile(pipe, out.data(), DWORD(out.size()), nullptr, &wov) && GetLastError() == ERROR_IO_PENDING)
                WaitForSingleObject(wov.hEvent, 2000);
            GetOverlappedResult(pipe, &wov, &written, FALSE);
            CloseHandle(wov.hEvent);
        }
    }
    CloseHandle(ov.hEvent);
    // No DisconnectNamedPipe here: it discards data the client has not read yet, which lost the
    // reply to "shutdown" when the engine exited right after writing it. Closing the handle keeps
    // written data readable; the client then sees end-of-pipe. The instance is not reused anyway.
    CloseHandle(pipe);
}

}  // namespace kf
