using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Drawing;
using System.Diagnostics;
using System.Collections.Generic;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using System.Runtime.InteropServices;
using System.Net;
using System.Security.Cryptography;
using D=System.Collections.Generic.Dictionary<string,object>;

partial class Manager:Form {
 static string home=AppDomain.CurrentDomain.BaseDirectory, root=Path.GetFullPath(Path.Combine(home,"..")), dir=home+"data\\", profiles=dir+"profiles\\", models=root+"\\Basalt\\models\\", original=root+"\\Basalt\\configs\\qwen4-13g-direct.json", gateway=dir+"gateway.json", settings=dir+"settings.json";
 static JavaScriptSerializer js=new JavaScriptSerializer{MaxJsonLength=16*1024*1024};
 static Color green=Color.FromArgb(118,185,0), panel=Color.FromArgb(23,23,23);
 FlowLayoutPanel nav=new FlowLayoutPanel(), body=new FlowLayoutPanel();
 Label summary=new Label(),state=new Label();
 NotifyIcon tray=new NotifyIcon();
 Timer timer=new Timer();
 D pref;
 string page="",active="",gpu="等待采样",api="未检测",last="",io="等待采样";
 bool exiting,busy,checking;
 ulong cpuIdle,cpuKernel,cpuUser;
 double cpu;
 string[] pages={"运行概览","模型管理","运行参数","配置管理","API 与局域网","提示词库","知识库","硬件与磁盘","资源保护","使用统计","运行日志","系统设置"};
 [StructLayout(LayoutKind.Sequential)] class Mem { public uint size=64,load; public ulong total,free,a,b,c,d,e; }
 [DllImport("kernel32.dll")]static extern bool GlobalMemoryStatusEx([In,Out] Mem m);
 [DllImport("kernel32.dll")]static extern bool GetSystemTimes(out ulong idle,out ulong kernel,out ulong user);
 enum FrameAttribute { DarkMode=20, Corners=33, Border=34, Caption=35, Text=36 }
 [DllImport("dwmapi.dll")]
 static extern int DwmSetWindowAttribute(IntPtr window,FrameAttribute attribute,ref int value,int size);
 [DllImport("dwmapi.dll")]
 static extern int DwmGetWindowAttribute(IntPtr window,FrameAttribute attribute,out int value,int size);
 const int FrameCaption=0x131313, FrameBorder=0x303030, FrameText=0xEDEDED;
 void SetFrame(FrameAttribute attribute,int value){
  DwmSetWindowAttribute(Handle,attribute,ref value,sizeof(int));
 }
 protected override void OnHandleCreated(EventArgs e){
  base.OnHandleCreated(e);
  SetFrame(FrameAttribute.DarkMode,1);
  SetFrame(FrameAttribute.Caption,FrameCaption);
  SetFrame(FrameAttribute.Border,FrameBorder);
  SetFrame(FrameAttribute.Text,FrameText);
  SetFrame(FrameAttribute.Corners,2); // DWMWCP_ROUND
 }
 static D ParseConfig(string text){return (D)new JavaScriptSerializer{MaxJsonLength=js.MaxJsonLength}.DeserializeObject(text);}
 static D ReadConfig(string p){return ParseConfig(File.ReadAllText(p));}
 static string Pretty(object o){
  string s=js.Serialize(o);var b=new StringBuilder();int n=0;bool q=false,esc=false;
  foreach(char x in s){
   if(q){b.Append(x);if(esc)esc=false;else if(x=='\\')esc=true;else if(x=='"')q=false;continue;}
   if(x=='"')q=true;
   if(x=='}'||x==']'){n--;b.AppendLine().Append(' ',n*2);}
   b.Append(x);if(x==':')b.Append(' ');
   if(x=='{'||x=='[')n++;
   if(x=='{'||x=='['||x==',')b.AppendLine().Append(' ',n*2);
  }return b.ToString();
 }
 static void Save(string p,object o){
  string t=p+"."+Guid.NewGuid().ToString("N")+".new";
  File.WriteAllText(t,Pretty(o),new UTF8Encoding(false));
  try {
   if(File.Exists(p)){
    string backup=t+".bak";
    try {File.Copy(p,backup);ReplaceFile(backup,p+".bak");}
    finally {if(File.Exists(backup))File.Delete(backup);}
   }
   ReplaceFile(t,p);
  } finally { if(File.Exists(t))File.Delete(t); }
 }
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
 static extern bool MoveFileEx(string source,string target,int flags);
 static void ReplaceFile(string source,string target){
  if(!MoveFileEx(source,target,1|8))
   throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
 }
 static string Key(){byte[] b=new byte[24];using(var rng=RandomNumberGenerator.Create())rng.GetBytes(b);return BitConverter.ToString(b).Replace("-","");}
 static D Model(D d){return (D)((object[])d["models"])[0];}
 static string Q(string s){return "\""+s+"\"";}
 static string Profile(string name){return profiles+name+".json";}
 static string TextOf(D d,string k){return d.ContainsKey(k)?Convert.ToString(d[k]):"";}
 static void Init(){
  Directory.CreateDirectory(profiles);
  if(!File.Exists(original))throw new Exception("找不到 Basalt 原始配置，请将 Manager 放在 LocalAI 目录中。");
  foreach(string f in Directory.GetFiles(models,"*.basalt")){
   string name=Path.GetFileNameWithoutExtension(f);
   if(File.Exists(Profile(name)))continue;
   string source=name.IndexOf("abliterated",StringComparison.OrdinalIgnoreCase)>=0
    ? Path.Combine(Path.GetDirectoryName(original),"qwen4-13g-direct-abliterated.json") : original;
   D cfg=ReadConfig(source);
   Model(cfg)["model"]=Path.Combine("Basalt","models",Path.GetFileName(f));
   var options=(D)cfg["engine"];
   foreach(string key in new[]{"expert-profile","expert-profile-save"}){
    string value=TextOf(options,key);
    if(Path.IsPathRooted(value)&&value.Replace('/','\\').StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase))
     options[key]=value.Substring(root.Length+1);
   }
   Save(Profile(name),cfg);
  }
  if(!File.Exists(settings))Save(settings,new {profile=Path.GetFileNameWithoutExtension((string)Model(ReadConfig(original))["model"]),interval=10,close="托盘",start="仅打开管理器",@switch="等待空闲",switchRollback=true,startChat=true,startGateway=false,startLegacy=false});
  if(!File.Exists(ControlFile))Save(ControlFile,new {key=Key(),remote=new {enabled=false,address="",port=18090,network="",key=Key(),certificate="",privateKey=""}});
  if(!File.Exists(gateway))Save(gateway,new {lan=false,variables=new {username="本地用户"},libraries=new D(),prompts=new Dictionary<string,string>{{"通用@1","请使用中文回答。今天是 {{date}}。"},{"编程@1","优先说明约束和可验证的结果。"}},global=new[]{"通用@1"},routes=new[]{Route("默认",""),Route("编程","/coding")}});
 }
 static object Route(string name,string prefix){return new {name=name,prefix=prefix,key=Key(),port=18089,upstreamPort=18080,enabled=true,lan=false,policy="before",modules=prefix==""?new string[0]:new[]{"编程@1"},library="",maxChars=3000,defaults=new {temperature=0.7},clientOverrides=true,rpm=0,dailyTokens=0,maxOutput=0,logBody=false};}
 [STAThread]static int Main(string[] args){
  if(args.Length==2&&args[0]=="--self-test")return SelfTest(args[1]);
  if(args.Length>1&&args[0]=="--measure")return Measure(args);
  bool first;using(var mutex=new System.Threading.Mutex(true,@"Local\LocalAIStudio.Portable",out first)){
   if(!first){MessageBox.Show("管理器已打开，请查看系统托盘。");return 0;}
   Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
   Application.ThreadException+=(s,e)=>MessageBox.Show(e.Exception.Message);
   try{UseData(dir);Init();Application.Run(new Manager());}catch(Exception ex){MessageBox.Show(ex.Message,"LocalAI Studio");return 1;}
  }return 0;
 }
 Manager(){
  Text="LocalAI Studio";ShowIcon=false;BackColor=Color.Black;ForeColor=Color.White;Font=new Font("Microsoft YaHei UI",10);Size=new Size(1090,760);MinimumSize=new Size(840,600);StartPosition=FormStartPosition.CenterScreen;
  pref=ReadConfig(settings);active=TextOf(pref,"profile");
  nav.Dock=DockStyle.Left;nav.Width=185;nav.Padding=new Padding(10,18,0,0);nav.BackColor=Color.FromArgb(13,13,13);
  body.Dock=DockStyle.Fill;foreach(var f in new[]{body,nav}){f.FlowDirection=FlowDirection.TopDown;f.WrapContents=false;f.AutoScroll=true;}
  body.Padding=new Padding(21,16,0,18);Controls.Add(body);Controls.Add(nav);
  nav.Controls.Add(new Label{Text="◩  LOCAL AI",ForeColor=green,Font=new Font(Font.FontFamily,15,FontStyle.Bold),Width=165,Height=58});
  foreach(string item in pages){string p=item;var b=Btn(p,()=>Go(p));b.Width=153;b.Height=39;b.TextAlign=ContentAlignment.MiddleLeft;nav.Controls.Add(b);}
  state.Dock=DockStyle.Bottom;state.Height=35;state.BackColor=panel;state.TextAlign=ContentAlignment.MiddleLeft;Controls.Add(state);
  Icon=System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);tray.Icon=Icon;tray.Text=Text;tray.Visible=true;tray.DoubleClick+=(s,e)=>Restore();
  var menu=new ContextMenuStrip();menu.Items.Add("打开管理器",null,(s,e)=>Restore());menu.Items.Add("启动所选配置",null,(s,e)=>Start(false));menu.Items.Add("停止模型",null,(s,e)=>Stop());menu.Items.Add("退出并保留服务",null,(s,e)=>{exiting=true;Close();});tray.ContextMenuStrip=menu;
  FormClosing+=(s,e)=>{if(!exiting&&e.CloseReason==CloseReason.UserClosing){
   string mode=TextOf(pref,"close");if(mode=="托盘"){e.Cancel=true;HideToTray();return;}
   if(mode=="停止并退出"){e.Cancel=true;ExitAfterStop();return;}
  }tray.Dispose();timer.Stop();if(trayCompact!=null)trayCompact.Dispose();};
  timer.Interval=Math.Max(3,Convert.ToInt32(pref["interval"]))*1000;timer.Tick+=(s,e)=>Sample();timer.Start();
  Shown+=(s,e)=>{if(page=="")Go(pages[0]);Sample();if(TextOf(pref,"start")=="启动模型")Start(false);else if(TextOf(pref,"start")=="启动后台")Control("configure",new D());};
 }
 void Restore(){if(trayCompact!=null)trayCompact.Stop();Show();WindowState=FormWindowState.Normal;Activate();SetInterval();Sample();}
 bool Ask(string s){return MessageBox.Show(s,Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes;}
 Button Btn(string t,Action a){var b=new Button{Text=t,FlatStyle=FlatStyle.Flat,BackColor=panel,ForeColor=Color.White,Height=38,AutoSize=true,Padding=new Padding(9,2,9,2),Cursor=Cursors.Hand};b.FlatAppearance.BorderSize=0;b.Click+=(s,e)=>{try{a();}catch(Exception ex){MessageBox.Show(ex.Message,Text);}};return b;}
 int W{get{return Math.Max(525,body.ClientSize.Width-65);}}
 Label L(string t,int h=35){var l=new Label{Text=t,Width=W,Height=h,ForeColor=Color.Gainsboro,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};body.Controls.Add(l);return l;}
 void Row(params Control[] items){var f=new FlowLayoutPanel{AutoSize=true,MaximumSize=new Size(W,0),Margin=new Padding(0,4,0,8)};f.Controls.AddRange(items);body.Controls.Add(f);}
 TextBox Box(string t,int height=32){return new TextBox{Text=t,Width=height>35?W:310,Height=height,Multiline=height>35,AcceptsReturn=true,ScrollBars=height>35?ScrollBars.Vertical:ScrollBars.None,BackColor=panel,ForeColor=Color.White,BorderStyle=BorderStyle.FixedSingle,Font=new Font("Microsoft YaHei UI",10)};}
 ComboBox Pick(string[] items,string value){var c=new ComboBox{Width=260,DropDownStyle=ComboBoxStyle.DropDownList,BackColor=panel,ForeColor=Color.White,FlatStyle=FlatStyle.Flat};c.Items.AddRange(items);if(items.Length>0)c.SelectedIndex=Math.Max(0,Array.IndexOf(items,value));return c;}
 void Go(string p,string mode="基础"){
  page=p;body.SuspendLayout();try{
   foreach(Control c in body.Controls.Cast<Control>().ToArray())c.Dispose();
   foreach(Button b in nav.Controls.OfType<Button>()){b.BackColor=b.Text==p?green:nav.BackColor;b.ForeColor=b.Text==p?Color.Black:Color.Gainsboro;}
   var title=L(p,53);title.Font=new Font(Font.FontFamily,19,FontStyle.Bold);title.ForeColor=Color.White;
   if(p==pages[0]||p==pages[7]){
    L("所选配置    /    "+active);
    summary=L("",170);summary.BackColor=panel;summary.Padding=new Padding(14);RefreshStatus();
    if(p==pages[0]){
     Row(Btn("启动服务",()=>Start(false)),Btn("切换 / 重启",()=>Start(true)),Btn("停止服务",Stop),Btn("选择模型",()=>Go(pages[1])));
     Row(Btn("启动 ChatboxLite",()=>Control("chatbox",new {enabled=true})),Btn("打开 ChatboxLite",()=>Process.Start("http://127.0.0.1:18081/")),Btn("停止 ChatboxLite",()=>Control("chatbox",new {enabled=false})));
     L("后台服务独立于管理器窗口。启动、关闭和切换策略可在系统设置中修改。",48);
     Row(Btn("启动分类网关",RunGateway),Btn("停止分类网关",StopGateway),Btn("查看日志",()=>Go(pages[10])));
    }else{
     L("物理磁盘读写速率从两次采样的字节差计算。",45);
     foreach(var drive in DriveInfo.GetDrives().Where(x=>x.DriveType==DriveType.Fixed&&x.IsReady))L(drive.Name+"   可用 "+GiB((ulong)drive.AvailableFreeSpace)+" / "+GiB((ulong)drive.TotalSize));
     Row(Btn("查询 SSD 健康信息",()=>Work(ReadSsdHealth,"health")),Btn("查看输出",()=>Go(pages[10])));
    }
   }else if(p==pages[1]||p==pages[3])Profiles();
   else if(p==pages[2])Parameters(mode);
   else if(p==pages[4])GatewayPage();
   else if(p==pages[5])PromptPage();
   else if(p==pages[6])KnowledgePage();
   else if(p==pages[8]||p==pages[11])SettingsPage();
   else if(p==pages[9]){L("日期   |   API   |   请求数   |   输入   |   输出   |   平均毫秒   |   错误数");L("仅统计分类网关。未返回 usage 的请求不计 Token。");Row(Btn("刷新统计",()=>Python("stats")));body.Controls.Add(Box(stats,350));}
   else {Row(Btn("刷新",()=>Go(page)),Btn("打开日志目录",()=>Process.Start("explorer.exe",Q(dir+"logs"))));body.Controls.Add(Box(last+"\r\n"+Tail(dir+"service.log")+"\r\n"+Tail(dir+"logs\\inference.log"),410));}
  }finally{body.ResumeLayout();}
  if(p==pages[7]&&IsHandleCreated)Sample();
 }
 void Profiles(){
  L("选择配置只更改下次启动项。切换运行中的模型需重启服务。",46);
  foreach(string f in Directory.GetFiles(profiles,"*.json")){
   string n=Path.GetFileNameWithoutExtension(f);var cfg=ReadConfig(f); bool basalt=IsBasalt(cfg); string path=basalt?Rooted(TextOf(Model(cfg),"model")):Rooted(TextOf(cfg,"executable"));
   L((active==n?"●  ":"     ")+n+"     "+(File.Exists(path)?GiB((ulong)new FileInfo(path).Length):"文件缺失"),41).ForeColor=active==n?green:Color.White;
   L((basalt?"Basalt":"OpenAI · "+TextOf(cfg,"model"))+"  /  "+Path.GetFileName(path));
   Row(Btn("设为默认",()=>Choose(n)),Btn("编辑参数",()=>{Choose(n);Go(pages[2]);}),Btn("立即切换",()=>{Choose(n);Start(true);}),Btn("导出",()=>{using(var d=new SaveFileDialog{Filter="JSON|*.json",FileName=n+".json"})if(d.ShowDialog()==DialogResult.OK)ExportPreset(f,d.FileName);}),Btn("移除配置",()=>{if(active!=n&&Ask("仅移除配置，保留模型文件？")){File.Move(f,f+".removed."+DateTime.Now.Ticks);Go(page);}}));
  }
  var name=Box("");L("复制当前配置为");Row(name,Btn("保存副本",()=>{CheckName(name.Text);File.Copy(Profile(active),Profile(name.Text));Go(page);}));
  Row(Btn("添加 OpenAI 引擎",AddOpenAi),Btn("重新扫描",()=>{Init();Go(page);}),Btn("导入配置 / 模型",()=>{using(var d=new OpenFileDialog{Filter="模型或配置|*.basalt;*.json"})if(d.ShowDialog()==DialogResult.OK){
   string n=Path.GetFileNameWithoutExtension(d.FileName);CheckName(n);bool isModel=d.FileName.EndsWith(".basalt",StringComparison.OrdinalIgnoreCase);
   var cfg=ReadConfig(isModel?original:d.FileName);if(isModel)Model(cfg)["model"]=d.FileName;Validate(cfg);Save(Profile(n),cfg);Go(page);
  }}));
 }
 void Choose(string n){active=n;pref["profile"]=n;Save(settings,pref);Go(page);}
 void CheckName(string n){
  if(String.IsNullOrWhiteSpace(n)||n.Length>128||n.EndsWith(".")||n.EndsWith(" ")||
   n.IndexOfAny(Path.GetInvalidFileNameChars())>=0||File.Exists(Profile(n)))
   throw new Exception("名称为空、无效或重复");
 }
 void Validate(D cfg){
  if(!IsBasalt(cfg)){
   if(TextOf(cfg,"type")!="openai"||!File.Exists(Rooted(TextOf(cfg,"executable")))||
    !Rooted(TextOf(cfg,"executable")).EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||
    String.IsNullOrWhiteSpace(TextOf(cfg,"model"))||!(cfg["arguments"] is object[])||
    ((object[])cfg["arguments"]).Any(a=>!(a is string)))
    throw new Exception("检查引擎 EXE、模型 ID 与参数数组");
   return;
  }
  string f=Rooted(TextOf(Model(cfg),"model"));
  if(!File.Exists(f)||!f.EndsWith(".basalt",StringComparison.OrdinalIgnoreCase))throw new Exception("模型路径无效");
  if(Convert.ToInt32(Model(cfg)["max-context"])<512)throw new Exception("上下文至少为 512");
  var server=(D)cfg["server"];
  if(TextOf(server,"host")!="127.0.0.1"||Convert.ToInt32(server["port"])!=18080)
   throw new Exception("ChatboxLite 使用 127.0.0.1:18080");
 }
 void Parameters(string mode){
  string f=Profile(active);var d=ReadConfig(f);
  if(!IsBasalt(d)){OpenAiParameters(f,d);return;}
  var m=Model(d);var e=(D)d["engine"];
  L(active+"   ·   切换页面会丢弃未保存的编辑。保存后重启生效。",45);
  Row(Btn("基础",()=>ParametersPage("基础")),Btn("进阶",()=>ParametersPage("进阶")),Btn("专家 JSON",()=>ParametersPage("专家")));
  var edits=new List<Action>();if(mode=="专家"){L("按 Basalt 原生字段编辑。模型 ID / alias 用于 API，engine 保存显存、缓存和采样配置。",50);var t=Box(Pretty(d),355);body.Controls.Add(t);edits.Add(()=>d=ParseConfig(t.Text));}
  else foreach(string line in new[]{"max-context|上下文长度|越长越占显存，按实际任务设置","kv|缓存精度|保持 int8 可减少显存占用","vision|视觉模块|dynamic 按需加载","resident-budget-gib|常驻预算 GiB|过高会增加系统内存压力","vram-reserve-mib|显存预留 MiB|给桌面和其他软件留出空间","ple-io|查表方式|direct 从磁盘读取，ram 占用更多内存","ple-row-cache|缓存行数|越大越占内存","max-running|并发数|单用户建议 1","ram-reserve-mib|内存预留 MiB|避免系统换页","expert-profile-save-every|专家分布保存间隔|增大可减少写入"}){
   var s=line.Split('|');string k=s[0];if(mode=="基础"&&edits.Count>=3)break;D obj=m.ContainsKey(k)?m:e;if(!obj.ContainsKey(k))continue;
   object v=obj[k];var t=Box(v.ToString());t.Width=155;L(s[1]+"  "+k+"     ·     "+s[2],35);Row(t,Btn("重置",()=>t.Text=v.ToString()));
   edits.Add(()=>obj[k]=Convert.ChangeType(t.Text,v.GetType()));
  }
  Row(Btn("保存配置",()=>{foreach(var a in edits)a();Validate(d);Save(f,d);state.Text="   已保存，重启模型后生效";}),Btn("恢复上一版",()=>{if(Ask("恢复上次保存前的配置？")){var old=ReadConfig(f+".bak");Validate(old);Save(f,old);Go(page);}}));
 }
 void ParametersPage(string mode){Go(pages[2],mode);}
 void RouteEditor(D cfg,D r,bool create){
  var form=new Form{Text="API 分类  /  Route",Size=new Size(610,690),StartPosition=FormStartPosition.CenterParent,Font=Font,ForeColor=Color.White,BackColor=Color.Black};
  var f=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,AutoScroll=true,WrapContents=false,Padding=new Padding(15)};
  form.Controls.Add(f);
  var edits=new List<Action>();
  foreach(string spec in new[]{"name|分类名称 / Name","prefix|路径前缀 / Prefix（留空或 /coding）","port|监听端口 / Port","upstreamPort|本机上游端口 / Upstream port","key|密钥 / API key（至少 24 位）","model|固定上游模型 / Model（可空）","modules|提示词版本 / Modules（逗号分隔，按顺序注入）","library|知识库 / Library（可空）","maxChars|检索字数上限","rpm|每分钟请求数（0 不限）","dailyTokens|每日 Token（0 不限）","maxOutput|输出上限（0 不限）"}){
   string k=spec.Split('|')[0];f.Controls.Add(new Label{Text=spec.Split('|')[1],Width=510,Height=25});
   string value=k=="modules"?String.Join(",",Modules(r,k)):k=="upstreamPort"?Value(r,k,18080).ToString():TextOf(r,k);
   var t=Box(value);t.Width=510;f.Controls.Add(t);
   if(k=="key"){t.UseSystemPasswordChar=true;f.Controls.Add(Btn("重新生成密钥",()=>t.Text=Key()));}
   edits.Add(()=>{if(k=="modules")r[k]=SplitModules(t.Text);
    else if(new[]{"port","upstreamPort","maxChars","rpm","dailyTokens","maxOutput"}.Contains(k)){int v=int.Parse(t.Text==""?"0":t.Text);if(v<0)throw new Exception("数值不能为负");r[k]=v;}
    else r[k]=t.Text.Trim();});
  }
  f.Controls.Add(new Label{Text="检索方式 / Retrieval",Width=500,Height=28});
  var retrieval=Pick(new[]{"keyword","semantic"},TextOf(r,"retrieval"));f.Controls.Add(retrieval);
  foreach(var key in new[]{"variables","defaults"}){
   f.Controls.Add(new Label{Text=key=="variables"?"分类自定义变量 / Variables（JSON）":"推理参数默认值 / Defaults（JSON）",Width=510,Height=30});
   var edit=Box(Pretty(Value(r,key,new D())),92);edit.Width=510;f.Controls.Add(edit);
   edits.Add(()=>r[key]=ParseConfig(edit.Text));
  }
  f.Controls.Add(new Label{Text="注入策略 · 前置 / 后置 / 替换 / 关闭",Width=500,Height=30});
  var policy=Pick(new[]{"before","after","replace","off"},TextOf(r,"policy"));f.Controls.Add(policy);
  foreach(string spec in new[]{"enabled|启用分类","lan|允许局域网（需总开关）","clientOverrides|允许客户端覆盖默认参数","streamUsage|请求流式用量","logBody|记录请求正文"}){
   string k=spec.Split('|')[0];var c=new CheckBox{Text=spec.Split('|')[1],Width=480,Checked=Value(r,k,k=="enabled"||k=="clientOverrides")};f.Controls.Add(c);edits.Add(()=>r[k]=c.Checked);
  }
  f.Controls.Add(Btn("保存分类",()=>{
   foreach(var edit in edits)edit();r["policy"]=policy.Text;r["retrieval"]=retrieval.Text;
   var list=Routes(cfg).ToList();
   var updated=new D(cfg);
   if(create)list.Add(r);
   updated["routes"]=list.ToArray();SaveGateway(updated);form.Close();Go(page);
  }));
  if(!create)f.Controls.Add(Btn("移除分类",()=>{
   if(!Ask("移除该 API 分类？"))return;
   cfg["routes"]=Routes(cfg).Where(route=>route!=r).ToArray();SaveGateway(cfg);form.Close();Go(page);
  }));
  using(form)form.ShowDialog(this);
 }
 void AddDefaultRoute(D cfg){
  if(Routes(cfg).Any(route=>TextOf(route,"name")=="默认"))
   throw new Exception("默认组别已存在");
  var updated=new D(cfg);
  var list=Routes(cfg).ToList();
  list.Add(ParseConfig(js.Serialize(Route("默认",""))));
  updated["routes"]=list.ToArray();
  SaveGateway(updated);Go(page);state.Text="   已添加默认组别";
 }
 void CopyGatewayData(D cfg){
  Clipboard.SetText(Pretty(cfg));
  state.Text="   已复制完整 API 配置";
 }
 void CopyRouteData(D item){
  Clipboard.SetText(Pretty(item));
  state.Text="   已复制 "+TextOf(item,"name")+" 配置";
 }
 void GatewayPage(){
  var cfg=ReadConfig(gateway);
  bool lan=Value(cfg,"lan",false);
  L("分类 API / Gateway     局域网 "+(lan?"已启用":"已关闭"),46);
  Row(Btn("应用监听 / 启动",RunGateway),Btn("停止网关",StopGateway),Btn("远程管理",RemoteEditor));
  Row(Btn(lan?"关闭局域网 API":"启用局域网 API",()=>{
    if(!lan&&!Ask("允许选定分类通过局域网连接？该 API 使用 HTTP。"))return;
    cfg["lan"]=!lan;SaveGateway(cfg);Go(page);
   }),Btn("添加分类",()=>RouteEditor(cfg,ParseConfig(js.Serialize(Route("新分类","/new"))),true)),
    Btn("添加默认组别",()=>AddDefaultRoute(cfg)),
    Btn("一键复制配置数据",()=>CopyGatewayData(cfg)));
  L("各分类可独立控制局域网访问。修改端口或局域网设置后，点击应用监听。",52);
  foreach(D route in Routes(cfg)){
   var item=route;
   L(TextOf(item,"name")+"  /  "+TextOf(item,"port")+TextOf(item,"prefix")+"/v1  ·  "+
    (Value(item,"enabled",true)?"已启用":"已关闭")+"  ·  "+TextOf(item,"policy"),41).ForeColor=green;
   Row(Btn("编辑分类",()=>RouteEditor(cfg,item,false)),
    Btn("复制地址",()=>Clipboard.SetText("http://127.0.0.1:"+item["port"]+item["prefix"]+"/v1")),
    Btn("复制密钥",()=>Clipboard.SetText((string)item["key"])),
    Btn("复制分类 JSON",()=>CopyRouteData(item)));
  }
  if(File.Exists(gateway+".bak"))Row(Btn("回滚上一版网关配置",()=>{
   if(Ask("恢复上次保存前的网关设置和密钥？")){SaveGateway(ReadConfig(gateway+".bak"));Go(page);}
  }));
 }
}
