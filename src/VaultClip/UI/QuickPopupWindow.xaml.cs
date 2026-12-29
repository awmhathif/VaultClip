using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using VaultClip.Models;
using VaultClip.Native;
using VaultClip.Services;
using VaultClip.Storage;

namespace VaultClip.UI;

public partial class QuickPopupWindow : Window
{
    private readonly VaultStore _store;
    private readonly ClipboardService _clipboard;
    private readonly Action _openFullWindow;
    private readonly Action _openSettings;
    private readonly ObservableCollection<ClipCardViewModel> _items = new();

    private IntPtr _previousForegroundHwnd;
    private string _activeFilter = "All";
    private bool _suppressDeactivate;
    private bool _actionButtonClicked;

    public QuickPopupWindow(
        VaultStore store,
        ClipboardService clipboard,
        Action openFullWindow,
        Action openSettings)
    {
        InitializeComponent();
        _store = store;
        _clipboard = clipboard;
        _openFullWindow = openFullWindow;
        _openSettings = openSettings;

        ClipList.ItemsSource = _items;
        _store.VaultChanged += OnVaultChanged;
        _clipboard.PausedChanged += OnPausedChanged;
    }

    public void ToggleNearCursor(IntPtr previousFgHwnd)
    {
        if (IsVisible)
        {
            HidePopup();
            return;
        }
        ShowPopup(previousFgHwnd);
    }

    public void ShowPopup(IntPtr previousFgHwnd)
    {
        _previousForegroundHwnd = previousFgHwnd;
        SearchBox.Text = string.Empty;
        SearchPlaceholder.Visibility = Visibility.Visible;
        ClearSearchBtn.Visibility = Visibility.Collapsed;

        UpdatePauseAndLockUi();
        RefreshList();
        PositionPopup();

        Show();
        Activate();
        Win32.ForceForeground(new System.Windows.Interop.WindowInteropHelper(this).Handle);

        Dispatcher.BeginInvoke(() =>
        {
            if (!_store.IsUnlocked)
            {
                UnlockPassBox.Focus();
            }
            else
            {
                SearchBox.Focus();
                if (_items.Count > 0 && ClipList.SelectedIndex < 0)
                    ClipList.SelectedIndex = 0;
            }
        });
    }

    public void HidePopup()
    {
        if (!IsVisible) return;
        Hide();

        foreach (var vm in _items)
            vm.ReleaseThumbnail();
        _store.ClearMemoryCaches();

        // Keep idle RAM razor-low when popup is dismissed
        Task.Run(async () =>
        {
            await Task.Delay(250);
            Win32.TrimProcessMemory();
        });
    }

    private void PositionPopup()
    {
        Win32.POINT anchor;
        var mode = _store.Settings.PopupPosition;

        if (mode == "Caret" && Win32.TryGetCaretScreenPoint(_previousForegroundHwnd, out var caretPt))
        {
            anchor = caretPt;
        }
        else
        {
            Win32.GetCursorPos(out anchor);
        }

        Win32.GetActiveMonitorWorkArea(anchor, out var work);

        // Convert screen physical pixels to WPF DIPs
        var dpi = VisualTreeHelper.GetDpi(this);
        double scaleX = dpi.DpiScaleX <= 0 ? 1.0 : dpi.DpiScaleX;
        double scaleY = dpi.DpiScaleY <= 0 ? 1.0 : dpi.DpiScaleY;

        double wL = work.Left / scaleX;
        double wT = work.Top / scaleY;
        double wR = work.Right / scaleX;
        double wB = work.Bottom / scaleY;

        double left, top;
        if (mode == "Center")
        {
            left = wL + (wR - wL - Width) / 2.0;
            top = wT + (wB - wT - Height) / 2.0;
        }
        else
        {
            left = anchor.X / scaleX - 18;
            top = anchor.Y / scaleY + 8;
        }

        // Clamp strictly inside work area
        if (left + Width > wR - 4) left = wR - Width - 4;
        if (left < wL + 4) left = wL + 4;
        if (top + Height > wB - 4) top = wB - Height - 4;
        if (top < wT + 4) top = wT + 4;

        Left = left;
        Top = top;
    }

