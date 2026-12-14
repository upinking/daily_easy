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
                CheckCorners(window);
                Assert.Null(window.FindName("Mode"));
                Assert.Null(window.FindName("TestDesktop"));
                Assert.Null(window.FindName("SeatGuide"));
                Assert.Contains("前台运行", ((TextBlock)window.FindName("InputHint")).Text);
                Assert.Equal(3, ((ItemsControl)window.FindName("Cards")).Items.Count);
                ((RadioButton)window.FindName("SettingsTab")).IsChecked = true;
                Render("Settings");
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
                ((RadioButton)window.FindName("HistoryTab")).IsChecked = true;
                Render("History");
                window.Width = 900;
                window.Height = 610;
                ((RadioButton)window.FindName("HomeTab")).IsChecked = true;
                Render("Small");
                CheckCorners(window);
                CheckCommandPipe(window);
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
