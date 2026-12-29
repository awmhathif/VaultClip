using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VaultClip.Crypto;

public enum KeyProtectionMode
{
    Dpapi = 0,
    Passphrase = 1
}

public sealed class VaultKeyMetadata
{
    public int Version { get; set; } = 1;
    public KeyProtectionMode Mode { get; set; } = KeyProtectionMode.Dpapi;
    public string WrappedKeyBase64 { get; set; } = string.Empty;
    public string SaltBase64 { get; set; } = string.Empty;
    public int Iterations { get; set; } = 310_000;
    public string KeyCheckBase64 { get; set; } = string.Empty;
    public long CreatedUtcTicks { get; set; } = DateTime.UtcNow.Ticks;
}

internal static class DpapiHelper
{
    private const uint CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public static byte[] Protect(byte[] plaintext, byte[] entropy)
    {
        var inHandle = GCHandle.Alloc(plaintext, GCHandleType.Pinned);
        var entHandle = GCHandle.Alloc(entropy, GCHandleType.Pinned);
        DATA_BLOB outBlob = default;

        try
        {
            var inBlob = new DATA_BLOB { cbData = plaintext.Length, pbData = inHandle.AddrOfPinnedObject() };
            var entBlob = new DATA_BLOB { cbData = entropy.Length, pbData = entHandle.AddrOfPinnedObject() };

            if (!CryptProtectData(ref inBlob, "VaultClip DEK", ref entBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out outBlob))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "DPAPI CryptProtectData failed.");

            var result = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
            return result;
        }
        finally
        {
            inHandle.Free();
            entHandle.Free();
            if (outBlob.pbData != IntPtr.Zero)
                LocalFree(outBlob.pbData);
        }
    }

    public static byte[] Unprotect(byte[] ciphertext, byte[] entropy)
    {
        var inHandle = GCHandle.Alloc(ciphertext, GCHandleType.Pinned);
        var entHandle = GCHandle.Alloc(entropy, GCHandleType.Pinned);
        DATA_BLOB outBlob = default;

        try
        {
            var inBlob = new DATA_BLOB { cbData = ciphertext.Length, pbData = inHandle.AddrOfPinnedObject() };
            var entBlob = new DATA_BLOB { cbData = entropy.Length, pbData = entHandle.AddrOfPinnedObject() };

            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out outBlob))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "DPAPI CryptUnprotectData failed.");

            var result = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
            return result;
        }
        finally
        {
            inHandle.Free();
            entHandle.Free();
            if (outBlob.pbData != IntPtr.Zero)
                LocalFree(outBlob.pbData);
        }
    }
}

public sealed class VaultCipher : IDisposable
{
    public const int KeySize = 32;   // 256-bit AES
    public const int NonceSize = 12; // 96-bit GCM nonce
    public const int TagSize = 16;   // 128-bit GCM auth tag
    public const int DefaultIterations = 310_000;

    private static readonly byte[] EnvelopeMagic = { (byte)'V', (byte)'C', (byte)'E', (byte)'1' };
    private static readonly byte[] BackupMagic = { (byte)'V', (byte)'C', (byte)'B', (byte)'1' };
    private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("VaultClip.MasterKey.DPAPI.v1");
    private static readonly byte[] KeyWrapAad = Encoding.UTF8.GetBytes("VAULTCLIP:KEYWRAP:v1");
    private static readonly byte[] KeyCheckAad = Encoding.UTF8.GetBytes("VAULTCLIP:KEYCHECK:v1");
    private static readonly byte[] KeyCheckPayload = Encoding.UTF8.GetBytes("VAULTCLIP_OK_v1");

    private byte[]? _dek;
    private readonly object _sync = new();

    public KeyProtectionMode Mode { get; private set; } = KeyProtectionMode.Dpapi;
    public bool IsUnlocked
    {
        get { lock (_sync) return _dek != null; }
    }

    public bool RequiresPassphrase => Mode == KeyProtectionMode.Passphrase;

