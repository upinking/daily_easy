using System.Text.Json;
using YamlDotNet.RepresentationModel;

namespace DailyEasy;

public static class Tools
{
    public static Check Inspect(GameSettings game)
    {
        try
        {
            if (!File.Exists(game.ToolPath) || !Path.IsPathFullyQualified(game.ToolPath))
                return new([], null, "请选择工具程序");
            var executable = Path.GetFileName(game.ToolPath);
            string[] allowed = game.Game switch
            {
                Game.Genshin => ["BetterGI.exe"],
                Game.Endfield => ["MaaEnd.exe", "mxu.exe"],
                _ => ["OneDragon-RuntimeLauncher.exe", "OneDragon-Launcher.exe"]
            };
            if (!allowed.Contains(executable, StringComparer.OrdinalIgnoreCase))
                return new([], null, $"请选择 {allowed[0]}");
            var profiles = game.Game switch
            {
                Game.Genshin => Plans(game),
                Game.Endfield => MaaInstances(game.Directory),
                _ => DragonInstances(game)
            };
            var selected = profiles.FirstOrDefault(p => p.Id == game.ProfileId);
            if (game.ProfileId == "")
            {
                selected = game.Game switch
                {
                    Game.Genshin => profiles.Find(p => p.Id == "classic:默认配置"),
                    Game.Endfield => profiles.Find(p => p.Name == "快速日常"),
                    _ => profiles.Find(p => p.Id == "1")
                };
                if (selected == null && profiles.Count == 1) selected = profiles[0];
            }
            string[] clients = game.Game switch
            {
                Game.Genshin => ["YuanShen.exe", "GenshinImpact.exe"],
                Game.Endfield => ["Endfield.exe"],
                _ => ["ZenlessZoneZero.exe"]
            };
            var issue = !File.Exists(game.ClientPath) || !Path.IsPathFullyQualified(game.ClientPath) ||
                        !clients.Contains(Path.GetFileName(game.ClientPath), StringComparer.OrdinalIgnoreCase)
                ? $"请选择 {clients[0]}"
                : selected?.Issue ?? (profiles.Count == 0 ? game.Game switch
                {
                    Game.Genshin => "尚未保存一条龙计划",
                    Game.Endfield => "尚未配置 PC 日常实例",
                    _ => "尚未配置一条龙实例"
                } : game.ProfileId.Length > 0 ? "原方案已失效，请重新选择" : "请选择日常方案");
            return new(profiles, selected, issue);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or YamlDotNet.Core.YamlException or ArgumentException or FormatException or KeyNotFoundException)
        {
            return new([], null, "无法读取配置，请在原工具中检查并保存");
        }
    }

    public static string[] Arguments(Game game, Profile profile) => game switch
    {
        Game.Genshin when profile.Classic => ["--startOneDragon", profile.Name],
        Game.Genshin => ["--pulonia-run", profile.Id],
        Game.Endfield => ["--autostart", "--instance", profile.Name, "--quit-after-run"],
        _ => ["--onedragon", "--instance", profile.Id]
    };

