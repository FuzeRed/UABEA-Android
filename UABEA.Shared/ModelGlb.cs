using AssetsTools.NET;
using AssetsTools.NET.Extra;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace UABEAvalonia
{
    // GLB (binary glTF 2.0) export of a Mesh or a whole GameObject hierarchy:
    // nodes with transforms, meshes, materials (+ embedded textures), and skinned meshes with bones.
    // Unity is left-handed, glTF right-handed: X is negated (same convention as AssetStudio's FBX export).
    public static class ModelGlb
    {
        private class Builder
        {
            public readonly MemoryStream Bin = new();
            public readonly List<object> BufferViews = new(), Accessors = new(), Meshes = new(), Nodes = new(),
                Materials = new(), Textures = new(), Images = new(), Skins = new();
            public readonly Dictionary<string, int> MaterialCache = new();
            public readonly Dictionary<long, int> TextureCache = new();   // texture asset path ID -> glTF texture index
            public readonly Dictionary<string, int> MeshCache = new();
            public readonly List<string> Notes = new();

            public int AddView(byte[] data, int? target)
            {
                while (Bin.Length % 4 != 0) Bin.WriteByte(0);
                long off = Bin.Length;
                Bin.Write(data, 0, data.Length);
                var v = new Dictionary<string, object> { ["buffer"] = 0, ["byteOffset"] = off, ["byteLength"] = data.Length };
                if (target != null) v["target"] = target.Value;
                BufferViews.Add(v);
                return BufferViews.Count - 1;
            }

            public int AddAccessor(int view, int componentType, int count, string type, float[]? min = null, float[]? max = null)
            {
                var a = new Dictionary<string, object>
                {
                    ["bufferView"] = view, ["componentType"] = componentType, ["count"] = count, ["type"] = type
                };
                if (min != null) a["min"] = min;
                if (max != null) a["max"] = max;
                Accessors.Add(a);
                return Accessors.Count - 1;
            }
        }

        private static byte[] FloatBytes(IEnumerable<float> values)
        {
            var ms = new MemoryStream();
            foreach (float f in values) ms.Write(BitConverter.GetBytes(f), 0, 4);
            return ms.ToArray();
        }

        // ---------------- materials / textures ----------------

        private static int AddTexture(Builder b, UabeaSession s, AssetRow texRow)
        {
            if (b.TextureCache.TryGetValue(texRow.PathId, out int cached)) return cached;
            using Image<Rgba32>? img = TextureOps.Decode(s, texRow, out _, out string? err);
            if (img == null)
            {
                b.Notes.Add($"Texture {texRow.Name} skipped: {err}");
                b.TextureCache[texRow.PathId] = -1;
                return -1;
            }
            using var ms = new MemoryStream();
            img.SaveAsPng(ms);
            int view = b.AddView(ms.ToArray(), null);
            b.Images.Add(new Dictionary<string, object> { ["bufferView"] = view, ["mimeType"] = "image/png", ["name"] = texRow.Name });
            b.Textures.Add(new Dictionary<string, object> { ["source"] = b.Images.Count - 1, ["sampler"] = 0 });
            int idx = b.Textures.Count - 1;
            b.TextureCache[texRow.PathId] = idx;
            return idx;
        }

        private static int AddMaterial(Builder b, UabeaSession s, AssetRow matRow)
        {
            string key = matRow.PathId.ToString();
            if (b.MaterialCache.TryGetValue(key, out int cached)) return cached;

            var colors = new Dictionary<string, float[]>();
            var floats = new Dictionary<string, float>();
            var texPaths = new Dictionary<string, AssetRow>();

            AssetTypeValueField? mf = s.Workspace!.GetBaseField(matRow.Cont);
            if (mf != null)
            {
                var props = mf["m_SavedProperties"];
                foreach (var c in props["m_Colors.Array"].Children)
                {
                    string name = c["first"].AsString;
                    var v = c["second"];
                    colors[name] = new[] { v["r"].AsFloat, v["g"].AsFloat, v["b"].AsFloat, v["a"].AsFloat };
                }
                foreach (var f in props["m_Floats.Array"].Children)
                    floats[f["first"].AsString] = f["second"].AsFloat;
                foreach (var t in props["m_TexEnvs.Array"].Children)
                {
                    AssetRow? tr = MeshOps.ResolveRow(s, matRow.Cont, t["second.m_Texture"]);
                    if (tr != null && tr.TypeId == TextureOps.Texture2DClassId)
                        texPaths[t["first"].AsString] = tr;
                }
            }

            float[] baseColor = colors.TryGetValue("_Color", out var bc) ? bc
                              : colors.TryGetValue("_BaseColor", out var bc2) ? bc2 : new[] { 1f, 1f, 1f, 1f };
            var pbr = new Dictionary<string, object>
            {
                ["baseColorFactor"] = baseColor,
                ["metallicFactor"] = floats.TryGetValue("_Metallic", out float met) ? Math.Clamp(met, 0f, 1f) : 0f,
                ["roughnessFactor"] = floats.TryGetValue("_Glossiness", out float gloss) ? Math.Clamp(1f - gloss, 0f, 1f)
                                      : floats.TryGetValue("_Smoothness", out float smooth) ? Math.Clamp(1f - smooth, 0f, 1f) : 1f
            };

            string? mainKey = new[] { "_MainTex", "_BaseMap", "_BaseColorMap", "_Diffuse" }.FirstOrDefault(texPaths.ContainsKey);
            if (mainKey != null)
            {
                int ti = AddTexture(b, s, texPaths[mainKey]);
                if (ti >= 0) pbr["baseColorTexture"] = new Dictionary<string, object> { ["index"] = ti };
            }

            var mat = new Dictionary<string, object>
            {
                ["name"] = matRow.Name,
                ["pbrMetallicRoughness"] = pbr,
                ["doubleSided"] = true
            };

            string? normalKey = new[] { "_BumpMap", "_NormalMap", "_NormalTex" }.FirstOrDefault(texPaths.ContainsKey);
            if (normalKey != null)
            {
                int ni = AddTexture(b, s, texPaths[normalKey]);
                if (ni >= 0) mat["normalTexture"] = new Dictionary<string, object> { ["index"] = ni };
            }
            if (colors.TryGetValue("_EmissionColor", out var em) && (em[0] > 0 || em[1] > 0 || em[2] > 0))
                mat["emissiveFactor"] = new[] { Math.Min(em[0], 1f), Math.Min(em[1], 1f), Math.Min(em[2], 1f) };

            if (floats.TryGetValue("_Mode", out float mode))
            {
                if (mode == 1f) { mat["alphaMode"] = "MASK"; mat["alphaCutoff"] = floats.TryGetValue("_Cutoff", out float co) ? co : 0.5f; }
                else if (mode >= 2f) mat["alphaMode"] = "BLEND";
            }

            b.Materials.Add(mat);
            int idx = b.Materials.Count - 1;
            b.MaterialCache[key] = idx;
            return idx;
        }

        // ---------------- meshes ----------------

        private static int AddMesh(Builder b, MeshData m, string cacheKey, List<int> subMaterial, bool withSkin)
        {
            if (b.MeshCache.TryGetValue(cacheKey, out int cached)) return cached;

            int n = m.VertexCount;
            var pos = new float[n * 3];
            float[] min = { float.MaxValue, float.MaxValue, float.MaxValue }, max = { float.MinValue, float.MinValue, float.MinValue };
            for (int i = 0; i < n; i++)
            {
                float x = -m.P[i * 3], y = m.P[i * 3 + 1], z = m.P[i * 3 + 2];
                if (float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(z)) x = y = z = 0;
                pos[i * 3] = x; pos[i * 3 + 1] = y; pos[i * 3 + 2] = z;
                min[0] = Math.Min(min[0], x); min[1] = Math.Min(min[1], y); min[2] = Math.Min(min[2], z);
                max[0] = Math.Max(max[0], x); max[1] = Math.Max(max[1], y); max[2] = Math.Max(max[2], z);
            }
            var attrs = new Dictionary<string, object>
            {
                ["POSITION"] = b.AddAccessor(b.AddView(FloatBytes(pos), 34962), 5126, n, "VEC3", min, max)
            };

            if (m.N != null)
            {
                var nrm = new float[n * 3];
                for (int i = 0; i < n; i++) { nrm[i * 3] = -m.N[i * 3]; nrm[i * 3 + 1] = m.N[i * 3 + 1]; nrm[i * 3 + 2] = m.N[i * 3 + 2]; }
                attrs["NORMAL"] = b.AddAccessor(b.AddView(FloatBytes(nrm), 34962), 5126, n, "VEC3");
            }
            if (m.UV != null)
            {
                var uv = new float[n * 2];
                for (int i = 0; i < n; i++) { uv[i * 2] = m.UV[i * 2]; uv[i * 2 + 1] = 1f - m.UV[i * 2 + 1]; } // glTF UV origin is top-left
                attrs["TEXCOORD_0"] = b.AddAccessor(b.AddView(FloatBytes(uv), 34962), 5126, n, "VEC2");
            }
            if (withSkin && m.W != null && m.J != null)
            {
                var joints = new MemoryStream();
                var weights = new float[n * 4];
                for (int i = 0; i < n; i++)
                {
                    float sum = m.W[i * 4] + m.W[i * 4 + 1] + m.W[i * 4 + 2] + m.W[i * 4 + 3];
                    for (int k = 0; k < 4; k++)
                    {
                        joints.Write(BitConverter.GetBytes((ushort)Math.Max(0, m.J[i * 4 + k])), 0, 2);
                        weights[i * 4 + k] = sum > 0 ? m.W[i * 4 + k] / sum : (k == 0 ? 1f : 0f);
                    }
                }
                attrs["JOINTS_0"] = b.AddAccessor(b.AddView(joints.ToArray(), 34962), 5123, n, "VEC4");
                attrs["WEIGHTS_0"] = b.AddAccessor(b.AddView(FloatBytes(weights), 34962), 5126, n, "VEC4");
            }

            var prims = new List<object>();
            for (int si = 0; si < m.Subs.Count; si++)
            {
                int[] t = m.Subs[si];
                if (t.Length < 3) continue;
                var idxBytes = new MemoryStream();
                bool big = n > 65535;
                for (int i = 0; i + 2 < t.Length; i += 3)
                {
                    foreach (int v in new[] { t[i], t[i + 2], t[i + 1] }) // reversed winding for the X flip
                    {
                        if (big) idxBytes.Write(BitConverter.GetBytes((uint)v), 0, 4);
                        else idxBytes.Write(BitConverter.GetBytes((ushort)v), 0, 2);
                    }
                }
                int acc = b.AddAccessor(b.AddView(idxBytes.ToArray(), 34963), big ? 5125 : 5123, t.Length, "SCALAR");
                var prim = new Dictionary<string, object> { ["attributes"] = attrs, ["indices"] = acc, ["mode"] = 4 };
                int mi = si < subMaterial.Count ? subMaterial[si] : -1;
                if (mi >= 0) prim["material"] = mi;
                prims.Add(prim);
            }
            if (prims.Count == 0) return -1;

            b.Meshes.Add(new Dictionary<string, object> { ["name"] = m.Name, ["primitives"] = prims });
            int idx = b.Meshes.Count - 1;
            b.MeshCache[cacheKey] = idx;
            return idx;
        }

        // ---------------- node tree ----------------

        private class RendererInfo
        {
            public AssetRow? MeshRow;
            public AssetRow? RendererRow;
            public bool Skinned;
        }

        private static RendererInfo? FindRenderer(UabeaSession s, AssetRow go, AssetTypeValueField gf)
        {
            var info = new RendererInfo();
            AssetRow? filterMesh = null;
            foreach (AssetRow c in MeshOps.ComponentsOf(s, go, gf))
            {
                AssetTypeValueField? cf = s.Workspace!.GetBaseField(c.Cont);
                if (cf == null) continue;
                if (c.TypeId == MeshOps.MeshFilterClassId)
                    filterMesh = MeshOps.ResolveRow(s, c.Cont, cf["m_Mesh"]);
                else if (c.TypeId == MeshOps.SkinnedMeshRendererClassId)
                {
                    info.RendererRow = c; info.Skinned = true;
                    info.MeshRow = MeshOps.ResolveRow(s, c.Cont, cf["m_Mesh"]);
                }
                else if (c.TypeId == 23) info.RendererRow = c; // MeshRenderer
            }
            if (!info.Skinned) info.MeshRow = filterMesh;
            return info.MeshRow != null && info.MeshRow.TypeId == MeshOps.MeshClassId ? info : null;
        }

        private static List<int> SubMaterials(Builder b, UabeaSession s, RendererInfo ri, MeshData m, out int firstSub)
        {
            firstSub = 0;
            var subset = new HashSet<int>();
            var mats = new List<AssetRow?>();

            if (ri.RendererRow != null)
            {
                AssetTypeValueField? rf = s.Workspace!.GetBaseField(ri.RendererRow.Cont);
                if (rf != null)
                {
                    var sbi = rf["m_StaticBatchInfo"];
                    if (!sbi.IsDummy && sbi["subMeshCount"].AsInt > 0)
                    {
                        firstSub = sbi["firstSubMesh"].AsInt;
                        for (int i = firstSub; i < firstSub + sbi["subMeshCount"].AsInt; i++) subset.Add(i);
                    }
                    else if (!rf["m_SubsetIndices.Array"].IsDummy && rf["m_SubsetIndices.Array"].Children.Count > 0)
                    {
                        var list = rf["m_SubsetIndices.Array"].Children.Select(c => (int)c.AsUInt).ToList();
                        firstSub = list.Min();
                        foreach (int i in list) subset.Add(i);
                    }

                    foreach (var mp in rf["m_Materials.Array"].Children)
                        mats.Add(MeshOps.ResolveRow(s, ri.RendererRow.Cont, mp));
                }
            }

            var result = new List<int>();
            for (int i = 0; i < m.Subs.Count; i++)
            {
                if (subset.Count > 0 && !subset.Contains(i)) { result.Add(-2); continue; }
                int mi = i - firstSub;
                AssetRow? mr = mi >= 0 && mi < mats.Count ? mats[mi] : null;
                if (mr != null && mr.TypeId == 21) result.Add(AddMaterial(b, s, mr)); // Material
                else result.Add(-1);
            }
            return result;
        }

        private static bool Build(UabeaSession s, List<AssetRow> gos, Builder b, out string? error)
        {
            error = null;
            var nodeOf = new Dictionary<AssetRow, int>();
            var transformOfGo = new Dictionary<AssetRow, AssetRow>();
            for (int i = 0; i < gos.Count; i++) nodeOf[gos[i]] = i;

            // pass 1: nodes with transforms
            var nodeDicts = new List<Dictionary<string, object>>();
            foreach (AssetRow go in gos)
            {
                var node = new Dictionary<string, object> { ["name"] = go.Name };
                AssetTypeValueField? gf = s.Workspace!.GetBaseField(go.Cont);
                AssetRow? tr = gf == null ? null : MeshOps.TransformOf(s, go, gf);
                if (tr != null)
                {
                    transformOfGo[go] = tr;
                    AssetTypeValueField? tf = s.Workspace.GetBaseField(tr.Cont);
                    if (tf != null)
                    {
                        node["translation"] = new[] { -tf["m_LocalPosition.x"].AsFloat, tf["m_LocalPosition.y"].AsFloat, tf["m_LocalPosition.z"].AsFloat };
                        node["rotation"] = new[] { tf["m_LocalRotation.x"].AsFloat, -tf["m_LocalRotation.y"].AsFloat, -tf["m_LocalRotation.z"].AsFloat, tf["m_LocalRotation.w"].AsFloat };
                        node["scale"] = new[] { tf["m_LocalScale.x"].AsFloat, tf["m_LocalScale.y"].AsFloat, tf["m_LocalScale.z"].AsFloat };

                        var kids = new List<int>();
                        foreach (var child in tf["m_Children.Array"].Children)
                        {
                            AssetRow? ct = MeshOps.ResolveRow(s, tr.Cont, child);
                            AssetTypeValueField? ctf = ct == null ? null : s.Workspace.GetBaseField(ct.Cont);
                            AssetRow? cgo = ct == null || ctf == null ? null : MeshOps.ResolveRow(s, ct.Cont, ctf["m_GameObject"]);
                            if (cgo != null && nodeOf.TryGetValue(cgo, out int ci)) kids.Add(ci);
                        }
                        if (kids.Count > 0) node["children"] = kids;
                    }
                }
                nodeDicts.Add(node);
            }

            // transform row -> node index (for bones)
            var nodeOfTransform = new Dictionary<long, int>();
            foreach (var kv in transformOfGo) nodeOfTransform[kv.Value.PathId] = nodeOf[kv.Key];

            // pass 2: meshes and skins
            string? firstMeshError = null;
            for (int gi = 0; gi < gos.Count; gi++)
            {
                AssetRow go = gos[gi];
                AssetTypeValueField? gf = s.Workspace!.GetBaseField(go.Cont);
                if (gf == null) continue;
                RendererInfo? ri = FindRenderer(s, go, gf);
                if (ri == null) continue;

                MeshData? m = MeshOps.Decode(s, ri.MeshRow!.Cont, out string? err);
                if (m == null) { firstMeshError ??= $"{go.Name}: {err}"; continue; }

                List<int> subMat = SubMaterials(b, s, ri, m, out int firstSub);
                // submeshes outside this renderer's subset are dropped
                var trimmed = new MeshData
                {
                    Name = m.Name, VertexCount = m.VertexCount, P = m.P, N = m.N, UV = m.UV, W = m.W, J = m.J, BindPoses = m.BindPoses, HadSkin = m.HadSkin
                };
                var trimmedMat = new List<int>();
                for (int i = 0; i < m.Subs.Count; i++)
                    if (subMat[i] != -2) { trimmed.Subs.Add(m.Subs[i]); trimmedMat.Add(subMat[i]); }

                // skin
                int skinIndex = -1;
                bool wantSkin = ri.Skinned && m.W != null && m.J != null && m.BindPoses != null;
                if (wantSkin)
                {
                    AssetTypeValueField? rf = s.Workspace.GetBaseField(ri.RendererRow!.Cont);
                    var joints = new List<int>();
                    bool ok = rf != null;
                    if (rf != null)
                        foreach (var bone in rf["m_Bones.Array"].Children)
                        {
                            AssetRow? br = MeshOps.ResolveRow(s, ri.RendererRow.Cont, bone);
                            if (br != null && nodeOfTransform.TryGetValue(br.PathId, out int jn)) joints.Add(jn);
                            else { ok = false; break; }
                        }
                    int boneCount = m.BindPoses!.Length / 16;
                    if (ok && joints.Count == boneCount && boneCount > 0)
                    {
                        var ibm = new float[boneCount * 16];
                        for (int bi = 0; bi < boneCount; bi++)
                            for (int k = 0; k < 16; k++)
                            {
                                int row = k % 4, col = k / 4;
                                float v = m.BindPoses[bi * 16 + k];
                                ibm[bi * 16 + k] = (row == 0) != (col == 0) ? -v : v; // F * M * F with F = diag(-1,1,1,1)
                            }
                        int acc = b.AddAccessor(b.AddView(FloatBytes(ibm), null), 5126, boneCount, "MAT4");
                        b.Skins.Add(new Dictionary<string, object> { ["inverseBindMatrices"] = acc, ["joints"] = joints, ["name"] = go.Name });
                        skinIndex = b.Skins.Count - 1;
                    }
                    else
                    {
                        b.Notes.Add($"{go.Name}: bones are outside the exported hierarchy, exported without skinning. Export the root of the character instead.");
                        wantSkin = false;
                    }
                }

                string key = $"{ri.MeshRow.PathId}|{string.Join(",", trimmedMat)}|{(skinIndex >= 0 ? "s" : "n")}";
                int mesh = AddMesh(b, trimmed, key, trimmedMat, skinIndex >= 0);
                if (mesh >= 0)
                {
                    nodeDicts[gi]["mesh"] = mesh;
                    if (skinIndex >= 0) nodeDicts[gi]["skin"] = skinIndex;
                }
            }

            foreach (var nd in nodeDicts) b.Nodes.Add(nd);

            if (b.Meshes.Count == 0)
            {
                error = firstMeshError ?? "No meshes found on this GameObject or its children.";
                return false;
            }
            if (firstMeshError != null) b.Notes.Add("Some meshes were skipped. First error: " + firstMeshError);
            return true;
        }

        // ---------------- GLB writer ----------------

        private static void WriteGlb(Builder b, List<int> rootNodes, Stream dest)
        {
            var scene = new Dictionary<string, object> { ["nodes"] = rootNodes };
            var root = new Dictionary<string, object>
            {
                ["asset"] = new Dictionary<string, object> { ["version"] = "2.0", ["generator"] = "UABEA Android" },
                ["scene"] = 0,
                ["scenes"] = new List<object> { scene },
                ["nodes"] = b.Nodes,
                ["meshes"] = b.Meshes,
                ["accessors"] = b.Accessors,
                ["bufferViews"] = b.BufferViews,
                ["buffers"] = new List<object> { new Dictionary<string, object> { ["byteLength"] = (b.Bin.Length + 3) & ~3L } }
            };
            if (b.Materials.Count > 0) root["materials"] = b.Materials;
            if (b.Textures.Count > 0)
            {
                root["textures"] = b.Textures;
                root["images"] = b.Images;
                root["samplers"] = new List<object> { new Dictionary<string, object> { ["magFilter"] = 9729, ["minFilter"] = 9987, ["wrapS"] = 10497, ["wrapT"] = 10497 } };
            }
            if (b.Skins.Count > 0) root["skins"] = b.Skins;

            byte[] json = JsonSerializer.SerializeToUtf8Bytes(root);
            int jsonPad = (4 - json.Length % 4) % 4;
            byte[] bin = b.Bin.ToArray();
            int binPad = (4 - bin.Length % 4) % 4;

            int total = 12 + 8 + json.Length + jsonPad + 8 + bin.Length + binPad;
            using var w = new BinaryWriter(dest, Encoding.UTF8, leaveOpen: true);
            w.Write(0x46546C67u); w.Write(2u); w.Write((uint)total);
            w.Write((uint)(json.Length + jsonPad)); w.Write(0x4E4F534Au); w.Write(json);
            for (int i = 0; i < jsonPad; i++) w.Write((byte)0x20);
            w.Write((uint)(bin.Length + binPad)); w.Write(0x004E4942u); w.Write(bin);
            for (int i = 0; i < binPad; i++) w.Write((byte)0);
            w.Flush();
        }

        // ---------------- entry points ----------------

        public static bool ExportGameObject(UabeaSession s, AssetRow goRow, Stream dest, out string? error, out string? note)
        {
            error = null; note = null;
            try
            {
                var gos = new List<AssetRow>();
                MeshOps.CollectHierarchy(s, goRow, gos, 0);
                var b = new Builder();
                if (!Build(s, gos, b, out error)) return false;
                WriteGlb(b, new List<int> { 0 }, dest); // gos[0] is the selected root
                note = b.Notes.Count > 0 ? string.Join("\n", b.Notes.Take(5)) : null;
                return true;
            }
            catch (Exception ex) { error = "GLB export failed: " + ex.Message; return false; }
        }

        public static bool ExportMesh(UabeaSession s, AssetRow meshRow, Stream dest, out string? error, out string? note)
        {
            error = null; note = null;
            try
            {
                MeshData? m = MeshOps.Decode(s, meshRow.Cont, out error);
                if (m == null) return false;
                var b = new Builder();
                int mesh = AddMesh(b, m, "m" + meshRow.PathId, new List<int>(), false);
                if (mesh < 0) { error = "Mesh has no triangles."; return false; }
                b.Nodes.Add(new Dictionary<string, object> { ["name"] = m.Name, ["mesh"] = mesh });
                WriteGlb(b, new List<int> { 0 }, dest);
                return true;
            }
            catch (Exception ex) { error = "GLB export failed: " + ex.Message; return false; }
        }
    }
}
