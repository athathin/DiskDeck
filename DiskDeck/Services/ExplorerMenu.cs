using Microsoft.Win32;

namespace DiskDeck.Services;

/// <summary>"Open in DiskDeck" on folders, drives and a folder's empty space in Explorer (per user, no admin needed).</summary>
internal static class ExplorerMenu
{
    private const string Verb = "DiskDeck";
    private static readonly (string Key, string Arg)[] Places =
    [
        (@"Software\Classes\Directory\shell", "\"%1\""),
        (@"Software\Classes\Drive\shell", "\"%1\""),
        (@"Software\Classes\Directory\Background\shell", "\"%V\""),
    ];

    public static bool IsOn
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey($@"{Places[0].Key}\{Verb}\command");
                return k?.GetValue(null) is string cmd && cmd.Contains(Environment.ProcessPath!, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
    }

    public static void Set(bool on)
    {
        var exe = Environment.ProcessPath!;
        foreach (var (key, arg) in Places)
        {
            try
            {
                if (!on) { Registry.CurrentUser.DeleteSubKeyTree($@"{key}\{Verb}", false); continue; }
                using var k = Registry.CurrentUser.CreateSubKey($@"{key}\{Verb}");
                k.SetValue(null, "Open in DiskDeck");
                k.SetValue("Icon", $"\"{exe}\",0");
                using var c = k.CreateSubKey("command");
                c.SetValue(null, $"\"{exe}\" {arg}");
            }
            catch (Exception e) { Log.Write(e, "Explorer menu"); }
        }
    }

    /// <summary>Points the entries at this exe if they're on but were made by a copy somewhere else (e.g. after a move).</summary>
    public static void Repair()
    {
        if (Paths.TestCopy) return;
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey($@"{Places[0].Key}\{Verb}\command");
            if (k?.GetValue(null) is string && !IsOn) Set(true);
        }
        catch { }
    }
}
