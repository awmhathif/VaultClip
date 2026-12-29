using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using VaultClip.Native;
using VaultClip.Services;
using VaultClip.Storage;
using VaultClip.Themes;
using VaultClip.UI;

namespace VaultClip;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private CancellationTokenSource? _pipeCts;
    private VaultStore? _store;
    private ClipboardService? _clipboard;
    private GlobalHotkeyService? _hotkeys;
    private TrayIcon? _trayIcon;
    private QuickPopupWindow? _quickPopup;
    private FullWindow? _fullWindow;
    private SettingsWindow? _settingsWindow;
    private DispatcherTimer? _idleLockTimer;
    private DateTime _lastActivityUtc = DateTime.UtcNow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            _store?.LogError("UnhandledDispatcherException", args.Exception);
            args.Handled = true;
        };

        var argList = e.Args.Select(a => a.ToLowerInvariant()).ToList();

        // Single-instance guard with IPC forwarding
        _singleInstanceMutex = new Mutex(true, SystemIntegrationService.MutexName, out bool isFirstInstance);
        if (!isFirstInstance)
        {
            if (argList.Contains("--full")) SystemIntegrationService.SendSingleInstanceCommand("FULL");
            else if (argList.Contains("--settings")) SystemIntegrationService.SendSingleInstanceCommand("SETTINGS");
            else if (argList.Contains("--quit")) SystemIntegrationService.SendSingleInstanceCommand("QUIT");
            else SystemIntegrationService.SendSingleInstanceCommand("QUICK");

            Shutdown();
            return;
        }

        // Initialize encrypted vault (auto-creates %LOCALAPPDATA%\VaultClip & subfolders!)
        _store = new VaultStore();
        _store.Initialize();

        ThemeManager.Apply(_store.Settings.Theme);

        _clipboard = new ClipboardService(_store, Dispatcher);
        _hotkeys = new GlobalHotkeyService(Dispatcher);
        _hotkeys.QuickPopupRequested += ToggleQuickPopup;
        _hotkeys.FullWindowRequested += OpenFullWindow;
        _hotkeys.ApplySettings(_store.Settings.OverrideWinV, _store.Settings.QuickHotkey, _store.Settings.FullHotkey);

        _clipboard.ClipCaptured += _ =>
        {
            _lastActivityUtc = DateTime.UtcNow;
            if (_store.Settings.PlayCopySound) SoundService.PlayCaptured();
            UpdateTrayTooltip();
        };
        _clipboard.PausedChanged += _ => UpdateTrayTooltip();

        // Windows are created lazily on first open to minimize idle RAM footprint.
        // Setup pure Win32 tray icon
        var iconPath = ExtractTrayIconIfNeeded();
        _trayIcon = new TrayIcon(iconPath);
        _trayIcon.LeftClicked += ToggleQuickPopup;
        _trayIcon.DoubleClicked += OpenFullWindow;
        _trayIcon.RightClicked += ShowTrayMenu;
        UpdateTrayTooltip();

        // Single-instance IPC pipe server
        _pipeCts = SystemIntegrationService.StartSingleInstanceServer(cmd =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                switch (cmd)
                {
                    case "QUICK": ToggleQuickPopup(); break;
                    case "FULL": OpenFullWindow(); break;
                    case "SETTINGS": OpenSettings(); break;
                    case "QUIT": ExitApp(); break;
                }
            });
        });

        // Periodic auto-lock & idle RAM trim check
        _idleLockTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(30)
        };
        _idleLockTimer.Tick += (_, _) =>
        {
            if (_store.RequiresPassphrase && _store.IsUnlocked && _store.Settings.AutoLockMinutes > 0)
            {
                if ((DateTime.UtcNow - _lastActivityUtc).TotalMinutes >= _store.Settings.AutoLockMinutes)
                    _store.Lock();
            }

            if ((_quickPopup == null || !_quickPopup.IsVisible) &&
                (_fullWindow == null || !_fullWindow.IsVisible))
            {
                Win32.TrimProcessMemory();
            }
            UpdateTrayTooltip();
        };
        _idleLockTimer.Start();

        // Handle launch arguments
        bool startMinimized = argList.Contains("--minimized");
        if (argList.Contains("--full"))
        {
            OpenFullWindow();
        }
        else if (argList.Contains("--settings"))
        {
            OpenSettings();
        }
        else if (argList.Contains("--quick"))
        {
            ToggleQuickPopup();
        }
        else if (!startMinimized)
        {
            // First interactive launch shows the sleek Studio window briefly (or tip notification)
            if (_store.Settings.ShowFirstRunTip)
            {
                _store.Settings.ShowFirstRunTip = false;
                _store.SaveSettings(_store.Settings);
                _trayIcon.ShowNotification("VaultClip is active", "Press Win + V anytime for instant encrypted clipboard history.");
            }
            OpenFullWindow();
        }

        // Initial working set trim after startup
        Task.Run(async () =>
        {
            await Task.Delay(800);
            Win32.TrimProcessMemory();
        });
    }

    private QuickPopupWindow EnsureQuickPopup()
    {
        return _quickPopup ??= new QuickPopupWindow(_store!, _clipboard!, OpenFullWindow, OpenSettings);
    }

    private FullWindow EnsureFullWindow()
    {
        return _fullWindow ??= new FullWindow(_store!, _clipboard!, OpenSettings);
    }

    private void ToggleQuickPopup()
    {
        _lastActivityUtc = DateTime.UtcNow;
        var fg = Win32.GetForegroundWindow();
        EnsureQuickPopup().ToggleNearCursor(fg);
    }

    private void OpenFullWindow()
    {
        _lastActivityUtc = DateTime.UtcNow;
        var fg = Win32.GetForegroundWindow();
        _quickPopup?.HidePopup();
        EnsureFullWindow().ShowStudio(fg);
    }

    private void OpenSettings()
    {
        _lastActivityUtc = DateTime.UtcNow;
        if (_store == null || _hotkeys == null) return;

        if (_settingsWindow != null && _settingsWindow.IsLoaded)
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(_store, _hotkeys, () =>
        {
            ThemeManager.Apply(_store.Settings.Theme);
            _hotkeys.ApplySettings(_store.Settings.OverrideWinV, _store.Settings.QuickHotkey, _store.Settings.FullHotkey);
            UpdateTrayTooltip();
            if (_fullWindow != null) Win32.ApplyModernWindowFrame(_fullWindow, ThemeManager.IsDark, roundCorners: true);
        });
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void ShowTrayMenu()
    {
        if (_store == null || _clipboard == null) return;

        var menu = new ContextMenu
        {
            Placement = PlacementMode.MousePoint,
            StaysOpen = false
        };

        var quickItem = new MenuItem { Header = "Open Quick Popup", InputGestureText = _store.Settings.OverrideWinV ? "Win+V" : _store.Settings.QuickHotkey };
        quickItem.Click += (_, _) => ToggleQuickPopup();

        var fullItem = new MenuItem { Header = "Open VaultClip Studio", InputGestureText = _store.Settings.FullHotkey };
        fullItem.Click += (_, _) => OpenFullWindow();

        var pauseItem = new MenuItem { Header = _clipboard.IsPaused ? "Resume Capture" : "Pause Capture" };
        pauseItem.Click += (_, _) => _clipboard.IsPaused = !_clipboard.IsPaused;

        var folderItem = new MenuItem { Header = "Open Encrypted Folder" };
        folderItem.Click += (_, _) => SystemIntegrationService.OpenFolderInExplorer(_store.VaultDirectory);

        var settingsItem = new MenuItem { Header = "Settings…" };
        settingsItem.Click += (_, _) => OpenSettings();

        var quitItem = new MenuItem { Header = "Quit VaultClip" };
        quitItem.Click += (_, _) => ExitApp();

        menu.Items.Add(quickItem);
        menu.Items.Add(fullItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(pauseItem);

        if (_store.RequiresPassphrase && _store.IsUnlocked)
        {
            var lockItem = new MenuItem { Header = "Lock Vault" };
            lockItem.Click += (_, _) => _store.Lock();
            menu.Items.Add(lockItem);
        }

        menu.Items.Add(folderItem);
        menu.Items.Add(settingsItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(quitItem);

        _trayIcon?.PrepareMenuFocus();
        menu.IsOpen = true;
    }

    private void UpdateTrayTooltip()
    {
        if (_trayIcon == null || _store == null || _clipboard == null) return;
        var state = !_store.IsUnlocked ? "Locked" : (_clipboard.IsPaused ? "Paused" : "AES-256 Active");
        var ram = Win32.GetProcessWorkingSetMb();
        _trayIcon.UpdateTooltip($"VaultClip · {state} · {ram:0} MB RAM");
    }

    private string ExtractTrayIconIfNeeded()
    {
        var baseDir = AppContext.BaseDirectory;
        var onDisk = Path.Combine(baseDir, "Assets", "icon.ico");
        if (File.Exists(onDisk)) return onDisk;

        var sideBySide = Path.Combine(baseDir, "icon.ico");
        if (File.Exists(sideBySide)) return sideBySide;

        // Extract embedded resource to vault folder
        var target = Path.Combine(_store!.VaultDirectory, "vaultclip.ico");
        try
        {
            var streamInfo = GetResourceStream(new Uri("pack://application:,,,/VaultClip;component/Assets/icon.ico"));
            if (streamInfo != null)
            {
                using var fs = File.Create(target);
                streamInfo.Stream.CopyTo(fs);
            }
        }
        catch { }
        return target;
    }

    private void ExitApp()
    {
        _idleLockTimer?.Stop();
        _pipeCts?.Cancel();
        _fullWindow?.AllowShutdownClose();
        _quickPopup?.Close();
        _fullWindow?.Close();
        _settingsWindow?.Close();
        _hotkeys?.Dispose();
        _clipboard?.Dispose();
        _trayIcon?.Dispose();
        _store?.Dispose();
        _singleInstanceMutex?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _pipeCts?.Cancel();
        _hotkeys?.Dispose();
        _clipboard?.Dispose();
        _trayIcon?.Dispose();
        _store?.Dispose();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
