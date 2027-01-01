using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace PaxTrack;

// Hand-drawn 24-unit pictograms. The dove is the supplied Pax identity asset.
internal static class Icons
{
    static readonly Dictionary<string, string> Lines = new() {
        ["tracks"]="M3 7H5M8 3V11M11 5V9M14 2V12M17 4V10M20 7H21 M3 17H6M9 14V20M12 12V22M15 15V19M18 16V18M21 17H21",
        ["mixer"]="M5 3V8M5 12V21M12 3V14M12 18V21M19 3V6M19 10V21 M3 8H7V12H3Z M10 14H14V18H10Z M17 6H21V10H17Z",
        ["arrange"]="M4 4H20V8H4Z M4 11H13V15H4Z M16 11H20V15H16Z M4 18H9V21H4Z M12 18H20V21H12Z",
        ["stage"]="M4 4H20Q22 4 22 6V15Q22 17 20 17H4Q2 17 2 15V6Q2 4 4 4Z M8 21H16 M12 17V21 M8 9H16 M10 12H14",
        ["outputs"]="M3 4H21V14H3Z M7 9H7.3 M11 9H11.3 M16 8H18V10H16Z M12 14V20 M4 20H20",
        ["sets"]="M3 6H10L12 8H21V20H3Z M4 3H11L13 5H20",
        ["panel"]="M4 4H20Q22 4 22 6V18Q22 20 20 20H4Q2 20 2 18V6Q2 4 4 4Z M9 4V20 M14 9L17 12L14 15",
        ["panelOpen"]="M4 4H20Q22 4 22 6V18Q22 20 20 20H4Q2 20 2 18V6Q2 4 4 4Z M9 4V20 M17 9L14 12L17 15",
        ["silent"]="M11 4L6 9H3V15H6L11 20Z M16 9L22 15 M22 9L16 15",
        ["volume"]="M11 4L6 9H3V15H6L11 20Z M15 9Q18 12 15 15M18 6Q24 12 18 18",
        ["panic"]="M8 3H16L21 8V16L16 21H8L3 16V8Z M12 7V13M12 16V16.3",
        ["help"]="M2.5 12A9.5 9.5 0 1 0 21.5 12A9.5 9.5 0 1 0 2.5 12Z M9 9Q9.1 6.5 12 6.5C16 6.5 16 10 13 11.5Q12 12 12 13.5M12 17V17.2",
        ["add"]="M5 12H19M12 5V19", ["minus"]="M5 12H19", ["close"]="M5 5L19 19M19 5L5 19",
        ["down"]="M6 9L12 15L18 9", ["up"]="M6 15L12 9L18 15", ["back"]="M15 6L9 12L15 18",
        ["right"]="M9 6L15 12L9 18", ["forward"]="M4 12H20M14 6L20 12L14 18",
        ["check"]="M4 12L9 17L20 6", ["edit"]="M4 20L8 19L21 6L18 3L5 16Z M15 6L18 9",
        ["more"]="M4 12H4.1M12 12H12.1M20 12H20.1",
        ["loop"]="M18 2L21 5L18 8 M21 5H8Q3 5 3 10V12 M6 16L3 19L6 22M3 19H16Q21 19 21 14V12",
        ["click"]="M9 3H14L20 21H3Z M6 16H14 M11 17L20 6 M17 7L20 10",
        ["flag"]="M5 21V4M5 5C12 0 12 8 20 4V14C12 18 12 10 5 15",
        ["save"]="M4 3H16L21 8V21H3V3Z M8 3V9H15V3 M8 21V14H16V21",
        ["import"]="M12 3V15M7 10L12 15L17 10 M4 15V20H20V15",
        ["backup"]="M12 15V3M7 8L12 3L17 8 M4 15V20H20V15",
        ["history"]="M3 4V10H9 M3 10A9 9 0 1 1 6 19 M12 7V12L16 14",
        ["replace"]="M4 8H20L16 4 M20 16H4L8 20",
        ["remove"]="M4 6H20M9 6V3H15V6M6 6L7 21H17L18 6M10 10V17M14 10V17",
        ["copy"]="M8 8H20V21H8Z M5 16H3V3H15V5",
        ["shield"]="M12 2L20 5V10C20 16 17 19 12 22C7 19 4 16 4 10V5Z M8 11L11 14L16 9",
        ["clock"]="M3 12A9 9 0 1 0 21 12A9 9 0 1 0 3 12Z M12 7V12L16 14",
        ["ruler"]="M3 6H21V18H3Z M7 6V11M12 6V9M17 6V11",
        ["expand"]="M4 10V4H10M20 10V4H14M4 14V20H10M20 14V20H14",
        ["zoomIn"]="M3 10A7 7 0 1 0 17 10A7 7 0 1 0 3 10Z M15 15L21 21 M7 10H13M10 7V13",
        ["zoomOut"]="M3 10A7 7 0 1 0 17 10A7 7 0 1 0 3 10Z M15 15L21 21 M7 10H13",
        ["notes"]="M5 3H19V17L15 21H5Z M14 21V16H19 M9 8H15M9 12H13",
        ["undo"]="M9 4L3 10L9 16 M3 10H14Q21 10 21 17V19",
        ["redo"]="M15 4L21 10L15 16M21 10H10Q3 10 3 17V19",
        ["min"]="M4 13H20", ["max"]="M5 5H19V19H5Z", ["restore"]="M5 8H16V19H5Z M8 5H19V16",
        ["link"]="M9 8L12 5A5 5 0 0 1 19 12L16 15 M8 9L5 12A5 5 0 0 0 12 19L15 16 M8 16L16 8"
    };
    static readonly Dictionary<string,string> Filled = new() {
        ["play"]="M6 3.5Q6 2 7.6 2.9L21 11Q22.5 12 21 13L7.6 21.1Q6 22 6 20.5Z",
        ["pause"]="M5 4H10V20H5Z M14 4H19V20H14Z",
        ["stop"]="M5 5H19V19H5Z",
        ["next"]="M4 4L16 12L4 20Z M17 4H20V20H17Z",
        ["prev"]="M20 4L8 12L20 20Z M4 4H7V20H4Z",
        ["dot"]="M9 12A3 3 0 1 0 15 12A3 3 0 1 0 9 12Z"
    };
    static readonly Dictionary<string,Geometry> Shapes=new(StringComparer.Ordinal);
    internal static FrameworkElement Get(string icon, double size=19, Brush? color=null)
    {
        bool filled=Filled.ContainsKey(icon);
        if(!Shapes.TryGetValue(icon,out var geometry)){
            geometry=Geometry.Parse(filled?Filled[icon]:Lines[icon]);
            geometry.Freeze();Shapes.Add(icon,geometry);
        }
        var line=new System.Windows.Shapes.Path {
            Data=geometry, StrokeThickness=icon=="more"?3.5:1.75,
            StrokeStartLineCap=PenLineCap.Round, StrokeEndLineCap=PenLineCap.Round, StrokeLineJoin=PenLineJoin.Round,
            Fill=filled?color??Ui.Text:null, Stroke=filled?null:color??Ui.Text
        };
        var plane=new Canvas{Width=24,Height=24,IsHitTestVisible=false};
        plane.Children.Add(line);
        return new Viewbox{Width=size,Height=size,Child=plane,VerticalAlignment=VerticalAlignment.Center};
    }
}
