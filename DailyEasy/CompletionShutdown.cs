using System.Diagnostics;

namespace DailyEasy;

internal static class CompletionShutdown
{
    internal static bool Eligible(Batch batch, Game[] games) =>
        !batch.Stopped && games.Length > 0 && batch.Items.Select(i => i.Game).SequenceEqual(games)
        && batch.Items.All(i => i.Result.Outcome == Outcome.Success);

    internal static async Task Run(Action<int> display, Func<Task> tick, Func<string?> conflict,
        Func<Task> request, CancellationToken token)
    {
        for (int seconds = 60; seconds > 0; seconds--)
        {
            token.ThrowIfCancellationRequested();
            display(seconds);
            await tick();
        }
        token.ThrowIfCancellationRequested();
        if (conflict() is { } issue) throw new InvalidOperationException(issue);
        token.ThrowIfCancellationRequested();
        await request();
    }

    internal static async Task Request()
    {
        // Keep the countdown in the app. A positive shutdown.exe timeout implies force-close.
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/s /t 0")
        {
            UseShellExecute = false, CreateNoWindow = true
        }) ?? throw new InvalidOperationException("无法启动关机程序");
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidOperationException($"Windows 返回错误码 {process.ExitCode}");
    }
}
