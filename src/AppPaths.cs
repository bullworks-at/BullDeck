namespace BullDeck;

/// <summary>
/// Wo BullDeck seine Dateien hat.
///   Programmordner (<see cref="AppDir"/>): BullDeckHost.exe, BullDeck.exe, gui\, mitgelieferte Plugins, adb\, dotnet\.
///   Datenordner (<see cref="DataRoot"/>): config.json, plugins\ (importiert), icons\, bulldeck-data\ (Protokolle, Cache, Einstellungen).
/// Liegt neben BullDeckHost.exe eine config.json (oder eine Datei „portable.txt“), ist das der Datenordner
/// („portabel“, z. B. bin\ beim Entwickeln oder eine Installation mit BullDeck-installieren.bat).
/// Sonst – nach der Installation mit BullDeck-Setup.exe – ist es %LocalAppData%\BullDeck.
/// </summary>
public static class AppPaths
{
    public static string AppDir { get; } = AppContext.BaseDirectory;

    public static bool Portable { get; } =
        !OperatingSystem.IsWindows()
        || File.Exists(Path.Combine(AppDir, "config.json"))
        || File.Exists(Path.Combine(AppDir, "portable.txt"));

    public static string DataRoot { get; } = Portable
        ? AppDir
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BullDeck");

    /// <summary>Ordner für importierte Plugins.</summary>
    public static string PluginsDir => Path.Combine(DataRoot, "plugins");

    /// <summary>Plugins, die neben dem Programm liegen (mitgeliefert, von build.bat gebaut oder alte Installation).</summary>
    public static string AppPluginsDir => Path.Combine(AppDir, "plugins");

    /// <summary>
    /// Eigene .NET-Laufzeit im Programmordner (legt BullDeck-Setup.exe an, wenn kein .NET 10 installiert ist und
    /// keine Admin-Rechte nötig sein sollen). BullDeck.exe und BullDeckHost.exe finden sie selbst (AppHostRelativeDotNet);
    /// Plugins bekommen sie über DOTNET_ROOT.
    /// </summary>
    public static string? PrivateDotnet
    {
        get
        {
            var d = Path.Combine(AppDir, "dotnet");
            return File.Exists(Path.Combine(d, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet")) ? d : null;
        }
    }
}
