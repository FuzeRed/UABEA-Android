using AssetsTools.NET;
using AssetsTools.NET.Extra;
using AssetsTools.NET.Texture;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace UABEAvalonia
{
    public class TextureInfo
    {
        public int Width { get; set; }
        public int Height { get; set; }
        public int Mips { get; set; }
        public string Format { get; set; } = "";
        public override string ToString() => $"{Width}x{Height}, {Format}, {Mips} mip(s)";
    }

    // Managed-only texture support (no PVRTexLib / crunch / ISPC on Android yet).
    //  - decode: everything AssetRipper.TextureDecoder handles (DXT/BC, ETC, ASTC, PVRTC, uncompressed)
    //  - encode: RGBA32, ARGB32, BGRA32, RGB24, Alpha8, R8, RGB565, ARGB4444, RGBA4444, DXT1, DXT5
    public static class TextureOps
    {
        public const int Texture2DClassId = 28;

        private static AssetTypeValueField? GetByteArrayTexture(AssetWorkspace ws, AssetContainer tex)
        {
            AssetTypeTemplateField textureTemp = ws.GetTemplateField(tex);
            AssetTypeTemplateField? imageData = textureTemp.Children.FirstOrDefault(f => f.Name == "image data");
            if (imageData == null)
                return null;
            imageData.ValueType = AssetValueType.ByteArray;

            AssetTypeTemplateField? platformBlob = textureTemp.Children.FirstOrDefault(f => f.Name == "m_PlatformBlob");
            if (platformBlob != null)
                platformBlob.Children[0].ValueType = AssetValueType.ByteArray;

            return textureTemp.MakeValue(tex.FileReader, tex.FilePosition);
        }

        // copies external .resS data out of the parent bundle
        private static bool FillStreamData(TextureFile texFile, AssetsFileInstance fileInst)
        {
            TextureFile.StreamingInfo streamInfo = texFile.m_StreamData;
            if (string.IsNullOrEmpty(streamInfo.path) || streamInfo.size == 0)
                return true;
            if (fileInst.parentBundle == null)
                return false;

            string searchPath = streamInfo.path;
            if (searchPath.StartsWith("archive:/"))
                searchPath = searchPath.Substring(9);
            searchPath = Path.GetFileName(searchPath);

            AssetBundleFile bundle = fileInst.parentBundle.file;
            AssetsFileReader reader = bundle.DataReader;
            foreach (AssetBundleDirectoryInfo info in bundle.BlockAndDirInfo.DirectoryInfos)
            {
                if (info.Name == searchPath)
                {
                    reader.Position = info.Offset + (long)streamInfo.offset;
                    texFile.pictureData = reader.ReadBytes((int)streamInfo.size);
                    return true;
                }
            }
            return false;
        }

        private static bool IsCrunched(TextureFormat f) =>
            f == TextureFormat.DXT1Crunched || f == TextureFormat.DXT5Crunched ||
            f == TextureFormat.ETC_RGB4Crunched || f == TextureFormat.ETC2_RGBA8Crunched;

        public static Image<Rgba32>? Decode(UabeaSession s, AssetRow row, out TextureInfo? info, out string? error)
        {
            info = null;
            error = null;
            try
            {
                if (s.Workspace == null || row.TypeId != Texture2DClassId) { error = "Not a Texture2D."; return null; }
                AssetTypeValueField? bf = GetByteArrayTexture(s.Workspace, row.Cont);
                if (bf == null) { error = "Texture has no image data field."; return null; }

                TextureFile tex = TextureFile.ReadTextureFile(bf);
                var fmt = (TextureFormat)tex.m_TextureFormat;
                info = new TextureInfo { Width = tex.m_Width, Height = tex.m_Height, Mips = tex.m_MipCount, Format = fmt.ToString() };

                if (IsCrunched(fmt)) { error = $"{fmt} (crunched) needs a native decoder, not available on Android yet."; return null; }

                AssetTypeValueField blob = bf["m_PlatformBlob"];
                if (!blob.IsDummy && blob["Array"].AsByteArray.Length != 0 && row.Cont.FileInstance.file.Metadata.TargetPlatform == 38)
                { error = "Nintendo Switch swizzled textures aren't supported yet."; return null; }

                if (!FillStreamData(tex, row.Cont.FileInstance))
                { error = "This texture's data is in an external .resS file that isn't available (open it from inside its bundle)."; return null; }

                byte[] data = tex.pictureData;
                if (data == null || data.Length == 0) { error = "Texture has no pixel data."; return null; }

                byte[] bgra = TextureFile.DecodeManaged(data, fmt, tex.m_Width, tex.m_Height);
                if (bgra == null) { error = $"Format {fmt} can't be decoded on Android yet."; return null; }

                for (int i = 0; i + 3 < bgra.Length; i += 4)
                {
                    byte t = bgra[i];
                    bgra[i] = bgra[i + 2];
                    bgra[i + 2] = t;
                }

                Image<Rgba32> image = Image.LoadPixelData<Rgba32>(bgra, tex.m_Width, tex.m_Height);
                image.Mutate(i => i.Flip(FlipMode.Vertical));
                return image;
            }
            catch (Exception ex)
            {
                error = "Decode failed: " + ex.Message;
                return null;
            }
        }

        public static bool ExportPng(UabeaSession s, AssetRow row, Stream dest, out string? error)
        {
            using Image<Rgba32>? img = Decode(s, row, out _, out error);
            if (img == null) return false;
            try
            {
                using var ms = new MemoryStream();
                img.SaveAsPng(ms);
                ms.Position = 0;
                ms.CopyTo(dest);
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        // PNG bytes scaled down for on-screen preview
        public static byte[]? GetPreviewPng(UabeaSession s, AssetRow row, int maxSize, out TextureInfo? info, out string? error)
        {
            using Image<Rgba32>? img = Decode(s, row, out info, out error);
            if (img == null) return null;
            try
            {
                if (img.Width > maxSize || img.Height > maxSize)
                    img.Mutate(i => i.Resize(new ResizeOptions { Mode = ResizeMode.Max, Size = new Size(maxSize, maxSize) }));
                using var ms = new MemoryStream();
                img.SaveAsPng(ms);
                return ms.ToArray();
            }
            catch (Exception ex) { error = ex.Message; return null; }
        }

        public static bool IsEncodable(TextureFormat f) => f switch
        {
            TextureFormat.RGBA32 or TextureFormat.ARGB32 or TextureFormat.BGRA32 or TextureFormat.RGB24 or
            TextureFormat.Alpha8 or TextureFormat.R8 or TextureFormat.RGB565 or
            TextureFormat.ARGB4444 or TextureFormat.RGBA4444 or
            TextureFormat.DXT1 or TextureFormat.DXT5 => true,
            _ => false
        };

        // Replaces the image but keeps the texture's current format.
        public static bool ImportImage(UabeaSession s, AssetRow row, Stream src, out string? error)
        {
            error = null;
            try
            {
                if (s.Workspace == null || row.TypeId != Texture2DClassId) { error = "Not a Texture2D."; return false; }
                AssetTypeValueField? bf = GetByteArrayTexture(s.Workspace, row.Cont);
                if (bf == null) { error = "Texture has no image data field."; return false; }

                var fmt = (TextureFormat)bf["m_TextureFormat"].AsInt;
                if (!IsEncodable(fmt))
                {
                    error = $"Importing into {fmt} needs a native encoder, not available on Android yet. " +
                            "Supported: RGBA32, ARGB32, BGRA32, RGB24, Alpha8, R8, RGB565, ARGB4444, RGBA4444, DXT1, DXT5.";
                    return false;
                }

                AssetTypeValueField blob = bf["m_PlatformBlob"];
                if (!blob.IsDummy && blob["Array"].AsByteArray.Length != 0 && row.Cont.FileInstance.file.Metadata.TargetPlatform == 38)
                { error = "Nintendo Switch swizzled textures aren't supported yet."; return false; }

                using Image<Rgba32> image = Image.Load<Rgba32>(src);
                int width = image.Width, height = image.Height;

                int mips = 1;
                if (width == bf["m_Width"].AsInt && height == bf["m_Height"].AsInt)
                    mips = Math.Max(1, bf["m_MipCount"].IsDummy ? 1 : bf["m_MipCount"].AsInt);
                else if (IsPo2(width) && IsPo2(height))
                    mips = Math.Max(1, (int)Math.Log2(Math.Max(width, height)) + 1);
                if (mips > 1 && (width != height || !IsPo2(width)))
                    mips = 1;

                image.Mutate(i => i.Flip(FlipMode.Vertical));

                var all = new MemoryStream();
                for (int level = 0; level < mips; level++)
                {
                    int w = Math.Max(1, width >> level), h = Math.Max(1, height >> level);
                    Image<Rgba32> levelImg = image;
                    bool dispose = false;
                    if (level > 0)
                    {
                        levelImg = image.Clone(i => i.Resize(w, h));
                        dispose = true;
                    }
                    byte[] enc = Encode(levelImg, w, h, fmt);
                    all.Write(enc, 0, enc.Length);
                    if (dispose) levelImg.Dispose();
                }
                byte[] encImageBytes = all.ToArray();

                AssetTypeValueField streamData = bf["m_StreamData"];
                streamData["offset"].AsInt = 0;
                streamData["size"].AsInt = 0;
                streamData["path"].AsString = "";

                if (!bf["m_MipCount"].IsDummy) bf["m_MipCount"].AsInt = mips;
                bf["m_TextureFormat"].AsInt = (int)fmt;
                if (!bf["m_CompleteImageSize"].IsDummy) bf["m_CompleteImageSize"].AsInt = encImageBytes.Length;
                bf["m_Width"].AsInt = width;
                bf["m_Height"].AsInt = height;

                AssetTypeValueField imageData = bf["image data"];
                imageData.Value.ValueType = AssetValueType.ByteArray;
                imageData.TemplateField.ValueType = AssetValueType.ByteArray;
                imageData.AsByteArray = encImageBytes;

                byte[] saved = bf.WriteToByteArray();
                s.ReplaceAssetData(row, saved);
                return true;
            }
            catch (Exception ex)
            {
                error = "Import failed: " + ex.Message;
                return false;
            }
        }

        private static bool IsPo2(int n) => n > 0 && (n & (n - 1)) == 0;

        // ---------------- managed encoders ----------------

        private static byte[] Encode(Image<Rgba32> img, int w, int h, TextureFormat fmt)
        {
            var px = new Rgba32[w * h];
            img.CopyPixelDataTo(px);

            switch (fmt)
            {
                case TextureFormat.RGBA32:
                {
                    var o = new byte[w * h * 4];
                    for (int i = 0; i < px.Length; i++) { o[i * 4] = px[i].R; o[i * 4 + 1] = px[i].G; o[i * 4 + 2] = px[i].B; o[i * 4 + 3] = px[i].A; }
                    return o;
                }
                case TextureFormat.ARGB32:
                {
                    var o = new byte[w * h * 4];
                    for (int i = 0; i < px.Length; i++) { o[i * 4] = px[i].A; o[i * 4 + 1] = px[i].R; o[i * 4 + 2] = px[i].G; o[i * 4 + 3] = px[i].B; }
                    return o;
                }
                case TextureFormat.BGRA32:
                {
                    var o = new byte[w * h * 4];
                    for (int i = 0; i < px.Length; i++) { o[i * 4] = px[i].B; o[i * 4 + 1] = px[i].G; o[i * 4 + 2] = px[i].R; o[i * 4 + 3] = px[i].A; }
                    return o;
                }
                case TextureFormat.RGB24:
                {
                    var o = new byte[w * h * 3];
                    for (int i = 0; i < px.Length; i++) { o[i * 3] = px[i].R; o[i * 3 + 1] = px[i].G; o[i * 3 + 2] = px[i].B; }
                    return o;
                }
                case TextureFormat.Alpha8:
                {
                    var o = new byte[w * h];
                    for (int i = 0; i < px.Length; i++) o[i] = px[i].A;
                    return o;
                }
                case TextureFormat.R8:
                {
                    var o = new byte[w * h];
                    for (int i = 0; i < px.Length; i++) o[i] = px[i].R;
                    return o;
                }
                case TextureFormat.RGB565:
                {
                    var o = new byte[w * h * 2];
                    for (int i = 0; i < px.Length; i++)
                    {
                        ushort v = (ushort)(((px[i].R >> 3) << 11) | ((px[i].G >> 2) << 5) | (px[i].B >> 3));
                        o[i * 2] = (byte)(v & 0xFF);
                        o[i * 2 + 1] = (byte)(v >> 8);
                    }
                    return o;
                }
                case TextureFormat.ARGB4444:
                    return Encode4444(px, w, h, true);
                case TextureFormat.RGBA4444:
                    return Encode4444(px, w, h, false);
                case TextureFormat.DXT1:
                    return EncodeBlocks(px, w, h, false);
                case TextureFormat.DXT5:
                    return EncodeBlocks(px, w, h, true);
                default:
                    throw new NotSupportedException(fmt + " can't be encoded.");
            }
        }

        // 16-bit pixels, 4 bits per channel. Little-endian value layouts (same as AssetStudio's decoders):
        //   ARGB4444: A<<12 | R<<8 | G<<4 | B        RGBA4444: R<<12 | G<<8 | B<<4 | A
        // Colour channels use Floyd-Steinberg dithering so gradients (glows, shadows) don't band into 16 steps.
        private static byte[] Encode4444(Rgba32[] px, int w, int h, bool alphaFirst)
        {
            var o = new byte[w * h * 2];
            var err = new float[w * h * 3];

            static int Q(float v)
            {
                int q = (int)MathF.Round(v / 17f);
                return q < 0 ? 0 : q > 15 ? 15 : q;
            }

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    Rgba32 p = px[i];
                    float r = p.R + err[i * 3], g = p.G + err[i * 3 + 1], b = p.B + err[i * 3 + 2];
                    int qr = Q(r), qg = Q(g), qb = Q(b);
                    int qa = (p.A * 15 + 127) / 255;

                    if (p.A > 0) // fully transparent pixels carry no visible colour, so don't spread their error
                    {
                        float er = r - qr * 17f, eg = g - qg * 17f, eb = b - qb * 17f;
                        void Spread(int xx, int yy, float f)
                        {
                            if (xx < 0 || xx >= w || yy >= h) return;
                            int j = (yy * w + xx) * 3;
                            err[j] += er * f; err[j + 1] += eg * f; err[j + 2] += eb * f;
                        }
                        Spread(x + 1, y, 7f / 16f);
                        Spread(x - 1, y + 1, 3f / 16f);
                        Spread(x, y + 1, 5f / 16f);
                        Spread(x + 1, y + 1, 1f / 16f);
                    }

                    ushort v = alphaFirst
                        ? (ushort)((qa << 12) | (qr << 8) | (qg << 4) | qb)
                        : (ushort)((qr << 12) | (qg << 8) | (qb << 4) | qa);
                    o[i * 2] = (byte)(v & 0xFF);
                    o[i * 2 + 1] = (byte)(v >> 8);
                }
            }
            return o;
        }

        // Simple bounding-box block compressor (fast, decent quality; not a high-end encoder).
        private static byte[] EncodeBlocks(Rgba32[] px, int w, int h, bool dxt5)
        {
            int bw = Math.Max(1, (w + 3) / 4), bh = Math.Max(1, (h + 3) / 4);
            int blockBytes = dxt5 ? 16 : 8;
            var o = new byte[bw * bh * blockBytes];
            var block = new Rgba32[16];
            int pos = 0;
            for (int by = 0; by < bh; by++)
            {
                for (int bx = 0; bx < bw; bx++)
                {
                    for (int y = 0; y < 4; y++)
                        for (int x = 0; x < 4; x++)
                        {
                            int sx = Math.Min(w - 1, bx * 4 + x), sy = Math.Min(h - 1, by * 4 + y);
                            block[y * 4 + x] = px[sy * w + sx];
                        }
                    if (dxt5) { WriteAlphaBlock(block, o, pos); pos += 8; }
                    WriteColorBlock(block, o, pos, !dxt5);
                    pos += 8;
                }
            }
            return o;
        }

        private static ushort Pack565(int r, int g, int b) => (ushort)(((r >> 3) << 11) | ((g >> 2) << 5) | (b >> 3));

        private static void Unpack565(ushort c, out int r, out int g, out int b)
        {
            r = (c >> 11) & 31; r = (r << 3) | (r >> 2);
            g = (c >> 5) & 63; g = (g << 2) | (g >> 4);
            b = c & 31; b = (b << 3) | (b >> 2);
        }

        private static void WriteColorBlock(Rgba32[] block, byte[] o, int pos, bool allowAlpha)
        {
            int minR = 255, minG = 255, minB = 255, maxR = 0, maxG = 0, maxB = 0;
            bool hasTransparent = false;
            foreach (var p in block)
            {
                if (allowAlpha && p.A < 128) { hasTransparent = true; continue; }
                minR = Math.Min(minR, p.R); minG = Math.Min(minG, p.G); minB = Math.Min(minB, p.B);
                maxR = Math.Max(maxR, p.R); maxG = Math.Max(maxG, p.G); maxB = Math.Max(maxB, p.B);
            }
            if (minR > maxR) { minR = minG = minB = maxR = maxG = maxB = 0; }

            ushort c0 = Pack565(maxR, maxG, maxB), c1 = Pack565(minR, minG, minB);
            // DXT1 with transparency needs c0 <= c1 (3-colour mode); otherwise c0 > c1 (4-colour mode)
            if (hasTransparent) { if (c0 > c1) (c0, c1) = (c1, c0); }
            else if (c0 < c1) (c0, c1) = (c1, c0);

            Unpack565(c0, out int r0, out int g0, out int b0);
            Unpack565(c1, out int r1, out int g1, out int b1);
            var palR = new int[4]; var palG = new int[4]; var palB = new int[4];
            palR[0] = r0; palG[0] = g0; palB[0] = b0;
            palR[1] = r1; palG[1] = g1; palB[1] = b1;
            int count;
            if (c0 > c1)
            {
                palR[2] = (2 * r0 + r1) / 3; palG[2] = (2 * g0 + g1) / 3; palB[2] = (2 * b0 + b1) / 3;
                palR[3] = (r0 + 2 * r1) / 3; palG[3] = (g0 + 2 * g1) / 3; palB[3] = (b0 + 2 * b1) / 3;
                count = 4;
            }
            else
            {
                palR[2] = (r0 + r1) / 2; palG[2] = (g0 + g1) / 2; palB[2] = (b0 + b1) / 2;
                count = 3;
            }

            uint indices = 0;
            for (int i = 0; i < 16; i++)
            {
                var p = block[i];
                int best;
                if (allowAlpha && p.A < 128 && c0 <= c1) best = 3;
                else
                {
                    best = 0;
                    int bestD = int.MaxValue;
                    for (int k = 0; k < count; k++)
                    {
                        int dr = p.R - palR[k], dg = p.G - palG[k], db = p.B - palB[k];
                        int d = dr * dr + dg * dg + db * db;
                        if (d < bestD) { bestD = d; best = k; }
                    }
                }
                indices |= (uint)best << (2 * i);
            }
            o[pos] = (byte)(c0 & 0xFF); o[pos + 1] = (byte)(c0 >> 8);
            o[pos + 2] = (byte)(c1 & 0xFF); o[pos + 3] = (byte)(c1 >> 8);
            o[pos + 4] = (byte)indices; o[pos + 5] = (byte)(indices >> 8);
            o[pos + 6] = (byte)(indices >> 16); o[pos + 7] = (byte)(indices >> 24);
        }

        private static void WriteAlphaBlock(Rgba32[] block, byte[] o, int pos)
        {
            int a0 = 0, a1 = 255;
            foreach (var p in block) { a0 = Math.Max(a0, p.A); a1 = Math.Min(a1, p.A); }
            // 8-value mode needs alpha0 > alpha1
            if (a0 == a1) { if (a0 < 255) a0++; else a1--; }
            var pal = new int[8];
            pal[0] = a0; pal[1] = a1;
            for (int k = 1; k <= 6; k++) pal[k + 1] = ((7 - k) * a0 + k * a1) / 7;

            ulong bits = 0;
            for (int i = 0; i < 16; i++)
            {
                int best = 0, bestD = int.MaxValue;
                for (int k = 0; k < 8; k++)
                {
                    int d = Math.Abs(block[i].A - pal[k]);
                    if (d < bestD) { bestD = d; best = k; }
                }
                bits |= (ulong)best << (3 * i);
            }
            o[pos] = (byte)a0; o[pos + 1] = (byte)a1;
            for (int i = 0; i < 6; i++) o[pos + 2 + i] = (byte)(bits >> (8 * i));
        }
    }
}
