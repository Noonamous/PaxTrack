using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PaxTrack;

/// <summary>Real desk, real layout and Skia text, no display. Input enters at the window, below every handler.</summary>
internal static class InputTest
{
    [STAThread]
    static int Main()
    {
        App.VerifyMode = "--input";
        Directory.CreateDirectory(App.RunFolder);
        using var files = App.session = new SessionFiles(App.DataFolder);
        int code = AppBuilder.Configure<App>().UseSkia().UseHarfBuzz().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont().StartWithClassicDesktopLifetime([], ShutdownMode.OnMainWindowClose);
        Console.WriteLine(File.ReadAllText(Path.Combine(App.RunFolder, "input.txt")));
        return code;
    }
}

internal sealed partial class Desk
{
    partial void InputPass(ref Task? run) => run = InputChecks();

    static RawInputModifiers Raw(KeyModifiers mods) => (RawInputModifiers)(int)mods;
    void Down(Key key, KeyModifiers mods = KeyModifiers.None) => this.KeyPress(key, Raw(mods), PhysicalKey.None, null);
    void Up(Key key, KeyModifiers mods = KeyModifiers.None) => this.KeyRelease(key, Raw(mods), PhysicalKey.None, null);
    void Hit(Key key, KeyModifiers mods = KeyModifiers.None) { Down(key, mods); Up(key, mods); }
    Point Center(Control item, double x = .5, double y = .5)
    {
        screen.UpdateLayout();
        return item.TranslatePoint(new Point(item.Bounds.Width * x, item.Bounds.Height * y), this)!.Value;
    }
    void Click(Point at, MouseButton button = MouseButton.Left, KeyModifiers mods = KeyModifiers.None)
    {
        this.MouseMove(at, Raw(mods));
        this.MouseDown(at, button, Raw(mods));
        this.MouseUp(at, button, Raw(mods));
    }
    void Drag(Point from, Point to)
    {
        this.MouseMove(from); this.MouseDown(from, MouseButton.Left);
        for (int i = 1; i <= 8; i++) this.MouseMove(from + (to - from) * (i / 8d), RawInputModifiers.LeftMouseButton);
        this.MouseUp(to, MouseButton.Left);
    }
    Button Find(string name) => Descendants<Button>(HasOverlay ? overlay : screen).First(b => b.IsShown && AutomationProperties.GetName(b) == name);
    Slider FindFader(string name) => Descendants<Slider>(screen).Single(b => b.IsShown && AutomationProperties.GetName(b) == name);

    async Task InputChecks()
    {
        await OpenFixture();
        FocusManager?.Focus(null);
        await KeyboardChecks();
        await PointerChecks();
        await FormChecks();
        await DropChecks();
        await MenuBarChecks();
        await AccessibilityChecks();
        Log("VERIFIED");
    }

    async Task KeyboardChecks()
    {
        Down(Key.Space); Check(mix.Playing, "Space starts playback");
        Down(Key.Space); Down(Key.Space); Check(mix.Playing, "Holding Space does not toggle again");
        Up(Key.Space); Hit(Key.Space); Check(!mix.Playing, "Space pauses");
        Hit(Key.Home); Check(mix.Position == 0, "Home cues the start");
        Down(Key.Right); Down(Key.Right); Up(Key.Right);
        Check(mix.Position == Clock.Frames(10), "Right skips five seconds and repeats while held");
        Hit(Key.Left); Check(mix.Position == Clock.Frames(5), "Left skips back");
        Hit(Key.L); Check(mix.Loop, "L loops the section"); Hit(Key.L); Check(!mix.Loop, "L releases the loop");
        Hit(Key.R); Hit(Key.Right); Hit(Key.R);
        Check(mix.RangeStart == Clock.Frames(5) && mix.RangeEnd == Clock.Frames(10), "R marks A, then B"); Hit(Key.R); Check(mix.RangeEnd == 0, "R clears the range");
        bool click = song!.Click; Hit(Key.C); Check(song.Click != click, "C toggles the click"); Hit(Key.C);
        Hit(Key.OemCloseBrackets); Check(mix.StepIndex == 1, "] cues the next step while stopped"); Hit(Key.OemOpenBrackets); Check(mix.StepIndex == 0, "[ cues the previous step");
        Hit(Key.Space); Hit(Key.OemCloseBrackets); Check(mix.Queued == 1, "] queues while playing"); Hit(Key.Space); Hit(Key.Home);
        foreach (var (key, target) in new[] { (Key.D2, Page.Mixer), (Key.D3, Page.Arrange), (Key.D4, Page.Stage), (Key.D5, Page.Outputs), (Key.D6, Page.Sets), (Key.F1, Page.Help), (Key.D1, Page.Tracks) })
        { Hit(key); Check(page == target, $"{key} opens {target}"); await Idle(20); }
        var before = song;
        Hit(Key.Right, Command); await Until(() => !busy && song != before, "Command and an arrow changes song"); Hit(Key.Left, Command); await Until(() => !busy && song == before, "And back");
        Hit(Key.Space); Hit(Key.Escape); Check(panic && !mix.Playing && !host.Running, "Escape is the emergency stop");
        Hit(Key.Space); Check(!mix.Playing && page == Page.Outputs, "Space cannot restart after an emergency stop");
        ResetPanic(); Go(Page.Tracks); await Idle();
    }

