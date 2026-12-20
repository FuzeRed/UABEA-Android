using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using UABEAvalonia;

namespace UABEA.Android.Pages;

public class SettingsPage : UserControl
{
    private static Control SettingRow(string title, string description, ToggleSwitch toggle)
    {
        toggle.OnContent = "";
        toggle.OffContent = "";
        toggle.VerticalAlignment = VerticalAlignment.Center;
        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = title, FontWeight = Avalonia.Media.FontWeight.SemiBold });
        texts.Children.Add(Ui.Text(description, "caption"));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(texts);
        Grid.SetColumn(toggle, 1);
        grid.Children.Add(toggle);
        return grid;
    }

    public SettingsPage()
    {
        var dark = new ToggleSwitch { IsChecked = ConfigurationManager.Settings.UseDarkTheme };
        dark.IsCheckedChanged += (_, _) =>
        {
            bool v = dark.IsChecked == true;
            ConfigurationManager.Settings.UseDarkTheme = v;
            ThemeHandler.UseDarkTheme = v;
        };

        var cpp = new ToggleSwitch { IsChecked = ConfigurationManager.Settings.UseCpp2Il };
        cpp.IsCheckedChanged += (_, _) => ConfigurationManager.Settings.UseCpp2Il = cpp.IsChecked == true;

        var appearance = Ui.Card(new StackPanel
        {
            Spacing = 14,
            Children = { Ui.Text("Appearance", "h2"), SettingRow("Dark theme", "Easier on the eyes at night", dark) }
        });
        var game = Ui.Card(new StackPanel
        {
            Spacing = 14,
            Children = { Ui.Text("Game data", "h2"), SettingRow("Use Cpp2IL", "Read script types of IL2CPP games", cpp) }
        });
        var about = Ui.Card(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                Ui.Text("About", "h2"),
                Ui.Text("UABEA Android", "muted"),
                Ui.Text("Port of the Unity Assets Bundle Extractor Avalonia", "caption"),
                Ui.Text("github.com/FuzeRed/UABEA-Android", "caption")
            }
        });

        Content = Ui.Page("Settings", null, appearance, game, about);
    }
}
