using System.IO.Enumeration;

namespace DiskDeck.Scan;

/// <summary>Which files the treemap shows: name patterns, a smallest size and an age. Empty = everything.</summary>
internal sealed record Filter(string Pattern, long MinSize, int Age)
{
    public static readonly Filter None = new("", 0, 0);

    public static readonly (string Label, long Bytes)[] Sizes =
        [("Any size", 0), ("1 MB or more", 1L << 20), ("10 MB or more", 10L << 20), ("100 MB or more", 100L << 20), ("1 GB or more", 1L << 30)];

    public static readonly (string Label, int Days)[] Ages =
        [("Any age", 0), ("Older than 30 days", 30), ("Older than 6 months", 182), ("Older than a year", 365), ("Older than 2 years", 730),
         ("Changed in the last 7 days", -7), ("Changed in the last 30 days", -30)];

    public bool IsEmpty => Pattern.Trim().Length == 0 && MinSize <= 0 && Age == 0;

    /// <summary>
    /// Patterns (*.mp4, report?.pdf, .ext): any one of them has to match the file's name. Words: every word has to be in the name
    /// of the file or of a folder above it (below the scanned root), so "one pace" shows everything in a folder called One Pace.
    /// </summary>
    private (string[] Patterns, string[] Words) Tokens()
    {
        var all = Pattern.Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var patterns = all.Where(t => t.Contains('*') || t.Contains('?') || t.StartsWith('.')).ToArray();
        return (patterns, all.Except(patterns).Take(31).ToArray());
    }

    private static int WordMask(string name, string[] words)
    {
        var mask = 0;
        for (var i = 0; i < words.Length; i++)
            if (name.Contains(words[i], StringComparison.OrdinalIgnoreCase)) mask |= 1 << i;
        return mask;
    }

    /// <summary>Sets <see cref="Node.Shown"/> everywhere under <paramref name="root"/>; returns the bytes and files that pass.</summary>
    public (long Bytes, int Files) Apply(Node root, DateTime now)
    {
        var (patterns, words) = Tokens();
        var full = (1 << words.Length) - 1;
        var nowFt = now.ToFileTimeUtc();
        var ageFt = Age == 0 ? 0 : (long)Math.Abs(Age) * TimeSpan.TicksPerDay;
        bool Passes(Node n, int folderMask)
        {
            if (n.Size < MinSize) return false;
            if (Age > 0 && n.Modified > nowFt - ageFt) return false;
            if (Age < 0 && n.Modified < nowFt - ageFt) return false;
            if ((folderMask | WordMask(n.Name, words)) != full) return false;
            if (patterns.Length == 0) return true;
            foreach (var t in patterns)
                if (t.StartsWith('.') && !t.Contains('*') && !t.Contains('?') ? n.Name.EndsWith(t, StringComparison.OrdinalIgnoreCase)
                    : FileSystemName.MatchesSimpleExpression(t, n.Name)) return true;
            return false;
        }

        var stack = new Stack<(Node Node, int Mask, bool Done)>();
        stack.Push((root, 0, false));
        var files = 0;
        while (stack.Count > 0)
        {
            var (n, mask, done) = stack.Pop();
            if (!n.IsFolder)
            {
                var ok = Passes(n, mask);
                n.Shown = ok ? n.Size : 0;
                if (ok) files++;
                continue;
            }
            var kids = n.Children ?? [];
            if (!done)
            {
                stack.Push((n, mask, true));
                var below = n == root ? 0 : mask | WordMask(n.Name, words);
                foreach (var k in kids) stack.Push((k, below, false));
                continue;
            }
            long sum = 0;
            foreach (var k in kids) sum += k.Shown;
            n.Shown = sum;
        }
        return (root.Shown, files);
    }
}

/// <summary>Space by file type, and the biggest files and folders, of a part of the tree.</summary>
internal static class Analysis
{
    public sealed record TypeRow(short Type, string Name, Kind Kind, long Bytes, int Files);

    public static List<TypeRow> ByType(Node root, bool filtered)
    {
        var sums = new Dictionary<short, (long Bytes, int Files)>();
        Walk(root, n =>
        {
            var s = filtered ? n.Shown : n.Size;
            if (s <= 0 && filtered) return;
            sums.TryGetValue(n.Type, out var x);
            sums[n.Type] = (x.Bytes + s, x.Files + 1);
        });
        return sums.Select(kv => new TypeRow(kv.Key, kv.Key == 0 ? "(no extension)" : "." + Types.Name(kv.Key), Types.KindOf(kv.Key), kv.Value.Bytes, kv.Value.Files))
            .OrderByDescending(r => r.Bytes).ToList();
    }

