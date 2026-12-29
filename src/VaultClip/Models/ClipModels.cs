using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json.Serialization;

namespace VaultClip.Models;

public enum ClipKind
{
    Text = 0,
    Link = 1,
    Code = 2,
    Color = 3,
    Image = 4,
    Files = 5,
    RichText = 6,
    Custom = 7
}

public enum ClipStorageKind
{
    Pack = 0,
    Blob = 1
}

public sealed class ClipFolder
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string ColorHex { get; set; } = "#5B8CFF";
    public long CreatedUtcTicks { get; set; } = DateTime.UtcNow.Ticks;
}

public sealed class ClipItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public long CreatedUtcTicks { get; set; } = DateTime.UtcNow.Ticks;
    public long LastUsedUtcTicks { get; set; } = DateTime.UtcNow.Ticks;
    public int UseCount { get; set; } = 1;

    public ClipKind Kind { get; set; } = ClipKind.Text;
    public string Preview { get; set; } = string.Empty;
    public string? Title { get; set; }
    public string SourceApp { get; set; } = string.Empty;
    public string SourceExe { get; set; } = string.Empty;
    public List<string> Formats { get; set; } = new();
    public string HashHex { get; set; } = string.Empty;

    public long RawByteSize { get; set; }
    public long EncryptedByteSize { get; set; }
    public ClipStorageKind StorageKind { get; set; } = ClipStorageKind.Pack;
    public int PackIndex { get; set; }
    public long PackOffset { get; set; }
    public int PackLength { get; set; }

    public bool IsPinned { get; set; }
    public bool IsSensitive { get; set; }
    public string? FolderId { get; set; }
    public List<string> Tags { get; set; } = new();

    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }
    public bool HasThumbnail { get; set; }
    public string? ColorHex { get; set; }
    public int FileCount { get; set; }
    public int CharCount { get; set; }
    public int LineCount { get; set; }

    [JsonIgnore]
    public DateTime CreatedUtc => new(CreatedUtcTicks, DateTimeKind.Utc);

    [JsonIgnore]
    public DateTime LastUsedUtc => new(LastUsedUtcTicks, DateTimeKind.Utc);

    [JsonIgnore]
    public string FormattedSize => FormatBytes(RawByteSize);

    [JsonIgnore]
    public string ShortHash => HashHex.Length >= 10 ? HashHex[..10] : HashHex;

    [JsonIgnore]
    public string RelativeTime
    {
        get
        {
            var span = DateTime.UtcNow - LastUsedUtc;
            if (span.TotalSeconds < 15) return "Just now";
            if (span.TotalSeconds < 60) return $"{(int)span.TotalSeconds}s ago";
            if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes}m ago";
            if (span.TotalHours < 24) return $"{(int)span.TotalHours}h ago";
            if (span.TotalDays < 7) return $"{(int)span.TotalDays}d ago";
            return LastUsedUtc.ToLocalTime().ToString("MMM d", CultureInfo.InvariantCulture);
        }
    }

    [JsonIgnore]
    public string KindLabel => Kind switch
    {
        ClipKind.Link => "Link",
        ClipKind.Code => "Code",
        ClipKind.Color => "Color",
        ClipKind.Image => "Image",
        ClipKind.Files => "Files",
        ClipKind.RichText => "Rich Text",
        ClipKind.Custom => "Data",
        _ => "Text"
    };

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return kb < 10 ? $"{kb:0.0} KB" : $"{kb:0} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return mb < 10 ? $"{mb:0.0} MB" : $"{mb:0} MB";
        return $"{mb / 1024.0:0.00} GB";
    }
}

public sealed class ClipPayload : IDisposable
{
    private static readonly byte[] Magic = { (byte)'V', (byte)'C', (byte)'P', (byte)'1' };

    public string? Text { get; set; }
    public string? Html { get; set; }
    public string? Rtf { get; set; }
    public byte[]? ImagePng { get; set; }
    public List<string>? Files { get; set; }
    public int DropEffect { get; set; } = 1; // 1 = copy, 2 = move
    public Dictionary<string, byte[]>? ExtraFormats { get; set; }

