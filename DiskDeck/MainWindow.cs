using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeckUpdates;
using DiskDeck.Scan;
using DiskDeck.Services;
using DiskDeck.Treemap;

namespace DiskDeck;

/// <summary>
/// The window: a bar on top (home, back, up, scan again, where you are, filter, snapshots, panel, settings), the treemap or the
/// drives page in the middle, a side panel (details, file types, biggest, changes) and a status line.
/// </summary>
internal sealed partial class MainWindow : Window
{
    private readonly TreemapView _treemap = new();
    private readonly Grid _center = new();
    private readonly Border _home = new();
    private readonly StackPanel _crumbs = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = new() { Foreground = Ui.R("Muted"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _statusRight = new() { Foreground = Ui.R("Muted"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _pill = new();
    private readonly TextBlock _pillText = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressBar _pillBar = new() { Width = 160, Height = 4, Margin = new Thickness(14, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center, Maximum = 1 };
    private Button _back = null!, _forward = null!, _up = null!, _rescan = null!, _filterButton = null!, _snapButton = null!, _paneButton = null!;

    // the tab on screen; the fields below read and write its state
    private Session _s = new();
    private readonly List<Session> _sessions = [];
    private ScanResult? _scan { get => _s.Scan; set => _s.Scan = value; }
    private Node? _view { get => _s.View; set => _s.View = value; }
    private CancellationTokenSource? _scanStop { get => _s.ScanStop; set => _s.ScanStop = value; }
    private ScanProgress? _progress { get => _s.Progress; set => _s.Progress = value; }
    private Stopwatch _clock => _s.Clock;
    private Stack<Node> _history => _s.History;
    private Stack<Node> _ahead => _s.Ahead;
    private LiveWatch? _live { get => _s.Live; set => _s.Live = value; }
    private bool _liveOverflow { get => _s.LiveOverflow; set => _s.LiveOverflow = value; }
    private long _liveBytes { get => _s.LiveBytes; set => _s.LiveBytes = value; }
    private string? _pendingView { get => _s.PendingView; set => _s.PendingView = value; }
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly DispatcherTimer _liveTick = new() { Interval = TimeSpan.FromSeconds(3) };

    public MainWindow()
    {
        var s = Store.Current;
        Title = "DiskDeck";
        Width = Math.Max(900, s.Width);
        Height = Math.Max(600, s.Height);
        MinWidth = 820;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (s.Maximized) WindowState = WindowState.Maximized;
        SetResourceReference(BackgroundProperty, "Bg");
        SetResourceReference(ForegroundProperty, "Text");
        FontFamily = new FontFamily("Segoe UI");
        UseLayoutRounding = true;
        try { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/icon.ico")); } catch { }
        SourceInitialized += (_, _) =>
        {
            Theme.TitleBar(this);
            System.Windows.Interop.HwndSource.FromHwnd(Hwnd)?.AddHook(DeviceHook);
        };
        _drivesChanged.Tick += (_, _) =>
        {
            _drivesChanged.Stop();
            if (_home.Visibility == Visibility.Visible) ShowHome();
        };

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _sessions.Add(_s);
        var top = new StackPanel();
        top.Children.Add(TopBar());
        root.Children.Add(top);
        var filter = FilterBar();
        Grid.SetRow(filter, 1);
        root.Children.Add(filter);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _center.Margin = new Thickness(10, 0, 10, 0);
        var mapFrame = new Border { CornerRadius = new CornerRadius(10), ClipToBounds = true, Child = _treemap };
        mapFrame.SetResourceReference(Border.BackgroundProperty, "Panel");
        _center.Children.Add(mapFrame);
        _center.Children.Add(Pill());
        _noMatch.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        _center.Children.Add(_noMatch);
        body.Children.Add(_center);
        var panel = SidePanel();
        Grid.SetColumn(panel, 1);
        body.Children.Add(panel);
        // the drives page covers the treemap and the panel
        _home.SetResourceReference(Border.BackgroundProperty, "Bg");
        Grid.SetColumnSpan(_home, 2);
        body.Children.Add(_home);
        Grid.SetRow(body, 2);
        root.Children.Add(body);

        var status = new DockPanel { Margin = new Thickness(16, 6, 16, 8) };
        DockPanel.SetDock(_statusRight, Dock.Right);
        status.Children.Add(_statusRight);
        status.Children.Add(_status);
        Grid.SetRow(status, 3);
        root.Children.Add(status);
        Content = root;

        _treemap.HoverChanged += n => ShowDetails(n ?? _treemap.Selected);
        _treemap.SelectionChanged += n => { ShowDetails(n); };
        _treemap.ZoomTo += n => Go(n);
        _treemap.ZoomOut += GoUp;
        _treemap.BackAsked += GoBack;
        _treemap.MenuAsked += n => { if (n.Flags != NodeFlags.Free) NodeMenu(n).IsOpen = true; };
        _treemap.Labels = s.FileLabels;
        _treemap.Shaded = s.Shaded;
        _tick.Tick += (_, _) => Tick();
        _liveTick.Tick += (_, _) => LiveTick();

        Keys();
        ShowHome();
        Closing += (_, _) => SavePlacement();
        Closed += (_, _) => { foreach (var t in _sessions) t.Close(); };
        Theme.Changed += OnTheme;
        Closed += (_, _) => Theme.Changed -= OnTheme;
    }

    private readonly DispatcherTimer _drivesChanged = new() { Interval = TimeSpan.FromMilliseconds(600) };

    /// <summary>A drive was plugged in or removed (WM_DEVICECHANGE): the drives page is built again once things settle.</summary>
    private IntPtr DeviceHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_DEVICECHANGE = 0x0219, DBT_DEVICEARRIVAL = 0x8000, DBT_DEVICEREMOVECOMPLETE = 0x8004, DBT_DEVNODES_CHANGED = 0x0007;
        if (msg == WM_DEVICECHANGE && (int)wParam is DBT_DEVICEARRIVAL or DBT_DEVICEREMOVECOMPLETE or DBT_DEVNODES_CHANGED)
        {
            _drivesChanged.Stop();
            _drivesChanged.Start();
        }
        return IntPtr.Zero;
    }

    private void OnTheme()
    {
        Comparison.ResetColors();
        if (_home.Visibility == Visibility.Visible) ShowHome();
        RefreshPanel();
    }

    private void SavePlacement()
    {
        var max = WindowState == WindowState.Maximized;
        var b = max ? RestoreBounds : new Rect(Left, Top, Width, Height);
        Store.Update(x => { x.Maximized = max; if (b.Width > 0) { x.Width = b.Width; x.Height = b.Height; } });
    }

    // ---------- the top bar ----------

    private UIElement TopBar()
    {
        var bar = new DockPanel { Margin = new Thickness(10, 10, 10, 8), LastChildFill = true };
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(Ui.IconButton(G.Home, "Drives", ShowHome, tip: "Drives and folders (Alt+Home)"));
        _back = Ui.IconButton(G.Back, "Back", GoBack, tip: "Back (Alt+Left)");
        _forward = Ui.IconButton(G.Forward, "Forward", GoForward, tip: "Forward (Alt+Right)");
        _up = Ui.IconButton(G.Up, "Up one level", GoUp, tip: "Up one level (Backspace)");
        _rescan = Ui.IconButton(G.Refresh, "Scan again", Rescan, tip: "Scan again (F5)");
        foreach (var b in new[] { _back, _forward, _up, _rescan }) left.Children.Add(b);
        left.Children.Add(_tabStrip);
        HookTabDrag();   // the tabs sit right after the scan-again button, + after them
        DockPanel.SetDock(left, Dock.Left);
        bar.Children.Add(left);

        var right = new StackPanel { Orientation = Orientation.Horizontal };
        _filterButton = Ui.IconButton(G.Search, "Filter", () => ToggleFilter(), tip: "Search and filter: show only some files or folders (Ctrl+F)");
        _snapButton = Ui.IconButton(G.History, "Snapshots", () => SnapshotMenu().IsOpen = true, tip: "Snapshots: save this scan, or compare it with an older one");
        _paneButton = Ui.IconButton(G.PaneOpen, "Side panel", TogglePanel, tip: "Show or hide the side panel (F9)");
        right.Children.Add(_filterButton);
        right.Children.Add(_snapButton);
        right.Children.Add(_paneButton);
        right.Children.Add(Ui.IconButton(G.Settings, "Settings", OpenSettings, tip: "Settings"));
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);

        var crumbsScroll = new ScrollViewer
        {
            Content = _crumbs, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center
        };
        _crumbs.SizeChanged += (_, _) => crumbsScroll.ScrollToRightEnd();
        bar.Children.Add(crumbsScroll);
        return bar;
    }

    private void UpdateBar()
    {
        var scanned = _scan is not null && _view is not null && _home.Visibility != Visibility.Visible;
        _back.IsEnabled = _history.Count > 0;
        _forward.IsEnabled = _ahead.Count > 0;
        _up.IsEnabled = scanned && _view!.Parent is not null;
        _rescan.IsEnabled = _scan is not null;
        _filterButton.IsEnabled = scanned;
        _snapButton.IsEnabled = true;

        _crumbs.Children.Clear();
        if (!scanned) return;   // home: the tab already says "Drives"
        var chain = new List<Node>();
        for (var n = _view; n is not null; n = n.Parent) chain.Add(n);
        chain.Reverse();
        for (var i = 0; i < chain.Count; i++)
        {
            var node = chain[i];
            if (i > 0) _crumbs.Children.Add(new TextBlock { Text = "\uE76C", FontFamily = Ui.Icons, FontSize = 10, Foreground = Ui.R("Muted"), Margin = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center });
            var last = i == chain.Count - 1;
            var b = new Button
            {
                Content = new TextBlock { Text = node.Name, FontWeight = last ? FontWeights.SemiBold : FontWeights.Normal, FontSize = 13.5 },
                Background = Brushes.Transparent, Padding = new Thickness(8, 5, 8, 5), ToolTip = $"{node.Path}  ·  {Fmt.Size(node.Size)}"
            };
            b.Click += (_, _) => Go(node);
            Ui.AutomationName(b, node.Name);
            _crumbs.Children.Add(b);
        }
    }

    // ---------- the scan's progress ----------

    private UIElement Pill()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Ui.Glyph(G.Search, 15, Ui.R("Accent")));
        _pillText.Margin = new Thickness(10, 0, 0, 0);
        row.Children.Add(_pillText);
        row.Children.Add(_pillBar);
        var stop = Ui.Button(G.Stop, "Stop", StopScan);
        stop.Padding = new Thickness(10, 4, 11, 4);
        row.Children.Add(stop);
        _pill.Child = row;
        _pill.CornerRadius = new CornerRadius(20);
        _pill.Padding = new Thickness(16, 8, 8, 8);
        _pill.Margin = new Thickness(0, 30, 0, 0);
        _pill.HorizontalAlignment = HorizontalAlignment.Center;
        _pill.VerticalAlignment = VerticalAlignment.Top;
        _pill.SetResourceReference(Border.BackgroundProperty, "Card");
        _pill.SetResourceReference(Border.BorderBrushProperty, "Line");
        _pill.BorderThickness = new Thickness(1);
        _pill.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.35 };
        _pill.Visibility = Visibility.Collapsed;
        return _pill;
    }

    // ---------- scanning ----------

    /// <summary>Scans <paramref name="path"/> (a drive or a folder) and shows it as it fills.</summary>
    public async void StartScan(string path)
    {
        if (!Directory.Exists(path))
        {
            // e.g. a USB drive pulled out while its card was still on the drives page
            Dialog.Tell(this, "It isn't there any more", $"{path} can't be found. If it's a USB drive, it may have been removed.");
            if (_home.Visibility == Visibility.Visible) ShowHome();
            return;
        }
        StopScan();
        var s = _s;
        _pendingView = null;   // ("scan again" sets it right after this returns)
        _live?.Dispose();
        _live = null;
        _liveOverflow = false;
        ClearCompare();
        _filter = Filter.None;
        ResetFilterBar();
        _history.Clear();
        _ahead.Clear();
        RememberRecent(path);

        var stop = new CancellationTokenSource();
        _scanStop = stop;
        var progress = new ScanProgress();
        _progress = progress;
        _clock.Restart();
        var fast = MftScanner.CanUse(path);
        _pill.Visibility = Visibility.Visible;
        _pillBar.IsIndeterminate = !fast;
        _pillText.Text = "Starting…";
        _home.Visibility = Visibility.Collapsed;
        _treemap.Root = null;
        _view = null;
        _scan = null;
        UpdateBar();
        UpdateTabs();
        _tick.Start();

        ScanResult? result = null;
        try
        {
            if (fast)
            {
                try
                {
                    var node = await Task.Run(() => MftScanner.Scan(path, progress, stop.Token));
                    result = new ScanResult { Root = node, Method = "fast" };
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e)
                {
                    Log.Write(e, "Fast scan of " + path);
                    fast = false;
                    if (s == _s) _pillBar.IsIndeterminate = true;
                }
            }
            if (!fast)
            {
                var (node, done) = FolderScanner.Start(path, progress, stop.Token);
                result = new ScanResult { Root = node, Method = "normal" };
                Show(s, result);
                await done;
            }
            stop.Token.ThrowIfCancellationRequested();
            result!.Took = s.Clock.Elapsed;
            result.Done = true;
            FillDrive(result);
            if (s != _s) s.Scan = result;   // a tab in the background: it's drawn when it's picked
            else
            {
                UpdateFree();
                if (_scan != result) Show(s, result);
                else _treemap.Redraw(TreemapView.ScanFade, resort: true);   // the finished map, sorted by size
                // "scan again" goes back to the folder that was shown
                if (_pendingView is not null && result.Root.Find(_pendingView) is { IsFolder: true } back && back != _view) Go(back, remember: false);
            }
            s.View ??= result.Root;
            s.PendingView = null;
            if (Store.Current.FollowChanges) StartLive(s, result.Root);
            if (Store.Current.AutoSnapshots) AutoSnapshot(result);
        }
        catch (OperationCanceledException)
        {
            if (result is not null) { result.Took = s.Clock.Elapsed; FillDrive(result); }
        }
        catch (Exception e)
        {
            Log.Write(e, "Scan of " + path);
            Dialog.Tell(this, "The scan didn't work", e.Message);
            if (s == _s && _scan is null) ShowHome();
        }
        finally
        {
            if (s.ScanStop == stop)
            {
                s.ScanStop = null;
                s.Clock.Stop();
                if (s == _s)
                {
                    _tick.Stop();
                    _pill.Visibility = Visibility.Collapsed;
                    UpdateStatus();
                    RefreshPanel();
                }
                UpdateTabs();
                // the scan's working memory (and any older tree) is garbage now: give it back to Windows
                _ = Dispatcher.InvokeAsync(() => GC.Collect(2, GCCollectionMode.Aggressive, true, true), DispatcherPriority.ApplicationIdle);
            }
        }
    }

    private static void FillDrive(ScanResult r)
    {
        try
        {
            var d = new DriveInfo(Path.GetPathRoot(r.Root.Path)!);
            if (d.IsReady) { r.DriveTotal = d.TotalSize; r.DriveFree = d.TotalFreeSpace; }
        }
        catch { }
    }

    /// <summary>A drive's finished scan shows its free space as one more block at the top level (a setting).</summary>
    private void UpdateFree()
    {
        var r = _scan;
        var root = r?.Root.Path;
        var whole = root is not null && string.Equals(Path.GetPathRoot(root)?.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        _treemap.Free = whole && r!.Done && r.DriveFree > 0 && Store.Current.ShowFree
            ? new Node("Free space", r.Root, false) { Size = r.DriveFree, Shown = r.DriveFree, Flags = NodeFlags.Free }
            : null;
    }

    private void Show(Session s, ScanResult result)
    {
        if (s != _s) { s.Scan = result; s.View = result.Root; UpdateTabs(); return; }
        _scan = result;
        _view = result.Root;
        _home.Visibility = Visibility.Collapsed;
        _treemap.Filtered = false;
        UpdateFree();
        _treemap.Root = result.Root;
        _treemap.Selected = null;
        UpdateBar();
        UpdateStatus();
        RefreshPanel();
    }

    private void StopScan()
    {
        _scanStop?.Cancel();
    }

    private void Rescan()
    {
        if (_scan is null) return;
        var path = _scan.Root.Path;
        var view = _view?.Path;
        StartScan(path);
        _pendingView = view;
    }

    private int _ticks;

    private void Tick()
    {
        if (_progress is { } p)
        {
            var items = Interlocked.Read(ref p.Items);
            var text = $"{p.Phase}…  {Fmt.Count(items)} items";
            if (_scan is { } s) text += $"  ·  {Fmt.Size(s.Root.Size)}";
            _pillText.Text = text;
            if (p.Fraction >= 0) { _pillBar.IsIndeterminate = false; _pillBar.Value = p.Fraction; }
        }
        // the map is drawn again every other tick (0.7 s), each new picture fading in over 0.55 s: it moves all the time
        if (_scan is not null && _scanStop is not null && ++_ticks % 2 == 0)
        {
            _treemap.Redraw(TreemapView.ScanFade);
            UpdateStatus();
            if (_pendingView is not null && _scan.Root.Find(_pendingView) is { IsFolder: true } v && v != _view && v.Children?.Length > 0)
            {
                _pendingView = null;
                Go(v, remember: false);
            }
        }
    }

    // ---------- keeping up with changes ----------

    private void StartLive(Session s, Node root)
    {
        try
        {
            var live = new LiveWatch(root);
            // the changes are put on screen every few seconds, and only once they add up to something visible
            live.Changed += () => Interlocked.Exchange(ref s.LivePending, 1);
            if (s == _s) _liveTick.Start();
            live.Overflowed += () => Dispatcher.BeginInvoke(() => { s.LiveOverflow = true; if (s == _s) UpdateStatus(); });
            s.Live = live;
        }
        catch (Exception e) { Log.Write(e, "Live watch"); }
    }

    private void LiveTick()
    {
        if (_live is null) { _liveTick.Stop(); return; }
        if (Interlocked.Exchange(ref _s.LivePending, 0) == 0) return;
        _liveBytes += _live.Take();
        // about 40 pixels' worth of the view: smaller changes (a log file growing) wait until they add up
        var view = _view ?? _scan?.Root;
        var pixels = Math.Max(1, _treemap.ActualWidth * _treemap.ActualHeight);
        if (view is not null && _liveBytes < view.Size / pixels * 40)
        {
            UpdateStatus();
            return;
        }
        _liveBytes = 0;
        AfterChange(live: true);
    }

    /// <summary>The tree changed (live update, a delete): the filter, the treemap and the panel follow.</summary>
    private void AfterChange(bool live = false)
    {
        if (_scan is null) return;
        if (_view is not null && !_view.IsInside(_scan.Root)) _view = _scan.Root;
        if (_view is not null && _view.Parent is null && _view != _scan.Root) _view = _scan.Root;
        if (!_filter.IsEmpty) ApplyFilter(redraw: false);
        _compare?.Forget();
        _treemap.Root = _view;
        _treemap.Redraw(TreemapView.QuickFade);
        UpdateBar();
        UpdateStatus();
        RefreshPanel(soft: true, live: live);
    }

    // ---------- moving around ----------

    public void Go(Node node, bool remember = true)
    {
        if (_scan is null) return;
        if (!node.IsFolder) node = node.Parent ?? node;
        if (node == _view && _home.Visibility != Visibility.Visible) return;
        if (remember && _view is not null) { _history.Push(_view); _ahead.Clear(); }
        _view = node;
        _home.Visibility = Visibility.Collapsed;
        if (!_filter.IsEmpty) _filterBar.Visibility = Visibility.Visible;   // hidden while on the drives page
        _treemap.Root = node;
        if (_treemap.Selected is { } sel && !sel.IsInside(node)) _treemap.Selected = null;
        UpdateBar();
        UpdateStatus();
        RefreshPanel();
    }

    private void GoUp()
    {
        if (_view?.Parent is { } p) Go(p);
    }

    private void GoBack()
    {
        if (_home.Visibility == Visibility.Visible && _view is not null) { Go(_view, remember: false); return; }
        while (_history.Count > 0)
        {
            var n = _history.Pop();
            if (_scan is null || !n.IsInside(_scan.Root)) continue;
            if (_view is not null) _ahead.Push(_view);
            Go(n, remember: false);
            return;
        }
    }

    private void GoForward()
    {
        while (_ahead.Count > 0)
        {
            var n = _ahead.Pop();
            if (_scan is null || !n.IsInside(_scan.Root)) continue;
            if (_view is not null) _history.Push(_view);
            Go(n, remember: false);
            return;
        }
    }

    private void Keys()
    {
        void Bind(Key key, ModifierKeys mods, Action run) => InputBindings.Add(new KeyBinding(new Command(run), key, mods));
        Bind(Key.F5, ModifierKeys.None, Rescan);
        Bind(Key.F9, ModifierKeys.None, TogglePanel);
        Bind(Key.F, ModifierKeys.Control, () => ToggleFilter(open: true));
        Bind(Key.F, ModifierKeys.Control | ModifierKeys.Shift, OpenSearch);
        Bind(Key.Left, ModifierKeys.Alt, GoBack);
        Bind(Key.Right, ModifierKeys.Alt, GoForward);
        Bind(Key.Home, ModifierKeys.Alt, ShowHome);
        Bind(Key.T, ModifierKeys.Control, NewTab);
        Bind(Key.W, ModifierKeys.Control, () => CloseTab(_s));
        Bind(Key.Tab, ModifierKeys.Control, () => CycleTab(1));
        Bind(Key.Tab, ModifierKeys.Control | ModifierKeys.Shift, () => CycleTab(-1));
        PreviewKeyDown += (_, e) =>
        {
            if (e.OriginalSource is TextBox) return;
            switch (e.Key)
            {
                case Key.Back: GoUp(); e.Handled = true; break;
                case Key.Escape when _treemap.Selected is not null: _treemap.Selected = null; e.Handled = true; break;
                case Key.Delete when _treemap.Selected is { Flags: not NodeFlags.Free } s: DeleteNode(s); e.Handled = true; break;
                case Key.Enter when _treemap.Selected is { Flags: not NodeFlags.Free } s:
                    if (s.IsFolder) Go(s); else OpenPath(s.Path);
                    e.Handled = true;
                    break;
            }
        };
    }

    // ---------- the status line ----------

    private void UpdateStatus()
    {
        if (_scan is null || _home.Visibility == Visibility.Visible)
        {
            _status.Text = MftScanner.IsAdmin ? "Fast scans are on (running as administrator)." : "Normal scans: restart as administrator (Settings › Scanning) for fast ones.";
            _statusRight.Text = "";
            return;
        }
        var s = _scan;
        var view = _view ?? s.Root;
        var parts = new List<string>
        {
            $"{Fmt.Size(view.Size)} in {Fmt.Count(view.Files)} files and {Fmt.Count(view.Folders)} folders"
        };
        if (!_filter.IsEmpty) parts.Add($"filter shows {Fmt.Size(view.Shown)}");
        if (_compare is not null) parts.Add($"compared with {_compare.Info.When:yyyy-MM-dd HH:mm}");
        _status.Text = string.Join("  ·  ", parts);

        var right = new List<string>();
        if (s.Done)
        {
            right.Add($"{(s.Method == "fast" ? "Fast scan" : "Scan")} took {Fmt.Ago(s.Took)}");
            if (_live is not null) right.Add(_liveOverflow ? "some changes were missed: scan again" : "following changes");
        }
        else if (_scanStop is null) right.Add("scan stopped part-way");
        if (s.DriveTotal > 0) right.Add($"{Fmt.Size(s.DriveFree)} free of {Fmt.Size(s.DriveTotal)}");
        _statusRight.Text = string.Join("  ·  ", right);
    }

    // ---------- settings ----------

    private void OpenSettings()
    {
        SettingsKit.Show(this, null,
            new SettingsSection("Scanning", G.Search, ScanSettings),
            new SettingsSection("Treemap", G.Chart, TreemapSettings));
    }

    private UIElement ScanSettings()
    {
        var page = SettingsKit.Stack(SettingsKit.Heading("Speed", first: true));
        var note = MftScanner.IsAdmin
            ? "DiskDeck is running as administrator, so NTFS drives are scanned by reading their file table: a whole drive in seconds."
            : "DiskDeck is running without admin rights, so drives are scanned folder by folder (slower).";
        page.Children.Add(SettingsKit.Card("Fast scans", note, null,
            MftScanner.IsAdmin ? null : SettingsKit.CardButton("Restart as administrator", () => App.Current.RestartAsAdmin())));
        page.Children.Add(SettingsKit.Switch("Ask for admin rights when DiskDeck starts", "Windows asks each time; say No to run with normal scans.",
            Store.Current.AskAdmin, v => Store.Update(x => x.AskAdmin = v)));
        page.Children.Add(SettingsKit.Heading("After a scan"));
        page.Children.Add(SettingsKit.Switch("Follow changes live", "Files that are added, deleted or grow show up in the treemap without scanning again.",
            Store.Current.FollowChanges, v =>
            {
                Store.Update(x => x.FollowChanges = v);
                if (!v) { _live?.Dispose(); _live = null; _liveTick.Stop(); }
                else if (_scan is { Done: true } sc && _live is null) StartLive(_s, sc.Root);
                UpdateStatus();
            }));
        page.Children.Add(SettingsKit.Card("Snapshots", $"Saved scans are kept in {Paths.Snapshots}.", null,
            SettingsKit.CardButton("Open the folder", () => { Directory.CreateDirectory(Paths.Snapshots); OpenPath(Paths.Snapshots); })));
        return page;
    }

    private UIElement TreemapSettings()
    {
        var page = SettingsKit.Stack(SettingsKit.Heading("Look", first: true));
        page.Children.Add(SettingsKit.Switch("Names on files", "Big enough blocks show the file's name and size.", Store.Current.FileLabels, v =>
        {
            Store.Update(x => x.FileLabels = v);
            _treemap.Labels = v;
            _treemap.Redraw();
        }));
        page.Children.Add(SettingsKit.Switch("Shaded blocks", "A soft light-to-dark shade on every file block (off: flat colors).", Store.Current.Shaded, v =>
        {
            Store.Update(x => x.Shaded = v);
            _treemap.Shaded = v;
            _treemap.Redraw();
        }));
        page.Children.Add(SettingsKit.Switch("Free space block", "A whole drive's map shows its free space as one more block.", Store.Current.ShowFree, v =>
        {
            Store.Update(x => x.ShowFree = v);
            UpdateFree();
            _treemap.Redraw(TreemapView.QuickFade, resort: true);
        }));
        page.Children.Add(SettingsKit.Switch("Snapshot after each scan", "Keeps the last 10 for each folder (one per hour), so you can always compare with an earlier scan.", Store.Current.AutoSnapshots, v => Store.Update(x => x.AutoSnapshots = v)));
        page.Children.Add(SettingsKit.Switch("Explorer right-click", "Adds \"Open in DiskDeck\" to folders and drives in Explorer.", ExplorerMenu.IsOn, ExplorerMenu.Set));
        page.Children.Add(SettingsKit.Heading("Colors"));
        var legend = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (Kind k in Enum.GetValues<Kind>())
            legend.Children.Add(Swatch(k, Types.KindName(k), new Thickness(0, 0, 18, 8)));
        page.Children.Add(SettingsKit.Card("What the colors mean", "Every file is colored by its kind.", legend));
        return page;
    }

    private static StackPanel Swatch(Kind k, string label, Thickness margin)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = margin };
        row.Children.Add(new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(3), Background = Palette.KindBrush(k), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Text = label, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 13 });
        return row;
    }

    // ---------- small helpers ----------

    public static void OpenPath(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception e) { Log.Write(e, "Open " + path); }
    }

    public static void ShowInExplorer(string path)
    {
        try { Process.Start("explorer.exe", $"/select,\"{path}\""); }
        catch (Exception e) { Log.Write(e, "Explorer " + path); }
    }

    private static void RememberRecent(string path)
    {
        if (path.Length <= 3) return;
        Store.Update(x =>
        {
            x.RecentFolders.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            x.RecentFolders.Insert(0, path);
            if (x.RecentFolders.Count > 8) x.RecentFolders.RemoveRange(8, x.RecentFolders.Count - 8);
        });
    }
}
