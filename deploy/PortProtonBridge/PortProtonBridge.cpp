// Small Win32-only bridge: PortProton's CLI does not forward an argv array.
// No WebView2, managed runtime, shell evaluation or network access.
#include <windows.h>
#include <cstdint>
#include <string>
#include <vector>
#include <cstring>

static std::wstring directory;

static void Status(const char* kind, DWORD code) {
    const auto temporary = directory + L"status.new";
    HANDLE file = CreateFileW(temporary.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return;
    const auto value = std::string(kind) + " " + std::to_string(code) + "\n";
    DWORD written = 0;
    WriteFile(file, value.data(), static_cast<DWORD>(value.size()), &written, nullptr);
    CloseHandle(file);
    MoveFileExW(temporary.c_str(), (directory + L"status.txt").c_str(), MOVEFILE_REPLACE_EXISTING);
}

static std::wstring Quote(const std::wstring& value) {
    std::wstring result = L"\"";
    size_t slashes = 0;
    for (wchar_t c : value) {
        if (c == L'\\') { ++slashes; continue; }
        result.append(c == L'"' ? slashes * 2 + 1 : slashes, L'\\');
        slashes = 0;
        result += c;
    }
    result.append(slashes * 2, L'\\');
    return result + L"\"";
}

static bool ReadRequest(std::vector<std::wstring>& fields) {
    HANDLE file = CreateFileW((directory + L"request.bin").c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return false;
    LARGE_INTEGER size{};
    if (!GetFileSizeEx(file, &size) || size.QuadPart < 12 || size.QuadPart > 1024 * 1024) { CloseHandle(file); return false; }
    std::vector<char> bytes(static_cast<size_t>(size.QuadPart));
    DWORD read = 0;
    const BOOL ok = ReadFile(file, bytes.data(), static_cast<DWORD>(bytes.size()), &read, nullptr);
    CloseHandle(file);
    if (!ok || read != bytes.size() || memcmp(bytes.data(), "ANTLP001", 8) != 0) return false;
    size_t offset = 8;
    auto number = [&]() { uint32_t n = 0; memcpy(&n, bytes.data() + offset, 4); offset += 4; return n; };
    const uint32_t count = number();
    if (count < 2 || count > 258) return false;
    for (uint32_t i = 0; i < count; ++i) {
        if (offset + 4 > bytes.size()) return false;
        const uint32_t length = number();
        if (length > 131068 || offset + length > bytes.size()) return false;
        if (length == 0) { fields.emplace_back(); continue; }
        const auto text = bytes.data() + offset;
        if (memchr(text, 0, length)) return false;
        const int chars = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, text, static_cast<int>(length), nullptr, 0);
        if (chars <= 0 || chars > 32767) return false;
        std::wstring wide(chars, L'\0');
        if (MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, text, static_cast<int>(length), wide.data(), chars) != chars) return false;
        fields.push_back(std::move(wide));
        offset += length;
    }
    return offset == bytes.size() && !fields[0].empty() && !fields[1].empty();
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int) {
    std::vector<wchar_t> module(32768);
    const auto length = GetModuleFileNameW(nullptr, module.data(), static_cast<DWORD>(module.size()));
    if (!length || length >= module.size()) return ERROR_BAD_PATHNAME;
    const std::wstring path(module.data(), length);
    directory = path.substr(0, path.find_last_of(L"\\/") + 1);
    try {
        std::vector<std::wstring> fields;
        if (!ReadRequest(fields)) { Status("error", ERROR_INVALID_DATA); return ERROR_INVALID_DATA; }
        std::wstring command = Quote(fields[0]);
        for (size_t i = 2; i < fields.size(); ++i) command += L" " + Quote(fields[i]);
        if (command.size() >= 32767) { Status("error", ERROR_BAD_LENGTH); return ERROR_BAD_LENGTH; }
        STARTUPINFOW startup{}; startup.cb = sizeof(startup);
        PROCESS_INFORMATION process{};
        if (!CreateProcessW(fields[0].c_str(), command.data(), nullptr, nullptr, FALSE, 0, nullptr, fields[1].c_str(), &startup, &process)) {
            const DWORD error = GetLastError(); Status("error", error); return static_cast<int>(error);
        }
        CloseHandle(process.hThread);
        Status("started", process.dwProcessId);
        WaitForSingleObject(process.hProcess, INFINITE);
        DWORD exitCode = 1;
        GetExitCodeProcess(process.hProcess, &exitCode);
        CloseHandle(process.hProcess);
        Status("exit", exitCode);
        return static_cast<int>(exitCode);
    } catch (...) { Status("error", ERROR_NOT_ENOUGH_MEMORY); return ERROR_NOT_ENOUGH_MEMORY; }
}
