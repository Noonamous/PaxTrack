global using System.IO;
global using static PaxTrack.Ui;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Media;

namespace PaxTrack;

internal sealed class App : Application
{
    internal static readonly string BaseFolder = Directory.GetParent(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))!.FullName;
    internal static string VerifyMode {get;private set;} = "";
    internal static bool Testing => VerifyMode.Length>0;
    internal static readonly string RunFolder = Path.Combine(BaseFolder,"Evidence","Launcher");
    static readonly string runId=Guid.NewGuid().ToString("N");
    internal static string Scratch => Path.Combine(BaseFolder,"Build","Diagnostics",VerifyMode switch{
        "--verify-crash" or "--verify-restart"=>"Restart",
        "--verify-soak"=>"Soak",
        _=>"Run-"+runId
    });
    internal static string DataFolder => Testing ? Path.Combine(Scratch,"Data") : Path.Combine(BaseFolder,"Data");

    [STAThread]
    static int Main(string[] args)
    {
        if(args.Length>0)
        {
            if(args.Length!=1 || args[0] is not ("--verify" or "--verify-crash" or "--verify-restart" or "--verify-soak" or "--verify-service" or "--verify-service-quick" or "--verify-views"))return 64;
            VerifyMode=args[0];
        }
        try {
            var app=new App { ShutdownMode=ShutdownMode.OnMainWindowClose };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("Desk/Theme.xaml",UriKind.Relative)});
            if(Testing)Directory.CreateDirectory(RunFolder);
            using var files=new SessionFiles(DataFolder);
            var desk=new Desk(files);
            app.DispatcherUnhandledException+=(_,e)=>{
                desk.ShutdownAudio();
                RecordFault(e.Exception);
                if(Testing){e.Handled=true;app.Shutdown(19);return;}
                e.Handled=true;
                MessageBox.Show("Output stopped. Reopen PaxTrack to recover the last saved set.\n\n"+e.Exception.Message,"PaxTrack",MessageBoxButton.OK,MessageBoxImage.Error);
                app.Shutdown(19);
            };
            AppDomain.CurrentDomain.ProcessExit+=(_,_)=>desk.ShutdownAudio();
            var result=app.Run(desk);
            desk.ShutdownAudio();
            if(result==0 && desk.CanCloseCleanly)files.Complete();
            return result;
        }
        catch(Exception e)
        {
            RecordFault(e);
            if(!Testing)MessageBox.Show(e.Message+"\n\nExtract the complete package to a writable local folder before opening it.","PaxTrack could not open",MessageBoxButton.OK,MessageBoxImage.Error);
            return 18;
        }
    }

    internal static void RecordFault(Exception e)
    {
        try{
            string directory=Testing?RunFolder:DataFolder;
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory,"failure.log"),$"{DateTime.UtcNow:O}  {e}\n");
        } catch { Debug.WriteLine(e); }
    }
}