    private void RefreshList()
    {
        foreach (var vm in _items)
            vm.ReleaseThumbnail();
        _items.Clear();

        if (!_store.IsUnlocked)
        {
            LockedOverlay.Visibility = Visibility.Visible;
            EmptyState.Visibility = Visibility.Collapsed;
            StatsText.Text = "Locked";
            return;
        }

        LockedOverlay.Visibility = Visibility.Collapsed;

        var query = SearchBox.Text.Trim();
        var all = _store.GetItemsSnapshot();
        var filtered = all.Where(MatchesFilter);

        if (!string.IsNullOrEmpty(query))
        {
            filtered = filtered.Where(item =>
                item.Preview.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.SourceApp.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.KindLabel.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.Tags.Any(t => t.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
                (item.ColorHex != null && item.ColorHex.Contains(query, StringComparison.OrdinalIgnoreCase)));
        }

        var ordered = filtered.ToList();
        for (int i = 0; i < ordered.Count; i++)
            _items.Add(new ClipCardViewModel(ordered[i], _store, i));

        EmptyState.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!string.IsNullOrEmpty(query))
        {
            EmptyTitle.Text = "No matching clips";
            EmptySubtitle.Text = $"Nothing matches \"{query}\".";
        }
        else if (_activeFilter != "All")
        {
            EmptyTitle.Text = $"No {_activeFilter.ToLowerInvariant()} clips";
            EmptySubtitle.Text = "Copy something matching this filter.";
        }
        else
        {
            EmptyTitle.Text = "No clips yet";
            EmptySubtitle.Text = "Copy text, code, links, images, or files. Stored encrypted locally.";
        }

        if (_items.Count > 0)
            ClipList.SelectedIndex = 0;

        long totalRaw = all.Sum(i => i.RawByteSize);
        StatsText.Text = $"{all.Count:N0} clip{(all.Count == 1 ? "" : "s")} · {ClipItem.FormatBytes(totalRaw)}";
    }

    private bool MatchesFilter(ClipItem item) => _activeFilter switch
    {
        "Pinned" => item.IsPinned,
        "Text" => item.Kind is ClipKind.Text or ClipKind.RichText,
        "Image" => item.Kind == ClipKind.Image,
        "Link" => item.Kind == ClipKind.Link,
        "Code" => item.Kind == ClipKind.Code,
        "Color" => item.Kind == ClipKind.Color,
        "Files" => item.Kind == ClipKind.Files,
        "Sensitive" => item.IsSensitive,
        _ => true
    };

    private void UpdatePauseAndLockUi()
    {
        bool paused = _clipboard.IsPaused;
        StateLabel.Text = !_store.IsUnlocked ? "Locked" : (paused ? "Paused" : "Encrypted");
        PauseBtn.Content = paused ? "\uE768" : "\uE769";
        PauseBtn.ToolTip = paused ? "Resume capture" : "Pause capture";
        LockBtn.Visibility = _store.RequiresPassphrase && _store.IsUnlocked ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task PasteSelectedAsync(ClipItem item, bool plainTextOnly)
    {
        var target = _previousForegroundHwnd;
        HidePopup();
        await _clipboard.PasteToWindowAsync(item, target, plainTextOnly, _store.Settings.AutoPaste);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            HidePopup();
            e.Handled = true;
            return;
        }

        if (!_store.IsUnlocked) return;

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;

        if (e.Key == Key.Down)
        {
            if (_items.Count > 0)
            {
                int next = Math.Min(_items.Count - 1, ClipList.SelectedIndex + 1);
                ClipList.SelectedIndex = next;
                ClipList.ScrollIntoView(ClipList.SelectedItem);
            }
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            if (_items.Count > 0)
            {
                int prev = Math.Max(0, ClipList.SelectedIndex - 1);
                ClipList.SelectedIndex = prev;
                ClipList.ScrollIntoView(ClipList.SelectedItem);
            }
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            if (ctrl)
            {
                HidePopup();
                _openFullWindow();
                e.Handled = true;
            }
            else if (ClipList.SelectedItem is ClipCardViewModel vm)
            {
                _ = PasteSelectedAsync(vm.Item, plainTextOnly: shift);
                e.Handled = true;
            }
        }
        else if (e.Key == Key.P && ctrl)
        {
            if (ClipList.SelectedItem is ClipCardViewModel vm)
                _store.SetPinned(vm.Id, !vm.IsPinned);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && !SearchBox.IsFocused)
        {
            if (ClipList.SelectedItem is ClipCardViewModel vm)
                _store.DeleteItems(new[] { vm.Id });
            e.Handled = true;
        }
        else if (e.Key == Key.F && ctrl)
        {
            HidePopup();
            _openFullWindow();
            e.Handled = true;
        }
        else if ((ctrl || alt) && e.Key >= Key.D1 && e.Key <= Key.D9)
        {
            int idx = e.Key - Key.D1;
            if (idx < _items.Count)
                _ = PasteSelectedAsync(_items[idx].Item, plainTextOnly: shift);
            e.Handled = true;
        }
        else if (e.Key == Key.Tab)
        {
            CycleFilter(shift ? -1 : 1);
            e.Handled = true;
        }
    }

