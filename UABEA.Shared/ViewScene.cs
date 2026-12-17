using AssetsTools.NET;
using AssetsTools.NET.Extra;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace UABEAvalonia
{
    public class VNode
    {
        public string Name = "";
        public int Parent = -1;
        public Vector3 T = Vector3.Zero, S = Vector3.One;
        public Quaternion Q = Quaternion.Identity;
        public string PathExclRoot = "";   // path relative to the root node, e.g. "Hips/Spine"
        public string PathInclRoot = "";
    }

    public class VMaterial
    {
        public Vector3 Color = new(0.8f, 0.8f, 0.8f);
        public int TexW, TexH;
        public int[]? Tex;        // 0xAARRGGBB
        public bool Cutout;
    }

    public class VMesh
    {
        public MeshData Data = null!;
        public int Node;
        public int[]? Joints;               // node index per bone (skinned only)
        public Matrix4x4[]? Bind;           // per-bone bind pose in System.Numerics (row-vector) form
        public int[] SubMat = Array.Empty<int>();   // material per submesh (-1 default, -2 skip)
        public int VertexOffset;            // into the scene-wide vertex arrays
    }

    public struct Tri { public int A, B, C, Mat; }

    // A posed, drawable copy of a Mesh or GameObject hierarchy, evaluated entirely on the CPU.
    public class ViewScene
    {
        public List<VNode> Nodes = new();
        public List<VMesh> Meshes = new();
        public List<VMaterial> Materials = new();
        public Tri[] Tris = Array.Empty<Tri>();
        public int TotalVerts;
        public float[] U = Array.Empty<float>(), V = Array.Empty<float>();
        public Vector3 Center;
        public float Radius = 1f;
        public string Title = "";
        public List<string> Notes = new();
        private readonly Dictionary<uint, int> hashToNode = new();
        private readonly Dictionary<string, int> pathToNode = new();

        // ---------------- loading ----------------

        public static ViewScene? Load(UabeaSession s, AssetRow row, out string? error)
        {
            error = null;
            try
            {
                var sc = new ViewScene { Title = row.Name };
                var matCache = new Dictionary<long, int>();

                if (row.TypeId == MeshOps.MeshClassId)
                {
                    MeshData? m = MeshOps.Decode(s, row.Cont, out error);
                    if (m == null) return null;
                    sc.Nodes.Add(new VNode { Name = m.Name });
                    sc.Meshes.Add(new VMesh { Data = m, Node = 0, SubMat = Enumerable.Repeat(-1, m.Subs.Count).ToArray() });
                }
                else
                {
                    var gos = new List<AssetRow>();
                    MeshOps.CollectHierarchy(s, row, gos, 0);
                    var nodeOf = new Dictionary<AssetRow, int>();
                    for (int i = 0; i < gos.Count; i++) nodeOf[gos[i]] = i;

                    var nodeOfTransform = new Dictionary<long, int>();
                    foreach (AssetRow go in gos)
                    {
                        var node = new VNode { Name = go.Name };
                        AssetTypeValueField? gf = s.Workspace!.GetBaseField(go.Cont);
                        AssetRow? tr = gf == null ? null : MeshOps.TransformOf(s, go, gf);
                        if (tr != null)
                        {
                            nodeOfTransform[tr.PathId] = sc.Nodes.Count;
                            AssetTypeValueField? tf = s.Workspace.GetBaseField(tr.Cont);
                            if (tf != null)
                            {
                                node.T = new Vector3(tf["m_LocalPosition.x"].AsFloat, tf["m_LocalPosition.y"].AsFloat, tf["m_LocalPosition.z"].AsFloat);
                                node.Q = new Quaternion(tf["m_LocalRotation.x"].AsFloat, tf["m_LocalRotation.y"].AsFloat, tf["m_LocalRotation.z"].AsFloat, tf["m_LocalRotation.w"].AsFloat);
                                node.S = new Vector3(tf["m_LocalScale.x"].AsFloat, tf["m_LocalScale.y"].AsFloat, tf["m_LocalScale.z"].AsFloat);
                            }
                        }
                        sc.Nodes.Add(node);
                    }

                    // parents (nodes are in pre-order, so a parent always comes before its children)
                    for (int i = 0; i < gos.Count; i++)
                    {
                        AssetTypeValueField? gf = s.Workspace!.GetBaseField(gos[i].Cont);
                        AssetRow? tr = gf == null ? null : MeshOps.TransformOf(s, gos[i], gf);
                        AssetTypeValueField? tf = tr == null ? null : s.Workspace.GetBaseField(tr.Cont);
                        if (tr == null || tf == null) continue;
                        foreach (var child in tf["m_Children.Array"].Children)
                        {
                            AssetRow? ct = MeshOps.ResolveRow(s, tr.Cont, child);
                            AssetTypeValueField? ctf = ct == null ? null : s.Workspace.GetBaseField(ct.Cont);
                            AssetRow? cgo = ct == null || ctf == null ? null : MeshOps.ResolveRow(s, ct.Cont, ctf["m_GameObject"]);
                            if (cgo != null && nodeOf.TryGetValue(cgo, out int ci)) sc.Nodes[ci].Parent = i;
                        }
                    }

                    // meshes
                    string? firstError = null;
                    for (int gi = 0; gi < gos.Count; gi++)
                    {
                        AssetRow go = gos[gi];
                        AssetTypeValueField? gf = s.Workspace!.GetBaseField(go.Cont);
                        if (gf == null) continue;

                        AssetRow? filterMesh = null, rendererRow = null, skinnedMesh = null;
                        bool skinned = false;
                        foreach (AssetRow c in MeshOps.ComponentsOf(s, go, gf))
                        {
                            AssetTypeValueField? cf = s.Workspace.GetBaseField(c.Cont);
                            if (cf == null) continue;
                            if (c.TypeId == MeshOps.MeshFilterClassId) filterMesh = MeshOps.ResolveRow(s, c.Cont, cf["m_Mesh"]);
                            else if (c.TypeId == MeshOps.SkinnedMeshRendererClassId)
                            {
                                rendererRow = c; skinned = true;
                                skinnedMesh = MeshOps.ResolveRow(s, c.Cont, cf["m_Mesh"]);
                            }
                            else if (c.TypeId == 23) rendererRow = c;
                        }
                        AssetRow? meshRow = skinned ? skinnedMesh : filterMesh;
                        if (meshRow == null || meshRow.TypeId != MeshOps.MeshClassId) continue;

                        MeshData? m = MeshOps.Decode(s, meshRow.Cont, out string? err);
                        if (m == null) { firstError ??= $"{go.Name}: {err}"; continue; }

                        var vm = new VMesh { Data = m, Node = gi };
                        vm.SubMat = sc.ResolveMaterials(s, rendererRow, m, matCache);

                        if (skinned && m.W != null && m.J != null && m.BindPoses != null && rendererRow != null)
                        {
                            AssetTypeValueField? rf = s.Workspace.GetBaseField(rendererRow.Cont);
                            var joints = new List<int>();
                            bool ok = rf != null;
                            if (rf != null)
                                foreach (var bone in rf["m_Bones.Array"].Children)
                                {
                                    AssetRow? br = MeshOps.ResolveRow(s, rendererRow.Cont, bone);
                                    if (br != null && nodeOfTransform.TryGetValue(br.PathId, out int jn)) joints.Add(jn);
                                    else { ok = false; break; }
                                }
                            int bc = m.BindPoses.Length / 16;
                            if (ok && joints.Count == bc && bc > 0)
                            {
                                vm.Joints = joints.ToArray();
                                vm.Bind = new Matrix4x4[bc];
                                for (int b = 0; b < bc; b++)
                                {
                                    float[] v = m.BindPoses;
                                    int o = b * 16;
                                    // serialised column-major matrix == row-major System.Numerics matrix of the transpose
                                    vm.Bind[b] = new Matrix4x4(v[o], v[o + 1], v[o + 2], v[o + 3], v[o + 4], v[o + 5], v[o + 6], v[o + 7],
                                                               v[o + 8], v[o + 9], v[o + 10], v[o + 11], v[o + 12], v[o + 13], v[o + 14], v[o + 15]);
                                }
                            }
                            else sc.Notes.Add($"{go.Name}: bones are outside the selected hierarchy, shown without skinning.");
                        }
                        sc.Meshes.Add(vm);
                    }
                    if (sc.Meshes.Count == 0)
                    {
                        error = firstError ?? "No meshes found on this GameObject or its children.";
                        return null;
                    }
                }

                sc.Finish();
                return sc;
            }
            catch (Exception ex)
            {
                error = "Could not build the 3D view: " + ex.Message;
                return null;
            }
        }

        private int[] ResolveMaterials(UabeaSession s, AssetRow? renderer, MeshData m, Dictionary<long, int> cache)
        {
            var result = Enumerable.Repeat(-1, m.Subs.Count).ToArray();
            if (renderer == null) return result;
            AssetTypeValueField? rf = s.Workspace!.GetBaseField(renderer.Cont);
            if (rf == null) return result;

            int firstSub = 0;
            var subset = new HashSet<int>();
            var sbi = rf["m_StaticBatchInfo"];
            if (!sbi.IsDummy && sbi["subMeshCount"].AsInt > 0)
            {
                firstSub = sbi["firstSubMesh"].AsInt;
                for (int i = firstSub; i < firstSub + sbi["subMeshCount"].AsInt; i++) subset.Add(i);
            }
            var mats = new List<AssetRow?>();
            foreach (var mp in rf["m_Materials.Array"].Children)
                mats.Add(MeshOps.ResolveRow(s, renderer.Cont, mp));

            for (int i = 0; i < m.Subs.Count; i++)
            {
                if (subset.Count > 0 && !subset.Contains(i)) { result[i] = -2; continue; }
                int mi = i - firstSub;
                AssetRow? mr = mi >= 0 && mi < mats.Count ? mats[mi] : null;
                if (mr != null && mr.TypeId == 21) result[i] = AddMaterial(s, mr, cache);
            }
            return result;
        }

        private int AddMaterial(UabeaSession s, AssetRow matRow, Dictionary<long, int> cache)
        {
            if (cache.TryGetValue(matRow.PathId, out int cached)) return cached;
            var vm = new VMaterial();
            AssetTypeValueField? mf = s.Workspace!.GetBaseField(matRow.Cont);
            if (mf != null)
            {
                var props = mf["m_SavedProperties"];
                var colors = new Dictionary<string, Vector3>();
                foreach (var c in props["m_Colors.Array"].Children)
                    colors[c["first"].AsString] = new Vector3(c["second.r"].AsFloat, c["second.g"].AsFloat, c["second.b"].AsFloat);
                if (colors.TryGetValue("_Color", out var col)) vm.Color = col;
                else if (colors.TryGetValue("_BaseColor", out var col2)) vm.Color = col2;

                foreach (var f in props["m_Floats.Array"].Children)
                    if (f["first"].AsString == "_Mode") vm.Cutout = f["second"].AsFloat >= 1f;

                var texRows = new Dictionary<string, AssetRow>();
                foreach (var t in props["m_TexEnvs.Array"].Children)
                {
                    AssetRow? tr = MeshOps.ResolveRow(s, matRow.Cont, t["second.m_Texture"]);
                    if (tr != null && tr.TypeId == TextureOps.Texture2DClassId) texRows[t["first"].AsString] = tr;
                }
                string? mainKey = new[] { "_MainTex", "_BaseMap", "_BaseColorMap", "_Diffuse" }.FirstOrDefault(texRows.ContainsKey);
                if (mainKey != null)
                {
                    using Image<Rgba32>? img = TextureOps.Decode(s, texRows[mainKey], out _, out string? terr);
                    if (img != null)
                    {
                        if (img.Width > 512 || img.Height > 512)
                            img.Mutate(i => i.Resize(new ResizeOptions { Mode = ResizeMode.Max, Size = new Size(512, 512) }));
                        var px = new Rgba32[img.Width * img.Height];
                        img.CopyPixelDataTo(px);
                        vm.TexW = img.Width; vm.TexH = img.Height;
                        vm.Tex = new int[px.Length];
                        for (int i = 0; i < px.Length; i++)
                            vm.Tex[i] = (px[i].A << 24) | (px[i].R << 16) | (px[i].G << 8) | px[i].B;
                    }
                    else Notes.Add($"Texture for {matRow.Name} skipped: {terr}");
                }
            }
            Materials.Add(vm);
            cache[matRow.PathId] = Materials.Count - 1;
            return Materials.Count - 1;
        }

        private void Finish()
        {
            // node paths + hash lookup for animation binding
            for (int i = 0; i < Nodes.Count; i++)
            {
                var n = Nodes[i];
                string rel = n.Parent < 0 ? "" : (Nodes[n.Parent].PathExclRoot.Length > 0 ? Nodes[n.Parent].PathExclRoot + "/" : "") + n.Name;
                n.PathExclRoot = rel;
                n.PathInclRoot = i == 0 ? n.Name : Nodes[0].Name + "/" + rel;
                foreach (string full in new[] { n.PathExclRoot, n.PathInclRoot })
                {
                    string p = full;
                    while (true)
                    {
                        hashToNode.TryAdd(AnimClipOps.Crc32(p), i);
                        pathToNode.TryAdd(p, i);
                        int slash = p.IndexOf('/');
                        if (slash < 0) break;
                        p = p.Substring(slash + 1);
                    }
                }
            }

            // scene-wide vertex arrays, triangles, normals
            int off = 0;
            foreach (var m in Meshes) { m.VertexOffset = off; off += m.Data.VertexCount; }
            TotalVerts = off;
            U = new float[off]; V = new float[off];
            var tris = new List<Tri>();
            foreach (var vm in Meshes)
            {
                MeshData d = vm.Data;
                if (d.UV != null)
                    for (int i = 0; i < d.VertexCount; i++) { U[vm.VertexOffset + i] = d.UV[i * 2]; V[vm.VertexOffset + i] = d.UV[i * 2 + 1]; }
                if (d.N == null) d.N = SmoothNormals(d);
                for (int si = 0; si < d.Subs.Count; si++)
                {
                    int mat = si < vm.SubMat.Length ? vm.SubMat[si] : -1;
                    if (mat == -2) continue;
                    int[] t = d.Subs[si];
                    for (int i = 0; i + 2 < t.Length; i += 3)
                        tris.Add(new Tri { A = t[i] + vm.VertexOffset, B = t[i + 1] + vm.VertexOffset, C = t[i + 2] + vm.VertexOffset, Mat = mat });
                }
            }
            Tris = tris.ToArray();

            // bounding sphere of the bind pose
            var pos = new Vector3[TotalVerts];
            var nrm = new Vector3[TotalVerts];
            Pose(null, 0, pos, nrm);
            if (TotalVerts > 0)
            {
                Vector3 min = new(float.MaxValue), max = new(float.MinValue);
                foreach (var p in pos) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
                Center = (min + max) * 0.5f;
                Radius = Math.Max(0.001f, Vector3.Distance(min, max) * 0.5f);
            }
        }

        private static float[] SmoothNormals(MeshData d)
        {
            var acc = new Vector3[d.VertexCount];
            foreach (var sub in d.Subs)
                for (int i = 0; i + 2 < sub.Length; i += 3)
                {
                    Vector3 a = new(d.P[sub[i] * 3], d.P[sub[i] * 3 + 1], d.P[sub[i] * 3 + 2]);
                    Vector3 b = new(d.P[sub[i + 1] * 3], d.P[sub[i + 1] * 3 + 1], d.P[sub[i + 1] * 3 + 2]);
                    Vector3 c = new(d.P[sub[i + 2] * 3], d.P[sub[i + 2] * 3 + 1], d.P[sub[i + 2] * 3 + 2]);
                    Vector3 fn = Vector3.Cross(b - a, c - a);
                    acc[sub[i]] += fn; acc[sub[i + 1]] += fn; acc[sub[i + 2]] += fn;
                }
            var o = new float[d.VertexCount * 3];
            for (int i = 0; i < acc.Length; i++)
            {
                Vector3 n = acc[i].LengthSquared() > 0 ? Vector3.Normalize(acc[i]) : Vector3.UnitY;
                o[i * 3] = n.X; o[i * 3 + 1] = n.Y; o[i * 3 + 2] = n.Z;
            }
            return o;
        }

        // ---------------- animation binding ----------------

        public AnimTrack?[] BindClip(AnimClipData clip, out int matched)
        {
            var tracks = new AnimTrack?[Nodes.Count];
            matched = 0;
            foreach (var kv in clip.ByHash)
                if (hashToNode.TryGetValue(kv.Key, out int n) && tracks[n] == null) { tracks[n] = kv.Value; matched++; }
            foreach (var kv in clip.ByPath)
            {
                string p = kv.Key;
                int n = -1;
                while (true)
                {
                    if (pathToNode.TryGetValue(p, out n)) break;
                    int slash = p.IndexOf('/');
                    if (slash < 0) { n = -1; break; }
                    p = p.Substring(slash + 1);
                }
                if (n >= 0 && tracks[n] == null) { tracks[n] = kv.Value; matched++; }
            }
            return tracks;
        }

        // ---------------- posing ----------------

        public Matrix4x4[] ComputeWorld(AnimTrack?[]? tracks, float time)
        {
            var world = new Matrix4x4[Nodes.Count];
            for (int i = 0; i < Nodes.Count; i++)
            {
                var n = Nodes[i];
                Vector3 t = n.T, sc = n.S;
                Quaternion q = n.Q;
                AnimTrack? tr = tracks?[i];
                if (tr != null)
                {
                    if (tr.SamplePos(time, out var pv)) t = pv;
                    if (tr.SampleRot(time, out var rv)) q = rv;
                    if (tr.SampleScale(time, out var sv)) sc = sv;
                }
                Matrix4x4 local = Matrix4x4.CreateScale(sc) * Matrix4x4.CreateFromQuaternion(q) * Matrix4x4.CreateTranslation(t);
                world[i] = n.Parent >= 0 ? local * world[n.Parent] : local;
            }
            return world;
        }

        // Writes posed vertices in render space (X negated: Unity is left-handed).
        public void Pose(AnimTrack?[]? tracks, float time, Vector3[] pos, Vector3[] nrm)
        {
            Matrix4x4[] world = ComputeWorld(tracks, time);
            Parallel.ForEach(Meshes, vm =>
            {
                MeshData d = vm.Data;
                int off = vm.VertexOffset;
                bool skin = vm.Joints != null && vm.Bind != null && d.W != null && d.J != null;
                Matrix4x4[]? bone = null;
                if (skin)
                {
                    bone = new Matrix4x4[vm.Joints!.Length];
                    for (int b = 0; b < bone.Length; b++) bone[b] = vm.Bind![b] * world[vm.Joints[b]];
                }
                Matrix4x4 m0 = world[vm.Node];

                for (int i = 0; i < d.VertexCount; i++)
                {
                    Vector3 p = new(d.P[i * 3], d.P[i * 3 + 1], d.P[i * 3 + 2]);
                    Vector3 n = d.N != null ? new Vector3(d.N[i * 3], d.N[i * 3 + 1], d.N[i * 3 + 2]) : Vector3.UnitY;
                    Vector3 rp, rn;
                    if (skin)
                    {
                        rp = Vector3.Zero; rn = Vector3.Zero;
                        float sum = 0;
                        for (int k = 0; k < 4; k++)
                        {
                            float w = d.W![i * 4 + k];
                            int j = d.J![i * 4 + k];
                            if (w <= 0 || j < 0 || j >= bone!.Length) continue;
                            rp += Vector3.Transform(p, bone[j]) * w;
                            rn += Vector3.TransformNormal(n, bone[j]) * w;
                            sum += w;
                        }
                        if (sum <= 0) { rp = Vector3.Transform(p, m0); rn = Vector3.TransformNormal(n, m0); }
                    }
                    else
                    {
                        rp = Vector3.Transform(p, m0);
                        rn = Vector3.TransformNormal(n, m0);
                    }
                    float len = rn.Length();
                    if (len > 1e-8f) rn /= len;
                    pos[off + i] = new Vector3(-rp.X, rp.Y, rp.Z);
                    nrm[off + i] = new Vector3(-rn.X, rn.Y, rn.Z);
                }
            });
        }
    }
}
