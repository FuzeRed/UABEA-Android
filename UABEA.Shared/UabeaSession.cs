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

        // Asset Info tab state
        public AssetWorkspace? Workspace { get; private set; }
        public List<AssetRow> Rows { get; } = new List<AssetRow>();
        public string? AssetSourceName { get; private set; }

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
            Workspace = null;
            Rows.Clear();
            AssetSourceName = null;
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
                    if (!BuildWorkspace(new List<AssetsFileInstance> { inst }, false, displayName))
                        return LoadOutcome.Failed;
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

        // Desktop "Info" button on a bundle item: open that item as an assets file.
        public bool OpenBundleItem(BundleWorkspaceItem item)
        {
            LastError = null;
            if (Bundle == null) return false;
            try
            {
                Stream assetStream = item.Stream;
                DetectedFileType ft = FileTypeDetector.DetectFileType(new AssetsFileReader(assetStream), 0);
                assetStream.Position = 0;
                if (ft != DetectedFileType.AssetsFile)
                {
                    LastError = item.IsSerialized
                        ? "This doesn't look like a valid assets file (maybe corrupted or too new)."
                        : "This isn't an assets file. Use Export to save non-assets files.";
                    return false;
                }

                string memPath = Path.Combine(Bundle.path, item.Name);
                AssetsFileInstance inst = Am.LoadAssetsFile(assetStream, memPath, true);
                if (inst.parentBundle == null)
                    inst.parentBundle = Bundle;

                string uVer = inst.file.Metadata.UnityVersion;
                if (uVer == "0.0.0" && inst.parentBundle != null)
                    uVer = inst.parentBundle.file.Header.EngineVersion;
                if (uVer == "0.0.0" && !inst.file.Metadata.TypeTreeEnabled)
                {
                    LastError = "No type tree and no Unity version known for this file.";
                    return false;
                }
                Am.LoadClassDatabaseFromPackage(uVer);

                return BuildWorkspace(new List<AssetsFileInstance> { inst }, true, item.Name);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }
        }

        private bool BuildWorkspace(List<AssetsFileInstance> files, bool fromBundle, string sourceName)
        {
            try
            {
                var ws = new AssetWorkspace(Am, fromBundle);
                foreach (var f in files)
                    ws.LoadAssetsFile(f, true);

                SetupContainers(ws);
                ws.GenerateAssetsFileLookup();

                Rows.Clear();
                foreach (AssetContainer cont in ws.LoadedAssets.Values)
                    Rows.Add(MakeRow(ws, cont));

                Workspace = ws;
                AssetSourceName = sourceName;
                SetStatus(TabId.AssetInfo, TabStatus.Ready, $"{sourceName}: {Rows.Count} assets loaded");
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                SetStatus(TabId.AssetInfo, TabStatus.Error, "Failed to load assets: " + ex.Message);
                return false;
            }
        }

        private void SetupContainers(AssetWorkspace ws)
        {
            if (ws.LoadedFiles.Count == 0) return;
            try
            {
                UnityContainer ucont = new UnityContainer();
                foreach (AssetsFileInstance file in ws.LoadedFiles)
                {
                    if (UnityContainer.TryGetBundleContainerBaseField(ws, file, out var actualFile, out var baseField))
                        ucont.FromAssetBundle(Am, actualFile, baseField);
                    else if (UnityContainer.TryGetRsrcManContainerBaseField(ws, file, out actualFile, out baseField))
                        ucont.FromResourceManager(Am, actualFile, baseField);
                }
                foreach (var asset in ws.LoadedAssets)
                {
                    AssetPPtr pptr = new AssetPPtr(asset.Key.fileName, 0, asset.Key.pathID);
                    string? path = ucont.GetContainerPath(pptr);
                    if (path != null)
                        asset.Value.Container = path;
                }
            }
            catch
            {
                // container names are a nicety; the asset list still works without them
            }
        }

        private AssetRow MakeRow(AssetWorkspace ws, AssetContainer cont)
        {
            AssetNameUtils.GetDisplayNameFast(ws, cont, true, out string name, out string type);
            if (name.Length > 100) name = name[..100];
            if (type.Length > 100) type = type[..100];
            return new AssetRow
            {
                Name = name,
                Container = cont.Container ?? "",
                Type = type,
                TypeId = cont.ClassId,
                FileId = ws.LoadedFiles.IndexOf(cont.FileInstance),
                PathId = cont.PathId,
                Size = (int)cont.Size,
                Cont = cont
            };
        }

        public string SuggestedFileName(AssetRow row, string ext)
        {
            AssetNameUtils.GetDisplayNameFast(Workspace!, row.Cont, false, out string name, out string _);
            name = PathUtils.ReplaceInvalidPathChars(name);
            return $"{name}-{Path.GetFileName(row.Cont.FileInstance.path)}-{row.PathId}.{ext}";
        }

        public void ExportRaw(AssetRow row, Stream dest)
        {
            AssetContainer c = row.Cont;
            Stream src = c.FileReader!.BaseStream;
            src.Position = c.FilePosition;
            byte[] buf = new byte[81920];
            long left = c.Size;
            while (left > 0)
            {
                int n = src.Read(buf, 0, (int)Math.Min(left, buf.Length));
                if (n <= 0) break;
                dest.Write(buf, 0, n);
                left -= n;
            }
        }

        public void ExportDump(AssetRow row, Stream dest, bool json)
        {
            using var sw = new StreamWriter(dest, new System.Text.UTF8Encoding(false), 4096, leaveOpen: true);
            AssetTypeValueField? bf = Workspace!.GetBaseField(row.Cont);
            if (bf == null)
            {
                sw.WriteLine("Asset failed to deserialize.");
                return;
            }
            var dumper = new AssetImportExport();
            if (json) dumper.DumpJsonAsset(sw, bf);
            else dumper.DumpTextAsset(sw, bf);
        }

        public string DumpToString(AssetRow row)
        {
            using var ms = new MemoryStream();
            ExportDump(row, ms, false);
            return System.Text.Encoding.UTF8.GetString(ms.ToArray());
        }

        public void RemoveAsset(AssetRow row)
        {
            Workspace!.AddReplacer(row.Cont.FileInstance, new AssetsRemover(row.PathId));
            row.Removed = true;
        }

        private void MarkLoaded()
        {
            string kind = FileType == DetectedFileType.BundleFile ? "Bundle" : "Assets file";
            SetStatus(TabId.Info, TabStatus.Ready, $"{kind} opened: {FileName}");
            if (FileType == DetectedFileType.BundleFile)
                SetStatus(TabId.AssetInfo, TabStatus.Idle, "Pick a file in the Info tab and tap \"Open assets\".");
            SetStatus(TabId.Textures, TabStatus.Idle);
            SetStatus(TabId.Import, TabStatus.Idle);
        }
    }

    public class AssetRow
    {
        public string Name { get; set; } = "";
        public string Container { get; set; } = "";
        public string Type { get; set; } = "";
        public int TypeId { get; set; }
        public int FileId { get; set; }
        public long PathId { get; set; }
        public int Size { get; set; }
        public bool Removed { get; set; }
        public AssetContainer Cont { get; set; } = null!;
    }
}
