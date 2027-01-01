using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace PaxTrack;

internal enum Visibility { Visible, Hidden, Collapsed }

/// <summary>
/// The few WPF member names the desk files use, expressed on Avalonia controls. They keep
/// each ported file close enough to its Windows original to compare line by line.
/// </summary>
internal static class Compat
{
    sealed class Mark;
    static readonly AttachedProperty<bool> Veiled = AvaloniaProperty.RegisterAttached<Mark, Control, bool>("Veiled");

    extension(Control control)
    {
        public double ActualWidth => control.Bounds.Width;
        public double ActualHeight => control.Bounds.Height;

        // Hidden keeps its place in the layout but takes no input and has no accessible presence.
        public Visibility Visibility
        {
            get => !control.IsVisible ? Visibility.Collapsed : control.GetValue(Veiled) ? Visibility.Hidden : Visibility.Visible;
            set
            {
                bool veil = value == Visibility.Hidden;
                control.IsVisible = value != Visibility.Collapsed;
                if (control.GetValue(Veiled) == veil) return;
                control.SetValue(Veiled, veil);
                control.Opacity = veil ? 0 : 1;
                control.IsHitTestVisible = !veil;
                if (control is Button) control.Focusable = !veil;
                AutomationProperties.SetAccessibilityView(control, veil ? AccessibilityView.Raw : AccessibilityView.Default);
            }
        }

        public object? ToolTip
        {
            get => Avalonia.Controls.ToolTip.GetTip(control);
            set => Avalonia.Controls.ToolTip.SetTip(control, value);
        }

        /// <summary>WPF IsVisible: attached, and no ancestor is hidden or collapsed.</summary>
        public bool IsShown
        {
            get
            {
                if (!control.IsEffectivelyVisible || TopLevel.GetTopLevel(control) == null) return false;
                for (Visual? item = control; item != null; item = item.GetVisualParent())
                    if (item.GetValue(Veiled)) return false;
                return true;
            }
        }
    }

    extension(ScrollViewer viewer)
    {
        public double HorizontalOffset => viewer.Offset.X;
        public double VerticalOffset => viewer.Offset.Y;
        public double ScrollableWidth => Math.Max(0, viewer.Extent.Width - viewer.Viewport.Width);
        public double ScrollableHeight => Math.Max(0, viewer.Extent.Height - viewer.Viewport.Height);
        public void ScrollToHorizontalOffset(double x) => viewer.Offset = viewer.Offset.WithX(Math.Clamp(x, 0, viewer.ScrollableWidth));
        public void ScrollToVerticalOffset(double y) => viewer.Offset = viewer.Offset.WithY(Math.Clamp(y, 0, viewer.ScrollableHeight));
    }

    /// <summary>Right-click, or Control-click as macOS defines it. Runs before the control's own click.</summary>
    public static void OnSecondaryClick(this Control control, Action action)
    {
        bool armed = false;
        control.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            var point = e.GetCurrentPoint(control).Properties;
            armed = point.IsRightButtonPressed ||
                    OperatingSystem.IsMacOS() && point.IsLeftButtonPressed && e.KeyModifiers == KeyModifiers.Control;
            if (armed) e.Handled = true;
        }, RoutingStrategies.Tunnel);
        control.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (!armed) return;
            armed = false; e.Handled = true;
            var at = e.GetPosition(control);
            if (new Rect(control.Bounds.Size).Contains(at)) action();
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>The keyboard equivalents of a context menu: Menu key, Shift+F10, or Control+Return on a Mac.</summary>
    public static void OnMenuKey(this Control control, Action action) =>
        control.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Apps || e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift ||
                e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control)
            { action(); e.Handled = true; }
        }, RoutingStrategies.Tunnel);
}
