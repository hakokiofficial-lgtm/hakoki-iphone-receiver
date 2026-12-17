// Local HID reports only while the user has authorized the paired device.
using System;
using System.Threading.Tasks;
using System.Threading;
using System.Collections.Generic;
using System.Windows.Forms;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;
using System.Runtime.InteropServices.WindowsRuntime;

class PointerService {
    public GattServiceProvider Provider;
    public GattLocalCharacteristic Mouse,Keyboard;
    static Guid Id(int code) { return new Guid(code,0,0x1000,0x80,0,0,0x80,0x5f,0x9b,0x34,0xfb); }
    static IBuffer Bytes(params byte[] b) { return b.AsBuffer(); }
    // HID over GATT. Report 1 carries three buttons, relative X/Y and wheel.
    static readonly byte[] Map = {
        5,1,9,2,0xA1,1,0x85,1,9,1,0xA1,0,5,9,0x19,1,0x29,3,
        0x15,0,0x25,1,0x95,3,0x75,1,0x81,2,0x95,1,0x75,5,0x81,3,
        5,1,9,0x30,9,0x31,9,0x38,0x15,0x81,0x25,0x7F,0x75,8,0x95,3,0x81,6,0xC0,0xC0,
        // Report 2: hardware keyboard (modifier byte, reserved, six usages).
        5,1,9,6,0xA1,1,0x85,2,5,7,0x19,0xE0,0x29,0xE7,0x15,0,0x25,1,0x75,1,0x95,8,0x81,2,
        0x95,1,0x75,8,0x81,1,0x95,6,0x75,8,0x15,0,0x25,0x65,0x19,0,0x29,0x65,0x81,0,0xC0
    };
    async Task<GattLocalCharacteristic> Add(int id, GattCharacteristicProperties props, IBuffer value) {
        var options=new GattLocalCharacteristicParameters {
            CharacteristicProperties=props, ReadProtectionLevel=GattProtectionLevel.EncryptionRequired,
            WriteProtectionLevel=GattProtectionLevel.EncryptionRequired
        };
        if(value!=null) options.StaticValue=value;
        var result=await Provider.Service.CreateCharacteristicAsync(Id(id),options);
        if(result.Error!=BluetoothError.Success) throw new InvalidOperationException(result.Error.ToString());
        return result.Characteristic;
    }
    public async Task Prepare() {
        var adapter=await BluetoothAdapter.GetDefaultAsync();
        if(adapter==null || !adapter.IsPeripheralRoleSupported) throw new InvalidOperationException("此電腦未提供藍牙 LE 周邊模式。");
        var service=await GattServiceProvider.CreateAsync(Id(0x1812));
        if(service.Error!=BluetoothError.Success) throw new InvalidOperationException(service.Error.ToString());
        Provider=service.ServiceProvider;
        var read=GattCharacteristicProperties.Read;
        await Add(0x2a4a,read,Bytes(0x11,1,0,2));
        await Add(0x2a4b,read,Bytes(Map));
        var point=await Add(0x2a4c,GattCharacteristicProperties.WriteWithoutResponse,null);
        point.WriteRequested+=async (sender,e)=>{
            var d=e.GetDeferral();
            try { await e.GetRequestAsync(); } catch(Exception) {} finally {d.Complete();}
        };
        Mouse=await Input(1,4);
        Keyboard=await Input(2,8);
    }
    async Task<GattLocalCharacteristic> Input(byte id,int length) {
        var c=await Add(0x2a4d,GattCharacteristicProperties.Read|GattCharacteristicProperties.Notify,Bytes(new byte[length]));
        var desc=await c.CreateDescriptorAsync(Id(0x2908),new GattLocalDescriptorParameters{
            StaticValue=Bytes(id,1),ReadProtectionLevel=GattProtectionLevel.EncryptionRequired
        });
        if(desc.Error!=BluetoothError.Success) throw new InvalidOperationException(desc.Error.ToString());
        return c;
    }
}


