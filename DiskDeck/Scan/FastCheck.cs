using System.Diagnostics;
using System.IO;
using System.Text;
using DiskDeck.Services;

namespace DiskDeck.Scan;

/// <summary>
/// "DiskDeck.exe --check-fast &lt;path&gt; &lt;report&gt;" (run as admin): scans the same place both ways and writes how the fast scan's
/// totals compare with the normal one's, and the folders that differ most. For checking the file-table reader.
/// </summary>
internal static class FastCheck
{
    public static void Run(string path, string report)
    {
        var sb = new StringBuilder();
        try
        {
            sb.AppendLine($"Path: {path}   admin: {MftScanner.IsAdmin}   can use fast: {MftScanner.CanUse(path)}");
            var clock = Stopwatch.StartNew();
            var fast = MftScanner.Scan(path, new ScanProgress(), CancellationToken.None);
            var fastTime = clock.Elapsed;
            clock.Restart();
            var (normal, done) = FolderScanner.Start(path, new ScanProgress(), CancellationToken.None);
            done.GetAwaiter().GetResult();
            var normalTime = clock.Elapsed;
            sb.AppendLine($"Fast:   {fast.Size,16:N0} bytes  {fast.Files,10:N0} files  {fast.Folders,9:N0} folders  {fastTime.TotalSeconds:0.00} s");
            sb.AppendLine($"Normal: {normal.Size,16:N0} bytes  {normal.Files,10:N0} files  {normal.Folders,9:N0} folders  {normalTime.TotalSeconds:0.00} s");
            sb.AppendLine();
            sb.AppendLine("Folders whose sizes differ most (fast - normal), not explained by one subfolder:");
            var diffs = new List<(string Path, long Fast, long Normal)>();
            void Walk(Node f, Node n)
            {
                var d = f.Size - n.Size;
                if (Math.Abs(d) < 1 << 20) return;
                var explained = false;
                foreach (var nk in n.Children ?? [])
                {
                    if (!nk.IsFolder) continue;
                    var fk = f.Child(nk.Name);
                    if (fk is null || !fk.IsFolder) continue;
                    if (Math.Abs(fk.Size - nk.Size) >= Math.Abs(d) * 0.7) explained = true;
                    Walk(fk, nk);
                }
                if (!explained) diffs.Add((n.Path, f.Size, n.Size));
            }
            Walk(fast, normal);
            foreach (var x in diffs.OrderByDescending(x => Math.Abs(x.Fast - x.Normal)).Take(40))
                sb.AppendLine($"  {Fmt.Delta(x.Fast - x.Normal),12}   fast {Fmt.Size(x.Fast),10}  normal {Fmt.Size(x.Normal),10}   {x.Path}");
        }
        catch (Exception e) { sb.AppendLine("FAILED: " + e); }
        File.WriteAllText(report, sb.ToString());
    }
}
