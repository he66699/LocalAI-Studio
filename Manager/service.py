"""Portable background controller for locally configured inference processes."""
import argparse
import hmac
import http.client
import ipaddress
import json
import os
from pathlib import Path
import re
import socket
import ssl
import subprocess
import contextlib
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler
from urllib.parse import urlsplit

import gateway
import hardware

ROOT = Path(__file__).resolve().parent.parent
BASALT = ROOT / 'Basalt'
PYTHON = BASALT / 'python' / 'python.exe'
SITE = BASALT / '.venv' / 'Lib' / 'site-packages'
LOCAL_PORT = 18088
ENGINE_PORT = 18080
CHAT_PORT = 18081
CREATE_NO_WINDOW = getattr(subprocess, 'CREATE_NO_WINDOW', 0)


def read_json(path):
    return json.loads(path.read_text('utf-8-sig'))


def json_request(port, path, payload=None, timeout=2, method=None):
    conn = http.client.HTTPConnection('127.0.0.1', port, timeout=timeout)
    try:
        body = None if payload is None else json.dumps(payload).encode()
        conn.request(method or ('GET' if body is None else 'POST'), path, body,
                     {'Content-Type': 'application/json'})
        with conn.getresponse() as response:
            if response.status != 200:
                return None
            return json.loads(response.read(2 * 1024 * 1024))
    except (OSError, ValueError, http.client.HTTPException):
        return None
    finally:
        conn.close()


def port_open(port):
    try:
        with socket.create_connection(('127.0.0.1', port), timeout=.3):
            return True
    except OSError:
        return False


def profile_path(data, name):
    if not isinstance(name, str) or not name.strip() or name.endswith(('.', ' ')):
        raise ValueError('配置名称无效')
    if re.search(r'[<>:"/\\|?*\x00-\x1f]', name) or len(name) > 128:
        raise ValueError('配置名称无效')
    folder = (data / 'profiles').resolve()
    path = (folder / (name + '.json')).resolve()
    if path.parent != folder or not path.is_file():
        raise ValueError('找不到所选配置')
    return path


def rooted(value):
    path = Path(value)
    return (ROOT / path).resolve()


def same_model(left, right):
    return Path(str(left)).stem.casefold() == Path(str(right)).stem.casefold()


def engine_command(cfg, data, name):
    kind = cfg.get('type', 'basalt')
    env = os.environ.copy()
    env['PYTHONUTF8'] = '1'
    scratch = data / 'tmp'
    scratch.mkdir(exist_ok=True)
    env.update(TMP=str(scratch), TEMP=str(scratch), HF_HOME=str(data / 'huggingface'),
               XDG_CACHE_HOME=str(data / 'cache'), OLLAMA_MODELS=str(data / 'ollama'))
    if kind == 'basalt':
        model = rooted(cfg['models'][0]['model'])
        if not model.is_file() or model.suffix.lower() != '.basalt':
            raise ValueError('找不到配置中的 Basalt 模型文件')
        if cfg['server']['host'] != '127.0.0.1' or cfg['server']['port'] != ENGINE_PORT:
            raise ValueError('Basalt 必须绑定 127.0.0.1:18080，以兼容 ChatboxLite')
        cfg['models'][0]['model'] = str(model)
        alias = cfg['models'][0].setdefault('alias', model.stem.removesuffix('-NVFP4'))
        cache = data / 'expert-profiles'
        cache.mkdir(exist_ok=True)
        options = cfg['engine']
        # Seed the writable cache from the configured file and keep original files read-only.
        if options.get('expert-profile-save'):
            import shutil
            sample = rooted(options.get('expert-profile') or options['expert-profile-save'])
            private = cache / (model.stem + '.prof')
            if not private.exists() and sample.is_file():
                shutil.copyfile(sample, private)
            options['expert-profile'] = str(private)
            options['expert-profile-save'] = str(private)
        runtime = data / 'runtime'
        temp = runtime / 'tmp'
        profile = runtime / 'profile'
        for folder in (temp / 'vision', profile / 'AppData' / 'Local', profile / 'AppData' / 'Roaming'):
            folder.mkdir(parents=True, exist_ok=True)
        config_file = runtime / 'model.json'
        # The selected configuration is snapshotted for this launch.
        config_file.write_text(json.dumps(cfg, ensure_ascii=False), encoding='utf8')
        env.update(TEMP=str(temp), TMP=str(temp), USERPROFILE=str(profile),
                   LOCALAPPDATA=str(profile / 'AppData' / 'Local'),
                   APPDATA=str(profile / 'AppData' / 'Roaming'),
                   BASALT_VISION_SCRATCH_DIR=str(temp / 'vision'),
                   CUDA_CACHE_DISABLE='1', CUDA_CACHE_PATH=str(runtime / 'cuda'),
                   PYTHONPATH=str(SITE), PATH=str(BASALT / 'cuda') + os.pathsep + env['PATH'])
        working = BASALT / 'engine'
        binary = working / 'bin' / 'basalt.exe'
        if not PYTHON.is_file() or not binary.is_file():
            raise ValueError('找不到 Basalt 推理程序或便携 Python')
        return kind, alias, [str(PYTHON), '-B', '-m', 'serve.server',
                                 '--engine-bin', str(binary), '--config', str(config_file)], working, env
    if kind == 'openai':
        binary = rooted(cfg['executable'])
        model = cfg['model']
        args = cfg['arguments']
        if not binary.is_file() or binary.suffix.lower() != '.exe':
            raise ValueError('找不到配置中的引擎 EXE')
        if not isinstance(args, list) or not all(isinstance(a, str) for a in args):
            raise ValueError('arguments 必须是字符串数组')
        if not isinstance(model, str) or not model.strip():
            raise ValueError('model 必须与引擎的 /v1/models 中的 ID 一致')
        cwd = rooted(cfg.get('workingDirectory') or binary.parent)
        return kind, model, [str(binary), *args], cwd, env
    raise ValueError('未知引擎类型')


