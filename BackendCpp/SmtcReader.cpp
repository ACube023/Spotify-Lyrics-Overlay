// SmtcReader.cpp
#include <windows.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Media.Control.h>
#include <iostream>
#include <string>
#include <chrono>
#include <thread>
#include <iomanip>
#include <sstream>

using namespace winrt;
using namespace Windows::Foundation;
using namespace Windows::Media::Control;

std::string WideToUtf8(const std::wstring& wstr) {
    if (wstr.empty()) return "";
    int size_needed = WideCharToMultiByte(CP_UTF8, 0, &wstr[0], (int)wstr.size(), NULL, 0, NULL, NULL);
    std::string strTo(size_needed, 0);
    WideCharToMultiByte(CP_UTF8, 0, &wstr[0], (int)wstr.size(), &strTo[0], size_needed, NULL, NULL);
    return strTo;
}

std::string EscapeJson(const std::string& s) {
    std::ostringstream o;
    for (unsigned char c : s) {
        switch (c) {
            case '"': o << "\\\""; break;
            case '\\': o << "\\\\"; break;
            case '\b': o << "\\b"; break;
            case '\f': o << "\\f"; break;
            case '\n': o << "\\n"; break;
            case '\r': o << "\\r"; break;
            case '\t': o << "\\t"; break;
            default:
                if (c <= 0x1f) {
                    o << "\\u" << std::hex << std::setw(4) << std::setfill('0') << (int)c;
                } else {
                    o << c;
                }
        }
    }
    return o.str();
}

int main() {
    SetConsoleOutputCP(CP_UTF8);
    setvbuf(stdout, nullptr, _IONBF, 0);

    init_apartment(apartment_type::multi_threaded);

    GlobalSystemMediaTransportControlsSessionManager manager{ nullptr };
    try {
        manager = GlobalSystemMediaTransportControlsSessionManager::RequestAsync().get();
    } catch (...) {
        std::cout << "{\"error\":\"Failed to initialize SMTC SessionManager\"}" << std::endl;
        return 1;
    }

    while (true) {
        try {
            auto sessions = manager.GetSessions();
            GlobalSystemMediaTransportControlsSession targetSession{ nullptr };

            for (auto const& session : sessions) {
                std::wstring appId = session.SourceAppUserModelId().c_str();
                for (auto& ch : appId) ch = towlower(ch);
                if (appId.find(L"spotify") != std::wstring::npos) {
                    targetSession = session;
                    break;
                }
            }

            if (!targetSession) {
                targetSession = manager.GetCurrentSession();
            }

            if (targetSession) {
                auto info = targetSession.TryGetMediaPropertiesAsync().get();
                auto playbackInfo = targetSession.GetPlaybackInfo();
                auto timeline = targetSession.GetTimelineProperties();

                std::string title = EscapeJson(WideToUtf8(info.Title().c_str()));
                std::string artist = EscapeJson(WideToUtf8(info.Artist().c_str()));
                std::string album = EscapeJson(WideToUtf8(info.AlbumTitle().c_str()));
                std::string appId = EscapeJson(WideToUtf8(targetSession.SourceAppUserModelId().c_str()));

                auto statusEnum = playbackInfo.PlaybackStatus();
                bool isPlaying = (statusEnum == GlobalSystemMediaTransportControlsSessionPlaybackStatus::Playing);

                auto pos = timeline.Position();
                auto end = timeline.EndTime();
                auto lastUpdated = timeline.LastUpdatedTime();

                int64_t posMs = std::chrono::duration_cast<std::chrono::milliseconds>(pos).count();
                int64_t endMs = std::chrono::duration_cast<std::chrono::milliseconds>(end).count();

                auto nowWinrt = winrt::clock::now();
                if (isPlaying && lastUpdated.time_since_epoch().count() > 0) {
                    auto elapsed = std::chrono::duration_cast<std::chrono::milliseconds>(nowWinrt - lastUpdated).count();
                    if (elapsed > 0 && elapsed < 300000) {
                        posMs += elapsed;
                    }
                }
                if (endMs > 0 && posMs > endMs) posMs = endMs;

                std::cout << "{"
                          << "\"active\":true,"
                          << "\"app\":\"" << appId << "\","
                          << "\"title\":\"" << title << "\","
                          << "\"artist\":\"" << artist << "\","
                          << "\"album\":\"" << album << "\","
                          << "\"playing\":" << (isPlaying ? "true" : "false") << ","
                          << "\"positionMs\":" << posMs << ","
                          << "\"durationMs\":" << endMs
                          << "}" << std::endl;
            } else {
                std::cout << "{\"active\":false}" << std::endl;
            }
        } catch (...) {
            std::cout << "{\"active\":false,\"error\":\"read_exception\"}" << std::endl;
        }

        std::this_thread::sleep_for(std::chrono::milliseconds(200));
    }

    return 0;
}
