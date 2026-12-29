using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using VaultClip.Crypto;
using VaultClip.Models;
using VaultClip.Native;
using VaultClip.Services;
using VaultClip.Storage;
using VaultClip.Themes;

namespace VaultClip.UI;

public partial class SettingsWindow : Window
{
    private readonly VaultStore _store;
    private readonly GlobalHotkeyService _hotkeys;
    private readonly Action _onSettingsApplied;

    public SettingsWindow(VaultStore store, GlobalHotkeyService hotkeys, Action onSettingsApplied)
    {
        InitializeComponent();
        _store = store;
        _hotkeys = hotkeys;
        _onSettingsApplied = onSettingsApplied;

        SourceInitialized += (_, _) => Win32.ApplyModernWindowFrame(this, ThemeManager.IsDark, roundCorners: true);
        LoadIntoUi();
    }

    private void LoadIntoUi()
    {
        var s = _store.Settings;
        ChkOverrideWinV.IsChecked = s.OverrideWinV;
        ChkDisableWinHist.IsChecked = s.DisableWindowsClipboardHistory;
        TxtQuickHotkey.Text = s.QuickHotkey;
        TxtFullHotkey.Text = s.FullHotkey;

        if (!string.IsNullOrEmpty(_hotkeys.QuickHotkeyError) || !string.IsNullOrEmpty(_hotkeys.FullHotkeyError))
        {
            HotkeyStatusText.Text = string.Join(" ", new[] { _hotkeys.QuickHotkeyError, _hotkeys.FullHotkeyError }.Where(x => !string.IsNullOrEmpty(x)));
            HotkeyStatusText.Visibility = Visibility.Visible;
        }
        else
        {
            HotkeyStatusText.Visibility = Visibility.Collapsed;
        }

        UpdateKeyModeUi();
        SelectComboByTag(CmbAutoLock, s.AutoLockMinutes.ToString());
        ChkRespectPrivacy.IsChecked = s.RespectPrivacyFlags;
        ChkMaskSecrets.IsChecked = s.MaskSensitiveClips;
        TxtExcludedApps.Text = string.Join(Environment.NewLine, s.ExcludedApps);

        TxtVaultPath.Text = _store.VaultDirectory;
        SelectComboByTag(CmbMaxItems, s.MaxItems.ToString());
        SelectComboByTag(CmbMaxTotalMb, s.MaxTotalMb.ToString());
        SelectComboByTag(CmbRetentionDays, s.RetentionDays.ToString());
        SelectComboByTag(CmbMaxClipMb, s.MaxClipMb.ToString());
        ChkCustomFormats.IsChecked = s.CaptureCustomFormats;

        SelectComboByTag(CmbTheme, ThemeManager.NormalizeThemeName(s.Theme));
        SelectComboByTag(CmbPosition, s.PopupPosition);
        ChkAutoPaste.IsChecked = s.AutoPaste;
        ChkAutoStart.IsChecked = s.StartWithWindows;
        ChkRamBadge.IsChecked = s.ShowRamBadge;
        ChkCopySound.IsChecked = s.PlayCopySound;

        AboutInstallPath.Text = $"Executable: {Environment.ProcessPath}\nVault Folder: {_store.VaultDirectory}";
        RefreshStats();
    }

