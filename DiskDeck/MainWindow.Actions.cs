using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DiskDeck.Scan;
using DiskDeck.Services;
using DiskDeck.Treemap;

namespace DiskDeck;

/// <summary>The filter bar, the right-click menu, deleting, and snapshots.</summary>
internal sealed partial class MainWindow
{
    private Filter _filter { get => _s.Filter; set => _s.Filter = value; }
    private Comparison? _compare { get => _s.Compare; set => _s.Compare = value; }
    private readonly Border _filterBar = new();
    private readonly TextBox _pattern = new() { Width = 320, FontSize = 13 };
    private readonly ComboBox _minSize = new() { Width = 150, Margin = new Thickness(8, 0, 0, 0) };
    private readonly ComboBox _age = new() { Width = 210, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBlock _filterResult = new() { Foreground = Ui.R("Muted"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
    private readonly DispatcherTimer _filterDelay = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private bool _filterQuiet;

    // ---------- the filter ----------

    /// <summary>Shown over the map when the filter lets nothing through.</summary>
    private readonly TextBlock _noMatch = new()
    {
        Text = "No items match your search", FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Visibility = Visibility.Collapsed,
    };

    private UIElement FilterBar()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Ui.Glyph(G.Search, 15));
        var hint = Ui.HintBox(_pattern, "Search, e.g. one pace or *.mp4 *.mkv");
        hint.Margin = new Thickness(10, 0, 0, 0);
        row.Children.Add(hint);
        foreach (var (label, _) in Filter.Sizes) _minSize.Items.Add(label);
        foreach (var (label, _) in Filter.Ages) _age.Items.Add(label);
        _minSize.SelectedIndex = 0;
        _age.SelectedIndex = 0;
        Ui.AutomationName(_minSize, "Smallest size");
        Ui.AutomationName(_age, "Age");
        row.Children.Add(_minSize);
        row.Children.Add(_age);
        var clear = Ui.Button(G.Close, "Clear", () => { ResetFilterBar(); FilterChanged(); });
        clear.Margin = new Thickness(8, 0, 0, 0);
        row.Children.Add(clear);
        row.Children.Add(_filterResult);

        _pattern.TextChanged += (_, _) => { if (!_filterQuiet) { _filterDelay.Stop(); _filterDelay.Start(); } };
        _filterDelay.Tick += (_, _) => { _filterDelay.Stop(); FilterChanged(); };
        _minSize.SelectionChanged += (_, _) => { if (!_filterQuiet) FilterChanged(); };
        _age.SelectionChanged += (_, _) => { if (!_filterQuiet) FilterChanged(); };
        _pattern.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape) { ResetFilterBar(); FilterChanged(); ToggleFilter(open: false); e.Handled = true; }
            if (e.Key == System.Windows.Input.Key.Enter) { _filterDelay.Stop(); FilterChanged(); e.Handled = true; }
        };

