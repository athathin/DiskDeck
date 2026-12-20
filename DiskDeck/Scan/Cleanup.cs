using System.IO;
using System.Runtime.InteropServices;

namespace DiskDeck.Scan;

internal enum JunkAction { Empty, Delete, RecycleBin, Windows }

/// <summary>One cleanup suggestion: a folder or file that's safe (or usually safe) to clear.</summary>
internal sealed record Junk(Node Node, string What, string Why, JunkAction Action);

/// <summary>Finds known caches, temp folders and leftovers inside a scanned tree, and clears them.</summary>
internal static class Cleanup
{
    private const long Least = 1 << 20;

    public static List<Junk> Find(Node root, CancellationToken stop = default)
    {
        var found = new List<Junk>();
        var seen = new HashSet<Node>();
        void Add(Node? n, string what, string why, JunkAction action)
        {
            if (n is null || n.Size < Least || !seen.Add(n)) return;
            // an item inside one already listed (or holding one) would count twice
            if (found.Any(j => n.IsInside(j.Node) || j.Node.IsInside(n))) return;
            found.Add(new Junk(n, what, why, action));
        }
        Node? At(string path) => string.IsNullOrEmpty(path) ? null : root.Find(path);

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        Add(At(Path.GetTempPath().TrimEnd('\\')), "Your temp files", "Left behind by apps and installers", JunkAction.Empty);
        Add(At(Path.Combine(win, "Temp")), "Windows temp files", "Left behind by installers and updates", JunkAction.Empty);
        Add(At(Path.Combine(local, "CrashDumps")), "App crash dumps", "Saved when apps crash; only useful for debugging", JunkAction.Empty);
        Add(At(Path.Combine(win, "Minidump")), "Windows crash dumps", "Saved after blue screens", JunkAction.Empty);
        Add(At(Path.Combine(win, "MEMORY.DMP")), "Full memory dump", "Saved after a blue screen", JunkAction.Delete);
        Add(At(Path.Combine(common, @"Microsoft\Windows\WER\ReportArchive")), "Error reports (sent)", "Already sent to Microsoft", JunkAction.Empty);
        Add(At(Path.Combine(common, @"Microsoft\Windows\WER\ReportQueue")), "Error reports (waiting)", "Crash reports not sent yet", JunkAction.Empty);
        Add(At(Path.Combine(local, @"Microsoft\Windows\INetCache")), "Internet cache", "Web files saved by Windows and old apps", JunkAction.Empty);

        foreach (var (name, data) in new[]
                 {
                     ("Chrome", @"Google\Chrome\User Data"), ("Edge", @"Microsoft\Edge\User Data"),
                     ("Brave", @"BraveSoftware\Brave-Browser\User Data")
                 })
        {
            if (At(Path.Combine(local, data)) is not { Children: { } profiles }) continue;
            foreach (var p in profiles)
            {
                if (!p.IsFolder) continue;
                foreach (var cache in new[] { "Cache", "Code Cache", "GPUCache", @"Service Worker\CacheStorage" })
                    Add(cache.Split('\\').Aggregate((Node?)p, (n, part) => n?.Child(part)), $"{name} cache ({p.Name}, {cache})", $"Rebuilt as you browse; close {name} first", JunkAction.Delete);
            }
        }
        if (At(Path.Combine(local, @"Mozilla\Firefox\Profiles")) is { Children: { } ff })
            foreach (var p in ff)
                if (p.IsFolder) Add(p.Child("cache2"), $"Firefox cache ({p.Name})", "Rebuilt as you browse; close Firefox first", JunkAction.Delete);

        Add(At(Path.Combine(home, @".nuget\packages")), "NuGet package cache", "Downloaded again when a project builds", JunkAction.Delete);
        Add(At(Path.Combine(home, @".gradle\caches")), "Gradle cache", "Downloaded again when a project builds", JunkAction.Delete);
        Add(At(Path.Combine(local, "npm-cache")), "npm cache", "Downloaded again when needed", JunkAction.Delete);
        Add(At(Path.Combine(roaming, "npm-cache")), "npm cache", "Downloaded again when needed", JunkAction.Delete);
        Add(At(Path.Combine(local, @"pip\Cache")), "pip cache", "Downloaded again when needed", JunkAction.Delete);
        Add(At(Path.Combine(local, @"Yarn\Cache")), "Yarn cache", "Downloaded again when needed", JunkAction.Delete);

        var drive = Path.GetPathRoot(root.Path) ?? "";
        if (drive.Length > 0)
        {
            Add(At(Path.Combine(drive, "$Recycle.Bin")), "Recycle Bin", "Deleted files still take space until it's emptied", JunkAction.RecycleBin);
            Add(At(Path.Combine(drive, "Windows.old")), "Previous Windows", "Kept after an upgrade; Windows removes it safely", JunkAction.Windows);
        }
        Add(At(Path.Combine(win, @"SoftwareDistribution\Download")), "Windows Update downloads", "Already installed updates; let Windows clear them", JunkAction.Windows);
        Add(At(Path.Combine(win, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache")),
            "Delivery Optimization cache", "Update pieces shared with other PCs", JunkAction.Windows);

        // node_modules anywhere (not the ones nested inside another): biggest 30
        var modules = new List<Node>();
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            stop.ThrowIfCancellationRequested();
            var n = stack.Pop();
            if (n.Children is not { } kids) continue;
            foreach (var k in kids)
            {
                if (!k.IsFolder) continue;
                if (k.Name.Equals("node_modules", StringComparison.OrdinalIgnoreCase)) { if (k.Size >= Least) modules.Add(k); }
                else stack.Push(k);
            }
        }
        foreach (var m in modules.OrderByDescending(m => m.Size).Take(30))
            Add(m, $"node_modules ({m.Parent?.Name})", "Packages of a code project; npm install brings them back", JunkAction.Delete);

        found.Sort((a, b) => b.Node.Size.CompareTo(a.Node.Size));
        return found;
    }

    /// <summary>
    /// Deletes for good (best effort): files in use are skipped. <paramref name="keepRoot"/> keeps the folder itself.
    /// Links (junctions, symlinks) are removed, never followed.
    /// </summary>
    public static void Wipe(string path, bool keepRoot)
    {
        if (File.Exists(path) && !Directory.Exists(path)) { TryFile(path); return; }
        if (!Directory.Exists(path)) return;
        var info = new DirectoryInfo(path);
        if (!keepRoot && info.LinkTarget is not null) { Try(() => info.Delete(false)); return; }
        IEnumerable<FileSystemInfo> items;
        try { items = info.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true }).ToList(); }
        catch { return; }
        foreach (var i in items)
        {
            if (i is DirectoryInfo d)
            {
                if ((d.Attributes & FileAttributes.ReparsePoint) != 0) Try(() => d.Delete(false));
                else Wipe(d.FullName, false);
            }
            else TryFile(i.FullName);
        }
        if (!keepRoot) Try(() => info.Delete(false));
    }

    private static void TryFile(string f) => Try(() =>
    {
        var a = File.GetAttributes(f);
        if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, a & ~FileAttributes.ReadOnly);
        File.Delete(f);
    });

    private static void Try(Action a)
    {
        try { a(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string root, uint flags);

    /// <summary>Empties the Recycle Bin of one drive (Windows asks to confirm). True when it was emptied.</summary>
    public static bool EmptyBin(IntPtr owner, string drive) => SHEmptyRecycleBin(owner, drive, 0) == 0;
}
