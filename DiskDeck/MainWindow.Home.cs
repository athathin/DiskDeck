using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DiskDeck.Scan;
using DiskDeck.Services;

namespace DiskDeck;

/// <summary>The drives page: every drive as a card with how full it is, a folder picker, recent folders.</summary>
internal sealed partial class MainWindow
{
    private void ShowHome()
    {
        var page = new StackPanel { Margin = new Thickness(28, 22, 28, 28), MaxWidth = 1100, HorizontalAlignment = HorizontalAlignment.Stretch };

        if (_scan is not null && _view is not null)
        {
            var back = Ui.LeftButton(G.Back, $"Back to {_view.Name}", () => GoBack(), "AccentButton", margin: new Thickness(0, 0, 0, 22));
            page.Children.Add(back);
        }

        page.Children.Add(Ui.Heading("Drives", 20));
        page.Children.Add(Ui.Muted(MftScanner.IsAdmin
            ? "Pick one to see where its space went. NTFS drives are scanned in seconds by reading their file table."
            : "Pick one to see where its space went. Running without admin rights: drives are scanned folder by folder.", 13, new Thickness(0, 4, 0, 16)));
        if (!MftScanner.IsAdmin && !Paths.TestCopy)
            page.Children.Add(Ui.LeftButton(G.Shield, DeckUpdates.SettingsKit.RestartAsAdmin, () => App.Current.RestartAsAdmin(), margin: new Thickness(0, 0, 0, 16)));

        var drives = new WrapPanel();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady) continue;
                drives.Children.Add(DriveCard(d));
            }
            catch { }
        }
        page.Children.Add(drives);

        page.Children.Add(Ui.Heading("A folder", 20));
        page.Children.Add(Ui.Muted("Scans just that folder and everything in it.", 13, new Thickness(0, 4, 0, 14)));
        var pick = Ui.LeftButton(G.FolderOpen, "Choose a folder…", PickFolder);
        page.Children.Add(pick);

        var recent = Store.Current.RecentFolders.Where(Directory.Exists).ToList();
        if (recent.Count > 0)
        {
            var list = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
            foreach (var path in recent)
            {
                var b = new Button
                {
                    Content = Ui.IconText(G.Folder, path), HorizontalAlignment = HorizontalAlignment.Left, HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = Brushes.Transparent, Padding = new Thickness(10, 6, 12, 6), Margin = new Thickness(0, 0, 0, 2)
                };
                b.Click += (_, _) => StartScan(path);
                Ui.AutomationName(b, path);
                list.Children.Add(b);
            }
            page.Children.Add(Ui.Label("Recent", 18));
            page.Children.Add(list);
        }

        var snaps = Snapshots.List(Paths.Snapshots);
        page.Children.Add(new Border { Height = 18 });
        page.Children.Add(Ui.Heading("Snapshots", 20));
        page.Children.Add(Ui.Muted(snaps.Count > 0
            ? "Saved scans. Scan the same place again, then compare it with one of these (the clock button at the top)."
            : "None saved yet. Save one from the clock button at the top after a scan.", 13, new Thickness(0, 4, 0, 10)));
        foreach (var s in snaps.Take(6))
            page.Children.Add(new TextBlock { Text = $"{s.Root}   ·   {s.When:yyyy-MM-dd HH:mm}   ·   {Fmt.Size(s.Size)}", Foreground = Ui.R("Muted"), Margin = new Thickness(4, 2, 0, 2) });
        var open = Ui.LeftButton(G.FolderOpen, "Open the snapshots folder", () => { Directory.CreateDirectory(Paths.Snapshots); OpenPath(Paths.Snapshots); }, margin: new Thickness(0, 10, 0, 0));
        page.Children.Add(open);

        _home.Child = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _home.Visibility = Visibility.Visible;
        _filterBar.Visibility = Visibility.Collapsed;   // the search is for a scan, not the drives page
        UpdateBar();
        UpdateStatus();
    }

    private Border DriveCard(DriveInfo d)
    {
        var total = d.TotalSize;
        var free = d.TotalFreeSpace;
        var used = total - free;
        var fraction = total > 0 ? (double)used / total : 0;
        var label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.DriveType switch
        {
            DriveType.Removable => "USB drive",
            DriveType.Network => "Network drive",
            DriveType.CDRom => "Disc",
            _ => "Local disk"
        } : d.VolumeLabel;
        var fast = MftScanner.CanUse(d.Name);

        var panel = new StackPanel();
        var head = new DockPanel();
        var glyph = Ui.Glyph(d.DriveType == DriveType.Removable ? G.Usb : G.Drive, 26, Ui.R("Accent"));
        glyph.Margin = new Thickness(0, 0, 12, 0);
        head.Children.Add(glyph);
        var names = new StackPanel();
        names.Children.Add(new TextBlock { Text = $"{label} ({d.Name.TrimEnd('\\')})", FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        names.Children.Add(new TextBlock { Text = $"{d.DriveFormat}{(fast ? "  ·  fast scan" : "")}", FontSize = 12, Foreground = Ui.R("Muted") });
        head.Children.Add(names);
        panel.Children.Add(head);

        var track = new Grid { Height = 8, Margin = new Thickness(0, 14, 0, 8) };
        track.Children.Add(new Border { CornerRadius = new CornerRadius(4), Background = Ui.R("Line") });
        var fill = new Border { CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left, Background = Ui.R(fraction > 0.9 ? "Danger" : fraction > 0.75 ? "Warn" : "Accent") };
        track.SizeChanged += (_, _) => fill.Width = Math.Max(8, track.ActualWidth * fraction);
        track.Children.Add(fill);
        panel.Children.Add(track);
        panel.Children.Add(new TextBlock { Text = $"{Fmt.Size(free)} free of {Fmt.Size(total)}", FontSize = 12.5, Foreground = Ui.R("Muted") });

        var card = Ui.CardBorder(panel, new Thickness(18, 16, 18, 16));
        card.Width = 300;
        card.Margin = new Thickness(0, 0, 14, 14);
        card.Cursor = Cursors.Hand;
        card.MouseEnter += (_, _) => card.Background = Ui.R("CardHover");
        card.MouseLeave += (_, _) => card.Background = Ui.R("Panel");
        card.MouseLeftButtonUp += (_, _) => StartScan(d.Name);
        card.ToolTip = $"Scan {d.Name}";
        return card;
    }

    private void PickFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder to scan" };
        if (dialog.ShowDialog(this) == true) StartScan(dialog.FolderName);
    }
}
