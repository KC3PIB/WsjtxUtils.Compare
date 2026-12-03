using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Attribute = Terminal.Gui.Drawing.Attribute;

namespace WsjtxUtils.Compare.ConsoleApp;

internal static class DashboardTheme
{
    private static readonly bool UseColor = string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR"));
    private static readonly Color Surface = new(17, 31, 53);
    private static readonly Color Panel = new(27, 45, 66);
    private static readonly Color Ink = new(239, 246, 253);

    public static readonly Scheme Background = Make(Ink, Surface);
    public static readonly Scheme Card = Make(Ink, Panel);
    public static readonly Scheme Muted = Make(new Color(181, 200, 220), Surface);
    public static readonly Scheme ReceiverA = Make(new Color(213, 194, 255), Panel);
    public static readonly Scheme ReceiverB = Make(new Color(150, 238, 220), Panel);
    public static readonly Scheme Good = Make(new Color(155, 235, 191), Surface);
    public static readonly Scheme Warning = Make(new Color(255, 213, 135), Surface);
    public static readonly Scheme Error = Make(new Color(255, 168, 164), Surface);
    public static readonly Scheme Primary = Make(new Color(219, 255, 243), new Color(20, 85, 87));
    public static readonly Scheme Input = Make(Ink, new Color(42, 60, 82));

    public static void Apply(View view, Scheme scheme)
    {
        if (UseColor && (!view.HasScheme || !ReferenceEquals(view.GetScheme(), scheme)))
            view.SetScheme(scheme);
    }

    public static FrameView Frame(string title, Scheme scheme)
    {
        var frame = new FrameView { Title = title, BorderStyle = LineStyle.Single, CanFocus = true };
        Apply(frame, scheme);
        return frame;
    }

    public static void ArrangeCard(FrameView frame, Label heading, bool framed)
    {
        frame.BorderStyle = framed ? LineStyle.Single : LineStyle.None;
        heading.Visible = !framed;
    }

    private static Scheme Make(Color foreground, Color background) => new(new Attribute(foreground, background))
    {
        Focus = new Attribute(Surface, Ink),
        HotFocus = new Attribute(Surface, Ink, TextStyle.Underline),
        HotNormal = new Attribute(foreground, background, TextStyle.Underline),
        Active = new Attribute(Ink, new Color(57, 78, 101)),
        Disabled = new Attribute(new Color(150, 169, 189), background)
    };
}
