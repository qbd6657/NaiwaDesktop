using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NaiwaCustom
{
    internal sealed class MiniFrog
    {
        public double X, Y, Vx, Vy, Height, Age, Life, Squash = 1;
        public bool Resting;
    }

    internal sealed class FissionWorld
    {
        internal readonly List<MiniFrog> Frogs = new List<MiniFrog>();
        readonly Random random;
        readonly double width, height, aspect;
        internal const int Limit = 60;
        internal FissionWorld(double width, double height, double aspect, int seed)
        { this.width = width; this.height = height; this.aspect = aspect; random = new Random(seed); }

        internal void Burst(Point origin, int count, double size)
        {
            count = Math.Max(1, Math.Min(20, count));
            while (Frogs.Count + count > Limit) Frogs.RemoveAt(0);
            for (int i = 0; i < count; i++)
            {
                double h = size * (.78 + random.NextDouble() * .45);
                double half = h * aspect / 2;
                Frogs.Add(new MiniFrog {
                    X = Math.Max(half, Math.Min(width - half, origin.X + (random.NextDouble() - .5) * 16)),
                    Y = Math.Max(h, Math.Min(height - 2, origin.Y)), Height = h,
                    Vx = (i % 2 == 0 ? -1 : 1) * (100 + random.NextDouble() * 340),
                    Vy = -(330 + random.NextDouble() * 360), Life = 5.5 + random.NextDouble() * 1.5
                });
            }
        }

        internal void Step(double elapsed)
        {
            double dt = Math.Min(.1, Math.Max(0, elapsed));
            for (int i = Frogs.Count - 1; i >= 0; i--)
            {
                var frog = Frogs[i]; frog.Age += elapsed;
                if (frog.Age >= frog.Life) { Frogs.RemoveAt(i); continue; }
                if (frog.Resting)
                {
                    frog.Squash += (1 - frog.Squash) * Math.Min(1, dt * 14);
                    if (Math.Abs(1 - frog.Squash) < .0001) frog.Squash = 1;
                    continue;
                }
                int steps = Math.Max(1, (int)Math.Ceiling(dt / .012));
                double step = dt / steps;
                for (int k = 0; k < steps; k++)
                {
                    frog.Vy += 1350 * step; frog.X += frog.Vx * step; frog.Y += frog.Vy * step;
                    double half = frog.Height * aspect / 2;
                    if (frog.X < half) { frog.X = half; frog.Vx = Math.Abs(frog.Vx) * .75; }
                    if (frog.X > width - half) { frog.X = width - half; frog.Vx = -Math.Abs(frog.Vx) * .75; }
                    if (frog.Y < frog.Height) { frog.Y = frog.Height; frog.Vy = Math.Abs(frog.Vy) * .6; }
                    if (frog.Y > height - 2)
                    {
                        frog.Y = height - 2;
                        if (frog.Vy > 90) { frog.Vy = -frog.Vy * .52; frog.Squash = .79; }
                        else frog.Vy = 0;
                        frog.Vx *= .78;
                        if (Math.Abs(frog.Vx) < 8) frog.Vx = 0;
                        if (frog.Vx == 0 && frog.Vy == 0) frog.Resting = true;
                    }
                    frog.Squash += (1 - frog.Squash) * Math.Min(1, step * 14);
                }
            }
        }

    }

    internal sealed class FissionCanvas : FrameworkElement
    {
        internal FissionWorld World;
        internal BitmapSource Sprite;
        readonly VisualCollection children;
        readonly List<DrawingVisual> pictures = new List<DrawingVisual>(FissionWorld.Limit);
        readonly List<MatrixTransform> transforms = new List<MatrixTransform>(FissionWorld.Limit);
        int active;

        internal FissionCanvas() { children = new VisualCollection(this); }
        protected override int VisualChildrenCount { get { return children.Count; } }
        protected override Visual GetVisualChild(int index) { return children[index]; }

        // Each sprite is recorded once. During motion only its existing matrix
        // and opacity change; never rebuild the whole drawing on every frame.
        internal void Present()
        {
            int count = World.Frogs.Count;
            double aspect = (double)Sprite.PixelWidth / Sprite.PixelHeight;
            while (pictures.Count < count)
            {
                var transform = new MatrixTransform();
                var picture = new DrawingVisual { Transform = transform };
                using (var dc = picture.RenderOpen())
                    dc.DrawImage(Sprite, new Rect(-aspect / 2, -1, aspect, 1));
                pictures.Add(picture); transforms.Add(transform);
            }
            while (active > count) children.Remove(pictures[--active]);
            while (active < count) children.Add(pictures[active++]);
            for (int i = 0; i < count; i++)
            {
                var frog = World.Frogs[i];
                double pop = Math.Min(1, frog.Age / .13);
                pop = 1 - (1 - pop) * (1 - pop) * (1 - pop);
                double sx = (frog.Vx > 0 ? -1 : 1) * pop * frog.Height / Math.Sqrt(frog.Squash);
                double sy = pop * frog.Squash * frog.Height;
                var matrix = new Matrix(sx, 0, 0, sy, frog.X, frog.Y);
                if (transforms[i].Matrix != matrix) transforms[i].Matrix = matrix;
                double opacity = Math.Max(0, Math.Min(1, (frog.Life - frog.Age) / .65));
                if (pictures[i].Opacity != opacity) pictures[i].Opacity = opacity;
            }
        }
    }

    internal sealed class FissionOverlay : Window
    {
        readonly FissionCanvas canvas = new FissionCanvas();
        readonly Stopwatch clock = Stopwatch.StartNew();
        double previous;
        double nextFrame;
        TimeSpan lastRenderingTime = TimeSpan.MinValue;
        internal Rect Area { get; private set; }
        internal Action<double> FramePresented;
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] static extern int SetWindowLong(IntPtr window, int index, int value);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);

        internal FissionOverlay(Window owner, Rect area, BitmapSource sprite)
            : this(owner == null ? IntPtr.Zero : new WindowInteropHelper(owner).Handle, area, sprite) { }

        internal FissionOverlay(IntPtr owner, Rect area, BitmapSource sprite)
        {
            Area = area; Left = area.Left; Top = area.Top; Width = area.Width; Height = area.Height;
            WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = null;
            ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; ShowActivated = false; Topmost = true;
            IsHitTestVisible = false; Focusable = false;
            canvas.Sprite = sprite; canvas.World = new FissionWorld(area.Width, area.Height, (double)sprite.PixelWidth / sprite.PixelHeight, Environment.TickCount);
            // Bilinear filtering is appropriate for moving sprites. The shared
            // source is already downsampled at high quality before animation.
            RenderOptions.SetBitmapScalingMode(canvas, BitmapScalingMode.LowQuality); Content = canvas;
            SourceInitialized += delegate {
                var handle = new WindowInteropHelper(this).Handle;
                SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x20 | 0x80 | 0x08000000);
                if (owner != IntPtr.Zero)
                {
                    if (IntPtr.Size == 8) SetWindowLongPtr(handle, -8, owner);
                    else SetWindowLong(handle, -8, owner.ToInt32());
                }
                HwndSource.FromHwnd(handle).AddHook(MousePassThrough);
            };
            CompositionTarget.Rendering += Render;
            Closed += delegate { CompositionTarget.Rendering -= Render; canvas.World.Frogs.Clear(); };
        }

        static IntPtr MousePassThrough(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == 0x84) { handled = true; return new IntPtr(-1); }
            return IntPtr.Zero;
        }

        internal void Burst(Point desktopPoint, int count, double size)
        {
            // A new burst must not inherit the time spent before it existed.
            double now = clock.Elapsed.TotalSeconds;
            canvas.World.Step(now - previous); previous = now;
            canvas.World.Burst(new Point(desktopPoint.X - Left, desktopPoint.Y - Top), count, size);
            canvas.Present();
        }

        void Render(object sender, EventArgs args)
        {
            var rendering = (RenderingEventArgs)args;
            if (lastRenderingTime == rendering.RenderingTime) return;
            lastRenderingTime = rendering.RenderingTime;
            double now = clock.Elapsed.TotalSeconds;
            // Keep a stable 60 Hz timeline, without resetting it to "now".
            // The former minimum-interval check lost its fractional remainder
            // on every update. Uncapped updates waste CPU on fast displays.
            const double frameDuration = 1.0 / 60;
            if (now < nextFrame) return;
            nextFrame += (Math.Floor((now - nextFrame) / frameDuration) + 1) * frameDuration;
            double elapsed = now - previous;
            canvas.World.Step(elapsed); previous = now;
            if (canvas.World.Frogs.Count == 0) { Close(); return; }
            canvas.Present();
            var receiver = FramePresented;
            if (receiver != null) receiver(elapsed);
        }

        internal static BitmapSource PrepareSprite(BitmapSource source)
        {
            var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int w = source.PixelWidth, h = source.PixelHeight;
            var pixels = new byte[w * h * 4]; converted.CopyPixels(pixels, w * 4, 0);
            int left = w, top = h, right = 0, bottom = 0;
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
                if (pixels[(y * w + x) * 4 + 3] > 8) { left = Math.Min(left, x); right = Math.Max(right, x); top = Math.Min(top, y); bottom = Math.Max(bottom, y); }
            var crop = new CroppedBitmap(source, new Int32Rect(left, top, right - left + 1, bottom - top + 1));
            double scale = Math.Min(1, 256.0 / crop.PixelHeight);
            var scaled = new TransformedBitmap(crop, new ScaleTransform(scale, scale));
            // Materialize premultiplied pixels now, rather than lazily converting
            // the original HD bitmap on the first visible burst.
            var premultiplied = new FormatConvertedBitmap(scaled, PixelFormats.Pbgra32, null, 0);
            int stride = premultiplied.PixelWidth * 4;
            var ready = new byte[stride * premultiplied.PixelHeight];
            premultiplied.CopyPixels(ready, stride, 0);
            var sprite = BitmapSource.Create(premultiplied.PixelWidth, premultiplied.PixelHeight, 96, 96,
                PixelFormats.Pbgra32, null, ready, stride);
            sprite.Freeze(); return sprite;
        }

        // Same simulation and retained visuals as the live effect, without windows,
        // clicks, tray icons, sound, or changes to the user's preferences.
        internal static void VerifyAndPreview(string folder)
        {
            Directory.CreateDirectory(folder);
            var serializer = new DataContractJsonSerializer(typeof(Preferences));
            using (var old = new MemoryStream(Encoding.UTF8.GetBytes("{\"Volume\":0.23,\"Height\":300}")))
            {
                var restored = (Preferences)serializer.ReadObject(old);
                if (!restored.ClickBurst || restored.BurstCount != 5 || Math.Abs(restored.Volume - .23) > .001) throw new InvalidDataException("旧偏好迁移错误");
            }
            var sprite = PrepareSprite(PetWindow.LoadSprite());
            var world = new FissionWorld(960, 598, (double)sprite.PixelWidth / sprite.PixelHeight, 42);
            var canvas = new FissionCanvas { World = world, Sprite = sprite };
            canvas.Measure(new Size(960, 600)); canvas.Arrange(new Rect(0, 0, 960, 600));
            RenderOptions.SetBitmapScalingMode(canvas, BitmapScalingMode.LowQuality);
            foreach (int count in new[] { 5, 10, 15, 20 })
            {
                using (var saved = new MemoryStream())
                {
                    serializer.WriteObject(saved, new Preferences { BurstCount = count }); saved.Position = 0;
                    if (((Preferences)serializer.ReadObject(saved)).BurstCount != count) throw new InvalidDataException("裂变数量保存错误");
                }
                world.Frogs.Clear(); world.Burst(new Point(480, 430), count, 62);
                if (world.Frogs.Count != count) throw new InvalidDataException("裂变数量不正确");
            }
            for (int i = 0; i < 20; i++) world.Burst(new Point(480, 430), 20, 62);
            if (world.Frogs.Count > FissionWorld.Limit) throw new InvalidDataException("小奶蛙数量没有上限");
            canvas.Present();
            if (VisualTreeHelper.GetChildrenCount(canvas) != world.Frogs.Count) throw new InvalidDataException("裂变绘图数量错误");
            world.Step(10);
            canvas.Present();
            if (world.Frogs.Count != 0) throw new InvalidDataException("小奶蛙没有自动回收");
            if (VisualTreeHelper.GetChildrenCount(canvas) != 0) throw new InvalidDataException("已消失的小奶蛙仍在绘图");
            for (int frame = 0; frame < 270; frame++)
            {
                if (frame == 12) world.Burst(new Point(480, 510), 10, 62);
                if (frame == 51) world.Burst(new Point(480, 510), 15, 62);
                world.Step(1.0 / 30);
                canvas.Present();
                if (VisualTreeHelper.GetChildrenCount(canvas) != world.Frogs.Count) throw new InvalidDataException("重复裂变后绘图数量错误");
                foreach (var frog in world.Frogs)
                    if (double.IsNaN(frog.X) || frog.Y > 598 || frog.X < 0 || frog.X > 960) throw new InvalidDataException("小奶蛙运动越界");
                var drawing = new DrawingVisual();
                using (var dc = drawing.RenderOpen())
                {
                    dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(25, 35, 53)), null, new Rect(0, 0, 960, 600));
                    dc.DrawImage(sprite, new Rect(480 - 120 * (double)sprite.PixelWidth / sprite.PixelHeight, 358, 240 * (double)sprite.PixelWidth / sprite.PixelHeight, 240));
                }
                RenderOptions.SetBitmapScalingMode(drawing, BitmapScalingMode.HighQuality);
                var bitmap = new RenderTargetBitmap(960, 600, 96, 96, PixelFormats.Pbgra32); bitmap.Render(drawing); bitmap.Render(canvas);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var file = File.Create(Path.Combine(folder, frame.ToString("D4") + ".png"))) encoder.Save(file);
            }
            if (world.Frogs.Count != 0) throw new InvalidDataException("裂变预览结束后仍有小奶蛙");
            File.WriteAllText(Path.Combine(folder, "fission-verified.txt"), "PASS: legacy settings migrate without volume reset; 5/10/15/20 counts persist; exact burst counts, repeated bursts capped at 60, bounded bounce physics, automatic cleanup; 270 actual WPF frames rendered.");
        }
    }

    // All fission windows, physics and animation callbacks belong to this STA
    // dispatcher. The main pet only posts burst/clear commands. Frozen sprite
    // pixels can be shared; WPF windows and mutable visuals cannot cross threads.
    internal sealed class FissionRenderer : IDisposable
    {
        readonly object gate = new object();
        readonly Queue<Action> pending = new Queue<Action>();
        readonly IntPtr owner;
        readonly BitmapSource sprite;
        readonly double dpi;
        Dispatcher dispatcher;
        NativeFissionOverlay overlay;
        FissionOverlay fallback;
        bool disposed;
        internal Action<double> FramePresented = null;

        internal FissionRenderer(Window owner, BitmapSource sprite)
        {
            this.owner = new WindowInteropHelper(owner).Handle;
            this.sprite = sprite;
            var source = PresentationSource.FromVisual(owner);
            dpi = source == null ? 1 : source.CompositionTarget.TransformToDevice.M22;
            var thread = new Thread(Run) { IsBackground = true, Name = "Naiwa fission renderer" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        void Run()
        {
            var current = Dispatcher.CurrentDispatcher;
            lock (gate)
            {
                if (disposed) return;
                dispatcher = current;
                while (pending.Count > 0) current.BeginInvoke(pending.Dequeue());
            }
            current.UnhandledException += delegate(object sender, DispatcherUnhandledExceptionEventArgs e) {
                PetWindow.Log("fission_renderer_failed " + e.Exception);
                e.Handled = true;
                ClearOnRenderer();
            };
            Dispatcher.Run();
        }

        void Post(Action action)
        {
            lock (gate)
            {
                if (disposed) return;
                if (dispatcher == null) pending.Enqueue(action);
                else if (!dispatcher.HasShutdownStarted) dispatcher.BeginInvoke(action);
            }
        }

        internal void Burst(Rect area, Point origin, int count, double size)
        {
            Post(delegate {
                if (overlay != null && overlay.Area != area) ClearOnRenderer();
                if (fallback != null && fallback.Area != area) ClearOnRenderer();
                if (overlay == null)
                {
                    if (fallback == null) try { overlay = new NativeFissionOverlay(owner, area, sprite, dpi); }
                    catch (Exception e) {
                        PetWindow.Log("fission_native_unavailable " + e);
                        var effect = new FissionOverlay(owner,area,sprite); fallback=effect;
                        effect.FramePresented=delegate(double elapsed){var receiver=FramePresented;if(receiver!=null)receiver(elapsed);};
                        effect.Closed+=delegate{if(Object.ReferenceEquals(fallback,effect))fallback=null;};
                    }
                }
                if(overlay!=null) overlay.Burst(origin,count,size);
                else if(fallback!=null){fallback.Burst(origin,count,size);if(!fallback.IsVisible)fallback.Show();}
            });
        }

        internal void Clear() { Post(ClearOnRenderer); }
        void ClearOnRenderer()
        {
            var effect = overlay; overlay = null;
            if (effect != null) effect.Dispose();
            var old=fallback;fallback=null;if(old!=null)old.Close();
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true; pending.Clear();
                if (dispatcher != null && !dispatcher.HasShutdownStarted)
                    dispatcher.BeginInvoke(new Action(delegate {
                        ClearOnRenderer();
                        Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                    }));
            }
        }
    }
}
