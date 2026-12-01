using AssetsTools.NET;
using AssetsTools.NET.Extra;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

namespace UABEAvalonia
{
    public class MeshData
    {
        public string Name = "";
        public int VertexCount;
        public float[] P = Array.Empty<float>();        // xyz
        public float[]? N;                              // xyz
        public float[]? UV;                             // xy
        public List<int[]> Subs = new();                // triangle index lists, one per submesh
        public bool HadSkin;
    }

    // Mesh / GameObject <-> Wavefront OBJ.
    //  - Export handles uncompressed meshes (Unity 2017.3+ vertex layout).
    //  - Import rebuilds the mesh as a static mesh (position, normal, UV0); skinning data is dropped.
    public static class MeshOps
    {
        public const int GameObjectClassId = 1;
        public const int TransformClassId = 4;
        public const int MeshFilterClassId = 33;
        public const int MeshClassId = 43;
        public const int SkinnedMeshRendererClassId = 137;

        // ---------------- field helpers ----------------

        private static void MarkBytes(AssetTypeTemplateField t)
        {
            if (t.Type == "TypelessData") t.ValueType = AssetValueType.ByteArray;
            else if (t.Children.Count > 0 && t.Children[0].Name == "Array") t.Children[0].ValueType = AssetValueType.ByteArray;
        }

        private static AssetTypeTemplateField? T(AssetTypeTemplateField parent, string name)
            => parent.Children.FirstOrDefault(c => c.Name == name);

        private static AssetTypeValueField? GetMeshField(AssetWorkspace ws, AssetContainer cont)
        {
            AssetTypeTemplateField temp = ws.GetTemplateField(cont);
            var ib = T(temp, "m_IndexBuffer");
            var vd = T(temp, "m_VertexData");
            var ds = vd == null ? null : T(vd, "m_DataSize");
            if (ib == null || vd == null || ds == null) return null;
            MarkBytes(ib);
            MarkBytes(ds);
            return temp.MakeValue(cont.FileReader, cont.FilePosition);
        }

        private static byte[] GetBytes(AssetTypeValueField f)
            => f.TemplateField.ValueType == AssetValueType.ByteArray ? f.AsByteArray : f["Array"].AsByteArray;

        private static void SetBytes(AssetTypeValueField f, byte[] b)
        {
            if (f.TemplateField.ValueType == AssetValueType.ByteArray)
            {
                f.Value.ValueType = AssetValueType.ByteArray;
                f.AsByteArray = b;
            }
            else
            {
                f["Array"].Value.ValueType = AssetValueType.ByteArray;
                f["Array"].AsByteArray = b;
            }
        }

        private static int UnityMajor(UabeaSession s, AssetContainer cont)
        {
            string v = cont.FileInstance.file.Metadata.UnityVersion;
            if (v == "0.0.0" && cont.FileInstance.parentBundle != null)
                v = cont.FileInstance.parentBundle.file.Header.EngineVersion;
            int dot = v.IndexOf('.');
            return dot > 0 && int.TryParse(v.Substring(0, dot), out int m) ? m : 2019;
        }

        // ---------------- mesh decode ----------------

        private static int FormatSize(int fmt) => fmt switch
        {
            0 => 4, 1 => 2, 2 => 1, 3 => 1, 4 => 2, 5 => 2, 6 => 1, 7 => 1, 8 => 2, 9 => 2, 10 => 4, 11 => 4, _ => 4
        };

        // before 2019 the vertex format enum was shorter: float, half, unorm8(color), byte, uint32
        private static int NormalizeFormat(int fmt, int major)
        {
            if (major >= 2019) return fmt;
            return fmt switch { 0 => 0, 1 => 1, 2 => 2, 3 => 6, 4 => 10, _ => fmt };
        }

        private static float ReadComp(byte[] d, int o, int fmt)
        {
            switch (fmt)
            {
                case 0: return BitConverter.ToSingle(d, o);
                case 1: return (float)BitConverter.ToHalf(d, o);
                case 2: return d[o] / 255f;
                case 3: return Math.Max((sbyte)d[o] / 127f, -1f);
                case 4: return BitConverter.ToUInt16(d, o) / 65535f;
                case 5: return Math.Max(BitConverter.ToInt16(d, o) / 32767f, -1f);
                case 6: return d[o];
                case 7: return (sbyte)d[o];
                case 8: return BitConverter.ToUInt16(d, o);
                case 9: return BitConverter.ToInt16(d, o);
                case 10: return BitConverter.ToUInt32(d, o);
                case 11: return BitConverter.ToInt32(d, o);
                default: return 0;
            }
        }

