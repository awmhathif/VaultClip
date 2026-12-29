using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VaultClip.Crypto;
using VaultClip.Models;

namespace VaultClip.Storage;

public sealed class VaultStore : IDisposable
{
    public const int PackThresholdBytes = 128 * 1024;          // <= 128 KB goes into append-only encrypted pack
    public const long MaxPackFileBytes = 32L * 1024 * 1024;    // 32 MB rollover per pack file
    private static readonly byte[] IndexAad = Encoding.UTF8.GetBytes("VAULTCLIP:INDEX:v1");
    private static readonly byte[] BackupAad = Encoding.UTF8.GetBytes("VAULTCLIP:BACKUP:v1");

    private readonly object _sync = new();
    private readonly Dictionary<string, byte[]> _thumbLru = new();
    private readonly LinkedList<string> _thumbLruOrder = new();
    private const int MaxCachedThumbs = 48;

    private VaultIndex _index = new();
    private VaultCipher _cipher = null!;
    private VaultKeyMetadata _keyMeta = null!;
    private bool _disposed;

    public string VaultDirectory { get; private set; }
    public string KeyFilePath => Path.Combine(VaultDirectory, "vault.key");
    public string ConfigFilePath => Path.Combine(VaultDirectory, "config.json");
    public string IndexFilePath => Path.Combine(VaultDirectory, "index.vci");
    public string DataDirectory => Path.Combine(VaultDirectory, "data");
    public string BlobsDirectory => Path.Combine(VaultDirectory, "blobs");
    public string ThumbsDirectory => Path.Combine(VaultDirectory, "thumbs");
    public string LogsDirectory => Path.Combine(VaultDirectory, "logs");

    public AppSettings Settings { get; private set; } = new();
    public bool IsUnlocked => _cipher != null && _cipher.IsUnlocked;
    public bool RequiresPassphrase => _cipher != null && _cipher.RequiresPassphrase;
    public KeyProtectionMode ProtectionMode => _keyMeta?.Mode ?? KeyProtectionMode.Dpapi;

    public event Action? VaultChanged;

    private readonly bool _isExplicitDir;

    public VaultStore(string? vaultDirectory = null)
    {
        _isExplicitDir = !string.IsNullOrWhiteSpace(vaultDirectory);
        VaultDirectory = _isExplicitDir
            ? Path.GetFullPath(vaultDirectory!)
            : GetDefaultVaultDirectory();
    }

    public static string GetDefaultVaultDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VaultClip");

