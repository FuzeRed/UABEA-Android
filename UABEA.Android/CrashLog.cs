using System;
using System.IO;
using System.Threading.Tasks;
using Android.Runtime;

namespace UABEA.Android;

// Writes unhandled exceptions to a file; the next launch shows them on screen.
public static class CrashLog
{
    private static string PathFile =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "crash.log");

    public static void Hook()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write(e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => Write(e.Exception);
        AndroidEnvironment.UnhandledExceptionRaiser += (_, e) => Write(e.Exception);
    }

    public static void Write(Exception? ex)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathFile)!);
            File.WriteAllText(PathFile, DateTime.Now + "\n" + ex);
        }
        catch { }
    }

    public static string? Take()
    {
        try
        {
            if (!File.Exists(PathFile)) return null;
            string text = File.ReadAllText(PathFile);
            File.Delete(PathFile);
            return text;
        }
        catch { return null; }
    }
}