        private static byte[]? ReadStreamData(UabeaSession s, AssetTypeValueField bf, AssetContainer cont, out string? error)
        {
            error = null;
            AssetTypeValueField sd = bf["m_StreamData"];
            if (sd.IsDummy) return null;
            string path = sd["path"].AsString;
            ulong size = sd["size"].AsULong;
            ulong offset = sd["offset"].AsULong;
            if (string.IsNullOrEmpty(path) || size == 0) return null;

            if (cont.FileInstance.parentBundle == null)
            {
                error = "This mesh's vertex data is in an external .resS file. Open it from inside its bundle.";
                return Array.Empty<byte>();
            }
            string name = path.StartsWith("archive:/") ? path.Substring(9) : path;
            name = Path.GetFileName(name);
            var item = s.BundleWorkspace.Files.FirstOrDefault(f => f.Name == name);
            if (item == null)
            {
                error = "Could not find " + name + " inside the bundle.";
                return Array.Empty<byte>();
            }
            Stream st = item.Stream;
            st.Position = (long)offset;
            var buf = new byte[size];
            int read = 0;
            while (read < buf.Length)
            {
                int n = st.Read(buf, read, buf.Length - read);
                if (n <= 0) break;
                read += n;
            }
            return buf;
        }

        public static MeshData? Decode(UabeaSession s, AssetContainer cont, out string? error)
        {
            error = null;
            try
            {
                var ws = s.Workspace!;
                AssetTypeValueField? bf = GetMeshField(ws, cont);
                if (bf == null) { error = "This Mesh uses an unsupported (older) layout."; return null; }

                if (!bf["m_MeshCompression"].IsDummy && bf["m_MeshCompression"].AsInt != 0)
                { error = "Compressed meshes aren't supported yet."; return null; }

                int major = UnityMajor(s, cont);
                int vertexCount = (int)bf["m_VertexData.m_VertexCount"].AsUInt;
                var data = GetBytes(bf["m_VertexData.m_DataSize"]);
                byte[]? ext = ReadStreamData(s, bf, cont, out string? extErr);
                if (extErr != null) { error = extErr; return null; }
                if (ext != null && ext.Length > 0) data = ext;
                if (vertexCount == 0 || data.Length == 0) { error = "Mesh has no vertex data."; return null; }

                var chArr = bf["m_VertexData.m_Channels.Array"].Children;
                int nCh = chArr.Count;
                var cStream = new int[nCh]; var cOff = new int[nCh]; var cFmt = new int[nCh]; var cDim = new int[nCh];
                int streamCount = 0;
                for (int i = 0; i < nCh; i++)
                {
                    cStream[i] = chArr[i]["stream"].AsInt;
                    cOff[i] = chArr[i]["offset"].AsInt;
                    cFmt[i] = NormalizeFormat(chArr[i]["format"].AsInt, major);
                    cDim[i] = chArr[i]["dimension"].AsInt & 0xF;
                    if (cDim[i] > 0) streamCount = Math.Max(streamCount, cStream[i] + 1);
                }

                var stride = new int[streamCount];
                for (int i = 0; i < nCh; i++)
                    if (cDim[i] > 0)
                        stride[cStream[i]] = Math.Max(stride[cStream[i]], cOff[i] + cDim[i] * FormatSize(cFmt[i]));

                var streamOffset = new long[streamCount];
                long cur = 0;
                for (int st = 0; st < streamCount; st++)
                {
                    streamOffset[st] = cur;
                    cur += (long)vertexCount * stride[st];
                    cur = (cur + 15) & ~15L;
                }

                int chPos = 0, chNrm = 1;
                int chUv0 = major >= 2018 ? 4 : 3;

                string? chErr = null; // local functions can't touch the out parameter directly
                float[]? ReadCh(int ch, int wantDim)
                {
                    if (ch >= nCh || cDim[ch] == 0) return null;
                    int st = cStream[ch], dim = cDim[ch], sz = FormatSize(cFmt[ch]);
                    var o = new float[vertexCount * wantDim];
                    for (int v = 0; v < vertexCount; v++)
                    {
                        long b = streamOffset[st] + (long)v * stride[st] + cOff[ch];
                        for (int d = 0; d < wantDim && d < dim; d++)
                        {
                            long at = b + d * sz;
                            if (at + sz > data.LongLength) { chErr = "Vertex data is truncated."; return null; }
                            o[v * wantDim + d] = ReadComp(data, (int)at, cFmt[ch]);
                        }
                    }
                    return o;
                }

                float[]? pos = ReadCh(chPos, 3);
                if (pos == null) { error = chErr ?? "Mesh has no position channel."; return null; }
                float[]? nrm = ReadCh(chNrm, 3);
                float[]? uv = ReadCh(chUv0, 2);
                if (chErr != null) { error = chErr; return null; }

                // indices
                byte[] ib = GetBytes(bf["m_IndexBuffer"]);
                bool idx32;
                if (!bf["m_IndexFormat"].IsDummy) idx32 = bf["m_IndexFormat"].AsInt == 1;
                else if (!bf["m_Use16BitIndices"].IsDummy) idx32 = bf["m_Use16BitIndices"].AsInt == 0;
                else { error = "Can't tell the index format of this mesh."; return null; }

                var subs = new List<int[]>();
                foreach (var sm in bf["m_SubMeshes.Array"].Children)
                {
                    uint firstByte = sm["firstByte"].AsUInt;
                    int count = (int)sm["indexCount"].AsUInt;
                    int topology = sm["topology"].AsInt;
                    long baseVertex = sm["baseVertex"].IsDummy ? 0 : sm["baseVertex"].AsUInt;
                    if (baseVertex > int.MaxValue) baseVertex -= 1L << 32; // stored unsigned, can be negative

                    var raw = new int[count];
                    for (int i = 0; i < count; i++)
                    {
                        long at = firstByte + (long)i * (idx32 ? 4 : 2);
                        if (at + (idx32 ? 4 : 2) > ib.LongLength) { error = "Index data is truncated."; return null; }
                        raw[i] = (idx32 ? (int)BitConverter.ToUInt32(ib, (int)at) : BitConverter.ToUInt16(ib, (int)at)) + (int)baseVertex;
                    }

                    var tris = new List<int>();
                    if (topology == 0)
                    {
                        for (int i = 0; i + 2 < count; i += 3) { tris.Add(raw[i]); tris.Add(raw[i + 1]); tris.Add(raw[i + 2]); }
                    }
                    else if (topology == 1) // strip
                    {
                        for (int i = 0; i + 2 < count; i++)
                        {
                            int a = raw[i], b = raw[i + 1], c = raw[i + 2];
                            if (a == b || b == c || a == c) continue;
                            if ((i & 1) == 0) { tris.Add(a); tris.Add(b); tris.Add(c); }
                            else { tris.Add(a); tris.Add(c); tris.Add(b); }
                        }
                    }
                    else if (topology == 2) // quads
                    {
                        for (int i = 0; i + 3 < count; i += 4)
                        {
                            tris.Add(raw[i]); tris.Add(raw[i + 1]); tris.Add(raw[i + 2]);
                            tris.Add(raw[i]); tris.Add(raw[i + 2]); tris.Add(raw[i + 3]);
                        }
                    }
                    // lines / points are ignored
                    subs.Add(tris.ToArray());
                }

                foreach (var sub in subs)
                    foreach (int i in sub)
                        if (i < 0 || i >= vertexCount) { error = "Mesh indices point outside the vertex buffer."; return null; }

                bool skin = false;
                if (!bf["m_BindPose.Array"].IsDummy && bf["m_BindPose.Array"].Children.Count > 0) skin = true;

                return new MeshData
                {
                    Name = bf["m_Name"].AsString,
                    VertexCount = vertexCount,
                    P = pos, N = nrm, UV = uv, Subs = subs, HadSkin = skin
                };
            }
            catch (Exception ex)
            {
                error = "Mesh decode failed: " + ex.Message;
                return null;
            }
        }

