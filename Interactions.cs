using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NaiwaCustom
{
    // Original-resolution eyelids share the idle surface and its alpha. Only
    // the timing/local-effect concept is referenced from yugh6/Naiwa.
    internal sealed class InteractionSurface
    {
        readonly byte[] source,working;
        readonly int width,height,stride;
        readonly WriteableBitmap bitmap;
        readonly Eyelid[] lids;
        internal InteractionSurface(BitmapSource idle)
        {
            var converted=new FormatConvertedBitmap(idle,PixelFormats.Pbgra32,null,0);
            width=converted.PixelWidth;height=converted.PixelHeight;stride=width*4;
            source=new byte[stride*height];working=new byte[source.Length];converted.CopyPixels(source,stride,0);
            bitmap=new WriteableBitmap(width,height,96,96,PixelFormats.Pbgra32,null);
            lids=new[]{new Eyelid(this,448.2,183.1,36.8,32.4,-.18),new Eyelid(this,345.4,196.0,9.5,25.0,.27)};
        }
        internal bool InBelly(Point p)
        {
            double x=(p.X-390)/205,y=(p.Y-790)/235;
            if(x*x+y*y>1||p.X<0||p.X>=width||p.Y<0||p.Y>=height)return false;
            return source[((int)p.Y*width+(int)p.X)*4+2]>140;
        }
        static double Smooth(double x) {x=Math.Max(0,Math.Min(1,x));return x*x*(3-2*x);}
        void Sample(double x,double y,byte[] target,int dest)
        {
            x=Math.Max(0,Math.Min(width-1.001,x));y=Math.Max(0,Math.Min(height-1.001,y));
            int ix=(int)x,iy=(int)y,p=iy*stride+ix*4;double fx=x-ix,fy=y-iy;
            double a=(1-fx)*(1-fy),b=fx*(1-fy),c=(1-fx)*fy,d=fx*fy;
            for(int k=0;k<4;k++)target[dest+k]=(byte)Math.Max(0,Math.Min(255,Math.Round(source[p+k]*a+source[p+4+k]*b+source[p+stride+k]*c+source[p+stride+4+k]*d)));
        }
        // A local quadratic colour field is fitted to yellow skin surrounding
        // the orbital rim, never to iris pixels. Unlike copying a cheek patch,
        // it continues the face's existing light gradient through the eyelid.
        sealed class Eyelid
        {
            readonly InteractionSurface owner;
            readonly double cx,cy,rx,ry,cos,sin;
            readonly double[][] colours=new double[3][];
            internal Eyelid(InteractionSurface owner,double cx,double cy,double rx,double ry,double angle)
            {
                this.owner=owner;this.cx=cx;this.cy=cy;this.rx=rx;this.ry=ry;cos=Math.Cos(angle);sin=Math.Sin(angle);
                var normal=new double[6,6];var rhs=new double[3,6];
                for(int y=(int)(cy-ry*2.3);y<=cy+ry*2.3;y++)for(int x=(int)(cx-rx*2.3);x<=cx+rx*2.3;x++)
                {
                    if(x<0||y<0||x>=owner.width||y>=owner.height)continue;
                    double dx=x-cx,dy=y-cy,u=(dx*cos+dy*sin)/rx,v=(-dx*sin+dy*cos)/ry,r=u*u+v*v;
                    if(r<2.3||r>5.2)continue;
                    int p=y*owner.stride+x*4;
                    if(owner.source[p+3]<250||owner.source[p+2]<owner.source[p+1]*1.06||owner.source[p+1]<owner.source[p]*1.45)continue;
                    double[] basis=Basis(u,v);double weight=1/(r*r);
                    for(int i=0;i<6;i++)
                    {
                        for(int j=0;j<6;j++)normal[i,j]+=basis[i]*basis[j]*weight;
                        for(int k=0;k<3;k++)rhs[k,i]+=basis[i]*owner.source[p+k]*weight;
                    }
                }
                for(int k=0;k<3;k++)
                {
                    var matrix=new double[6,7];
                    for(int i=0;i<6;i++){for(int j=0;j<6;j++)matrix[i,j]=normal[i,j];matrix[i,i]+=.001;matrix[i,6]=rhs[k,i];}
                    for(int i=0;i<6;i++)
                    {
                        int pivot=i;for(int j=i+1;j<6;j++)if(Math.Abs(matrix[j,i])>Math.Abs(matrix[pivot,i]))pivot=j;
                        for(int j=i;j<=6;j++){double swap=matrix[i,j];matrix[i,j]=matrix[pivot,j];matrix[pivot,j]=swap;}
                        double divisor=matrix[i,i];for(int j=i;j<=6;j++)matrix[i,j]/=divisor;
                        for(int row=0;row<6;row++)if(row!=i){double factor=matrix[row,i];for(int j=i;j<=6;j++)matrix[row,j]-=factor*matrix[i,j];}
                    }
                    colours[k]=new double[6];for(int i=0;i<6;i++)colours[k][i]=matrix[i,6];
                }
            }
            static double[] Basis(double u,double v){return new[]{1.0,u,v,u*u,u*v,v*v};}
            internal void Draw(double close)
            {
                if(close<=0)return;
                double reach=rx+ry+5;
                for(int y=Math.Max(0,(int)(cy-reach));y<=Math.Min(owner.height-1,cy+reach);y++)
                for(int x=Math.Max(0,(int)(cx-reach));x<=Math.Min(owner.width-1,cx+reach);x++)
                {
                    double dx=x-cx,dy=y-cy,u=dx*cos+dy*sin,v=-dx*sin+dy*cos;
                    double nx=u/rx,ny=v/ry,r=Math.Sqrt(nx*nx+ny*ny);
                    // Include the old globe's soft cast shadow. Leaving it
                    // behind would outline a circular sticker when closed.
                    double mask=1-Smooth((r-1.18)/.48);
                    if(mask<=0)continue;
                    int dest=y*owner.stride+x*4;
                    if(owner.source[dest+3]==0)continue;
                    double arc=Math.Sqrt(Math.Max(0,1-nx*nx));
                    double seam=ry*.26*arc;
                    double upper=-ry*arc*(1-close)+seam*close;
                    double lower=ry*arc*(1-close)+seam*close;
                    double cover=Math.Min(1,Smooth((upper-v+.65)/1.3)+Smooth((v-lower+.65)/1.3));
                    if(close>=.999)cover=1;
                    double alpha=mask*cover*Smooth(close/.13);
                    if(alpha<=0)continue;
                    double distance=Math.Min(Math.Abs(v-upper),Math.Abs(v-lower));
                    double edge= Math.Exp(-distance*distance/1.8)*Smooth(close/.25)*arc;
                    double fold=close>.95?Smooth((close-.95)/.05)*Math.Exp(-Math.Pow((v-seam)/.75,2))*arc:0;
                    double highlight=Math.Exp(-Math.Pow((v-upper+2.2)/1.8,2))*.035*close*arc;
                    double shade=1-edge*.20-fold*.25+highlight;
                    double[] basis=Basis(nx,ny);
                    for(int k=0;k<3;k++)
                    {
                        double skin=0;for(int i=0;i<6;i++)skin+=colours[k][i]*basis[i];
                        skin=Math.Max(0,Math.Min(255,skin*shade));
                        // Skin is premultiplied with the original pixel's alpha,
                        // so the far eyelid cannot expand the face silhouette.
                        skin*=owner.source[dest+3]/255.0;
                        owner.working[dest+k]=(byte)Math.Round(owner.working[dest+k]*(1-alpha)+skin*alpha);
                    }
                }
            }
        }
        internal BitmapSource Render(double closed,Point poke,double amount)
        {
            Buffer.BlockCopy(source,0,working,0,source.Length);
            if(Math.Abs(amount)>.0001)
            {
                const double rx=210,ry=205;
                int left=Math.Max(120,(int)(poke.X-rx)),right=Math.Min(790,(int)(poke.X+rx));
                int top=Math.Max(490,(int)(poke.Y-ry)),bottom=Math.Min(1060,(int)(poke.Y+ry));
                for(int y=top;y<bottom;y++)for(int x=left;x<right;x++)
                {
                    double dx=x-poke.X,dy=y-poke.Y,r=dx*dx/(rx*rx)+dy*dy/(ry*ry);
                    if(r>=1)continue;
                    double envelope=Smooth((y-490)/75.0)*Smooth((1060-y)/60.0);
                    double displacement=amount*(1-r)*(1-r)*envelope;
                    Sample(x+dx*displacement,y+dy*displacement*.65,working,y*stride+x*4);
                }
            }
            foreach(var lid in lids)lid.Draw(closed);
            bitmap.WritePixels(new Int32Rect(0,0,width,height),working,stride,0);
            return bitmap;
        }
        internal static double Closure(double elapsed)
        {
            if(elapsed<0||elapsed>=.235)return 0;
            if(elapsed<.07)return Smooth(elapsed/.07);
            if(elapsed<.105)return 1;
            return 1-Smooth((elapsed-.105)/.13);
        }
        internal static double Poke(double elapsed)
        {
            if(elapsed<0||elapsed>=.95)return 0;
            if(elapsed<.12)return .58*Math.Sin(elapsed/.12*Math.PI/2);
            double t=elapsed-.12;return .58*Math.Exp(-5.2*t)*Math.Cos(18*t);
        }
        internal static void Preview(string folder)
        {
            Directory.CreateDirectory(folder);var idle=PetWindow.LoadSprite();var surface=new InteractionSurface(idle);
            for(int i=0;i<240;i++)
            {
                double t=i/60.0;
                var frame=surface.Render(Closure(t<2?t-.65:(t-2.3)/3),new Point(),0);
                var visual=new DrawingVisual();
                using(var dc=visual.RenderOpen())
                {
                    dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(29,39,57)),null,new Rect(0,0,1024,660));
                    // Left: the standard 300-pixel desktop height. Right: the
                    // same rendered frame enlarged to inspect the eyelids.
                    dc.DrawImage(frame,new Rect(70,165,200,300));
                    dc.PushClip(new RectangleGeometry(new Rect(360,110,620,400)));
                    dc.DrawImage(frame,new Rect(360-310*2.7,110-125*2.7,2764.8,4147.2));dc.Pop();
                    var font=new Typeface("Microsoft YaHei UI");
                    dc.DrawText(new FormattedText(t<2?"自然速度 · 约 0.24 秒":"3 倍慢放 · 观察眼睑贴合",System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,font,22,Brushes.White,1),new Point(360,40));
                    dc.DrawText(new FormattedText("原图视线固定，不跟随鼠标",System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,font,18,Brushes.LightGray,1),new Point(360,570));
                }
                RenderOptions.SetBitmapScalingMode(visual,BitmapScalingMode.HighQuality);
                var image=new RenderTargetBitmap(1024,660,96,96,PixelFormats.Pbgra32);image.Render(visual);
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
                using(var file=File.Create(Path.Combine(folder,i.ToString("D3")+".png")))png.Save(file);
            }
        }
        internal static void Verify(string folder)
        {
            Directory.CreateDirectory(folder);
            var idle=PetWindow.LoadSprite();var surface=new InteractionSurface(idle);
            byte[] pixels=new byte[surface.source.Length];int changed=0;
            for(int f=0;f<=16;f++)
            {
                double closure=Closure(f/60.0);
                surface.Render(closure,new Point(),0).CopyPixels(pixels,surface.stride,0);
                for(int p=0;p<pixels.Length;p+=4)
                {
                    int x=(p/4)%surface.width,y=(p/4)/surface.width;
                    if(pixels[p+3]!=surface.source[p+3])throw new InvalidDataException("Blink altered silhouette alpha");
                    bool eye=x>=315&&x<=515&&y>=120&&y<=245;
                    for(int k=0;k<3;k++)if(pixels[p+k]!=surface.source[p+k])
                    {
                        changed++;
                        if(!eye||closure==0)throw new InvalidDataException("Blink changed original pixels outside eyelids or at rest");
                    }
                }
            }
            if(changed<100)throw new InvalidDataException("Blink did not animate");
            surface.Render(1,new Point(),0).CopyPixels(pixels,surface.stride,0);
            foreach(var point in new[]{new Point(448,183),new Point(345,196)})
            {
                int p=(int)point.Y*surface.stride+(int)point.X*4;
                if(pixels[p+2]<pixels[p+1]*1.05||pixels[p+1]<pixels[p]*1.4)throw new InvalidDataException("Closed lid retained iris colour");
            }
            surface.Render(0,new Point(365,850),Poke(.1)).CopyPixels(pixels,surface.stride,0);
            int bellyChanges=0;
            for(int p=0;p<pixels.Length;p++)if(pixels[p]!=surface.source[p])
            {
                if(p/surface.stride<490||p/surface.stride>=1060)throw new InvalidDataException("Belly feedback affected head or feet");
                bellyChanges++;
            }
            if(bellyChanges<100||!surface.InBelly(new Point(365,850))||surface.InBelly(new Point(448,183)))throw new InvalidDataException("Belly hit test/feedback regressed");
            // The old TrackEyes key is accepted as an unknown field, without
            // changing existing location, audio, size or animation preferences.
            const string legacy="{\"TrackEyes\":true,\"Height\":400,\"Left\":123,\"Top\":456,\"Volume\":0.37,\"Muted\":true,\"AutoWalk\":false,\"NaturalBlink\":false}";
            var serializer=new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(Preferences));
            using(var input=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(legacy)))
            {
                var prefs=(Preferences)serializer.ReadObject(input);
                if(prefs.Height!=400||prefs.Left!=123||prefs.Top!=456||Math.Abs(prefs.Volume-.37)>.00001||!prefs.Muted||prefs.AutoWalk||prefs.NaturalBlink)throw new InvalidDataException("Legacy preference migration regressed");
                using(var output=new MemoryStream())
                {serializer.WriteObject(output,prefs);if(System.Text.Encoding.UTF8.GetString(output.ToArray()).Contains("TrackEyes"))throw new InvalidDataException("Gaze preference still serialized");}
            }
            var watch=Stopwatch.StartNew();
            for(int i=0;i<60;i++)surface.Render(Closure((i%15)/60.0),new Point(),0);
            watch.Stop();
            File.WriteAllText(Path.Combine(folder,"blink-verification.txt"),"PASS: 17 blink frames; exact original at rest; unchanged body and alpha; both irises fully covered; belly hit test and feedback; legacy preferences preserved; no gaze preference.\nMean render: "+(watch.Elapsed.TotalMilliseconds/60).ToString("F2")+" ms\n");
        }
    }
    public partial class PetWindow
    {
        InteractionSurface interaction;
        readonly Stopwatch interactionClock=Stopwatch.StartNew();
        readonly Random interactionRandom=new Random();
        double lastInteraction,blinkAt=-10,nextBlink=4,pokeAt=-10;
        Point pokePoint;
        bool interactionShown;
        bool IsPoking { get { return interactionClock.Elapsed.TotalSeconds-pokeAt<.95; } }
        Point SpritePoint(Point p)
        {
            double scale=Math.Min(pet.ActualWidth/1024,pet.ActualHeight/1536);
            if(scale<=0)return new Point(-100,-100);
            return new Point((p.X-(pet.ActualWidth-1024*scale)/2)/scale,(p.Y-(pet.ActualHeight-1536*scale)/2)/scale);
        }
        bool TryPokeBelly(Point local)
        {
            if(!prefs.PokeBelly||laughing||playRequested)return false;
            if(interaction==null)interaction=new InteractionSurface(idle);
            var p=SpritePoint(local);if(!interaction.InBelly(p))return false;
            StopWalking(true);pokePoint=p;pokeAt=interactionClock.Elapsed.TotalSeconds;
            blinkAt=-10;nextBlink=pokeAt+4+interactionRandom.NextDouble()*4;return true;
        }
        void AdvanceInteractions()
        {
            if(closed||laughing||walking||IsWalkReturning||holding||playRequested)return;
            double now=interactionClock.Elapsed.TotalSeconds,dt=now-lastInteraction;
            if(dt<1.0/60)return;
            // Retain fractional time instead of restarting the interval on
            // each WPF tick, which can halve the rate on a 60 Hz display.
            lastInteraction=now-dt%(1.0/60);
            if(prefs.NaturalBlink&&!IsPoking&&now>=nextBlink)
            {blinkAt=now;nextBlink=now+4+interactionRandom.NextDouble()*4;}
            double blink=prefs.NaturalBlink?InteractionSurface.Closure(now-blinkAt):0;
            double poke=InteractionSurface.Poke(now-pokeAt);
            if(blink==0&&Math.Abs(poke)<.0001)
            {if(interactionShown){pet.Source=idle;interactionShown=false;}return;}
            if(interaction==null)interaction=new InteractionSurface(idle);
            pet.Source=interaction.Render(blink,pokePoint,poke);interactionShown=true;
        }
    }
}
