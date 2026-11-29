using Avalonia.Controls;
using Avalonia.Layout;
using UABEAvalonia;

namespace UABEA.Android.Pages;

public class SettingsPage : UserControl
{
    public SettingsPage()
    {
        var dark = new ToggleSwitch { Content = "Dark theme", IsChecked = ConfigurationManager.Settings.UseDarkTheme };
        dark.IsCheckedChanged += (_, _) =>
        {
            bool v = dark.IsChecked == true;
            ConfigurationManager.Settings.UseDarkTheme = v;
            ThemeHandler.UseDarkTheme = v;
        };

        var cpp = new ToggleSwitch { Content = "Use Cpp2IL for IL2CPP games", IsChecked = ConfigurationManager.Settings.UseCpp2Il };
        cpp.IsCheckedChanged += (_, _) => ConfigurationManager.Settings.UseCpp2Il = cpp.IsChecked == true;

        Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(24),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = "Settings", FontSize = 24, FontWeight = Avalonia.Media.FontWeight.Bold },
                dark,
                cpp,
                new TextBlock { Text = "UABEA Android " + "0.2.0 (Part 2)", Opacity = 0.6, Margin = new Avalonia.Thickness(0, 24, 0, 0) }
            }
        };
    }
}