    internal static JsonElement Read(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var document = JsonDocument.Parse(file, new() { MaxDepth = 256, AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        return document.RootElement.Clone();
    }

    internal static string Field(this JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) ? value.ToString() : "";

    internal static IEnumerable<JsonElement> ArrayOf(this JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray() : [];

    static bool ValidId(string id) => id.Length > 0 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    static List<Profile> Plans(GameSettings game)
    {
        var root = game.Directory;
        var folder = Path.Combine(root, "User", "Pulonia", "plans");
        var config = Path.Combine(root, "User", "config.json");
        var issue = "";
        if (File.Exists(config))
        {
            var settings = Read(config);
            if (settings.TryGetProperty("genshinStartConfig", out var start))
            {
                var client = start.Field("installPath");
                if (client.Length > 0 && !client.Equals(game.ClientPath, StringComparison.OrdinalIgnoreCase))
                    issue = "请核对 BetterGI 中的游戏路径";
                if (start.Field("linkedStartEnabled") == "False" || start.Field("autoEnterGameEnabled") == "False")
                    issue = "请在 BetterGI 中启用联动启动和自动进入游戏";
            }
            if (settings.TryGetProperty("commonConfig", out var common) && common.Field("exitToTray") == "True")
                issue = "请在 BetterGI 中禁用「关闭到托盘」";
        }
        var profiles = new List<Profile>();
        var classic = Path.Combine(root, "User", "OneDragon");
        if (Directory.Exists(classic))
        {
            foreach (var path in Directory.EnumerateFiles(classic, "*.json"))
            {
                var flow = Read(path);
                var name = flow.Field("Name");
                if (name.Length == 0 || name != Path.GetFileNameWithoutExtension(path)) continue;
                flow.TryGetProperty("TaskEnabledList", out var tasks);
                flow.TryGetProperty("TaskDefinitions", out var names);
                var active = flow.ArrayOf("TaskOrder").Select(id => id.ToString()).Where(id => tasks.Field(id) == "True")
                    .Select(id => names.Field(id) is { Length: > 0 } title ? title : id).ToArray();
                var action = flow.Field("CompletionAction");
                var problem = action.Contains("关机") || action.Contains("休眠") || action.Contains("睡眠")
                    ? "请将一条龙完成后操作改为「关闭游戏和软件」"
                    : active.Length > 0 ? issue : "一条龙中没有启用的任务";
                profiles.Add(new("classic:" + name, name, problem) { Tasks = active });
            }
        }
        if (!Directory.Exists(folder)) return profiles;
        foreach (var path in Directory.EnumerateFiles(folder, "*.json"))
        {
            var plan = Read(path);
            var id = plan.Field("id");
            if (!ValidId(id) || id != Path.GetFileNameWithoutExtension(path)) continue;
            var active = plan.TryGetProperty("root_task", out var task) && HasTask(task);
            profiles.Add(new(id, plan.Field("name"), active ? issue : "计划中没有启用的任务"));
        }
        return profiles;

        static bool HasTask(JsonElement node) => node.Field("is_enabled") != "False" &&
            (node.Field("task_type") is not ("group" or "") || node.ArrayOf("children").Any(HasTask));
    }

    static List<Profile> MaaInstances(string root)
    {
        var file = Path.Combine(root, "config", "mxu-MaaEnd.json");
        if (!File.Exists(file)) return [];
        var profiles = new List<Profile>();
        var instances = Read(file).ArrayOf("instances").ToList();
        foreach (var instance in instances)
        {
            var name = instance.Field("name");
            var id = instance.Field("id");
            if (instance.Field("controllerName") != "Win32-Front" || !ValidId(id) || name.Length == 0) continue;
            var tasks = instance.ArrayOf("tasks").Where(task =>
                task.TryGetProperty("enabledByController", out var flags) && flags.TryGetProperty("Win32-Front", out var flag)
                    ? flag.GetBoolean() : task.Field("enabled") == "True").Select(t => t.Field("taskName")).ToList();
            var issue = instances.Count(i => i.Field("name") == name) > 1 ? "请为每个实例设置不同名称"
                : !tasks.Contains("__MXU_PRETASK__LaunchGamePC") ? "请启用启动游戏前置任务"
                : tasks.LastOrDefault() != "CloseGamePC" ? "请在末尾启用关闭游戏任务"
                : !tasks.Any(t => !t.StartsWith("__MXU_") && t != "CloseGamePC") ? "请先启用日常任务" : "";
            profiles.Add(new(id, name, issue)
            {
                Tasks = tasks.Where(t => !t.StartsWith("__MXU_") && t != "CloseGamePC").Select(t => t switch
                {
                    "VisitFriends" => "拜访好友", "DijiangRewards" => "基建任务", "CreditShoppingN2" => "信用点购物",
                    "SellProduct" => "据点交易", "DailyRewards" => "日常奖励领取",
                    "ProtocolSpace" => "协议空间", "AutoEcoFarm" => "自动农场", _ => t
                }).ToArray()
            });
        }
        return profiles;
    }

    internal static YamlMappingNode Yaml(string file)
    {
        var yaml = new YamlStream();
        using var reader = File.OpenText(file);
        yaml.Load(reader);
        if (yaml.Documents.Count == 0 || yaml.Documents[0].RootNode is not YamlMappingNode mapping)
            throw new InvalidDataException("配置内容为空");
        return mapping;
    }

    internal static string Value(this YamlMappingNode mapping, string key) =>
        mapping.Children.TryGetValue(key, out var entry) && entry is YamlScalarNode scalar ? scalar.Value ?? "" : "";

    internal static IEnumerable<YamlMappingNode> Rows(this YamlMappingNode mapping, string key) =>
        mapping.Children.TryGetValue(key, out var entry) && entry is YamlSequenceNode rows
            ? rows.Children.OfType<YamlMappingNode>() : [];

    internal static string InstancePath(string root, string id) => Path.Combine(root, "config", id.PadLeft(2, '0'));

    internal static string[] EnabledApps(string instance)
    {
        var file = Path.Combine(instance, "one_dragon", "_group.yml");
        return File.Exists(file) ? Yaml(file).Rows("app_list")
            .Where(row => row.Value("enabled").Equals("true", StringComparison.OrdinalIgnoreCase))
            .Select(row => row.Value("app_id")).Where(ValidId).ToArray() : [];
    }

    static List<Profile> DragonInstances(GameSettings game)
    {
        var path = Path.Combine(game.Directory, "config", "one_dragon.yml");
        if (!File.Exists(path)) return [];
        var config = Yaml(path);
        var profiles = new List<Profile>();
        foreach (var instance in config.Rows("instance_list"))
        {
            if (!int.TryParse(instance.Value("idx"), out var index) || index <= 0) continue;
            var id = index.ToString();
            var folder = InstancePath(game.Directory, id);
            var account = Path.Combine(folder, "game_account.yml");
            var apps = EnabledApps(folder);
            var client = File.Exists(account) ? Yaml(account).Value("game_path") : "";
            var issue = config.Value("instance_run") == "仅运行当前" &&
                        !instance.Value("active").Equals("true", StringComparison.OrdinalIgnoreCase)
                ? "请在一条龙中切换至该实例"
                : !string.Equals(client, game.ClientPath, StringComparison.OrdinalIgnoreCase)
                    ? "请核对一条龙中的游戏路径"
                    : apps.Length == 0 ? "请在一条龙中勾选日常任务" : "";
            var name = instance.Value("name");
            profiles.Add(new(id, name == $"{index:00}" ? $"一条龙 {name}" : $"{index:00}  ·  {name}", issue)
                { Tasks = apps.Select(DragonName).ToArray() });
        }
        return profiles;
    }

    internal static string DragonName(string id) => id switch
    {
        "email" => "邮件", "daily_signin" => "每日抽签", "random_play" => "录像店营业",
        "coffee" => "咖啡店", "charge_plan" => "体力刷本", "engagement_reward" => "活跃度奖励",
        "city_fund" => "丽都城募", "ridu_weekly" => "丽都周纪（领奖励）", "suibian_temple" => "随便观",
        _ => id
    };
}
