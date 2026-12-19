using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using System.Text;
using System.Text.Json;

namespace DailyEasy;

internal static class CommandServer
{
    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);

    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(uint pid);

    internal static async Task<bool> ShowExisting(string? pipeName = null, bool scheduled = false)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var pipe = new NamedPipeClientStream(".", pipeName ?? Commands.PipeName,
                PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                TokenImpersonationLevel.Anonymous);
            await pipe.ConnectAsync(timeout.Token);
            // Explorer gives foreground activation to the new process. Pass it to the existing window.
            if (GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid))
                AllowSetForegroundWindow(pid);
            await pipe.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(new[] { scheduled ? "scheduled" : "show" }), timeout.Token);
            using var reader = new StreamReader(pipe);
            var line = await reader.ReadLineAsync(timeout.Token);
            if (line == null) return false;
            using var reply = JsonDocument.Parse(line);
            return reply.RootElement.GetProperty("ok").GetBoolean();
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException
                                   or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return false;
        }
    }

    internal static async Task Listen(MainWindow window, CancellationToken token, string? pipeName = null)
    {
        var name = pipeName ?? Commands.PipeName;
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Message, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(3000);
                var buffer = new byte[2048];
                int count = await pipe.ReadAsync(buffer, deadline.Token);
                if (count == 0 || !pipe.IsMessageComplete) continue;
                var args = JsonSerializer.Deserialize<string[]>(buffer.AsSpan(0, count));
                if (args == null) continue;
                deadline.CancelAfter(Timeout.Infinite);
                // Only fixed commands cross the pipe. All queue transitions run on the UI thread.
                var reply = await window.Dispatcher.InvokeAsync(() => args is ["scheduled"] ? window.ReceiveSchedule() : window.Control(args));
                deadline.CancelAfter(3000);
                await pipe.WriteAsync(Encoding.UTF8.GetBytes(reply.ToJson() + "\n"), deadline.Token);
                // Allow the caller to finish reading before handing the mutex to the elevated app.
                _ = await pipe.ReadAsync(buffer.AsMemory(0, 1), deadline.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or JsonException) { }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine(ex);
                await Task.Delay(500);
            }
            finally
            {
                if (window.HandingOver && !token.IsCancellationRequested)
                    _ = window.Dispatcher.BeginInvoke(() => System.Windows.Application.Current.Shutdown());
            }
            if (window.HandingOver) break;
        }
    }
}
