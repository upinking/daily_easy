using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace DailyEasy;

public partial class MainWindow
{
    bool deciding;
    DispatcherTimer? waitForDesktop;

    internal void OpenPlanPage() => PlanTab.IsChecked = true;

    void LoadDailyPlan()
    {
        try
        {
            var p = store.LoadPlan();
            ScheduleEnabled.IsChecked = p.Enabled;
            LoginTray.IsChecked = p.AtLogin;
            PlanTime.Text = p.Time.ToString("HH:mm", CultureInfo.InvariantCulture);
            CatchUp.SelectedIndex = p.Remind ? 0 : 1;
            PlanGenshin.IsChecked = p.Games.Contains(Game.Genshin);
            PlanEndfield.IsChecked = p.Games.Contains(Game.Endfield);
            PlanZenless.IsChecked = p.Games.Contains(Game.Zenless);
            PlanPower.IsChecked = p.PowerOff;
            PlanSummary.Text = p.Enabled ? $"每天 {PlanTime.Text}  ·  {p.Games.Length} 款游戏  ·  {(p.PowerOff ? "成功后关机" : "保持开机")}"
                : "每日执行未开启  ·  修改后点击「保存计划」";
            var last = store.LastAttempt;
            LastPlan.Text = last == default ? "暂无计划执行记录" : $"上次处理计划  {last:yyyy-MM-dd}";
            ReadLoginStatus();
        }
        catch (Exception ex) { ShowMessage(ex.Message); }
    }

