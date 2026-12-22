using System.Collections.Concurrent;
using System.IO;
using System.IO.Enumeration;

namespace DiskDeck.Scan;

/// <summary>
/// The normal scan: lists folder after folder on several threads (any drive, no admin rights needed). The tree is usable while it
/// fills: a folder's children appear all at once, and every size is added up the chain as soon as it's known.
/// Junctions and links aren't followed (their target is counted where it really is).
/// </summary>
internal static class FolderScanner
{
    private readonly record struct Entry(string Name, long Size, long Modified, bool Folder, bool Reparse, bool Online);

    /// <summary>An online-only cloud file (its data isn't on this drive).</summary>
    public static bool IsOnline(FileAttributes a) => ((int)a & (0x1000 /* offline */ | 0x400000 /* recall on data access */)) != 0;

    /// <summary>True for a junction or symbolic link (not followed: what it points to is counted where it really is). Other
    /// reparse folders (OneDrive, Phone Link and other cloud folders) are real folders and are scanned.</summary>
    public static bool IsLink(string path)
    {
        var h = FindFirstFileW(path.TrimEnd('\\'), out var data);
        if (h == -1) return true;
        FindClose(h);
        return data.Reserved0 is 0xA0000003 /* mount point / junction */ or 0xA000000C /* symlink */ or 0x8000001B /* app exec link */;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct FindData
    {
        public uint Attributes;
        public uint Created1, Created2, Accessed1, Accessed2, Written1, Written2;   // FILETIMEs: two 32-bit halves (no padding)
        public uint SizeHigh, SizeLow, Reserved0, Reserved1;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 14)] public string Short;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern nint FindFirstFileW(string name, out FindData data);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool FindClose(nint h);

    /// <summary>When it was changed; 0 for a damaged date (.NET can't hold one past the year 9999 and throws).</summary>
    private static long Stamp(ref FileSystemEntry x)
    {
        try { return x.LastWriteTimeUtc.ToFileTime(); }
        catch (ArgumentOutOfRangeException) { return 0; }
    }

    /// <inheritdoc cref="Stamp(ref FileSystemEntry)"/>
    public static long Stamp(FileSystemInfo x)
    {
        try { return x.LastWriteTimeUtc.ToFileTimeUtc(); }
        catch (ArgumentOutOfRangeException) { return 0; }
    }

    private static readonly EnumerationOptions Options = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
        BufferSize = 64 * 1024
    };

    /// <summary>Makes the root at once and fills it on background threads; the task ends when everything is listed.</summary>
    public static (Node Root, Task Done) Start(string path, ScanProgress progress, CancellationToken ct)
    {
        path = Path.GetFullPath(path);
        var name = path.Length <= 3 ? path : path.TrimEnd('\\');
        var root = new Node(name, null, folder: true);
        try { root.Modified = Directory.GetLastWriteTimeUtc(path).ToFileTimeUtc(); } catch { }
        return (root, Task.Run(() => Fill(root, path, progress, ct), ct));
    }

    /// <summary>Lists <paramref name="folder"/> (already in a tree) again from scratch, on this thread; used by live updates.</summary>
    public static void Rescan(Node folder, CancellationToken ct = default)
    {
        // take its old totals out of every folder above, then list it again (which adds the new ones up the chain)
        folder.Parent?.AddUp(-folder.Size, -folder.Files, -folder.Folders);
        folder.Size = 0;
        folder.Files = 0;
        folder.Folders = 0;
        folder.Children = [];
        folder.Flags &= ~NodeFlags.Denied;
        Fill(folder, folder.Path, new ScanProgress(), ct);
    }

    private static void Fill(Node root, string path, ScanProgress progress, CancellationToken ct)
    {
        var queue = new ConcurrentStack<(Node Node, string Path)>();
        queue.Push((root, path));
        var busy = 0;
        var workers = Math.Clamp(Environment.ProcessorCount, 2, 8);
        progress.Phase = "Scanning";

        void Work()
        {
            var pool = new NamePool();
            var spins = 0;
            while (!ct.IsCancellationRequested)
            {
                if (queue.TryPop(out var item))
                {
                    spins = 0;
                    Interlocked.Increment(ref busy);
                    try { List(item.Node, item.Path, queue, progress, pool); }
                    finally { Interlocked.Decrement(ref busy); }
                }
                else if (Volatile.Read(ref busy) == 0 && queue.IsEmpty) return;
                else if (++spins < 20) Thread.Yield();
                else Thread.Sleep(1);
            }
        }

        var threads = Enumerable.Range(0, workers).Select(_ => new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal }).ToList();
        foreach (var t in threads) t.Start();
        foreach (var t in threads) t.Join();
        ct.ThrowIfCancellationRequested();
        progress.Fraction = 1;
    }

    private static void List(Node folder, string path, ConcurrentStack<(Node, string)> queue, ScanProgress progress, NamePool pool)
    {
        var entries = new List<Entry>();
        try
        {
            var e = new FileSystemEnumerable<Entry>(path, (ref FileSystemEntry x) => new Entry(
                pool.Get(x.FileName), x.IsDirectory ? 0 : x.Length, Stamp(ref x), x.IsDirectory,
                (x.Attributes & FileAttributes.ReparsePoint) != 0, IsOnline(x.Attributes)), Options);
            foreach (var entry in e) entries.Add(entry);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            folder.Flags |= NodeFlags.Denied;
            if (entries.Count == 0) return;
        }

        var kids = new Node[entries.Count];
        long bytes = 0;
        int files = 0, folders = 0;
        for (var i = 0; i < entries.Count; i++)
        {
            var x = entries[i];
            var n = new Node(x.Name, folder, x.Folder) { Modified = x.Modified };
            if (x.Folder)
            {
                folders++;
                if (x.Reparse && IsLink(path.TrimEnd('\\') + "\\" + x.Name)) n.Flags |= NodeFlags.Reparse;
            }
            else
            {
                n.Size = x.Online ? 0 : x.Size;
                if (x.Online) n.Flags |= NodeFlags.Online;
                n.Type = Types.Of(x.Name);
                bytes += n.Size;
                files++;
            }
            kids[i] = n;
        }
        folder.Children = kids;
        folder.AddUp(bytes, files, 0);
        if (folders > 0) folder.AddUp(0, 0, folders);
        Interlocked.Add(ref progress.Items, entries.Count);

        var sep = path.EndsWith('\\') ? "" : "\\";
        foreach (var k in kids)
            if (k.IsFolder && (k.Flags & NodeFlags.Reparse) == 0) queue.Push((k, path + sep + k.Name));
    }
}
