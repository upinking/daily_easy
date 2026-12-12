using System.Diagnostics.Eventing.Reader;
using System.Net;
using System.Net.NetworkInformation;
using Microsoft.Win32;

namespace DailyEasy;

internal static class DesktopDiagnostics
{
    const string Terminal = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Terminal Server";
    const string Version = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    static object? Read(string key, string name)
    {
        try { return Registry.GetValue(key, name, null); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { return null; }
    }

    internal static int Port => Read(Terminal + @"\WinStations\RDP-Tcp", "PortNumber") is int p and > 0 and <= 65535 ? p : 3389;

    // Check for a listener without opening a connection or changing Windows settings.
    static bool? Listening(int port)
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(endpoint =>
                endpoint.Port == port && (IPAddress.IsLoopback(endpoint.Address) ||
                endpoint.Address.Equals(IPAddress.Any) || endpoint.Address.Equals(IPAddress.IPv6Any)));
        }
        catch (NetworkInformationException) { return null; }
    }

    internal static string? Preflight()
    {
        var edition = Read(Version, "EditionID") as string;
        var port = Port;
        return Check(edition, port, Listening(port));
    }

    internal static string? Check(string? edition, int port, bool? listening)
    {
        // A stopped demand-start service alone is not evidence of an unsupported host.
        if (listening != false || edition is not ("Core" or "CoreN" or "CoreCountrySpecific" or "CoreSingleLanguage"))
            return null;
        return $"Windows 家庭版不支持远程桌面主机，本机端口 {port} 未监听。独立桌面需要支持该功能的 Windows 版本（如专业版）。";
    }

    static int? EventCode(string source, int eventId, int index, DateTime since, int? pid)
    {
        try
        {
            var query = new EventLogQuery($"Microsoft-Windows-TerminalServices-{source}/Operational",
                PathType.LogName, $"*[System[EventID={eventId}]]") { ReverseDirection = true };
            using var log = new EventLogReader(query);
            for (int i = 0; i < 32; i++)
            {
                using var entry = log.ReadEvent();
                if (entry?.TimeCreated is not DateTime time || time < since) break;
                if (pid != null && entry.ProcessId != pid) continue;
                if (entry.Properties.Count <= index) continue;
                if (entry.Properties[index].Value is int signed) return signed;
                if (entry.Properties[index].Value is uint unsigned) return unchecked((int)unsigned);
            }
        }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException or System.Security.SecurityException)
        { /* Event channels can be disabled or restricted. */ }
        return null;
    }

    internal static string Failure(DateTime since, int extended)
    {
        var reason = EventCode("RDPClient", 1026, 1, since, Environment.ProcessId);
        var service = EventCode("LocalSessionManager", 17, 0, since, null);
        return Describe(reason, service, extended, Port, Listening(Port));
    }

    internal static string Describe(int? reason, int? service, int extended, int port, bool? listening)
    {
        var message = reason switch
        {
            516 => "连接本机后台桌面超时（516）。",
            > 0 => $"后台桌面连接中断（断开码 {reason}）。",
            _ when extended != 0 => $"后台桌面连接中断（扩展码 {extended}）。",
            _ => "后台桌面连接中断，Windows 未提供断开码。"
        };
        if (service == unchecked((int)0x80070005)) message += "远程桌面服务启动被拒绝（0x80070005）。";
        else if (service.HasValue) message += $"远程桌面服务启动失败（0x{service.Value:X8}）。";
        if (listening == false) message += $"本机端口 {port} 未监听。";
        return message + "请检查 Windows 版本及远程桌面服务。";
    }
}
