using System.IO;
using Xunit;

namespace DailyEasy.Tests;

public class DailyPlanTests
{
    [Fact]
    public void LocalTimeAndOncePerDay()
    {
        var now = new DateTime(2026, 12, 17, 4, 5, 0, DateTimeKind.Local);
        var plan = new DailyPlan { Enabled = true, Games = [Game.Endfield, Game.Genshin] };
        Assert.Empty(plan.Due(now.AddSeconds(-1), default, []));
        Assert.Equal(plan.Games, plan.Due(now, default, []));
        Assert.Empty(plan.Due(now, DateOnly.FromDateTime(now), []));
        Assert.Empty((plan with { Remind = false }).Due(now.AddMinutes(1), default, []));
        Assert.Empty((plan with { Enabled = false }).Due(now, default, []));
        var batch = new Batch(now, [new(Game.Genshin, "", now, now, new(Outcome.Success, ""))]);
        Assert.Equal([Game.Endfield], plan.Due(now.AddHours(5), default, [batch]));
        Assert.Equal(plan.Games, plan.Due(now.AddDays(1), DateOnly.FromDateTime(now), [batch]));
    }

    [Fact]
    public void WindowsTaskDefinitionsUseSelectedTimeAndInteractiveAccount()
    {
        dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        scheduler.Connect();
        using var user = System.Security.Principal.WindowsIdentity.GetCurrent();
        var plan = new DailyPlan { Enabled = true, Time = new(6, 17), Games = [Game.Genshin, Game.Endfield] };
        string daily = PlanTask.BuildDefinition(scheduler, user.User!.Value, plan, false).XmlText;
        string login = PlanTask.BuildDefinition(scheduler, user.User.Value, plan, true).XmlText;
        Assert.Contains("T06:17:00", daily);
        Assert.Contains("InteractiveToken", daily);
        Assert.Contains("HighestAvailable", daily);
        Assert.Contains("--scheduled " + plan.Encode(), daily);
        Assert.Contains("LogonTrigger", login);
        Assert.Contains("--login " + plan.Encode(), login);
        Assert.DoesNotContain("HighestAvailable", login);
        Assert.Equal(plan.Games, DailyPlan.Decode(plan.Encode()).Games);
    }

    [Fact]
    public void SaveAndRestorePlan()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var store = new LocalStore(folder.FullName);
            Assert.False(store.LoadPlan().Enabled);
            var plan = new DailyPlan { Enabled = true, AtLogin = true, Time = new(5, 32), PowerOff = true, Games = [Game.Zenless] };
            store.SavePlan(plan);
            store.MarkAttempt(new DateOnly(2026, 12, 17));
            Assert.Equal(new DateOnly(2026, 12, 17), store.LastAttempt);
            Assert.Equal(plan.Time, store.LoadPlan().Time);
            Assert.Equal(plan.Games, store.LoadPlan().Games);
            Assert.True(store.LoadPlan().PowerOff);
            Assert.Throws<InvalidDataException>(() => store.SavePlan(plan with { Games = [] }));
        }
        finally { folder.Delete(true); }
    }
}
