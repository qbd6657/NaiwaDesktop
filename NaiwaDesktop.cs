using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

[assembly: AssemblyTitle("奶蛙 · 定制版")]
[assembly: AssemblyDescription("独立开发的透明桌宠，采用侧身扶肚子的参考姿势。")]
[assembly: AssemblyVersion("0.15.1.0")]

namespace NaiwaCustom
{
    internal static class StartupRegistration
    {
        internal const string Label = "开机自启";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ValueName = "NaiwaCustom";

        internal static bool IsEnabled(RegistryKey userHive)
        {
            using (var key = userHive.OpenSubKey(RunKey))
                return key != null && !String.IsNullOrEmpty(key.GetValue(ValueName) as string);
        }

        internal static void SetEnabled(RegistryKey userHive, bool enabled)
        {
            if (enabled)
            {
                string command = "\"" + Assembly.GetExecutingAssembly().Location + "\"";
                using (var key = userHive.CreateSubKey(RunKey))
                    key.SetValue(ValueName, command, RegistryValueKind.String);
                return;
            }

            using (var key = userHive.OpenSubKey(RunKey, true))
                if (key != null) key.DeleteValue(ValueName, false);
        }
    }

    [DataContract]
    public class Preferences
    {
        [DataMember] public double Height = 300;
        [DataMember] public double Left = double.NaN;
        [DataMember] public double Top = double.NaN;
        [DataMember] public bool FaceLeft = true;
        [DataMember] public bool Breathe = true;
        [DataMember] public bool Muted = false;
        [DataMember] public double Volume = 0.75;
        [DataMember] public bool ClickBurst = true;
        [DataMember] public int BurstCount = 5;
        [DataMember] public bool AutoWalk = true;
        [DataMember] public bool NaturalBlink = true;
        [DataMember] public bool PokeBelly = true;

        // Older settings have no Volume member; preserve the previous 75% level.
        [OnDeserializing]
        void BeforeRead(StreamingContext context)
        {
            Height=300;Left=Top=double.NaN;FaceLeft=Breathe=true;Muted=false;
            Volume=.75;ClickBurst=true;BurstCount=5;AutoWalk=NaturalBlink=PokeBelly=true;
        }

        [OnDeserialized]
        void AfterRead(StreamingContext context)
        {
            if(double.IsNaN(Height)||double.IsInfinity(Height)||Height<150||Height>600)Height=300;
            if(double.IsInfinity(Left))Left=double.NaN;
            if(double.IsInfinity(Top))Top=double.NaN;
            Volume = double.IsNaN(Volume) || double.IsInfinity(Volume) ? 0.75 : Math.Max(0, Math.Min(1, Volume));
            if (BurstCount != 5 && BurstCount != 10 && BurstCount != 15 && BurstCount != 20) BurstCount = 5;
        }
    }

    public partial class PetWindow : Window
    {
        public const string PetTitle = "奶蛙 · 定制版";
        internal const byte OpaqueSpriteAlpha = 250;
        const int LaughFrameCount = 180;
        const double LaughFps = 24.0;
        const double TransitionSeconds = 0.18;
        public static string DiagnosticPath;
        readonly Image pet = new Image();
        readonly ScaleTransform breathing = new ScaleTransform(1, 1);
        readonly ScaleTransform facing = new ScaleTransform(1, 1);
        readonly TranslateTransform bounce = new TranslateTransform();
        readonly DispatcherTimer saveTimer = new DispatcherTimer();
        readonly string settingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NaiwaCustom", "settings.json");
        readonly Preferences prefs;
        readonly Forms.NotifyIcon tray;
        readonly BitmapSource idle;
        readonly PcmAudio audio;
        readonly Stopwatch animationClock = new Stopwatch();
        readonly Stopwatch requestClock = new Stopwatch();
        readonly string verificationFolder;
        BitmapSource[] preparedFrames, enterFrames, leaveFrames;
        bool laughing, audioReady, audioFailed, playRequested, closed;
        int playbackPhase, loadGeneration, preparedHeight, loadingHeight;
        int lastFrame = -1, presentedFrames;
        Point mouseDownScreen, startPosition;
        bool holding, dragged, currentFaceLeft;
        System.Drawing.Icon applicationIcon;
        FissionRenderer fission;
        readonly BitmapSource miniSprite;

        public PetWindow() : this(null) { }

