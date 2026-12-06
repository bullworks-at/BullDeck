namespace BullDeck;

public static class Log
{
    public static bool Verbose;
    static readonly object L = new();
    static StreamWriter? _file;

    /// <summary>Zusätzlich in eine Datei schreiben (BullDeck läuft meist unsichtbar im Hintergrund).</summary>
    public static void ToFile(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            lock (L) { _file?.Dispose(); _file = new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true }; }
        }
        catch (Exception e) { Console.WriteLine("Protokolldatei: " + e.Message); }
    }

    static void W(string lvl, string msg, ConsoleColor? c = null)
    {
        lock (L)
        {
            if (c is { } col) Console.ForegroundColor = col;
            var line = $"{DateTime.Now:HH:mm:ss} {lvl} {msg}";
            Console.WriteLine(line);
            try { _file?.WriteLine(line); } catch (Exception) { }
            if (c != null) Console.ResetColor();
        }
    }

    public static void Debug(string m) { if (Verbose) W("DBG", m, ConsoleColor.DarkGray); }
    public static void Info(string m) => W("INF", m);
    public static void Warn(string m) => W("WRN", m, ConsoleColor.Yellow);
    public static Action<string>? OnError;
    public static void Error(string m) { W("ERR", m, ConsoleColor.Red); OnError?.Invoke(m); }
}
