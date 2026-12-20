using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DeckUpdates;
using DiskDeck.Scan;
using DiskDeck.Services;

namespace DiskDeck.Treemap;

/// <summary>
/// The treemap: every folder a framed block with its name strip, every file a shaded block colored by its kind. Drawn into two
/// visuals: the blocks (redrawn when the layout changes) and a light overlay on top (hover, selection, the tip by the mouse),
/// so moving the mouse never redraws the blocks.
/// </summary>
internal sealed class TreemapView : FrameworkElement
{
    // the blocks: two cached layers, the new frame fades in over the old one (the graphics card blends them; nothing is redrawn)
    private Layer _back = new(), _front = new();
    private readonly DrawingVisual _overlay = new();
    private Tile? _layout;
    private Node? _root;
    private Node? _hover, _selected;
    private Point _mouse;
    private bool _dirty = true;
    private Size _laidOutAt;

    public event Action<Node?>? HoverChanged;
    public event Action<Node?>? SelectionChanged;
    public event Action<Node>? ZoomTo;
    public event Action? ZoomOut;
    public event Action<Node>? MenuAsked;
    public event Action? BackAsked;

    public TreemapView()
    {
        AddVisualChild(_back);
        AddVisualChild(_front);
        AddVisualChild(_overlay);
        ClipToBounds = true;
        Focusable = true;
        FocusVisualStyle = null;
        SnapsToDevicePixels = true;
        // follows the look while it's on screen
        Loaded += (_, _) => { Theme.Changed += OnTheme; OnTheme(); };
        Unloaded += (_, _) => Theme.Changed -= OnTheme;
        Palette.Build();
    }

    private void OnTheme()
    {
        Palette.Build();
        Redraw();
    }

    protected override int VisualChildrenCount => 3;
    protected override Visual GetVisualChild(int index) => index switch { 0 => _back, 1 => _front, _ => _overlay };

    protected override Size ArrangeOverride(Size size)
    {
        _back.Arrange(new Rect(size));
        _front.Arrange(new Rect(size));
        return size;
    }

    // ---------- what's shown ----------

    public Node? Root
    {
        get => _root;
        set
        {
            if (_root == value) return;
            // zooming fades quickly; a scan's first picture fades in gently
            var fade = value is null ? (TimeSpan?)null : _root is null ? ScanFade : QuickFade;
            _root = value;
            _hover = null;
            Redraw(fade, resort: true);
        }
    }

