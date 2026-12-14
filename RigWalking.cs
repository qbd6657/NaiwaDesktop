using System;
using System.Diagnostics;
using System.IO;

using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace NaiwaCustom
{
    // Inverse texture mapping keeps one copy of the standing image. Interpolating
    // vertices (including during interruptions) never blends two silhouettes.
    internal sealed class WalkMesh
    {
        struct Vertex
        {
            public double X,Y;
            public Vertex(double x,double y) { X=x; Y=y; }
        }
        sealed class Layer
        {
            readonly int[] indices;
            readonly Vertex[][] keys;
            readonly Vertex[] pose;
            public Layer(BinaryReader reader)
            {
                pose = new Vertex[reader.ReadInt32()];
                indices = new int[3*reader.ReadInt32()];
                for(int i=0;i<indices.Length;i++) indices[i]=reader.ReadInt32();
                keys=new Vertex[WalkClip.FrameCount][];
                for(int k=0;k<keys.Length;k++) {
                    keys[k]=new Vertex[pose.Length];
                    for(int i=0;i<pose.Length;i++)
                        keys[k][i]=new Vertex(reader.ReadSingle(),reader.ReadSingle());
                }
            }
            public void Draw(int a,int b,double u,double weight,uint[] source,uint[] dest)
            {
                var rest=keys[0]; var first=keys[a]; var second=keys[b];
                for(int i=0;i<pose.Length;i++) {
                    pose[i].X=rest[i].X+weight*(first[i].X-rest[i].X+u*(second[i].X-first[i].X));
                    pose[i].Y=rest[i].Y+weight*(first[i].Y-rest[i].Y+u*(second[i].Y-first[i].Y));
                }
                for(int i=0;i<indices.Length;i+=3) {
                    int p=indices[i], q=indices[i+1], r=indices[i+2];
                    Triangle(pose[p],pose[q],pose[r],rest[p],rest[q],rest[r],source,dest);
                }
            }

            // Clip each scanline against the three oriented edges. One shared
            // edge may be drawn twice; both triangles sample the same texel.
            static bool Clip(double dx,double dy,double x,double y,double row,ref double lo,ref double hi)
            {
                double n=dx*(row-y)+0.00001;
                if(dy>0) hi=Math.Min(hi,x+n/dy);
                else if(dy<0) lo=Math.Max(lo,x+n/dy);
                else if(n<0) return false;
                return lo<=hi;
            }
            static void Triangle(Vertex a,Vertex b,Vertex c,Vertex s,Vertex t,Vertex v,uint[] src,uint[] dst)
            {
                int w=WalkClip.Patch.Width,h=WalkClip.Patch.Height;
                double bx=b.X-a.X,by=b.Y-a.Y,cx=c.X-a.X,cy=c.Y-a.Y;
                double det=bx*cy-by*cx;
                if(det<=0.000001) return;
                double xx=((t.X-s.X)*cy-(v.X-s.X)*by)/det;
                double xy=((v.X-s.X)*bx-(t.X-s.X)*cx)/det;
                double yx=((t.Y-s.Y)*cy-(v.Y-s.Y)*by)/det;
                double yy=((v.Y-s.Y)*bx-(t.Y-s.Y)*cx)/det;
                int top=Math.Max(0,(int)Math.Ceiling(Math.Min(a.Y,Math.Min(b.Y,c.Y))));
                int bottom=Math.Min(h-1,(int)Math.Max(a.Y,Math.Max(b.Y,c.Y)));
                for(int y=top;y<=bottom;y++) {
                    double lo=0,hi=w-1;
                    if(!Clip(bx,by,a.X,a.Y,y,ref lo,ref hi) ||
                       !Clip(cx-bx,cy-by,b.X,b.Y,y,ref lo,ref hi) ||
                       !Clip(-cx,-cy,c.X,c.Y,y,ref lo,ref hi)) continue;
                    int left=(int)Math.Ceiling(lo);
                    double sx=s.X+(left-a.X)*xx+(y-a.Y)*xy;
                    double sy=s.Y+(left-a.X)*yx+(y-a.Y)*yy;
                    for(int x=left;x<=hi;x++,sx+=xx,sy+=yx) {
                        int ix=(int)sx,iy=(int)sy;
                        if((uint)ix>=w-1 || (uint)iy>=h-1) continue;
                        int pos=iy*w+ix;
                        uint fx=(uint)Math.Max(0,(sx-ix)*256),fy=(uint)Math.Max(0,(sy-iy)*256);
                        uint color=Lerp(Lerp(src[pos],src[pos+1],fx),Lerp(src[pos+w],src[pos+w+1],fx),fy);
                        int d=y*w+x;
                        if(color>=0xff000000 || dst[d]==0) dst[d]=color;
                        else if(color!=0) { uint alpha=color>>24; dst[d]=color+Lerp(dst[d],0,alpha+(alpha>>7)); }
                    }
                }
            }
            static uint Lerp(uint a,uint b,uint k)
            {
                const uint mask=0xff00ff;
                uint rb=((a&mask)*(256-k)+(b&mask)*k+0x800080)>>8;
                uint ga=((a>>8&mask)*(256-k)+(b>>8&mask)*k+0x800080);
                return (rb&mask)|(ga&0xff00ff00);
            }
        }
        readonly Layer[] legs;
        readonly double[,] body=new double[WalkClip.FrameCount,3];
        readonly uint[] source, pixels;
        public readonly WriteableBitmap Surface;
        public WalkMesh(BitmapSource idle)
        {
            using(var reader=new BinaryReader(typeof(WalkMesh).Assembly.GetManifestResourceStream("NaiwaCustom.walk.rig"))) {
                if(reader.ReadInt32()!=WalkClip.FrameCount || reader.ReadInt32()!=WalkClip.FramesPerStep ||
                   reader.ReadInt32()!=WalkClip.FramesPerSecond || reader.ReadInt32()!=WalkClip.Stride)
                    throw new InvalidDataException("步态时间参数不匹配");
                for(int i=0;i<WalkClip.FrameCount;i++)
                    for(int j=0;j<3;j++) body[i,j]=reader.ReadDouble();
                legs=new Layer[]{new Layer(reader),new Layer(reader)};
            }
            Surface=new WriteableBitmap(new FormatConvertedBitmap(idle,PixelFormats.Pbgra32,null,0));
            var r=WalkClip.Patch;
            source=new uint[r.Width*r.Height]; pixels=new uint[source.Length];
            Surface.CopyPixels(r,source,r.Width*4,0);
        }
        public void Stand()
        {
            Surface.WritePixels(WalkClip.Patch,source,WalkClip.Patch.Width*4,0);
        }

        public void Draw(double frame,int steps,double weight,double scale,RotateTransform roll,TranslateTransform shift)
        {
            int f=(int)frame;
            int a=WalkClip.SourceFrame(f,steps), b=WalkClip.SourceFrame(Math.Min(f+1,steps*WalkClip.FramesPerStep),steps);
            double u=frame-f;
            shift.X=(body[a,0]+u*(body[b,0]-body[a,0]))*scale*weight;
            shift.Y=(body[a,1]+u*(body[b,1]-body[a,1]))*scale*weight;
            roll.Angle=(body[a,2]+u*(body[b,2]-body[a,2]))*weight*180/Math.PI;
            Array.Clear(pixels,0,pixels.Length);
            foreach(var leg in legs) leg.Draw(a,b,u,weight,source,pixels);
            Surface.WritePixels(WalkClip.Patch,pixels,WalkClip.Patch.Width*4,0);
        }
    }

    internal static class WalkClip
    {
        internal const int FramesPerStep = 30, FramesPerSecond = 60, MasterSteps = 6, MinimumSteps = 4;
        internal const int FrameCount = FramesPerStep * MasterSteps + 1;
        internal const double SourceHeight = 1536;
        internal const int Stride = 78;
        internal static readonly Int32Rect Patch = new Int32Rect(110, 958, 820, 578);

        internal static int SourceFrame(int frame, int steps)
        {
            // The first and last pair transition between resting and walking foot placement.
            // The middle pair starts and ends in the same local pose, so it can repeat.
            int lastPair = (steps - 2) * FramesPerStep;
            if (frame >= lastPair) return (MasterSteps - 2) * FramesPerStep + frame - lastPair;
            int middle = 2 * FramesPerStep;
            return frame < middle ? frame : middle + (frame - middle) % (2 * FramesPerStep);
        }

        internal static double PositionAt(double frame, int steps, double height)
        {
            // This is the root movement used when rendering the walking frames.
            // Fractional frames let desktop travel follow WPF's presentation clock.
            double t = Math.Max(0, Math.Min(steps, frame / FramesPerStep));
            double remaining = steps - t;
            double distance = t - 0.5;
            if (t < 1) distance = t * t / 2;
            else if (remaining < 1) distance = steps - 1 - remaining * remaining / 2;
            return distance * Stride * height / SourceHeight;
        }

        internal static int FitSteps(int preferred, double clearance, double height)
        {
            for (int steps = preferred; steps >= MinimumSteps; steps -= 2)
                if (PositionAt(steps * FramesPerStep, steps, height) <= clearance) return steps;
            return 0;
        }

        internal static int FinishAfter(double frame, int steps)
        {
            // Only enter the animated finish at a step boundary the clip actually supports.
            int earliest = Math.Max(MinimumSteps, (int)Math.Ceiling((2 + (double)frame / FramesPerStep) / 2) * 2);
            return Math.Min(steps, earliest);
        }

    }

    public partial class PetWindow
    {
        const double WalkReturnSeconds = 0.18;
        readonly Stopwatch walkClock = Stopwatch.StartNew();
        readonly Random walkRandom = new Random();
        readonly System.Windows.Controls.Grid walkSlot = new System.Windows.Controls.Grid();
        readonly TranslateTransform walkTravel = new TranslateTransform();
        double walkStartOffset;
        double PetWidth { get { return Height * .75; } }
        double PetLeft { get { return Left + walkTravel.X; } set { walkTravel.X=value-Left; } }
        WalkMesh walkMesh;
        readonly RotateTransform walkRoll=new RotateTransform();
        readonly TranslateTransform walkShift=new TranslateTransform();
        bool walking, walkOnce, walkRestoring;
        double nextWalkAt = 1, walkStart, walkOrigin, walkRestoreAt, walkFrame;
        int walkDirection, walkSteps;
        bool IsWalkReturning { get { return walkRestoring; } }

        void PrepareWalking()
        {
            walkMesh=new WalkMesh(idle);
            Log("walk_mesh_ready");
        }

        void RenderPose(double weight)
        {
            walkMesh.Draw(walkFrame,walkSteps,weight,Height/WalkClip.SourceHeight,walkRoll,walkShift);
            if(pet.Source!=walkMesh.Surface) pet.Source=walkMesh.Surface;
        }

        void RestoreWalkingIdle()
        {
            walkRestoring=false;
            walkRoll.Angle=walkShift.X=walkShift.Y=0;
            if(pet.Source==walkMesh.Surface) walkMesh.Stand(); else pet.Source=idle;
            interactionShown = false;
            blinkAt = -10;
            nextBlink = interactionClock.Elapsed.TotalSeconds + 4 + interactionRandom.NextDouble() * 4;
            UpdatePose();
            ScheduleSave();
        }

        void StopWalking(bool immediate = false)
        {
            nextWalkAt = walkClock.Elapsed.TotalSeconds + 3 + walkRandom.NextDouble() * 3;
            if (!walking && !IsWalkReturning) return;

            walking=false;
            if(immediate || walkFrame<=0) RestoreWalkingIdle();
            else if(!walkRestoring) {
                walkRestoring=true;
                walkRestoreAt=walkClock.Elapsed.TotalSeconds;
            }
        }

        // Keep the layered HWND stationary across starts, stops and reversals.
        // Only the sprite participates in hit testing and horizontal travel.
        void ConfigureLane()
        {
            walkSlot.Width=PetWidth;
            walkSlot.HorizontalAlignment=HorizontalAlignment.Left;
            Left=SystemParameters.VirtualScreenLeft;
            Width=SystemParameters.VirtualScreenWidth;
        }

        void BeginWalk(double now, double presentationTime)
        {
            int preferredSteps = 2 * walkRandom.Next(3, 6);
            walkOnce = false;
            walkOrigin = PetLeft;
            var physical = PointToScreen(new Point(walkTravel.X + PetWidth / 2, Height / 2));
            var area = Forms.Screen.FromPoint(new System.Drawing.Point((int)physical.X, (int)physical.Y)).WorkingArea;
            var source = PresentationSource.FromVisual(this);
            var matrix = source == null ? Matrix.Identity : source.CompositionTarget.TransformFromDevice;
            double min = matrix.Transform(new Point(area.Left, area.Top)).X;
            double max = Math.Max(min, matrix.Transform(new Point(area.Right, area.Bottom)).X - PetWidth);

            double leftClearance = walkOrigin - min, rightClearance = max - walkOrigin;
            walkDirection = currentFaceLeft ? -1 : 1;
            walkSteps = WalkClip.FitSteps(preferredSteps, currentFaceLeft ? leftClearance : rightClearance, Height);
            if (walkSteps == 0)
            {
                walkDirection = -walkDirection;
                walkSteps = WalkClip.FitSteps(preferredSteps, currentFaceLeft ? rightClearance : leftClearance, Height);
            }
            if (walkSteps == 0)
            {
                nextWalkAt = now + 3;
                return;
            }

            walking = true;
            walkStart = presentationTime;
            walkFrame = 0;
            if(pet.Source!=walkMesh.Surface) pet.Source=idle;
            interactionShown = false;
            blinkAt = -10;
            currentFaceLeft = walkDirection < 0;
            facing.ScaleX = currentFaceLeft ? 1 : -1;
            walkStartOffset = walkTravel.X;
            // Settle an active idle breath before the first foot leaves the floor.
            if (Math.Abs(breathing.ScaleY - 1) > 0.0001) walkStart += 0.40;
            var settle = TimeSpan.FromSeconds(walkStart - presentationTime);
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            breathing.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(breathing.ScaleX, 1, settle) { EasingFunction = ease });
            breathing.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(breathing.ScaleY, 1, settle) { EasingFunction = ease });
        }

        void AdvanceWalking(double presentationTime)
        {
            if (closed || walkMesh == null || !IsLoaded) return;
            double now = walkClock.Elapsed.TotalSeconds;
            if (walkRestoring)
            {
                double returning = now - walkRestoreAt;
                if (returning >= WalkReturnSeconds) RestoreWalkingIdle();
                else
                {
                    double t = returning / WalkReturnSeconds;
                    RenderPose(1-t*t*(3-2*t));
                }
                return;
            }

            if (holding || laughing || playRequested || IsPoking || (pet.ContextMenu != null && pet.ContextMenu.IsOpen))
            {
                if (walking) StopWalking();
                nextWalkAt = now + 1;
                return;
            }
            if (!walking)
            {
                if (!walkOnce && pet.IsMouseOver) { nextWalkAt = now + 1; return; }
                if ((!prefs.AutoWalk && !walkOnce) || now < nextWalkAt) return;
                BeginWalk(now, presentationTime);
                if (!walking) return;
            }

            double elapsed = Math.Max(0, presentationTime - walkStart);
            double frame = Math.Min(walkSteps*WalkClip.FramesPerStep,elapsed*WalkClip.FramesPerSecond);
            if (pet.IsMouseOver) walkSteps = WalkClip.FinishAfter(frame, walkSteps);
            if(frame==walkFrame) return;
            walkFrame=frame;
            walkTravel.X = walkStartOffset + walkDirection * WalkClip.PositionAt(frame,walkSteps,Height);
            if(frame < walkSteps*WalkClip.FramesPerStep) RenderPose(1);
            else {

                walking = false;
                nextWalkAt = now + 3 + walkRandom.NextDouble() * 3;
                RestoreWalkingIdle();
            }
        }
    }
}