class Runtime:
    def __init__(self, data):
        self.data = data
        self.changed = threading.Event()
        self.done = threading.Event()
        self.lock = threading.Lock()
        self.busy = False
        self.child = None
        self.chat = None
        self.legacy = None
        self.engine = None
        self.profile = ''
        self.model = ''
        self.message = '后台服务就绪'
        self.gateway_servers = []
        self.remote = None
        self.warnings = []
        self.last_protect = 0
        # Restrict each tree's lifetime to the controller, including on a controller crash.
        self.engine_job = None
        self.chat_job = None
        self.legacy_job = None

    def settings(self):
        return read_json(self.data / 'settings.json')

    def auth(self):
        return read_json(self.data / 'control.json')

    def note(self, msg):
        self.message = msg
        print(time.strftime('%Y-%m-%d %H:%M:%S'), msg, flush=True)

    def status(self):
        return dict(service='localai-manager', pid=os.getpid(), busy=self.busy,
                    profile=self.profile, engine=self.engine, model=self.model,
                    modelRunning=self.child is not None and self.child.poll() is None,
                    chatbox=self.chat is not None and self.chat.poll() is None,
                    legacy=self.legacy is not None and self.legacy.poll() is None,
                    gateways=[f'{s.server_address[0]}:{s.server_port}' for s in self.gateway_servers],
                    remote=self.remote.server_address[0] if self.remote else '',
                    message=self.message, warnings=self.warnings)

    def protection(self, before_start=False):
        from shutil import disk_usage
        pref = self.settings()
        rules = pref.get('rules') or {
            'ram': {'mode': pref.get('protect', '低'), 'limit': pref.get('ram', 92)},
            'temperature': {'mode': pref.get('protect', '低'), 'limit': pref.get('temp', 87)},
        }
        samples = {}
        if rules.get('ram', {}).get('mode', '关闭') != '关闭':
            samples['ram'] = hardware.ram().get('load')
        gpu_modes=('中','高') if before_start else ('低','中','高')
        if any(rules.get(k, {}).get('mode', '关闭') in gpu_modes for k in ('temperature', 'vram')):
            gpu={}
            if self.engine=='basalt' and self.child and self.child.poll() is None:
                info=(json_request(ENGINE_PORT,'/v1/status') or {}).get('machine',{}).get('gpu')
                if info and info.get('total_mib'):
                    gpu={'temperature':info.get('temp_c'),'used':info['used_mib'],'total':info['total_mib']}
            if not gpu and (self.engine!='basalt' or before_start or
                            any(rules.get(k,{}).get('mode')=='高' for k in ('temperature','vram'))):
                gpu=hardware.gpu()
            samples['temperature'] = gpu.get('temperature')
            if gpu.get('total'):
                samples['vram'] = gpu['used'] * 100 / gpu['total']
        if rules.get('disk', {}).get('mode', '关闭') != '关闭':
            samples['disk'] = disk_usage(self.data).free / 2**30
        hits = [key for key, value in samples.items() if value is not None and
                rules.get(key, {}).get('mode', '关闭') != '关闭' and
                (value <= rules[key]['limit'] if key == 'disk' else value >= rules[key]['limit'])]
        messages = [f"{k} {samples[k]:.1f} · {rules[k]['mode']}" for k in hits]
        if messages != self.warnings:
            new = set(hits) - {warning.split()[0] for warning in self.warnings}
            if new:
                self.note('资源保护：' + ', '.join(messages))
            self.warnings = messages
        action = '中' if before_start else '高'
        modes = ('中', '高') if action == '中' else ('高',)
        return any(rules[k]['mode'] in modes for k in hits)

    def launch(self, args, cwd, env, label):
        log_folder = self.data / 'logs'
        log_folder.mkdir(exist_ok=True)
        log = log_folder / (label + '.log')
        if log.exists() and log.stat().st_size > 2**20:
            os.replace(log, log.with_suffix('.log.bak'))
        with log.open('ab', buffering=0) as sink:
            job = hardware.Job()
            process = subprocess.Popen(args, cwd=cwd, env=env, stdin=subprocess.DEVNULL,
                                       stdout=sink, stderr=sink, creationflags=CREATE_NO_WINDOW)
            try:
                job.assign(process)
            except OSError:
                process.kill()
                process.wait()
                job.close()
                raise
        return process, job

    def engine_ready(self, kind, model):
        if kind == 'basalt':
            state = json_request(ENGINE_PORT, '/v1/status')
            return state and state.get('service') == 'basalt' and state.get('loaded') and same_model(state.get('model'), model)
        result = json_request(ENGINE_PORT, '/v1/models')
        return bool(result and any(m.get('id') == model for m in result.get('data', [])))

    def run_engine(self, name, cfg=None):
        if port_open(ENGINE_PORT):
            raise ValueError('18080 已由其他服务监听，请通过原入口停止该服务')
        cfg = cfg if cfg is not None else read_json(profile_path(self.data, name))
        kind, model, args, cwd, env = engine_command(cfg, self.data, name)
        self.note('正在加载 ' + name)
        self.engine, self.model, self.profile = kind, model, name
        self.child, self.engine_job = self.launch(args, cwd, env, 'inference')
        deadline = time.monotonic() + 300
        try:
            while time.monotonic() < deadline:
                if self.child.poll() is not None:
                    raise RuntimeError(f'引擎退出，代码 {self.child.returncode}，见 inference.log')
                if self.engine_ready(kind, model):
                    self.running_config = cfg
                    self.note('模型就绪 ' + model)
                    return
                if self.protection():
                    raise RuntimeError('资源保护在加载时触发')
                time.sleep(2)
            raise RuntimeError(f'等待模型 {model} 就绪超时，见 inference.log')
        except Exception:
            self.stop_engine(graceful=False)
            raise

    def stop_engine(self, graceful=True):
        if self.child and self.child.poll() is None and graceful and self.engine == 'basalt':
            json_request(ENGINE_PORT, '/unload', {}, timeout=12)
        self.stop_child('child', 'engine_job')
        self.engine, self.model, self.profile = None, '', ''
        hardware.release_gpu()

    def stop_child(self, field, job_field):
        process, job = getattr(self, field), getattr(self, job_field)
        if job:
            job.close()
        if process:
            if process.poll() is None and os.name != 'nt':
                process.terminate()
            process.wait(timeout=10)
        setattr(self, field, None)
        setattr(self, job_field, None)

    def chatbox(self):
        if self.chat and self.chat.poll() is None:
            return
        folder = ROOT / 'ChatboxLite'
        if port_open(CHAT_PORT):
            raise RuntimeError('ChatboxLite 端口 18081 已被占用')
        if not (folder / 'web' / 'index.html').is_file():
            raise RuntimeError('找不到 ChatboxLite 的 web/index.html')
        args = [str(PYTHON), '-I', '-B', str(folder / 'server.py')]
        self.chat, self.chat_job = self.launch(args, folder, os.environ.copy(), 'chatbox')
        for _ in range(30):
            if port_open(CHAT_PORT):
                self.note('ChatboxLite 就绪')
                return
            if self.chat.poll() is not None:
                break
            time.sleep(.2)
        self.stop_child('chat', 'chat_job')
        raise RuntimeError('ChatboxLite 启动失败，见 chatbox.log')

    def legacy_lan(self):
        if self.legacy and self.legacy.poll() is None:
            return
        folder = ROOT / 'BasaltLan'
        cfg = read_json(folder / 'config.json')
        args = [str(PYTHON), '-I', '-B', str(folder / 'server.py')]
        self.legacy, self.legacy_job = self.launch(args, folder, os.environ.copy(), 'legacy-lan')
        for _ in range(20):
            try:
                with socket.create_connection((cfg['address'], cfg['port']), timeout=.3):
                    self.note('原有 BasaltLan 就绪')
                    return
            except OSError:
                if self.legacy.poll() is not None:
                    break
                time.sleep(.25)
        self.stop_child('legacy', 'legacy_job')
        raise RuntimeError('原有 BasaltLan 启动失败，见 legacy-lan.log')

    def start(self, name, switch):
        # Resolve the selected configuration before touching the current model.
        cfg = read_json(profile_path(self.data, name))
        kind = cfg.get('type', 'basalt')
        if kind == 'openai' and not rooted(cfg['executable']).is_file():
            raise ValueError('找不到配置中的引擎 EXE')
        if kind == 'basalt' and not rooted(cfg['models'][0]['model']).is_file():
            raise ValueError('找不到配置中的模型文件')
        if self.protection(before_start=True):
            raise RuntimeError('资源保护已限制启动')
        pref = self.settings()
        if self.child and self.child.poll() is None:
            if not switch:
                if name != self.profile:
                    raise RuntimeError('当前运行其他配置，请使用切换')
                return
            previous, old = self.profile, self.running_config
            if pref.get('switch', '等待空闲') == '等待空闲' and not self.wait_idle():
                raise RuntimeError('仍有进行中的推理，已保留现有模型')
            self.stop_engine()
            try:
                self.run_engine(name, cfg)
            except Exception as exc:
                if pref.get('switchRollback', True) and not self.protection(before_start=True):
                    try:
                        self.run_engine(previous, old)
                    except Exception as restore:
                        raise RuntimeError(f'切换失败：{exc}，恢复失败：{restore}') from restore
                    raise RuntimeError(f'切换失败：{exc}，已恢复 {previous}') from exc
                raise
        else:
            self.stop_engine(graceful=False)
            self.run_engine(name, cfg)
        if pref.get('startGateway') and not self.gateway_servers:
            self.start_gateway()
        if pref.get('startChat', True):
            self.chatbox()
        if pref.get('startLegacy', False):
            self.legacy_lan()

    def wait_idle(self):
        if self.engine != 'basalt':
            return gateway.activity() == 0
        for _ in range(30):
            status = json_request(ENGINE_PORT, '/v1/status')
            if status is not None and not status.get('activity', {}).get('in_flight') and gateway.activity() == 0:
                return True
            time.sleep(1)
        return False

    def stop_gateway(self):
        self.shutdown_servers(self.gateway_servers)
        self.gateway_servers = []

    @staticmethod
    def shutdown_servers(servers):
        for server in servers:
            server.server_close()
            server.shutdown()

    def start_gateway(self):
        desired = gateway.bindings(gateway.config())
        if not desired:
            raise ValueError('没有启用的 API 分类')
        previous = {s.server_address: s for s in self.gateway_servers}
        kept = [previous[addr] for addr in desired if addr in previous]
        old = [s for s in self.gateway_servers if s not in kept]
        changed = [s for s in old if any(port == s.server_port for _, port in desired)]
        self.shutdown_servers(changed)
        added = []
        try:
            for address in desired:
                if address not in previous:
                    added.append(gateway.Server(address, gateway.Gateway))
        except OSError:
            for server in added:
                server.server_close()
            self.gateway_servers = [s for s in self.gateway_servers if s not in changed]
            for server in changed:
                try:
                    self.gateway_servers.append(self.serve(gateway.Server(server.server_address, gateway.Gateway)))
                except OSError as error:
                    self.note(f'无法恢复监听 {server.server_address}: {error}')
            raise
        self.shutdown_servers(s for s in old if s not in changed)
        self.gateway_servers = kept + [self.serve(server) for server in added]
        self.note('分类网关就绪')

    @staticmethod
    def serve(server):
        threading.Thread(target=server.serve_forever, args=(1,), daemon=True).start()
        return server

    def apply_remote(self):
        cfg = self.auth()
        remote = cfg.get('remote', {})
        if not remote.get('enabled'):
            if self.remote:
                self.shutdown_servers([self.remote])
                self.remote = None
            return
        settings = remote['address'], int(remote['port'])
        address = ipaddress.IPv4Address(settings[0])
        network = ipaddress.IPv4Network(remote['network'], strict=False)
        if address.is_unspecified or address not in network or settings[1] in (LOCAL_PORT, ENGINE_PORT, CHAT_PORT):
            raise ValueError('远程监听地址或端口无效')
        if len(remote.get('key', '')) < 32 or remote['key'] == cfg['key']:
            raise ValueError('远程管理必须使用独立密钥')
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.minimum_version = ssl.TLSVersion.TLSv1_2
        context.load_cert_chain(remote['certificate'], remote['privateKey'])
        if self.remote and self.remote.server_address == settings:
            self.remote.tls = context
            return
        listener = control_server(self, settings, remote=True)
        listener.tls = context
        if self.remote:
            self.shutdown_servers([self.remote])
        self.remote = self.serve(listener)

    def schedule(self, action, args):
        with self.lock:
            if self.busy:
                raise RuntimeError('上一项操作尚未完成')
            self.busy = True
            self.note('正在执行 ' + action)

        def run():
            try:
                if action in ('start', 'switch'):
                    self.start(args['profile'], action == 'switch')
                elif action == 'stop':
                    self.stop_engine()
                elif action == 'gateway':
                    self.start_gateway() if args['enabled'] else self.stop_gateway()
                elif action == 'chatbox':
                    self.chatbox() if args['enabled'] else self.stop_child('chat', 'chat_job')
                elif action == 'configure':
                    self.apply_remote()
                elif action == 'exit':
                    self.stop_child('legacy', 'legacy_job')
                    self.stop_child('chat', 'chat_job')
                    self.stop_gateway()
                    self.stop_engine()
                    self.done.set()
                elif action == 'protect':
                    self.stop_engine(graceful=False)
                self.note('完成 ' + action + (' · ' + self.model if self.model else ''))
            except (OSError, ValueError, KeyError, RuntimeError, subprocess.SubprocessError) as exc:
                self.note(f'操作失败 {action}：{exc}')
            finally:
                with self.lock:
                    self.busy = False
                self.changed.set()

        threading.Thread(target=run, daemon=True).start()

    def monitor(self):
        while not self.done.is_set():
            if self.child and self.child.poll() is not None and not self.busy:
                self.note(f'推理进程退出，代码 {self.child.returncode}，见 inference.log')
                self.stop_engine(graceful=False)
            if self.child and not self.busy:
                try:
                    if self.protection():
                        self.schedule('protect', {})
                except (OSError, ValueError, KeyError, RuntimeError) as exc:
                    self.note('资源采样失败：' + str(exc))
            self.changed.wait(10 if self.child else 60)
            self.changed.clear()


