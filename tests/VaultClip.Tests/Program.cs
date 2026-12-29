using System.IO;
using System.Security.Cryptography;
using System.Text;
using VaultClip.Crypto;
using VaultClip.Models;
using VaultClip.Services;
using VaultClip.Storage;

namespace VaultClip.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static int Main()
    {
        Console.WriteLine("=== VaultClip Automated Verification Suite ===");

        Run("AES-256-GCM roundtrip & tamper/AAD rejection", TestCipherTamperDetection);
        Run("DPAPI vault.key create, reload, and unlock", TestDpapiPersistence);
        Run("Passphrase wrap, lock zeroize, wrong reject, unlock, revert DPAPI", TestPassphraseMode);
        Run("ClipPayload binary roundtrip (all formats)", TestPayloadRoundtrip);
        Run("VaultStore auto-folders, pack+blob, dedup, zero-plaintext audit", TestVaultStoreAndNoPlaintext);
        Run("VaultStore edit, pin, folders, ClearUnpinned & compaction", TestVaultEditAndCompaction);
        Run("Encrypted .vcbak backup export & import", TestEncryptedBackup);
        Run("ContentClassifier (colors, URLs, code, secrets, Luhn)", TestClassifier);
        Run("GlobalHotkeyService hotkey parser", TestHotkeyParser);

        Console.WriteLine($"\nSummary: {_passed} passed, {_failed} failed.");
        return _failed == 0 ? 0 : 1;
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            _passed++;
            Console.WriteLine($"  [PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"  [FAIL] {name}: {ex.GetType().Name} - {ex.Message}");
        }
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception(msg);
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "VaultClipTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CleanupDir(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }

    private static void TestCipherTamperDetection()
    {
        using var cipher = VaultCipher.CreateInMemoryForTests();
        var plain = Encoding.UTF8.GetBytes("TOP_SECRET_CLIPBOARD_DATA_12345");
        var aad = Encoding.UTF8.GetBytes("VAULTCLIP:PAYLOAD:abc:v1");
        var env = cipher.Encrypt(plain, aad);

        var dec = cipher.Decrypt(env, aad);
        Assert(dec.SequenceEqual(plain), "Decrypted bytes did not match plaintext.");

        // Tamper ciphertext
        var badCt = env.ToArray();
        badCt[^1] ^= 0x01;
        ExpectThrows<CryptographicException>(() => cipher.Decrypt(badCt, aad), "Tampered ciphertext must fail.");

        // Tamper nonce
        var badNonce = env.ToArray();
        badNonce[5] ^= 0x80;
        ExpectThrows<CryptographicException>(() => cipher.Decrypt(badNonce, aad), "Tampered nonce must fail.");

        // Wrong AAD
        var wrongAad = Encoding.UTF8.GetBytes("VAULTCLIP:PAYLOAD:xyz:v1");
        ExpectThrows<CryptographicException>(() => cipher.Decrypt(env, wrongAad), "Wrong AAD must fail.");
    }

    private static void TestDpapiPersistence()
    {
        var dir = NewTempDir();
        try
        {
            var keyPath = Path.Combine(dir, "vault.key");
            var sample = Encoding.UTF8.GetBytes("persist-me");
            var aad = Encoding.UTF8.GetBytes("test-aad");

            byte[] encrypted;
            using (var meta = VaultCipher.LoadOrCreateKeyFile(keyPath, out var c1) is var m ? c1 : null)
            {
                Assert(meta!.IsUnlocked, "DPAPI cipher should unlock immediately.");
                encrypted = meta.Encrypt(sample, aad);
            }

            VaultCipher.LoadOrCreateKeyFile(keyPath, out var c2);
            using (c2)
            {
                Assert(c2.IsUnlocked, "Reloaded DPAPI cipher should unlock.");
                var dec = c2.Decrypt(encrypted, aad);
                Assert(dec.SequenceEqual(sample), "Reloaded DPAPI key failed to decrypt.");
            }
        }
        finally { CleanupDir(dir); }
    }

    private static void TestPassphraseMode()
    {
        var dir = NewTempDir();
        try
        {
            var keyPath = Path.Combine(dir, "vault.key");
            VaultCipher.LoadOrCreateKeyFile(keyPath, out var c1);
            byte[] encrypted;
            using (c1)
            {
                var aad = Encoding.UTF8.GetBytes("aad");
                encrypted = c1.Encrypt(Encoding.UTF8.GetBytes("secret-value"), aad);
                c1.SetPassphrase(keyPath, "MyStrongPass!99");
                c1.Lock();
                Assert(!c1.IsUnlocked, "Locked cipher must report locked.");
            }

            var meta = VaultCipher.LoadOrCreateKeyFile(keyPath, out var c2);
            using (c2)
            {
                Assert(!c2.IsUnlocked, "Passphrase-mode cipher must start locked.");
                Assert(!c2.TryUnlockWithPassphrase(meta, "WrongPass"), "Wrong passphrase must fail.");
                Assert(c2.TryUnlockWithPassphrase(meta, "MyStrongPass!99"), "Correct passphrase must unlock.");
                var dec = c2.Decrypt(encrypted, Encoding.UTF8.GetBytes("aad"));
                Assert(Encoding.UTF8.GetString(dec) == "secret-value", "Decryption after passphrase unlock failed.");

                // Revert to DPAPI
                c2.RemovePassphraseUseDpapi(keyPath);
            }

            VaultCipher.LoadOrCreateKeyFile(keyPath, out var c3);
            using (c3)
            {
                Assert(c3.IsUnlocked && c3.Mode == KeyProtectionMode.Dpapi, "Revert to DPAPI failed.");
            }
        }
        finally { CleanupDir(dir); }
    }

    private static void TestPayloadRoundtrip()
    {
        using var orig = new ClipPayload
        {
            Text = "Hello 🌍 VaultClip",
            Html = "<b>Hello</b>",
            Rtf = @"{\rtf1 Hello}",
            ImagePng = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3, 4 },
            Files = new List<string> { @"C:\test\file1.txt", @"D:\docs\report.pdf" },
            DropEffect = 2,
            ExtraFormats = new Dictionary<string, byte[]> { ["CustomFmt"] = new byte[] { 9, 8, 7, 6 } }
        };

        var bytes = orig.Serialize();
        using var back = ClipPayload.Deserialize(bytes);

        Assert(back.Text == orig.Text, "Text mismatch.");
        Assert(back.Html == orig.Html, "HTML mismatch.");
        Assert(back.Rtf == orig.Rtf, "RTF mismatch.");
        Assert(back.ImagePng!.SequenceEqual(orig.ImagePng!), "Image mismatch.");
        Assert(back.Files!.SequenceEqual(orig.Files!), "Files mismatch.");
        Assert(back.DropEffect == 2, "DropEffect mismatch.");
        Assert(back.ExtraFormats!["CustomFmt"].SequenceEqual(new byte[] { 9, 8, 7, 6 }), "Extra format mismatch.");
    }

    private static void TestVaultStoreAndNoPlaintext()
    {
        var dir = NewTempDir();
        try
        {
            using var store = new VaultStore(dir);
            store.Initialize();

            // Verify auto-created folders
            Assert(Directory.Exists(store.DataDirectory), "data folder not auto-created.");
            Assert(Directory.Exists(store.BlobsDirectory), "blobs folder not auto-created.");
            Assert(Directory.Exists(store.ThumbsDirectory), "thumbs folder not auto-created.");
            Assert(File.Exists(store.KeyFilePath), "vault.key not auto-created.");

            // Small pack clip
            const string needleSmall = "ULTRA_UNIQUE_PLAINTEXT_MARKER_991188";
            using (var p1 = new ClipPayload { Text = needleSmall })
            {
                var i1 = new ClipItem
                {
                    Kind = ClipKind.Text,
                    Preview = needleSmall,
                    SourceApp = "Notepad",
                    HashHex = ContentClassifier.ComputePayloadHash(p1)
                };
                var (saved, dedup) = store.AddOrBumpClip(i1, p1);
                Assert(!dedup, "First insert should not be deduped.");
                Assert(saved.StorageKind == ClipStorageKind.Pack, "Small clip should use Pack storage.");

                // Re-insert same content -> should deduplicate
                var i1Dup = new ClipItem { HashHex = i1.HashHex, SourceApp = "VS Code" };
                var (bumped, dedup2) = store.AddOrBumpClip(i1Dup, p1);
                Assert(dedup2 && bumped.UseCount == 2, "Duplicate clip should bump existing item.");
            }

            // Large blob clip (>128 KB)
            var largeText = "LARGE_SECRET_NEEDLE_776655_" + new string('A', 180_000);
            using (var p2 = new ClipPayload { Text = largeText })
            {
                var i2 = new ClipItem
                {
                    Kind = ClipKind.Text,
                    Preview = "LARGE_SECRET_NEEDLE_776655",
                    HashHex = ContentClassifier.ComputePayloadHash(p2)
                };
                var (savedLarge, _) = store.AddOrBumpClip(i2, p2);
                Assert(savedLarge.StorageKind == ClipStorageKind.Blob, "Large clip should use Blob storage.");

                using var decLarge = store.LoadPayload(savedLarge);
                Assert(decLarge.Text == largeText, "Large blob decryption mismatch.");
            }

            // Verify ZERO plaintext appears anywhere on disk!
            var needleBytes = Encoding.UTF8.GetBytes("ULTRA_UNIQUE_PLAINTEXT_MARKER_991188");
            var largeBytes = Encoding.UTF8.GetBytes("LARGE_SECRET_NEEDLE_776655");
            foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                if (Path.GetExtension(file) == ".json") continue;
                var raw = File.ReadAllBytes(file);
                Assert(!ContainsSequence(raw, needleBytes), $"Plaintext leaked in {Path.GetFileName(file)}!");
                Assert(!ContainsSequence(raw, largeBytes), $"Large plaintext leaked in {Path.GetFileName(file)}!");
            }
        }
        finally { CleanupDir(dir); }
    }

    private static void TestVaultEditAndCompaction()
    {
        var dir = NewTempDir();
        try
        {
            using var store = new VaultStore(dir);
            store.Initialize();

            var folder = store.CreateFolder("Favorites", "#2DD4A0");
            var ids = new List<string>();
            for (int i = 0; i < 40; i++)
            {
                using var p = new ClipPayload { Text = $"Clip #{i}: " + new string('X', 20_000) };
                var item = new ClipItem { Kind = ClipKind.Text, Preview = $"Clip #{i}", HashHex = ContentClassifier.ComputePayloadHash(p) };
                var (saved, _) = store.AddOrBumpClip(item, p);
                ids.Add(saved.Id);
            }

            // Pin #0 and edit it
            store.SetPinned(ids[0], true);
            store.SetFolder(ids[0], folder.Id);
            store.SetTags(ids[0], new[] { "alpha", "beta", "alpha" });
            store.UpdateTextContent(store.GetItemsSnapshot().First(i => i.Id == ids[0]), "EDITED_PINNED_VALUE");

            int removed = store.ClearUnpinned();
            Assert(removed == 39, $"Expected 39 removed, got {removed}.");

            var remaining = store.GetItemsSnapshot();
            Assert(remaining.Count == 1 && remaining[0].IsPinned, "Pinned item must survive ClearUnpinned.");
            Assert(remaining[0].Tags.Count == 2, "Tags should be deduplicated.");
            Assert(remaining[0].FolderId == folder.Id, "Folder assignment lost.");

            using var dec = store.LoadPayload(remaining[0]);
            Assert(dec.Text == "EDITED_PINNED_VALUE", "Edited text mismatch after compaction.");

            var stats = store.GetStats();
            Assert(stats.DeadPackBytes == 0, "Compaction should zero dead pack bytes.");
            Assert(stats.DiskUsedBytes < 10_000, $"Pack file should shrink after compaction (was {stats.DiskUsedBytes} bytes).");
        }
        finally { CleanupDir(dir); }
    }

    private static void TestEncryptedBackup()
    {
        var dirA = NewTempDir();
        var dirB = NewTempDir();
        try
        {
            var bakPath = Path.Combine(dirA, "export.vcbak");
            using (var sA = new VaultStore(dirA))
            {
                sA.Initialize();
                sA.CreateFolder("Synced", "#A78BFA");
                using var p = new ClipPayload { Text = "BACKUP_ITEM_ALPHA" };
                sA.AddOrBumpClip(new ClipItem { Preview = "BACKUP_ITEM_ALPHA", HashHex = ContentClassifier.ComputePayloadHash(p) }, p);
                sA.ExportEncryptedBackup(bakPath, "BackupPass!42");
            }

            using (var sB = new VaultStore(dirB))
            {
                sB.Initialize();
                ExpectThrows<CryptographicException>(() => sB.ImportEncryptedBackup(bakPath, "BadPass"), "Wrong backup passphrase must fail.");
                int imported = sB.ImportEncryptedBackup(bakPath, "BackupPass!42");
                Assert(imported == 1, $"Expected 1 imported clip, got {imported}.");
                Assert(sB.GetFoldersSnapshot().Any(f => f.Name == "Synced"), "Folder not restored from backup.");
                using var p = sB.LoadPayload(sB.GetItemsSnapshot()[0]);
                Assert(p.Text == "BACKUP_ITEM_ALPHA", "Restored backup text mismatch.");
            }
        }
        finally { CleanupDir(dirA); CleanupDir(dirB); }
    }

    private static void TestClassifier()
    {
        Assert(ContentClassifier.ClassifyText("#5b8cff", out var hex) == ClipKind.Color && hex == "#5B8CFF", "Hex color failed.");
        Assert(ContentClassifier.ClassifyText("rgb(255, 0, 128)", out var rgbHex) == ClipKind.Color && rgbHex == "#FF0080", "RGB color failed.");
        Assert(ContentClassifier.ClassifyText("https://example.com/path?a=1", out _) == ClipKind.Link, "URL classification failed.");
        Assert(ContentClassifier.ClassifyText("{\"hello\": \"world\", \"n\": 1}", out _) == ClipKind.Code, "JSON code classification failed.");
        Assert(ContentClassifier.ClassifyText("using System;\npublic class Foo {\n  public void Bar() {}\n}", out _) == ClipKind.Code, "C# code classification failed.");
        Assert(ContentClassifier.IsLikelySensitive("sk-proj-1234567890abcdefghijklmnop"), "API key detection failed.");
        Assert(ContentClassifier.IsLikelySensitive("4532 0151 1283 0366"), "Luhn test card detection failed.");
        Assert(!ContentClassifier.IsLikelySensitive("1234 5678 9012 3456"), "Invalid Luhn number must not trigger false positive.");
    }

    private static void TestHotkeyParser()
    {
        Assert(GlobalHotkeyService.TryParseHotkey("Ctrl+Shift+V", out uint m1, out uint vk1) && m1 == 6 && vk1 == 'V', "Ctrl+Shift+V parse failed.");
        Assert(GlobalHotkeyService.TryParseHotkey("Ctrl+Alt+V", out uint m2, out uint vk2) && m2 == 3 && vk2 == 'V', "Ctrl+Alt+V parse failed.");
        Assert(GlobalHotkeyService.TryParseHotkey("Alt+F2", out uint m3, out uint vk3) && m3 == 1 && vk3 == 0x71, "Alt+F2 parse failed.");
        Assert(!GlobalHotkeyService.TryParseHotkey("JustV", out _, out _), "Modifierless hotkey must fail.");
    }

    private static bool ContainsSequence(byte[] haystack, byte[] needle)
    {
        if (needle.Length > haystack.Length) return false;
        for (int i = 0; i <= haystack.Length - needle.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j]) { match = false; break; }
            }
            if (match) return true;
        }
        return false;
    }

    private static void ExpectThrows<T>(Action act, string msg) where T : Exception
    {
        try
        {
            act();
        }
        catch (T)
        {
            return;
        }
        throw new Exception(msg);
    }
}
