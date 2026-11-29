using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using UABEAvalonia;

namespace UABEA.Android.Pages;

// Desktop InfoWindow equivalent: asset list + per-asset actions (bottom sheet).
public class AssetInfoPage : UserControl
{
    private readonly UabeaSession session = UabeaSession.Current;

    private readonly TextBlock header = new() { FontSize = 24, FontWeight = FontWeight.Bold, Text = "Asset Info" };
    private readonly TextBlock sub = new() { Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox search = new() { Watermark = "Search name, type or path ID" };
    private readonly ListBox list = new();
    private readonly Border busyBar = new() { IsVisible = false, Padding = new Thickness(8), Background = new SolidColorBrush(Color.Parse("#44808080")) };
    private readonly TextBlock busyText = new();

    // overlays
    private readonly Border scrim = new() { IsVisible = false, Background = new SolidColorBrush(Color.Parse("#88000000")) };
    private readonly Border sheet = new() { IsVisible = false, VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(16, 16, 0, 0), Padding = new Thickness(16), MaxHeight = 560 };
    private readonly TextBlock sheetTitle = new() { FontSize = 18, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock sheetInfo = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.8 };
    private readonly Border viewer = new() { IsVisible = false };
    private readonly TextBox viewerText = new() { IsReadOnly = true, AcceptsReturn = true, FontFamily = new FontFamily("monospace"), FontSize = 12 };
    private readonly TextBlock viewerTitle = new() { FontWeight = FontWeight.Bold };
    private readonly Border confirm = new() { IsVisible = false, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(24), Padding = new Thickness(20), CornerRadius = new CornerRadius(12) };

    private AssetRow? selected;

    public AssetInfoPage()
    {
        list.ItemTemplate = new FuncDataTemplate<AssetRow>((row, _) =>
        {
            if (row == null) return new TextBlock();
            return new StackPanel
            {
                Margin = new Thickness(0, 4),
                Children =
                {
                    new TextBlock
                    {
                        Text = row.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
                        TextDecorations = row.Removed ? TextDecorations.Strikethrough : null,
                        Opacity = row.Removed ? 0.5 : 1
                    },
                    new TextBlock
                    {
                        Text = $"{row.Type}  \u2022  ID {row.PathId}  \u2022  {FileUtils.GetFormattedByteSize(Math.Max(row.Size, 1))}",
                        FontSize = 12, Opacity = 0.7
                    }
                }
            };
        });
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is AssetRow row)
            {
                OpenSheet(row);
                list.SelectedItem = null;
            }
        };
        search.TextChanged += (_, _) => ApplyFilter();

        var main = new Grid
        {
            Margin = new Thickness(16, 16, 16, 0),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*"),
            Children = { header, sub, search, busyBar, list }
        };
        Grid.SetRow(sub, 1);
        Grid.SetRow(search, 2);
        Grid.SetRow(busyBar, 3);
        Grid.SetRow(list, 4);
        busyBar.Child = busyText;

        BuildSheet();
        BuildViewer();
        scrim.PointerPressed += (_, _) => CloseSheet();

        Content = new Grid { Children = { main, scrim, sheet, confirm, viewer } };

