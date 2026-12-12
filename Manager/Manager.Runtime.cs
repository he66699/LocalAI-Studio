using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Diagnostics;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using System.Runtime.InteropServices;
using D = System.Collections.Generic.Dictionary<string,object>;

partial class Manager
{
    static string ControlFile { get { return Path.Combine(dir, "control.json"); } }
    static string Py { get { return Path.Combine(root, @"Basalt\python\python.exe"); } }
    static string HealthCommand = "-NoProfile -NonInteractive -Command " +
        "\"$ErrorActionPreference='Stop'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; " +
        "Get-PhysicalDisk | ForEach-Object { $disk=$_; try { $r=Get-StorageReliabilityCounter -PhysicalDisk $disk -ErrorAction Stop } catch { $r=$null }; " +
        "[pscustomobject]@{ Name=$disk.FriendlyName; Media=$disk.MediaType; Health=$disk.HealthStatus; Status=$disk.OperationalStatus; " +
        "TemperatureC=$r.Temperature; WearPct=$r.Wear; PowerOnHours=$r.PowerOnHours; ReadErrors=$r.ReadErrorsTotal; WriteErrors=$r.WriteErrorsTotal } } | Format-List\"";
    const int ControlPort = 18088;
    string stats = "", background = "未运行";
    int servicePid;
    bool reportedService;
    System.Windows.Forms.Timer trayCompact;
    [DllImport("psapi.dll")] static extern bool EmptyWorkingSet(IntPtr process);

    static bool IsBasalt(D config) { return TextOf(config, "type") != "openai"; }

    static string Rooted(string path)
    {
        return Path.GetFullPath(Path.Combine(root, path));
    }

    static string Tail(string path)
    {
        if (!File.Exists(path)) return "";
        using(var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            file.Position = Math.Max(0, file.Length - 12000);
            using(var reader = new StreamReader(file)) return reader.ReadToEnd();
        }
    }

    static ProcessStartInfo StartInfo(string file, string args)
    {
        var info = new ProcessStartInfo(file, args) {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true
        };
        string temp = Path.Combine(dir, "tmp");
        Directory.CreateDirectory(temp);
        info.EnvironmentVariables["TEMP"] = temp;
        info.EnvironmentVariables["TMP"] = temp;
        info.EnvironmentVariables["PYTHONUTF8"] = "1";
        return info;
    }

