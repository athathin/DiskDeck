using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DiskDeck.Scan;
using DiskDeck.Services;
using DiskDeck.Treemap;

namespace DiskDeck;

/// <summary>The side panel: details of what's under the mouse, space by file type, the biggest files, changes since a snapshot.</summary>
internal sealed partial class MainWindow
{
    private readonly Border _panel = new();
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
    private readonly ScrollViewer _panelScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private Node? _detailsOf;
    private bool _biggestFolders;
    private string _biggestSort = "size";

    private static readonly (string Key, string Label, string Glyph)[] TabList =
        [("details", "Details", G.Info), ("types", "Types", G.Pie), ("biggest", "Biggest", G.List), ("changes", "Changes", G.History), ("search", "Search", G.Search), ("cleanup", "Clean up", G.Erase), ("dupes", "Duplicates", G.Copy)];

    private UIElement SidePanel()
    {
        var dock = new DockPanel();
        DockPanel.SetDock(_tabs, Dock.Top);
        dock.Children.Add(_tabs);
        dock.Children.Add(_panelScroll);
        _panel.Child = dock;
        _panel.Width = 350;
        _panel.Margin = new Thickness(0, 0, 10, 0);
        _panel.Padding = new Thickness(14, 12, 6, 12);
        _panel.CornerRadius = new CornerRadius(10);
        _panel.SetResourceReference(Border.BackgroundProperty, "Panel");
        _panel.Visibility = Store.Current.PanelOpen ? Visibility.Visible : Visibility.Collapsed;
        BuildTabs();
        return _panel;
    }

    private string Tab => Store.Current.PanelTab is "types" or "biggest" or "details" or "search" or "cleanup" or "dupes" || (Store.Current.PanelTab == "changes" && _compare is not null)
        ? Store.Current.PanelTab : "details";

    private void BuildTabs()
    {
        _tabs.Children.Clear();
        foreach (var (key, label, glyph) in TabList)
        {
            if (key == "changes" && _compare is null) continue;
            var on = Tab == key;
            var b = new Button
            {
                // only the open tab shows its name, so all of them fit
                Content = on ? Ui.IconText(glyph, label, Brushes.White, 12.5) : Ui.Glyph(glyph, 13, null),
                Padding = on ? new Thickness(10, 6, 11, 6) : new Thickness(9, 6, 9, 6),
                ToolTip = label,
                Margin = new Thickness(0, 0, 4, 0)
            };
            if (on) b.Style = Ui.S("AccentButton");
            else b.Background = Brushes.Transparent;
            b.Click += (_, _) => { Store.Update(x => x.PanelTab = key); RefreshPanel(); };
            Ui.AutomationName(b, label);
            _tabs.Children.Add(b);
        }
    }

    private void TogglePanel()
    {
        var open = _panel.Visibility != Visibility.Visible;
        Store.Update(x => x.PanelOpen = open);
        _panel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        ((TextBlock)_paneButton.Content).Text = open ? G.PaneOpen : G.PaneClose;
        if (open) RefreshPanel();
    }

    private DateTime _heavyAt;
    private DispatcherTimer? _heavyLater;

    /// <summary>Builds the panel's tab again (<paramref name="soft"/>: after a live change, keep the scroll position).</summary>
    private void RefreshPanel(bool soft = false, bool live = false)
    {
        if (_panel.Visibility != Visibility.Visible) { BuildTabs(); return; }
        // Types, Biggest and Changes go through every file: after live changes at most every 10 s (a later one is put off, not lost)
        var heavy = Tab is "types" or "biggest" or "changes";
        var wait = TimeSpan.FromSeconds(10) - (DateTime.Now - _heavyAt);
        if (live && heavy && wait > TimeSpan.Zero)
        {
            if (_heavyLater is null)
            {
                _heavyLater = new DispatcherTimer { Interval = wait };
                _heavyLater.Tick += (_, _) => { _heavyLater?.Stop(); _heavyLater = null; RefreshPanel(soft: true, live: true); };
                _heavyLater.Start();
            }
            return;
        }
        _heavyLater?.Stop();
        _heavyLater = null;
        if (heavy) _heavyAt = DateTime.Now;
        BuildTabs();
        var offset = _panelScroll.VerticalOffset;
        _panelScroll.Content = Tab switch
        {
            "types" => TypesView(),
            "biggest" => BiggestView(),
            "changes" => ChangesView(),
            "search" => SearchView(),
            "cleanup" => CleanupView(),
            "dupes" => DupesView(),
            _ => DetailsView(_treemap.Selected ?? _treemap.Hover ?? _view)
        };
        if (soft) _panelScroll.ScrollToVerticalOffset(offset);
        else _panelScroll.ScrollToTop();
    }

