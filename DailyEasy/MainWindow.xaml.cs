using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;

namespace DailyEasy;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    readonly LocalStore store;
    readonly ObservableCollection<GameCard> games;
    readonly ObservableCollection<Batch> history;
    readonly ObservableCollection<Activity> activities = [];
    readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Stopwatch elapsed = new();
    GameCard editing;
    Point? dragStart;
    CancellationTokenSource? cancellation;
    TaskCompletionSource? resume;
    bool loading;
    bool running;
    BackgroundDesktop? desktop;
    System.Windows.Forms.NotifyIcon? tray;
    bool InBackground => Mode.SelectedIndex == 0;
    public bool Idle => !running;
    public event PropertyChangedEventHandler? PropertyChanged;

    public MainWindow(LocalStore local)
    {
        store = local;
        games = new(store.LoadSettings().Select(g => new GameCard(g)));
        history = new(store.LoadHistory());
        editing = games[0];
        InitializeComponent();
        DataContext = this;
        Mode.SelectedIndex = store.Background ? 0 : 1;
        Cards.ItemsSource = Picker.ItemsSource = games;
        Records.ItemsSource = history;
        Feed.ItemsSource = activities;
        Empty.Visibility = history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        toastTimer.Tick += (_, _) => HideMessage();
        clock.Tick += (_, _) => TimerText.Text = RunItem.FormatDuration(elapsed.Elapsed);
        HomeTab.IsChecked = true;
        DisplayChecks();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
    }

    void Navigate(object sender, RoutedEventArgs e)
    {
        var page = sender == HomeTab ? Home : sender == SettingsTab ? Preferences : History;
        foreach (var view in new[] { Home, Preferences, History })
            view.Visibility = view == page ? Visibility.Visible : Visibility.Collapsed;
        if (page == Preferences) LoadEditor();
        HideMessage();
        if (!SystemParameters.ClientAreaAnimation) return;
        page.RenderTransform = new TranslateTransform();
        page.RenderTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(7, 0, TimeSpan.FromMilliseconds(210)) { DecelerationRatio = .9 });
        page.BeginAnimation(OpacityProperty, new DoubleAnimation(.5, 1, TimeSpan.FromMilliseconds(180)));
    }

    void ShowMessage(string message)
    {
        NoticeText.Text = message;
        Notice.Visibility = Visibility.Visible;
        toastTimer.Stop();
        toastTimer.Start();
    }

    void HideMessage()
    {
        toastTimer.Stop();
        Notice.Visibility = Visibility.Collapsed;
    }

    void Dismiss(object sender, MouseButtonEventArgs e) => HideMessage();
    void ViewHistory(object sender, RoutedEventArgs e) => HistoryTab.IsChecked = true;
    void Minimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    void Maximize(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    void WindowChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && InBackground && running) ToTray();
        Root.Margin = WindowState == WindowState.Maximized ? new Thickness(8) : new Thickness(0);
        MaxButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }

    void Exit(object sender, RoutedEventArgs e) => Close();
    void ResizeDashboard(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Height < 725;
        TitleRow.Height = new GridLength(compact ? 88 : 108);
        ActivityHeading.Height = new GridLength(compact ? 42 : 56);
        ActivityPanel.Margin = compact ? new Thickness(0, 12, 0, 14) : new Thickness(0, 22, 0, 30);
        CardRow.Height = new GridLength(compact ? 1.32 : 1.6, GridUnitType.Star);
    }

    void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (Idle)
        {
            desktop?.Dispose();
            tray?.Icon?.Dispose();
            tray?.Dispose();
            return;
        }
        e.Cancel = true;
        if (InBackground) { ToTray(); return; }
        HomeTab.IsChecked = true;
        ShowMessage("队列正在运行，请先停止队列，再退出应用。");
    }

    void ToTray()
    {
        if (tray == null)
        {
            tray = new()
            {
                Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
                Text = "Daily Easy · 点击查看队列"
            };
            tray.Click += (_, _) => Restore();
            tray.BalloonTipClicked += (_, _) => Restore();
        }
        tray.Visible = true;
        desktop?.Park();
        Hide();
    }

    void Notify(string text)
    {
        if (tray?.Visible == true) tray.ShowBalloonTip(5000, "Daily Easy", text, System.Windows.Forms.ToolTipIcon.Info);
    }

    void Restore()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        tray!.Visible = false;
    }

    void Probe(object sender, RoutedEventArgs e) => Begin([], true);
    void ViewSession(object sender, RoutedEventArgs e)
    {
        if (desktop?.Ready == true) desktop.Preview();
        else
        {
            UpdateActions();
            ShowMessage("后台桌面已断开，请重新测试连接。");
        }
    }
    void ModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
        {
            if (Caption.Text == "后台桌面不可用") DisplayChecks();
            if (!InBackground)
            {
                desktop?.Dispose();
                desktop = null;
            }
            try { store.SaveMode(InBackground); }
            catch (Exception ex) { ShowMessage(ex.Message); }
        }
        UpdateActions();
    }

    void UpdateActions()
    {
        Mode.Visibility = Idle ? Visibility.Visible : Visibility.Collapsed;
        TestDesktop.Visibility = Idle && InBackground && desktop?.Ready != true ? Visibility.Visible : Visibility.Collapsed;
        ViewDesktop.Visibility = InBackground && desktop?.Ready == true ? Visibility.Visible : Visibility.Collapsed;
    }

    void ClipCover(object sender, SizeChangedEventArgs e)
    {
        var rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height + 16);
        ((Grid)sender).Clip = new RectangleGeometry(rect, 16, 16);
    }

    void PrepareDrag(object sender, MouseButtonEventArgs e) => dragStart = e.GetPosition(this);
    void DragCard(object sender, MouseEventArgs e)
    {
        if (!Idle || dragStart is not Point origin || e.LeftButton != MouseButtonState.Pressed ||
            (origin - e.GetPosition(this)).Length < SystemParameters.MinimumHorizontalDragDistance) return;
        dragStart = null;
        var source = (Grid)sender;
        DragDrop.DoDragDrop(source, source.DataContext, DragDropEffects.Move);
    }

    void DragOverCard(object sender, DragEventArgs e)
    {
        e.Effects = Idle && e.Data.GetDataPresent(typeof(GameCard)) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    void DropCard(object sender, DragEventArgs e)
    {
        if (Idle && e.Data.GetData(typeof(GameCard)) is GameCard from && ((Border)sender).DataContext is GameCard to)
            Move(from, games.IndexOf(to));
    }

    void MoveLeft(object sender, RoutedEventArgs e) => Move(editing, games.IndexOf(editing) - 1);
    void MoveRight(object sender, RoutedEventArgs e) => Move(editing, games.IndexOf(editing) + 1);
    void Move(GameCard card, int index)
    {
        var old = games.IndexOf(card);
        if (!Idle || old < 0 || index < 0 || index >= games.Count || old == index) return;
        games.Move(old, index);
        if (!SaveSettings()) games.Move(index, old);
        UpdateMoveButtons();
        if (elapsed.Elapsed == TimeSpan.Zero) DisplayChecks();
    }

    void UpdateMoveButtons()
    {
        LeftButton.IsEnabled = games.IndexOf(editing) > 0;
        RightButton.IsEnabled = games.IndexOf(editing) < games.Count - 1;
    }

    bool SaveSettings()
    {
        try { store.SaveSettings(games.Select(g => g.Settings)); return true; }
        catch (Exception ex) { ShowMessage($"保存设置失败：{ex.Message}"); return false; }
    }

    void EditCard(object sender, RoutedEventArgs e) => Edit((GameCard)((Button)sender).DataContext);
    void Edit(GameCard card)
    {
        editing = card;
        if (SettingsTab.IsChecked == true) LoadEditor();
        else SettingsTab.IsChecked = true;
    }

    void LoadEditor()
    {
        loading = true;
        foreach (var card in games) card.Editing = card == editing;
        EditorTitle.Text = editing.Name;
        Guide.Text = editing.Game.Guide();
        ToolPath.Text = editing.Settings.ToolPath;
        ClientPath.Text = editing.Settings.ClientPath;
        Minutes.Text = editing.Settings.Minutes.ToString();
        UpdateMoveButtons();
        Populate(editing.Settings);
    }

    GameSettings Draft() => editing.Settings with
    {
        ToolPath = ToolPath.Text.Trim().Trim('"'),
        ClientPath = ClientPath.Text.Trim().Trim('"'),
        ProfileId = (Profiles.SelectedItem as Profile)?.Id ?? editing.Settings.ProfileId
    };

    void Populate(GameSettings settings)
    {
        loading = true;
        var check = Tools.Inspect(settings);
        Profiles.ItemsSource = check.Profiles;
        Profiles.SelectedItem = check.Selected;
        loading = false;
        ValidateSelection(check);
        Dispatcher.InvokeAsync(() =>
        {
            if (!ToolPath.IsFocused) ToolPath.ScrollToHorizontalOffset(ToolPath.ExtentWidth);
            if (!ClientPath.IsFocused) ClientPath.ScrollToHorizontalOffset(ClientPath.ExtentWidth);
        }, DispatcherPriority.Loaded);
    }

    void ValidateSelection(Check check)
    {
        Placeholder.Visibility = Profiles.SelectedItem == null ? Visibility.Visible : Visibility.Collapsed;
        Placeholder.Text = check.Profiles.Count > 0 ? "请选择方案" : "暂无可用方案";
        TaskList.ItemsSource = check.Selected?.Tasks;
        Validation.Text = check.Ready ? check.Selected!.Tasks.Length > 0
            ? $"已就绪，启用 {check.Selected.Tasks.Length} 项日常" : "已就绪，保存后即可运行" : check.Issue;
        Validation.Foreground = check.Ready ? Brushes.MediumAquamarine : Brushes.Moccasin;
    }

    void PathsChanged(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!loading && Preferences.IsVisible) Populate(Draft());
    }
    void ReadProfiles(object sender, RoutedEventArgs e) => Populate(Draft());
    void ProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!loading) ValidateSelection(Tools.Inspect(Draft()));
    }
    void BrowseTool(object sender, RoutedEventArgs e) => Browse(ToolPath);
    void BrowseClient(object sender, RoutedEventArgs e) => Browse(ClientPath);
    void Browse(TextBox target)
    {
        var dialog = new OpenFileDialog { Filter = "Windows 应用程序|*.exe", CheckFileExists = true };
        if (File.Exists(target.Text)) dialog.InitialDirectory = Path.GetDirectoryName(target.Text);
        if (dialog.ShowDialog(this) != true) return;
        target.Text = dialog.FileName;
        Populate(Draft() with { ProfileId = target == ToolPath ? "" : Draft().ProfileId });
    }

    void OpenTool(object sender, RoutedEventArgs e)
    {
        var draft = Draft();
        try
        {
            if (!File.Exists(draft.ToolPath) || !draft.ToolPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                ShowMessage("请先选择工具的可执行文件。");
                return;
            }
            using var tool = Process.Start(new ProcessStartInfo(draft.ToolPath) { WorkingDirectory = draft.Directory, UseShellExecute = true });
        }
        catch (Exception ex) { ShowMessage($"无法启动工具：{ex.Message}"); }
    }

    void ApplySettings(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(Minutes.Text, out var minutes) || minutes is < 1 or > 720)
        {
            ShowMessage("超时时间请输入 1 至 720 之间的整数。");
            return;
        }
        var settings = Draft() with { Minutes = minutes };
        var check = Tools.Inspect(settings);
        var original = editing.Settings;
        editing.Apply(settings, check);
        if (!SaveSettings()) { editing.Apply(original, Tools.Inspect(original)); return; }
        DisplayChecks();
        HomeTab.IsChecked = true;
        ShowMessage(check.Ready ? $"{editing.Name}设置已保存" : $"已保存。{check.Issue}");
    }

    void OpenLog(object sender, RoutedEventArgs e)
    {
        var path = ((RunItem)((Button)sender).DataContext).Result.Log;
        if (path == null) return;
        if (!File.Exists(path) && !Directory.Exists(path)) path = Path.GetDirectoryName(path);
        if (path == null || !Directory.Exists(path) && !File.Exists(path)) { ShowMessage("日志文件尚未生成或已移动。"); return; }
        try
        {
            var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            if (File.Exists(path)) start.Arguments = $"/select,\"{path}\"";
            else start.ArgumentList.Add(path);
            using var process = Process.Start(start);
        }
        catch (Exception ex) { ShowMessage(ex.Message); }
    }

    void InspectAll()
    {
        foreach (var card in games) card.Apply(card.Settings, Tools.Inspect(card.Settings));
    }

    void Refresh(object sender, RoutedEventArgs e)
    {
        InspectAll();
        DisplayChecks();
        ShowMessage("已重新检查工具和方案");
    }

    void DisplayChecks()
    {
        Caption.Text = $"{games.Count(g => g.Check.Ready)} / {games.Count} 款已就绪     ·     拖动封面调整顺序";
        TimerText.Text = "";
        activities.Clear();
        foreach (var card in games)
        {
            var text = card.Check.Ready ? $"已加载「{card.ProfileName}」，可以开始运行" : card.Check.Issue;
            activities.Add(new Activity(card.Tool, text, card.Check.Ready ? GameCard.Green : GameCard.Amber));
        }
    }

    void RunCard(object sender, RoutedEventArgs e)
    {
        var card = (GameCard)((Button)sender).DataContext;
        if (card.Check.Ready) Begin([card.Game]);
        else Edit(card);
    }

    void RetryBatch(object sender, RoutedEventArgs e) => Begin(((Batch)((Button)sender).DataContext).Retry.ToArray());
    void StartQueue(object sender, RoutedEventArgs e) => Begin(games.Select(g => g.Game).ToArray());
    void Stop(object sender, RoutedEventArgs e)
    {
        StopButton.IsEnabled = false;
        Caption.Text = "正在停止队列并等待当前工具退出…";
        cancellation?.Cancel();
    }
    void Resume(object sender, RoutedEventArgs e) => resume?.TrySetResult();

    async Task WaitForUser(string issue, CancellationToken token)
    {
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Dispatcher.InvokeAsync(() =>
        {
            resume = signal;
            HomeTab.IsChecked = true;
            BlockText.Text = $"队列已暂停。{issue}";
            Notify(BlockText.Text);
            Blocked.Visibility = Visibility.Visible;
            AddActivity(new("队列", issue, GameCard.Amber));
        });
        try
        {
            while (!signal.Task.IsCompleted)
            {
                var tick = Task.Delay(3000, token);
                await Task.WhenAny(signal.Task, tick);
                token.ThrowIfCancellationRequested();
                if (WindowsSession.Conflict() == null) break;
            }
        }
        finally
        {
            await Dispatcher.InvokeAsync(() => { resume = null; Blocked.Visibility = Visibility.Collapsed; });
        }
    }

    void SetRunning(bool value)
    {
        running = value;
        UpdateActions();
        PropertyChanged?.Invoke(this, new(nameof(Idle)));
        SettingsTab.IsEnabled = !value;
        RefreshButton.Visibility = StartAll.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
        StopButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        StopButton.IsEnabled = true;
        BusyBar.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        BusyBar.IsIndeterminate = value;
        foreach (var card in games)
        {
            card.Available = !value;
            if (!value)
            {
                card.Active = false;
                if (card.Stage is "排队中" or "运行中" or "收尾中") card.Apply(card.Settings, card.Check);
            }
        }
    }

    void AddActivity(Activity entry)
    {
        activities.Add(entry);
        FeedScroll.ScrollToEnd();
    }

    void OnUpdate(Update update)
    {
        var card = games.First(g => g.Game == update.Game);
        card.Active = update.Item == null;
        card.Stage = update.Stage;
        card.Color = update.Item == null ? GameCard.Lavender : update.Item.Color;
        AddActivity(new(card.Tool, update.Message, card.Color));
        Caption.Text = $"{card.Name}  ·  {card.Stage}";
    }

    public async void Begin(Game[] requested, bool probe = false)
    {
        if (!Idle) return;
        HomeTab.IsChecked = true;
        InspectAll();
        var selection = games.Where(g => requested.Contains(g.Game)).ToList();
        if (selection.Count == 0 && !probe) return;
        if (probe) Mode.SelectedIndex = 0;
        if (InBackground && desktop?.Ready != true && DesktopDiagnostics.Preflight() is { } block)
        {
            HideMessage();
            activities.Clear();
            Caption.Text = "后台桌面不可用";
            TimerText.Text = "";
            AddActivity(new("系统检查", block, GameCard.Amber));
            AddActivity(new("队列", "未启动游戏。可手动切换到「前台运行」，运行期间会使用当前桌面的键鼠。", GameCard.Lavender));
            return;
        }
        if (selection.FirstOrDefault(g => !g.Check.Ready) is { } missing)
        {
            DisplayChecks();
            Edit(missing);
            ShowMessage($"运行前请先配置{missing.Name}。{missing.Check.Issue}");
            return;
        }
        if (!probe && !SaveSettings()) return;
        try { store.SaveMode(InBackground); }
        catch (Exception ex) { ShowMessage(ex.Message); return; }
        if (!App.Elevated)
        {
            try { App.Elevate(requested, probe); }
            catch (Win32Exception) { ShowMessage("启动已取消。运行游戏工具时需要管理员权限。"); }
            return;
        }

        activities.Clear();
        HideMessage();
        SetRunning(true);
        foreach (var card in selection) { card.Stage = "排队中"; card.Color = "#B3B5CA"; }
        Caption.Text = $"准备运行 {selection.Count} 款游戏";
        TimerText.Text = "00:00";
        elapsed.Restart();
        clock.Start();
        using var source = new CancellationTokenSource();
        cancellation = source;
        try
        {
            var queue = selection.Select(c => c.Settings).ToArray();
            Batch batch;
            if (InBackground)
            {
                Caption.Text = "正在连接独立桌面…";
                AddActivity(new("后台", "正在准备 Windows 子会话，不会切换到前台运行", GameCard.Lavender));
                if (desktop?.Ready != true)
                {
                    desktop?.Dispose();
                    desktop = new BackgroundDesktop();
                }
                var session = await desktop.Connect(source.Token);
                UpdateActions();
                AddActivity(new("后台", "独立桌面已连接，正在检查执行进程", GameCard.Lavender));
                var host = desktop;
                var disconnected = false;
                void WatchDesktop(object? _, EventArgs args)
                {
                    if (host.Ready || source.IsCancellationRequested) return;
                    disconnected = true;
                    source.Cancel();
                    ViewDesktop.Visibility = Visibility.Collapsed;
                }
                clock.Tick += WatchDesktop;
                try
                {
                    batch = await BackgroundRun.Run(session, queue.Select(x => x.Game).ToArray(), OnUpdate, WaitForUser, source.Token);
                }
                finally { clock.Tick -= WatchDesktop; }
                if (disconnected) AddActivity(new("后台", "独立桌面断开，已请求停止。请确认工具状态。", GameCard.Amber));
                if (probe)
                {
                    source.Token.ThrowIfCancellationRequested();
                    Caption.Text = "后台测试通过";
                    AddActivity(new("后台", "独立桌面与执行进程通信正常，未启动游戏。可点击「查看桌面」预览。", GameCard.Green));
                    Notify(Caption.Text);
                    return;
                }
            }
            else
            {
                var runner = new QueueRunner((g, p) => new WindowsSession(g, p), WindowsSession.Conflict, WaitForUser, new Progress<Update>(OnUpdate));
                batch = await Task.Run(() => runner.Run(queue, source.Token));
            }
            var outstanding = batch.Items.Where(i => i.Result.Outcome != Outcome.Success).Select(i => i.Name).ToArray();
            var label = batch.Stopped ? "队列已停止" : "队列已结束";
            var summary = $"{label}，完成 {batch.Items.Count - outstanding.Length} / {selection.Count}";
            Caption.Text = summary;
            if (outstanding.Length > 0) summary += $"。未完成或待核验：{string.Join("、", outstanding)}";
            Notify(summary);
            AddActivity(new("队列", summary, outstanding.Length > 0 || batch.Stopped ? GameCard.Amber : GameCard.Green));
            if (batch.Items.Count > 0)
            {
                history.Insert(0, batch);
                Empty.Visibility = Visibility.Collapsed;
                if (history.Count > 100) history.RemoveAt(history.Count - 1);
                store.SaveHistory(history);
            }
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested)
        {
            Caption.Text = "已取消队列";
            AddActivity(new("队列", "已取消后续任务。如有未退出的工具，请查看后台桌面。", GameCard.Amber));
            Notify(Caption.Text);
        }
        catch (Exception ex)
        {
            Caption.Text = probe ? "后台测试失败" : "队列异常";
            AddActivity(new("队列", ex.GetBaseException().Message, "#FF91A0"));
            Notify($"{Caption.Text}。{ex.GetBaseException().Message}");
        }
        finally
        {
            clock.Stop();
            elapsed.Stop();
            if (desktop?.Ready == false) { desktop.Dispose(); desktop = null; }
            SetRunning(false);
            cancellation = null;
        }
    }
}
