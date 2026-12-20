using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DiskDeck.Services;

/// <summary>Sends files to the Recycle Bin through the shell. Windows deletes for good, without a word, when the item can't go to
/// the bin (removable/network drive, bigger than the bin's size, bin set to delete at once) if confirmations are turned off, as
/// VB FileIO's OnlyErrorDialogs does: so <see cref="NoBin"/> is asked first and the shell is told to warn (FOF_WANTNUKEWARNING).</summary>
internal static class Recycle
{
    /// <summary>Why this item can't go to the Recycle Bin, or null when it can.</summary>
    public static string? NoBin(string path, long size)
    {
        var root = Path.GetPathRoot(path) ?? "";
        if (root.Length == 0 || root.StartsWith(@"\\")) return "Network locations have no Recycle Bin.";
        try
        {
            switch (new DriveInfo(root).DriveType)
            {
                case DriveType.Network: return "Network drives have no Recycle Bin.";
                case DriveType.Removable: return "Removable drives (USB sticks, memory cards) have no Recycle Bin.";
                case DriveType.CDRom: return "This drive has no Recycle Bin.";
            }
        }
        catch { }
        try
        {
            using var global = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket");
            var sb = new System.Text.StringBuilder(64);
            RegistryKey? vol = null;
            if (GetVolumeNameForVolumeMountPoint(root.EndsWith('\\') ? root : root + "\\", sb, sb.Capacity))
            {
                var name = sb.ToString();
                var i = name.IndexOf('{');
                if (i >= 0) vol = global?.OpenSubKey(@"Volume\" + name[i..].TrimEnd('\\'));
            }
            using (vol)
            {
                if (((vol?.GetValue("NukeOnDelete") ?? global?.GetValue("NukeOnDelete")) as int?) == 1)
                    return "The Recycle Bin on this drive is set to delete files at once.";
                if ((vol?.GetValue("MaxCapacity") ?? global?.GetValue("MaxCapacity")) is int mb && mb > 0 && size > mb * 1024L * 1024L)
                    return $"It's bigger than this drive's Recycle Bin ({Fmt.Size(mb * 1024L * 1024L)}), so Windows can't keep it there.";
            }
        }
        catch { }
        return null;
    }

    /// <summary>Recycles (or, with <paramref name="permanently"/>, deletes) one file or folder. Windows shows its progress and
    /// errors, and asks before deleting anything for good it couldn't recycle. False when cancelled or it failed.</summary>
    public static bool Delete(IntPtr owner, string path, bool permanently)
    {
        var op = new ShFileOp
        {
            hwnd = owner,
            wFunc = FO_DELETE,
            pFrom = path + "\0\0",
            fFlags = (ushort)(FOF_NOCONFIRMATION | (permanently ? 0 : FOF_ALLOWUNDO | FOF_WANTNUKEWARNING)),
        };
        return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted;
    }

    private const uint FO_DELETE = 3;
    private const int FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_WANTNUKEWARNING = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOp
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref ShFileOp op);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string mountPoint, System.Text.StringBuilder name, int size);
}
