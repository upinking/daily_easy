using System.Windows;
using System.Security.Principal;
using System.Diagnostics;
using System.ComponentModel;

namespace DailyEasy;

public partial class App : Application
{
    System.Windows.Interop.HwndSource? activation;
    Mutex? single;
    bool ownsMutex;
    readonly CancellationTokenSource lifetime = new();

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var store = LocalStore.Default();
        if (e.Args is ["--save-plan", var encoded])
        {
            try
            {
                if (!Elevated) throw new UnauthorizedAccessException();
                var plan = DailyPlan.Decode(encoded);
                PlanTask.Register(plan);
                store.SavePlan(plan);
                Shutdown();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.GetBaseException().Message, "无法保存每日计划");
                Shutdown(1);
            }
            return;
        }
        bool scheduled = e.Args is ["--scheduled" or "--login", _];
        void TracePlan(string info)
        {
            if (!scheduled) return;
            try
            {
                Directory.CreateDirectory(store.Root);
                File.AppendAllText(Path.Combine(store.Root, "schedule.log"), $"{DateTime.Now:s} {e.Args[0]} {info}\n");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        TracePlan($"启动 {Environment.ProcessId} elevated={Elevated} root={store.Root}");
        if (scheduled)
        {
            try
            {
                var taskPlan = DailyPlan.Decode(e.Args[1]);
                TracePlan($"登录自启={taskPlan.AtLogin} 定时={taskPlan.Enabled} 配置文件={string.Join(",", Directory.GetFiles(store.Root, "*.json").Select(Path.GetFileName))}");
                store.TaskPlan = taskPlan;
            }
            catch (Exception ex) { TracePlan(ex.Message); Shutdown(1); return; }
        }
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
        catch (UnauthorizedAccessException) { ownsMutex = false; }
        if (!ownsMutex && scheduled)
        {
            TracePlan("已有窗口");
            // An idle non-elevated copy yields to the scheduled task only when a run is due.
            if (!Elevated || single == null || !await CommandServer.ShowExisting(scheduled: true))
            { Shutdown(); return; }
            try { ownsMutex = single.WaitOne(5000); }
            catch (AbandonedMutexException) { ownsMutex = true; }
            if (!ownsMutex) { Shutdown(); return; }
        }
        if (!ownsMutex)
        {
            if (fromCli) { Shutdown(1); return; }
            if (e.Args.Length==0)
            {
                // A second click can arrive before the first instance has created its listener.
                for (int attempt=0; attempt<30; attempt++)
                {
                    if (WindowActivation.Request()) { Shutdown(); return; }
                    await Task.Delay(100);
                }
                // Backward compatibility for older instances, without a blocking duplicate dialog.
                Shutdown(await CommandServer.ShowExisting() || WindowActivation.Request() ? 0 : 1);
                return;
            }
            MessageBox.Show("当前已有 Daily Easy 实例，无法重复执行启动参数。","Daily Easy");
            Shutdown(1);
            return;
        }

        try
        {
            var window = new MainWindow(store);
            activation=WindowActivation.Listen(window.RestoreFromTray);
            if (!scheduled) window.Show();
            else
            {
                TracePlan($"加载配置 {store.LoadPlan().AtLogin} {store.LoadPlan().Enabled}");
                if (!window.HandleSchedule(e.Args[0] == "--login")) { Shutdown(); return; }
                TracePlan("窗口就绪");
            }
            if (e.Args is ["--automation"]) window.OpenPlanPage();
            if (Elevated && e.Args is ["--run", var list, ..])
            {
                var games = Commands.SelectGames(list.ToLowerInvariant().Split(','));
                var id = e.Args is [_, _, var value, ..] && Guid.TryParse(value, out var parsed) ? parsed : Guid.NewGuid();
                if (games.Length > 0) window.Begin(games, id, e.Args is [_, _, _, "--power-off"]);
            }
            _ = Task.Run(() => CommandServer.Listen(window, lifetime.Token));
        }
        catch (Exception ex)
        {
            TracePlan(ex.GetBaseException().Message);
            MessageBox.Show($"无法打开 Daily Easy。\n{ex.GetBaseException().Message}\n{store.Root}", "Daily Easy");
            Shutdown(1);
        }
    }

    public static bool Elevated => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    internal static void Elevate(IEnumerable<Game> games, Guid runId, bool powerOff)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "DailyEasy.dll"));
        start.ArgumentList.Add("--run");
        start.ArgumentList.Add(string.Join(",", games));
        start.ArgumentList.Add(runId.ToString());
        if (powerOff) start.ArgumentList.Add("--power-off");
        using var process = Process.Start(start) ?? throw new Win32Exception("无法请求管理员权限。");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        activation?.Dispose();
        lifetime.Cancel();
        if (ownsMutex) single!.ReleaseMutex();
        single?.Dispose();
        base.OnExit(e);
    }
}