        // ---------------- OBJ export ----------------

        private static string F(float v) => v.ToString("0.######", CultureInfo.InvariantCulture);

        private static void WriteObj(TextWriter w, List<(MeshData Mesh, Matrix4x4 World, string Name)> items)
        {
            w.WriteLine("# Exported by UABEA Android");
            int vBase = 0;
            foreach (var (m, world, name) in items)
            {
                w.WriteLine("o " + (name.Length > 0 ? name.Replace(' ', '_') : "mesh"));

                bool hasN = m.N != null, hasUV = m.UV != null;
                Matrix4x4 nrmMat = world;
                nrmMat.M41 = nrmMat.M42 = nrmMat.M43 = 0; // direction only

                for (int i = 0; i < m.VertexCount; i++)
                {
                    Vector3 p = Vector3.Transform(new Vector3(m.P[i * 3], m.P[i * 3 + 1], m.P[i * 3 + 2]), world);
                    w.WriteLine($"v {F(-p.X)} {F(p.Y)} {F(p.Z)}");   // Unity is left-handed: flip X
                }
                if (hasN)
                    for (int i = 0; i < m.VertexCount; i++)
                    {
                        Vector3 n = Vector3.TransformNormal(new Vector3(m.N![i * 3], m.N[i * 3 + 1], m.N[i * 3 + 2]), nrmMat);
                        if (n.LengthSquared() > 0) n = Vector3.Normalize(n);
                        w.WriteLine($"vn {F(-n.X)} {F(n.Y)} {F(n.Z)}");
                    }
                if (hasUV)
                    for (int i = 0; i < m.VertexCount; i++)
                        w.WriteLine($"vt {F(m.UV![i * 2])} {F(m.UV[i * 2 + 1])}");

                for (int si = 0; si < m.Subs.Count; si++)
                {
                    w.WriteLine($"g {(m.Name.Length > 0 ? m.Name.Replace(' ', '_') : "mesh")}_sub{si}");
                    int[] t = m.Subs[si];
                    for (int i = 0; i + 2 < t.Length; i += 3)
                    {
                        // reversed winding to match the flipped X axis
                        string A(int idx) { int n = idx + vBase + 1; return hasUV && hasN ? $"{n}/{n}/{n}" : hasUV ? $"{n}/{n}" : hasN ? $"{n}//{n}" : $"{n}"; }
                        w.WriteLine($"f {A(t[i])} {A(t[i + 2])} {A(t[i + 1])}");
                    }
                }
                vBase += m.VertexCount;
            }
        }