    public static VaultKeyMetadata LoadOrCreateKeyFile(string keyFilePath, out VaultCipher cipher)
    {
        var dir = Path.GetDirectoryName(keyFilePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        if (!File.Exists(keyFilePath))
        {
            var newDek = RandomNumberGenerator.GetBytes(KeySize);
            try
            {
                var wrapped = DpapiHelper.Protect(newDek, DpapiEntropy);
                var check = EncryptRaw(newDek, KeyCheckPayload, KeyCheckAad);
                var meta = new VaultKeyMetadata
                {
                    Version = 1,
                    Mode = KeyProtectionMode.Dpapi,
                    WrappedKeyBase64 = Convert.ToBase64String(wrapped),
                    KeyCheckBase64 = Convert.ToBase64String(check),
                    CreatedUtcTicks = DateTime.UtcNow.Ticks
                };
                SaveMetadata(keyFilePath, meta);
                cipher = new VaultCipher();
                cipher.SetUnlockedKey(newDek, KeyProtectionMode.Dpapi);
                return meta;
            }
            catch
            {
                CryptographicOperations.ZeroMemory(newDek);
                throw;
            }
        }

        var loaded = JsonSerializer.Deserialize<VaultKeyMetadata>(File.ReadAllText(keyFilePath))
            ?? throw new InvalidDataException("Corrupted vault.key metadata.");

        cipher = new VaultCipher { Mode = loaded.Mode };
        if (loaded.Mode == KeyProtectionMode.Dpapi)
        {
            var wrapped = Convert.FromBase64String(loaded.WrappedKeyBase64);
            var dek = DpapiHelper.Unprotect(wrapped, DpapiEntropy);
            VerifyKeyCheck(dek, loaded.KeyCheckBase64);
            cipher.SetUnlockedKey(dek, KeyProtectionMode.Dpapi);
        }

        return loaded;
    }

    public static VaultCipher CreateInMemoryForTests()
    {
        var c = new VaultCipher();
        c.SetUnlockedKey(RandomNumberGenerator.GetBytes(KeySize), KeyProtectionMode.Dpapi);
        return c;
    }

    public bool TryUnlockWithPassphrase(VaultKeyMetadata meta, string passphrase)
    {
        if (meta.Mode != KeyProtectionMode.Passphrase) return IsUnlocked;
        if (string.IsNullOrEmpty(passphrase)) return false;

        var salt = Convert.FromBase64String(meta.SaltBase64);
        var wrapped = Convert.FromBase64String(meta.WrappedKeyBase64);
        var kek = DeriveKey(passphrase, salt, meta.Iterations);
        byte[]? dek = null;
        try
        {
            dek = DecryptRaw(kek, wrapped, KeyWrapAad);
            VerifyKeyCheck(dek, meta.KeyCheckBase64);
            SetUnlockedKey(dek, KeyProtectionMode.Passphrase);
            dek = null; // owned by cipher now
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
            if (dek != null) CryptographicOperations.ZeroMemory(dek);
        }
    }

    public VaultKeyMetadata SetPassphrase(string keyFilePath, string newPassphrase)
    {
        if (string.IsNullOrWhiteSpace(newPassphrase))
            throw new ArgumentException("Passphrase cannot be empty.", nameof(newPassphrase));

        byte[] dekCopy = GetDekCopy();
        byte[] salt = RandomNumberGenerator.GetBytes(32);
        byte[] kek = DeriveKey(newPassphrase, salt, DefaultIterations);

        try
        {
            var wrapped = EncryptRaw(kek, dekCopy, KeyWrapAad);
            var check = EncryptRaw(dekCopy, KeyCheckPayload, KeyCheckAad);
            var meta = new VaultKeyMetadata
            {
                Version = 1,
                Mode = KeyProtectionMode.Passphrase,
                WrappedKeyBase64 = Convert.ToBase64String(wrapped),
                SaltBase64 = Convert.ToBase64String(salt),
                Iterations = DefaultIterations,
                KeyCheckBase64 = Convert.ToBase64String(check),
                CreatedUtcTicks = DateTime.UtcNow.Ticks
            };
            SaveMetadata(keyFilePath, meta);
            lock (_sync) Mode = KeyProtectionMode.Passphrase;
            return meta;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dekCopy);
            CryptographicOperations.ZeroMemory(kek);
        }
    }

