using System.IO;
using System.Text.Json;
using Xunit;

namespace DailyEasy.Tests;

public sealed class QueueTests : IDisposable
{
    readonly DirectoryInfo root = Directory.CreateTempSubdirectory("Daily Easy 测试 ");
    readonly List<GameSettings> games;
    readonly List<string> events = [];

    public QueueTests()
    {
        games = [
            new(Game.Genshin, FileAt("BetterGI.exe"), FileAt("YuanShen.exe"), "pln_test"),
            new(Game.Endfield, FileAt("MaaEnd.exe"), FileAt("Endfield.exe"), "fast"),
            new(Game.Zenless, FileAt("OneDragon-RuntimeLauncher.exe"), FileAt("ZenlessZoneZero.exe"), "1")
        ];
        FileAt("User/Pulonia/plans/pln_test.json", """
            {"id":"pln_test","name":"日常","root_task":{"task_type":"group","children":[{"task_type":"builtin.mail"}]}}
            """);
        FileAt("config/mxu-MaaEnd.json", """
            {"instances":[{"id":"fast","name":"快速 日常","controllerName":"Win32-Front","tasks":[
              {"taskName":"__MXU_PRETASK__LaunchGamePC","enabled":true},{"taskName":"daily","enabled":true},
              {"taskName":"CloseGamePC","enabled":true}]}]}
            """);
        FileAt("config/one_dragon.yml", "instance_list:\n- idx: 1\n  name: 测试\n  active: true\n");
        FileAt("config/01/game_account.yml", $"game_path: '{games[2].ClientPath}'");
        FileAt("config/01/one_dragon/_group.yml", "app_list:\n- app_id: coffee\n  enabled: true\n- app_id: store\n  enabled: true");
    }

