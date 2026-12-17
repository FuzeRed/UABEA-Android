using System;
using System.Numerics;
using System.Threading.Tasks;

namespace UABEAvalonia
{
    public class OrbitCamera
    {
        public float Yaw = 2.6f;       // radians
        public float Pitch = 0.25f;
        public float Distance = 3f;
        public Vector3 Target;
    }

    // Small CPU triangle rasteriser: z-buffer, per-vertex lighting from the camera, perspective-correct textures.
    // Rows are split into bands that run in parallel.
    public class SoftRenderer
    {
        private float[] sx = Array.Empty<float>(), sy = Array.Empty<float>(), sz = Array.Empty<float>(), siw = Array.Empty<float>(), sl = Array.Empty<float>();
        private float[] zbuf = Array.Empty<float>();
        private int[] tMinY = Array.Empty<int>(), tMaxY = Array.Empty<int>();
        private bool[] tOk = Array.Empty<bool>();

        public void Render(ViewScene sc, Vector3[] pos, Vector3[] nrm, OrbitCamera cam, int w, int h, int[] pixels)
        {
            int nv = sc.TotalVerts;
            if (sx.Length != nv) { sx = new float[nv]; sy = new float[nv]; sz = new float[nv]; siw = new float[nv]; sl = new float[nv]; }
            if (zbuf.Length != w * h) zbuf = new float[w * h];
            int nt = sc.Tris.Length;
            if (tOk.Length != nt) { tMinY = new int[nt]; tMaxY = new int[nt]; tOk = new bool[nt]; }

            // background
            for (int y = 0; y < h; y++)
            {
                int c = Lerp(0x2B323A, 0x14171B, y / (float)h);
                int row = y * w;
                for (int x = 0; x < w; x++) pixels[row + x] = c;
            }
            Array.Fill(zbuf, float.MaxValue);

            float cp = (float)Math.Cos(cam.Pitch), sp = (float)Math.Sin(cam.Pitch);
            Vector3 eye = cam.Target + cam.Distance * new Vector3(cp * (float)Math.Sin(cam.Yaw), sp, cp * (float)Math.Cos(cam.Yaw));
            // the scene is mirrored into render space (X negated), so the target mirrors too
            Matrix4x4 view = Matrix4x4.CreateLookAt(eye, cam.Target, Vector3.UnitY);
            Matrix4x4 proj = Matrix4x4.CreatePerspectiveFieldOfView(0.8f, w / (float)h, Math.Max(0.001f, cam.Distance * 0.02f), cam.Distance * 30f);
            Matrix4x4 vp = view * proj;

            for (int i = 0; i < nv; i++)
            {
                Vector4 c = Vector4.Transform(new Vector4(pos[i], 1f), vp);
                float iw = c.W > 1e-6f ? 1f / c.W : 0f;
                sx[i] = (c.X * iw * 0.5f + 0.5f) * w;
                sy[i] = (1f - (c.Y * iw * 0.5f + 0.5f)) * h;
                sz[i] = c.Z * iw;
                siw[i] = c.W > 1e-6f ? iw : -1f; // negative marks "behind the camera"
                Vector3 l = eye - pos[i];
                float ll = l.Length();
                if (ll > 1e-8f) l /= ll;
                sl[i] = 0.28f + 0.72f * Math.Abs(Vector3.Dot(nrm[i], l));
            }

            var tris = sc.Tris;
            for (int t = 0; t < nt; t++)
            {
                int a = tris[t].A, b = tris[t].B, c = tris[t].C;
                if (siw[a] <= 0 || siw[b] <= 0 || siw[c] <= 0) { tOk[t] = false; continue; }
                float minY = Math.Min(sy[a], Math.Min(sy[b], sy[c])), maxY = Math.Max(sy[a], Math.Max(sy[b], sy[c]));
                float minX = Math.Min(sx[a], Math.Min(sx[b], sx[c])), maxX = Math.Max(sx[a], Math.Max(sx[b], sx[c]));
                if (maxY < 0 || minY >= h || maxX < 0 || minX >= w) { tOk[t] = false; continue; }
                tOk[t] = true;
                tMinY[t] = Math.Max(0, (int)minY);
                tMaxY[t] = Math.Min(h - 1, (int)maxY);
            }

            int bands = Math.Max(1, Math.Min(Environment.ProcessorCount, 8));
            int bandH = (h + bands - 1) / bands;
            var materials = sc.Materials;
            Parallel.For(0, bands, band =>
            {
                int y0 = band * bandH, y1 = Math.Min(h - 1, y0 + bandH - 1);
                for (int t = 0; t < nt; t++)
                {
                    if (!tOk[t] || tMaxY[t] < y0 || tMinY[t] > y1) continue;
                    int ia = tris[t].A, ib = tris[t].B, ic = tris[t].C;
                    float x0 = sx[ia], y0f = sy[ia], x1 = sx[ib], y1f = sy[ib], x2 = sx[ic], y2f = sy[ic];
                    float area = (x1 - x0) * (y2f - y0f) - (y1f - y0f) * (x2 - x0);
                    if (Math.Abs(area) < 1e-6f) continue;
                    float inv = 1f / area;

                    int minX = Math.Max(0, (int)Math.Min(x0, Math.Min(x1, x2)));
                    int maxX = Math.Min(w - 1, (int)Math.Max(x0, Math.Max(x1, x2)));
                    int ys = Math.Max(y0, tMinY[t]), ye = Math.Min(y1, tMaxY[t]);

                    VMaterial? mat = tris[t].Mat >= 0 && tris[t].Mat < materials.Count ? materials[tris[t].Mat] : null;
                    Vector3 baseCol = mat?.Color ?? new Vector3(0.8f);
                    int[]? tex = mat?.Tex;
                    int tw = mat?.TexW ?? 0, th = mat?.TexH ?? 0;
                    bool cutout = mat?.Cutout ?? false;

                    float z0 = sz[ia], z1 = sz[ib], z2 = sz[ic];
                    float w0 = siw[ia], w1 = siw[ib], w2 = siw[ic];
                    float l0 = sl[ia], l1 = sl[ib], l2 = sl[ic];
                    float u0 = sc.U[ia] * w0, u1 = sc.U[ib] * w1, u2 = sc.U[ic] * w2;
                    float v0 = sc.V[ia] * w0, v1 = sc.V[ib] * w1, v2 = sc.V[ic] * w2;

                    for (int y = ys; y <= ye; y++)
                    {
                        float py = y + 0.5f;
                        for (int x = minX; x <= maxX; x++)
                        {
                            float px = x + 0.5f;
                            float e0 = ((x2 - x1) * (py - y1f) - (y2f - y1f) * (px - x1)) * inv;
                            float e1 = ((x0 - x2) * (py - y2f) - (y0f - y2f) * (px - x2)) * inv;
                            float e2 = ((x1 - x0) * (py - y0f) - (y1f - y0f) * (px - x0)) * inv;
                            if (e0 < 0 || e1 < 0 || e2 < 0) continue;

                            float z = e0 * z0 + e1 * z1 + e2 * z2;
                            int idx = y * w + x;
                            if (z >= zbuf[idx]) continue;

                            float light = e0 * l0 + e1 * l1 + e2 * l2;
                            float r = baseCol.X, g = baseCol.Y, bl = baseCol.Z;
                            if (tex != null)
                            {
                                float iw = e0 * w0 + e1 * w1 + e2 * w2;
                                float u = (e0 * u0 + e1 * u1 + e2 * u2) / iw;
                                float v = (e0 * v0 + e1 * v1 + e2 * v2) / iw;
                                u -= (float)Math.Floor(u); v -= (float)Math.Floor(v);
                                int tx = Math.Min(tw - 1, (int)(u * tw));
                                int ty = Math.Min(th - 1, (int)((1f - v) * th));
                                int texel = tex[ty * tw + tx];
                                if (cutout && (texel >> 24 & 0xFF) < 110) continue;
                                r *= ((texel >> 16) & 0xFF) / 255f;
                                g *= ((texel >> 8) & 0xFF) / 255f;
                                bl *= (texel & 0xFF) / 255f;
                            }
                            zbuf[idx] = z;
                            int R = Math.Min(255, (int)(r * light * 255f)), G = Math.Min(255, (int)(g * light * 255f)), B = Math.Min(255, (int)(bl * light * 255f));
                            pixels[idx] = (0xFF << 24) | (R << 16) | (G << 8) | B;
                        }
                    }
                }
            });
        }

        private static int Lerp(int a, int b, float t)
        {
            int ar = (a >> 16) & 255, ag = (a >> 8) & 255, ab = a & 255;
            int br = (b >> 16) & 255, bg = (b >> 8) & 255, bb = b & 255;
            return (0xFF << 24) | ((int)(ar + (br - ar) * t) << 16) | ((int)(ag + (bg - ag) * t) << 8) | (int)(ab + (bb - ab) * t);
        }
    }
}
