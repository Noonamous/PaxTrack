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
    Control ArrangeView(Song source)
    {
        var sides=GridOf("1.03* *");
        var original=sides.At(GridOf("*","auto * auto").Space(0,0,18,0));
        original.At(Label("Sections",19,Text,true).Space(0,12,0,17));
        var markers=Stack();
        original.At(Scroll(markers),0,1);
        var order=RunOrder.Steps(source);
        foreach(var section in source.Sections)
        {
            var line=GridOf("* auto auto");
            var content=GridOf("64 *","auto auto");
            var time=content.At(Label(TimeText(section.Start,source.Tempo,true),13,Soft));
            var name=content.At(Label(section.Name,15,Text,true),1);
            if(section.Cue.Length>0)content.At(Label(section.Cue.ReplaceLineEndings(" "),12,Faint).Space(0,4,0,0),1,1);
            var select=Tap(content,section.Name,()=>Seek(section.Start),"Seek to "+section.Name);
            select.Height=65;select.Padding=new(7,0,2,0);select.Tag="row";
            line.At(select);
            var edit=line.At(IconButton("edit","Edit "+section.Name,()=>MarkerForm(section),32,Soft,16),1);
            var append=line.At(IconButton("add","Append "+section.Name,()=>Append(section),32,Soft,17),2);
            Paint(()=>{
                bool active=ready && RunOrder.At(source,mix.Position)==section;
                name.Foreground=active?Blue:Text;time.Foreground=active?Blue:Soft;
                edit.IsEnabled=append.IsEnabled=!mix.Playing&&!host.Armed;
            });
            markers.AddItem(line);markers.AddItem(Rule());
        }
        original.At(Para("Choose a section to seek. The plus button adds it to the end of the play order.",13).Space(0,14,7,8),0,2);
        var running=GridOf("*","auto * auto");
        sides.At(Box(running,Surface,18,narrow?12:19),1);
        var title=running.At(GridOf("* auto"));
        title.At(Label("Play order",19,Text,true));
        title.At(Label(TimeText(RunOrder.Duration(source),source.Tempo),14,Soft).Space(6,0),1);
        var steps=Stack();
        running.At(Scroll(steps).Space(0,15),0,1);
        for(int i=0;i<order.Count;i++){
            int k=i;var step=order[i];
            var section=source.Sections.First(s=>s.Id==step.SectionId);
            var row=GridOf("* auto auto");
            var part=GridOf("29 * auto");
            var index=part.At(Label((i+1).ToString(),13,Faint));
            var name=part.At(Label(section.Name,15,Text,true),1);
            var hint=part.At(Label("",12,Soft),2);
            var jump=Tap(part,$"Step {i+1} {section.Name}",()=>Jump(k),"Cue this step. During playback it starts at the next section boundary. Shift-click to jump now.");
            jump.Tag="row";jump.Padding=new(10,0,9,0);jump.Height=49;
            row.At(jump);
            var repeat=Chip($"{step.Repeats}×","Set passes for "+section.Name,()=>RepeatStep(k),43,29);
            row.At(repeat.Space(5,0,1,0),1);
            var more=row.At(IconButton("more","Step options",()=>{},32,Soft,17),2);
            more.Click+=(_,_)=>StepMenu(more,k);
            Paint(()=>{
                bool active=ready&&k==mix.StepIndex;
                bool queued=ready&&k==mix.Queued;
                jump.Background=active?BlueBack:queued?AmberBack:Clear;
                index.Foreground=name.Foreground=queued?Caution:active?Blue:Text;
                hint.Text=queued?"Queued":active&&step.Repeats>1?$"{mix.Pass}/{step.Repeats}":"";
                repeat.IsEnabled=more.IsEnabled=!mix.Playing&&!host.Armed;
            });
            steps.AddItem(row.Space(0,2));
        }
        var bottom=running.At(GridOf("* auto"),0,2);
        bottom.At(ActionButton("Source order",ResetOrder,"history",color:Soft,size:13,height:34).Align(HorizontalAlignment.Left)).IsEnabled=source.Arrangement.Count>0;
        var loop=bottom.At(ActionButton("Loop",ToggleLoop,"loop",color:Blue,size:13,height:34),1);
        Paint(()=>loop.Background=mix.Loop?BlueBack:Clear);
        return sides.Space(0,0,0,8);
    }
    static string Timestamp(long frames,double tempo)
    {
        double secs=Math.Round(frames/(double)Clock.Rate/tempo,4);
        return $"{(int)(secs/60)}:{(secs%60).ToString("00.0000",Invariant)}";
    }
    static long ParsePosition(string value,Song current)
    {
        var parts=value.Trim().Replace(',','.').Split(':');
        int min=0;
        if(parts.Length>2 || parts.Length==2 && (!int.TryParse(parts[0],out min)||min<0||min>60)
            || !double.TryParse(parts[^1],System.Globalization.NumberStyles.AllowDecimalPoint,Invariant,out double sec)
            || sec<0 || !double.IsFinite(sec) || parts.Length==2&&sec>=60 || sec>3600)
            throw new ArgumentException("Use minutes and seconds such as 1:15.50, or seconds only.");
        return Clock.Frames((min*60+sec)*current.Tempo);
    }
    void AddMarker()=>MarkerForm(null);
    void MarkerForm(Section? current)
    {
        if(!CanEdit()||song==null||!ready)return;
        if(current==null && song.Sections.Count>=512){ShowNotice("This song already has 512 sections.",true);return;}
        var form=Stack();
        var name=FieldInput(form,"Section name",current?.Name??"");
        var initial=current?.Start??mix.Position;
        var stamp=Timestamp(initial,song.Tempo);
        var time=FieldInput(form,"Start time in minutes and seconds",stamp,20);
        time.IsEnabled=current==null||current.Start>0;
        var cue=FieldInput(form,"Guide cue",current?.Cue??"",4096,true);
        if(current!=null && current.Start>0)form.AddItem(ActionButton("Remove marker",()=>{
            Dismiss();DeleteMarker(current);
        },"remove",color:Danger,size:13).Align(HorizontalAlignment.Left));
        if(current==null && song.Arrangement.Count>0)form.AddItem(Para("This song uses a custom play order. Append this section from Arrange to include it.",13));
        Panel(current==null?"Add marker":"Edit section",form,current==null?"Add marker":"Save section",()=>{
            var label=Required(name);
            long start=time.Text==stamp?initial:ParsePosition(time.Text??"",song);
            if(start<0 || start>=song.Frames || song.Frames-start<Clock.Frames(.025))
                throw new ArgumentException("Place the marker inside the song, at least 25 ms before its end.");
            if(song.Sections.Any(s=>s!=current&&Math.Abs(s.Start-start)<Clock.Frames(.025)))
                throw new ArgumentException("A marker is already here. Choose a time at least 25 ms away.");
            Snapshot();
            var section=current??new Section();
            section.Name=label;section.Start=start;section.Cue=cue.Text??"";
            if(current==null)song.Sections.Add(section);
            song.Sections.Sort((a,b)=>a.Start.CompareTo(b.Start));
            Dismiss();ReloadMap();return true;
        },focus:name);
    }
    void DeleteMarker(Section section)
    {
        if(song==null || section.Start==0 || !CanEdit())return;
        Confirm("Remove marker?",$"Merge “{section.Name}” into the preceding section and remove its play order entries.","Remove marker",()=>{
            Snapshot();song.Sections.Remove(section);
            song.Arrangement.RemoveAll(s=>s.SectionId==section.Id);ReloadMap(false);
        },true);
    }
    void Append(Section section)
    {
        if(!CanEdit()||song==null)return;
        if(RunOrder.Steps(song).Count>=512){ShowNotice("This arrangement already has 512 steps.",true);return;}
        Snapshot();RunOrder.Materialize(song);song.Arrangement.Add(new Step{SectionId=section.Id});ReloadMap(false);
    }
    void RepeatStep(int index)
    {
        if(!CanEdit()||song==null)return;
        var step=RunOrder.Steps(song)[index];
        var form=Stack();
        var repeat=FieldInput(form,"Total passes",step.Repeats.ToString(),2);
        form.AddItem(Para("Choose 1 to 32 passes. One plays this section once.",13));
        Panel("Repeat section",form,"Set passes",()=>{
            var n=(int)Number(repeat,1,32,true);
            Snapshot();RunOrder.Materialize(song);song.Arrangement[index].Repeats=n;
            Dismiss();ReloadMap(false);return true;
        },focus:repeat,width:435);
    }
    void ResetOrder()
    {
        if(!CanEdit()||song==null)return;
        Confirm("Play in source order?","Use each section once, in the order it appears on the timeline.","Use source order",()=>{
            Snapshot();song.Arrangement.Clear();ReloadMap(false);
        });
    }
    void StepMenu(Control owner,int index)
    {
        if(!CanEdit()||song==null)return;
        var items=new List<Option>();int length=RunOrder.Steps(song).Count;
        void Change(Action<List<Step>> action){
            Snapshot();RunOrder.Materialize(song);action(song.Arrangement);ReloadMap(false);
        }
        if(index>0)items.Add(new("up","Move up",()=>Change(o=>(o[index],o[index-1])=(o[index-1],o[index]))));
        if(index<length-1)items.Add(new("down","Move down",()=>Change(o=>(o[index],o[index+1])=(o[index+1],o[index]))));
        items.Add(new("loop","Set passes",()=>RepeatStep(index)));
        if(length<512)items.Add(new("copy","Duplicate step",()=>Change(o=>o.Insert(index+1,RunOrder.Clone(o[index])))));
        if(length>1)items.Add(new("remove","Omit this step",()=>Change(o=>o.RemoveAt(index)),true));
        Menu(owner,items.ToArray());
    }
}
