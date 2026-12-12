using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Runtime.InteropServices;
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

    [Fact]
    public void HomeWithoutListenerAndRealDisconnectCodesAreExplained()
    {
        Assert.Contains("家庭版", DesktopDiagnostics.Check("CoreCountrySpecific", 3389, false));
        Assert.Null(DesktopDiagnostics.Check("Professional", 3389, false));
        Assert.Null(DesktopDiagnostics.Check("Core", 3389, true));
        Assert.Null(DesktopDiagnostics.Check("Core", 3389, null));
        var message = DesktopDiagnostics.Describe(516, unchecked((int)0x80070005), 0, 3389, false);
        Assert.Contains("516", message);
        Assert.Contains("0x80070005", message);
        Assert.Contains("3389", message);
        Assert.DoesNotContain("（0）", DesktopDiagnostics.Describe(null, null, 0, 3389, true));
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
                if (DesktopDiagnostics.Preflight() != null)
                {
                    ((Button)window.FindName("TestDesktop")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Render("Preflight");
                    Assert.Equal("后台桌面不可用", ((TextBlock)window.FindName("Caption")).Text);
                }
                Assert.True(store.Background);
                var mode = (ComboBox)window.FindName("Mode");
                mode.SelectedIndex = 1;
                Assert.False(store.Background);
                mode.SelectedIndex = 0;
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
                using (var session = new BackgroundDesktop())
                {
                    session.Prepare();
                    Assert.False(session.Ready);
                }
                window.Close();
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