    public long EstimateRawSize()
    {
        long total = 0;
        if (Text != null) total += Encoding.UTF8.GetByteCount(Text);
        if (Html != null) total += Encoding.UTF8.GetByteCount(Html);
        if (Rtf != null) total += Encoding.UTF8.GetByteCount(Rtf);
        if (ImagePng != null) total += ImagePng.Length;
        if (Files != null)
        {
            foreach (var f in Files) total += Encoding.UTF8.GetByteCount(f);
        }
        if (ExtraFormats != null)
        {
            foreach (var kv in ExtraFormats) total += kv.Value.Length;
        }
        return total;
    }

    public byte[] Serialize()
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        bw.Write(Magic);

        byte flags = 0;
        if (Text != null) flags |= 1;
        if (Html != null) flags |= 2;
        if (Rtf != null) flags |= 4;
        if (ImagePng != null && ImagePng.Length > 0) flags |= 8;
        if (Files != null && Files.Count > 0) flags |= 16;
        if (ExtraFormats != null && ExtraFormats.Count > 0) flags |= 32;
        bw.Write(flags);

        if ((flags & 1) != 0) WriteString(bw, Text!);
        if ((flags & 2) != 0) WriteString(bw, Html!);
        if ((flags & 4) != 0) WriteString(bw, Rtf!);
        if ((flags & 8) != 0)
        {
            bw.Write(ImagePng!.Length);
            bw.Write(ImagePng);
        }
        if ((flags & 16) != 0)
        {
            bw.Write(DropEffect);
            bw.Write(Files!.Count);
            foreach (var f in Files) WriteString(bw, f);
        }
        if ((flags & 32) != 0)
        {
            bw.Write(ExtraFormats!.Count);
            foreach (var kv in ExtraFormats)
            {
                WriteString(bw, kv.Key);
                bw.Write(kv.Value.Length);
                bw.Write(kv.Value);
            }
        }

        bw.Flush();
        return ms.ToArray();
    }

    public static ClipPayload Deserialize(byte[] data)
    {
        using var ms = new MemoryStream(data, writable: false);
        using var br = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true);

        var header = br.ReadBytes(4);
        if (header.Length != 4 || header[0] != Magic[0] || header[1] != Magic[1] || header[2] != Magic[2] || header[3] != Magic[3])
            throw new InvalidDataException("Invalid VaultClip payload envelope.");

        byte flags = br.ReadByte();
        var payload = new ClipPayload();

        if ((flags & 1) != 0) payload.Text = ReadString(br);
        if ((flags & 2) != 0) payload.Html = ReadString(br);
        if ((flags & 4) != 0) payload.Rtf = ReadString(br);
        if ((flags & 8) != 0)
        {
            int len = br.ReadInt32();
            if (len < 0 || len > 512 * 1024 * 1024) throw new InvalidDataException("Invalid image length.");
            payload.ImagePng = br.ReadBytes(len);
        }
        if ((flags & 16) != 0)
        {
            payload.DropEffect = br.ReadInt32();
            int count = br.ReadInt32();
            if (count < 0 || count > 200_000) throw new InvalidDataException("Invalid file list count.");
            payload.Files = new List<string>(Math.Min(count, 1024));
            for (int i = 0; i < count; i++) payload.Files.Add(ReadString(br));
        }
        if ((flags & 32) != 0)
        {
            int count = br.ReadInt32();
            if (count < 0 || count > 256) throw new InvalidDataException("Invalid extra format count.");
            payload.ExtraFormats = new Dictionary<string, byte[]>(count, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < count; i++)
            {
                string key = ReadString(br);
                int len = br.ReadInt32();
                if (len < 0 || len > 256 * 1024 * 1024) throw new InvalidDataException("Invalid extra format length.");
                payload.ExtraFormats[key] = br.ReadBytes(len);
            }
        }

        return payload;
    }

    private static void WriteString(BinaryWriter bw, string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s);
        bw.Write(bytes.Length);
        bw.Write(bytes);
    }

    private static string ReadString(BinaryReader br)
    {
        int len = br.ReadInt32();
        if (len < 0 || len > 256 * 1024 * 1024) throw new InvalidDataException("Invalid string length.");
        return len == 0 ? string.Empty : Encoding.UTF8.GetString(br.ReadBytes(len));
    }

    public void Dispose()
    {
        if (ImagePng != null)
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(ImagePng);
            ImagePng = null;
        }
        if (ExtraFormats != null)
        {
            foreach (var kv in ExtraFormats)
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(kv.Value);
            }
            ExtraFormats.Clear();
            ExtraFormats = null;
        }
        Text = null;
        Html = null;
        Rtf = null;
        Files?.Clear();
        Files = null;
    }
}

