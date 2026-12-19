using System.Text.Json;
using System.Text.RegularExpressions;
using YamlDotNet.Core;

namespace DailyEasy;

// Capture the baseline before launching. A process exit by itself never proves task success.
public sealed class RunEvidence
{
    readonly GameSettings game;
    readonly Profile profile;
    readonly DateTimeOffset start;
    readonly HashSet<string> previous = [];
    readonly string path;
    readonly long offset;
    readonly string[] apps = [];
    readonly Dictionary<string, long> positions = new(StringComparer.OrdinalIgnoreCase);
    bool started, warned, unclaimed;
    int taskCount, expected;
    Result? classicResult;
    Result? maaStartFailure;
    bool maaProfileMatched;
    internal bool MaaStartFailed => maaStartFailure != null;
    public int? ProcessId { get; set; }
    public string LogPath => path;

    public RunEvidence(GameSettings game, Profile profile)
    {
        this.game = game;
        this.profile = profile;
        switch (game.Game)
        {
            case Game.Genshin when profile.Classic:
                path = Path.Combine(game.Directory, "log");
                foreach (var log in ClassicLogs()) positions[log] = new FileInfo(log).Length;
                break;
            case Game.Genshin:
                path = Path.Combine(game.Directory, "User", "Pulonia", "history", profile.Id);
                previous.UnionWith(HistoryFiles());
                break;
            case Game.Endfield:
                path = Path.Combine(game.Directory, "history", profile.Id + ".json");
                if (File.Exists(path)) previous.UnionWith(Tools.Read(path).EnumerateArray().Select(r => r.Field("id")));
                foreach (var file in MaaLogs()) positions[file] = new FileInfo(file).Length;
                break;
            default:
                path = Path.Combine(game.Directory, ".log", "log.txt");
                offset = File.Exists(path) ? new FileInfo(path).Length : 0;
                apps = Tools.EnabledApps(Tools.InstancePath(game.Directory, profile.Id));
                break;
        }
        start = DateTimeOffset.UtcNow;
    }

    IEnumerable<string> HistoryFiles() => Directory.Exists(path) ? Directory.EnumerateFiles(path, "*.json") : [];

