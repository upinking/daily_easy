using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace DailyEasy;

internal static class BackgroundRun
{
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetNamedPipeClientProcessId(SafePipeHandle handle, out int pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle handle, out int pid);

    static readonly JsonSerializerOptions Json = new() { IgnoreReadOnlyProperties = true };
    internal record Event(Update? Progress = null, string? Pause = null, Batch? Finished = null, string? Error = null);
    static string PipeName(Guid key) => $"DailyEasy-{key:N}";

    // Only an interactive token in the named child session, no stored credentials or scheduled trigger.
    static void StartWorker(Guid key, int session)
    {
        using var identity = WindowsIdentity.GetCurrent();
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        service.Connect();
        dynamic folder = service.GetFolder(@"\");
        dynamic definition = service.NewTask(0);
        definition.RegistrationInfo.Author = "Daily Easy";
        definition.Settings.AllowDemandStart = true;
        definition.Settings.DisallowStartIfOnBatteries = false;
        definition.Settings.StopIfGoingOnBatteries = false;
        definition.Settings.ExecutionTimeLimit = "PT0S";
        definition.Principal.UserId = identity.Name;
        definition.Principal.LogonType = 3;
        definition.Principal.RunLevel = 1;
        dynamic action = definition.Actions.Create(0);
        action.Path = Environment.ProcessPath!;
        action.WorkingDirectory = AppContext.BaseDirectory;
        action.Arguments = $"--desktop-worker {key:N} {session} {Environment.ProcessId}";
        var name = PipeName(key);
        dynamic task = folder.RegisterTaskDefinition(name, definition, 2, identity.Name, null, 3, null);
        try
        {
            if (task.RunEx(null, 4, session, null) == null)
                throw new InvalidOperationException("任务计划程序未能在后台启动执行进程。");
        }
        finally { folder.DeleteTask(name, 0); }
    }

    static bool SameProgram(int pid, int session, bool child)
    {
        using var other = Process.GetProcessById(pid);
        return (other.SessionId == session) == child &&
            string.Equals(other.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
    }

    public static async Task<Batch> Run(int session, Game[] selection, Action<Update> update,
        Func<string, CancellationToken, Task> pause, CancellationToken token)
    {
        using var self = Process.GetCurrentProcess();
        if (session == self.SessionId || !BackgroundDesktop.Active(session))
            throw new InvalidOperationException("后台桌面未连接，已阻止在主桌面启动游戏。");
        var key = Guid.NewGuid();
        using var pipe = new NamedPipeServerStream(PipeName(key), PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 32768, 32768);
        token.ThrowIfCancellationRequested();
        await Task.Run(() => StartWorker(key, session), token);
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(token);
        startup.CancelAfter(TimeSpan.FromSeconds(35));
        try { await pipe.WaitForConnectionAsync(startup.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("后台执行进程未响应，请检查任务计划程序及子会话中的权限。");
        }
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out int id) || !SameProgram(id, session, true))
            throw new InvalidOperationException("无法核实后台进程身份，已取消启动。");
        token.ThrowIfCancellationRequested();
        return await Receive(pipe, selection, update, pause, token);
    }

    static StreamWriter Writer(Stream pipe) => new(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

    internal static async Task<Batch> Receive(Stream pipe, Game[] selection, Action<Update> update,
        Func<string, CancellationToken, Task> pause, CancellationToken token)
    {
        using var input = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
        using var output = Writer(pipe);
        using var shutdown = new CancellationTokenSource();
        output.WriteLine(JsonSerializer.Serialize(selection));
        using var registration = token.Register(() =>
        {
            shutdown.CancelAfter(TimeSpan.FromSeconds(55));
            try { lock (output) output.WriteLine("stop"); }
            catch (IOException) { }
        });
        while (await input.ReadLineAsync(shutdown.Token) is { } line)
        {
            var message = JsonSerializer.Deserialize<Event>(line, Json) ?? throw new InvalidDataException();
            if (message.Progress != null) update(message.Progress);
            if (message.Error != null) throw new InvalidOperationException(message.Error);
            if (message.Finished != null) return message.Finished;
            if (message.Pause != null && !token.IsCancellationRequested)
            {
                try
                {
                    await pause(message.Pause, token);
                    token.ThrowIfCancellationRequested();
                    lock (output) output.WriteLine("resume");
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            }
        }
        throw new IOException("后台进程已断开，未启动后续任务。请查看后台桌面确认游戏状态。");
    }

    public static async Task<int> Worker(string[] args, LocalStore store)
    {
        if (!App.Elevated || args.Length != 4 || !Guid.TryParseExact(args[1], "N", out var key) ||
            !int.TryParse(args[2], out var session) || !int.TryParse(args[3], out var parent)) return 1;
        using var self = Process.GetCurrentProcess();
        if (self.SessionId != session || session <= 0) return 2;
        using var pipe = new NamedPipeClientStream(".", PipeName(key), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(30000);
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid) || pid != parent ||
            !SameProgram(pid, session, false)) return 3;
        await Serve(pipe, store, (g, p) => new WindowsSession(g, p), WindowsSession.Conflict);
        return 0;
    }

    sealed class Reporter(Action<Update> send) : IProgress<Update>
    {
        public void Report(Update value) => send(value);
    }

    internal static async Task Serve(Stream pipe, LocalStore store, Func<GameSettings, Profile, ISession> factory,
        Func<string?> conflict)
    {
        using var input = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
        using var output = Writer(pipe);
        using var stop = new CancellationTokenSource();
        using var listening = new CancellationTokenSource();
        using var resume = new SemaphoreSlim(0);
        void Send(Event message)
        {
            try { output.WriteLine(JsonSerializer.Serialize(message, Json)); }
            catch (IOException) { stop.Cancel(); }
        }
        async Task Listen()
        {
            try
            {
                while (await input.ReadLineAsync(listening.Token) is { } command)
                    if (command == "resume") resume.Release();
                    else break;
            }
            catch (IOException) { }
            catch (OperationCanceledException) { return; }
            stop.Cancel();
        }

        using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var request = await input.ReadLineAsync(startup.Token);
        if (request == null) return;
        var commands = Listen();
        try
        {
            var selection = JsonSerializer.Deserialize<Game[]>(request) ?? throw new InvalidDataException();
            var settings = store.LoadSettings();
            var queue = selection.Distinct().Select(id => settings.Single(s => s.Game == id)).ToArray();
            var runner = new QueueRunner(factory, conflict, (issue, token) =>
            {
                Send(new(Pause: issue));
                return resume.WaitAsync(token);
            }, new Reporter(update => Send(new(Progress: update))));
            var batch = await runner.Run(queue, stop.Token);
            Send(new(Finished: batch));
        }
        catch (Exception ex) { Send(new(Error: ex.Message)); }
        finally
        {
            listening.Cancel();
            await commands;
        }
    }
}