        session.TabChanged += t => { if (t == TabId.AssetInfo) Avalonia.Threading.Dispatcher.UIThread.Post(Reload); };
        Reload();
    }

    // ---------- list ----------

    private void Reload()
    {
        selected = null;
        CloseSheet();
        var st = session.GetStatus(TabId.AssetInfo);
        sub.Text = session.Workspace != null
            ? $"{session.AssetSourceName} \u2014 {session.Rows.Count} assets. Tap an asset for actions."
            : session.GetMessage(TabId.AssetInfo);
        if (st == TabStatus.Error) sub.Text = session.GetMessage(TabId.AssetInfo);
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        string q = (search.Text ?? "").Trim();
        IEnumerable<AssetRow> rows = session.Rows;
        if (q.Length > 0)
            rows = rows.Where(r =>
                r.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                r.Type.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                r.Container.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                r.PathId.ToString().Contains(q));
        list.ItemsSource = rows.ToList();
    }

    // ---------- action sheet ----------

    private void BuildSheet()
    {
        Button Act(string text, Func<Task> run, bool enabled = true)
        {
            var b = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = enabled };
            b.Click += async (_, _) => await run();
            return b;
        }

        var buttons = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                Act("View Data", ViewDataAsync),
                Act("Export Raw", () => ExportAsync(false, false)),
                Act("Export Dump (.txt)", () => ExportAsync(true, false)),
                Act("Export Dump (.json)", () => ExportAsync(true, true)),
                Act("Remove", () => { ShowConfirm(); return Task.CompletedTask; }),
                Act("Import Raw / Import Dump / Edit Data \u2014 Part 4", () => Task.CompletedTask, false),
                Act("View Scene / Plugins \u2014 later parts", () => Task.CompletedTask, false),
                Act("Close", () => { CloseSheet(); return Task.CompletedTask; })
            }
        };
        sheet.Child = new ScrollViewer
        {
            Content = new StackPanel { Spacing = 8, Children = { sheetTitle, sheetInfo, buttons } }
        };
        sheet.Background = new SolidColorBrush(Color.Parse("#F2FFFFFF"));
        sheetTitle.Foreground = Brushes.Black;
        sheetInfo.Foreground = Brushes.Black;
    }

    private void OpenSheet(AssetRow row)
    {
        selected = row;
        sheetTitle.Text = row.Name;
        sheetInfo.Text = $"Type: {row.Type} (0x{row.TypeId:X8})\nPath ID: {row.PathId}\nFile ID: {row.FileId}\n" +
                         $"Size: {row.Size} bytes" + (row.Container.Length > 0 ? $"\nContainer: {row.Container}" : "") +
                         (row.Removed ? "\nMarked for removal" : "");
        scrim.IsVisible = true;
        sheet.IsVisible = true;
    }

    private void CloseSheet()
    {
        scrim.IsVisible = false;
        sheet.IsVisible = false;
        confirm.IsVisible = false;
    }

    // ---------- actions ----------

    private async Task ViewDataAsync()
    {
        if (selected == null) return;
        var row = selected;
        const int warnSize = 4 * 1024 * 1024;
        SetBusy(true, "Reading " + row.Name + "...");
        string text;
        try
        {
            text = await Task.Run(() => session.DumpToString(row));
        }
        catch (Exception ex)
        {
            text = "Asset failed to deserialize.\n" + ex.Message;
        }
        SetBusy(false);

        const int maxChars = 400_000;
        string note = "";
        if (text.Length > maxChars)
        {
            text = text[..maxChars];
            note = "  (truncated, use Export Dump for the full text)";
        }
        else if (row.Size > warnSize)
        {
            note = "  (large asset)";
        }
        viewerTitle.Text = row.Name + note;
        viewerText.Text = text;
        CloseSheet();
        viewer.IsVisible = true;
    }

    private async Task ExportAsync(bool dump, bool json)
    {
        if (selected == null) return;
        var row = selected;
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;

        string ext = !dump ? "dat" : json ? "json" : "txt";
        var dest = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save as...",
            SuggestedFileName = session.SuggestedFileName(row, ext),
            DefaultExtension = ext
        });
        if (dest == null) return;

        CloseSheet();
        SetBusy(true, "Exporting " + row.Name + "...");
        try
        {
            await using var outStream = await dest.OpenWriteAsync();
            try { outStream.SetLength(0); } catch { /* stream may not be seekable */ }
            await Task.Run(() =>
            {
                if (dump) session.ExportDump(row, outStream, json);
                else session.ExportRaw(row, outStream);
            });
        }
        catch (Exception ex)
        {
            sub.Text = "Export failed: " + ex.Message;
        }
        SetBusy(false);
    }

    private void ShowConfirm()
    {
        if (selected == null) return;
        var yes = new Button { Content = "Remove" };
        var no = new Button { Content = "Cancel" };
        yes.Click += (_, _) =>
        {
            if (selected != null)
            {
                session.RemoveAsset(selected);
                session.SetStatus(TabId.Info, TabStatus.Ready, session.GetMessage(TabId.Info));
            }
            confirm.IsVisible = false;
            CloseSheet();
            ApplyFilter();
        };
        no.Click += (_, _) => confirm.IsVisible = false;
        confirm.Background = new SolidColorBrush(Color.Parse("#FFF5F5F5"));
        confirm.Child = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = "Removing assets", FontWeight = FontWeight.Bold, FontSize = 18 },
                new TextBlock { Text = "Removing an asset referenced by other assets can cause crashes! Are you sure?", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Black },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { yes, no } }
            }
        };
        confirm.IsVisible = true;
    }

    // ---------- text viewer ----------

    private void BuildViewer()
    {
        var close = new Button { Content = "Close" };
        close.Click += (_, _) => viewer.IsVisible = false;
        var copy = new Button { Content = "Copy" };
        copy.Click += async (_, _) =>
        {
            var cb = TopLevel.GetTopLevel(this)?.Clipboard;
            if (cb != null) await cb.SetTextAsync(viewerText.Text ?? "");
        };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Margin = new Thickness(12) };
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { copy, close } };
        DockPanel.SetDock(btns, Dock.Right);
        bar.Children.Add(btns);
        viewerTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        viewerTitle.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(viewerTitle);
        Grid.SetRow(viewerText, 1);
        grid.Children.Add(bar);
        grid.Children.Add(viewerText);
        viewer.Child = grid;
        viewer.Background = new SolidColorBrush(Color.Parse("#FF202020"));
        viewerTitle.Foreground = Brushes.White;
    }

    private void SetBusy(bool on, string text = "")
    {
        busyBar.IsVisible = on;
        busyText.Text = text;
    }
}