    async Task PointerChecks()
    {
        var lanes = Descendants<SignalLane>(screen).Where(l => l.IsShown).ToArray();
        Click(Center(lanes[0], .5)); Check(Math.Abs(mix.Position - Clock.Frames(30)) < Clock.Frames(.1), "Clicking a waveform seeks");
        Drag(Center(lanes[1], .25), Center(lanes[1], .5));
        Check(Math.Abs(mix.RangeStart - Clock.Frames(15)) < Clock.Frames(.2) && Math.Abs(mix.RangeEnd - Clock.Frames(30)) < Clock.Frames(.2), "Dragging a waveform loops that range");
        Hit(Key.R); Check(mix.RangeEnd == 0 && dragStart == null, "Range released");
        this.MouseWheel(Center(lanes[0], .5), new Vector(0, 1), Raw(Command)); Check(zoom == 2, "Command and the wheel zooms in"); await Idle(320);
        lanes = Descendants<SignalLane>(screen).Where(l => l.IsShown).ToArray();
        this.MouseWheel(Center(lanes[0], .5), new Vector(0, -1), Raw(Command)); Check(zoom == 1, "And out"); await Idle(320);
        lanes = Descendants<SignalLane>(screen).Where(l => l.IsShown).ToArray();
        var still = Center(lanes[0], .5);
        for (int i = 0; i < 12; i++) this.MouseWheel(still, new Vector(0, .05), Raw(Command));
        Check(zoom == 2, "A trackpad swipe moves one zoom level, not twelve"); Zoom(0); await Idle(320);
        lanes = Descendants<SignalLane>(screen).Where(l => l.IsShown).ToArray();
        Click(Center(lanes[0]), MouseButton.Right); Check(HasOverlay && menuVisible, "Right-clicking a waveform opens its menu"); await Idle();
        var first = Focused; Hit(Key.Down); Check(first is Button && Focused != first && Focused is Button, "Arrow keys move through a menu");
        Hit(Key.Escape); Check(!HasOverlay && !panic, "Escape closes a menu without an emergency stop");
        Click(Center(Find("Monitor split")), MouseButton.Right); Check(HasOverlay && Descendants<Button>(overlay).Any(b => AutomationProperties.GetName(b) == "Duplicate song"), "Right-clicking a song opens its options");
        Click(new Point(700, 860)); Check(!HasOverlay && !mix.Playing, "Clicking outside closes a menu and nothing else");
        await Idle();

        var sections = Find("Pulses"); Click(Center(Find("Channel check"))); Seek(0); Play();
        Click(Center(sections)); Check(mix.Queued == 2 && RunOrder.At(song!, mix.Position).Name == "Start", "Clicking a section while playing queues it");
        Click(Center(sections), mods: KeyModifiers.Shift); Check(RunOrder.At(song!, mix.Position).Name == "Pulses", "Shift-click jumps at once"); Stop();

        var fader = FindFader("Reference level"); int edits = undo.Count; double was = song!.Stems[0].Db;
        var knob = Descendants<Thumb>(fader).Single();
        Drag(Center(knob), Center(knob) - new Point(30, 0));
        Check(song.Stems[0].Db < was - 3 && undo.Count == edits + 1, $"Dragging a fader moves the level as one undo step ({was} to {song.Stems[0].Db})");
        Check(song.Stems[0].Db * 2 == Math.Round(song.Stems[0].Db * 2), "Levels keep half-decibel steps");
        double level = song.Stems[0].Db; Hit(Key.Up); Check(song.Stems[0].Db == level + .5, "An arrow key moves a focused fader one step");
        long at = mix.Position; Hit(Key.Right); Check(song.Stems[0].Db == level + 1 && mix.Position == at, "A focused fader keeps the arrows from seeking");
        var spot = Center(fader, .3); Click(spot); Check(song.Stems[0].Db < -30, "Clicking the track moves there"); Click(spot); await Idle(20);
        Check(song.Stems[0].Db == 0, "Double-clicking a fader resets it to 0 dB");
        Undo(); await Until(() => !busy && ready, "Undo reloads the mix"); Go(Page.Mixer); await Idle();
        var tall = FindFader("Reference level"); var cap = Descendants<Thumb>(tall).Single(); was = song!.Stems[0].Db;
        Drag(Center(cap), Center(cap) + new Point(0, 60)); Check(song.Stems[0].Db < was - 5, "Dragging a mixer fader down lowers the level");
        tall.Value = 6; screen.UpdateLayout(); Check(cap.TranslatePoint(default, tall)!.Value.Y < 12, "The loudest position is at the top");
        Go(Page.Tracks); await Idle();
    }