        internal PetWindow(string verificationFolder)
        {
            this.verificationFolder = verificationFolder;
            prefs = verificationFolder == null ? LoadPreferences() : new Preferences { Muted = true };
            currentFaceLeft = prefs.FaceLeft;
            Title = PetTitle;
            using(var iconStream=Assembly.GetExecutingAssembly().GetManifestResourceStream("NaiwaCustom.icon.ico"))
            {
                if(iconStream!=null)
                {
                    var decoder=new IconBitmapDecoder(iconStream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
                    var picture=decoder.Frames.OrderByDescending(frame=>frame.PixelWidth).First();picture.Freeze();Icon=picture;
                }
            }
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = null;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;

            Height = prefs.Height;
            ConfigureLane();
            walkSlot.Children.Add(pet);
            walkSlot.RenderTransform = walkTravel;
            Content = walkSlot;
            idle = LoadSprite();
            miniSprite = FissionOverlay.PrepareSprite(idle);
            pet.Source = idle;
            try
            {
                audio = new PcmAudio(Assembly.GetExecutingAssembly().GetManifestResourceStream("NaiwaCustom.laugh.wav"));
                audioReady = true;
                ApplyVolume();
                Log("pcm_ready duration=" + audio.Duration.TotalSeconds.ToString("F3") + " volume=" + prefs.Volume + " muted=" + prefs.Muted);
            }
            catch (Exception e)
            {
                audioFailed = true;
                Log("audio_failed " + e);
                if (verificationFolder == null) MessageBox.Show("原声输出初始化失败：" + e.Message, PetTitle);
            }
            pet.Stretch = Stretch.Uniform;
            pet.Cursor = Cursors.Hand;
            pet.RenderTransformOrigin = new Point(0.5, 0.967);
            var transforms = new TransformGroup();
            transforms.Children.Add(walkRoll);
            transforms.Children.Add(walkShift);
            transforms.Children.Add(facing);
            transforms.Children.Add(breathing);
            transforms.Children.Add(bounce);
            pet.RenderTransform = transforms;
            RenderOptions.SetBitmapScalingMode(pet, BitmapScalingMode.HighQuality);
            System.Windows.Automation.AutomationProperties.SetName(pet, "奶蛙：点击肚子回弹，其他部位裂变，拖动移动，右键设置");
            pet.MouseLeftButtonDown += OnMouseDown;
            pet.MouseMove += OnMouseMove;
            pet.MouseLeftButtonUp += OnMouseUp;
            pet.LostMouseCapture += delegate { holding = false; };
            pet.ContextMenuOpening += delegate { StopWalking(); pet.ContextMenu = BuildMenu(); };
            pet.ContextMenu = BuildMenu();
            KeyDown += delegate(object sender, KeyEventArgs e) { if (e.Key == Key.Escape) Close(); };
            Loaded += delegate {
                RestorePosition(); UpdatePose();
                if (verificationFolder == null) fission = new FissionRenderer(this, miniSprite);
                PrepareWalking(); WarmAnimation();
            };
            LocationChanged += delegate { if (IsLoaded && !holding && !walking) ScheduleSave(); };
            saveTimer.Interval = TimeSpan.FromMilliseconds(400);
            saveTimer.Tick += delegate { saveTimer.Stop(); SavePreferences(); };
            Closing += delegate { SavePreferences(); };

            if (verificationFolder == null)
            {
            tray = new Forms.NotifyIcon();
            tray.Text = PetTitle;
            using(var iconStream=Assembly.GetExecutingAssembly().GetManifestResourceStream("NaiwaCustom.icon.ico"))
                if(iconStream!=null)applicationIcon=new System.Drawing.Icon(iconStream);
            tray.Icon = applicationIcon ?? System.Drawing.SystemIcons.Application;
            var trayMenu = new Forms.ContextMenuStrip();
            trayMenu.Items.Add("叫回屏幕右下角", null, delegate { Dispatcher.Invoke(new Action(ResetPosition)); });
            var trayStartup = new Forms.ToolStripMenuItem(StartupRegistration.Label) { CheckOnClick = true };
            trayMenu.Opening += delegate {
                var enabled = StartupPreference();
                trayStartup.Enabled = enabled.HasValue;
                trayStartup.Checked = enabled.GetValueOrDefault();
            };
            trayStartup.Click += delegate {
                if (!StartupPreference(trayStartup.Checked).HasValue) trayStartup.Checked = !trayStartup.Checked;
            };
            trayMenu.Items.Add(trayStartup);
            trayMenu.Items.Add("退出奶蛙", null, delegate { Dispatcher.Invoke(new Action(Close)); });
            tray.ContextMenuStrip = trayMenu;
            tray.DoubleClick += delegate { Dispatcher.Invoke(new Action(ResetPosition)); };
            tray.Visible = true;
            }
            CompositionTarget.Rendering += OnRendering;
            Closed += delegate {
                closed = true; loadGeneration++;
                if (fission != null) { fission.Dispose(); fission = null; }
                CompositionTarget.Rendering -= OnRendering;
                saveTimer.Stop(); if (audio != null) audio.Close(); SavePreferences();
                if (tray != null) { tray.Visible = false; tray.Dispose(); }
                if(applicationIcon!=null){applicationIcon.Dispose();applicationIcon=null;}
                Log("closed");
            };
        }

        public static void Log(string value)
        {
            if (String.IsNullOrEmpty(DiagnosticPath)) return;
            try { File.AppendAllText(DiagnosticPath, DateTime.UtcNow.ToString("o") + " " + value + Environment.NewLine); } catch (IOException) { }
        }

        void WarmAnimation()
        {
            if (closed || laughing) return;
            var source = PresentationSource.FromVisual(this);
            double dpi = source == null ? 1 : source.CompositionTarget.TransformToDevice.M22;
            int height = Math.Min(1200, Math.Max(600, (int)Math.Ceiling(Height * dpi * 1.25)));
            if (preparedHeight >= height || loadingHeight >= height) return;
            loadingHeight = height;
            int generation = ++loadGeneration;
            var idleSprite = idle;
            ThreadPool.QueueUserWorkItem(delegate {
                try
                {
                    var decoded = new BitmapSource[LaughFrameCount];
                    using (var archive = new WebPAnimation("NaiwaCustom.laugh.webp"))
                        for (int i = 0; i < decoded.Length; i++)
                        {
                            if (generation != Volatile.Read(ref loadGeneration)) return;
                            decoded[i] = archive.ReadNext(height);
                        }
                    var entering = BlendTransition(idleSprite, decoded[0], height);
                    var leaving = BlendTransition(decoded[decoded.Length - 1], idleSprite, height);
                    if (Dispatcher.HasShutdownStarted) return;
                    Dispatcher.BeginInvoke(new Action(delegate {
                        if (closed || generation != loadGeneration) return;
                        preparedFrames = decoded; enterFrames = entering; leaveFrames = leaving;
                        preparedHeight = height; loadingHeight = 0;
                        Log("frames_ready count=" + decoded.Length + " height=" + height);
                    }));
                }
                catch (Exception e)
                {
                    Log("preload_failed " + e);
                    if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(delegate {
                        if (closed || generation != loadGeneration) return;
                        loadingHeight = 0; playRequested = false;
                        if (verificationFolder == null) MessageBox.Show(this, "大笑素材载入失败，请重新打开奶蛙。", PetTitle);
                    }));
                }
            });
        }

