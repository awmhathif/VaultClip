using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace VaultClip.Native;

public sealed class TrayIcon : IDisposable
{
    private const uint TrayIconId = 1001;
    private readonly HwndSource _hwndSource;
    private readonly uint _taskbarCreatedMsg;
    private IntPtr _hIcon;
    private bool _added;
    private string _tooltip = "VaultClip — Encrypted Clipboard";

    public event Action? LeftClicked;
    public event Action? DoubleClicked;
    public event Action? RightClicked;

    public TrayIcon(string iconPath)
    {
        var parameters = new HwndSourceParameters("VaultClipTraySink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);
        _taskbarCreatedMsg = Win32.RegisterWindowMessage("TaskbarCreated");

        if (File.Exists(iconPath))
        {
            _hIcon = Win32.LoadImageW(IntPtr.Zero, iconPath, Win32.IMAGE_ICON, 32, 32, Win32.LR_LOADFROMFILE);
        }

        AddIcon();
    }

    public void PrepareMenuFocus()
    {
        Win32.SetForegroundWindow(_hwndSource.Handle);
    }

    public void UpdateTooltip(string tip)
    {
        _tooltip = tip.Length > 120 ? tip[..120] : tip;
        if (!_added) return;
        var nid = CreateNid();
        nid.uFlags = Win32.NIF_TIP;
        Win32.Shell_NotifyIconW(Win32.NIM_MODIFY, ref nid);
    }

    public void ShowNotification(string title, string message)
    {
        if (!_added) return;
        var nid = CreateNid();
        nid.uFlags = Win32.NIF_INFO;
        nid.szInfoTitle = title.Length > 60 ? title[..60] : title;
        nid.szInfo = message.Length > 240 ? message[..240] : message;
        nid.dwInfoFlags = Win32.NIIF_INFO;
        Win32.Shell_NotifyIconW(Win32.NIM_MODIFY, ref nid);
    }

    private void AddIcon()
    {
        var nid = CreateNid();
        nid.uFlags = Win32.NIF_MESSAGE | Win32.NIF_ICON | Win32.NIF_TIP;
        _added = Win32.Shell_NotifyIconW(Win32.NIM_ADD, ref nid);
    }

    private Win32.NOTIFYICONDATAW CreateNid() => new()
    {
        cbSize = (uint)Marshal.SizeOf<Win32.NOTIFYICONDATAW>(),
        hWnd = _hwndSource.Handle,
        uID = TrayIconId,
        uCallbackMessage = Win32.WM_TRAYICON,
        hIcon = _hIcon,
        szTip = _tooltip,
        szInfo = string.Empty,
        szInfoTitle = string.Empty
    };

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == _taskbarCreatedMsg && _taskbarCreatedMsg != 0)
        {
            AddIcon();
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == Win32.WM_TRAYICON)
        {
            int evt = lParam.ToInt32() & 0xFFFF;
            if (evt == Win32.WM_LBUTTONUP)
            {
                LeftClicked?.Invoke();
                handled = true;
            }
            else if (evt == Win32.WM_LBUTTONDBLCLK)
            {
                DoubleClicked?.Invoke();
                handled = true;
            }
            else if (evt == Win32.WM_RBUTTONUP || evt == Win32.WM_CONTEXTMENU)
            {
                RightClicked?.Invoke();
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_added)
        {
            var nid = CreateNid();
            Win32.Shell_NotifyIconW(Win32.NIM_DELETE, ref nid);
            _added = false;
        }
        if (_hIcon != IntPtr.Zero)
        {
            Win32.DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
        }
        _hwndSource.RemoveHook(WndProc);
        _hwndSource.Dispose();
    }
}
