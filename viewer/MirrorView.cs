using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

class MirrorSurface : Control {
    public Bitmap Frame;
    public Rectangle Area { get; private set; }
    public MirrorSurface(){
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|
                 ControlStyles.ResizeRedraw|ControlStyles.Selectable,true);
        BackColor=Color.FromArgb(18,21,26);
        ImeMode=ImeMode.Disable;
    }
    public static Rectangle Fit(int w,int h,int vw,int vh){
        double ratio=Math.Min((double)vw/w,(double)vh/h);
        int width=(int)Math.Round(w*ratio),height=(int)Math.Round(h*ratio);
        return new Rectangle((vw-width)/2,(vh-height)/2,width,height);
    }
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;
        if(Frame==null) {
            TextRenderer.DrawText(g,"等待 iPhone 的畫面…",Font,ClientRectangle,Color.White,
                TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
            return;
        }
        Area=Fit(Frame.Width,Frame.Height,ClientSize.Width,ClientSize.Height);
        g.CompositingMode=CompositingMode.SourceCopy;
        g.InterpolationMode=InterpolationMode.Bilinear;
        g.PixelOffsetMode=PixelOffsetMode.Half;
        g.DrawImage(Frame,Area,0,0,Frame.Width,Frame.Height,GraphicsUnit.Pixel);
    }
    protected override bool IsInputKey(Keys k){return true;}
}