    private void ShowDetails(Node? n)
    {
        if (Tab != "details" || _panel.Visibility != Visibility.Visible) return;
        n ??= _treemap.Selected ?? _view;
        if (n == _detailsOf) return;
        _panelScroll.Content = DetailsView(n);
    }

    private UIElement Empty(string text) => Ui.Muted(text, 13, new Thickness(2, 6, 8, 0));

    /// <summary>A path shown from below <paramref name="root"/> ("…\sub\folder"), or whole when it's not inside it.</summary>
    private static string Rel(string path, string? root)
    {
        root = root?.TrimEnd('\\') ?? "";
        return root.Length > 0 && path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? "…" + path[root.Length..] : path;
    }

    // ---------- details ----------

    private async void ShowOnDisk(Node n, TextBlock text)
    {
        try
        {
            var bytes = await Task.Run(() => Analysis.OnDisk(n, Analysis.ClusterSize(n.Path)));
            var d = bytes - n.Size;
            text.Text = $"≈ {Fmt.Size(bytes)}" + (Math.Abs(d) >= 1 << 20 ? $"  ({(d > 0 ? "+" : "−")}{Fmt.Size(Math.Abs(d))} from rounding to clusters)" : "");
        }
        catch (Exception e) { Log.Write(e, "Size on disk"); text.Text = "unknown"; }
    }

