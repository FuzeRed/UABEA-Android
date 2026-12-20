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
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using UABEAvalonia;

namespace UABEA.Android.Pages;

// Texture plugin equivalent: browse Texture2D assets, preview, export / replace as images.
public class TexturesPage : UserControl
{
    private readonly UabeaSession session = UabeaSession.Current;

    private readonly TextBlock sub = Ui.Text("", "muted");
    private readonly TextBox search = new() { Watermark = "Search textures" };
    private readonly ListBox list = new();
    private readonly Button exportAllBtn = Ui.Btn("Export all as PNG", "small");
    private readonly Border banner = Ui.Banner();
    private readonly Border emptyCard;

    private readonly Border detail = new() { IsVisible = false };
    private readonly TextBlock detailTitle = Ui.Text("", "h2");
    private readonly TextBlock detailInfo = Ui.Text("", "muted");
    private readonly Image preview = new() { MaxHeight = 380, Stretch = Stretch.Uniform };
    private readonly Button exportBtn = Ui.Btn("Export PNG", "primary");
    private readonly Button importBtn = Ui.Btn("Replace with image...");

    private AssetRow? current;

    public TexturesPage()
    {
        list.ItemTemplate = new FuncDataTemplate<AssetRow>((row, _) =>
        {
            if (row == null) return new TextBlock();
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var texts = new StackPanel { Spacing = 2 };
            texts.Children.Add(new TextBlock { Text = row.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            texts.Children.Add(Ui.Text($"ID {row.PathId}  \u2022  {FileUtils.GetFormattedByteSize(Math.Max(row.Size, 1))}", "caption"));
            grid.Children.Add(texts);
            if (row.Modified)
            {
                var chip = new Border { Child = new TextBlock { Text = "modified" }, VerticalAlignment = VerticalAlignment.Center };
                chip.Classes.Add("chip");
                Grid.SetColumn(chip, 1);
                grid.Children.Add(chip);
            }
            var card = new Border { Child = grid };
            card.Classes.Add("rowcard");
            return card;
        });
        list.SelectionChanged += async (_, _) =>
        {
            if (list.SelectedItem is AssetRow row)
            {
                list.SelectedItem = null;
                await OpenDetailAsync(row);
            }
        };
        search.TextChanged += (_, _) => ApplyFilter();
        exportAllBtn.Click += async (_, _) => await ExportAllAsync();

        emptyCard = Ui.Card(Ui.Text("Open a file's assets first (Info tab, then \"Open assets\"). Texture2D assets show up here.", "muted"));

        var main = new Grid { Margin = new Thickness(20, 22, 20, 0), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,*") };
        var header = Ui.Text("Textures", "h1");
        main.Children.Add(header);
        Grid.SetRow(sub, 1); sub.Margin = new Thickness(0, 4, 0, 10); main.Children.Add(sub);
        Grid.SetRow(emptyCard, 2); main.Children.Add(emptyCard);
        var tools = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 10) };
        tools.Children.Add(search);
        tools.Children.Add(exportAllBtn);
        Grid.SetRow(tools, 3); main.Children.Add(tools);
        Grid.SetRow(banner, 4); banner.IsVisible = false; banner.Margin = new Thickness(0, 0, 0, 10); main.Children.Add(banner);
        Grid.SetRow(list, 5); main.Children.Add(list);
        exportAllBtn.HorizontalAlignment = HorizontalAlignment.Left;

        BuildDetail();
        Content = new Grid { Children = { main, detail } };

        session.TabChanged += t =>
        {
            if (t == TabId.Textures || t == TabId.AssetInfo)
                Avalonia.Threading.Dispatcher.UIThread.Post(Reload);
        };
        Reload();
    }

    private IEnumerable<AssetRow> TextureRows() =>
        session.Rows.Where(r => r.TypeId == TextureOps.Texture2DClassId && !r.Removed);

    private void Reload()
    {
        int n = TextureRows().Count();
        bool has = session.Workspace != null;
        emptyCard.IsVisible = !has || n == 0;
        sub.Text = has ? $"{n} texture(s). Tap one to preview, export or replace it." : "";
        exportAllBtn.IsEnabled = n > 0;
        exportAllBtn.IsVisible = n > 0;
        search.IsVisible = n > 0;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        string q = (search.Text ?? "").Trim();
        IEnumerable<AssetRow> rows = TextureRows();
        if (q.Length > 0)
            rows = rows.Where(r => r.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || r.PathId.ToString().Contains(q));
        list.ItemsSource = rows.ToList();
    }

    private void ShowBanner(string text, bool error)
    {
        Ui.SetBanner(banner, text, error ? TabStatus.Error : TabStatus.Ready);
        banner.IsVisible = text.Length > 0;
    }

    // ---------- detail / preview ----------

    private void BuildDetail()
    {
        var back = Ui.Btn("Back", "small", "ghost");
        back.HorizontalAlignment = HorizontalAlignment.Left;
        back.Click += (_, _) => detail.IsVisible = false;
        exportBtn.Click += async (_, _) => await ExportOneAsync();
        importBtn.Click += async (_, _) => await ImportOneAsync();

        var previewCard = Ui.Card(preview);
        previewCard.Padding = new Thickness(10);

        detail.Child = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(20, 18, 20, 28),
                Spacing = 12,
                Children = { back, detailTitle, previewCard, detailInfo, exportBtn, importBtn }
            }
        };
        detail.Classes.Add("overlay");
    }

    private async Task OpenDetailAsync(AssetRow row)
    {
        current = row;
        detailTitle.Text = row.Name;
        detailInfo.Text = "Decoding...";
        preview.Source = null;
        exportBtn.IsEnabled = false;
        importBtn.IsEnabled = false;
        detail.IsVisible = true;

        var (png, info, err) = await Task.Run(() =>
        {
            byte[]? b = TextureOps.GetPreviewPng(session, row, 1024, out TextureInfo? i, out string? e);
            return (b, i, e);
        });

        if (png != null)
            preview.Source = new Bitmap(new MemoryStream(png));
        detailInfo.Text = (info != null ? info.ToString() + "\n" : "") + (err ?? "");
        exportBtn.IsEnabled = png != null;
        importBtn.IsEnabled = true;
    }

    // ---------- actions ----------

    private async Task ExportOneAsync()
    {
        if (current == null) return;
        var row = current;
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;

        var dest = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save PNG",
            SuggestedFileName = session.SuggestedFileName(row, "png"),
            DefaultExtension = "png"
        });
        if (dest == null) return;

        detailInfo.Text = "Exporting...";
        string? error = null;
        bool ok;
        try
        {
            await using var outStream = await dest.OpenWriteAsync();
            try { outStream.SetLength(0); } catch { }
            (ok, error) = await Task.Run(() =>
            {
                bool r = TextureOps.ExportPng(session, row, outStream, out string? e);
                return (r, e);
            });
        }
        catch (Exception ex)
        {
            ok = false;
            error = ex.Message;
        }
        detailInfo.Text = ok ? "Exported " + dest.Name : "Export failed: " + error;
    }

    private async Task ImportOneAsync()
    {
        if (current == null) return;
        var row = current;
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;

        var picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open image",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Images") { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.tga", "*.webp" } } }
        });
        var file = picked.FirstOrDefault();
        if (file == null) return;

        detailInfo.Text = "Importing " + file.Name + "...";
        string? error = null;
        bool ok;
        try
        {
            await using var src = await file.OpenReadAsync();
            var mem = new MemoryStream();
            await src.CopyToAsync(mem);
            mem.Position = 0;
            (ok, error) = await Task.Run(() =>
            {
                bool r = TextureOps.ImportImage(session, row, mem, out string? e);
                return (r, e);
            });
        }
        catch (Exception ex)
        {
            ok = false;
            error = ex.Message;
        }

        if (!ok)
        {
            detailInfo.Text = "Import failed: " + error;
            return;
        }
        // AssetInfo reloads on this and shows the pending change count
        session.SetStatus(TabId.AssetInfo, TabStatus.Ready, session.GetMessage(TabId.AssetInfo));
        await OpenDetailAsync(row);
        detailInfo.Text += "\nChange pending: go to the Assets tab and tap Apply / Save as.";
    }

    private async Task ExportAllAsync()
    {
        var rows = TextureRows().ToList();
        if (rows.Count == 0) return;
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;

        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Export " + rows.Count + " textures to...",
            AllowMultiple = false
        });
        var folder = folders.FirstOrDefault();
        if (folder == null) return;

        int done = 0, failed = 0;
        string? firstError = null;
        foreach (var row in rows)
        {
            ShowBanner($"Exporting {done + failed + 1}/{rows.Count}...", false);
            try
            {
                var file = await folder.CreateFileAsync(session.SuggestedFileName(row, "png"));
                if (file == null) { failed++; continue; }
                await using var outStream = await file.OpenWriteAsync();
                try { outStream.SetLength(0); } catch { }
                string? e = null;
                bool ok = await Task.Run(() => TextureOps.ExportPng(session, row, outStream, out e));
                if (ok) done++;
                else { failed++; firstError ??= $"{row.Name}: {e}"; }
            }
            catch (Exception ex)
            {
                failed++;
                firstError ??= $"{row.Name}: {ex.Message}";
            }
        }
        ShowBanner($"Exported {done} texture(s)" + (failed > 0 ? $", {failed} failed. First error: {firstError}" : "."), failed > 0);
    }
}
