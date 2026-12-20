using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows.Media;

namespace DiskDeck.Scan;

/// <summary>A saved scan's folder: its total then, and its subfolders by name.</summary>
internal sealed class SnapDir(string name, long size, int files)
{
    public string Name = name;
    public long Size = size;
    public int Files = files;
    public Dictionary<string, SnapDir>? Kids;

    public SnapDir? Kid(string name) => Kids is not null && Kids.TryGetValue(name, out var k) ? k : null;
}

/// <summary>The header of a saved scan (read without loading it all).</summary>
internal sealed record SnapInfo(string File, string Root, DateTime When, long Size, int Files, string Note);

/// <summary>
/// Snapshots: a scan saved as its folders' sizes (every folder, no single files), gzip'ed, in %AppData%\DiskDeck\Snapshots. A later
/// scan of the same place is compared with one: which folders grew, shrank, came or went.
/// </summary>
internal static class Snapshots
{
    private const string Magic = "DDSNAP1";

    public static string Save(Node root, DateTime when, string folder, string note = "")
    {
        Directory.CreateDirectory(folder);
        var safe = new string(root.Name.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray()).Trim('_');
        var file = Path.Combine(folder, $"{(safe.Length == 0 ? "root" : safe)}_{when:yyyyMMdd-HHmmss}.ddsnap");
        using var fs = File.Create(file);
        using var gz = new GZipStream(fs, CompressionLevel.Fastest);
        using var w = new BinaryWriter(gz, Encoding.UTF8);
        w.Write(Magic);
        w.Write(root.Name);
        w.Write(when.ToBinary());
        w.Write(root.Size);
        w.Write(root.Files);
        w.Write(note);
        // pre-order: name, size, files, number of subfolders, then the subfolders
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            var subs = n.Children?.Where(k => k.IsFolder).ToArray() ?? [];
            w.Write(n.Name);
            w.Write(n.Size);
            w.Write(n.Files);
            w.Write(subs.Length);
            for (var i = subs.Length - 1; i >= 0; i--) stack.Push(subs[i]);
        }
        return file;
    }

    public static SnapInfo? ReadInfo(string file)
    {
        try
        {
            using var fs = File.OpenRead(file);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            using var r = new BinaryReader(gz, Encoding.UTF8);
            if (r.ReadString() != Magic) return null;
            return new SnapInfo(file, r.ReadString(), DateTime.FromBinary(r.ReadInt64()), r.ReadInt64(), r.ReadInt32(), r.ReadString());
        }
        catch { return null; }
    }

    public static List<SnapInfo> List(string folder) =>
        !Directory.Exists(folder) ? [] :
        Directory.EnumerateFiles(folder, "*.ddsnap").Select(ReadInfo).OfType<SnapInfo>().OrderByDescending(s => s.When).ToList();

    public static (SnapInfo Info, SnapDir Root) Load(string file)
    {
        using var fs = File.OpenRead(file);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var r = new BinaryReader(new BufferedStream(gz, 1 << 16), Encoding.UTF8);
        if (r.ReadString() != Magic) throw new InvalidDataException("Not a DiskDeck snapshot.");
        var info = new SnapInfo(file, r.ReadString(), DateTime.FromBinary(r.ReadInt64()), r.ReadInt64(), r.ReadInt32(), r.ReadString());
        SnapDir ReadOne(out int subs)
        {
            var d = new SnapDir(r.ReadString(), r.ReadInt64(), r.ReadInt32());
            subs = r.ReadInt32();
            return d;
        }
        var root = ReadOne(out var rootSubs);
        var stack = new Stack<(SnapDir Dir, int Left)>();
        stack.Push((root, rootSubs));
        while (stack.Count > 0)
        {
            var (dir, left) = stack.Pop();
            if (left == 0) continue;
            stack.Push((dir, left - 1));
            var kid = ReadOne(out var subs);
            (dir.Kids ??= new Dictionary<string, SnapDir>(StringComparer.OrdinalIgnoreCase))[kid.Name] = kid;
            stack.Push((kid, subs));
        }
        return (info, root);
    }
}

/// <summary>A scan held against a snapshot of the same place.</summary>
internal sealed class Comparison(Node root, SnapDir then, SnapInfo info)
{
    public SnapInfo Info { get; } = info;
    public Node Root { get; } = root;
    private readonly Dictionary<Node, SnapDir?> _match = [];

    /// <summary>The snapshot's folder for <paramref name="folder"/>, or null when it didn't exist then.</summary>
    public SnapDir? Then(Node folder)
    {
        if (_match.TryGetValue(folder, out var known)) return known;
        SnapDir? found = folder == Root ? then : folder.Parent is { } p && Then(p) is { } pd ? pd.Kid(folder.Name) : null;
        _match[folder] = found;
        return found;
    }

