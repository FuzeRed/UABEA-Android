using Avalonia.Controls;
using Avalonia.Layout;

namespace UABEA.Android.Pages;

public class PlaceholderPage : UserControl
{
    public PlaceholderPage(string title, string text)
    {
        Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(24),
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = title, FontSize = 24, FontWeight = Avalonia.Media.FontWeight.Bold },
                new TextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap }
            }
        };
    }
}