    private void UpdateKeyModeUi()
    {
        bool hasPass = _store.ProtectionMode == KeyProtectionMode.Passphrase;
        KeyModeLabel.Text = hasPass
            ? "Master Passphrase (PBKDF2-HMAC-SHA256 · 310,000 iterations)"
            : "Windows DPAPI (Instant unlock tied to your Windows account)";
        BtnSetPassphrase.Content = hasPass ? "Change Passphrase…" : "Set Vault Passphrase…";
        BtnRemovePassphrase.Visibility = hasPass ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshStats()
    {
        var st = _store.GetStats();
        StatClips.Text = st.TotalClips.ToString("N0");
        StatDisk.Text = ClipItem.FormatBytes(st.DiskUsedBytes);
        StatRam.Text = $"{Win32.GetProcessWorkingSetMb():0} MB";
        StatWaste.Text = ClipItem.FormatBytes(st.DeadPackBytes);
    }

    private void SaveBtn_Click(object sender, RoutedEventArgs e)
    {
        var s = _store.Settings.Clone();
        s.OverrideWinV = ChkOverrideWinV.IsChecked == true;
        s.DisableWindowsClipboardHistory = ChkDisableWinHist.IsChecked == true;
        s.QuickHotkey = TxtQuickHotkey.Text.Trim();
        s.FullHotkey = TxtFullHotkey.Text.Trim();

        s.AutoLockMinutes = int.TryParse(GetComboTag(CmbAutoLock), out var al) ? al : 0;
        s.RespectPrivacyFlags = ChkRespectPrivacy.IsChecked == true;
        s.MaskSensitiveClips = ChkMaskSecrets.IsChecked == true;
        s.ExcludedApps = TxtExcludedApps.Text
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        s.MaxItems = int.TryParse(GetComboTag(CmbMaxItems), out var mi) ? mi : 0;
        s.MaxTotalMb = long.TryParse(GetComboTag(CmbMaxTotalMb), out var mt) ? mt : 0;
        s.RetentionDays = int.TryParse(GetComboTag(CmbRetentionDays), out var rd) ? rd : 0;
        s.MaxClipMb = int.TryParse(GetComboTag(CmbMaxClipMb), out var mc) ? mc : 25;
        s.CaptureCustomFormats = ChkCustomFormats.IsChecked == true;

        s.Theme = GetComboTag(CmbTheme) ?? ThemeManager.QuietGraphite;
        s.PopupPosition = GetComboTag(CmbPosition) ?? "Caret";
        s.AutoPaste = ChkAutoPaste.IsChecked == true;
        s.StartWithWindows = ChkAutoStart.IsChecked == true;
        s.ShowRamBadge = ChkRamBadge.IsChecked == true;
        s.PlayCopySound = ChkCopySound.IsChecked == true;

        _store.SaveSettings(s);
        SystemIntegrationService.SetStartWithWindows(s.StartWithWindows);
        SystemIntegrationService.SetWindowsClipboardHistoryDisabled(s.DisableWindowsClipboardHistory, s);
        _store.SaveSettings(s);

        _onSettingsApplied();
        Win32.ApplyModernWindowFrame(this, ThemeManager.IsDark, roundCorners: true);
        LoadIntoUi();
        FooterNotice.Text = "Settings saved & applied.";
    }

    private void Section_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        if (sender is RadioButton rb && rb.Tag is string tag)
        {
            PageShortcuts.Visibility = tag == "Shortcuts" ? Visibility.Visible : Visibility.Collapsed;
            PageSecurity.Visibility = tag == "Security" ? Visibility.Visible : Visibility.Collapsed;
            PageStorage.Visibility = tag == "Storage" ? Visibility.Visible : Visibility.Collapsed;
            PageAppearance.Visibility = tag == "Appearance" ? Visibility.Visible : Visibility.Collapsed;
            PageAbout.Visibility = tag == "About" ? Visibility.Visible : Visibility.Collapsed;
            if (tag == "Storage") RefreshStats();
        }
    }

