using System.Windows;
using DiskDeck.Scan;

namespace DiskDeck.Treemap;

/// <summary>A laid-out block: its node, where it is, and (for a folder big enough to open up) its children's blocks.</summary>
internal sealed class Tile
{
    public required Node Node;
    public Rect Bounds;
    public Rect Inner;          // where the children go (below the folder's name strip)
    public bool Header;         // the folder's name strip is drawn
    public Tile[]? Kids;
    public Rect Rest;           // where the many too-small blocks went together (empty when none)
    public int Depth;
}

/// <summary>
/// The squarified treemap (Bruls, Huizing, van Wijk): children sorted by size go into rows along the shorter side, a row ending
/// when the next block would make the row's worst aspect ratio worse. Pure, so it's tested on its own.
/// </summary>
internal static class Squarify
{
    /// <summary>Places <paramref name="sizes"/> (largest first, all &gt; 0) in <paramref name="area"/>; the rectangles come back in the same order.</summary>
    public static Rect[] Place(IReadOnlyList<double> sizes, Rect area)
    {
        var result = new Rect[sizes.Count];
        if (sizes.Count == 0 || area.Width <= 0 || area.Height <= 0) return result;
        double total = 0;
        foreach (var s in sizes) total += s;
        if (total <= 0) return result;
        var scale = area.Width * area.Height / total;

        var i = 0;
        var free = area;
        var left = total * scale;
        while (i < sizes.Count)
        {
            var side = Math.Min(free.Width, free.Height);
            // grow the row while it gets squarer
            var start = i;
            double rowSum = 0, rowMin = double.MaxValue, rowMax = 0;
            var best = double.MaxValue;
            while (i < sizes.Count)
            {
                var a = sizes[i] * scale;
                var sum = rowSum + a;
                var min = Math.Min(rowMin, a);
                var max = Math.Max(rowMax, a);
                var worst = Worst(sum, min, max, side);
                if (i > start && worst > best) break;
                best = worst;
                rowSum = sum;
                rowMin = min;
                rowMax = max;
                i++;
            }

            // lay the row along the shorter side
            var thick = left > 0 ? rowSum / side : 0;
            if (i >= sizes.Count) thick = free.Width <= free.Height ? free.Height : free.Width;   // the last row fills what's left
            if (free.Width >= free.Height)
            {
                // a column on the left
                var w = Math.Min(thick, free.Width);
                var y = free.Top;
                for (var k = start; k < i; k++)
                {
                    var h = rowSum > 0 ? sizes[k] * scale / rowSum * free.Height : 0;
                    if (k == i - 1) h = free.Bottom - y;
                    result[k] = new Rect(free.Left, y, w, Math.Max(0, h));
                    y += h;
                }
                free = new Rect(free.Left + w, free.Top, Math.Max(0, free.Width - w), free.Height);
            }
            else
            {
                // a row on top
                var h = Math.Min(thick, free.Height);
                var x = free.Left;
                for (var k = start; k < i; k++)
                {
                    var w = rowSum > 0 ? sizes[k] * scale / rowSum * free.Width : 0;
                    if (k == i - 1) w = free.Right - x;
                    result[k] = new Rect(x, free.Top, Math.Max(0, w), h);
                    x += w;
                }
                free = new Rect(free.Left, free.Top + h, free.Width, Math.Max(0, free.Height - h));
            }
            left -= rowSum;
        }
        return result;
    }

    private static double Worst(double sum, double min, double max, double side)
    {
        if (sum <= 0 || min <= 0) return double.MaxValue;
        var s2 = side * side;
        var sum2 = sum * sum;
        return Math.Max(s2 * max / sum2, sum2 / (s2 * min));
    }
}

/// <summary>Builds the tiles of a whole view: folders open up while there's room for their name strip and contents.</summary>
internal static class TreeLayout
{
    public const double HeaderHeight = 18;
    public const double Pad = 2;
    public const double MinTile = 3;        // smaller blocks aren't made (their folder is drawn solid instead)
    public const double MinOpen = 30;       // a folder smaller than this (either side) is drawn as one block

    /// <summary>The blocks' order of the last picture (<see cref="Last"/>, null = sort by size) and of this one (<see cref="Next"/>).</summary>
    public sealed class Order(Dictionary<Node, int>? last)
    {
        public readonly Dictionary<Node, int>? Last = last;
        public readonly Dictionary<Node, int> Next = [];
    }

    /// <param name="extra">a block laid out next to the root's own children (the drive's free space)</param>
    public static Tile Build(Node root, Rect area, bool filtered, Order? order = null, int maxDepth = 64, Node? extra = null)
    {
        var tile = new Tile { Node = root, Bounds = area, Depth = 0 };
        Open(tile, filtered, maxDepth, true, order, extra);
        return tile;
    }

