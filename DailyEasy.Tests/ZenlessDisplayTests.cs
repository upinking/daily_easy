using System.IO;
using Microsoft.Win32;
using Xunit;

namespace DailyEasy.Tests;

public class ZenlessDisplayTests : IDisposable
{
    readonly string key = $@"Software\DailyEasy\Tests\{Guid.NewGuid():N}";

    void Set(params int[] values)
    {
        using var root = Registry.CurrentUser.CreateSubKey(key);
        for (var i = 0; i < values.Length; i++)
            root.SetValue(ZenlessDisplay.Fields[i], values[i]);
    }

    int[] Read()
    {
        using var root = Registry.CurrentUser.OpenSubKey(key)!;
        return ZenlessDisplay.Fields.Select(name => (int)root.GetValue(name)!).ToArray();
    }

    [Fact]
    public void RestoresOnlyTheFourOverriddenValues()
    {
        Set(2560, 1600, 1, 1);
        var snapshot = ZenlessDisplay.Capture(key)!;
        Set(1920, 1080, 3, 0);
        using var root = Registry.CurrentUser.OpenSubKey(key, true)!;
        root.SetValue("Other", 7);
        Assert.True(snapshot.Restore());
        Assert.Equal([2560, 1600, 1, 1], Read());
        Assert.Equal(7, root.GetValue("Other"));
        Assert.False(snapshot.Restore());
    }

    [Fact]
    public void LeavesMissingWindowedOrManuallyChangedPreferencesAlone()
    {
        Assert.Null(ZenlessDisplay.Capture(key));
        Set(1920, 1080, 3, 0);
        Assert.Null(ZenlessDisplay.Capture(key));
        Set(2560, 1600, 1, 1);
        var snapshot = ZenlessDisplay.Capture(key)!;
        Set(1600, 900, 3, 0);
        Assert.False(snapshot.Restore());
        Assert.Equal([1600, 900, 3, 0], Read());
    }

    [Fact]
    public void ShortcutRequiresANewWindowLaunchInTheOneDragonLog()
    {
        var log = Path.GetTempFileName();
        try
        {
            const string command = "[open_game.py 47] [INFO]: 命令行指令 cmd /c \"start \"\" /d \"D:\\Game\" \"ZenlessZoneZero.exe\"  ";
            const string window = command + "-screen-width 1920 -screen-height 1080 -screen-fullscreen 0  -monitor 1 & exit\"\n";
            File.WriteAllText(log, window);
            var offset = new FileInfo(log).Length;
            var since = File.GetCreationTimeUtc(log).AddTicks(1);
            File.AppendAllText(log, command + "& exit\"\n");
            Assert.False(OneDragonWindow.HasWindowLaunch(log, since, offset));
            File.AppendAllText(log, window);
            Assert.True(OneDragonWindow.HasWindowLaunch(log, since, offset));
        }
        finally { File.Delete(log); }
    }

    public void Dispose() => Registry.CurrentUser.DeleteSubKey(key, false);
}