    static string RunCommand(string file, string args, int timeout)
    {
        var info = StartInfo(file, args);
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        info.StandardOutputEncoding = Encoding.UTF8;
        info.StandardErrorEncoding = Encoding.UTF8;
        using(var process = Process.Start(info))
        {
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(timeout))
            {
                try { process.Kill(); } catch (InvalidOperationException) { }
                throw new InvalidOperationException("命令执行超时");
            }
            string output = (stdout.Result + "\r\n" + stderr.Result).Trim();
            if (process.ExitCode != 0)
                throw new InvalidOperationException("命令返回 " + process.ExitCode + "\r\n" + output);
            return output;
        }
    }

    void OnUi(Action action)
    {
        if (!IsDisposed && IsHandleCreated)
        {
            try { BeginInvoke(action); }
            catch (InvalidOperationException) { }
        }
    }

    void Work(Func<string> action, string category = "", bool quit = false)
    {
        if (busy) throw new InvalidOperationException("上一项操作尚未结束");
        busy = true;
        state.Text = "   正在执行…";
        Task.Run(() =>
        {
            string result;
            bool success = true;
            try { result = action(); }
            catch (Exception e) { result = e.Message; success = false; }
            if (result.Length > 12000) result = result.Substring(result.Length - 12000);
            OnUi(() =>
            {
                busy = false;
                last = result;
                if (category == "stats") stats = result;
                if (quit && success) { exiting = true; Close(); return; }
                if (page == pages[9] || page == pages[10]) Go(page);
                state.Text = "   " + (success ? result.Split('\n').FirstOrDefault() : "操作失败 · " + result.Split('\n').FirstOrDefault());
                if (!success && Visible) MessageBox.Show(result, Text);
                Sample();
            });
        });
    }

    void Run(string file, string args) { Work(() => RunCommand(file, args, 30000)); }

    void Python(string command)
    {
        string args = "-X utf8 -B " + Q(Path.Combine(home, "gateway.py")) + " " + command + " --data " + Q(dir.TrimEnd('\\'));
        Work(() => RunCommand(Py, args, command == "index" ? 600000 : 30000), command);
    }

    static D LocalRequest(int port, string path, string key = null, object payload = null, int timeout = 900)
    {
        var request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + path);
        request.Proxy = null;
        request.Timeout = timeout;
        request.ReadWriteTimeout = timeout;
        request.KeepAlive = false;
        request.AllowAutoRedirect = false;
        if (key != null) request.Headers[HttpRequestHeader.Authorization] = "Bearer " + key;
        var serializer = new JavaScriptSerializer{MaxJsonLength=js.MaxJsonLength};
        if (payload != null)
        {
            request.Method = "POST";
            request.ContentType = "application/json";
            var bytes = Encoding.UTF8.GetBytes(serializer.Serialize(payload));
            request.ContentLength = bytes.Length;
            using(var stream = request.GetRequestStream()) stream.Write(bytes, 0, bytes.Length);
        }
        using(var response = request.GetResponse())
        using(var reader = new StreamReader(response.GetResponseStream()))
            return (D)serializer.DeserializeObject(reader.ReadToEnd());
    }

    static D Status(int port, string key)
    {
        try { return LocalRequest(port, "/control/status", key); }
        catch (WebException e)
        {
            if (e.Response != null) e.Response.Dispose();
            if (e.Status != WebExceptionStatus.ConnectFailure && e.Status != WebExceptionStatus.Timeout &&
                e.Status != WebExceptionStatus.ConnectionClosed && e.Status != WebExceptionStatus.ReceiveFailure)
                throw new InvalidOperationException("后台端口响应异常，请检查端口占用或本机管理密钥");
            return null;
        }
    }

    static void EnsureService(string key)
    {
        if (Status(ControlPort, key) != null) return;
        var info = StartInfo(Py, "-X utf8 -B " + Q(Path.Combine(home, "service.py")) +
            " --data " + Q(dir.TrimEnd('\\')) + " --log");
        using(var process = Process.Start(info))
        {
            for(int attempt = 0; attempt < 40; attempt++)
            {
                if (Status(ControlPort, key) != null) return;
                if (process.HasExited) break;
                Thread.Sleep(150);
            }
        }
        throw new InvalidOperationException("后台服务启动失败\r\n" + Tail(Path.Combine(dir, "service.log")));
    }

    static string ExecuteControl(string action, object args, bool launch)
    {
        string key = TextOf(ReadConfig(ControlFile), "key");
        if (launch) EnsureService(key);
        else if (Status(ControlPort, key) == null) return "后台服务已停止";
        try { LocalRequest(ControlPort, "/control/" + action, key, args, 3500); }
        catch (WebException e)
        {
            if (e.Response != null)
            {
                using (e.Response)
                using (var reader = new StreamReader(e.Response.GetResponseStream()))
                    throw new InvalidOperationException(reader.ReadToEnd());
            }
            throw;
        }
        var deadline = DateTime.UtcNow.AddMinutes(11);
        while(DateTime.UtcNow < deadline)
        {
            var status = Status(ControlPort, key);
            if (status == null)
            {
                if (action == "exit") return "后台服务已停止";
                throw new InvalidOperationException("后台进程已退出，请查看运行日志");
            }
            if (!Convert.ToBoolean(status["busy"]))
            {
                string message = TextOf(status, "message");
                if (message.StartsWith("操作失败")) throw new InvalidOperationException(message);
                if (action != "exit") return message;
            }
            Thread.Sleep(1000);
        }
        throw new TimeoutException("后台操作等待超时，请查看运行日志");
    }

    void Control(string action, object payload, bool launch = true)
    {
        Work(() => ExecuteControl(action, payload, launch));
    }

    void Start(bool restart)
    {
        if (busy) return;
        Validate(ReadConfig(Profile(active)));
        if (restart && TextOf(pref, "switchConfirm") != "False" && !Ask("切换到所选模型配置？")) return;
        Control(restart ? "switch" : "start", new {profile=active});
    }

    void Stop()
    {
        if (Ask("停止管理器启动的模型？")) Control("stop", new D(), false);
    }

    void RunGateway() { Control("gateway", new {enabled=true}); }
    void StopGateway() { Control("gateway", new {enabled=false}, false); }

    void ExitAfterStop()
    {
        if (!busy && Ask("停止后台及其启动的本地服务，然后退出？"))
            Work(() => ExecuteControl("exit", new D(), false), quit: true);
    }

    static string GiB(ulong bytes) { return (bytes / 1073741824.0).ToString("0.0") + " GiB"; }

    void RefreshStatus()
    {
        if (summary.IsDisposed) return;
        var memory = new Mem();
        GlobalMemoryStatusEx(memory);
        using(var process = Process.GetCurrentProcess())
            summary.Text = "模型  " + api + "\r\n后台  " + background + "\r\nCPU  " + cpu.ToString("0.0") +
                "%    RAM  " + GiB(memory.total-memory.free) + " / " + GiB(memory.total) +
                "    界面工作集  " + (process.WorkingSet64 / 1048576) + " MiB\r\nGPU  " + gpu + "\r\n" + io;
    }

    void SetInterval()
    {
        timer.Interval = Visible ? Math.Max(3, Math.Min(300, Convert.ToInt32(pref["interval"]))) * 1000 : 60000;
    }

    void HideToTray()
    {
        Hide();
        SetInterval();
        if(trayCompact==null)
        {
            trayCompact=new System.Windows.Forms.Timer{Interval=3500};
            trayCompact.Tick+=(sender,args)=>
            {
                trayCompact.Stop();
                if(!Visible)
                {
                    using(var process=Process.GetCurrentProcess()) EmptyWorkingSet(process.Handle);
                }
            };
        }
        trayCompact.Start();
    }

    void Sample()
    {
        if (checking) return;
        checking = true;
        bool measureDisk = Visible && page == pages[7];
        bool inspectExternal = Visible;
        bool measureGpu = measureDisk;
        Task.Run(() =>
        {
            string hardwareInfo = gpu, diskInfo = io, model = "未连接", service = "未运行", message = "";
            int pid = 0;
            try
            {
                ulong idle, kernel, user;
                if (GetSystemTimes(out idle, out kernel, out user))
                {
                    double elapsed = (double)(kernel-cpuKernel) + (user-cpuUser);
                    if (cpuKernel > 0 && elapsed > 0) cpu = 100 * (1-(idle-cpuIdle)/elapsed);
                    cpuIdle=idle; cpuKernel=kernel; cpuUser=user;
                }
                var status = Status(ControlPort, TextOf(ReadConfig(ControlFile), "key"));
                if (status != null)
                {
                    pid = Convert.ToInt32(status["pid"]);
                    service = "PID " + pid + "    分类 API " + ((object[])status["gateways"]).Length +
                        "    ChatboxLite " + (Convert.ToBoolean(status["chatbox"]) ? "运行中" : "未运行");
                    model = TextOf(status, "model");
                    if (model == "") model = "未运行";
                    if (Convert.ToBoolean(status["busy"])) model += " · 操作进行中";
                    message = TextOf(status, "message");
                    var warnings = (object[])status["warnings"];
                    if (warnings.Length > 0) message = "资源保护  " + String.Join(" / ", warnings);
                }
                else if (inspectExternal)
                {
                    try
                    {
                        var statusLegacy = LocalRequest(18080, "/v1/status");
                        if (TextOf(statusLegacy, "service") == "basalt")
                            model = TextOf(statusLegacy, "model") + " · 外部启动";
                    }
                    catch (WebException error) { if(error.Response!=null)error.Response.Dispose(); }
                }
                if (measureGpu) hardwareInfo = ReadGpu();
                else if(hardwareInfo=="等待采样")hardwareInfo="在硬件与磁盘页面查看";
                if (measureDisk) diskInfo = ReadDisks();
            }
            catch (Exception exc) { message = exc.Message; }
            OnUi(() =>
            {
                checking=false; gpu=hardwareInfo; io=diskInfo; api=model; background=service;
                servicePid=pid;
                if (page==pages[0]||page==pages[7]) RefreshStatus();
                if (!busy && message!="") state.Text="   "+message;
                if (!Visible&&message.StartsWith("资源保护")&&!reportedService)
                    tray.ShowBalloonTip(4000,Text,message,ToolTipIcon.Warning);
                reportedService=message.StartsWith("资源保护");
            });
        });
    }
}
