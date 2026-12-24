#include <windows.h>
#include <commctrl.h>
#include <msi.h>
#include <strsafe.h>

// WiX 7 headers use the original Microsoft SAL annotation names.
#ifdef __MINGW32__
#define __in _In_
#define __in_z _In_z_
#define __in_z_opt _In_opt_z_
#define __out _Out_
#define __out_ecount_opt(n) _Out_writes_opt_(n)
#endif

#include <BootstrapperApplicationTypes.h>
#include <BAFunctions.h>

static HWND setupWindow;
static bool interactive;
static bool raisedForElevation;

static IBootstrapperEngine* engine;
static WCHAR installedVersion[64];
static WCHAR installedCode[39];

static void DetectInstallation(const BA_ONDETECTRELATEDBUNDLE_ARGS* bundle)
{
    if (!bundle->fPerMachine || bundle->relationType != BOOTSTRAPPER_RELATION_UPGRADE) return;

    int order = 0;
    if (*installedVersion && (FAILED(engine->CompareVersions(bundle->wzVersion, installedVersion, &order)) || order <= 0)) return;

    if (wcslen(bundle->wzVersion) >= ARRAYSIZE(installedVersion) || wcslen(bundle->wzBundleCode) != 38) return;

    StringCchCopyW(installedVersion, ARRAYSIZE(installedVersion), bundle->wzVersion);
    StringCchCopyW(installedCode, ARRAYSIZE(installedCode), bundle->wzBundleCode);
    engine->SetVariableVersion(L"RtxInstalledVersion", installedVersion);
}

// WiX controls the visibility of its built-in InstallButton and ignores its theme VisibleCondition.
static LRESULT CALLBACK InstallButtonProc(HWND button, UINT message, WPARAM wParam, LPARAM lParam, UINT_PTR id, DWORD_PTR)
{
    if (message == WM_WINDOWPOSCHANGING)
    {
        auto position = reinterpret_cast<WINDOWPOS*>(lParam);
        BOOL maintenanceOnly = FALSE;
        if ((position->flags & SWP_SHOWWINDOW) &&
            SUCCEEDED(engine->EvaluateCondition(L"RtxInstalledVersion >= WixBundleVersion", &maintenanceOnly)) && maintenanceOnly)
        {
            position->flags &= ~SWP_SHOWWINDOW;
        }
    }
    else if (message == WM_NCDESTROY)
    {
        RemoveWindowSubclass(button, InstallButtonProc, id);
    }

    return DefSubclassProc(button, message, wParam, lParam);
}