public sealed class VaultIndex
{
    public int Version { get; set; } = 1;
    public int NextPackIndex { get; set; }
    public Dictionary<int, long> PackDeadBytes { get; set; } = new();
    public List<ClipFolder> Folders { get; set; } = new();
    public List<ClipItem> Items { get; set; } = new();
}

public sealed class VaultStats
{
    public int TotalClips { get; set; }
    public int PinnedClips { get; set; }
    public int SensitiveClips { get; set; }
    public int ImageClips { get; set; }
    public long TotalRawBytes { get; set; }
    public long DiskUsedBytes { get; set; }
    public long DeadPackBytes { get; set; }
    public int PackFileCount { get; set; }
    public int BlobFileCount { get; set; }
    public int FolderCount { get; set; }
    public bool CanCompact => DeadPackBytes > 256 * 1024;
}

public sealed class AppSettings
{
    public string VaultDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VaultClip");

    public bool OverrideWinV { get; set; } = true;
    public bool DisableWindowsClipboardHistory { get; set; }
    public bool? WasWindowsHistoryOriginallyEnabled { get; set; }
    public string QuickHotkey { get; set; } = "Ctrl+Shift+V";
    public string FullHotkey { get; set; } = "Ctrl+Alt+V";

    public string PopupPosition { get; set; } = "Caret"; // Caret | Mouse | Center
    public string Theme { get; set; } = "QuietGraphite"; // QuietGraphite | PaperIndex | FieldUnit | NocturneAmber
    public bool AutoPaste { get; set; } = true;
    public bool StartWithWindows { get; set; } = true;
    public bool ShowRamBadge { get; set; } = true;
    public bool PlayCopySound { get; set; } = true;
    public bool ShowFirstRunTip { get; set; } = true;

    public bool RespectPrivacyFlags { get; set; } = true;
    public bool MaskSensitiveClips { get; set; } = true;
    public int AutoLockMinutes { get; set; }

    public int MaxItems { get; set; } // 0 = Unlimited
    public long MaxTotalMb { get; set; } // 0 = Unlimited
    public int RetentionDays { get; set; } // 0 = Keep Forever
    public int MaxClipMb { get; set; } = 25;
    public bool CaptureCustomFormats { get; set; } = true;
    public int CustomFormatMaxMb { get; set; } = 5;

    public List<string> ExcludedApps { get; set; } = new()
    {
        "keepass.exe",
        "keepassxc.exe",
        "bitwarden.exe",
        "1password.exe",
        "dashlane.exe",
        "lastpass.exe",
        "enpass.exe",
        "roboform.exe",
        "nordpass.exe",
        "protonpass.exe"
    };

    public double FullWindowWidth { get; set; } = 1040;
    public double FullWindowHeight { get; set; } = 680;

    public AppSettings Clone()
    {
        return new AppSettings
        {
            VaultDirectory = VaultDirectory,
            OverrideWinV = OverrideWinV,
            DisableWindowsClipboardHistory = DisableWindowsClipboardHistory,
            WasWindowsHistoryOriginallyEnabled = WasWindowsHistoryOriginallyEnabled,
            QuickHotkey = QuickHotkey,
            FullHotkey = FullHotkey,
            PopupPosition = PopupPosition,
            Theme = Theme,
            AutoPaste = AutoPaste,
            StartWithWindows = StartWithWindows,
            ShowRamBadge = ShowRamBadge,
            PlayCopySound = PlayCopySound,
            ShowFirstRunTip = ShowFirstRunTip,
            RespectPrivacyFlags = RespectPrivacyFlags,
            MaskSensitiveClips = MaskSensitiveClips,
            AutoLockMinutes = AutoLockMinutes,
            MaxItems = MaxItems,
            MaxTotalMb = MaxTotalMb,
            RetentionDays = RetentionDays,
            MaxClipMb = MaxClipMb,
            CaptureCustomFormats = CaptureCustomFormats,
            CustomFormatMaxMb = CustomFormatMaxMb,
            ExcludedApps = new List<string>(ExcludedApps),
            FullWindowWidth = FullWindowWidth,
            FullWindowHeight = FullWindowHeight
        };
    }
}