    public sealed record KindRow(Kind Kind, long Bytes, int Files);

    public static List<KindRow> ByKind(IEnumerable<TypeRow> types) =>
        types.GroupBy(t => t.Kind).Select(g => new KindRow(g.Key, g.Sum(t => t.Bytes), g.Sum(t => t.Files))).OrderByDescending(k => k.Bytes).ToList();

    /// <summary>The <paramref name="count"/> biggest files (or folders) under <paramref name="root"/>, biggest first.</summary>
    /// <summary>True when <paramref name="name"/> matches the search: a pattern with * or ? matches the whole name,
    /// otherwise every word has to be in it (case ignored).</summary>
    public static bool NameMatches(string name, string[] words)
    {
        foreach (var w in words)
        {
            if (w.Contains('*') || w.Contains('?')) { if (!FileSystemName.MatchesSimpleExpression(w, name)) return false; }
            else if (!name.Contains(w, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    /// <summary>Files and folders under <paramref name="root"/> whose name matches <paramref name="query"/>, biggest first
    /// (at most <paramref name="count"/>; <paramref name="total"/> = all matches).</summary>
    /// <summary>About what the files take on the drive: each one rounded up to whole clusters (tiny ones kept in the file table count 0).</summary>
    public static long OnDisk(Node root, long cluster)
    {
        if (cluster <= 0) return root.Size;
        long Round(long size) => size <= 700 ? 0 : (size + cluster - 1) / cluster * cluster;
        if (!root.IsFolder) return Round(root.Size);
        long total = 0;
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
            if (stack.Pop().Children is { } kids)
                foreach (var k in kids)
                    if (k.IsFolder) stack.Push(k);
                    else total += Round(k.Size);
        return total;
    }

    private static readonly Dictionary<string, long> Clusters = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The drive's cluster size in bytes (0 if it can't be read).</summary>
    public static long ClusterSize(string path)
    {
        var drive = System.IO.Path.GetPathRoot(path) ?? "";
        lock (Clusters)
        {
            if (Clusters.TryGetValue(drive, out var known)) return known;
            var size = GetDiskFreeSpace(drive, out var sectors, out var bytes, out _, out _) ? (long)sectors * bytes : 0;
            return Clusters[drive] = size;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, EntryPoint = "GetDiskFreeSpaceW")]
    private static extern bool GetDiskFreeSpace(string root, out uint sectorsPerCluster, out uint bytesPerSector, out uint freeClusters, out uint totalClusters);

    public static List<Node> Search(Node root, string query, int count, out int total, CancellationToken stop = default)
    {
        total = 0;
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var heap = new PriorityQueue<Node, long>();
        if (words.Length == 0) return [];
        var stack = new Stack<Node>();
        stack.Push(root);
        var seen = 0;
        while (stack.Count > 0)
        {
            if ((++seen & 1023) == 0) stop.ThrowIfCancellationRequested();
            foreach (var k in stack.Pop().Children ?? [])
            {
                if (k.IsFolder) stack.Push(k);
                if (!NameMatches(k.Name, words)) continue;
                total++;
                if (heap.Count < count) heap.Enqueue(k, k.Size);
                else if (heap.TryPeek(out _, out var least) && k.Size > least) heap.DequeueEnqueue(k, k.Size);
            }
        }
        var list = new List<Node>(heap.Count);
        while (heap.Count > 0) list.Add(heap.Dequeue());
        list.Reverse();
        return list;
    }

    public static List<Node> Biggest(Node root, int count, bool folders, bool filtered)
    {
        var heap = new PriorityQueue<Node, long>();
        void Offer(Node n)
        {
            var s = filtered ? n.Shown : n.Size;
            if (s <= 0) return;
            if (heap.Count < count) heap.Enqueue(n, s);
            else if (heap.TryPeek(out _, out var least) && s > least) heap.DequeueEnqueue(n, s);
        }
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            foreach (var k in n.Children ?? [])
            {
                if (k.IsFolder)
                {
                    if (folders) Offer(k);
                    stack.Push(k);
                }
                else if (!folders) Offer(k);
            }
        }
        var list = new List<Node>(heap.Count);
        while (heap.Count > 0) list.Add(heap.Dequeue());
        list.Reverse();
        return list;
    }

    /// <summary>Calls <paramref name="file"/> for every file under <paramref name="root"/>.</summary>
    public static void Walk(Node root, Action<Node> file)
    {
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (!n.IsFolder) { file(n); continue; }
            foreach (var k in n.Children ?? []) stack.Push(k);
        }
    }
}
