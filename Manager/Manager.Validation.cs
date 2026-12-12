using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using D = System.Collections.Generic.Dictionary<string,object>;

partial class Manager
{
    [DllImport("user32.dll")]
    static extern bool PrintWindow(IntPtr window,IntPtr dc,uint flags);
    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr window,uint message,IntPtr wParam,IntPtr lParam);

    void CheckWindowFrame()
    {
        if(Environment.OSVersion.Version.Build>=22000)
        {
            int caption;
            if(DwmGetWindowAttribute(Handle,FrameAttribute.Caption,out caption,sizeof(int))!=0||caption!=FrameCaption)
                throw new Exception("深色窗口标题栏未生效");
        }
        const uint systemCommand=0x0112, hitTest=0x0084;
        SendMessage(Handle,systemCommand,new IntPtr(0xF030),IntPtr.Zero);
        if(WindowState!=FormWindowState.Maximized)throw new Exception("标题栏最大化失败");
        SendMessage(Handle,systemCommand,new IntPtr(0xF120),IntPtr.Zero);
        if(WindowState!=FormWindowState.Normal)throw new Exception("标题栏还原失败");
        SendMessage(Handle,systemCommand,new IntPtr(0xF020),IntPtr.Zero);
        if(WindowState!=FormWindowState.Minimized)throw new Exception("标题栏最小化失败");
        SendMessage(Handle,systemCommand,new IntPtr(0xF120),IntPtr.Zero);
        var origin=PointToScreen(System.Drawing.Point.Empty);
        int x=origin.X+Width/2;
        int y=origin.Y-(origin.Y-Top)/2;
        if(SendMessage(Handle,hitTest,IntPtr.Zero,new IntPtr((y<<16)|(x&0xffff))).ToInt32()!=2)
            throw new Exception("标题栏拖动区域不可用");
        if(SendMessage(Handle,hitTest,IntPtr.Zero,new IntPtr(((Top+Height/2)<<16)|((Left+2)&0xffff))).ToInt32()!=10)
            throw new Exception("窗口缩放边缘不可用");
    }

    static void UseData(string path)
    {
        dir=Path.GetFullPath(path).TrimEnd('\\')+"\\";
        profiles=Path.Combine(dir,"profiles")+"\\";
        gateway=Path.Combine(dir,"gateway.json");
        settings=Path.Combine(dir,"settings.json");
        string tmp=Path.Combine(dir,"tmp");
        Directory.CreateDirectory(tmp);
        Environment.SetEnvironmentVariable("TEMP",tmp);
        Environment.SetEnvironmentVariable("TMP",tmp);
    }

    static int SelfTest(string path)
    {
        UseData(path);
        string report=Path.Combine(dir,"ui-test.log");
        try
        {
            Application.EnableVisualStyles();
            Init();
            using(var form=new Manager())
            {
                form.Show();
                Application.DoEvents();
                using(var preview=new System.Drawing.Bitmap(form.Width,form.Height))
                {
                    DwmFlush();
                    using(var graphics=System.Drawing.Graphics.FromImage(preview))
                    {
                        IntPtr dc=graphics.GetHdc();
                        try
                        {
                            if(!PrintWindow(form.Handle,dc,2))throw new Exception("窗口截图失败");
                        }
                        finally { graphics.ReleaseHdc(dc); }
                    }
                    preview.Save(Path.Combine(dir,"preview.png"),System.Drawing.Imaging.ImageFormat.Png);
                }
                form.CheckWindowFrame();
                foreach(string name in form.pages)
                {
                    form.Go(name);
                    Application.DoEvents();
                    if(form.body.Controls.Count<2)throw new Exception("页面未创建 "+name);
                }
                foreach(string tier in new[]{"基础","进阶","专家"})form.ParametersPage(tier);
                var withoutDefault=ReadConfig(gateway);
                withoutDefault["routes"]=Routes(withoutDefault).Where(route=>TextOf(route,"name")!="默认").ToArray();
                SaveGateway(withoutDefault);
                form.AddDefaultRoute(withoutDefault);
                var restoredGateway=ReadConfig(gateway);
                if(Routes(restoredGateway).Count(route=>TextOf(route,"name")=="默认"&&TextOf(route,"prefix")=="")!=1)
                    throw new Exception("默认组别恢复失败");
                var initial=ReadConfig(Profile(form.active));
                form.Validate(initial);
                var output=Path.Combine(dir,"export.json");
                form.ExportPreset(Profile(form.active),output);
                form.Validate(ReadConfig(output));
                Save(output,new D{{"changed",true}});
                form.Validate(ReadConfig(output+".bak"));
                File.Copy(Profile(form.active),Profile("验收副本"));
                form.Choose("验收副本");
                if(TextOf(ReadConfig(settings),"profile")!="验收副本")throw new Exception("预设选择保存失败");
                string device=form.ReadDisks();
                System.Threading.Thread.Sleep(110);
                device=form.ReadDisks();
                string health;
                try { health=ReadSsdHealth(); }
                catch(Exception error) { health=error.Message; }
                File.WriteAllText(Path.Combine(dir,"hardware-test.log"),ReadGpu()+"\r\n"+device+"\r\n"+health,Encoding.UTF8);
                form.Close();
                if(form.Visible||!form.tray.Visible)throw new Exception("关闭窗口未进入托盘");
                form.Restore();
                if(!form.Visible)throw new Exception("托盘恢复失败");
                form.exiting=true;
                form.Close();
            }
            File.WriteAllText(report,"PASS window frame, caption buttons, drag and resize hit tests, 12 pages, 3 tiers, presets, default API group restore and tray restore",Encoding.UTF8);
            return 0;
        }
        catch(Exception error)
        {
            File.WriteAllText(report,error.ToString(),Encoding.UTF8);
            return 1;
        }
    }

    static int Measure(string[] args)
    {
        if(args.Length!=4)return 2;
        int seconds=Int32.Parse(args[3]);
        UseData(args[1]);
        string mode=args[2];
        Application.EnableVisualStyles();
        Init();
        var report=new StringBuilder("second,ui_ws,ui_private,ui_cpu_ms,service_ws,service_private,service_cpu_ms\r\n");
        using(var form=new Manager())
        using(var sample=new Timer{Interval=1000})
        using(var current=Process.GetCurrentProcess())
        {
            int elapsed=0;
            form.Shown+=(sender,eventArgs)=>
            {
                if(mode=="monitor")form.Go(form.pages[7]);
                if(mode=="tray")form.Close();
                sample.Start();
            };
            sample.Tick+=(sender,eventArgs)=>
            {
                if(elapsed>=5)
                {
                    current.Refresh();
                    long serviceWs=0,servicePrivate=0;
                    double serviceCpu=0;
                    if(form.servicePid>0)
                    {
                        try {
                            using(var service=Process.GetProcessById(form.servicePid))
                            {
                                serviceWs=service.WorkingSet64;servicePrivate=service.PrivateMemorySize64;
                                serviceCpu=service.TotalProcessorTime.TotalMilliseconds;
                            }
                        } catch(ArgumentException) { }
                    }
                    report.AppendFormat(CultureInfo.InvariantCulture,"{0},{1},{2},{3},{4},{5},{6}\r\n",
                        elapsed,current.WorkingSet64,current.PrivateMemorySize64,current.TotalProcessorTime.TotalMilliseconds,
                        serviceWs,servicePrivate,serviceCpu);
                }
                if(++elapsed>seconds+5){form.exiting=true;form.Close();}
            };
            Application.Run(form);
        }
        File.WriteAllText(Path.Combine(dir,"perf-"+mode+".csv"),report.ToString(),Encoding.UTF8);
        return 0;
    }
}
