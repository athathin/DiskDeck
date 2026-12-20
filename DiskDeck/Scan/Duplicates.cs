using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace DiskDeck.Scan;

/// <summary>Files with the same contents: same size, then the same first 64 KB, then the same whole file.</summary>
internal static class Duplicates
{
    public const long Least = 1 << 20;
    private const int Head = 64 * 1024;

    /// <summary>Groups of identical files (biggest waste first). Windows' own folder is left out. Hard links count once.</summary>
    public static List<Node[]> Find(Node root, IProgress<string>? progress, CancellationToken stop)
    {
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var skip = root.Find(win);
        var bySize = new Dictionary<long, List<Node>>();
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            stop.ThrowIfCancellationRequested();
            var n = stack.Pop();
            foreach (var k in n.Children ?? [])
            {
                if (k.IsFolder) { if (k != skip && (k.Flags & NodeFlags.Reparse) == 0) stack.Push(k); continue; }
                if (k.Size < Least || (k.Flags & (NodeFlags.Online | NodeFlags.Free)) != 0) continue;
                if (!bySize.TryGetValue(k.Size, out var list)) bySize[k.Size] = list = [];
                list.Add(k);
            }
        }
        var candidates = bySize.Values.Where(l => l.Count > 1).ToList();
        var groups = new List<Node[]>();
        var buffer = new byte[1 << 20];
        int done = 0, all = candidates.Count;
        foreach (var same in candidates)
        {
            stop.ThrowIfCancellationRequested();
            progress?.Report($"Comparing files… {done++ * 100 / Math.Max(1, all)} %");
            // hard links: one file, several names
            var ids = new HashSet<(uint, ulong)>();
            var heads = new Dictionary<string, List<(Node Node, string Path)>>();
            foreach (var f in same)
            {
                var path = f.Path;
                var h = Hash(path, Head, buffer, ids, stop);
                if (h is null) continue;
                if (!heads.TryGetValue(h, out var l)) heads[h] = l = [];
                l.Add((f, path));
            }
            foreach (var l in heads.Values.Where(l => l.Count > 1))
            {
                if (same[0].Size <= Head) { groups.Add(l.Select(x => x.Node).ToArray()); continue; }
                var full = new Dictionary<string, List<Node>>();
                foreach (var (f, path) in l)
                {
                    var h = Hash(path, long.MaxValue, buffer, null, stop);
                    if (h is null) continue;
                    if (!full.TryGetValue(h, out var g)) full[h] = g = [];
                    g.Add(f);
                }
                groups.AddRange(full.Values.Where(g => g.Count > 1).Select(g => g.ToArray()));
            }
        }
        groups.Sort((a, b) => Waste(b).CompareTo(Waste(a)));
        return groups;
    }

    public static long Waste(Node[] g) => (g.Length - 1) * g[0].Size;

    private static string? Hash(string path, long limit, byte[] buffer, HashSet<(uint, ulong)>? ids, CancellationToken stop)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.SequentialScan);
            if (ids is not null && GetFileInformationByHandle(handle, out var info)
                && !ids.Add((info.VolumeSerial, (ulong)info.IndexHigh << 32 | info.IndexLow))) return null;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long at = 0;
            while (at < limit)
            {
                stop.ThrowIfCancellationRequested();
                var want = (int)Math.Min(buffer.Length, limit - at);
                var read = RandomAccess.Read(handle, buffer.AsSpan(0, want), at);
                if (read <= 0) break;
                hash.AppendData(buffer, 0, read);
                at += read;
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfo
    {
        public uint Attributes;
        public long Created, Accessed, Written;
        public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfo info);
}
