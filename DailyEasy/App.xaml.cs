using System.Windows;
using System.Security.Principal;
using System.Diagnostics;
using System.ComponentModel;

namespace DailyEasy;

public partial class App : Application
{
    Mutex? single;
    bool ownsMutex;
    readonly CancellationTokenSource lifetime = new();

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var store = LocalStore.Default();
        if (e.Args is ["--onedragon-ui"])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                await OneDragonWindow.Open(store.LoadSettings().Single(g => g.Game == Game.Zenless));
                Shutdown();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.GetBaseException().Message, "绝区零一条龙 · Daily Easy");
                Shutdown(1);
            }
            return;
        }
        bool fromCli = e.Args is ["--serve"];
        try
        {
            single = new Mutex(false, @"Local\DailyEasy.Gui");
            ownsMutex = single.WaitOne(e.Args is ["--run", ..] ? 12000 : 0);
        }
        catch (AbandonedMutexException) { ownsMutex = true; }
        catch (UnauthorizedAccessException)
        {
            if (fromCli) { Shutdown(1); return; }
            MessageBox.Show("Daily Easy 正在以管理员身份运行。如果已最小化，请单击系统托盘中的图标恢复窗口。", "Daily Easy");
            Shutdown();
            return;
        }
        if (!ownsMutex)
        {
            if (fromCli) { Shutdown(1); return; }
            MessageBox.Show("Daily Easy 已打开。如果已最小化，请单击系统托盘中的图标恢复窗口。", "Daily Easy");
            Shutdown();
            return;
        }

        try
        {
            var window = new MainWindow(store);
            window.Show();
            if (Elevated && e.Args is ["--run", var list, ..])
            {
                var games = Commands.SelectGames(list.ToLowerInvariant().Split(','));
                var id = e.Args is [_, _, var value] && Guid.TryParse(value, out var parsed) ? parsed : Guid.NewGuid();
                if (games.Length > 0) window.Begin(games, id);
            }
            _ = Task.Run(() => CommandServer.Listen(window, lifetime.Token));
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法打开 Daily Easy。\n{ex.GetBaseException().Message}\n{store.Root}", "Daily Easy");
            Shutdown(1);
        }
    }

    public static bool Elevated => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    internal static void Elevate(IEnumerable<Game> games, Guid runId)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "DailyEasy.dll"));
        start.ArgumentList.Add("--run");
        start.ArgumentList.Add(string.Join(",", games));
        start.ArgumentList.Add(runId.ToString());
        using var process = Process.Start(start) ?? throw new Win32Exception("无法请求管理员权限。");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        lifetime.Cancel();
        if (ownsMutex) single!.ReleaseMutex();
        single?.Dispose();
        base.OnExit(e);
    }
}
