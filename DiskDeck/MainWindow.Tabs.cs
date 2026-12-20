using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DiskDeck.Scan;

namespace DiskDeck;

// Tabs: each Session holds one scan with its own view, history, filter, comparison and live watch.
internal partial class MainWindow
{
    // in the top bar after the scan-again button: one tab per drive or folder (always shown, like Explorer), + after them
    private readonly StackPanel _tabStrip = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };

    private void UpdateTabs()
    {
        _tabStrip.Children.Clear();
        foreach (var t in _sessions)
        {
            var current = t == _s;
            var root = t.Scan?.Root;
            var glyph = root is null ? G.Home : root.Parent is null && root.Name.TrimEnd('\\').EndsWith(':') ? G.Drive : G.Folder;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var icon = Ui.Glyph(glyph, 13, Ui.R(current ? "Accent" : "Muted"));
            icon.Margin = new Thickness(0, 0, 7, 0);
            icon.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(icon);
            row.Children.Add(new TextBlock
            {
                Text = t.Title + (t.ScanStop is not null ? " …" : ""), MaxWidth = 150, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5, FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal
            });
            var close = Ui.IconButton(G.Close, "Close tab " + t.Title, () => CloseTab(t), 9, "Close tab (Ctrl+W)");
            close.Width = 22;
            close.Height = 22;
            close.Margin = new Thickness(6, 0, 0, 0);
            row.Children.Add(close);
            var tab = new Button
            {
                Content = row, Padding = new Thickness(10, 3, 4, 3), Margin = new Thickness(0, 0, 4, 0), Height = 32, Focusable = false,
                ToolTip = root?.Path ?? "Drives and folders"
            };
            if (current) tab.SetResourceReference(BackgroundProperty, "Panel");
            else tab.Background = Brushes.Transparent;
            Ui.AutomationName(tab, "Tab " + t.Title);
            tab.Click += (_, _) => SwitchTo(t);
            tab.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) CloseTab(t); };
            tab.PreviewMouseLeftButtonDown += (_, e) => { _dragTab = t; _dragStart = e.GetPosition(_tabStrip); };
            _tabStrip.Children.Add(tab);
        }
        _tabStrip.Children.Add(Ui.IconButton(G.Add, "New tab", NewTab, 13, "New tab (Ctrl+T)"));
    }

    private void NewTab()
    {
        var t = new Session();
        _sessions.Add(t);   // at the end, next to the + (like a browser)
        SwitchTo(t);
    }

    // dragging a tab sideways moves it; the strip holds the mouse so the tab element can move under it
    private Session? _dragTab;
    private Point _dragStart;
    private bool _dragging;

    private void HookTabDrag()
    {
        _tabStrip.PreviewMouseMove += (_, e) =>
        {
            if (_dragTab is null || e.LeftButton != MouseButtonState.Pressed) return;
            var x = e.GetPosition(_tabStrip).X;
            if (!_dragging)
            {
                if (Math.Abs(x - _dragStart.X) < 6) return;
                _dragging = true;
                _tabStrip.CaptureMouse();
            }
            var i = _sessions.IndexOf(_dragTab);
            if (i < 0) return;
            var me = (FrameworkElement)_tabStrip.Children[i];
            foreach (var j in new[] { i - 1, i + 1 })
            {
                if (j < 0 || j >= _sessions.Count) continue;
                var other = (FrameworkElement)_tabStrip.Children[j];
                var center = other.TranslatePoint(default, _tabStrip).X + other.ActualWidth / 2;
                // past the neighbour's middle: after the swap its middle is on the other side of the mouse, so no flip-flop
                var go = j > i ? x > center : x < center;
                if (!go) continue;
                _sessions.RemoveAt(i);
                _sessions.Insert(j, _dragTab);
                _tabStrip.Children.RemoveAt(i);
                _tabStrip.Children.Insert(j, me);
                break;
            }
        };
        _tabStrip.PreviewMouseLeftButtonUp += (_, e) =>
        {
            var t = _dragTab;
            _dragTab = null;
            if (!_dragging) return;
            _dragging = false;
            _tabStrip.ReleaseMouseCapture();
            e.Handled = true;
            if (t is not null && t != _s) SwitchTo(t); else UpdateTabs();
        };
        _tabStrip.LostMouseCapture += (_, e) => { if (_dragging && e.OriginalSource == _tabStrip) { _dragging = false; _dragTab = null; UpdateTabs(); } };
    }

    private void CloseTab(Session t)
    {
        var i = _sessions.IndexOf(t);
        if (i < 0) return;
        t.Close();
        _sessions.RemoveAt(i);
        if (_sessions.Count == 0) _sessions.Add(new Session());
        if (t == _s) SwitchTo(_sessions[Math.Min(i, _sessions.Count - 1)], save: false);
        else UpdateTabs();
    }

    private void CycleTab(int step)
    {
        if (_sessions.Count < 2) return;
        SwitchTo(_sessions[(_sessions.IndexOf(_s) + step + _sessions.Count) % _sessions.Count]);
    }

    private void SwitchTo(Session t, bool save = true)
    {
        if (t == _s && save) return;
        if (save)
        {
            _s.Selected = _treemap.Selected;
            _s.FilterText = _pattern.Text;
            _s.FilterSize = _minSize.SelectedIndex;
            _s.FilterAge = _age.SelectedIndex;
        }
        _s = t;
        _detailsOf = null;
        _heavyAt = default;

        _filterQuiet = true;
        _pattern.Text = t.FilterText;
        _minSize.SelectedIndex = Math.Max(0, t.FilterSize);
        _age.SelectedIndex = Math.Max(0, t.FilterAge);
        _filterQuiet = false;
        _filterResult.Text = "";
        _filterBar.Visibility = t.Filter.IsEmpty ? Visibility.Collapsed : Visibility.Visible;

        if (t.ScanStop is not null)
        {
            _pill.Visibility = Visibility.Visible;
            _pillBar.IsIndeterminate = t.Progress is not { Fraction: >= 0 };
            _tick.Start();
        }
        else { _pill.Visibility = Visibility.Collapsed; _tick.Stop(); }
        if (t.Live is not null) _liveTick.Start(); else _liveTick.Stop();

        if (t.Scan is null && t.ScanStop is null) { _treemap.Root = null; ShowHome(); }
        else
        {
            _home.Visibility = Visibility.Collapsed;
            UpdateFree();
            _treemap.Paint = t.Compare is { } c ? c.Paint : null;
            _treemap.Filtered = !t.Filter.IsEmpty;
            _treemap.Root = t.View;
            _treemap.Redraw(resort: true);
            _treemap.Selected = t.Selected;
            if (!t.Filter.IsEmpty) ApplyFilter(redraw: true);
        }
        UpdateBar();
        UpdateStatus();
        RefreshPanel();
        UpdateTabs();
    }
}