    async Task FormChecks()
    {
        int songs = set.Songs.Count;
        Hit(Key.N, Command); await Idle(); Check(HasOverlay && Focused is TextBox, "Command N opens the form with its first field focused");
        Hit(Key.Enter); Check(HasOverlay && formError is { IsVisible: true }, "Return with no title explains what is missing");
        this.KeyTextInput("Slow L song"); Down(Key.Space); Up(Key.Space);
        Check(!mix.Playing && !mix.Loop && ((TextBox)Focused!).Text!.StartsWith("Slow L song"), "Typing never reaches the transport");
        var panel = overlay.Children[^1];
        for (int i = 0; i < 24; i++) { Hit(Key.Tab); Check2(Focused is Visual v && (panel == v || panel.IsVisualAncestorOf(v)), "Tab left the form"); }
        Check(true, "Tab stays inside the open form");
        Click(new Point(100, 450)); Check(HasOverlay, "Clicking outside keeps a form open");
        Input("Song title").Focus(); Hit(Key.Enter); await Until(() => !busy && set.Songs.Count == songs + 1, "Return submits the form");
        Hit(Key.Z, Command); await Until(() => !busy && set.Songs.Count == songs, "Command Z undoes it");
        Hit(Key.Z, Command | KeyModifiers.Shift); await Until(() => !busy && set.Songs.Count == songs + 1, "Shift Command Z reapplies it");
        Hit(Key.Z, Command); await Until(() => !busy && set.Songs.Count == songs, "Undo again");
        Hit(Key.M); await Idle(); Check(HasOverlay, "M opens the marker form"); Play(); Check(!mix.Playing, "Playback cannot start behind a form"); Hit(Key.Escape); Check(!HasOverlay && !panic, "Escape closes the form");
        Go(Page.Sets); await Idle(); Descendants<TextBox>(screen).First(b => AutomationProperties.GetName(b) == "Find a set").Focus();
        Hit(Key.D2); Hit(Key.L); Check(page == Page.Sets && !mix.Loop, "Shortcuts stay out of the search field"); Go(Page.Tracks); await Idle();
        void Check2(bool ok, string what) { if (!ok) Check(false, what); }
    }

    async Task DropChecks()
    {
        DragDrop.SetAllowDrop(this, true);
        string folder = Path.Combine(App.Scratch, "Drop"); Directory.CreateDirectory(folder);
        string good = Path.Combine(folder, "Bass.wav"), bad = Path.Combine(folder, "Old.wma");
        File.Copy(Path.Combine(library.Root, set.Id, song!.Stems[0].File), good, true); File.WriteAllText(bad, "x");
        await Offer(good); Check(HasOverlay && Descendants<TextBlock>(overlay).Any(t => t.Text == "Bass.wav"), "Dropping a file asks before importing it");
        Dismiss();
        await Offer(bad); Check(!HasOverlay && notice.IsVisible, "A WMA file is refused with a reason"); ClearNotice();
        Play(); await Offer(good); Check(!HasOverlay && mix.Playing, "A drop during playback is ignored"); Stop();
        async Task Offer(string path)
        {
            var file = await StorageProvider.TryGetFileFromPathAsync(new Uri(path));
            using var data = new DataTransfer(); data.Add(DataTransferItem.CreateFile(file!));
            var at = new Point(800, 400);
            this.DragDrop(at, Avalonia.Input.Raw.RawDragEventType.DragEnter, data, DragDropEffects.Copy);
            this.DragDrop(at, Avalonia.Input.Raw.RawDragEventType.DragOver, data, DragDropEffects.Copy);
            this.DragDrop(at, Avalonia.Input.Raw.RawDragEventType.Drop, data, DragDropEffects.Copy);
            await Idle();
        }
    }

