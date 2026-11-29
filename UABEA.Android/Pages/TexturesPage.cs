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

// Texture plugin equivalent: browse Texture2D assets, preview, export/import PNG.
public class TexturesPage : UserControl
{
    private readonly UabeaSession session = UabeaSession.Current;

    private readonly TextBlock sub = new() { Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox search = new() { Watermark = "Search textures" };
    private readonly ListBox list = new();
    private readonly Button exportAllBtn = new() { Content = "Export all as PNG" };
    private readonly Border busyBar = new() { IsVisible = false, Padding = new Thickness(8), Background = new SolidColorBrush(Color.Parse("#44808080")) };
    private readonly TextBlock busyText = new();

    private readonly Border detail = new() { IsVisible = false };
    private readonly TextBlock detailTitle = new() { FontSize = 18, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock detailInfo = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.8 };
    private readonly Image preview = new() { MaxHeight = 360, Stretch = Stretch.Uniform };
    private readonly Button exportBtn = new() { Content = "Export PNG" };
    private readonly Button importBtn = new() { Content = "Import image (PNG/JPG/...)" };

    private AssetRow? current;

    public TexturesPage()
    {
        list.ItemTemplate = new FuncDataTemplate<AssetRow>((row, _) =>
        {
            if (row == null) return new TextBlock();
            return new StackPanel
            {
                Margin = new Thickness(0, 4),
                Children =
                {
                    new TextBlock { Text = row.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock
                    {
                        Text = $"ID {row.PathId}  \u2022  {FileUtils.GetFormattedByteSize(Math.Max(row.Size, 1))}" + (row.Modified ? "  \u2022  modified" : ""),
                        FontSize = 12, Opacity = 0.7
                    }
                }
            };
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
        busyBar.Child = busyText;

        var main = new Grid
        {
            Margin = new Thickness(16, 16, 16, 0),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,*"),
        };
        var header = new TextBlock { Text = "Textures", FontSize = 24, FontWeight = FontWeight.Bold };
        main.Children.Add(header);
        Grid.SetRow(sub, 1); main.Children.Add(sub);
        Grid.SetRow(exportAllBtn, 2); main.Children.Add(exportAllBtn);
        Grid.SetRow(search, 3); main.Children.Add(search);
        Grid.SetRow(busyBar, 4); main.Children.Add(busyBar);
        Grid.SetRow(list, 5); main.Children.Add(list);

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
        sub.Text = session.Workspace == null
            ? session.GetMessage(TabId.Textures)
            : $"{n} texture(s). Tap one to preview, export or replace it.";
        exportAllBtn.IsEnabled = n > 0;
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

    // ---------- detail / preview ----------

    private void BuildDetail()
    {
        var close = new Button { Content = "Close" };
        close.Click += (_, _) => detail.IsVisible = false;
        exportBtn.Click += async (_, _) => await ExportOneAsync();
        importBtn.Click += async (_, _) => await ImportOneAsync();

        detail.Child = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 8,
                Children = { detailTitle, preview, detailInfo, exportBtn, importBtn, close }
            }
        };
        detail.Background = new SolidColorBrush(Color.Parse("#F0202020"));
        detailTitle.Foreground = Brushes.White;
        detailInfo.Foreground = Brushes.White;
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
        detailInfo.Text = "Imported. Re-decoding preview...";
        // AssetInfo reloads on this and shows the pending change count
        session.SetStatus(TabId.AssetInfo, TabStatus.Ready, session.GetMessage(TabId.AssetInfo));
        await OpenDetailAsync(row);
        detailInfo.Text += "\nChange pending: go to Asset Info and tap Apply / Save as.";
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
            busyBar.IsVisible = true;
            busyText.Text = $"Exporting {done + failed + 1}/{rows.Count}...";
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
        busyBar.IsVisible = false;
        sub.Text = $"Exported {done} texture(s)" + (failed > 0 ? $", {failed} failed. First error: {firstError}" : ".");
    }
}