class MirrorView : Form {
    const int Slot=4096*2160*4;
    readonly MemoryMappedFile file;
    readonly MemoryMappedViewAccessor view;
    readonly EventWaitHandle wake;
    readonly MirrorSurface surface=new MirrorSurface();
    readonly HidLink link=new HidLink();
    readonly Button control=new Button(), keyboard=new Button(), full=new Button();
    readonly Label status=new Label();
    readonly System.Windows.Forms.Timer tick=new System.Windows.Forms.Timer();
    readonly bool test;
    readonly IntPtr start;
    int posted,lastSeq,w,h;
    volatile bool closing;
    IntPtr dispatchHandle;
    protected override void OnHandleCreated(EventArgs e){
        base.OnHandleCreated(e);
        Interlocked.Exchange(ref dispatchHandle,Handle);
    }
    protected override void OnHandleDestroyed(EventArgs e){
        Interlocked.Exchange(ref dispatchHandle,IntPtr.Zero);
        Interlocked.Exchange(ref posted,0);
        base.OnHandleDestroyed(e);
    }
    bool visibleVideo,drag,hasPoint,fullscreen,continuous;
    const int NewFrame=0x8000+39;
    [DllImport("user32.dll")]static extern bool PostMessage(IntPtr handle,int message,IntPtr a,IntPtr b);
    Point last;
    Rectangle normal;
    DateTime lastFrame=DateTime.UtcNow;
    [DllImport("user32.dll")]static extern bool SetProcessDpiAwarenessContext(IntPtr mode);
    public MirrorView(string name,bool selfTest){
        test=selfTest;
        file=MemoryMappedFile.OpenExisting(name,MemoryMappedFileRights.ReadWrite);
        view=file.CreateViewAccessor(0,64+3L*Slot,MemoryMappedFileAccess.ReadWrite);
        wake=EventWaitHandle.OpenExisting(name+"-frame");
        start=view.SafeMemoryMappedViewHandle.DangerousGetHandle();
        Text="HAKOKI Connect  ·  iPhone";
        StartPosition=FormStartPosition.Manual;
        BackColor=Color.FromArgb(28,31,38);
        Font=new Font("Microsoft JhengHei UI",10);
        float dpi;
        using(var g=CreateGraphics())dpi=g.DpiX/96;
        ClientSize=new Size((int)(380*dpi),(int)(600*dpi));
        var strip=new FlowLayoutPanel{Dock=DockStyle.Top,Height=(int)(44*dpi),WrapContents=false};
        foreach(Button b in new[]{control,keyboard,full}){
            b.Width=(int)(101*dpi);b.Height=(int)(36*dpi);b.FlatStyle=FlatStyle.Flat;
            b.FlatAppearance.BorderSize=0;b.ForeColor=Color.White;b.BackColor=Color.FromArgb(45,59,70);
            b.Cursor=Cursors.Hand;strip.Controls.Add(b);
        }
        control.Text="藍牙控制";keyboard.Text="鍵盤";full.Text="滿版 F11";keyboard.Enabled=false;
        status.Dock=DockStyle.Bottom;status.Height=(int)(45*dpi);
        status.ForeColor=Color.FromArgb(176,219,226);status.TextAlign=ContentAlignment.MiddleCenter;
        surface.Dock=DockStyle.Fill;
        Controls.Add(surface);Controls.Add(strip);Controls.Add(status);
        MinimumSize=new Size((int)(326*dpi),(int)(220*dpi));
        control.Click+=async (s,e)=>{
            if(link.Active){Pause();return;}
            if(!link.Ready){
                control.Enabled=false;
                await link.Start();
                if(!closing)control.Enabled=true;
            }else if(link.Name!=""){
                string device=link.Name;
                if(MessageBox.Show(this,"允許滑鼠操作「"+device+"」？請確認是正在投影的手機。連續移動時隱藏電腦游標，F8 釋放，F9 切換鍵盤，Esc 暫停控制。",
                   "HAKOKI Connect",MessageBoxButtons.YesNo)==DialogResult.Yes && visibleVideo && link.Allow(device)){
                    surface.Focus();SetContinuous(true);
                }
            }else await link.Start();
            RefreshState();
        };
        keyboard.Click+=(s,e)=>{
            if(link.Typing) link.KeyOff();
            else if(!link.KeyOn()) MessageBox.Show(this,"手機尚未連接鍵盤。舊版配對可能只記得滑鼠，請移除舊配對再連線。");
            surface.Focus();RefreshState();
        };
        full.Click+=(s,e)=>ToggleFull();
        surface.MouseEnter+=(s,e)=>{if(!continuous)hasPoint=false;};
        surface.MouseMove+=(s,e)=>{
            if(Form.ActiveForm!=this||!link.Active||!visibleVideo||(!continuous&&!drag&&!surface.Area.Contains(e.Location))) {hasPoint=false;return;}
            var p=continuous?surface.PointToClient(Cursor.Position):e.Location;
            if(hasPoint)link.Move(p.X-last.X,p.Y-last.Y,0);
            last=p;hasPoint=true;
            if(continuous && NearEdge(surface.Area,p))Centre();
        };
        surface.MouseDown+=(s,e)=>{
            if((!continuous&&!surface.Area.Contains(e.Location))||!visibleVideo)return;
            surface.Focus();
            if(!link.Active)return;
            drag=true;surface.Capture=true;last=e.Location;hasPoint=true;
            link.Click(e.Button==MouseButtons.Left?1:e.Button==MouseButtons.Right?2:0);
        };
        surface.MouseUp+=(s,e)=>ReleaseMouse();
        surface.MouseCaptureChanged+=(s,e)=>{
            if(surface.Capture)return;
            // WinForms releases its implicit capture after every button-up.
            bool resume=continuous&&!drag&&!closing;
            ReleaseMouse();
            if(!resume){SetContinuous(false);return;}
            BeginInvoke((Action)(()=>{
                if(!continuous||closing)return;
                if(Form.ActiveForm==this&&surface.Focused&&link.Active)surface.Capture=true;
                if(!surface.Capture)SetContinuous(false);
            }));
        };
        MouseWheel+=(s,e)=>{if(Form.ActiveForm==this && visibleVideo && surface.Area.Contains(surface.PointToClient(Cursor.Position)))link.Move(0,0,Math.Sign(e.Delta));};
        surface.LostFocus+=(s,e)=>{SetContinuous(false);ReleaseMouse();};
        Deactivate+=(s,e)=>{SetContinuous(false);hasPoint=false;link.KeyOff();ReleaseMouse();};
        tick.Interval=400;
        tick.Tick+=(s,e)=>{link.Check();RefreshState();};
        FormClosing+=(s,e)=>{
            closing=true;tick.Stop();SetContinuous(false);ReleaseMouse();link.Stop();
            if(fullscreen){WindowState=FormWindowState.Normal;Bounds=normal;}
            Hide();wake.Set();
        };
        FormClosed+=(s,e)=>{
            ClearFrame();view.Dispose();file.Dispose();wake.Dispose();Application.ExitThread();
        };
    }
    static bool NearEdge(Rectangle r,Point p){
        int inset=Math.Min(56,Math.Min(r.Width,r.Height)/5);
        r.Inflate(-inset,-inset);return !r.Contains(p);
    }
    void Centre(){
        var area=surface.Area;
        if(area.Width<24||area.Height<24||!surface.Focused||Form.ActiveForm!=this){SetContinuous(false);return;}
        last=new Point(area.Left+area.Width/2,area.Top+area.Height/2);
        Cursor.Position=surface.PointToScreen(last);hasPoint=true;
    }
    void SetContinuous(bool on){
        if(continuous==on)return;
        if(on){
            if(test||!visibleVideo||!link.Active||!surface.Focused||Form.ActiveForm!=this)return;
            surface.Capture=true;
            if(!surface.Capture)return;
            continuous=true;Cursor.Hide();Centre();
        }else{
            continuous=false;Cursor.Show();hasPoint=false;
            ReleaseMouse();surface.Capture=false;
        }
    }
    void ReleaseMouse(){
        if(!drag)return;
        drag=false;if(!continuous)surface.Capture=false;link.Click(0);
    }
    void Pause(){SetContinuous(false);ReleaseMouse();hasPoint=false;link.Pause();RefreshState();}
    void RefreshState(){
        if(!link.Active)SetContinuous(false);
        if(!visibleVideo && Visible){status.Text="鏡像已中斷，等待再次連線";return;}
        control.Text=link.Active?"暫停 Esc":!link.Ready?"藍牙控制":link.Name==""?"重新廣播":"允許滑鼠";
        control.BackColor=link.Active?Color.FromArgb(186,77,40):Color.FromArgb(36,107,123);
        keyboard.Enabled=link.Active;
        keyboard.Text=link.Typing?"關閉鍵盤":"開啟鍵盤";
        string size=w>0?w+" × "+h+"   ·   ":"";
        if(continuous){
            status.Text="F8 釋放滑鼠   ·   F9 "+(link.Typing?"關閉":"開啟")+"鍵盤   ·   Esc 暫停";return;
        }
        status.Text=visibleVideo && (DateTime.UtcNow-lastFrame).TotalSeconds>5 ?
            "尚無新畫面 · 若手機仍在動，請重新鏡像":link.Active?"F8 連續移動   ·   "+link.Status:size+link.Status;
    }
    protected override bool ProcessKeyPreview(ref Message m){
        bool down=m.Msg==0x100||m.Msg==0x104,up=m.Msg==0x101||m.Msg==0x105;
        int vk=(int)m.WParam;
        if(down && vk==27){if(link.Active)Pause();else if(fullscreen)ToggleFull();return true;}
        if((down||up)&&link.Active&&(vk==119||vk==120)){
            if(down && ((long)m.LParam&0x40000000)==0){
                if(vk==119){surface.Focus();SetContinuous(!continuous);}
                else keyboard.PerformClick();
                RefreshState();
            }
            return true;
        }
        if(down && vk==122){if(((long)m.LParam&0x40000000)==0)ToggleFull();return true;}
        if((down||up)&&link.Typing&&surface.Focused&&visibleVideo&&vk!=0x73){
            link.Key(vk,down);return true;
        }
        return base.ProcessKeyPreview(ref m);
    }
    void ToggleFull(){
        SetContinuous(false);
        if(!fullscreen){
            normal=Bounds;var screen=Screen.FromControl(this);WindowState=FormWindowState.Normal;
            fullscreen=true;FormBorderStyle=FormBorderStyle.None;Bounds=screen.Bounds;full.Text="還原 F11";
        }else{
            fullscreen=false;FormBorderStyle=FormBorderStyle.Sizable;Bounds=normal;full.Text="滿版 F11";ResizeForSource();
        }
        surface.Focus();
    }
    void ResizeForSource(){
        if(fullscreen||WindowState!=FormWindowState.Normal||w<=0||h<=0)return;
        var box=(Visible?Screen.FromControl(this):Screen.FromPoint(Cursor.Position)).WorkingArea;
        int dx=Width-surface.Width,dy=Height-surface.Height;
        var fit=MirrorSurface.Fit(w,h,Math.Max(1,(int)(box.Width*.92)-dx),Math.Max(1,(int)(box.Height*.94)-dy));
        int cw=Math.Max(MinimumSize.Width,fit.Width+dx),ch=Math.Max(MinimumSize.Height,fit.Height+dy);
        int x=Visible?Left+Width/2:box.Left+box.Width/2,y=Visible?Top+Height/2:box.Top+box.Height/2;
        Bounds=new Rectangle(Math.Max(box.Left,Math.Min(box.Right-cw,x-cw/2)),Math.Max(box.Top,Math.Min(box.Bottom-ch,y-ch/2)),cw,ch);
    }
    void ClearFrame(){
        if(surface.Frame!=null){surface.Frame.Dispose();surface.Frame=null;}
        view.Write(4,0);
        visibleVideo=false;w=h=0;
    }
    void UpdateFrame(){
        Interlocked.Exchange(ref posted,0);
        if(closing)return;
        int seq=view.ReadInt32(8);
        if(lastSeq==seq)return;
        lastSeq=seq;
        int slot=view.ReadInt32(0);
        if(slot<1||slot>3){
            Pause();ClearFrame();control.Enabled=false;surface.Invalidate();status.Text="鏡像已中斷，等待再次連線";return;
        }
        // Pin the newest complete frame. Never enqueue old frames or hold up decoding.
        if(surface.Frame!=null){surface.Frame.Dispose();surface.Frame=null;}
        view.Write(4,slot);
        Thread.MemoryBarrier();
        if(view.ReadInt32(0)!=slot){wake.Set();lastSeq=seq-1;return;}
        int width=view.ReadInt32(16+8*slot),height=view.ReadInt32(20+8*slot);
        if(width<1||height<1||width>4096||height>4096||width*height*4>Slot){ClearFrame();return;}
        surface.Frame=new Bitmap(width,height,width*4,PixelFormat.Format32bppRgb,IntPtr.Add(start,64+(slot-1)*Slot));
        if(!visibleVideo)control.Enabled=true;
        lastFrame=DateTime.UtcNow;visibleVideo=true;
        if(width!=w||height!=h){
            w=width;h=height;ReleaseMouse();hasPoint=false;
            ResizeForSource();
            if(!Visible && !test){Show();surface.Focus();}
            RefreshState();
            Console.WriteLine("FRAME "+w+" "+h);
        }
        if(test){
            using(var img=new Bitmap(surface.Width,surface.Height)){
                surface.DrawToBitmap(img,new Rectangle(Point.Empty,img.Size));
                Console.WriteLine("DRAW "+surface.Width+" "+surface.Height+" "+img.GetPixel(img.Width/2,img.Height/2).ToArgb());
            }
        }else surface.Invalidate();
    }
    protected override void WndProc(ref Message msg){
        if(msg.Msg==NewFrame){UpdateFrame();return;}
        base.WndProc(ref msg);
    }
    public void Run(){
        CreateControl();
        IntPtr initial=Handle;
        tick.Start();
        var pump=new Thread(()=>{
            try{
                while(!closing){
                    wake.WaitOne();
                    IntPtr hwnd=Interlocked.CompareExchange(ref dispatchHandle,IntPtr.Zero,IntPtr.Zero);
                    if(closing||hwnd==IntPtr.Zero||Interlocked.Exchange(ref posted,1)!=0)continue;
                    if(!PostMessage(hwnd,NewFrame,IntPtr.Zero,IntPtr.Zero))Interlocked.Exchange(ref posted,0);
                }
            }
            catch(InvalidOperationException){}});
        pump.IsBackground=true;pump.Start();
        var input=new Thread(()=>{
            try{string cmd;while((cmd=Console.ReadLine())!=null){
                if(cmd=="pair")BeginInvoke((Action)(async ()=>{if(!closing&&!link.Active)await link.Start();}));
                if(cmd=="stop")break;
            }
            if(!closing)BeginInvoke((Action)Close);}catch(InvalidOperationException){}});
        input.IsBackground=true;input.Start();
        Console.WriteLine("READY");
        Application.Run();
    }
    [STAThread] static int Main(string[] args) {
        if(args.Length==1 && args[0]=="--radio-check"){
            var s=new PointerService();
            try{
                s.Prepare().GetAwaiter().GetResult();
                var p=s.Provider;
                p.AdvertisementStatusChanged+=(sender,e)=>Console.WriteLine("BLE "+e.Status+" "+e.Error);
                p.StartAdvertising(new Windows.Devices.Bluetooth.GenericAttributeProfile.GattServiceProviderAdvertisingParameters{IsDiscoverable=true,IsConnectable=true});
                Thread.Sleep(3000);
                Console.WriteLine("STATUS "+p.AdvertisementStatus);
                return p.AdvertisementStatus.ToString()=="Started"?0:1;
            }catch(Exception e){Console.WriteLine(e.Message);return 1;}
            finally{if(s.Provider!=null)s.Provider.StopAdvertising();}
        }
        if(args.Length==1 && args[0]=="--probe"){
            HidQueue.Verify();
            var area=new Rectangle(80,0,500,1000);
            if(!NearEdge(area,new Point(84,100))||NearEdge(area,new Point(300,500)))return 4;
            Console.WriteLine("HID_QUEUE_AND_EDGES_OK");
            if(HidLink.Usage(65)!=4||HidLink.Usage(90)!=29||HidLink.Usage(13)!=40||
               HidLink.Usage(8)!=42||HidLink.Usage(37)!=80||HidLink.Usage(27)!=0)return 3;
            try{new PointerService().Prepare().GetAwaiter().GetResult();Console.WriteLine("GATT_READY");return 0;}
            catch(Exception ex){Console.WriteLine(ex.Message);return 1;}
        }
        if(args.Length!=1||!args[0].StartsWith("Local\\HAKOKI-"))return 2;
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        Application.EnableVisualStyles();
        using(var window=new MirrorView(args[0],Environment.GetEnvironmentVariable("HAKOKI_VIEW_TEST")=="1"))window.Run();
        return 0;
    }
}
