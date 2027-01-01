global using System.IO;
global using static PaxTrack.Ui;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;

namespace PaxTrack;

// The Mac counterpart of Source/App.cs. Arguments and exit codes match the Windows desk.
internal sealed partial class App : Application
{
    // A signed bundle is read-only, so everything the desk writes goes to the user's Library.
    // A development host keeps the Windows layout: data beside the application folder.
    static readonly string Portable = Directory.GetParent(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))!.FullName;
    static readonly string Library = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library");
    internal static readonly string EvidenceFolder = OperatingSystem.IsMacOS()
        ? Path.Combine(Library, "Logs", "PaxTrack", "Evidence") : Path.Combine(Portable, "Evidence");
    static readonly string scratchFolder = OperatingSystem.IsMacOS()
        ? Path.Combine(Library, "Caches", "PaxTrack", "Diagnostics") : Path.Combine(Portable, "Build", "Diagnostics");
    static readonly string userData = OperatingSystem.IsMacOS()
        ? Path.Combine(Library, "Application Support", "PaxTrack") : Path.Combine(Portable, "Data");

    internal static string VerifyMode { get; set; } = "";
    internal static bool Testing => VerifyMode.Length > 0;
    internal static readonly string RunFolder = Path.Combine(EvidenceFolder, "Launcher");
    static readonly string runId = Guid.NewGuid().ToString("N");
    internal static string Scratch => Path.Combine(scratchFolder, VerifyMode switch
    {
        "--verify-crash" or "--verify-restart" => "Restart",
        "--verify-soak" => "Soak",
        _ => "Run-" + runId
    });
    internal static string DataFolder => Testing ? Path.Combine(Scratch, "Data") : userData;

    internal static SessionFiles? session;
    static Desk? desk;

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0)
        {
            if (args.Length != 1 || args[0] is not ("--verify" or "--verify-crash" or "--verify-restart" or "--verify-soak" or
                "--verify-service" or "--verify-service-quick" or "--verify-views" or "--verify-mac")) return 64;
            VerifyMode = args[0];
        }
        try
        {
            if (Testing) Directory.CreateDirectory(RunFolder);
            using var files = session = new SessionFiles(DataFolder);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => desk?.ShutdownAudio();
            int result = AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont()
                .With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter" })
                .StartWithClassicDesktopLifetime([], ShutdownMode.OnMainWindowClose);
            desk?.ShutdownAudio();
            if (result == 0 && desk is { CanCloseCleanly: true }) files.Complete();
            return result;
        }
        catch (Exception e)
        {
            desk?.ShutdownAudio();
            RecordFault(e);
            if (!Testing) Cocoa.Alert("PaxTrack could not open", e.Message + "\n\nMove PaxTrack to the Applications folder on this Mac before opening it.");
            return 18;
        }
    }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life && session != null)
        {
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                desk?.ShutdownAudio();
                RecordFault(e.Exception);
                e.Handled = true;
                if (!Testing) Cocoa.Alert("PaxTrack", "Output stopped. Reopen PaxTrack to recover the last saved set.\n\n" + e.Exception.Message);
                Quit(19);
            };
            life.MainWindow = desk = new Desk(session);
            desk.BuildMenus(this);
        }
        base.OnFrameworkInitializationCompleted();
    }

    internal static void Quit(int code) => (Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown(code);

    internal static void RecordFault(Exception e)
    {
        try
        {
            string directory = Testing ? RunFolder : DataFolder;
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, "failure.log"), $"{DateTime.UtcNow:O}  {e}\n");
        }
        catch { Debug.WriteLine(e); }
    }
}
