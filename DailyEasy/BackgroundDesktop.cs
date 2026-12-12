using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace DailyEasy;

// Keep a real, non-minimized RDP surface so the remote compositor continues rendering.
internal sealed class BackgroundDesktop : Forms.Form
{
    [DllImport("wtsapi32.dll", SetLastError = true)]
    static extern bool WTSIsChildSessionsEnabled(out bool enabled);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    static extern bool WTSEnableChildSessions(bool enable);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    static extern bool WTSGetChildSessionId(out uint id);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    static extern bool WTSQuerySessionInformationW(IntPtr server, int id, int info, out IntPtr data, out uint size);
    [DllImport("wtsapi32.dll")]
    static extern void WTSFreeMemory(IntPtr data);

    static int State(int id)
    {
        const int WTSConnectState = 8;
        if (!WTSQuerySessionInformationW(IntPtr.Zero, id, WTSConnectState, out var data, out var size))
            return -1;
        try { return size >= 4 ? Marshal.ReadInt32(data) : -1; }
        finally { WTSFreeMemory(data); }
    }

    static int ChildId => WTSGetChildSessionId(out var id) && id is > 0 and < int.MaxValue ? (int)id : -1;
    internal static bool Active(int id) => id > 0 && id == ChildId && State(id) == 0;

    readonly LocalClient client = new();
    int connectedId = -1;
    internal bool Ready
    {
        get
        {
            try { return !IsDisposed && connectedId > 0 && client.Connection == 1 && Active(connectedId); }
            catch (Exception e) when (e is COMException or TargetInvocationException) { return false; }
        }
    }
    protected override bool ShowWithoutActivation => true;
    System.Drawing.Point Parking => new(Forms.SystemInformation.VirtualScreen.Right + 64, 0);

    public BackgroundDesktop()
    {
        Text = "Daily Easy  ·  后台桌面   |   关闭预览后继续运行";
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        ShowInTaskbar = false;
        StartPosition = Forms.FormStartPosition.Manual;
        FormBorderStyle = Forms.FormBorderStyle.FixedSingle;
        MaximizeBox = MinimizeBox = false;
        var area = Forms.Screen.PrimaryScreen!.WorkingArea;
        var unit = Math.Clamp(Math.Min((area.Width - 60) / 16, (area.Height - 100) / 9), 30, 76);
        ClientSize = new(16 * unit, 9 * unit);
        Location = Parking;
        ((ISupportInitialize)client).BeginInit();
        Controls.Add(client);
        ((ISupportInitialize)client).EndInit();
        FormClosing += (_, e) =>
        {
            if (e.CloseReason != Forms.CloseReason.UserClosing) return;
            e.Cancel = true;
            Park();
        };
    }

    public void Preview()
    {
        CenterToScreen();
        Activate();
        client.Focus();
    }

    public void Park() => Location = Parking;

    internal void Prepare()
    {
        Show();
        Park();
        client.Configure();
    }

    public async Task<int> Connect(CancellationToken token)
    {
        if (Ready) return connectedId;
        if (System.Windows.SystemParameters.IsRemoteSession)
            throw new InvalidOperationException("请在本机主桌面启动后台模式。");
        var since = DateTime.Now;
        using var service = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), "start TermService")
        {
            UseShellExecute = false, CreateNoWindow = true
        })!;
        await service.WaitForExitAsync(token);
        if (service.ExitCode is not (0 or 1056))
            throw new Win32Exception(service.ExitCode, $"Windows 远程桌面服务未能启动，请检查 TermService（{service.ExitCode}）。");
        if (!WTSIsChildSessionsEnabled(out var enabled) || !enabled && !WTSEnableChildSessions(true))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法启用 Windows 子会话，请检查管理员权限和系统策略。");
        var existing = ChildId;
        if (existing > 0 && State(existing) != 4)
            throw new InvalidOperationException("已有桌面分身正在使用，请先断开其他工具的分身。");

        Prepare();
        token.ThrowIfCancellationRequested();
        client.Connect();
        using var current = Process.GetCurrentProcess();
        for (var i = 0; i < 150; i++)
        {
            await Task.Delay(400, token);
            var id = ChildId;
            if (client.Connection == 1 && id != current.SessionId && Active(id))
            {
                var shells = Process.GetProcessesByName("explorer");
                try
                {
                    if (shells.Any(s => s.SessionId == id))
                        return connectedId = id;
                }
                finally { foreach (var shell in shells) shell.Dispose(); }
            }
            if (i > 5 && client.Connection == 0)
                throw new InvalidOperationException(DesktopDiagnostics.Failure(since, client.Reason));
        }
        throw new TimeoutException("等待后台桌面登录超时，请检查 Windows 远程桌面服务和其他桌面分身。");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !client.IsDisposed && client.IsHandleCreated)
        {
            try { if (client.Connection != 0) client.Disconnect(); }
            catch (Exception e) { Debug.WriteLine(e); }
        }
        base.Dispose(disposing);
    }

    [ComImport, Guid("302D8188-0052-4807-806A-362B628F9AC5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IExtendedSettings
    {
        void set_Property([In, MarshalAs(UnmanagedType.BStr)] string key,
            [In, MarshalAs(UnmanagedType.Struct)] ref object value);
    }

    sealed class LocalClient() : Forms.AxHost("A0C63C30-F08D-4AB4-907C-34905D770C7D")
    {
        object Client => GetOcx() ?? throw new InvalidOperationException("无法初始化 Windows 远程桌面控件。");
        static object Get(object target, string key) =>
            target.GetType().InvokeMember(key, BindingFlags.GetProperty, null, target, null)!;
        static void Set(object target, string key, object value) =>
            target.GetType().InvokeMember(key, BindingFlags.SetProperty, null, target, [value]);
        public int Connection => Convert.ToInt32(Get(Client, "Connected"));
        public int Reason => Convert.ToInt32(Get(Client, "ExtendedDisconnectReason"));
        public void Connect() => Client.GetType().InvokeMember("Connect", BindingFlags.InvokeMethod, null, Client, null);
        public void Disconnect() => Client.GetType().InvokeMember("Disconnect", BindingFlags.InvokeMethod, null, Client, null);
        public void Configure()
        {
            Dock = Forms.DockStyle.Fill;
            Set(Client, "Server", "localhost");
            Set(Client, "DesktopWidth", 1920);
            Set(Client, "DesktopHeight", 1080);
            Set(Client, "ColorDepth", 32);
            var secured = Get(Client, "SecuredSettings2");
            Set(secured, "KeyboardHookMode", 0);
            Set(secured, "AudioRedirectionMode", 2);
            var settings = Get(Client, "AdvancedSettings7");
            Set(settings, "RDPPort", DesktopDiagnostics.Port);
            Set(settings, "SmartSizing", true);
            Set(settings, "EnableCredSspSupport", true);
            Set(settings, "RedirectClipboard", false);
            object childSession = true;
            ((IExtendedSettings)Client).set_Property("ConnectToChildSession", ref childSession);
        }
    }
}
