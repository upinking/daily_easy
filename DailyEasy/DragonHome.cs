using System.Diagnostics;
using System.Windows.Automation;
using System.Runtime.InteropServices;

namespace DailyEasy;

// The GUI uses the active account and its own after-run action. Never use it
// when that could select a different account, multiple accounts, or shutdown.
internal sealed class DragonHome
{
    internal static bool CanUse(GameSettings game, Profile profile)
    {
        if (game.Game != Game.Zenless) return false;
        var config = Tools.Yaml(Path.Combine(game.Directory, "config", "one_dragon.yml"));
        var instances = config.Rows("instance_list").ToArray();
        return instances.Length == 1 && instances[0].Value("idx") == profile.Id &&
            instances[0].Value("active").Equals("true", StringComparison.OrdinalIgnoreCase) &&
            !instances[0].Value("active_in_od").Equals("false", StringComparison.OrdinalIgnoreCase) &&
            config.Value("after_done") is "" or "无";
    }

    // Called on the queue worker. Select the semantic Qt control only inside
    // the exact launcher window, with no foreground clicks or global hotkeys.
    // Only inspect login UI event names in this launch's Unity log. Never store log contents.
    internal static bool LoginVisible(DateTime started, string? log = null)
    {
        log ??= Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "..","LocalLow","miHoYo","绝区零","Player.log"));
        try
        {
            if (!File.Exists(log) || File.GetLastWriteTimeUtc(log) < started) return false;
            using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > 512 * 1024) stream.Seek(-512 * 1024,SeekOrigin.End);
            using var reader = new StreamReader(stream);
            bool waiting = false;
            while (reader.ReadLine() is { } line)
            {
                if (line is "Login.PhoneLogin pluginui is showed." or "Login.AccountLogin pluginui is showed."
                    or "Login.ProtocolReConfirm pluginui is showed.") waiting = true;
                if (line == "Login.SuccessTip pluginui is showed.") waiting = false;
            }
            return waiting;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    nint home;

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(nint window, out int pid);

    [DllImport("user32.dll")]
    static extern bool PostMessageW(nint window, uint message, nint wparam, nint lparam);

    // Qt can make the UID mask overlay the process's "main window" during play.
    internal bool Close(Process process) => home != 0 && GetWindowThreadProcessId(home, out var pid) != 0 &&
        pid == process.Id && PostMessageW(home, 0x0010, 0, 0);

    internal bool Invoke(Process process, bool stop = false)
    {
        try
        {
            process.Refresh();
            if (home == 0)
            {
                if (process.MainWindowHandle == 0 || !process.MainWindowTitle.Contains("一条龙")) return false;
                home = process.MainWindowHandle;
            }
            var window = AutomationElement.FromHandle(home);
            if (window.Current.ProcessId != process.Id) return false;
            var controls = window.FindAll(TreeScope.Descendants, new PropertyCondition(
                AutomationElement.ClassNameProperty, stop ? "PushButton" : "PillPushButton"));
            foreach (AutomationElement control in controls)
            {
                var state = control.Current;
                if (state.ProcessId != process.Id || !state.IsEnabled || state.IsOffscreen) continue;
                if (stop ? !state.Name.StartsWith("停止 ", StringComparison.Ordinal) : state.Name != "启动一条龙") continue;
                if (!control.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern)) continue;
                ((InvokePattern)pattern).Invoke();
                return true;
            }
        }
        catch (ElementNotAvailableException) { home = 0; }
        catch (ElementNotEnabledException) { }
        catch (COMException) { }
        return false;
    }
}
