using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace DesktopKitten {
    public static class WindowNative {
        [StructLayout(LayoutKind.Sequential)] public struct Point { public int X,Y; }
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point p);
        [DllImport("user32.dll", EntryPoint="GetWindowLongW")] static extern int GetWindowLong(IntPtr h,int index);
        [DllImport("user32.dll", EntryPoint="SetWindowLongW")] static extern int SetWindowLong(IntPtr h,int index,int value);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int width,int height,uint flags);
        public static void RaiseWithoutActivation(Window w){var h=new WindowInteropHelper(w).Handle;if(h!=IntPtr.Zero)SetWindowPos(h,new IntPtr(-1),0,0,0,0,0x0001|0x0002|0x0010);}
        public static void NoActivate(Window w, bool toolWindow) { var h=new WindowInteropHelper(w).Handle; int style=GetWindowLong(h,-20)|0x08000000; SetWindowLong(h,-20,toolWindow?style|0x80:style&~0x80); }
        public static void Interactive(Window w,bool active){var h=new WindowInteropHelper(w).Handle;int style=GetWindowLong(h,-20);SetWindowLong(h,-20,active?style&~0x08000000:style|0x08000000);}
        public static System.Windows.Point Cursor(Window w) {
            Point p; GetCursorPos(out p); var source=PresentationSource.FromVisual(w);
            return source==null ? new System.Windows.Point(p.X,p.Y) : source.CompositionTarget.TransformFromDevice.Transform(new System.Windows.Point(p.X,p.Y));
        }
        public static Rect WorkArea(Window w, System.Windows.Point near) {
            var source=PresentationSource.FromVisual(w); var toDevice=source==null?Matrix.Identity:source.CompositionTarget.TransformToDevice;
            var fromDevice=source==null?Matrix.Identity:source.CompositionTarget.TransformFromDevice;
            var p=toDevice.Transform(near); var area=Forms.Screen.FromPoint(new System.Drawing.Point((int)p.X,(int)p.Y)).WorkingArea;
            var a=fromDevice.Transform(new System.Windows.Point(area.Left,area.Top)); var b=fromDevice.Transform(new System.Windows.Point(area.Right,area.Bottom));
            return new Rect(a,b);
        }
        public static void Clamp(Window w) {
            var area=WorkArea(w,new System.Windows.Point(w.Left+w.Width/2,w.Top+w.Height/2));
            w.Left=Math.Max(area.Left,Math.Min(w.Left,area.Right-w.Width)); w.Top=Math.Max(area.Top,Math.Min(w.Top,area.Bottom-w.Height));
        }
    }
    public sealed class Assets {
        public readonly BitmapSource Portrait;
        public readonly GazeAnimation Gaze;
        public readonly WorkAnimation Work;
        public readonly WorkAnimation Complete;
        public readonly PettingAnimation Petting;
        public readonly WorkAnimation PettingLayout;
        public readonly IdleAnimation Idle;
        public readonly WalkAnimation Walk;
        readonly Dictionary<string,byte[]> pettingPixels=new Dictionary<string,byte[]>();
        byte[] pettingBlend;
        WriteableBitmap pettingSurface;
        byte[][] idleBlinkPixels;
        byte[] idleBasePixels, idleBlinkBlend;
        WriteableBitmap idleBlinkSurface;
        readonly string directory;
        readonly Dictionary<string,BitmapSource> frames=new Dictionary<string,BitmapSource>();
        static BitmapSource Load(string path) {
            var b=new BitmapImage(); b.BeginInit(); b.UriSource=new Uri(path); b.CacheOption=BitmapCacheOption.OnLoad; b.EndInit(); b.Freeze(); return b;
        }
        public Assets(string directory) {
            this.directory=directory;
            Portrait=Load(Path.Combine(directory,"portrait.png"));
            Gaze=GazeAnimation.Load(Path.Combine(directory,"gaze","animation.json"));
            Work=WorkAnimation.Load(Path.Combine(directory,"work","animation.json"));
            Complete=WorkAnimation.Load(Path.Combine(directory,"complete","animation.json"));
            if(Complete!=null && Work!=null && Complete.HandoffWorkIndex>=Work.Loop.Length)throw new InvalidDataException("完成动画交接帧超出工作循环");
            Petting=PettingAnimation.Load(Path.Combine(directory,"petting","animation.json"));
            if(Petting!=null)PettingLayout=new WorkAnimation{Width=Petting.width,Height=Petting.height,OriginX=-Petting.catOrigin[0],OriginY=-Petting.catOrigin[1]};
            Idle=IdleAnimation.Load(Path.Combine(directory,"idle","animation.json"));
            Walk=WalkAnimation.Load(Path.Combine(directory,"walk","animation.json"));
        }
        public BitmapSource Frame(int row,int column,int phase) {
            if(row!=0||column==0)phase=0;
            string key=row+":"+column+":"+phase; BitmapSource bitmap;
            if(!frames.TryGetValue(key,out bitmap)) {
                // Pixel-identical small files are loaded on demand, not the whole animated spritesheet.
                bitmap=Load(Path.Combine(directory,"frames",row+"-"+column+"-"+phase+".png"));frames[key]=bitmap;
            }
            return bitmap;
        }
        public BitmapSource GazeFrame(int direction){
            if(direction<0||direction>=Gaze.Count)throw new ArgumentOutOfRangeException("direction");
            string key="gaze:"+direction;BitmapSource bitmap;
            if(!frames.TryGetValue(key,out bitmap)){
                bitmap=Load(Path.Combine(directory,"gaze",Gaze.Frames[direction]));
                if(bitmap.PixelWidth!=Gaze.Width||bitmap.PixelHeight!=Gaze.Height)throw new InvalidDataException("转头图片尺寸不符");
                frames[key]=bitmap;
            }
            return bitmap;
        }
        public BitmapSource WorkFrame(WorkPose pose) {
            BitmapSource bitmap;
            if(!frames.TryGetValue(pose.Key,out bitmap)) {
                bitmap=Load(Path.Combine(directory,"work",pose.File));
                if(bitmap.PixelWidth!=Work.Width||bitmap.PixelHeight!=Work.Height)throw new InvalidDataException("工作动画图片尺寸不符");
                frames[pose.Key]=bitmap;
            }
            return bitmap;
        }
        public BitmapSource CompletionFrame(WorkPose pose) {
            string key="complete:file:"+pose.File;BitmapSource bitmap;
            if(!frames.TryGetValue(key,out bitmap)) {
                bitmap=Load(Path.Combine(directory,"complete",pose.File));
                if(bitmap.PixelWidth!=Complete.Width||bitmap.PixelHeight!=Complete.Height)throw new InvalidDataException("完成动画图片尺寸不符");
                frames[key]=bitmap;
            }
            return bitmap;
        }
        byte[] PettingPixels(string id){
            byte[] pixels;if(pettingPixels.TryGetValue(id,out pixels))return pixels;
            string filename;if(!Petting.frameFiles.TryGetValue(id,out filename))throw new InvalidDataException("悬停图片编号无效");
            var source=Load(Path.Combine(directory,"petting",filename));
            if(source.PixelWidth!=Petting.width||source.PixelHeight!=Petting.height)throw new InvalidDataException("悬停图片尺寸不符");
            var bitmap=new FormatConvertedBitmap(source,PixelFormats.Pbgra32,null,0);pixels=new byte[Petting.width*Petting.height*4];bitmap.CopyPixels(pixels,Petting.width*4,0);pettingPixels[id]=pixels;return pixels;
        }
        public void CapturePetting(BitmapSource source){
            if(source!=null&&Idle!=null&&source.PixelWidth==Idle.Width&&source.PixelHeight==Idle.Height)source=new CroppedBitmap(source,new Int32Rect(-Idle.OriginX,-Idle.OriginY,192,208));
            if(source!=null&&Idle!=null&&Idle.Startup!=null&&source.PixelWidth==Idle.Startup.Width&&source.PixelHeight==Idle.Startup.Height)source=new CroppedBitmap(source,new Int32Rect(-Idle.Startup.OriginX,-Idle.Startup.OriginY,192,208));
            if(source!=null&&Walk!=null&&source.PixelWidth==Walk.Width&&source.PixelHeight==Walk.Height)source=new CroppedBitmap(source,new Int32Rect(-Walk.OriginX,-Walk.OriginY,192,208));
            if(source==null||source.PixelWidth!=192||source.PixelHeight!=208)source=Frame(0,0,0);
            var bitmap=new FormatConvertedBitmap(source,PixelFormats.Pbgra32,null,0);var small=new byte[192*208*4];bitmap.CopyPixels(small,192*4,0);
            var padded=new byte[Petting.width*Petting.height*4];
            for(int y=0;y<208;y++)Array.Copy(small,y*192*4,padded,((y+Petting.catOrigin[1])*Petting.width+Petting.catOrigin[0])*4,192*4);
            pettingPixels["captured"]=padded;
        }
        public BitmapSource IdleFrame(IdlePose pose){
            string path=Path.Combine(directory,"idle",pose.Folder,"frame-"+pose.FrameIndex.ToString("000")+".png");
            string key="idle-v2:"+pose.Folder+":"+pose.FrameIndex;
            BitmapSource bitmap;
            if(!frames.TryGetValue(key,out bitmap)){
                bitmap=Load(path);
                if(bitmap.PixelWidth!=Idle.Width||bitmap.PixelHeight!=Idle.Height)throw new InvalidDataException("待机动画图片尺寸不符");
                frames[key]=bitmap;
            }
            if(pose.BlinkPhase<=0||Idle.BlinkFiles==null||pose.BlinkPhase>Idle.BlinkFiles.Length)return bitmap;
            int stride=Idle.Width*4,bytes=Idle.Height*stride,bIdx=pose.BlinkPhase-1;
            if(idleBlinkPixels==null)idleBlinkPixels=new byte[Idle.BlinkFiles.Length][];
            if(idleBlinkPixels[bIdx]==null){
                var blinkImg=Load(Path.Combine(directory,"idle",Idle.BlinkFiles[bIdx].Replace('/',Path.DirectorySeparatorChar)));
                var blinkConv=new FormatConvertedBitmap(blinkImg,PixelFormats.Pbgra32,null,0);
                var buf=new byte[bytes];blinkConv.CopyPixels(buf,stride,0);idleBlinkPixels[bIdx]=buf;
            }
            if(idleBasePixels==null)idleBasePixels=new byte[bytes];
            if(idleBlinkBlend==null)idleBlinkBlend=new byte[bytes];
            if(idleBlinkSurface==null)idleBlinkSurface=new WriteableBitmap(Idle.Width,Idle.Height,96,96,PixelFormats.Pbgra32,null);
            new FormatConvertedBitmap(bitmap,PixelFormats.Pbgra32,null,0).CopyPixels(idleBasePixels,stride,0);
            var ov=idleBlinkPixels[bIdx];
            for(int i=0;i<bytes;i+=4){
                byte sa=ov[i+3];
                if(sa==0){idleBlinkBlend[i]=idleBasePixels[i];idleBlinkBlend[i+1]=idleBasePixels[i+1];idleBlinkBlend[i+2]=idleBasePixels[i+2];idleBlinkBlend[i+3]=idleBasePixels[i+3];continue;}
                if(sa==255){idleBlinkBlend[i]=ov[i];idleBlinkBlend[i+1]=ov[i+1];idleBlinkBlend[i+2]=ov[i+2];idleBlinkBlend[i+3]=255;continue;}
                int inv=255-sa;
                idleBlinkBlend[i]=(byte)Math.Min(255,ov[i]+(idleBasePixels[i]*inv+127)/255);
                idleBlinkBlend[i+1]=(byte)Math.Min(255,ov[i+1]+(idleBasePixels[i+1]*inv+127)/255);
                idleBlinkBlend[i+2]=(byte)Math.Min(255,ov[i+2]+(idleBasePixels[i+2]*inv+127)/255);
                idleBlinkBlend[i+3]=(byte)Math.Min(255,sa+(idleBasePixels[i+3]*inv+127)/255);
            }
            idleBlinkSurface.WritePixels(new Int32Rect(0,0,Idle.Width,Idle.Height),idleBlinkBlend,stride,0);
            return idleBlinkSurface;
        }
        public BitmapSource StartupFrame(int index){
            var s=Idle.Startup;string key="startup:"+index;BitmapSource bitmap;
            if(!frames.TryGetValue(key,out bitmap)){
                bitmap=Load(Path.Combine(directory,"idle",s.Folder,"frame-"+index.ToString("000")+".png"));
                if(bitmap.PixelWidth!=s.Width||bitmap.PixelHeight!=s.Height)throw new InvalidDataException("启动动画图片尺寸不符");
                frames[key]=bitmap;
            }
            return bitmap;
        }
        public BitmapSource WalkFrame(WalkPose pose){
            BitmapSource bitmap;
            if(!frames.TryGetValue(pose.Key,out bitmap)){
                bitmap=Load(Path.Combine(directory,"walk",pose.Folder,"frame-"+pose.FrameIndex.ToString("000")+".png"));
                if(bitmap.PixelWidth!=Walk.Width||bitmap.PixelHeight!=Walk.Height)throw new InvalidDataException("行走动画图片尺寸不符");
                frames[pose.Key]=bitmap;
            }
            return bitmap;
        }
        public BitmapSource PettingFrame(PettingLayer[] layers){
            if(pettingSurface==null){pettingSurface=new WriteableBitmap(Petting.width,Petting.height,96,96,PixelFormats.Pbgra32,null);pettingBlend=new byte[Petting.width*Petting.height*4];}
            var buffers=layers.Select(f=>PettingPixels(f.id)).ToArray();
            if(layers.Length==1&&Math.Abs(layers[0].weight-1)<1e-9)Array.Copy(buffers[0],pettingBlend,pettingBlend.Length);
            else for(int i=0;i<pettingBlend.Length;i++){double value=0;for(int j=0;j<layers.Length;j++)value+=buffers[j][i]*layers[j].weight;pettingBlend[i]=(byte)Math.Min(255,Math.Max(0,Math.Round(value)));}
            pettingSurface.WritePixels(new Int32Rect(0,0,Petting.width,Petting.height),pettingBlend,Petting.width*4,0);return pettingSurface;
        }
    }
    public sealed class PetWindow : Window {
        readonly KittenApp app;
        readonly Canvas stage;
        readonly Image picture;
        readonly WorkAnimation canvasLayout;
        WorkAnimation displayedClip;
        readonly DispatcherTimer timer;
        readonly Stopwatch clock=Stopwatch.StartNew();
        readonly WorkSession workSession=new WorkSession();
        readonly CompletionReturn completionReturn;
        readonly CompletionAttention completionAttention=new CompletionAttention();
        readonly byte[] pointerPixel=new byte[4];
        Point? qaCompletionPointer;
        Point? lastCompletionPointer;
        WorkPose lastCompletionPose;
        double completionIdleUntil;
        readonly PettingPlayer petting;
        readonly IdleScheduler idleScheduler;
        readonly WalkPlayer walk;
        bool wideIdle;
        double pettingIdleOrigin=-1;
        double displayScale;
        string state="idle", frameKey=null;
        double stateStart;
        int gaze=-1;
        readonly GazeFollower gazeFollower=new GazeFollower();
        bool mouseDown,dragging,hovered;
        System.Windows.Point down,origin;
        public string ActiveState {get{return state;}}
        public string CurrentFrame {get{return frameKey;}}
        public int FrameUpdates {get;private set;}
        internal BitmapSource QaDisplayedFrame {get{if(!app.Qa)throw new InvalidOperationException("QA only");return picture.Source as BitmapSource;}}
        internal Rect QaPictureBounds {get{if(!app.Qa)throw new InvalidOperationException("QA only");return new Rect(Canvas.GetLeft(picture),Canvas.GetTop(picture),picture.Width,picture.Height);}}
        internal void QaRender(){if(!app.Qa)throw new InvalidOperationException("QA only");Render();}
        public double AnimationTime {get{return clock.Elapsed.TotalMilliseconds;}}
        static WorkAnimation ComputeCanvasLayout(Assets art){
            var bounds=new Rect(0,0,192,208);
            if(art.Idle!=null){
                if(art.Idle.Layout!=null)bounds.Union(new Rect(art.Idle.Layout.OriginX,art.Idle.Layout.OriginY,art.Idle.Layout.Width,art.Idle.Layout.Height));
                if(art.Idle.Startup!=null&&art.Idle.Startup.Layout!=null)bounds.Union(new Rect(art.Idle.Startup.Layout.OriginX,art.Idle.Startup.Layout.OriginY,art.Idle.Startup.Layout.Width,art.Idle.Startup.Layout.Height));
            }
            if(art.Work!=null)bounds.Union(new Rect(art.Work.OriginX,art.Work.OriginY,art.Work.Width,art.Work.Height));
            if(art.Complete!=null)bounds.Union(new Rect(art.Complete.OriginX,art.Complete.OriginY,art.Complete.Width,art.Complete.Height));
            if(art.PettingLayout!=null)bounds.Union(new Rect(art.PettingLayout.OriginX,art.PettingLayout.OriginY,art.PettingLayout.Width,art.PettingLayout.Height));
            if(art.Walk!=null&&art.Walk.Layout!=null)bounds.Union(new Rect(art.Walk.Layout.OriginX,art.Walk.Layout.OriginY,art.Walk.Layout.Width,art.Walk.Layout.Height));
            return new WorkAnimation{OriginX=(int)Math.Floor(bounds.Left),OriginY=(int)Math.Floor(bounds.Top),Width=(int)Math.Ceiling(bounds.Width),Height=(int)Math.Ceiling(bounds.Height)};
        }
        WorkAnimation CurrentClip {get{
            if(state=="petting")return app.Art.PettingLayout;
            if(state=="complete"||state=="complete-return")return app.Art.Complete;
            if(state=="running")return app.Art.Work;
            if((state=="running-left"||state=="running-right"||state=="walk-return")&&app.Art.Walk!=null)return app.Art.Walk.Layout;
            if(state=="startup"&&app.Art.Idle!=null&&app.Art.Idle.Startup!=null)return app.Art.Idle.Startup.Layout;
            if(state=="idle"&&wideIdle&&app.Art.Idle!=null)return app.Art.Idle.Layout;
            return null;
        }}
        public Rect CatBounds { get {
            return new Rect(Left-canvasLayout.OriginX*displayScale,Top-canvasLayout.OriginY*displayScale,192*displayScale,208*displayScale);
        } }
        public Rect ArtworkBounds { get {
            var clip=CurrentClip;var cat=CatBounds;
            return new Rect(cat.Left+(clip!=null?clip.OriginX:0)*displayScale,cat.Top+(clip!=null?clip.OriginY:0)*displayScale,(clip!=null?clip.Width:192)*displayScale,(clip!=null?clip.Height:208)*displayScale);
        } }
        public PetWindow(KittenApp app) {
            this.app=app;canvasLayout=ComputeCanvasLayout(app.Art);completionReturn=new CompletionReturn(app.Art.Complete);if(app.Art.Petting!=null)petting=new PettingPlayer(app.Art.Petting);if(app.Art.Idle!=null)idleScheduler=new IdleScheduler(app.Art.Idle);if(app.Art.Walk!=null)walk=new WalkPlayer(app.Art.Walk);if(app.Art.Idle!=null&&app.Art.Idle.Startup!=null&&app.Config.Animations){state="startup";stateStart=clock.Elapsed.TotalMilliseconds;}displayScale=PetSizing.Scale(app.Config.PetSize);Title="桌面小猫";WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;
            AllowsTransparency=true;Background=Brushes.Transparent;Topmost=true;ShowInTaskbar=app.Qa;ShowActivated=false;
            stage=new Canvas();picture=new Image {Stretch=Stretch.Uniform};RenderOptions.SetBitmapScalingMode(picture,BitmapScalingMode.HighQuality);stage.Children.Add(picture);Content=stage;
            ApplyWindowLayout();
            SourceInitialized+=(s,e)=>WindowNative.NoActivate(this,!app.Qa);
            Loaded+=(s,e)=> {var area=WindowNative.WorkArea(this,WindowNative.Cursor(this));var pos=PetSizing.InitialPosition(app.Config,area,PetSizing.Dimensions(app.Config.PetSize));ApplyWindowLayout();PlaceCat(pos.X,pos.Y);Clamp();Render();};
            MouseLeftButtonDown+=(s,e)=> {
                if(e.ClickCount==2){app.OpenPanel();e.Handled=true;return;}
                BeginPointerPress(WindowNative.Cursor(this));CaptureMouse();
            };
            MouseMove+=(s,e)=>MovePointer(WindowNative.Cursor(this));
            MouseLeftButtonUp+=(s,e)=> {if(!mouseDown)return;EndPointerPress();ReleaseMouseCapture();};
            LostMouseCapture+=(s,e)=> {mouseDown=false;if(dragging)EndDrag(false);};
            MouseEnter+=(s,e)=>{hovered=true;if(petting==null&&!dragging&&app.Status.State!="running"&&!app.Completion.Active)SetState("jumping");};
            MouseLeave+=(s,e)=>{hovered=false;};
            ContextMenu=new ContextMenu{StaysOpen=false};
            AddMenu("打开猫咪小管家",()=>app.OpenPanel());AddMenu("隐藏小猫",()=>app.HidePet());
            AddMenu("草鱼的任务通知",()=>app.OpenTasks());
            AddMenu("今日小事",()=>app.OpenToday());AddMenu("安静30分钟",()=>app.SetQuietMinutes(30));AddMenu("安静1小时",()=>app.SetQuietMinutes(60));AddMenu("恢复提醒",()=>app.ResumeReminders());
            ContextMenu.Items.Add(new Separator());AddMenu("退出桌面小猫",()=>app.TryQuit());
            new PetContextMenu(this,ContextMenu);
            timer=new DispatcherTimer(DispatcherPriority.Background) {Interval=TimeSpan.FromMilliseconds(50)};timer.Tick+=(s,e)=>Render();timer.Start();
            IsVisibleChanged+=(s,e)=>{if(IsVisible)timer.Start();else timer.Stop();};
            LocationChanged+=(s,e)=>app.PositionBubble();SizeChanged+=(s,e)=>app.PositionBubble();
            Closed+=(s,e)=>timer.Stop();
        }
        void BeginPointerPress(Point current){mouseDown=true;down=current;origin=new Point(CatBounds.Left,CatBounds.Top);}
        void MovePointer(Point current){
            if(!mouseDown)return;var delta=current-down;
            if(!dragging&&delta.Length>4){
                // A drag is acknowledgement, not a new review of the same turn.
                // Do this before the walking pose takes ownership of the canvas.
                if(!app.Config.ShowCompletionPopup)app.DismissCompletion();
                dragging=true;
            }
            if(dragging){
                double x=origin.X+delta.X,y=origin.Y+delta.Y;
                string nextDir=state!="running-left"&&state!="running-right"?(delta.X<0?"running-left":"running-right"):(Math.Abs(x-CatBounds.Left)>0.2?(x<CatBounds.Left?"running-left":"running-right"):state);
                SetState(nextDir);
                PlaceCat(x,y);
                app.PositionBubble();
            }
        }
        void EndPointerPress(){mouseDown=false;if(dragging)EndDrag(true);}
        void EndDrag(bool persistPosition){
            dragging=false;Clamp();
            if(persistPosition){app.Config.X=CatBounds.Left;app.Config.Y=CatBounds.Top;app.Config.HasPosition=true;app.Persist();}
            app.Completion.Update(app.Status,clock.Elapsed.TotalMilliseconds,app.Config.MonitorCodex&&app.Art.Complete!=null);
            workSession.Update(app.Status.State=="running",clock.Elapsed.TotalMilliseconds);
            string next=app.Completion.Active?(app.Completion.AwaitingHandoff?"running":"complete"):(app.Completion.SuppressReview(app.Status)?"idle":app.Status.State);
            if(next=="unknown")next="idle";
            if(next=="idle"&&walk!=null&&walk.BeginExit(clock.Elapsed.TotalMilliseconds,app.Config.Animations)){SetState("walk-return");return;}
            if(walk!=null)walk.Cancel();
            UpdateStatus();
        }
        internal void QaCompletionPointer(Point point){if(!app.HeadlessQa)throw new InvalidOperationException("Headless QA only");qaCompletionPointer=point;}
        internal void QaBeginPress(Point point){if(!app.HeadlessQa)throw new InvalidOperationException("Headless QA only");BeginPointerPress(point);}
        internal void QaMovePointer(Point point){if(!app.HeadlessQa)throw new InvalidOperationException("Headless QA only");MovePointer(point);}
        internal void QaEndPress(){if(!app.HeadlessQa)throw new InvalidOperationException("Headless QA only");EndPointerPress();}
        bool CompletionPointerInside(out bool moved){
            moved=false;if(app.HeadlessQa&&!qaCompletionPointer.HasValue)return false;
            var absolute=app.HeadlessQa?qaCompletionPointer.Value:WindowNative.Cursor(this);
            moved=lastCompletionPointer.HasValue&&(absolute-lastCompletionPointer.Value).Length>.1;lastCompletionPointer=absolute;
            if(!app.HeadlessQa&&!IsMouseOver)return false;
            var artBounds=ArtworkBounds;
            var point=app.HeadlessQa?absolute:absolute-new Vector(artBounds.Left,artBounds.Top);
            var bitmap=picture.Source as BitmapSource;
            int x=(int)Math.Floor(point.X/displayScale),y=(int)Math.Floor(point.Y/displayScale);
            if(bitmap==null||point.X<0||point.Y<0||x>=bitmap.PixelWidth||y>=bitmap.PixelHeight||bitmap.Format.BitsPerPixel!=32)return false;
            bitmap.CopyPixels(new Int32Rect(x,y,1,1),pointerPixel,4,0);return pointerPixel[3]>=32;
        }
        void AddMenu(string text,Action action){var item=new MenuItem{Header=text};item.Click+=(s,e)=>action();ContextMenu.Items.Add(item);}
        public void ApplySize(){
            var dimensions=PetSizing.Dimensions(app.Config.PetSize);
            bool positioned=IsLoaded&&!double.IsNaN(Left)&&!double.IsNaN(Top);
            // Size presets refer to the cat, not the cat-plus-keyboard rectangle.
            var bounds=positioned?PetSizing.ResizeKeepingFeet(CatBounds,app.Config.PetSize):new Rect(0,0,dimensions.Width,dimensions.Height);
            displayScale=PetSizing.Scale(app.Config.PetSize);ApplyWindowLayout();
            if(positioned){PlaceCat(bounds.Left,bounds.Top);Clamp();app.Config.X=CatBounds.Left;app.Config.Y=CatBounds.Top;app.Config.HasPosition=true;}
            gaze=-1;gazeFollower.Reset();frameKey=null;Render();if(positioned)app.PositionBubble();
        }
        public void Clamp(){
            if(double.IsNaN(Left)||double.IsNaN(Top))return;
            var cat=CatBounds;
            var area=WindowNative.WorkArea(this,new Point(cat.Left+cat.Width/2,cat.Top+cat.Height/2));
            double x=Math.Max(area.Left,Math.Min(cat.Left,area.Right-cat.Width));
            double y=Math.Max(area.Top,Math.Min(cat.Top,area.Bottom-cat.Height));
            if(Math.Abs(x-cat.Left)>1e-6||Math.Abs(y-cat.Top)>1e-6)PlaceCat(x,y);
        }
        void ApplyWindowLayout(){
            Width=canvasLayout.Width*displayScale;Height=canvasLayout.Height*displayScale;
            stage.Width=Width;stage.Height=Height;
            ApplyPictureLayout(displayedClip??CurrentClip);
        }
        void ApplyPictureLayout(WorkAnimation clip){
            int ox=clip!=null?clip.OriginX:0,oy=clip!=null?clip.OriginY:0;
            int cw=clip!=null?clip.Width:192,ch=clip!=null?clip.Height:208;
            picture.Width=cw*displayScale;picture.Height=ch*displayScale;
            Canvas.SetLeft(picture,(ox-canvasLayout.OriginX)*displayScale);
            Canvas.SetTop(picture,(oy-canvasLayout.OriginY)*displayScale);
        }
        static bool SameClip(WorkAnimation a,WorkAnimation b){
            int ax=a!=null?a.OriginX:0,ay=a!=null?a.OriginY:0,aw=a!=null?a.Width:192,ah=a!=null?a.Height:208;
            int bx=b!=null?b.OriginX:0,by=b!=null?b.OriginY:0,bw=b!=null?b.Width:192,bh=b!=null?b.Height:208;
            return ax==bx&&ay==by&&aw==bw&&ah==bh;
        }
        void ShowFrame(BitmapSource bitmap,string key,WorkAnimation clip){
            bool clipChanged=!SameClip(displayedClip,clip);
            if(clipChanged){displayedClip=clip;ApplyPictureLayout(clip);}
            if(key!=frameKey||clipChanged){picture.Source=bitmap;frameKey=key;FrameUpdates++;}
        }
        public void PlaceCat(double left,double top){
            Left=left+canvasLayout.OriginX*displayScale;Top=top+canvasLayout.OriginY*displayScale;
        }
        void ApplyIdleImage(bool wide,BitmapSource bitmap,string key){
            bool changed=wideIdle!=wide;
            var oldClip=CurrentClip;
            wideIdle=wide;
            var newClip=CurrentClip;
            ShowFrame(bitmap,key,newClip);
            if(changed&&!SameClip(oldClip,newClip)&&!double.IsNaN(Left)&&!double.IsNaN(Top))app.PositionBubble();
        }
        void SettleIdle(double now,bool allowIdleClip,double idleUntil=0){
            bool positioned=!double.IsNaN(Left)&&!double.IsNaN(Top);
            var oldClip=CurrentClip;bool useIdle=allowIdleClip&&app.Config.Animations&&app.Art.Idle!=null;
            state="idle";wideIdle=useIdle;stateStart=now;pettingIdleOrigin=now;
            if(idleUntil>completionIdleUntil)completionIdleUntil=idleUntil;
            if(idleScheduler!=null)idleScheduler.Reset(now);
            gaze=-1;gazeFollower.Reset();
            var newClip=CurrentClip;
            if(useIdle){var pose=idleScheduler.Sample(now,true);ShowFrame(app.Art.IdleFrame(pose),pose.Key,newClip);}
            else{ShowFrame(app.Art.Frame(0,0,0),"0:0:0",newClip);}
            if(positioned&&!SameClip(oldClip,newClip))app.PositionBubble();
        }
        public void SetState(string value){
            if(value=="unknown")value="idle";if(value==state)return;
            if(value=="running-left"||value=="running-right")completionReturn.Cancel();
            if(walk!=null){
                if(value=="running-left")walk.BeginWalk("left",clock.Elapsed.TotalMilliseconds);
                else if(value=="running-right")walk.BeginWalk("right",clock.Elapsed.TotalMilliseconds);
                else if(value!="walk-return")walk.Cancel();
            }
            bool positioned=!double.IsNaN(Left)&&!double.IsNaN(Top);
            var oldClip=CurrentClip;
            state=value;wideIdle=false;stateStart=clock.Elapsed.TotalMilliseconds;if(idleScheduler!=null)idleScheduler.Reset(stateStart);gaze=-1;gazeFollower.Reset();frameKey=null;
            var newClip=CurrentClip;
            if((state=="running-left"||state=="running-right")&&walk!=null&&app.Art.Walk!=null){
                var walkPose=walk.Sample(stateStart,app.Config.Animations);
                if(walkPose!=null)ShowFrame(app.Art.WalkFrame(walkPose),walkPose.Key,newClip);
            }
            if(positioned&&!SameClip(oldClip,newClip))app.PositionBubble();
        }
        public void UpdateStatus(){
            app.Completion.Update(app.Status,clock.Elapsed.TotalMilliseconds,app.Config.MonitorCodex&&app.Art.Complete!=null);
            workSession.Update(app.Status.State=="running",clock.Elapsed.TotalMilliseconds);
            if(dragging){if(petting!=null)petting.Cancel(clock.Elapsed.TotalMilliseconds);return;}
            if(app.Completion.Active){completionReturn.Cancel();if(petting!=null)petting.Cancel(clock.Elapsed.TotalMilliseconds);SetState(app.Completion.AwaitingHandoff?"running":"complete");return;}
            if(completionReturn.Active){if(app.Status.State=="running"||app.Status.State=="waiting"||app.Status.State=="failed")completionReturn.Cancel();else{SetState("complete-return");return;}}
            if(state=="petting"&&EnjoymentAllowed())return;
            if(state=="petting"&&petting!=null)petting.Cancel(clock.Elapsed.TotalMilliseconds);
            string target=app.Completion.SuppressReview(app.Status)?"idle":app.Status.State;
            if(target=="unknown")target="idle";
            if(target=="idle"&&app.Config.Animations&&((state=="walk-return"&&walk!=null&&walk.Returning)||state=="startup"))return;
            SetState(target);
        }
        public void BeginCompletionReturn(){
            if(state=="complete"&&app.Completion.PromptReady&&!dragging&&completionReturn.Begin(lastCompletionPose,clock.Elapsed.TotalMilliseconds,app.Config.Animations)){if(petting!=null)petting.Cancel(clock.Elapsed.TotalMilliseconds);SetState("complete-return");}
        }
        bool EnjoymentAllowed(){return !completionReturn.Active&&clock.Elapsed.TotalMilliseconds>=completionIdleUntil&&PettingRules.Allowed(app.Completion.SuppressReview(app.Status)?"idle":app.Status.State,app.Completion.Active,app.Config.Animations,dragging,mouseDown);}
        bool RenderPetting(double now){
            if(petting==null)return false;
            bool allowed=EnjoymentAllowed()&&(state=="idle"||state=="petting")&&(ContextMenu==null||!ContextMenu.IsOpen);
            if(!allowed){if(petting.State!="idle")petting.Cancel(now);if(state=="petting")SetState(app.Completion.Active?(app.Completion.AwaitingHandoff?"running":"complete"):(app.Completion.SuppressReview(app.Status)?"idle":app.Status.State));return false;}
            var cursor=WindowNative.Cursor(this);var bounds=CatBounds;
            bool inside=app.Art.Petting.Hit((cursor.X-bounds.Left)/displayScale+app.Art.Petting.catOrigin[0],(cursor.Y-bounds.Top)/displayScale+app.Art.Petting.catOrigin[1]);
            if(inside&&petting.State=="idle"&&!petting.Hovered){app.Art.CapturePetting(picture.Source as BitmapSource);petting.EnterFromCurrent(now);}
            else petting.SetHover(inside,now);
            var pose=petting.Sample(now);
            if(pose.state=="idle"){if(state=="petting"){SetState("idle");stateStart=petting.IdleOrigin;pettingIdleOrigin=petting.IdleOrigin;if(idleScheduler!=null)idleScheduler.Reset(petting.IdleOrigin);}return false;}
            SetState("petting");string pettingKey="petting:"+string.Join("|",pose.layers.Select(f=>f.id+":"+f.weight.ToString("R",CultureInfo.InvariantCulture)));
            ShowFrame(app.Art.PettingFrame(pose.layers),pettingKey,CurrentClip);gaze=-1;return true;
        }
        void Render() {
            if(state=="complete-return"&&completionReturn.Active){
                if(app.Completion.Active||app.Status.State=="running"||app.Status.State=="waiting"||app.Status.State=="failed"||dragging||!app.Config.Animations){completionReturn.Cancel();UpdateStatus();}
                else{
                    var returned=completionReturn.Sample(clock.Elapsed.TotalMilliseconds);string returnKey="complete-return:"+returned.File;
                    ShowFrame(app.Art.CompletionFrame(returned),returnKey,CurrentClip);
                    if(!completionReturn.Active){double doneAt=clock.Elapsed.TotalMilliseconds;SettleIdle(doneAt,false,doneAt+350);}
                    return;
                }
            }
            if(RenderPetting(clock.Elapsed.TotalMilliseconds))return;
            double now=clock.Elapsed.TotalMilliseconds, elapsed=now-stateStart;
            if(state=="startup"){
                var startup=app.Art.Idle!=null?app.Art.Idle.Startup:null;
                if(startup==null||!app.Config.Animations||app.Status.State=="running"||app.Status.State=="waiting"||app.Status.State=="failed"||app.Completion.Active||elapsed>=startup.DurationMs){
                    bool goIdle=!app.Completion.Active&&app.Status.State=="idle"&&app.Config.Animations&&app.Art.Idle!=null;
                    if(goIdle){SettleIdle(now,true);return;}
                    SetState(app.Completion.Active?(app.Completion.AwaitingHandoff?"running":"complete"):(app.Status.State=="running"?"running":"idle"));
                    elapsed=now-stateStart;
                }else{
                    int idx=Math.Min(startup.Frames-1,Math.Max(0,(int)Math.Floor(elapsed/startup.FrameDurationMs)));
                    string startupKey="startup:"+idx;
                    ShowFrame(app.Art.StartupFrame(idx),startupKey,CurrentClip);
                    gaze=-1;return;
                }
            }
            if((state=="running-left"||state=="running-right"||state=="walk-return")&&walk!=null&&app.Art.Walk!=null){
                if(state=="walk-return"&&(!app.Config.Animations||app.Completion.Active||app.Status.State=="running"||app.Status.State=="waiting"||app.Status.State=="failed")){
                    walk.Cancel();UpdateStatus();elapsed=now-stateStart;
                }else{
                    var walkPose=walk.Sample(now,app.Config.Animations);
                    if(walkPose!=null){
                        ShowFrame(app.Art.WalkFrame(walkPose),walkPose.Key,CurrentClip);
                        gaze=-1;return;
                    }
                    if(state=="walk-return"){
                        SettleIdle(now,true);return;
                    }
                }
            }
            string active=state;
            if(!dragging && active!="idle" && active!="running" && active!="complete" && active!="complete-return" && active!="startup" && active!="walk-return" && elapsed>=Motion.Durations[active].Sum()*3) {
                if(app.Completion.Active)SetState(app.Completion.AwaitingHandoff?"running":"complete");else
                if(app.Status.State=="running")SetState("running");else if(app.Status.State=="waiting"&&state!="waiting")SetState("waiting");else SetState("idle");
                active=state;elapsed=now-stateStart;
            }
            if(!dragging && active=="idle" && app.Status.State=="running"){SetState("running");active=state;elapsed=0;}
            if(active=="running"&&app.Art.Work!=null){
                var pose=app.Art.Work.Sample(workSession.Elapsed(now),app.Config.Animations);
                if(app.Art.Complete!=null&&app.Completion.TryHandoff(pose,app.Art.Complete.HandoffWorkIndex,app.Config.Animations,now)){
                    SetState("complete");active=state;
                }else{
                ShowFrame(app.Art.WorkFrame(pose),pose.Key,CurrentClip);
                gaze=-1;return;
                }
            }
            if(active=="complete"&&app.Art.Complete!=null){
                var pose=app.Art.Complete.Sample(app.Completion.Elapsed(now),app.Config.Animations);string completeKey="complete:"+pose.Key;
                lastCompletionPose=pose;
                ShowFrame(app.Art.CompletionFrame(pose),completeKey,CurrentClip);
                bool moved,inside=CompletionPointerInside(out moved);
                if(completionAttention.Observe(app.Completion.Sequence,app.Completion.PromptReady,inside,app.Config.ShowCompletionPopup,now,moved)&&!mouseDown&&!dragging&&(ContextMenu==null||!ContextMenu.IsOpen))app.DismissCompletion();
                if(app.Completion.TryPresentPrompt(pose))app.Bubble.Refresh();gaze=-1;return;
            }
            if(app.Config.FollowMouse && app.Config.Animations && active=="idle" && !dragging && !hovered && now>=completionIdleUntil) {
                var cursor=WindowNative.Cursor(this);var bounds=CatBounds;
                gaze=Motion.Direction(cursor.X-(bounds.Left+bounds.Width/2),cursor.Y-(bounds.Top+bounds.Height/2),gaze,app.Config.FollowRadius,38*PetSizing.Scale(app.Config.PetSize));
                int shown=gazeFollower.Update(gaze,now);
                if(shown>=0){
                    if(idleScheduler!=null)idleScheduler.Reset(now);
                    string gazeKey="gaze:"+shown;
                    if(gazeKey!=frameKey||wideIdle)ApplyIdleImage(false,app.Art.GazeFrame(shown),gazeKey);
                    return;
                }
            }else{gaze=-1;gazeFollower.Reset();}
            if(active=="idle" && app.Art.Idle!=null && app.Config.Animations && now>=completionIdleUntil){
                var pose=idleScheduler.Sample(now,true);
                if(pose.Key!=frameKey||!wideIdle)ApplyIdleImage(true,app.Art.IdleFrame(pose),pose.Key);
                return;
            }
            int row=Motion.Rows[active],column=app.Config.Animations?Motion.Frame(Motion.Durations[active],elapsed):0, phase=row==0&&app.Config.Animations?Motion.BlinkPhase(pettingIdleOrigin<0?now:now-pettingIdleOrigin):0;
            string key=row+":"+column+":"+phase;
            if(key!=frameKey||wideIdle)ApplyIdleImage(false,app.Art.Frame(row,column,phase),key);
        }
    }
    public static class CuteUi {
        public const string Resources=@"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
 <SolidColorBrush x:Key='Ink' Color='#354B54'/><SolidColorBrush x:Key='Muted' Color='#7A898B'/>
 <Style TargetType='TextBlock'><Setter Property='Foreground' Value='{StaticResource Ink}'/><Setter Property='FontFamily' Value='Microsoft YaHei UI'/><Setter Property='FontSize' Value='13'/></Style>
 <Style TargetType='Button'><Setter Property='Foreground' Value='#435B60'/><Setter Property='Background' Value='#EEF2EE'/><Setter Property='BorderThickness' Value='0'/><Setter Property='Padding' Value='15,8'/><Setter Property='FontSize' Value='13'/><Setter Property='Cursor' Value='Hand'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'><Border x:Name='Body' CornerRadius='10' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'><ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border><ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Body' Property='Opacity' Value='0.82'/></Trigger><Trigger Property='IsPressed' Value='True'><Setter TargetName='Body' Property='Opacity' Value='0.65'/></Trigger><Trigger Property='IsEnabled' Value='False'><Setter TargetName='Body' Property='Opacity' Value='0.45'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
 <Style TargetType='CheckBox'><Setter Property='Foreground' Value='#435B60'/><Setter Property='FontSize' Value='13'/><Setter Property='Margin' Value='0,6'/><Setter Property='VerticalContentAlignment' Value='Center'/><Setter Property='Cursor' Value='Hand'/></Style>
 <Style x:Key='SizeChoice' TargetType='RadioButton'><Setter Property='Foreground' Value='#435B60'/><Setter Property='Background' Value='#EEF2EE'/><Setter Property='Padding' Value='22,9'/><Setter Property='Margin' Value='0,0,8,0'/><Setter Property='FontSize' Value='13'/><Setter Property='Cursor' Value='Hand'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RadioButton'><Border x:Name='Body' Background='{TemplateBinding Background}' CornerRadius='10' Padding='{TemplateBinding Padding}'><ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border><ControlTemplate.Triggers><Trigger Property='IsChecked' Value='True'><Setter TargetName='Body' Property='Background' Value='#78988A'/><Setter Property='Foreground' Value='White'/></Trigger><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Body' Property='Opacity' Value='0.82'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
 <Style TargetType='TextBox'><Setter Property='Foreground' Value='#435B60'/><Setter Property='Background' Value='#F7F9F6'/><Setter Property='BorderBrush' Value='#DDE5DF'/><Setter Property='Padding' Value='10,7'/><Setter Property='FontSize' Value='13'/></Style>
 <Style TargetType='TabItem'><Setter Property='Foreground' Value='#6E8185'/><Setter Property='Padding' Value='24,10'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='TabItem'><Border x:Name='Tab' Background='Transparent' CornerRadius='10' Margin='3,0' Padding='{TemplateBinding Padding}'><ContentPresenter ContentSource='Header' HorizontalAlignment='Center'/></Border><ControlTemplate.Triggers><Trigger Property='IsSelected' Value='True'><Setter TargetName='Tab' Property='Background' Value='#E7EFE9'/><Setter Property='Foreground' Value='#3F6861'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
 <Style TargetType='TabControl'><Setter Property='BorderThickness' Value='0'/><Setter Property='Background' Value='Transparent'/><Setter Property='Padding' Value='0,12,0,0'/></Style>
</ResourceDictionary>";
        public static ResourceDictionary Create(){return (ResourceDictionary)XamlReader.Parse(Resources);}
        public static void SaveRender(FrameworkElement element,string path) {
            element.UpdateLayout();var r=new RenderTargetBitmap((int)element.ActualWidth,(int)element.ActualHeight,96,96,PixelFormats.Pbgra32);r.Render(element);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(r));using(var f=File.Create(path))encoder.Save(f);
        }
    }
}