    public long Delta(Node folder) => folder.Size - (Then(folder)?.Size ?? 0);

    private readonly Dictionary<Node, long> _own = [];

    /// <summary>How much the files right in <paramref name="folder"/> (not in its subfolders) changed.</summary>
    public long OwnDelta(Node folder)
    {
        if (_own.TryGetValue(folder, out var known)) return known;
        var now = folder.Size;
        foreach (var k in folder.Children ?? []) if (k.IsFolder) now -= k.Size;
        var before = Then(folder);
        var then = before?.Size ?? 0;
        foreach (var k in before?.Kids?.Values ?? Enumerable.Empty<SnapDir>()) then -= k.Size;
        return _own[folder] = now - then;
    }

    /// <summary>The tree changed (a live update): sizes are worked out again.</summary>
    public void Forget() => _own.Clear();

    public sealed record Change(Node? Node, string Path, long Before, long After, bool Gone)
    {
        public long Delta => After - Before;
    }

    /// <summary>
    /// The folders whose change matters, biggest change first: a folder is listed unless one of its subfolders explains most of
    /// its change (that one is listed instead). Folders that are gone are listed too.
    /// </summary>
    public List<Change> Changes(int count = 100, long least = 1 << 20)
    {
        var list = new List<Change>();
        var stack = new Stack<Node>();
        stack.Push(Root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            var before = Then(n);
            var delta = n.Size - (before?.Size ?? 0);
            if (Math.Abs(delta) < least) continue;
            var subs = n.Children?.Where(k => k.IsFolder).ToArray() ?? [];
            var biggest = 0L;
            foreach (var s in subs)
            {
                var d = Delta(s);
                if (Math.Sign(d) == Math.Sign(delta) && Math.Abs(d) > Math.Abs(biggest)) biggest = d;
            }
            // gone subfolders count too
            long goneMost = 0;
            if (before?.Kids is { } kids)
                foreach (var k in kids.Values)
                    if (n.Child(k.Name) is not { IsFolder: true })
                    {
                        if (k.Size >= least) list.Add(new Change(null, Path.Combine(n.Path, k.Name), k.Size, 0, true));
                        if (-k.Size < goneMost) goneMost = -k.Size;
                    }
            var explained = Math.Abs(biggest) >= Math.Abs(delta) * 0.7 || (delta < 0 && Math.Abs(goneMost) >= Math.Abs(delta) * 0.7);
            if (!explained || n == Root && subs.Length == 0) list.Add(new Change(n, n.Path, before?.Size ?? 0, n.Size, false));
            foreach (var s in subs) stack.Push(s);
        }
        return list.Where(c => c.Node != Root || list.Count == 1).OrderByDescending(c => Math.Abs(c.Delta)).Take(count).ToList();
    }

    private static readonly Dictionary<int, Brush> Brushes = [];

    /// <summary>A file's color: its folder's own files grew (red, stronger for more), shrank (green), the folder is new (bright red)
    /// or nothing changed (grey). A (closed) folder's color: its whole change.</summary>
    public Brush? Paint(Node file)
    {
        var folder = file.IsFolder ? file : file.Parent;
        if (folder is null) return null;
        var before = Then(folder);
        int key;
        if (before is null) key = 1000;
        else
        {
            var d = file.IsFolder ? Delta(folder) : OwnDelta(folder);
            if (Math.Abs(d) < 64 * 1024) key = 0;
            else
            {
                // 1 MB → faint, 10 GB → full
                var t = Math.Clamp(Math.Log10(Math.Abs(d) / 1048576.0 + 1) / 4, 0.15, 1);
                key = (int)(t * 10) * Math.Sign(d);
            }
        }
        if (Brushes.TryGetValue(key, out var b)) return b;
        Color c;
        var neutral = Treemap.Palette.C(DeckUpdates.Theme.IsLight ? "#C5CBD5" : "#4A5160");
        if (key == 1000) c = Treemap.Palette.C("#FF4D5E");
        else if (key == 0) c = neutral;
        else if (key > 0) c = Treemap.Palette.Mix(neutral, Treemap.Palette.C("#E8475A"), key / 10.0);
        else c = Treemap.Palette.Mix(neutral, Treemap.Palette.C("#3CC67A"), -key / 10.0);
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        Brushes[key] = brush;
        return brush;
    }

    /// <summary>The look changed: colors are made again.</summary>
    public static void ResetColors() => Brushes.Clear();
}
