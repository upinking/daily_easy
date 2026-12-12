using System.Windows;
using System.Security.Principal;
using System.Diagnostics;
using System.ComponentModel;

namespace DailyEasy;

public partial class App : Application
{
    Mutex? single;
    bool ownsMutex;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var store = new LocalStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DailyEasy"));
        if (e.Args.FirstOrDefault() == "--desktop-worker")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int code;
            try { code = await Task.Run(() => BackgroundRun.Worker(e.Args, store)); }
            catch (Exception ex) { Debug.WriteLine(ex); code = 4; }
            Shutdown(code);
            return;
        }
        try
        {
            single = new Mutex(false, @"Local\DailyEasy.Gui");
            ownsMutex = single.WaitOne(e.Args.Length == 0 ? 0 : 12000);
        }
        catch (AbandonedMutexException) { ownsMutex = true; }
        catch (UnauthorizedAccessException)
        {
            MessageBox.Show("请先退出以管理员身份打开的 Daily Easy，然后重新打开。", "Daily Easy");
            Shutdown();
            return;
        }
        if (!ownsMutex)
        {
            MessageBox.Show("Daily Easy 已打开，请在原窗口操作。", "Daily Easy");
            Shutdown();
            return;
        }

        try
        {
            var window = new MainWindow(store);
            window.Show();
            if (e.Args is ["--test-desktop"] && Elevated)
                await window.Dispatcher.InvokeAsync(() => window.Begin([], true));
            if (e.Args.Length == 2 && e.Args[0] == "--run" && Elevated)
            {
                var games = Enum.GetValues<Game>().Where(g => e.Args[1].Split(',').Contains(g.ToString())).ToArray();
                if (games.Length > 0) await window.Dispatcher.InvokeAsync(() => window.Begin(games));
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法打开 Daily Easy。\n{ex.GetBaseException().Message}\n{store.Root}", "Daily Easy");
            Shutdown(1);
        }
    }

    public static bool Elevated => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    public static void Elevate(IEnumerable<Game> games, bool probe)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "DailyEasy.dll"));
        start.ArgumentList.Add(probe ? "--test-desktop" : "--run");
        if (!probe) start.ArgumentList.Add(string.Join(",", games));
        using var process = Process.Start(start) ?? throw new Win32Exception("无法请求管理员权限。");
        Current.Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (ownsMutex) single!.ReleaseMutex();
        single?.Dispose();
        base.OnExit(e);
    }
}
