using System.Diagnostics;

namespace DailyEasy;

// The desktop shortcut opens the original UI without acquiring the queue's mutex.
internal static class OneDragonWindow
{
    internal static async Task Open(GameSettings game)
    {
        if (!Path.IsPathFullyQualified(game.ToolPath) ||
            Path.GetFileName(game.ToolPath) is not ("OneDragon-RuntimeLauncher.exe" or "OneDragon-Launcher.exe"))
            throw new InvalidOperationException("请检查 Daily Easy 中的绝区零一条龙路径。");
        var log = Path.Combine(game.Directory, ".log", "log.txt");
        var since = DateTime.UtcNow;
        var offset = File.Exists(log) ? new FileInfo(log).Length : 0;
        var before = ZenlessDisplay.Capture();
        // The launcher otherwise elevates itself and the original process exits immediately.
        using var launcher = Process.Start(new ProcessStartInfo(game.ToolPath)
        {
            WorkingDirectory = game.Directory, UseShellExecute = true, Verb = "runas"
        }) ?? throw new InvalidOperationException("无法打开绝区零一条龙。");

        // Ignore a game opened manually, even if the user leaves OneDragon open all day.
        do
        {
            await Task.Delay(1000);
            if (!GameOpen()) continue;
            var launchedByTool = HasWindowLaunch(log, since, offset);
            while (GameOpen()) await Task.Delay(1000);
            if (launchedByTool) before?.Restore();
            before = ZenlessDisplay.Capture();
            since = DateTime.UtcNow;
            offset = File.Exists(log) ? new FileInfo(log).Length : 0;
        } while (!launcher.HasExited);
    }

    static bool GameOpen()
    {
        var clients = Process.GetProcessesByName("ZenlessZoneZero");
        foreach (var client in clients) client.Dispose();
        return clients.Length > 0;
    }

    internal static bool HasWindowLaunch(string log, DateTime since, long offset)
    {
        if (!File.Exists(log)) return false;
        using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length >= offset && File.GetCreationTimeUtc(log) <= since) stream.Position = offset;
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
            if (line.Contains("命令行指令") && line.Contains("ZenlessZoneZero.exe", StringComparison.OrdinalIgnoreCase)
                && line.Contains("-screen-width 1920 -screen-height 1080 -screen-fullscreen 0 "))
                return true;
        return false;
    }
}
