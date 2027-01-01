using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Platform;

namespace PaxTrack;

internal static class Ui
{
    public static IBrush InkOf(string value) => new ImmutableSolidColorBrush(Color.Parse(value));

    public static readonly IBrush Ground=InkOf("#090A0B"), Rail=InkOf("#121316"), Canvas=InkOf("#101113"),
        Surface=InkOf("#16171A"), Raised=InkOf("#1D1F23"), Field=InkOf("#222428"), Edge=InkOf("#393C42"),
        Line=InkOf("#292B2F"), Text=InkOf("#F1F2F3"), Soft=InkOf("#B4B8BF"), Faint=InkOf("#979EA7"),
        Dove=InkOf("#FAF9F2"), Ink=InkOf("#101112"), Picked=InkOf("#1B222B"), Blue=InkOf("#AFD2FC"),
        BlueBack=InkOf("#253243"), Danger=InkOf("#FFABA1"), Caution=InkOf("#FFCD92"),
        AmberBack=InkOf("#3B2C21"), RedBack=InkOf("#3A2426"), Clear=Brushes.Transparent;
    public static readonly FontFamily Face = new("fonts:Inter#Inter");
    public static readonly FontFamily Head = new("fonts:Inter#Inter");
    public static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    public static readonly Thickness Zero = new(0);

