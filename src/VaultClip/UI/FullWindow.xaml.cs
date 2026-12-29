using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using VaultClip.Models;
using VaultClip.Native;
using VaultClip.Services;
using VaultClip.Storage;
using VaultClip.Themes;

namespace VaultClip.UI;

public partial class FullWindow : Window
{
    private sealed class FileEntryVm
    {
        public string Name { get; init; } = string.Empty;
        public string FullPath { get; init; } = string.Empty;
        public string SizeText { get; init; } = string.Empty;
    }

    private sealed class FolderOption
    {
        public string? Id { get; init; }
        public string Name { get; init; } = string.Empty;
        public override string ToString() => Name;
    }

    private readonly VaultStore _store;
    private readonly ClipboardService _clipboard;
    private readonly Action _openSettings;
    private readonly ObservableCollection<ClipCardViewModel> _items = new();

    private string _activeFilter = "All";
    private string? _activeFolderId;
    private string _sortMode = "Newest";
    private ClipItem? _selectedItem;
    private string _loadedOriginalText = string.Empty;
    private bool _suppressFolderChange;
    private bool _suppressTextDirty;
    private bool _allowClose;
    private IntPtr _lastExternalHwnd;

    public FullWindow(VaultStore store, ClipboardService clipboard, Action openSettings)
    {
        InitializeComponent();
        _store = store;
        _clipboard = clipboard;
        _openSettings = openSettings;

        ClipList.ItemsSource = _items;
        Width = Math.Clamp(_store.Settings.FullWindowWidth, MinWidth, 2400);
        Height = Math.Clamp(_store.Settings.FullWindowHeight, MinHeight, 1600);

        _store.VaultChanged += OnVaultChanged;
        _clipboard.PausedChanged += OnPausedChanged;

        SourceInitialized += (_, _) => Win32.ApplyModernWindowFrame(this, ThemeManager.IsDark, roundCorners: true);
        StateChanged += (_, _) => MaxBtn.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }

    public void ShowStudio(IntPtr externalHwnd = default)
    {
        if (externalHwnd != IntPtr.Zero) _lastExternalHwnd = externalHwnd;
        Win32.ApplyModernWindowFrame(this, ThemeManager.IsDark, roundCorners: true);
        UpdateUiState();
        RefreshFolders();
        RefreshList();

        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    public void AllowShutdownClose() => _allowClose = true;

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        _store.Settings.FullWindowWidth = Width;
        _store.Settings.FullWindowHeight = Height;
        _store.SaveSettings(_store.Settings);

        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            FullImageView.Source = null;
            foreach (var vm in _items) vm.ReleaseThumbnail();
            _store.ClearMemoryCaches();
            Task.Run(async () =>
            {
                await Task.Delay(250);
                Win32.TrimProcessMemory();
            });
        }
    }

    private void UpdateUiState()
    {
        bool paused = _clipboard.IsPaused;
        TitleStateText.Text = !_store.IsUnlocked ? "Locked" : (paused ? "Capture Paused" : "AES-256-GCM · Local");
        PauseToggleText.Text = paused ? "Resume" : "Pause";
        SidebarLockBtn.Visibility = _store.RequiresPassphrase && _store.IsUnlocked ? Visibility.Visible : Visibility.Collapsed;

        if (!_store.IsUnlocked)
        {
            LockedPane.Visibility = Visibility.Visible;
            InspectorPane.Visibility = Visibility.Collapsed;
            EmptyInspector.Visibility = Visibility.Collapsed;
        }
        else
        {
            LockedPane.Visibility = Visibility.Collapsed;
        }
    }

    private void RefreshFolders()
    {
        FoldersNavPanel.Children.Clear();
        var options = new List<FolderOption> { new() { Id = null, Name = "No Folder" } };

        if (_store.IsUnlocked)
        {
            var all = _store.GetItemsSnapshot();
            foreach (var folder in _store.GetFoldersSnapshot())
            {
                options.Add(new FolderOption { Id = folder.Id, Name = folder.Name });

                var rb = new RadioButton
                {
                    GroupName = "Nav",
                    Tag = "FOLDER:" + folder.Id,
                    Style = (Style)FindResource("NavItem"),
                    IsChecked = _activeFolderId == folder.Id
                };

                var grid = new Grid();
                var left = new StackPanel { Orientation = Orientation.Horizontal };
                Brush dotBrush = Brushes.CornflowerBlue;
                try { dotBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(folder.ColorHex)); } catch { }
                left.Children.Add(new Border
                {
                    Width = 8, Height = 8, CornerRadius = new CornerRadius(4),
                    Background = dotBrush, Margin = new Thickness(2, 0, 10, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
                left.Children.Add(new TextBlock { Text = folder.Name, VerticalAlignment = VerticalAlignment.Center });
                grid.Children.Add(left);

                int count = all.Count(i => i.FolderId == folder.Id);
                grid.Children.Add(new TextBlock
                {
                    Text = count.ToString(), FontSize = 11,
                    Foreground = (Brush)FindResource("TextMuted"),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                });

                rb.Content = grid;
                rb.Checked += Nav_Checked;

                var ctx = new ContextMenu();
                var delItem = new MenuItem { Header = "Delete Folder" };
                delItem.Click += (_, _) =>
                {
                    if (_activeFolderId == folder.Id) { _activeFolderId = null; _activeFilter = "All"; }
                    _store.DeleteFolder(folder.Id);
                };
                ctx.Items.Add(delItem);
                rb.ContextMenu = ctx;
                FoldersNavPanel.Children.Add(rb);
            }
        }

        _suppressFolderChange = true;
        FolderAssignCombo.ItemsSource = options;
        _suppressFolderChange = false;
    }

    private void RefreshList()
    {
        var previousSelectedId = _selectedItem?.Id;

        foreach (var vm in _items) vm.ReleaseThumbnail();
        _items.Clear();

        if (!_store.IsUnlocked)
        {
            ListSummaryText.Text = "Vault locked";
            return;
        }

        var all = _store.GetItemsSnapshot();
        CountAll.Text = all.Count.ToString();
        CountPinned.Text = all.Count(i => i.IsPinned).ToString();
        CountText.Text = all.Count(i => i.Kind is ClipKind.Text or ClipKind.RichText).ToString();
        CountLink.Text = all.Count(i => i.Kind == ClipKind.Link).ToString();
        CountCode.Text = all.Count(i => i.Kind == ClipKind.Code).ToString();
        CountColor.Text = all.Count(i => i.Kind == ClipKind.Color).ToString();
        CountImage.Text = all.Count(i => i.Kind == ClipKind.Image).ToString();
        CountFiles.Text = all.Count(i => i.Kind == ClipKind.Files).ToString();
        CountSensitive.Text = all.Count(i => i.IsSensitive).ToString();

        var filtered = all.Where(item =>
        {
            if (_activeFolderId != null) return item.FolderId == _activeFolderId;
            return _activeFilter switch
            {
                "Pinned" => item.IsPinned,
                "Text" => item.Kind is ClipKind.Text or ClipKind.RichText,
                "Link" => item.Kind == ClipKind.Link,
                "Code" => item.Kind == ClipKind.Code,
                "Color" => item.Kind == ClipKind.Color,
                "Image" => item.Kind == ClipKind.Image,
                "Files" => item.Kind == ClipKind.Files,
                "Sensitive" => item.IsSensitive,
                _ => true
            };
        });

        var q = SearchBox.Text.Trim();
        if (!string.IsNullOrEmpty(q))
        {
            filtered = filtered.Where(item =>
                item.Preview.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.SourceApp.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.KindLabel.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase)));
        }

        filtered = _sortMode switch
        {
            "MostUsed" => filtered.OrderByDescending(i => i.UseCount).ThenByDescending(i => i.LastUsedUtcTicks),
            "Largest" => filtered.OrderByDescending(i => i.RawByteSize),
            "Oldest" => filtered.OrderBy(i => i.LastUsedUtcTicks),
            _ => filtered.OrderByDescending(i => i.LastUsedUtcTicks)
        };

        var list = filtered.ToList();
        for (int i = 0; i < list.Count; i++)
            _items.Add(new ClipCardViewModel(list[i], _store, i));

        var stats = _store.GetStats();
        ListSummaryText.Text = $"{list.Count:N0} shown · {ClipItem.FormatBytes(stats.DiskUsedBytes)} encrypted on disk";

        if (previousSelectedId != null)
        {
            var match = _items.FirstOrDefault(v => v.Id == previousSelectedId);
            if (match != null) { ClipList.SelectedItem = match; return; }
        }

        if (_items.Count > 0) ClipList.SelectedIndex = 0;
        else ShowInspector(null, revealSecret: false);
    }

    private void ShowInspector(ClipItem? item, bool revealSecret)
    {
        _selectedItem = item;
        FullImageView.Source = null;

        if (!_store.IsUnlocked)
        {
            InspectorPane.Visibility = Visibility.Collapsed;
            EmptyInspector.Visibility = Visibility.Collapsed;
            LockedPane.Visibility = Visibility.Visible;
            return;
        }

        if (item == null)
        {
            InspectorPane.Visibility = Visibility.Collapsed;
            EmptyInspector.Visibility = Visibility.Visible;
            return;
        }

        EmptyInspector.Visibility = Visibility.Collapsed;
        InspectorPane.Visibility = Visibility.Visible;

        InspHeadingText.Text = $"{item.KindLabel} · {(string.IsNullOrEmpty(item.SourceApp) ? "Unknown" : item.SourceApp)}";
        InspMetaSubText.Text = $"{item.LastUsedUtc.ToLocalTime():MMM d · HH:mm}  ·  Formats: {string.Join(", ", item.Formats)}";
        InspPinBtn.Content = item.IsPinned ? "Unpin" : "Pin";

        _suppressFolderChange = true;
        var opts = FolderAssignCombo.ItemsSource as List<FolderOption>;
        FolderAssignCombo.SelectedItem = opts?.FirstOrDefault(o => o.Id == item.FolderId) ?? opts?.FirstOrDefault();
        _suppressFolderChange = false;

        TagsBox.Text = string.Join(", ", item.Tags);
        var loc = item.StorageKind == ClipStorageKind.Pack ? $"pack-{item.PackIndex:D4}.vcp" : $"blobs/{item.Id[..2]}/{item.Id[..8]}….vcb";
        CryptoMetaText.Text = $"SHA {item.ShortHash} · {loc}";
        SizeMetaText.Text = $"Raw {ClipItem.FormatBytes(item.RawByteSize)} · Encrypted {ClipItem.FormatBytes(item.EncryptedByteSize)} · Used {item.UseCount}×";

        SensitiveVeil.Visibility = Visibility.Collapsed;
        TextPreviewPane.Visibility = Visibility.Collapsed;
        ColorPreviewPane.Visibility = Visibility.Collapsed;
        ImagePreviewPane.Visibility = Visibility.Collapsed;
        FilesPreviewPane.Visibility = Visibility.Collapsed;
        SaveEditBtn.Visibility = Visibility.Collapsed;
        OpenLinkBtn.Visibility = Visibility.Collapsed;
        FormatJsonBtn.Visibility = Visibility.Collapsed;

        if (item.IsSensitive && _store.Settings.MaskSensitiveClips && !revealSecret)
        {
            SensitiveVeil.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            using var payload = _store.LoadPayload(item);

            if (item.Kind == ClipKind.Files && payload.Files != null)
            {
                FilesPreviewPane.Visibility = Visibility.Visible;
                FilesListView.ItemsSource = payload.Files.Select(p =>
                {
                    string sizeText = "Missing";
                    try
                    {
                        if (File.Exists(p)) sizeText = ClipItem.FormatBytes(new FileInfo(p).Length);
                        else if (Directory.Exists(p)) sizeText = "Folder";
                    }
                    catch { sizeText = ""; }
                    return new FileEntryVm { Name = Path.GetFileName(p) is { Length: > 0 } n ? n : p, FullPath = p, SizeText = sizeText };
                }).ToList();
            }
            else if (item.Kind == ClipKind.Image && payload.ImagePng != null)
            {
                ImagePreviewPane.Visibility = Visibility.Visible;
                using var ms = new MemoryStream(payload.ImagePng, writable: false);
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.StreamSource = ms;
                bi.EndInit();
                bi.Freeze();
                FullImageView.Source = bi;
                ImageMetaLabel.Text = $"{bi.PixelWidth} × {bi.PixelHeight} px · PNG {ClipItem.FormatBytes(payload.ImagePng.Length)}";
            }
            else if (item.Kind == ClipKind.Color && !string.IsNullOrEmpty(item.ColorHex))
            {
                ColorPreviewPane.Visibility = Visibility.Visible;
                var c = (Color)ColorConverter.ConvertFromString(item.ColorHex);
                LargeSwatch.Background = new SolidColorBrush(c);
                CopyHexBtn.Content = item.ColorHex;
                CopyRgbBtn.Content = $"rgb({c.R}, {c.G}, {c.B})";
                CopyHslBtn.Content = FormatHsl(c);
            }
            else
            {
                TextPreviewPane.Visibility = Visibility.Visible;
                var txt = payload.Text ?? payload.Html ?? payload.Rtf ?? string.Empty;
                _suppressTextDirty = true;
                TextEditor.FontFamily = item.Kind == ClipKind.Code
                    ? (FontFamily)FindResource("MonoFont")
                    : (FontFamily)FindResource("UiFont");
                TextEditor.Text = txt;
                _loadedOriginalText = txt;
                _suppressTextDirty = false;

                int words = txt.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
                TextStatsLabel.Text = $"{txt.Length:N0} chars · {words:N0} words · {ContentClassifier.CountLines(txt):N0} lines";

                if (item.Kind == ClipKind.Link) OpenLinkBtn.Visibility = Visibility.Visible;
                var trimmed = txt.Trim();
                if ((trimmed.StartsWith('{') && trimmed.EndsWith('}')) || (trimmed.StartsWith('[') && trimmed.EndsWith(']')))
                    FormatJsonBtn.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            TextPreviewPane.Visibility = Visibility.Visible;
            TextEditor.Text = $"Could not decrypt clip: {ex.Message}";
        }
    }

    private static string FormatHsl(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double h = 0, s = 0, l = (max + min) / 2.0;
        if (Math.Abs(max - min) > 0.0001)
        {
            double d = max - min;
            s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
            if (Math.Abs(max - r) < 0.0001) h = (g - b) / d + (g < b ? 6 : 0);
            else if (Math.Abs(max - g) < 0.0001) h = (b - r) / d + 2;
            else h = (r - g) / d + 4;
            h /= 6.0;
        }
        return $"hsl({Math.Round(h * 360)}, {Math.Round(s * 100)}%, {Math.Round(l * 100)}%)";
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        if (sender is RadioButton rb && rb.Tag is string tag)
        {
            if (tag.StartsWith("FOLDER:", StringComparison.Ordinal))
            {
                _activeFolderId = tag["FOLDER:".Length..];
                _activeFilter = "All";
            }
            else
            {
                _activeFolderId = null;
                _activeFilter = tag;
            }
            RefreshList();
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool empty = string.IsNullOrEmpty(SearchBox.Text);
        SearchPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ClearSearchBtn.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        RefreshList();
    }

    private void ClearSearchBtn_Click(object sender, RoutedEventArgs e) { SearchBox.Clear(); SearchBox.Focus(); }

    private void SortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if (SortCombo.SelectedItem is ComboBoxItem cbi && cbi.Tag is string mode)
        {
            _sortMode = mode;
            RefreshList();
        }
    }

    private void ClipList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        MergeBtn.Visibility = ClipList.SelectedItems.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;
        if (ClipList.SelectedItem is ClipCardViewModel vm) ShowInspector(vm.Item, revealSecret: false);
        else ShowInspector(null, revealSecret: false);
    }

    private void TextEditor_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressTextDirty || _selectedItem == null) return;
        SaveEditBtn.Visibility = TextEditor.Text != _loadedOriginalText ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SaveEditBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedItem == null) return;
        _store.UpdateTextContent(_selectedItem, TextEditor.Text);
        _loadedOriginalText = TextEditor.Text;
        SaveEditBtn.Visibility = Visibility.Collapsed;
    }

    private void RevealBtn_Click(object sender, RoutedEventArgs e) { if (_selectedItem != null) ShowInspector(_selectedItem, revealSecret: true); }

    private void OpenLinkBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(TextEditor.Text))
            SystemIntegrationService.OpenUrl(TextEditor.Text.Trim());
    }

    private void FormatJsonBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(TextEditor.Text);
            TextEditor.Text = JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true });
        }
        catch { }
    }

    private void CopyColorChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Content is string text)
            _clipboard.SetRawTextToClipboard(text);
    }

    private void SaveImageBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedItem == null) return;
        var sfd = new SaveFileDialog { Filter = "PNG Image (*.png)|*.png", FileName = $"vaultclip-{_selectedItem.Id[..8]}.png" };
        if (sfd.ShowDialog(this) == true)
        {
            using var payload = _store.LoadPayload(_selectedItem);
            if (payload.ImagePng != null) File.WriteAllBytes(sfd.FileName, payload.ImagePng);
        }
    }

    private void OpenFileLocationBtn_Click(object sender, RoutedEventArgs e)
    {
        if (FilesListView.SelectedItem is FileEntryVm f) SystemIntegrationService.RevealFileInExplorer(f.FullPath);
        else if (FilesListView.Items.Count > 0 && FilesListView.Items[0] is FileEntryVm first)
            SystemIntegrationService.RevealFileInExplorer(first.FullPath);
    }

    private void InspPinBtn_Click(object sender, RoutedEventArgs e) { if (_selectedItem != null) _store.SetPinned(_selectedItem.Id, !_selectedItem.IsPinned); }

    private void InspCopyBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedItem != null) { _clipboard.RestoreClipToClipboard(_selectedItem, plainTextOnly: false); _store.RecordUse(_selectedItem); }
    }

    private void CopyPlainBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedItem != null) { _clipboard.RestoreClipToClipboard(_selectedItem, plainTextOnly: true); _store.RecordUse(_selectedItem); }
    }

    private async void InspPasteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedItem == null) return;
        var item = _selectedItem;
        Hide();
        await _clipboard.PasteToWindowAsync(item, _lastExternalHwnd, plainTextOnly: false, autoPaste: true);
    }

    private void InspDeleteBtn_Click(object sender, RoutedEventArgs e)
    {
        var ids = ClipList.SelectedItems.OfType<ClipCardViewModel>().Select(v => v.Id).ToList();
        if (ids.Count == 0 && _selectedItem != null) ids.Add(_selectedItem.Id);
        if (ids.Count > 0) _store.DeleteItems(ids);
    }

    private void MergeBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = ClipList.SelectedItems.OfType<ClipCardViewModel>().Select(v => v.Item).ToList();
        var texts = new List<string>();
        foreach (var item in selected)
        {
            using var payload = _store.LoadPayload(item);
            if (!string.IsNullOrEmpty(payload.Text)) texts.Add(payload.Text);
            else if (payload.Files != null) texts.Add(string.Join(Environment.NewLine, payload.Files));
        }
        if (texts.Count > 0) _clipboard.SetRawTextToClipboard(string.Join(Environment.NewLine + Environment.NewLine, texts));
    }

    private void ClearUnpinnedBtn_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Remove all unpinned clips and compact encrypted storage? Pinned clips will stay safe.",
                "Clear Unpinned Clips", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            _store.ClearUnpinned();
        }
    }

    private void FolderAssignCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressFolderChange || _selectedItem == null) return;
        if (FolderAssignCombo.SelectedItem is FolderOption opt) _store.SetFolder(_selectedItem.Id, opt.Id);
    }

    private void TagsBox_Commit(object sender, RoutedEventArgs e) => CommitTags();
    private void TagsBox_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { CommitTags(); e.Handled = true; } }

    private void CommitTags()
    {
        if (_selectedItem == null) return;
        var tags = TagsBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _store.SetTags(_selectedItem.Id, tags);
    }

    private void NewFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        var name = InputDialog.ShowText(this, "New Folder", "Organize clips into an encrypted folder.", "Create");
        if (string.IsNullOrWhiteSpace(name)) return;
        string[] palette = { "#5B8CFF", "#2DD4A0", "#F5B74C", "#A78BFA", "#FB7185", "#38BDF8" };
        var color = palette[_store.GetFoldersSnapshot().Count % palette.Length];
        _store.CreateFolder(name, color);
    }

    private void OpenVaultFolderBtn_Click(object sender, RoutedEventArgs e) => SystemIntegrationService.OpenFolderInExplorer(_store.VaultDirectory);
    private void PauseBtn_Click(object sender, RoutedEventArgs e) => _clipboard.IsPaused = !_clipboard.IsPaused;
    private void SettingsBtn_Click(object sender, RoutedEventArgs e) => _openSettings();

    private void LockBtn_Click(object sender, RoutedEventArgs e) { _store.Lock(); UpdateUiState(); RefreshFolders(); RefreshList(); }
    private void UnlockBtn_Click(object sender, RoutedEventArgs e) => TryUnlock();
    private void UnlockPassBox_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) TryUnlock(); }

    private void TryUnlock()
    {
        if (_store.TryUnlockWithPassphrase(UnlockPassBox.Password))
        {
            UnlockPassBox.Clear(); UnlockErrorText.Visibility = Visibility.Collapsed;
            UpdateUiState(); RefreshFolders(); RefreshList();
        }
        else { UnlockErrorText.Visibility = Visibility.Visible; UnlockPassBox.SelectAll(); }
    }

    private void MinBtn_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaxBtn_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    private void OnVaultChanged() => Dispatcher.BeginInvoke(() => { if (IsVisible) { UpdateUiState(); RefreshFolders(); RefreshList(); } });
    private void OnPausedChanged(bool _) => Dispatcher.BeginInvoke(UpdateUiState);

    protected override void OnClosed(EventArgs e)
    {
        _store.VaultChanged -= OnVaultChanged;
        _clipboard.PausedChanged -= OnPausedChanged;
        base.OnClosed(e);
    }
}
