using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using System.Globalization;

namespace PaxTrack;

/// <summary>One-pass envelope from decoded source data. Playback never touches display geometry.</summary>
internal sealed class WavePeaks
{
    const int Block=128;
    readonly float[] bounds;
    public int Frames {get;}
    public float High {get;}
    public WavePeaks(Pcm pcm)
    {
        Frames=pcm.Frames;
        bounds=new float[(Frames+Block-1)/Block];
        float high=0;
        int span=Block*pcm.Channels;
        for(int b=0;b<bounds.Length;b++)
        {
            float maximum=0;
            for(int n=b*span,e=Math.Min(n+span,pcm.Data.Length);n<e;n++)
                maximum=Math.Max(maximum,Math.Abs(pcm.Data[n]));
            bounds[b]=maximum;
            high=Math.Max(high,maximum);
        }
        High=high;
    }
    public float Value(long first,long last)
    {
        if(first>=Frames||last<=0)return 0;
        int lo=(int)(Math.Max(first,0)/Block),hi=(int)Math.Min(bounds.Length,(last+Block-1)/Block);
        float peak=0;
        for(int b=lo;b<hi;b++)peak=Math.Max(peak,bounds[b]);
        return peak;
    }
}

internal sealed class SignalLane : Control
{
    static readonly IBrush Plot=InkOf("#B3BEC9"),GuidePlot=InkOf("#8393A6"),Dim=InkOf("#46505B");
    static readonly Pen Divider=new(InkOf("#24272B"),1),GridLine=new(InkOf("#1B1E22"),1);
    readonly Song song;
    readonly WavePeaks peaks;
    readonly Stem stem;
    readonly long start,span;
    bool dim;
    public SignalLane(Song source,Stem lane,WavePeaks shape,long from,long frames)
    {
        song=source;stem=lane;peaks=shape;start=from;span=frames;
        ClipToBounds=true;
    }
    public void SetDim(bool value){if(dim!=value){dim=value;InvalidateVisual();}}
    public override void Render(DrawingContext dc)
    {
        double w=Bounds.Width,h=Bounds.Height;
        if(w<1||h<2)return;
        dc.DrawRectangle(Ground,null,new Rect(0,0,w,h));
        double center=Math.Floor(h/2)+.5;
        dc.DrawLine(Divider,new(0,center),new(w,center));
        double interval=Clock.Rate*60.0/song.Bpm*song.BeatsPerBar;
        if(interval*w/span>13 && span/interval<950){
            for(double p=Math.Ceiling(start/interval)*interval;p<start+span;p+=interval){
                double x=Math.Floor((p-start)/span*w)+.5;
                dc.DrawLine(GridLine,new(x,0),new(x,h));
            }
        }
        foreach(var section in song.Sections)
        {
            double x=Math.Floor((section.Start-start)/(double)span*w)+.5;
            if(x>=0&&x<w)dc.DrawLine(Divider,new(x,0),new(x,h));
        }
        var brush=dim?Dim:stem.Role is "Click" or "Guide"?GuidePlot:Plot;
        // Fixed per-stem visual normalization. Mix levels are indicated by the live meters.
        double top=Math.Max(.03,peaks.High);
        var geom=new StreamGeometry();
        using(var pen=geom.Open()){
            for(int x=0;x<w;x+=2){
                long a=start+(long)(x/w*span),b=start+(long)((x+2)/w*span);
                var amp=peaks.Value(a,Math.Max(a+1,b));
                if(amp<=1e-7)continue;
                double r=Math.Max(1,Math.Round(Math.Sqrt(amp/top)*(h*.36)));
                pen.BeginFigure(new(x,center-r),false);
                pen.LineTo(new(x,center+r));pen.EndFigure(false);
            }
        }
        dc.DrawGeometry(null,new Pen(brush,1.36),geom);
        dc.DrawLine(Divider,new(0,h-.5),new(w,h-.5));
    }
}

