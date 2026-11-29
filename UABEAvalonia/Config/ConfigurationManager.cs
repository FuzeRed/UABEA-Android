using Newtonsoft.Json;
using System;
using System.IO;

namespace UABEAvalonia
{
    public static class ConfigurationManager
    {
        public const string CONFIG_FILENAME = "config.json";

        private static string configDir = AppDomain.CurrentDomain.BaseDirectory;
        private static ConfigurationSettings? settings;

        // Android: call once at startup, before touching Settings, with a writable folder.
        public static void SetDirectory(string dir)
        {
            configDir = dir;
            settings = null;
        }

        public static ConfigurationSettings Settings => settings ??= Load();

        private static string ConfigPath => Path.Combine(configDir, CONFIG_FILENAME);

        private static ConfigurationSettings Load()
        {
            string configPath = ConfigPath;
            if (!File.Exists(configPath))
                return new ConfigurationSettings() { UseDarkTheme = false, UseCpp2Il = true };

            string configText = File.ReadAllText(configPath);
            ConfigurationSettings loaded = JsonConvert.DeserializeObject<ConfigurationSettings>(configText) ?? new ConfigurationSettings();
            return loaded;
        }

        public static void SaveConfig()
        {
            // settings is still null while Load() runs (setters fire during deserialization)
            if (settings != null)
            {
                Directory.CreateDirectory(configDir);
                File.WriteAllText(ConfigPath, JsonConvert.SerializeObject(settings));
            }
        }
    }

    public class ConfigurationSettings
    {
        private bool _useDarkTheme;
        public bool UseDarkTheme
        {
            get => _useDarkTheme;
            set
            {
                _useDarkTheme = value;
                ConfigurationManager.SaveConfig();
            }
        }

        private bool _useCpp2Il;
        public bool UseCpp2Il
        {
            get => _useCpp2Il;
            set
            {
                _useCpp2Il = value;
                ConfigurationManager.SaveConfig();
            }
        }
    }
}
