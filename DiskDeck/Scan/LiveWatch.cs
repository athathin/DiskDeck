using System.Collections.Concurrent;
using System.IO;
using DiskDeck.Services;

namespace DiskDeck.Scan;

/// <summary>
/// Keeps a finished scan up to date: Windows tells about changes under its root, and every second or so the folders they
/// happened in are listed again (on a background thread); new folders get scanned. <see cref="Changed"/> fires after each batch.
/// </summary>
internal sealed class LiveWatch : IDisposable
{
    private readonly Node _root;
    private readonly FileSystemWatcher _watcher;
    private readonly ConcurrentDictionary<string, byte> _dirty = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer _timer;
    private readonly CancellationTokenSource _stop = new();
    private int _running, _waiting;

    private long _bytes;

    /// <summary>A batch of changes went into the tree (raised on a background thread, only when something really changed).</summary>
    public event Action? Changed;

    /// <summary>The bytes added, removed or resized since the last call.</summary>
    public long Take() => Interlocked.Exchange(ref _bytes, 0);

    /// <summary>Windows dropped changes (too many at once): the tree may be out of date until the next scan.</summary>
    public event Action? Overflowed;

    public LiveWatch(Node root)
    {
        _root = root;
        var path = root.Name.Length == 2 ? root.Name + "\\" : root.Name;
        _watcher = new FileSystemWatcher(path)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size,
            InternalBufferSize = 64 * 1024
        };
        _watcher.Created += (_, e) => Mark(e.FullPath);
        _watcher.Deleted += (_, e) => Mark(e.FullPath);
        _watcher.Changed += (_, e) => Mark(e.FullPath);
        _watcher.Renamed += (_, e) => { Mark(e.OldFullPath); Mark(e.FullPath); };
        _watcher.Error += (_, e) =>
        {
            if (e.GetException() is InternalBufferOverflowException) Overflowed?.Invoke();
            else Log.Write(e.GetException(), "Watch");
        };
        _timer = new Timer(_ => Flush());   // runs only after a change (see Mark)
        _watcher.EnableRaisingEvents = true;
    }

    private void Mark(string path)
    {
        var parent = Path.GetDirectoryName(path);
        if (parent is null) return;
        _dirty[parent] = 0;
        Wake();
    }

    /// <summary>The changes are looked at in a moment (once, however many come until then).</summary>
    private void Wake()
    {
        if (Interlocked.Exchange(ref _waiting, 1) == 1) return;
        try { _timer.Change(1200, Timeout.Infinite); }
        catch (ObjectDisposedException) { }
    }

    private void Flush()
    {
        Interlocked.Exchange(ref _waiting, 0);   // (before reading the changes: one that comes now wakes it again)
        if (_dirty.IsEmpty) return;
        if (Interlocked.Exchange(ref _running, 1) == 1) { Wake(); return; }   // the last batch is still busy: after it
        try
        {
            var folders = _dirty.Keys.ToList();
            foreach (var f in folders) _dirty.TryRemove(f, out _);
            // a folder's parent listed again covers the folder itself (when both changed), so only the top ones are done
            var done = new HashSet<Node>();
            var any = false;
            foreach (var path in folders.OrderBy(p => p.Length))
            {
                if (_stop.IsCancellationRequested) return;
                var node = Nearest(path);
                if (node is null || done.Contains(node)) continue;
                done.Add(node);
                try
                {
                    var bytes = Refresh(node, _stop.Token);
                    if (bytes == 0) continue;
                    any = true;
                    Interlocked.Add(ref _bytes, bytes);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            if (any) Changed?.Invoke();
        }
        catch (Exception e) { Log.Write(e, "Live update"); }
        finally { Interlocked.Exchange(ref _running, 0); }
    }

    /// <summary>The folder of <paramref name="path"/> in the tree, or the nearest one above it that's there.</summary>
    private Node? Nearest(string path)
    {
        var p = path;
        while (p is not null)
        {
            if (_root.Find(p) is { IsFolder: true } n) return n;
            p = Path.GetDirectoryName(p);
        }
        return null;
    }

    /// <summary>
    /// Lists <paramref name="folder"/> again (just its own entries): files come, go or change size; subfolders that are still there
    /// keep their contents, new ones are scanned. The totals up the chain follow. Returns the bytes that changed (added, removed
    /// or resized).
    /// </summary>
    public static long Refresh(Node folder, CancellationToken ct = default)
    {
        var path = folder.Path;
        if (!Directory.Exists(path))
        {
            var gone = folder.Size;
            Remove(folder);
            return Math.Max(1, gone);
        }
        long changed = 0;
        var old = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in folder.Children ?? []) old[k.Name] = k;
        var kids = new List<Node>();
        var fresh = new List<Node>();
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true, ReturnSpecialDirectories = false };
        foreach (var info in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
        {
            var isFolder = (info.Attributes & FileAttributes.Directory) != 0;
            if (old.TryGetValue(info.Name, out var had) && had.IsFolder == isFolder)
            {
                if (!isFolder && info is FileInfo fi)
                {
                    var online = FolderScanner.IsOnline(fi.Attributes);
                    var now = online ? 0 : fi.Length;
                    changed += Math.Abs(now - had.Size);
                    had.Size = now;
                    had.Flags = online ? had.Flags | NodeFlags.Online : had.Flags & ~NodeFlags.Online;
                    had.Modified = FolderScanner.Stamp(fi);
                }
                kids.Add(had);
                old.Remove(info.Name);
                continue;
            }
            var n = new Node(info.Name, folder, isFolder) { Modified = FolderScanner.Stamp(info) };
            if (isFolder)
            {
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0 && FolderScanner.IsLink(info.FullName)) n.Flags |= NodeFlags.Reparse;
                else fresh.Add(n);
            }
            else if (info is FileInfo f)
            {
                n.Type = Types.Of(n.Name);
                if (FolderScanner.IsOnline(f.Attributes)) n.Flags |= NodeFlags.Online;
                else n.Size = f.Length;
                changed += n.Size;
            }
            kids.Add(n);
        }

        foreach (var gone in old.Values) changed += gone.Size;   // (what's left in old is gone)
        long size = 0;
        int files = 0, folders = 0;
        foreach (var k in kids)
        {
            size += k.Size;
            files += k.Files;
            if (k.IsFolder) folders += k.Folders + 1;
        }
        var (ds, df, dd) = (size - folder.Size, files - folder.Files, folders - folder.Folders);
        folder.Children = [.. kids];
        folder.AddUp(ds, df, dd);
        foreach (var n in fresh)
        {
            ct.ThrowIfCancellationRequested();
            FolderScanner.Rescan(n, ct);
            changed += n.Size;
        }
        return changed;
    }

    /// <summary>Takes <paramref name="node"/> out of the tree (it was deleted).</summary>
    public static void Remove(Node node)
    {
        var parent = node.Parent;
        if (parent?.Children is not { } kids) return;
        parent.Children = kids.Where(k => k != node).ToArray();
        parent.AddUp(-node.Size, -node.Files, -(node.IsFolder ? node.Folders + 1 : 0));
    }

    public void Dispose()
    {
        _stop.Cancel();
        _watcher.EnableRaisingEvents = false;
        _watcher.Dispose();
        _timer.Dispose();
    }
}
