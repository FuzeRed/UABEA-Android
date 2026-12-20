using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using UABEAvalonia;

namespace UABEA.Android;

// Small helpers so every screen builds the same looking pieces (styles live in App.axaml).
public static class Ui
{
    public static void SetClass(StyledElement c, string name, bool on)
    {
        if (on) { if (!c.Classes.Contains(name)) c.Classes.Add(name); }
        else c.Classes.Remove(name);
    }

    public static TextBlock Text(string text, params string[] classes)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        foreach (var c in classes) t.Classes.Add(c);
        return t;
    }

    public static Button Btn(string text, params string[] classes)
    {
        var b = new Button { Content = text };
        foreach (var c in classes) b.Classes.Add(c);
        return b;
    }

    public static Border Card(Control child)
    {
        var b = new Border { Child = child };
        b.Classes.Add("card");
        return b;
    }

    public static Border Banner()
    {
        var b = new Border { Child = new TextBlock { TextWrapping = TextWrapping.Wrap } };
        b.Classes.Add("banner");
        return b;
    }

    public static void SetBanner(Border banner, string text, TabStatus status)
    {
        if (banner.Child is TextBlock t) t.Text = text;
        SetClass(banner, "ok", status == TabStatus.Ready);
        SetClass(banner, "err", status == TabStatus.Error);
    }

    // stroke-only icon, colour comes from the surrounding style
    public static Avalonia.Controls.Shapes.Path Icon(string pathData, double size = 22)
    {
        var p = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(pathData),
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            StrokeThickness = 1.8,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round
        };
        p.Classes.Add("icon");
        return p;
    }

    public const string IconFolder = "M3,7 L3,19 L21,19 L21,9 L12,9 L10,7 Z";
    public const string IconList = "M8,6 L21,6 M8,12 L21,12 M8,18 L21,18 M3.5,6 L3.51,6 M3.5,12 L3.51,12 M3.5,18 L3.51,18";
    public const string IconImage = "M4,4 L20,4 L20,20 L4,20 Z M4,16 L9,11 L13,15 L16,12 L20,16 M15,8 L15.01,8";
    public const string IconImport = "M12,3 L12,15 M7,10 L12,15 L17,10 M4,20 L20,20";
    public const string IconTune = "M4,7 L20,7 M4,17 L20,17 M9,4 L9,10 M15,14 L15,20";

    // page scaffold: title, optional subtitle, then content in a scroll view
    public static ScrollViewer Page(string title, string? subtitle, params Control[] content)
    {
        var stack = new StackPanel { Spacing = 14, Margin = new Thickness(20, 22, 20, 28) };
        stack.Children.Add(Text(title, "h1"));
        if (subtitle != null) stack.Children.Add(Text(subtitle, "muted"));
        foreach (var c in content) stack.Children.Add(c);
        return new ScrollViewer { Content = stack };
    }
}
