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
using Forms = System.Windows.Forms;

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
    readonly Forms.NotifyIcon tray;
    WindowState restoreState = WindowState.Normal;
    GameCard editing;
    Point? dragStart;
    CancellationTokenSource? cancellation;
    TaskCompletionSource? resume;
    bool loading;
    bool running;
    public bool Idle => !running && hubOperation == null;
    public event PropertyChangedEventHandler? PropertyChanged;

    public MainWindow(LocalStore local)
    {
        store = local;
        games = new(store.LoadSettings().Select(g => new GameCard(g)));
        history = new(store.LoadHistory());
        editing = games[0];
        InitializeComponent();
        foreach (var card in games)
            card.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(GameCard.Included)) UpdateSelection();
            };
        UpdateSelection();
        tray = CreateTrayIcon();
        DataContext = this;
        Cards.ItemsSource = Picker.ItemsSource = games;
        ToolTiles.ItemsSource = games;
        AiTarget.ItemsSource = new[] { "自动选择", "仅聊天" }.Concat(games.Select(g=>g.Tool)).ToArray();
        Provider.ItemsSource = AiProvider.All;
        Messages.ItemsSource=turns;
        SendChat.IsEnabled=false;
        AiTarget.SelectedIndex = 0;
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
        var page = sender == HomeTab ? Home : sender == SettingsTab ? Preferences : sender == PlanTab ? Automation : sender == HubTab ? Hub : History;
        foreach (var view in new[] { Home, Preferences, History, Automation, Hub })
            view.Visibility = view == page ? Visibility.Visible : Visibility.Collapsed;
        if (page == Preferences) { ShowTools(false); LoadEditor(); }
        HideMessage();
        if (page == Automation) LoadDailyPlan();
        if (page == Hub) RefreshHub();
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
    void ViewHistory(object sender, RoutedEventArgs e)
    {
        HomeTab.IsChecked = false;
        Navigate(History, e);
    }
    void ReturnHome(object sender, RoutedEventArgs e) => HomeTab.IsChecked = true;
    void ToggleTools(object sender, RoutedEventArgs e) => ShowTools(ToolManager.Visibility != Visibility.Visible);
    void ShowTools(bool show)
    {
        if (show) InspectAll();
        ToolManager.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        EditorPanel.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        SettingsHeading.Text = show ? "工具管理" : "游戏设置";
        ToolSwitch.Content = show ? "返回游戏设置" : "工具管理";
    }
    void Minimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    void Maximize(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    void WindowChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            Hide();
            return;
        }
        restoreState = WindowState;
        Root.Margin = WindowState == WindowState.Maximized ? new Thickness(8) : new Thickness(0);
        MaxButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }

    Forms.NotifyIcon CreateTrayIcon()
    {
        using var stream = Application.GetResourceStream(
            new Uri("pack://application:,,,/DailyEasy;component/Assets/DailyEasy.ico")).Stream;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开 Daily Easy", null, (_, _) => RestoreFromTray());
        menu.Items.Add("退出", null, (_, _) =>
        {
            if (!Idle) RestoreFromTray();
            Close();
        });
        var icon = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(stream, 32, 32),
            Text = "Daily Easy · 单击打开，右键查看菜单",
            ContextMenuStrip = menu,
            Visible = true
        };
        icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) RestoreFromTray();
        };
        return icon;
    }

    internal void RestoreFromTray()
    {
        var state = restoreState;
        if (!IsVisible) Show();
        if (WindowState != state) WindowState = state;
        if (ShowActivated) Activate();
    }

    protected override void OnClosed(EventArgs e)
    {
        tray.Visible = false;
        tray.ContextMenuStrip?.Dispose();
        tray.Icon?.Dispose();
        tray.Dispose();
        base.OnClosed(e);
    }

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
        if (Idle) return;
        e.Cancel = true;
        if (hubOperation != null) { ShowMessage("请先取消当前页面的操作。"); return; }
        HomeTab.IsChecked = true;
        ShowMessage("队列正在运行，请先停止队列，再退出应用。");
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
        if (SettingsTab.IsChecked == true) { ShowTools(false); LoadEditor(); }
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
    internal Game[] CheckedGames => games.Where(g => g.Included).Select(g => g.Game).ToArray();

    void UpdateSelection()
    {
        int count = CheckedGames.Length;
        StartAll.IsEnabled = count > 0;
        StartLabel.Text = count == games.Count ? "运行全部" : count == 0 ? "请选择游戏" : $"运行 {count} 款";
    }

    void StartQueue(object sender, RoutedEventArgs e) => Begin(CheckedGames);
    void Stop(object sender, RoutedEventArgs e) => RequestStop();
    void RequestStop()
    {
        StopButton.IsEnabled = false;
        Caption.Text = "正在停止队列并等待当前工具退出…";
        cancellation?.Cancel();
    }
    void Resume(object sender, RoutedEventArgs e) => resume?.TrySetResult();

    Task WaitForUser(string issue, CancellationToken token) => WaitForUser(issue, token, false);
    async Task WaitForUser(string issue, CancellationToken token, bool login)
    {
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Dispatcher.InvokeAsync(() =>
        {
            resume = signal;
            ResumeButton.Content = login ? "已进入游戏，继续" : "重新检查";
            if (login)
            {
                Caption.Text = "绝区零 · 等待登录";
                if (tray.Visible) tray.ShowBalloonTip(8000, "绝区零需要登录", issue, Forms.ToolTipIcon.Info);
            }
            HomeTab.IsChecked = true;
            BlockText.Text = $"队列已暂停。{issue}";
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
            await Dispatcher.InvokeAsync(() =>
            {
                resume = null;
                Blocked.Visibility = Visibility.Collapsed;
                if (login && !token.IsCancellationRequested && WindowsSession.Conflict() != null)
                {
                    Caption.Text = "绝区零 · 正在重新检查";
                    AddActivity(new("一条龙", "正在核对游戏进程与账号实例，准备继续。", GameCard.Lavender));
                }
            });
        }
    }

    void SetRunning(bool value)
    {
        running = value;
        PropertyChanged?.Invoke(this, new(nameof(Idle)));
        SettingsTab.IsEnabled = !value;
        PlanTab.IsEnabled = !value;
        HubTab.IsEnabled = !value;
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

    Guid? activeRun;
    Game[] selectedGames = [];
    internal bool HandingOver { get; private set; }

    public void Begin(Game[] requested, Guid? id = null, bool? powerOff = null)
    {
        Start(requested, id ?? Guid.NewGuid(), powerOff ?? PowerOff.IsChecked == true);
        if (HandingOver) Application.Current.Shutdown();
    }

    Reply Start(Game[] requested, Guid id, bool powerOff = false)
    {
        if (!Idle || HandingOver) return Reply.Fail(4, "队列忙碌中", new { runId = activeRun });
        HomeTab.IsChecked = true;
        InspectAll();
        var selection = games.Where(g => requested.Contains(g.Game)).ToList();
        if (selection.Count == 0) return Reply.Fail(2, "请选择要运行的游戏");
        if (selection.FirstOrDefault(g => !g.Check.Ready) is { } missing)
        {
            DisplayChecks();
            Edit(missing);
            ShowMessage($"运行前请先配置{missing.Name}。{missing.Check.Issue}");
            return Reply.Fail(3, missing.Check.Issue, new { missing.Game });
        }
        if (!SaveSettings()) return Reply.Fail(5, "保存设置失败");
        var ordered = selection.Select(g => g.Game).ToArray();
        if (!App.Elevated)
        {
            try { App.Elevate(ordered, id, powerOff); }
            catch (Win32Exception ex)
            {
                ShowMessage("启动已取消。运行游戏工具时需要管理员权限。");
                return Reply.Fail(5, ex.Message);
            }
            HandingOver = true;
            return Reply.Success(new { runId = id, state = "starting", games = ordered });
        }

        activeRun = id;
        selectedGames = ordered;
        PowerOff.IsChecked = powerOff;
        foreach (var card in games) card.Included = ordered.Contains(card.Game);
        _ = RunSelection(selection, id);
        return Reply.Success(new { runId = id, state = "running", games = ordered });
    }

    async Task RunSelection(List<GameCard> selection, Guid id)
    {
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
            var runner = new QueueRunner((g, p) => new WindowsSession(g, p, (issue, token) => WaitForUser(issue, token, true)), WindowsSession.Conflict, WaitForUser, new Progress<Update>(OnUpdate));
            var batch = (await Task.Run(() => runner.Run(queue, source.Token))) with { RunId = id };
            var outstanding = batch.Items.Where(i => i.Result.Outcome != Outcome.Success).Select(i => i.Name).ToArray();
            var label = batch.Stopped ? "队列已停止" : "队列已结束";
            var summary = $"{label}，完成 {batch.Items.Count - outstanding.Length} / {selection.Count}";
            Caption.Text = summary;
            if (outstanding.Length > 0) summary += $"。未完成或待核验：{string.Join("、", outstanding)}";
            AddActivity(new("队列", summary, outstanding.Length > 0 || batch.Stopped ? GameCard.Amber : GameCard.Green));
            if (batch.Items.Count > 0 || batch.Stopped)
            {
                history.Insert(0, batch);
                Empty.Visibility = Visibility.Collapsed;
                if (history.Count > 100) history.RemoveAt(history.Count - 1);
                store.SaveHistory(history);
            }
            if (PowerOff.IsChecked == true)
            {
                if (CompletionShutdown.Eligible(batch, selectedGames) && !source.IsCancellationRequested)
                    await Countdown(source.Token);
                else
                    AddActivity(new("关机", "本轮未全部成功，已跳过关机。", GameCard.Amber));
            }
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested)
        {
            Caption.Text = "已取消队列";
            AddActivity(new("队列", "已取消后续任务。请确认当前工具和游戏已退出。", GameCard.Amber));
        }
        catch (Exception ex)
        {
            Caption.Text = "队列异常";
            AddActivity(new("队列", ex.GetBaseException().Message, "#FF91A0"));
        }
        finally
        {
            clock.Stop();
            elapsed.Stop();
            PowerOff.IsChecked = false;
            PowerOff.IsEnabled = true;
            ShutdownPanel.Visibility = Visibility.Collapsed;
            SetRunning(false);
            cancellation = null;
            activeRun = null;
            selectedGames = [];
        }
    }

    async Task Countdown(CancellationToken token)
    {
        elapsed.Stop();
        clock.Stop();
        PowerOff.IsEnabled = false;
        HomeTab.IsChecked = true;
        ShutdownPanel.Visibility = Visibility.Visible;
        RestoreFromTray();
        CancelShutdown.Focus();
        AddActivity(new("关机", "全部成功，60 秒后关机。可点击「取消关机」。", GameCard.Lavender));
        try
        {
            await CompletionShutdown.Run(seconds => ShutdownText.Text = $"电脑将在 {seconds} 秒后关机",
                () => Task.Delay(1000, token), WindowsSession.Conflict, CompletionShutdown.Request, token);
            Caption.Text = "已向 Windows 提交关机请求";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Caption.Text = "日常已完成，已取消关机";
        }
        catch (Exception ex) { Caption.Text = $"未能关机，{ex.Message}"; }
        AddActivity(new("关机", Caption.Text, GameCard.Amber));
    }

    internal Reply Control(string[] args)
    {
        if (!Commands.Valid(args)) return Reply.Fail(2, "无效命令");
        switch (args[0])
        {
            case "status":
                var state = hubOperation != null ? "maintenance" : Idle ? "idle" : cancellation?.IsCancellationRequested == true ? "stopping"
                    : ShutdownPanel.Visibility == Visibility.Visible ? "shutdownCountdown" : resume != null ? "paused" : "running";
                return Reply.Success(new
                {
                    state, runId = activeRun, visible = IsVisible, elevated = App.Elevated,
                      current = games.FirstOrDefault(g => g.Active)?.Game, powerOff = PowerOff.IsChecked == true,
                    queue = games.Where(g => selectedGames.Contains(g.Game)).Select(g => new { g.Game, g.Stage }).ToArray(),
                    message = resume == null ? Caption.Text : BlockText.Text,
                    recent = activities.TakeLast(5).Select(a => new { a.Time, a.Source, a.Text }).ToArray()
                });
            case "run":
                if (deciding) return Reply.Fail(4, "请先处理每日计划提醒");
                return Start(Commands.SelectGames(args[1..]), Guid.NewGuid());
            case "stop":
                if (hubOperation != null) return Reply.Fail(4, "当前页面操作中，请从当前页面取消。");
                if (Idle || (args.Length == 2 && activeRun != Guid.Parse(args[1])))
                    return Reply.Fail(4, "没有匹配的运行中队列");
                RequestStop();
                return Reply.Success(new { state = "stopping", runId = activeRun });
            case "show":
                RestoreFromTray();
                return Reply.Success(new { visible = IsVisible });
            case "hide":
                if (IsVisible) WindowState = WindowState.Minimized;
                return Reply.Success(new { visible = IsVisible });
            default:
                return Reply.Fail(2, "只读命令请通过 daily.exe 查询");
        }
    }
}
