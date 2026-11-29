using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using UABEAvalonia;

namespace UABEA.Android;

public class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is ISingleViewApplicationLifetime single)
        {
            string? previousCrash = CrashLog.Take();
            try
            {
                StartupInit();
                if (previousCrash != null)
                    single.MainView = new CrashView(previousCrash, () => single.MainView = new MainView());
                else
                    single.MainView = new MainView();
            }
            catch (Exception ex)
            {
                single.MainView = new CrashView("Startup failed:\n" + ex, null);
            }
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static void StartupInit()
    {
        string data = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string cache = Path.Combine(Path.GetTempPath(), "uabea");
        AppEnvironment.Init(data, cache);
        CopyClassData(data);
        ThemeHandler.UseDarkTheme = ConfigurationManager.Settings.UseDarkTheme;
    }

    // classdata.tpk ships as an Android asset; the shared code wants a real file path.
    private static void CopyClassData(string dataDir)
    {
        string dest = Path.Combine(dataDir, "classdata.tpk");
        if (File.Exists(dest) && new FileInfo(dest).Length > 0)
            return;

        var assets = global::Android.App.Application.Context.Assets
                     ?? throw new InvalidOperationException("Android asset manager unavailable.");

        foreach (string name in new[] { "classdata.tpk", "Assets/classdata.tpk" })
        {
            try
            {
                using var src = assets.Open(name);
                using var dst = File.Create(dest);
                src.CopyTo(dst);
                return;
            }
            catch (Java.IO.IOException) { }
        }

        string listed = string.Join(", ", assets.List("") ?? Array.Empty<string>());
        throw new FileNotFoundException("classdata.tpk not found in APK assets. Root assets: " + listed);
    }
}
