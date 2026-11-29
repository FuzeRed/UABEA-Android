using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace UABEA.Android;

public class CrashView : UserControl
{
    public CrashView(string text, Action? continueAction)
    {
        var box = new TextBox { Text = text, IsReadOnly = true, AcceptsReturn = true, FontSize = 11, FontFamily = new FontFamily("monospace"), TextWrapping = TextWrapping.Wrap };
        var copy = new Button { Content = "Copy error" };
        copy.Click += async (_, _) =>
        {
            var cb = TopLevel.GetTopLevel(this)?.Clipboard;
            if (cb != null) await cb.SetTextAsync(text);
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { copy } };
        if (continueAction != null)
        {
            var go = new Button { Content = "Continue to app" };
            go.Click += (_, _) => continueAction();
            buttons.Children.Add(go);
        }
        var grid = new Grid { Margin = new Thickness(12), RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        grid.Children.Add(new TextBlock { Text = "UABEA crashed last time", FontSize = 20, FontWeight = FontWeight.Bold, Margin = new Thickness(0, 24, 0, 8) });
        Grid.SetRow(buttons, 1);
        buttons.Margin = new Thickness(0, 0, 0, 8);
        grid.Children.Add(buttons);
        Grid.SetRow(box, 2);
        grid.Children.Add(box);
        Content = grid;
    }
}
