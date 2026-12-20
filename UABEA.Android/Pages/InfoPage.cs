using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using AssetsTools.NET;
using UABEAvalonia;

namespace UABEA.Android.Pages;

// Desktop MainWindow equivalent: open a bundle / assets file and see what is inside it.
public class InfoPage : UserControl
{
    private readonly UabeaSession session = UabeaSession.Current;

    // empty state
    private readonly Border emptyCard;
    // loaded state
    private readonly Border fileCard;
    private readonly TextBlock fileName = Ui.Text("", "h2");
    private readonly TextBlock fileKind = Ui.Text("", "caption");
    private readonly Border banner = Ui.Banner();
    private readonly Border decompressCard;
    private readonly TextBlock decompressText = Ui.Text("", "muted");
    private readonly Border filesCard;
    private readonly ListBox fileList = new() { MaxHeight = 340 };
    private readonly Button openAssetsBtn = Ui.Btn("Open assets of selected file", "primary");
    private readonly Button exportBtn = Ui.Btn("Export", "small");
    private readonly Button renameBtn = Ui.Btn("Rename", "small");
    private readonly Button removeBtn = Ui.Btn("Remove", "small", "danger");
    private readonly Button importBtn = Ui.Btn("Import file", "small");
    private readonly StackPanel renamePanel = new() { Spacing = 8, IsVisible = false };
    private readonly TextBox renameBox = new() { Watermark = "New file name" };
    private readonly Border saveCard;
    private readonly ComboBox compressBox = new()
    {
        ItemsSource = new[] { "No compression", "LZ4 (faster, larger)", "LZMA (slower, smaller)" },
        SelectedIndex = 1,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    private readonly Button saveBundleBtn = Ui.Btn("Save bundle as...", "primary");
    private readonly ProgressBar busy = new() { IsIndeterminate = true, IsVisible = false, Height = 4 };
    private readonly ProgressBar saveProgress = new() { Minimum = 0, Maximum = 1, IsVisible = false, Height = 4 };
    private readonly Button openBtn = Ui.Btn("Open file", "primary");

    public InfoPage()
    {
        // ----- empty state
        var emptyStack = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center };
        var big = Ui.Icon(Ui.IconFolder, 44);
        big.HorizontalAlignment = HorizontalAlignment.Center;
        emptyStack.Children.Add(big);
        emptyStack.Children.Add(Ui.Text("Open a Unity file", "h2"));
        var hint = Ui.Text("Asset bundles (.bundle, .unity3d) and assets files (.assets, level files).", "muted");
        hint.TextAlignment = TextAlignment.Center;
        emptyStack.Children.Add(hint);
        emptyCard = Ui.Card(emptyStack);

        // ----- file summary
        var openAnother = Ui.Btn("Open another", "small");
        var closeBtn = Ui.Btn("Close file", "small", "ghost");
        openAnother.Click += async (_, _) => await OpenAsync();
        closeBtn.Click += (_, _) => { session.Close(); decompressCard!.IsVisible = false; Refresh(); };
        fileCard = Ui.Card(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                fileName, fileKind, banner,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { openAnother, closeBtn } }
            }
        });

        // ----- decompress prompt
        var memBtn = Ui.Btn("Decompress to memory", "primary");
        var fileBtn = Ui.Btn("Decompress to cache file (big bundles)");
        var cancelBtn = Ui.Btn("Cancel", "ghost");
        decompressCard = Ui.Card(new StackPanel
        {
            Spacing = 8,
            Children = { Ui.Text("Compressed bundle", "h2"), decompressText, memBtn, fileBtn, cancelBtn }
        });
        decompressCard.IsVisible = false;
        memBtn.Click += async (_, _) => await DecompressAsync(false);
        fileBtn.Click += async (_, _) => await DecompressAsync(true);
        cancelBtn.Click += (_, _) => { session.Close(); decompressCard.IsVisible = false; Refresh(); };

        // ----- files inside
        fileList.ItemTemplate = new FuncDataTemplate<object>((item, _) =>
        {
            string name = item is BundleWorkspaceItem bi ? bi.Name : item?.ToString() ?? "";
            var row = new StackPanel { Spacing = 2 };
            row.Children.Add(new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            if (item is BundleWorkspaceItem b)
            {
                string tag = b.IsNew ? "new" : b.IsModified ? "modified" : b.Name != b.OriginalName ? "renamed" : "";
                row.Children.Add(Ui.Text((b.IsSerialized ? "assets file" : "data file") + (tag.Length > 0 ? "  \u2022  " + tag : ""), "caption"));
            }
            var card = new Border { Child = row };
            card.Classes.Add("rowcard");
            return card;
        });

        var renameOk = Ui.Btn("Rename", "primary", "small");
        var renameCancel = Ui.Btn("Cancel", "small");
        renamePanel.Children.Add(renameBox);
        renamePanel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { renameOk, renameCancel } });

        var actionRow = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var b in new Control[] { exportBtn, renameBtn, removeBtn, importBtn })
        {
            b.Margin = new Thickness(0, 0, 8, 8);
            actionRow.Children.Add(b);
        }

        filesCard = Ui.Card(new StackPanel
        {
            Spacing = 10,
            Children = { Ui.Text("Files inside", "h2"), fileList, openAssetsBtn, actionRow, renamePanel }
        });

        // ----- save
        saveCard = Ui.Card(new StackPanel
        {
            Spacing = 10,
            Children = { Ui.Text("Save bundle", "h2"), Ui.Text("Compression", "caption"), compressBox, saveBundleBtn, saveProgress }
        });

        // ----- wiring
        openBtn.Click += async (_, _) => await OpenAsync();
        emptyStack.Children.Add(openBtn);
        openBtn.Margin = new Thickness(0, 6, 0, 0);

        exportBtn.Click += async (_, _) => await ExportSelectedAsync();
        importBtn.Click += async (_, _) => await ImportFileAsync();
        openAssetsBtn.Click += async (_, _) => await OpenAssetsAsync();
        saveBundleBtn.Click += async (_, _) => await SaveBundleAsync();
        removeBtn.Click += (_, _) =>
        {
            if (fileList.SelectedItem is BundleWorkspaceItem it)
            {
                session.RemoveBundleFile(it);
                session.SetStatus(TabId.Info, TabStatus.Ready, $"{session.FileName}: removed {it.Name}, not saved yet.");
            }
        };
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
        fileList.SelectionChanged += (_, _) => UpdateButtons();

        var stack = new StackPanel { Spacing = 14, Margin = new Thickness(20, 22, 20, 28) };
        stack.Children.Add(Ui.Text("Info", "h1"));
        stack.Children.Add(busy);
        stack.Children.Add(emptyCard);
        stack.Children.Add(fileCard);
        stack.Children.Add(decompressCard);
        stack.Children.Add(filesCard);
        stack.Children.Add(saveCard);
        Content = new ScrollViewer { Content = stack };

        session.TabChanged += t => { if (t == TabId.Info) Avalonia.Threading.Dispatcher.UIThread.Post(Refresh); };
        Refresh();
    }

    // ---------- actions ----------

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

        SetBusy(true);
        LoadOutcome outcome;
        try
        {
            // SAF gives a stream, not a path: copy to cache so AssetsTools.NET can use a normal file.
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
                decompressText.Text = "This bundle is compressed. Decompress it to memory, or to a cache file if it is large.\nDecompressed size: " +
                                      FileUtils.GetFormattedByteSize(session.GetBundleDecompressedSize());
                decompressCard.IsVisible = true;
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
        decompressCard.IsVisible = false;
        SetBusy(true);
        bool ok = await Task.Run(() => session.DecompressBundle(toFile));
        SetBusy(false);
        if (!ok)
            session.SetStatus(TabId.Info, TabStatus.Error, session.LastError ?? "Decompression failed.");
        Refresh();
    }

    private async Task OpenAssetsAsync()
    {
        if (fileList.SelectedItem is not BundleWorkspaceItem item) return;
        SetBusy(true);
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

        SetBusy(true);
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

        SetBusy(true);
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

        SetBusy(true);
        await using (var outStream = await dest.OpenWriteAsync())
        {
            try { outStream.SetLength(0); } catch { }
            Stream s = item.Stream;
            s.Position = 0;
            await Task.Run(() => s.CopyTo(outStream));
        }
        SetBusy(false);
    }

    // ---------- state ----------

    private void SetBusy(bool on)
    {
        busy.IsVisible = on;
        openBtn.IsEnabled = !on;
    }

    private void UpdateButtons()
    {
        bool sel = fileList.SelectedItem is BundleWorkspaceItem;
        bool isBundle = session.FileType == DetectedFileType.BundleFile;
        openAssetsBtn.IsEnabled = sel;
        exportBtn.IsEnabled = sel;
        renameBtn.IsEnabled = sel;
        removeBtn.IsEnabled = sel;
        importBtn.IsEnabled = isBundle;
    }

    private void Refresh()
    {
        var st = session.GetStatus(TabId.Info);
        bool hasFile = session.FileName != null;
        bool needsDecompress = decompressCard.IsVisible;
        bool loaded = hasFile && st != TabStatus.Disabled && !needsDecompress;
        bool bundle = session.FileType == DetectedFileType.BundleFile;

        emptyCard.IsVisible = !hasFile && st != TabStatus.Error;
        fileCard.IsVisible = hasFile || st == TabStatus.Error;
        fileName.Text = session.FileName ?? "No file";
        fileKind.Text = !hasFile ? "" : bundle ? "Unity asset bundle" : "Unity assets file";
        fileKind.IsVisible = hasFile;
        string msg = hasFile || st == TabStatus.Error ? session.GetMessage(TabId.Info) : "";
        Ui.SetBanner(banner, msg, st);
        banner.IsVisible = msg.Length > 0;

        filesCard.IsVisible = loaded && st == TabStatus.Ready;
        saveCard.IsVisible = loaded && bundle && st == TabStatus.Ready;

        if (st == TabStatus.Ready && bundle)
            fileList.ItemsSource = session.BundleWorkspace.Files;
        else if (st == TabStatus.Ready)
            fileList.ItemsSource = session.AssetsFiles.Select(a => a.name).ToList();
        else
            fileList.ItemsSource = null;

        openAssetsBtn.IsVisible = bundle;
        exportBtn.IsVisible = bundle;
        renameBtn.IsVisible = bundle;
        removeBtn.IsVisible = bundle;
        importBtn.IsVisible = bundle;
        UpdateButtons();
    }
}