    /// <summary>
    /// Keeps the blocks where the last picture had them (so a filling map grows in place instead of jumping about): the last
    /// order first, new blocks after it by size, and a block moves up only past ones it has clearly outgrown (1.5 times).
    /// </summary>
    internal static void Stabilize(List<(Node Node, long Size)> list, Dictionary<Node, int> last)
    {
        list.Sort((x, y) =>
        {
            var rx = last.TryGetValue(x.Node, out var a) ? a : int.MaxValue;
            var ry = last.TryGetValue(y.Node, out var b) ? b : int.MaxValue;
            return rx != ry ? rx.CompareTo(ry) : y.Size.CompareTo(x.Size);
        });
        for (var i = 1; i < list.Count; i++)
            for (var j = i; j > 0 && list[j].Size > list[j - 1].Size * 1.5; j--)
                (list[j], list[j - 1]) = (list[j - 1], list[j]);
    }

    private static long SizeOf(Node n, bool filtered) => filtered ? Volatile.Read(ref n.Shown) : Volatile.Read(ref n.Size);

    private static void Open(Tile tile, bool filtered, int maxDepth, bool isRoot, Order? order, Node? extra = null)
    {
        var n = tile.Node;
        var b = tile.Bounds;
        if (!n.IsFolder || tile.Depth >= maxDepth) return;
        if (!isRoot && (b.Width < MinOpen || b.Height < MinOpen)) return;
        var kids = n.Children;
        if (kids is null || kids.Length == 0) return;

        tile.Header = isRoot || b.Height >= HeaderHeight + 12;
        var top = tile.Header ? HeaderHeight : Pad;
        var inner = new Rect(b.Left + Pad, b.Top + top, Math.Max(0, b.Width - Pad * 2), Math.Max(0, b.Height - top - Pad));
        if (isRoot) inner = new Rect(b.Left, b.Top + HeaderHeight, b.Width, Math.Max(0, b.Height - HeaderHeight));
        tile.Inner = inner;
        if (inner.Width < MinTile || inner.Height < MinTile) return;

        // a stable copy of the sizes (a running scan keeps changing them), largest first, empty ones left out
        var list = new List<(Node Node, long Size)>(kids.Length);
        foreach (var k in kids)
        {
            var s = SizeOf(k, filtered);
            if (s > 0) list.Add((k, s));
        }
        if (extra is { Size: > 0 }) list.Add((extra, extra.Size));
        if (list.Count == 0) return;
        list.Sort((x, y) => y.Size.CompareTo(x.Size));
        if (order?.Last is { Count: > 0 } last) Stabilize(list, last);

        // blocks that would come out tinier than a few pixels are left out together (the folder's own color shows there)
        var parentSize = 0.0;
        foreach (var x in list) parentSize += x.Size;
        var perPixel = parentSize / (inner.Width * inner.Height);
        var cut = list.Count;
        var minBytes = perPixel * MinTile * MinTile;
        while (cut > 1 && list[cut - 1].Size < minBytes) cut--;
        var sizes = new double[cut];
        for (var i = 0; i < cut; i++) sizes[i] = list[i].Size;
        // the tiny rest still takes its share of the space, as an empty gap at the end
        double rest = 0;
        for (var i = cut; i < list.Count; i++) rest += list[i].Size;
        var all = rest > 0 ? [.. sizes, rest] : sizes;

        var rects = Squarify.Place(all, inner);
        if (rest > 0) tile.Rest = rects[^1];
        var tiles = new Tile[cut];
        for (var i = 0; i < cut; i++)
        {
            var t = new Tile { Node = list[i].Node, Bounds = rects[i], Depth = tile.Depth + 1 };
            if (order is not null) order.Next[list[i].Node] = i;
            Open(t, filtered, maxDepth, false, order);
            tiles[i] = t;
        }
        tile.Kids = tiles;
    }

    /// <summary>The deepest tile under <paramref name="p"/>.</summary>
    public static Tile? Hit(Tile? root, Point p)
    {
        if (root is null || !root.Bounds.Contains(p)) return null;
        var t = root;
        while (t.Kids is { } kids)
        {
            Tile? next = null;
            foreach (var k in kids)
                if (k.Bounds.Contains(p)) { next = k; break; }
            if (next is null) break;
            t = next;
        }
        return t;
    }

    /// <summary>The tile of <paramref name="node"/>, if it's drawn.</summary>
    public static Tile? Find(Tile? root, Node node)
    {
        if (root is null) return null;
        if (root.Node == node) return root;
        if (!node.IsInside(root.Node)) return null;
        var t = root;
        while (t.Kids is { } kids)
        {
            Tile? next = null;
            foreach (var k in kids)
            {
                if (k.Node == node) return k;
                if (node.IsInside(k.Node)) { next = k; break; }
            }
            if (next is null) return null;
            t = next;
        }
        return null;
    }
}
