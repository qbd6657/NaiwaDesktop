using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace NaiwaCustom
{
    // The embedded PCM is queued directly to Windows. Image selection reads the
    // output device's sample position, without an AAC codec or a second clock.
    internal sealed class PcmAudio : IDisposable
    {
        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        struct Format
        {
            public ushort Tag, Channels;
            public uint SampleRate, BytesPerSecond;
            public ushort BlockAlign, BitsPerSample, ExtraSize;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Header
        {
            public IntPtr Data;
            public uint BufferLength, BytesRecorded;
            public UIntPtr User;
            public uint Flags, Loops;
            public IntPtr Next;
            public UIntPtr Reserved;
        }
        [StructLayout(LayoutKind.Explicit, Size = 12)]
        struct PositionInfo
        {
            [FieldOffset(0)] public uint Type;
            [FieldOffset(4)] public uint Value;
        }
        [DllImport("winmm.dll")] static extern uint waveOutOpen(out IntPtr handle, uint device, ref Format format, IntPtr callback, IntPtr instance, uint flags);
        [DllImport("winmm.dll")] static extern uint waveOutPrepareHeader(IntPtr handle, IntPtr header, uint size);
        [DllImport("winmm.dll")] static extern uint waveOutUnprepareHeader(IntPtr handle, IntPtr header, uint size);
        [DllImport("winmm.dll")] static extern uint waveOutWrite(IntPtr handle, IntPtr header, uint size);
        [DllImport("winmm.dll")] static extern uint waveOutReset(IntPtr handle);
        [DllImport("winmm.dll")] static extern uint waveOutClose(IntPtr handle);
        [DllImport("winmm.dll")] static extern uint waveOutGetPosition(IntPtr handle, ref PositionInfo position, uint size);
        [DllImport("winmm.dll")] static extern uint waveOutSetVolume(IntPtr handle, uint volume);
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern uint waveOutGetErrorText(uint error, StringBuilder text, uint size);

        IntPtr handle, header;
        GCHandle samples;
        readonly uint headerSize = (uint)Marshal.SizeOf(typeof(Header));
        Format format;
        double volume = -1;
        bool prepared, started;
        const double LeadInSeconds = 0.04;
        public TimeSpan Duration { get; private set; }

        public PcmAudio(Stream stream)
        {
            try
            {
                byte[] pcm = null;
                using (var reader = new BinaryReader(stream))
                {
                    if (new string(reader.ReadChars(4)) != "RIFF") throw new InvalidDataException("原声音轨不是 WAV");
                    reader.ReadUInt32();
                    if (new string(reader.ReadChars(4)) != "WAVE") throw new InvalidDataException("原声音轨不是 WAVE");
                    while (stream.Position + 8 <= stream.Length)
                    {
                        string chunk = new string(reader.ReadChars(4));
                        uint size = reader.ReadUInt32();
                        long next = stream.Position + size + (size & 1);
                        if (next > stream.Length) throw new InvalidDataException("原声音轨不完整");
                        if (chunk == "fmt " && size >= 16)
                        {
                            format.Tag = reader.ReadUInt16(); format.Channels = reader.ReadUInt16();
                            format.SampleRate = reader.ReadUInt32(); format.BytesPerSecond = reader.ReadUInt32();
                            format.BlockAlign = reader.ReadUInt16(); format.BitsPerSample = reader.ReadUInt16();
                        }
                        else if (chunk == "data") pcm = reader.ReadBytes(checked((int)size));
                        stream.Position = next;
                    }
                }
                if (format.Tag != 1 || format.BitsPerSample != 16 || format.SampleRate == 0 ||
                    format.BytesPerSecond == 0 || pcm == null || pcm.Length == 0)
                    throw new InvalidDataException("需要 16 位 PCM 原声音轨");
                Duration = TimeSpan.FromSeconds((double)pcm.Length / format.BytesPerSecond);
                // Start the output device on zero samples, then ease into the
                // clipped waveform. The prefix is excluded from the media clock.
                int fadeFrames = Math.Min(pcm.Length / format.BlockAlign / 2, (int)(format.SampleRate * 0.03));
                for (int frame = 0; frame < fadeFrames; frame++)
                {
                    double gain = 0.5 - 0.5 * Math.Cos(Math.PI * frame / Math.Max(1, fadeFrames - 1));
                    for (int channel = 0; channel < format.Channels; channel++)
                    {
                        int offset = frame * format.BlockAlign + channel * 2;
                        short sample = (short)(pcm[offset] | (pcm[offset + 1] << 8));
                        short faded = (short)Math.Round(sample * gain);
                        pcm[offset] = (byte)faded; pcm[offset + 1] = (byte)(faded >> 8);
                    }
                }
                int prefix = (int)(format.SampleRate * LeadInSeconds) * format.BlockAlign;
                var queued = new byte[prefix + pcm.Length];
                Buffer.BlockCopy(pcm, 0, queued, prefix, pcm.Length);
                pcm = queued;
                Check(waveOutOpen(out handle, UInt32.MaxValue, ref format, IntPtr.Zero, IntPtr.Zero, 0));
                samples = GCHandle.Alloc(pcm, GCHandleType.Pinned);
                header = Marshal.AllocHGlobal((int)headerSize);
                Marshal.StructureToPtr(new Header { Data = samples.AddrOfPinnedObject(), BufferLength = (uint)pcm.Length }, header, false);
                Check(waveOutPrepareHeader(handle, header, headerSize));
                prepared = true;
            }
            catch { Dispose(); throw; }
        }

        static void Check(uint result)
        {
            if (result == 0) return;
            var text = new StringBuilder(256);
            waveOutGetErrorText(result, text, 256);
            throw new InvalidOperationException("声音输出失败：" + text + " (" + result + ")");
        }

        public double Volume
        {
            get { return volume; }
            set
            {
                double requested = Math.Max(0, Math.Min(1, value));
                if (Math.Abs(volume - requested) < 0.000001) return;
                volume = requested;
                uint level = (uint)Math.Round(volume * 65535);
                Check(waveOutSetVolume(handle, level | (level << 16)));
            }
        }

        public bool IsCompleted
        {
            get { return started && (((Header)Marshal.PtrToStructure(header, typeof(Header))).Flags & 1) != 0; }
        }

        public TimeSpan Position
        {
            get
            {
                if (!started) return TimeSpan.Zero;
                if (IsCompleted) return Duration;
                var position = new PositionInfo { Type = 2 }; // TIME_SAMPLES
                Check(waveOutGetPosition(handle, ref position, 12));
                double seconds;
                if (position.Type == 2) seconds = (double)position.Value / format.SampleRate;
                else if (position.Type == 4) seconds = (double)position.Value / format.BytesPerSecond;
                else if (position.Type == 1) seconds = position.Value / 1000.0;
                else throw new InvalidOperationException("声卡未提供可同步的播放进度");
                return TimeSpan.FromSeconds(Math.Max(0, seconds - LeadInSeconds));
            }
        }

        public void Play()
        {
            Pause();
            Check(waveOutWrite(handle, header, headerSize));
            started = true;
        }

        public void Pause()
        {
            if (handle != IntPtr.Zero && started) Check(waveOutReset(handle));
            started = false;
        }

        public void Close() { Dispose(); }
        public void Dispose()
        {
            if (handle != IntPtr.Zero)
            {
                waveOutReset(handle);
                if (prepared) waveOutUnprepareHeader(handle, header, headerSize);
                waveOutClose(handle); handle = IntPtr.Zero;
            }
            if (header != IntPtr.Zero) { Marshal.FreeHGlobal(header); header = IntPtr.Zero; }
            if (samples.IsAllocated) samples.Free();
            prepared = started = false;
        }
    }
}
