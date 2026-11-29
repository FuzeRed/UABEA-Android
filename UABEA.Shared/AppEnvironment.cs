using System;
using System.IO;

namespace UABEAvalonia
{
    // Platform paths. The Android head sets these once at startup.
    public static class AppEnvironment
    {
        public static string DataDirectory { get; private set; } = AppDomain.CurrentDomain.BaseDirectory;
        public static string CacheDirectory { get; private set; } = Path.GetTempPath();
        public static string ClassDataPath => Path.Combine(DataDirectory, "classdata.tpk");

        public static void Init(string dataDir, string cacheDir)
        {
            DataDirectory = dataDir;
            CacheDirectory = cacheDir;
            Directory.CreateDirectory(dataDir);
            Directory.CreateDirectory(cacheDir);
            ConfigurationManager.SetDirectory(dataDir);
        }
    }
}
