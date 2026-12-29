using System.IO;
using System.Runtime.InteropServices;

namespace VaultClip.Services;

public static class SoundService
{
    private const uint SND_ASYNC = 0x0001;
    private const uint SND_NODEFAULT = 0x0002;
    private const uint SND_MEMORY = 0x0004;

    private static readonly object InitSync = new();
    private static byte[]? _captureWav;
    private static GCHandle _capturePin;
    private static byte[]? _restoreWav;
    private static GCHandle _restorePin;

    [DllImport("winmm.dll", SetLastError = false)]
    private static extern bool PlaySound(IntPtr pszSound, IntPtr hmod, uint fdwSound);

    /// <summary>
    /// Ultra-subtle muted tick played when a new clip is captured and encrypted into the vault.
    /// </summary>
    public static void PlayCaptured()
    {
        try
        {
            EnsureInitialized();
            PlaySound(_capturePin.AddrOfPinnedObject(), IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
        }
        catch
        {
            // Never disrupt clipboard operations if no audio device is present
        }
    }

    /// <summary>
    /// Crisp subtle snap played when a clip is copied/pasted back out to the Windows clipboard.
    /// </summary>
    public static void PlayRestored()
    {
        try
        {
            EnsureInitialized();
            PlaySound(_restorePin.AddrOfPinnedObject(), IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
        }
        catch
        {
            // Ignore audio device errors
        }
    }

    private static void EnsureInitialized()
    {
        if (_captureWav != null && _restoreWav != null) return;
        lock (InitSync)
        {
            if (_captureWav == null)
            {
                // Soft downward glass/wood tick (~30 ms)
                _captureWav = SynthesizeWav(startFreq: 1120.0, endFreq: 760.0, durationMs: 32, amplitude: 0.16, harmonicMix: 0.22);
                _capturePin = GCHandle.Alloc(_captureWav, GCHandleType.Pinned);
            }
            if (_restoreWav == null)
            {
                // Crisp upward confirmation snap (~46 ms)
                _restoreWav = SynthesizeWav(startFreq: 780.0, endFreq: 1220.0, durationMs: 46, amplitude: 0.19, harmonicMix: 0.28);
                _restorePin = GCHandle.Alloc(_restoreWav, GCHandleType.Pinned);
            }
        }
    }

    private static byte[] SynthesizeWav(double startFreq, double endFreq, int durationMs, double amplitude, double harmonicMix)
    {
        const int sampleRate = 44100;
        const short channels = 1;
        const short bitsPerSample = 16;
        int sampleCount = (sampleRate * durationMs) / 1000;
        int dataBytes = sampleCount * channels * (bitsPerSample / 8);

        using var ms = new MemoryStream(44 + dataBytes);
        using var bw = new BinaryWriter(ms);

        // RIFF WAVE header
        bw.Write(new[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F' });
        bw.Write(36 + dataBytes);
        bw.Write(new[] { (byte)'W', (byte)'A', (byte)'V', (byte)'E' });
        bw.Write(new[] { (byte)'f', (byte)'m', (byte)'t', (byte)' ' });
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write(channels);
        bw.Write(sampleRate);
        bw.Write(sampleRate * channels * (bitsPerSample / 8));
        bw.Write((short)(channels * (bitsPerSample / 8)));
        bw.Write(bitsPerSample);
        bw.Write(new[] { (byte)'d', (byte)'a', (byte)'t', (byte)'a' });
        bw.Write(dataBytes);

        double phase = 0.0;
        int attackSamples = Math.Max(1, (int)(sampleRate * 0.002)); // 2 ms click-free attack

        for (int i = 0; i < sampleCount; i++)
        {
            double t = (double)i / sampleCount;
            double freq = startFreq + (endFreq - startFreq) * t;
            phase += 2.0 * Math.PI * freq / sampleRate;

            double attack = i < attackSamples ? (double)i / attackSamples : 1.0;
            double decay = Math.Exp(-5.2 * t);
            double wave = Math.Sin(phase) + harmonicMix * Math.Sin(phase * 2.0);
            double sample = wave * amplitude * attack * decay;

            short pcm = (short)Math.Clamp(sample * short.MaxValue, short.MinValue, short.MaxValue);
            bw.Write(pcm);
        }

        bw.Flush();
        return ms.ToArray();
    }
}
