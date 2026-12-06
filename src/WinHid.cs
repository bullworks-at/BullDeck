using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BullDeck;

public record HidInfo(string Path, int Vid, int Pid, ushort UsagePage, ushort Usage,
                      int InputLen, int OutputLen, string Manufacturer, string Product);

/// <summary>Abstraktion, damit sich das Programm ohne Hardware testen lässt.</summary>
public interface IHidConnection : IDisposable
{
    /// <summary>Nutzdatengröße eines Pakets ohne Report-ID (meist 512 oder 1024).</summary>
    int PacketSize { get; }
    void Write(byte[] report);
    /// <summary>Blockiert bis Daten kommen; null = Gerät weg / geschlossen.</summary>
    byte[]? Read();
}

/// <summary>Direkter Zugriff auf HID-Geräte über die Windows-API (hid.dll, SetupAPI).</summary>
public static class WinHid
{
    const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
    const uint FILE_SHARE_RW = 3, OPEN_EXISTING = 3;
    const int DIGCF_PRESENT = 0x2, DIGCF_DEVICEINTERFACE = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID, ProductID, VersionNumber; }

    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("hid.dll")] static extern bool HidD_GetAttributes(SafeFileHandle h, ref HIDD_ATTRIBUTES a);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, byte[] caps);
    [DllImport("hid.dll")] static extern bool HidD_GetProductString(SafeFileHandle h, byte[] b, int len);
    [DllImport("hid.dll")] static extern bool HidD_GetManufacturerString(SafeFileHandle h, byte[] b, int len);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SetupDiGetClassDevsW(ref Guid g, IntPtr en, IntPtr hwnd, int flags);
    [DllImport("setupapi.dll")]
    static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid g, int idx, ref SP_DEVICE_INTERFACE_DATA d);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SP_DEVICE_INTERFACE_DATA d, IntPtr detail, int size, out int req, IntPtr info);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool WriteFile(SafeFileHandle h, byte[] buf, int len, out int written, IntPtr ov);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadFile(SafeFileHandle h, byte[] buf, int len, out int read, IntPtr ov);
    [DllImport("kernel32.dll")] static extern bool CancelIoEx(SafeFileHandle h, IntPtr ov);

    static string GetString(SafeFileHandle h, Func<SafeFileHandle, byte[], int, bool> f)
    {
        var b = new byte[256];
        return f(h, b, b.Length) ? System.Text.Encoding.Unicode.GetString(b).TrimEnd('\0') : "";
    }

    public static List<HidInfo> Enumerate()
    {
        var list = new List<HidInfo>();
        HidD_GetHidGuid(out var guid);
        var set = SetupDiGetClassDevsW(ref guid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        try
        {
            var d = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref d); i++)
            {
                SetupDiGetDeviceInterfaceDetailW(set, ref d, IntPtr.Zero, 0, out int size, IntPtr.Zero);
                var mem = Marshal.AllocHGlobal(size);
                string path;
                try
                {
                    Marshal.WriteInt32(mem, IntPtr.Size == 8 ? 8 : 6); // cbSize von SP_DEVICE_INTERFACE_DETAIL_DATA_W
                    if (!SetupDiGetDeviceInterfaceDetailW(set, ref d, mem, size, out _, IntPtr.Zero)) continue;
                    path = Marshal.PtrToStringUni(mem + 4)!;
                }
                finally { Marshal.FreeHGlobal(mem); }

                using var h = CreateFileW(path, 0, FILE_SHARE_RW, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                if (h.IsInvalid) continue;
                var a = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                if (!HidD_GetAttributes(h, ref a)) continue;
                ushort usage = 0, page = 0, inLen = 0, outLen = 0;
                if (HidD_GetPreparsedData(h, out var pp))
                {
                    var caps = new byte[64];
                    if (HidP_GetCaps(pp, caps) == 0x00110000)
                    {
                        usage = BitConverter.ToUInt16(caps, 0);
                        page = BitConverter.ToUInt16(caps, 2);
                        inLen = BitConverter.ToUInt16(caps, 4);
                        outLen = BitConverter.ToUInt16(caps, 6);
                    }
                    HidD_FreePreparsedData(pp);
                }
                list.Add(new HidInfo(path, a.VendorID, a.ProductID, page, usage, inLen, outLen,
                    GetString(h, HidD_GetManufacturerString), GetString(h, HidD_GetProductString)));
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return list;
    }

    public static IHidConnection Open(HidInfo info) => new Connection(info);

    sealed class Connection : IHidConnection
    {
        // Getrennte Handles: ein blockierendes ReadFile würde sonst Schreibzugriffe aufhalten.
        readonly SafeFileHandle _r, _w;
        readonly int _inLen, _outLen;
        volatile bool _closed;

        public Connection(HidInfo i)
        {
            _inLen = i.InputLen; _outLen = i.OutputLen;
            _w = CreateFileW(i.Path, GENERIC_WRITE | GENERIC_READ, FILE_SHARE_RW, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (_w.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(),
                "Gerät lässt sich nicht öffnen (läuft noch die fifine-App?)");
            _r = CreateFileW(i.Path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_RW, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (_r.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        public int PacketSize => _outLen - 1;

        public void Write(byte[] report)
        {
            if (report.Length != _outLen) Array.Resize(ref report, _outLen);
            if (!WriteFile(_w, report, report.Length, out _, IntPtr.Zero))
                throw new IOException("HID-Schreibfehler", new Win32Exception(Marshal.GetLastWin32Error()));
        }

        public byte[]? Read()
        {
            var buf = new byte[Math.Max(_inLen, 64)];
            if (_closed || !ReadFile(_r, buf, buf.Length, out int n, IntPtr.Zero) || n == 0) return null;
            return buf[..n];
        }

        public void Dispose()
        {
            _closed = true;
            CancelIoEx(_r, IntPtr.Zero);
            _r.Dispose();
            _w.Dispose();
        }
    }
}
