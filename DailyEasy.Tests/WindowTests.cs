using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using System.Reflection;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using Forms = System.Windows.Forms;
using Xunit;

namespace DailyEasy.Tests;

public class WindowTests
{
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int x, int y, int right, int bottom);
    [DllImport("gdi32.dll")] static extern bool PtInRegion(IntPtr region, int x, int y);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll")] static extern int GetWindowRgn(IntPtr hwnd, IntPtr region);
    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    static void CheckCorners(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var region = CreateRectRgn(0, 0, 0, 0);
        try
        {
            Assert.True(GetWindowRect(hwnd, out var bounds));
            var width = bounds.Right - bounds.Left;
            var height = bounds.Bottom - bounds.Top;
            Assert.Equal(3, GetWindowRgn(hwnd, region));
            foreach (var x in new[] { 1, width - 2 })
            foreach (var y in new[] { 1, height - 2 })
                Assert.False(PtInRegion(region, x, y));
            Assert.True(PtInRegion(region, width / 2, height / 2));
            Assert.True(PtInRegion(region, 1, height / 2));
        }
        finally { DeleteObject(region); }
    }

    static void CheckCommandPipe(MainWindow window)
    {
        var name = "DailyEasy.Test." + Guid.NewGuid().ToString("N");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var frame = new DispatcherFrame();
        var server = Task.Run(() => CommandServer.Listen(window, timeout.Token, name));
        var client = Task.Run(async () =>
        {
            async Task<JsonElement> Send(params string[] args)
            {
                using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                    PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
                await pipe.ConnectAsync(timeout.Token);
                await pipe.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(args), timeout.Token);
                using var reader = new StreamReader(pipe);
                var line = await reader.ReadLineAsync(timeout.Token);
                return JsonSerializer.Deserialize<JsonElement>(line!);
            }
            try
            {
                var status = await Send("status");
                Assert.Equal("idle", status.GetProperty("data").GetProperty("state").GetString());
                Assert.Equal(2, (await Send("run", "bad.exe")).GetProperty("code").GetInt32());
                Assert.Equal(4, (await Send("stop")).GetProperty("code").GetInt32());
                Assert.False((await Send("hide")).GetProperty("data").GetProperty("visible").GetBoolean());
                Assert.True(await CommandServer.ShowExisting(name));
                Assert.True((await Send("status")).GetProperty("data").GetProperty("visible").GetBoolean());
                Assert.True(await CommandServer.ShowExisting(name));
                Assert.True((await Send("show")).GetProperty("data").GetProperty("visible").GetBoolean());
            }
            finally { timeout.Cancel(); frame.Continue = false; }
        });
        Dispatcher.PushFrame(frame);
        client.GetAwaiter().GetResult();
        Assert.True(server.Wait(2000));
    }

    [Fact]
    public void PagesRenderAndSettingsRoundTrip()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/DailyEasy;component/Theme.xaml")
                });
                var temp = Directory.CreateTempSubdirectory();
                var store = new LocalStore(temp.FullName);
                var now = DateTimeOffset.Now;
                var fixture=store.LoadSettings();
                var bgi=Path.Combine(temp.FullName,"BetterGI.exe");
                var client=Path.Combine(temp.FullName,"YuanShen.exe");
                File.WriteAllText(bgi,"");
                File.WriteAllText(client,"");
                var plan=Path.Combine(temp.CreateSubdirectory("User/OneDragon").FullName,"默认配置.json");
                File.WriteAllText(plan,"""
                {"Name":"默认配置","TaskOrder":["a"],"TaskDefinitions":{"a":"自动秘境"},"TaskEnabledList":{"a":true},
                 "WeeklyDomainEnabled":false,"DomainName":"山风的荆冕"}
                """);
                File.WriteAllText(Path.Combine(temp.CreateSubdirectory("GameTask/AutoTrackPath/Assets").FullName,"tp.json"),"""
                {"data":[{"points":[{"type":"BlessDomain","name":"山脊守望","rewards":["千岩牢固","苍白之火"]}]}]}
                """);
                fixture[fixture.FindIndex(g=>g.Game==Game.Genshin)]=new(Game.Genshin,bgi,client,"classic:默认配置");
                store.SaveSettings(fixture);
                store.SaveHistory([new(now, [new(Game.Endfield, "快速日常", now, now.AddMinutes(2), new(Outcome.Failed, "模拟任务失败"))])]);
                var window = new MainWindow(store) { ShowInTaskbar = false, ShowActivated = false, Left = -10000, WindowStartupLocation = WindowStartupLocation.Manual };
                window.Show();
                var folder = Environment.GetEnvironmentVariable("DAILY_EASY_PREVIEW");
                void Render(string name)
                {
                    window.UpdateLayout();
                    var frame = new DispatcherFrame();
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(420) };
                    timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
                    timer.Start();
                    Dispatcher.PushFrame(frame);
                    if (folder == null) return;
                    var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(window);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(bitmap));
                    using var file = File.Create(Path.Combine(folder, name + ".png"));
                    png.Save(file);
                }

                Render("Home");
                ((RadioButton)window.FindName("HubTab")).IsChecked = true;
                Assert.True(((CheckBox)window.FindName("AllowSearch")).IsChecked);
                Render("Hub");
                ((Button)window.FindName("AnalyzeButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(((Border)window.FindName("ApiBox")).IsVisible);
                Assert.Empty(((ItemsControl)window.FindName("Messages")).Items);
                ((Button)window.FindName("ApiToggle")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                using var listener=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
                listener.Start();
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(12));
                AiAccount.Save(temp.FullName,"http://127.0.0.1:"+((System.Net.IPEndPoint)listener.LocalEndpoint).Port,"mock","mock-key");
                var answering=HubTests.Serve(listener,"mock-key",deadline.Token,["模型诊断回复","@settings GI",
                    """{"summary":"模型建议刷千岩牢固","changes":[],"artifact":"千岩牢固"}"""]);
                void WaitForAnswer()
                {
                    while (!((Button)window.FindName("ClearChat")).IsEnabled)
                    {
                        deadline.Token.ThrowIfCancellationRequested();
                        window.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
                        Thread.Sleep(10);
                    }
                }
                ((Button)window.FindName("AnalyzeButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WaitForAnswer();
                Assert.Contains("模型诊断回复",((ChatTurn)((ItemsControl)window.FindName("Messages")).Items[1]).Text);
                ((Button)window.FindName("ClearChat")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.AppendTurn(true,"原神的浓缩树脂有什么用？");
                window.AppendTurn(false,"它能帮你节省重复挑战的时间。在支持的秘境或地脉之花中，使用一份浓缩树脂就可以一次领取两份奖励。");
                window.AppendTurn(true,"那我想刷冰风迷途的勇士，应该去哪里？");
                window.AppendTurn(false,"可以去龙脊雪山的芬德尼尔之顶。这里还会掉落沉沦之心。");
                Render("Conversation");
                Assert.Equal(4,((ItemsControl)window.FindName("Messages")).Items.Count);
                ((Button)window.FindName("ClearChat")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Empty(((ItemsControl)window.FindName("Messages")).Items);
                Assert.True(((StackPanel)window.FindName("Welcome")).IsVisible);
                ((TextBox)window.FindName("AiQuestion")).Text="把原神每日任务的圣遗物遗迹改成千岩套";
                ((Button)window.FindName("SendChat")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WaitForAnswer();
                answering.GetAwaiter().GetResult();
                Render("Artifact");
                var reply=(ChatTurn)((ItemsControl)window.FindName("Messages")).Items[1];
                Assert.Contains("模型建议刷千岩牢固",reply.Text);
                Assert.Contains("山脊守望",reply.Text);
                Assert.True(((Button)window.FindName("ConfirmEdits")).IsVisible);
                Assert.Contains("山风的荆冕",File.ReadAllText(plan));
                ((Button)window.FindName("ClearChat")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ((Border)window.FindName("ApiBox")).Visibility=Visibility.Visible;
                var provider=(ComboBox)window.FindName("Provider");
                Assert.Equal(0,provider.SelectedIndex);
                Assert.Equal("deepseek-flash",((TextBox)window.FindName("ApiModel")).Text);
                Assert.Equal("自动选择",((ComboBox)window.FindName("AiTarget")).SelectedItem);
                Render("Api");
                var password=(PasswordBox)window.FindName("ApiKey");
                password.Password="test-key";
                provider.SelectedIndex=1;
                Assert.Empty(password.Password);
                Assert.Equal("qwen-plus",((TextBox)window.FindName("ApiModel")).Text);
                provider.SelectedIndex=0;
                Assert.Equal("https://api.deepseek.com/chat/completions",((TextBox)window.FindName("ApiAddress")).Text);
                ((Border)window.FindName("ApiBox")).Visibility=Visibility.Collapsed;
                Assert.Equal(3, ((ItemsControl)window.FindName("ToolTiles")).Items.Count);
                window.OpenPlanPage();
                Render("Automation");
                Assert.False(((CheckBox)window.FindName("ScheduleEnabled")).IsChecked);
                ((TextBox)window.FindName("PlanTime")).Text = "00:02";
                Assert.Contains("23:57", ((TextBlock)window.FindName("BiosTime")).Text);
                ((RadioButton)window.FindName("HomeTab")).IsChecked = true;
                CheckCorners(window);
                Assert.Null(window.FindName("Mode"));
                Assert.Null(window.FindName("TestDesktop"));
                Assert.Null(window.FindName("SeatGuide"));
                Assert.Contains("前台运行", ((TextBlock)window.FindName("InputHint")).Text);
                Assert.Equal(3, ((ItemsControl)window.FindName("Cards")).Items.Count);
                ((RadioButton)window.FindName("SettingsTab")).IsChecked = true;
                Render("Settings");
                var toggle = (Button)window.FindName("ToolSwitch");
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Render("Tools");
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var picker = (ItemsControl)window.FindName("Picker");
                var third = (ContentPresenter)picker.ItemContainerGenerator.ContainerFromIndex(2);
                ((Button)VisualTreeHelper.GetChild(third, 0)).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Render("Zenless");
                Assert.Equal(Game.Zenless.Title(), ((TextBlock)window.FindName("EditorTitle")).Text);
                var second = (ContentPresenter)picker.ItemContainerGenerator.ContainerFromIndex(1);
                ((Button)VisualTreeHelper.GetChild(second, 0)).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Render("Instances");
                Assert.Equal(Game.Endfield.Title(), ((TextBlock)window.FindName("EditorTitle")).Text);
                ((Button)window.FindName("LeftButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal(Game.Endfield, store.LoadSettings()[0].Game);
                ((RadioButton)window.FindName("HomeTab")).IsChecked = true;
                ((Button)window.FindName("ViewRecords")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Render("History");
                window.Width = 900;
                window.Height = 610;
                ((RadioButton)window.FindName("HomeTab")).IsChecked = true;
                Render("Small");
                ((RadioButton)window.FindName("HubTab")).IsChecked = true;
                Render("HubSmall");
                ((RadioButton)window.FindName("HomeTab")).IsChecked = true;
                var cardList = (ItemsControl)window.FindName("Cards");
                var first = (ContentPresenter)cardList.ItemContainerGenerator.ContainerFromIndex(0);
                var include = (CheckBox)first.ContentTemplate.FindName("IncludeGame", first);
                var powerOff = (CheckBox)window.FindName("PowerOff");
                Assert.False(powerOff.IsChecked);
                Assert.Equal(3, window.CheckedGames.Length);
                include.IsChecked = false;
                Assert.Equal([Game.Genshin, Game.Zenless], window.CheckedGames);
                Assert.Equal("运行 2 款", ((TextBlock)window.FindName("StartLabel")).Text);
                powerOff.IsChecked = true;
                Render("Pair");
                powerOff.IsChecked = false;
                foreach (GameCard card in cardList.Items) card.Included = false;
                Assert.False(((Button)window.FindName("StartAll")).IsEnabled);
                foreach (GameCard card in cardList.Items) card.Included = true;
                Assert.True(((Button)window.FindName("StartAll")).IsEnabled);
                CheckCorners(window);
                CheckCommandPipe(window);
                var activationId="DailyEasy.Test."+Guid.NewGuid().ToString("N");
                using (WindowActivation.Listen(window.RestoreFromTray,activationId))
                {
                    foreach (var state in new[]{WindowState.Normal,WindowState.Maximized})
                    {
                        window.WindowState=state;
                        window.WindowState=WindowState.Minimized;
                        Assert.False(window.IsVisible);
                        Assert.True(WindowActivation.Request(activationId));
                        window.Dispatcher.Invoke(()=>{}, DispatcherPriority.ApplicationIdle);
                        Assert.True(window.IsVisible);
                        Assert.Equal(state,window.WindowState);
                        Assert.True(WindowActivation.Request(activationId));
                        window.Dispatcher.Invoke(()=>{}, DispatcherPriority.ApplicationIdle);
                        Assert.True(window.IsVisible);
                    }
                }
                Assert.False(WindowActivation.Request(activationId));
                window.WindowState=WindowState.Normal;
                var tray = Assert.IsType<Forms.NotifyIcon>(typeof(MainWindow)
                    .GetField("tray", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window));
                Assert.True(tray.Visible);
                ((Button)window.FindName("MinButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.False(window.IsVisible);
                Assert.True(tray.Visible);
                Assert.NotNull(tray.Icon);
                // Exercise the real NotifyIcon event, including its mouse button filter.
                void TrayClick(Forms.MouseButtons button) => typeof(Forms.NotifyIcon)
                    .GetMethod("OnMouseClick", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(tray, [new Forms.MouseEventArgs(button, 1, 0, 0, 0)]);
                TrayClick(Forms.MouseButtons.Right);
                Assert.False(window.IsVisible);
                TrayClick(Forms.MouseButtons.Left);
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.True(window.IsVisible);
                Assert.Equal(WindowState.Normal, window.WindowState);
                Assert.True(tray.Visible);
                window.WindowState = WindowState.Minimized;
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.True(tray.Visible);
                tray.ContextMenuStrip!.Items[0].PerformClick();
                Assert.True(window.IsVisible);
                Assert.True(tray.Visible);
                window.WindowState = WindowState.Maximized;
                Assert.True(tray.Visible);
                ((Button)window.FindName("CloseButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.False(window.IsVisible);
                Assert.True(tray.Visible);
                TrayClick(Forms.MouseButtons.Left);
                Assert.Equal(WindowState.Maximized, window.WindowState);
                Assert.True(window.IsVisible);
                Assert.True(tray.Visible);
                window.WindowState = WindowState.Minimized;
                Assert.True(tray.Visible);
                tray.ContextMenuStrip.Items[1].PerformClick();
                Assert.False(tray.Visible);
                Assert.Empty(app.Windows.Cast<Window>());
                app.Shutdown();
                temp.Delete(true);
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        Assert.Null(error);
    }
}
