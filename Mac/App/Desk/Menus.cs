using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;

namespace PaxTrack;

internal sealed partial class Desk
{
    // The menu bar repeats commands the desk already has. Each entry goes through the same
    // guards as its shortcut. Single-letter keys and arrows appear in Help instead, because a
    // menu shortcut would take them away from text fields.
    readonly List<(NativeMenuItem Item,Func<bool> Ready)> menuStates=[];

    bool CanCommand=>booted && !shutdown && !busy && !HasOverlay;
    TextBox? Editor
    {
        get
        {
            var focused=stageWindow is {IsActive:true} stage?stage.FocusManager?.GetFocusedElement():Focused;
            return focused as TextBox;
        }
    }

    internal void BuildMenus(Application app)
    {
        var about=new NativeMenu();
        Item(about,"About PaxTrack",()=>{Activate();Go(Page.Help);},()=>CanCommand);
        NativeMenu.SetMenu(app,about);
        AttachMenus(this);
    }

    // macOS shows the menu bar of the active window, so the stage window needs its own copy.
    void AttachMenus(Window window)
    {
        var bar=new NativeMenu();
        int first=menuStates.Count;
        NativeMenu Group(string title)
        {
            var menu=new NativeMenu();
            menu.NeedsUpdate+=(_,_)=>PaintMenus();
            bar.Add(new NativeMenuItem(title){Menu=menu});
            return menu;
        }
        var file=Group("File");
        Item(file,"New Song",NewSong,()=>CanCommand,Key.N);
        Item(file,"New Set",NewSet,()=>CanCommand);
        Item(file,"Open Sets",()=>Go(Page.Sets),()=>CanCommand,Key.O);
        Line(file);
        Item(file,"Save",()=>Save(true),()=>CanCommand,Key.S);
        Item(file,"Restore Previous Save…",RestoreLast,()=>CanCommand);
        Line(file);
        Item(file,"Import Stems…",PickStems,()=>CanCommand && song!=null,Key.I);
        Item(file,"Import Backup…",ImportSet,()=>CanCommand);
        Item(file,"Export Backup…",ExportSet,()=>CanCommand);
        Line(file);
        Item(file,"Close Window",()=>{if(stageWindow is {IsActive:true} stage)stage.Close();else Close();},()=>true,Key.W);

        var edit=Group("Edit");
        Item(edit,"Undo",()=>{if(Editor is {} box)box.Undo();else if(!HasOverlay)Undo();},()=>Editor!=null||CanCommand&&undo.Count>0,Key.Z);
        Item(edit,"Redo",()=>{if(Editor is {} box)box.Redo();else if(!HasOverlay)Undo(true);},()=>Editor!=null||CanCommand&&redo.Count>0,Key.Z,KeyModifiers.Shift);
        Line(edit);
        Item(edit,"Cut",()=>Editor?.Cut(),()=>Editor!=null,Key.X);
        Item(edit,"Copy",()=>Editor?.Copy(),()=>Editor!=null,Key.C);
        Item(edit,"Paste",()=>Editor?.Paste(),()=>Editor!=null,Key.V);
        Item(edit,"Select All",()=>Editor?.SelectAll(),()=>Editor!=null,Key.A);
        Line(edit);
        Item(edit,"Song Settings…",EditSong,()=>CanCommand && song!=null);
        Item(edit,"Set Notes…",EditSet,()=>CanCommand);
        Item(edit,"Add Marker…",AddMarker,()=>CanCommand && ready);

        bool Cued()=>CanCommand && ready;
        var transportMenu=Group("Transport");
        Item(transportMenu,"Play or Pause",Play,Cued);
        Item(transportMenu,"Stop and Cue",Stop,Cued);
        Line(transportMenu);
        Item(transportMenu,"Previous Song",()=>NextSong(-1),()=>CanCommand && song!=null && set.Songs.IndexOf(song)>0);
        Item(transportMenu,"Next Song",()=>NextSong(1),()=>CanCommand && song!=null && set.Songs.IndexOf(song)<set.Songs.Count-1);
        Line(transportMenu);
        Item(transportMenu,"Loop Section",ToggleLoop,Cued);
        Item(transportMenu,"Mark or Clear Range",Range,Cued);
        Item(transportMenu,"Toggle Click",ToggleClick,Cued);
        Item(transportMenu,"Click and Count-in…",ClickOptions,()=>CanCommand && song!=null);
        Line(transportMenu);
        Item(transportMenu,"Panic",()=>EmergencyStop(),()=>booted && !shutdown,Key.OemPeriod);

        var view=Group("View");
        foreach(var target in new[]{Page.Tracks,Page.Mixer,Page.Arrange,Page.Stage,Page.Outputs})
            Item(view,target.ToString(),()=>Go(target),()=>CanCommand);
        Line(view);
        Item(view,"Zoom In",()=>Zoom(1),()=>Cued() && page==Page.Tracks,Key.OemPlus);
        Item(view,"Zoom Out",()=>Zoom(-1),()=>Cued() && page==Page.Tracks,Key.OemMinus);
        Item(view,"Fit Song",()=>Zoom(0),()=>Cued() && page==Page.Tracks,Key.D0);
        Line(view);
        Item(view,"Enter or Exit Full Screen",()=>ToggleFullScreen(stageWindow is {IsActive:true} stage?stage:this),()=>true,Key.F,KeyModifiers.Control);

        var windows=Group("Window");
        Item(windows,"Minimize",()=>(stageWindow is {IsActive:true} stage?stage:this).WindowState=WindowState.Minimized,()=>true,Key.M);
        Item(windows,"Zoom",MaximizeOrRestore,()=>true);
        Line(windows);
        Item(windows,"Open or Close Stage Window",ToggleStageWindow,()=>stageWindow!=null||Cued() && !panic);

        var help=Group("Help");
        Item(help,"Using PaxTrack",()=>{Activate();Go(Page.Help);},()=>CanCommand,Key.OemQuestion);
        Item(help,"Guide and Licenses",()=>_=Launcher.LaunchDirectoryInfoAsync(Documents),()=>Documents.Exists);
        var mine=menuStates.Skip(first).ToArray();
        window.Closed+=(_,_)=>menuStates.RemoveAll(mine.Contains);
        PaintMenus();
        NativeMenu.SetMenu(window,bar);
    }
    // Mac/Tools/package.py puts these inside the app, so they stay with it when it is moved.
    static readonly DirectoryInfo Documents=new(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","Resources","Documents")));
    static void Line(NativeMenu menu)=>menu.Add(new NativeMenuItemSeparator());
    void Item(NativeMenu menu,string title,Action run,Func<bool> allowed,Key key=Key.None,KeyModifiers extra=KeyModifiers.None)
    {
        var item=new NativeMenuItem(title);
        if(key!=Key.None)item.Gesture=new KeyGesture(key,Command|extra);
        item.Click+=(_,_)=>{
            if(Cocoa.KeyRepeats()!=true && allowed())run();
        };
        menu.Add(item);menuStates.Add((item,allowed));
    }
    void PaintMenus()
    {
        foreach(var (item,allowed) in menuStates)
        {
            bool on=allowed();
            if(item.IsEnabled!=on)item.IsEnabled=on;
        }
    }
}