// Input is scoped to the focused mirror surface. Escape releases it.
// One pending displacement, plus ordered transitions. Don't replay seconds of
// old motion after a slow connection interval, or drop a press on reversal.
class HidQueue {
    readonly Queue<byte[]> ordered=new Queue<byte[]>();
    int x,y,wheel,buttons;
    static int Acc(int old,int delta){
        // Retain at most two mouse reports, cancelling stale movement on reversal.
        int sum=(old>0&&delta<0||old<0&&delta>0)?delta:old+delta;
        return Math.Max(-254,Math.Min(254,sum));
    }
    static byte Take(ref int value){
        int step=Math.Max(-127,Math.Min(127,value));value-=step;return (byte)step;
    }
    public void Move(int dx,int dy,int scroll){
        x=Acc(x,dx);y=Acc(y,dy);wheel=Acc(wheel,scroll);
    }
    byte[] Motion(){return new byte[]{(byte)buttons,Take(ref x),Take(ref y),Take(ref wheel)};}
    public void Edge(int mask){
        while(x!=0||y!=0||wheel!=0)ordered.Enqueue(Motion());
        buttons=mask;ordered.Enqueue(Motion());
    }
    public void Key(byte[] bytes){ordered.Enqueue(bytes);}
    public void DropKeys(){
        for(int n=ordered.Count;n>0;n--){var b=ordered.Dequeue();if(b.Length==4)ordered.Enqueue(b);}
    }
    public bool Overflow {get{return ordered.Count>32;}}
    public byte[] Next(){
        if(ordered.Count>0)return ordered.Dequeue();
        return x==0&&y==0&&wheel==0?null:Motion();
    }
    public void Clear(){ordered.Clear();buttons=x=y=wheel=0;}
    public static void Verify(){
        var q=new HidQueue();
        for(int i=0;i<10000;i++)q.Move(1,-1,0);
        var a=q.Next();var b=q.Next();
        if(a[1]!=127||(sbyte)b[2]!=-127||q.Next()!=null)throw new Exception("unbounded motion");
        q.Move(196,10,0);q.Move(-3,0,0);q.Edge(1);q.Move(5,0,0);q.Edge(0);
        if((sbyte)q.Next()[1]!=-3||q.Next()[0]!=1||q.Next()[0]!=1||q.Next()[0]!=0||q.Next()!=null)throw new Exception("drag order");
        q.Key(new byte[8]);q.Edge(2);q.DropKeys();if(q.Next()[0]!=2)throw new Exception("keyboard revoke");
    }
}
class HidLink {
    readonly PointerService service=new PointerService();
    volatile GattSubscribedClient mouse,keys;
    readonly System.Collections.Generic.List<byte> pressed=new System.Collections.Generic.List<byte>();
    readonly HidQueue reports=new HidQueue();
    volatile string identity="";
    SynchronizationContext ui;
    int mods,epoch;
    bool checking,busy,started,starting,disposed,prepared;
    public string Radio {get;private set;}
    void Report(string state){if(Radio!=state){Radio=state;Console.WriteLine("RADIO "+state);}}
    public bool Active { get {return mouse!=null;} }
    public bool Typing { get {return keys!=null;} }
    public bool Ready {get {return started;}}
    public string Status="按「藍牙控制」後再從手機配對";
    public string Name="";
    public async Task Start() {
        if(disposed||starting||Active)return;
        starting=true;
        ui=SynchronizationContext.Current;
        Status="正在啟動藍牙…";
        Report("starting");
        try {
            if(!prepared){await service.Prepare();prepared=true;}
            if(disposed)return;
            if(started){
                started=false;
                service.Provider.StopAdvertising();
                await Task.Delay(450);
            }
            for(int attempt=0;attempt<2&&!disposed;attempt++){
                service.Provider.StartAdvertising(new GattServiceProviderAdvertisingParameters{IsConnectable=true,IsDiscoverable=true});
                for(int n=0;n<12;n++){
                    await Task.Delay(200);
                    if(disposed)return;
                    if(service.Provider.AdvertisementStatus==GattServiceProviderAdvertisementStatus.Started){
                        started=true;Report("started");
                        Status="廣播中 · 在輔助觸控的藍牙裝置中選 "+Environment.MachineName;
                        return;
                    }
                }
                service.Provider.StopAdvertising();
                await Task.Delay(400);
            }
            Status="廣播未成功 · 請檢查電腦藍牙後重試";Report("failed");
        }catch(Exception e){started=false;Status="無法啟動藍牙 · "+e.Message;Report("failed");}
        finally{starting=false;}
    }
    public void Stop(){
        disposed=true;
        Pause();
        started=false;
        try{if(service.Provider!=null)service.Provider.StopAdvertising();}catch(Exception){}
    }
    static GattSubscribedClient Single(GattLocalCharacteristic c) {
        var items=c.SubscribedClients;
        return items.Count==1?items[0]:null;
    }
    public async void Check(){
        if(!started||checking||starting)return;
        checking=true;
        try {
            var c=Single(service.Mouse);
            if(c==null){
                Pause();identity=Name="";
                if(service.Mouse.SubscribedClients.Count>1){Status="請只連接一台手機";Report("multiple");}
                else if(service.Provider.AdvertisementStatus!=GattServiceProviderAdvertisementStatus.Started){
                    Status="廣播已中斷，請重新廣播";Report("failed");
                }else{Status="廣播中 · 輔助觸控 → 裝置 → 藍牙裝置 → "+Environment.MachineName;Report("started");}
                return;
            }
            var id=c.Session.DeviceId.Id;
            if(identity!=id){
                Pause();identity=Name="";
                using(var peer=await BluetoothLEDevice.FromIdAsync(id)){
                    if(disposed||!started||starting)return;
                    if(peer==null || !peer.DeviceInformation.Pairing.IsPaired){Report("pairing");Status="請先完成系統藍牙配對";return;}
                    identity=id;Name=String.IsNullOrWhiteSpace(peer.Name)?"已配對的裝置":peer.Name;
                }
            }
            if(Typing && !Matches(Single(service.Keyboard)))KeyOff();
            Report(Active?"active":"paired");
            Status=Active?(Typing?"滑鼠及鍵盤 · Esc 暫停":"滑鼠控制 · Esc 暫停"):Name+" · 請確認後允許控制";
        }catch(Exception){Pause();identity=Name="";Status="請重新核對藍牙連線";}
        finally{checking=false;}
    }
    bool Matches(GattSubscribedClient c){return identity!=""&&c!=null&&c.Session.DeviceId.Id==identity;}
    public bool Allow(string confirmed) {
        var c=Single(service.Mouse);
        if(confirmed!=Name || !Matches(c))return false;
        lock(reports){epoch++;mouse=c;}
        return true;
    }
    public bool KeyOn(){
        var c=Single(service.Keyboard);
        if(!Active||!Matches(c))return false;
        lock(reports)keys=c;return true;
    }
    public void KeyOff(){
        var old=keys;
        lock(reports){keys=null;reports.DropKeys();}
        mods=0;pressed.Clear();
        if(old!=null)Release(service.Keyboard,old,8);
    }
    static async void Release(GattLocalCharacteristic attr,GattSubscribedClient client,int size){
        try{await attr.NotifyValueAsync(new byte[size].AsBuffer(),client);}catch(Exception){}
    }
    public void Pause(){
        var old=mouse;
        lock(reports){epoch++;mouse=null;reports.Clear();}
        if(old!=null)Release(service.Mouse,old,4);
        KeyOff();
    }
    public void Move(int dx,int dy,int delta){
        if(!Active || (dx==0 && dy==0 && delta==0))return;
        lock(reports){reports.Move(dx,dy,delta);Schedule();}
    }
    public void Click(int mask){
        if(!Active)return;
        lock(reports){reports.Edge(mask);Schedule();}
    }
    public static int Usage(int v){
        if(v>=65 && v<=90)return v-65+4;
        if(v>=49 && v<=57)return v-49+30;
        if(v>=112 && v<=123)return v-112+58;
        switch(v){
            case 48:return 39;case 13:return 40;case 8:return 42;case 9:return 43;case 32:return 44;
            case 189:return 45;case 187:return 46;case 219:return 47;case 221:return 48;
            case 220:return 49;case 186:return 51;case 222:return 52;case 192:return 53;
            case 188:return 54;case 190:return 55;case 191:return 56;case 20:return 57;
            case 36:return 74;case 33:return 75;case 46:return 76;case 35:return 77;
            case 34:return 78;case 39:return 79;case 37:return 80;case 40:return 81;case 38:return 82;
            default:return 0;
        }
    }
    public void Key(int v,bool down){
        if(!Typing)return;
        // Map Windows Ctrl to the Apple Command key for editing shortcuts.
        int mask=v==17?8:v==16?2:v==18?4:0;
        if(mask!=0)mods=down?mods|mask:mods&~mask;
        else {
            byte usage=(byte)Usage(v);
            if(usage==0)return;
            if(down){if(pressed.Count>=6||pressed.Contains(usage))return;pressed.Add(usage);}
            else pressed.Remove(usage);
        }
        byte[] b=new byte[8];b[0]=(byte)mods;pressed.CopyTo(b,2);
        lock(reports){reports.Key(b);Schedule();}
    }
    void Schedule(){
        if(reports.Overflow){Pause();return;}
        if(busy||!Active)return;
        busy=true;
        Task.Run((Func<Task>)Drain);
    }
    // BLE notifications must not wait for the WinForms video paint loop.
    async Task Drain(){
        while(true){
            int stamp;
            GattSubscribedClient receiver;
            GattLocalCharacteristic attr;
            byte[] b;
            lock(reports){
                stamp=epoch;b=reports.Next();
                if(!Active||b==null){busy=false;return;}
                receiver=b.Length==4?mouse:keys;
                attr=b.Length==4?service.Mouse:service.Keyboard;
            }
            if(receiver==null)continue;
            try{
                if(!Matches(Single(attr)))throw new InvalidOperationException();
                Task<GattClientNotificationResult> sending;
                lock(reports){
                    if(stamp!=epoch||receiver!=(b.Length==4?mouse:keys))continue;
                    sending=attr.NotifyValueAsync(b.AsBuffer(),receiver).AsTask();
                }
                var result=await sending.ConfigureAwait(false);
                if(result.Status!=GattCommunicationStatus.Success)throw new InvalidOperationException();
            }catch(Exception){
                lock(reports){
                    if(stamp!=epoch)continue;
                    busy=false;reports.Clear();
                }
                ui.Post(_=>{if(epoch==stamp)Pause();},null);
                return;
            }
        }
    }
}
