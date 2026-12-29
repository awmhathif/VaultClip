using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VaultClip.Models;
using VaultClip.Native;
using VaultClip.Storage;

namespace VaultClip.Services;

public sealed class ClipboardService : IDisposable
{
    private const string InternalIgnoreFormatName = "VaultClip.InternalIgnore";
    private static readonly HashSet<string> SkippedExtraFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        InternalIgnoreFormatName,
        "ExcludeClipboardContentFromMonitorProcessing",
        "CanIncludeInClipboardHistory",
        "CanUploadToCloudClipboard",
        "ClipboardHistoryItemId",
        "DataObject",
        "Ole Private Data",
        "Object Descriptor",
        "Link Source Descriptor",
        "Link Source",
        "Embed Source",
        "Embedded Object",
        "UniformResourceLocatorW",
        "UniformResourceLocator",
        "Preferred DropEffect",
        "Logical Performed DropEffect",
        "Performed DropEffect",
        "Shell IDList Array",
        "Shell Object Offsets",
        "FileName",
        "FileNameW",
        "FileContents",
        "FileGroupDescriptor",
        "FileGroupDescriptorW",
        "System.Drawing.Bitmap",
        "DeviceIndependentBitmap",
        "Format17",
        "Bitmap",
        "EnhancedMetafile",
        "MetaFilePict",
        "HTML Format",
        "Rich Text Format",
        "PNG",
        "PNG+Office Art",
        "text/html",
        "text/plain",
        "UnicodeText",
        "Text",
        "OEMText",
        "Locale"
    };

    private readonly VaultStore _store;
    private readonly HwndSource _hwndSource;
    private readonly DispatcherTimer _debounceTimer;
    private readonly uint _internalIgnoreFormatId;
    private readonly uint _excludeMonitorFormatId;
    private readonly uint _canIncludeHistoryFormatId;
    private readonly uint _pngFormatId;
    private readonly uint _htmlFormatId;
    private readonly uint _rtfFormatId;
    private readonly uint _preferredDropEffectId;

    private uint _lastSequenceNumber;
    private uint _suppressSequenceNumber;
    private DateTime _suppressUntilUtc = DateTime.MinValue;
    private bool _isPaused;
    private bool _disposed;

    public bool IsPaused
    {
        get => _isPaused;
        set
        {
            _isPaused = value;
            PausedChanged?.Invoke(value);
        }
    }

    public event Action<bool>? PausedChanged;
    public event Action<ClipItem>? ClipCaptured;

    public ClipboardService(VaultStore store, Dispatcher dispatcher)
    {
        _store = store;

        _internalIgnoreFormatId = Win32.RegisterClipboardFormat(InternalIgnoreFormatName);
        _excludeMonitorFormatId = Win32.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
        _canIncludeHistoryFormatId = Win32.RegisterClipboardFormat("CanIncludeInClipboardHistory");
        _pngFormatId = Win32.RegisterClipboardFormat("PNG");
        _htmlFormatId = Win32.RegisterClipboardFormat("HTML Format");
        _rtfFormatId = Win32.RegisterClipboardFormat("Rich Text Format");
        _preferredDropEffectId = Win32.RegisterClipboardFormat("Preferred DropEffect");

        var parameters = new HwndSourceParameters("VaultClipClipboardSink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);

        _debounceTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(55)
        };
        _debounceTimer.Tick += (_, _) =>
        {
            _debounceTimer.Stop();
            CaptureCurrentClipboard();
        };

        _lastSequenceNumber = Win32.GetClipboardSequenceNumber();
        Win32.AddClipboardFormatListener(_hwndSource.Handle);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32.WM_CLIPBOARDUPDATE)
        {
            _debounceTimer.Stop();
            _debounceTimer.Start();
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void CaptureCurrentClipboard()
    {
        if (_disposed || _isPaused || !_store.IsUnlocked) return;

        uint seq = Win32.GetClipboardSequenceNumber();
        if (seq == _lastSequenceNumber) return;
        _lastSequenceNumber = seq;

        if (seq == _suppressSequenceNumber || DateTime.UtcNow < _suppressUntilUtc)
            return;

        // Identify source app
        var ownerHwnd = Win32.GetClipboardOwner();
        if (ownerHwnd == IntPtr.Zero) ownerHwnd = Win32.GetForegroundWindow();
        var (appName, exeName) = Win32.GetWindowProcessInfo(ownerHwnd);

        // Excluded apps check
        if (!string.IsNullOrEmpty(exeName) &&
            _store.Settings.ExcludedApps.Any(e => string.Equals(e.Trim(), exeName, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        // Ignore our own process
        if (string.Equals(exeName, "VaultClip.exe", StringComparison.OrdinalIgnoreCase))
            return;

        if (!TryOpenClipboardWithRetry(_hwndSource.Handle)) return;

        ClipPayload? payload = null;
        byte[]? thumbPng = null;
        var capturedFormats = new List<string>();
        int imgW = 0, imgH = 0;

        try
        {
            // Check internal ignore marker
            if (Win32.IsClipboardFormatAvailable(_internalIgnoreFormatId))
                return;

            // Check Windows privacy flags
            if (_store.Settings.RespectPrivacyFlags)
            {
                if (Win32.IsClipboardFormatAvailable(_excludeMonitorFormatId))
                    return;

                if (Win32.IsClipboardFormatAvailable(_canIncludeHistoryFormatId))
                {
                    var flagBytes = ReadFormatBytes(_canIncludeHistoryFormatId, 16);
                    if (flagBytes != null && flagBytes.Length >= 4 && BitConverter.ToInt32(flagBytes, 0) == 0)
                        return;
                }
            }

            long maxClipBytes = Math.Max(1, _store.Settings.MaxClipMb) * 1024L * 1024L;
            long maxExtraBytes = Math.Max(1, _store.Settings.CustomFormatMaxMb) * 1024L * 1024L;
            payload = new ClipPayload();

            // 1. Plain Unicode Text
            if (Win32.IsClipboardFormatAvailable(Win32.CF_UNICODETEXT))
            {
                var bytes = ReadFormatBytes(Win32.CF_UNICODETEXT, maxClipBytes);
                if (bytes != null)
                {
                    payload.Text = DecodeNullTerminatedUtf16(bytes);
                    capturedFormats.Add("CF_UNICODETEXT");
                }
            }

            // 2. HTML Format
            if (Win32.IsClipboardFormatAvailable(_htmlFormatId))
            {
                var bytes = ReadFormatBytes(_htmlFormatId, maxClipBytes);
                if (bytes != null)
                {
                    payload.Html = DecodeNullTerminatedUtf8(bytes);
                    capturedFormats.Add("HTML Format");
                }
            }

            // 3. Rich Text Format
            if (Win32.IsClipboardFormatAvailable(_rtfFormatId))
            {
                var bytes = ReadFormatBytes(_rtfFormatId, maxClipBytes);
                if (bytes != null)
                {
                    payload.Rtf = DecodeNullTerminatedAnsi(bytes);
                    capturedFormats.Add("Rich Text Format");
                }
            }

            // 4. Files (CF_HDROP)
            if (Win32.IsClipboardFormatAvailable(Win32.CF_HDROP))
            {
                var files = ReadHDropFiles();
                if (files.Count > 0)
                {
                    payload.Files = files;
                    var dropEff = ReadFormatBytes(_preferredDropEffectId, 16);
                    if (dropEff != null && dropEff.Length >= 4)
                        payload.DropEffect = BitConverter.ToInt32(dropEff, 0);
                    capturedFormats.Add("CF_HDROP");
                }
            }

            // 5. Image (PNG preferred, fallback to CF_DIBV5 / CF_DIB)
            // Skip capturing icon/bitmap when copying Explorer files so it's classified as Files cleanly
            bool hasFiles = payload.Files != null && payload.Files.Count > 0;
            if (!hasFiles)
            {
                if (Win32.IsClipboardFormatAvailable(_pngFormatId))
                {
                    var pngBytes = ReadFormatBytes(_pngFormatId, maxClipBytes);
                    if (pngBytes != null && pngBytes.Length > 8)
                    {
                        payload.ImagePng = pngBytes;
                        capturedFormats.Add("PNG");
                    }
                }
                else if (Win32.IsClipboardFormatAvailable(Win32.CF_DIBV5) || Win32.IsClipboardFormatAvailable(Win32.CF_DIB))
                {
                    uint fmt = Win32.IsClipboardFormatAvailable(Win32.CF_DIBV5) ? Win32.CF_DIBV5 : Win32.CF_DIB;
                    var dibBytes = ReadFormatBytes(fmt, maxClipBytes);
                    if (dibBytes != null && dibBytes.Length > 40)
                    {
                        var converted = ConvertDibToPng(dibBytes);
                        if (converted != null)
                        {
                            payload.ImagePng = converted;
                            capturedFormats.Add(fmt == Win32.CF_DIBV5 ? "CF_DIBV5" : "CF_DIB");
                        }
                    }
                }
            }

            // 6. Optional arbitrary registered custom formats
            if (_store.Settings.CaptureCustomFormats && !hasFiles)
            {
                uint format = 0;
                int extraCount = 0;
                while ((format = Win32.EnumClipboardFormats(format)) != 0 && extraCount < 16)
                {
                    if (format < 0xC000) continue; // only registered custom formats
                    var name = GetFormatName(format);
                    if (string.IsNullOrWhiteSpace(name) || SkippedExtraFormats.Contains(name))
                        continue;

                    var data = ReadFormatBytes(format, maxExtraBytes);
                    if (data == null || data.Length == 0) continue;

                    payload.ExtraFormats ??= new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                    if (payload.EstimateRawSize() + data.Length <= maxClipBytes)
                    {
                        payload.ExtraFormats[name] = data;
                        capturedFormats.Add(name);
                        extraCount++;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _store.LogError("CaptureClipboard", ex);
            payload?.Dispose();
            return;
        }
        finally
        {
            Win32.CloseClipboard();
        }

        if (payload == null) return;

        using (payload)
        {
            bool hasContent =
                !string.IsNullOrEmpty(payload.Text) ||
                !string.IsNullOrEmpty(payload.Html) ||
                !string.IsNullOrEmpty(payload.Rtf) ||
                (payload.ImagePng != null && payload.ImagePng.Length > 0) ||
                (payload.Files != null && payload.Files.Count > 0) ||
                (payload.ExtraFormats != null && payload.ExtraFormats.Count > 0);

            if (!hasContent) return;

            if (payload.ImagePng != null && payload.ImagePng.Length > 0)
            {
                CreateImageThumbnail(payload.ImagePng, out thumbPng, out imgW, out imgH);
            }

            var item = new ClipItem
            {
                SourceApp = appName,
                SourceExe = exeName,
                Formats = capturedFormats,
                HashHex = ContentClassifier.ComputePayloadHash(payload),
                ImageWidth = imgW,
                ImageHeight = imgH
            };

            if (payload.Files != null && payload.Files.Count > 0)
            {
                item.Kind = ClipKind.Files;
                item.FileCount = payload.Files.Count;
                item.Preview = ContentClassifier.BuildFilePreview(payload.Files);
            }
            else if (payload.ImagePng != null && payload.ImagePng.Length > 0 && string.IsNullOrWhiteSpace(payload.Text))
            {
                item.Kind = ClipKind.Image;
                item.Preview = imgW > 0 && imgH > 0 ? $"Image · {imgW} × {imgH}" : "Image clip";
            }
            else if (!string.IsNullOrEmpty(payload.Text))
            {
                item.Kind = ContentClassifier.ClassifyText(payload.Text, out var colorHex);
                item.ColorHex = colorHex;
                if (item.Kind == ClipKind.Text && (!string.IsNullOrEmpty(payload.Html) || !string.IsNullOrEmpty(payload.Rtf)))
                    item.Kind = ClipKind.RichText;
                item.IsSensitive = ContentClassifier.IsLikelySensitive(payload.Text);
                item.Preview = ContentClassifier.BuildPreview(payload.Text, _store.Settings.MaskSensitiveClips, item.IsSensitive);
                item.CharCount = payload.Text.Length;
                item.LineCount = ContentClassifier.CountLines(payload.Text);
            }
            else if (!string.IsNullOrEmpty(payload.Html))
            {
                item.Kind = ClipKind.RichText;
                item.Preview = "HTML content";
            }
            else if (!string.IsNullOrEmpty(payload.Rtf))
            {
                item.Kind = ClipKind.RichText;
                item.Preview = "Rich Text content";
            }
            else
            {
                item.Kind = ClipKind.Custom;
                item.Preview = $"Custom data ({string.Join(", ", capturedFormats.Take(2))})";
            }

            try
            {
                var (saved, _) = _store.AddOrBumpClip(item, payload, thumbPng);
                ClipCaptured?.Invoke(saved);
            }
            catch (Exception ex)
            {
                _store.LogError("StoreClip", ex);
            }
        }
    }

    public bool RestoreClipToClipboard(ClipItem item, bool plainTextOnly = false)
    {
        try
        {
            using var payload = _store.LoadPayload(item);
            bool ok = WritePayloadToClipboard(payload, plainTextOnly);
            if (ok && _store.Settings.PlayCopySound) SoundService.PlayRestored();
            return ok;
        }
        catch (Exception ex)
        {
            _store.LogError("RestoreClip", ex);
            return false;
        }
    }

    public bool SetRawTextToClipboard(string text)
    {
        using var payload = new ClipPayload { Text = text };
        bool ok = WritePayloadToClipboard(payload, plainTextOnly: true);
        if (ok && _store.Settings.PlayCopySound) SoundService.PlayRestored();
        return ok;
    }

    public async Task PasteToWindowAsync(ClipItem item, IntPtr targetHwnd, bool plainTextOnly, bool autoPaste)
    {
        bool ok = RestoreClipToClipboard(item, plainTextOnly);
        if (!ok) return;

        _store.RecordUse(item);

        if (!autoPaste || targetHwnd == IntPtr.Zero) return;

        // Wait briefly for modifier keys (Win, Ctrl, Alt, Shift) to be released so Ctrl+V isn't mangled
        var deadline = Environment.TickCount64 + 280;
        while (Environment.TickCount64 < deadline)
        {
            bool anyMod =
                Win32.IsKeyDown(Win32.VK_LWIN) ||
                Win32.IsKeyDown(Win32.VK_RWIN) ||
                Win32.IsKeyDown(Win32.VK_SHIFT) ||
                Win32.IsKeyDown(Win32.VK_MENU) ||
                Win32.IsKeyDown(Win32.VK_CONTROL);
            if (!anyMod) break;
            await Task.Delay(12);
        }

        Win32.ForceForeground(targetHwnd);
        await Task.Delay(45);
        Win32.SendCtrlV();
    }

    private bool WritePayloadToClipboard(ClipPayload payload, bool plainTextOnly)
    {
        _suppressUntilUtc = DateTime.UtcNow.AddMilliseconds(900);

        if (!TryOpenClipboardWithRetry(_hwndSource.Handle)) return false;
        try
        {
            Win32.EmptyClipboard();

            // Mark as VaultClip-initiated so we never re-capture our own restore
            SetFormatBytes(_internalIgnoreFormatId, new byte[] { 1 });

            if (plainTextOnly)
            {
                if (payload.Text != null)
                {
                    SetUnicodeText(payload.Text);
                }
                else if (payload.Files != null && payload.Files.Count > 0)
                {
                    SetUnicodeText(string.Join(Environment.NewLine, payload.Files));
                }
                return true;
            }

            if (payload.Files != null && payload.Files.Count > 0)
            {
                SetHDropFiles(payload.Files, payload.DropEffect);
            }
            else
            {
                if (payload.Text != null) SetUnicodeText(payload.Text);
                if (payload.Html != null) SetFormatBytes(_htmlFormatId, Encoding.UTF8.GetBytes(payload.Html + "\0"));
                if (payload.Rtf != null) SetFormatBytes(_rtfFormatId, Encoding.Latin1.GetBytes(payload.Rtf + "\0"));

                if (payload.ImagePng != null && payload.ImagePng.Length > 0)
                {
                    SetFormatBytes(_pngFormatId, payload.ImagePng);
                    // Also provide CF_DIB for maximum compatibility with Paint/WordPad/older apps
                    var dib = ConvertPngToDib(payload.ImagePng);
                    if (dib != null)
                        SetFormatBytes(Win32.CF_DIB, dib);
                }

                if (payload.ExtraFormats != null)
                {
                    foreach (var kv in payload.ExtraFormats)
                    {
                        uint fid = Win32.RegisterClipboardFormat(kv.Key);
                        if (fid != 0 && kv.Value.Length > 0)
                            SetFormatBytes(fid, kv.Value);
                    }
                }
            }

            return true;
        }
        finally
        {
            Win32.CloseClipboard();
            _suppressSequenceNumber = Win32.GetClipboardSequenceNumber();
            _lastSequenceNumber = _suppressSequenceNumber;
        }
    }

    private static bool TryOpenClipboardWithRetry(IntPtr hwnd)
    {
        for (int i = 0; i < 8; i++)
        {
            if (Win32.OpenClipboard(hwnd)) return true;
            Thread.Sleep(12 + i * 8);
        }
        return false;
    }

    private static byte[]? ReadFormatBytes(uint format, long maxBytes)
    {
        IntPtr hData = Win32.GetClipboardData(format);
        if (hData == IntPtr.Zero) return null;

        ulong size = Win32.GlobalSize(hData).ToUInt64();
        if (size == 0 || size > (ulong)maxBytes) return null;

        IntPtr ptr = Win32.GlobalLock(hData);
        if (ptr == IntPtr.Zero) return null;
        try
        {
            var bytes = new byte[size];
            Marshal.Copy(ptr, bytes, 0, (int)size);
            return bytes;
        }
        finally
        {
            Win32.GlobalUnlock(hData);
        }
    }

    private static void SetFormatBytes(uint format, byte[] data)
    {
        IntPtr hMem = Win32.GlobalAlloc(Win32.GMEM_MOVEABLE | Win32.GMEM_ZEROINIT, (UIntPtr)Math.Max(1, data.Length));
        if (hMem == IntPtr.Zero) return;

        IntPtr ptr = Win32.GlobalLock(hMem);
        if (ptr == IntPtr.Zero)
        {
            Win32.GlobalFree(hMem);
            return;
        }

        try
        {
            if (data.Length > 0)
                Marshal.Copy(data, 0, ptr, data.Length);
        }
        finally
        {
            Win32.GlobalUnlock(hMem);
        }

        if (Win32.SetClipboardData(format, hMem) == IntPtr.Zero)
            Win32.GlobalFree(hMem);
    }

    private static void SetUnicodeText(string text)
    {
        var bytes = Encoding.Unicode.GetBytes(text + "\0");
        SetFormatBytes(Win32.CF_UNICODETEXT, bytes);
    }

    private static List<string> ReadHDropFiles()
    {
        var list = new List<string>();
        IntPtr hDrop = Win32.GetClipboardData(Win32.CF_HDROP);
        if (hDrop == IntPtr.Zero) return list;

        uint count = Win32.DragQueryFileW(hDrop, 0xFFFFFFFF, null, 0);
        for (uint i = 0; i < count && i < 10_000; i++)
        {
            uint len = Win32.DragQueryFileW(hDrop, i, null, 0);
            if (len == 0) continue;
            var sb = new StringBuilder((int)len + 2);
            Win32.DragQueryFileW(hDrop, i, sb, (uint)sb.Capacity);
            list.Add(sb.ToString());
        }
        return list;
    }

    private void SetHDropFiles(IReadOnlyList<string> files, int dropEffect)
    {
        int headerSize = Marshal.SizeOf<Win32.DROPFILES>();
        var joined = string.Join('\0', files) + "\0\0";
        var pathBytes = Encoding.Unicode.GetBytes(joined);

        var buffer = new byte[headerSize + pathBytes.Length];
        var df = new Win32.DROPFILES { pFiles = headerSize, fWide = 1 };

        IntPtr dfPtr = Marshal.AllocHGlobal(headerSize);
        try
        {
            Marshal.StructureToPtr(df, dfPtr, false);
            Marshal.Copy(dfPtr, buffer, 0, headerSize);
        }
        finally
        {
            Marshal.FreeHGlobal(dfPtr);
        }
        Buffer.BlockCopy(pathBytes, 0, buffer, headerSize, pathBytes.Length);
        SetFormatBytes(Win32.CF_HDROP, buffer);
        SetFormatBytes(_preferredDropEffectId, BitConverter.GetBytes(dropEffect == 2 ? 2 : 1));
    }

    private static string GetFormatName(uint format)
    {
        var sb = new StringBuilder(256);
        int len = Win32.GetClipboardFormatName(format, sb, sb.Capacity);
        return len > 0 ? sb.ToString() : string.Empty;
    }

    private static string DecodeNullTerminatedUtf16(byte[] bytes)
    {
        var s = Encoding.Unicode.GetString(bytes);
        int nullIdx = s.IndexOf('\0');
        return nullIdx >= 0 ? s[..nullIdx] : s;
    }

    private static string DecodeNullTerminatedUtf8(byte[] bytes)
    {
        int len = Array.IndexOf(bytes, (byte)0);
        if (len < 0) len = bytes.Length;
        return Encoding.UTF8.GetString(bytes, 0, len);
    }

    private static string DecodeNullTerminatedAnsi(byte[] bytes)
    {
        int len = Array.IndexOf(bytes, (byte)0);
        if (len < 0) len = bytes.Length;
        return Encoding.Latin1.GetString(bytes, 0, len);
    }

    private static byte[]? ConvertDibToPng(byte[] dibBytes)
    {
        try
        {
            int headerSize = BitConverter.ToInt32(dibBytes, 0);
            int bitCount = BitConverter.ToUInt16(dibBytes, 14);
            int compression = BitConverter.ToInt32(dibBytes, 16);
            int clrUsed = BitConverter.ToInt32(dibBytes, 32);

            int paletteEntries = clrUsed;
            if (paletteEntries == 0 && bitCount <= 8)
                paletteEntries = 1 << bitCount;

            int maskBytes = (compression == 3 && headerSize == 40) ? 12 : 0;
            int offset = 14 + headerSize + maskBytes + paletteEntries * 4;

            using var bmpStream = new MemoryStream(14 + dibBytes.Length);
            bmpStream.WriteByte((byte)'B');
            bmpStream.WriteByte((byte)'M');
            bmpStream.Write(BitConverter.GetBytes(14 + dibBytes.Length));
            bmpStream.Write(BitConverter.GetBytes(0));
            bmpStream.Write(BitConverter.GetBytes(offset));
            bmpStream.Write(dibBytes);
            bmpStream.Position = 0;

            var decoder = new BmpBitmapDecoder(bmpStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(frame));
            using var outMs = new MemoryStream();
            encoder.Save(outMs);
            return outMs.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static byte[]? ConvertPngToDib(byte[] pngBytes)
    {
        try
        {
            using var inMs = new MemoryStream(pngBytes, writable: false);
            var decoder = new PngBitmapDecoder(inMs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            var encoder = new BmpBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(frame));
            using var bmpMs = new MemoryStream();
            encoder.Save(bmpMs);
            var bmpBytes = bmpMs.ToArray();
            if (bmpBytes.Length <= 14) return null;
            var dib = new byte[bmpBytes.Length - 14];
            Buffer.BlockCopy(bmpBytes, 14, dib, 0, dib.Length);
            return dib;
        }
        catch
        {
            return null;
        }
    }

    private static void CreateImageThumbnail(byte[] pngBytes, out byte[]? thumbPng, out int width, out int height)
    {
        thumbPng = null;
        width = 0;
        height = 0;
        try
        {
            using var ms = new MemoryStream(pngBytes, writable: false);
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.StreamSource = ms;
            bi.EndInit();
            bi.Freeze();

            width = bi.PixelWidth;
            height = bi.PixelHeight;

            const double maxW = 480.0;
            const double maxH = 300.0;
            double scale = Math.Min(1.0, Math.Min(maxW / Math.Max(1, width), maxH / Math.Max(1, height)));

            BitmapSource source = bi;
            if (scale < 0.99)
            {
                int targetW = Math.Max(1, (int)Math.Round(width * scale));
                int targetH = Math.Max(1, (int)Math.Round(height * scale));
                var visual = new DrawingVisual();
                RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
                using (var ctx = visual.RenderOpen())
                {
                    ctx.DrawImage(bi, new Rect(0, 0, targetW, targetH));
                }
                var rtb = new RenderTargetBitmap(targetW, targetH, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(visual);
                rtb.Freeze();
                source = rtb;
            }

            // Encode small thumbnail as JPEG for tiny disk footprint
            var enc = new JpegBitmapEncoder { QualityLevel = 84 };
            enc.Frames.Add(BitmapFrame.Create(source));
            using var outMs = new MemoryStream();
            enc.Save(outMs);
            thumbPng = outMs.ToArray();
        }
        catch
        {
            thumbPng = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _debounceTimer.Stop();
        Win32.RemoveClipboardFormatListener(_hwndSource.Handle);
        _hwndSource.RemoveHook(WndProc);
        _hwndSource.Dispose();
    }
}
