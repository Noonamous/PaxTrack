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
    readonly record struct Option(string Icon,string Label,Action Select,bool Destructive=false);
    bool HasOverlay=>overlay.IsVisible;
    Action? submit;
    IInputElement? priorFocus;
    bool menuVisible;
    TextBlock? formError;

    void Dismiss()
    {
        if(!HasOverlay)return;
        overlay.Children.Clear();overlay.IsVisible=false;
        submit=null;formError=null;menuVisible=false;
        if(priorFocus is Control element && element.IsShown)element.Focus();
        priorFocus=null;
    }
    void BeginOverlay(bool menu=false)
    {
        Dismiss();
        priorFocus=Focused;
        overlay.IsVisible=true;menuVisible=menu;
        KeyboardNavigation.SetTabNavigation(overlay,KeyboardNavigationMode.Cycle);
        var backdrop=overlay.At(new Border{Background=menu?Clear:InkOf("#85000000")});
        backdrop.PointerPressed+=(_,e)=>{if(menu)Dismiss();e.Handled=true;};
        if(mix.Playing||host.Armed){
            var panicButton=ActionButton("Panic",()=>EmergencyStop(),"panic",color:Danger,size:13,height:33);
            panicButton.Background=RedBack;panicButton.ToolTip="Emergency stop   Esc";
            overlay.At(panicButton.Align(HorizontalAlignment.Right,VerticalAlignment.Top).Space(0,7,14,0));
        }
    }

    void Menu(Control owner,params Option[] items)
    {
        if(busy || !owner.IsShown || items.Length==0)return;
        var location=owner.TranslatePoint(new Point(0,owner.ActualHeight),screen)??default;
        BeginOverlay(true);
        var rows=Stack(); Button? first=null;
        foreach(var option in items)
        {
            IBrush c=option.Destructive?Danger:Text;
            var row=GridOf("32 *");
            row.At(Icon(option.Icon,17,option.Destructive?Danger:Soft));
            row.At(Label(option.Label,14,c).Space(5,0,0,0),1);
            var btn=Tap(row,option.Label,()=>{Dismiss();option.Select();});
            btn.Tag="row";btn.Height=39;btn.Padding=new Thickness(4,0,5,0);
            rows.AddItem(btn); first??=btn;
        }
        const double width=241;
        double height=Math.Min(items.Length*39+18,screen.ActualHeight-56);
        double top=location.Y+6;
        if(top+height>screen.ActualHeight-12)top=location.Y-owner.ActualHeight-height-6;
        top=Math.Clamp(top,8,Math.Max(8,screen.ActualHeight-height-8));
        double left=Math.Clamp(location.X,8,Math.Max(8,screen.ActualWidth-width-10));
        var card=Box(Scroll(rows),Field,15,7).Size(width,height).Align(HorizontalAlignment.Left,VerticalAlignment.Top).Space(left,top,0,0);
        card.BorderBrush=Edge;card.BorderThickness=new Thickness(1);
        overlay.At(card);
        screen.UpdateLayout(); // Scrolled content cannot take focus until it is laid out.
        first?.Focus();
    }

    void Panel(string heading,Control contents,string accept,Func<bool> apply,bool accent=false,Control? focus=null,double width=510,string cancelText="Cancel")
    {
        if(busy)return;
        BeginOverlay();
        var dialog=GridOf("*","auto * auto auto");
        var line=GridOf("* auto");
        line.At(Label(heading,23,Text,true));
        line.At(IconButton("close","Close panel",Dismiss,32,Soft,16),1);
        dialog.At(line.Space(0,0,0,17));
        dialog.At(Scroll(contents),0,1);
        formError=dialog.At(Para("",14,Danger).Space(0,6,0,0),0,2);
        formError.IsVisible=false;
        var controls=Row();
        var cancelBtn=controls.AddItem(ActionButton(cancelText,Dismiss,color:Soft).Space(0,0,7,0));
        submit=()=>{
            try{
                var old=formError;
                if(apply() && ReferenceEquals(formError,old))Dismiss();
            }catch(Exception e){
                if(formError==null){ShowNotice(e.Message,true,true);return;}
                formError.IsVisible=true;formError.Text=e.Message;
            }
        };
        var send=controls.AddItem(ActionButton(accept,()=>submit?.Invoke(),primary:true));
        if(accent)send.Background=Danger;
        dialog.At(controls.Align(HorizontalAlignment.Right).Space(0,20,0,0),0,3);
        var sheet=Box(dialog,Surface,19,shortDesk?22:26).Size(width).Align(HorizontalAlignment.Center);
        void LimitSheet(){
            double reserve=mix.Playing||host.Armed?90:screen.ActualHeight<740?42:76;
            sheet.MaxHeight=Math.Max(340,screen.ActualHeight-reserve);
            sheet.MaxWidth=Math.Max(320,screen.ActualWidth-64);
        }
        LimitSheet();
        EventHandler<SizeChangedEventArgs> resized=(_,_)=>LimitSheet();
        screen.SizeChanged+=resized;
        sheet.Unloaded+=(_,_)=>screen.SizeChanged-=resized;
        sheet.NameFor(heading);
        overlay.At(sheet);
        var control=focus??cancelBtn;
        screen.UpdateLayout();
        control.Focus();
        if(control is TextBox box)box.SelectAll();
    }
    void Confirm(string title,string description,string accept,Action onAccept,bool danger=false)
    {
        Panel(title,Para(description,15),accept,()=>{Dismiss();onAccept();return true;},danger);
    }

    static TextBox FieldInput(Panel container,string caption,string initial,int maximum=256,bool multiline=false)
    {
        var field=new TextBox{Text=initial,MaxLength=maximum,AcceptsReturn=multiline,
            TextWrapping=multiline?TextWrapping.Wrap:TextWrapping.NoWrap,
            VerticalContentAlignment=multiline?VerticalAlignment.Top:VerticalAlignment.Center,
            Height=multiline?90:40};
        ScrollViewer.SetVerticalScrollBarVisibility(field,multiline?ScrollBarVisibility.Auto:ScrollBarVisibility.Hidden);
        field.NameFor(caption);
        container.AddItem(Stack(Label(caption,13,Soft,true).Space(0,0,0,6),field).Space(0,3,0,13));
        return field;
    }
    static string Required(TextBox input)
    {
        string result=(input.Text??"").Trim();
        if(result.Length==0)throw new ArgumentException("Enter "+AutomationProperties.GetName(input)!.ToLowerInvariant()+".");
        return result;
    }
    static double Number(TextBox input,double min,double max,bool integer=false)
    {
        if(!double.TryParse((input.Text??"").Trim().Replace(',','.'),System.Globalization.NumberStyles.Float,Invariant,out double n)||
            !double.IsFinite(n)||n<min||n>max||(integer && Math.Truncate(n)!=n))
            throw new ArgumentException($"{AutomationProperties.GetName(input)} must be {(integer?"a whole number ":"")}between {min} and {max}.");
        return n;
    }

    void EditSet()
    {
        if(!CanEdit())return;
        var fields=Stack();
        var name=FieldInput(fields,"Set name",set.Name);
        var notes=FieldInput(fields,"Notes",set.Notes,65536,true);
        Panel("Edit set",fields,"Save set",()=>{
            var next=Required(name);Snapshot();
            set.Name=next;set.Notes=notes.Text??"";
            Changed(true);Draw();return true;
        },focus:name);
    }
    void NewSet()
    {
        if(!CanEdit()||dirty&&!Save())return;
        var fields=Stack();
        var name=FieldInput(fields,"Set name","");
        var notes=FieldInput(fields,"Notes","",65536,true);
        Panel("New set",fields,"Create set",()=>{
            var next=new TrackSet{Name=Required(name),Notes=notes.Text??""};
            library.Save(next);
            Dismiss();_=SwitchSet(next);return true;
        },focus:name);
    }
    void NewSong() => SongForm(null);
    void EditSong(){if(song!=null)SongForm(song);}
    void SongForm(Song? existing)
    {
        if(!CanEdit())return;
        if(existing==null && set.Songs.Count>=256){ShowNotice("This set already contains 256 songs.",true);return;}
        var fields=Stack();
        var name=FieldInput(fields,"Song title",existing?.Title??"");
        var left=Stack();var mid=Stack();var right=Stack();
        var cols=GridOf("* * *");cols.At(left.Space(0,0,7,0));cols.At(mid.Space(6,0));cols.At(right.Space(7,0,0,0),2);
        Grid.SetColumn(mid,1);fields.AddItem(cols);
        var bpm=FieldInput(left,"Source bpm",Rate(existing?.Bpm??96),8);
        var meter=FieldInput(mid,"Beats per bar",(existing?.BeatsPerBar??4).ToString(),2);
        var key=FieldInput(right,"Source key",existing?.Key??"",64);
        var tempo=FieldInput(left,"Tempo (%)",Rate((existing?.Tempo??1)*100),7);
        var shift=FieldInput(mid,"Semitones",(existing?.Semitones??0).ToString(),3);
        var count=FieldInput(right,"Count-in bars",(existing?.CountIn??0).ToString(),2);
        TextBox? length=null;
        if(existing==null || existing.Stems.Count==0)length=FieldInput(fields,"Length in seconds",Rate((existing?.Frames??Clock.Frames(120))/(double)Clock.Rate),10);
        var notes=FieldInput(fields,"Rehearsal notes",existing?.Notes??"",65536,true);
        fields.AddItem(Para("Tempo applies to every stem. Pitch shifts music only. A count-in uses the click output even when the click is off.",13));
        Panel(existing==null?"New song":"Song settings",fields,existing==null?"Add song":"Apply changes",()=>{
            var next=existing!=null?RunOrder.Clone(existing):new Song();
            next.Title=Required(name); next.Key=(key.Text??"").Trim();next.Notes=notes.Text??"";
            next.Bpm=Number(bpm,30,300); next.BeatsPerBar=(int)Number(meter,1,16,true);
            next.Tempo=Number(tempo,80,120)/100d;next.Semitones=(int)Number(shift,-5,5,true);
            next.CountIn=(int)Number(count,0,4,true);
            if(next.CountIn>0&&next.ClickOutput==0)throw new ArgumentException("Choose a click channel first or use zero count-in bars.");
            if(length!=null){
                next.Frames=Clock.Frames(Number(length,.1,1800));
                if(next.Sections[^1].Start>=next.Frames)throw new ArgumentException("The song must end after its final marker.");
            }
            Snapshot();
            if(existing==null)set.Songs.Add(next);else set.Songs[set.Songs.IndexOf(existing)]=next;
            long position=existing==null?0:mix.Position;
            Dismiss();
            if(existing==null)page=Page.Tracks;
            _=LoadSong(next,true,existing==null?null:position);return true;
        },focus:name,width:552);
    }
}