    void ReadLoginStatus()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon");
        LoginStatus.Text = key?.GetValue("AutoAdminLogon")?.ToString() == "1"
            ? "系统已开启自动登录，请重启验证" : "系统尚未开启自动登录";
    }

    bool ParseTime(out TimeOnly time) => TimeOnly.TryParseExact(PlanTime.Text.Trim().Replace('：', ':'),
        ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    void PlanTimeChanged(object sender, TextChangedEventArgs e)
    {
        if (BiosTime == null) return;
        BiosTime.Text = ParseTime(out var time)
            ? $"建议在 BIOS 设置 {time.AddMinutes(-5):HH:mm} 开机，提前 5 分钟。软件仅修改日常时间。请保持插电、桌面已解锁。"
            : "请输入 24 小时制时间，例如 04:05。";
    }

    void ShowPlanGuide(object sender, RoutedEventArgs e)
    {
        if (!ParseTime(out var time)) { ShowMessage("请先输入时间，例如 04:05。"); return; }
        var wake = time.AddMinutes(-5);
        MessageBox.Show(this,
            $"1. 每日执行\n在「自动化」勾选每天定时运行，输入 {time:HH:mm}，选择游戏，点击保存计划并确认授权。按本机时间执行，游戏会占用键鼠。\n\n" +
            $"2. 完全关机后自动开机\n在 Windows 设置 → 系统 → 恢复 → 高级启动中重启。选择疑难解答 → 高级选项 → UEFI 固件设置。\n" +
            $"进入 Advanced → S4/S5 RTC Wake Settings。Wake system from S4/S5 选 Enabled。RTC Alarm Date 请选择每天或全部星期。如无明确选项，请先核对固件说明。\n" +
            $"将 Wake up hour / minute / second 依次设为 {wake.Hour} / {wake.Minute} / 0。核对 BIOS 时钟，按 F10 保存。更改日常时间后需单独调整开机时间。\n\n" +
            "3. 自动登录\n打开 Autologon，核对账户，在微软窗口输入账户密码（不能用 PIN），点 Enable。停用时点 Disable。请先测试重启后是否进入桌面。\n\n" +
            "4. 错过计划\n选择登录时提醒后，错过时间只提示一次，确认后才会补跑。取消每日执行不会关闭 BIOS 定时开机或 Windows 自动登录。",
            "修改运行时间与定时开机", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    async void OpenLogin(object sender, RoutedEventArgs e)
    {
        try
        {
            var file = Path.Combine(AppContext.BaseDirectory, "Autologon64.exe");
            if (!File.Exists(file))
            {
                Process.Start(new ProcessStartInfo("https://learn.microsoft.com/zh-cn/sysinternals/downloads/autologon") { UseShellExecute = true });
                return;
            }
            using var input = File.OpenRead(file);
            if (Convert.ToHexString(SHA256.HashData(input)) != "1DA6E3271F14C2EC4DC824E0DAC2D7AD9B967247F7F17FF0AEFE4CE28E1F1B89")
                throw new InvalidDataException("Autologon 文件已改变，请核对微软签名与版本。");
            using var process = Process.Start(new ProcessStartInfo(file) { UseShellExecute = true, Verb = "runas" });
            if (process != null) await process.WaitForExitAsync();
            ReadLoginStatus();
        }
        catch (Exception ex) { ShowMessage(ex.Message); }
    }

    void SaveDailyPlan(object sender, RoutedEventArgs e)
    {
        if (!Idle) return;
        if (!ParseTime(out var time)) { ShowMessage("请输入正确的时间，例如 04:05。"); return; }
        var selected = new List<Game>();
        if (PlanGenshin.IsChecked == true) selected.Add(Game.Genshin);
        if (PlanEndfield.IsChecked == true) selected.Add(Game.Endfield);
        if (PlanZenless.IsChecked == true) selected.Add(Game.Zenless);
        if (selected.Count == 0) { ShowMessage("请选择至少一款游戏。"); return; }
        var plan = new DailyPlan { AtLogin = LoginTray.IsChecked == true, Enabled = ScheduleEnabled.IsChecked == true,
            Games = selected.ToArray(), Time = time, Remind = CatchUp.SelectedIndex == 0, PowerOff = PlanPower.IsChecked == true };
        try
        {
            SavePlanCore(plan);
            ShowMessage("已保存计划，BIOS 开机时间需单独设置。");
        }
        catch (Exception ex) { ShowMessage(ex.Message); }
    }

    void SavePlanCore(DailyPlan plan)
    {
        plan.Validate();
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        info.ArgumentList.Add("--save-plan");
        info.ArgumentList.Add(plan.Encode());
        using var helper = Process.Start(info) ?? throw new InvalidOperationException("无法保存计划。");
        helper.WaitForExit();
        if (helper.ExitCode != 0) throw new InvalidOperationException("未保存，请检查任务计划程序和管理员权限。");
        store.TaskPlan = plan;
        LoadDailyPlan();
    }

    internal Reply ReceiveSchedule()
    {
        if (!Idle || deciding || HandingOver) return Reply.Fail(4, "忙碌中");
        try
        {
            if (App.Elevated)
            {
                Dispatcher.BeginInvoke(() => HandleSchedule());
                return Reply.Fail(4, "原窗口已接管");
            }
            if (store.LoadPlan().Due(DateTime.Now, store.LastAttempt, history).Length == 0)
                return Reply.Fail(4, "未到执行时间");
            HandingOver = true;
            return Reply.Success(new { handover = true });
        }
        catch (Exception ex) { return Reply.Fail(5, ex.Message); }
    }

    internal bool HandleSchedule(bool atLogin = false)
    {
        if (!Idle || deciding || HandingOver) return true;
        try
        {
            var plan = store.LoadPlan();
            var now = DateTime.Now;
            var day = DateOnly.FromDateTime(now);
            if (atLogin && !plan.Remind) return plan.AtLogin;
            var due = plan.Due(now, store.LastAttempt, history);
            if (due.Length == 0) return plan.AtLogin;
            if (!PlanTask.DesktopAvailable())
            {
                if (waitForDesktop == null)
                {
                    waitForDesktop = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
                    waitForDesktop.Tick += (_, _) =>
                    {
                        if (DateTime.Today == now.Date && !PlanTask.DesktopAvailable()) return;
                        waitForDesktop.Stop();
                        waitForDesktop = null;
                        if (DateTime.Today == now.Date) HandleSchedule(atLogin);
                    };
                    waitForDesktop.Start();
                }
                return true;
            }
            deciding = true;
            store.MarkAttempt(day);
            RestoreFromTray();
            if (atLogin || now >= day.ToDateTime(plan.Time).AddMinutes(1))
            {
                var names = string.Join("、", due.Select(g => g.Title()));
                var after = plan.PowerOff ? "全部成功后会倒计时关机。" : "完成后保持开机。";
                if (MessageBox.Show(this, $"已错过今天 {plan.Time:HH:mm} 的日常。现在补跑{names}吗？\n\n{after}选择「否」则今天跳过。",
                    "每日计划提醒", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes ||
                    DateTime.Today != now.Date)
                {
                    Caption.Text = "今天已跳过补跑";
                    return true;
                }
            }
            if (Idle && (App.Elevated || atLogin)) Begin(due, null, plan.PowerOff);
            else ShowMessage("计划无法启动，请检查权限与当前队列。");
            return true;
        }
        catch (Exception ex) { RestoreFromTray(); ShowMessage(ex.Message); return true; }
        finally { deciding = false; }
    }
}