        // Blend premultiplied pixels in one sprite. Overlapping opaque body parts
        // stay opaque, unlike fading two separate transparent WPF Images.
        internal static BitmapSource[] BlendTransition(BitmapSource from, BitmapSource to, int height)
        {
            int width = (int)Math.Round(height * 2.0 / 3), stride = width * 4;
            var a = new byte[stride * height];
            var b = new byte[a.Length];
            var first = new FormatConvertedBitmap(new TransformedBitmap(from,
                new ScaleTransform((double)width / from.PixelWidth, (double)height / from.PixelHeight)), PixelFormats.Pbgra32, null, 0);
            var last = new FormatConvertedBitmap(new TransformedBitmap(to,
                new ScaleTransform((double)width / to.PixelWidth, (double)height / to.PixelHeight)), PixelFormats.Pbgra32, null, 0);
            first.CopyPixels(a, stride, 0); last.CopyPixels(b, stride, 0);
            var result = new BitmapSource[12];
            for (int frame = 0; frame < result.Length; frame++)
            {
                double t = (double)frame / (result.Length - 1);
                t = t * t * (3 - 2 * t);
                var pixels = new byte[a.Length];
                int weight = (int)Math.Round(t * 256);
                for (int p = 0; p < pixels.Length; p++) pixels[p] = (byte)((a[p] * (256 - weight) + b[p] * weight + 128) >> 8);
                var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
                bitmap.Freeze(); result[frame] = bitmap;
            }
            return result;
        }

        void OnRendering(object sender, EventArgs e)
        {
            AdvanceLaugh();
            AdvanceWalking(((RenderingEventArgs)e).RenderingTime.TotalSeconds);
            AdvanceInteractions();
        }

        public void PlayLaugh()
        {
            if (laughing || playRequested) return;
            StopWalking(true);
            playRequested = true;
            requestClock.Restart();
            WarmAnimation();
            AdvanceLaugh();
        }