    public Node? Selected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            DrawOverlay();
            SelectionChanged?.Invoke(value);
        }
    }

    public Node? Hover => _hover;

    /// <summary>Sizes come from <see cref="Node.Shown"/> (a filter is on).</summary>
    /// <summary>The drive's free space, shown next to the root's blocks while the view is at its parent.</summary>
    public Node? Free { get; set; }

    public bool Filtered { get; set; }

    /// <summary>The type whose files stand out (others greyed); 0 = none. Or a kind, with <see cref="HighlightKind"/>.</summary>
    public short HighlightType { get; set; }
    public Kind? HighlightKind { get; set; }

    /// <summary>When set, files are painted by this instead of by their kind (compare mode).</summary>
    public Func<Node, Brush?>? Paint { get; set; }

    public bool Labels { get; set; } = true;
    public bool Shaded { get; set; } = true;

    /// <summary>Lays out and draws again (sizes or settings changed); <paramref name="fade"/> = how long the new frame takes to
    /// fade in over the old one (none for settings, a short one for moving around, a long one while a scan fills the map).</summary>
    /// <paramref name="resort"/>: sort the blocks by size again (otherwise they keep their places from the last picture).
    public void Redraw(TimeSpan? fade = null, bool resort = false)
    {
        _dirty = true;
        _fade = fade ?? TimeSpan.Zero;
        if (resort) _order = null;
        InvalidateVisual();
    }

    public static readonly TimeSpan QuickFade = TimeSpan.FromMilliseconds(160), ScanFade = TimeSpan.FromMilliseconds(400);
    private Dictionary<Node, int>? _order;
    private TimeSpan _fade;

    protected override void OnRender(DrawingContext dc)
    {
        // the background takes the mouse everywhere
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (_dirty || _laidOutAt != RenderSize) Build();
    }

    private void Build()
    {
        _dirty = false;
        _closedKind.Clear();
        var resized = _laidOutAt != RenderSize;
        _laidOutAt = RenderSize;
        var fade = resized ? TimeSpan.Zero : _fade;
        _fade = TimeSpan.Zero;
        var area = new Rect(0, 0, Math.Floor(RenderSize.Width), Math.Floor(RenderSize.Height));
        var order = new TreeLayout.Order(_order);
        var before = _layout;
        _layout = _root is null || area.Width < 10 || area.Height < 10 ? null : TreeLayout.Build(_root, area, Filtered, order, extra: !Filtered && Free is { } free && free.Parent == _root ? free : null);
        _order = order.Next;
        // when the big blocks moved a lot (a new big folder came in), a long fade would show both pictures: blink quickly instead
        // (measured over a scan of C:: steady growth moves 0–0.07, a big new folder 0.3–0.9)
        if (fade > QuickFade && Moved(before, _layout) > 0.15) fade = QuickFade;

        // a fade still running ends where it is going
        _front.BeginAnimation(OpacityProperty, null);
        _front.Opacity = 1;
        Layer target;
        if (fade > TimeSpan.Zero && _layout is not null)
        {
            // draw into the hidden layer and bring it to the top, see-through at first
            target = _back;
            RemoveVisualChild(_back);
            RemoveVisualChild(_overlay);
            AddVisualChild(_back);
            AddVisualChild(_overlay);
            (_back, _front) = (_front, target);
        }
        else
        {
            target = _front;
            _back.Clear();
        }
        using (var dc = target.Visual.RenderOpen())
        {
            if (_layout is not null)
            {
                _kinds = Types.KindTable();
                _dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                DrawTile(dc, _layout, true);
            }
        }
        target.Empty = _layout is null;
        if (fade > TimeSpan.Zero && _layout is not null)
        {
            var anim = new DoubleAnimation(0, 1, fade) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
            anim.Freeze();
            var under = _back;
            var clock = anim.CreateClock();
            clock.Completed += (_, _) =>
            {
                // the old frame is fully covered: let its cached picture go (memory)
                if (_back == under && _front.Opacity >= 1) under.Clear();
            };
            _front.ApplyAnimationClock(OpacityProperty, clock);
        }
        if (_hover is not null && TreeLayout.Find(_layout, _hover) is null) _hover = null;
        DrawOverlay();
    }

    /// <summary>How far the top blocks moved between two pictures of the same folder, as a share of the view's size (0 = not at all).</summary>
    private static double Moved(Tile? before, Tile? after)
    {
        if (before?.Kids is not { } old || after?.Kids is not { } now || before.Node != after.Node) return 0;
        var was = new Dictionary<Node, Rect>(old.Length);
        foreach (var t in old) was[t.Node] = t.Bounds;
        double moved = 0, area = after.Bounds.Width * after.Bounds.Height;
        if (area <= 0) return 0;
        var span = after.Bounds.Width + after.Bounds.Height;
        foreach (var t in now)
        {
            if (!was.TryGetValue(t.Node, out var r)) continue;
            var shift = Math.Abs(r.X - t.Bounds.X) + Math.Abs(r.Y - t.Bounds.Y) + Math.Abs(r.Width - t.Bounds.Width) + Math.Abs(r.Height - t.Bounds.Height);
            moved += shift / span * (t.Bounds.Width * t.Bounds.Height / area);   // big blocks count more
        }
        return moved;
    }

    private Kind[] _kinds = [];
    private double _dpi = 1;

    private void DrawTile(DrawingContext dc, Tile t, bool root)
    {
        var b = t.Bounds;
        if (b.Width < 1 || b.Height < 1) return;
        var n = t.Node;
        if (n.IsFolder)
        {
            var depthBrush = Palette.Folder[Math.Min(t.Depth, Palette.Folder.Length - 1)];
            if (!root) dc.DrawRoundedRectangle(depthBrush, null, Inset(b, 0.5), Radius(b), Radius(b));
            else dc.DrawRectangle(Palette.RootBack, null, b);
            if (t.Header && b.Width > 24)
            {
                var strip = new Rect(b.Left, b.Top, b.Width, TreeLayout.HeaderHeight);
                dc.PushClip(new RectangleGeometry(Inset(strip, 1)));
                Text(dc, $"{n.Name}", strip.Left + 6, strip.Top + 1.5, strip.Width - 12, Palette.FolderText, 11.5, FontWeights.SemiBold, sizeAfter: SizeOf(n));
                dc.Pop();
            }
            if (t.Kids is { } kids)
            {
                foreach (var k in kids) DrawTile(dc, k, false);
                if (t.Rest.Width >= 2 && t.Rest.Height >= 2) dc.DrawRectangle(Palette.Many, null, Inset(t.Rest, 0.5));
            }
            else if (!root)
            {
                // a closed folder: the color of what fills it, softer, and a thin frame
                var fill = ClosedBrush(n);
                if (fill is not null) dc.DrawRoundedRectangle(fill, Palette.ClosedPen, Inset(b, 0.5), Radius(b), Radius(b));
            }
            if (!root && t.Kids is null && t.Inner.Width <= 0 && b.Width > 40 && b.Height > 14)
            {
                // a closed folder: its name inside
                dc.PushClip(new RectangleGeometry(Inset(b, 1)));
                Text(dc, n.Name, b.Left + 5, b.Top + 2, b.Width - 10, Palette.FolderText, 11, FontWeights.SemiBold);
                if (b.Height > 30) Text(dc, Fmt.Size(SizeOf(n)), b.Left + 5, b.Top + 16, b.Width - 10, Palette.FolderMuted, 10.5, FontWeights.Normal);
                dc.Pop();
            }
            return;
        }

        if (n.Flags.HasFlag(NodeFlags.Free))
        {
            var fr = Inset(b, 0.5);
            dc.DrawRoundedRectangle(Palette.Free, Palette.FreePen, fr, 2.5, 2.5);
            if (b.Width > 46 && b.Height > 16)
            {
                dc.PushClip(new RectangleGeometry(fr));
                Text(dc, n.Name, b.Left + 4, b.Top + 2, b.Width - 8, Palette.FolderMuted, 11, FontWeights.SemiBold);
                if (b.Height > 30) Text(dc, Fmt.Size(n.Size), b.Left + 4, b.Top + 15, b.Width - 8, Palette.FolderMuted, 10.5, FontWeights.Normal);
                dc.Pop();
            }
            return;
        }

        var brush = FileBrush(n);
        var r = b.Width > 3 && b.Height > 3 ? Inset(b, 0.5) : b;
        if (r.Width > 6 && r.Height > 6) dc.DrawRoundedRectangle(brush, null, r, 2.5, 2.5);
        else dc.DrawRectangle(brush, null, r);
        if (Labels && b.Width > 46 && b.Height > 16)
        {
            dc.PushClip(new RectangleGeometry(r));
            Text(dc, n.Name, b.Left + 4, b.Top + 2, b.Width - 8, Palette.FileText, 11, FontWeights.Normal);
            if (b.Height > 30) Text(dc, Fmt.Size(SizeOf(n)), b.Left + 4, b.Top + 15, b.Width - 8, Palette.FileMuted, 10.5, FontWeights.Normal);
            dc.Pop();
        }
    }

    private readonly Dictionary<Node, Kind> _closedKind = [];

    /// <summary>A closed folder's fill: the kind of its biggest file (looked for in its first few thousand entries).</summary>
    private Brush? ClosedBrush(Node folder)
    {
        if (Paint is not null) return Paint(folder);   // compare mode: the folder's whole change
        if (!_closedKind.TryGetValue(folder, out var kind))
        {
            Node? biggest = null;
            var seen = 0;
            var stack = new Stack<Node>();
            stack.Push(folder);
            while (stack.Count > 0 && seen < 4000)
            {
                foreach (var k in stack.Pop().Children ?? [])
                {
                    seen++;
                    if (k.IsFolder) stack.Push(k);
                    else if (biggest is null || k.Size > biggest.Size) biggest = k;
                }
            }
            kind = biggest is null ? Kind.Other : biggest.Type < _kinds.Length ? _kinds[biggest.Type] : Kind.Other;
            if (_closedKind.Count > 20000) _closedKind.Clear();
            _closedKind[folder] = kind;
        }
        if (HighlightType != 0 || HighlightKind is { } hk && hk != kind) return Palette.Dim;
        return Palette.Closed[(int)kind];
    }

    private Brush FileBrush(Node n)
    {
        if (Paint is not null) return Paint(n) ?? Palette.Dim;
        var kind = n.Type < _kinds.Length ? _kinds[n.Type] : Kind.Other;
        if (HighlightType != 0 && n.Type != HighlightType) return Palette.Dim;
        if (HighlightKind is { } hk && kind != hk) return Palette.Dim;
        return Shaded ? Palette.Shade[(int)kind] : Palette.Flat[(int)kind];
    }

    private long SizeOf(Node n) => Filtered ? n.Shown : n.Size;

    private static Rect Inset(Rect r, double by) =>
        r.Width > by * 2 && r.Height > by * 2 ? new Rect(r.Left + by, r.Top + by, r.Width - by * 2, r.Height - by * 2) : r;

    private static double Radius(Rect r) => Math.Min(4, Math.Min(r.Width, r.Height) / 6);

    private static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface FaceBold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private void Text(DrawingContext dc, string text, double x, double y, double width, Brush brush, double size, FontWeight weight, long? sizeAfter = null)
    {
        if (width < 8) return;
        var face = weight == FontWeights.Normal ? Face : FaceBold;
        if (sizeAfter is { } s)
        {
            // "name   12.3 GB": the size stays whole, the name gets shortened first
            var sz = new FormattedText(Fmt.Size(s), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, size - 0.5, Palette.FolderMuted, _dpi);
            var nameWidth = width - sz.Width - 10;
            if (nameWidth > 20)
            {
                var name = Formatted(text, face, size, brush, nameWidth);
                dc.DrawText(name, new Point(x, y));
                dc.DrawText(sz, new Point(x + Math.Min(name.WidthIncludingTrailingWhitespace, nameWidth) + 8, y + 0.5));
                return;
            }
        }
        dc.DrawText(Formatted(text, face, size, brush, width), new Point(x, y));
    }

    private FormattedText Formatted(string text, Typeface face, double size, Brush brush, double width) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, brush, _dpi)
        {
            MaxTextWidth = Math.Max(1, width),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis
        };

    // ---------- the overlay ----------

    private void DrawOverlay()
    {
        using var dc = _overlay.RenderOpen();
        if (_layout is null) return;
        if (_selected is not null && TreeLayout.Find(_layout, _selected) is { } sel && sel != _layout)
        {
            var r = Inset(sel.Bounds, 1);
            dc.DrawRoundedRectangle(null, Palette.SelectPen, r, 3, 3);
        }
        else if (_selected is not null && _selected.IsInside(_layout.Node) && _selected != _layout.Node)
        {
            // too small to have a block of its own: outline the block it's inside
            var shown = Deepest(_selected);
            if (shown is not null && shown != _layout) dc.DrawRoundedRectangle(null, Palette.SelectPen, Inset(shown.Bounds, 1), 3, 3);
        }
        if (_hover is not null && TreeLayout.Find(_layout, _hover) is { } hov && hov != _layout)
        {
            dc.DrawRoundedRectangle(Palette.HoverFill, Palette.HoverPen, Inset(hov.Bounds, 0.75), 3, 3);
            Tip(dc, hov.Node);
        }
    }

    private Tile? Deepest(Node node)
    {
        var t = _layout;
        while (t?.Kids is { } kids)
        {
            var next = kids.FirstOrDefault(k => node.IsInside(k.Node));
            if (next is null) break;
            t = next;
        }
        return t;
    }

    private void Tip(DrawingContext dc, Node n)
    {
        var total = _root is null ? 0 : SizeOf(_root);
        var line1 = n.Name;
        var size = SizeOf(n);
        var line2 = $"{Fmt.Size(size)}  ·  {Fmt.Percent(total > 0 ? (double)size / total : 0)}"
                    + (n.IsFolder ? $"  ·  {Fmt.Count(n.Files)} files" : Types.Name(n.Type) is { Length: > 0 } ext ? $"  ·  .{ext}" : "");
        var a = Formatted(line1, FaceBold, 12.5, Palette.TipText, 420);
        var c = Formatted(line2, Face, 11.5, Palette.TipMuted, 420);
        var w = Math.Max(a.WidthIncludingTrailingWhitespace, c.WidthIncludingTrailingWhitespace) + 20;
        var h = 44.0;
        var x = _mouse.X + 16;
        var y = _mouse.Y + 18;
        if (x + w > RenderSize.Width - 4) x = _mouse.X - w - 10;
        if (y + h > RenderSize.Height - 4) y = _mouse.Y - h - 10;
        x = Math.Max(4, x);
        y = Math.Max(4, y);
        var box = new Rect(x, y, w, h);
        dc.DrawRoundedRectangle(Palette.TipBack, Palette.TipPen, box, 7, 7);
        dc.DrawText(a, new Point(x + 10, y + 6));
        dc.DrawText(c, new Point(x + 10, y + 24));
    }

    // ---------- the mouse ----------

    public Node? NodeAt(Point p) => TreeLayout.Hit(_layout, p)?.Node;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _mouse = e.GetPosition(this);
        var hit = TreeLayout.Hit(_layout, _mouse);
        var node = hit is null || hit == _layout ? null : hit.Node;
        if (node != _hover)
        {
            _hover = node;
            HoverChanged?.Invoke(node);
        }
        DrawOverlay();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover is null) return;
        _hover = null;
        HoverChanged?.Invoke(null);
        DrawOverlay();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        var p = e.GetPosition(this);
        var node = NodeAt(p);
        if (e.ClickCount == 2)
        {
            // a folder opens; a file opens the folder it's in
            var target = node is { IsFolder: true } ? node : node?.Parent;
            if (target is not null && target != _root && target.IsInside(_root!)) ZoomTo?.Invoke(target);
            e.Handled = true;
            return;
        }
        Selected = node == _root ? null : node;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        var node = NodeAt(e.GetPosition(this));
        if (node is null) return;
        Selected = node == _root ? null : node;
        MenuAsked?.Invoke(node);
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_root is null) return;
        if (e.Delta < 0) { ZoomOut?.Invoke(); e.Handled = true; return; }
        // one level deeper, towards the mouse
        var node = NodeAt(e.GetPosition(this));
        while (node is not null && node.Parent != _root) node = node.Parent;
        if (node is { IsFolder: true }) ZoomTo?.Invoke(node);
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ChangedButton == MouseButton.XButton1) { BackAsked?.Invoke(); e.Handled = true; }
    }
}

