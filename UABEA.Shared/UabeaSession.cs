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
                int texCount = Rows.Count(r => r.TypeId == TextureOps.Texture2DClassId);
                SetStatus(TabId.Textures, texCount > 0 ? TabStatus.Ready : TabStatus.Idle,
                    texCount > 0 ? $"{texCount} textures found" : "No Texture2D assets in this file.");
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

        // ---------------- Part 4: imports, edits, saving ----------------

        public bool HasPendingAssetChanges => Workspace != null && Workspace.NewAssets.Count > 0;
        public int PendingAssetChanges => Workspace?.NewAssets.Count ?? 0;
        public bool IsBundleSession => Workspace != null && Workspace.fromBundle;

        public bool HasBundleChanges =>
            BundleWorkspace.RemovedFiles.Count > 0 ||
            BundleWorkspace.Files.Any(f => f.IsModified || f.IsNew || f.Name != f.OriginalName);

        // used by TextureOps: replace an asset with already-serialized bytes
        public void ReplaceAssetData(AssetRow row, byte[] data) => ApplyReplacer(row, data);

        private void ApplyReplacer(AssetRow row, byte[] data)
        {
            AssetContainer old = row.Cont;
            AssetsReplacer replacer = AssetImportExport.CreateAssetReplacer(old, data);
            Workspace!.AddReplacer(old.FileInstance, replacer, new MemoryStream(data));
            if (Workspace.LoadedAssets.TryGetValue(old.AssetId, out AssetContainer? updated))
                row.Cont = updated;
            row.Size = data.Length;
            row.Modified = true;
            row.Removed = false;
        }

        public bool ImportRaw(AssetRow row, Stream src, out string? error)
        {
            error = null;
            try
            {
                using var ms = new MemoryStream();
                src.CopyTo(ms);
                ApplyReplacer(row, ms.ToArray());
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        public bool ImportDump(AssetRow row, Stream src, bool json, out string? error)
        {
            error = null;
            try
            {
                using var sr = new StreamReader(src);
                var importer = new AssetImportExport();
                byte[]? bytes;
                string? parseError;
                if (json)
                {
                    AssetTypeTemplateField tempField = Workspace!.GetTemplateField(row.Cont);
                    bytes = importer.ImportJsonAsset(tempField, sr, out parseError);
                }
                else
                {
                    bytes = importer.ImportTextAsset(sr, out parseError);
                }
                if (bytes == null)
                {
                    error = "Something went wrong when reading the dump file:\n" + parseError;
                    return false;
                }
                ApplyReplacer(row, bytes);
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        // Edit Data: text dump in, edited text back out
        public bool ApplyEditedText(AssetRow row, string text, out string? error)
        {
            error = null;
            try
            {
                using var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text));
                using var sr = new StreamReader(ms);
                var importer = new AssetImportExport();
                byte[]? bytes = importer.ImportTextAsset(sr, out string? parseError);
                if (bytes == null)
                {
                    error = "Problem with import:\n" + parseError;
                    return false;
                }
                ApplyReplacer(row, bytes);
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        private Dictionary<AssetsFileInstance, List<AssetsReplacer>> BuildFileReplacers()
        {
            var map = new Dictionary<AssetsFileInstance, List<AssetsReplacer>>();
            foreach (var newAsset in Workspace!.NewAssets)
            {
                string fileName = newAsset.Key.fileName;
                if (Workspace.LoadedFileLookup.TryGetValue(fileName.ToLower(), out AssetsFileInstance? file))
                {
                    if (!map.ContainsKey(file))
                        map[file] = new List<AssetsReplacer>();
                    map[file].Add(newAsset.Value);
                }
            }
            return map;
        }

        // The picker gives us a (maybe non-seekable) stream, so write to a cache file first and copy over.
        private static void WriteViaTemp(Action<Stream> write, Stream dest)
        {
            string tmp = Path.Combine(AppEnvironment.CacheDirectory, "save_" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var fs = File.Open(tmp, FileMode.Create, FileAccess.ReadWrite))
                    write(fs);
                using (var rs = File.OpenRead(tmp))
                    rs.CopyTo(dest);
            }
            finally
            {
                try { File.Delete(tmp); } catch { }
            }
        }

        // Assets file opened directly (not from a bundle): save to a new file.
        public bool SaveAssetsFileAs(Stream dest, out string? error)
        {
            error = null;
            try
            {
                if (Workspace == null || AssetsFiles.Count == 0) { error = "Nothing to save."; return false; }
                var map = BuildFileReplacers();
                AssetsFileInstance file = AssetsFiles[0];
                List<AssetsReplacer> replacers = map.TryGetValue(file, out var r) ? r : new List<AssetsReplacer>(0);
                WriteViaTemp(fs =>
                {
                    using var w = new AssetsFileWriter(fs);
                    file.file.Write(w, 0, replacers);
                }, dest);
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        // Bundle session: push edited assets back into the bundle (desktop: close InfoWindow).
        public bool ApplyToBundle(out string? error)
        {
            error = null;
            try
            {
                if (Workspace == null || !Workspace.fromBundle) { error = "Not editing a bundle."; return false; }
                var map = BuildFileReplacers();
                int count = 0;
                foreach (AssetsFileInstance file in Workspace.GetChangedFiles())
                {
                    List<AssetsReplacer> replacers = map.TryGetValue(file, out var r) ? r : new List<AssetsReplacer>(0);
                    byte[] data;
                    using (var ms = new MemoryStream())
                    using (var w = new AssetsFileWriter(ms))
                    {
                        file.file.Write(w, 0, replacers);
                        data = ms.ToArray();
                    }
                    BundleWorkspace.AddOrReplaceFile(new MemoryStream(data), Path.GetFileName(file.path), true);
                    Am.UnloadAssetsFile(file.path);
                    count++;
                }

                Workspace = null;
                Rows.Clear();
                AssetSourceName = null;
                SetStatus(TabId.AssetInfo, TabStatus.Idle, "Changes applied to the bundle. Open the file again from the Info tab to keep editing.");
                SetStatus(TabId.Textures, TabStatus.Idle, "Open assets again to see textures.");
                SetStatus(TabId.Info, TabStatus.Ready, $"{FileName}: {count} file(s) changed, not saved yet. Use \"Save bundle as\".");
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        public bool SaveBundleAs(Stream dest, out string? error)
            => SaveBundleAs(dest, AssetBundleCompressionType.None, null, out error);

        // comp = None writes an uncompressed bundle; LZ4 / LZMA repack the result.
        public bool SaveBundleAs(Stream dest, AssetBundleCompressionType comp, Action<float>? onProgress, out string? error)
        {
            error = null;
            string? tmpUncompressed = null;
            try
            {
                if (Bundle == null) { error = "No bundle open."; return false; }
                List<BundleReplacer> replacers = BundleWorkspace.GetReplacers();

                if (comp == AssetBundleCompressionType.None)
                {
                    WriteViaTemp(fs =>
                    {
                        using var w = new AssetsFileWriter(fs);
                        Bundle.file.Write(w, replacers);
                    }, dest);
                    return true;
                }

                tmpUncompressed = Path.Combine(AppEnvironment.CacheDirectory, "pre_" + Guid.NewGuid().ToString("N") + ".tmp");
                using (var fs = File.Open(tmpUncompressed, FileMode.Create, FileAccess.ReadWrite))
                using (var w = new AssetsFileWriter(fs))
                {
                    Bundle.file.Write(w, replacers);
                }

                WriteViaTemp(outFs =>
                {
                    using var rs = File.OpenRead(tmpUncompressed);
                    var packed = new AssetBundleFile();
                    packed.Read(new AssetsFileReader(rs));
                    using var w2 = new AssetsFileWriter(outFs);
                    packed.Pack(packed.Reader, w2, comp, true, new ProgressAdapter(onProgress));
                    packed.Close();
                }, dest);
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
            finally
            {
                if (tmpUncompressed != null)
                    try { File.Delete(tmpUncompressed); } catch { }
            }
        }

        public List<string> GetAssetTypeNames()
            => Rows.Select(r => r.Type).Distinct().OrderBy(t => t).ToList();

        // Info-tab file operations
        public void ImportBundleFile(string name, byte[] data)
        {
            bool serialized = FileTypeDetector.DetectFileType(new AssetsFileReader(new MemoryStream(data)), 0) == DetectedFileType.AssetsFile;
            BundleWorkspace.AddOrReplaceFile(new MemoryStream(data), name, serialized);
        }

        public void RemoveBundleFile(BundleWorkspaceItem item)
        {
            item.IsRemoved = true;
            BundleWorkspace.RemovedFiles.Add(item.OriginalName);
            BundleWorkspace.Files.Remove(item);
            BundleWorkspace.FileLookup.Remove(item.Name);
        }

        public void RenameBundleFile(BundleWorkspaceItem item, string newName)
        {
            BundleWorkspace.RenameFile(item.Name, newName);
        }

        // ---------------- Part 6: built-in plugins (TextAsset, Font) ----------------
        // The desktop loads plugin DLLs at runtime, which Android can't do, so the same
        // logic lives here and the UI offers it based on the asset type.

        public PluginKind GetPluginKind(AssetRow row)
        {
            if (row.TypeId == (int)AssetClassID.TextAsset) return PluginKind.TextAsset;
            if (row.TypeId == (int)AssetClassID.Font) return PluginKind.Font;
            if (row.TypeId == (int)AssetClassID.AudioClip) return PluginKind.AudioClip;
            if (row.TypeId == MeshOps.MeshClassId) return PluginKind.Mesh;
            if (row.TypeId == MeshOps.GameObjectClassId) return PluginKind.GameObject;
            return PluginKind.None;
        }

        public string PluginExtension(AssetRow row)
        {
            switch (GetPluginKind(row))
            {
                case PluginKind.TextAsset:
                {
                    string ucont = row.Container;
                    if (!string.IsNullOrEmpty(ucont) && Path.GetFileName(ucont) != Path.GetFileNameWithoutExtension(ucont))
                        return Path.GetExtension(ucont).TrimStart('.');
                    return "txt";
                }
                case PluginKind.Font:
                {
                    try
                    {
                        AssetTypeValueField? bf = GetByteArrayFont(row);
                        byte[]? data = bf?["m_FontData.Array"].AsByteArray;
                        if (data != null && data.Length >= 4 && IsDataOtf(data)) return "otf";
                    }
                    catch { }
                    return "ttf";
                }
                case PluginKind.AudioClip:
                    return AudioOps.ExtensionFor(this, row);
                case PluginKind.Mesh:
                case PluginKind.GameObject:
                    return "obj";
                default:
                    return "dat";
            }
        }

        private AssetTypeValueField? GetByteArrayFont(AssetRow row)
        {
            AssetContainer font = row.Cont;
            AssetTypeTemplateField fontTemp = Workspace!.GetTemplateField(font);
            AssetTypeTemplateField? fontData = fontTemp.Children.FirstOrDefault(f => f.Name == "m_FontData");
            if (fontData == null)
                return null;

            // m_FontData.Array as a raw byte array
            fontData.Children[0].ValueType = AssetValueType.ByteArray;
            return fontTemp.MakeValue(font.FileReader, font.FilePosition);
        }

        private static bool IsDataOtf(byte[] d) => d[0] == 0x4f && d[1] == 0x54 && d[2] == 0x54 && d[3] == 0x4f;

        public bool PluginExport(AssetRow row, Stream dest, out string? error)
        {
            error = null;
            try
            {
                if (GetPluginKind(row) == PluginKind.AudioClip)
                    return AudioOps.Export(this, row, dest, out error);
                if (GetPluginKind(row) == PluginKind.Mesh)
                    return MeshOps.ExportMeshObj(this, row, dest, out error);
                if (GetPluginKind(row) == PluginKind.GameObject)
                    return MeshOps.ExportGameObjectObj(this, row, dest, out error);

                byte[] data;
                switch (GetPluginKind(row))
                {
                    case PluginKind.TextAsset:
                    {
                        AssetTypeValueField? bf = Workspace!.GetBaseField(row.Cont);
                        if (bf == null) { error = "Asset failed to deserialize."; return false; }
                        data = bf["m_Script"].AsByteArray;
                        break;
                    }
                    case PluginKind.Font:
                    {
                        AssetTypeValueField? bf = GetByteArrayFont(row);
                        data = bf?["m_FontData.Array"].AsByteArray ?? Array.Empty<byte>();
                        if (data.Length == 0)
                        {
                            error = "This font does not use m_FontData. It cannot be exported as a ttf or otf.";
                            return false;
                        }
                        break;
                    }
                    default:
                        error = "No plugin for this asset type.";
                        return false;
                }
                dest.Write(data, 0, data.Length);
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        // Mesh / GameObject -> .glb with hierarchy, materials, textures and skins
        public string? LastExportNote { get; private set; }

        public bool ExportModelGlb(AssetRow row, Stream dest, out string? error)
        {
            LastExportNote = null;
            bool ok;
            string? note;
            if (row.TypeId == MeshOps.MeshClassId)
                ok = ModelGlb.ExportMesh(this, row, dest, out error, out note);
            else
                ok = ModelGlb.ExportGameObject(this, row, dest, out error, out note);
            LastExportNote = note;
            return ok;
        }

        public bool PluginImport(AssetRow row, Stream src, out string? error, string? fileName = null)
        {
            error = null;
            try
            {
                if (GetPluginKind(row) == PluginKind.AudioClip)
                    return AudioOps.Import(this, row, src, fileName, out error);
                if (GetPluginKind(row) == PluginKind.Mesh)
                    return MeshOps.ImportMeshObj(this, row, src, out error);
                if (GetPluginKind(row) == PluginKind.GameObject)
                    return MeshOps.ImportGameObjectObj(this, row, src, out error);

                using var ms = new MemoryStream();
                src.CopyTo(ms);
                byte[] data = ms.ToArray();

                byte[] saved;
                switch (GetPluginKind(row))
                {
                    case PluginKind.TextAsset:
                    {
                        AssetTypeValueField? bf = Workspace!.GetBaseField(row.Cont);
                        if (bf == null) { error = "Asset failed to deserialize."; return false; }
                        bf["m_Script"].AsByteArray = data;
                        saved = bf.WriteToByteArray();
                        break;
                    }
                    case PluginKind.Font:
                    {
                        AssetTypeValueField? bf = GetByteArrayFont(row);
                        if (bf == null) { error = "This font has no m_FontData field."; return false; }
                        bf["m_FontData.Array"].AsByteArray = data;
                        saved = bf.WriteToByteArray();
                        break;
                    }
                    default:
                        error = "No plugin for this asset type.";
                        return false;
                }
                ApplyReplacer(row, saved);
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        // ---------------- Part 8: batch import ----------------

        public static string[] BatchExtensions(BatchMode mode) => mode switch
        {
            BatchMode.Textures => new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tga", ".webp" },
            BatchMode.Raw => new[] { ".dat" },
            BatchMode.Dump => new[] { ".txt", ".json" },
            _ => new[] { "*" } // plugin files keep their own extensions (.txt, .json, .ttf, .otf ...)
        };

        private static readonly System.Text.RegularExpressions.Regex PathIdRegex =
            new System.Text.RegularExpressions.Regex(@"-(-?\d+)\.[^.]+$");

        private bool RowFitsMode(AssetRow row, BatchMode mode) => mode switch
        {
            BatchMode.Textures => row.TypeId == TextureOps.Texture2DClassId,
            BatchMode.Plugin => GetPluginKind(row) != PluginKind.None,
            _ => true
        };

        // Files exported by this app are named "<name>-<assetsfile>-<pathId>.<ext>"; match on that path ID.
        public AssetRow? MatchBatchFile(string fileName, BatchMode mode)
        {
            string ext = Path.GetExtension(fileName).ToLowerInvariant();
            string[] allowed = BatchExtensions(mode);
            if (allowed[0] != "*" && !allowed.Contains(ext))
                return null;

            var m = PathIdRegex.Match(fileName);
            if (m.Success && long.TryParse(m.Groups[1].Value, out long pathId))
            {
                var hit = Rows.FirstOrDefault(r => r.PathId == pathId && !r.Removed && RowFitsMode(r, mode));
                if (hit != null) return hit;
            }

            // fallback: file name without extension equals the asset name (only if unique)
            string stem = Path.GetFileNameWithoutExtension(fileName);
            var byName = Rows.Where(r => !r.Removed && r.Name == stem && RowFitsMode(r, mode)).Take(2).ToList();
            return byName.Count == 1 ? byName[0] : null;
        }

        public bool ImportBatchItem(BatchMode mode, AssetRow row, Stream src, string fileName, out string? error)
        {
            switch (mode)
            {
                case BatchMode.Textures: return TextureOps.ImportImage(this, row, src, out error);
                case BatchMode.Raw: return ImportRaw(row, src, out error);
                case BatchMode.Dump:
                    return ImportDump(row, src, fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase), out error);
                default: return PluginImport(row, src, out error, fileName);
            }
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

    public enum PluginKind { None, TextAsset, Font, AudioClip, Mesh, GameObject }

    public enum BatchMode { Textures, Raw, Dump, Plugin }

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
        public bool Modified { get; set; }
        public AssetContainer Cont { get; set; } = null!;
    }

    internal class ProgressAdapter : IAssetBundleCompressProgress
    {
        private readonly Action<float>? callback;
        private float last = -1;
        public ProgressAdapter(Action<float>? callback) { this.callback = callback; }
        public void SetProgress(float progress)
        {
            // throttle: the packer reports very often
            if (callback == null || progress - last < 0.01f && progress < 1f) return;
            last = progress;
            callback(progress);
        }
    }
}
