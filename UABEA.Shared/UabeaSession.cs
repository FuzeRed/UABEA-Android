using AssetsTools.NET;
using AssetsTools.NET.Extra;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace UABEAvalonia
{
    public enum TabId { Info, AssetInfo, Textures, Import, Settings }

    public enum TabStatus
    {
        Disabled, // nothing loaded yet
        Idle,     // usable, nothing to report
        Ready,    // lit green: file loaded / import succeeded
        Error     // lit red
    }

    public enum LoadOutcome { Loaded, NeedsDecompress, Unsupported, Failed }

    // One open file at a time (same rule as the desktop version's single InfoWindow).
    public class UabeaSession
    {
        public static UabeaSession Current { get; } = new UabeaSession();

        public AssetsManager Am { get; } = new AssetsManager();
        public BundleWorkspace BundleWorkspace { get; } = new BundleWorkspace();

        public string? FileName { get; private set; }
        public string? FilePath { get; private set; }
        public DetectedFileType FileType { get; private set; } = DetectedFileType.Unknown;
        public BundleFileInstance? Bundle { get; private set; }
        public List<AssetsFileInstance> AssetsFiles { get; } = new List<AssetsFileInstance>();
        public string? LastError { get; private set; }

        private readonly Dictionary<TabId, TabStatus> status = new Dictionary<TabId, TabStatus>();
        private readonly Dictionary<TabId, string> messages = new Dictionary<TabId, string>();
        private bool classPackageLoaded;

        public event Action<TabId>? TabChanged;

        public UabeaSession()
        {
            ResetTabs();
        }

        public TabStatus GetStatus(TabId tab) => status[tab];
        public string GetMessage(TabId tab) => messages.TryGetValue(tab, out var m) ? m : "";

        public void SetStatus(TabId tab, TabStatus s, string message = "")
        {
            status[tab] = s;
            messages[tab] = message;
            TabChanged?.Invoke(tab);
        }

        private void ResetTabs()
        {
            foreach (TabId t in Enum.GetValues(typeof(TabId)))
            {
                status[t] = t == TabId.Info || t == TabId.Settings ? TabStatus.Idle : TabStatus.Disabled;
                messages[t] = "";
            }
        }

        public bool EnsureClassPackage()
        {
            if (classPackageLoaded)
                return true;
            if (!File.Exists(AppEnvironment.ClassDataPath))
            {
                LastError = "classdata.tpk is missing from the app data folder.";
                return false;
            }
            Am.LoadClassPackage(AppEnvironment.ClassDataPath);
            classPackageLoaded = true;
            return true;
        }

        public void Close()
        {
            Am.UnloadAllAssetsFiles(true);
            Am.UnloadAllBundleFiles();
            BundleWorkspace.Reset(null);
            Bundle = null;
            AssetsFiles.Clear();
            FileName = null;
            FilePath = null;
            FileType = DetectedFileType.Unknown;
            ResetTabs();
            foreach (TabId t in Enum.GetValues(typeof(TabId)))
                TabChanged?.Invoke(t);
        }

        // path must be a real file (the Android head copies the picked SAF file into the cache first)
        public LoadOutcome Load(string path, string displayName)
        {
            LastError = null;
            if (!EnsureClassPackage())
                return LoadOutcome.Failed;

            Close();

            try
            {
                DetectedFileType type = FileTypeDetector.DetectFileType(path);
                FileType = type;
                FilePath = path;
                FileName = displayName;

                if (type == DetectedFileType.AssetsFile)
                {
                    AssetsFileInstance inst = Am.LoadAssetsFile(path, true);
                    string uVer = inst.file.Metadata.UnityVersion;
                    if (uVer == "0.0.0" && !inst.file.Metadata.TypeTreeEnabled)
                    {
                        LastError = "This file has no type tree and no Unity version. Set a Unity version (coming in a later part).";
                        return LoadOutcome.Failed;
                    }
                    Am.LoadClassDatabaseFromPackage(uVer);
                    AssetsFiles.Add(inst);
                    MarkLoaded();
                    return LoadOutcome.Loaded;
                }
                else if (type == DetectedFileType.BundleFile)
                {
                    Bundle = Am.LoadBundleFile(path, false);
                    if (AssetBundleUtil.IsBundleDataCompressed(Bundle.file))
                        return LoadOutcome.NeedsDecompress;

                    FinishBundleLoad();
                    return LoadOutcome.Loaded;
                }
                return LoadOutcome.Unsupported;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return LoadOutcome.Failed;
            }
        }

        public long GetBundleDecompressedSize()
        {
            if (Bundle == null) return 0;
            return Bundle.file.BlockAndDirInfo.BlockInfos.Sum(b => (long)b.DecompressedSize);
        }

        // Call after Load() returned NeedsDecompress.
        public bool DecompressBundle(bool toCacheFile)
        {
            if (Bundle == null) return false;
            try
            {
                AssetBundleFile bundle = Bundle.file;
                Stream bundleStream;
                if (toCacheFile)
                {
                    string tmp = Path.Combine(AppEnvironment.CacheDirectory, "decomp_" + Guid.NewGuid().ToString("N") + ".bundle");
                    bundleStream = File.Open(tmp, FileMode.Create, FileAccess.ReadWrite);
                }
                else
                {
                    bundleStream = new MemoryStream();
                }
                bundle.Unpack(new AssetsFileWriter(bundleStream));
                bundleStream.Position = 0;

                AssetBundleFile newBundle = new AssetBundleFile();
                newBundle.Read(new AssetsFileReader(bundleStream));
                bundle.Close();
                Bundle.file = newBundle;

                FinishBundleLoad();
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }
        }

        private void FinishBundleLoad()
        {
            BundleWorkspace.Reset(Bundle);
            MarkLoaded();
        }

        private void MarkLoaded()
        {
            string kind = FileType == DetectedFileType.BundleFile ? "Bundle" : "Assets file";
            SetStatus(TabId.Info, TabStatus.Ready, $"{kind} opened: {FileName}");
            SetStatus(TabId.AssetInfo, TabStatus.Idle, "Select a file inside the bundle to list its assets.");
            SetStatus(TabId.Textures, TabStatus.Idle);
            SetStatus(TabId.Import, TabStatus.Idle);
        }
    }
}