static bool OpenMaintenance()
{
    // Use only the machine registration identified by Burn. Never execute a registry command line.
    WCHAR key[160];
    if (!*installedCode || FAILED(StringCchPrintfW(key, ARRAYSIZE(key),
        L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\%ls", installedCode))) return false;

    const DWORD views[] = { RRF_SUBKEY_WOW6464KEY, RRF_SUBKEY_WOW6432KEY };
    for (DWORD view : views)
    {
        WCHAR path[MAX_PATH];
        DWORD size = sizeof(path);
        if (RegGetValueW(HKEY_LOCAL_MACHINE, key, L"BundleCachePath", RRF_RT_REG_SZ | view, nullptr, path, &size) != ERROR_SUCCESS) continue;

        const size_t length = wcslen(path);
        if (length < 8 || path[1] != L':' || path[2] != L'\\' || _wcsicmp(path + length - 4, L".exe") != 0) continue;

        WCHAR command[MAX_PATH + 32];
        if (FAILED(StringCchPrintfW(command, ARRAYSIZE(command), L"\"%ls\" /modify /norestart", path))) return false;

        STARTUPINFOW startup = {};
        startup.cb = sizeof(startup);
        PROCESS_INFORMATION process = {};
        if (!CreateProcessW(path, command, nullptr, nullptr, FALSE, 0, nullptr, nullptr, &startup, &process)) return false;

        CloseHandle(process.hThread);
        CloseHandle(process.hProcess);
        return true;
    }

    return false;
}

static HRESULT WINAPI OnMessage(BA_FUNCTIONS_MESSAGE message, const LPVOID args, LPVOID results, LPVOID)
{
    if (!interactive) return S_OK;
    constexpr UINT positionFlags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE;
    switch (message)
    {
    case BA_FUNCTIONS_MESSAGE_ONDETECTRELATEDBUNDLE:
        DetectInstallation(static_cast<const BA_ONDETECTRELATEDBUNDLE_ARGS*>(args));
        break;
    case BA_FUNCTIONS_MESSAGE_ONTHEMECONTROLLOADED:
        {
            auto control = static_cast<const BA_FUNCTIONS_ONTHEMECONTROLLOADED_ARGS*>(args);
            if (control->wzName && !wcscmp(control->wzName, L"InstallButton"))
            {
                SetWindowSubclass(control->hWnd, InstallButtonProc, 1, 0);
            }
            break;
        }
    case BA_FUNCTIONS_MESSAGE_ONTHEMECONTROLWMCOMMAND:
        {
            auto control = static_cast<const BA_FUNCTIONS_ONTHEMECONTROLWMCOMMAND_ARGS*>(args);
            if (HIWORD(control->wParam) != BN_CLICKED || !control->wzName || wcscmp(control->wzName, L"RtxMaintenanceButton")) break;

            static_cast<BA_FUNCTIONS_ONTHEMECONTROLWMCOMMAND_RESULTS*>(results)->fProcessed = TRUE;
            if (OpenMaintenance())
            {
                // End the setup UI loop after the handoff. WiX treats WM_CLOSE as a user cancellation.
                PostQuitMessage(0);
            }
            else
            {
                MessageBoxW(setupWindow, L"Windows could not open the cached installer. Run the original setup EXE for the installed build to repair or uninstall RTX Lens.",
                    L"RTX Lens maintenance", MB_OK | MB_ICONWARNING);
            }
            break;
        }
    case BA_FUNCTIONS_MESSAGE_ONTHEMELOADED:
        setupWindow = static_cast<const BA_FUNCTIONS_ONTHEMELOADED_ARGS*>(args)->hWnd;
        break;
    case BA_FUNCTIONS_MESSAGE_ONELEVATEBEGIN:
        // Explorer can reclaim the foreground when Windows switches back from UAC.
        // Keep the interactive setup above it for the duration of this handoff.
        if (setupWindow && GetForegroundWindow() == setupWindow && !IsIconic(setupWindow)
            && !(GetWindowLongPtrW(setupWindow, GWL_EXSTYLE) & WS_EX_TOPMOST))
        {
            raisedForElevation = SetWindowPos(setupWindow, HWND_TOPMOST, 0, 0, 0, 0, positionFlags) != FALSE;
        }
        break;
    case BA_FUNCTIONS_MESSAGE_ONELEVATECOMPLETE:
        if (raisedForElevation)
        {
            raisedForElevation = false;
            if (SUCCEEDED(static_cast<const BA_ONELEVATECOMPLETE_ARGS*>(args)->hrStatus) && !IsIconic(setupWindow))
            {
                SetForegroundWindow(setupWindow);
            }
            SetWindowPos(setupWindow, HWND_NOTOPMOST, 0, 0, 0, 0, positionFlags);
        }
        break;
    default:
        break;
    }
    return S_OK;
}

extern "C" __declspec(dllexport) HRESULT WINAPI BAFunctionsCreate(
    const BA_FUNCTIONS_CREATE_ARGS* args, BA_FUNCTIONS_CREATE_RESULTS* results)
{
    engine = args->pEngine;
    interactive = args->pCommand->display == BOOTSTRAPPER_DISPLAY_FULL;
    results->pfnBAFunctionsProc = OnMessage;
    return S_OK;
}
