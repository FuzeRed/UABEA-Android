using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using UABEA.Android.Pages;
using UABEAvalonia;

namespace UABEA.Android;

// Bottom tab shell: one tab per former desktop window. Tabs light up (green dot) when they have something to show.
public partial class MainView : UserControl
{
    private static readonly (TabId Id, string Title, string Icon)[] Tabs =
    {
        (TabId.Info, "Info", Ui.IconFolder),
        (TabId.AssetInfo, "Assets", Ui.IconList),
        (TabId.Textures, "Textures", Ui.IconImage),
        (TabId.Import, "Import", Ui.IconImport),
        (TabId.Settings, "Settings", Ui.IconTune),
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
        pages[TabId.Textures] = new TexturesPage();
        pages[TabId.Import] = new ImportPage();
        pages[TabId.Settings] = new SettingsPage();

        int col = 0;
        foreach (var (id, title, icon) in Tabs)
        {
            var tab = id;
            var dot = new Avalonia.Controls.Shapes.Ellipse
            {
                Width = 11, Height = 11,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -3, -5, 0)
            };
            dot.Classes.Add("dot");

            var pill = new Border
            {
                Width = 60, Height = 32, CornerRadius = new CornerRadius(16),
                Child = new Grid
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { Ui.Icon(icon), dot }
                }
            };
            pill.Classes.Add("pill");

            var label = new TextBlock { Text = title, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
            label.Classes.Add("label");

            var btn = new Button
            {
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Content = new StackPanel { Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center, Children = { pill, label } }
            };
            btn.Classes.Add("nav");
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

    private void Refresh()
    {
        foreach (var (id, _, _) in Tabs)
        {
            var btn = buttons[id];
            var st = UabeaSession.Current.GetStatus(id);
            btn.IsEnabled = st != TabStatus.Disabled;
            Ui.SetClass(btn, "off", st == TabStatus.Disabled);
            Ui.SetClass(btn, "ready", st == TabStatus.Ready);
            Ui.SetClass(btn, "err", st == TabStatus.Error);
            Ui.SetClass(btn, "sel", id == current);
        }
        if (UabeaSession.Current.GetStatus(current) == TabStatus.Disabled)
            Select(TabId.Info);
    }
}
