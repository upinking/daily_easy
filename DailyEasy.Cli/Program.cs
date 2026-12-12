using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using DailyEasy;

Console.OutputEncoding = new UTF8Encoding(false);
try
{
    var command = args.Select(s => s.ToLowerInvariant()).ToArray();
    if (command is [] or ["help" or "--help" or "-h"])
        return Print(Reply.Success(new { commands = Commands.Usage, games = new[] { "genshin", "endfield", "zenless" } }));
    if (!Commands.Valid(command)) return Print(Reply.Fail(2, "参数无效", Commands.Usage));
    if (command[0] is "check" or "history" or "result")
        return Print(Commands.Read(command, LocalStore.Default()));

    using var pipe = new NamedPipeClientStream(".", Commands.PipeName,
        PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
    try { await pipe.ConnectAsync(500); }
    catch (TimeoutException)
    {
        bool open;
        try
        {
            open = Mutex.TryOpenExisting(@"Local\DailyEasy.Gui", out var instance);
            instance?.Dispose();
        }
        catch (UnauthorizedAccessException) { open = true; }
        if (!open)
        {
            if (command[0] == "status") return Print(Reply.Success(new { state = "offline", visible = false }));
            if (command[0] is "stop" or "hide") return Print(Reply.Fail(4, "Daily Easy 未运行"));
            var exe = Path.Combine(AppContext.BaseDirectory, "DailyEasy.exe");
            if (!File.Exists(exe)) return Print(Reply.Fail(5, "请将 daily.exe 与 DailyEasy.exe 放在同一目录"));
            using var app = Process.Start(new ProcessStartInfo(exe, "--serve")
            {
                // The long-lived GUI must not inherit the CLI's redirected stdout and hold an AI caller open.
                UseShellExecute = true, WorkingDirectory = AppContext.BaseDirectory
            });
        }
        await pipe.ConnectAsync(10000);
    }
    // Never retry a submitted request: a timeout can also mean that Windows is awaiting UAC.
    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
    await pipe.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(command), limit.Token);
    using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
    var response = await reader.ReadLineAsync(limit.Token);
    if (response == null) return Print(Reply.Fail(5, "连接中断，请先查询 status 再决定是否重试"));
    using var doc = JsonDocument.Parse(response);
    var exitCode = doc.RootElement.GetProperty("code").GetInt32();
    Console.WriteLine(response);
    return exitCode;
}
catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
{
    return Print(Reply.Fail(5, "连接超时，请检查桌面端版本或授权提示，并查询 status，避免重复启动"));
}
catch (Exception ex) { return Print(Reply.Fail(5, ex.GetBaseException().Message)); }

static int Print(Reply reply)
{
    Console.WriteLine(reply.ToJson());
    return reply.Code;
}
