// Pure Windows console TUI. No downloads, game calls, screenshots or external UI packages.
using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;

namespace DarnerTui {
public sealed class Input {
    public string Kind="Tick", Text="";
    public int Key, X, Y, Wheel;
    public bool Ctrl, Shift;
    public static Input KeyPress(int key, bool ctrl=false) { return new Input {Kind="Key",Key=key,Ctrl=ctrl}; }
    public static Input Click(int x,int y) { return new Input {Kind="Click",X=x,Y=y}; }
}
public sealed class NativeTerminal : IDisposable {
    [StructLayout(LayoutKind.Sequential)] public struct Coord {public short X,Y;}
    [StructLayout(LayoutKind.Sequential)] public struct Rect {public short Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential)] public struct Info {public Coord Size,Cursor;public ushort Attributes;public Rect Window;public Coord Max;}
    [StructLayout(LayoutKind.Explicit,Size=20)] public struct Record {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(4)] public int Down;
        [FieldOffset(8)] public ushort Repeat;
        [FieldOffset(10)] public ushort VKey;
        [FieldOffset(14)] public char Character;
        [FieldOffset(16)] public uint KeyControl;
        [FieldOffset(4)] public short MouseX;
        [FieldOffset(6)] public short MouseY;
        [FieldOffset(8)] public uint Buttons;
        [FieldOffset(12)] public uint MouseControl;
        [FieldOffset(16)] public uint MouseFlags;
    }
    [DllImport("kernel32.dll",SetLastError=true)] static extern IntPtr GetStdHandle(int n);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetConsoleMode(IntPtr h,out uint mode);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool SetConsoleMode(IntPtr h,uint mode);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetConsoleScreenBufferInfo(IntPtr h,out Info info);
    [DllImport("kernel32.dll",SetLastError=true)] static extern uint WaitForSingleObject(IntPtr h,uint ms);
    [DllImport("kernel32.dll",EntryPoint="ReadConsoleInputW",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool ReadConsoleInput(IntPtr h,[Out] Record[] r,uint n,out uint read);
    [DllImport("kernel32.dll",EntryPoint="WriteConsoleInputW",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool WriteConsoleInput(IntPtr h,Record[] r,uint n,out uint written);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool WriteConsoleW(IntPtr h,string text,uint n,out uint written,IntPtr unused);
    [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr h);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern IntPtr GetClipboardData(uint format);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr h);
    IntPtr hin,hout;uint oldIn,oldOut;bool opened;uint oldButtons;string oldTitle="";string[] previous;
    public int Width=120,Height=36;
    public static string ClipboardText() {
        if(!OpenClipboard(IntPtr.Zero)) return "";
        try {IntPtr h=GetClipboardData(13);if(h==IntPtr.Zero)return "";IntPtr s=GlobalLock(h);if(s==IntPtr.Zero)return "";try{return Marshal.PtrToStringUni(s)??"";}finally{GlobalUnlock(h);}}finally{CloseClipboard();}
    }
    public NativeTerminal() {
        hin=GetStdHandle(-10);hout=GetStdHandle(-11);
        if(!GetConsoleMode(hin,out oldIn)||!GetConsoleMode(hout,out oldOut))throw new InvalidOperationException("交互TUI需要真正的Windows控制台，不能重定向stdin/stdout。");
        // Mouse + resize, no Quick Edit, line editing, echo or VT-input interception.
        uint input=(oldIn & ~(1u|2u|4u|64u|512u))|8u|16u|128u;
        if(!SetConsoleMode(hin,input))throw new InvalidOperationException("无法启用控制台鼠标输入。");
        if(!SetConsoleMode(hout,(oldOut|1u|4u)&~2u)){SetConsoleMode(hin,oldIn);throw new InvalidOperationException("控制台不支持VT颜色，请使用Windows Terminal。");}
        opened=true;try{oldTitle=Console.Title;Console.Title="GTA VI Launcher · Darner";}catch{}
        Write("\x1b[?1049h\x1b[?25l\x1b[2J");RefreshSize();
    }
    public bool RefreshSize() {Info i;if(!GetConsoleScreenBufferInfo(hout,out i))return false;int w=i.Window.Right-i.Window.Left+1,h=i.Window.Bottom-i.Window.Top+1;bool change=w!=Width||h!=Height;Width=Math.Max(1,w);Height=Math.Max(1,h);if(change)previous=null;return change;}
    void Write(string text){uint n;if(!WriteConsoleW(hout,text,(uint)text.Length,out n,IntPtr.Zero))throw new IOException("写入控制台失败。");}
    public void Paint(Canvas c) {
        string[] rows=c.AnsiRows();StringBuilder b=new StringBuilder();
        for(int y=0;y<rows.Length;y++){if(previous==null||y>=previous.Length||rows[y]!=previous[y]){b.Append("\x1b[").Append(y+1).Append(";1H").Append(rows[y]);}}
        if(b.Length>0)Write(b.ToString());previous=rows;
    }
    public Input Poll(int timeout) {
        if(WaitForSingleObject(hin,(uint)timeout)!=0)return new Input();
        Record[] rs=new Record[1];uint n;if(!ReadConsoleInput(hin,rs,1,out n)||n==0)return new Input();Record r=rs[0];
        if(r.Type==1&&r.Down!=0)return new Input {Kind="Key",Key=r.VKey,Text=r.Character=='\0'?"":r.Character.ToString(),Ctrl=(r.KeyControl&12)!=0,Shift=(r.KeyControl&16)!=0};
        if(r.Type==2){Info i;GetConsoleScreenBufferInfo(hout,out i);int x=r.MouseX-i.Window.Left,y=r.MouseY-i.Window.Top;bool down=(r.Buttons&1)!=0,was=(oldButtons&1)!=0;oldButtons=r.Buttons;
            if((r.MouseFlags&4)!=0)return new Input{Kind="Wheel",X=x,Y=y,Wheel=(short)(r.Buttons>>16)>0?-1:1};
            if(r.MouseFlags==0&&down&&!was)return Input.Click(x,y);
            return new Input();
        }
        if(r.Type==4){RefreshSize();return new Input{Kind="Resize"};}
        if(r.Type==16){oldButtons=0;return new Input{Kind="Resize"};}
        return new Input();
    }
    public static string ProbeInput() {
        uint before,after;IntPtr h=GetStdHandle(-10);if(!GetConsoleMode(h,out before))throw new Exception("Probe has no console");
        using(NativeTerminal t=new NativeTerminal()){
            uint mode;GetConsoleMode(h,out mode);if((mode&8)==0||(mode&64)!=0)throw new Exception("Mouse mode/Quick Edit wrong");
            // Queue synthetic events into THIS hidden test process's own console only.
            Record[] rs={new Record{Type=2,MouseX=12,MouseY=8,Buttons=1,MouseFlags=0},new Record{Type=2,MouseX=12,MouseY=8,Buttons=0,MouseFlags=0},new Record{Type=2,MouseX=12,MouseY=8,Buttons=unchecked((uint)(120<<16)),MouseFlags=4},new Record{Type=1,Down=1,Repeat=1,VKey=13,Character='\r'}};
            uint written;if(!WriteConsoleInput(h,rs,(uint)rs.Length,out written)||written!=rs.Length)throw new Exception("Cannot inject console events");
            bool click=false,wheel=false,key=false;DateTime end=DateTime.UtcNow.AddSeconds(3);
            while(DateTime.UtcNow<end){Input e=t.Poll(20);click|=e.Kind=="Click";wheel|=e.Kind=="Wheel";key|=e.Kind=="Key"&&e.Key==13;if(click&&wheel&&key)break;}
            if(!click||!wheel||!key)throw new Exception("Console events did not roundtrip");
            Canvas c=new Canvas(t.Width,t.Height);c.Text(2,2,"Darner 鼠标 / 键盘 / 中文宽度检查",Theme.Text,Theme.Bg,t.Width-4);t.Paint(c);
        }
        if(!GetConsoleMode(h,out after)||after!=before)throw new Exception("Console input mode not restored");
        return "PASS native Win32 mouse click, wheel, Enter, VT output and input-mode restoration; no game or screenshot.";
    }
    public void Dispose() {if(!opened)return;try{Write("\x1b[0m\x1b[?25h\x1b[?1049l");}catch{}SetConsoleMode(hin,oldIn);SetConsoleMode(hout,oldOut);try{Console.Title=oldTitle;}catch{}opened=false;}
}
public static class Theme {
    public const int Bg=0x0D1422,Panel=0x141F33,Alt=0x1B2940,Line=0x30425E,Text=0xE5EDF7,Muted=0x91A3BF,Accent=0x4AD9D1,Green=0x86DEAE,Gold=0xF4C477,Red=0xFF9298,Select=0x20404D;
}
public sealed class Hit {public int X,Y,W,H;public string Id;public bool Contains(int x,int y){return x>=X&&x<X+W&&y>=Y&&y<Y+H;}}
public sealed class Canvas {
    public int W,H;string[,] chars;int[,] fg,bg;bool[,] tail;public List<Hit> Hits=new List<Hit>();public int Clipped;
    public Canvas(int w,int h){W=w;H=h;chars=new string[h,w];fg=new int[h,w];bg=new int[h,w];tail=new bool[h,w];Fill(0,0,w,h,Theme.Bg);}
    public static int CharWidth(int cp){if(cp==0)return 0;UnicodeCategory cat=CharUnicodeInfo.GetUnicodeCategory(Char.ConvertFromUtf32(cp),0);if(cat==UnicodeCategory.NonSpacingMark||cat==UnicodeCategory.EnclosingMark||cat==UnicodeCategory.Format)return 0;return cp>=0x1100&&(cp<=0x115F||cp==0x2329||cp==0x232A||(cp>=0x2E80&&cp<=0xA4CF&&cp!=0x303F)||(cp>=0xAC00&&cp<=0xD7A3)||(cp>=0xF900&&cp<=0xFAFF)||(cp>=0xFE10&&cp<=0xFE19)||(cp>=0xFE30&&cp<=0xFE6F)||(cp>=0xFF00&&cp<=0xFF60)||(cp>=0xFFE0&&cp<=0xFFE6)||(cp>=0x1F300&&cp<=0x1FAFF))?2:1;}
    public static int WidthOf(string text){int w=0;if(text==null)return 0;for(int i=0;i<text.Length;i++){int cp=char.ConvertToUtf32(text,i);if(cp>0xFFFF)i++;w+=CharWidth(cp);}return w;}
    public static string Clip(string text,int width){if(width<=0)return "";text=text??"";if(WidthOf(text)<=width)return text;int limit=Math.Max(0,width-3),n=0;StringBuilder b=new StringBuilder();for(int i=0;i<text.Length;i++){int cp=char.ConvertToUtf32(text,i),w=CharWidth(cp);if(n+w>limit)break;b.Append(char.ConvertFromUtf32(cp));n+=w;if(cp>0xFFFF)i++;}return b.ToString()+new string('.',Math.Min(3,width));}
    public void Fill(int x,int y,int w,int h,int color){for(int j=Math.Max(0,y);j<Math.Min(H,y+h);j++)for(int i=Math.Max(0,x);i<Math.Min(W,x+w);i++){chars[j,i]=" ";fg[j,i]=Theme.Text;bg[j,i]=color;tail[j,i]=false;}}
    public void Text(int x,int y,string text,int color,int back,int max){if(y<0||y>=H||x<0||x>=W)return;string t=Clip(text,Math.Min(max,W-x));int at=x;for(int i=0;i<t.Length;i++){int cp=char.ConvertToUtf32(t,i),wide=CharWidth(cp);if(cp>0xFFFF)i++;if(wide==0){if(at>x)chars[y,at-1]+=char.ConvertFromUtf32(cp);continue;}if(at+wide>W){Clipped++;break;}chars[y,at]=char.ConvertFromUtf32(cp);fg[y,at]=color;bg[y,at]=back;tail[y,at]=false;if(wide==2){chars[y,at+1]="";fg[y,at+1]=color;bg[y,at+1]=back;tail[y,at+1]=true;}at+=wide;}}
    public void Line(int x,int y,int width,int back){Text(x,y,new string('─',Math.Max(0,width)),Theme.Line,back,width);}
    public void Box(int x,int y,int w,int h,string title){if(w<4||h<3)return;Fill(x,y,w,h,Theme.Panel);Text(x,y,"╭"+new string('─',w-2)+"╮",Theme.Line,Theme.Panel,w);Text(x,y+h-1,"╰"+new string('─',w-2)+"╯",Theme.Line,Theme.Panel,w);for(int j=y+1;j<y+h-1;j++){Text(x,j,"│",Theme.Line,Theme.Panel,1);Text(x+w-1,j,"│",Theme.Line,Theme.Panel,1);}if(!string.IsNullOrEmpty(title))Text(x+2,y," "+title+" ",Theme.Muted,Theme.Panel,w-4);}
    public void Region(string id,int x,int y,int w,int h){int a=Math.Max(0,x),b=Math.Max(0,y),ww=Math.Min(W,x+w)-a,hh=Math.Min(H,y+h)-b;if(ww>0&&hh>0)Hits.Add(new Hit{Id=id,X=a,Y=b,W=ww,H=hh});}
    public string HitAt(int x,int y){for(int i=Hits.Count-1;i>=0;i--)if(Hits[i].Contains(x,y))return Hits[i].Id;return "";}
    public void Dim(){for(int y=0;y<H;y++)for(int x=0;x<W;x++){fg[y,x]=0x536176;bg[y,x]=0x0A101B;}}
    public string Plain(){StringBuilder b=new StringBuilder();for(int y=0;y<H;y++){for(int x=0;x<W;x++)if(!tail[y,x])b.Append(chars[y,x]??" ");b.Append('\n');}return b.ToString();}
    static string Rgb(int v,bool back){return "\x1b["+(back?"48":"38")+";2;"+((v>>16)&255)+";"+((v>>8)&255)+";"+(v&255)+"m";}
    public string[] AnsiRows(){string[] rows=new string[H];for(int y=0;y<H;y++){StringBuilder b=new StringBuilder();int f=-1,g=-1;for(int x=0;x<W;x++){if(tail[y,x])continue;if(f!=fg[y,x]){f=fg[y,x];b.Append(Rgb(f,false));}if(g!=bg[y,x]){g=bg[y,x];b.Append(Rgb(g,true));}b.Append(chars[y,x]??" ");}rows[y]=b.ToString();}return rows;}
}
public sealed class Choice {public object Value;public string Label;}
public sealed class Row {
    public string Key="",Label="",Kind="Game",Action="",Help="",Note="",Group="",DefaultLabel="未设置 [默认]";public object DefaultValue;public List<Choice> Choices=new List<Choice>();
}
public sealed class Dialog {
    public string Kind,Title,Text,Buffer="",Prompt="",Target="";public Row Row;public List<Choice> Choices=new List<Choice>();public int Selected,Scroll;public string Error="";
}
public static class Json {
    public static JavaScriptSerializer Serializer(){return new JavaScriptSerializer{MaxJsonLength=4000000,RecursionLimit=80};}
    public static Dictionary<string,object> Parse(string json){return Serializer().Deserialize<Dictionary<string,object>>(json);}
    public static string String(object v){return v==null?"":Convert.ToString(v,CultureInfo.InvariantCulture);}
    public static Dictionary<string,object> Dict(object o){return o as Dictionary<string,object>??new Dictionary<string,object>();}
    public static object Get(Dictionary<string,object>d,string key,object fallback=null){object v;return d.TryGetValue(key,out v)?v:fallback;}
}

public sealed class Engine {
    readonly Dictionary<string,object> model,baseGame,baseLauncher,baseBindings;
    readonly List<Row> options=new List<Row>();
    public Dictionary<string,object> GameChanges=new Dictionary<string,object>(),LauncherChanges=new Dictionary<string,object>(),BindingChanges=new Dictionary<string,object>();
    public readonly string[] PageNames={"启动概览","画面与分辨率","DLSS / 帧生成","光追与光照","纹理 / 显存","手柄与键鼠","按键绑定","界面与统计","高级引擎参数","预编译 / 工具","启动器设置"};
    public int Page,Selected,Scroll,Focus=1;public string Action=null,Notice="";public Dialog Modal;public Canvas Last;int lastW=120,lastH=38;
    public int PendingCount {get{return GameChanges.Count+LauncherChanges.Count+BindingChanges.Count;}}
    public Engine(string json) {
        model=Json.Parse(json);baseGame=Json.Dict(Json.Get(model,"game"));baseLauncher=Json.Dict(Json.Get(model,"launcher"));baseBindings=Json.Dict(Json.Get(model,"bindings"));Notice=Json.String(Json.Get(model,"message"));
        foreach(object raw in (IEnumerable)Json.Get(model,"items",new object[0])){
            Dictionary<string,object> d=Json.Dict(raw);Row r=new Row{Key=Json.String(Json.Get(d,"name")),Label=Json.String(Json.Get(d,"label")),Group=Json.String(Json.Get(d,"group")),DefaultLabel=Json.String(Json.Get(d,"default_label","未设置 [默认]")),DefaultValue=Json.Get(d,"default_value")};
            foreach(object c in (IEnumerable)Json.Get(d,"values",new object[0])){Dictionary<string,object> v=Json.Dict(c);r.Choices.Add(new Choice{Value=Json.Get(v,"value"),Label=Json.String(Json.Get(v,"label"))});}
            string[] hs=((IEnumerable)Json.Get(d,"help",new object[0])).Cast<object>().Select(Json.String).ToArray();r.Help=String.Join("\n",hs.Select((v,i)=>(i==0?"作用：":i==1?"影响：":"建议：")+v));
            if(r.Key=="DARNER_MENU_RES")r.Label="Series X 输出分辨率";
            if(r.Key=="DARNER_MENU_S_RES")r.Label="Series S 内部分辨率";
            r.Note=((bool)Json.Get(d,"live",false)?"游戏F1可实时调整；此处保存供下一次启动使用。":"保存后需要重新启动游戏。")+" [默认] 表示使用本版本默认值；选择该项会移除配置覆盖。";
            options.Add(r);
        }
        Dictionary<string,object> resume=Json.Dict(Json.Get(model,"resume"));Page=Number(Json.Get(resume,"page",0));Selected=Number(Json.Get(resume,"selected",0));Scroll=Number(Json.Get(resume,"scroll",0));Focus=Number(Json.Get(resume,"focus",1));
        GameChanges=Json.Dict(Json.Get(resume,"draftGame"));LauncherChanges=Json.Dict(Json.Get(resume,"draftLauncher"));BindingChanges=Json.Dict(Json.Get(resume,"draftBindings"));Page=Math.Max(0,Math.Min(PageNames.Length-1,Page));
    }
    static int Number(object o){try{return Convert.ToInt32(o,CultureInfo.InvariantCulture);}catch{return 0;}}
    static bool Equal(object a,object b){return a==null?b==null:b!=null&&Json.String(a)==Json.String(b);}
    public object Value(Row r){Dictionary<string,object> edits=r.Kind=="Launcher"?LauncherChanges:r.Kind=="Binding"?BindingChanges:GameChanges;Dictionary<string,object> original=r.Kind=="Launcher"?baseLauncher:r.Kind=="Binding"?baseBindings:baseGame;object v;return edits.TryGetValue(r.Key,out v)?v:Json.Get(original,r.Key);}
    public string Game(string key){Row row=options.FirstOrDefault(r=>r.Key==key)??new Row{Key=key};object value=Value(row);return Json.String(value??row.DefaultValue);}
    public string Launcher(string key){return Json.String(Value(new Row{Key=key,Kind="Launcher"}));}
    public void SetValue(Row row,object value){
        Dictionary<string,object> edits=row.Kind=="Launcher"?LauncherChanges:row.Kind=="Binding"?BindingChanges:GameChanges;Dictionary<string,object> original=row.Kind=="Launcher"?baseLauncher:row.Kind=="Binding"?baseBindings:baseGame;
        if(Equal(value,Json.Get(original,row.Key)))edits.Remove(row.Key);else edits[row.Key]=value;
        if(row.Kind=="Game"&&row.Key!="DARNER_MENU_PRESET"){if(Equal(Json.Get(baseGame,"DARNER_MENU_PRESET"),"custom"))GameChanges.Remove("DARNER_MENU_PRESET");else GameChanges["DARNER_MENU_PRESET"]="custom";}
        Notice="已暂存修改。点击“保存配置”或“保存并启动”写入文件。";
    }
    string Display(Row r){if(r.Kind=="Action")return "打开  >";object v=Value(r);if(v==null)return r.Kind=="Binding"&&r.Key!="Sensitivity"?"未绑定 [默认]":r.DefaultLabel;foreach(Choice c in r.Choices)if(Equal(v,c.Value))return c.Label;string text=Json.String(v);return text.Length==0?"空值（取消）":text;}
    static string FitValue(string text,int width){const string badge=" [默认]";int tail=Canvas.WidthOf(badge);if(text.EndsWith(badge,StringComparison.Ordinal)&&Canvas.WidthOf(text)>width&&width>tail+1)return Canvas.Clip(text.Substring(0,text.Length-badge.Length),width-tail)+badge;return Canvas.Clip(text,width);}
    bool Edited(Row r){return (r.Kind=="Launcher"?LauncherChanges:r.Kind=="Binding"?BindingChanges:GameChanges).ContainsKey(r.Key);}
    static Row Tool(string label,string action,string help){return new Row{Kind="Action",Label=label,Action=action,Help=help};}
    static Row Local(string key,string label,string help,params Choice[] choices){Row r=new Row{Kind="Launcher",Key=key,Label=label,Help=help};r.Choices.AddRange(choices);return r;}
    static Choice C(object v,string label){return new Choice{Value=v,Label=label};}
    bool InPage(Row r,int page){string k=r.Key;
        if(new[]{"DARNER_MENU_PRESET","DARNER_MENU_PAGE","DARNER_MENU_KEY_BINDINGS"}.Contains(k))return false;
        if(r.Group.Length>0){int gp=r.Group=="memory"?4:r.Group=="framegen"?2:r.Group=="stats"?7:r.Group=="advanced"?8:-1;if(gp>=0)return page==gp;}
        if(page==1)return new[]{"DARNER_MENU_CONSOLE","DARNER_MENU_RES","DARNER_MENU_S_RES","DARNER_FULLSCREEN","DARNER_MENU_FPS","DARNER_ADAPTER"}.Contains(k);
        if(page==2)return k.Contains("DLSS")||k.Contains("FRAMEGEN")||k=="DARNER_MENU_FG_TYPE"||k=="DARNER_MOVIE_GATE"||k.Contains("MFG")||k=="DARNER_SHARPEN";
        if(page==3)return new[]{"DARNER_MENU_RT","DARNER_AMBIENT","DARNER_AMBIENT_SPECULAR","DARNER_AMBIENT_AIR","DARNER_SHADOW_LIFT","DARNER_PROBE_NEUTRAL","DARNER_WATER_LIGHT","DARNER_LEAVE_OUT","DARNER_PAINTED_EVERY"}.Contains(k);
        if(page==4)return new[]{"DARNER_TEXTURE_QUALITY","DARNER_VRAM_BUDGET_MB","DARNER_WC_NO_BACK","DARNER_INPLACE_VIEW","DARNER_SOFT_VIEWS","DARNER_TEXTURE_NO_WAIT"}.Contains(k);
        if(page==5)return new[]{"DARNER_MENU_INPUT_PROFILE","DARNER_CONTROLS","DARNER_MOUSE_CAPTURE","DARNER_MNK","DARNER_VEHICLE_AUTO_CENTER","DARNER_KEY_STICK_MENU","DARNER_IME_ENGLISH"}.Contains(k);
        if(page==7)return k.StartsWith("DARNER_PANEL")||new[]{"DARNER_ADVISOR","DARNER_FPS_LINE"}.Contains(k);
        if(page==8)return !Enumerable.Range(1,7).Where(i=>i!=6).Any(i=>InPage(r,i));
        return false;
    }
    public List<Row> Rows(){
        if(Page==0)return new List<Row>{Tool("保存并启动游戏","Launch","先保存本界面的修改，再读取darner-settings.txt启动。\n启动命令只有 play 与游戏EXE；没有画质、光追或输入覆盖参数。"),Tool("快速画质方案","Presets","1440P、4K DLSS、4K DLAA K、DLSS两倍插帧或Series S。\n只暂存方案，不覆盖你的输入设备设置。"),Tool("预编译全部着色器与管线","Precompile","只编译，不进游戏；显式预热全部已知管线并填充启动管线库。\n新管线需要先正常游玩记录，无法提前穷举未知组合。"),Tool("游戏EXE位置","GamePath","输入或粘贴游戏主程序完整路径，保存后记忆。\nCtrl+V粘贴，Ctrl+A全选，Enter确认。"),Tool("使用与限制说明","Help","操作、便携路径、光追与预编译说明。")};
        if(Page==6){
            if(Game("DARNER_MENU_INPUT_PROFILE")=="pc-native")return new List<Row>{Tool("打开 PC 原生键位面板","EditPcBindings","独立编辑 pc-controls.ini。游戏内按 F9。")};
            string[,] defs={{"Sensitivity","鼠标灵敏度"},{"MoveUp","向前"},{"MoveDown","向后"},{"MoveLeft","向左"},{"MoveRight","向右"},{"RT","右扳机 / 开火"},{"LT","左扳机 / 瞄准"},{"A","A 按钮"},{"B","B 按钮"},{"X","X 按钮"},{"Y","Y 按钮"},{"LB","左肩键"},{"RB","右肩键"},{"LS","左摇杆按下"},{"RS","右摇杆按下"},{"Menu","菜单"},{"View","视图"},{"DpadUp","方向上"},{"DpadDown","方向下"},{"DpadLeft","方向左"},{"DpadRight","方向右"}};
            List<Row> rows=new List<Row>();for(int i=0;i<defs.GetLength(0);i++)rows.Add(new Row{Kind="Binding",Key=defs[i,0],Label=defs[i,1],DefaultLabel=defs[i,0]=="Sensitivity"?"0.045 [默认]":"未绑定 [默认]",Help=defs[i,0]=="Sensitivity"?"鼠标映射的灵敏度，必须大于0且不超过10。\n修改写入当前目录bindings.ini。":"修改写入bindings.ini；多个按键以逗号分隔，Delete可解除绑定。\n可用W、Enter、Mouse1、WheelUp等；左Shift=0xA0，左Ctrl=0xA2。\n新版已修复Shift/Ctrl/Alt左右键匹配，也可明确使用左右键码。"});return rows;
        }
        if(Page==9)return new List<Row>{Tool("全部着色器 + 全部已知管线","Precompile","完整离线流程：先shaders，再preload --all。\n可复用缓存；结束后不自动启动游戏。"),Tool("只预编译全部着色器","Shaders","扫描游戏文件中的全部着色器输入。\n不启动游戏，不需要先存在管线记录。"),Tool("只预热全部已知管线","Warm","warm不加--used，预热所有已有管线记录。\n新安装请先进入世界一次再退出，才能补充相应管线。"),Tool("NVIDIA组件 / DLSS设备检查","Components","缺失时下载官方组件，随后进行不含游戏的设备自检。\n不会打开游戏或运行帧生成呈现窗口。"),Tool("检测手柄（8秒）","Pads","检查系统和Darner是否能读到手柄。\n仅为检测，不修改驱动、配对信息或游戏设置。"),Tool("查看便携路径与操作说明","Help","缓存、存档、下载、日志、临时文件都在当前工具文件夹。" )};
        if(Page==10){
            List<Row> rows=new List<Row>();rows.Add(Local("gameExe","游戏主程序位置","可粘贴完整EXE路径；文件必须存在。"));
            Row a=Local("shaderJobs","着色器编译线程","0为自动，按逻辑线程和可用内存选择。\n不影响游戏画质；数值写入launcher-settings.json。",C(0,"自动 [默认]"));
            Row b=Local("pipelineJobs","管线编译进程","0为自动，考虑每个驱动编译进程的内存开销。\n32GB内存不建议盲目开到20进程；自动最多8个。",C(0,"自动（内存优先） [默认]"));
            int cpus=Number(Json.Get(Json.Dict(Json.Get(model,"jobs")),"CPUs",20));for(int i=1;i<=Math.Max(1,cpus);i++){a.Choices.Add(C(i,i+" 线程"));b.Choices.Add(C(i,i+" 进程"));}rows.Add(a);rows.Add(b);
            rows.Add(Local("precompileBeforeLaunch","启动前先增量预编译","开启后先执行独立预编译流程，成功后才启动游戏。\n不用--preload启动参数；每次扫描会增加启动等待。",C(false,"关闭（直接读取现有缓存） [默认]"),C(true,"开启（先编译，再启动）")));
            rows.Add(Tool("便携目录 / 配置优先级","Help","游戏配置与F1共用；不通过命令行覆盖。"));return rows;
        }
        List<Row> pageRows=options.Where(r=>InPage(r,Page)).ToList();
        if(Page==5 && Game("DARNER_MENU_INPUT_PROFILE")=="pc-native")
            pageRows.RemoveAll(r=>new[]{"DARNER_CONTROLS","DARNER_MOUSE_CAPTURE","DARNER_MNK","DARNER_VEHICLE_AUTO_CENTER","DARNER_KEY_STICK_MENU"}.Contains(r.Key));
        if(Page==3)pageRows=pageRows.OrderBy(r=>r.Key=="DARNER_MENU_RT"?0:1).ToList();
        if(Page==4)pageRows=pageRows.OrderBy(r=>r.Key=="DARNER_TEXTURE_QUALITY"?0:r.Key=="DARNER_VRAM_BUDGET_MB"?1:2).ToList();
        if(Page==5)pageRows.Add(Tool("编辑完整按键绑定","Bindings","在独立页面编辑bindings.ini，保持在本工具目录。"));
        if(Page==8)pageRows.Add(Tool("添加自定义原始参数","Raw","只向darner-settings.txt添加DARNER_参数。\n不会转成--set。便携路径与启动指令不允许被覆盖；未知参数由上游决定是否支持。"));
        return pageRows;
    }
    static string[] Wrap(string text,int width){List<string> lines=new List<string>();foreach(string paragraph in (text??"").Split('\n')){StringBuilder b=new StringBuilder();int w=0;for(int i=0;i<paragraph.Length;i++){int cp=char.ConvertToUtf32(paragraph,i),next=Canvas.CharWidth(cp);if(cp>0xFFFF)i++;if(w+next>width&&b.Length>0){lines.Add(b.ToString());b.Length=0;w=0;}b.Append(char.ConvertFromUtf32(cp));w+=next;}lines.Add(b.ToString());}return lines.ToArray();}
    void Button(Canvas c,int x,int y,int w,string label,string id,bool primary){int bg=primary?Theme.Select:Theme.Alt;c.Fill(x,y,w,2,bg);c.Text(x+2,y,label,primary?Theme.Accent:Theme.Text,bg,w-4);c.Region(id,x,y,w,2);}
    public Canvas Render(int width,int height){
        lastW=width;lastH=height;Canvas c=new Canvas(width,height);Last=c;
        if(width<86||height<28){c.Text(2,2,"Darner · 窗口太小",Theme.Accent,Theme.Bg,width-4);c.Text(2,4,"请放大到至少86列×28行，建议120列×38行。",Theme.Text,Theme.Bg,width-4);c.Text(2,6,"Esc退出；调整窗口尺寸后会自动重新布局。",Theme.Muted,Theme.Bg,width-4);return c;}
        c.Text(3,1,"GTA VI LAUNCHER",Theme.Accent,Theme.Bg,24);c.Text(22,1,"中文便携启动器",Theme.Text,Theme.Bg,28);
        string badge=PendingCount>0?"● 待保存 "+PendingCount+" 项":"● 配置已保存";c.Text(width-27,1,badge,PendingCount>0?Theme.Gold:Theme.Green,Theme.Bg,24);
        c.Text(3,2,Json.String(Json.Get(model,"release"))+"  ·  配置文件驱动  ·  鼠标 / 键盘",Theme.Muted,Theme.Bg,width-6);c.Line(2,3,width-4,Theme.Bg);
        int sx=2,sw=23,px=26,pw=width-28;int mainH=height-14,helpY=height-10;
        c.Box(sx,4,sw,height-9,"导航");int step=height>=36?2:1;
        for(int i=0;i<PageNames.Length;i++){int y=6+i*step;if(y>=height-7)break;bool active=i==Page;int back=active?Theme.Select:Theme.Panel;c.Fill(sx+1,y,sw-2,1,back);c.Text(sx+2,y,(active?"› ":"  ")+PageNames[i],active?Theme.Accent:Theme.Muted,back,sw-4);c.Region("nav:"+i,sx+1,y,sw-2,1);}
        c.Text(sx+2,height-7,"工具数据全部在 ./",Theme.Muted,Theme.Panel,sw-4);
        c.Box(px,4,pw,mainH,PageNames[Page]);c.Text(px+2,6,Page==8?"实验参数：先保留默认，逐项对照测试":"点击选项打开选择框  /  左右键直接调整",Page==8?Theme.Gold:Theme.Muted,Theme.Panel,pw-4);
        int start=8;
        if(Page==0){
            string[] summary={"画面  "+Game("DARNER_MENU_CONSOLE")+"  /  "+Resolution()+"  /  DLSS "+(Game("DARNER_MENU_DLSS")==""?"默认":Game("DARNER_MENU_DLSS")),"光追  "+Rt()+"    插帧  "+(Game("DARNER_MENU_FRAMEGEN")=="0"?"关闭":Game("DARNER_MENU_FRAMEGEN")+"x")+"    纹理  "+(Game("DARNER_TEXTURE_QUALITY")==""?"完整":Game("DARNER_TEXTURE_QUALITY")),"游戏  "+Launcher("gameExe")};
            for(int i=0;i<summary.Length;i++)c.Text(px+3,start+i,summary[i],i==2?Theme.Muted:Theme.Text,Theme.Panel,pw-6);c.Line(px+2,start+4,pw-4,Theme.Panel);start+=6;
        }
        List<Row> rows=Rows();Selected=Math.Max(0,Math.Min(Selected,rows.Count-1));int capacity=Math.Max(1,4+mainH-1-start);Scroll=Math.Max(0,Math.Min(Scroll,Math.Max(0,rows.Count-capacity)));if(Selected<Scroll)Scroll=Selected;if(Selected>=Scroll+capacity)Scroll=Selected-capacity+1;
        int labelWidth=Math.Max(20,Math.Min(34,(pw-8)/2));
        for(int at=Scroll;at<rows.Count&&at<Scroll+capacity;at++){
            Row row=rows[at];int y=start+at-Scroll;bool selected=at==Selected&&Focus==1;int bg=selected?Theme.Alt:Theme.Panel;c.Fill(px+1,y,pw-2,1,bg);c.Text(px+2,y,selected?"›":" ",Theme.Accent,bg,2);c.Text(px+4,y,row.Label,selected?Theme.Text:Theme.Muted,bg,labelWidth);
            string value=Display(row);int vcolor=row.Kind=="Action"?Theme.Accent:Edited(row)?Theme.Gold:Theme.Green;
            c.Text(px+labelWidth+5,y,FitValue((Edited(row)?"* ":"")+value,pw-labelWidth-8),vcolor,bg,pw-labelWidth-8);c.Region("row:"+at,px+1,y,pw-2,1);
        }
        if(rows.Count>capacity)c.Text(px+pw-11,4," "+(Selected+1)+"/"+rows.Count+" ",Theme.Muted,Theme.Panel,10);
        c.Box(px,helpY,pw,5,"选项说明");
        string help=rows.Count>0?rows[Selected].Help:"";if(Page==0&&Selected==0)help+="\n当前没有修改缓存、存档或主程序。";
        string[] helpLines=Wrap(help,pw-5);for(int i=0;i<Math.Min(3,helpLines.Length);i++)c.Text(px+2,helpY+1+i,helpLines[i],i==2?Theme.Gold:Theme.Muted,Theme.Panel,pw-4);
        int ty=height-5;
        if(pw<80){Button(c,px,ty,12,"保存","save",false);Button(c,px+13,ty,17,"保存并启动","launch",true);Button(c,px+31,ty,12,"重读","reload",false);Button(c,px+44,ty,10,"退出","exit",false);}
        else{Button(c,px,ty,19,"保存配置","save",false);Button(c,px+20,ty,22,"保存并启动  F5","launch",true);Button(c,px+43,ty,15,"重新读取","reload",false);Button(c,px+59,ty,12,"退出","exit",false);}
        c.Text(3,height-3,Canvas.Clip(Notice,width-6),PendingCount>0?Theme.Gold:Theme.Muted,Theme.Bg,width-6);
        c.Text(3,height-2,"↑↓ 选择   ←→ 调整   Enter 打开   Tab 分区   Ctrl+S 保存   F5 启动   Esc 返回",Theme.Muted,Theme.Bg,width-6);
        c.Text(3,height-1,"鼠标：单击菜单/选项/按钮 · 滚轮浏览  |  配置先写入文件，再启动游戏",Theme.Muted,Theme.Bg,width-6);
        if(Modal!=null)DrawDialog(c);
        return c;
    }
    string Resolution(){string r=Game("DARNER_MENU_RES");return r=="4k"?"3840×2160":r=="1080to1440"?"1080p→1440p":"2560×1440";}
    string Rt(){string r=Game("DARNER_MENU_RT");return r=="hardware"?"硬件":r=="software"?"软件":"关闭";}
    void DrawDialog(Canvas c){
        c.Dim();c.Hits.Clear();int w=Math.Min(82,c.W-10);int visible=Modal.Kind=="Text"?0:Math.Min(11,Modal.Choices.Count);int h=Modal.Kind=="Info"?Math.Min(c.H-6,22):Modal.Kind=="Text"?12:Math.Min(c.H-6,visible+9);int x=(c.W-w)/2,y=(c.H-h)/2;
        c.Box(x,y,w,h,Modal.Title);string[] words=Wrap(Modal.Text,w-6);int maxIntro=Modal.Kind=="Info"?h-5:2;int first=Modal.Kind=="Info"?Math.Max(0,Math.Min(Modal.Scroll,Math.Max(0,words.Length-maxIntro))):0;for(int i=0;i<Math.Min(maxIntro,words.Length-first);i++)c.Text(x+3,y+2+i,words[first+i],Theme.Muted,Theme.Panel,w-6);
        if(Modal.Kind=="Text"){
            c.Fill(x+3,y+5,w-6,2,Theme.Alt);string shown=Modal.Buffer+"_";while(Canvas.WidthOf(shown)>w-8&&shown.Length>1){shown=shown.Substring(Char.IsHighSurrogate(shown[0])?2:1);}c.Text(x+4,y+5,shown,Theme.Text,Theme.Alt,w-8);c.Text(x+3,y+h-3,Modal.Error.Length>0?Modal.Error:"Ctrl+V粘贴 / Ctrl+A全选 / Backspace删除",Modal.Error.Length>0?Theme.Red:Theme.Muted,Theme.Panel,w-6);
            c.Text(x+3,y+h-2,"Enter 确认    Esc 取消",Theme.Accent,Theme.Panel,w-6);return;
        }
        if(Modal.Kind!="Info"){
            int cap=Math.Min(visible,h-8);Modal.Selected=Math.Max(0,Math.Min(Modal.Selected,Modal.Choices.Count-1));if(Modal.Selected<Modal.Scroll)Modal.Scroll=Modal.Selected;if(Modal.Selected>=Modal.Scroll+cap)Modal.Scroll=Modal.Selected-cap+1;
            for(int i=Modal.Scroll;i<Modal.Choices.Count&&i<Modal.Scroll+cap;i++){int yy=y+5+i-Modal.Scroll;bool active=i==Modal.Selected;int bg=active?Theme.Select:Theme.Panel;c.Fill(x+2,yy,w-4,1,bg);c.Text(x+3,yy,FitValue((active?"› ":"  ")+Modal.Choices[i].Label,w-6),active?Theme.Accent:Theme.Text,bg,w-6);c.Region("choice:"+i,x+2,yy,w-4,1);}
        }
        c.Text(x+3,y+h-2,Modal.Kind=="Info"?"↑↓ / 滚轮滚动 · Enter / Esc关闭":"↑↓ / 滚轮选择 · Enter/单击确认 · Esc取消",Theme.Muted,Theme.Panel,w-6);c.Region("modal-close",x+w-7,y,5,1);c.Text(x+w-6,y,"[ X ]",Theme.Muted,Theme.Panel,5);
    }
    public void GoPage(int index){Page=Math.Max(0,Math.Min(PageNames.Length-1,index));Selected=0;Scroll=0;}
    void MoveSelection(int delta){List<Row> rows=Rows();Selected=Math.Max(0,Math.Min(rows.Count-1,Selected+delta));}
    void Cycle(Row row,int delta){if(row.Kind=="Action"||row.Choices.Count==0)return;int at=row.Choices.FindIndex(c=>Equal(c.Value,Value(row)));at=at<0?0:Math.Max(0,Math.Min(row.Choices.Count-1,at+delta));SetValue(row,row.Choices[at].Value);}
    void Info(string title,string text){Modal=new Dialog{Kind="Info",Title=title,Text=text};}
    void TextEdit(Row row,string title,string value,string target="") {textSelected=false;Modal=new Dialog{Kind="Text",Title=title,Text=row.Help,Row=row,Buffer=value??"",Target=target};}
    void Activate(Row row){
        if(row.Kind=="Action"){
            if(row.Action=="Presets"){Modal=new Dialog{Kind="Preset",Title="快速画质方案",Text="只暂存画面设置，不改输入。光追关闭，窗口模式，60帧上限。",Choices=new List<Choice>{C(1,"1440P · DLSS质量 · 无插帧"),C(2,"4K输出 · DLSS质量 · 无插帧"),C(3,"4K · DLAA模型K · 无插帧"),C(4,"1440P · DLSS质量 · 2倍插帧"),C(5,"Series S · 720P内部 · DLSS质量")}};return;}
            if(row.Action=="GamePath"){Row r=Local("gameExe","游戏主程序位置","输入或粘贴现有游戏EXE完整路径。文件留在原位置。\n只修改启动器记忆的位置，不移动游戏文件。");TextEdit(r,"游戏EXE位置",Launcher("gameExe"));return;}
            if(row.Action=="Bindings"){GoPage(6);return;}
            if(row.Action=="Raw"){Row r=new Row{Help="名称必须为DARNER_开头；引擎实验参数自行承担兼容性风险。\n路径与启动指令保护项禁止覆盖。"};TextEdit(r,"自定义参数名称","DARNER_","RawKey");return;}
            if(row.Action=="Help"){Info("Darner · 使用说明","游戏参数保存在 darner-settings.txt，与游戏F1共用。\n启动命令只有 darner.exe play <游戏EXE>，不附加--set/分辨率/光追/插帧参数。\n修改暂存在界面中，点击保存或保存并启动后写入；退出可选择放弃。\n\n全部游戏选项按功能分页。键位写入bindings.ini；编译线程与游戏位置写入launcher-settings.json。\n\n预编译包含全部着色器和全部已知管线。未知管线需要先游玩记录。首次更改光追模式建议增量预热，不要删除缓存。\n\n官方已知限制：4K+硬件光追可能崩溃；新版已修复Shift/Ctrl/Alt绑定，仍可明确使用左右键码。\n\n窗口建议120列×38行。鼠标单击选择，滚轮浏览；Tab切换导航与列表。\n完整说明：当前目录 使用说明.txt。");return;}
            Request(row.Action);return;
        }
        if(row.Choices.Count>0){Modal=new Dialog{Kind="Choice",Title=row.Label,Text=row.Help,Row=row,Choices=new List<Choice>(row.Choices)};int current=row.Choices.FindIndex(c=>Equal(c.Value,Value(row)));Modal.Selected=Math.Max(0,current);if(row.Kind=="Game"&&!Modal.Choices.Any(c=>c.Value==null))Modal.Choices.Add(C(null,row.DefaultLabel));}
        else TextEdit(row,row.Label,Json.String(Value(row)));
    }
    void Request(string action){
        if(action=="Save"){Action="Save";return;}
        if(action=="Exit"){if(PendingCount==0){Action="Exit";return;}Modal=new Dialog{Kind="Exit",Title="还有未保存的修改",Text="选择保存后退出，或放弃本次暂存修改。",Choices=new List<Choice>{C("SaveExit","保存并退出"),C("Exit","放弃修改并退出"),C("Cancel","继续编辑")},Selected=2};return;}
        if(action=="Reload"){if(PendingCount==0){Action="Reload";return;}Modal=new Dialog{Kind="Reload",Title="重新读取配置",Text="这会放弃界面中尚未保存的修改。",Choices=new List<Choice>{C("Reload","放弃修改，重新读取"),C("Cancel","取消")},Selected=1};return;}
        string description=action=="Launch"?"先保存配置文件，再启动游戏。\n请确认游戏位置和画质；4K+硬件光追为已知风险。":action=="Pads"?"保存修改后进行8秒输入设备检测，不启动游戏。":"保存修改后执行独立工具流程。预编译不会自动启动游戏。";
        Modal=new Dialog{Kind="Action",Title=action=="Launch"?"保存并启动游戏":"确认操作",Text=description,Choices=new List<Choice>{C(action,action=="Launch"?"确认，保存并启动":"确认，保存并执行"),C("Cancel","取消")}};
    }
    public void ApplyPreset(int n){
        Dictionary<string,object> set=new Dictionary<string,object>{{"DARNER_MENU_PRESET","custom"},{"DARNER_MENU_CONSOLE","series-x"},{"DARNER_MENU_RES","1440"},{"DARNER_MENU_S_RES","720"},{"DARNER_MENU_DLSS","quality"},{"DARNER_MENU_FRAMEGEN","0"},{"DARNER_MENU_FG_TYPE","dlss"},{"DARNER_MENU_RT","off"},{"DARNER_TEXTURE_QUALITY","high"},{"DARNER_FULLSCREEN",""},{"DARNER_DLSS_PRESET",""},{"DARNER_MENU_FPS","60"}};
        if(n==2||n==3)set["DARNER_MENU_RES"]="4k";if(n==3){set["DARNER_MENU_DLSS"]="dlaa";set["DARNER_DLSS_PRESET"]="k";}if(n==4)set["DARNER_MENU_FRAMEGEN"]="2";if(n==5){set["DARNER_MENU_CONSOLE"]="series-s";set["DARNER_TEXTURE_QUALITY"]="medium";}
        foreach(KeyValuePair<string,object> pair in set)SetValue(new Row{Key=pair.Key},pair.Value);Notice="画质方案已暂存；控制设置保持不变。请保存后启动。";
    }
    void AcceptDialog(){
        Dialog d=Modal;
        if(d.Kind=="Info"){Modal=null;return;}
        if(d.Kind=="Text"){
            string value=d.Buffer.Trim();
            if(d.Target=="RawKey"){
                if(!System.Text.RegularExpressions.Regex.IsMatch(value,"^DARNER_[A-Z0-9_]+$")){d.Error="名称格式无效。";return;}
                string[] deny={"DARNER_HOME","DARNER_CACHE_DIR","DARNER_DATA_DIR","DARNER_CONFIG","DARNER_GAME_DIR","DARNER_MENU_FILE","DARNER_MENU_PLAY","DARNER_MENU_ARGS","DARNER_LOG_FILE","DARNER_STREAMLINE_DIR","DARNER_FIDELITYFX_DIR","DARNER_MNK_BINDINGS"};
                if(deny.Contains(value)){d.Error="此项由便携路径保护，不允许覆盖。";return;}
                TextEdit(new Row{Key=value,Label=value,Help="输入原始值；空字符串表示显式取消，不等同删除。\n保存到darner-settings.txt，不使用命令行参数。"},"自定义参数值",Game(value));return;
            }
            if(d.Row.Kind=="Launcher"&&d.Row.Key=="gameExe"){
                value=value.Trim('"');if(!Path.IsPathRooted(value)||!File.Exists(value)||!value.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)){d.Error="请输入现有EXE的完整路径。";return;}
            }
            if(d.Row.Kind=="Binding"&&d.Row.Key=="Sensitivity"){double n;if(!Double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out n)||n<=0||n>10){d.Error="灵敏度需大于0且不超过10。";return;}}
            if(d.Row.Kind=="Binding"&&d.Row.Key!="Sensitivity"){
                string[] names={"MOUSE1","MOUSE2","MOUSE3","MOUSE4","MOUSE5","WHEELUP","WHEELDOWN","BACKSPACE","TAB","ENTER","SHIFT","CTRL","ALT","ESC","SPACE","LEFT","UP","RIGHT","DOWN"};
                foreach(string part in value.Split(',')){string k=part.Trim().ToUpperInvariant();int vk;bool valid=k.Length==1&&((k[0]>='A'&&k[0]<='Z')||(k[0]>='0'&&k[0]<='9'))||names.Contains(k)||(k.StartsWith("0X")&&Int32.TryParse(k.Substring(2),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out vk)&&vk>0&&vk<255);if(!valid){d.Error="按键名无效；用明确键名/0x键码，多个以逗号分隔。";return;}}
            }
            SetValue(d.Row,value);Modal=null;return;
        }
        if(d.Choices.Count==0){Modal=null;return;}object selected=d.Choices[d.Selected].Value;
        if(d.Kind=="Choice"){SetValue(d.Row,selected);Modal=null;return;}
        if(d.Kind=="Preset"){ApplyPreset(Number(selected));Modal=null;return;}
        string chosen=Json.String(selected);Modal=null;if(chosen=="Cancel")return;
        if(d.Kind=="Reload"||d.Kind=="Exit"&&chosen=="Exit"){GameChanges.Clear();LauncherChanges.Clear();BindingChanges.Clear();}
        Action=chosen;
    }
    bool textSelected;
    void HandleDialog(Input e){
        if(e.Kind=="Click"){string hit=Last.HitAt(e.X,e.Y);if(hit=="modal-close"){Modal=null;return;}if(hit.StartsWith("choice:")){Modal.Selected=Int32.Parse(hit.Substring(7),CultureInfo.InvariantCulture);AcceptDialog();}return;}
        if(e.Kind=="Wheel"&&Modal.Kind=="Info"){Modal.Scroll=Math.Max(0,Modal.Scroll+e.Wheel*2);return;}
        if(e.Kind=="Wheel"&&Modal.Kind!="Text"){Modal.Selected=Math.Max(0,Math.Min(Modal.Choices.Count-1,Modal.Selected+e.Wheel));return;}
        if(e.Kind!="Key")return;
        if(e.Key==27){Modal=null;textSelected=false;return;}
        if(e.Key==13){AcceptDialog();textSelected=false;return;}
        if(Modal.Kind=="Text"){
            if(e.Ctrl&&e.Key==65){textSelected=true;return;}
            string insert=e.Ctrl&&e.Key==86?NativeTerminal.ClipboardText():e.Ctrl?"":e.Text;
            if(e.Key==8||e.Key==46){if(textSelected){Modal.Buffer="";textSelected=false;}else if(Modal.Buffer.Length>0){int n=char.IsLowSurrogate(Modal.Buffer[Modal.Buffer.Length-1])?2:1;Modal.Buffer=Modal.Buffer.Substring(0,Math.Max(0,Modal.Buffer.Length-n));}return;}
            if(!String.IsNullOrEmpty(insert)){insert=new string(insert.Where(c=>!Char.IsControl(c)).ToArray());if(textSelected){Modal.Buffer="";textSelected=false;}if(Modal.Buffer.Length+insert.Length<=2048)Modal.Buffer+=insert;Modal.Error="";}return;
        }
        int delta=e.Key==38?-1:e.Key==40?1:e.Key==33?-8:e.Key==34?8:0;if(delta!=0){if(Modal.Kind=="Info")Modal.Scroll=Math.Max(0,Modal.Scroll+delta);else Modal.Selected=Math.Max(0,Math.Min(Modal.Choices.Count-1,Modal.Selected+delta));}
    }
    public void Handle(Input e){
        if(Action!=null)return;if(Modal!=null){HandleDialog(e);return;}
        if(lastW<86||lastH<28){if(e.Kind=="Key"&&e.Key==27)Request("Exit");return;}
        if(e.Kind=="Click"){
            string id=Last.HitAt(e.X,e.Y);
            if(id.StartsWith("nav:")){GoPage(Int32.Parse(id.Substring(4),CultureInfo.InvariantCulture));Focus=1;return;}
            if(id.StartsWith("row:")){Selected=Int32.Parse(id.Substring(4),CultureInfo.InvariantCulture);Focus=1;Activate(Rows()[Selected]);return;}
            if(id=="save")Request("Save");if(id=="launch")Request("Launch");if(id=="reload")Request("Reload");if(id=="exit")Request("Exit");return;
        }
        if(e.Kind=="Wheel"){if(e.X<25){GoPage(Page+e.Wheel);}else{MoveSelection(e.Wheel*3);}return;}
        if(e.Kind!="Key")return;
        if(e.Ctrl&&e.Key==83){Request("Save");return;}if(e.Ctrl&&e.Key==67){Request("Exit");return;}
        if(e.Key==116){Request("Launch");return;}if(e.Key==112){Activate(Tool("帮助","Help",""));return;}
        if(e.Key==27){if(Focus==1){Focus=0;return;}Request("Exit");return;}
        if(e.Key==9){Focus=1-Focus;return;}
        if(Focus==0){if(e.Key==38)GoPage(Page-1);if(e.Key==40)GoPage(Page+1);if(e.Key==13||e.Key==39)Focus=1;return;}
        if(e.Key==38)MoveSelection(-1);if(e.Key==40)MoveSelection(1);if(e.Key==33)MoveSelection(-8);if(e.Key==34)MoveSelection(8);
        List<Row> rows=Rows();if(rows.Count==0)return;Selected=Math.Max(0,Math.Min(rows.Count-1,Selected));Row row=rows[Selected];
        if(e.Key==37||e.Key==39)Cycle(row,e.Key==37?-1:1);if(e.Key==13)Activate(row);if(e.Key==46&&(row.Kind=="Game"||row.Kind=="Binding"&&row.Key!="Sensitivity"))SetValue(row,null);
    }
    public int optionsCountForTest(){return options.Count(r=>!new[]{"DARNER_MENU_PRESET","DARNER_MENU_PAGE","DARNER_MENU_KEY_BINDINGS"}.Contains(r.Key));}
    public string Result(){Dictionary<string,object> resume=new Dictionary<string,object>{{"page",Page},{"selected",Selected},{"scroll",Scroll},{"focus",Focus}};return Json.Serializer().Serialize(new Dictionary<string,object>{{"action",Action??"Exit"},{"gameChanges",GameChanges},{"launcherChanges",LauncherChanges},{"bindingChanges",BindingChanges},{"resume",resume}});}
}
public static class App {
    public static string Run(string model){Engine e=new Engine(model);using(NativeTerminal t=new NativeTerminal()){bool dirty=true;while(e.Action==null){if(t.RefreshSize())dirty=true;if(dirty){t.Paint(e.Render(t.Width,t.Height));dirty=false;}Input input=t.Poll(100);if(input.Kind!="Tick"){e.Handle(input);dirty=true;}}}return e.Result();}
    static void Check(bool good,string name,ref int n){if(!good)throw new Exception("TUI SELFTEST FAILED: "+name);n++;}
    public static string SelfTest(string model){
        int n=0;Engine e=new Engine(model);Canvas c=e.Render(120,38);Check(Canvas.WidthOf("中文A")==5,"CJK width",ref n);Check(c.Clipped==0,"no clipped glyphs",ref n);Check(c.Hits.All(h=>h.X>=0&&h.Y>=0&&h.X+h.W<=120&&h.Y+h.H<=38),"hit regions in frame",ref n);
        Check(c.Plain().Split('\n').Where(x=>x.Length>0).All(x=>Canvas.WidthOf(x)==120),"plain rows have exact display width",ref n);
        Hit nav=c.Hits.First(h=>h.Id=="nav:3");e.Handle(Input.Click(nav.X,nav.Y));Check(e.Page==3,"mouse navigation to RT page",ref n);c=e.Render(120,38);Hit row=c.Hits.First(h=>h.Id=="row:0");e.Handle(Input.Click(row.X+3,row.Y));Check(e.Modal!=null&&e.Modal.Row.Key=="DARNER_MENU_RT","mouse opens RT picker",ref n);
        c=e.Render(120,38);string targetRt=e.Game("DARNER_MENU_RT")=="hardware"?"software":"hardware";int hw=e.Modal.Choices.FindIndex(v=>Json.String(v.Value)==targetRt);Hit item=c.Hits.First(h=>h.Id=="choice:"+hw);e.Handle(Input.Click(item.X+3,item.Y));Check(e.Game("DARNER_MENU_RT")==targetRt&&e.GameChanges.Count>0,"mouse stages changed RT mode",ref n);Check(e.Action==null,"mouse does not write or launch",ref n);
        e.Render(120,38);e.Handle(Input.KeyPress(83,true));Check(e.Action=="Save","Ctrl+S returns save action",ref n);Dictionary<string,object> result=Json.Parse(e.Result());Check(Json.Dict(result["gameChanges"]).ContainsKey("DARNER_MENU_RT"),"file change payload",ref n);
        foreach(int width in new[]{86,100,120,150})foreach(int height in new[]{28,32,38,45}){Engine probe=new Engine(model);for(int page=0;page<probe.PageNames.Length;page++){probe.GoPage(page);Canvas f=probe.Render(width,height);Check(f.Clipped==0,"layout "+width+"x"+height+" page "+page,ref n);Check(f.Hits.All(h=>h.W>0&&h.H>0&&h.X+h.W<=width&&h.Y+h.H<=height),"regions "+page,ref n);Check(f.Hits.Any(h=>h.Id=="exit"&&h.W>=10)&&f.Hits.Any(h=>h.Id=="launch"&&h.W>=17),"compact toolbar "+page,ref n);}}
        Engine back=new Engine(model);string control=back.Game("DARNER_CONTROLS"),mnk=back.Game("DARNER_MNK");back.ApplyPreset(3);Check(back.Game("DARNER_MENU_RES")=="4k"&&back.Game("DARNER_MENU_DLSS")=="dlaa"&&back.Game("DARNER_DLSS_PRESET")=="k","4K preset",ref n);Check(back.Game("DARNER_CONTROLS")==control&&back.Game("DARNER_MNK")==mnk,"presets preserve input",ref n);
        Engine binding=new Engine(model);binding.GoPage(5);Row profile=binding.Rows().Single(r=>r.Key=="DARNER_MENU_INPUT_PROFILE");binding.SetValue(profile,"pc-native");Check(binding.Rows().All(r=>r.Key!="DARNER_CONTROLS"),"PC profile owns input separately",ref n);binding.GoPage(6);Check(binding.Rows().Single().Action=="EditPcBindings","PC profile opens its own panel",ref n);binding.SetValue(profile,"darner");Check(binding.Rows().Any(r=>r.Key=="Sensitivity")&&binding.Rows().Any(r=>r.Key=="RT"),"bindings page",ref n);binding.SetValue(binding.Rows()[0],"0.2");Check(binding.BindingChanges.ContainsKey("Sensitivity"),"binding changes separated",ref n);
        Engine config=new Engine(model);config.GoPage(10);Check(config.Rows().All(r=>r.Key!="framegenReady"),"no CLI-only readiness option",ref n);Check(config.Rows().Any(r=>r.Key=="precompileBeforeLaunch"),"offline precompile startup option",ref n);
        Engine coverage=new Engine(model);coverage.GoPage(5);coverage.SetValue(coverage.Rows().Single(r=>r.Key=="DARNER_MENU_INPUT_PROFILE"),"darner");HashSet<string> keys=new HashSet<string>();int gameRows=0;for(int page=0;page<coverage.PageNames.Length;page++){coverage.GoPage(page);foreach(Row r in coverage.Rows().Where(r=>r.Kind=="Game")){gameRows++;Check(keys.Add(r.Key),"one settings page per key "+r.Key,ref n);}}Check(gameRows==coverage.optionsCountForTest(),"all native F1 settings covered",ref n);
        return "PASS TUI: "+n+" assertions (CJK layout, mouse hit-testing, staged file changes, keyboard, 16 window sizes). No game launched.";
    }
    public static string ExportLayout(string model,int width,int height,int page){Engine e=new Engine(model);e.GoPage(page);return e.Render(width,height).Plain();}
    public static string NativeProbe(){return NativeTerminal.ProbeInput();}
}
}