    private UIElement DetailsView(Node? n)
    {
        _detailsOf = n;
        if (n is null || _scan is null) return Empty("Scan a drive or a folder, then point at a block to see what it is.");
        var size = n.Size;
        var page = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        var head = new DockPanel();
        var kind = n.IsFolder ? (Kind?)null : Types.KindOf(n.Type);
        var icon = Ui.Glyph(n.IsFolder ? G.Folder : G.File, 26, kind is { } fileKind ? Palette.KindBrush(fileKind) : Ui.R("Accent"));
        icon.Margin = new Thickness(0, 0, 12, 0);
        icon.VerticalAlignment = VerticalAlignment.Top;
        head.Children.Add(icon);
        var names = new StackPanel();
        names.Children.Add(new TextBlock { Text = n.Name, FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        names.Children.Add(new TextBlock { Text = Fmt.Size(size), FontSize = 22, FontWeight = FontWeights.Light, Margin = new Thickness(0, 2, 0, 0) });
        head.Children.Add(names);
        page.Children.Add(head);
        if (n.Flags == NodeFlags.Free)
        {
            var share = _scan.DriveTotal > 0 ? $"{Fmt.Percent((double)size / _scan.DriveTotal)} of the drive is " : "";
            page.Children.Add(Ui.Muted($"{share}not used by anything yet. Turn this block off in Settings.", 12.5, new Thickness(0, 10, 0, 0)));
            return page;
        }

        var path = new TextBox { Text = n.Path, Style = Ui.S("SelectableText"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 12), FontSize = 12 };
        path.SetResourceReference(ForegroundProperty, "Muted");
        page.Children.Add(path);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        TextBlock? Row(string label, string value, Brush? brush = null)
        {
            if (value.Length == 0) return null;
            var r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var a = new TextBlock { Text = label, Foreground = Ui.R("Muted"), FontSize = 12.5, Margin = new Thickness(0, 3, 0, 3) };
            var b = new TextBlock { Text = value, FontSize = 12.5, Margin = new Thickness(0, 3, 0, 3), TextWrapping = TextWrapping.Wrap };
            if (brush is not null) b.Foreground = brush;
            Grid.SetRow(a, r);
            Grid.SetRow(b, r);
            Grid.SetColumn(b, 1);
            grid.Children.Add(a);
            grid.Children.Add(b);
            return b;
        }
        var view = _view ?? _scan.Root;
        if (n != view && n.IsInside(view)) Row("Share of view", Fmt.Percent(view.Size > 0 ? (double)size / view.Size : 0));
        if (n.Parent is { } parent) Row("Share of folder", Fmt.Percent(parent.Size > 0 ? (double)size / parent.Size : 0));
        if (_scan.DriveTotal > 0) Row("Share of drive", Fmt.Percent((double)size / _scan.DriveTotal));
        if (n.IsFolder)
        {
            Row("Files", Fmt.Count(n.Files));
            Row("Folders", Fmt.Count(n.Folders));
        }
        else
        {
            Row("Type", Types.Name(n.Type) is { Length: > 0 } ext ? $".{ext}  ({Types.KindName(Types.KindOf(n.Type))})" : "no extension");
        }
        if (size > 0 && Row("On disk", "…") is { } onDisk) ShowOnDisk(n, onDisk);
        Row("Modified", Fmt.Date(n.Modified));
        if (!_filter.IsEmpty) Row("Filter shows", Fmt.Size(n.Shown));
        if (_compare is not null && (n.IsFolder ? n : n.Parent) is { } folder)
        {
            var before = _compare.Then(folder);
            var d = folder.Size - (before?.Size ?? 0);
            Row(n.IsFolder ? "Since snapshot" : "Folder since snap", before is null ? "new (wasn't there)" : Fmt.Delta(d),
                d > 0 ? Ui.R("Danger") : d < 0 ? Ui.R("Good") : null);
        }
        if ((n.Flags & NodeFlags.Denied) != 0) Row("Note", "Couldn't be read (no permission): its size may be higher.", Ui.R("Warn"));
        if ((n.Flags & NodeFlags.Online) != 0) Row("Note", "Online only: kept in the cloud, not on this drive (counted as 0).", Ui.R("Muted"));
        if ((n.Flags & NodeFlags.Reparse) != 0) Row("Note", "A link to another place (not followed, so not counted here).", Ui.R("Muted"));
        page.Children.Add(grid);

        var actions = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        void Act(string glyph, string label, Action run, string? style = null)
        {
            var b = Ui.Button(glyph, label, run, style);
            b.Margin = new Thickness(0, 0, 6, 6);
            actions.Children.Add(b);
        }
        if (n.IsFolder && n != _view) Act(G.ZoomIn, "Zoom in", () => Go(n));
        Act(G.Open, "Open", () => OpenPath(n.Path));
        Act(G.FolderOpen, "Show in Explorer", () => ShowInExplorer(n.Path));
        Act(G.Copy, "Copy path", () => CopyPath(n));
        if (n.Parent is not null) Act(G.Delete, "Delete…", () => DeleteNode(n));
        page.Children.Add(actions);

        if (n.IsFolder && n.Children is { Length: > 0 } kids)
        {
            page.Children.Add(Ui.Label("Biggest inside", 16));
            var top = kids.OrderByDescending(k => k.Size).Take(10).ToList();
            foreach (var k in top) page.Children.Add(BarRow(k, n.Size, () => Pick(k)));
        }
        return page;
    }

    /// <summary>A row with a name, a size and a thin bar of its share of <paramref name="of"/>.</summary>
    private UIElement BarRow(Node k, long of, Action click, string? sub = null, long? size = null)
    {
        var s = size ?? k.Size;
        var b = new Button { Background = Brushes.Transparent, Padding = new Thickness(6, 5, 6, 6), HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 1) };
        var panel = new StackPanel();
        var top = new DockPanel();
        var sz = new TextBlock { Text = Fmt.Size(s), FontSize = 12.5, Foreground = Ui.R("Muted"), Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(sz, Dock.Right);
        top.Children.Add(sz);
        var glyph = Ui.Glyph(k.IsFolder ? G.Folder : G.File, 12, k.IsFolder ? Ui.R("Muted") : Palette.KindBrush(Types.KindOf(k.Type)));
        glyph.Margin = new Thickness(0, 0, 7, 0);
        top.Children.Add(glyph);
        top.Children.Add(new TextBlock { Text = k.Name, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis });
        panel.Children.Add(top);
        if (sub is not null) panel.Children.Add(new TextBlock { Text = sub, FontSize = 11, Foreground = Ui.R("Muted"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(19, 1, 0, 0) });
        var fraction = of > 0 ? Math.Clamp((double)s / of, 0, 1) : 0;
        var track = new Grid { Height = 3, Margin = new Thickness(19, 4, 0, 0) };
        var fill = new Border { CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left, Background = Ui.R("Accent"), Opacity = 0.85 };
        track.SizeChanged += (_, _) => fill.Width = Math.Max(2, track.ActualWidth * fraction);
        track.Children.Add(fill);
        panel.Children.Add(track);
        b.Content = panel;
        b.Click += (_, _) => click();
        b.MouseDoubleClick += (_, e) => { if (k.IsFolder) Go(k); else ShowInExplorer(k.Path); e.Handled = true; };
        b.MouseRightButtonUp += (_, e) => { NodeMenu(k).IsOpen = true; e.Handled = true; };
        b.ToolTip = k.Path;
        Ui.AutomationName(b, k.Name);
        return b;
    }

    /// <summary>Selects <paramref name="n"/> in the treemap, moving the view to its folder when it's outside.</summary>
    private void Pick(Node n)
    {
        if (_view is null || !n.IsInside(_view) || n == _view) Go(n.Parent ?? n);
        _treemap.Selected = n;
        if (Tab == "details") _panelScroll.Content = DetailsView(n);
    }

    // ---------- file types ----------

    private UIElement TypesView()
    {
        if (_scan is null || _view is null) return Empty("Scan something to see which kinds of files take the space.");
        if (_scanStop is not null) return Empty("Shown when the scan is finished.");
        var filtered = !_filter.IsEmpty;
        var rows = Analysis.ByType(_view, filtered);
        var kinds = Analysis.ByKind(rows);
        var total = Math.Max(1, kinds.Sum(k => k.Bytes));
        var page = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };

        if (_treemap.HighlightType != 0 || _treemap.HighlightKind is not null)
        {
            var clear = Ui.LeftButton(G.Close, "Show all types again", () => Highlight(0, null), "AccentButton", margin: new Thickness(0, 0, 0, 12));
            page.Children.Add(clear);
        }

        // one bar split by kind
        var bar = new Grid { Height = 12, Margin = new Thickness(0, 2, 0, 12), ClipToBounds = true };
        var col = 0;
        foreach (var k in kinds.Where(k => k.Bytes > 0))
        {
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(k.Bytes, GridUnitType.Star) });
            var part = new Border { Background = Palette.KindBrush(k.Kind), ToolTip = $"{Types.KindName(k.Kind)}: {Fmt.Size(k.Bytes)}" };
            Grid.SetColumn(part, col++);
            bar.Children.Add(part);
        }
        page.Children.Add(new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = bar });

