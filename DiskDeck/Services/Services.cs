using System.IO;
using System.Text.Json;

namespace DiskDeck.Services;

/// <summary>Where DiskDeck keeps its things: %AppData%\DiskDeck, or DISKDECK_DATA (a test copy).</summary>
internal static class Paths
{
    public static readonly string Data = Environment.GetEnvironmentVariable("DISKDECK_DATA") is { Length: > 0 } d
        ? d
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DiskDeck");

    public static bool TestCopy => Environment.GetEnvironmentVariable("DISKDECK_DATA") is { Length: > 0 };

    public static string Settings => Path.Combine(Data, "settings.json");
    public static string Snapshots => Path.Combine(Data, "Snapshots");
    public static string LogFile => Path.Combine(Data, "log.txt");
}

internal static class Log
{
    private static readonly object Gate = new();

    public static void Write(Exception e, string where) => Write($"{where}: {e}");

    public static void Write(string text)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Paths.Data);
                var info = new FileInfo(Paths.LogFile);
                if (info.Exists && info.Length > 512 * 1024) info.Delete();
                File.AppendAllText(Paths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}");
            }
        }
        catch { }
    }
}

internal sealed class Settings
{
    public bool AskAdmin { get; set; } = true;
    public bool FollowChanges { get; set; } = true;
    public bool FileLabels { get; set; } = true;
    public bool Shaded { get; set; } = true;
    public bool ShowFree { get; set; } = true;
    public bool AutoSnapshots { get; set; } = true;
    public bool PanelOpen { get; set; } = true;
    public string PanelTab { get; set; } = "details";
    public double Width { get; set; } = 1280;
    public double Height { get; set; } = 820;
    public bool Maximized { get; set; }
    public List<string> RecentFolders { get; set; } = [];
}

internal static class Store
{
    private static Settings? _current;

    public static Settings Current
    {
        get
        {
            if (_current is not null) return _current;
            try { _current = File.Exists(Paths.Settings) ? DeckUpdates.SafeFile.Load(Paths.Settings, f => JsonSerializer.Deserialize<Settings>(File.ReadAllText(f))) : null; }
            catch (Exception e) { Log.Write(e, "Settings"); }
            return _current ??= new Settings();
        }
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static void Update(Action<Settings> change)
    {
        change(Current);
        try
        {
            Directory.CreateDirectory(Paths.Data);
            var tmp = Paths.Settings + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Indented));
            File.Move(tmp, Paths.Settings, true);
        }
        catch (Exception e) { Log.Write(e, "Settings save"); }
    }
}

/// <summary>Sizes, counts and dates as people read them.</summary>
internal static class Fmt
{
    public static string Size(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        string[] units = ["KB", "MB", "GB", "TB", "PB"];
        double v = bytes;
        var i = -1;
        do { v /= 1024; i++; } while (v >= 1024 && i < units.Length - 1);
        return (v >= 100 ? v.ToString("0") : v >= 10 ? v.ToString("0.0") : v.ToString("0.00")) + " " + units[i];
    }

    public static string Delta(long bytes) => (bytes >= 0 ? "+" : "−") + Size(Math.Abs(bytes));

    public static string Count(long n) => n.ToString("N0");

    public static string Percent(double f) => f >= 0.1 ? f.ToString("P0") : f >= 0.001 ? f.ToString("P1") : f > 0 ? "<0.1 %" : "0 %";

    public static string Date(long fileTime)
    {
        if (fileTime <= 0) return "";
        try { return DateTime.FromFileTimeUtc(fileTime).ToLocalTime().ToString("yyyy-MM-dd HH:mm"); }
        catch { return ""; }
    }

    public static string Ago(TimeSpan t) =>
        t.TotalSeconds < 1 ? $"{t.TotalMilliseconds:0} ms" : t.TotalMinutes < 1 ? $"{t.TotalSeconds:0.0} s" : $"{(int)t.TotalMinutes} min {t.Seconds} s";
}
