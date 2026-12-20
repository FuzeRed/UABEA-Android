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

    private readonly Border infoCard;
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
    private readonly Button pickBtn = Ui.Btn("Choose folder", "primary");
    private readonly Button importBtn = Ui.Btn("Import matched files", "primary") ;
    private readonly Border resultBanner = Ui.Banner();
    private readonly Border matchCard;
    private readonly TextBlock matchHeader = Ui.Text("", "h2");
    private readonly ListBox matchList = new() { MaxHeight = 320 };
    private readonly ProgressBar progress = new() { Minimum = 0, Maximum = 1, IsVisible = false, Height = 4 };

    private readonly List<(IStorageFile File, AssetRow Row)> matches = new();

    public ImportPage()
    {
        infoCard = Ui.Card(Ui.Text("", "muted"));

        matchList.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((text, _) =>
        {
            var row = new Border { Child = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13 } };
            row.Classes.Add("rowcard");
            return row;
        });
        matchCard = Ui.Card(new StackPanel { Spacing = 10, Children = { matchHeader, matchList, importBtn, progress } });
        matchCard.IsVisible = false;
        resultBanner.IsVisible = false;

        pickBtn.Click += async (_, _) => await PickFolderAsync();
        importBtn.Click += async (_, _) => await ImportAllAsync();
        modeBox.SelectionChanged += (_, _) =>
        {
            matches.Clear();
            matchList.ItemsSource = null;
            matchCard.IsVisible = false;
            resultBanner.IsVisible = false;
        };

        var settings = Ui.Card(new StackPanel
        {
            Spacing = 10,
            Children = { Ui.Text("What to import", "h2"), modeBox, pickBtn }
        });

        var stack = new StackPanel { Spacing = 14, Margin = new Thickness(20, 22, 20, 28) };
        stack.Children.Add(Ui.Text("Import", "h1"));
        stack.Children.Add(infoCard);
        stack.Children.Add(settings);
        stack.Children.Add(resultBanner);
        stack.Children.Add(matchCard);
        Content = new ScrollViewer { Content = stack };

        session.TabChanged += t => { if (t == TabId.Import || t == TabId.AssetInfo) Avalonia.Threading.Dispatcher.UIThread.Post(Reload); };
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
        if (infoCard.Child is TextBlock t)
            t.Text = has
                ? "Pick a folder of files exported from this app. Each file is matched to an asset by the path ID at the end of its name (name-file-pathID.ext)."
                : "Open a file's assets first (Info tab, then \"Open assets\").";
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
        resultBanner.IsVisible = false;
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
        matchHeader.Text = $"{matches.Count} of {total} file(s) matched";
        matchCard.IsVisible = true;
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
            matchHeader.Text = $"Importing {i + 1}/{matches.Count}: {file.Name}";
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
        matches.Clear();
        matchList.ItemsSource = null;
        matchCard.IsVisible = false;

        string text = $"Imported {ok} asset(s)" + (failed > 0 ? $", {failed} failed:\n" + string.Join("\n", errors) : ".") +
                      (ok > 0 ? "\nChanges are pending: open the Assets tab and tap Apply / Save as." : "");
        Ui.SetBanner(resultBanner, text, failed > 0 && ok == 0 ? TabStatus.Error : TabStatus.Ready);
        resultBanner.IsVisible = true;

        if (ok > 0)
        {
            session.SetStatus(TabId.Import, TabStatus.Ready, $"Imported {ok} asset(s)");
            session.SetStatus(TabId.AssetInfo, TabStatus.Ready, session.GetMessage(TabId.AssetInfo));
        }
    }
}