class Control(BaseHTTPRequestHandler):
    def setup(self):
        self.request.settimeout(8)
        if self.server.tls:
            self.request = self.server.tls.wrap_socket(self.request, server_side=True)
            self.connection = self.request
        super().setup()

    def log_message(self, *args):
        pass

    def reply(self, status, data):
        body = json.dumps(data, ensure_ascii=False).encode()
        self.send_response(status)
        self.send_header('Content-Type', 'application/json; charset=utf-8')
        self.send_header('Content-Length', str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        self.handle_control(False)

    def do_POST(self):
        self.handle_control(True)

    def handle_control(self, post):
        runtime = self.server.runtime
        try:
            cfg = runtime.auth()
            if self.server.remote:
                remote = cfg.get('remote', {})
                if not remote.get('enabled') or ipaddress.ip_address(self.client_address[0]) not in ipaddress.ip_network(remote['network'], strict=False):
                    return self.reply(403, {'error': 'network'})
                key = remote['key']
            else:
                key = cfg['key']
            if len(key) < 32 or not hmac.compare_digest(self.headers.get('Authorization', '').encode(), ('Bearer ' + key).encode()):
                return self.reply(401, {'error': 'authorization'})
            action = urlsplit(self.path).path
            if not post and action == '/control/status':
                return self.reply(200, runtime.status())
            if not post and action == '/control/profiles':
                names = sorted(f.stem for f in (runtime.data / 'profiles').glob('*.json'))
                return self.reply(200, {'profiles': names})
            name = action.removeprefix('/control/')
            allowed = ('start', 'switch', 'stop', 'gateway', 'chatbox')
            if not self.server.remote:
                allowed += ('configure', 'exit')
            if not post or not action.startswith('/control/') or name not in allowed:
                return self.reply(404, {'error': 'endpoint'})
            size = int(self.headers.get('Content-Length', 0))
            if not 1 <= size <= 8192:
                return self.reply(400, {'error': 'body size'})
            args = json.loads(self.rfile.read(size))
            if name in ('start', 'switch'):
                profile_path(runtime.data, args['profile'])
            if name in ('gateway', 'chatbox') and type(args['enabled']) is not bool:
                raise ValueError('enabled 必须是布尔值')
            runtime.schedule(name, args)
            self.reply(202, {'accepted': True})
        except RuntimeError as exc:
            self.reply(409, {'error': str(exc)})
        except (ValueError, KeyError, TypeError):
            self.reply(400, {'error': 'configuration or request'})
        except OSError:
            self.reply(503, {'error': 'unavailable'})


def control_server(runtime, address, remote=False):
    server = gateway.Server(address, Control)
    server.runtime, server.remote, server.tls = runtime, remote, None
    return server


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--data', type=Path, default=gateway.DATA)
    parser.add_argument('--port', type=int, default=LOCAL_PORT)
    parser.add_argument('--log', action='store_true')
    options = parser.parse_args()
    gateway.DATA = options.data.resolve()
    gateway.DB = gateway.DATA / 'usage.db'
    temp = gateway.DATA / 'tmp'
    temp.mkdir(exist_ok=True)
    os.environ.update(TEMP=str(temp), TMP=str(temp))
    if options.log:
        logfile = gateway.DATA / 'service.log'
        if logfile.exists() and logfile.stat().st_size > 2**20:
            os.replace(logfile, logfile.with_suffix('.log.bak'))
        with logfile.open('a', encoding='utf8', buffering=1) as log:
            with contextlib.redirect_stdout(log), contextlib.redirect_stderr(log):
                try:
                    serve(options.port)
                except Exception as exc:
                    print(f'服务退出：{exc}', flush=True)
                    return 1
    else:
        serve(options.port)
    return 0


def serve(port):
    runtime = Runtime(gateway.DATA)
    server = control_server(runtime, ('127.0.0.1', port))
    runtime.serve(server)
    try:
        try:
            runtime.apply_remote()
        except (OSError, ValueError, KeyError) as exc:
            runtime.note('远程管理未启动：' + str(exc))
        runtime.monitor()
    finally:
        runtime.stop_gateway()
        runtime.shutdown_servers([s for s in (server, runtime.remote) if s])
        for proc, job in [('child', 'engine_job'), ('chat', 'chat_job'), ('legacy', 'legacy_job')]:
            runtime.stop_child(proc, job)


if __name__ == '__main__':
    raise SystemExit(main())