    public Result? ReadResult()
    {
        try
        {
            return game.Game switch
            {
                Game.Genshin when profile.Classic => ClassicResult(),
                Game.Genshin => BetterResult(),
                Game.Endfield => MaaResult(),
                _ => DragonResult()
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or YamlException or InvalidDataException)
        {
            // A tool may still be rewriting its history. Retry until the post-exit grace period.
            return null;
        }
    }

    IEnumerable<string> ClassicLogs() => Directory.Exists(path)
        ? Directory.EnumerateFiles(path, "better-genshin-impact*.log").Order(StringComparer.OrdinalIgnoreCase) : [];

    IEnumerable<string> NewLines(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var position = positions.GetValueOrDefault(file);
        if (position > stream.Length) position = 0;
        stream.Position = position;
        if (position == stream.Length) yield break;
        // Keep an incomplete line (possibly split inside a UTF-8 character) for the next poll.
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        if (buffer.Length == 0) yield break;
        var bytes = buffer.GetBuffer();
        int end = Array.LastIndexOf(bytes, (byte)'\n', (int)buffer.Length - 1) + 1;
        positions[file] = position + end;
        using var lines = new StringReader(System.Text.Encoding.UTF8.GetString(bytes, 0, end));
        while (lines.ReadLine() is { } line) yield return line;
    }

    bool ownEntry;
    Result? ClassicResult()
    {
        if (classicResult != null) return classicResult;
        foreach (var file in ClassicLogs())
        {
            foreach (var line in NewLines(file))
            {
                if (line.StartsWith('[') && line.Contains(":P") && line.Contains(":T"))
                {
                    ownEntry = ProcessId == null || line.Contains($":P{ProcessId}:T");
                    if (started && ownEntry && line.Contains("[ERR]")) warned = true;
                    continue;
                }
                if (ProcessId != null && !ownEntry) continue;
                if (line.StartsWith("启用一条龙配置："))
                {
                    if (line["启用一条龙配置：".Length..].Trim(' ', '"') != profile.Name)
                        return classicResult = new(Outcome.Failed, "BetterGI 启动的配置与选择不符", file);
                    started = true;
                }
                if (!started) continue;
                // Ignore the initial overlay's size warning. A task rejection includes the measured dimensions.
                if (line.StartsWith("游戏窗口分辨率不是", StringComparison.Ordinal))
                {
                    var size = Regex.Match(line, @"不是\s*16:9\s*[！!]\s*当前分辨率为\s*(\d{3,5}[xX×]\d{3,5})");
                    if (size.Success)
                        return classicResult = new(Outcome.Failed,
                            $"原神画面 {size.Groups[1].Value} 不符合 16:9，请在 BetterGI 的启动参数中选择「1080P 窗口」", file);
                }
                if (line.Contains("没有配置,退出执行") || line.Contains("命令行启动一条龙失败"))
                    return classicResult = new(Outcome.Failed, "BetterGI 未能启动一条龙", file);
                if (line.StartsWith("启用一条龙任务的数量:"))
                    int.TryParse(line.Split(':').Last().Trim(), out expected);
                if (line.StartsWith("一条龙任务执行") || line.StartsWith("配置组任务执行")) taskCount++;
                if (line.Contains("检查每日奖励结果") && line.Contains("未领取")) unclaimed = true;
                if (line.Contains("执行配置组任务时失败") || line.Contains("子任务执行失败")) warned = true;
                if (line.Trim() != "一条龙和配置组任务结束") continue;
                if (unclaimed) return classicResult = new(Outcome.Partial, "每日奖励未领取，请检查原神", file);
                var total = Math.Max(expected, profile.Tasks.Length);
                if (taskCount < total)
                    return classicResult = new(Outcome.Unverified, $"只找到 {taskCount} / {total} 项执行记录，请核对日志", file);
                if (warned || taskCount == 0) return classicResult = new(Outcome.Unverified, "一条龙已结束，请核对任务日志", file);
                return classicResult = new(Outcome.Success, $"一条龙已完成，共执行 {taskCount} 项", file);
            }
        }
        return null;
    }

    Result? BetterResult()
    {
        foreach (var file in HistoryFiles().Where(f => !previous.Contains(f)))
        {
            var record = Tools.Read(file);
            if (record.Field("instance") != "primary" || !record.TryGetProperty("request", out var request) ||
                request.Field("plan_id") != profile.Id || request.Field("source") != "cli" ||
                record.Field("run_id") != Path.GetFileNameWithoutExtension(file) ||
                !DateTimeOffset.TryParse(record.Field("submitted_at"), out var submitted) || submitted < start ||
                !DateTimeOffset.TryParse(record.Field("finished_at"), out _)) continue;

            var message = record.Field("message");
            // BetterGI serializes PuloniaTaskRunStatus, node status and outcome as integers.
            var state = record.Field("status") switch
            {
                "3" or "Succeeded" => Outcome.Success,
                "4" or "Failed" or "9" or "Expired" => Outcome.Failed,
                "5" or "Cancelled" => Outcome.Cancelled,
                "6" or "TimedOut" => Outcome.TimedOut,
                _ => Outcome.Unverified
            };
            if (state != Outcome.Success) return new(state, message.Length == 0 ? "计划未正常完成" : message, file);
            var nodes = record.ArrayOf("node_results").GroupBy(n => n.Field("task_address"))
                .Select(g => g.Last()).Where(n => n.Field("status") is not ("0" or "Skipped")).ToList();
            var failed = nodes.Where(n => n.Field("status") is not ("1" or "Succeeded") ||
                n.Field("outcome_kind") is "2" or "3" or "4" or "6" or "PartiallySucceeded" or "Failed" or "Cancelled" or "NeedsAttention");
            var names = failed.Select(n => n.Field("task_name")).ToArray();
            if (names.Length > 0) return new(Outcome.Partial, $"未完成任务：{string.Join("、", names)}", file);
            if (nodes.Count == 0 || nodes.Any(n => n.Field("outcome_kind") is "1" or "ExecutedUnverified"))
                return new(Outcome.Unverified, "计划已结束，部分任务效果待核验", file);
            return new(Outcome.Success, $"计划完成，共 {nodes.Count} 项", file);
        }
        return null;
    }

    IEnumerable<string> MaaLogs()
    {
        var folder = Path.Combine(game.Directory, "debug");
        return Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "????-??-??-*.log").Order(StringComparer.OrdinalIgnoreCase) : [];
    }

    Result? MaaResult()
    {
        // A failed launch pre-task may leave the GUI alive and never create a history record.
        const string marker = "[App] 命令行 --instance 参数：匹配实例: ";
        var task = $"[Task] 实例 {profile.Name}: ";
        foreach (var file in MaaLogs())
        foreach (var line in NewLines(file))
        {
            var pos = line.IndexOf(marker, StringComparison.Ordinal);
            if (pos >= 0)
            {
                maaProfileMatched = line[(pos + marker.Length)..].Trim() == profile.Name;
                maaStartFailure = null;
            }
            if (!maaProfileMatched) continue;
            if (line.Contains(task + "执行预任务:")) maaStartFailure = null;
            if (line.Contains(task + "预任务执行失败:") || line.Contains(task + "任务启动异常:"))
                maaStartFailure = new(Outcome.Failed, "MaaEnd 启动任务失败，请检查鹰角启动器和预任务日志", file);
        }
        return maaStartFailure ?? MaaHistory();
    }

