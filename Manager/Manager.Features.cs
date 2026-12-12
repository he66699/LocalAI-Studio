using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using D = System.Collections.Generic.Dictionary<string,object>;

partial class Manager
{
    const string WaitingDisk = "等待物理磁盘采样";
    Dictionary<int, DiskPerformance> previousDisks = new Dictionary<int, DiskPerformance>();
    static bool triedNvml, availableNvml;

    [StructLayout(LayoutKind.Sequential)]
    struct GpuMemory { public ulong total, free, used; }
    [StructLayout(LayoutKind.Sequential)]
    struct DiskPerformance {
        public long read, write, readTime, writeTime, idleTime;
        public uint reads, writes, depth, splits;
        public long time;
        public uint dev;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst=8)] public ushort[] storage;
    }
    [DllImport("nvml.dll", CallingConvention=CallingConvention.Cdecl)] static extern int nvmlInit_v2();
    [DllImport("nvml.dll", CallingConvention=CallingConvention.Cdecl)] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll", CallingConvention=CallingConvention.Cdecl)] static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out GpuMemory memory);
    [DllImport("nvml.dll", CallingConvention=CallingConvention.Cdecl)] static extern int nvmlDeviceGetTemperature(IntPtr device, uint sensor, out uint temp);
    [DllImport("nvml.dll", CallingConvention=CallingConvention.Cdecl)] static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint power);
    [DllImport("nvml.dll", CallingConvention=CallingConvention.Cdecl)] static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out ulong usage);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string file,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll", SetLastError=true)]
    static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle file,uint code,IntPtr input,uint inSize,out DiskPerformance output,uint outSize,out uint used,IntPtr overlapped);
    [DllImport("kernel32.dll", EntryPoint="DeviceIoControl", SetLastError=true)]
    static extern bool QueryDevice(Microsoft.Win32.SafeHandles.SafeFileHandle file,uint code,byte[] input,uint inSize,[Out] byte[] output,uint outSize,out uint used,IntPtr overlapped);

    static string ReadGpu()
    {
        try {
            if (!triedNvml) { triedNvml=true; availableNvml=nvmlInit_v2()==0; }
            IntPtr device;
            if (!availableNvml||nvmlDeviceGetHandleByIndex_v2(0,out device)!=0) return "NVIDIA 读数不可用";
            GpuMemory memory;
            uint temp,power;
            ulong usage;
            string vram=nvmlDeviceGetMemoryInfo(device,out memory)==0 ? GiB(memory.used)+" / "+GiB(memory.total) : "显存读数不可用";
            string temperature=nvmlDeviceGetTemperature(device,0,out temp)==0 ? temp+" °C" : "";
            string watts=nvmlDeviceGetPowerUsage(device,out power)==0 ? (power/1000.0).ToString("0.0")+" W" : "";
            string utilization=nvmlDeviceGetUtilizationRates(device,out usage)==0 ? ((uint)usage)+"%" : "";
            return String.Join("   ",new[]{utilization,vram,temperature,watts}.Where(a=>a!=""));
        } catch (DllNotFoundException) { return "NVIDIA 驱动读数不可用"; }
        catch (EntryPointNotFoundException) { return "NVIDIA 驱动读数不可用"; }
    }

    string ReadDisks()
    {
        var readings=new Dictionary<int,DiskPerformance>();
        var summary=new List<string>();
        for(int id=0;id<32;id++)
        {
            using(var disk=CreateFile(@"\\.\PhysicalDrive"+id,0,3,IntPtr.Zero,3,0,IntPtr.Zero))
            {
                if(disk.IsInvalid)continue;
                DiskPerformance data;uint used;
                if(!DeviceIoControl(disk,0x070020,IntPtr.Zero,0,out data,(uint)Marshal.SizeOf(typeof(DiskPerformance)),out used,IntPtr.Zero))continue;
                readings[id]=data;
                DiskPerformance prev;
                if(!previousDisks.TryGetValue(id,out prev)||data.time<=prev.time)continue;
                double seconds=(data.time-prev.time)/10000000.0;
                double read=Math.Max(0,data.read-prev.read)/seconds/1048576.0;
                double write=Math.Max(0,data.write-prev.write)/seconds/1048576.0;
                summary.Add("磁盘 "+id+"  "+read.ToString("0.0")+"↓ "+write.ToString("0.0")+"↑");
            }
        }
        previousDisks=readings;
        if(readings.Count==0)return "当前 Windows 权限或驱动未提供物理磁盘计数";
        return summary.Count==0?WaitingDisk:String.Join("    ",summary)+" MiB/s";
    }

    static string ReadSsdHealth()
    {
        const uint StorageQueryProperty=0x2D1400;
        const int StorageAdapterProtocolSpecificProperty=49;
        const int ProtocolTypeNvme=3, NvmeLogPage=2, HealthPage=2;
        const int QueryHeader=8, ProtocolHeader=40, LogSize=512;
        var rows=new List<string>();
        for(int disk=0;disk<32;disk++)
        {
            using(var handle=CreateFile(@"\\.\PhysicalDrive"+disk,0,3,IntPtr.Zero,3,0,IntPtr.Zero))
            {
                if(handle.IsInvalid)continue;
                var query=new byte[QueryHeader+ProtocolHeader+LogSize];
                var response=new byte[query.Length];
                foreach(var field in new[]{StorageAdapterProtocolSpecificProperty,0,ProtocolTypeNvme,NvmeLogPage,HealthPage,0,ProtocolHeader,LogSize}.Select((v,i)=>new{v,i}))
                    Buffer.BlockCopy(BitConverter.GetBytes(field.v),0,query,field.i*4,4);
                uint returned;
                if(!QueryDevice(handle,StorageQueryProperty,query,(uint)query.Length,response,(uint)response.Length,out returned,IntPtr.Zero))
                    continue;
                long offset=QueryHeader+(long)BitConverter.ToUInt32(response,24);
                if(offset<QueryHeader+ProtocolHeader||offset+LogSize>returned||
                    BitConverter.ToUInt32(response,28)<LogSize||returned>response.Length)
                    continue;
                int start=(int)offset;
                int kelvin=BitConverter.ToUInt16(response,start+1);
                string temperature=kelvin>0?(kelvin-273.15).ToString("0")+" °C":"未提供";
                rows.Add(String.Format("NVMe PhysicalDrive{0}   警告位 0x{1:X2}   温度 {2}   可用备用 {3}%   已用寿命 {4}%",
                    disk,response[start],temperature,response[start+3],response[start+5]));
                rows.Add(String.Format("通电 {0:N0} 小时   介质错误 {1:N0}   意外断电 {2:N0}",
                    ReadNvmeCounter(response,start+128),ReadNvmeCounter(response,start+160),ReadNvmeCounter(response,start+144)));
            }
        }
        if(rows.Count!=0)return String.Join("\r\n",rows);
        return RunCommand("powershell.exe",HealthCommand,30000);
    }

    static double ReadNvmeCounter(byte[] data,int start)
    {
        return BitConverter.ToUInt64(data,start+8)*18446744073709551616.0+BitConverter.ToUInt64(data,start);
    }

    static T Value<T>(D config,string key,T fallback)
    {
        object value;
        return config.TryGetValue(key,out value)&&value is T?(T)value:fallback;
    }

    void ExportPreset(string source,string destination)
    {
        string resolved=Path.GetFullPath(destination);
        if(String.Equals(Path.GetFullPath(source),resolved,StringComparison.OrdinalIgnoreCase))return;
        foreach(string folder in new[]{Path.Combine(root,"Basalt"),Path.Combine(root,"BasaltLan"),Path.Combine(root,"ChatboxLite"),profiles})
            if(resolved.StartsWith(folder.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请选择项目原始配置和预设目录之外的导出位置");
        Save(resolved,ReadConfig(source));
    }

    void AddOpenAi()
    {
        using(var dialog=new OpenFileDialog{Filter="引擎 EXE|*.exe",Title="选择已准备好的本地 OpenAI 兼容引擎"})
        {
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            string name=Path.GetFileNameWithoutExtension(dialog.FileName);
            CheckName(name);
            var config=new D{{"type","openai"},{"executable",dialog.FileName},{"model",""},
                {"workingDirectory",Path.GetDirectoryName(dialog.FileName)},{"arguments",new string[0]}};
            using(var form=new Form{Text="引擎配置 / Engine preset",Font=Font,BackColor=Color.Black,ForeColor=Color.White,Size=new Size(660,540)})
            {
                var edi=Box(Pretty(config),320);
                form.Controls.Add(edi);
                edi.Dock=DockStyle.Fill;
                var save=Btn("保存引擎预设",()=>{
                    var updated=ParseConfig(edi.Text);
                    Validate(updated);Save(Profile(name),updated);form.DialogResult=DialogResult.OK;
                });
                form.Controls.Add(save);save.Dock=DockStyle.Bottom;
                using(var info=new Label{Text="arguments 是逐个传给 EXE 的字符串。引擎须监听 127.0.0.1:18080，model 填 /v1/models 返回的 ID。",Dock=DockStyle.Top,Height=62})
                {form.Controls.Add(info);if(form.ShowDialog(this)==DialogResult.OK)Choose(name);}
            }
        }
    }

    void OpenAiParameters(string path,D config)
    {
        L("OpenAI 兼容引擎  /  模型 ID、启动参数和工作目录",45);
        L("引擎仅在启动该预设时加载。arguments 每个元素直接传给 EXE；监听地址设为 127.0.0.1:18080。",60);
        var box=Box(Pretty(config),320);
        body.Controls.Add(box);
        Row(Btn("保存配置",()=>{var update=ParseConfig(box.Text);Validate(update);Save(path,update);}),
            Btn("恢复上一版",()=>{var update=ReadConfig(path+".bak");Validate(update);Save(path,update);Go(page);}));
    }

    void SettingsPage()
    {
        var changes=new List<Action>();
        if(page==pages[8])
        {
            L("低 / 提醒    中 / 提醒并阻止启动    高 / 停止后台管理的推理进程。各项可单独关闭。",55);
            var rules=Value(pref,"rules",new D());
            foreach(var entry in new[]{
                "ram|内存使用率 / RAM %|92|100","temperature|GPU 温度 / Temperature °C|87|110",
                "vram|显存使用率 / VRAM %|98|100","disk|工作盘剩余空间 / Free GiB|8|10000"})
            {
                var parts=entry.Split('|');string key=parts[0];
                var rule=Value(rules,key,new D());
                int limit=Value(rule,"limit",key=="ram"?Value(pref,"ram",92):key=="temperature"?Value(pref,"temp",87):Int32.Parse(parts[2]));
                string defaultMode=key=="ram"||key=="temperature"?Value(pref,"protect","低"):"关闭";
                var mode=Pick(new[]{"关闭","低","中","高"},Value(rule,"mode",defaultMode));
                var number=new NumericUpDown{Minimum=1,Maximum=Int32.Parse(parts[3]),Value=Math.Max(1,Math.Min(Int32.Parse(parts[3]),limit)),Width=130};
                L(parts[1]);Row(mode,number);
                changes.Add(()=>rules[key]=new D{{"mode",mode.Text},{"limit",(int)number.Value}});
            }
            changes.Add(()=>pref["rules"]=rules);
        }
        else
        {
            AddChoice(changes,"start","打开时 / On launch","仅打开管理器","启动后台","启动模型");
            AddChoice(changes,"close","关闭窗口 / On close","托盘","退出并保留服务","停止并退出");
            AddChoice(changes,"switch","切换行为 / Model switch","等待空闲","立即切换");
            L("采样周期 / Sampling interval（秒）");
            int current=Value(pref,"interval",10);
            var number=new NumericUpDown{Minimum=3,Maximum=300,Value=Math.Max(3,Math.Min(300,current)),Width=130};
            Row(number);changes.Add(()=>pref["interval"]=(int)number.Value);
            AddToggle(changes,"switchConfirm","切换前确认 / Confirm switch",true);
            AddToggle(changes,"switchRollback","启动失败时恢复原模型 / Roll back",true);
            AddToggle(changes,"startChat","启动模型时启动原 ChatboxLite",true);
            AddToggle(changes,"startGateway","启动模型时启动分类 API",false);
            AddToggle(changes,"startLegacy","启动模型时启动原 BasaltLan",false);
        }
        Row(Btn("保存设置",()=>{foreach(var change in changes)change();Save(settings,pref);SetInterval();state.Text="   设置已保存";}));
    }

    void AddChoice(List<Action> changes,string key,string label,params string[] options)
    {
        L(label);
        var choice=Pick(options,TextOf(pref,key));
        Row(choice);changes.Add(()=>pref[key]=choice.Text);
    }

    void AddToggle(List<Action> changes,string key,string label,bool fallback)
    {
        var toggle=new CheckBox{Text=label,Width=W,Height=31,Checked=Value(pref,key,fallback)};
        body.Controls.Add(toggle);changes.Add(()=>pref[key]=toggle.Checked);
    }

    void RemoteEditor()
    {
        var control=ReadConfig(ControlFile);
        var remote=(D)control["remote"];
        using(var form=new Form{Text="远程管理 / Remote administration",Font=Font,BackColor=Color.Black,ForeColor=Color.White,Size=new Size(655,670),StartPosition=FormStartPosition.CenterParent})
        {
            var content=new FlowLayoutPanel{FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true,Dock=DockStyle.Fill,Padding=new Padding(12)};
            form.Controls.Add(content);
            var enabled=new CheckBox{Text="启用 HTTPS 远程管理",Width=550,Checked=Value(remote,"enabled",false)};
            content.Controls.Add(enabled);
            var edits=new Dictionary<string,TextBox>();
            foreach(string field in new[]{"address|监听 IPv4","port|监听端口","network|允许来源 CIDR，例如 192.168.31.0/24",
                "certificate|PEM 证书路径","privateKey|PEM 私钥路径","key|独立管理密钥（至少 32 字符）"})
            {
                var pair=field.Split('|');
                content.Controls.Add(new Label{Text=pair[1],Width=555,Height=25});
                var edit=Box(TextOf(remote,pair[0]));edit.Width=550;
                edit.UseSystemPasswordChar=pair[0]=="key";
                content.Controls.Add(edit);edits.Add(pair[0],edit);
            }
            content.Controls.Add(Btn("重新生成密钥",()=>edits["key"].Text=Key()));
            content.Controls.Add(Btn("复制远程密钥",()=>Clipboard.SetText(edits["key"].Text)));
            content.Controls.Add(Btn("保存并应用",()=>{
                var updated=edits.ToDictionary(k=>k.Key,k=>(object)k.Value.Text.Trim());
                int port;
                if(!Int32.TryParse(TextOf(updated,"port"),out port)||port<1024||port>65535||new[]{18080,18081,ControlPort}.Contains(port))
                    throw new InvalidOperationException("远程管理端口无效");
                updated["port"]=port;
                updated["enabled"]=enabled.Checked;
                if(enabled.Checked&&(TextOf(updated,"key").Length<32||TextOf(updated,"key")==TextOf(control,"key")||
                    !File.Exists(TextOf(updated,"certificate"))||!File.Exists(TextOf(updated,"privateKey"))))
                    throw new InvalidOperationException("检查 TLS 证书、私钥和独立密钥");
                if(busy)throw new InvalidOperationException("上一项操作尚未结束");
                control["remote"]=updated;Save(ControlFile,control);form.Close();
                Control("configure",new D(),enabled.Checked);
            }));
            form.ShowDialog(this);
        }
    }

    static IEnumerable<D> Routes(D config) { return ((object[])config["routes"]).Cast<D>(); }
    static IEnumerable<string> Modules(D config,string field) { return Value(config,field,new object[0]).Cast<string>(); }

    static void SaveGateway(D config)
    {
        var prompts=(D)config["prompts"];
        var libraries=(D)config["libraries"];
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var credentials=new HashSet<string>();
        foreach(var route in Routes(config))
        {
            string name=TextOf(route,"name"),prefix=TextOf(route,"prefix"),key=TextOf(route,"key");
            int port=Value(route,"port",0),upstream=Value(route,"upstreamPort",18080);
            if(String.IsNullOrWhiteSpace(name)||!names.Add(name)||!Regex.IsMatch(prefix,@"^(/[A-Za-z0-9_-]+)*$")||
                port<1024||port>65535||new[]{18080,18081,ControlPort}.Contains(port)||
                key.Length<24||key.Any(ch=>ch<33||ch>126)||!credentials.Add(port+"|"+prefix+"|"+key))
                throw new InvalidOperationException("分类名称、路径、端口或密钥无效或重复");
            if(upstream<1||upstream>65535||upstream==ControlPort||Routes(config).Any(r=>Value(r,"port",0)==upstream))
                throw new InvalidOperationException("上游端口必须指向本机推理服务");
            if(!new[]{"before","after","replace","off"}.Contains(TextOf(route,"policy")))
                throw new InvalidOperationException("注入策略无效");
            string library=TextOf(route,"library");
            if(library!=""&&!libraries.ContainsKey(library))
                throw new InvalidOperationException("找不到知识库 "+library);
            foreach(string module in Modules(route,"modules"))
                if(!prompts.ContainsKey(module))throw new InvalidOperationException("找不到提示词 "+module);
        }
        foreach(string module in Modules(config,"global"))
            if(!prompts.ContainsKey(module))throw new InvalidOperationException("找不到提示词 "+module);
        if(prompts.Values.Any(value=>!(value is string)))throw new InvalidOperationException("提示词模板必须为文本");
        Save(gateway,config);
    }

    void PromptPage()
    {
        var cfg=ReadConfig(gateway);
        var templates=(D)cfg["prompts"];
        var ids=templates.Keys.OrderBy(k=>k,StringComparer.OrdinalIgnoreCase).ToArray();
        var selected=Pick(ids,ids.FirstOrDefault());
        L("提示词模块 / Template version");
        Row(selected);
        var content=Box(selected.Text==""?"":TextOf(templates,selected.Text),200);
        body.Controls.Add(content);
        selected.SelectedIndexChanged+=(sender,args)=>content.Text=TextOf(templates,selected.Text);
        L("可使用 {{date}}、{{time}}、{{model}}、{{api}}、{{knowledge}} 和自定义变量。",42);
        L("条件示例  {{#if api=编程}}按步骤说明{{/if}}",39);
        var module=Box("");
        L("模块名称 / Module name，留空时沿用当前模块名");
        Row(module,Btn("另存为新版本",()=>{
            string name=module.Text.Trim();
            if(name==""&&selected.Text.Contains("@"))name=selected.Text.Substring(0,selected.Text.LastIndexOf('@'));
            if(name==""||name.Contains("@")||name.Contains(","))throw new InvalidOperationException("请填写不含 @ 和逗号的模块名");
            var current=ReadConfig(gateway);
            var values=(D)current["prompts"];
            int version=1;
            foreach(string id in values.Keys.Where(x=>x.StartsWith(name+"@",StringComparison.Ordinal)))
            {
                int n;
                if(Int32.TryParse(id.Substring(name.Length+1),out n))version=Math.Max(version,checked(n+1));
            }
            string next=name+"@"+version;
            values.Add(next,content.Text);
            SaveGateway(current);Go(page);state.Text="   已保存 "+next;
        }));
        L("模块顺序 / Global order，逗号分隔。选用较早版本即可回滚。",45);
        var order=Box(String.Join(",",Modules(cfg,"global")));
        Row(order,Btn("插入选中版本",()=>{if(selected.Text!="")order.Text+=(order.Text==""?"":",")+selected.Text;}));
        L("全局自定义变量 / Custom variables（JSON）",40);
        var variables=Box(Pretty(Value(cfg,"variables",new D())),140);
        body.Controls.Add(variables);
        Row(Btn("保存注入顺序与变量",()=>{
            var current=ReadConfig(gateway);
            current["global"]=SplitModules(order.Text);
            current["variables"]=ParseConfig(variables.Text);
            SaveGateway(current);Go(page);state.Text="   已保存全局提示词设置";
        }));
    }

    static string[] SplitModules(string text) { return text.Split(',').Select(x=>x.Trim()).Where(x=>x!="").ToArray(); }

    void KnowledgePage()
    {
        var cfg=ReadConfig(gateway);
        var libraries=(D)cfg["libraries"];
        L("知识库 / Knowledge base    默认使用关键词检索，可为单个 API 选用语义检索。",49);
        var name=Box("");
        Row(name,Btn("添加资料文件夹",()=>{
            if(String.IsNullOrWhiteSpace(name.Text)||libraries.ContainsKey(name.Text.Trim()))
                throw new InvalidOperationException("请填写唯一的知识库名称");
            using(var folder=new FolderBrowserDialog{ShowNewFolderButton=false})
            {
                if(folder.ShowDialog(this)!=DialogResult.OK)return;
                libraries.Add(name.Text.Trim(),folder.SelectedPath);SaveGateway(cfg);Go(page);
            }
        }));
        L("JSON 支持 文件夹路径，或 {\"path\":\"E:/Notes\",\"embedding\":{\"port\":18092,\"model\":\"embed\"}}。",60);
        L("语义模式只在建立向量索引或处理该模式的请求时访问本机嵌入服务。",53);
        var box=Box(Pretty(libraries),230);body.Controls.Add(box);
        Row(Btn("保存知识库设置",()=>{
            var latest=ReadConfig(gateway);
            var entries=ParseConfig(box.Text);
            foreach(var entry in entries)
            {
                var objectEntry=entry.Value as D;
                string folder=objectEntry==null?entry.Value as string:TextOf(objectEntry,"path");
                if(String.IsNullOrEmpty(folder)||!Directory.Exists(folder))
                    throw new InvalidOperationException("找不到资料目录 "+entry.Key);
            }
            latest["libraries"]=entries;SaveGateway(latest);Go(page);
        }),Btn("建立关键词索引",()=>Python("index")),Btn("建立语义索引",()=>Python("semantic")),Btn("查看结果",()=>Go(pages[10])));
    }
}
