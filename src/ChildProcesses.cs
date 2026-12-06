using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BullDeck;

/// <summary>
/// Hält die von BullDeck gestarteten Programme (Plugins, unsichtbares Edge) an BullDeck gebunden:
/// <list type="bullet">
/// <item>BullDeck läuft in einem Windows-Auftrag (Job Object) mit „beim Schließen beenden“ – stirbt BullDeck
///   (auch per taskkill /f), beendet Windows alle Kindprozesse mit.</item>
/// <item>Beim Start werden übrig gebliebene Edge-Prozesse früherer BullDeck-Läufe beendet. Sie halten sonst
///   das Edge-Profil fest, und ein neues Edge reicht die Seite nur an die alte Instanz weiter.</item>
/// </list>
/// </summary>
public static class ChildProcesses
{
    static IntPtr _job;

    public static void BindToThisProcess()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            _job = CreateJobObject(IntPtr.Zero, null);
            if (_job == IntPtr.Zero) return;
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = 0x2000 | 0x800; // KILL_ON_JOB_CLOSE | BREAKAWAY_OK (nur fürs Update-Skript, siehe Updater)
            int len = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            if (!SetInformationJobObject(_job, 9 /* ExtendedLimitInformation */, ref info, len)
                || !AssignProcessToJobObject(_job, Process.GetCurrentProcess().Handle))
                Log.Warn($"Kindprozesse lassen sich nicht an BullDeck binden (Fehler {Marshal.GetLastWin32Error()})");
        }
        catch (Exception e) { Log.Warn("Job Object: " + e.Message); }
    }

    /// <summary>Beendet Prozesse von <paramref name="exeName"/>, deren Befehlszeile <paramref name="marker"/> enthält.</summary>
    public static int KillLeftovers(string exeName, string marker)
    {
        if (!OperatingSystem.IsWindows()) return 0;
        int n = 0;
        foreach (var p in Process.GetProcessesByName(exeName))
        {
            try
            {
                var cmd = CommandLine(p);
                if (cmd != null && cmd.Contains(marker, StringComparison.OrdinalIgnoreCase))
                {
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(3000);
                    n++;
                }
            }
            catch (Exception) { /* fremder oder schon beendeter Prozess */ }
            finally { p.Dispose(); }
        }
        if (n > 0) Log.Info($"{n} übrig gebliebene {exeName}-Prozesse früherer BullDeck-Läufe beendet");
        return n;
    }

    static string? CommandLine(Process p)
    {
        // ProcessCommandLineInformation (60) liefert einen UNICODE_STRING mit der Befehlszeile
        int st = NtQueryInformationProcess(p.Handle, 60, IntPtr.Zero, 0, out int need);
        if (need <= 0) return null;
        var buf = Marshal.AllocHGlobal(need);
        try
        {
            st = NtQueryInformationProcess(p.Handle, 60, buf, need, out _);
            if (st != 0) return null;
            int bytes = (ushort)Marshal.ReadInt16(buf);
            var str = Marshal.ReadIntPtr(buf, IntPtr.Size); // UNICODE_STRING: Length, MaximumLength, (Ausrichtung), Buffer
            return str == IntPtr.Zero ? null : Marshal.PtrToStringUni(str, bytes / 2);
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct IO_COUNTERS { public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes; }

    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateJobObject(IntPtr attrs, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetInformationJobObject(IntPtr job, int cls, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, int len);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationProcess(IntPtr process, int cls, IntPtr buf, int len, out int retLen);
}