    string FileAt(string name, string text = "")
    {
        var path = Path.Combine(root.FullName, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    public void Dispose() => root.Delete(true);

    [Fact]
    public void OnlyKnownOptionsAndNonemptyQueuesCanBeApplied()
    {
        var path=FileAt("User/OneDragon/默认配置.json","""
            {"Name":"默认配置","TaskEnabledList":{"a":true},"TaskOrder":["a"],"TaskDefinitions":{"a":"领取邮件"},"MinResinToKeep":0,"Other":"保留"}
            """);
        var game=games[0] with { ProfileId="classic:默认配置" };
        ToolEdits Fresh()=>new(game,Tools.Inspect(game).Selected!);
        Assert.Throws<InvalidDataException>(()=>Fresh().Preview([new("s0","false")]));
        Assert.Throws<InvalidDataException>(()=>Fresh().Preview([new("s1","201")]));
        Assert.Throws<InvalidDataException>(()=>Fresh().Preview([new("Other","x")]));
        var edits=Fresh();
        Assert.Contains("40",edits.Preview([new("s1","40")]));
        Assert.Equal("0",Tools.Read(path).Field("MinResinToKeep"));
        var backup=edits.Apply(root.FullName);
        Assert.Equal("0",Tools.Read(Path.Combine(backup,"默认配置.json")).Field("MinResinToKeep"));
        Assert.Equal("40",Tools.Read(path).Field("MinResinToKeep"));
        Assert.Equal("保留",Tools.Read(path).Field("Other"));
    }

    [Fact]
    public void DragonRejectsChangedFileAndPreservesComments()
    {
        var path=FileAt("config/01/one_dragon/_group.yml","app_list:\r\n- app_id: coffee\r\n  enabled: true # keep\r\n- app_id: email\r\n  enabled: true\r\n");
        var game=games[2];
        ToolEdits Fresh()=>new(game,Tools.Inspect(game).Selected!);
        var first=Fresh();
        first.Preview([new("s0","false")]);
        File.AppendAllText(path,"# edited");
        Assert.Throws<IOException>(()=>first.Apply(root.FullName));
        var second=Fresh();
        second.Preview([new("s0","false")]);
        second.Apply(root.FullName);
        Assert.Contains("false # keep\r\n",File.ReadAllText(path));
        Assert.Equal(["邮件"],Tools.Inspect(game).Selected!.Tasks);
    }

    [Fact]
    public void MaaChangesOnlySelectedWindowsTasks()
    {
        var path=FileAt("config/mxu-MaaEnd.json","""
            {"instances":[{"id":"fast","name":"日常","controllerName":"Win32-Front","tasks":[
              {"taskName":"__MXU_PRETASK__LaunchGamePC","enabled":true},{"taskName":"VisitFriends","enabled":true,"enabledByController":{"Win32-Front":true,"ADB":true}},
              {"taskName":"DailyRewards","enabled":true},{"taskName":"CloseGamePC","enabled":true}]}]}
            """);
        var game=games[1];
        var edit=new ToolEdits(game,Tools.Inspect(game).Selected!);
        Assert.Equal(2,edit.Options.Count);
        edit.Preview([new("s0","false")]);
        edit.Apply(root.FullName);
        Assert.Equal(["日常奖励领取"],Tools.Inspect(game).Selected!.Tasks);
        Assert.True(Tools.Read(path).GetProperty("instances")[0].GetProperty("tasks")[1].GetProperty("enabledByController").GetProperty("ADB").GetBoolean());
    }

    [Fact]
    public void OnlySingleActiveSafeInstanceCanUseHome()
    {
        var game = games[2];
        var profile = Tools.Inspect(game).Selected!;
        Assert.True(DragonHome.CanUse(game,profile));
        Assert.False(DragonHome.CanUse(game,new("2","02")));
        var path = Path.Combine(root.FullName,"config/one_dragon.yml");
        var original = File.ReadAllText(path);
        foreach (var addition in new[]{"- idx: 2\n  active: false\n","after_done: 关机\n","  active_in_od: false\n"})
        {
            File.WriteAllText(path,original+addition);
            Assert.False(DragonHome.CanUse(game,profile));
        }
    }

    [Fact]
    public void LoginScreenGuardIgnoresOldSessionAndClearsAfterSuccessfulLogin()
    {
        var log=FileAt("Player.log","Login.PhoneLogin pluginui is showed.\n");
        var start=DateTime.UtcNow.AddSeconds(-5);
        Assert.False(DragonHome.LoginVisible(DateTime.UtcNow.AddMinutes(1),log));
        Assert.True(DragonHome.LoginVisible(start,log));
        File.AppendAllText(log,"Login.ProtocolReConfirm pluginui is showed.\n");
        Assert.True(DragonHome.LoginVisible(start,log));
        File.AppendAllText(log,"Login.SuccessTip pluginui is showed.\n");
        Assert.False(DragonHome.LoginVisible(start,log));
    }

    [Fact]
    public void DragonLoginFailureIsScopedToThisRun()
    {
        var game=games[2];
        var profile=Tools.Inspect(game).Selected!;
        const string failure="指令[ 进入游戏 ] 执行失败 返回状态 未配置账号密码\n指令[ 一条龙 ] 执行失败 返回状态 未配置账号密码\n";
        var log=FileAt(".log/log.txt",failure);
        var run=new RunEvidence(game,profile);
        Assert.Null(run.ReadResult());
        Assert.False(run.LoginBlocked);
        File.AppendAllText(log,"指令[ 一条龙 ] 节点 检测游戏窗口\n");
        Assert.Null(run.ReadResult());
        Assert.True(run.DragonStarted);
        File.AppendAllText(log,failure);
        Assert.Contains("登录",run.ReadResult()!.Message);
        Assert.True(run.LoginBlocked);
        var next=new RunEvidence(game,profile);
        File.AppendAllText(log,"指令[ 一条龙 ] 执行失败 返回状态 人工结束\n");
        Assert.Equal(Outcome.Failed,next.ReadResult()!.Outcome);
        Assert.False(next.LoginBlocked);
    }

    [Fact]
    public void ThreeLaunchersUseConfiguredProfiles()
    {
        var args = games.Select(g => Tools.Arguments(g.Game, Tools.Inspect(g).Selected!)).ToArray();
        Assert.Equal(["--pulonia-run", "pln_test"], args[0]);
        Assert.Equal(["--autostart", "--instance", "快速 日常", "--quit-after-run"], args[1]);
        Assert.Equal(["--onedragon", "--instance", "1"], args[2]);
        Assert.All(games, g => Assert.True(Tools.Inspect(g).Ready));
        Assert.False(Tools.Inspect(games[1] with { ProfileId = "deleted" }).Ready);
        FileAt("User/config.json", """{"commonConfig":{"exitToTray":true}}""");
        Assert.False(Tools.Inspect(games[0]).Ready);
        FileAt("config/01/one_dragon/_group.yml", "");
        Assert.False(Tools.Inspect(games[2]).Ready);
    }

    [Fact]
    public void InstalledOneDragonUsesSelectedProfileAndOwnLog()
    {
        var game = games[0] with { ProfileId = "" };
        FileAt("User/OneDragon/默认配置.json", """
            {"Name":"默认配置","TaskEnabledList":{"a":true,"b":false},"TaskOrder":["b","a"],"TaskDefinitions":{"a":"自动秘境","b":"领取邮件"},"CompletionAction":"关闭游戏和软件"}
            """);
        var check = Tools.Inspect(game);
        Assert.True(check.Ready);
        Assert.Equal(["--startOneDragon","默认配置"], Tools.Arguments(Game.Genshin, check.Selected!));
        Assert.Equal(["自动秘境"], check.Selected!.Tasks);
        const string header = "[09:01:58.757] [INF] [Primary:S1:P1234:T1796518749738] BetterGI\r\n";
        const string done = "一条龙和配置组任务结束\r\n";
        const string start = "启用一条龙配置：默认配置\r\n一条龙任务执行: 1/1\r\n";
        var log = FileAt("log/better-genshin-impact20261206.log", header + start + done);
        var evidence = new RunEvidence(game, check.Selected!) { ProcessId = 1234 };
        File.AppendAllText(log, header.Replace("1234","9999") + start + done);
        Assert.Null(evidence.ReadResult());
        File.AppendAllText(log, header + start + "检查每日奖励结果：");
        Assert.Null(evidence.ReadResult());
        File.AppendAllText(log, "\"未领取\"，请手动检查！\r\n" + done);
        Assert.Equal(Outcome.Partial, evidence.ReadResult()!.Outcome);
        evidence = new RunEvidence(game, check.Selected!) { ProcessId = 1234 };
        File.AppendAllText(log, header + start + done);
        Assert.Equal(Outcome.Success, evidence.ReadResult()!.Outcome);
        evidence = new RunEvidence(game, check.Selected!) { ProcessId = 1234 };
        File.AppendAllText(log, header + start + "启用一条龙任务的数量: 2\r\n" + done);
        Assert.Equal(Outcome.Unverified, evidence.ReadResult()!.Outcome);
    }

    [Fact]
    public void BetterGiReportsOnlyCurrentRunTaskResolutionErrors()
    {
        var profile = new Profile("classic:默认配置", "默认配置", "");
        const string header = "[13:14:57.615] [ERR] [Primary:S1:P10992:T1797052419788] BetterGI\r\n";
        const string failure = "游戏窗口分辨率不是 16:9 ！当前分辨率为 2560x1600 , 非 16:9 分辨率的游戏无法正常使用自动秘境功能 !\r\n";
        var log = FileAt("log/better-genshin-impact20261212.log", header + failure);
        var evidence = new RunEvidence(games[0], profile) { ProcessId = 10992 };
        File.AppendAllText(log, header + failure + "启用一条龙配置：默认配置\r\n当前游戏分辨率不是16:9\r\n");
        File.AppendAllText(log, header.Replace("10992", "6980") + failure);
        Assert.Null(evidence.ReadResult());
        var split = failure.IndexOf("x1600", StringComparison.Ordinal);
        File.AppendAllText(log, header + failure[..split]);
        Assert.Null(evidence.ReadResult());
        File.AppendAllText(log, failure[split..]);
        var result = evidence.ReadResult()!;
        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.Equal(Path.GetFullPath(log), result.Log);
        Assert.Contains("2560x1600", result.Message);
        Assert.Contains("1080P", result.Message);
    }

    [Fact]
    public void BetterGiFiltersOldAndForeignResultsAndKeepsLastAttempt()
    {
        void Write(string id, string source, int outcome) =>
            FileAt($"User/Pulonia/history/pln_test/{id}.json", JsonSerializer.Serialize(new
            {
                run_id = id, instance = "primary", submitted_at = DateTimeOffset.Now, finished_at = DateTimeOffset.Now,
                request = new { source, plan_id = "pln_test" }, status = 3,
                node_results = new[] {
                    new {task_address = "mail", task_name = "邮件", status = 2, outcome_kind = 3},
                    new {task_address = "mail", task_name = "邮件", status = 1, outcome_kind = outcome}
                }
            }));
        Write("old", "cli", 0);
        var monitor = new RunEvidence(games[0], Tools.Inspect(games[0]).Selected!);
        Write("other", "manual", 0);
        Assert.Null(monitor.ReadResult());
        Write("mine", "cli", 2);
        Assert.Equal(Outcome.Partial, monitor.ReadResult()?.Outcome);
        Write("mine", "cli", 0);
        Assert.Equal(Outcome.Success, monitor.ReadResult()?.Outcome);
    }

    [Fact]
    public void MaaEndStartupFailureUsesNewCompleteLinesForTheSelectedInstanceOnly()
    {
        const string prefix = "2026-12-12 13:16:00 INFO  [App] 命令行 --instance 参数：匹配实例: ";
        const string match = prefix + "快速 日常\r\n";
        const string failure = "2026-12-12 13:16:15 ERROR [Task] 实例 快速 日常: 预任务执行失败: Error: 预任务退出码: 1";
        var file = FileAt("debug/2026-12-12-1.log", match + failure + "\r\n");
        var monitor = new RunEvidence(games[1], Tools.Inspect(games[1]).Selected!);
        Assert.Null(monitor.ReadResult());
        File.AppendAllText(file, prefix + "其他配置\n" + failure + "\n");
        Assert.Null(monitor.ReadResult());
        File.AppendAllText(file, match + "ERROR [App] 下载失败: webview\n" +
            failure.Replace("快速 日常", "其他配置") + "\n" + failure);
        Assert.Null(monitor.ReadResult());
        File.AppendAllText(file, "\r\n");
        var result = monitor.ReadResult();
        Assert.Equal(Outcome.Failed, result?.Outcome);
        Assert.Equal(Path.GetFullPath(file), result?.Log);
        Assert.Equal(result, monitor.ReadResult());
        File.AppendAllText(file, "[Task] 实例 快速 日常: 执行预任务: agent/go-service\n");
        Assert.Null(monitor.ReadResult());
    }

    [Fact]
    public void LimitedQueryChecksTheExactExecutable()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        Assert.True(WindowsSession.MatchesPath(process, Environment.ProcessPath!));
        Assert.False(WindowsSession.MatchesPath(process, games[1].ClientPath));
    }

    [Fact]
    public void MaaEndResolutionStopIsNotAManualCancellation()
    {
        void Write(string id, string message) => FileAt("history/fast.json", JsonSerializer.Serialize(new[] {
            new { id, startedAt = DateTimeOffset.Now, endedAt = DateTimeOffset.Now, result = "stopped",
                logs = new[] { new { message } }, tasks = new[] { new { name = "拜访好友", status = "cancelled" } } }
        }));
        const string failure = "resolution check failed actual_ratio=1.6 height=1600 scaled_height=720 scaled_width=1152 stop_task=true target_width=1280 width=2560";
        Write("old", failure);
        var monitor = new RunEvidence(games[1], Tools.Inspect(games[1]).Selected!);
        Assert.Null(monitor.ReadResult());
        Write("manual", "任务已取消");
        Assert.Equal(Outcome.Cancelled, monitor.ReadResult()!.Outcome);
        Write("new", failure);
        var result = monitor.ReadResult()!;
        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.Contains("2560×1600", result.Message);
        Assert.Contains("1920×1080", result.Message);
    }

    [Fact]
    public void MaaEndRequiresNewFinishedTasks()
    {
        void Write(string id, string status) => FileAt("history/fast.json", JsonSerializer.Serialize(new[] {
            new {id, startedAt = DateTimeOffset.Now, endedAt = DateTimeOffset.Now, result = "succeeded",
                tasks = new[] { new {name = "test", status} }}
        }));
        Write("old", "succeeded");
        var monitor = new RunEvidence(games[1], Tools.Inspect(games[1]).Selected!);
        Assert.Null(monitor.ReadResult());
        FileAt("history/fast.json", "[");
        Assert.Null(monitor.ReadResult());
        Write("new", "running");
        Assert.Null(monitor.ReadResult());
        Write("new", "failed");
        Assert.Equal(Outcome.Failed, monitor.ReadResult()?.Outcome);
        Write("new", "succeeded");
        Assert.Equal(Outcome.Success, monitor.ReadResult()?.Outcome);
    }

    [Fact]
    public void OneDragonChecksNewChildRecordsAndSkips()
    {
        const string done = "指令[ 一条龙 ] 执行成功 返回状态 全部结束\n";
        var log = FileAt(".log/log.txt", done);
        var monitor = new RunEvidence(games[2], Tools.Inspect(games[2]).Selected!);
        Assert.Null(monitor.ReadResult());
        File.AppendAllText(log, "指令[ 执行应用组 one_dragon ] 节点 执行应用 返回状态 应用已完成 咖啡\n" + done);
        Assert.Equal(Outcome.Unverified, monitor.ReadResult()?.Outcome);
        var path = FileAt("config/01/app_run_record/store.yml", "run_status: 2");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(1));
        Assert.Equal(Outcome.Partial, monitor.ReadResult()?.Outcome);
        File.WriteAllText(path, "run_status: 1");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(1));
        Assert.Equal(Outcome.Success, monitor.ReadResult()?.Outcome);
    }

    sealed class FakeSession(List<string> events, Game game, Func<Game, Result> run, bool pause) : ISession
    {
        public void Launch() => events.Add($"start {game}");
        public Task<Result> Watch(CancellationToken token) => Task.FromResult(run(game));
        public Task<string?> Close()
        {
            events.Add($"close {game}");
            string? issue = pause ? "still running" : null;
            pause = false;
            return Task.FromResult(issue);
        }
        public void Dispose() => events.Add($"exit {game}");
    }

    QueueRunner Runner(Func<Game, Result> run, bool block = false) => new(
        (g, _) => new FakeSession(events, g.Game, run, block && g.Game == Game.Genshin),
        () => null, (message, _) => { events.Add(message); return Task.CompletedTask; }, new Progress<Update>());

    [Fact]
    public async Task FailureTimeoutAndBlockedCleanupAreSerialized()
    {
        var runner = Runner(game => game switch
        {
            Game.Genshin => throw new IOException("failed"),
            Game.Endfield => throw new OperationCanceledException(),
            _ => new(Outcome.Success, "done")
        }, true);
        var batch = await runner.Run(games, default);
        Assert.Equal([Outcome.Failed, Outcome.TimedOut, Outcome.Success], batch.Items.Select(i => i.Result.Outcome));
        Assert.Equal(["start Genshin", "close Genshin", "still running", "close Genshin", "exit Genshin",
            "start Endfield", "close Endfield", "exit Endfield", "start Zenless", "close Zenless", "exit Zenless"], events);
        Assert.Equal([Game.Genshin, Game.Endfield], batch.Retry);
    }

    [Fact]
    public async Task StopCancelsRestAndSingleRunUsesOnlySelectedGame()
    {
        using var stop = new CancellationTokenSource();
        var runner = Runner(_ => { stop.Cancel(); throw new OperationCanceledException(); });
        var batch = await runner.Run(games, stop.Token);
        Assert.True(batch.Stopped);
        Assert.Single(batch.Items);
        Assert.Equal(["start Genshin", "close Genshin", "exit Genshin"], events);
        var one = await Runner(_ => new(Outcome.Success, "done")).Run([games[2]], default);
        Assert.Equal(Game.Zenless, Assert.Single(one.Items).Game);
    }
}
