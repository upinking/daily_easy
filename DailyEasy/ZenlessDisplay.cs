using Microsoft.Win32;

namespace DailyEasy;

// The China client persists Unity's command-line overrides on normal exit.
internal sealed class ZenlessDisplay
{
    const string GameKey = @"Software\miHoYo\绝区零";
    internal static readonly string[] Fields =
    [
        "Screenmanager Resolution Width_h182942802",
        "Screenmanager Resolution Height_h2627697771",
        "Screenmanager Fullscreen mode_h3630240806",
        "Screenmanager Resolution Use Native_h1405027254"
    ];
    static readonly int[] Windowed = [1920, 1080, 3, 0];
    readonly string key;
    readonly int[] original;

    ZenlessDisplay(string key, int[] original) => (this.key, this.original) = (key, original);

    static int[] Read(RegistryKey? root) =>
        Fields.Select(name => root?.GetValue(name) is int value ? value : -1).ToArray();

    internal static ZenlessDisplay? Capture(string key = GameKey)
    {
        using var root = Registry.CurrentUser.OpenSubKey(key);
        var values = Read(root);
        return values is [> 0, > 0, 0 or 1, 0 or 1] ? new(key, values) : null;
    }

    internal bool Restore()
    {
        using var root = Registry.CurrentUser.OpenSubKey(key, writable: true);
        if (root == null || !Read(root).SequenceEqual(Windowed)) return false;
        for (var i = 0; i < Fields.Length; i++)
            root.SetValue(Fields[i], original[i], RegistryValueKind.DWord);
        return true;
    }
}
