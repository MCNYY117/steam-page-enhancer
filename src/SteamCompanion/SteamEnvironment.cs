using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace SteamCompanion;

internal static class SteamEnvironment
{
    private const string CefMarkerName = ".cef-enable-remote-debugging";
    public const string CdpBaseUrl = "http://127.0.0.1:8080";

    public static string? FindSteamDirectory()
    {
        var candidates = new List<string?>();
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (key?.GetValue("SteamPath") is string steamPath && !string.IsNullOrWhiteSpace(steamPath))
            {
                candidates.Add(steamPath.Replace('/', '\\'));
            }
        }
        catch
        {
            // Fall through to the standard locations.
        }

        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFilesX86))
        {
            candidates.Add(Path.Combine(programFilesX86, "Steam"));
        }

        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            candidates.Add(Path.Combine(programFiles, "Steam"));
        }

        return candidates.FirstOrDefault(directory =>
            !string.IsNullOrWhiteSpace(directory) &&
            File.Exists(Path.Combine(directory!, "steam.exe")));
    }

    public static string? CefMarkerPath
    {
        get
        {
            var directory = FindSteamDirectory();
            return directory is null ? null : Path.Combine(directory, CefMarkerName);
        }
    }

    public static bool IsCefMarkerPresent()
    {
        var path = CefMarkerPath;
        return path is not null && File.Exists(path);
    }

    public static bool EnsureCefMarker(out bool created)
    {
        var directory = FindSteamDirectory()
            ?? throw new InvalidOperationException("没有找到 Steam 安装目录。");
        var path = Path.Combine(directory, CefMarkerName);
        created = !File.Exists(path);
        if (created)
        {
            File.WriteAllText(path, string.Empty);
        }

        return true;
    }

    public static bool IsSteamRunning()
    {
        var processes = Process.GetProcessesByName("steam");
        try
        {
            return processes.Length > 0;
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    public static async Task RestartSteamAsync(CancellationToken cancellationToken = default)
    {
        var directory = FindSteamDirectory()
            ?? throw new InvalidOperationException("没有找到 Steam 安装目录。");
        var steamExe = Path.Combine(directory, "steam.exe");
        if (IsSteamRunning())
        {
            Process.Start(new ProcessStartInfo(steamExe, "-shutdown")
            {
                UseShellExecute = false,
                WorkingDirectory = directory,
            });

            var deadline = DateTime.UtcNow.AddSeconds(25);
            while (IsSteamRunning() && DateTime.UtcNow < deadline)
            {
                await Task.Delay(300, cancellationToken).ConfigureAwait(false);
            }

            if (IsSteamRunning())
            {
                throw new InvalidOperationException("Steam 没有在 25 秒内退出。请先手动关闭 Steam，然后重新点击“重启 Steam”。");
            }

            await Task.Delay(800, cancellationToken).ConfigureAwait(false);
        }

        Process.Start(new ProcessStartInfo(steamExe, "-silent")
        {
            UseShellExecute = false,
            WorkingDirectory = directory,
        });
    }

    public static void OpenInSteam(string url)
    {
        Process.Start(new ProcessStartInfo("steam://openurl/" + url) { UseShellExecute = true });
    }
}
