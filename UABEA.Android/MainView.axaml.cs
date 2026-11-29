using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using UABEA.Android.Pages;
using UABEAvalonia;

namespace UABEA.Android;

// Bottom tab shell: one tab per former desktop window.
public partial class MainView : UserControl
{
    private static readonly (TabId Id, string Title, string Glyph)[] Tabs =
    {
        (TabId.Info, "Info", "\u24D8"),
        (TabId.AssetInfo, "Asset Info", "\u2630"),
        (TabId.Textures, "Textures", "\u25A3"),
        (TabId.Import, "Import", "\u2B07"),
        (TabId.Settings, "Settings", "\u2699"),
    };

    private readonly Dictionary<TabId, Button> buttons = new();
    private readonly Dictionary<TabId, Control> pages = new();
    private TabId current = TabId.Info;
    private readonly ContentControl host;

    public MainView()
    {
        AvaloniaXamlLoader.Load(this);
        host = this.FindControl<ContentControl>("PageHost")!;
        var bar = this.FindControl<Grid>("TabBar")!;

        pages[TabId.Info] = new InfoPage();
        pages[TabId.AssetInfo] = new AssetInfoPage();
        pages[TabId.Textures] = new PlaceholderPage("Textures", "Texture preview and batch import/export arrive in Part 7.");
        pages[TabId.Import] = new PlaceholderPage("Import", "Batch import and mod packages arrive in Part 5.");
        pages[TabId.Settings] = new SettingsPage();

        int col = 0;
        foreach (var (id, title, glyph) in Tabs)
        {
            var tab = id;
            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Background = Brushes.Transparent,
                Content = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = glyph, FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center },
                        new TextBlock { Text = title, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center },
                    }
                }
            };
            btn.Click += (_, _) => Select(tab);
            Grid.SetColumn(btn, col++);
            bar.Children.Add(btn);
            buttons[id] = btn;
        }

        UabeaSession.Current.TabChanged += _ => Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);
        Select(TabId.Info);
    }

    private void Select(TabId id)
    {
        if (UabeaSession.Current.GetStatus(id) == TabStatus.Disabled)
            return;
        current = id;
        host.Content = pages[id];
        Refresh();
    }

    // Green = ready/success, red = error, grey = disabled, accent underline = selected.
    private void Refresh()
    {
        foreach (var (id, _, _) in Tabs)
        {
            var btn = buttons[id];
            var st = UabeaSession.Current.GetStatus(id);
            btn.IsEnabled = st != TabStatus.Disabled;
            btn.Background = st switch
            {
                TabStatus.Ready => new SolidColorBrush(Color.Parse("#4400C853")),
                TabStatus.Error => new SolidColorBrush(Color.Parse("#44D50000")),
                _ => Brushes.Transparent
            };
            btn.BorderThickness = new Thickness(0, 0, 0, id == current ? 3 : 0);
            btn.BorderBrush = new SolidColorBrush(Color.Parse("#2979FF"));
        }
        if (UabeaSession.Current.GetStatus(current) == TabStatus.Disabled)
            Select(TabId.Info);
    }
}