    async Task MenuBarChecks()
    {
        Check(menuStates.Count > 30, $"The menu bar holds {menuStates.Count} commands");
        void Choose(string title)
        {
            PaintMenus();
            var item = menuStates.Last(m => m.Item.Header == title).Item;
            Check2(item.IsEnabled, title);
            ((INativeMenuItemExporterEventsImplBridge)item).RaiseClicked();
        }
        void Check2(bool ok, string title) { if (!ok) Check(false, title + " is unavailable"); }
        Choose("Play or Pause"); Check(mix.Playing, "Menu play"); Choose("Panic"); Check(panic, "Menu panic"); ResetPanic();
        foreach (var target in new[] { "Mixer", "Arrange", "Stage", "Outputs", "Tracks" }) { Choose(target); Check(page.ToString() == target, "Menu opens " + target); await Idle(20); }
        Choose("New Song"); await Idle(); PaintMenus();
        Check(!menuStates.Single(m => m.Item.Header == "New Set").Item.IsEnabled && menuStates.Single(m => m.Item.Header == "Paste").Item.IsEnabled, "A form leaves only editing and window commands");
        var box = (TextBox)Focused!; box.Text = "abc"; Choose("Select All"); Check(box.SelectedText == "abc", "Select All works on the focused field"); Hit(Key.Escape);
        Choose("Add Marker…"); Check(HasOverlay, "Menu marker form"); Dismiss();
        Go(Page.Stage); await Idle(); Choose("Open or Close Stage Window"); await Idle(); Check(stageWindow != null, "Menu opens the stage window"); int many = menuStates.Count;
        stageWindow!.KeyPress(Key.F11, RawInputModifiers.None, PhysicalKey.F11, null); Check(stageWindow.WindowState == WindowState.FullScreen, "F11 fills the screen");
        stageWindow.KeyPress(Key.F, Raw(Command | KeyModifiers.Control), PhysicalKey.F, null); Check(stageWindow.WindowState == WindowState.Normal, "Control Command F restores it");
        Play(); stageWindow.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); await Idle();
        Check(panic && !mix.Playing && stageWindow == null && menuStates.Count < many, "Escape in the stage window stops everything and closes it"); ResetPanic();
        Go(Page.Tracks); await Idle();
    }

    async Task AccessibilityChecks()
    {
        foreach (var target in Enum.GetValues<Page>())
        {
            Go(target); await Idle();
            int buttons = 0, others = 0;
            foreach (var item in Exposed(ControlAutomationPeer.CreatePeerForElement(this)))
            {
                var kind = item.GetAutomationControlType();
                if (kind is not (AutomationControlType.Button or AutomationControlType.Slider or AutomationControlType.Edit)) continue;
                if (string.IsNullOrWhiteSpace(item.GetName())) Check(false, $"Unnamed {kind} on {target}");
                if (kind == AutomationControlType.Button) buttons++; else others++;
            }
            Check(buttons > 8, $"{target}   {buttons} buttons and {others} fields or faders are named for VoiceOver");
        }
        Go(Page.Mixer); await Idle();
        var peer = ControlAutomationPeer.CreatePeerForElement(FindFader("Pulse train level"));
        var range = peer.GetProvider<IRangeValueProvider>()!; range.SetValue(-20);
        Check(range.Minimum == -60 && range.Maximum == 6 && song!.Stems[1].Db == -20, "Assistive technology reads and sets a fader");
        var mute = Find("Mute Pulse train"); ControlAutomationPeer.CreatePeerForElement(mute).GetProvider<IInvokeProvider>()!.Invoke(); await Idle();
        Check(song.Stems[1].Mute, "Assistive technology presses a button");
        Go(Page.Tracks); await Idle();
        Check(!Exposed(ControlAutomationPeer.CreatePeerForElement(this)).Any(p => p.GetName() == "Reset peaks"), "Controls of other views are not exposed");
        static IEnumerable<AutomationPeer> Exposed(AutomationPeer root)
        {
            foreach (var child in root.GetChildren())
            {
                if (child.IsControlElement()) yield return child;
                foreach (var next in Exposed(child)) yield return next;
            }
        }
    }
}
