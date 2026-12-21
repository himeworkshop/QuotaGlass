using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using System.Runtime.InteropServices;
using System.Globalization;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Collections.Generic;

public class RemoteSlot {
    public double? usedPercent {get;set;}
    public int? windowDurationMins {get;set;}
    public long? resetsAt {get;set;}
    public Slot Convert(){
        return new Slot{used_percent=usedPercent,window_minutes=windowDurationMins??0,resets_at=resetsAt??0,openEnded=!resetsAt.HasValue};
    }
}
public class RemoteLimits {
    public string planType {get;set;}
    public string limitId {get;set;}
    public RemoteSlot primary {get;set;}
    public RemoteSlot secondary {get;set;}
}
public class Result {
    public Dictionary<string,RemoteLimits> rateLimitsByLimitId {get;set;}
    public RemoteLimits rateLimits {get;set;}
}
public class Reply {
    public int? id {get;set;}
    public Result result {get;set;}
}

public class Slot {
    public bool openEnded;
    public double? used_percent {get;set;}
    public int window_minutes {get;set;}
    public long resets_at {get;set;}
    public double Left {get{return Math.Max(0,Math.Min(100,100-used_percent.Value));}}
}
public class Limits {
    public string plan_type {get;set;}
    public string limit_id {get;set;}
    public Slot primary {get;set;}
    public Slot secondary {get;set;}
}
public class Payload {
    public string type {get;set;}
    public Limits rate_limits {get;set;}
}
public class Entry {
    public DateTimeOffset timestamp {get;set;}
    public string type {get;set;}
    public Payload payload {get;set;}
}
class QuotaGlass : Form {
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd,int index);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
    bool pinned=true;
    void MaintainPin(bool force=false){
        if(!Visible || !IsHandleCreated || IsDisposed || WindowState==FormWindowState.Minimized)return;
        bool actual=(GetWindowLong(Handle,-20)&8)!=0;
        if(!force && actual==pinned)return;
        // Keep position, size and keyboard focus unchanged.
        SetWindowPos(Handle,new IntPtr(pinned?-1:-2),0,0,0,0,0x0013);
    }
    Entry data;
    long nextSync,lastTick;
    bool online,remoteFailed;
    static string CodexPath(){
        string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),@"WindowsApps\OpenAI.Codex_");
        foreach(var proc in Process.GetProcessesByName("codex")){
            using(proc)try{
                string path=proc.MainModule.FileName;
                if(path.StartsWith(root,StringComparison.OrdinalIgnoreCase) && path.EndsWith(@"\app\resources\codex.exe",StringComparison.OrdinalIgnoreCase))return path;
            }catch(Exception){}
        }
        string installed=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"codex-path.txt");
        if(File.Exists(installed)){
            string path=File.ReadAllText(installed).Trim();
            if(Path.GetFullPath(path).StartsWith(root,StringComparison.OrdinalIgnoreCase) && path.EndsWith(@"\app\resources\codex.exe",StringComparison.OrdinalIgnoreCase) && File.Exists(path))return path;
        }
        throw new FileNotFoundException();
    }
    static Entry Sync(){
        var start=new ProcessStartInfo(CodexPath(),"app-server --listen stdio://"){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            RedirectStandardOutput=true,RedirectStandardError=true,
            WorkingDirectory=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        using(var p=Process.Start(start)){
            try{
                p.BeginErrorReadLine();
                var input=p.StandardInput;
                input.AutoFlush=true;
                input.WriteLine(@"{""id"":1,""method"":""initialize"",""params"":{""clientInfo"":{""name"":""quota_glass"",""version"":""1.1""}}}");
                var clock=Stopwatch.StartNew();
                var json=new JavaScriptSerializer();
                while(clock.ElapsedMilliseconds<15000){
                    var read=p.StandardOutput.ReadLineAsync();
                    if(!read.Wait(Math.Max(1,15000-(int)clock.ElapsedMilliseconds)) || read.Result==null)break;
                    var msg=json.Deserialize<Reply>(read.Result);
                    if(msg.id==1){
                        if(msg.result==null)break;
                        input.WriteLine(@"{""method"":""initialized""}");
                        input.WriteLine(@"{""method"":""account/rateLimits/read"",""id"":2}");
                    }
                    if(msg.id!=2)continue;
                    var res=msg.result;
                    if(res==null)break;
                    RemoteLimits r;
                    if(res.rateLimitsByLimitId==null || !res.rateLimitsByLimitId.TryGetValue("codex",out r))r=res.rateLimits;
                    if(r==null || (r.limitId!=null && r.limitId!="codex") || (r.primary==null && r.secondary==null))break;
                    var limits=new Limits{limit_id="codex",plan_type=r.planType??(res.rateLimits==null?null:res.rateLimits.planType),primary=r.primary==null?null:r.primary.Convert(),
                        secondary=r.secondary==null?null:r.secondary.Convert()};
                    return new Entry{timestamp=DateTimeOffset.UtcNow,payload=new Payload{rate_limits=limits}};
                }
                return null;
            }finally{
                try{p.StandardInput.Close();}catch(Exception){}
                if(!p.WaitForExit(1500))p.Kill();
            }
        }
    }
    bool busy,failed,small,drag;
    Point origin;
    float scale;
    NotifyIcon tray;
    Timer timer=new Timer();
    long[] warned={-1,-1};
    int language;
    static readonly string[] languages={"繁體中文","简体中文","English"};
    static string pref=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"QuotaGlass","language.txt");
    static int SavedLanguage(){
        try{if(File.Exists(pref))return Math.Max(0,Array.IndexOf(languages,File.ReadAllText(pref).Trim()));}catch(Exception){}
        return 0;
    }
    string T(string tw,string cn,string en){return language==2?en:language==1?cn:tw;}
    readonly ToolStripMenuItem startup=new ToolStripMenuItem();
    static string StartupLink(){
        var dir=Environment.GetFolderPath(Environment.SpecialFolder.Startup,Environment.SpecialFolderOption.Create);
        if(String.IsNullOrEmpty(dir))throw new DirectoryNotFoundException();
        return Path.Combine(dir,"QuotaGlass.lnk");
    }
    // Only manage our own per-user shortcut, never a different app with the same name.
    static bool StartupState(string path,bool? enabled=null){
        bool exists=File.Exists(path);
        if(!exists && enabled!=true)return false;
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
        try{
            dynamic link=shell.CreateShortcut(path);
            try{
                if(exists){
                    if(!String.Equals((string)link.TargetPath,Application.ExecutablePath,StringComparison.OrdinalIgnoreCase)
                        || !String.IsNullOrEmpty((string)link.Arguments))throw new IOException("Shortcut conflict");
                    if(enabled==false)File.Delete(path);
                }else{
                    link.TargetPath=Application.ExecutablePath;
                    link.WorkingDirectory=Application.StartupPath;
                    link.Description="QuotaGlass";
                    link.Save();
                }
            }finally{Marshal.FinalReleaseComObject(link);}
        }finally{Marshal.FinalReleaseComObject(shell);}
        if(enabled.HasValue && File.Exists(path)!=enabled.Value)throw new IOException();
        return File.Exists(path);
    }
    void UpdateStartup(bool change){
        startup.Text=T("開機自動啟動","开机自动启动","Start at sign-in");
        startup.Enabled=true;
        try{
            string path=StartupLink();
            bool current=StartupState(path);
            if(change && current==startup.Checked)StartupState(path,!current);
            startup.Checked=change?StartupState(path):current;
            if(startup.Checked){
                var state=Microsoft.Win32.Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder",
                    Path.GetFileName(path),null) as byte[];
                if(state!=null && state.Length>0 && (state[0]==3 || state[0]==7)){
                    startup.Text+=T("（Windows 已停用）","（Windows 已禁用）"," (disabled by Windows)");
                    startup.Checked=false;
                    if(change)MessageBox.Show(T("請到 Windows 設定的啟動應用程式中啟用 QuotaGlass。","请到 Windows 设置的启动应用中启用 QuotaGlass。","Enable QuotaGlass in Windows Settings > Apps > Startup."));
                }
            }
        }catch(Exception){
            startup.Checked=false;startup.Enabled=false;
            startup.Text+=T("（無法存取）","（无法访问）"," (unavailable)");
            if(change)MessageBox.Show(T("無法更新啟動捷徑。","无法更新启动快捷方式。","Could not update the startup shortcut."));
        }
    }
    void SetLanguage(int choice,bool save){
        language=choice;
        Text=T("Codex 用量監測","Codex 用量监测","Codex usage monitor");
        plan=data==null?T("同步中","同步中","Syncing"):PlanName(data.payload.rate_limits.plan_type);
        if(tray!=null)tray.Text="Codex · "+ShortPlan(40);
        if(ContextMenuStrip!=null){
            var items=ContextMenuStrip.Items;
            items[0].Text=T("顯示／隱藏","显示／隐藏","Show / hide");
            items[1].Text=T("立即同步額度","立即同步额度","Sync now");
            items[2].Text=T("精簡／完整","精简／完整","Compact / full");
            items[3].Text=T("回到左下角","回到左下角","Move to bottom left");
            items[4].Text=T("保持最上層","保持置顶","Always on top");
            var lang=(ToolStripMenuItem)items[5];
            lang.Text=T("語言 · Language","语言 · Language","Language");
            for(int i=0;i<languages.Length;i++)((ToolStripMenuItem)lang.DropDownItems[i]).Checked=i==language;
            items[8].Text=T("結束監測","退出监测","Exit");
        }
        Invalidate();
        if(save)try{
            Directory.CreateDirectory(Path.GetDirectoryName(pref));
            File.WriteAllText(pref,languages[choice]);
        }catch(Exception){MessageBox.Show(T("無法儲存語言設定","无法保存语言设置","Could not save the language preference."));}
    }
    static long Now {get{return DateTimeOffset.UtcNow.ToUnixTimeSeconds();}}
    static Entry ReadLatest(){
        string home=Environment.GetEnvironmentVariable("CODEX_HOME") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
        var files=new DirectoryInfo(Path.Combine(home,"sessions")).EnumerateFiles("*.jsonl",SearchOption.AllDirectories)
            .OrderByDescending(f=>f.LastWriteTimeUtc).Take(12);
        var json=new JavaScriptSerializer();
        Entry best=null;
        foreach(var f in files){
            if(best!=null && f.LastWriteTimeUtc<best.timestamp.UtcDateTime.AddSeconds(-2)) break;
            try{
                using(var stream=new FileStream(f.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
                    stream.Position=Math.Max(0,stream.Length-1048576);
                    using(var reader=new StreamReader(stream)){
                        foreach(string line in reader.ReadToEnd().Split('\n').Reverse()){
                            if(!line.Contains("\"type\":\"token_count\"") || !line.Contains("\"rate_limits\":{"))continue;
                            Entry e;
                            try{e=json.Deserialize<Entry>(line);}catch(Exception){continue;}
                            if(e==null || e.type!="event_msg" || e.payload==null || e.payload.type!="token_count")continue;
                            var r=e.payload.rate_limits;
                            if(r==null || r.limit_id!="codex" || (r.primary==null && r.secondary==null))continue;
                            if(best==null || e.timestamp>best.timestamp)best=e;
                            break;
                        }
                    }
                }
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
        return best;
    }
    Slot[] rows=new Slot[0];
    string plan="同步中";
    string PlanName(string code){
        if(string.IsNullOrWhiteSpace(code))return T("方案未知","方案未知","Unknown");
        switch(code.ToLowerInvariant()){
            case "prolite":case "pro":return "Pro";
            case "promax":return "Pro Max";
            case "self_serve_business_prolite":case "self_serve_business_usage_based":return "Business";
            default:return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(code.Replace('_',' '));
        }
    }
    string Period(int minutes,bool compact){
        if(minutes==10080)return compact?T("週","周","7d"):T("每週","每周","Weekly");
        if(minutes==1440)return compact?T("日","日","1d"):T("每日","每日","Daily");
        if(minutes<=0)return T("額度","额度","Quota");
        if(minutes%1440==0)return minutes/1440+(compact?"d":T(" 天"," 天"," days"));
        if(minutes%60==0)return minutes/60+(compact?"h":T(" 小時"," 小时",minutes==60?" hour":" hours"));
        return minutes+(compact?"m":T(" 分鐘"," 分钟"," min"));
    }
    void ApplyEntry(Entry entry){
        data=entry;
        var r=data.payload.rate_limits;
        plan=PlanName(r.plan_type);
        rows=new[]{r.primary,r.secondary}.Where(s=>s!=null).OrderBy(s=>s.window_minutes).ToArray();
        int bottom=Bottom;
        if(Height!=PanelHeight()){
            LayoutPanel();Top=Math.Max(Screen.FromControl(this).WorkingArea.Top,bottom-Height);
        }
        if(tray!=null)tray.Text="Codex · "+(plan.Length>40?plan.Substring(0,40):plan);
        Invalidate();
    }
    Slot GetSlot(int i){
        if(i>=rows.Length)return null;
        var s=rows[i];
        return s.used_percent.HasValue && (s.resets_at>Now || (s.openEnded && data.timestamp.ToUnixTimeSeconds()+300>Now))?s:null;
    }
    bool SyncDue(long now){
        if(now-lastTick>15 || now<lastTick || (data!=null && new[]{data.payload.rate_limits.primary,data.payload.rate_limits.secondary}
            .Any(s=>s!=null && s.resets_at>lastTick && s.resets_at<=now)))nextSync=0;
        lastTick=now;
        return now>=nextSync;
    }
    async void RefreshData(){
        if(busy)return;
        busy=true;
        try{
            Entry latest=null;
            try{latest=await Task.Run(()=>ReadLatest());}catch(Exception){}
            if(IsDisposed)return;
            if(latest!=null && (data==null || latest.timestamp>data.timestamp)){
                if(data!=null && data.payload.rate_limits.plan_type!=latest.payload.rate_limits.plan_type){
                    if(!remoteFailed && latest.timestamp.ToUnixTimeSeconds()>lastPlanCheck){
                        lastPlanCheck=latest.timestamp.ToUnixTimeSeconds();
                        nextSync=0;
                    }
                }else{ApplyEntry(latest);online=false;}
            }
            if(Now>=nextSync){
                Entry remote=null;
                try{remote=await Task.Run(()=>Sync());}catch(Exception){}
                if(IsDisposed)return;
                remoteFailed=remote==null;
                if(remote!=null){ApplyEntry(remote);online=true;}
                nextSync=Now+(remoteFailed || Enumerable.Range(0,rows.Length).Any(i=>GetSlot(i)==null) ? 60 : 180);
            }
            failed=data==null || (GetSlot(0)==null && GetSlot(1)==null);
            for(int i=0;i<rows.Length;i++){
                var s=GetSlot(i);
                if(!failed && s!=null && s.Left<=20 && warned[i]!=s.resets_at){
                    warned[i]=s.resets_at;
                    tray.ShowBalloonTip(5000,"Codex "+plan+T(" 額度提醒"," 额度提醒"," quota alert"),Period(s.window_minutes,false)+T("額度剩餘 ","额度剩余 "," · ")+Percent(s)+T("",""," remaining"),ToolTipIcon.Warning);
                }
            }
        }catch(Exception){failed=true;}
        finally{busy=false;Invalidate();}
    }
    static string Percent(Slot s){return s==null?"—":s.Left.ToString("0.#")+"%";}
    string Until(Slot s){
        if(s==null)return T("等待同步","等待同步","Waiting for sync");
        if(s.openEnded)return T("尚無重置時間","暂无重置时间","Reset time unavailable");
        var t=TimeSpan.FromSeconds(Math.Max(0,s.resets_at-Now));
        return T("","","Resets in ")+(t.Days>0?t.Days+T(" 天 "," 天 ","d "):"")+t.ToString(@"hh\:mm\:ss")+T(" 後重置"," 后重置","");
    }
    static Color Ink(string hex){return ColorTranslator.FromHtml("#"+hex);}
    static GraphicsPath Round(float x,float y,float w,float h,float d){
        var path=new GraphicsPath();
        path.AddArc(x,y,d,d,180,90);path.AddArc(x+w-d,y,d,d,270,90);
        path.AddArc(x+w-d,y+h-d,d,d,0,90);path.AddArc(x,y+h-d,d,d,90,90);
        path.CloseFigure();return path;
    }
    int PanelHeight(){return (int)((small?48:149+69*Math.Max(0,rows.Length-1))*scale);}
    void LayoutPanel(){
        ClientSize=new Size((int)(284*scale),PanelHeight());
        using(var path=Round(0,0,Width,Height,26*scale))Region=new Region(path);
    }
    void DockLeft(){
        var area=Screen.PrimaryScreen.WorkingArea;
        Location=new Point(area.Left+(int)(12*scale),area.Bottom-Height-(int)(70*scale));
    }
    void Toggle(){
        int bottom=Bottom;
        small=!small;LayoutPanel();Top=bottom-Height;
        if(Top<Screen.FromControl(this).WorkingArea.Top)DockLeft();
        Invalidate();
    }
    public QuotaGlass(bool test){
        Text="Codex 用量監測";FormBorderStyle=FormBorderStyle.None;
        StartPosition=FormStartPosition.Manual;TopMost=true;ShowInTaskbar=false;
        DoubleBuffered=true;BackColor=Ink("141C29");
        using(var g=CreateGraphics())scale=g.DpiX/96f;
        LayoutPanel();DockLeft();
        if(test)return;
        var menu=new ContextMenuStrip();
        menu.Items.Add("",null,(o,e)=>Visible=!Visible);
        menu.Items.Add("",null,(o,e)=>{nextSync=0;RefreshData();});
        menu.Items.Add("",null,(o,e)=>Toggle());
        menu.Items.Add("",null,(o,e)=>{DockLeft();Show();});
        var pin=new ToolStripMenuItem(){Checked=true,CheckOnClick=true};
        pin.CheckedChanged+=(o,e)=>{pinned=pin.Checked;TopMost=pinned;MaintainPin(true);};menu.Items.Add(pin);
        var languageMenu=new ToolStripMenuItem();
        for(int i=0;i<languages.Length;i++){
            int choice=i;
            languageMenu.DropDownItems.Add(languages[i],null,(o,e)=>SetLanguage(choice,true));
        }
        menu.Items.Add(languageMenu);
        menu.Items.Add(startup);
        menu.Opening+=(o,e)=>UpdateStartup(false);
        startup.Click+=(o,e)=>UpdateStartup(true);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("",null,(o,e)=>Close());
        ContextMenuStrip=menu;
        tray=new NotifyIcon{Text=Text,Icon=SystemIcons.Information,ContextMenuStrip=menu,Visible=true};
        SetLanguage(SavedLanguage(),false);
        tray.MouseClick+=(o,e)=>{if(e.Button==MouseButtons.Left)Visible=!Visible;};
        MouseDown+=(o,e)=>{
            if(e.Button!=MouseButtons.Left)return;
            if(e.Y<44*scale && e.X>=244*scale){Toggle();return;}
            drag=true;origin=e.Location;
        };
        MouseMove+=(o,e)=>{if(drag)Location=new Point(Cursor.Position.X-origin.X,Cursor.Position.Y-origin.Y);};
        MouseUp+=(o,e)=>drag=false;
        int ticks=0;
        lastTick=Now;
        timer.Interval=1000;timer.Tick+=(o,e)=>{
            MaintainPin();Invalidate();
            if(SyncDue(Now) || ++ticks%15==0)RefreshData();
        };
        VisibleChanged+=(o,e)=>MaintainPin(true);
        Deactivate+=(o,e)=>MaintainPin();
        Shown+=(o,e)=>{MaintainPin(true);RefreshData();timer.Start();};
        FormClosed+=(o,e)=>{timer.Dispose();tray.Dispose();};
    }
    static void Label(Graphics g,string str,float x,float y,float size,string color,bool bold=false,bool right=false){
        using(var font=new Font("Microsoft JhengHei UI",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
        using(var brush=new SolidBrush(Ink(color))){
            if(right)x-=g.MeasureString(str,font).Width;
            g.DrawString(str,font,brush,x,y);
        }
    }
    protected override void OnPaint(PaintEventArgs ev){
        var g=ev.Graphics;g.ScaleTransform(scale,scale);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        const string white="F4F7FF",gray="A9BAD0";
        Label(g,small?(plan.Length<=4?"Codex "+plan:ShortPlan(9)):T("Codex  剩餘額度","Codex  剩余额度","Codex · Remaining"),small?10:16,13,small?12:language==2?13:15,white,true);
        if(!small){
            int width=plan.Length<=4?54:88;
            using(var bg=Round(236-width,10,width,26,12))
            using(var fill=new SolidBrush(Ink("243B46")))g.FillPath(fill,bg);
            using(var font=new Font("Microsoft JhengHei UI",12,FontStyle.Bold,GraphicsUnit.Pixel))
            using(var brush=new SolidBrush(Ink("70E9CF")))
            using(var fmt=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,FormatFlags=StringFormatFlags.NoWrap,Trimming=StringTrimming.EllipsisCharacter})
                g.DrawString(plan,font,brush,new RectangleF(236-width,10,width,26),fmt);
        }
        Label(g,small?"+":"−",260,9,20,gray,false,true);
        if(rows.Length==0 && !small)Label(g,failed?T("暫時無法取得額度","暂时无法获取额度","Quota unavailable"):T("正在讀取額度…","正在读取额度…","Loading quota…"),16,61,14,gray);
        for(int i=0;i<rows.Length;i++){
            var s=GetSlot(i);
            int mins=rows[i].window_minutes;
            string color=s==null?gray:s.Left<=20?"FFAD68":mins==10080?"9BB9FF":"55E6BF";
            if(small){Label(g,Period(mins,rows.Length>1)+" "+Percent(s),rows.Length==1?115:88+79*i,15,13,color,true);continue;}
            int y=52+i*69;
            Label(g,Period(mins,false),16,y,14,white,true);
            Label(g,Percent(s),268,y-5,20,color,true,true);
            using(var track=Round(18,y+24,248,7,7))
            using(var brush=new SolidBrush(Ink("303D51"))){
                g.FillPath(brush,track);
                if(s!=null && s.Left>0){
                    float w=(float)(248*s.Left/100);
                    using(var bar=Round(18,y+24,w,7,Math.Min(w,7)))
                    using(var fill=new SolidBrush(Ink(color)))g.FillPath(fill,bar);
                }
            }
            Label(g,Until(s),16,y+35,12,gray);
        }
        if(!small){
            g.TranslateTransform(0,rows.Length<2?-69:0);
            g.DrawLine(Pens.DarkSlateGray,18,183,266,183);
            string status=failed?T("等待重試","等待重试","Retry pending"):data==null?T("同步中…","同步中…","Syncing…"):
                remoteFailed?T("上次紀錄 · 重試中","上次记录 · 重试中","Cached · retrying"):online?T("帳號同步","账号同步","Account sync"):T("本機紀錄","本机记录","Local record");
            Label(g,status,16,192,12,failed||remoteFailed?"FFAD68":gray);
            if(data!=null)Label(g,data.timestamp.LocalDateTime.ToString("MM/dd  HH:mm:ss"),268,192,12,gray,false,true);
        }
    }
    long lastPlanCheck;
    string ShortPlan(int max){return plan.Length<=max?plan:plan.Substring(0,max-1)+"…";}
    void Preview(string path){
        using(var bmp=new Bitmap(Width,Height)){
            DrawToBitmap(bmp,ClientRectangle);bmp.Save(path);
        }
    }
    [STAThread] static int Main(string[] args){
        SetProcessDPIAware();Application.EnableVisualStyles();
        if(args.Contains("--startup-status")){
            using(var app=new QuotaGlass(true)){
                app.UpdateStartup(false);
                return !app.startup.Enabled?2:app.startup.Checked?0:1;
            }
        }
        if(args.Contains("--startup-test")){
            string dir=Path.Combine(Path.GetTempPath(),"QuotaGlass-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string path=Path.Combine(dir,"QuotaGlass.lnk");
            try{
                if(StartupState(path) || !StartupState(path,true) || !StartupState(path))return 12;
                if(StartupState(path,false) || StartupState(path))return 13;
                if(!StartupState(path,true) || !StartupState(path) || StartupState(path,false))return 14;
                return 0;
            }finally{File.Delete(path);Directory.Delete(dir);}
        }
        if(args.Contains("--test") || args.Contains("--live-test")){
            using(var app=new QuotaGlass(true)){
                app.online=args.Contains("--live-test");
                var snapshot=app.online?Sync():ReadLatest();
                if(snapshot==null)return 6;
                app.ApplyEntry(snapshot);
                if(app.GetSlot(0)==null || app.plan=="方案未知")return 2;
                pref=Path.GetTempFileName();
                try{
                    for(int k=0;k<languages.Length;k++){
                        app.SetLanguage(k,true);
                        if(SavedLanguage()!=k)return 11;
                        app.Preview(new[]{"preview.png","preview-cn.png","preview-en.png"}[k]);
                    }
                }finally{File.Delete(pref);}
                app.SetLanguage(0,false);
                long now=Now;
                var r=snapshot.payload.rate_limits;
                r.plan_type="prolite";r.primary=new Slot{window_minutes=10080,used_percent=1,resets_at=now+500};r.secondary=null;
                app.ApplyEntry(snapshot);
                if(app.plan!="Pro" || app.rows.Length!=1 || app.GetSlot(0).Left!=99)return 7;
                r.plan_type="plus";r.secondary=new Slot{window_minutes=300,used_percent=25,resets_at=now+100};
                app.ApplyEntry(snapshot);
                if(app.plan!="Plus" || app.rows.Length!=2 || app.GetSlot(0).Left!=75)return 8;
                app.SetLanguage(2,false);
                if(app.Period(300,false)!="5 hours" || app.Period(10080,false)!="Weekly")return 9;
                app.Toggle();app.Preview("compact-test.png");app.Toggle();
                app.SetLanguage(1,false);
                if(app.Period(300,false)!="5 小时" || app.Period(10080,false)!="每周")return 10;
                app.SetLanguage(0,false);
                app.nextSync=now+180;app.lastTick=now-2;
                app.GetSlot(0).openEnded=false;
                app.GetSlot(0).resets_at=now-1;
                if(!app.SyncDue(now))return 4;
                app.nextSync=now+180;
                if(app.SyncDue(now+1) || !app.SyncDue(now+60))return 5;
                if(app.GetSlot(0)!=null || app.GetSlot(1)==null)return 3;
                app.Toggle();app.Toggle();
            }
            return 0;
        }
        bool first;
        using(var mutex=new System.Threading.Mutex(true,@"Local\QuotaGlassCodex",out first)){
            if(first)Application.Run(new QuotaGlass(false));
        }
        return 0;
    }
}