/// <summary>One picture of the blocks, kept as a bitmap by WPF (so blending or covering it never redraws its thousands of blocks).</summary>
internal sealed class Layer : FrameworkElement
{
    public readonly DrawingVisual Visual = new();
    public bool Empty = true;

    public Layer()
    {
        AddVisualChild(Visual);
        IsHitTestVisible = false;
        CacheMode = new BitmapCache { SnapsToDevicePixels = true };
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => Visual;

    public void Clear()
    {
        if (Empty) return;
        using (Visual.RenderOpen()) { }
        Empty = true;
    }
}

/// <summary>The treemap's colors, for the dark or the light look.</summary>
internal static class Palette
{
    public static Brush[] Shade = [], Flat = [], Folder = [], Closed = [];
    public static Brush Many = Brushes.Gray, Free = Brushes.Transparent;
    public static Pen FreePen = new(Brushes.Gray, 1);
    public static Pen ClosedPen = new();
    public static Brush RootBack = Brushes.Black, FolderText = Brushes.White, FolderMuted = Brushes.Gray, FileText = Brushes.White,
        FileMuted = Brushes.White, Dim = Brushes.Gray, HoverFill = Brushes.Transparent, TipBack = Brushes.Black, TipText = Brushes.White,
        TipMuted = Brushes.Gray;
    public static Pen SelectPen = new(), HoverPen = new(), TipPen = new();

