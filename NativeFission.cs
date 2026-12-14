using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NaiwaCustom
{
    // Upload the shared sprite once. DWM plays the complete trajectories on its
    // compositor; neither WPF's rendering callback nor a per-frame CPU loop is
    // involved. A low-frequency timer only retires invisible, expired visuals.
    internal sealed class NativeFissionOverlay : IDisposable
    {
        readonly List<Flight> flights = new List<Flight>();
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly Random random = new Random();
        readonly DispatcherTimer cleanup;
        readonly double dpi;
        readonly BitmapSource sprite;
        Com device, target, root, surface;
        IntPtr hwnd, atlas;
        internal Rect Area { get; private set; }
        sealed class Flight { internal Com Visual; internal double Until; }

        internal NativeFissionOverlay(IntPtr owner, Rect area, BitmapSource sprite, double dpi)
        {
            this.dpi = dpi; this.sprite = sprite; Area = area;
            string stage = "register window class";
            try
            {
                Native.Register();
                stage = "create compositor window";
                bool inspect = Environment.GetEnvironmentVariable("NAIWA_FISSION_INSPECT") == "1";
                // HTTRANSPARENT alone only falls through within the same UI
                // thread. LAYERED + TRANSPARENT makes Windows skip this whole
                // window during hit testing, including the parent's UI thread.
                hwnd = Native.CreateWindowEx(inspect ? 0x082C0028 : 0x082800A8, Native.ClassName,
                    "奶蛙 · 裂变动画", 0x80000000, (int)Math.Round(area.Left * dpi), (int)Math.Round(area.Top * dpi),
                    (int)Math.Ceiling(area.Width * dpi), (int)Math.Ceiling(area.Height * dpi),
                    inspect ? IntPtr.Zero : owner, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero);
                if (hwnd == IntPtr.Zero) throw new Win32Exception();
                if (!Native.SetLayeredWindowAttributes(hwnd, 0, 255, 2)) throw new Win32Exception();
                stage = "create sprite atlas window";
                atlas = Native.CreateWindowEx(0x08080020, Native.ClassName, "Naiwa sprite atlas", 0x50000000,
                    0, 0, sprite.PixelWidth, sprite.PixelHeight, hwnd, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero);
                if (atlas == IntPtr.Zero) throw new Win32Exception();
                stage = "cloak sprite atlas";
                int cloak = 1; Check(Native.DwmSetWindowAttribute(atlas, 13, ref cloak, 4));
                stage = "upload premultiplied sprite";
                UploadSprite();
                stage = "create Direct3D device";
                IntPtr d3d, context; int level;
                int result = Native.D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out d3d, out level, out context);
                if (result < 0) result = Native.D3D11CreateDevice(IntPtr.Zero, 5, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out d3d, out level, out context);
                Check(result);
                try
                {
                    IntPtr dxgi; var dxgiId = new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
                    Check(Marshal.QueryInterface(d3d, ref dxgiId, out dxgi));
                    try {
                        IntPtr comp; var id = new Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3");
                        Check(Native.DCompositionCreateDevice(dxgi, ref id, out comp)); device = new Com(comp);
                    } finally { Marshal.Release(dxgi); }
                }
                finally { if(context != IntPtr.Zero) Marshal.Release(context); Marshal.Release(d3d); }
                IntPtr value;
                stage = "create compositor target";
                Check(device.Method<CreateTarget>(6)(device.Ptr, hwnd, 1, out value)); target = new Com(value);
                root = device.Create(7);
                Check(target.Method<ObjectArg>(3)(target.Ptr, root.Ptr));
                Check(device.Method<ObjectOut>(11)(device.Ptr, atlas, out value)); surface = new Com(value);
                Check(device.Method<NoArgs>(3)(device.Ptr));
                cleanup = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
                cleanup.Tick += delegate { RetireExpired(); };
                PetWindow.Log("fission_native_ready");
            }
            catch (Exception e) { Dispose(); throw new InvalidOperationException("Native fission: " + stage, e); }
        }

        void UploadSprite()
        {
            IntPtr dc = Native.CreateCompatibleDC(IntPtr.Zero), bitmap = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                var header = new Native.BitmapInfo { Size = 40, Width = sprite.PixelWidth, Height = -sprite.PixelHeight, Planes = 1, Bits = 32 };
                IntPtr bits; bitmap = Native.CreateDIBSection(dc, ref header, 0, out bits, IntPtr.Zero, 0);
                if (bitmap == IntPtr.Zero || bits == IntPtr.Zero) throw new Win32Exception();
                var pixels = new byte[sprite.PixelWidth * sprite.PixelHeight * 4];
                sprite.CopyPixels(pixels, sprite.PixelWidth * 4, 0); Marshal.Copy(pixels, 0, bits, pixels.Length);
                old = Native.SelectObject(dc, bitmap);
                var size = new Native.Size { X = sprite.PixelWidth, Y = sprite.PixelHeight };
                var zero = new Native.Point(); var blend = new Native.Blend { Alpha = 255, Format = 1 };
                if (!Native.UpdateLayeredWindow(atlas, IntPtr.Zero, IntPtr.Zero, ref size, dc, ref zero, 0, ref blend, 2)) throw new Win32Exception();
            }
            finally { if(old != IntPtr.Zero) Native.SelectObject(dc,old); if(bitmap != IntPtr.Zero)Native.DeleteObject(bitmap); if(dc != IntPtr.Zero)Native.DeleteDC(dc); }
        }

        internal void Burst(Point origin, int count, double size)
        {
            RetireExpired();
            var world = new FissionWorld(Area.Width, Area.Height, (double)sprite.PixelWidth / sprite.PixelHeight, random.Next());
            world.Burst(new Point(origin.X - Area.Left, origin.Y - Area.Top), count, size);
            var born = world.Frogs.ToArray();
            while (flights.Count + born.Length > FissionWorld.Limit) RemoveAt(0);
            var build = Stopwatch.StartNew();
            foreach (var frog in born) AddFlight(frog);
            Check(device.Method<NoArgs>(3)(device.Ptr));
            Native.ShowWindow(hwnd, 4); cleanup.Start();
            PetWindow.Log("fission_native_burst count=" + born.Length + " active=" + flights.Count + " prepare_ms=" + build.Elapsed.TotalMilliseconds.ToString("F2"));
        }

        void AddFlight(MiniFrog frog)
        {
            var simulation = new FissionWorld(Area.Width, Area.Height, (double)sprite.PixelWidth / sprite.PixelHeight, 0);
            simulation.Frogs.Add(frog);
            int n = (int)Math.Ceiling(frog.Life * 120) + 1;
            var times = new double[n]; var channels = new float[5][];
            for(int c=0;c<5;c++) channels[c] = new float[n];
            double life = frog.Life;
            for(int i=0;i<n;i++)
            {
                double t = Math.Min(life, i / 120.0);
                if(i > 0) simulation.Step(t - times[i-1]); times[i] = t;
                double pop = Math.Min(1, t / .13); pop = 1 - (1-pop)*(1-pop)*(1-pop);
                channels[0][i] = (float)(frog.X * dpi - sprite.PixelWidth / 2.0);
                channels[1][i] = (float)(frog.Y * dpi - sprite.PixelHeight);
                channels[2][i] = (float)((frog.Vx>0 ? -1:1) * pop * frog.Height * dpi / sprite.PixelHeight / Math.Sqrt(frog.Squash));
                channels[3][i] = (float)(pop * frog.Squash * frog.Height * dpi / sprite.PixelHeight);
                channels[4][i] = (float)Math.Max(0,Math.Min(1,(life-t)/.65));
            }
            var visual = device.Create(7);
            try
            {
                Check(visual.Method<ObjectArg>(15)(visual.Ptr,surface.Ptr));
                using(var scale = device.Create(13))
                using(var opacity = device.Create(23))
                {
                    // The COM ABI puts animation overloads before scalar
                    // overloads (the order differs from the C++ header text).
                    Check(scale.Method<FloatArg>(8)(scale.Ptr,sprite.PixelWidth/2f));
                    Check(scale.Method<FloatArg>(10)(scale.Ptr,sprite.PixelHeight));
                    Animate(visual,3,times,channels[0],.12f);
                    Animate(visual,5,times,channels[1],.12f);
                    Animate(scale,3,times,channels[2],.0005f);
                    Animate(scale,5,times,channels[3],.0005f);
                    Animate(opacity,3,times,channels[4],.0005f);
                    Check(visual.Method<ObjectArg>(7)(visual.Ptr,scale.Ptr));
                    Check(visual.Method<ObjectArg>(10)(visual.Ptr,opacity.Ptr));
                }
                Check(root.Method<AddVisual>(16)(root.Ptr,visual.Ptr,1,IntPtr.Zero));
                flights.Add(new Flight { Visual=visual, Until=clock.Elapsed.TotalSeconds+life+.1 });
            }
            catch { visual.Dispose(); throw; }
        }

        void Animate(Com destination, int slot, double[] times, float[] values, float tolerance)
        {
            var kept = new List<int> { 0 };
            Simplify(times,values,0,values.Length-1,tolerance,kept);
            using(var animation = device.Create(25))
            {
                var cubic = animation.Method<Cubic>(5);
                for(int k=0;k<kept.Count-1;k++)
                {
                    int a=kept[k],b=kept[k+1];
                    Check(cubic(animation.Ptr,times[a],values[a],(float)((values[b]-values[a])/(times[b]-times[a])),0,0));
                }
                int last=values.Length-1;
                Check(animation.Method<EndAnimation>(8)(animation.Ptr,times[last],values[last]));
                Check(destination.Method<ObjectArg>(slot)(destination.Ptr,animation.Ptr));
            }
        }

        static void Simplify(double[] times,float[] values,int a,int b,float tolerance,List<int> kept)
        {
            double worst=tolerance; int split=-1;
            double slope=(values[b]-values[a])/(times[b]-times[a]);
            for(int i=a+1;i<b;i++) {
                double error=Math.Abs(values[i]-values[a]-slope*(times[i]-times[a]));
                if(error>worst){worst=error;split=i;}
            }
            if(split<0){kept.Add(b);return;}
            Simplify(times,values,a,split,tolerance,kept); Simplify(times,values,split,b,tolerance,kept);
        }

        void RemoveAt(int index)
        {
            var flight=flights[index]; Check(root.Method<ObjectArg>(17)(root.Ptr,flight.Visual.Ptr));
            flight.Visual.Dispose(); flights.RemoveAt(index);
        }
        void RetireExpired()
        {
            bool changed=false; double now=clock.Elapsed.TotalSeconds;
            for(int i=flights.Count-1;i>=0;i--) if(flights[i].Until<=now){RemoveAt(i);changed=true;}
            if(changed) Check(device.Method<NoArgs>(3)(device.Ptr));
            if(flights.Count==0){if(cleanup!=null)cleanup.Stop();Native.ShowWindow(hwnd,0);}
        }
        public void Dispose()
        {
            if(cleanup!=null)cleanup.Stop();
            foreach(var flight in flights)flight.Visual.Dispose(); flights.Clear();
            if(target!=null) { target.Method<ObjectArg>(3)(target.Ptr,IntPtr.Zero); target.Dispose(); target=null; }
            if(root!=null){root.Dispose();root=null;}
            if(surface!=null){surface.Dispose();surface=null;}
            if(device!=null){device.Dispose();device=null;}
            if(atlas!=IntPtr.Zero){Native.DestroyWindow(atlas);atlas=IntPtr.Zero;}
            if(hwnd!=IntPtr.Zero){Native.DestroyWindow(hwnd);hwnd=IntPtr.Zero;}
        }

        static void Check(int result){Marshal.ThrowExceptionForHR(result);}
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int NoArgs(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateObject(IntPtr self,out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ObjectArg(IntPtr self,IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ObjectOut(IntPtr self,IntPtr value,out IntPtr output);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FloatArg(IntPtr self,float value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateTarget(IntPtr self,IntPtr hwnd,int topmost,out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int AddVisual(IntPtr self,IntPtr visual,int above,IntPtr reference);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Cubic(IntPtr self,double begin,float value,float linear,float quadratic,float cubic);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int EndAnimation(IntPtr self,double offset,float value);
        sealed class Com : IDisposable
        {
            internal IntPtr Ptr;
            internal Com(IntPtr value){Ptr=value;}
            internal T Method<T>(int slot) where T:class {
                IntPtr address=Marshal.ReadIntPtr(Marshal.ReadIntPtr(Ptr),slot*IntPtr.Size);
                return (T)(object)Marshal.GetDelegateForFunctionPointer(address,typeof(T));
            }
            internal Com Create(int slot){IntPtr value;Check(Method<CreateObject>(slot)(Ptr,out value));return new Com(value);}
            public void Dispose(){if(Ptr!=IntPtr.Zero){Marshal.Release(Ptr);Ptr=IntPtr.Zero;}}
        }
        static class Native
        {
            internal const string ClassName="NaiwaNativeFissionV1";
            internal delegate IntPtr WndProc(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam);
            static readonly WndProc procedure=WindowProcedure;
            static IntPtr WindowProcedure(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam){
                if(message==0x84)return new IntPtr(-1);
                if(message==0x21)return new IntPtr(3);
                return DefWindowProc(hwnd,message,wParam,lParam);
            }
            internal static void Register(){
                var cls=new WindowClass { Size=(uint)Marshal.SizeOf(typeof(WindowClass)),Proc=Marshal.GetFunctionPointerForDelegate(procedure),Instance=GetModuleHandle(null),Name=ClassName };
                if(RegisterClassEx(ref cls)==0 && Marshal.GetLastWin32Error()!=1410)throw new Win32Exception();
            }
            [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct WindowClass {internal uint Size,Style;internal IntPtr Proc;internal int ExtraClass,ExtraWindow;internal IntPtr Instance,Icon,Cursor,Background;internal string Menu,Name;internal IntPtr SmallIcon;}
            [StructLayout(LayoutKind.Sequential)] internal struct BitmapInfo {internal uint Size;internal int Width,Height;internal ushort Planes,Bits;internal uint Compression,ImageSize;internal int Xppm,Yppm;internal uint Colors,Important;}
            [StructLayout(LayoutKind.Sequential)] internal struct Size {internal int X,Y;}
            [StructLayout(LayoutKind.Sequential)] internal struct Point {internal int X,Y;}
            [StructLayout(LayoutKind.Sequential,Pack=1)] internal struct Blend {internal byte Operation,Flags,Alpha,Format;}
            [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern ushort RegisterClassEx(ref WindowClass cls);
            [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] internal static extern IntPtr CreateWindowEx(int ex,string cls,string title,uint style,int x,int y,int w,int h,IntPtr parent,IntPtr menu,IntPtr instance,IntPtr parameter);
            [DllImport("user32.dll")] internal static extern bool DestroyWindow(IntPtr hwnd);
            [DllImport("user32.dll")] internal static extern bool ShowWindow(IntPtr hwnd,int command);
            [DllImport("user32.dll",SetLastError=true)] internal static extern bool SetLayeredWindowAttributes(IntPtr hwnd,uint key,byte alpha,uint flags);
            [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr DefWindowProc(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam);
            [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] internal static extern IntPtr GetModuleHandle(string module);
            [DllImport("dwmapi.dll")] internal static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
            [DllImport("d3d11.dll")] internal static extern int D3D11CreateDevice(IntPtr adapter,int type,IntPtr software,uint flags,IntPtr levels,uint count,uint sdk,out IntPtr device,out int level,out IntPtr context);
            [DllImport("dcomp.dll")] internal static extern int DCompositionCreateDevice(IntPtr dxgi,ref Guid iid,out IntPtr device);
            [DllImport("gdi32.dll")] internal static extern IntPtr CreateCompatibleDC(IntPtr dc);
            [DllImport("gdi32.dll")] internal static extern bool DeleteDC(IntPtr dc);
            [DllImport("gdi32.dll")] internal static extern bool DeleteObject(IntPtr value);
            [DllImport("gdi32.dll")] internal static extern IntPtr SelectObject(IntPtr dc,IntPtr value);
            [DllImport("gdi32.dll",SetLastError=true)] internal static extern IntPtr CreateDIBSection(IntPtr dc,ref BitmapInfo bitmap,uint usage,out IntPtr bits,IntPtr section,uint offset);
            [DllImport("user32.dll",SetLastError=true)] internal static extern bool UpdateLayeredWindow(IntPtr hwnd,IntPtr screen,IntPtr destination,ref Size size,IntPtr source,ref Point origin,uint key,ref Blend blend,uint flags);
        }
    }
}
