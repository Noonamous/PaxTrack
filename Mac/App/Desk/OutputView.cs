using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace PaxTrack;

internal sealed partial class Desk
{
    IReadOnlyList<OutputDevice>? devices;
    OutputDevice? selectedDevice;
    string? scanError;
    bool scanning;
    readonly HashSet<string> reviewedClicks=new();
    readonly HashSet<string> armReviewed=new();
    static string RouteStamp(Song s)
    {
        var result=new StringBuilder(s.Id).Append('/').Append(s.ClickOutput).Append('/').Append(s.CountIn);
        foreach(var track in s.Stems)
            result.Append('/').Append(track.Id).Append(':').Append(track.Output).Append(track.Stereo?'s':'m').Append(track.Role);
        return result.ToString();
    }
    async void RefreshDevices()
    {
        if(host.Armed||busy||scanning)return;
        selectedDevice=null;scanError=null;scanning=true;
        if(page==Page.Outputs)Draw();
        try{
            devices=App.Testing?VerificationOutputs:await Task.Run(AudioHost.Devices);
        }catch(Exception ex){devices=[];scanError=ex.Message;}
        finally{scanning=false;if(page==Page.Outputs)Draw();}
    }
    void SelectDevice(OutputDevice device)
    {
        if(host.Armed||busy||scanning)return;
        selectedDevice=device;
        Draw();
    }
    void ResetPanic()
    {
        if(!panic||host.Armed||busy)return;
        Disarm(false);panic=false;engineFault=host.Fault;
        selectedDevice=null;ClearNotice();Draw();
    }
    async Task ReviewOutputs()
    {
        if(busy||!ready||song==null||panic||host.Armed||selectedDevice==null)return;
        if(mix.Playing){ShowNotice("Pause playback before reviewing output.",true);return;}
        if(dirty&&!Save())return;
        var selected=selectedDevice;
        cancel=new CancellationTokenSource();
        var token=cancel.Token;
        busy=true;activity="Checking media and routes";
        Draw();
        CheckReport report;
        try {
            var data=RunOrder.Clone(set);
            report=await Task.Run(()=>ShowCheck.Inspect(data,library,selected.Channels,token),token);
        }
        catch(Exception e){ShowNotice(e is OperationCanceledException?"Check canceled.":e.Message,true);return;}
        finally{busy=false;cancel.Dispose();cancel=null;Draw();}
        if(panic||shutdown||closing||token.IsCancellationRequested||selectedDevice!=selected)return;
        var list=Stack();
        list.AddItem(Para(selected.Name,17,Text));
        list.AddItem(Para($"{selected.Channels} channels at {Rate(selected.Rate/1000d)} kHz. Checked {report.UniqueFiles} files in {set.Songs.Count} songs.",14).Space(0,6,0,14));
        if(report.Errors.Count>0)
        {
            foreach(var problem in report.Errors.Take(24))list.AddItem(Para(problem,14,Danger).Space(0,3));
            if(report.Errors.Count>24)list.AddItem(Para($"{report.Errors.Count-24} more issues. Check the set again after repairs."));
            Panel("Output blocked",list,"Back to routing",()=>true,cancelText:"Close");
            return;
        }
        var names=SpeakerMap(selected);
        if(names.Length>0)list.AddItem(Para("Mac speaker order    "+string.Join("    ",names.Select((name,index)=>$"{index+1} {name}")),13,Soft).Space(0,0,0,13));
        if(selected.Channels>2)list.AddItem(Para("Verify the physical patch. Mac speaker positions and interface jacks can differ.",13,Caution).Space(0,0,0,12));
        bool consent=false;
        if(report.SharedGuide)
        {
            var agree=ActionButton("Allow shared monitor audio",()=>{},outline:true,color:Caution,size:13);
            agree.Click+=(_,_)=>{
                consent=!consent;
                agree.Content=Row(Icon(consent?"check":"add",15,Caution).Space(0,0,5,0),Label("Allow shared monitor audio",13,Caution,true));
                agree.Background=consent?AmberBack:Clear;
            };
            list.AddItem(Para("A guide or click shares a music output. Everyone on that channel may hear it.",15,Caution));
            list.AddItem(agree.Align(HorizontalAlignment.Left).Space(0,10));
        }
        foreach(var warning in report.Warnings.Distinct())list.AddItem(Para(warning,13,Caution).Space(0,3));

        list.AddItem(Para("Check your hardware patch and turn the console down first. Arming applies to the reviewed songs until you disarm or change sets. Press Play separately to send audio.",14,Text).Space(0,15,0,0));
        Panel("Arm this output?",list,"Arm output",()=>{
            if(report.SharedGuide&&!consent)throw new InvalidOperationException("Separate monitor channels or explicitly allow the shared output.");
            if(selectedDevice!=selected||panic||mix.Playing||busy ||!ready)throw new InvalidOperationException("Review outputs again before arming.");
            Dismiss();_=ArmReviewed(selected,report.SharedGuide&&consent);return true;
        },true,width:560);
    }

