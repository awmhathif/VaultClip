using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VaultClip.Models;
using VaultClip.Storage;

namespace VaultClip.UI;

public sealed class ClipCardViewModel : INotifyPropertyChanged
{
    private readonly VaultStore _store;
    private BitmapSource? _thumbnail;
    private bool _thumbLoaded;
    private string _indexLabel;

    public ClipItem Item { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ClipCardViewModel(ClipItem item, VaultStore store, int index)
    {
        Item = item;
        _store = store;
        _indexLabel = index >= 0 ? (index + 1).ToString("D2") : "—";
    }

    public string Id => Item.Id;
    public string IndexLabel
    {
        get => _indexLabel;
        set { if (_indexLabel != value) { _indexLabel = value; OnPropertyChanged(); } }
    }

    public string SingleLinePreview => string.IsNullOrWhiteSpace(Item.Preview)
        ? Item.KindLabel
        : Item.Preview.Replace(" ↵ ", "  ").Trim();

    public string Preview => SingleLinePreview;
    public bool IsPinned => Item.IsPinned;
    public bool IsSensitive => Item.IsSensitive;
    public bool IsCode => Item.Kind == ClipKind.Code;
    public bool IsImage => Item.Kind == ClipKind.Image && Item.HasThumbnail;
    public bool IsColor => Item.Kind == ClipKind.Color && !string.IsNullOrEmpty(Item.ColorHex);

    public string TypeCode => Item.IsSensitive
        ? "SEC"
        : Item.Kind switch
        {
            ClipKind.Link => "LINK",
            ClipKind.Code => "CODE",
            ClipKind.Color => "CLR",
            ClipKind.Image => "IMG",
            ClipKind.Files => "FILE",
            ClipKind.RichText => "RICH",
            ClipKind.Custom => "DATA",
            _ => "TXT"
        };

    public string MetaLine
    {
        get
        {
            var parts = new List<string>(4);
            if (!string.IsNullOrWhiteSpace(Item.SourceApp)) parts.Add(Item.SourceApp);
            parts.Add(Item.RelativeTime);
            if (Item.Kind == ClipKind.Image && Item.ImageWidth > 0)
                parts.Add($"{Item.ImageWidth}×{Item.ImageHeight}");
            else if (Item.Kind == ClipKind.Files)
                parts.Add($"{Item.FileCount} file{(Item.FileCount == 1 ? "" : "s")}");
            else
                parts.Add(Item.FormattedSize);
            if (Item.IsPinned) parts.Add("PIN");
            return string.Join(" · ", parts);
        }
    }

    public Brush ColorSwatchBrush
    {
        get
        {
            if (string.IsNullOrEmpty(Item.ColorHex)) return Brushes.Transparent;
            try
            {
                var c = (Color)ColorConverter.ConvertFromString(Item.ColorHex);
                var b = new SolidColorBrush(c);
                b.Freeze();
                return b;
            }
            catch
            {
                return Brushes.Transparent;
            }
        }
    }

    public BitmapSource? Thumbnail
    {
        get
        {
            if (!_thumbLoaded && Item.HasThumbnail)
            {
                _thumbLoaded = true;
                try
                {
                    var bytes = _store.LoadThumbnailBytes(Item);
                    if (bytes != null && bytes.Length > 0)
                    {
                        using var ms = new MemoryStream(bytes, writable: false);
                        var bi = new BitmapImage();
                        bi.BeginInit();
                        bi.CacheOption = BitmapCacheOption.OnLoad;
                        bi.StreamSource = ms;
                        bi.EndInit();
                        bi.Freeze();
                        _thumbnail = bi;
                    }
                }
                catch
                {
                    _thumbnail = null;
                }
            }
            return _thumbnail;
        }
    }

    public void ReleaseThumbnail()
    {
        _thumbnail = null;
        _thumbLoaded = false;
    }

    public void RefreshMeta()
    {
        OnPropertyChanged(nameof(IsPinned));
        OnPropertyChanged(nameof(Preview));
        OnPropertyChanged(nameof(SingleLinePreview));
        OnPropertyChanged(nameof(MetaLine));
    }

    private void OnPropertyChanged([CallerMemberName] string? prop = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
}