        _filterBar.Child = row;
        _filterBar.Padding = new Thickness(14, 8, 14, 8);
        _filterBar.Margin = new Thickness(10, 0, 10, 8);
        _filterBar.CornerRadius = new CornerRadius(10);
        _filterBar.SetResourceReference(Border.BackgroundProperty, "Panel");
        _filterBar.Visibility = Visibility.Collapsed;
        return _filterBar;
    }

    private void ToggleFilter(bool? open = null)
    {
        if (_scan is null || (open != false && _home.Visibility == Visibility.Visible)) return;
        var show = open ?? _filterBar.Visibility != Visibility.Visible;
        _filterBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) Dispatcher.BeginInvoke(() => { _pattern.Focus(); _pattern.SelectAll(); }, DispatcherPriority.Input);
    }

    private void ResetFilterBar()
    {
        _filterQuiet = true;
        _pattern.Text = "";
        _minSize.SelectedIndex = 0;
        _age.SelectedIndex = 0;
        _filterQuiet = false;
        _filterResult.Text = "";
    }

    private void FilterChanged()
    {
        _filter = new Filter(_pattern.Text, Filter.Sizes[Math.Max(0, _minSize.SelectedIndex)].Bytes, Filter.Ages[Math.Max(0, _age.SelectedIndex)].Days);
        ApplyFilter(redraw: true);
    }

    private void ApplyFilter(bool redraw)
    {
        if (_scan is null) return;
        if (_filter.IsEmpty)
        {
            _treemap.Filtered = false;
            _filterResult.Text = "";
            _noMatch.Visibility = Visibility.Collapsed;
        }
        else
        {
            var (bytes, files) = _filter.Apply(_scan.Root, DateTime.Now);
            _treemap.Filtered = true;
            _filterResult.Text = files == 0 ? "No matches" : $"{Fmt.Count(files)} files, {Fmt.Size(bytes)}";
            _noMatch.Visibility = files == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        if (!redraw) return;
        _treemap.Redraw(TreemapView.QuickFade, resort: true);
        UpdateStatus();
        RefreshPanel();
    }

    // ---------- right-click ----------

    private ContextMenu NodeMenu(Node n)
    {
        var menu = new ContextMenu();
        if (n.IsFolder && n != _view) menu.Items.Add(Ui.Item("Zoom in", () => Go(n), G.ZoomIn, "Double-click"));
        if (_view?.Parent is not null && n == _view) menu.Items.Add(Ui.Item("Up one level", GoUp, G.Up, "Backspace"));
        menu.Items.Add(Ui.Item("Open", () => OpenPath(n.Path), G.Open));
        menu.Items.Add(Ui.Item("Show in Explorer", () => ShowInExplorer(n.Path), G.FolderOpen));
        menu.Items.Add(Ui.Item("Copy path", () => CopyPath(n), G.Copy));
        if (n.IsFolder) menu.Items.Add(Ui.Item("Scan this folder on its own", () => StartScan(n.Path), G.Search));
        if (n.IsFolder && _scan is { Done: true }) menu.Items.Add(Ui.Item("Refresh this folder", () => RefreshFolder(n), G.Refresh));
        if (n.IsFolder && n.Children is { Length: > 0 } kids)
            menu.Items.Add(Ui.Item("Export contents to CSV…", () => ExportCsv(kids.OrderByDescending(c => c.Size), n.Name + " contents"), G.Save));
        if (n.Parent is not null)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Ui.Item("Delete to the Recycle Bin…", () => DeleteNode(n), G.Delete, "Del"));
        }
        menu.PlacementTarget = this;
        return menu;
    }

    /// <summary>Writes nodes as a CSV file (path, kind, size, files, folders, modified) to where the user picks.</summary>
    private void ExportCsv(IEnumerable<Node> nodes, string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export to CSV", Filter = "CSV file (*.csv)|*.csv", DefaultExt = ".csv",
            FileName = new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim() + ".csv"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            using var w = new StreamWriter(dialog.FileName, false, new System.Text.UTF8Encoding(true));
            w.WriteLine("Path,Kind,Size (bytes),Size,Files,Folders,Modified");
            foreach (var n in nodes)
                w.WriteLine(string.Join(",", Csv(n.Path), n.IsFolder ? "Folder" : "File", n.Size, Csv(Fmt.Size(n.Size)),
                    n.IsFolder ? n.Files : 0, n.IsFolder ? n.Folders : 0, Fmt.Date(n.Modified)));
        }
        catch (Exception e) { Log.Write(e, "Export"); Dialog.Tell(this, "Export failed", e.Message); }
    }

    private static string Csv(string v) => v.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;

    private static void CopyPath(Node n)
    {
        try { Clipboard.SetText(n.Path); } catch (Exception e) { Log.Write(e, "Copy path"); }
    }

    private async void RefreshFolder(Node n)
    {
        await Busy($"Scanning {n.Name} again…", () => FolderScanner.Rescan(n), "Refresh folder");
        AfterChange();
    }

    /// <summary>Runs <paramref name="work"/> off the window's thread with the busy pill showing.</summary>
    private async Task Busy(string text, Action work, string logAs)
    {
        try
        {
            _pill.Visibility = Visibility.Visible;
            _pillBar.IsIndeterminate = true;
            _pillText.Text = text;
            await Task.Run(work);
        }
        catch (Exception e) { Log.Write(e, logAs); }
        finally { _pill.Visibility = Visibility.Collapsed; }
    }

    private IntPtr Hwnd => new System.Windows.Interop.WindowInteropHelper(this).Handle;

    // ---------- deleting ----------

    private void DeleteNode(Node n)
    {
        if (n.Parent is null || n.Flags == NodeFlags.Free) return;
        var what = n.IsFolder ? $"the folder \"{n.Name}\" ({Fmt.Size(n.Size)}, {Fmt.Count(n.Files)} files)" : $"\"{n.Name}\" ({Fmt.Size(n.Size)})";
        var noBin = Recycle.NoBin(n.Path, n.Size);
        if (noBin is null
                ? !Dialog.Confirm(this, "Delete to the Recycle Bin?", $"Moves {what} to the Recycle Bin.\n\n{n.Path}", "Delete")
                : !Dialog.Confirm(this, "Delete permanently?", $"{noBin}\n\nDeletes {what} permanently: it can't be brought back.\n\n{n.Path}", "Delete permanently"))
            return;
        try
        {
            Recycle.Delete(Hwnd, n.Path, permanently: noBin is not null);
        }
        catch (Exception e)
        {
            Log.Write(e, "Delete " + n.Path);
            Dialog.Tell(this, "It couldn't be deleted", e.Message);
            return;
        }
        // partly deleted, or cancelled: list its folder again
        if (!Forget(n) && n.Parent is { } p) LiveWatch.Refresh(p);
        AfterChange();
    }

    /// <summary>When <paramref name="n"/> is gone from the disk, takes it out of the tree (and out of the view and selection).</summary>
    private bool Forget(Node n)
    {
        if (n.IsFolder ? Directory.Exists(n.Path) : File.Exists(n.Path)) return false;
        if (_view is not null && _view.IsInside(n)) _view = n.Parent;
        if (_treemap.Selected is { } s && s.IsInside(n)) _treemap.Selected = null;
        LiveWatch.Remove(n);
        return true;
    }

    // ---------- snapshots ----------

    private ContextMenu SnapshotMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _snapButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        if (_scan is { Done: true } scan)
            menu.Items.Add(Ui.Item($"Save a snapshot of {scan.Root.Name}", SaveSnapshot, G.Camera));
        else
            menu.Items.Add(Ui.Item(_scan is null ? "Scan something to save a snapshot" : "Wait for the scan to finish to save a snapshot", () => { }, G.Camera, enabled: false));

        var all = Snapshots.List(Paths.Snapshots);
        var mine = _scan is null ? [] : all.Where(s => string.Equals(s.Root.TrimEnd('\\'), _scan.Root.Name.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)).ToList();
        if (_compare is not null)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Ui.Item("Stop comparing", ClearCompare, G.Close));
        }
        if (mine.Count > 0)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = "Compare with…", IsEnabled = false });
            foreach (var s in mine.Take(12))
            {
                var label = $"{s.When:yyyy-MM-dd HH:mm}  ·  {Fmt.Size(s.Size)}{(s.Note == "auto" ? "  ·  auto" : "")}";
                var item = Ui.Item(label, () => Compare(s), G.History, enabled: _scan is { Done: true });
                if (_compare?.Info.File == s.File) item.IsChecked = true;
                menu.Items.Add(item);
            }
        }
        if (all.Count > 0)
        {
            menu.Items.Add(new Separator());
            var del = new MenuItem { Header = Ui.IconText(G.Delete, "Delete a snapshot") };
            foreach (var s in all.Take(20))
            {
                var file = s.File;
                del.Items.Add(Ui.Item($"{s.Root}  ·  {s.When:yyyy-MM-dd HH:mm}", () =>
                {
                    if (!Dialog.Confirm(this, "Delete this snapshot?", $"{s.Root}, saved {s.When:yyyy-MM-dd HH:mm}.", "Delete")) return;
                    try { File.Delete(file); } catch (Exception e) { Log.Write(e, "Delete snapshot"); }
                    if (_compare?.Info.File == file) ClearCompare();
                }));
            }
            menu.Items.Add(del);
        }
        return menu;
    }

    private async void SaveSnapshot()
    {
        if (_scan is not { Done: true } scan) return;
        try
        {
            await Task.Run(() => Snapshots.Save(scan.Root, scan.When, Paths.Snapshots));
            Dialog.Tell(this, "Snapshot saved", $"{scan.Root.Name} as it was at {scan.When:HH:mm} ({Fmt.Size(scan.Root.Size)}). Scan it again some other day and compare it with this one from the clock button.");
        }
        catch (Exception e)
        {
            Log.Write(e, "Save snapshot");
            Dialog.Tell(this, "The snapshot couldn't be saved", e.Message);
        }
    }

    private const int AutoKeep = 10;

    /// <summary>Saves a snapshot marked "auto" after a full scan; one per folder per hour (a newer one replaces it),
    /// the last <see cref="AutoKeep"/> per folder are kept. Snapshots saved by hand are never removed.</summary>
    private static async void AutoSnapshot(ScanResult scan)
    {
        try
        {
            await Task.Run(() =>
            {
                bool Same(SnapInfo s) => s.Note == "auto" && string.Equals(s.Root.TrimEnd('\\'), scan.Root.Name.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
                var old = Snapshots.List(Paths.Snapshots).Where(Same).ToList();   // newest first
                foreach (var s in old.Where(s => (scan.When - s.When).Duration() < TimeSpan.FromHours(1)).Concat(old.Skip(AutoKeep - 1)).Distinct())
                    File.Delete(s.File);
                Snapshots.Save(scan.Root, scan.When, Paths.Snapshots, "auto");
            });
        }
        catch (Exception e) { Log.Write(e, "Automatic snapshot"); }
    }

    private async void Compare(SnapInfo info)
    {
        if (_scan is not { Done: true } scan) return;
        try
        {
            var (loaded, root) = await Task.Run(() => Snapshots.Load(info.File));
            if (_scan != scan) return;
            _compare = new Comparison(scan.Root, root, loaded);
            _treemap.Paint = _compare.Paint;
            _treemap.Redraw(TreemapView.QuickFade);
            Store.Update(x => x.PanelTab = "changes");
            if (_panel.Visibility != Visibility.Visible) TogglePanel();
            UpdateStatus();
            RefreshPanel();
        }
        catch (Exception e)
        {
            Log.Write(e, "Load snapshot");
            Dialog.Tell(this, "The snapshot couldn't be read", e.Message);
        }
    }

    private void ClearCompare()
    {
        if (_compare is null) return;
        _compare = null;
        _treemap.Paint = null;
        _treemap.Redraw(TreemapView.QuickFade);
        if (Store.Current.PanelTab == "changes") Store.Update(x => x.PanelTab = "details");
        UpdateStatus();
        RefreshPanel();
    }
}
