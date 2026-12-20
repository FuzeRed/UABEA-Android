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

    private readonly TextBlock header = Ui.Text("Assets", "h1");
    private readonly TextBlock sub = Ui.Text("", "muted");
    private readonly TextBox search = new() { Watermark = "Search name, type or path ID" };
    private readonly ListBox list = new();
    private readonly Border busyBar = new() { IsVisible = false };
    private readonly TextBlock busyText = new();

    // overlays
    private readonly Border scrim = new() { IsVisible = false };
    private readonly Border sheet = new() { IsVisible = false, VerticalAlignment = VerticalAlignment.Bottom, MaxHeight = 620 };
    private readonly TextBlock sheetTitle = Ui.Text("", "h2");
    private readonly TextBlock sheetInfo = Ui.Text("", "caption");
    private readonly Border viewer = new() { IsVisible = false };
    private readonly TextBox viewerText = new() { IsReadOnly = true, AcceptsReturn = true, FontFamily = new FontFamily("monospace"), FontSize = 12 };
    private readonly TextBlock viewerTitle = new() { FontWeight = FontWeight.Bold };
    private readonly Border confirm = new() { IsVisible = false, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(24) };

    private readonly Border editor = new() { IsVisible = false };
    private readonly TextBox editorText = new() { AcceptsReturn = true, FontFamily = new FontFamily("monospace"), FontSize = 12 };
    private readonly TextBlock editorTitle = new() { FontWeight = FontWeight.Bold, Foreground = Brushes.White };
    private readonly TextBlock editorError = new() { Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Button commitBtn = Ui.Btn("Apply", "primary", "small");
    private readonly TextBlock changeCount = Ui.Text("", "caption");
    private readonly StackPanel toolbar = new() { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 0, 6), IsVisible = false };

    private readonly ComboBox typeFilter = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button batchRawBtn = Ui.Btn("Export shown (raw)", "small");
    private readonly Button batchDumpBtn = Ui.Btn("Export shown (dump)", "small");
    private readonly StackPanel filters = new() { Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
    private bool updatingTypes;

    private readonly StackPanel pluginPanel = new() { Spacing = 6 };
    private readonly Border modelHost = new() { IsVisible = false };

    private AssetRow? selected;

    public AssetInfoPage()
    {
        busyBar.Classes.Add("banner");
        scrim.Classes.Add("scrim");
        sheet.Classes.Add("sheet");
        confirm.Classes.Add("dialog");
        commitBtn.IsEnabled = false;
        changeCount.VerticalAlignment = VerticalAlignment.Center;
        list.ItemTemplate = new FuncDataTemplate<AssetRow>((row, _) =>
        {
            if (row == null) return new TextBlock();
            var texts = new StackPanel { Spacing = 2 };
            texts.Children.Add(new TextBlock
            {
                Text = row.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
                TextDecorations = row.Removed ? TextDecorations.Strikethrough : null,
                Opacity = row.Removed ? 0.5 : 1
            });
            texts.Children.Add(Ui.Text($"ID {row.PathId}  \u2022  {FileUtils.GetFormattedByteSize(Math.Max(row.Size, 1))}", "caption"));

            var chip = new Border { Child = new TextBlock { Text = row.Removed ? "removed" : row.Modified ? "modified" : row.Type }, VerticalAlignment = VerticalAlignment.Center };
            chip.Classes.Add("chip");
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            grid.Children.Add(texts);
            Grid.SetColumn(chip, 1);
            grid.Children.Add(chip);

            var card = new Border { Child = grid };
            card.Classes.Add("rowcard");
            return card;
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
            Margin = new Thickness(20, 22, 20, 0),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,*"),
            Children = { header, sub, toolbar, filters, busyBar, list }
        };
        Grid.SetRow(sub, 1);
        Grid.SetRow(toolbar, 2);
        Grid.SetRow(filters, 3);
        Grid.SetRow(busyBar, 4);
        Grid.SetRow(list, 5);
        busyBar.Child = busyText;

        filters.Children.Add(search);
        filters.Children.Add(typeFilter);
        filters.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { batchRawBtn, batchDumpBtn } });
        typeFilter.SelectionChanged += (_, _) => { if (!updatingTypes) ApplyFilter(); };
        batchRawBtn.Click += async (_, _) => await BatchExportAsync(false);
        batchDumpBtn.Click += async (_, _) => await BatchExportAsync(true);

        commitBtn.Click += async (_, _) => await CommitAsync();
        toolbar.Children.Add(commitBtn);
        toolbar.Children.Add(changeCount);

        BuildSheet();
        BuildViewer();
        BuildEditor();
        scrim.PointerPressed += (_, _) => CloseSheet();

        Content = new Grid { Children = { main, scrim, sheet, confirm, viewer, editor, modelHost } };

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
        updatingTypes = true;
        var types = new List<string> { "All types" };
        types.AddRange(session.GetAssetTypeNames());
        typeFilter.ItemsSource = types;
        typeFilter.SelectedIndex = 0;
        updatingTypes = false;
        filters.IsVisible = session.Workspace != null;
        UpdateToolbar();
        ApplyFilter();
    }

    private void UpdateToolbar()
    {
        bool has = session.Workspace != null;
        toolbar.IsVisible = has;
        if (!has) return;
        bool bundle = session.IsBundleSession;
        commitBtn.Content = bundle ? "Apply to bundle" : "Save as...";
        commitBtn.IsEnabled = session.HasPendingAssetChanges;
        int n = session.PendingAssetChanges;
        changeCount.Text = n == 0 ? "No changes" : n + " change(s)" + (bundle ? " \u2014 apply, then save from Info" : "");
    }

    private void ApplyFilter()
    {
        string q = (search.Text ?? "").Trim();
        IEnumerable<AssetRow> rows = session.Rows;
        if (typeFilter.SelectedIndex > 0 && typeFilter.SelectedItem is string tf)
            rows = rows.Where(r => r.Type == tf);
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
        Button Act(string text, Func<Task> run, params string[] extra)
        {
            var b = new Button { Content = text };
            b.Classes.Add("action");
            foreach (var c in extra) b.Classes.Add(c);
            b.Click += async (_, _) => await run();
            return b;
        }

        var handle = new Border { Width = 40, Height = 4, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) };
        handle.Classes.Add("handle");

        var buttons = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                Ui.Text("VIEW AND EDIT", "section"),
                Act("View data", ViewDataAsync),
                Act("Edit data", EditDataAsync),
                Ui.Text("EXPORT", "section"),
                Act("Export raw", () => ExportAsync(false, false)),
                Act("Export dump (.txt)", () => ExportAsync(true, false)),
                Act("Export dump (.json)", () => ExportAsync(true, true)),
                Ui.Text("IMPORT", "section"),
                Act("Import raw (.dat)", () => ImportAsync(false)),
                Act("Import dump (.txt / .json)", () => ImportAsync(true)),
                pluginPanel,
                Ui.Text("DANGER", "section"),
                Act("Remove asset", () => { ShowConfirm(); return Task.CompletedTask; }, "danger"),
                Act("Close", () => { CloseSheet(); return Task.CompletedTask; }, "ghost")
            }
        };
        sheet.Child = new ScrollViewer
        {
            Content = new StackPanel { Spacing = 6, Children = { handle, sheetTitle, sheetInfo, buttons } }
        };
    }

    private void OpenSheet(AssetRow row)
    {
        selected = row;
        sheetTitle.Text = row.Name;
        sheetInfo.Text = $"Type: {row.Type} (0x{row.TypeId:X8})\nPath ID: {row.PathId}\nFile ID: {row.FileId}\n" +
                         $"Size: {row.Size} bytes" + (row.Container.Length > 0 ? $"\nContainer: {row.Container}" : "") +
                         (row.Removed ? "\nMarked for removal" : "");
        BuildPluginButtons(row);
        scrim.IsVisible = true;
        sheet.IsVisible = true;
    }

    private void BuildPluginButtons(AssetRow row)
    {
        pluginPanel.Children.Clear();
        var kind = session.GetPluginKind(row);
        if (kind == PluginKind.None) return;
        pluginPanel.Children.Add(Ui.Text("THIS ASSET TYPE", "section"));
        bool model = kind is PluginKind.Mesh or PluginKind.GameObject;
        string ext = session.PluginExtension(row);

        string exportText = kind switch
        {
            PluginKind.TextAsset => "Export ." + ext,
            PluginKind.Font => "Export .ttf/.otf",
            PluginKind.AudioClip => "Export audio (." + ext + ")",
            _ => "Export model (.obj)"
        };
        string importText = kind switch
        {
            PluginKind.TextAsset => "Import ." + ext,
            PluginKind.Font => "Import .ttf/.otf",
            PluginKind.AudioClip => "Replace audio (WAV / OGG / MP3)",
            _ => "Replace model (.obj)"
        };

        var exp = new Button { Content = exportText };
        exp.Classes.Add("action");
        exp.Click += async (_, _) => await PluginExportAsync();
        var imp = new Button { Content = importText };
        imp.Classes.Add("action");
        imp.Click += async (_, _) => await PluginImportAsync();

        if (model)
        {
            var view3d = new Button { Content = "View in 3D / play animations" };
            view3d.Classes.Add("action");
            view3d.Classes.Add("primary");
            view3d.Click += async (_, _) => await ViewModelAsync();
            pluginPanel.Children.Add(view3d);
        }
        pluginPanel.Children.Add(exp);
        if (model)
        {
            var glb = new Button { Content = "Export model with materials (.glb)" };
            glb.Classes.Add("action");
            glb.Click += async (_, _) => await ExportGlbAsync();
            pluginPanel.Children.Add(glb);
        }
        pluginPanel.Children.Add(imp);
    }

    private async Task ViewModelAsync()
    {
        if (selected == null) return;
        var row = selected;
        CloseSheet();
        SetBusy(true, "Building 3D view (decoding mesh and textures)...");
        string? err = null;
        ViewScene? scene;
        try
        {
            scene = await Task.Run(() =>
            {
                var sc = ViewScene.Load(session, row, out string? e);
                err = e;
                return sc;
            });
        }
        catch (Exception ex)
        {
            scene = null;
            err = ex.Message;
        }
        SetBusy(false);
        if (scene == null)
        {
            sub.Text = "Can't show this model: " + err;
            return;
        }

        var clips = session.Rows.Where(r => r.TypeId == AnimClipOps.AnimationClipClassId && !r.Removed).ToList();
        modelHost.Child = new ModelViewerView(scene, clips, () =>
        {
            modelHost.IsVisible = false;
            modelHost.Child = null;
        });
        modelHost.IsVisible = true;
    }

    private async Task ExportGlbAsync()
    {
        if (selected == null) return;
        var row = selected;
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;

        var dest = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save model",
            SuggestedFileName = session.SuggestedFileName(row, "glb"),
            DefaultExtension = "glb"
        });
        if (dest == null) return;

        CloseSheet();
        SetBusy(true, "Building model...");
        string? error = null;
        bool ok;
        try
        {
            await using var outStream = await dest.OpenWriteAsync();
            try { outStream.SetLength(0); } catch { }
            (ok, error) = await Task.Run(() =>
            {
                bool r = session.ExportModelGlb(row, outStream, out string? e);
                return (r, e);
            });
        }
        catch (Exception ex)
        {
            ok = false;
            error = ex.Message;
        }
        SetBusy(false);
        sub.Text = ok
            ? "Exported " + dest.Name + (session.LastExportNote != null ? "\n" + session.LastExportNote : "")
            : "Export failed: " + error;
    }

    private async Task PluginExportAsync()
    {
        if (selected == null) return;
        var row = selected;
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;

        string ext = session.PluginExtension(row);
        var dest = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save as...",
            SuggestedFileName = session.SuggestedFileName(row, ext),
            DefaultExtension = ext
        });
        if (dest == null) return;

        CloseSheet();
        SetBusy(true, "Exporting " + row.Name + "...");
        string? error = null;
        bool ok;
        try
        {
            await using var outStream = await dest.OpenWriteAsync();
            try { outStream.SetLength(0); } catch { }
            (ok, error) = await Task.Run(() =>
            {
                bool r = session.PluginExport(row, outStream, out string? e);
                return (r, e);
            });
        }
        catch (Exception ex)
        {
            ok = false;
            error = ex.Message;
        }
        SetBusy(false);
        sub.Text = ok ? "Exported " + dest.Name : "Export failed: " + error;
    }

    private async Task PluginImportAsync()
    {
        if (selected == null) return;
        var row = selected;
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;

        var picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open file",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("All files") { Patterns = new[] { "*" } } }
        });
        var file = picked.FirstOrDefault();
        if (file == null) return;

        CloseSheet();
        SetBusy(true, "Importing " + file.Name + "...");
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
                bool r = session.PluginImport(row, mem, out string? e, file.Name);
                return (r, e);
            });
        }
        catch (Exception ex)
        {
            ok = false;
            error = ex.Message;
        }
        SetBusy(false);
        sub.Text = ok ? $"Imported {file.Name} into {row.Name}." : "Import failed: " + error;
        UpdateToolbar();
        ApplyFilter();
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
        var yes = Ui.Btn("Remove", "danger");
        var no = Ui.Btn("Cancel");
        yes.Click += (_, _) =>
        {
            if (selected != null)
            {
                session.RemoveAsset(selected);
                UpdateToolbar();
            }
            confirm.IsVisible = false;
            CloseSheet();
            ApplyFilter();
        };
        no.Click += (_, _) => confirm.IsVisible = false;

        var buttons = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        no.Margin = new Thickness(0, 0, 5, 0);
        yes.Margin = new Thickness(5, 0, 0, 0);
        Grid.SetColumn(no, 0);
        Grid.SetColumn(yes, 1);
        buttons.Children.Add(no);
        buttons.Children.Add(yes);

        confirm.Child = new StackPanel
        {
            Spacing = 12,
            Width = 300,
            Children =
            {
                Ui.Text("Remove this asset?", "h2"),
                Ui.Text("Removing an asset that other assets reference can cause crashes. Are you sure?", "muted"),
                buttons
            }
        };
        confirm.IsVisible = true;
    }

    // ---------- batch export ----------

    private async Task BatchExportAsync(bool dump)
    {
        var shown = (list.ItemsSource as IEnumerable<AssetRow>)?.Where(r => !r.Removed).ToList();
        if (shown == null || shown.Count == 0) { sub.Text = "Nothing to export."; return; }
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;

        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Export " + shown.Count + " assets to...",
            AllowMultiple = false
        });
        var folder = folders.FirstOrDefault();
        if (folder == null) return;

        string ext = dump ? "txt" : "dat";
        int done = 0, failed = 0;
        foreach (AssetRow row in shown)
        {
            SetBusy(true, $"Exporting {done + failed + 1}/{shown.Count}...");
            try
            {
                var file = await folder.CreateFileAsync(session.SuggestedFileName(row, ext));
                if (file == null) { failed++; continue; }
                await using var outStream = await file.OpenWriteAsync();
                try { outStream.SetLength(0); } catch { }
                await Task.Run(() =>
                {
                    if (dump) session.ExportDump(row, outStream, false);
                    else session.ExportRaw(row, outStream);
                });
                done++;
            }
            catch
            {
                failed++;
            }
        }
        SetBusy(false);
        sub.Text = $"Exported {done} asset(s)" + (failed > 0 ? $", {failed} failed." : ".");
    }

    // ---------- import / edit / save ----------

    private async Task ImportAsync(bool dump)
    {
        if (selected == null) return;
        var row = selected;
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;

        var picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = dump ? "Open dump file" : "Open raw asset",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("All files") { Patterns = new[] { "*" } } }
        });
        var file = picked.FirstOrDefault();
        if (file == null) return;

        CloseSheet();
        SetBusy(true, "Importing " + file.Name + "...");
        bool ok;
        string? error = null;
        try
        {
            await using var src = await file.OpenReadAsync();
            // copy to memory so the importers get a normal seekable stream
            var mem = new MemoryStream();
            await src.CopyToAsync(mem);
            mem.Position = 0;
            bool json = file.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
            (ok, error) = await Task.Run(() =>
            {
                string? e;
                bool r = dump ? session.ImportDump(row, mem, json, out e) : session.ImportRaw(row, mem, out e);
                return (r, e);
            });
        }
        catch (Exception ex)
        {
            ok = false;
            error = ex.Message;
        }
        SetBusy(false);
        sub.Text = ok ? $"Imported into {row.Name}." : "Import failed: " + error;
        UpdateToolbar();
        ApplyFilter();
    }

    private async Task EditDataAsync()
    {
        if (selected == null) return;
        var row = selected;
        SetBusy(true, "Reading " + row.Name + "...");
        string text;
        try
        {
            text = await Task.Run(() => session.DumpToString(row));
        }
        catch (Exception ex)
        {
            SetBusy(false);
            sub.Text = "Asset failed to deserialize: " + ex.Message;
            return;
        }
        SetBusy(false);

        editorTitle.Text = "Edit: " + row.Name;
        editorText.Text = text;
        editorError.IsVisible = false;
        CloseSheet();
        editor.IsVisible = true;
    }

    private void BuildEditor()
    {
        var cancel = new Button { Content = "Cancel" };
        cancel.Click += (_, _) => editor.IsVisible = false;
        var ok = new Button { Content = "Apply edits" };
        ok.Click += async (_, _) =>
        {
            if (selected == null) return;
            var row = selected;
            string text = editorText.Text ?? "";
            (bool good, string? err) = await Task.Run(() =>
            {
                bool r = session.ApplyEditedText(row, text, out string? e);
                return (r, e);
            });
            if (!good)
            {
                editorError.Text = err ?? "Unknown error";
                editorError.IsVisible = true;
                return;
            }
            editor.IsVisible = false;
            sub.Text = $"Edited {row.Name}.";
            UpdateToolbar();
            ApplyFilter();
        };
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { ok, cancel } };
        DockPanel.SetDock(btns, Dock.Right);
        editorTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        editorTitle.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(btns);
        bar.Children.Add(editorTitle);

        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*"), Margin = new Thickness(12) };
        Grid.SetRow(editorError, 1);
        Grid.SetRow(editorText, 2);
        grid.Children.Add(bar);
        grid.Children.Add(editorError);
        grid.Children.Add(editorText);
        editor.Child = grid;
        editor.Background = new SolidColorBrush(Color.Parse("#FF202020"));
    }

    private async Task CommitAsync()
    {
        if (!session.HasPendingAssetChanges) return;
        if (session.IsBundleSession)
        {
            if (!session.ApplyToBundle(out string? err))
                sub.Text = "Apply failed: " + err;
            return; // success flips the tab state via TabChanged -> Reload
        }

        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;
        var dest = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save as...",
            SuggestedFileName = session.FileName ?? "modified.assets"
        });
        if (dest == null) return;

        SetBusy(true, "Saving...");
        string? error = null;
        bool ok;
        try
        {
            await using var outStream = await dest.OpenWriteAsync();
            try { outStream.SetLength(0); } catch { }
            (ok, error) = await Task.Run(() =>
            {
                bool r = session.SaveAssetsFileAs(outStream, out string? e);
                return (r, e);
            });
        }
        catch (Exception ex)
        {
            ok = false;
            error = ex.Message;
        }
        SetBusy(false);
        sub.Text = ok ? "Saved " + dest.Name : "Save failed: " + error;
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
