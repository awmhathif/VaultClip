using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using Microsoft.Win32;
using VaultClip.Models;

namespace VaultClip.Services;

public static class SystemIntegrationService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "VaultClip";
    private const string ClipboardKeyPath = @"Software\Microsoft\Clipboard";
    private const string ClipboardHistoryValue = "EnableClipboardHistory";
    public const string PipeName = "VaultClip_SingleInstance_Pipe_v1";
    public const string MutexName = @"Local\VaultClip_SingleInstance_Mutex_v1";

    public static void SetStartWithWindows(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
            if (key == null) return;

            if (enabled)
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exePath))
                    key.SetValue(RunValueName, $"\"{exePath}\" --minimized", RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Ignore registry restrictions
        }
    }

    public static bool IsStartWithWindowsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(RunValueName) is string s && !string.IsNullOrWhiteSpace(s);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsWindowsClipboardHistoryEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(ClipboardKeyPath, writable: false);
            if (key?.GetValue(ClipboardHistoryValue) is int v) return v == 1;
            return false;
        }
        catch
        {
            return false;
        }
    }

    public static void SetWindowsClipboardHistoryDisabled(bool disable, AppSettings settings)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(ClipboardKeyPath);
            if (key == null) return;

            if (disable)
            {
                if (settings.WasWindowsHistoryOriginallyEnabled == null)
                {
                    var existing = key.GetValue(ClipboardHistoryValue);
                    settings.WasWindowsHistoryOriginallyEnabled = existing is int v && v == 1;
                }
                key.SetValue(ClipboardHistoryValue, 0, RegistryValueKind.DWord);
            }
            else if (settings.WasWindowsHistoryOriginallyEnabled.HasValue)
            {
                key.SetValue(ClipboardHistoryValue, settings.WasWindowsHistoryOriginallyEnabled.Value ? 1 : 0, RegistryValueKind.DWord);
                settings.WasWindowsHistoryOriginallyEnabled = null;
            }
        }
        catch
        {
            // Ignore
        }
    }

    public static void OpenFolderInExplorer(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch { }
    }

    public static void RevealFileInExplorer(string filePath)
    {
        try
        {
            if (File.Exists(filePath) || Directory.Exists(filePath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = true });
            else
            {
                var dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    OpenFolderInExplorer(dir);
            }
        }
        catch { }
    }

    public static void OpenUrl(string url)
    {
        try
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == "mailto"))
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
        }
        catch { }
    }

    public static void SendSingleInstanceCommand(string command)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(400);
            var bytes = Encoding.UTF8.GetBytes(command);
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
        }
        catch
        {
            // Instance not listening
        }
    }

    public static CancellationTokenSource StartSingleInstanceServer(Action<string> onCommand)
    {
        var cts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.In,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(cts.Token);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    var cmd = await reader.ReadToEndAsync(cts.Token);
                    if (!string.IsNullOrWhiteSpace(cmd))
                        onCommand(cmd.Trim());
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    await Task.Delay(200);
                }
            }
        });
        return cts;
    }
}
