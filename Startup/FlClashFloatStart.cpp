#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <cwchar>
#include <string>

static HANDLE FindFlClash()
{
    HWND window = nullptr;
    while ((window = FindWindowExW(nullptr, window, L"FLUTTER_RUNNER_WIN32_WINDOW", L"FlClash"))) {
        DWORD pid = 0;
        GetWindowThreadProcessId(window, &pid);
        HANDLE process = OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
        if (!process) continue;
        wchar_t path[MAX_PATH];
        DWORD length = MAX_PATH;
        if (QueryFullProcessImageNameW(process, 0, path, &length)) {
            const wchar_t* name = std::wcsrchr(path, L'\\');
            if (name && _wcsicmp(name + 1, L"FlClash.exe") == 0) return process;
        }
        CloseHandle(process);
    }
    return nullptr;
}

static bool LaunchWidget(const std::wstring& folder)
{
    const auto exe = folder + L"\\app\\FlClashFloat.exe";
    STARTUPINFOW startup{};
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION child{};
    if (!CreateProcessW(exe.c_str(), nullptr, nullptr, nullptr, FALSE, 0, nullptr,
                        folder.c_str(), &startup, &child)) return false;
    CloseHandle(child.hThread);
    CloseHandle(child.hProcess);
    return true;
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int)
{
    HANDLE single = CreateMutexW(nullptr, FALSE, L"Local\\FlClashFloatStart.v1");
    if (!single || GetLastError() == ERROR_ALREADY_EXISTS) return 0;
    wchar_t self[MAX_PATH];
    DWORD size = GetModuleFileNameW(nullptr, self, MAX_PATH);
    if (!size || size >= MAX_PATH) return 1;
    std::wstring folder(self, size);
    folder.resize(folder.find_last_of(L'\\'));

    for (;;) {
        HANDLE app = FindFlClash();
        if (!app) {
            Sleep(1000);
            continue;
        }
        // One launch per FlClash lifetime, even if the user closes the widget.
        if (!LaunchWidget(folder)) {
            CloseHandle(app);
            Sleep(10000);
            continue;
        }
        DWORD result = WaitForSingleObject(app, INFINITE);
        CloseHandle(app);
        if (result == WAIT_FAILED) return 2;
    }
}
