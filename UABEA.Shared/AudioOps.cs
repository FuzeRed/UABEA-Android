using AssetsTools.NET;
using AssetsTools.NET.Extra;
using Fmod5Sharp;
using Fmod5Sharp.FmodTypes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace UABEAvalonia
{
    public enum AudioFormat { PCM, Vorbis, ADPCM, MP3, VAG, HEVAG, XMA, AAC, GCADPCM, ATRAC9 }

    // AudioClip export (FSB5 -> wav/ogg/...) and replacement (wav/ogg/mp3 -> PCM16 FSB5).
    public static class AudioOps
    {
        public static string GetExtension(AudioFormat format) => format switch
        {
            AudioFormat.PCM => "wav",
            AudioFormat.Vorbis => "ogg",
            AudioFormat.ADPCM => "wav",
            AudioFormat.MP3 => "mp3",
            AudioFormat.AAC => "aac",
            AudioFormat.GCADPCM => "wav",
            _ => "dat"
        };

        public static string ExtensionFor(UabeaSession s, AssetRow row)
        {
            try
            {
                AssetTypeValueField? bf = s.Workspace?.GetBaseField(row.Cont);
                if (bf != null && !bf["m_CompressionFormat"].IsDummy)
                    return GetExtension((AudioFormat)bf["m_CompressionFormat"].AsInt);
            }
            catch { }
            return "wav";
        }

        private static string ResourceFileName(string source)
        {
            string p = source;
            if (p.StartsWith("archive:/")) p = p.Substring(9);
            return Path.GetFileName(p);
        }

        private static byte[] ReadAll(Stream st)
        {
            st.Position = 0;
            using var ms = new MemoryStream();
            st.CopyTo(ms);
            return ms.ToArray();
        }

        private static bool GetAudioBytes(UabeaSession s, AssetTypeValueField bf, AssetRow row, out byte[] data, out string? error)
        {
            data = Array.Empty<byte>();
            error = null;
            string source = bf["m_Resource.m_Source"].AsString;
            ulong offset = bf["m_Resource.m_Offset"].AsULong;
            ulong size = bf["m_Resource.m_Size"].AsULong;

            if (string.IsNullOrEmpty(source))
            {
                error = "This clip stores its audio inline (old Unity version). Not supported yet.";
                return false;
            }
            if (row.Cont.FileInstance.parentBundle == null)
            {
                error = "The audio lives in an external .resS file. Open the clip from inside its bundle.";
                return false;
            }

            string resName = ResourceFileName(source);
            var item = s.BundleWorkspace.Files.FirstOrDefault(f => f.Name == resName);
            if (item != null)
            {
                byte[] all = ReadAll(item.Stream);
                if ((long)offset + (long)size > all.LongLength) { error = "Audio range is outside its .resS file."; return false; }
                data = new byte[size];
                Array.Copy(all, (long)offset, data, 0, (long)size);
                return true;
            }
            error = "Could not find " + resName + " inside the bundle.";
            return false;
        }

        // ---------------- export ----------------

        public static bool Export(UabeaSession s, AssetRow row, Stream dest, out string? error)
        {
            error = null;
            try
            {
                AssetTypeValueField? bf = s.Workspace!.GetBaseField(row.Cont);
                if (bf == null) { error = "Asset failed to deserialize."; return false; }
                if (!GetAudioBytes(s, bf, row, out byte[] fsb, out error)) return false;

                if (!FsbLoader.TryLoadFsbFromByteArray(fsb, out FmodSoundBank? bank) || bank == null || bank.Samples.Count == 0)
                {
                    error = "Could not read this audio (unsupported or corrupted FSB5).";
                    return false;
                }
                bank.Samples[0].RebuildAsStandardFileFormat(out byte[] sampleData, out string sampleExt);
                if (sampleExt.ToLowerInvariant() == "wav")
                    FixWav(ref sampleData);
                dest.Write(sampleData, 0, sampleData.Length);
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        // Fmod5Sharp writes a slightly malformed WAV header; this repairs it.
        private static void FixWav(ref byte[] wavData)
        {
            int origLength = wavData.Length;
            if (origLength < 46) return;
            for (int i = 36; i < origLength - 2; i++)
                wavData[i] = wavData[i + 2];
            Array.Resize(ref wavData, origLength - 2);
            BitConverter.GetBytes(wavData.Length - 8).CopyTo(wavData, 4);
            BitConverter.GetBytes(16).CopyTo(wavData, 16);
            BitConverter.GetBytes(wavData.Length - 44).CopyTo(wavData, 40);
        }

        // ---------------- import / replace ----------------

        public static bool Import(UabeaSession s, AssetRow row, Stream src, string? fileName, out string? error)
        {
            error = null;
            try
            {
                using var ms = new MemoryStream();
                src.CopyTo(ms);
                byte[] file = ms.ToArray();

                if (!Decode(file, out short[] pcm, out int channels, out int rate, out error))
                    return false;
                if (channels < 1 || channels > 2)
                {
                    error = $"The audio has {channels} channels. Only mono and stereo are supported.";
                    return false;
                }
                if (pcm.Length == 0) { error = "The audio file contains no samples."; return false; }

                AssetTypeValueField? bf = s.Workspace!.GetBaseField(row.Cont);
                if (bf == null) { error = "Asset failed to deserialize."; return false; }

                string source = bf["m_Resource.m_Source"].AsString;
                ulong oldOffset = bf["m_Resource.m_Offset"].AsULong;
                ulong oldSize = bf["m_Resource.m_Size"].AsULong;
                if (string.IsNullOrEmpty(source))
                {
                    error = "This clip stores its audio inline (old Unity version). Not supported yet.";
                    return false;
                }
                if (row.Cont.FileInstance.parentBundle == null)
                {
                    error = "The audio lives in an external .resS file. Open the clip from inside its bundle.";
                    return false;
                }

                string resName = ResourceFileName(source);
                var item = s.BundleWorkspace.Files.FirstOrDefault(f => f.Name == resName);
                if (item == null) { error = "Could not find " + resName + " inside the bundle."; return false; }

                byte[] fsb = BuildFsb5Pcm16(pcm, channels, rate);
                byte[] res = ReadAll(item.Stream);

                long newOffset;
                byte[] outRes;
                if ((long)oldSize >= fsb.Length && (long)oldOffset + (long)oldSize <= res.LongLength)
                {
                    // fits in the old slot: overwrite in place, keeps the .resS size unchanged
                    outRes = (byte[])res.Clone();
                    Array.Clear(outRes, (int)oldOffset, (int)oldSize);
                    Array.Copy(fsb, 0, outRes, (long)oldOffset, fsb.Length);
                    newOffset = (long)oldOffset;
                }
                else
                {
                    // append at a 16-byte aligned position
                    long start = (res.LongLength + 15) & ~15L;
                    outRes = new byte[start + fsb.Length];
                    Array.Copy(res, outRes, res.LongLength);
                    Array.Copy(fsb, 0, outRes, start, fsb.Length);
                    newOffset = start;
                }

                SetInt(bf, "m_Channels", channels);
                SetInt(bf, "m_Frequency", rate);
                SetInt(bf, "m_BitsPerSample", 16);
                SetInt(bf, "m_CompressionFormat", (int)AudioFormat.PCM);
                SetInt(bf, "m_SubsoundIndex", 0);
                if (!bf["m_Length"].IsDummy)
                    bf["m_Length"].AsFloat = (pcm.Length / channels) / (float)rate;
                bf["m_Resource.m_Offset"].AsULong = (ulong)newOffset;
                bf["m_Resource.m_Size"].AsULong = (ulong)fsb.Length;

                byte[] saved = bf.WriteToByteArray();
                s.BundleWorkspace.AddOrReplaceFile(new MemoryStream(outRes), item.Name, false);
                s.ReplaceAssetData(row, saved);
                return true;
            }
            catch (Exception ex) { error = "Audio import failed: " + ex.Message; return false; }
        }

        private static void SetInt(AssetTypeValueField bf, string name, int value)
        {
            AssetTypeValueField f = bf[name];
            if (!f.IsDummy) f.AsInt = value;
        }

        // ---------------- decoding (wav / ogg / mp3 -> 16-bit PCM) ----------------

        private static bool Decode(byte[] f, out short[] pcm, out int channels, out int rate, out string? error)
        {
            pcm = Array.Empty<short>();
            channels = 0;
            rate = 0;
            error = null;

            if (f.Length < 12) { error = "File is too small to be audio."; return false; }

            if (f[0] == 'R' && f[1] == 'I' && f[2] == 'F' && f[3] == 'F' && f[8] == 'W' && f[9] == 'A' && f[10] == 'V' && f[11] == 'E')
                return DecodeWav(f, out pcm, out channels, out rate, out error);

            if (f[0] == 'O' && f[1] == 'g' && f[2] == 'g' && f[3] == 'S')
                return DecodeOgg(f, out pcm, out channels, out rate, out error);

            bool id3 = f[0] == 'I' && f[1] == 'D' && f[2] == '3';
            bool sync = f[0] == 0xFF && (f[1] & 0xE0) == 0xE0;
            if (id3 || sync)
                return DecodeMp3(f, out pcm, out channels, out rate, out error);

            error = "Unsupported audio file. Use WAV, OGG (Vorbis) or MP3.";
            return false;
        }

        private static short FloatToShort(float v)
        {
            if (v > 1f) v = 1f;
            if (v < -1f) v = -1f;
            return (short)Math.Round(v * 32767f);
        }

        private static bool DecodeWav(byte[] f, out short[] pcm, out int channels, out int rate, out string? error)
        {
            pcm = Array.Empty<short>();
            channels = 0;
            rate = 0;
            error = null;

            int tag = 0, bits = 0;
            int dataStart = -1, dataLen = 0;
            int pos = 12;
            while (pos + 8 <= f.Length)
            {
                string id = System.Text.Encoding.ASCII.GetString(f, pos, 4);
                long len = BitConverter.ToUInt32(f, pos + 4);
                int body = pos + 8;
                if (id == "fmt " && body + 16 <= f.Length)
                {
                    tag = BitConverter.ToUInt16(f, body);
                    channels = BitConverter.ToUInt16(f, body + 2);
                    rate = (int)BitConverter.ToUInt32(f, body + 4);
                    bits = BitConverter.ToUInt16(f, body + 14);
                    if (tag == 0xFFFE && len >= 26 && body + 26 <= f.Length)
                        tag = BitConverter.ToUInt16(f, body + 24); // extensible: sub-format
                }
                else if (id == "data")
                {
                    dataStart = body;
                    dataLen = (int)Math.Min(len, f.Length - body); // some writers put a bogus size here
                    break;
                }
                long next = body + len + (len & 1);
                if (next > f.Length) break;
                pos = (int)next;
            }
            if (dataStart < 0 || channels == 0 || rate == 0) { error = "Invalid WAV file."; return false; }

            int bytesPer = bits / 8;
            if (bytesPer == 0) { error = "Invalid WAV bit depth."; return false; }
            int count = dataLen / bytesPer;
            count -= count % channels;
            pcm = new short[count];

            for (int i = 0; i < count; i++)
            {
                int o = dataStart + i * bytesPer;
                if (tag == 1 && bits == 16) pcm[i] = BitConverter.ToInt16(f, o);
                else if (tag == 1 && bits == 8) pcm[i] = (short)((f[o] - 128) << 8);
                else if (tag == 1 && bits == 24) pcm[i] = (short)((f[o + 1]) | (f[o + 2] << 8));
                else if (tag == 1 && bits == 32) pcm[i] = (short)(BitConverter.ToInt32(f, o) >> 16);
                else if (tag == 3 && bits == 32) pcm[i] = FloatToShort(BitConverter.ToSingle(f, o));
                else { error = $"Unsupported WAV format (tag {tag}, {bits}-bit). Use 8/16/24/32-bit PCM or 32-bit float."; pcm = Array.Empty<short>(); return false; }
            }
            return true;
        }

        private static bool DecodeOgg(byte[] f, out short[] pcm, out int channels, out int rate, out string? error)
        {
            error = null;
            using var ms = new MemoryStream(f);
            using var reader = new NVorbis.VorbisReader(ms, false);
            channels = reader.Channels;
            rate = reader.SampleRate;
            var list = new List<short>(1 << 20);
            var buf = new float[16384 - (16384 % Math.Max(1, channels))];
            int n;
            while ((n = reader.ReadSamples(buf, 0, buf.Length)) > 0)
                for (int i = 0; i < n; i++) list.Add(FloatToShort(buf[i]));
            pcm = list.ToArray();
            return true;
        }

        private static bool DecodeMp3(byte[] f, out short[] pcm, out int channels, out int rate, out string? error)
        {
            error = null;
            using var ms = new MemoryStream(f);
            using var mp3 = new NLayer.MpegFile(ms);
            channels = mp3.Channels;
            rate = mp3.SampleRate;
            var list = new List<short>(1 << 20);
            var buf = new float[16384 - (16384 % Math.Max(1, channels))];
            int n;
            while ((n = mp3.ReadSamples(buf, 0, buf.Length)) > 0)
                for (int i = 0; i < n; i++) list.Add(FloatToShort(buf[i]));
            pcm = list.ToArray();
            return true;
        }

        // ---------------- FSB5 writer (single PCM16 sample) ----------------

        private static readonly int[] FsbRates = { 0, 8000, 11000, 11025, 16000, 22050, 24000, 32000, 44100, 48000 };

        private static byte[] BuildFsb5Pcm16(short[] pcm, int channels, int rate)
        {
            int frames = pcm.Length / channels;
            var data = new byte[pcm.Length * 2];
            for (int i = 0; i < pcm.Length; i++)
            {
                data[i * 2] = (byte)(pcm[i] & 0xFF);
                data[i * 2 + 1] = (byte)((pcm[i] >> 8) & 0xFF);
            }

            int freqIndex = Array.IndexOf(FsbRates, rate);
            bool needFreqChunk = freqIndex <= 0;
            if (needFreqChunk) freqIndex = 0;

            int sampleHeaderSize = 8 + (needFreqChunk ? 8 : 0);
            int dataPadded = (data.Length + 31) & ~31;

            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write(new byte[] { (byte)'F', (byte)'S', (byte)'B', (byte)'5' });
            w.Write(1);                 // version
            w.Write(1);                 // number of samples
            w.Write(sampleHeaderSize);  // sample headers size
            w.Write(0);                 // name table size
            w.Write(dataPadded);        // data size
            w.Write(2);                 // mode: PCM16
            w.Write(new byte[8]);       // zero
            w.Write(new byte[16]);      // hash
            w.Write(new byte[8]);       // unknown

            ulong header = 0;
            if (needFreqChunk) header |= 1UL;              // has extra chunk
            header |= (ulong)freqIndex << 1;               // frequency table index
            if (channels == 2) header |= 1UL << 5;         // two channels
            // data offset (28 bits at bit 6) stays 0
            header |= (ulong)frames << 34;                 // sample count
            w.Write(header);

            if (needFreqChunk)
            {
                uint chunk = (4u << 1) | (2u << 25);       // size 4, type 2 (frequency), last chunk
                w.Write(chunk);
                w.Write(rate);
            }

            w.Write(data);
            w.Write(new byte[dataPadded - data.Length]);
            w.Flush();
            return ms.ToArray();
        }
    }
}
