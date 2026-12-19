using CommunityToolkit.Mvvm.ComponentModel;

namespace DailyEasy;

public sealed partial class GameCard : ObservableObject
{
    public GameSettings Settings { get; private set; }
    public Game Game => Settings.Game;
    public string Name => Game.Title();
    public string Tool => Game.Tool();
    public override string ToString() => Tool;
    public string ToolVersion => ToolUpdates.VersionLabel(Settings);
    public string Image => $"pack://application:,,,/DailyEasy;component/Assets/{Game}.jpg";
    public string Timeout => $"{Settings.Minutes} 分钟";
    public string ProfileName => Check.Selected?.Details ?? "未选择方案";
    public string TaskList => Check.Selected is { Tasks.Length: > 0 } p ? string.Join("\n", p.Tasks) : ProfileName;
    public string Action => Check.Ready ? "单独运行" : "配置方案";
    public string ActionIcon => Check.Ready ? "\uE768" : "\uE9E9";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ProfileName), nameof(Action), nameof(ActionIcon), nameof(TaskList))]
    private Check check = new([], null, "");
    [ObservableProperty] private string stage = "检查中";
    [ObservableProperty] private string color = Lavender;
    [ObservableProperty] private bool available = true;
    [ObservableProperty] private bool included = true;
    [ObservableProperty] private bool active;
    [ObservableProperty] private bool editing;

    public const string Green = "#61DBB2", Amber = "#FFCB81", Lavender = "#B9A6FF";
    public static string Tone(Outcome outcome) => outcome switch
    {
        Outcome.Success => Green,
        Outcome.Cancelled => "#B3B5CA",
        Outcome.Partial or Outcome.Unverified or Outcome.NotReady => Amber,
        _ => "#FF91A0"
    };

    public GameCard(GameSettings settings)
    {
        Settings = settings;
        Apply(settings, Tools.Inspect(settings));
    }

    public void Apply(GameSettings settings, Check inspection)
    {
        Settings = settings with { ProfileId = inspection.Selected?.Id ?? settings.ProfileId };
        Check = inspection;
        OnPropertyChanged(nameof(Timeout));
        OnPropertyChanged(nameof(ToolVersion));
        Stage = inspection.Ready ? "已就绪" : "待配置";
        Color = inspection.Ready ? Green : Amber;
    }
}

public record Activity(string Source, string Text, string Color)
{
    public string Time { get; } = DateTime.Now.ToString("HH:mm:ss");
}
