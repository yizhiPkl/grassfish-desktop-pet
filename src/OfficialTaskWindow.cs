using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
namespace DesktopKitten {
    // Only the expanded tray loads the original official views. The collapsed badge is a small WPF control.
    public sealed class TaskBadgeWindow : Window {
        readonly KittenApp app;
        readonly NativeActivityLedger ledger=new NativeActivityLedger();readonly TaskViewState state=new TaskViewState();
        readonly JavaScriptSerializer json=new JavaScriptSerializer{MaxJsonLength=4*1024*1024};
        readonly Grid root=new Grid();readonly Canvas light=new Canvas();readonly Button badge=new Button(),loading=new Button();
        readonly TextBlock badgeText=new TextBlock{FontFamily=new FontFamily("Segoe UI"),FontSize=12,FontWeight=FontWeights.SemiBold,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        readonly string assetRoot;readonly HashSet<string> opening=new HashSet<string>();
        readonly HashSet<uint> browserPids=new HashSet<uint>();
        readonly DispatcherTimer warmTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(15)};
        readonly DoubleAnimation spinAnimation=new DoubleAnimation(0,360,TimeSpan.FromSeconds(1.15)){RepeatBehavior=RepeatBehavior.Forever};
        readonly RotateTransform spinTransform=new RotateTransform();
        bool spinning;
        readonly System.Diagnostics.Stopwatch loadWatch=new System.Diagnostics.Stopwatch();
        public double LastColdLoadMilliseconds;public int WarmReopens;public string LastVisibilityReason;public bool WarmCached {get{return view!=null&&!expanded;}}
        WebView2CompositionControl view;Task releaseTask=Task.FromResult(true),initializationTask=Task.FromResult(true);int generation;
        string nonce,lastLayout="",lastShape="",lastBadgeVisual="",lastPayload,localComponents;bool ready,closed,expanded,interactive,publishing,dirty,badgeHovered;
        double measuredHeight=56;NativeTaskPose pose;public string Error;public int QaSendAttempts,QaOpenAttempts;public string QaOpenTarget,QaOpenError;internal string QaRealNavigationTarget;internal bool QaRealNavigationConfirmed;
        public int ViewCreations,ViewReleases,PublishCount,ShapeUpdates;public uint LastBrowserProcessId;
        public int ActivityCount {get{return ledger.Items.Count;}}
        public int DraftCount {get{return state.DraftCount;}}
        public int PendingSendCount {get{return state.PendingCount;}}
        public bool WebViewAllocated {get{return view!=null;}}
        public uint[] CreatedBrowserPids {get{return browserPids.ToArray();}}
        public string NativeBadgeText {get{return badgeText.Text;}}
        public Rect BadgeBounds {get{return pose==null?Rect.Empty:pose.Badge;}}
        public Rect TrayBounds {get{return pose==null?Rect.Empty:pose.Tray;}}
        public NativeTaskPose Placement {get{return pose;}}
        public bool Ready {get{return ready;}}
        internal bool PopupRequested {get{return app.Config.ShowTaskPopup||expanded;}}
        internal void QaSetDraft(string id,string text){if(!app.HeadlessQa)throw new InvalidOperationException("Headless QA only");state.Set(id,text);}
        [DllImport("gdi32.dll")]static extern IntPtr CreateRoundRectRgn(int a,int b,int c,int d,int e,int f);
        [DllImport("gdi32.dll")]static extern int CombineRgn(IntPtr target,IntPtr a,IntPtr b,int mode);
        [DllImport("gdi32.dll")]static extern bool DeleteObject(IntPtr target);
        [DllImport("user32.dll")]static extern int SetWindowRgn(IntPtr hwnd,IntPtr region,bool redraw);
        static ControlTemplate BareButtonTemplate(){
            var c=new FrameworkElementFactory(typeof(ContentPresenter));c.SetValue(ContentPresenter.HorizontalAlignmentProperty,HorizontalAlignment.Center);c.SetValue(ContentPresenter.VerticalAlignmentProperty,VerticalAlignment.Center);
            return new ControlTemplate(typeof(Button)){VisualTree=c};
        }
        static ControlTemplate LoadingPillTemplate(){
            var b=new FrameworkElementFactory(typeof(Border));b.SetValue(Border.CornerRadiusProperty,new CornerRadius(12));
            b.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(Control.BackgroundProperty));b.SetValue(Border.BorderBrushProperty,new SolidColorBrush(Color.FromArgb(95,22,34,46)));b.SetValue(Border.BorderThicknessProperty,new Thickness(0.8));
            var c=new FrameworkElementFactory(typeof(ContentPresenter));c.SetValue(ContentPresenter.HorizontalAlignmentProperty,HorizontalAlignment.Center);c.SetValue(ContentPresenter.VerticalAlignmentProperty,VerticalAlignment.Center);b.AppendChild(c);
            return new ControlTemplate(typeof(Button)){VisualTree=b};
        }
        static UIElement WarmDot(Color light,Color mid,Color rim,Color halo,double size){
            var box=new Grid{Width=size*2.4,Height=size*2.4,IsHitTestVisible=false,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            var glow=new System.Windows.Shapes.Ellipse{Width=size*2.2,Height=size*2.2};
            glow.Fill=new RadialGradientBrush(halo,Color.FromArgb(0,halo.R,halo.G,halo.B));
            box.Children.Add(glow);
            var gem=new System.Windows.Shapes.Ellipse{Width=size,Height=size};
            var fill=new RadialGradientBrush{GradientOrigin=new Point(0.34,0.30),Center=new Point(0.46,0.46)};
            fill.GradientStops.Add(new GradientStop(light,0));fill.GradientStops.Add(new GradientStop(mid,0.55));fill.GradientStops.Add(new GradientStop(rim,1));
            gem.Fill=fill;box.Children.Add(gem);
            var glint=new System.Windows.Shapes.Ellipse{Width=Math.Max(1.4,size*0.32),Height=Math.Max(1.4,size*0.32),Fill=new SolidColorBrush(Color.FromArgb(235,255,255,255)),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(-size*0.26,-size*0.26,0,0)};
            box.Children.Add(glint);
            return box;
        }
        UIElement OrbitingArc(double innerSize){
            double c=innerSize/2.0,rad=Math.Max(4.0,c-1.85);
            spinTransform.CenterX=c;spinTransform.CenterY=c;
            var box=new Canvas{Width=innerSize,Height=innerSize,IsHitTestVisible=false};
            // Subtle full-circle track so the spinning emerald comet reads as a crisp circular loop inside the glass wall.
            var track=new System.Windows.Shapes.Ellipse{Width=rad*2,Height=rad*2,Stroke=new SolidColorBrush(Color.FromArgb(40,46,174,120)),StrokeThickness=1.2};
            Canvas.SetLeft(track,c-rad);Canvas.SetTop(track,c-rad);
            box.Children.Add(track);
            var rotor=new Canvas{Width=innerSize,Height=innerSize,RenderTransform=spinTransform,IsHitTestVisible=false};
            const int segs=18;const double sweepRad=Math.PI*1.15;
            for(int i=0;i<segs;i++){
                double t0=(double)i/segs,t1=(double)(i+1)/segs;
                double a0=t0*sweepRad,a1=t1*sweepRad;
                double sx=c+rad*Math.Sin(a0),sy=c-rad*Math.Cos(a0);
                double ex=c+rad*Math.Sin(a1),ey=c-rad*Math.Cos(a1);
                string d=string.Format(System.Globalization.CultureInfo.InvariantCulture,"M {0:0.###},{1:0.###} A {2:0.###},{2:0.###} 0 0 1 {3:0.###},{4:0.###}",sx,sy,rad,ex,ey);
                double tm=0.5*(t0+t1);
                byte r=(byte)Math.Round(30+tm*72),g=(byte)Math.Round(162+tm*78),b=(byte)Math.Round(112+tm*74);
                PenLineCap sc=i==0?PenLineCap.Round:PenLineCap.Flat,ec=i==segs-1?PenLineCap.Round:PenLineCap.Flat;
                byte glowA=(byte)Math.Round(68*tm*tm);
                if(glowA>4)rotor.Children.Add(new System.Windows.Shapes.Path{Width=innerSize,Height=innerSize,Data=Geometry.Parse(d),Stroke=new SolidColorBrush(Color.FromArgb(glowA,54,205,148)),StrokeThickness=2.8,StrokeStartLineCap=sc,StrokeEndLineCap=ec});
                byte coreA=(byte)Math.Round(14+241*Math.Pow(tm,1.35));
                rotor.Children.Add(new System.Windows.Shapes.Path{Width=innerSize,Height=innerSize,Data=Geometry.Parse(d),Stroke=new SolidColorBrush(Color.FromArgb(coreA,r,g,b)),StrokeThickness=1.75,StrokeStartLineCap=sc,StrokeEndLineCap=ec});
            }
            box.Children.Add(rotor);
            return box;
        }
        static UIElement BottomStatusRim(double innerSize,Color glowColor,Color strokeA,Color strokeB){
            double c=innerSize/2.0,rad=Math.Max(4.0,c-1.85),a1=Math.PI*0.72,a2=Math.PI*1.28;
            double sx=c+rad*Math.Sin(a1),sy=c-rad*Math.Cos(a1);
            double ex=c+rad*Math.Sin(a2),ey=c-rad*Math.Cos(a2);
            string d=string.Format(System.Globalization.CultureInfo.InvariantCulture,"M {0:0.###},{1:0.###} A {2:0.###},{2:0.###} 0 0 1 {3:0.###},{4:0.###}",sx,sy,rad,ex,ey);
            var box=new Canvas{Width=innerSize,Height=innerSize,IsHitTestVisible=false};
            box.Children.Add(new System.Windows.Shapes.Path{Width=innerSize,Height=innerSize,Data=Geometry.Parse(d),Stroke=new SolidColorBrush(glowColor),StrokeThickness=3.2,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round});
            box.Children.Add(new System.Windows.Shapes.Path{Width=innerSize,Height=innerSize,Data=Geometry.Parse(d),Stroke=new LinearGradientBrush(strokeA,strokeB,new Point(0,0.5),new Point(1,0.5)),StrokeThickness=1.8,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round});
            return box;
        }
        static UIElement LiquidGlassShell(double width,double height,bool flatIdle,bool hasNumber,bool hovered,UIElement content){
            double r=height/2.0;
            // Subtle floating ambient shadow
            var outer=new Border{Width=width,Height=height,CornerRadius=new CornerRadius(r),BorderThickness=new Thickness(0.65),BorderBrush=new SolidColorBrush(Color.FromArgb(hovered?(byte)92:(byte)64,18,30,44))};
            outer.Effect=new System.Windows.Media.Effects.DropShadowEffect{Color=Color.FromRgb(14,24,36),BlurRadius=flatIdle?6:9,ShadowDepth=flatIdle?1.8:2.6,Direction=270,Opacity=hovered?0.30:0.22};
            // Genuine translucent optical liquid interior (clear center, luminous glass wall at edges)
            var body=new RadialGradientBrush{GradientOrigin=new Point(0.42,0.34),Center=new Point(0.5,0.5),RadiusX=0.56,RadiusY=0.58};
            body.GradientStops.Add(new GradientStop(Color.FromArgb(hovered?(byte)48:(byte)20,255,255,255),0.0));
            body.GradientStops.Add(new GradientStop(Color.FromArgb(hovered?(byte)74:(byte)38,224,238,252),0.66));
            body.GradientStops.Add(new GradientStop(Color.FromArgb(hovered?(byte)155:(byte)112,255,255,255),0.93));
            body.GradientStops.Add(new GradientStop(Color.FromArgb(hovered?(byte)222:(byte)184,255,255,255),1.0));
            // Bright Fresnel rim highlight (top-left bright white -> cool side -> bottom caustic bounce)
            var rim=new LinearGradientBrush{StartPoint=new Point(0.15,0),EndPoint=new Point(0.85,1)};
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(hovered?(byte)255:(byte)248,255,255,255),0.0));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(hovered?(byte)145:(byte)92,208,228,246),0.48));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(hovered?(byte)236:(byte)200,244,250,255),1.0));
            var glass=new Border{CornerRadius=new CornerRadius(Math.Max(1,r-0.65)),BorderThickness=new Thickness(1.05),BorderBrush=rim,Background=body};
            double innerW=Math.Max(1.0,width-3.4),innerH=Math.Max(1.0,height-3.4),innerR=Math.Max(1.0,r-1.7);
            var layers=new Grid{Width=innerW,Height=innerH,Clip=new RectangleGeometry(new Rect(0,0,innerW,innerH),innerR,innerR)};
            // Soft curved spherical specular sheen (no hard rectangular box edge)
            var meniscus=new System.Windows.Shapes.Ellipse{Width=width*0.72,Height=height*0.54,VerticalAlignment=VerticalAlignment.Top,HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,-height*0.08,0,0),IsHitTestVisible=false};
            var menFill=new RadialGradientBrush{GradientOrigin=new Point(0.5,0.22),Center=new Point(0.5,0.26),RadiusX=0.55,RadiusY=0.68};
            menFill.GradientStops.Add(new GradientStop(Color.FromArgb(hovered?(byte)230:(byte)198,255,255,255),0.0));
            menFill.GradientStops.Add(new GradientStop(Color.FromArgb(hovered?(byte)95:(byte)72,255,255,255),0.48));
            menFill.GradientStops.Add(new GradientStop(Color.FromArgb(0,255,255,255),1.0));
            meniscus.Fill=menFill;
            layers.Children.Add(meniscus);
            // Smooth lower internal caustic light bounce (organic radial ellipse, zero hard seam)
            var caustic=new System.Windows.Shapes.Ellipse{Width=width*0.64,Height=height*0.38,VerticalAlignment=VerticalAlignment.Bottom,HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,0,0,-height*0.06),IsHitTestVisible=false};
            var cauFill=new RadialGradientBrush{GradientOrigin=new Point(0.5,0.82),Center=new Point(0.5,0.78),RadiusX=0.55,RadiusY=0.65};
            cauFill.GradientStops.Add(new GradientStop(Color.FromArgb(hovered?(byte)165:(byte)132,255,255,255),0.0));
            cauFill.GradientStops.Add(new GradientStop(Color.FromArgb(0,255,255,255),1.0));
            caustic.Fill=cauFill;
            layers.Children.Add(caustic);
            // Soft inner core diffusion strictly under centered numeral so outer ring remains pure transparent glass
            if(hasNumber){
                double mistSize=Math.Min(width,height)*0.66;
                var mist=new System.Windows.Shapes.Ellipse{Width=mistSize,Height=mistSize,IsHitTestVisible=false};
                var mistFill=new RadialGradientBrush();
                mistFill.GradientStops.Add(new GradientStop(Color.FromArgb(206,255,255,255),0.0));
                mistFill.GradientStops.Add(new GradientStop(Color.FromArgb(118,248,251,255),0.48));
                mistFill.GradientStops.Add(new GradientStop(Color.FromArgb(0,255,255,255),0.92));
                mist.Fill=mistFill;
                layers.Children.Add(mist);
            }
            layers.Children.Add(content);
            glass.Child=layers;outer.Child=glass;return outer;
        }
        Size BadgeDimensions(){
            if(expanded)return new Size(30,30);
            if(!app.Codex.Current.Connected)return new Size(34,15);
            if(ActivityCount<=0)return new Size(34,14);
            return ActivityCount>99?new Size(34,34):new Size(30,30);
        }
        public TaskBadgeWindow(KittenApp app){
            this.app=app;assetRoot=Path.Combine(Path.GetDirectoryName(app.Exe),"assets/native-task-ui");Title="草鱼 · 任务通知";Width=64;Height=48;
            WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;Background=Brushes.Transparent;Topmost=true;ShowActivated=false;ShowInTaskbar=app.Qa;
            Content=root;root.Children.Add(light);badge.Template=BareButtonTemplate();badge.Foreground=new SolidColorBrush(Color.FromRgb(28,38,48));badge.Cursor=System.Windows.Input.Cursors.Hand;badge.Focusable=false;
            badge.MouseEnter+=(s,e)=>{badgeHovered=true;DrawLight();};badge.MouseLeave+=(s,e)=>{badgeHovered=false;DrawLight();};
            badge.Click+=(s,e)=>{if(expanded)Collapse();else Expand();};light.Children.Add(badge);
            loading.Template=LoadingPillTemplate();loading.Background=new SolidColorBrush(Color.FromArgb(242,255,255,255));loading.Padding=new Thickness(10,5,10,5);loading.FontSize=11;loading.Content="加载任务…";loading.Focusable=false;loading.Click+=(s,e)=>{if(!app.Codex.Current.Connected){app.Codex.Refresh();}else if(Error!=null){Error=null;StartView();}else Collapse();};light.Children.Add(loading);
            warmTimer.Tick+=(s,e)=>{warmTimer.Stop();if(!expanded)ReleaseView();};
            SourceInitialized+=(s,e)=>{WindowNative.NoActivate(this,!app.Qa);lastShape="";ShapeWindow();};
            Closed+=(s,e)=>{closed=true;warmTimer.Stop();SetSpinning(false);SetInteractive(false);ReleaseView();};
        }
        void SetSpinning(bool active){
            if(spinning==active)return;
            spinning=active;
            if(active)spinTransform.BeginAnimation(RotateTransform.AngleProperty,spinAnimation);
            else spinTransform.BeginAnimation(RotateTransform.AngleProperty,null);
        }
        bool Current(WebView2CompositionControl target,int token){return !closed&&ReferenceEquals(view,target)&&generation==token;}
        bool CanExpand {get{return !closed&&!app.UpdatePreparing&&expanded&&app.Pet.IsVisible&&app.Config.MonitorCodex&&app.Codex.Current.Connected;}}
        async void StartView(){
            if(view!=null||!CanExpand)return;
            await releaseTask;if(view!=null||!CanExpand)return;
            var target=new WebView2CompositionControl{DefaultBackgroundColor=System.Drawing.Color.Transparent,Visibility=Visibility.Hidden};
            int token=++generation;string sessionNonce=Guid.NewGuid().ToString("N");nonce=sessionNonce;view=target;ready=false;Error=null;lastPayload=null;ViewCreations++;root.Children.Insert(0,target);DrawLight();
            loadWatch.Restart();initializationTask=InitializeView(target,token,sessionNonce);
        }
        async Task InitializeView(WebView2CompositionControl target,int token,string sessionNonce){
            try{
                string components=await Task.Run(()=>CodexNativeComponents.Prepare(assetRoot,Path.Combine(app.Store.DirectoryPath,"codex-components")));
                if(!Current(target,token))return;
                localComponents=components;
                string profile=Path.Combine(app.Store.DirectoryPath,"native-task-webview");
                var environment=await CoreWebView2Environment.CreateAsync(null,profile,new CoreWebView2EnvironmentOptions("--disable-background-networking --disable-sync --no-first-run"));
                // Once environment creation has started, finish creating its controller even after a collapse.
                // ReleaseView waits for this task and disposes that controller; otherwise a late environment
                // can create orphan browser processes after the visible control was already disposed.
                await target.EnsureCoreWebView2Async(environment);
                var core=target.CoreWebView2;LastBrowserProcessId=core.BrowserProcessId;if(app.Qa)browserPids.Add(core.BrowserProcessId);if(!Current(target,token))return;
                core.Settings.AreDefaultContextMenusEnabled=false;core.Settings.AreDevToolsEnabled=false;core.Settings.IsStatusBarEnabled=false;core.Settings.AreHostObjectsAllowed=false;core.Settings.IsZoomControlEnabled=false;
                core.SetVirtualHostNameToFolderMapping("grassfish-pet.local",localComponents,CoreWebView2HostResourceAccessKind.DenyCors);
                core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
                core.WebResourceRequested+=(s,e)=>{if(!e.Request.Uri.StartsWith("https://grassfish-pet.local/",StringComparison.OrdinalIgnoreCase)&&!e.Request.Uri.StartsWith("data:",StringComparison.OrdinalIgnoreCase))e.Response=environment.CreateWebResourceResponse(new MemoryStream(new byte[0]),403,"Only local pet components are allowed","");};
                core.NavigationStarting+=(s,e)=>{if(e.Uri!="https://grassfish-pet.local/index.html")e.Cancel=true;};core.NewWindowRequested+=(s,e)=>e.Handled=true;core.PermissionRequested+=(s,e)=>e.State=CoreWebView2PermissionState.Deny;
                core.WebMessageReceived+=async(s,e)=>{if(Current(target,token))await OnMessage(target,token,e);};
                core.ProcessFailed+=(s,e)=>{if(!Current(target,token))return;Error="任务界面暂不可用，点此重试；草鱼和日程不受影响。";ReleaseView();DrawLight();};
                await core.AddScriptToExecuteOnDocumentCreatedAsync("window.__grassFishBoot="+json.Serialize(new{nonce=sessionNonce,qa=app.Qa,state=state.Export(),snapshot=Snapshot()})+";");
                if(Current(target,token))core.Navigate("https://grassfish-pet.local/index.html");
            }catch(Exception e){if(Current(target,token)){Error="任务界面暂不可用，点此重试："+CodexConnection.ShortError(e);ReleaseView();DrawLight();}}
        }
        void ReleaseView(){
            warmTimer.Stop();
            var old=view;generation++;if(old==null)return;
            var versions=state.Versions();view=null;ready=false;dirty=false;lastPayload=null;SetInteractive(false);
            old.Visibility=Visibility.Hidden;DrawLight();releaseTask=FlushAndDispose(old,versions,initializationTask);
        }
        async Task FlushAndDispose(WebView2CompositionControl old,Dictionary<string,long> versions,Task initialization){
            try{
                await initialization;
                if(old.CoreWebView2!=null){
                    var export=old.CoreWebView2.ExecuteScriptAsync("window.grassFish?window.grassFish.exportState():null");
                    if(await Task.WhenAny(export,Task.Delay(600))==export){string value=await export;if(value!="null")state.Import(json.DeserializeObject(value),versions);}
                    else ObserveFailure(export);
                }
            }catch(Exception){/* Renderer crash/exit: continuously mirrored drafts remain in host memory. */}
            finally{root.Children.Remove(old);try{old.Dispose();}catch(InvalidOperationException){}ViewReleases++;}
        }
        static void ObserveFailure(Task task){task.ContinueWith(t=>{var ignored=t.Exception;},TaskContinuationOptions.OnlyOnFaulted);}
        public void Refresh(){
            ledger.Apply(app.Codex.Current);
            var c=app.Codex.Current;
            bool petAvailable=app.Pet.IsVisible||app.HeadlessQa;
            bool running=!app.Qa&&expanded&&CodexWindowActivation.IsRunning();
            if(!petAvailable||!app.Config.MonitorCodex||!(c.Connected||c.DesktopRunning||running)){LastVisibilityReason=!petAvailable?"pet-hidden":!app.Config.MonitorCodex?"integration-disabled":"codex-not-running";expanded=false;SetSpinning(false);ReleaseView();SetInteractive(false);Hide();return;}
            if(!PopupRequested){LastVisibilityReason="popup-disabled";SetSpinning(false);ReleaseView();SetInteractive(false);Hide();return;}
            LastVisibilityReason=c.Connected?(ActivityCount==0?"connected-empty":"connected-tasks"):"reconnecting";
            if(!c.Connected){SetInteractive(false);ReleaseView();}
            Position();if(!IsVisible&&!app.HeadlessQa)Show();DrawLight();if(expanded&&c.Connected&&!app.HeadlessQa){warmTimer.Stop();if(view!=null&&ready){view.CoreWebView2.Resume();view.Visibility=Visibility.Visible;}else if(Error==null)StartView();}Publish();
        }
        public void Expand(){if(!expanded&&view!=null&&ready)WarmReopens++;expanded=true;Error=null;warmTimer.Stop();app.Codex.Refresh();Refresh();}
        public void Collapse(){expanded=false;SetInteractive(false);if(view!=null){view.Visibility=Visibility.Hidden;Publish();if(!ready)ReleaseView();else{warmTimer.Stop();warmTimer.Start();SuspendHidden(view,generation);}}Refresh();}
        async void SuspendHidden(WebView2CompositionControl target,int token){try{await Task.Delay(100);if(!Current(target,token)||expanded||!ready)return;await target.CoreWebView2.TrySuspendAsync();if(Current(target,token)&&expanded)target.CoreWebView2.Resume();}catch(Exception){/* Best effort only. The fixed idle deadline still disposes the controller. */}}
        public void ReleaseImmediately(){expanded=false;SetInteractive(false);ReleaseView();Refresh();}
        public void SuppressPopup(){expanded=false;SetInteractive(false);ReleaseView();Hide();}
        public void QaExpireWarmCache(){if(!app.Qa)throw new InvalidOperationException("QA only");warmTimer.Stop();if(!expanded)ReleaseView();}
        public void Position(){
            var pet=app.Pet;if(double.IsNaN(pet.Left)||double.IsNaN(pet.Top))return;
            var area=WindowNative.WorkArea(pet,new Point(pet.CatBounds.Left+pet.CatBounds.Width/2,pet.CatBounds.Top+pet.CatBounds.Height/2));
            var size=BadgeDimensions();
            pose=NativeTaskPlacement.Place(new Rect(pet.Left,pet.Top,pet.Width,pet.Height),area,expanded,measuredHeight,size.Width,size.Height);
            var b=pose.Window;if(Math.Abs(Left-b.Left)>.1||double.IsNaN(Left))Left=b.Left;if(Math.Abs(Top-b.Top)>.1||double.IsNaN(Top))Top=b.Top;if(Math.Abs(Width-b.Width)>.1)Width=b.Width;if(Math.Abs(Height-b.Height)>.1)Height=b.Height;
            ShapeWindow();DrawLight();string key=b.ToString()+";"+pose.Badge.ToString()+";"+pose.Tray.ToString();if(lastLayout!=key){lastLayout=key;Publish();}
        }
        void DrawLight(){
            bool connected=app.Codex.Current.Connected;int count=ActivityCount;
            badgeText.Text=connected?count.ToString():"…";
            var items=ledger.Items;
            bool anyRunning=connected&&items.Any(x=>x.IsLoading);
            bool anyAttention=connected&&!anyRunning&&items.Any(x=>x.Level=="warning");
            bool anyError=connected&&!anyRunning&&!anyAttention&&items.Any(x=>x.Level=="danger");
            bool lightVisible=!(ready&&expanded);
            light.Visibility=lightVisible?Visibility.Visible:Visibility.Collapsed;
            SetSpinning(!closed&&lightVisible&&!expanded&&anyRunning);
            if(pose==null)return;
            var size=BadgeDimensions();badge.Width=size.Width;badge.Height=size.Height;
            string visualKey=expanded+"|"+connected+"|"+count+"|"+anyRunning+"|"+anyAttention+"|"+anyError+"|"+pose.TrayAbove+"|"+badgeHovered+"|"+size.Width+"x"+size.Height;
            if(visualKey!=lastBadgeVisual){
                lastBadgeVisual=visualKey;
                UIElement inner;bool flatIdle=false,hasNumber=false;
                double innerSize=Math.Max(1.0,size.Width-3.4);
                if(expanded){
                    hasNumber=true;
                    inner=new System.Windows.Shapes.Path{Data=Geometry.Parse(pose.TrayAbove?"M 0,0 L 5,5 L 10,0":"M 0,5 L 5,0 L 10,5"),Stroke=badge.Foreground,StrokeThickness=1.8,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
                }else if(!connected){
                    flatIdle=true;
                    var dots=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
                    for(int i=0;i<3;i++)dots.Children.Add(new System.Windows.Shapes.Ellipse{Width=3.0,Height=3.0,Margin=new Thickness(1.4,0,1.4,0),Fill=new SolidColorBrush(Color.FromArgb(i==1?(byte)230:(byte)170,214,146,42))});
                    inner=dots;
                }else if(count<=0){
                    flatIdle=true;
                    inner=WarmDot(Color.FromRgb(210,252,230),Color.FromRgb(67,190,138),Color.FromRgb(35,140,96),Color.FromArgb(118,67,190,138),5.4);
                }else{
                    hasNumber=true;
                    var layer=new Grid{Width=innerSize,Height=innerSize};
                    UIElement rimEffect=anyRunning?OrbitingArc(innerSize):anyAttention?BottomStatusRim(innerSize,Color.FromArgb(88,229,155,44),Color.FromRgb(218,136,18),Color.FromRgb(248,186,68)):anyError?BottomStatusRim(innerSize,Color.FromArgb(88,220,91,83),Color.FromRgb(196,62,56),Color.FromRgb(240,118,110)):BottomStatusRim(innerSize,Color.FromArgb(72,56,168,122),Color.FromRgb(40,145,102),Color.FromRgb(98,214,166));
                    layer.Children.Add(rimEffect);
                    var num=new TextBlock{Text=count>99?"99+":count.ToString(),FontFamily=new FontFamily("Segoe UI"),FontSize=count>=10?11.5:12.5,FontWeight=FontWeights.SemiBold,Foreground=badge.Foreground,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,-0.5,0,0)};
                    layer.Children.Add(num);
                    inner=layer;
                }
                badge.Content=LiquidGlassShell(size.Width,size.Height,flatIdle,hasNumber,badgeHovered,inner);
            }
            badge.ToolTip=expanded?"收起任务":connected?(count>0?"显示任务，共 "+count+" 个":"Codex 已连接，暂无进行中任务 · 点击查看"):app.Codex.Current.Detail;
            Canvas.SetLeft(badge,pose.Badge.Left-pose.Window.Left);Canvas.SetTop(badge,pose.Badge.Top-pose.Window.Top);
            loading.Visibility=expanded&&!pose.Tray.IsEmpty?Visibility.Visible:Visibility.Collapsed;
            if(!pose.Tray.IsEmpty){Canvas.SetLeft(loading,pose.Tray.Left-pose.Window.Left+(pose.Tray.Width-142)/2);Canvas.SetTop(loading,pose.Tray.Top-pose.Window.Top);loading.Width=Math.Min(142,pose.Tray.Width);loading.Height=Math.Min(28,pose.Tray.Height);loading.Content=!connected?app.Codex.Current.RetryLabel:Error!=null?(Error.Contains("未适配")?"任务界面未适配 · 重试":"任务未就绪 · 点此重试"):"加载任务…";loading.ToolTip=Error??app.Codex.Current.Detail;}
        }
        void ShapeWindow(){
            if(pose==null)return;var source=PresentationSource.FromVisual(this);if(source==null)return;var m=source.CompositionTarget.TransformToDevice;
            var badgeLocal=pose.Badge;badgeLocal.Offset(-pose.Window.Left,-pose.Window.Top);var trayLocal=pose.Tray;if(!trayLocal.IsEmpty)trayLocal.Offset(-pose.Window.Left,-pose.Window.Top);
            string key=badgeLocal.ToString()+";"+trayLocal.ToString()+";"+m.M11+";"+m.M22;if(lastShape==key)return;lastShape=key;ShapeUpdates++;
            Func<Rect,IntPtr> region=r=>{r.Offset(-pose.Window.Left,-pose.Window.Top);r.Inflate(10,10);var a=m.Transform(r.TopLeft);var b=m.Transform(r.BottomRight);return CreateRoundRectRgn((int)Math.Floor(a.X),(int)Math.Floor(a.Y),(int)Math.Ceiling(b.X),(int)Math.Ceiling(b.Y),18,18);};
            IntPtr total=region(pose.Badge);if(!pose.Tray.IsEmpty){IntPtr second=region(pose.Tray);CombineRgn(total,total,second,2);DeleteObject(second);}if(SetWindowRgn(new WindowInteropHelper(this).Handle,total,true)==0){DeleteObject(total);lastShape="";}
        }
        object Snapshot(){var b=pose.Window;var t=pose.Tray;return new{connected=app.Codex.Current.Connected,detail=app.Codex.Current.Detail,expanded,delivery=state.Export(),items=ledger.Items.Select(x=>new{id=x.Task.Id,turnKey=x.TurnKey,title=x.Task.Title,body=x.Body,level=x.Level,isLoading=x.IsLoading,canReply=x.Task.CanReply&&app.Codex.Current.Connected}).ToArray(),layout=new{badgeX=pose.Badge.Left-b.Left,badgeY=pose.Badge.Top-b.Top,badgeWidth=pose.Badge.Width,badgeHeight=pose.Badge.Height,trayX=t.IsEmpty?0:t.Left-b.Left,trayY=t.IsEmpty?0:t.Top-b.Top,trayWidth=t.IsEmpty?360:t.Width,maxHeight=t.IsEmpty?56:t.Height,above=pose.TrayAbove}};}
        async void Publish(){
            dirty=true;if(!ready||closed||pose==null||publishing||view==null)return;publishing=true;var target=view;int token=generation;
            try{while(dirty&&ready&&Current(target,token)){dirty=false;string payload=json.Serialize(Snapshot());if(lastPayload==payload)continue;await target.CoreWebView2.ExecuteScriptAsync("window.grassFish&&window.grassFish.update("+payload+");");if(Current(target,token)){lastPayload=payload;PublishCount++;}}}
            catch(Exception e){if(Current(target,token))Error=CodexConnection.ShortError(e);}finally{publishing=false;if(dirty&&ready&&!closed)Publish();}
        }
        void SetInteractive(bool value){if(interactive==value)return;interactive=value;WindowNative.Interactive(this,value);if(value&&view!=null){Activate();view.Focus();if(ready)view.CoreWebView2.ExecuteScriptAsync("window.grassFish&&window.grassFish.focus()");}}
        async Task OnMessage(WebView2CompositionControl target,int token,CoreWebView2WebMessageReceivedEventArgs e){try{
            if(!Current(target,token)||e.Source!="https://grassfish-pet.local/index.html")return;
            var data=json.DeserializeObject(e.TryGetWebMessageAsString());if(JsonValue.Text(data,"nonce")!=nonce)return;string action=JsonValue.Text(data,"action");
            if(action=="ready"){ready=true;string mounted=localComponents;if(mounted!=null)await Task.Run(()=>CodexNativeComponents.MarkReady(mounted));if(!Current(target,token))return;LastColdLoadMilliseconds=loadWatch.Elapsed.TotalMilliseconds;target.Visibility=expanded?Visibility.Visible:Visibility.Hidden;DrawLight();Publish();return;}
            if(action=="view-error"){Error="官方任务组件发生错误："+JsonValue.Text(data,"error");ReleaseView();DrawLight();return;}
            if(action=="measure"){double height;double.TryParse(JsonValue.Text(data,"height"),out height);if(height>=40&&height<=10000&&Math.Abs(height-measuredHeight)>1){measuredHeight=height;Position();}return;}
            if(action=="expand"){if(JsonValue.Bool(data,"expanded"))Expand();else Collapse();return;}
            if(action=="focus"){SetInteractive(JsonValue.Bool(data,"active")&&expanded&&IsVisible);return;}
            string id=JsonValue.Text(data,"id"),turn=JsonValue.Text(data,"turnKey");var item=ledger.Find(id,turn);if(item==null)return;
            if(action=="draft"){state.Set(id,JsonValue.Text(data,"draft"));return;}
            if(action=="dismiss"){ledger.Dismiss(id,turn);Refresh();return;}
            if(action=="open"){
                if(!expanded||!IsVisible||!app.Config.MonitorCodex||!opening.Add(id))return;
                bool ok=false;string error=null;bool wasInteractive=interactive;
                try{if(!app.Codex.Current.Connected)throw new InvalidOperationException("Codex 连接暂不可用，无法打开原对话。");ledger.RetainOpened(id,turn);if(app.Qa){QaOpenAttempts++;QaOpenTarget=id;if(QaOpenError!=null)throw new InvalidOperationException(QaOpenError);if(id==QaRealNavigationTarget){await app.Codex.Open(item.Task);QaRealNavigationConfirmed=true;}}else{SetInteractive(true);await app.Codex.Open(item.Task);CodexWindowActivation.ActivateExisting();}ok=true;}
                catch(Exception failure){error="未能打开 Codex 对话："+CodexConnection.ShortError(failure);}finally{opening.Remove(id);if(!wasInteractive&&Current(target,token))SetInteractive(false);}
                if(Current(target,token)&&ready)await target.CoreWebView2.ExecuteScriptAsync("window.grassFish.openResult("+json.Serialize(new{id,ok,error})+");");return;
            }
            if(action!="send")return;string prompt=JsonValue.Text(data,"prompt");
            if(!expanded||!IsVisible||!app.Config.MonitorCodex||!app.Codex.Current.Connected||!item.Task.CanReply||!state.Begin(id,turn,prompt))return;
            bool sent=false;string failureText=null;
            try{if(app.Qa){QaSendAttempts++;throw new InvalidOperationException("QA隔离验证：没有发送真实消息，草稿已保留。");}await Task.Run(()=>app.Codex.Send(item.Task,prompt));sent=true;}
            catch(Exception failure){failureText=CodexConnection.ShortError(failure)+" 请先查看原对话确认结果，不会自动重发。";}
            finally{state.Finish(id,turn,sent,failureText);Publish();}
        }catch(Exception failure){if(Current(target,token))Error=CodexConnection.ShortError(failure);}}
        public async Task<bool> WaitReady(int milliseconds){for(int age=0;age<milliseconds&&!ready&&Error==null;age+=100)await Task.Delay(100);return ready;}
        public async Task<bool> WaitReleased(int milliseconds){var task=releaseTask;return await Task.WhenAny(task,Task.Delay(milliseconds))==task&&view==null;}
        public async Task Capture(string path){
            if(ready&&expanded&&view!=null){using(var stream=File.Create(path))await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,stream);return;}
            if(!IsVisible){root.Measure(new Size(Width,Height));root.Arrange(new Rect(0,0,Width,Height));}
            root.UpdateLayout();var image=new RenderTargetBitmap((int)Math.Ceiling(Width),(int)Math.Ceiling(Height),96,96,PixelFormats.Pbgra32);image.Render(root);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using(var stream=File.Create(path))encoder.Save(stream);
        }
        public Task<string> QaScript(string script){if(!app.Qa||!ready||view==null)throw new InvalidOperationException("只能在已就绪的隔离QA任务界面运行脚本");return view.CoreWebView2.ExecuteScriptAsync(script);}
    }
}
