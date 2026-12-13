using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

class StudioWindow:Form {
    static readonly string Root=AppDomain.CurrentDomain.BaseDirectory;
    static readonly string Studio=Path.Combine(Root,"Studio");
    readonly WebView2 view=new WebView2{Dock=DockStyle.Fill};
    readonly string token=Guid.NewGuid().ToString("N")+Guid.NewGuid().ToString("N");
    readonly string data;
    readonly bool test;
    readonly string url;
    Process service;
    bool closing;
    const int WM_NCCALCSIZE=0x83, WM_NCHITTEST=0x84;
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int metric,uint dpi);

    protected override void WndProc(ref Message m){
        // Keep the native resizable window styles, but give the caption to WebView2.
        if(m.Msg==WM_NCCALCSIZE && m.WParam!=IntPtr.Zero && !IsIconic(m.HWnd)){
            if(IsZoomed(m.HWnd)){
                uint dpi=GetDpiForWindow(m.HWnd);
                int border=GetSystemMetricsForDpi(32,dpi)+GetSystemMetricsForDpi(92,dpi);
                for(int i=0;i<4;i++){
                    int edge=Marshal.ReadInt32(m.LParam,4*i);
                    Marshal.WriteInt32(m.LParam,4*i,edge+(i<2?border:-border));
                }
            }
            m.Result=IntPtr.Zero;
            return;
        }
        if(m.Msg==WM_NCHITTEST && !IsZoomed(m.HWnd)){
            var point=PointToClient(new System.Drawing.Point(m.LParam.ToInt32()));
            int grip=Padding.Left;
            bool left=point.X<grip, right=point.X>=ClientSize.Width-grip;
            bool top=point.Y<grip, bottom=point.Y>=ClientSize.Height-grip;
            int hit=top?(left?13:right?14:12):bottom?(left?16:right?17:15):left?10:right?11:1;
            m.Result=new IntPtr(hit);
            return;
        }
        base.WndProc(ref m);
    }
    void UpdateFrame(){
        if(!IsHandleCreated || WindowState==FormWindowState.Minimized)return;
        bool maximized=WindowState==FormWindowState.Maximized;
        Padding=new Padding(maximized?0:Math.Max(4,DeviceDpi/20));
        if(view.CoreWebView2!=null && view.CoreWebView2.Source.StartsWith(url+"/",StringComparison.Ordinal))
            view.CoreWebView2.PostWebMessageAsString(maximized?"maximized":"normal");
    }
    public StudioWindow(bool check){
        test=check;
        data=Path.Combine(Studio,test?@".cache\desktop-test":"data");
        url="http://127.0.0.1:"+(test?"18193":"18089");
        Text="LocalAI Studio · Open WebUI";
        Icon=new System.Drawing.Icon(typeof(StudioWindow).Assembly.GetManifestResourceStream("LocalAIStudio.ico"),256,256);
        AutoScaleDimensions=new System.Drawing.SizeF(96,96);
        AutoScaleMode=AutoScaleMode.Dpi;
        BackColor=System.Drawing.Color.White;
        Resize+=(s,e)=>UpdateFrame();
        DpiChanged+=(s,e)=>UpdateFrame();
        MinimumSize=new System.Drawing.Size(800,570);
        WindowState=FormWindowState.Maximized;
        Controls.Add(view);
        Shown+=async (s,e)=>{
            try{await Start();}
            catch(Exception ex){Fail(ex);}
        };
        FormClosing+=async (s,e)=>{
            if(!closing&&!test&&view.CoreWebView2!=null){
                e.Cancel=true;
                if(await view.ExecuteScriptAsync("!!window.studioDirty?.()")=="true" &&
                   MessageBox.Show("放弃尚未保存的修改并退出？",Text,MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
                closing=true;
                BeginInvoke(new Action(Close));
            }
        };
        FormClosed+=(s,e)=>{
            view.Dispose();
            if(service!=null&&!service.HasExited){
                service.StandardInput.Close();
                if(!service.WaitForExit(4500))service.Kill();
            }
        };
    }
    void Fail(Exception ex){
        if(test)File.WriteAllText(Path.Combine(data,"result.txt"),ex.ToString());
        else MessageBox.Show(ex.Message,Text);
        Environment.ExitCode=1;closing=true;Close();
    }
    async Task Start(){
        Directory.CreateDirectory(data);
        string tmp=Path.Combine(data,"tmp");
        Directory.CreateDirectory(tmp);
        foreach(string key in new[]{"TEMP","TMP"})Environment.SetEnvironmentVariable(key,tmp);
        string target=Path.Combine(Studio,"server.py");
        var info=new ProcessStartInfo(Path.Combine(Root,@"Basalt\python\python.exe"),
            "-B -X utf8 \""+target+"\" --desktop --port "+(test?"18193 --ui-test":"18089")+" --data \""+data+"\""){
            WorkingDirectory=Studio,UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardError=true};
        info.EnvironmentVariables["LOCALAI_DESKTOP_TOKEN"]=token;
        service=Process.Start(info);
        for(int i=0;;i++){
            if(service.HasExited)throw new Exception("本地服务启动失败，请检查端口和运行依赖。\n"+service.StandardError.ReadToEnd());
            if(i>=70)throw new TimeoutException("管理服务没有就绪");
            try{
                using(var client=new WebClient()){
                    client.Proxy=null;
                    client.Headers["X-Studio-Session"]=token;
                    if((await client.DownloadStringTaskAsync(url+"/studio/state")).Contains("\"channels\""))break;
                }
            }catch(WebException){}
            await Task.Delay(160);
        }
        var options=new CoreWebView2EnvironmentOptions("--disable-background-networking --disable-component-update --disable-features=msEdgeShoppingAssistant --disable-gpu-shader-disk-cache");
        var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(data,"WebView2"),options);
        await view.EnsureCoreWebView2Async(env);
        var web=view.CoreWebView2;
        web.Settings.IsNonClientRegionSupportEnabled=true;
        web.WebMessageReceived+=(s,e)=>{
            if(!e.Source.StartsWith(url+"/",StringComparison.Ordinal))return;
            switch(e.TryGetWebMessageAsString()){
                case "ready": UpdateFrame();break;
                case "pick-model":
                    BeginInvoke(new Action(delegate {
                        using(var picker=new OpenFileDialog {
                            Title="添加模型路径",Filter="Basalt 模型 (*.basalt)|*.basalt",
                            InitialDirectory=Path.Combine(Root,@"Basalt\models"),RestoreDirectory=true
                        }){
                            if(picker.ShowDialog(this)==DialogResult.OK && web.Source.StartsWith(url+"/",StringComparison.Ordinal))
                                web.PostWebMessageAsString("model-path:"+picker.FileName);
                        }
                    }));
                    break;
                case "minimize": WindowState=FormWindowState.Minimized;break;
                case "maximize":
                    WindowState=WindowState==FormWindowState.Maximized?FormWindowState.Normal:FormWindowState.Maximized;
                    break;
                case "close": BeginInvoke(new Action(Close));break;
            }
        };
        web.NavigationStarting+=(s,e)=>{if(!e.Uri.StartsWith(url+"/",StringComparison.Ordinal))e.Cancel=true;};
        web.NewWindowRequested+=(s,e)=>e.Handled=true;
        await web.AddScriptToExecuteOnDocumentCreatedAsync("if(location.origin==='"+url+"')window.studioToken='"+token+"'");
        if(test)web.NavigationCompleted+=async(s,e)=>{
            try{
                await Task.Delay(600);
                foreach(string dimensions in new[]{
                    @"{""width"":1536,""height"":864,""deviceScaleFactor"":1.25,""mobile"":false}",
                    @"{""width"":1707,""height"":960,""deviceScaleFactor"":1.5,""mobile"":false}",
                    @"{""width"":1920,""height"":1080,""deviceScaleFactor"":2,""mobile"":false}"}){
                    await web.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride",dimensions);
                    string script=File.ReadAllText(Path.Combine(Studio,@"tests\ui.js"));
                    var result=await web.CallDevToolsProtocolMethodAsync("Runtime.evaluate","{\"awaitPromise\":true,\"returnByValue\":true,\"expression\":"+new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(script)+"}");
                    if(!result.Contains("UI PASS"))throw new Exception(result);
                }
                File.WriteAllText(Path.Combine(data,"result.txt"),"UI PASS 1536x864 @125%, 1707x960 @150%, 1920x1080 @200%");
                Close();
            }catch(Exception ex){Fail(ex);}
        };
        web.Navigate(url+"/");
    }
    [STAThread] static void Main(string[] args){
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool test=args.Length==1&&args[0]=="--ui-test";
        bool first;
        using(var mutex=new System.Threading.Mutex(true,"Local\\LocalAIStudio"+(test?"Test":""),out first)){
            if(!first){MessageBox.Show("LocalAI Studio 已打开");return;}
            Application.Run(new StudioWindow(test));
        }
    }
}
