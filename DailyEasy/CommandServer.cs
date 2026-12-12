using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace DailyEasy;

internal static class CommandServer
{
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
                var reply = await window.Dispatcher.InvokeAsync(() => window.Control(args));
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