    /// <summary>The color of each kind (indexed by <see cref="Kind"/>).</summary>
    public static readonly Color[] KindColors =
    [
        C("#9A8C78"),   // Other
        C("#E5576B"),   // Video
        C("#F0913A"),   // Audio
        C("#E9C46A"),   // Image
        C("#4EA8DE"),   // Document
        C("#A06CD5"),   // Archive
        C("#2EC4B6"),   // Code
        C("#5E7CE2"),   // Program
        C("#80B918"),   // GameData
        C("#7D8597"),   // System
        C("#D35CA6"),   // DiskImage
    ];

    public static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    public static Brush KindBrush(Kind k) => Flat.Length > (int)k ? Flat[(int)k] : Brushes.Gray;

    public static void Build()
    {
        var light = Theme.IsLight;
        Shade = KindColors.Select(c => Freeze(new LinearGradientBrush(Mix(c, Colors.White, light ? 0.30 : 0.22), Mix(c, Colors.Black, light ? 0.02 : 0.28), 90))).ToArray();
        Flat = KindColors.Select(c => Freeze(new SolidColorBrush(c))).ToArray();
        Folder = light
            ? new[] { "#E9ECF2", "#DCE1EA", "#CFD6E2", "#C4CCDA", "#B9C2D2", "#AFB9CA" }.Select(h => Freeze(new SolidColorBrush(C(h)))).ToArray()
            : new[] { "#1B1F27", "#262B36", "#2E3441", "#363D4C", "#3E4657", "#465062" }.Select(h => Freeze(new SolidColorBrush(C(h)))).ToArray();
        var closedBase = C(light ? "#DCE1EA" : "#262B36");
        Closed = KindColors.Select(c => Freeze(new LinearGradientBrush(Mix(c, closedBase, light ? 0.25 : 0.45), Mix(c, closedBase, light ? 0.4 : 0.62), 90))).ToArray();
        ClosedPen = Freeze(new Pen(new SolidColorBrush(light ? Color.FromArgb(70, 0, 0, 0) : Color.FromArgb(60, 255, 255, 255)), 1));
        // many tiny files together: fine diagonal stripes
        var many = new DrawingGroup();
        many.Children.Add(new GeometryDrawing(new SolidColorBrush(C(light ? "#C8CFDA" : "#323846")), null, new RectangleGeometry(new Rect(0, 0, 4, 4))));
        many.Children.Add(new GeometryDrawing(new SolidColorBrush(light ? Color.FromArgb(55, 0, 0, 0) : Color.FromArgb(45, 255, 255, 255)), null,
            Geometry.Parse("M0,4 L4,0 L4,1 L1,4 Z M0,0 L0,1 L1,0 Z")));
        Many = Freeze(new DrawingBrush(many)
        {
            TileMode = TileMode.Tile, Stretch = Stretch.None, Viewport = new Rect(0, 0, 4, 4), ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 4, 4), ViewboxUnits = BrushMappingMode.Absolute
        });
        // free space: wide faint stripes with a dashed edge, clearly not a file
        var free = new DrawingGroup();
        free.Children.Add(new GeometryDrawing(new SolidColorBrush(C(light ? "#EEF1F5" : "#1B1F26")), null, new RectangleGeometry(new Rect(0, 0, 12, 12))));
        free.Children.Add(new GeometryDrawing(new SolidColorBrush(light ? Color.FromArgb(28, 0, 0, 0) : Color.FromArgb(22, 255, 255, 255)), null,
            Geometry.Parse("M0,12 L12,0 L12,3 L3,12 Z M0,0 L0,3 L3,0 Z")));
        Free = Freeze(new DrawingBrush(free)
        {
            TileMode = TileMode.Tile, Stretch = Stretch.None, Viewport = new Rect(0, 0, 12, 12), ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 12, 12), ViewboxUnits = BrushMappingMode.Absolute
        });
        FreePen = Freeze(new Pen(new SolidColorBrush(light ? Color.FromArgb(90, 0, 0, 0) : Color.FromArgb(80, 255, 255, 255)), 1) { DashStyle = new DashStyle([3, 3], 0) });
        RootBack = Freeze(new SolidColorBrush(C(light ? "#F3F5F9" : "#15181E")));
        FolderText = Freeze(new SolidColorBrush(C(light ? "#1B2330" : "#E8ECF3")));
        FolderMuted = Freeze(new SolidColorBrush(C(light ? "#5A6478" : "#9AA4B5")));
        FileText = Freeze(new SolidColorBrush(light ? Color.FromArgb(235, 16, 21, 30) : Color.FromArgb(240, 255, 255, 255)));
        FileMuted = Freeze(new SolidColorBrush(light ? Color.FromArgb(175, 16, 21, 30) : Color.FromArgb(200, 255, 255, 255)));
        Dim = Freeze(new SolidColorBrush(C(light ? "#D3D8E0" : "#3A404C")));
        HoverFill = Freeze(new SolidColorBrush(Color.FromArgb(light ? (byte)30 : (byte)38, 255, 255, 255)));
        HoverPen = Freeze(new Pen(new SolidColorBrush(light ? Color.FromArgb(200, 20, 30, 50) : Color.FromArgb(220, 255, 255, 255)), 1.5));
        SelectPen = Freeze(new Pen(new SolidColorBrush(C("#3B8EF5")), 2.5));
        TipBack = Freeze(new SolidColorBrush(light ? Color.FromArgb(245, 255, 255, 255) : Color.FromArgb(245, 30, 34, 42)));
        TipPen = Freeze(new Pen(new SolidColorBrush(light ? C("#C9D0DB") : C("#3A4150")), 1));
        TipText = FolderText;
        TipMuted = FolderMuted;
    }

    public static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private static T Freeze<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }
}
