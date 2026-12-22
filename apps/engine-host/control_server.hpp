// KineForge - control channel: newline-delimited JSON over a local named pipe.
// Pipe: \\.\pipe\KineForge.Engine.v1  (remote clients rejected, current-user ACL).
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <atomic>
#include <functional>
#include <string>
#include <thread>

#include <nlohmann/json.hpp>

namespace kf {

class ControlServer {
public:
    using Handler = std::function<nlohmann::json(const nlohmann::json&)>;
    static constexpr const wchar_t* kPipeName = L"\\\\.\\pipe\\KineForge.Engine.v1";
    static constexpr int kMaxClients = 8;

    bool start(Handler h);
    void stop();
    int clients() const { return clients_.load(); }
    ~ControlServer() { stop(); }

private:
    void acceptLoop();
    void serve(void* pipe);
    Handler handler_;
    std::thread acceptThread_;
    std::atomic<bool> running_{false};
    std::atomic<int> clients_{0};
    void* stopEvent_ = nullptr;
};

}  // namespace kf