    public VaultKeyMetadata RemovePassphraseUseDpapi(string keyFilePath)
    {
        byte[] dekCopy = GetDekCopy();
        try
        {
            var wrapped = DpapiHelper.Protect(dekCopy, DpapiEntropy);
            var check = EncryptRaw(dekCopy, KeyCheckPayload, KeyCheckAad);
            var meta = new VaultKeyMetadata
            {
                Version = 1,
                Mode = KeyProtectionMode.Dpapi,
                WrappedKeyBase64 = Convert.ToBase64String(wrapped),
                KeyCheckBase64 = Convert.ToBase64String(check),
                CreatedUtcTicks = DateTime.UtcNow.Ticks
            };
            SaveMetadata(keyFilePath, meta);
            lock (_sync) Mode = KeyProtectionMode.Dpapi;
            return meta;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dekCopy);
        }
    }

    public void Lock()
    {
        lock (_sync)
        {
            if (_dek != null)
            {
                CryptographicOperations.ZeroMemory(_dek);
                _dek = null;
            }
        }
    }

    public bool TryUnlockDpapi(VaultKeyMetadata meta)
    {
        if (meta.Mode != KeyProtectionMode.Dpapi) return false;
        var wrapped = Convert.FromBase64String(meta.WrappedKeyBase64);
        var dek = DpapiHelper.Unprotect(wrapped, DpapiEntropy);
        VerifyKeyCheck(dek, meta.KeyCheckBase64);
        SetUnlockedKey(dek, KeyProtectionMode.Dpapi);
        return true;
    }

    public byte[] Encrypt(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> aad)
    {
        lock (_sync)
        {
            if (_dek == null) throw new InvalidOperationException("Vault is locked.");
            return EncryptRaw(_dek, plaintext, aad);
        }
    }

    public byte[] Decrypt(ReadOnlySpan<byte> envelope, ReadOnlySpan<byte> aad)
    {
        lock (_sync)
        {
            if (_dek == null) throw new InvalidOperationException("Vault is locked.");
            return DecryptRaw(_dek, envelope, aad);
        }
    }

    public static byte[] EncryptWithPassphrase(ReadOnlySpan<byte> plaintext, string passphrase, ReadOnlySpan<byte> aad)
    {
        var salt = RandomNumberGenerator.GetBytes(32);
        var key = DeriveKey(passphrase, salt, DefaultIterations);
        try
        {
            var body = EncryptRaw(key, plaintext, aad);
            var output = new byte[BackupMagic.Length + 4 + salt.Length + body.Length];
            Buffer.BlockCopy(BackupMagic, 0, output, 0, BackupMagic.Length);
            BitConverter.TryWriteBytes(output.AsSpan(4, 4), DefaultIterations);
            Buffer.BlockCopy(salt, 0, output, 8, salt.Length);
            Buffer.BlockCopy(body, 0, output, 8 + salt.Length, body.Length);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static byte[] DecryptWithPassphrase(ReadOnlySpan<byte> backup, string passphrase, ReadOnlySpan<byte> aad)
    {
        if (backup.Length < 8 + 32 + EnvelopeMagic.Length + NonceSize + TagSize)
            throw new InvalidDataException("Invalid encrypted backup file.");
        if (!backup[..4].SequenceEqual(BackupMagic))
            throw new InvalidDataException("Unrecognized VaultClip backup header.");

        int iterations = BitConverter.ToInt32(backup.Slice(4, 4));
        if (iterations < 10_000 || iterations > 5_000_000)
            throw new InvalidDataException("Unsupported backup KDF iteration count.");

        var salt = backup.Slice(8, 32).ToArray();
        var body = backup[(8 + 32)..];
        var key = DeriveKey(passphrase, salt, iterations);
        try
        {
            return DecryptRaw(key, body, aad);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static string ComputeSha256Hex(ReadOnlySpan<byte> data)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(data, hash);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static byte[] EncryptRaw(ReadOnlySpan<byte> key, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> aad)
    {
        var output = new byte[EnvelopeMagic.Length + NonceSize + TagSize + plaintext.Length];
        EnvelopeMagic.CopyTo(output.AsSpan(0, 4));
        var nonce = output.AsSpan(4, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        var tag = output.AsSpan(4 + NonceSize, TagSize);
        var ciphertext = output.AsSpan(4 + NonceSize + TagSize, plaintext.Length);

        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, aad);
        return output;
    }

    private static byte[] DecryptRaw(ReadOnlySpan<byte> key, ReadOnlySpan<byte> envelope, ReadOnlySpan<byte> aad)
    {
        int headerSize = EnvelopeMagic.Length + NonceSize + TagSize;
        if (envelope.Length < headerSize || !envelope[..4].SequenceEqual(EnvelopeMagic))
            throw new CryptographicException("Invalid encrypted envelope.");

        var nonce = envelope.Slice(4, NonceSize);
        var tag = envelope.Slice(4 + NonceSize, TagSize);
        var ciphertext = envelope[headerSize..];
        var plaintext = new byte[ciphertext.Length];

        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(nonce, ciphertext, tag, plaintext, aad);
        return plaintext;
    }

    private static void VerifyKeyCheck(byte[] dek, string keyCheckBase64)
    {
        if (string.IsNullOrEmpty(keyCheckBase64)) return;
        var checkEnv = Convert.FromBase64String(keyCheckBase64);
        var check = DecryptRaw(dek, checkEnv, KeyCheckAad);
        try
        {
            if (!check.AsSpan().SequenceEqual(KeyCheckPayload))
                throw new CryptographicException("Vault key verification failed.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(check);
        }
    }

    private static byte[] DeriveKey(string passphrase, byte[] salt, int iterations)
    {
        return Rfc2898DeriveBytes.Pbkdf2(
            passphrase,
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            KeySize);
    }

    private void SetUnlockedKey(byte[] dek, KeyProtectionMode mode)
    {
        lock (_sync)
        {
            if (_dek != null) CryptographicOperations.ZeroMemory(_dek);
            _dek = dek;
            Mode = mode;
        }
    }

    private byte[] GetDekCopy()
    {
        lock (_sync)
        {
            if (_dek == null) throw new InvalidOperationException("Vault is locked.");
            var copy = new byte[_dek.Length];
            Buffer.BlockCopy(_dek, 0, copy, 0, _dek.Length);
            return copy;
        }
    }

    private static void SaveMetadata(string path, VaultKeyMetadata meta)
    {
        var json = JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true });
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, json, Encoding.UTF8);
        if (File.Exists(path))
            File.Replace(tmp, path, path + ".bak");
        else
            File.Move(tmp, path);
    }

    public void Dispose()
    {
        Lock();
    }
}