        page.Children.Add(Ui.Label("By kind", 4));
        foreach (var k in kinds)
        {
            var on = _treemap.HighlightKind == k.Kind;
            page.Children.Add(TypeRowButton(Palette.KindBrush(k.Kind), Types.KindName(k.Kind), $"{Fmt.Count(k.Files)} files", k.Bytes, total, on,
                () => Highlight(0, on ? null : k.Kind)));
        }
        page.Children.Add(Ui.Label("By extension", 16));
        foreach (var r in rows.Take(60))
        {
            var on = _treemap.HighlightType == r.Type && r.Type != 0;
            page.Children.Add(TypeRowButton(Palette.KindBrush(r.Kind), r.Name, $"{Fmt.Count(r.Files)} files", r.Bytes, total, on,
                () => Highlight(on || r.Type == 0 ? (short)0 : r.Type, null)));
        }
        if (rows.Count > 60) page.Children.Add(Ui.Muted($"…and {rows.Count - 60} more types.", 12, new Thickness(6, 6, 0, 0)));
        return page;
    }

    private UIElement TypeRowButton(Brush swatch, string name, string sub, long bytes, long total, bool on, Action click)
    {
        var b = new Button { Padding = new Thickness(8, 5, 8, 5), HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 1) };
        if (on) b.SetResourceReference(BackgroundProperty, "CardHover");
        else b.Background = Brushes.Transparent;
        var row = new DockPanel();
        var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(new TextBlock { Text = Fmt.Size(bytes), FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Right });
        right.Children.Add(new TextBlock { Text = Fmt.Percent((double)bytes / total), FontSize = 11, Foreground = Ui.R("Muted"), HorizontalAlignment = HorizontalAlignment.Right });
        DockPanel.SetDock(right, Dock.Right);
        row.Children.Add(right);
        row.Children.Add(new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(3), Background = swatch, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
        var names = new StackPanel();
        names.Children.Add(new TextBlock { Text = name, FontSize = 13, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal });
        names.Children.Add(new TextBlock { Text = sub, FontSize = 11, Foreground = Ui.R("Muted") });
        row.Children.Add(names);
        b.Content = row;
        b.Click += (_, _) => click();
        b.ToolTip = on ? "Click to show all types again" : "Click to make these stand out in the treemap";
        Ui.AutomationName(b, name);
        return b;
    }

    private void Highlight(short type, Kind? kind)
    {
        _treemap.HighlightType = type;
        _treemap.HighlightKind = kind;
        _treemap.Redraw(TreemapView.QuickFade);
        RefreshPanel(soft: true);
    }

    // ---------- the biggest ----------

    private UIElement BiggestView()
    {
        if (_scan is null || _view is null) return Empty("Scan something to list its biggest files and folders.");
        if (_scanStop is not null) return Empty("Shown when the scan is finished.");
        var filtered = !_filter.IsEmpty;
        var page = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        page.Children.Add(Ui.Choices("what", ["Files", "Folders"], _biggestFolders ? 1 : 0, i => { _biggestFolders = i == 1; RefreshPanel(); }, "Show"));
        page.Children.Add(Ui.Choices("sort", ["By size", "By name", "Newest", "Oldest"],
            _biggestSort switch { "name" => 1, "new" => 2, "old" => 3, _ => 0 },
            i => { _biggestSort = i switch { 1 => "name", 2 => "new", 3 => "old", _ => "size" }; RefreshPanel(); }, "Sort"));
        var list = Analysis.Biggest(_view, 100, _biggestFolders, filtered && !_biggestFolders);
        if (list.Count == 0) { page.Children.Add(Empty("Nothing here.")); return page; }
        var most = list.Max(n => filtered && !n.IsFolder ? n.Shown : n.Size);
        IEnumerable<Node> sorted = _biggestSort switch
        {
            "name" => list.OrderBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase),
            "new" => list.OrderByDescending(n => n.Modified),
            "old" => list.OrderBy(n => n.Modified),
            _ => list
        };
        page.Children.Add(Ui.Muted($"The {list.Count} biggest {(_biggestFolders ? "folders" : "files")} in {_view.Name}. Click one to find it, double-click to {(_biggestFolders ? "zoom in" : "show it in Explorer")}.", 12, new Thickness(2, 4, 0, 8)));
        var view = _view; var items = sorted.ToList();
        page.Children.Add(Ui.LeftButton(G.Save, "Export list…", () => ExportCsv(items, $"Biggest {(_biggestFolders ? "folders" : "files")} in {view.Name}"), tip: "Save this list as a CSV file", margin: new Thickness(0, 0, 0, 8)));
        foreach (var n in items)
        {
            var where = Rel(n.Parent?.Path ?? "", _view.Path);
            var sub = _biggestSort is "new" or "old" ? $"{Fmt.Date(n.Modified)}   {where}" : where;
            page.Children.Add(BarRow(n, most, () => Pick(n), sub, filtered && !n.IsFolder ? n.Shown : n.Size));
        }
        return page;
    }

    // ---------- search ----------

    private TextBox? _searchBox;
    private readonly StackPanel _searchResults = new();
    private CancellationTokenSource? _searchStop;
    private DispatcherTimer? _searchLater;

    private void OpenSearch()
    {
        if (_scan is null) return;
        Store.Update(x => x.PanelTab = "search");
        if (_panel.Visibility != Visibility.Visible) TogglePanel(); else RefreshPanel();
    }

    private UIElement SearchView()
    {
        var page = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        if (_scan is null) return Empty("Scan something to search it by name.");
        if (_searchBox is null)
        {
            _searchBox = new TextBox { FontSize = 13, Padding = new Thickness(7, 5, 7, 5) };
            _searchLater = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _searchLater.Tick += (_, _) => { _searchLater.Stop(); RunSearch(); };
            _searchBox.TextChanged += (_, _) => { _searchLater.Stop(); _searchLater.Start(); };
            _searchBox.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { _searchLater.Stop(); RunSearch(); e.Handled = true; }
                else if (e.Key == Key.Escape) { _searchBox.Clear(); e.Handled = true; }
            };
        }
        (_searchBox.Parent as Panel)?.Children.Remove(_searchBox);
        if (_searchResults.Parent is Panel old) old.Children.Remove(_searchResults);
        var box = Ui.HintBox(_searchBox, "Name, words or *.ext");
        box.Margin = new Thickness(0, 0, 0, 8);
        page.Children.Add(box);
        page.Children.Add(_searchResults);
        RunSearch();
        Dispatcher.BeginInvoke(() => _searchBox.Focus(), DispatcherPriority.Input);
        return page;
    }

    private async void RunSearch()
    {
        _searchStop?.Cancel();
        var root = _scan?.Root;
        var query = _searchBox?.Text.Trim() ?? "";
        _searchResults.Children.Clear();
        if (root is null) return;
        if (query.Length == 0)
        {
            _searchResults.Children.Add(Empty($"Searches everything in {root.Name}. Words all have to be in the name; *.mp4 or report?.pdf match the whole name."));
            return;
        }
        var stop = _searchStop = new CancellationTokenSource();
        List<Node> found;
        int total;
        try { (found, total) = await Task.Run(() => (Analysis.Search(root, query, 200, out var t, stop.Token), t)); }
        catch (OperationCanceledException) { return; }
        if (stop.IsCancellationRequested) return;
        _searchResults.Children.Clear();
        if (found.Count == 0) { _searchResults.Children.Add(Empty("Nothing found.")); return; }
        _searchResults.Children.Add(Ui.Muted(total > found.Count ? $"{Fmt.Count(total)} found, the {found.Count} biggest shown." : $"{Fmt.Count(total)} found.", 12, new Thickness(2, 0, 0, 8)));
        var most = Math.Max(1, found[0].Size);
        foreach (var n in found)
            _searchResults.Children.Add(BarRow(n, most, () => Pick(n), Rel(n.Parent?.Path ?? "", root.Path)));
    }

    // ---------- duplicate files ----------

    private List<Node[]>? _dupes { get => _s.Dupes; set => _s.Dupes = value; }
    private Node? _dupesRoot { get => _s.DupesRoot; set => _s.DupesRoot = value; }
    private CancellationTokenSource? _dupesStop { get => _s.DupesStop; set => _s.DupesStop = value; }

    private UIElement DupesView()
    {
        if (_scan is not { Done: true } scan) return Empty("Scan a drive or folder to look for files that are exact copies of each other.");
        var page = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        if (_dupesStop is not null && _dupesRoot == scan.Root)
        {
            page.Children.Add(Empty("Comparing files… (it reads the files, so a big drive takes a while)"));
            var cancel = Ui.LeftButton(G.Stop, "Stop", () => _dupesStop?.Cancel());
            page.Children.Add(cancel);
            return page;
        }
        if (_dupes is null || _dupesRoot != scan.Root)
        {
            page.Children.Add(Ui.Muted($"Finds files of {Fmt.Size(Duplicates.Least)} or more in {scan.Root.Name} with exactly the same contents (same size, then the same bytes). Windows' own folder is left out.", 12, new Thickness(0, 0, 0, 10)));
            var go = Ui.LeftButton(G.Copy, "Find duplicates", () => FindDupes(scan.Root), "AccentButton");
            page.Children.Add(go);
            return page;
        }
        // drop copies that were deleted since
        var groups = _dupes.Select(g => g.Where(f => f.Parent?.Children?.Contains(f) == true).ToArray()).Where(g => g.Length > 1).ToList();
        if (groups.Count == 0) { page.Children.Add(Empty("No duplicate files found.")); page.Children.Add(Again()); return page; }
        var waste = groups.Sum(Duplicates.Waste);
        page.Children.Add(new TextBlock { Text = Fmt.Size(waste), FontSize = 24, FontWeight = FontWeights.Light });
        page.Children.Add(Ui.Muted($"in extra copies, {groups.Count} sets of identical files. Delete a copy to send it to the Recycle Bin.", 12, new Thickness(0, 2, 0, 10)));
        string Where(Node f) => Rel(f.Parent?.Path ?? f.Path, _dupesRoot?.Path);
        foreach (var g in groups.Take(200))
        {
            page.Children.Add(Ui.Muted($"{g.Length} × {Fmt.Size(g[0].Size)}  ·  {g[0].Name}", 12, new Thickness(0, 8, 0, 2)));
            foreach (var f in g)
            {
                var row = new DockPanel { Margin = new Thickness(8, 0, 0, 2) };
                var del = Ui.IconButton(G.Delete, "Delete this copy", () => DeleteNode(f));
                DockPanel.SetDock(del, Dock.Right);
                row.Children.Add(del);
                var name = new Button { Content = new TextBlock { Text = Where(f), TextTrimming = TextTrimming.CharacterEllipsis }, ToolTip = f.Path, Background = Brushes.Transparent, Padding = new Thickness(6, 4, 6, 4), HorizontalContentAlignment = HorizontalAlignment.Left };
                Ui.AutomationName(name, f.Path);
                name.Click += (_, _) => Pick(f);
                row.Children.Add(name);
                page.Children.Add(row);
            }
        }
        page.Children.Add(Again());
        return page;

        UIElement Again() => Ui.LeftButton(G.Refresh, "Look again", () => FindDupes(scan.Root), margin: new Thickness(0, 12, 0, 0));
    }

    private async void FindDupes(Node root)
    {
        var s = _s;
        s.DupesStop?.Cancel();
        var stop = s.DupesStop = new CancellationTokenSource();
        s.DupesRoot = root;
        s.Dupes = null;
        RefreshPanel();
        var progress = new Progress<string>(t => { if (s.DupesStop == stop && s == _s) { _pill.Visibility = Visibility.Visible; _pillText.Text = t; } });
        List<Node[]>? found = null;
        try { found = await Task.Run(() => Duplicates.Find(root, progress, stop.Token)); }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log.Write(e, "Duplicates"); }
        if (s.DupesStop != stop) return;
        s.DupesStop = null;
        s.Dupes = found;
        if (s != _s) return;
        if (_scanStop is null) _pill.Visibility = Visibility.Collapsed;
        RefreshPanel();
    }

    // ---------- cleanup suggestions ----------

    private UIElement CleanupView()
    {
        if (_scan is not { Done: true } scan) return Empty("Scan a drive or folder to find caches, temp files and leftovers to clear.");
        var page = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        page.Children.Add(Empty("Looking for things to clear…"));
        FillCleanup(page, scan.Root);
        return page;
    }

    private async void FillCleanup(StackPanel page, Node root)
    {
        List<Junk> found;
        try { found = await Task.Run(() => Cleanup.Find(root)); }
        catch (Exception e) { Log.Write(e, "Cleanup"); page.Children.Clear(); page.Children.Add(Empty("It couldn't look for things to clear.")); return; }
        page.Children.Clear();
        if (found.Count == 0) { page.Children.Add(Empty($"Nothing known to clear in {root.Name}. Temp folders, caches and dumps over 1 MB show up here.")); return; }
        var total = found.Sum(j => j.Node.Size);
        page.Children.Add(new TextBlock { Text = Fmt.Size(total), FontSize = 24, FontWeight = FontWeights.Light });
        page.Children.Add(Ui.Muted($"could be freed in {found.Count} places. Clearing deletes permanently (the Recycle Bin wouldn't free any space); files in use are skipped.", 12, new Thickness(0, 2, 0, 10)));
        var most = Math.Max(1, found[0].Node.Size);
        foreach (var j in found)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
            var (text, tip) = j.Action switch
            {
                JunkAction.Empty => ("Empty", "Delete what's inside permanently, keep the folder"),
                JunkAction.Delete => ("Delete", "Delete it permanently"),
                JunkAction.RecycleBin => ("Empty bin", "Empty this drive's Recycle Bin"),
                _ => ("Windows", "Open Windows Storage settings, which clears this safely")
            };
            var act = new Button { Content = text, FontSize = 12, Padding = new Thickness(9, 3, 9, 4), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), ToolTip = tip };
            Ui.AutomationName(act, text + " " + j.What);
            act.Click += (_, _) => ClearJunk(j);
            DockPanel.SetDock(act, Dock.Right);
            row.Children.Add(act);
            row.Children.Add(BarRow(j.Node, most, () => Pick(j.Node), j.What + "  ·  " + j.Why));
            page.Children.Add(row);
        }
    }

    private async void ClearJunk(Junk j)
    {
        var n = j.Node;
        if (j.Action == JunkAction.Windows) { OpenPath("ms-settings:storagesense"); return; }
        if (j.Action == JunkAction.RecycleBin)
        {
            var drive = Path.GetPathRoot(n.Path) ?? "";
            if (!Cleanup.EmptyBin(Hwnd, drive)) return;
        }
        else
        {
            var keep = j.Action == JunkAction.Empty;
            var what = keep ? $"everything inside \"{n.Name}\"" : $"\"{n.Name}\"";
            if (!Dialog.Confirm(this, "Delete permanently?", $"Deletes {what} ({Fmt.Size(n.Size)}) permanently, not to the Recycle Bin. Files in use are skipped.\n\n{n.Path}", "Delete permanently")) return;
            await Busy($"Clearing {n.Name}…", () => Cleanup.Wipe(n.Path, keep), "Clear " + n.Path);
        }
        if (!Forget(n) && n.IsFolder)
        {
            try { await Task.Run(() => FolderScanner.Rescan(n)); }
            catch (Exception e) { Log.Write(e, "Rescan " + n.Path); }
        }
        AfterChange();
    }

    // ---------- changes since a snapshot ----------

    private UIElement ChangesView()
    {
        if (_compare is null || _scan is null) return Empty("Compare this scan with a snapshot (the clock button at the top) to see what changed.");
        var page = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        var then = _compare.Info;
        var d = _scan.Root.Size - then.Size;
        page.Children.Add(new TextBlock { Text = Fmt.Delta(d), FontSize = 24, FontWeight = FontWeights.Light, Foreground = d > 0 ? Ui.R("Danger") : Ui.R("Good") });
        page.Children.Add(Ui.Muted($"{Fmt.Size(then.Size)} on {then.When:yyyy-MM-dd HH:mm}  →  {Fmt.Size(_scan.Root.Size)} now", 12.5, new Thickness(0, 2, 0, 10)));

        var legend = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        void Key(string hex, string text)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 4) };
            row.Children.Add(new Border { Width = 11, Height = 11, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Palette.C(hex)), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = text, FontSize = 12, Margin = new Thickness(6, 0, 0, 0), Foreground = Ui.R("Muted") });
            legend.Children.Add(row);
        }
        Key("#FF4D5E", "new folder");
        Key("#E8475A", "grew");
        Key("#3CC67A", "shrank");
        page.Children.Add(legend);

        var stop = Ui.LeftButton(G.Close, "Stop comparing", ClearCompare, margin: new Thickness(0, 0, 0, 12));
        page.Children.Add(stop);

        var changes = _compare.Changes();
        if (changes.Count == 0) { page.Children.Add(Empty("No folder changed by 1 MB or more.")); return page; }
        page.Children.Add(Ui.Label("Where it changed", 2));
        foreach (var c in changes)
        {
            var b = new Button { Background = Brushes.Transparent, Padding = new Thickness(6, 5, 6, 5), HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 1), ToolTip = c.Path };
            var row = new DockPanel();
            var delta = new TextBlock { Text = c.Gone ? "gone " + Fmt.Delta(c.Delta) : Fmt.Delta(c.Delta), FontSize = 12.5, Foreground = c.Delta > 0 ? Ui.R("Danger") : Ui.R("Good"), Margin = new Thickness(8, 0, 0, 0) };
            DockPanel.SetDock(delta, Dock.Right);
            row.Children.Add(delta);
            var names = new StackPanel();
            var name = c.Path.TrimEnd('\\');
            names.Children.Add(new TextBlock { Text = Path.GetFileName(name) is { Length: > 0 } f ? f : name, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis });
            var where = Rel(name, _scan.Root.Path);
            names.Children.Add(new TextBlock { Text = $"{where}   ({Fmt.Size(c.Before)} → {Fmt.Size(c.After)})", FontSize = 11, Foreground = Ui.R("Muted"), TextTrimming = TextTrimming.CharacterEllipsis });
            row.Children.Add(names);
            b.Content = row;
            var node = c.Node;
            if (node is not null)
            {
                b.Click += (_, _) => Go(node);
                b.MouseRightButtonUp += (_, e) => { NodeMenu(node).IsOpen = true; e.Handled = true; };
            }
            Ui.AutomationName(b, c.Path);
            page.Children.Add(b);
        }
        return page;
    }
}