    async Task ArmReviewed(OutputDevice choice,bool shared)
    {
        if(shutdown||closing||busy||panic||mix.Playing||!ready||choice!=selectedDevice||host.Armed)return;
        mix.Pause();host.Panic();resumePaused=false;
        busy=true;activity="Opening "+choice.Name;
        cancel=new CancellationTokenSource();
        var token=cancel.Token;
        Draw();
        try{
            await Task.Run(()=>{token.ThrowIfCancellationRequested();host.Arm(choice);},token);
            if(panic||shutdown||closing||token.IsCancellationRequested||!host.Armed||host.Device!=choice)
            {
                host.Panic();
                if(!panic)ShowNotice("Output was not armed.",true);
                return;
            }
            armReviewed.Clear();
            foreach(var s in set.Songs)armReviewed.Add(RouteStamp(s));
            reviewedClicks.Clear();
            if(shared)
                foreach(var s in set.Songs.Where(s=>s.Click||s.CountIn>0))
                    reviewedClicks.Add(RouteStamp(s));
            engineFault=null;
            ShowNotice("Output armed. Press Play to start.",true,untilPlay:true);
        }catch(Exception ex){
            host.Panic();
            if(!panic)ShowNotice(ex is OperationCanceledException?"Output was not armed.":ex.Message,true,true);
        }finally{busy=false;cancel.Dispose();cancel=null;Draw();}
    }

    Control ChannelMeters(OutputDevice endpoint)
    {
        int cols=endpoint.Channels<=4?endpoint.Channels:endpoint.Channels<=16?4:8;
        var surface=new UniformGrid { Columns=cols };
        var names=SpeakerMap(endpoint);
        for(int k=0;k<endpoint.Channels;k++)
        {
            int lane=k;
            var caption=Label((k+1).ToString()+(cols<=4 && names.Length>k?"    "+names[k]:""),12,Soft);
            var level=new Meter(false){Height=5};
            var strip=Stack(caption,level.Space(0,5,0,0)).Space(2,4,10,4);
            strip.ToolTip=$"Mix channel {k+1}"+(names.Length>k?"    "+names[k]:"");
            surface.Children.Add(strip);
            Paint(()=>level.Signal(mix.OutputPeak(lane)));
        }
        var bank=Stack(Label("Mix meters",14,Text,true).Space(0,0,0,6),surface);
        bank.ToolTip="Software meters before the Mac audio system. Check speaker mapping and the interface patch separately.";
        return bank;
    }
    static string[] SpeakerMap(OutputDevice d)
    {
        string[] names=["Front L","Front R","Center","LFE","Back L","Back R","Front LC","Front RC","Back C","Side L","Side R","Top C","Top front L","Top front C","Top front R","Top back L","Top back C","Top back R"];
        if(d.ChannelMask==0)return [];
        var known=names.Where((_,n)=>(d.ChannelMask & (1u<<n))!=0).ToArray();
        return known.Length==d.Channels?known:[];
    }

