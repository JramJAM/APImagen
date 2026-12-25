using System.Diagnostics;
using Avalonia.Platform.Storage;

namespace APImagen;

internal static class DesktopFiles
{
    public static async Task<bool> Reveal(ILauncher launcher, string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\""));
            return true;
        }
        // FileManager1 can select the PNG on desktops that implement it.
        if (File.Exists("/usr/bin/gdbus"))
        {
            var info = new ProcessStartInfo("/usr/bin/gdbus")
            {
                UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true,
                ArgumentList = { "call", "--session", "--timeout", "3", "--dest", "org.freedesktop.FileManager1",
                    "--object-path", "/org/freedesktop/FileManager1", "--method",
                    "org.freedesktop.FileManager1.ShowItems", $"['{new Uri(path).AbsoluteUri.Replace("'", "%27")}']", "" }
            };
            using var process = Process.Start(info);
            if (process != null)
            {
                await process.WaitForExitAsync();
                if (process.ExitCode == 0) return true;
            }
        }
        return await launcher.LaunchDirectoryInfoAsync(new FileInfo(path).Directory!);
    }
}
