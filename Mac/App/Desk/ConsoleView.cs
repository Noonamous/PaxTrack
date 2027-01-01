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
    Control MixerView(Song source)
    {
        updateStrips.Clear();
        var panel=GridOf("*","auto * auto");
        var top=panel.At(GridOf("* auto auto auto"));
        top.At(Label("Mixer",18,Text,true));
        var clear=top.At(ActionButton("Clear solos",()=>{
            if(busy)return;
            Snapshot();foreach(var s in source.Stems)s.Solo=false;
            MixChanged(true);foreach(var update in updateStrips)update();
        },color:Soft,size:13,height:33),1);
        var guard=top.At(ActionButton("Mute stems",()=>{
            Snapshot();foreach(var s in source.Stems)s.Mute=true;
            MixChanged(true);foreach(var update in updateStrips)update();
        },color:Soft,size:13,height:33),2);
        guard.ToolTip="Mute all stems. The metronome stays independent.";
        var route=top.At(ActionButton("Routing",()=>Go(Page.Outputs),"outputs",color:Soft,size:13,height:33),3);
        var strips=Row();
        strips.VerticalAlignment=VerticalAlignment.Stretch;
        var scroller=panel.At(Scroll(strips,true).Space(0,12,0,8),0,1);
        double previous=stripScroll;
        scroller.Loaded+=(_,_)=>scroller.ScrollToHorizontalOffset(previous);
        scroller.ScrollChanged+=(_,_)=>{if(scroller.IsLoaded)previous=stripScroll=scroller.HorizontalOffset;};
        scroller.AddHandler(PointerWheelChangedEvent,(_,e)=>{
            // A sideways trackpad swipe already scrolls this row. Turn vertical movement sideways too.
            if(e.KeyModifiers!=KeyModifiers.None || Math.Abs(e.Delta.X)>Math.Abs(e.Delta.Y))return;
            double notches=Math.Abs(e.Delta.Y)<1?e.Delta.Y:Math.Sign(e.Delta.Y);
            scroller.ScrollToHorizontalOffset(scroller.HorizontalOffset-notches*120);e.Handled=true;
        },RoutingStrategies.Tunnel);
        var columns=new List<Control>();
        for(int i=0;i<source.Stems.Count;i++)columns.Add(MixerStrip(source,source.Stems[i],i));
        columns.Add(ClickStrip(source));
        for(int i=0;i<columns.Count;i++){
            var col=columns[i];
            col.Width=136;
            strips.AddItem(col);
            if(i<columns.Count-1)strips.AddItem(Rule(true).Space(1,4));
        }
        scroller.SizeChanged+=(_,_)=>{
            double w=Math.Clamp(Math.Floor(scroller.ActualWidth/columns.Count-3),118,185);
            foreach(var strip in columns)strip.Width=w;
        };
        updateStrips.Add(()=>clear.IsEnabled=source.Stems.Any(s=>s.Solo));
        foreach(var update in updateStrips)update();
        var footer=panel.At(GridOf("* auto"),0,2);
        var soloInfo=footer.At(Label("",13,Faint));
        var clips=footer.At(ActionButton("Reset peaks",()=>mix.ResetClips(),color:Soft,size:13,height:32),1);
        Paint(()=>{
            string state=source.Stems.Any(s=>s.Solo)?"Solo active. The metronome is independent.":"Meters show peak levels.";
            soloInfo.Text=mix.Clipped>0?$"Clipping detected on {mix.Clipped:N0} samples. Lower the mix.":state;
            soloInfo.Foreground=mix.Clipped>0?Danger:Faint;
            clips.Visibility=mix.Clipped>0?Visibility.Visible:Visibility.Hidden;
        });
        return panel;
    }

    static Control Scale()=>new FaderScale{Width=30,Margin=new(0,12,0,12)};

    // Every channel uses the same scale. Retain a single vector drawing for
    // the active height and display density, with no per-tick controls.
    sealed class FaderScale : Control
    {
        static DrawingGroup? drawing;
        static double lastHeight,lastDpi;
        static readonly Typeface font=new(Face);
        public override void Render(DrawingContext dc)
        {
            double dpi=TopLevel.GetTopLevel(this)?.RenderScaling??1,height=Bounds.Height;
            if(height<1)return;
            if(drawing==null || height!=lastHeight || dpi!=lastDpi)
            {
                var scale=new DrawingGroup();
                using(var pen=scale.Open())
                {
                    foreach(int n in new[]{6,0,-12,-24,-36,-48,-60}){
                        double y=Math.Round((6-n)/66d*height*dpi)/dpi;
                        pen.DrawRectangle(Edge,null,new Rect(25,y,5,1/dpi));
                        if(height<154 && n==6 || height<86 && n is -12 or -36 or -48)continue;
                        var value=n==-60?"−∞":n>0?"+"+n:n.ToString(Invariant);
                        var label=new FormattedText(value,Invariant,FlowDirection.LeftToRight,font,10,n==0?Text:Faint);
                        pen.DrawText(label,new Point(Math.Floor(22-label.Width),Math.Round(y-label.Height/2)));
                    }
                }
                lastDpi=dpi;lastHeight=height;drawing=scale;
            }
            drawing.Draw(dc);
        }
    }

    Control MixerStrip(Song current,Stem stem,int index)
    {
        var outer=GridOf("*","33 23 40 * 28 36 43");
        outer.Space(0,1);
        var name=Tap(Label(stem.Name,14,Text,true),stem.Name,()=>{},stem.Name+"    Edit stem");
        name.Click+=(_,_)=>StemMenu(name,stem);
        name.Padding=new Thickness(3,0,3,0);name.HorizontalContentAlignment=HorizontalAlignment.Center;
        outer.At(name.Space(4,0));
        var role=outer.At(Label(stem.Role,12,Faint).Align(HorizontalAlignment.Center),0,1);
        var panGrid=outer.At(GridOf("* 32").Space(9,0),0,2);
        var panText=panGrid.At(Label("",11,Soft).Align(HorizontalAlignment.Right),1);
        void SetPan()=>panText.Text=!stem.Stereo?"Mono":Math.Abs(stem.Pan)<.005?"C":$"{(stem.Pan<0?"L":"R")}{Math.Round(Math.Abs(stem.Pan)*100)}";
        SetPan();
        var pan=panGrid.At(Fader(stem.Name+" pan",-1,1,stem.Pan,n=>{stem.Pan=n;SetPan();MixChanged();},step:.01).Space(0,0,2,0));
        RegisterFader(pan);pan.IsEnabled=stem.Stereo;
        var main=outer.At(GridOf("31 42 9").Align(HorizontalAlignment.Center,VerticalAlignment.Stretch).Space(0,5,0,3),0,3);
        main.At(Scale());
        var text=outer.At(Label(DbText(stem.Db),14,Text,true).Align(HorizontalAlignment.Center),0,4);
        var fader=main.At(Fader(stem.Name+" level",-60,6,stem.Db,v=>{
            stem.Db=v;text.Text=DbText(stem.Db);MixChanged(v<=-60);
        },true),1);
        RegisterFader(fader);
        var meter=main.At(new Meter(true){Width=6}.Space(0,12),2);
        Paint(()=>meter.Signal(mix.Peak(index)));
        var buttons=outer.At(Row().Align(HorizontalAlignment.Center),0,5);
        var mute=buttons.AddItem(Chip("M","Mute "+stem.Name,()=>MixSwitch(stem,true),35,28).Space(3,0));
        var solo=buttons.AddItem(Chip("S","Solo "+stem.Name,()=>MixSwitch(stem,false),35,28).Space(3,0));
        var send=outer.At(ActionButton(RunOrder.Route(stem),()=>RouteStem(stem),"outputs",color:stem.Output==0?Caution:Soft,size:13,height:33).Align(HorizontalAlignment.Center),0,6);
        send.Background=Raised;send.NameFor(stem.Name+" routing","Choose output channels");
        updateStrips.Add(()=>{
            ToggleTint(mute,stem.Mute,Danger,RedBack);ToggleTint(solo,stem.Solo,Caution,AmberBack);
            fader.Foreground=stem.Mute||current.Stems.Any(s=>s.Solo)&&!stem.Solo?Faint:Text;
            role.Foreground=stem.Output==0?Caution:Faint;
        });
        return outer;
    }

    Control ClickStrip(Song source)
    {
        var outer=GridOf("*","33 23 40 * 28 36 43");
        outer.Background=Ui.Canvas;
        outer.At(ActionButton("Click",ClickOptions,"click",size:14,height:33).Align(HorizontalAlignment.Center));
        outer.At(Label(source.CountIn==0?"No count-in":$"{source.CountIn} bar count-in",12,Faint).Align(HorizontalAlignment.Center),0,1);
        var status=outer.At(Label("",13,Blue,true).Align(HorizontalAlignment.Center),0,2);
        var value=outer.At(Label(DbText(source.ClickDb),14,Text,true).Align(HorizontalAlignment.Center),0,4);
        var main=outer.At(GridOf("31 42 9").Align(HorizontalAlignment.Center,VerticalAlignment.Stretch).Space(0,5,0,3),0,3);
        main.At(Scale());
        var level=main.At(Fader("Metronome level",-60,6,source.ClickDb,v=>{
            source.ClickDb=Math.Min(v,0);value.Text=DbText(source.ClickDb);MixChanged(v<=-60);
        },true),1);
        level.ValueChanged+=(_,e)=>{if(e.NewValue>0)level.Value=0;};
        RegisterFader(level);
        var toggle=outer.At(Chip("Off","Toggle click",ToggleClick,64,28).Align(HorizontalAlignment.Center),0,5);
        var output=outer.At(ActionButton(source.ClickOutput==0?"Off":source.ClickOutput.ToString(),ClickOptions,"outputs",color:Soft,size:13,height:33).Align(HorizontalAlignment.Center),0,6);
        output.Background=Raised;
        bool? enabled=null;
        Paint(()=>{
            if(enabled!=source.Click){
                enabled=source.Click;ToggleTint(toggle,source.Click);
                ((TextBlock)toggle.Content!).Text=source.Click?"On":"Off";
            }
            status.Text=mix.CountRemaining>0?$"In {mix.CountRemaining}":mix.Playing&&source.Click?$"Beat {(int)mix.BeatPosition%source.BeatsPerBar+1}":"";
        });
        return outer;
    }
}
