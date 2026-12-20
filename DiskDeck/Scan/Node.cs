using System.IO;

namespace DiskDeck.Scan;

/// <summary>
/// One file or folder of a scan. Kept small (a drive can hold millions): folders hold their children in an array that is only
/// ever swapped whole (a scan thread can be filling the tree while the window reads it). <see cref="Size"/> and
/// <see cref="Files"/> of a folder are its whole subtree's.
/// </summary>
internal sealed class Node
{
    public string Name;
    public Node? Parent;
    public Node[]? Children;      // folders only (null until listed)
    public long Size;
    public long Shown;            // the size the filter lets through (when one is on)
    public long Modified;         // FILETIME (UTC)
    public int Files;             // files in the subtree (1 for a file)
    public int Folders;           // folders in the subtree (not counting itself)
    public short Type;            // index into Types (files only)
    public NodeFlags Flags;

    public Node(string name, Node? parent, bool folder)
    {
        Name = name;
        Parent = parent;
        if (folder) { Flags = NodeFlags.Folder; Children = []; }
        else Files = 1;
    }

    public bool IsFolder => (Flags & NodeFlags.Folder) != 0;

    /// <summary>The full path (the root's name is its path).</summary>
    public string Path
    {
        get
        {
            if (Parent is null) return Name;
            var parts = new List<string>();
            for (var n = this; n.Parent is not null; n = n.Parent) parts.Add(n.Name);
            parts.Reverse();
            return System.IO.Path.Combine([Root.Name, .. parts]);
        }
    }

    public Node Root
    {
        get
        {
            var n = this;
            while (n.Parent is not null) n = n.Parent;
            return n;
        }
    }

    public bool IsInside(Node other)
    {
        for (var n = this; n is not null; n = n.Parent) if (n == other) return true;
        return false;
    }

    public Node? Child(string name)
    {
        var kids = Children;
        if (kids is null) return null;
        foreach (var k in kids) if (string.Equals(k.Name, name, StringComparison.OrdinalIgnoreCase)) return k;
        return null;
    }

    /// <summary>The node at <paramref name="path"/> under this root, or null.</summary>
    public Node? Find(string path)
    {
        var root = Name.TrimEnd('\\', '/');
        var p = path.TrimEnd('\\', '/');
        if (string.Equals(p, root, StringComparison.OrdinalIgnoreCase)) return this;
        if (!p.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) return null;
        var node = this;
        foreach (var part in p[(root.Length + 1)..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            node = node.Child(part);
            if (node is null) return null;
        }
        return node;
    }

    /// <summary>Adds <paramref name="bytes"/>, <paramref name="files"/> and <paramref name="folders"/> to this folder and every one above it.</summary>
    public void AddUp(long bytes, int files, int folders)
    {
        for (var n = this; n is not null; n = n.Parent)
        {
            Interlocked.Add(ref n.Size, bytes);
            if (files != 0) Interlocked.Add(ref n.Files, files);
            if (folders != 0) Interlocked.Add(ref n.Folders, folders);
        }
    }

    /// <summary>Sums sizes and counts bottom-up (after a scan that set only the files' sizes).</summary>
    public static void Total(Node root)
    {
        // post-order without recursion (paths can be deep)
        var stack = new Stack<(Node Node, bool Done)>();
        stack.Push((root, false));
        while (stack.Count > 0)
        {
            var (n, done) = stack.Pop();
            if (!n.IsFolder) continue;
            if (!done)
            {
                stack.Push((n, true));
                foreach (var k in n.Children!) if (k.IsFolder) stack.Push((k, false));
                continue;
            }
            long size = 0;
            int files = 0, folders = 0;
            foreach (var k in n.Children!)
            {
                size += k.Size;
                files += k.Files;
                if (k.IsFolder) folders += k.Folders + 1;
            }
            n.Size = size;
            n.Files = files;
            n.Folders = folders;
        }
    }

    public override string ToString() => Name;
}

[Flags]
internal enum NodeFlags : byte
{
    None = 0,
    Folder = 1,
    Denied = 2,       // couldn't be listed
    Reparse = 4,      // a junction / link (not followed)
    Online = 8,       // an online-only cloud file (OneDrive, Phone Link...): not on this drive, counted as 0
    Free = 16,        // the drive's free space block (not in the tree)
}

/// <summary>A finished (or running) scan: its root and what it took.</summary>
internal sealed class ScanResult
{
    public required Node Root { get; init; }
    public required string Method { get; init; }   // "fast" (file table) or "normal"
    public TimeSpan Took { get; set; }
    public DateTime When { get; init; } = DateTime.Now;
    public long DriveTotal { get; set; }
    public long DriveFree { get; set; }
    public bool Done { get; set; }
}

/// <summary>What a scan has got through so far (read from the window while the scan runs).</summary>
internal sealed class ScanProgress
{
    public long Items;
    public double Fraction = -1;   // -1 = unknown
    public volatile string Phase = "Scanning";
}