    public static Grid GridOf(string columns="*",string rows="*")
    {
        var grid=new Grid();
        static GridLength Unit(string v) => v=="auto" ? GridLength.Auto : v.EndsWith('*') ?
            new GridLength(v.Length==1 ? 1 : double.Parse(v[..^1],Invariant),GridUnitType.Star) : new GridLength(double.Parse(v,Invariant));
        foreach(var v in columns.Split(' ',StringSplitOptions.RemoveEmptyEntries))
            grid.ColumnDefinitions.Add(new(){Width=Unit(v)});
        foreach(var v in rows.Split(' ',StringSplitOptions.RemoveEmptyEntries))
            grid.RowDefinitions.Add(new(){Height=Unit(v)});
        return grid;
    }
    public static T At<T>(this Grid grid,T child,int col=0,int row=0,int span=1,int down=1) where T:Control
    {
        Grid.SetColumn(child,col);Grid.SetRow(child,row);
        if (span>1) Grid.SetColumnSpan(child,span);
        if (down>1) Grid.SetRowSpan(child,down);
        grid.Children.Add(child);
        return child;
    }
    public static T Space<T>(this T child,double x,double y=0) where T:Control
    {child.Margin=new(x,y,x,y);return child;}
    public static T Space<T>(this T child,double left,double top,double right,double bottom) where T:Control
    {child.Margin=new(left,top,right,bottom);return child;}
    public static T NameFor<T>(this T child,string name,string? hint=null) where T:Control
    {
        AutomationProperties.SetName(child,name);
        if(!string.IsNullOrEmpty(hint)) { AutomationProperties.SetHelpText(child,hint);child.ToolTip=hint; }
        return child;
    }
    public static T Size<T>(this T child,double width,double height=double.NaN) where T:Control
    {child.Width=width;child.Height=height;return child;}
    public static T Align<T>(this T child,HorizontalAlignment h,VerticalAlignment v=VerticalAlignment.Center) where T:Control
    {child.HorizontalAlignment=h;child.VerticalAlignment=v;return child;}
    public static T AddItem<T>(this Panel panel,T child) where T:Control
    {panel.Children.Add(child);return child;}
    public static StackPanel Row(params Control[] children)
    {
        var p=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        foreach(var c in children)p.Children.Add(c);
        return p;
    }
    public static StackPanel Stack(params Control[] children)
    {
        var p=new StackPanel();
        foreach(var c in children)p.Children.Add(c);
        return p;
    }
    public static Border Box(Control child,IBrush? surface=null,double radius=0,double padding=0)
        => new(){Child=child,Background=surface,CornerRadius=new(radius),Padding=new(padding)};
    public static Border Rule(bool vertical=false) => new(){
        Width=vertical?1:double.NaN,Height=vertical?double.NaN:1,Background=Line };
    public static ScrollViewer Scroll(Control child,bool horizontal=false) => new() {
        Content=child,AllowAutoHide=false,
        HorizontalScrollBarVisibility=horizontal?ScrollBarVisibility.Auto:ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility=horizontal?ScrollBarVisibility.Disabled:ScrollBarVisibility.Auto,
        Focusable=false
    };
    static readonly FontFeatureCollection Tabular=FontFeatureCollection.Parse("tnum");
    public static TextBlock Label(string value,double size=14,IBrush? color=null,bool strong=false)
    {
        var label=new TextBlock{
            FontFamily=size>=21?Head:Face,Text=value,FontSize=size,Foreground=color??Text,
            FontWeight=strong?FontWeight.Medium:FontWeight.Normal,VerticalAlignment=VerticalAlignment.Center,
            TextTrimming=TextTrimming.CharacterEllipsis
        };
        label.FontFeatures=Tabular;
        return label;
    }
    public static TextBlock Para(string value,double size=14,IBrush? color=null)
    {
        var label=Label(value,size,color??Soft);
        label.TextWrapping=TextWrapping.Wrap;label.LineHeight=size*1.48;
        return label;
    }
    static Bitmap? mark;
    public static Image Logo(double size)
    {
        mark??=new Bitmap(AssetLoader.Open(new Uri("avares://PaxTrack/Brand/Dove.png")));
        var img=new Image{Source=mark,Width=size,Height=size,Stretch=Avalonia.Media.Stretch.Uniform};
        RenderOptions.SetBitmapInterpolationMode(img,BitmapInterpolationMode.HighQuality);
        return img.NameFor("PaxTrack");
    }
    public static Control Icon(string code,double size=19,IBrush? color=null) => Icons.Get(code,size,color);
    public static Button Tap(Control content,string label,Action onClick,string? hint=null)
    {
        var button=new Button{Content=content,Padding=Zero,HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Center};
        button.NameFor(label,hint);
        // Ignore queued or automated invocations after a view has closed.
        button.Click+=(_,e)=>{
            if(!button.IsShown || !button.IsEffectivelyEnabled){e.Handled=true;return;}
            onClick();
        };
        return button;
    }
    public static Button IconButton(string code,string label,Action action,double size=34,IBrush? color=null,double glyph=18)
    {
        var b=Tap(Icon(code,glyph,color),label,action,label);
        b.Width=size;b.Height=size;
        b.HorizontalContentAlignment=HorizontalAlignment.Center;
        return b;
    }
    public static Button ActionButton(string label,Action onClick,string? icon=null,bool primary=false,bool outline=false,IBrush? color=null,double size=14,double height=38)
    {
        var c=color??(primary?Ink:Text);
        var line=Row();
        if(icon!=null)line.Children.Add(Icon(icon,size+3,c).Space(0,0,8,0));
        line.Children.Add(Label(label,size,c,true));
        var b=Tap(line,label,onClick);
        b.Padding=new(primary||outline?14:10,0,primary||outline?14:10,0);
        b.Height=height;b.HorizontalContentAlignment=HorizontalAlignment.Center;
        if(primary)b.Background=Text;
        else if(outline)b.BorderBrush=Edge;
        return b;
    }
    public static Button Chip(string value,string label,Action action,double width=30,double height=27)
    {
        var b=Tap(Label(value,12,Soft,true),label,action,label);
        b.Tag="chip"; b.Background=Raised;b.Width=width;b.Height=height;
        b.HorizontalContentAlignment=HorizontalAlignment.Center;
        return b;
    }
    public static void ToggleTint(Button b,bool active,IBrush? lit=null,IBrush? background=null)
    {
        b.Background=active?background??BlueBack:Raised;
        if (b.Content is TextBlock t)t.Foreground=active?lit??Blue:Soft;
    }
    public static Slider Fader(string label,double min,double max,double value,Action<double> change,bool vertical=false,double step=0.5)
    {
        var f=new Slider{Minimum=min,Maximum=max,Value=value,Orientation=vertical?Orientation.Vertical:Orientation.Horizontal,
            SmallChange=step,LargeChange=Math.Max(step,(max-min)*0.1),TickFrequency=step,IsSnapToTickEnabled=true,
            VerticalAlignment=vertical?VerticalAlignment.Stretch:VerticalAlignment.Center};
        bool restoring=false;
        f.ValueChanged+=(_,e)=>{
            if(restoring)return;
            if(!f.IsShown || !f.IsEffectivelyEnabled){
                restoring=true;
                try{f.Value=e.OldValue;}finally{restoring=false;}
                e.Handled=true;return;
            }
            change(e.NewValue);
        };
        // The first click can move the knob under the pointer, which DoubleTapped treats as a new target.
        f.AddHandler(InputElement.PointerPressedEvent,(_,e)=>{
            if(e.ClickCount!=2 || !e.GetCurrentPoint(f).Properties.IsLeftButtonPressed)return;
            f.Focus();f.Value=Math.Clamp(0,min,max);e.Handled=true;
        },RoutingStrategies.Tunnel);
        return f.NameFor(label,label);
    }
    public static string DbText(double db) => db<=-60?"−∞ dB":db.ToString("+0.#;-0.#;0",Invariant).Replace("-","−")+" dB";
    public static string TimeText(long frames,double tempo=1,bool precise=false)
    {
        double secs=Math.Max(0,frames)/(double)Clock.Rate/tempo;
        var t=TimeSpan.FromSeconds(secs);
        return $"{(int)t.TotalMinutes}:{t.Seconds:00}"+(precise?$".{t.Milliseconds/100}":"");
    }
    public static string Rate(double number) => number.ToString("0.##",Invariant);
}
