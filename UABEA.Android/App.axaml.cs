using System;
using System.IO;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using UABEAvalonia;

namespace UABEA.Android;

public class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        string data = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string cache = Path.Combine(Path.GetTempPath(), "uabea");
        AppEnvironment.Init(data, cache);
        CopyClassData(data);

        ThemeHandler.UseDarkTheme = ConfigurationManager.Settings.UseDarkTheme;

        if (ApplicationLifetime is ISingleViewApplicationLifetime single)
            single.MainView = new MainView();
        base.OnFrameworkInitializationCompleted();
    }

    // classdata.tpk ships as an Android asset; the shared code wants a real file path.
    private static void CopyClassData(string dataDir)
    {
        string dest = Path.Combine(dataDir, "classdata.tpk");
        if (File.Exists(dest))
            return;
        var assets = global::Android.App.Application.Context.Assets;
        if (assets == null)
            return;
        using var src = assets.Open("classdata.tpk");
        using var dst = File.Create(dest);
        src.CopyTo(dst);
    }
}