    public static string GetBootstrapConfigPath() =>
        Path.Combine(GetDefaultVaultDirectory(), "config.json");

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(VaultDirectory);
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(BlobsDirectory);
        Directory.CreateDirectory(ThumbsDirectory);
        Directory.CreateDirectory(LogsDirectory);
    }

    public void Initialize(bool testInMemory = false)
    {
        lock (_sync)
        {
            EnsureDirectories();
            Settings = LoadSettings();
            if (!testInMemory && !_isExplicitDir && !string.IsNullOrWhiteSpace(Settings.VaultDirectory) &&
                !string.Equals(Path.GetFullPath(Settings.VaultDirectory), Path.GetFullPath(VaultDirectory), StringComparison.OrdinalIgnoreCase))
            {
                VaultDirectory = Settings.VaultDirectory;
                EnsureDirectories();
            }

            if (testInMemory)
            {
                _cipher = VaultCipher.CreateInMemoryForTests();
                _keyMeta = new VaultKeyMetadata { Mode = KeyProtectionMode.Dpapi };
            }
            else
            {
                _keyMeta = VaultCipher.LoadOrCreateKeyFile(KeyFilePath, out _cipher);
            }

            if (_cipher.IsUnlocked)
            {
                LoadIndexUnsafe();
                EnsureDefaultFoldersUnsafe();
            }
            else
            {
                _index = new VaultIndex();
            }
        }
    }

    public bool TryUnlockWithPassphrase(string passphrase)
    {
        lock (_sync)
        {
            if (_cipher.TryUnlockWithPassphrase(_keyMeta, passphrase))
            {
                LoadIndexUnsafe();
                EnsureDefaultFoldersUnsafe();
                VaultChanged?.Invoke();
                return true;
            }
            return false;
        }
    }

    public bool TryUnlockDpapi()
    {
        lock (_sync)
        {
            if (_cipher.TryUnlockDpapi(_keyMeta))
            {
                LoadIndexUnsafe();
                EnsureDefaultFoldersUnsafe();
                VaultChanged?.Invoke();
                return true;
            }
            return false;
        }
    }

    public void Lock()
    {
        lock (_sync)
        {
            _cipher.Lock();
            ClearThumbCacheUnsafe();
            _index = new VaultIndex();
        }
        VaultChanged?.Invoke();
    }

    public void SetPassphrase(string passphrase)
    {
        lock (_sync)
        {
            _keyMeta = _cipher.SetPassphrase(KeyFilePath, passphrase);
        }
    }

    public void RemovePassphrase()
    {
        lock (_sync)
        {
            _keyMeta = _cipher.RemovePassphraseUseDpapi(KeyFilePath);
        }
    }

    public void SaveSettings(AppSettings updated)
    {
        lock (_sync)
        {
            Settings = updated.Clone();
            WriteSettingsFile(ConfigFilePath, Settings);

            // Only update the default bootstrap pointer when this store wasn't opened with an explicit override path
            var bootstrapPath = GetBootstrapConfigPath();
            if (!_isExplicitDir && !string.Equals(Path.GetFullPath(bootstrapPath), Path.GetFullPath(ConfigFilePath), StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(GetDefaultVaultDirectory());
                WriteSettingsFile(bootstrapPath, Settings);
            }
        }
    }

    public IReadOnlyList<ClipItem> GetItemsSnapshot()
    {
        lock (_sync)
        {
            return _index.Items.OrderByDescending(i => i.LastUsedUtcTicks).ToList();
        }
    }

    public IReadOnlyList<ClipFolder> GetFoldersSnapshot()
    {
        lock (_sync)
        {
            return _index.Folders.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public (ClipItem Item, bool Deduplicated) AddOrBumpClip(ClipItem candidate, ClipPayload payload, byte[]? thumbnailPng = null)
    {
        ClipItem resultItem;
        bool deduped = false;

        lock (_sync)
        {
            EnsureUnlockedUnsafe();

            // Deduplicate by SHA-256 hash: bump existing item to top
            var existing = _index.Items.FirstOrDefault(i => i.HashHex == candidate.HashHex);
            if (existing != null)
            {
                existing.LastUsedUtcTicks = DateTime.UtcNow.Ticks;
                existing.UseCount++;
                if (!string.IsNullOrWhiteSpace(candidate.SourceApp))
                {
                    existing.SourceApp = candidate.SourceApp;
                    existing.SourceExe = candidate.SourceExe;
                }
                SaveIndexUnsafe();
                resultItem = existing;
                deduped = true;
            }
            else
            {
                byte[] serialized = payload.Serialize();
                try
                {
                    candidate.RawByteSize = payload.EstimateRawSize();
                    WriteEncryptedPayloadUnsafe(candidate, serialized);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(serialized);
                }

                if (thumbnailPng != null && thumbnailPng.Length > 0)
                {
                    WriteEncryptedThumbUnsafe(candidate.Id, thumbnailPng);
                    candidate.HasThumbnail = true;
                }

                _index.Items.Insert(0, candidate);
                EnforceLimitsUnsafe();
                SaveIndexUnsafe();
                resultItem = candidate;
            }
        }

        VaultChanged?.Invoke();
        return (resultItem, deduped);
    }

    public ClipPayload LoadPayload(ClipItem item)
    {
        byte[] encrypted;
        lock (_sync)
        {
            EnsureUnlockedUnsafe();
            encrypted = ReadEncryptedPayloadUnsafe(item);
        }

        var aad = BuildPayloadAad(item.Id);
        byte[] plain;
        lock (_sync)
        {
            plain = _cipher.Decrypt(encrypted, aad);
        }

        try
        {
            return ClipPayload.Deserialize(plain);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public byte[]? LoadThumbnailBytes(ClipItem item)
    {
        if (!item.HasThumbnail) return null;

        lock (_sync)
        {
            EnsureUnlockedUnsafe();
            if (_thumbLru.TryGetValue(item.Id, out var cached))
            {
                _thumbLruOrder.Remove(item.Id);
                _thumbLruOrder.AddFirst(item.Id);
                return cached;
            }

            var path = GetThumbPath(item.Id);
            if (!File.Exists(path)) return null;

            var enc = File.ReadAllBytes(path);
            var plain = _cipher.Decrypt(enc, BuildThumbAad(item.Id));

            _thumbLru[item.Id] = plain;
            _thumbLruOrder.AddFirst(item.Id);
            while (_thumbLruOrder.Count > MaxCachedThumbs)
            {
                var last = _thumbLruOrder.Last!;
                _thumbLruOrder.RemoveLast();
                _thumbLru.Remove(last.Value);
            }
            return plain;
        }
    }

    public void ClearMemoryCaches()
    {
        lock (_sync)
        {
            ClearThumbCacheUnsafe();
        }
    }

    public void RecordUse(ClipItem item)
    {
        lock (_sync)
        {
            if (!_cipher.IsUnlocked) return;
            var live = _index.Items.FirstOrDefault(i => i.Id == item.Id);
            if (live == null) return;
            live.LastUsedUtcTicks = DateTime.UtcNow.Ticks;
            live.UseCount++;
            SaveIndexUnsafe();
        }
        VaultChanged?.Invoke();
    }

    public void UpdateTextContent(ClipItem item, string newText)
    {
        lock (_sync)
        {
            EnsureUnlockedUnsafe();
            var live = _index.Items.FirstOrDefault(i => i.Id == item.Id);
            if (live == null) return;

            using var payload = LoadPayload(live);
            payload.Text = newText;
            payload.Html = null; // edited plain text supersedes stale HTML copy
            payload.Rtf = null;

            // Retire old encrypted payload bytes
            RetirePayloadUnsafe(live);

            var serialized = payload.Serialize();
            try
            {
                WriteEncryptedPayloadUnsafe(live, serialized);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(serialized);
            }

            live.Kind = Services.ContentClassifier.ClassifyText(newText, out var colorHex);
            live.ColorHex = colorHex;
            live.IsSensitive = Services.ContentClassifier.IsLikelySensitive(newText);
            live.Preview = Services.ContentClassifier.BuildPreview(newText, Settings.MaskSensitiveClips, live.IsSensitive);
            live.CharCount = newText.Length;
            live.LineCount = Services.ContentClassifier.CountLines(newText);
            live.RawByteSize = payload.EstimateRawSize();
            live.HashHex = Services.ContentClassifier.ComputePayloadHash(payload);
            live.Formats = new List<string> { "CF_UNICODETEXT" };
            live.LastUsedUtcTicks = DateTime.UtcNow.Ticks;
            SaveIndexUnsafe();
        }
        VaultChanged?.Invoke();
    }

    public void SetPinned(string id, bool pinned)
    {
        lock (_sync)
        {
            EnsureUnlockedUnsafe();
            var live = _index.Items.FirstOrDefault(i => i.Id == id);
            if (live == null) return;
            live.IsPinned = pinned;
            SaveIndexUnsafe();
        }
        VaultChanged?.Invoke();
    }

    public void SetFolder(string id, string? folderId)
    {
        lock (_sync)
        {
            EnsureUnlockedUnsafe();
            var live = _index.Items.FirstOrDefault(i => i.Id == id);
            if (live == null) return;
            live.FolderId = string.IsNullOrWhiteSpace(folderId) ? null : folderId;
            SaveIndexUnsafe();
        }
        VaultChanged?.Invoke();
    }

    public void SetTags(string id, IEnumerable<string> tags)
    {
        lock (_sync)
        {
            EnsureUnlockedUnsafe();
            var live = _index.Items.FirstOrDefault(i => i.Id == id);
            if (live == null) return;
            live.Tags = tags
                .Select(t => t.Trim())
                .Where(t => t.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(12)
                .ToList();
            SaveIndexUnsafe();
        }
        VaultChanged?.Invoke();
    }

    public ClipFolder CreateFolder(string name, string colorHex = "#5B8CFF")
    {
        ClipFolder folder;
        lock (_sync)
        {
            EnsureUnlockedUnsafe();
            folder = new ClipFolder { Name = name.Trim(), ColorHex = colorHex };
            _index.Folders.Add(folder);
            SaveIndexUnsafe();
        }
        VaultChanged?.Invoke();
        return folder;
    }

    public void DeleteFolder(string folderId)
    {
        lock (_sync)
        {
            EnsureUnlockedUnsafe();
            _index.Folders.RemoveAll(f => f.Id == folderId);
            foreach (var item in _index.Items.Where(i => i.FolderId == folderId))
                item.FolderId = null;
            SaveIndexUnsafe();
        }
        VaultChanged?.Invoke();
    }

    public void DeleteItems(IEnumerable<string> ids)
    {
        var idSet = new HashSet<string>(ids, StringComparer.Ordinal);
        if (idSet.Count == 0) return;

        bool shouldAutoCompact = false;
        lock (_sync)
        {
            EnsureUnlockedUnsafe();
            var toRemove = _index.Items.Where(i => idSet.Contains(i.Id)).ToList();
            if (toRemove.Count == 0) return;

            foreach (var item in toRemove)
            {
                RetirePayloadUnsafe(item);
                DeleteThumbUnsafe(item.Id);
                _index.Items.Remove(item);
            }

            shouldAutoCompact = ShouldAutoCompactUnsafe();
            SaveIndexUnsafe();
        }

        if (shouldAutoCompact)
            CompactStorage();

        VaultChanged?.Invoke();
    }

    public int ClearUnpinned()
    {
        int removed;
        lock (_sync)
        {
            EnsureUnlockedUnsafe();
            var toRemove = _index.Items.Where(i => !i.IsPinned).ToList();
            removed = toRemove.Count;
            foreach (var item in toRemove)
            {
                RetirePayloadUnsafe(item);
                DeleteThumbUnsafe(item.Id);
                _index.Items.Remove(item);
            }
            SaveIndexUnsafe();
        }

        if (removed > 0)
        {
            CompactStorage();
            VaultChanged?.Invoke();
        }
        return removed;
    }

    public void WipeAllData()
    {
        lock (_sync)
        {
            EnsureUnlockedUnsafe();
            _index = new VaultIndex();
            ClearThumbCacheUnsafe();

            CleanDirectory(DataDirectory);
            CleanDirectory(BlobsDirectory);
            CleanDirectory(ThumbsDirectory);
            EnsureDefaultFoldersUnsafe();
            SaveIndexUnsafe();
        }
        VaultChanged?.Invoke();
    }

    public long CompactStorage()
    {
        long reclaimed = 0;
        lock (_sync)
        {
            EnsureUnlockedUnsafe();
            var beforeBytes = GetDirectorySize(DataDirectory);

            var livePackItems = _index.Items
                .Where(i => i.StorageKind == ClipStorageKind.Pack)
                .OrderBy(i => i.PackIndex)
                .ThenBy(i => i.PackOffset)
                .ToList();

            var tempDir = Path.Combine(VaultDirectory, "data_compact_tmp");
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            Directory.CreateDirectory(tempDir);

            int newPackIdx = 0;
            FileStream? outStream = null;
            try
            {
                foreach (var item in livePackItems)
                {
                    var oldPath = GetPackPath(item.PackIndex);
                    if (!File.Exists(oldPath)) continue;

                    byte[] chunk = new byte[item.PackLength];
                    using (var inFs = new FileStream(oldPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        inFs.Seek(item.PackOffset, SeekOrigin.Begin);
                        ReadExact(inFs, chunk);
                    }

                    if (outStream == null || outStream.Length + chunk.Length > MaxPackFileBytes)
                    {
                        outStream?.Dispose();
                        outStream = new FileStream(
                            Path.Combine(tempDir, $"pack-{newPackIdx:D4}.vcp"),
                            FileMode.Create, FileAccess.Write, FileShare.None);
                        newPackIdx++;
                    }

                    int assignedIdx = newPackIdx - 1;
                    long newOffset = outStream.Length;
                    outStream.Write(chunk, 0, chunk.Length);

                    item.PackIndex = assignedIdx;
                    item.PackOffset = newOffset;
                }
            }
            finally
            {
                outStream?.Dispose();
            }

            // Replace old data directory atomically-ish
            CleanDirectory(DataDirectory);
            foreach (var f in Directory.GetFiles(tempDir, "*.vcp"))
            {
                File.Move(f, Path.Combine(DataDirectory, Path.GetFileName(f)), overwrite: true);
            }
            Directory.Delete(tempDir, true);

            _index.NextPackIndex = Math.Max(0, newPackIdx - 1);
            _index.PackDeadBytes.Clear();
            SaveIndexUnsafe();

            var afterBytes = GetDirectorySize(DataDirectory);
            reclaimed = Math.Max(0, beforeBytes - afterBytes);
        }

        VaultChanged?.Invoke();
        return reclaimed;
    }

    public VaultStats GetStats()
    {
        lock (_sync)
        {
            var stats = new VaultStats
            {
                TotalClips = _index.Items.Count,
                PinnedClips = _index.Items.Count(i => i.IsPinned),
                SensitiveClips = _index.Items.Count(i => i.IsSensitive),
                ImageClips = _index.Items.Count(i => i.Kind == ClipKind.Image),
                TotalRawBytes = _index.Items.Sum(i => i.RawByteSize),
                DeadPackBytes = _index.PackDeadBytes.Values.Sum(),
                FolderCount = _index.Folders.Count
            };

            if (Directory.Exists(DataDirectory))
            {
                var files = Directory.GetFiles(DataDirectory, "*.vcp", SearchOption.TopDirectoryOnly);
                stats.PackFileCount = files.Length;
                stats.DiskUsedBytes += files.Sum(f => new FileInfo(f).Length);
            }
            if (Directory.Exists(BlobsDirectory))
            {
                var files = Directory.GetFiles(BlobsDirectory, "*.vcb", SearchOption.AllDirectories);
                stats.BlobFileCount = files.Length;
                stats.DiskUsedBytes += files.Sum(f => new FileInfo(f).Length);
            }
            if (Directory.Exists(ThumbsDirectory))
            {
                stats.DiskUsedBytes += GetDirectorySize(ThumbsDirectory);
            }
            if (File.Exists(IndexFilePath))
                stats.DiskUsedBytes += new FileInfo(IndexFilePath).Length;

            return stats;
        }
    }

    public void ExportEncryptedBackup(string outputPath, string passphrase, IEnumerable<string>? onlyIds = null)
    {
        if (string.IsNullOrWhiteSpace(passphrase))
            throw new ArgumentException("Backup passphrase is required.", nameof(passphrase));

        using var ms = new MemoryStream();
        using (var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            lock (_sync)
            {
                EnsureUnlockedUnsafe();
                var idFilter = onlyIds != null ? new HashSet<string>(onlyIds, StringComparer.Ordinal) : null;
                var items = idFilter == null
                    ? _index.Items.ToList()
                    : _index.Items.Where(i => idFilter.Contains(i.Id)).ToList();

                var folderJson = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(_index.Folders));
                bw.Write(folderJson.Length);
                bw.Write(folderJson);

                bw.Write(items.Count);
                foreach (var item in items)
                {
                    var itemJson = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(item));
                    bw.Write(itemJson.Length);
                    bw.Write(itemJson);

                    var encPayload = ReadEncryptedPayloadUnsafe(item);
                    var plainPayload = _cipher.Decrypt(encPayload, BuildPayloadAad(item.Id));
                    try
                    {
                        bw.Write(plainPayload.Length);
                        bw.Write(plainPayload);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(plainPayload);
                    }

                    byte[]? thumb = null;
                    if (item.HasThumbnail)
                    {
                        var tp = GetThumbPath(item.Id);
                        if (File.Exists(tp))
                            thumb = _cipher.Decrypt(File.ReadAllBytes(tp), BuildThumbAad(item.Id));
                    }
                    bw.Write(thumb?.Length ?? 0);
                    if (thumb != null) bw.Write(thumb);
                }
            }
            bw.Flush();
        }

        var raw = ms.ToArray();
        try
        {
            var encrypted = VaultCipher.EncryptWithPassphrase(raw, passphrase, BackupAad);
            File.WriteAllBytes(outputPath, encrypted);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(raw);
        }
    }

    public int ImportEncryptedBackup(string inputPath, string passphrase)
    {
        var encrypted = File.ReadAllBytes(inputPath);
        var raw = VaultCipher.DecryptWithPassphrase(encrypted, passphrase, BackupAad);
        int imported = 0;

        try
        {
            using var ms = new MemoryStream(raw, writable: false);
            using var br = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true);

            int folderLen = br.ReadInt32();
            var folders = JsonSerializer.Deserialize<List<ClipFolder>>(br.ReadBytes(folderLen)) ?? new();

            int count = br.ReadInt32();
            lock (_sync)
            {
                EnsureUnlockedUnsafe();
                foreach (var f in folders)
                {
                    if (!_index.Folders.Any(existing => existing.Id == f.Id))
                        _index.Folders.Add(f);
                }

                for (int i = 0; i < count; i++)
                {
                    int itemLen = br.ReadInt32();
                    var item = JsonSerializer.Deserialize<ClipItem>(br.ReadBytes(itemLen))
                        ?? throw new InvalidDataException("Corrupt clip metadata in backup.");

                    int payloadLen = br.ReadInt32();
                    var payloadBytes = br.ReadBytes(payloadLen);

                    int thumbLen = br.ReadInt32();
                    byte[]? thumbBytes = thumbLen > 0 ? br.ReadBytes(thumbLen) : null;

                    if (_index.Items.Any(existing => existing.HashHex == item.HashHex))
                    {
                        CryptographicOperations.ZeroMemory(payloadBytes);
                        continue;
                    }

                    item.Id = Guid.NewGuid().ToString("N");
                    try
                    {
                        WriteEncryptedPayloadUnsafe(item, payloadBytes);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(payloadBytes);
                    }

                    if (thumbBytes != null)
                    {
                        WriteEncryptedThumbUnsafe(item.Id, thumbBytes);
                        item.HasThumbnail = true;
                    }
                    else
                    {
                        item.HasThumbnail = false;
                    }

                    _index.Items.Add(item);
                    imported++;
                }

                _index.Items = _index.Items.OrderByDescending(i => i.LastUsedUtcTicks).ToList();
                SaveIndexUnsafe();
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(raw);
        }

        if (imported > 0) VaultChanged?.Invoke();
        return imported;
    }

    public void RelocateVault(string newDirectory)
    {
        if (string.IsNullOrWhiteSpace(newDirectory))
            throw new ArgumentException("Target directory cannot be empty.");

        var fullTarget = Path.GetFullPath(newDirectory);
        lock (_sync)
        {
            if (string.Equals(fullTarget, Path.GetFullPath(VaultDirectory), StringComparison.OrdinalIgnoreCase))
                return;

            Directory.CreateDirectory(fullTarget);
            CopyDirectoryRecursive(VaultDirectory, fullTarget);

            VaultDirectory = fullTarget;
            Settings.VaultDirectory = fullTarget;
            EnsureDirectories();
            SaveSettings(Settings);
        }

        VaultChanged?.Invoke();
    }

    public void LogError(string context, Exception ex)
    {
        try
        {
            Directory.CreateDirectory(LogsDirectory);
            var logFile = Path.Combine(LogsDirectory, "vaultclip.log");
            var line = $"[{DateTime.UtcNow:O}] {context}: {ex.GetType().Name} - {ex.Message}{Environment.NewLine}";
            File.AppendAllText(logFile, line, Encoding.UTF8);
        }
        catch
        {
            // Never throw from logging
        }
    }

    private void WriteEncryptedPayloadUnsafe(ClipItem item, byte[] plaintext)
    {
        var aad = BuildPayloadAad(item.Id);
        var encrypted = _cipher.Encrypt(plaintext, aad);
        item.EncryptedByteSize = encrypted.Length;

        if (encrypted.Length <= PackThresholdBytes)
        {
            item.StorageKind = ClipStorageKind.Pack;
            int packIdx = _index.NextPackIndex;
            string packPath = GetPackPath(packIdx);

            if (File.Exists(packPath) && new FileInfo(packPath).Length + encrypted.Length > MaxPackFileBytes)
            {
                packIdx++;
                _index.NextPackIndex = packIdx;
                packPath = GetPackPath(packIdx);
            }

            using var fs = new FileStream(packPath, FileMode.Append, FileAccess.Write, FileShare.Read);
            item.PackIndex = packIdx;
            item.PackOffset = fs.Position;
            item.PackLength = encrypted.Length;
            fs.Write(encrypted, 0, encrypted.Length);
        }
        else
        {
            item.StorageKind = ClipStorageKind.Blob;
            var blobPath = GetBlobPath(item.Id);
            Directory.CreateDirectory(Path.GetDirectoryName(blobPath)!);
            File.WriteAllBytes(blobPath, encrypted);
        }
    }

    private byte[] ReadEncryptedPayloadUnsafe(ClipItem item)
    {
        if (item.StorageKind == ClipStorageKind.Pack)
        {
            var packPath = GetPackPath(item.PackIndex);
            if (!File.Exists(packPath))
                throw new FileNotFoundException("Encrypted pack file missing.", packPath);

            var buffer = new byte[item.PackLength];
            using var fs = new FileStream(packPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            fs.Seek(item.PackOffset, SeekOrigin.Begin);
            ReadExact(fs, buffer);
            return buffer;
        }
        else
        {
            var blobPath = GetBlobPath(item.Id);
            if (!File.Exists(blobPath))
                throw new FileNotFoundException("Encrypted blob file missing.", blobPath);
            return File.ReadAllBytes(blobPath);
        }
    }

    private void RetirePayloadUnsafe(ClipItem item)
    {
        if (item.StorageKind == ClipStorageKind.Pack)
        {
            _index.PackDeadBytes.TryGetValue(item.PackIndex, out var dead);
            _index.PackDeadBytes[item.PackIndex] = dead + item.PackLength;
        }
        else
        {
            var blobPath = GetBlobPath(item.Id);
            if (File.Exists(blobPath))
                File.Delete(blobPath);
        }
    }

    private void WriteEncryptedThumbUnsafe(string id, byte[] pngBytes)
    {
        var path = GetThumbPath(id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var enc = _cipher.Encrypt(pngBytes, BuildThumbAad(id));
        File.WriteAllBytes(path, enc);
    }

    private void DeleteThumbUnsafe(string id)
    {
        _thumbLru.Remove(id);
        _thumbLruOrder.Remove(id);
        var path = GetThumbPath(id);
        if (File.Exists(path)) File.Delete(path);
    }

    private void EnforceLimitsUnsafe()
    {
        // Age-based retention (never prune pinned items)
        if (Settings.RetentionDays > 0)
        {
            var cutoff = DateTime.UtcNow.AddDays(-Settings.RetentionDays).Ticks;
            var expired = _index.Items.Where(i => !i.IsPinned && i.LastUsedUtcTicks < cutoff).ToList();
            foreach (var item in expired)
            {
                RetirePayloadUnsafe(item);
                DeleteThumbUnsafe(item.Id);
                _index.Items.Remove(item);
            }
        }

        // Count-based retention
        if (Settings.MaxItems > 0)
        {
            var unpinned = _index.Items.Where(i => !i.IsPinned).OrderByDescending(i => i.LastUsedUtcTicks).ToList();
            int allowedUnpinned = Math.Max(0, Settings.MaxItems - _index.Items.Count(i => i.IsPinned));
            if (unpinned.Count > allowedUnpinned)
            {
                foreach (var item in unpinned.Skip(allowedUnpinned))
                {
                    RetirePayloadUnsafe(item);
                    DeleteThumbUnsafe(item.Id);
                    _index.Items.Remove(item);
                }
            }
        }

        // Size-based retention
        if (Settings.MaxTotalMb > 0)
        {
            long maxBytes = Settings.MaxTotalMb * 1024L * 1024L;
            long total = _index.Items.Sum(i => i.EncryptedByteSize);
            if (total > maxBytes)
            {
                var unpinnedOldest = _index.Items.Where(i => !i.IsPinned).OrderBy(i => i.LastUsedUtcTicks).ToList();
                foreach (var item in unpinnedOldest)
                {
                    if (total <= maxBytes) break;
                    total -= item.EncryptedByteSize;
                    RetirePayloadUnsafe(item);
                    DeleteThumbUnsafe(item.Id);
                    _index.Items.Remove(item);
                }
            }
        }
    }

    private bool ShouldAutoCompactUnsafe()
    {
        long dead = _index.PackDeadBytes.Values.Sum();
        if (dead < 8L * 1024 * 1024) return false;
        long totalPack = GetDirectorySize(DataDirectory);
        return totalPack > 0 && (double)dead / totalPack > 0.40;
    }

    private void LoadIndexUnsafe()
    {
        if (!File.Exists(IndexFilePath))
        {
            _index = new VaultIndex();
            return;
        }

        try
        {
            var enc = File.ReadAllBytes(IndexFilePath);
            var json = _cipher.Decrypt(enc, IndexAad);
            try
            {
                _index = JsonSerializer.Deserialize<VaultIndex>(json) ?? new VaultIndex();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(json);
            }
        }
        catch (Exception ex)
        {
            LogError("LoadIndex", ex);
            var bak = IndexFilePath + ".bak";
            if (File.Exists(bak))
            {
                var enc = File.ReadAllBytes(bak);
                var json = _cipher.Decrypt(enc, IndexAad);
                try
                {
                    _index = JsonSerializer.Deserialize<VaultIndex>(json) ?? new VaultIndex();
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(json);
                }
            }
            else
            {
                _index = new VaultIndex();
            }
        }
    }

    private void SaveIndexUnsafe()
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(_index);
        byte[] enc;
        try
        {
            enc = _cipher.Encrypt(json, IndexAad);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(json);
        }

        var tmp = IndexFilePath + ".tmp";
        var bak = IndexFilePath + ".bak";
        File.WriteAllBytes(tmp, enc);
        if (File.Exists(IndexFilePath))
            File.Replace(tmp, IndexFilePath, bak);
        else
            File.Move(tmp, IndexFilePath);
    }

    private void EnsureDefaultFoldersUnsafe()
    {
        if (_index.Folders.Count > 0) return;
        _index.Folders.Add(new ClipFolder { Name = "Snippets", ColorHex = "#5B8CFF" });
        _index.Folders.Add(new ClipFolder { Name = "Work", ColorHex = "#2DD4A0" });
        SaveIndexUnsafe();
    }

    private AppSettings LoadSettings()
    {
        try
        {
            var target = File.Exists(ConfigFilePath)
                ? ConfigFilePath
                : (!_isExplicitDir ? GetBootstrapConfigPath() : ConfigFilePath);
            if (File.Exists(target))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(target));
                if (s != null) return s;
            }
        }
        catch (Exception ex)
        {
            LogError("LoadSettings", ex);
        }

        var defaults = new AppSettings { VaultDirectory = VaultDirectory };
        WriteSettingsFile(ConfigFilePath, defaults);
        return defaults;
    }

    private static void WriteSettingsFile(string path, AppSettings settings)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, json, Encoding.UTF8);
        if (File.Exists(path))
            File.Replace(tmp, path, path + ".bak");
        else
            File.Move(tmp, path);
    }

    private void ClearThumbCacheUnsafe()
    {
        _thumbLru.Clear();
        _thumbLruOrder.Clear();
    }

    private void EnsureUnlockedUnsafe()
    {
        if (!_cipher.IsUnlocked) throw new InvalidOperationException("Vault is locked.");
    }

    private string GetPackPath(int packIndex) => Path.Combine(DataDirectory, $"pack-{packIndex:D4}.vcp");

    private string GetBlobPath(string id)
    {
        var shard = id.Length >= 2 ? id[..2] : "00";
        return Path.Combine(BlobsDirectory, shard, $"{id}.vcb");
    }

    private string GetThumbPath(string id)
    {
        var shard = id.Length >= 2 ? id[..2] : "00";
        return Path.Combine(ThumbsDirectory, shard, $"{id}.vct");
    }

    private static byte[] BuildPayloadAad(string id) => Encoding.UTF8.GetBytes($"VAULTCLIP:PAYLOAD:{id}:v1");
    private static byte[] BuildThumbAad(string id) => Encoding.UTF8.GetBytes($"VAULTCLIP:THUMB:{id}:v1");

    private static void ReadExact(Stream s, byte[] buffer)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = s.Read(buffer, offset, buffer.Length - offset);
            if (read == 0) throw new EndOfStreamException("Unexpected end of encrypted pack file.");
            offset += read;
        }
    }

    private static long GetDirectorySize(string dir)
    {
        if (!Directory.Exists(dir)) return 0;
        long total = 0;
        foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            total += new FileInfo(file).Length;
        return total;
    }

    private static void CleanDirectory(string dir)
    {
        if (!Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
            return;
        }
        foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
        {
            try { File.Delete(f); } catch { }
        }
        foreach (var d in Directory.GetDirectories(dir))
        {
            try { Directory.Delete(d, true); } catch { }
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            File.Copy(file, Path.Combine(targetDir, Path.GetFileName(file)), overwrite: true);
        }
        foreach (var dir in Directory.GetDirectories(sourceDir))
        {
            CopyDirectoryRecursive(dir, Path.Combine(targetDir, Path.GetFileName(dir)));
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_sync)
        {
            ClearThumbCacheUnsafe();
            _cipher?.Dispose();
        }
    }
}