    Control OutputView()
    {
        var root=GridOf("*","auto * auto");
        var header=root.At(GridOf("* auto auto"));
        header.At(Label("Outputs",31,Text,true));
        if(!panic&&!host.Armed&&ready&&set.Songs.Count>1)
            header.At(ActionButton(prepared==null?"Prepare set":"Release audio",PreparationChoices,prepared==null?"tracks":"close",color:prepared==null?Soft:Blue).Space(0,0,9,0),1);
        if(panic)header.At(ActionButton("Reset to silent",ResetPanic,"history",true),2);
        else if(host.Armed)header.At(ActionButton("Disarm output",()=>Disarm(),"silent",true),2);
        else {
            var review=header.At(ActionButton("Review and arm",()=>_=ReviewOutputs(),"shield",true),2);
            review.IsEnabled=selectedDevice!=null&&ready&&!scanning;
        }
        var main=root.At(GridOf("1.25* *").Space(0,23,0,14),0,1);
        var left=main.At(GridOf("*","auto auto * auto").Space(0,0,narrow?18:34,0));
        var tools=left.At(GridOf("* auto"));
        tools.At(Label("Mac audio",18,Text,true));
        var scan=tools.At(ActionButton("Rescan",RefreshDevices,"history",color:Soft,size:13,height:34),1);
        scan.IsEnabled=!host.Armed&&!scanning;
        var sub=host.Armed?"This set can send audio to the selected device.":panic?"Reset the emergency stop to return to silent rehearsal.":"Silent rehearsal sends no audio to any device.";
        left.At(Para(sub,14,host.Armed?Caution:Soft).Space(0,5,0,15),0,1);
        var list=Stack();
        left.At(Scroll(list),0,2);
        if(scanning||devices==null)list.AddItem(Para("Checking available outputs…"));
        else if(devices.Count==0)list.AddItem(Para(scanError??"No supported outputs found. Connect an interface, then rescan.",14,Caution));
        else foreach(var d in devices){
            var row=GridOf("36 * 25","auto auto");
            bool chosen=selectedDevice==d;
            row.At(Icon("outputs",20,chosen?Blue:Soft),0,0,1,2);
            row.At(Label(d.Name,15,chosen?Blue:Text,true).Space(7,0,0,0),1);
            row.At(Label($"{d.Channels} {(d.Channels==1?"channel":"channels")}    {Rate(d.Rate/1000d)} kHz",13,Soft).Space(7,4,0,0),1,1);
            if(chosen)row.At(Icon("check",18,Blue),2,0,1,2);
            var button=Tap(row,d.Name,()=>SelectDevice(d),d.Name);
            button.Background=chosen?Picked:Clear;button.Tag="row";button.Padding=new(7,10,7,10);
            button.IsEnabled=!host.Armed || chosen;
            list.AddItem(button.Space(0,2));
        }
        left.At(Para("Only the selected device is used. If it disconnects or its format changes, output stops.",13,Faint).Space(0,14,0,6),0,3);
        var right=GridOf("*","auto auto * auto auto");
        main.At(Box(right,Surface,19,21),1);
        right.At(Label("Routing",19,Text,true));
        right.At(Label(song?.Title??"No song selected",14,Soft).Space(0,5,0,13),0,1);
        var routing=Stack();
        right.At(Scroll(routing),0,2);
        if(song!=null){
            int channels=selectedDevice?.Channels??32;
            void LineItem(string name,string route,Action click,bool issue=false)
            {
                var row=GridOf("* auto 27");
                row.At(Label(name,14,Text,true));
                row.At(Label(route,14,issue?Caution:Soft).Space(12,0,0,0),1);
                row.At(Icon("right",15,Faint),2);
                var b=Tap(row,"Route "+name,click);
                b.Tag="row";b.Padding=new(6,9,0,9);routing.AddItem(b);
            }
            foreach(var stem in song.Stems)
            {
                string route=stem.Output==0?"Off":"Out "+RunOrder.Route(stem);
                LineItem(stem.Name,route,()=>RouteStem(stem),stem.Output==0||stem.Output+(stem.Stereo?1:0)>channels);
            }
            routing.AddItem(Rule().Space(0,7));
            LineItem("Click and count-in",song.ClickOutput==0?"Off":"Out "+song.ClickOutput,ClickOptions,song.ClickOutput>channels);
            bool overlap=RunOrder.SharesGuide(song);
            var warning=RunOrder.OutputProblem(song,channels)??(overlap?"Monitor audio shares a music channel.":null);
            if(warning!=null)right.At(Para(warning,13,Caution).Space(0,8,0,0),0,3);
            if(selectedDevice!=null)right.At(ChannelMeters(selectedDevice).Space(0,15,0,0),0,4);
        }
        var timing=root.At(GridOf("* auto auto"),0,2);
        var session=timing.At(Label("",13,Soft));
        var rate=timing.At(Label("",13,Soft).Space(14,0),1);
        var late=timing.At(Label("",13,Soft),2);
        (bool Armed,bool Active,bool Pro,double Delay)? prior=null;
        long shown=-1;
        double high=-1;
        Paint(()=>{
            var state=(host.Armed,host.Running,host.MultimediaScheduling,host.LatencyMs);
            if(prior!=state){
                prior=state;
                string clock=state.Armed?$"Reported latency    {state.LatencyMs:0.0} ms":"Discard    48 kHz";
                session.Text=!state.Running?"No output stream":clock+(state.MultimediaScheduling?"    ·    Real-time":"    ·    Standard scheduling");
                session.Foreground=state.Running&&!state.MultimediaScheduling?Caution:Soft;
                session.ToolTip=!state.Running?null:state.MultimediaScheduling
                    ?"The render thread has macOS real-time scheduling. Check the physical signal path separately."
                    :"Real-time scheduling is unavailable. Watch the timing counters during rehearsal.";
            }
            if(high!=host.PeakRenderMs){
                high=host.PeakRenderMs;
                rate.Text=$"Peak render    {high:0.00} ms";
            }
            if(shown!=host.Dropouts){
                shown=host.Dropouts;
                late.Text=$"Late buffers    {shown}";
                late.Foreground=shown>0?Caution:Soft;
                late.ToolTip=$"Late wake or empty queue    {host.LatePulls}\nRender over budget    {host.SlowFills}\nA packet can meet both conditions. Each counts once in the total.";
            }
        });
        return root.Space(0,1,0,9);
    }
}