        void BeginLaugh()
        {
            playRequested = false;
            // Let a visible inhale settle during the lead-in rather than snapping
            // back to the resting size when the user clicks mid-breath.
            breathing.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(breathing.ScaleX, 1, TimeSpan.FromSeconds(TransitionSeconds)));
            breathing.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(breathing.ScaleY, 1, TimeSpan.FromSeconds(TransitionSeconds)));
            bounce.BeginAnimation(TranslateTransform.YProperty, null);
            laughing = true;
            playbackPhase = 1;
            lastFrame = -1;
            presentedFrames = 0;
            // Queue sound first; the actual output position drives the visual
            // transition too, so a slow device never leaves the picture ahead.
            ApplyVolume();
            if (audioReady && !audioFailed) audio.Play();
            animationClock.Restart();
            Log("transition_in");
        }

        void StartPlayback()
        {
            playbackPhase = 2;
            lastFrame = -1;
            Log("laugh_started");
        }

        void AdvanceLaugh()
        {
            if (closed) return;
            if (playRequested && preparedFrames != null)
            {
                if (!audioReady && !audioFailed && requestClock.Elapsed.TotalSeconds > 3)
                { audioFailed = true; Log("audio_open_timeout"); }
                if (audioReady || audioFailed) BeginLaugh();
            }
            if (!laughing) return;
            if (playbackPhase == 4) return; // A manually interrupted pose is blended on a worker.
            double elapsed = animationClock.Elapsed.TotalSeconds;
            if (playbackPhase == 1 || playbackPhase == 3)
            {
                var transition = playbackPhase == 1 ? enterFrames : activeReturnFrames;
                double progressTime = playbackPhase == 1 && !audioFailed ? audio.Position.TotalSeconds : elapsed;
                int frame = Math.Min(transition.Length - 1, (int)(progressTime / TransitionSeconds * transition.Length));
                pet.Source = transition[frame];
                if (progressTime >= TransitionSeconds)
                {
                    if (playbackPhase == 1) { StartPlayback(); AdvanceLaugh(); } else FinishReturn();
                }
                return;
            }
            // The actual audio position is the only clock during audible playback.
            // A stopwatch is used only if audio is unavailable for the entire clip.
            double seconds = audioFailed ? elapsed : audio.Position.TotalSeconds;
            if ((!audioFailed && audio.IsCompleted) || (audioFailed && seconds >= LaughFrameCount / LaughFps) || elapsed > LaughFrameCount / LaughFps + 1)
            { BeginReturn(); return; }
            int index = Math.Max(lastFrame, Math.Min(LaughFrameCount - 1, (int)(seconds * LaughFps)));
            if (index == lastFrame) return;
            pet.Source = preparedFrames[index];
            lastFrame = index; presentedFrames++;
        }

        BitmapSource[] activeReturnFrames;

        void BeginReturn()
        {
            if (!laughing || playbackPhase == 3) return;
            if (audio != null) audio.Pause();
            activeReturnFrames = leaveFrames;
            playbackPhase = 3;
            animationClock.Restart();
            Log("transition_out frames_presented=" + presentedFrames);
        }

        void StopLaugh()
        {
            StopWalking(true);
            playRequested = false;
            if (!laughing || playbackPhase == 3 || playbackPhase == 4) return;
            var current = (BitmapSource)pet.Source;
            if (audio != null) audio.Pause();
            playbackPhase = 4;
            int height = preparedHeight;
            ThreadPool.QueueUserWorkItem(delegate {
                var transition = BlendTransition(current, idle, height);
                if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(delegate {
                    if (closed || playbackPhase != 4) return;
                    activeReturnFrames = transition;
                    playbackPhase = 3;
                    animationClock.Restart();
                }));
            });
        }

        void FinishReturn()
        {
            laughing = false;
            playbackPhase = 0;
            animationClock.Stop();
            pet.Source = idle;
            // Retain prepared frames and the open audio decoder for the next click.
            UpdatePose();
            WarmAnimation();
            Log("idle_restored");
        }

        internal static BitmapSource LoadSprite()
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("NaiwaCustom.idle.png"))
            {
                if (stream == null) throw new FileNotFoundException("缺少静息素材。");
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
                // Generated artwork already has a true alpha matte. Never apply
                // video white-key or floor removal to this high-resolution idle.
                return OpaqueIdleInterior(bitmap);
            }
        }

        static BitmapSource OpaqueIdleInterior(BitmapSource source)
        {
            var rgba = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int stride = rgba.PixelWidth * 4;
            var pixels = new byte[stride * rgba.PixelHeight];
            rgba.CopyPixels(pixels, stride, 0);
            for (int i = 3; i < pixels.Length; i += 4)
                if (pixels[i] >= OpaqueSpriteAlpha) pixels[i] = 255;
            var result = BitmapSource.Create(rgba.PixelWidth, rgba.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            result.Freeze();
            return result;
        }

        public static void RenderIdleProof(string path)
        {
            var sprite = LoadSprite();
            var drawing = new DrawingVisual();
            using (var dc = drawing.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(22, 33, 52)), null, new Rect(0, 0, 240, 360));
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(245, 245, 247)), null, new Rect(240, 0, 240, 360));
                for (int y = 0; y < 360; y += 20)
                for (int x = 480; x < 720; x += 20)
                    dc.DrawRectangle(((x / 20 + y / 20) % 2 == 0) ? Brushes.White : Brushes.LightGray, null, new Rect(x, y, 20, 20));
                for (int column = 0; column < 3; column++)
                    dc.DrawImage(sprite, new Rect(column * 240 + 13.333, 20, 213.333, 320));
            }
            RenderOptions.SetBitmapScalingMode(drawing, BitmapScalingMode.HighQuality);
            var rendered = new RenderTargetBitmap(720, 360, 96, 96, PixelFormats.Pbgra32);
            rendered.Render(drawing);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rendered));
            using (var file = File.Create(path)) encoder.Save(file);
        }

        // Exercise the packaged decoder and actual WPF compositing without
        // creating a pet window, changing preferences, or driving the desktop UI.
        public static void VerifyAssets(string folder)
        {
            Directory.CreateDirectory(folder);
            var clock = Stopwatch.StartNew();
            int[] samples = { 0, 24, 48, 66, 75, 90, 105, 144, 179 };
            var drawing = new DrawingVisual();
            using (var archive = new WebPAnimation("NaiwaCustom.laugh.webp"))
            using (var dc = drawing.RenderOpen())
            {
                if (archive.FrameCount != LaughFrameCount) throw new InvalidDataException("动画帧数量错误");
                for (int i = 0; i < LaughFrameCount; i++)
                {
                    var bitmap = archive.ReadNext();
                    if (bitmap.PixelWidth != 1024 || bitmap.PixelHeight != 1536) throw new InvalidDataException("动画分辨率错误 " + i);
                    var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
                    int stride = bitmap.PixelWidth * 4;
                    var pixels = new byte[stride * bitmap.PixelHeight];
                    converted.CopyPixels(pixels, stride, 0);
                    int opaque = 0, transparent = 0;
                    for (int p = 3; p < pixels.Length; p += 4)
                    {
                        if (pixels[p] == 255) opaque++;
                        if (pixels[p] == 0) transparent++;
                    }
                    int area = bitmap.PixelWidth * bitmap.PixelHeight;
                    if (opaque < area * 0.1 || transparent < area * 0.1) throw new InvalidDataException("动画透明通道错误 " + i);
                    int sample = Array.IndexOf(samples, i);
                    if (sample < 0) continue;
                    for (int side = 0; side < 2; side++)
                    {
                        var rect = new Rect((sample % 3) * 360 + side * 180, (sample / 3) * 270, 180, 270);
                        dc.DrawRectangle(side == 0 ? new SolidColorBrush(Color.FromRgb(24, 35, 55)) : Brushes.WhiteSmoke, null, rect);
                        dc.DrawImage(bitmap, rect);
                    }
                }
            }
            RenderOptions.SetBitmapScalingMode(drawing, BitmapScalingMode.HighQuality);
            var rendered = new RenderTargetBitmap(1080, 810, 96, 96, PixelFormats.Pbgra32);
            rendered.Render(drawing);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rendered));
            using (var file = File.Create(Path.Combine(folder, "wpf-laugh-proof.png"))) encoder.Save(file);
            RenderIdleProof(Path.Combine(folder, "wpf-idle-proof.png"));
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("NaiwaCustom.laugh.wav"))
                if (stream == null || stream.Length < 1000) throw new InvalidDataException("缺少原声音轨");
            File.WriteAllText(Path.Combine(folder, "assets-verified.txt"), "PASS: " + LaughFrameCount + " PNG frames decoded at 1024x1536 with opaque interior and transparent exterior; source audio embedded. Elapsed " + clock.Elapsed.TotalSeconds.ToString("F2") + "s");
        }

        Preferences LoadPreferences()
        {
            foreach(var candidate in new[]{settingsPath,settingsPath+".bak"})try
            {
                using (var stream = File.OpenRead(candidate))
                {
                    var p = (Preferences)new DataContractJsonSerializer(typeof(Preferences)).ReadObject(stream);
                    if(p!=null)return p;
                }
            }
            catch(Exception e){Log("settings_read_failed "+candidate+" "+e.Message);}
            return new Preferences();
        }

        void SavePreferences()
        {
            if (verificationFolder != null) return;
            saveTimer.Stop();
            prefs.Height = Height;
            prefs.Left = PetLeft;
            prefs.Top = Top;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(settingsPath));
                var temp = settingsPath + ".tmp";
                using (var stream = File.Create(temp)) new DataContractJsonSerializer(typeof(Preferences)).WriteObject(stream, prefs);
                if (File.Exists(settingsPath)) File.Replace(temp, settingsPath, settingsPath+".bak");
                else File.Move(temp, settingsPath);
            }
            catch (IOException e) { Log("settings_save_failed "+e.Message);if(!closed)ScheduleSave(); }
            catch (UnauthorizedAccessException e) { Log("settings_save_failed "+e.Message); }
        }

        void ScheduleSave() { if(!saveTimer.IsEnabled)saveTimer.Start(); }

        void RestorePosition()
        {
            if (!double.IsNaN(prefs.Left) && !double.IsNaN(prefs.Top) && !double.IsInfinity(prefs.Left) && !double.IsInfinity(prefs.Top))
            {
                var proposed = new Rect(prefs.Left, prefs.Top, PetWidth, Height);
                if (proposed.IntersectsWith(new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight)))
                { PetLeft = prefs.Left; Top = prefs.Top; return; }
            }
            ResetPosition();
        }

        void ResetPosition()
        {
            if (walking || IsWalkReturning) StopWalking(true);
            var area = SystemParameters.WorkArea;
            PetLeft = area.Right - PetWidth - 38;
            Top = area.Bottom - Height + Height * 0.065;
            Show();
            ScheduleSave();
        }

        void UpdatePose()
        {
            facing.ScaleX = currentFaceLeft ? 1 : -1;
            if (laughing || walking || IsWalkReturning) return;
            breathing.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            breathing.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            breathing.ScaleX = breathing.ScaleY = 1;
            if (!prefs.Breathe) return;
            var breathY = new DoubleAnimation(1, 1.024, TimeSpan.FromSeconds(1.8));
            breathY.AutoReverse = true;
            breathY.RepeatBehavior = RepeatBehavior.Forever;
            breathY.EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut };
            breathing.BeginAnimation(ScaleTransform.ScaleYProperty, breathY);
            var breathX = new DoubleAnimation(1, 1.016, TimeSpan.FromSeconds(1.8));
            breathX.AutoReverse = true;
            breathX.RepeatBehavior = RepeatBehavior.Forever;
            breathX.EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut };
            breathing.BeginAnimation(ScaleTransform.ScaleXProperty, breathX);
        }

        void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            StopWalking();
            holding = true;
            dragged = false;
            mouseDownScreen = PointToScreen(e.GetPosition(this));
            startPosition = new Point(PetLeft, Top);
            pet.CaptureMouse();
            e.Handled = true;
        }

        void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (!holding || e.LeftButton != MouseButtonState.Pressed) return;
            var screen = PointToScreen(e.GetPosition(this));
            var source = PresentationSource.FromVisual(this);
            var delta = screen - mouseDownScreen;
            if (source != null) delta = source.CompositionTarget.TransformFromDevice.Transform(delta);
            if (!dragged && delta.Length < 4) return;
            dragged = true;
            PetLeft = Math.Max(SystemParameters.VirtualScreenLeft - PetWidth * 0.3, Math.Min(SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - PetWidth * 0.6, startPosition.X + delta.X));
            Top = Math.Max(SystemParameters.VirtualScreenTop - Height * 0.03, Math.Min(SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - Height * 0.35, startPosition.Y + delta.Y));
        }

        void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!holding) return;
            holding = false;
            pet.ReleaseMouseCapture();
            if (!dragged) { if (!TryPokeBelly(e.GetPosition(pet))) { if (prefs.ClickBurst) BurstMiniFrogs(); else PlayLaugh(); } }
            ScheduleSave();
            e.Handled = true;
        }

        MenuItem Item(string label, Action action, bool checkable, bool isChecked)
        {
            var item = new MenuItem { Header = label, IsCheckable = checkable, IsChecked = isChecked };
            item.Click += delegate { action(); if(!closed)SavePreferences(); };
            return item;
        }

        void ClearMiniFrogs()
        {
            if (fission != null) fission.Clear();
        }

        void BurstMiniFrogs()
        {
            if (closed || verificationFolder != null) return;
            var physical = PointToScreen(new Point(walkTravel.X + PetWidth / 2, Height * .66));
            var monitor = Forms.Screen.FromPoint(new System.Drawing.Point((int)physical.X, (int)physical.Y)).WorkingArea;
            var source = PresentationSource.FromVisual(this);
            var transform = source == null ? Matrix.Identity : source.CompositionTarget.TransformFromDevice;
            var origin = transform.Transform(physical);
            var corner = transform.Transform(new Point(monitor.Left, monitor.Top));
            var end = transform.Transform(new Point(monitor.Right, monitor.Bottom));
            // A stable desktop layer lets the parent move without rebuilding or
            // removing existing flights. DirectComposition does not repaint the
            // empty desktop-sized region on every frame.
            var area = new Rect(corner, end);
            if (fission == null) fission = new FissionRenderer(this, miniSprite);
            fission.Burst(area, origin, prefs.BurstCount, Math.Max(42, Math.Min(96, Height * .25)) * 2.15);
            Log("fission_burst count=" + prefs.BurstCount);
        }

        void SelectFacing(bool left)
        {
            // Only an explicit menu choice changes the persisted startup pose.
            // Walking is free to change currentFaceLeft without changing it.
            if (walking || IsWalkReturning) StopWalking(true);
            prefs.FaceLeft=left;currentFaceLeft=left;
            facing.ScaleX=left?1:-1;
            SavePreferences();
        }

        void ApplyVolume() { if (audio != null) audio.Volume = prefs.Muted ? 0 : prefs.Volume; }

        bool? StartupPreference(bool? enabled = null)
        {
            try
            {
                if (!enabled.HasValue) return StartupRegistration.IsEnabled(Registry.CurrentUser);
                StartupRegistration.SetEnabled(Registry.CurrentUser, enabled.Value);
                return enabled;
            }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException || e is System.Security.SecurityException)) throw;
                Log("startup_registration_failed " + e.Message);
                if (enabled.HasValue)
                    MessageBox.Show("无法更改开机自启设置。\n" + e.Message, PetTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }
        }

        internal static MenuItem VolumeItem(Preferences preferences, Action changed)
        {
            var panel = new StackPanel { Width = 190, Margin = new Thickness(0, 4, 0, 6) };
            var label = new TextBlock { Text = "音量 " + Math.Round(preferences.Volume * 100) + "%", Margin = new Thickness(0, 0, 0, 6) };
            var slider = new Slider {
                Minimum = 0, Maximum = 100, Value = preferences.Volume * 100,
                SmallChange = 1, LargeChange = 10, TickFrequency = 1,
                IsMoveToPointEnabled = true, IsSnapToTickEnabled = true,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            System.Windows.Automation.AutomationProperties.SetName(slider, "大笑音量，百分比");
            panel.Children.Add(label);
            panel.Children.Add(slider);
            slider.ValueChanged += delegate {
                preferences.Volume = slider.Value / 100;
                preferences.Muted = false;
                label.Text = "音量 " + Math.Round(slider.Value) + "%";
                changed();
            };
            return new MenuItem { Header = panel, StaysOpenOnClick = true };
        }

        ContextMenu BuildMenu()
        {
            var menu = new ContextMenu { FontFamily = new FontFamily("Microsoft YaHei UI"), FontSize = 13 };
            menu.Closed += delegate { if(!closed)SavePreferences(); };
            menu.Items.Add(new MenuItem { Header = PetTitle, IsEnabled = false });
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("裂变小奶蛙", BurstMiniFrogs, false, false));
            var countMenu = new MenuItem { Header = "裂变数量（当前 " + prefs.BurstCount + " 只）" };
            foreach (int count in new[] { 5, 10, 15, 20 })
            {
                int selected = count;
                countMenu.Items.Add(Item(count + " 只", delegate { prefs.BurstCount = selected; ScheduleSave(); }, true, prefs.BurstCount == count));
            }
            menu.Items.Add(countMenu);
            menu.Items.Add(Item("清空小奶蛙", ClearMiniFrogs, false, false));
            menu.Items.Add(Item("左键点击裂变", delegate { prefs.ClickBurst = !prefs.ClickBurst; ScheduleSave(); }, true, prefs.ClickBurst));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("捧腹大笑", PlayLaugh, false, false));
            menu.Items.Add(Item("恢复静息", StopLaugh, false, false));
            var muteItem = Item("静音", delegate { prefs.Muted = !prefs.Muted; ApplyVolume(); ScheduleSave(); }, true, prefs.Muted);
            menu.Items.Add(VolumeItem(prefs, delegate { muteItem.IsChecked = prefs.Muted; ApplyVolume(); ScheduleSave(); }));
            menu.Items.Add(muteItem);
            menu.Items.Add(Item("走一走", delegate { walkOnce = true; nextWalkAt = 0; }, false, false));
            menu.Items.Add(Item("自动走动", delegate { prefs.AutoWalk = !prefs.AutoWalk; StopWalking(); nextWalkAt = walkClock.Elapsed.TotalSeconds+.5; ScheduleSave(); }, true, prefs.AutoWalk));
            menu.Items.Add(Item("自然眨眼", delegate { prefs.NaturalBlink = !prefs.NaturalBlink; ScheduleSave(); }, true, prefs.NaturalBlink));
            menu.Items.Add(Item("点击戳肚子", delegate { prefs.PokeBelly = !prefs.PokeBelly; ScheduleSave(); }, true, prefs.PokeBelly));
            menu.Items.Add(Item("轻微呼吸", delegate { prefs.Breathe = !prefs.Breathe; UpdatePose(); ScheduleSave(); }, true, prefs.Breathe));
            menu.Items.Add(Item("朝向左边", delegate { SelectFacing(true); }, true, prefs.FaceLeft));
            menu.Items.Add(Item("朝向右边", delegate { SelectFacing(false); }, true, !prefs.FaceLeft));
            var sizeMenu = new MenuItem { Header = "桌宠大小" };
            foreach (var size in new[] { 180, 240, 300, 400, 500 })
            {
                var target = size;
                sizeMenu.Items.Add(Item(size + " 像素", delegate {
                    StopWalking(true);
                    var feet = Top + Height * 0.92;
                    var center = PetLeft + PetWidth / 2;
                    Height = target;
                    walkSlot.Width = PetWidth;
                    Top = feet - Height * 0.92;
                    PetLeft = center - PetWidth / 2;
                    ScheduleSave();
                    WarmAnimation();
                }, true, Math.Abs(Height - size) < 1));
            }
            menu.Items.Add(sizeMenu);
            menu.Items.Add(Item("回到屏幕右下角", ResetPosition, false, false));
            if (verificationFolder == null)
            {
                var startupItem = new MenuItem { Header = StartupRegistration.Label, IsCheckable = true };
                menu.Opened += delegate {
                    var enabled = StartupPreference();
                    startupItem.IsEnabled = enabled.HasValue;
                    startupItem.IsChecked = enabled.GetValueOrDefault();
                };
                startupItem.Click += delegate {
                    if (!StartupPreference(startupItem.IsChecked).HasValue) startupItem.IsChecked = !startupItem.IsChecked;
                };
                menu.Items.Add(startupItem);
            }
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("关于与素材来源", delegate {
                MessageBox.Show(this, "奶蛙 · 定制版 0.15.1\n\n程序：本次独立编写的 C# / WPF 桌面程序。\n自然眨眼使用高清原图局部眼睑与眼周光照重建，视线固定；随机眨眼和戳肚子的交互思路参考 yugh6/Naiwa。\n静息形象：本次生成的 1024×1536 高清透明原图。\n步态：使用原始图像的腿与脚掌做关节动作，起步和收步使用原站姿。\n大笑：SeracLi/MyNaiwa 原片 1.25～8.75 秒，180 帧 / 24 FPS，保留原声，去掉末尾音效。\n大笑脚部采用平滑轮廓重建与 SeedVR2 视频细节修复。\n\n点肚子会凹陷回弹，点其他部位裂变；拖动移动；右键选择 5/10/15/20 只、捧腹大笑或调节音量；Esc 退出。", PetTitle, MessageBoxButton.OK, MessageBoxImage.Information);
            }, false, false));
            menu.Items.Add(Item("退出奶蛙", Close, false, false));
            return menu;
        }
    }

    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            int blinkIndex=Array.IndexOf(args,"--verify-blink");
            if(blinkIndex>=0 && blinkIndex+1<args.Length) { InteractionSurface.Verify(args[blinkIndex+1]); return 0; }
            int interactionIndex=Array.IndexOf(args,"--preview-interaction");
            if(interactionIndex>=0 && interactionIndex+1<args.Length) { InteractionSurface.Preview(args[interactionIndex+1]); return 0; }
            int fissionIndex = Array.IndexOf(args, "--verify-fission");
            if (fissionIndex >= 0 && fissionIndex + 1 < args.Length)
            {
                Directory.CreateDirectory(args[fissionIndex + 1]);
                try { FissionOverlay.VerifyAndPreview(args[fissionIndex + 1]); return 0; }
                catch (Exception e) { File.WriteAllText(Path.Combine(args[fissionIndex + 1], "fission-error.txt"), e.ToString()); return 1; }
            }
            int verifyIndex = Array.IndexOf(args, "--verify-assets");
            if (verifyIndex >= 0 && verifyIndex + 1 < args.Length)
            {
                try { PetWindow.VerifyAssets(args[verifyIndex + 1]); return 0; }
                catch (Exception e) { File.WriteAllText(Path.Combine(args[verifyIndex + 1], "verification-error.txt"), e.ToString()); return 1; }
            }
            int proofIndex = Array.IndexOf(args, "--render-idle-proof");
            if (proofIndex >= 0 && proofIndex + 1 < args.Length)
            {
                PetWindow.RenderIdleProof(args[proofIndex + 1]);
                return 0;
            }
            bool first;
            using (var mutex = new Mutex(true, "Local\\NaiwaCustomV02", out first))
            {
                if (!first) return 0;
                int diagnosticIndex = Array.IndexOf(args, "--diagnostics");
                if (diagnosticIndex >= 0 && diagnosticIndex + 1 < args.Length) PetWindow.DiagnosticPath = args[diagnosticIndex + 1];
                var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                app.DispatcherUnhandledException += delegate(object sender, DispatcherUnhandledExceptionEventArgs e) {
                    PetWindow.Log("exception " + e.Exception.ToString());
                    MessageBox.Show(e.Exception.Message, "奶蛙启动错误");
                    e.Handled = true;
                    app.Shutdown(1);
                };
                var window = new PetWindow();
                if (args.Contains("--inspect")) window.ShowInTaskbar = true;
                if (args.Contains("--smoke-test"))
                {
                    int ticks = 0;
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                    timer.Tick += delegate { ticks++; if (ticks == 1) window.PlayLaugh(); if (ticks == 19) { timer.Stop(); window.Close(); } };
                    timer.Start();
                }
                return app.Run(window);
            }
        }
    }
}
