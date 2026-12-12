using System.Diagnostics;
using System.Security.Principal;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DailyEasy;

public record Reply(int Code, string? Error, object? Data)
{
    public bool Ok => Code == 0;
    public static Reply Success(object data) => new(0, null, data);
    public static Reply Fail(int code, string reason, object? data = null) => new(code, reason, data);
    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };
    public string ToJson() => JsonSerializer.Serialize(this, Options);
}

public static class Commands
{
    public static string PipeName
    {
        get
        {
            using var user = WindowsIdentity.GetCurrent();
            using var process = Process.GetCurrentProcess();
            return $"DailyEasy.v1.{user.User!.Value}.{process.SessionId}";
        }
    }

    public static readonly string[] Usage = [
        "daily status", "daily check [all|genshin|endfield|zenless]",
        "daily run all", "daily run <game> [game ...]", "daily stop [runId]",
        "daily history [1-100]", "daily result <runId>", "daily show", "daily hide"
    ];

    public static Game[] SelectGames(string[] names)
    {
        if (names is ["all"]) return Enum.GetValues<Game>();
        var selected = new List<Game>();
        foreach (var name in names)
        {
            Game? game = name switch
            {
                "genshin" or "原神" => Game.Genshin,
                "endfield" or "终末地" => Game.Endfield,
                "zenless" or "zzz" or "绝区零" => Game.Zenless,
                _ => null
            };
            if (game == null || selected.Contains(game.Value)) return [];
            selected.Add(game.Value);
        }
        return selected.ToArray();
    }

    public static bool Valid(string[] args) => args switch
    {
        ["status" or "show" or "hide" or "stop" or "history" or "check"] => true,
        ["stop" or "result", var id] => Guid.TryParseExact(id, "D", out _),
        ["history", var count] => int.TryParse(count, out int n) && n is >= 1 and <= 100,
        ["run" or "check", .. var games] => SelectGames(games).Length > 0,
        _ => false
    };

    public static object Describe(Batch batch) => new
    {
        batch.RunId, batch.Start, batch.Stopped,
        succeeded = !batch.Stopped && batch.Items.Count > 0 && batch.Items.All(i => i.Result.Outcome == Outcome.Success),
        items = batch.Items.Select(i => new { i.Game, i.Profile, i.Start, i.End,
            i.Result.Outcome, i.Result.Message, i.Result.Log }).ToArray()
    };

    public static Reply Read(string[] args, LocalStore store)
    {
        if (args[0] == "history")
            return Reply.Success(store.LoadHistory().Take(args.Length == 2 ? int.Parse(args[1]) : 1).Select(Describe).ToArray());
        if (args[0] == "result")
        {
            var batch = store.LoadHistory().FirstOrDefault(b => b.RunId == Guid.Parse(args[1]));
            return batch == null ? Reply.Fail(4, "未找到已结束的批次，请用 status 查看当前队列") : Reply.Success(Describe(batch));
        }
        var selected = args.Length == 1 ? Enum.GetValues<Game>() : SelectGames(args[1..]);
        var rows = store.LoadSettings().Where(g => selected.Contains(g.Game)).Select(g =>
        {
            var check = Tools.Inspect(g);
            return new { g.Game, tool = g.Game.Tool(), profile = check.Selected?.Name,
                tasks = check.Selected?.Tasks, g.Minutes, check.Ready, check.Issue };
        }).ToArray();
        return rows.All(row => row.Ready) ? Reply.Success(rows) : Reply.Fail(3, "有游戏尚未就绪", rows);
    }
}