    Result? MaaHistory()
    {
        if (!File.Exists(path)) return null;
        foreach (var run in Tools.Read(path).EnumerateArray())
        {
            if (previous.Contains(run.Field("id")) || string.IsNullOrEmpty(run.Field("id")) ||
                !DateTimeOffset.TryParse(run.Field("startedAt"), out var time) || time < start.AddMilliseconds(-1) ||
                !DateTimeOffset.TryParse(run.Field("endedAt"), out _)) continue;
            var tasks = run.ArrayOf("tasks").ToList();
            if (run.Field("result") is "stopped" or "failed")
            {
                foreach (var entry in run.ArrayOf("logs"))
                {
                    var message = entry.Field("message");
                    if (!message.Contains("resolution check failed") || !message.Contains("stop_task=true")) continue;
                    var width = Regex.Match(message, @"\bwidth=(\d{3,5})\b");
                    var height = Regex.Match(message, @"\bheight=(\d{3,5})\b");
                    var size = width.Success && height.Success ? $" {width.Groups[1].Value}×{height.Groups[1].Value}" : "";
                    return new(Outcome.Failed, $"终末地分辨率{size} 不符合要求，MaaEnd 已停止。请关闭游戏后用 1920×1080 窗口重试", path);
                }
                if (run.Field("result") == "stopped") return new(Outcome.Cancelled, "MaaEnd 已中止任务", path);
            }
            var failures = tasks.Where(t => t.Field("status") == "failed").Select(t => t.Field("name")).ToList();
            if (failures.Count > 0)
                return new(tasks.Any(t => t.Field("status") == "succeeded") ? Outcome.Partial : Outcome.Failed,
                    $"失败任务：{string.Join("、", failures)}", path);
            if (run.Field("result") == "failed") return new(Outcome.Failed, "MaaEnd 返回执行失败", path);
            if (run.Field("result") == "succeeded" && tasks.Count > 0 && tasks.All(t => t.Field("status") == "succeeded"))
                return new(Outcome.Success, $"日常完成，共 {tasks.Count} 项", path);
        }
        return null;
    }

    internal bool LoginBlocked { get; private set; }
    internal bool DragonStarted { get; private set; }

    Result? DragonResult()
    {
        if (!File.Exists(path)) return null;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length >= offset && File.GetCreationTimeUtc(path) < start.UtcDateTime) stream.Position = offset;
        using var reader = new StreamReader(stream);
        var completed = false;
        var loginFailure = false;
        var skipped = 0;
        while (reader.ReadLine() is { } line)
        {
            if (line.Contains("指令[ 一条龙 ]")) DragonStarted = true;
            if (line.Contains("指令[ 打开并登录游戏 ] 执行失败") ||
                line.Contains("指令[ 进入游戏 ] 执行失败") || line.Contains("返回状态 未配置账号密码"))
                loginFailure = true;
            if (line.Contains("指令[ 打开并登录游戏 ] 执行成功")) loginFailure = false;
            if (line.Contains("指令[ 一条龙 ] 执行失败"))
            {
                LoginBlocked = loginFailure && !line.Contains("人工结束");
                if (LoginBlocked)
                    return new(Outcome.Failed, "绝区零未完成登录，请在游戏中确认登录状态后重试", path);
                return new(Outcome.Failed, "一条龙执行失败，请查看原始日志", path);
            }
            if (line.Contains("指令[ 一条龙 ] 执行成功")) completed = true;
            if (line.Contains("指令[ 执行应用组 one_dragon ]") && line.Contains("返回状态 应用已完成 ")) skipped++;
        }
        if (!completed || apps.Length == 0) return null;

        var instance = Tools.InstancePath(game.Directory, profile.Id);
        var failures = new List<string>();
        var success = 0;
        foreach (var app in apps)
        {
            var record = Path.Combine(instance, "app_run_record", app + ".yml");
            if (!File.Exists(record) || File.GetLastWriteTimeUtc(record) < start.UtcDateTime) continue;
            var status = Tools.Yaml(record).Value("run_status");
            if (status == "2") failures.Add(Tools.DragonName(app));
            if (status == "1") success++;
        }
        if (failures.Count > 0)
            return new(success + skipped > 0 ? Outcome.Partial : Outcome.Failed, $"失败任务：{string.Join("、", failures)}", path);
        if (success + skipped < apps.Length) return new(Outcome.Unverified, "一条龙已结束，部分任务缺少本轮记录", path);
        return new(Outcome.Success, $"完成 {success} 项，已完成跳过 {skipped} 项", path);
    }
}
