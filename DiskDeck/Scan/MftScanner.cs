using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DiskDeck.Scan;

/// <summary>
/// The fast scan: reads an NTFS drive's file table ($MFT) straight off the volume instead of asking Windows folder by folder, so a
/// whole drive takes seconds. Needs admin rights (opening \\.\C: for reading). Gives the same tree as <see cref="FolderScanner"/>:
/// one node per file record (a hard-linked file counts once), the unnamed data stream's size.
/// </summary>
internal static class MftScanner
{
    public static bool IsAdmin { get; } = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    /// <summary>True when <paramref name="path"/> is on a local NTFS drive and DiskDeck runs as admin.</summary>
    public static bool CanUse(string path)
    {
        if (!IsAdmin) return false;
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (root is null || root.Length != 3 || root[1] != ':') return false;
            var d = new DriveInfo(root);
            return d.IsReady && d.DriveFormat == "NTFS" && d.DriveType is DriveType.Fixed or DriveType.Removable;
        }
        catch { return false; }
    }

    private const int Root = 5;   // the root folder's record number

    public static Node Scan(string path, ScanProgress progress, CancellationToken ct)
    {
        path = Path.GetFullPath(path);
        var driveRoot = Path.GetPathRoot(path)!;   // "C:\"
        using var volume = CreateFileW(@"\\.\" + driveRoot[..2], 0x80000000 /* GENERIC_READ */, 3 /* share read|write */, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero);
        if (volume.IsInvalid) throw new IOException($"The drive couldn't be opened for reading (error {Marshal.GetLastWin32Error()}).");

        // ---- the boot sector ----
        var boot = new byte[4096];
        ReadExact(volume, boot, 0);
        if (Encoding.ASCII.GetString(boot, 3, 4) != "NTFS") throw new IOException("Not an NTFS drive.");
        int bytesPerSector = BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(0x0B));
        int spc = boot[0x0D];
        if (spc > 0x80) spc = 1 << (256 - spc);
        long cluster = (long)bytesPerSector * spc;
        var mftLcn = BinaryPrimitives.ReadInt64LittleEndian(boot.AsSpan(0x30));
        var cpr = (sbyte)boot[0x40];
        int recordSize = cpr > 0 ? (int)(cpr * cluster) : 1 << -cpr;
        if (bytesPerSector < 512 || recordSize < 512 || recordSize > 65536 || cluster <= 0) throw new IOException("Unexpected NTFS layout.");

        // ---- $MFT's own record: where the table lies on the drive ----
        var first = new byte[Math.Max(recordSize, bytesPerSector)];
        ReadExact(volume, first, mftLcn * cluster);
        if (!Fixup(first.AsSpan(0, recordSize))) throw new IOException("$MFT's record is damaged.");
        var (runs, mftBytes) = DataRuns(first.AsSpan(0, recordSize));
        if (runs.Count == 0 || mftBytes <= 0) throw new IOException("$MFT's location couldn't be read.");
        var count = (int)Math.Min(mftBytes / recordSize, int.MaxValue - 1);

        var parent = new int[count];
        var names = new string?[count];
        var prio = new byte[count];
        var size = new long[count];
        var modified = new long[count];
        var state = new byte[count];   // 1 = in use, 2 = folder, 4 = online-only (cloud placeholder)

        // ---- read the table in big pieces (the next piece reads while this one is parsed) ----
        const int chunkRecords = 4096;
        var chunkBytes = chunkRecords * recordSize;
        var bufA = new byte[chunkBytes];
        var bufB = new byte[chunkBytes];
        long total = (long)count * recordSize;
        int Fill(byte[] buf, long vStart)
        {
            var len = (int)Math.Min(buf.Length, total - vStart);
            ReadVirtual(volume, runs, cluster, vStart, buf.AsSpan(0, len));
            return len;
        }

        progress.Phase = "Reading the file table";
        var pool = new NamePool();
        long v = 0;
        var pending = Task.Run(() => Fill(bufA, 0));
        var current = bufA;
        while (v < total)
        {
            ct.ThrowIfCancellationRequested();
            var len = pending.GetAwaiter().GetResult();
            var next = current == bufA ? bufB : bufA;
            var nextStart = v + len;
            pending = nextStart < total ? Task.Run(() => Fill(next, nextStart)) : Task.FromResult(0);

            var firstRecord = (int)(v / recordSize);
            for (var r = 0; r < len / recordSize; r++)
                Parse(current.AsSpan(r * recordSize, recordSize), firstRecord + r, parent, names, prio, size, modified, state, count, pool);
            v = nextStart;
            current = next;
            progress.Fraction = (double)v / total * 0.85;
            progress.Items = firstRecord + len / recordSize;
        }

        // ---- the tree ----
        progress.Phase = "Building the tree";
        ct.ThrowIfCancellationRequested();
        bool Usable(int i) => i != Root && (state[i] & 1) != 0 && names[i] is not null
                              && (uint)parent[i] < (uint)count && (state[parent[i]] & 3) == 3;
        var kids = new int[count];
        for (var i = 0; i < count; i++) if (Usable(i)) kids[parent[i]]++;
        var nodes = new Node?[count];
        var root = new Node(driveRoot, null, folder: true) { Modified = modified[Root] };
        nodes[Root] = root;
        for (var i = 0; i < count; i++)
        {
            if (i == Root || !Usable(i)) continue;
            var folder = (state[i] & 2) != 0;
            var n = new Node(names[i]!, null, folder) { Modified = modified[i] };
            if (!folder)
            {
                n.Type = Types.Of(n.Name);
                if ((state[i] & 4) != 0) n.Flags |= NodeFlags.Online;   // not on this drive
                else n.Size = size[i];
            }
            nodes[i] = n;
        }
        for (var i = 0; i < count; i++)
            if (nodes[i] is { IsFolder: true } f) f.Children = kids[i] == 0 ? [] : new Node[kids[i]];
        var filled = new int[count];
        for (var i = 0; i < count; i++)
        {
            if (i == Root || nodes[i] is not { } n) continue;
            var p = nodes[parent[i]];
            if (p?.Children is null) continue;
            n.Parent = p;
            p.Children[filled[parent[i]]++] = n;
        }
        Node.Total(root);
        progress.Fraction = 1;
        progress.Items = root.Files + root.Folders;

        if (path.Length <= 3) return root;
        // a folder on the drive: its part of the tree, as a root of its own
        var sub = root.Find(path) ?? throw new DirectoryNotFoundException(path);
        sub.Parent = null;
        sub.Name = path.TrimEnd('\\');
        return sub;
    }

    private static void Parse(Span<byte> rec, int index, int[] parent, string?[] names, byte[] prio, long[] size, long[] modified, byte[] state, int count, NamePool pool)
    {
        if (rec[0] != (byte)'F' || rec[1] != (byte)'I' || rec[2] != (byte)'L' || rec[3] != (byte)'E') return;
        if (!Fixup(rec)) return;
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(rec[0x16..]);
        if ((flags & 1) == 0) return;
        var baseRef = (long)(BinaryPrimitives.ReadUInt64LittleEndian(rec[0x20..]) & 0xFFFFFFFFFFFF);
        var target = baseRef == 0 ? index : (int)baseRef;
        if ((uint)target >= (uint)count) return;
        if (baseRef == 0) state[target] |= (byte)(1 | ((flags & 2) != 0 ? 2 : 0));

        int at = BinaryPrimitives.ReadUInt16LittleEndian(rec[0x14..]);
        while (at + 16 <= rec.Length)
        {
            var type = BinaryPrimitives.ReadUInt32LittleEndian(rec[at..]);
            if (type == 0xFFFFFFFF) break;
            var len = (int)BinaryPrimitives.ReadUInt32LittleEndian(rec[(at + 4)..]);
            if (len < 16 || at + len > rec.Length) break;
            var a = rec.Slice(at, len);
            var resident = a[8] == 0;
            var nameLen = a[9];
            switch (type)
            {
                case 0x10 when resident:   // $STANDARD_INFORMATION
                {
                    int vo = BinaryPrimitives.ReadUInt16LittleEndian(a[0x14..]);
                    if (vo + 16 <= len) modified[target] = BinaryPrimitives.ReadInt64LittleEndian(a[(vo + 8)..]);
                    if (vo + 0x24 <= len && FolderScanner.IsOnline((FileAttributes)BinaryPrimitives.ReadUInt32LittleEndian(a[(vo + 0x20)..])))
                        state[target] |= 4;
                    break;
                }
                case 0x30 when resident:   // $FILE_NAME
                {
                    int vo = BinaryPrimitives.ReadUInt16LittleEndian(a[0x14..]);
                    if (vo + 0x42 > len) break;
                    var val = a[vo..];
                    var ns = val[0x41];
                    byte p = ns switch { 2 => 1, 0 => 2, _ => 3 };   // a DOS 8.3 name only if there's nothing better
                    if (p <= prio[target]) break;
                    int chars = val[0x40];
                    if (0x42 + chars * 2 > val.Length) break;
                    prio[target] = p;
                    parent[target] = (int)(BinaryPrimitives.ReadUInt64LittleEndian(val) & 0xFFFFFFFFFFFF);
                    names[target] = pool.Get(MemoryMarshal.Cast<byte, char>(val.Slice(0x42, chars * 2)));
                    break;
                }
                case 0x80 when nameLen == 0:   // the unnamed $DATA stream
                    if (resident) size[target] = BinaryPrimitives.ReadUInt32LittleEndian(a[0x10..]);
                    else if (len >= 0x38 && BinaryPrimitives.ReadInt64LittleEndian(a[0x10..]) == 0)   // the piece starting at VCN 0 holds the size
                        size[target] = BinaryPrimitives.ReadInt64LittleEndian(a[0x30..]);
                    break;
            }
            at += len;
        }
    }

    /// <summary>Puts back the last two bytes of every sector (NTFS's update sequence); false when the record is torn.</summary>
    internal static bool Fixup(Span<byte> rec)
    {
        int usaOffset = BinaryPrimitives.ReadUInt16LittleEndian(rec[4..]);
        int usaCount = BinaryPrimitives.ReadUInt16LittleEndian(rec[6..]);
        if (usaCount < 2 || usaOffset + usaCount * 2 > rec.Length) return false;
        var stride = rec.Length / (usaCount - 1);
        if (stride < 2) return false;
        var check = BinaryPrimitives.ReadUInt16LittleEndian(rec[usaOffset..]);
        for (var i = 1; i < usaCount; i++)
        {
            var end = i * stride - 2;
            if (BinaryPrimitives.ReadUInt16LittleEndian(rec[end..]) != check) return false;
            rec[end] = rec[usaOffset + i * 2];
            rec[end + 1] = rec[usaOffset + i * 2 + 1];
        }
        return true;
    }

    internal readonly record struct Run(long Vcn, long Lcn, long Clusters);   // Lcn -1 = sparse

    /// <summary>The unnamed $DATA attribute's runs and real size, from an (already fixed up) record.</summary>
    internal static (List<Run> Runs, long Size) DataRuns(ReadOnlySpan<byte> rec)
    {
        int at = BinaryPrimitives.ReadUInt16LittleEndian(rec[0x14..]);
        while (at + 16 <= rec.Length)
        {
            var type = BinaryPrimitives.ReadUInt32LittleEndian(rec[at..]);
            if (type == 0xFFFFFFFF) break;
            var len = (int)BinaryPrimitives.ReadUInt32LittleEndian(rec[(at + 4)..]);
            if (len < 16 || at + len > rec.Length) break;
            var a = rec.Slice(at, len);
            if (type == 0x80 && a[8] != 0 && a[9] == 0)
            {
                var real = BinaryPrimitives.ReadInt64LittleEndian(a[0x30..]);
                return (DecodeRuns(a[BinaryPrimitives.ReadUInt16LittleEndian(a[0x20..])..]), real);
            }
            at += len;
        }
        return ([], 0);
    }

    internal static List<Run> DecodeRuns(ReadOnlySpan<byte> p)
    {
        var runs = new List<Run>();
        long vcn = 0, lcn = 0;
        var i = 0;
        while (i < p.Length && p[i] != 0)
        {
            var h = p[i++];
            int lenSize = h & 0xF, offSize = h >> 4;
            if (lenSize == 0 || lenSize > 8 || offSize > 8 || i + lenSize + offSize > p.Length) break;
            long length = 0;
            for (var b = 0; b < lenSize; b++) length |= (long)p[i + b] << (8 * b);
            i += lenSize;
            if (offSize == 0) runs.Add(new Run(vcn, -1, length));
            else
            {
                long off = 0;
                for (var b = 0; b < offSize; b++) off |= (long)p[i + b] << (8 * b);
                if ((p[i + offSize - 1] & 0x80) != 0) off |= -1L << (8 * offSize);   // signed
                i += offSize;
                lcn += off;
                runs.Add(new Run(vcn, lcn, length));
            }
            vcn += length;
        }
        return runs;
    }

    /// <summary>Reads bytes <paramref name="vStart"/>… of the table (an offset into $MFT itself) wherever its runs lie.</summary>
    private static void ReadVirtual(SafeFileHandle volume, List<Run> runs, long cluster, long vStart, Span<byte> into)
    {
        var done = 0;
        while (done < into.Length)
        {
            var pos = vStart + done;
            var vcn = pos / cluster;
            var run = runs.Find(r => vcn >= r.Vcn && vcn < r.Vcn + r.Clusters);
            if (run.Clusters == 0) throw new IOException("The file table ends early.");
            var runEnd = (run.Vcn + run.Clusters) * cluster;
            var take = (int)Math.Min(into.Length - done, runEnd - pos);
            if (run.Lcn < 0) into.Slice(done, take).Clear();
            else ReadExact(volume, into.Slice(done, take), run.Lcn * cluster + (pos - run.Vcn * cluster));
            done += take;
        }
    }

    private static void ReadExact(SafeFileHandle h, Span<byte> into, long offset)
    {
        var got = 0;
        while (got < into.Length)
        {
            var n = RandomAccess.Read(h, into[got..], offset + got);
            if (n <= 0) throw new EndOfStreamException();
            got += n;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
}