        public static bool ExportMeshObj(UabeaSession s, AssetRow row, Stream dest, out string? error)
        {
            MeshData? m = Decode(s, row.Cont, out error);
            if (m == null) return false;
            try
            {
                using var w = new StreamWriter(dest, new UTF8Encoding(false), 4096, leaveOpen: true);
                WriteObj(w, new() { (m, Matrix4x4.Identity, m.Name) });
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        // ---------------- GameObject helpers ----------------

        private static AssetRow? ResolveRow(UabeaSession s, AssetContainer from, AssetTypeValueField pptr)
        {
            if (pptr.IsDummy) return null;
            if (pptr["m_FileID"].AsInt != 0) return null; // only same-file references
            long pathId = pptr["m_PathID"].AsLong;
            if (pathId == 0) return null;
            return s.Rows.FirstOrDefault(r => r.PathId == pathId && r.Cont.FileInstance == from.FileInstance);
        }

        private static IEnumerable<AssetRow> ComponentsOf(UabeaSession s, AssetRow go, AssetTypeValueField goField)
        {
            foreach (var comp in goField["m_Component.Array"].Children)
            {
                AssetTypeValueField ptr = comp["component"];
                if (ptr.IsDummy) ptr = comp["second"]; // old pair<int, PPtr> layout
                AssetRow? r = ResolveRow(s, go.Cont, ptr);
                if (r != null) yield return r;
            }
        }

        private static AssetRow? MeshRowOfGameObject(UabeaSession s, AssetRow go)
        {
            AssetTypeValueField? gf = s.Workspace!.GetBaseField(go.Cont);
            if (gf == null) return null;
            foreach (AssetRow c in ComponentsOf(s, go, gf))
            {
                if (c.TypeId != MeshFilterClassId && c.TypeId != SkinnedMeshRendererClassId) continue;
                AssetTypeValueField? cf = s.Workspace.GetBaseField(c.Cont);
                if (cf == null) continue;
                AssetRow? mesh = ResolveRow(s, c.Cont, cf["m_Mesh"]);
                if (mesh != null && mesh.TypeId == MeshClassId) return mesh;
            }
            return null;
        }

        private static Matrix4x4 LocalMatrix(AssetTypeValueField tf)
        {
            var t = new Vector3(tf["m_LocalPosition.x"].AsFloat, tf["m_LocalPosition.y"].AsFloat, tf["m_LocalPosition.z"].AsFloat);
            var sc = new Vector3(tf["m_LocalScale.x"].AsFloat, tf["m_LocalScale.y"].AsFloat, tf["m_LocalScale.z"].AsFloat);
            var q = new Quaternion(tf["m_LocalRotation.x"].AsFloat, tf["m_LocalRotation.y"].AsFloat, tf["m_LocalRotation.z"].AsFloat, tf["m_LocalRotation.w"].AsFloat);
            return Matrix4x4.CreateScale(sc) * Matrix4x4.CreateFromQuaternion(q) * Matrix4x4.CreateTranslation(t);
        }

        private static Matrix4x4 WorldMatrix(UabeaSession s, AssetRow transformRow)
        {
            Matrix4x4 m = Matrix4x4.Identity;
            AssetRow? cur = transformRow;
            int guard = 0;
            while (cur != null && guard++ < 64)
            {
                AssetTypeValueField? tf = s.Workspace!.GetBaseField(cur.Cont);
                if (tf == null) break;
                m = m * LocalMatrix(tf);
                cur = ResolveRow(s, cur.Cont, tf["m_Father"]);
            }
            return m;
        }

        private static AssetRow? TransformOf(UabeaSession s, AssetRow go, AssetTypeValueField gf)
            => ComponentsOf(s, go, gf).FirstOrDefault(c => c.TypeId == TransformClassId);

        // all GameObjects in the hierarchy under (and including) the given one
        private static void CollectHierarchy(UabeaSession s, AssetRow go, List<AssetRow> acc, int depth)
        {
            if (depth > 64 || acc.Contains(go)) return;
            acc.Add(go);
            AssetTypeValueField? gf = s.Workspace!.GetBaseField(go.Cont);
            if (gf == null) return;
            AssetRow? tr = TransformOf(s, go, gf);
            if (tr == null) return;
            AssetTypeValueField? tf = s.Workspace.GetBaseField(tr.Cont);
            if (tf == null) return;
            foreach (var child in tf["m_Children.Array"].Children)
            {
                AssetRow? childT = ResolveRow(s, tr.Cont, child);
                if (childT == null) continue;
                AssetTypeValueField? ctf = s.Workspace.GetBaseField(childT.Cont);
                if (ctf == null) continue;
                AssetRow? childGo = ResolveRow(s, childT.Cont, ctf["m_GameObject"]);
                if (childGo != null) CollectHierarchy(s, childGo, acc, depth + 1);
            }
        }

        public static bool ExportGameObjectObj(UabeaSession s, AssetRow goRow, Stream dest, out string? error)
        {
            error = null;
            try
            {
                var gos = new List<AssetRow>();
                CollectHierarchy(s, goRow, gos, 0);

                var items = new List<(MeshData, Matrix4x4, string)>();
                string? firstError = null;
                foreach (AssetRow go in gos)
                {
                    AssetRow? meshRow = MeshRowOfGameObject(s, go);
                    if (meshRow == null) continue;
                    MeshData? m = Decode(s, meshRow.Cont, out string? e);
                    if (m == null) { firstError ??= $"{go.Name}: {e}"; continue; }

                    AssetTypeValueField? gf = s.Workspace!.GetBaseField(go.Cont);
                    AssetRow? tr = gf == null ? null : TransformOf(s, go, gf);
                    Matrix4x4 world = tr == null ? Matrix4x4.Identity : WorldMatrix(s, tr);
                    items.Add((m, world, go.Name));
                }

                if (items.Count == 0)
                {
                    error = firstError ?? "No meshes found on this GameObject or its children.";
                    return false;
                }
                using var w = new StreamWriter(dest, new UTF8Encoding(false), 4096, leaveOpen: true);
                WriteObj(w, items);
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        // ---------------- OBJ import ----------------

        private class ObjResult
        {
            public List<float> P = new(), N = new(), UV = new();
            public List<int[]> Subs = new();
            public int VertexCount => P.Count / 3;
        }

        private static ObjResult? ParseObj(Stream src, out string? error)
        {
            error = null;
            var vs = new List<Vector3>(); var ns = new List<Vector3>(); var ts = new List<Vector2>();
            var map = new Dictionary<(int, int, int), int>();
            var res = new ObjResult();
            var cur = new List<int>();
            string? curGroup = null;
            bool anyFaceInGroup = false;

            void EndGroup()
            {
                if (cur.Count > 0) res.Subs.Add(cur.ToArray());
                cur = new List<int>();
                anyFaceInGroup = false;
            }

            using var sr = new StreamReader(src, Encoding.UTF8, true, 4096, leaveOpen: true);
            string? line;
            while ((line = sr.ReadLine()) != null)
            {
                line = line.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                string[] tok = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                float Pf(string x) => float.Parse(x, CultureInfo.InvariantCulture);
                switch (tok[0])
                {
                    case "v":
                        if (tok.Length < 4) { error = "Bad vertex line: " + line; return null; }
                        vs.Add(new Vector3(-Pf(tok[1]), Pf(tok[2]), Pf(tok[3])));   // back to Unity's left-handed X
                        break;
                    case "vn":
                        if (tok.Length < 4) { error = "Bad normal line: " + line; return null; }
                        ns.Add(new Vector3(-Pf(tok[1]), Pf(tok[2]), Pf(tok[3])));
                        break;
                    case "vt":
                        if (tok.Length < 3) { error = "Bad UV line: " + line; return null; }
                        ts.Add(new Vector2(Pf(tok[1]), Pf(tok[2])));
                        break;
                    case "usemtl":
                    case "g":
                    {
                        string name = tok.Length > 1 ? tok[1] : "";
                        if (anyFaceInGroup && name != curGroup) EndGroup();
                        curGroup = name;
                        break;
                    }
                    case "f":
                    {
                        if (tok.Length < 4) break;
                        var idx = new List<int>();
                        for (int i = 1; i < tok.Length; i++)
                        {
                            string[] part = tok[i].Split('/');
                            int ParseIdx(string x, int count)
                            {
                                if (x.Length == 0) return -1;
                                int n = int.Parse(x, CultureInfo.InvariantCulture);
                                return n > 0 ? n - 1 : count + n;
                            }
                            int vi = ParseIdx(part[0], vs.Count);
                            int ti = part.Length > 1 ? ParseIdx(part[1], ts.Count) : -1;
                            int ni = part.Length > 2 ? ParseIdx(part[2], ns.Count) : -1;
                            if (vi < 0 || vi >= vs.Count) { error = "Face references a missing vertex."; return null; }

                            var key = (vi, ti, ni);
                            if (!map.TryGetValue(key, out int outIdx))
                            {
                                outIdx = res.VertexCount;
                                map[key] = outIdx;
                                res.P.Add(vs[vi].X); res.P.Add(vs[vi].Y); res.P.Add(vs[vi].Z);
                                Vector3 n = ni >= 0 && ni < ns.Count ? ns[ni] : Vector3.Zero;
                                res.N.Add(n.X); res.N.Add(n.Y); res.N.Add(n.Z);
                                Vector2 t = ti >= 0 && ti < ts.Count ? ts[ti] : Vector2.Zero;
                                res.UV.Add(t.X); res.UV.Add(t.Y);
                            }
                            idx.Add(outIdx);
                        }
                        for (int i = 1; i + 1 < idx.Count; i++)
                        {
                            // reverse winding back for Unity
                            cur.Add(idx[0]); cur.Add(idx[i + 1]); cur.Add(idx[i]);
                        }
                        anyFaceInGroup = true;
                        break;
                    }
                }
            }
            EndGroup();

            if (res.VertexCount == 0 || res.Subs.Count == 0) { error = "The OBJ file has no faces."; return null; }

            // smooth normals when the file has none
            bool hasNormals = ns.Count > 0;
            if (!hasNormals)
            {
                var acc = new Vector3[res.VertexCount];
                foreach (var sub in res.Subs)
                    for (int i = 0; i + 2 < sub.Length; i += 3)
                    {
                        Vector3 a = new(res.P[sub[i] * 3], res.P[sub[i] * 3 + 1], res.P[sub[i] * 3 + 2]);
                        Vector3 b = new(res.P[sub[i + 1] * 3], res.P[sub[i + 1] * 3 + 1], res.P[sub[i + 1] * 3 + 2]);
                        Vector3 c = new(res.P[sub[i + 2] * 3], res.P[sub[i + 2] * 3 + 1], res.P[sub[i + 2] * 3 + 2]);
                        Vector3 fn = Vector3.Cross(b - a, c - a);
                        acc[sub[i]] += fn; acc[sub[i + 1]] += fn; acc[sub[i + 2]] += fn;
                    }
                for (int i = 0; i < acc.Length; i++)
                {
                    Vector3 n = acc[i].LengthSquared() > 0 ? Vector3.Normalize(acc[i]) : Vector3.UnitY;
                    res.N[i * 3] = n.X; res.N[i * 3 + 1] = n.Y; res.N[i * 3 + 2] = n.Z;
                }
            }
            return res;
        }

        private static void SetNumber(AssetTypeValueField f, string name, long v)
        {
            AssetTypeValueField x = f[name];
            if (!x.IsDummy) x.AsLong = v;
        }

        public static bool ImportMeshObj(UabeaSession s, AssetRow row, Stream src, out string? error)
        {
            error = null;
            try
            {
                ObjResult? obj = ParseObj(src, out error);
                if (obj == null) return false;

                var ws = s.Workspace!;
                AssetTypeValueField? bf = GetMeshField(ws, row.Cont);
                if (bf == null) { error = "This Mesh uses an unsupported (older) layout."; return false; }

                int major = UnityMajor(s, row.Cont);
                int vCount = obj.VertexCount;
                bool idx32 = vCount > 65535;
                if (idx32 && bf["m_IndexFormat"].IsDummy)
                { error = $"This Unity version only supports 16-bit meshes (max 65535 vertices); the OBJ has {vCount}."; return false; }

                // ---- channels: position, normal, uv0 in one interleaved stream (stride 32)
                var chArr = bf["m_VertexData.m_Channels.Array"];
                int chPos = 0, chNrm = 1, chUv0 = major >= 2018 ? 4 : 3;
                if (chArr.Children.Count <= Math.Max(chUv0, chNrm))
                { error = "Unexpected vertex channel layout."; return false; }
                for (int i = 0; i < chArr.Children.Count; i++)
                {
                    var c = chArr.Children[i];
                    c["stream"].AsInt = 0; c["offset"].AsInt = 0; c["format"].AsInt = 0; c["dimension"].AsInt = 0;
                }
                void SetCh(int i, int off, int dim)
                {
                    var c = chArr.Children[i];
                    c["stream"].AsInt = 0; c["offset"].AsInt = off; c["format"].AsInt = 0; c["dimension"].AsInt = dim;
                }
                SetCh(chPos, 0, 3);
                SetCh(chNrm, 12, 3);
                SetCh(chUv0, 24, 2);

                const int stride = 32;
                var vbuf = new byte[vCount * stride];
                for (int v = 0; v < vCount; v++)
                {
                    int o = v * stride;
                    void W(int at, float f) => BitConverter.GetBytes(f).CopyTo(vbuf, o + at);
                    W(0, obj.P[v * 3]); W(4, obj.P[v * 3 + 1]); W(8, obj.P[v * 3 + 2]);
                    W(12, obj.N[v * 3]); W(16, obj.N[v * 3 + 1]); W(20, obj.N[v * 3 + 2]);
                    W(24, obj.UV[v * 2]); W(28, obj.UV[v * 2 + 1]);
                }

                // ---- index buffer + submeshes
                int isz = idx32 ? 4 : 2;
                int total = obj.Subs.Sum(x => x.Length);
                var ibuf = new byte[total * isz];
                var subArr = bf["m_SubMeshes.Array"];
                var template = subArr.Children.Count > 0 ? subArr.Children[0] : null;

                var newSubs = new List<AssetTypeValueField>();
                int bytePos = 0;
                Vector3 min = new(float.MaxValue), max = new(float.MinValue);
                for (int i = 0; i < obj.P.Count / 3; i++)
                {
                    Vector3 p = new(obj.P[i * 3], obj.P[i * 3 + 1], obj.P[i * 3 + 2]);
                    min = Vector3.Min(min, p); max = Vector3.Max(max, p);
                }

                foreach (int[] sub in obj.Subs)
                {
                    int first = bytePos, minV = int.MaxValue, maxV = int.MinValue;
                    foreach (int idx in sub)
                    {
                        if (idx32) BitConverter.GetBytes((uint)idx).CopyTo(ibuf, bytePos);
                        else BitConverter.GetBytes((ushort)idx).CopyTo(ibuf, bytePos);
                        bytePos += isz;
                        minV = Math.Min(minV, idx); maxV = Math.Max(maxV, idx);
                    }

                    AssetTypeValueField e = ValueBuilder.DefaultValueFieldFromArrayTemplate(subArr);
                    SetNumber(e, "firstByte", first);
                    SetNumber(e, "indexCount", sub.Length);
                    SetNumber(e, "topology", 0);
                    SetNumber(e, "baseVertex", 0);
                    SetNumber(e, "firstVertex", minV);
                    SetNumber(e, "vertexCount", maxV - minV + 1);

                    Vector3 smin = new(float.MaxValue), smax = new(float.MinValue);
                    foreach (int idx in sub)
                    {
                        Vector3 p = new(obj.P[idx * 3], obj.P[idx * 3 + 1], obj.P[idx * 3 + 2]);
                        smin = Vector3.Min(smin, p); smax = Vector3.Max(smax, p);
                    }
                    Vector3 sc = (smin + smax) * 0.5f, se = (smax - smin) * 0.5f;
                    var aabb = e["localAABB"];
                    if (!aabb.IsDummy)
                    {
                        aabb["m_Center.x"].AsFloat = sc.X; aabb["m_Center.y"].AsFloat = sc.Y; aabb["m_Center.z"].AsFloat = sc.Z;
                        aabb["m_Extent.x"].AsFloat = se.X; aabb["m_Extent.y"].AsFloat = se.Y; aabb["m_Extent.z"].AsFloat = se.Z;
                    }
                    newSubs.Add(e);
                }
                subArr.Children = newSubs;
                _ = template;

                // ---- mesh-level fields
                bool hadSkin = bf["m_BindPose.Array"].Children.Count > 0;
                if (!bf["m_MeshCompression"].IsDummy) bf["m_MeshCompression"].AsInt = 0;
                if (!bf["m_IndexFormat"].IsDummy) bf["m_IndexFormat"].AsInt = idx32 ? 1 : 0;
                if (!bf["m_Use16BitIndices"].IsDummy) bf["m_Use16BitIndices"].AsInt = idx32 ? 0 : 1;
                bf["m_VertexData.m_VertexCount"].AsUInt = (uint)vCount;
                SetBytes(bf["m_VertexData.m_DataSize"], vbuf);
                SetBytes(bf["m_IndexBuffer"], ibuf);

                var lc = bf["m_LocalAABB"];
                if (!lc.IsDummy)
                {
                    Vector3 c = (min + max) * 0.5f, ex = (max - min) * 0.5f;
                    lc["m_Center.x"].AsFloat = c.X; lc["m_Center.y"].AsFloat = c.Y; lc["m_Center.z"].AsFloat = c.Z;
                    lc["m_Extent.x"].AsFloat = ex.X; lc["m_Extent.y"].AsFloat = ex.Y; lc["m_Extent.z"].AsFloat = ex.Z;
                }

                // external vertex data no longer used
                var sd = bf["m_StreamData"];
                if (!sd.IsDummy)
                {
                    sd["offset"].AsULong = 0; sd["size"].AsUInt = 0; sd["path"].AsString = "";
                }

                // static mesh: drop skinning / blend shapes / baked collision
                void Clear(string path)
                {
                    var f = bf[path];
                    if (!f.IsDummy) f.Children = new List<AssetTypeValueField>();
                }
                Clear("m_BindPose.Array");
                Clear("m_BoneNameHashes.Array");
                Clear("m_BonesAABB.Array");
                Clear("m_Skin.Array");
                Clear("m_Shapes.vertices.Array");
                Clear("m_Shapes.shapes.Array");
                Clear("m_Shapes.channels.Array");
                Clear("m_Shapes.fullWeights.Array");
                Clear("m_BakedConvexCollisionMesh.Array");
                Clear("m_BakedTriangleCollisionMesh.Array");

                byte[] saved = bf.WriteToByteArray();
                s.ReplaceAssetData(row, saved);
                return true;
            }
            catch (Exception ex)
            {
                error = "Mesh import failed: " + ex.Message;
                return false;
            }
        }

        // Replace the model of a GameObject = replace the mesh on its own MeshFilter / SkinnedMeshRenderer.
        public static bool ImportGameObjectObj(UabeaSession s, AssetRow goRow, Stream src, out string? error)
        {
            error = null;
            AssetRow? meshRow = MeshRowOfGameObject(s, goRow);
            if (meshRow == null)
            {
                error = "This GameObject has no Mesh of its own (no MeshFilter/SkinnedMeshRenderer, or the mesh is in another file). " +
                        "Pick the child that holds the mesh, or the Mesh asset itself.";
                return false;
            }
            return ImportMeshObj(s, meshRow, src, out error);
        }
    }
}
