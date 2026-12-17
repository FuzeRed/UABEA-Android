using AssetsTools.NET;
using AssetsTools.NET.Extra;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace UABEAvalonia
{
    public struct KeyV3 { public float T; public Vector3 V; }
    public struct KeyQ { public float T; public Quaternion Q; }

    // Keyframes for one transform (Unity space, local TRS).
    public class AnimTrack
    {
        public List<KeyV3> Pos = new(), Scale = new();
        public List<KeyQ> Rot = new();

        public void Sort()
        {
            Pos.Sort((a, b) => a.T.CompareTo(b.T));
            Scale.Sort((a, b) => a.T.CompareTo(b.T));
            Rot.Sort((a, b) => a.T.CompareTo(b.T));
        }

        private static int Seek(int count, Func<int, float> timeAt, float t)
        {
            int lo = 0, hi = count - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (timeAt(mid) <= t) lo = mid; else hi = mid;
            }
            return lo;
        }

        private static bool SampleV3(List<KeyV3> k, float t, out Vector3 v)
        {
            v = default;
            if (k.Count == 0) return false;
            if (k.Count == 1 || t <= k[0].T) { v = k[0].V; return true; }
            if (t >= k[k.Count - 1].T) { v = k[k.Count - 1].V; return true; }
            int lo = Seek(k.Count, i => k[i].T, t);
            float span = k[lo + 1].T - k[lo].T;
            float f = span > 1e-6f ? (t - k[lo].T) / span : 0f;
            v = Vector3.Lerp(k[lo].V, k[lo + 1].V, f);
            return true;
        }

        public bool SamplePos(float t, out Vector3 v) => SampleV3(Pos, t, out v);
        public bool SampleScale(float t, out Vector3 v) => SampleV3(Scale, t, out v);

        public bool SampleRot(float t, out Quaternion q)
        {
            q = Quaternion.Identity;
            if (Rot.Count == 0) return false;
            if (Rot.Count == 1 || t <= Rot[0].T) { q = Rot[0].Q; return true; }
            if (t >= Rot[Rot.Count - 1].T) { q = Rot[Rot.Count - 1].Q; return true; }
            int lo = Seek(Rot.Count, i => Rot[i].T, t);
            float span = Rot[lo + 1].T - Rot[lo].T;
            float f = span > 1e-6f ? (t - Rot[lo].T) / span : 0f;
            q = Quaternion.Normalize(Quaternion.Slerp(Rot[lo].Q, Rot[lo + 1].Q, f));
            return true;
        }
    }

    public class AnimClipData
    {
        public string Name = "";
        public float Length;
        public Dictionary<string, AnimTrack> ByPath = new();   // legacy clips: path strings
        public Dictionary<uint, AnimTrack> ByHash = new();     // Mecanim clips: CRC32 of the path
        public int TrackCount => ByPath.Count + ByHash.Count;
    }

    // AnimationClip decoding (port of AssetStudio's ConvertAnimations, keeping Unity's coordinate space).
    // Handles legacy curve lists and Mecanim streamed/dense/constant clips for Transform bindings.
    // Humanoid "muscle" curves can't be played without retargeting and are ignored.
    public static class AnimClipOps
    {
        public const int AnimationClipClassId = 74;
        private const float Deg2Rad = (float)(Math.PI / 180.0);

        private static AnimTrack ByPathTrack(AnimClipData c, string path)
        {
            if (!c.ByPath.TryGetValue(path, out var t)) c.ByPath[path] = t = new AnimTrack();
            return t;
        }

        private static AnimTrack ByHashTrack(AnimClipData c, uint hash)
        {
            if (!c.ByHash.TryGetValue(hash, out var t)) c.ByHash[hash] = t = new AnimTrack();
            return t;
        }

        private static Quaternion Euler(float x, float y, float z)
            => Quaternion.CreateFromYawPitchRoll(y * Deg2Rad, x * Deg2Rad, z * Deg2Rad); // Unity order: Z, X, Y

        public static uint Crc32(string s)
        {
            uint[] table = CrcTable;
            uint crc = 0xFFFFFFFF;
            foreach (byte b in System.Text.Encoding.UTF8.GetBytes(s))
                crc = table[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return ~crc;
        }

        private static readonly uint[] CrcTable = MakeTable();
        private static uint[] MakeTable()
        {
            var t = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                t[i] = c;
            }
            return t;
        }

        public static AnimClipData? Decode(UabeaSession s, AssetRow row, out string? error)
        {
            error = null;
            try
            {
                AssetTypeValueField? f = s.Workspace!.GetBaseField(row.Cont);
                if (f == null) { error = "Clip failed to deserialize."; return null; }

                var clip = new AnimClipData { Name = f["m_Name"].AsString };
                float maxKey = 0;

                // ---- legacy curve lists (path strings)
                void ReadV3(string field, Func<AnimTrack, List<KeyV3>> pick, bool euler)
                {
                    var arr = f[field + ".Array"];
                    if (arr.IsDummy) return;
                    foreach (var c in arr.Children)
                    {
                        string path = c["path"].AsString;
                        var track = ByPathTrack(clip, path);
                        foreach (var k in c["curve.m_Curve.Array"].Children)
                        {
                            float t = k["time"].AsFloat;
                            maxKey = Math.Max(maxKey, t);
                            var v = new Vector3(k["value.x"].AsFloat, k["value.y"].AsFloat, k["value.z"].AsFloat);
                            if (euler) track.Rot.Add(new KeyQ { T = t, Q = Euler(v.X, v.Y, v.Z) });
                            else pick(track).Add(new KeyV3 { T = t, V = v });
                        }
                    }
                }
                ReadV3("m_PositionCurves", t => t.Pos, false);
                ReadV3("m_ScaleCurves", t => t.Scale, false);
                ReadV3("m_EulerCurves", t => t.Pos, true);

                var rotArr = f["m_RotationCurves.Array"];
                if (!rotArr.IsDummy)
                    foreach (var c in rotArr.Children)
                    {
                        var track = ByPathTrack(clip, c["path"].AsString);
                        foreach (var k in c["curve.m_Curve.Array"].Children)
                        {
                            float t = k["time"].AsFloat;
                            maxKey = Math.Max(maxKey, t);
                            var q = new Quaternion(k["value.x"].AsFloat, k["value.y"].AsFloat, k["value.z"].AsFloat, k["value.w"].AsFloat);
                            track.Rot.Add(new KeyQ { T = t, Q = q });
                        }
                    }

                // ---- Mecanim clip (streamed + dense + constant)
                var mc = f["m_MuscleClip"];
                float stop = 0;
                if (!mc.IsDummy && !mc["m_Clip"].IsDummy)
                {
                    stop = mc["m_StopTime"].IsDummy ? 0 : mc["m_StopTime"].AsFloat;
                    var bindArr = f["m_ClipBindingConstant.genericBindings.Array"];
                    if (!bindArr.IsDummy && bindArr.Children.Count > 0)
                    {
                        int nb = bindArr.Children.Count;
                        var bPath = new uint[nb]; var bAttr = new uint[nb]; var bType = new int[nb]; var cum = new int[nb];
                        int total = 0;
                        for (int i = 0; i < nb; i++)
                        {
                            var b = bindArr.Children[i];
                            bPath[i] = b["path"].AsUInt;
                            bAttr[i] = b["attribute"].AsUInt;
                            bType[i] = b["typeID"].AsInt;
                            if (bType[i] == 4)
                                total += bAttr[i] == 2 ? 4 : (bAttr[i] == 1 || bAttr[i] == 3 || bAttr[i] == 4) ? 3 : 1;
                            else total += 1;
                            cum[i] = total;
                        }

                        var cl = mc["m_Clip"];
                        uint[] sdata = cl["m_StreamedClip.data.Array"].Children.Select(c => c.AsUInt).ToArray();
                        uint streamCount = cl["m_StreamedClip.curveCount"].AsUInt;

                        // streamed frames: time, then (curve index, 4 coefficients) per key; value = coeff[3]
                        var bytes = new byte[sdata.Length * 4];
                        Buffer.BlockCopy(sdata, 0, bytes, 0, bytes.Length);
                        var frames = new List<(float Time, List<(int Index, float Value)> Keys)>();
                        using (var br = new BinaryReader(new MemoryStream(bytes)))
                        {
                            while (br.BaseStream.Position < br.BaseStream.Length)
                            {
                                float time = br.ReadSingle();
                                int n = br.ReadInt32();
                                var keys = new List<(int, float)>(n);
                                for (int k = 0; k < n; k++)
                                {
                                    int idx = br.ReadInt32();
                                    br.ReadSingle(); br.ReadSingle(); br.ReadSingle();
                                    float value = br.ReadSingle();
                                    keys.Add((idx, value));
                                }
                                frames.Add((time, keys));
                            }
                        }
                        for (int fi = 1; fi < frames.Count - 1; fi++)
                        {
                            var fr = frames[fi];
                            float[] vals = fr.Keys.Select(x => x.Value).ToArray();
                            for (int ci = 0; ci < fr.Keys.Count;)
                                ReadCurve(clip, bPath, bAttr, bType, cum, fr.Keys[ci].Index, fr.Time, vals, 0, ref ci, ref maxKey);
                        }

                        var dense = cl["m_DenseClip"];
                        int frameCount = dense["m_FrameCount"].AsInt;
                        uint curveCount = dense["m_CurveCount"].AsUInt;
                        float rate = dense["m_SampleRate"].AsFloat, begin = dense["m_BeginTime"].AsFloat;
                        float[] samples = dense["m_SampleArray.Array"].Children.Select(c => c.AsFloat).ToArray();
                        for (int fi = 0; fi < frameCount; fi++)
                        {
                            float time = begin + fi / rate;
                            int frameOffset = (int)(fi * curveCount);
                            for (int ci = 0; ci < curveCount;)
                                ReadCurve(clip, bPath, bAttr, bType, cum, (int)(streamCount + ci), time, samples, frameOffset, ref ci, ref maxKey);
                        }

                        var cons = cl["m_ConstantClip.data.Array"];
                        if (!cons.IsDummy && cons.Children.Count > 0)
                        {
                            float[] cdata = cons.Children.Select(c => c.AsFloat).ToArray();
                            float time2 = 0f;
                            for (int pass = 0; pass < 2; pass++)
                            {
                                for (int ci = 0; ci < cdata.Length;)
                                    ReadCurve(clip, bPath, bAttr, bType, cum, (int)(streamCount + curveCount + ci), time2, cdata, 0, ref ci, ref maxKey);
                                time2 = stop;
                            }
                        }
                    }
                }

                foreach (var t in clip.ByPath.Values) t.Sort();
                foreach (var t in clip.ByHash.Values) t.Sort();
                clip.Length = Math.Max(stop, maxKey);
                if (clip.TrackCount == 0)
                {
                    error = "This clip has no bone curves (humanoid muscle clips can't be played yet).";
                    return null;
                }
                if (clip.Length <= 0) clip.Length = 1f;
                return clip;
            }
            catch (Exception ex)
            {
                error = "Clip decode failed: " + ex.Message;
                return null;
            }
        }

        private static void ReadCurve(AnimClipData clip, uint[] bPath, uint[] bAttr, int[] bType, int[] cum,
            int index, float time, float[] data, int offset, ref int ci, ref float maxKey)
        {
            int b = -1;
            for (int i = 0; i < cum.Length; i++)
                if (cum[i] > index) { b = i; break; }
            if (b < 0 || bType[b] != 4) { ci++; return; }

            AnimTrack tr = ByHashTrack(clip, bPath[b]);
            maxKey = Math.Max(maxKey, time);
            switch (bAttr[b])
            {
                case 1:
                {
                    float x = data[ci++ + offset], y = data[ci++ + offset], z = data[ci++ + offset];
                    tr.Pos.Add(new KeyV3 { T = time, V = new Vector3(x, y, z) });
                    break;
                }
                case 2:
                {
                    float x = data[ci++ + offset], y = data[ci++ + offset], z = data[ci++ + offset], w = data[ci++ + offset];
                    tr.Rot.Add(new KeyQ { T = time, Q = new Quaternion(x, y, z, w) });
                    break;
                }
                case 3:
                {
                    float x = data[ci++ + offset], y = data[ci++ + offset], z = data[ci++ + offset];
                    tr.Scale.Add(new KeyV3 { T = time, V = new Vector3(x, y, z) });
                    break;
                }
                case 4:
                {
                    float x = data[ci++ + offset], y = data[ci++ + offset], z = data[ci++ + offset];
                    tr.Rot.Add(new KeyQ { T = time, Q = Euler(x, y, z) });
                    break;
                }
                default:
                    ci++;
                    break;
            }
        }
    }
}
