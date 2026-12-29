using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using VaultClip.Native;

namespace VaultClip.Services;

public sealed class GlobalHotkeyService : IDisposable
{
    private const int HotkeyIdQuick = 0x101;
    private const int HotkeyIdFull = 0x102;

    private readonly HwndSource _hwndSource;
    private readonly Dispatcher _dispatcher;
    private readonly Win32.LowLevelKeyboardProc _hookProc;
    private IntPtr _hookHandle;
    private bool _overrideWinV;
    private bool _winVKeyDownIntercepted;
    private bool _quickRegistered;
    private bool _fullRegistered;

    public event Action? QuickPopupRequested;
    public event Action? FullWindowRequested;

    public string? QuickHotkeyError { get; private set; }
    public string? FullHotkeyError { get; private set; }

    public GlobalHotkeyService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        var parameters = new HwndSourceParameters("VaultClipHotkeySink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);

        // Keep strong delegate reference so GC never collects it while hook is active
        _hookProc = KeyboardHookCallback;
    }

    public void ApplySettings(bool overrideWinV, string quickHotkey, string fullHotkey)
    {
        _overrideWinV = overrideWinV;

        if (overrideWinV)
            InstallKeyboardHook();
        else
            RemoveKeyboardHook();

        UnregisterStandardHotkeys();

        QuickHotkeyError = null;
        if (!string.IsNullOrWhiteSpace(quickHotkey) && TryParseHotkey(quickHotkey, out uint qMod, out uint qVk))
        {
            _quickRegistered = Win32.RegisterHotKey(_hwndSource.Handle, HotkeyIdQuick, qMod | Win32.MOD_NOREPEAT, qVk);
            if (!_quickRegistered)
                QuickHotkeyError = $"Could not register {quickHotkey} (already in use).";
        }

        FullHotkeyError = null;
        if (!string.IsNullOrWhiteSpace(fullHotkey) && TryParseHotkey(fullHotkey, out uint fMod, out uint fVk))
        {
            _fullRegistered = Win32.RegisterHotKey(_hwndSource.Handle, HotkeyIdFull, fMod | Win32.MOD_NOREPEAT, fVk);
            if (!_fullRegistered)
                FullHotkeyError = $"Could not register {fullHotkey} (already in use).";
        }
    }

    private void InstallKeyboardHook()
    {
        if (_hookHandle != IntPtr.Zero) return;
        using var curProc = Process.GetCurrentProcess();
        using var curMod = curProc.MainModule;
        var modHandle = curMod != null ? Win32.GetModuleHandle(curMod.ModuleName) : IntPtr.Zero;
        _hookHandle = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, _hookProc, modHandle, 0);
    }

    private void RemoveKeyboardHook()
    {
        if (_hookHandle == IntPtr.Zero) return;
        Win32.UnhookWindowsHookEx(_hookHandle);
        _hookHandle = IntPtr.Zero;
        _winVKeyDownIntercepted = false;
    }

    private void UnregisterStandardHotkeys()
    {
        if (_quickRegistered)
        {
            Win32.UnregisterHotKey(_hwndSource.Handle, HotkeyIdQuick);
            _quickRegistered = false;
        }
        if (_fullRegistered)
        {
            Win32.UnregisterHotKey(_hwndSource.Handle, HotkeyIdFull);
            _fullRegistered = false;
        }
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _overrideWinV)
        {
            int msg = wParam.ToInt32();
            var kb = Marshal.PtrToStructure<Win32.KBDLLHOOKSTRUCT>(lParam);

            // Never intercept our own injected keys
            if ((kb.flags & Win32.LLKHF_INJECTED) == 0 && kb.vkCode == Win32.VK_V)
            {
                if (msg == Win32.WM_KEYDOWN || msg == Win32.WM_SYSKEYDOWN)
                {
                    bool winDown = Win32.IsKeyDown(Win32.VK_LWIN) || Win32.IsKeyDown(Win32.VK_RWIN);
                    bool otherMod = Win32.IsKeyDown(Win32.VK_CONTROL) || Win32.IsKeyDown(Win32.VK_MENU) || Win32.IsKeyDown(Win32.VK_SHIFT);

                    if (winDown && !otherMod)
                    {
                        _winVKeyDownIntercepted = true;
                        // Prevent Start menu from opening when the user releases Win
                        Win32.SendMaskKeyToSuppressStartMenu();
                        _dispatcher.BeginInvoke(DispatcherPriority.Send, () => QuickPopupRequested?.Invoke());
                        return new IntPtr(1);
                    }
                }
                else if (msg == Win32.WM_KEYUP || msg == Win32.WM_SYSKEYUP)
                {
                    if (_winVKeyDownIntercepted)
                    {
                        _winVKeyDownIntercepted = false;
                        return new IntPtr(1);
                    }
                }
            }
        }

        return Win32.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32.WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (id == HotkeyIdQuick)
            {
                QuickPopupRequested?.Invoke();
                handled = true;
            }
            else if (id == HotkeyIdFull)
            {
                FullWindowRequested?.Invoke();
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    public static bool TryParseHotkey(string hotkey, out uint modifiers, out uint vk)
    {
        modifiers = 0;
        vk = 0;
        if (string.IsNullOrWhiteSpace(hotkey)) return false;

        var parts = hotkey.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;

        foreach (var raw in parts)
        {
            var token = raw.ToUpperInvariant();
            switch (token)
            {
                case "CTRL":
                case "CONTROL":
                    modifiers |= Win32.MOD_CONTROL;
                    break;
                case "ALT":
                    modifiers |= Win32.MOD_ALT;
                    break;
                case "SHIFT":
                    modifiers |= Win32.MOD_SHIFT;
                    break;
                case "WIN":
                case "SUPER":
                    modifiers |= Win32.MOD_WIN;
                    break;
                default:
                    if (token.Length == 1 && char.IsLetterOrDigit(token[0]))
                    {
                        vk = token[0];
                    }
                    else if (token.StartsWith('F') && int.TryParse(token[1..], out int fn) && fn >= 1 && fn <= 24)
                    {
                        vk = (uint)(0x70 + (fn - 1));
                    }
                    else
                    {
                        vk = token switch
                        {
                            "SPACE" => 0x20,
                            "TAB" => 0x09,
                            "GRAVE" or "`" or "~" => 0xC0,
                            "INSERT" or "INS" => 0x2D,
                            _ => 0
                        };
                    }
                    break;
            }
        }

        return vk != 0 && modifiers != 0;
    }

    public void Dispose()
    {
        RemoveKeyboardHook();
        UnregisterStandardHotkeys();
        _hwndSource.RemoveHook(WndProc);
        _hwndSource.Dispose();
    }
}
