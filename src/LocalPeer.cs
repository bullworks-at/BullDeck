using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace BullDeck;

/// <summary>
/// Prüft, ob eine Verbindung über 127.0.0.1 / ::1 von einem Programm des eigenen Windows-Benutzers kommt.
/// So können andere Benutzer am selben PC BullDeck nicht steuern (z. B. eine Taste „Programm starten“ anlegen und auslösen).
/// Weg: Windows-Verbindungstabelle (GetExtendedTcpTable) → Prozess der Gegenseite → dessen Benutzer (SID).
/// Kann die Herkunft nicht bestimmt werden (technischer Fehler), wird die Verbindung angenommen und protokolliert –
/// abgelehnt wird nur, wenn sicher ein anderer Benutzer dahintersteckt.
/// </summary>
static class LocalPeer
{
    static readonly string? Me = OperatingSystem.IsWindows() ? WindowsIdentity.GetCurrent().User?.Value : null;

    /// <summary>true = Verbindung erlaubt.</summary>
    public static bool IsOwnUser(TcpClient c, string what)
    {
        if (!OperatingSystem.IsWindows() || Me == null) return true;
        try
        {
            if (c.Client.RemoteEndPoint is not IPEndPoint remote || c.Client.LocalEndPoint is not IPEndPoint local) return true;
            var pid = OwnerPid(remote, local);
            if (pid is null) { Log.Debug($"{what}: Herkunft der Verbindung {remote} nicht feststellbar – angenommen"); return true; }
            if (pid == Environment.ProcessId) return true;
            var sid = UserOf(pid.Value);
            if (sid == null)
            {
                // Kein Zugriff auf den Prozess: gehört praktisch immer einem anderen Benutzer (oder dem System)
                Log.Warn($"{what}: Verbindung von Prozess {pid} abgelehnt (fremder Benutzer)");
                return false;
            }
            if (sid == Me) return true;
            Log.Warn($"{what}: Verbindung von Prozess {pid} eines anderen Windows-Benutzers abgelehnt");
            return false;
        }
        catch (Exception e)
        {
            Log.Debug($"{what}: Herkunftsprüfung fehlgeschlagen ({e.Message}) – angenommen");
            return true;
        }
    }

    /// <summary>Prozess, dem das andere Ende der Verbindung gehört (dessen lokaler Port = unser Gegenport).</summary>
    static int? OwnerPid(IPEndPoint remote, IPEndPoint local)
    {
        bool v6 = remote.AddressFamily == AddressFamily.InterNetworkV6;
        int af = v6 ? 23 : 2;
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, 4 /* TCP_TABLE_OWNER_PID_CONNECTIONS */, 0);
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buf, ref size, false, af, 4, 0) != 0) return null;
            int n = Marshal.ReadInt32(buf);
            // Zeilen: IPv4 = MIB_TCPROW_OWNER_PID (24 Byte), IPv6 = MIB_TCP6ROW_OWNER_PID (56 Byte)
            int rowSize = v6 ? 56 : 24;
            for (int i = 0; i < n; i++)
            {
                var row = buf + 4 + i * rowSize;
                int localPortOff = v6 ? 20 : 8, remotePortOff = v6 ? 44 : 16, pidOff = v6 ? 52 : 20;
                int lport = Port(Marshal.ReadInt32(row + localPortOff));
                int rport = Port(Marshal.ReadInt32(row + remotePortOff));
                // Die Gegenseite hat als eigenen Port unseren Gegenport und als Ziel unseren Port
                if (lport == remote.Port && rport == local.Port) return Marshal.ReadInt32(row + pidOff);
            }
            return null;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    /// <summary>Port steht in Netzwerk-Byte-Reihenfolge in den unteren 16 Bit.</summary>
    static int Port(int raw) => ((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF);

    /// <summary>Benutzer (SID) eines Prozesses, null = kein Zugriff.</summary>
    static string? UserOf(int pid)
    {
        var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            if (!OpenProcessToken(h, 0x0008 /* TOKEN_QUERY */, out var tok)) return null;
            try
            {
                GetTokenInformation(tok, 1 /* TokenUser */, IntPtr.Zero, 0, out var len);
                var info = Marshal.AllocHGlobal(len);
                try
                {
                    if (!GetTokenInformation(tok, 1, info, len, out _)) return null;
                    return new SecurityIdentifier(Marshal.ReadIntPtr(info)).Value;   // TOKEN_USER.User.Sid
                }
                finally { Marshal.FreeHGlobal(info); }
            }
            finally { CloseHandle(tok); }
        }
        finally { CloseHandle(h); }
    }

    [DllImport("iphlpapi.dll")] static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetTokenInformation(IntPtr token, int cls, IntPtr info, int len, out int retLen);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
}
