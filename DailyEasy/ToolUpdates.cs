using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace DailyEasy;

internal sealed record MaaPackage(string Tag, Uri Url, string Digest);

internal static class ToolUpdates
{
    const string Repo = "https://github.com/MaaEnd/MaaEnd";
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(12), DefaultRequestHeaders = { { "User-Agent", "DailyEasy/1.0" } } };

    internal static string Homepage(Game game) => game switch
    {
        Game.Genshin => "https://bettergi.com/",
        Game.Endfield => "https://maaend.com/",
        _ => "https://one-dragon.com/zzz/zh/"
    };

    internal static string VersionLabel(GameSettings game)
    {
        try
        {
            if (!File.Exists(game.ToolPath)) return "未安装";
            if (game.Game == Game.Genshin) return FileVersionInfo.GetVersionInfo(game.ToolPath).ProductVersion ?? "本机版本";
            if (game.Game == Game.Endfield) return Tools.Read(Path.Combine(game.Directory, "interface.json")).GetProperty("version").GetString()!;
            var git = Path.Combine(game.Directory, ".git");
            var head = File.ReadAllText(Path.Combine(git, "HEAD")).Trim();
            if (head.StartsWith("ref: refs/heads/") && Regex.IsMatch(head[5..], @"^refs/heads/[\w-]+$"))
                head = File.ReadAllText(Path.Combine(git, head[5..])).Trim();
            return Regex.IsMatch(head, "^[a-f0-9]{40}$") ? "代码 " + head[..7] : "集成启动器";
        }
        catch { return "版本未知"; }
    }

    internal static void RequireIdle()
    {
        if (WindowsSession.Conflict() is { } issue) throw new InvalidOperationException(issue);
        if (Process.GetProcessesByName("BetterGI.update").Length > 0) throw new InvalidOperationException("请先等待 BetterGI 更新结束。");
    }

    internal static void Open(GameSettings game, bool update = false)
    {
        RequireIdle();
        string[] names = game.Game switch
        {
            Game.Genshin => ["BetterGI.exe"],
            Game.Endfield => ["MaaEnd.exe","mxu.exe"],
            _ => ["OneDragon-RuntimeLauncher.exe","OneDragon-Launcher.exe"]
        };
        if (!File.Exists(game.ToolPath) || !names.Contains(Path.GetFileName(game.ToolPath), StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("请在设置页核对工具路径。");
        var start = new ProcessStartInfo(game.ToolPath) { WorkingDirectory = game.Directory, UseShellExecute = true };
        if (update && game.Game == Game.Genshin)
        {
            start.FileName = Path.Combine(game.Directory, "BetterGI.update.exe");
            start.Arguments = "-I --source github";
            if (!File.Exists(start.FileName)) throw new FileNotFoundException("缺少 BetterGI.update.exe，请安装完整版。");
        }
        else if (game.Game == Game.Zenless)
        {
            if (update)
            {
                var env = Path.Combine(game.Directory, "config", "env.yml");
                if (File.Exists(env) && Tools.Yaml(env).Value("auto_update_code").Equals("false",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("请先在一条龙的资源管理中开启代码自动更新。");
                if (Path.GetFileName(game.ToolPath) != names[0]) throw new InvalidOperationException("请在设置中选择集成启动器。");
            }
            start.FileName = Environment.ProcessPath!;
            start.Arguments = "--onedragon-ui";
            start.WorkingDirectory = AppContext.BaseDirectory;
        }
        using var process = Process.Start(start) ?? throw new InvalidOperationException("启动失败");
    }

    internal static MaaPackage ParsePackage(string tag, string html)
    {
        if (!Regex.IsMatch(tag, @"^v\d+\.\d+\.\d+$")) throw new InvalidDataException("未识别稳定版版本号。");
        var path = $"/MaaEnd/MaaEnd/releases/download/{tag}/MaaEnd-win-x86_64-{tag}.zip";
        var asset = html.Split("<li", StringSplitOptions.None).FirstOrDefault(a => a.Contains($"href=\"{path}\""));
        var hash = Regex.Match(asset ?? "", "sha256:([0-9a-f]{64})").Groups[1].Value;
        if (hash.Length != 64) throw new InvalidDataException("未找到官方 Windows x64 包及校验值。");
        return new(tag, new Uri("https://github.com" + path), hash);
    }

    internal static async Task<MaaPackage> Latest(CancellationToken token)
    {
        using var response = await Http.GetAsync(Repo + "/releases/latest",HttpCompletionOption.ResponseHeadersRead,token);
        response.EnsureSuccessStatusCode();
        var tag = response.RequestMessage!.RequestUri!.Segments[^1];
        if (!Regex.IsMatch(tag, @"^v\d+\.\d+\.\d+$")) throw new InvalidDataException("未识别 GitHub 最新稳定版。");
        return ParsePackage(tag, await Http.GetStringAsync($"{Repo}/releases/expanded_assets/{tag}",token));
    }

    internal static async Task<GameSettings> Install(GameSettings game, MaaPackage package, IProgress<string> progress, CancellationToken token)
    {
        var target = Path.Combine(Path.GetDirectoryName(game.Directory)!, $"MaaEnd-win-x86_64-{package.Tag}");
        if (Directory.Exists(target)) throw new IOException("目标版本目录已存在，请在设置中核对安装路径。");
        var temp = Directory.CreateTempSubdirectory("DailyEasy-");
        try
        {
            var zip = Path.Combine(temp.FullName, "MaaEnd.zip");
            using var reply = await Http.GetAsync(package.Url,HttpCompletionOption.ResponseHeadersRead,token);
            reply.EnsureSuccessStatusCode();
            await using (var stream = await reply.Content.ReadAsStreamAsync(token))
            await using (var output = File.Create(zip))
            {
                var buffer = new byte[131072];
                long last = -1;
                int n;
                while ((n = await stream.ReadAsync(buffer, token)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0,n),token);
                    var mb = output.Length / 1048576;
                    if (mb != last) progress.Report($"正在下载 MaaEnd {package.Tag}  ·  {last = mb} MB");
                }
            }
            progress.Report("正在校验安装包和迁移配置…");
            await using var input = File.OpenRead(zip);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(input, token));
            if (!hash.Equals(package.Digest,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("安装包 SHA-256 校验失败。");
            var stage = Path.Combine(Path.GetDirectoryName(target)!, ".DailyEasy-" + Guid.NewGuid().ToString("N"));
            try
            {
                await Task.Run(() => ZipFile.ExtractToDirectory(zip,stage),token);
                token.ThrowIfCancellationRequested();
                RequireIdle();
                var exe = Directory.EnumerateFiles(stage, "MaaEnd.exe", SearchOption.AllDirectories).Single();
                var root = Path.GetDirectoryName(exe)!;
                var config = Path.Combine(root, "config");
                Directory.CreateDirectory(config);
                foreach (var file in Directory.GetFiles(Path.Combine(game.Directory, "config"), "*.json"))
                    File.Copy(file, Path.Combine(config,Path.GetFileName(file)),true);
                var trial = game with { ToolPath = exe };
                if (VersionLabel(trial) != package.Tag || !Tools.Inspect(trial).Ready)
                    throw new InvalidDataException("新版目录或日常配置校验失败，继续使用旧版。");
                Directory.Move(root,target);
                return game with { ToolPath = Path.Combine(target,"MaaEnd.exe") };
            }
            finally { if (Directory.Exists(stage)) Directory.Delete(stage,true); }
        }
        finally { temp.Delete(true); }
    }
}
