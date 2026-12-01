using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using UABEAvalonia;

namespace UABEA.Android.Pages;

// Batch import: pick a folder, match files to assets by the path ID in the file name, import them all.
public class ImportPage : UserControl
{
    private readonly UabeaSession session = UabeaSession.Current;

    private readonly TextBlock sub = new() { Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox modeBox = new()
    {
        ItemsSource = new[]
        {
            "Textures (png, jpg, tga...)",
            "Raw assets (.dat)",
            "Dumps (.txt / .json)",
            "TextAsset / Font / Audio / Model (.obj) files"
        },
        SelectedIndex = 0,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    private readonly Button pickBtn = new() { Content = "Choose folder" };
    private readonly Button importBtn = new() { Content = "Import matched files", IsEnabled = false };
    private readonly TextBlock summary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ListBox matchList = new() { MinHeight = 120 };
    private readonly ProgressBar progress = new() { Minimum = 0, Maximum = 1, IsVisible = false };

    private readonly List<(IStorageFile File, AssetRow Row)> matches = new();

    public ImportPage()
    {
        pickBtn.Click += async (_, _) => await PickFolderAsync();
        importBtn.Click += async (_, _) => await ImportAllAsync();
        session.TabChanged += t => { if (t == TabId.Import || t == TabId.AssetInfo) Avalonia.Threading.Dispatcher.UIThread.Post(Reload); };

        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = "Import", FontSize = 24, FontWeight = FontWeight.Bold },
                    sub,
                    new TextBlock { Text = "Import type", FontWeight = FontWeight.SemiBold },
                    modeBox,
                    pickBtn,
                    summary,
                    matchList,
                    progress,
                    importBtn
                }
            }
        };
        modeBox.SelectionChanged += (_, _) => { matches.Clear(); matchList.ItemsSource = null; importBtn.IsEnabled = false; summary.Text = ""; };
        Reload();
    }

    private BatchMode Mode => modeBox.SelectedIndex switch
    {
        0 => BatchMode.Textures,
        1 => BatchMode.Raw,
        2 => BatchMode.Dump,
        _ => BatchMode.Plugin
    };

    private void Reload()
    {
        bool has = session.Workspace != null;
        pickBtn.IsEnabled = has;
        sub.Text = has
            ? "Pick a folder of files exported from this app. Files are matched to assets by the path ID at the end of the file name (name-file-pathID.ext)."
            : "Open a file's assets first (Info tab, then Open assets).";
    }

    private async Task PickFolderAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;

        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Folder with files to import",
            AllowMultiple = false
        });
        var folder = folders.FirstOrDefault();
        if (folder == null) return;

        matches.Clear();
        int total = 0;
        var mode = Mode;
        await foreach (IStorageItem item in folder.GetItemsAsync())
        {
            if (item is not IStorageFile file) continue;
            total++;
            AssetRow? row = session.MatchBatchFile(file.Name, mode);
            if (row != null && !matches.Any(m => m.Row == row))
                matches.Add((file, row));
        }

        matchList.ItemsSource = matches.Select(m => $"{m.File.Name}  \u2192  {m.Row.Name}").ToList();
        summary.Text = $"{matches.Count} of {total} file(s) matched an asset.";
        importBtn.IsEnabled = matches.Count > 0;
    }

    private async Task ImportAllAsync()
    {
        var mode = Mode;
        int ok = 0, failed = 0;
        var errors = new List<string>();
        importBtn.IsEnabled = false;
        pickBtn.IsEnabled = false;
        progress.IsVisible = true;
        progress.Value = 0;

        for (int i = 0; i < matches.Count; i++)
        {
            var (file, row) = matches[i];
            summary.Text = $"Importing {i + 1}/{matches.Count}: {file.Name}";
            try
            {
                await using var src = await file.OpenReadAsync();
                var mem = new MemoryStream();
                await src.CopyToAsync(mem);
                mem.Position = 0;
                string? err = null;
                bool good = await Task.Run(() => session.ImportBatchItem(mode, row, mem, file.Name, out err));
                if (good) ok++;
                else { failed++; if (errors.Count < 5) errors.Add($"{file.Name}: {err}"); }
            }
            catch (Exception ex)
            {
                failed++;
                if (errors.Count < 5) errors.Add($"{file.Name}: {ex.Message}");
            }
            progress.Value = (i + 1) / (double)matches.Count;
        }

        progress.IsVisible = false;
        pickBtn.IsEnabled = true;
        summary.Text = $"Imported {ok} asset(s)" + (failed > 0 ? $", {failed} failed:\n" + string.Join("\n", errors) : ".") +
                       (ok > 0 ? "\nChanges are pending: go to Asset Info and tap Apply / Save as." : "");
        matches.Clear();
        matchList.ItemsSource = null;

        if (ok > 0)
        {
            session.SetStatus(TabId.Import, TabStatus.Ready, $"Imported {ok} asset(s)");
            // Asset Info and Textures reload and show the pending changes
            session.SetStatus(TabId.AssetInfo, TabStatus.Ready, session.GetMessage(TabId.AssetInfo));
        }
    }
}
