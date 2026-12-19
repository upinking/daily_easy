using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DailyEasy;

public record Update(Game Game, string Stage, string Message, RunItem? Item = null);

public interface ISession : IDisposable
{
    void Launch();
    Task<Result> Watch(CancellationToken token);
    Task<string?> Close();
}

public sealed class QueueRunner(Func<GameSettings, Profile, ISession> factory,
    Func<string?> conflict, Func<string, CancellationToken, Task> pause,
    IProgress<Update> progress)
{
    public async Task<Batch> Run(IReadOnlyList<GameSettings> games, CancellationToken token)
    {
        var batch = new Batch(DateTimeOffset.Now, []);
        foreach (var game in games)
        {
            if (token.IsCancellationRequested) break;
            var check = Tools.Inspect(game);
            var stage = DateTimeOffset.Now;
            Result result;
            if (!check.Ready)
                result = new(Outcome.NotReady, check.Issue);
            else
            {
                try
                {
                    while (conflict() is { } issue) await pause(issue, token);
                    token.ThrowIfCancellationRequested();
                    stage = DateTimeOffset.Now;
                    result = await Execute(game, check.Selected!, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            }
            var item = new RunItem(game.Game, check.Selected?.Name ?? "未选择方案", stage, DateTimeOffset.Now, result);
            batch.Items.Add(item);
            progress.Report(new(game.Game, result.Label, result.Message, item));
        }
        return batch with { Stopped = token.IsCancellationRequested };
    }

    async Task<Result> Execute(GameSettings game, Profile profile, CancellationToken token)
    {
        progress.Report(new(game.Game, "运行中", $"启动 {game.Game.Tool()} · {profile.Name}"));
        ISession? session = null;
        Result result;
        try
        {
            session = factory(game, profile);
            session.Launch();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromMinutes(game.Minutes));
            result = await session.Watch(limit.Token);
        }
        catch (OperationCanceledException)
        {
            result = token.IsCancellationRequested ? new(Outcome.Cancelled, "已手动停止")
                : new(Outcome.TimedOut, $"已超过 {game.Minutes} 分钟时限");
        }
        catch (Exception e)
        {
            result = new(Outcome.Failed, $"执行异常：{e.Message}");
        }

        if (session is null) return result;
        using (session)
        {
            var closing = result.Outcome == Outcome.Success ? "等待自动化工具和游戏退出"
                : $"{result.Message}。等待工具和游戏退出";
            progress.Report(new(game.Game, "收尾中", closing));
            while (true)
            {
                string? issue;
                try { issue = await session.Close(); }
                catch (Exception e) { issue = $"无法确认进程状态：{e.Message}"; }
                if (issue == null) return result;
                if (token.IsCancellationRequested)
                    return new(Outcome.Cancelled, $"队列已停止。{issue}", result.Log);
                try { await pause(issue, token); }
                catch (OperationCanceledException)
                {
                    return new(Outcome.Cancelled, $"队列已停止。{issue}", result.Log);
                }
            }
        }
    }
}

public sealed class WindowsSession(GameSettings game, Profile profile,
    Func<string,CancellationToken,Task>? waitForLogin = null) : ISession
{
    RunEvidence evidence = new(game, profile);
    ZenlessDisplay? display;
    Process? tool;
    DragonHome? home;
    bool invoked, ended;
    bool keepLoginWindow;
    DateTime invokedAt;
    DateTime launched;
    static readonly string[] ToolNames = ["BetterGI", "MaaEnd", "mxu", "OneDragon-RuntimeLauncher", "OneDragon-Launcher"];
    static readonly string[] ClientNames = ["YuanShen", "GenshinImpact", "Endfield", "ZenlessZoneZero"];

    public static string? Conflict()
    {
        foreach (var name in ToolNames.Concat(ClientNames))
            if (Running(name)) return $"{name} 正在运行，请先退出该程序。";
        return null;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref int length);

    // Reading the main module requires VM_READ. Checking the executable path needs only limited query rights.
    internal static bool MatchesPath(Process process, string expected)
    {
        const uint queryLimitedInformation = 0x1000;
        using var handle = OpenProcess(queryLimitedInformation, false, process.Id);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        var path = new StringBuilder(32768);
        int length = path.Capacity;
        if (!QueryFullProcessImageName(handle, 0, path, ref length))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return string.Equals(path.ToString(), expected, StringComparison.OrdinalIgnoreCase);
    }

    static bool Running(string name, string? exactPath = null)
    {
        var processes = Process.GetProcessesByName(name);
        try
        {
            return processes.Any(p => !p.HasExited && (exactPath == null || MatchesPath(p, exactPath)));
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    public void Launch()
    {
        launched = DateTime.UtcNow;
        if (game.Game == Game.Zenless)
        {
            if (Running("ZenlessZoneZero")) throw new InvalidOperationException("绝区零已打开，请先退出。");
            display = ZenlessDisplay.Capture();
        }
        StartTool(DragonHome.CanUse(game, profile));
    }

    void StartTool(bool dragonHome, RunEvidence? next = null)
    {
        home = dragonHome ? new DragonHome() : null;
        var info = new ProcessStartInfo(game.ToolPath)
        {
            WorkingDirectory = game.Directory,
            UseShellExecute = dragonHome,
            CreateNoWindow = !dragonHome
        };
        if (!dragonHome)
            foreach (var arg in Tools.Arguments(game.Game, profile)) info.ArgumentList.Add(arg);

        tool = Process.Start(info) ?? throw new InvalidOperationException("工具启动失败");
        if (next != null) evidence = next;
        evidence.ProcessId = tool.Id;
    }

    public async Task<Result> Watch(CancellationToken token)
    {
        var result = await WatchTool(token);
        if (game.Game != Game.Zenless || waitForLogin == null || result.Outcome == Outcome.Success ||
            (!evidence.LoginBlocked && !DragonHome.LoginVisible(launched))) return result;
        keepLoginWindow = true;
        if (!await CloseTool(tool!) || Running(Path.GetFileNameWithoutExtension(game.ToolPath)))
            return result;

        // Never resume on a replacement process, another account, or a PID from a previous run.
        var clients = Process.GetProcessesByName("ZenlessZoneZero");
        using var current = Process.GetCurrentProcess();
        try
        {
            if (clients.Length != 1) return result;
            var client = clients[0];
            if (client.HasExited || client.SessionId != current.SessionId ||
                client.StartTime.ToUniversalTime() < launched || !MatchesPath(client, game.ClientPath)) return result;
            do
            {
                await waitForLogin("请在绝区零中完成登录并进入大世界，再点「已进入游戏，继续」。退出游戏则跳过本项。",token);
                token.ThrowIfCancellationRequested();
            } while (!client.HasExited && DragonHome.LoginVisible(launched));
            if (client.HasExited || client.MainWindowHandle == 0 || !MatchesPath(client, game.ClientPath) ||
                ToolNames.Any(name=>Running(name)) || !Tools.Inspect(game).Ready) return result;
            var next = new RunEvidence(game, profile);
            var previous = tool!;
            StartTool(false, next);
            previous.Dispose();
            keepLoginWindow = false;
            return await WatchTool(token);
        }
        finally { foreach (var client in clients) client.Dispose(); }
    }

    async Task<Result> WatchTool(CancellationToken token)
    {
        var process = tool!;
        while (!process.HasExited)
        {
            token.ThrowIfCancellationRequested();
            if (home != null)
            {
                if (evidence.ReadResult() is { } finished)
                {
                    ended = true;
                    await Task.Delay(2500, token); // allow OneDragon to release keys and save records
                    return evidence.ReadResult() ?? finished;
                }
                if (!invoked && !evidence.DragonStarted)
                {
                    if (DateTime.UtcNow - launched > TimeSpan.FromMinutes(2))
                        return new(Outcome.Failed, "未找到一条龙首页的启动按钮，请检查版本或弹窗", evidence.LogPath);
                    if (!DragonHome.CanUse(game, profile))
                        return new(Outcome.Failed, "一条龙实例或完成后操作已变化，请重新检查配置", evidence.LogPath);
                    invoked = home.Invoke(process);
                    invokedAt = DateTime.UtcNow;
                }
                else if (!evidence.DragonStarted && DateTime.UtcNow - invokedAt > TimeSpan.FromSeconds(60))
                    return new(Outcome.Failed, "一条龙未开始执行，请检查首页的运行前检查提示", evidence.LogPath);
            }
            // MaaEnd can stay in the tray when the launch pre-task fails.
            if (game.Game is Game.Genshin or Game.Endfield && evidence.ReadResult() is { } plan)
            {
                if (profile.Classic || game.Game == Game.Endfield) await Task.Delay(2500, token);
                return plan;
            }
            await Task.Delay(1000, token);
        }
        if (game.Game == Game.Zenless && evidence.ReadResult() is { } failure && evidence.LoginBlocked)
            return failure;
        if (process.ExitCode != 0)
            return new(Outcome.Failed, $"工具异常退出，退出码 {process.ExitCode}", evidence.LogPath);
        for (var i = 0; i < 6; i++)
        {
            if (evidence.ReadResult() is { } result) return result;
            await Task.Delay(500, token);
        }
        return new(Outcome.Unverified, "工具已退出，未找到本轮的完整结果", evidence.LogPath);
    }

    static async Task<bool> RequestClose(Process process)
    {
        if (process.HasExited) return true;
        try
        {
            process.Refresh();
            process.CloseMainWindow();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException) { return process.HasExited; }
        catch (InvalidOperationException) when (process.HasExited) { }
        return true;
    }

    async Task<bool> CloseTool(Process process)
    {
        if (process.HasExited) return true;
        if (home != null && home.Close(process))
            return await Task.Run(() => process.WaitForExit(12000));
        if (await RequestClose(process)) return true;
        if (game.Game != Game.Endfield) return false;

        // A stop requested at startup can precede the final pre-task log by several seconds.
        // Never terminate by process name, or when a task could still be operating the game.
        using var current = Process.GetCurrentProcess();
        for (var retry = 0; retry <= 20; retry++)
        {
            if (process.HasExited) return true;
            if (evidence.ReadResult() != null && evidence.MaaStartFailed &&
                !Running("Endfield") && !Running("go-service") && !Running("cpp-algo"))
            {
                try
                {
                    if (process.SessionId != current.SessionId || process.StartTime.ToUniversalTime() < launched ||
                        !string.Equals(process.MainModule?.FileName, game.ToolPath, StringComparison.OrdinalIgnoreCase))
                        return false;
                    process.Kill();
                    return await Task.Run(() => process.WaitForExit(5000));
                }
                catch (InvalidOperationException) when (process.HasExited) { return true; }
            }
            if (retry < 20) await Task.Delay(500);
        }
        return process.HasExited;
    }

    public async Task<string?> Close()
    {
        if (tool == null) return null;
        if (home != null && !ended && !tool.HasExited && (invoked || evidence.DragonStarted))
        {
            if (evidence.ReadResult() == null && evidence.DragonStarted)
            {
                home.Invoke(tool, stop: true);
                for (int i = 0; i < 12 && !tool.HasExited && evidence.ReadResult() == null; i++)
                    await Task.Delay(500);
                if (!tool.HasExited && evidence.ReadResult() == null)
                    return "一条龙尚未确认停止，请按 F10 停止并退出工具。";
                await Task.Delay(1800);
            }
            ended = true;
        }
        if (!await CloseTool(tool))
            return game.Game == Game.Zenless ? "一条龙仍在运行，请使用它的停止快捷键（默认 F10）。"
                : $"{game.Game.Tool()} 仍在运行，请在原工具中停止任务并退出。";
        var toolName = Path.GetFileNameWithoutExtension(game.ToolPath);
        if (Running(toolName)) return $"{toolName} 已重新启动，请确认退出。";
        if (game.Game == Game.Endfield)
        {
            foreach (var agent in new[] { "go-service", "cpp-algo" })
            {
                var path = Path.Combine(game.Directory, "agent", agent + ".exe");
                for (int retry = 0; Running(agent, path); retry++)
                {
                    if (retry == 10) return $"MaaEnd 的 {agent} 仍在退出，请稍后重试。";
                    await Task.Delay(500);
                }
            }
        }

        if (game.Game == Game.Zenless)
        {
            evidence.ReadResult();
            if (Running("ZenlessZoneZero") && (keepLoginWindow || evidence.LoginBlocked || DragonHome.LoginVisible(launched)))
                return "绝区零登录未完成，已保留游戏窗口。请登录后退出游戏，队列将继续，本项可在记录中重试。";
        }

        // Only request a normal close on a new client from the configured path.
        var name = Path.GetFileNameWithoutExtension(game.ClientPath);
        using var current = Process.GetCurrentProcess();
        var clients = Process.GetProcessesByName(name);
        try
        {
            foreach (var client in clients)
            {
                try
                {
                    if (client.HasExited) continue;
                    if (client.SessionId != current.SessionId || client.StartTime.ToUniversalTime() < launched ||
                        !MatchesPath(client, game.ClientPath))
                        return $"发现其他 {name} 实例，请手动确认并退出。";
                    if (!await RequestClose(client)) return $"请在{game.Game.Title()}中确认退出游戏。";
                }
                catch (Win32Exception ex) when (ex.NativeErrorCode == 5)
                {
                    return $"Windows 拒绝访问{game.Game.Title()}，请在游戏内退出，队列将自动继续。";
                }
            }
        }
        finally { foreach (var client in clients) client.Dispose(); }
        await Task.Delay(700);
        if (Running(name) || Running(toolName)) return "游戏或工具仍在运行，请关闭后再继续。";
        try { display?.Restore(); }
        catch (Exception ex) { return $"绝区零已退出，恢复全屏设置失败：{ex.Message}"; }
        return null;
    }

    public void Dispose() => tool?.Dispose();
}
