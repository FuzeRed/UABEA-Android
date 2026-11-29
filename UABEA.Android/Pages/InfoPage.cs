using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using AssetsTools.NET;
using UABEAvalonia;

namespace UABEA.Android.Pages;

// Desktop MainWindow equivalent: open a bundle/assets file and see what is inside it.
public class InfoPage : UserControl
{
    private readonly UabeaSession session = UabeaSession.Current;

    private readonly Button openBtn = new() { Content = "Open file" };
    private readonly Button closeBtn = new() { Content = "Close", IsEnabled = false };
    private readonly Border statusBox = new() { CornerRadius = new CornerRadius(8), Padding = new Thickness(12) };
    private readonly TextBlock statusText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel decompressPanel = new() { Spacing = 8, IsVisible = false };
    private readonly TextBlock decompressText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ListBox fileList = new() { MinHeight = 120 };
    private readonly Button exportBtn = new() { Content = "Export selected", IsEnabled = false };
    private readonly Button openAssetsBtn = new() { Content = "Open assets of selected file", IsEnabled = false };
    private readonly Button importBtn = new() { Content = "Import file into bundle" };
    private readonly Button removeBtn = new() { Content = "Remove selected file", IsEnabled = false };
    private readonly Button saveBundleBtn = new() { Content = "Save bundle as..." };
    private readonly Button renameBtn = new() { Content = "Rename selected file", IsEnabled = false };
    private readonly StackPanel renamePanel = new() { Spacing = 8, IsVisible = false };
    private readonly TextBox renameBox = new() { Watermark = "New file name" };
    private readonly ComboBox compressBox = new() { ItemsSource = new[] { "No compression", "LZ4 (faster, larger)", "LZMA (slower, smaller)" }, SelectedIndex = 1, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ProgressBar saveProgress = new() { Minimum = 0, Maximum = 1, IsVisible = false };
    private readonly StackPanel bundleActions = new() { Spacing = 8, IsVisible = false };
    private readonly ProgressBar busy = new() { IsIndeterminate = true, IsVisible = false };

    public InfoPage()
    {
        var memBtn = new Button { Content = "Decompress to memory" };
        var fileBtn = new Button { Content = "Decompress to cache file (big bundles)" };
        var cancelBtn = new Button { Content = "Cancel" };
        decompressPanel.Children.Add(decompressText);
        decompressPanel.Children.Add(memBtn);
        decompressPanel.Children.Add(fileBtn);
        decompressPanel.Children.Add(cancelBtn);

        statusBox.Child = statusText;

        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = "Info", FontSize = 24, FontWeight = FontWeight.Bold },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { openBtn, closeBtn } },
                    busy,
                    statusBox,
                    decompressPanel,
                    new TextBlock { Text = "Files inside", FontWeight = FontWeight.SemiBold },
                    fileList,
                    openAssetsBtn,
                    exportBtn,
                    bundleActions
                }
            }
        };

        openBtn.Click += async (_, _) => await OpenAsync();
        closeBtn.Click += (_, _) => { session.Close(); fileList.ItemsSource = null; decompressPanel.IsVisible = false; };
        memBtn.Click += async (_, _) => await DecompressAsync(false);
        fileBtn.Click += async (_, _) => await DecompressAsync(true);
        cancelBtn.Click += (_, _) => { session.Close(); decompressPanel.IsVisible = false; };
        exportBtn.Click += async (_, _) => await ExportSelectedAsync();
        bundleActions.Children.Add(importBtn);
        bundleActions.Children.Add(renameBtn);
        bundleActions.Children.Add(renamePanel);
        bundleActions.Children.Add(removeBtn);
        bundleActions.Children.Add(new TextBlock { Text = "Save with", Opacity = 0.7, Margin = new Thickness(0, 8, 0, 0) });
        bundleActions.Children.Add(compressBox);
        bundleActions.Children.Add(saveBundleBtn);
        bundleActions.Children.Add(saveProgress);

        var renameOk = new Button { Content = "Rename" };
        var renameCancel = new Button { Content = "Cancel" };
        renamePanel.Children.Add(renameBox);
        renamePanel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { renameOk, renameCancel } });
        renameBtn.Click += (_, _) =>
        {
            if (fileList.SelectedItem is BundleWorkspaceItem it)
            {
                renameBox.Text = it.Name;
                renamePanel.IsVisible = true;
            }
        };
        renameCancel.Click += (_, _) => renamePanel.IsVisible = false;
        renameOk.Click += (_, _) =>
        {
            string name = (renameBox.Text ?? "").Trim();
            if (fileList.SelectedItem is BundleWorkspaceItem it && name.Length > 0 && name != it.Name)
            {
                string old = it.Name;
                session.RenameBundleFile(it, name);
                fileList.ItemsSource = null;
                fileList.ItemsSource = session.BundleWorkspace.Files;
                session.SetStatus(TabId.Info, TabStatus.Ready, $"{session.FileName}: renamed {old} to {name}, not saved yet.");
            }
            renamePanel.IsVisible = false;
        };
        importBtn.Click += async (_, _) => await ImportFileAsync();
        removeBtn.Click += (_, _) =>
        {
            if (fileList.SelectedItem is BundleWorkspaceItem it)
            {
                session.RemoveBundleFile(it);
                session.SetStatus(TabId.Info, TabStatus.Ready, $"{session.FileName}: removed {it.Name}, not saved yet.");
            }
        };
        saveBundleBtn.Click += async (_, _) => await SaveBundleAsync();
        openAssetsBtn.Click += async (_, _) => await OpenAssetsAsync();
        fileList.SelectionChanged += (_, _) =>
        {
            exportBtn.IsEnabled = fileList.SelectedItem != null;
            openAssetsBtn.IsEnabled = fileList.SelectedItem is BundleWorkspaceItem;
            removeBtn.IsEnabled = fileList.SelectedItem is BundleWorkspaceItem;
            renameBtn.IsEnabled = fileList.SelectedItem is BundleWorkspaceItem;
        };
        session.TabChanged += t => { if (t == TabId.Info) Avalonia.Threading.Dispatcher.UIThread.Post(Refresh); };
        Refresh();
    }

    private async Task OpenAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;

        var picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open assets or bundle file",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("All files") { Patterns = new[] { "*" } } }
        });
        var file = picked.FirstOrDefault();
        if (file == null) return;

        SetBusy(true, "Reading " + file.Name + "...");
        LoadOutcome outcome;
        try
        {
            // SAF gives a stream, not a path: copy to cache so AssetsTools.NET can memory-map it normally.
            string cached = Path.Combine(AppEnvironment.CacheDirectory, "open_" + Guid.NewGuid().ToString("N") + "_" + file.Name);
            await using (var src = await file.OpenReadAsync())
            await using (var dst = File.Create(cached))
                await src.CopyToAsync(dst);

            outcome = await Task.Run(() => session.Load(cached, file.Name));
        }
        catch (Exception ex)
        {
            SetBusy(false);
            session.SetStatus(TabId.Info, TabStatus.Error, "Could not open file: " + ex.Message);
            return;
        }
        SetBusy(false);

        switch (outcome)
        {
            case LoadOutcome.NeedsDecompress:
                decompressText.Text = "This bundle is compressed. Decompress to memory or to a cache file?\nSize: " +
                                      FileUtils.GetFormattedByteSize(session.GetBundleDecompressedSize());
                decompressPanel.IsVisible = true;
                break;
            case LoadOutcome.Unsupported:
                session.SetStatus(TabId.Info, TabStatus.Error, "This doesn't seem to be an assets file or bundle.");
                break;
            case LoadOutcome.Failed:
                session.SetStatus(TabId.Info, TabStatus.Error, session.LastError ?? "Failed to load file.");
                break;
        }
        Refresh();
    }

    private async Task DecompressAsync(bool toFile)
    {
        decompressPanel.IsVisible = false;
        SetBusy(true, "Decompressing...");
        bool ok = await Task.Run(() => session.DecompressBundle(toFile));
        SetBusy(false);
        if (!ok)
            session.SetStatus(TabId.Info, TabStatus.Error, session.LastError ?? "Decompression failed.");
        Refresh();
    }

    private async Task OpenAssetsAsync()
    {
        if (fileList.SelectedItem is not BundleWorkspaceItem item) return;
        SetBusy(true, "Loading assets of " + item.Name + "...");
        bool ok = await Task.Run(() => session.OpenBundleItem(item));
        SetBusy(false);
        if (!ok)
            session.SetStatus(TabId.AssetInfo, TabStatus.Error, session.LastError ?? "Could not open assets.");
        Refresh();
    }

    private async Task ImportFileAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;
        var picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import file into bundle",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("All files") { Patterns = new[] { "*" } } }
        });
        var file = picked.FirstOrDefault();
        if (file == null) return;

        SetBusy(true, "Reading " + file.Name + "...");
        try
        {
            await using var src = await file.OpenReadAsync();
            using var ms = new MemoryStream();
            await src.CopyToAsync(ms);
            session.ImportBundleFile(file.Name, ms.ToArray());
            session.SetStatus(TabId.Info, TabStatus.Ready, $"{session.FileName}: imported {file.Name}, not saved yet.");
        }
        catch (Exception ex)
        {
            session.SetStatus(TabId.Info, TabStatus.Error, "Import failed: " + ex.Message);
        }
        SetBusy(false);
        Refresh();
    }

    private async Task SaveBundleAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;
        var dest = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save bundle as...",
            SuggestedFileName = session.FileName ?? "modified.bundle"
        });
        if (dest == null) return;

        var comp = compressBox.SelectedIndex switch
        {
            1 => AssetBundleCompressionType.LZ4,
            2 => AssetBundleCompressionType.LZMA,
            _ => AssetBundleCompressionType.None
        };

        SetBusy(true, comp == AssetBundleCompressionType.None ? "Saving bundle..." : "Compressing and saving bundle...");
        saveProgress.Value = 0;
        saveProgress.IsVisible = comp != AssetBundleCompressionType.None;
        bool ok;
        string? error = null;
        try
        {
            await using var outStream = await dest.OpenWriteAsync();
            try { outStream.SetLength(0); } catch { }
            (ok, error) = await Task.Run(() =>
            {
                bool r = session.SaveBundleAs(outStream, comp, p =>
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => saveProgress.Value = p), out string? e);
                return (r, e);
            });
        }
        catch (Exception ex)
        {
            ok = false;
            error = ex.Message;
        }
        SetBusy(false);
        saveProgress.IsVisible = false;
        if (ok)
            session.SetStatus(TabId.Info, TabStatus.Ready, $"Saved {dest.Name}.");
        else
            session.SetStatus(TabId.Info, TabStatus.Error, "Save failed: " + error);
        Refresh();
    }

    private async Task ExportSelectedAsync()
    {
        if (fileList.SelectedItem is not BundleWorkspaceItem item) return;
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;

        var dest = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save as...",
            SuggestedFileName = item.Name
        });
        if (dest == null) return;

        SetBusy(true, "Exporting " + item.Name + "...");
        await using (var outStream = await dest.OpenWriteAsync())
        {
            Stream s = item.Stream;
            s.Position = 0;
            await Task.Run(() => s.CopyTo(outStream));
        }
        SetBusy(false);
    }

    private void SetBusy(bool on, string text = "")
    {
        busy.IsVisible = on;
        openBtn.IsEnabled = !on;
        if (on) statusText.Text = text;
    }

    private void Refresh()
    {
        var st = session.GetStatus(TabId.Info);
        statusText.Text = st == TabStatus.Idle && session.FileName == null
            ? "No file open. Tap \"Open file\" and pick an assets file or Unity bundle."
            : session.GetMessage(TabId.Info);
        statusBox.Background = st switch
        {
            TabStatus.Ready => new SolidColorBrush(Color.Parse("#4400C853")),
            TabStatus.Error => new SolidColorBrush(Color.Parse("#44D50000")),
            _ => new SolidColorBrush(Color.Parse("#22808080"))
        };
        closeBtn.IsEnabled = session.FileName != null;
        bundleActions.IsVisible = session.Bundle != null && st != TabStatus.Disabled && session.BundleWorkspace.Files.Count >= 0
                                  && session.FileType == DetectedFileType.BundleFile && session.FileName != null
                                  && !decompressPanel.IsVisible;

        if (st == TabStatus.Ready && session.FileType == DetectedFileType.BundleFile)
            fileList.ItemsSource = session.BundleWorkspace.Files;
        else if (st == TabStatus.Ready && session.FileType == DetectedFileType.AssetsFile)
            fileList.ItemsSource = session.AssetsFiles.Select(a => a.name).ToList();
        else
            fileList.ItemsSource = null;
    }
}
