using System.Collections.ObjectModel;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace WsjtxUtils.Compare.ConsoleApp;

internal sealed class HelpView : View
{
    private readonly ListView _topics = new() { Width = Dim.Fill(), Height = Dim.Fill() };
    private int _width;

    public HelpView()
    {
        Y = 2;
        Width = Dim.Fill();
        Height = Dim.Fill(1);
        CanFocus = true;
        Add(_topics);
        ViewportChanged += (_, _) => WrapTopics();
        _topics.SetSource(new ObservableCollection<string>(ConsoleHelp.Dashboard.Split('\n')));
    }

    private void WrapTopics()
    {
        var width = Math.Max(1, Viewport.Width - 2);
        if (width == _width)
            return;
        _width = width;
        List<string> lines = [];
        foreach (var paragraph in ConsoleHelp.Dashboard.Split('\n'))
        {
            var remaining = paragraph.AsSpan();
            while (remaining.Length > width)
            {
                var split = remaining[..width].LastIndexOf(' ');
                if (split <= 0)
                    split = width;
                lines.Add(remaining[..split].ToString());
                remaining = remaining[split..].TrimStart();
            }
            lines.Add(remaining.ToString());
        }
        _topics.SetSource(new ObservableCollection<string>(lines));
    }
}
