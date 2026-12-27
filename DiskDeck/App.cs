using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using DeckUpdates;
using DiskDeck.Scan;
using DiskDeck.Services;

// it can run as administrator: Windows' DLLs are never looked for next to the exe
[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]

namespace DiskDeck;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (FolderWindow.Asked(args)) return 0;
        // a quoted drive root ("C:\") reaches us as C:" (the backslash escaped the quote): make it C:\ again
        args = [.. args.Select(a => a.TrimEnd('"') is var t && t.Length == 2 && t[1] == ':' ? t + "\\" : a)];
        if (Admin.Harden(args)) return 0;
        Updater.Init("DiskDeck", Paths.Data, args, enabled: !Paths.TestCopy);

        if (args.Length == 3 && args[0] == "--check-fast") { FastCheck.Run(args[1], args[2]); return 0; }

        // the fast scan reads the drive's file table, which needs admin rights: ask Windows (a UAC prompt) unless turned off,
        // a test copy, or the user already said No
        if (!MftScanner.IsAdmin && !Paths.TestCopy && Store.Current.AskAdmin
            && !args.Contains("--limited", StringComparer.OrdinalIgnoreCase) && Elevate(args))
            return 0;

        var app = new App(args);
        app.Run();
        return 0;
    }

    /// <summary>Starts DiskDeck again as administrator; false when the user said No (or it failed).</summary>
    public static bool Elevate(IEnumerable<string> args)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, string.Join(" ", args.Where(a => a != "--limited").Select(a => "\"" + (a.EndsWith('\\') ? a + "\\" : a) + "\"")))
            {
                UseShellExecute = true,
                Verb = "runas"
            });
            return true;
        }
        catch (Win32Exception e)
        {
            if (e.NativeErrorCode != 1223) Log.Write(e, "Elevate");
            return false;
        }
    }
}

/// <summary>DiskDeck: where a drive's space went, as a treemap. Offline, one window.</summary>
internal sealed class App(string[] args) : Application
{
    public new static App Current => (App)Application.Current;

    private MainWindow? _window;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/DiskDeck;component/Theme.xaml") });
        Updater.Start(this, e.Args, quiet: false, then: Begin);
    }

    private void Begin()
    {
        Ui.DarkTextMenus();
        DispatcherUnhandledException += (_, x) =>
        {
            Log.Write(x.Exception, "UI");
            x.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, x) => { Log.Write(x.Exception, "Task"); x.SetObserved(); };
        SettingsKit.Rights = new("As administrator NTFS drives are scanned by reading their file table: a whole drive in seconds.",
            () => Store.Current.AskAdmin, on => Store.Update(x => x.AskAdmin = on), () => RestartAsAdmin());
        _window = new MainWindow();
        MainWindow = _window;
        _window.Show();
        Updater.AfterStart(_window);
        ExplorerMenu.Repair();
        SettingsKit.BeforeUninstall = () => ExplorerMenu.Set(false);
        // "DiskDeck.exe D:\Games" scans that folder straight away
        var path = args.FirstOrDefault(a => !a.StartsWith("--") && System.IO.Directory.Exists(a));
        if (path is not null) _window.StartScan(path);
    }

    /// <summary>Starts again as administrator (the user is asked), then this one exits.</summary>
    public void RestartAsAdmin(string? scan = null)
    {
        if (Paths.TestCopy || !Program.Elevate(scan is null ? [] : [scan])) return;
        Shutdown();
    }
}
