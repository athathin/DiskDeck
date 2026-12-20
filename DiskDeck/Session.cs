using System.Diagnostics;
using DiskDeck.Scan;

namespace DiskDeck;

/// <summary>One tab: a scan and everything the window shows of it. Background tabs keep scanning and following changes.</summary>
internal sealed class Session
{
    public ScanResult? Scan;
    public Node? View;
    public CancellationTokenSource? ScanStop;
    public ScanProgress? Progress;
    public readonly Stopwatch Clock = new();
    public readonly Stack<Node> History = new(), Ahead = new();
    public LiveWatch? Live;
    public bool LiveOverflow;
    public int LivePending;
    public long LiveBytes;
    public string? PendingView;
    public Filter Filter = Filter.None;
    public string FilterText = "";
    public int FilterSize, FilterAge;
    public Comparison? Compare;
    public List<Node[]>? Dupes;
    public Node? DupesRoot;
    public CancellationTokenSource? DupesStop;
    public Node? Selected;

    public string Title => Scan?.Root.Name.TrimEnd('\\') is { } p ? (System.IO.Path.GetFileName(p) is { Length: > 0 } n ? n : p) : "Drives";

    /// <summary>Stops everything this tab has running.</summary>
    public void Close()
    {
        ScanStop?.Cancel();
        DupesStop?.Cancel();
        Live?.Dispose();
        Live = null;
    }
}
