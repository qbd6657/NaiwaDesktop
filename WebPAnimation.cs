using System;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NaiwaCustom
{
    // Decode on the existing background preload threads only. Playback owns frozen bitmaps.
    sealed class WebPAnimation : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)] struct Data { public IntPtr Bytes; public UIntPtr Size; }
        [StructLayout(LayoutKind.Sequential)] struct Options
        {
            public int ColorMode, Threads;
            public uint P0, P1, P2, P3, P4, P5, P6;
        }
        [StructLayout(LayoutKind.Sequential)] struct Info
        {
            public uint Width, Height, Loops, Background, Frames, P0, P1, P2, P3;
        }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Init(ref Options options, int abi);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr New(ref Data data, ref Options options, int abi);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetInfo(IntPtr decoder, out Info info);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetNext(IntPtr decoder, out IntPtr pixels, out int timestamp);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void Delete(IntPtr decoder);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll", CharSet=CharSet.Ansi, ExactSpelling=true)] static extern IntPtr GetProcAddress(IntPtr module, string name);

        static readonly Init init;
        static readonly New create;
        static readonly GetInfo getInfo;
        static readonly GetNext next;
        static readonly Delete delete;
        static WebPAnimation()
        {
            string arch = IntPtr.Size == 8 ? "win-x64" : "win-x86";
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NaiwaCustom", "codec", "webp-1.6.1", arch);
            Directory.CreateDirectory(folder);
            IntPtr module = IntPtr.Zero;
            foreach (string name in new[] { "libsharpyuv.dll", "libwebp.dll", "libwebpdemux.dll" })
            {
                byte[] bytes;
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("NaiwaCustom.native." + arch + "." + name))
                using (var memory = new MemoryStream())
                {
                    if (stream == null) throw new InvalidDataException("缺少 WebP 解码器 " + name);
                    stream.CopyTo(memory); bytes = memory.ToArray();
                }
                string path = Path.Combine(folder, name);
                bool matches = File.Exists(path) && new FileInfo(path).Length == bytes.Length;
                if (matches)
                {
                    byte[] existing = File.ReadAllBytes(path);
                    for (int i = 0; i < bytes.Length; i++) if (bytes[i] != existing[i]) { matches = false; break; }
                }
                if (!matches)
                {
                    string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    File.WriteAllBytes(temporary, bytes);
                    try
                    {
                        if (File.Exists(path)) File.Replace(temporary, path, null);
                        else File.Move(temporary, path);
                    }
                    finally { if (File.Exists(temporary)) File.Delete(temporary); }
                }
                // Search dependencies only beside this library and in Windows system directories.
                module = LoadLibraryEx(path, IntPtr.Zero, 0x00000100 | 0x00000800);
                if (module == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法载入 WebP 解码器 " + name);
            }
            init = Bind<Init>(module, "WebPAnimDecoderOptionsInitInternal");
            create = Bind<New>(module, "WebPAnimDecoderNewInternal");
            getInfo = Bind<GetInfo>(module, "WebPAnimDecoderGetInfo");
            next = Bind<GetNext>(module, "WebPAnimDecoderGetNext");
            delete = Bind<Delete>(module, "WebPAnimDecoderDelete");
        }
        static T Bind<T>(IntPtr module, string name) where T : class
        {
            IntPtr entry = GetProcAddress(module, name);
            if (entry == IntPtr.Zero) throw new EntryPointNotFoundException(name);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(entry, typeof(T));
        }

        GCHandle pinned;
        IntPtr decoder;
        Info info;
        byte[] buffer;
        int position;
        public int FrameCount { get { return (int)info.Frames; } }
        public WebPAnimation(string resource)
        {
            try
            {
                byte[] bytes;
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
                using (var memory = new MemoryStream())
                {
                    if (stream == null) throw new InvalidDataException("缺少 WebP 动画 " + resource);
                    stream.CopyTo(memory); bytes = memory.ToArray();
                }
                pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                var data = new Data { Bytes = pinned.AddrOfPinnedObject(), Size = new UIntPtr((uint)bytes.Length) };
                var options = new Options();
                if (init(ref options, 0x0107) == 0) throw new InvalidDataException("WebP 解码器版本不兼容");
                options.ColorMode = 3; // MODE_BGRA, straight alpha; premultiply explicitly below.
                options.Threads = 1;
                decoder = create(ref data, ref options, 0x0107);
                if (decoder == IntPtr.Zero || getInfo(decoder, out info) == 0 || info.Width != 1024 || info.Height != 1536)
                    throw new InvalidDataException("WebP 动画信息错误");
                buffer = new byte[checked((int)(info.Width * info.Height * 4))];
            }
            catch { Dispose(); throw; }
        }
        IntPtr ReadPixels()
        {
            IntPtr pixels; int timestamp;
            if (decoder == IntPtr.Zero || position >= FrameCount || next(decoder, out pixels, out timestamp) == 0)
                throw new InvalidDataException("WebP 动画帧解码失败 " + position);
            position++;
            return pixels;
        }

        static void Premultiply(byte[] pixels, byte opaqueAlpha = 255)
        {
            // Round premultiplication explicitly and zero hidden RGB before scaling.
            for (int p = 0; p < pixels.Length; p += 4)
            {
                int alpha = pixels[p + 3];
                if (alpha >= opaqueAlpha)
                {
                    pixels[p + 3] = 255;
                    continue;
                }
                pixels[p] = (byte)((pixels[p] * alpha + 127) / 255);
                pixels[p + 1] = (byte)((pixels[p + 1] * alpha + 127) / 255);
                pixels[p + 2] = (byte)((pixels[p + 2] * alpha + 127) / 255);
            }
        }

        public void ReadNextPatch(Int32Rect region, byte opaqueAlpha, byte[] patch)
        {
            if (region.IsEmpty || region.X < 0 || region.Y < 0 || region.X + region.Width > info.Width || region.Y + region.Height > info.Height)
                throw new ArgumentOutOfRangeException("region");
            IntPtr pixels = ReadPixels();
            int stride = (int)info.Width * 4;
            int rowBytes = region.Width * 4;
            int first = region.Y * stride + region.X * 4;
            if (patch.Length != rowBytes * region.Height) throw new ArgumentException("步态缓冲区大小错误", "patch");
            for (int row = 0; row < region.Height; row++)
                Marshal.Copy(IntPtr.Add(pixels, first + row * stride), patch, row * rowBytes, rowBytes);
            Premultiply(patch, opaqueAlpha);
        }

        public BitmapSource ReadNext(int pixelHeight = 1536)
        {
            Marshal.Copy(ReadPixels(), buffer, 0, buffer.Length);
            Premultiply(buffer);
            BitmapSource bitmap = BitmapSource.Create((int)info.Width, (int)info.Height, 96, 96, PixelFormats.Pbgra32, null, buffer, (int)info.Width * 4);
            int width = (int)Math.Round(pixelHeight * (double)info.Width / info.Height);
            if (pixelHeight != (int)info.Height)
                bitmap = new TransformedBitmap(bitmap, new ScaleTransform((double)width / info.Width, (double)pixelHeight / info.Height));
            // Materialize scaled pixels so the cache does not retain full-resolution source chains.
            var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Pbgra32, null, 0);
            int stride = converted.PixelWidth * 4;
            var cached = new byte[stride * converted.PixelHeight];
            converted.CopyPixels(cached, stride, 0);
            var result = BitmapSource.Create(converted.PixelWidth, converted.PixelHeight, 96, 96, PixelFormats.Pbgra32, null, cached, stride);
            result.Freeze(); return result;
        }
        public void Dispose()
        {
            if (decoder != IntPtr.Zero) { delete(decoder); decoder = IntPtr.Zero; }
            if (pinned.IsAllocated) pinned.Free();
            buffer = null;
        }
    }
}
