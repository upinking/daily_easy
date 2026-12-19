using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using System.Runtime.InteropServices;

namespace DailyEasy;

internal sealed record DailyPlan
{
    public bool AtLogin { get; init; }
    public bool Enabled { get; init; }
    public TimeOnly Time { get; init; } = new(4, 5);
    public bool Remind { get; init; } = true;
    public Game[] Games { get; init; } = Enum.GetValues<Game>();
    public bool PowerOff { get; init; }
    internal string Encode() => Convert.ToBase64String(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(this));
    internal static DailyPlan Decode(string encoded) =>
        System.Text.Json.JsonSerializer.Deserialize<DailyPlan>(Convert.FromBase64String(encoded))!.Validate();

    public DailyPlan Validate()
    {
        if (Games == null || Games.Length == 0 || Games.Any(g => !Enum.IsDefined(g)) ||
            Games.Distinct().Count() != Games.Length || Time.Ticks % TimeSpan.TicksPerMinute != 0)
            throw new InvalidDataException("请检查计划时间和所选游戏。");
        return this;
    }

    public Game[] Due(DateTime now, DateOnly attempted, IEnumerable<Batch> history)
    {
        var day = DateOnly.FromDateTime(now);
        var start = day.ToDateTime(Time);
        if (!Enabled || day == attempted || now < start || (!Remind && now >= start.AddMinutes(1))) return [];
        var done = history.SelectMany(b => b.Items)
            .Where(i => i.Result.Outcome == Outcome.Success && i.End.LocalDateTime.Date == now.Date)
            .Select(i => i.Game);
        return Games.Except(done).ToArray();
    }
}

internal static class PlanTask
{
    internal static void Register(DailyPlan plan)
    {
        plan.Validate();
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        service.Connect();
        dynamic folder = service.GetFolder(@"\");
        using var user = WindowsIdentity.GetCurrent();
        var sid = user.User!.Value;
        RegisterOne(service, folder, sid, plan, true);
        RegisterOne(service, folder, sid, plan, false);
    }

    static void RegisterOne(dynamic service, dynamic folder, string sid, DailyPlan plan, bool atLogin)
    {
        var name = (atLogin ? "DailyEasy-" : "DailyEasy-Run-") + sid;
        if (atLogin ? !plan.AtLogin && !(plan.Enabled && plan.Remind) : !plan.Enabled)
        {
            try { folder.DeleteTask(name, 0); }
            catch (Exception e) when (e.HResult == unchecked((int)0x80070002)) { }
            return;
        }
        dynamic task = BuildDefinition(service, sid, plan, atLogin);
        folder.RegisterTaskDefinition(name, task, 6, sid, null, 3);
    }

    internal static dynamic BuildDefinition(dynamic service, string sid, DailyPlan plan, bool atLogin)
    {
        dynamic task = service.NewTask(0);
        task.RegistrationInfo.Description = atLogin ? "Daily Easy · 登录后启动与错过提醒" : "Daily Easy · 每日游戏日常";
        task.Principal.UserId = sid;
        task.Principal.LogonType = 3; // InteractiveToken
        task.Principal.RunLevel = atLogin ? 0 : 1;
        task.Settings.ExecutionTimeLimit = "PT0S";
        task.Settings.MultipleInstances = 0; // The GUI mutex handles overlap.
        task.Settings.DisallowStartIfOnBatteries = false;
        task.Settings.StopIfGoingOnBatteries = false;
        task.Settings.StartWhenAvailable = false;
        if (atLogin)
        {
            dynamic login = task.Triggers.Create(9);
            login.UserId = sid;
            login.Delay = "PT15S";
        }
        else
        {
            dynamic daily = task.Triggers.Create(2);
            daily.StartBoundary = DateTime.Today.Add(plan.Time.ToTimeSpan()).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
            daily.DaysInterval = (short)1;
        }
        dynamic action = task.Actions.Create(0);
        action.Path = Environment.ProcessPath!;
        action.WorkingDirectory = AppContext.BaseDirectory;
        action.Arguments = (atLogin ? "--login " : "--scheduled ") + plan.Encode();
        return task;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")]
    static extern bool CloseDesktop(IntPtr desktop);
    internal static bool DesktopAvailable()
    {
        var desktop = OpenInputDesktop(0, false, 0x100);
        if (desktop == IntPtr.Zero) return false;
        CloseDesktop(desktop);
        return true;
    }
}