    private void CycleFilter(int delta)
    {
        var pills = FilterBar.Children.OfType<RadioButton>().ToList();
        int cur = pills.FindIndex(r => r.IsChecked == true);
        if (cur < 0) cur = 0;
        int next = (cur + delta + pills.Count) % pills.Count;
        pills[next].IsChecked = true;
    }

    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (_suppressDeactivate) return;
        HidePopup();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool empty = string.IsNullOrEmpty(SearchBox.Text);
        SearchPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ClearSearchBtn.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        RefreshList();
    }

    private void ClearSearchBtn_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

    private void Filter_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        if (sender is RadioButton rb && rb.Tag is string tag)
        {
            _activeFilter = tag;
            RefreshList();
        }
    }

    private void ClipList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_actionButtonClicked)
        {
            _actionButtonClicked = false;
            return;
        }

        // Single click pastes cleanly when clicking directly on an item card (not scrollbar)
        var dep = e.OriginalSource as DependencyObject;
        if (dep == null) return;
        if (FindAncestor<Button>(dep) != null) return;

        var itemContainer = FindAncestor<ListBoxItem>(dep);
        if (itemContainer?.DataContext is ClipCardViewModel vm)
        {
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            _ = PasteSelectedAsync(vm.Item, plainTextOnly: shift);
        }
    }

    private void ClipList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ClipList.SelectedItem is ClipCardViewModel vm)
            _ = PasteSelectedAsync(vm.Item, plainTextOnly: false);
    }

    private void CardPin_Click(object sender, RoutedEventArgs e)
    {
        _actionButtonClicked = true;
        e.Handled = true;
        if (sender is Button btn && btn.Tag is string id)
        {
            var vm = _items.FirstOrDefault(i => i.Id == id);
            if (vm != null) _store.SetPinned(id, !vm.IsPinned);
        }
    }

    private void CardPlainPaste_Click(object sender, RoutedEventArgs e)
    {
        _actionButtonClicked = true;
        e.Handled = true;
        if (sender is Button btn && btn.Tag is string id)
        {
            var vm = _items.FirstOrDefault(i => i.Id == id);
            if (vm != null) _ = PasteSelectedAsync(vm.Item, plainTextOnly: true);
        }
    }

    private void CardDelete_Click(object sender, RoutedEventArgs e)
    {
        _actionButtonClicked = true;
        e.Handled = true;
        if (sender is Button btn && btn.Tag is string id)
            _store.DeleteItems(new[] { id });
    }

    private void PauseBtn_Click(object sender, RoutedEventArgs e) => _clipboard.IsPaused = !_clipboard.IsPaused;

    private void LockBtn_Click(object sender, RoutedEventArgs e)
    {
        _store.Lock();
        UpdatePauseAndLockUi();
        RefreshList();
    }

    private void ExpandBtn_Click(object sender, RoutedEventArgs e)
    {
        _suppressDeactivate = true;
        HidePopup();
        _suppressDeactivate = false;
        _openFullWindow();
    }

    private void SettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        _suppressDeactivate = true;
        HidePopup();
        _suppressDeactivate = false;
        _openSettings();
    }

    private void UnlockBtn_Click(object sender, RoutedEventArgs e) => TryUnlock();

    private void UnlockPassBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) TryUnlock();
    }

    private void TryUnlock()
    {
        var pw = UnlockPassBox.Password;
        if (_store.TryUnlockWithPassphrase(pw))
        {
            UnlockPassBox.Clear();
            UnlockErrorText.Visibility = Visibility.Collapsed;
            UpdatePauseAndLockUi();
            RefreshList();
            SearchBox.Focus();
        }
        else
        {
            UnlockErrorText.Visibility = Visibility.Visible;
            UnlockPassBox.SelectAll();
        }
    }

    private void OnVaultChanged()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (IsVisible)
            {
                UpdatePauseAndLockUi();
                RefreshList();
            }
        });
    }

    private void OnPausedChanged(bool _)
    {
        Dispatcher.BeginInvoke(UpdatePauseAndLockUi);
    }

    private static T? FindAncestor<T>(DependencyObject current) where T : DependencyObject
    {
        while (current != null)
        {
            if (current is T match) return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    protected override void OnClosed(EventArgs e)
    {
        _store.VaultChanged -= OnVaultChanged;
        _clipboard.PausedChanged -= OnPausedChanged;
        base.OnClosed(e);
    }
}
