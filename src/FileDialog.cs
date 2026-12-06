using System.Runtime.InteropServices;

namespace BullDeck;

/// <summary>
/// Windows-Dialog „Öffnen“ (wie im Explorer), mit festem Startordner – das kann der Dateidialog des Browsers nicht.
/// Läuft im Hintergrundprogramm, deshalb wird er bewusst vor das BullDeck-Fenster geholt.
/// </summary>
public static class FileDialog
{
    /// <summary>Datei wählen. Rückgabe: voller Pfad oder null (abgebrochen).</summary>
    /// <param name="filters">Paare aus Bezeichnung und Muster, z. B. ("Bilder", "*.png;*.ico").</param>
    public static string? OpenFile(string title, string startFolder, IReadOnlyList<(string Name, string Pattern)> filters)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Nur unter Windows");
        string? result = null;
        Exception? error = null;
        // COM-Dialoge brauchen einen STA-Thread
        var t = new Thread(() =>
        {
            try { if (OperatingSystem.IsWindows()) result = Show(title, startFolder, filters); }
            catch (Exception e) { error = e; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error != null) throw error;
        return result;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static string? Show(string title, string startFolder, IReadOnlyList<(string Name, string Pattern)> filters)
    {
        var dlg = (IFileOpenDialog)new FileOpenDialogCom();
        try
        {
            dlg.SetTitle(title);
            dlg.SetOptions(FOS_FORCEFILESYSTEM | FOS_FILEMUSTEXIST | FOS_PATHMUSTEXIST);
            var specs = filters.Select(f => new COMDLG_FILTERSPEC { pszName = f.Name, pszSpec = f.Pattern }).ToArray();
            dlg.SetFileTypes((uint)specs.Length, specs);
            Directory.CreateDirectory(startFolder);
            if (SHCreateItemFromParsingName(startFolder, IntPtr.Zero, typeof(IShellItem).GUID, out var folder) == 0)
            {
                dlg.SetFolder(folder);              // immer in diesem Ordner starten (nicht im zuletzt benutzten)
                Marshal.ReleaseComObject(folder);
            }

            // Vor das BullDeck-Fenster: Besitzer ist das Fenster, in dem gerade geklickt wurde.
            // Windows lässt Hintergrundprogramme sonst nicht nach vorne – kurz an dessen Eingabe-Thread anhängen.
            var owner = GetForegroundWindow();
            uint me = GetCurrentThreadId(), fg = owner == IntPtr.Zero ? 0 : GetWindowThreadProcessId(owner, out _);
            bool attached = fg != 0 && fg != me && AttachThreadInput(me, fg, true);
            if (attached)
                new Thread(() => { Thread.Sleep(700); AttachThreadInput(me, fg, false); }) { IsBackground = true }.Start();

            int hr = dlg.Show(owner);
            if (hr != 0) return null;                    // abgebrochen
            dlg.GetResult(out var item);
            item.GetDisplayName(SIGDN_FILESYSPATH, out var path);
            Marshal.ReleaseComObject(item);
            return path;
        }
        finally { Marshal.ReleaseComObject(dlg); }
    }

    // ------------------------------------------------------------------ Windows-Schnittstellen

    const uint FOS_FORCEFILESYSTEM = 0x40, FOS_PATHMUSTEXIST = 0x800, FOS_FILEMUSTEXIST = 0x1000;
    const uint SIGDN_FILESYSPATH = 0x80058000;

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr bc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellItem item);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct COMDLG_FILTERSPEC
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string pszName;
        [MarshalAs(UnmanagedType.LPWStr)] public string pszSpec;
    }

    [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
    class FileOpenDialogCom { }

    [ComImport, Guid("d57c7288-d4ad-4768-be02-9d969532d960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOpenDialog
    {
        [PreserveSig] int Show(IntPtr parent);
        void SetFileTypes(uint count, [In, MarshalAs(UnmanagedType.LPArray)] COMDLG_FILTERSPEC[] specs);
        void SetFileTypeIndex(uint index);
        void GetFileTypeIndex(out uint index);
        void Advise(IntPtr events, out uint cookie);
        void Unadvise(uint cookie);
        void SetOptions(uint fos);
        void GetOptions(out uint fos);
        void SetDefaultFolder(IShellItem item);
        void SetFolder(IShellItem item);
        void GetFolder(out IShellItem item);
        void GetCurrentSelection(out IShellItem item);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        void GetResult(out IShellItem item);
        void AddPlace(IShellItem item, int fdap);
        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string ext);
        void Close(int hr);
        void SetClientGuid(ref Guid guid);
        void ClearClientData();
        void SetFilter(IntPtr filter);
        void GetResults(out IntPtr items);
        void GetSelectedItems(out IntPtr items);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler(IntPtr bc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem item);
        void GetDisplayName(uint sigdn, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        void GetAttributes(uint mask, out uint attribs);
        void Compare(IShellItem other, uint hint, out int order);
    }
}