internal sealed class Ruler : Control
{
    readonly long start,span;
    readonly double speed;
    public Ruler(long from,long frames,double tempo){ start=from;span=frames;speed=tempo;Height=28;ClipToBounds=true; }
    public static double Step(double width,double seconds)
    {
        double min=70*seconds/Math.Max(width,1);
        double[] steps=[.1,.2,.5,1,2,5,10,15,20,30,60,90,120,180,300,600,1200,1800,3600];
        return steps.FirstOrDefault(v=>v>=min,3600);
    }
    public override void Render(DrawingContext dc)
    {
        double w=Bounds.Width,h=Bounds.Height;
        if(w<=0||h<=0)return;
        dc.DrawRectangle(Ground,null,new Rect(0,0,w,h));
        double unit=Step(w,span/(double)Clock.Rate/speed)*Clock.Rate*speed;
        var pen=new Pen(Edge,1);
        var font=new Typeface(Face);
        for(long i=(long)Math.Ceiling(start*4/unit);i*unit*.25<start+span;i++){
            double p=i*unit*.25;
            double x=Math.Floor((p-start)*w/span)+.5;
            dc.DrawLine(pen,new(x,h-((i%4==0)?9:4)),new(x,h));
            if(i%4!=0)continue;
            var stamp=new FormattedText(TimeText((long)Math.Round(p),speed,unit<Clock.Rate*speed),Invariant,FlowDirection.LeftToRight,font,11.5,Faint);
            if(x+stamp.Width+3<w)dc.DrawText(stamp,new(x+3,3));
        }
    }
}

internal sealed class Needle : Control
{
    readonly long start,span;
    readonly bool showHead;
    static readonly IBrush Selection=InkOf("#284F9DEE");
    static readonly Pen CursorPen=new(Blue,1.8),EndPen=new(Blue,1);
    long position=-1,from=-1,to=-1;
    public Needle(long start,long span,bool showHead=false){this.start=start;this.span=span;this.showHead=showHead;IsHitTestVisible=false;ClipToBounds=true;}
    public void SetPosition(long point,long a,long b)
    {
        if(point==position&&a==from&&b==to)return;
        (position,from,to)=(point,a,b);InvalidateVisual();
    }
    public override void Render(DrawingContext dc)
    {
        double X(long target)=>Math.Clamp((target-start)/(double)span*Bounds.Width,-100000,100000);
        double h=Bounds.Height;
        if(from>=0)
        {
            var left=X(from);
            if(to>from)
            {
                dc.DrawRectangle(Selection,null,new Rect(left,0,X(to)-left,h));
                dc.DrawLine(EndPen,new(X(to),0),new(X(to),h));
            }
            dc.DrawLine(EndPen,new(left,0),new(left,h));
        }
        double x=X(position);
        if(x<0||x>Bounds.Width)return;
        x=Math.Clamp(x,1,Math.Max(1,Bounds.Width-1));
        dc.DrawLine(CursorPen,new(x,0),new(x,h));
        if(!showHead)return;
        var head=new StreamGeometry();
        using(var p=head.Open()){
            p.BeginFigure(new(x-6,0),true);p.LineTo(new(x+6,0));p.LineTo(new(x,8));p.EndFigure(true);
        }
        dc.DrawGeometry(Blue,null,head);
    }
}

internal sealed class Meter : Control
{
    readonly bool vertical;
    double level;
    public Meter(bool vertical){
        this.vertical=vertical;IsHitTestVisible=false;
    }
    public void Clear(){level=0;InvalidateVisual();}
    public void Signal(float peak)
    {
        var next=Math.Max(Math.Clamp((20*Math.Log10(Math.Max(peak,1e-6))+54)/54,0,1),level-.054);
        if(Math.Abs(level-next)>.001){level=next;InvalidateVisual();}
    }
    public override void Render(DrawingContext dc)
    {
        double w=Bounds.Width,h=Bounds.Height;
        if(w<1||h<1)return;
        dc.DrawRectangle(Edge,null,new Rect(0,0,w,h),2,2);
        if(level<=0)return;
        var rect=vertical?new Rect(0,h*(1-level),w,h*level):new Rect(0,0,level*w,h);
        dc.DrawRectangle(level>=.999?Danger:level>.9?Caution:Blue,null,rect,2,2);
    }
}