    private void SetPassphrase_Click(object sender, RoutedEventArgs e)
    {
        if (!_store.IsUnlocked)
        {
            MessageBox.Show(this, "Unlock the vault first before changing its passphrase.", "Vault Locked", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var pw = InputDialog.ShowPassword(this, "Set Vault Passphrase",
            "Protect your master encryption key with a passphrase. Your existing clips remain intact.",
            "Set Passphrase", confirm: true);
        if (string.IsNullOrEmpty(pw)) return;

        _store.SetPassphrase(pw);
        UpdateKeyModeUi();
        FooterNotice.Text = "Vault passphrase enabled.";
    }

    private void RemovePassphrase_Click(object sender, RoutedEventArgs e)
    {
        if (!_store.IsUnlocked) return;
        if (MessageBox.Show(this, "Switch key protection back to Windows DPAPI (instant unlock on this Windows user)?",
                "Remove Passphrase", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            _store.RemovePassphrase();
            UpdateKeyModeUi();
            FooterNotice.Text = "Switched back to DPAPI instant unlock.";
        }
    }

    private void OpenVault_Click(object sender, RoutedEventArgs e) => SystemIntegrationService.OpenFolderInExplorer(_store.VaultDirectory);

    private void MoveVault_Click(object sender, RoutedEventArgs e)
    {
        var newPath = InputDialog.ShowText(this, "Move Vault Folder",
            "Enter the new folder path. All encrypted packs, blobs, and keys will be copied there automatically.",
            "Move Vault", _store.VaultDirectory);
        if (string.IsNullOrWhiteSpace(newPath)) return;
        try
        {
            _store.RelocateVault(newPath);
            TxtVaultPath.Text = _store.VaultDirectory;
            AboutInstallPath.Text = $"Executable: {Environment.ProcessPath}\nVault Folder: {_store.VaultDirectory}";
            FooterNotice.Text = "Vault folder moved successfully.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not move vault: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Compact_Click(object sender, RoutedEventArgs e)
    {
        if (!_store.IsUnlocked) return;
        long reclaimed = _store.CompactStorage();
        RefreshStats();
        FooterNotice.Text = $"Storage compacted · reclaimed {ClipItem.FormatBytes(reclaimed)}.";
    }

    private void ExportBackup_Click(object sender, RoutedEventArgs e)
    {
        if (!_store.IsUnlocked) return;
        var sfd = new SaveFileDialog
        {
            Filter = "VaultClip Encrypted Backup (*.vcbak)|*.vcbak",
            FileName = $"VaultClip-Backup-{DateTime.Now:yyyy-MM-dd}.vcbak"
        };
        if (sfd.ShowDialog(this) != true) return;
        var pw = InputDialog.ShowPassword(this, "Encrypt Backup",
            "Choose a passphrase to encrypt this portable backup archive.", "Export", confirm: true);
        if (string.IsNullOrEmpty(pw)) return;
        try
        {
            _store.ExportEncryptedBackup(sfd.FileName, pw);
            FooterNotice.Text = "Encrypted backup exported.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Export failed: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ImportBackup_Click(object sender, RoutedEventArgs e)
    {
        if (!_store.IsUnlocked) return;
        var ofd = new OpenFileDialog { Filter = "VaultClip Encrypted Backup (*.vcbak)|*.vcbak" };
        if (ofd.ShowDialog(this) != true) return;
        var pw = InputDialog.ShowPassword(this, "Decrypt Backup",
            "Enter the passphrase used when creating this backup.", "Import");
        if (string.IsNullOrEmpty(pw)) return;
        try
        {
            int count = _store.ImportEncryptedBackup(ofd.FileName, pw);
            RefreshStats();
            FooterNotice.Text = $"Imported {count} new clip{(count == 1 ? "" : "s")}.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Import failed (check passphrase): {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void WipeVault_Click(object sender, RoutedEventArgs e)
    {
        if (!_store.IsUnlocked) return;
        if (MessageBox.Show(this, "Permanently delete ALL encrypted clipboard history, images, and pinned items?",
                "Wipe Entire Vault", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
        {
            _store.WipeAllData();
            RefreshStats();
            FooterNotice.Text = "Vault wiped cleanly.";
        }
    }

    private void TestSound_Click(object sender, RoutedEventArgs e)
    {
        SoundService.PlayCaptured();
        Task.Delay(170).ContinueWith(_ => Dispatcher.BeginInvoke(SoundService.PlayRestored));
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    private static void SelectComboByTag(ComboBox combo, string tag)
    {
        foreach (var item in combo.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private static string? GetComboTag(ComboBox combo) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag?.ToString();
}
