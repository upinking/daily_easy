using System.Text.Json;
using System.Text.Json.Serialization;

namespace DailyEasy;

public enum Game { Genshin, Endfield, Zenless }
public enum Outcome { Success, Partial, Failed, TimedOut, Unverified, Cancelled, NotReady }

public sealed record GameSettings(Game Game, string ToolPath, string ClientPath, string ProfileId = "", int Minutes = 45)
{
    [JsonIgnore] public string Directory => Path.GetDirectoryName(ToolPath) ?? "";
}

public sealed record Profile(string Id, string Name, string Issue = "")
{
    public string[] Tasks { get; init; } = [];
    public string Details => Tasks.Length == 0 ? Name : $"{Name} · {Tasks.Length} 项";
    [JsonIgnore] public bool Classic => Id.StartsWith("classic:", StringComparison.Ordinal);
    public override string ToString() => Name;
}
public sealed record Check(IReadOnlyList<Profile> Profiles, Profile? Selected, string Issue)
{
    public bool Ready => Selected != null && Issue.Length == 0;
}

public sealed record Result(Outcome Outcome, string Message, string? Log = null)
{
    public string Label => Outcome switch
    {
        Outcome.Success => "已完成", Outcome.Partial => "部分完成", Outcome.TimedOut => "已超时",
        Outcome.Cancelled => "已停止", Outcome.Unverified => "待核验", Outcome.NotReady => "未就绪",
        _ => "运行失败"
    };
}

public sealed record RunItem(Game Game, string Profile, DateTimeOffset Start, DateTimeOffset End, Result Result)
{
    public string Name => Game.Title();
    [JsonIgnore] public string Explanation => Result.Outcome==Outcome.Success
        ? Result.Message : Result.Message+"\n"+AssistantGuide.Reason(this);
    public bool HasLog => Result.Log != null;
    public string Color => GameCard.Tone(Result.Outcome);
    public string Duration => FormatDuration(End - Start);
    public static string FormatDuration(TimeSpan elapsed) =>
        elapsed.TotalHours >= 1 ? elapsed.ToString(@"h\:mm\:ss") : elapsed.ToString(@"mm\:ss");
}

public sealed record Batch(DateTimeOffset Start, List<RunItem> Items, bool Stopped = false)
{
    public Guid? RunId { get; init; }
    public string Title => Items.Count == 0 ? "启动前停止" : Items.Count == 1 ? Items[0].Name : $"{Items.Count} 款游戏";
    public string Time => Start.LocalDateTime.ToString("yyyy.MM.dd   HH:mm");
    public string Summary => $"完成 {Items.Count(i => i.Result.Outcome == Outcome.Success)} / {Items.Count}" +
                             (Stopped ? "   ·   已停止" : "");
    public IEnumerable<Game> Retry => Items.Where(i => i.Result.Outcome != Outcome.Success).Select(i => i.Game);
    public bool CanRetry => Retry.Any();
}

public static class Games
{
    public static string Title(this Game game) => game switch
    {
        Game.Genshin => "原神", Game.Endfield => "明日方舟：终末地", _ => "绝区零"
    };

    public static string Tool(this Game game) => game switch
    {
        Game.Genshin => "BetterGI", Game.Endfield => "MaaEnd", _ => "OneDragon"
    };

    public static string Guide(this Game game) => game switch
    {
        Game.Genshin => "任务和树脂安排跟随 BetterGI「一条龙」。游戏画面须为 16:9，建议在 BetterGI 启动参数中选择「1080P 窗口」。修改后请退出工具并刷新。",
        Game.Endfield => "在 MaaEnd 中选择 Win32 前台控制，启用启动游戏、日常任务和关闭游戏。保存后退出工具并刷新。",
        _ => "在一条龙中设置游戏路径，启用需要的日常任务。保存后退出工具并刷新。"
    };

    public static List<GameSettings> Defaults()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var build = Path.Combine(desktop, "better-genshin-impact", "BetterGenshinImpact", "bin", "x64");
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "BetterGI", "BetterGI.exe");
        string Locate(string root, string pattern, string exe)
        {
            if (!Directory.Exists(root)) return "";
            return Directory.EnumerateDirectories(root, pattern)
                .Select(p => Path.Combine(p, exe)).Where(File.Exists)
                .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() ?? "";
        }
        return [
            new(Game.Genshin, File.Exists(installed) ? installed : Locate(build, "*", @"net10.0-windows10.0.22621.0\BetterGI.exe"),
                @"E:\米哈游\miHoYo Launcher\games\Genshin Impact Game\YuanShen.exe"),
            new(Game.Endfield, Locate(downloads, "MaaEnd*", "MaaEnd.exe"),
                @"E:\米哈游\Hypergryph Launcher\games\Endfield Game\Endfield.exe"),
            new(Game.Zenless, @"D:\ZZZ-OD\OneDragon-RuntimeLauncher.exe",
                @"E:\米哈游\miHoYo Launcher\games\ZenlessZoneZero Game\ZenlessZoneZero.exe")
        ];
    }
}

public sealed class LocalStore(string root)
{
    public static LocalStore Default() => new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DailyEasy"));
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, IgnoreReadOnlyProperties = true, Converters = { new JsonStringEnumConverter() } };
    public string Root => root;
    public List<GameSettings> LoadSettings()
    {
        var games = Read<List<GameSettings>>("settings.json") ?? Games.Defaults();
        if (games.Count != 3 || games.Any(g => g is null || !Enum.IsDefined(g.Game) || g.Minutes is < 1 or > 720 ||
            g.ToolPath is null || g.ClientPath is null || g.ProfileId is null) || games.DistinctBy(g => g.Game).Count() != 3)
            throw new InvalidDataException("游戏配置无效，请检查 settings.json。");
        var index = games.FindIndex(g => g.Game == Game.Genshin);
        var original = games[index];
        if (original.ProfileId.Length == 0 && original.ToolPath.Contains(@"\better-genshin-impact\BetterGenshinImpact\bin\", StringComparison.OrdinalIgnoreCase))
            games[index] = original with { ToolPath = Games.Defaults().First(g => g.Game == Game.Genshin).ToolPath };
        return games;
    }

    public List<Batch> LoadHistory() => Read<List<Batch>>("history.json") ?? [];
    internal DailyPlan? TaskPlan { get; set; }
    internal DailyPlan LoadPlan() => (Read<DailyPlan>("schedule.json") ?? TaskPlan ?? new()).Validate();
    internal void SavePlan(DailyPlan plan) => Save("schedule.json", plan.Validate());
    internal DateOnly LastAttempt => Read<DateOnly>("scheduled-date.json");
    internal void MarkAttempt(DateOnly day) => Save("scheduled-date.json", day);
    public void SaveSettings(IEnumerable<GameSettings> games) => Save("settings.json", games.ToList());
    public void SaveHistory(IEnumerable<Batch> records) => Save("history.json", records.Take(100).ToList());

    T? Read<T>(string file)
    {
        var path = Path.Combine(root, file);
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json); }
        catch (FileNotFoundException) { return default; }
        catch (DirectoryNotFoundException) { return default; }
    }

    void Save<T>(string file, T data)
    {
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, file);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(data, Json));
        File.Move(temp, path, true);
    }
}
