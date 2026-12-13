"""LocalAI Studio desktop service and OpenAI-compatible gateway."""
import argparse
import hmac
import http.client
import ipaddress
import socket
from socketserver import TCPServer
import json
import mimetypes
import os
import secrets
import sqlite3
import threading
import time
from contextlib import closing
from http.server import BaseHTTPRequestHandler,ThreadingHTTPServer
from pathlib import Path
from urllib.parse import urlsplit,parse_qs
from store import Store,assemble
from models import Models,HERE

class Fault(Exception):
    def __init__(self,code,message):
        self.code=code
        super().__init__(message)

def lan_addresses():
    networks = [ipaddress.ip_network(cidr) for cidr in ("10.0.0.0/8","172.16.0.0/12","192.168.0.0/16")]
    try:
        hosts = socket.gethostbyname_ex(socket.gethostname())[2]
    except OSError:
        return []
    return sorted({ip for ip in hosts if any(ipaddress.ip_address(ip) in net for net in networks)})


def ipv6_addresses():
    try:
        entries = socket.getaddrinfo(socket.gethostname(), None, socket.AF_INET6, socket.SOCK_STREAM)
    except OSError:
        return []
    addresses = {ipaddress.IPv6Address(entry[4][0]) for entry in entries}
    ula = ipaddress.ip_network("fc00::/7")
    global_unicast = ipaddress.ip_network("2000::/3")
    return sorted(str(ip) for ip in addresses if ip in ula or ip in global_unicast)


class LanListener(ThreadingHTTPServer):
    def server_bind(self):
        # Binding a numeric address requires no reverse DNS lookup.
        TCPServer.server_bind(self)
        self.server_name, self.server_port = self.server_address[:2]


class IPv6Listener(LanListener):
    address_family = socket.AF_INET6

    def server_bind(self):
        self.socket.setsockopt(socket.IPPROTO_IPV6, socket.IPV6_V6ONLY, 1)
        super().server_bind()


class LanGateway:
    def __init__(self, owner, data):
        self.owner = owner
        self.path = data / "lan.json"
        self.lock = threading.RLock()
        self.listeners = {}
        self.config = dict(address="", port=owner.server_port, groups=[], enabled=False,
                           address6="", port6=owner.server_port, enabled6=False)
        self.warning = ""
        if self.path.exists():
            try:
                saved = json.loads(self.path.read_text(encoding="utf8"))
                try:
                    self.apply(saved, persist=False)
                except ValueError:
                    if not (saved.get("enabled") and saved.get("enabled6")):
                        raise
                    for flag in ("enabled6", "enabled"):
                        try:
                            self.apply({**saved, flag: False}, persist=False)
                            self.warning = ("IPv6" if flag=="enabled6" else "IPv4") + " 监听未恢复，请检查地址和端口。"
                            break
                        except ValueError:
                            continue
                    else:
                        raise
            except (ValueError, OSError, KeyError, TypeError) as exc:
                self.warning = "上次监听未恢复，请检查网卡和端口。"+str(exc)

    def status(self):
        with self.lock:
            return dict(self.config, addresses=lan_addresses(), addresses6=ipv6_addresses(), warning=self.warning)

    def apply(self, request, persist=True):
        with self.lock:
            address = request["address"]
            port = int(request["port"])
            groups = request["groups"]
            enabled = request["enabled"] is True
            enabled6 = request.get("enabled6", False) is True
            address6 = request.get("address6", "")
            port6 = int(request.get("port6", self.owner.server_port))
            if enabled6 and address6 not in ipv6_addresses():
                raise ValueError("请选择本机有效的 IPv6 地址")
            if not 1024 <= port <= 65535 or not 1024 <= port6 <= 65535:
                raise ValueError("端口范围为 1024 至 65535")
            if enabled and address not in lan_addresses():
                raise ValueError("请选择当前网卡的局域网 IPv4 地址")
            known = {g["id"] for g in self.owner.db.rows("SELECT id FROM groups")}
            if not isinstance(groups,list) or not set(groups) <= known:
                raise ValueError("请选择有效分组")
            if (enabled or enabled6) and not groups:
                raise ValueError("请至少勾选一个允许局域网访问的 API 分组")
            config = dict(address=address, port=port, groups=groups, enabled=enabled,
                          address6=address6, port6=port6, enabled6=enabled6)
            desired = {}
            if enabled:
                desired[(address, port)] = LanListener
            if enabled6:
                desired[(address6, port6)] = IPv6Listener
            staged = {}
            try:
                for endpoint, listener_type in desired.items():
                    if endpoint in self.listeners:
                        continue
                    listener = listener_type(endpoint, LanHandler)
                    listener.db = self.owner.db
                    listener.allowed = frozenset()
                    threading.Thread(target=listener.serve_forever, daemon=True).start()
                    staged[endpoint] = listener
                if persist:
                    temp = self.path.with_suffix(".tmp")
                    temp.write_text(json.dumps(config), encoding="utf8")
                    temp.replace(self.path)
            except OSError as exc:
                for listener in staged.values():
                    self.stop_listener(listener)
                raise ValueError("应用失败，请检查网卡、端口占用和配置目录") from exc
            self.listeners.update(staged)
            for endpoint in self.listeners.keys() - desired.keys():
                self.stop_listener(self.listeners.pop(endpoint))
            for listener in self.listeners.values():
                listener.allowed = frozenset(groups)
            self.config, self.warning = config, ""
            return self.status()

    @staticmethod
    def stop_listener(listener):
        listener.allowed = frozenset()
        listener.shutdown()
        listener.server_close()

    def close(self):
        with self.lock:
            for listener in self.listeners.values():
                self.stop_listener(listener)
            self.listeners.clear()


class Handler(BaseHTTPRequestHandler):
    def log_message(self,*args):
        pass

    def json(self,value,status=200):
        raw=json.dumps(value,ensure_ascii=False).encode()
        self.send_response(status)
        self.send_header("Content-Type","application/json; charset=utf-8")
        self.send_header("Cache-Control","no-store")
        self.send_header("Content-Length",str(len(raw)))
        self.end_headers()
        self.wfile.write(raw)

    def body(self):
        size=int(self.headers.get("Content-Length",0))
        if not 0<size<=32*1024*1024:
            raise Fault(400,"请求体为空或过大")
        value=json.loads(self.rfile.read(size))
        if not isinstance(value,dict):
            raise Fault(400,"需要 JSON 对象")
        return value

    def handle_api(self):
        path=urlsplit(self.path).path
        post=self.command=="POST"
        db=self.server.db
        if path.startswith("/v1/"):
            return self.gateway(path,post)
        if path.startswith("/studio/"):
            token=self.headers.get("X-Studio-Session","")
            if self.client_address[0]!="127.0.0.1" or not hmac.compare_digest(token.encode(),self.server.admin.encode()):
                raise Fault(403,"仅桌面管理员可操作")
            if path=="/studio/state" and not post:
                return self.json(dict(**db.catalog(),models=self.server.models.catalog(),lan=self.server.lan.status()))
            if path=="/studio/logs" and not post:
                filt=parse_qs(urlsplit(self.path).query)
                clauses=[]; args=[]
                for k in ("group_name","key_name","channel_name","model","status"):
                    if filt.get(k):
                        clauses.append(k+"=?");args.append(filt[k][0])
                for k,op in (("min_ms",">="),("max_ms","<=")):
                    if filt.get(k):
                        clauses.append("ms"+op+"?");args.append(int(filt[k][0]))
                sql="SELECT * FROM logs"+(" WHERE "+" AND ".join(clauses) if clauses else "")
                return self.json(db.rows(sql+" ORDER BY id DESC LIMIT 500",args))
            if not post:
                raise Fault(404,"未知管理接口")
            d=self.body()
            if path=="/studio/lan":
                return self.json(self.server.lan.apply(d))
            table=path.split("/")[-1]
            if path in ("/studio/channels","/studio/keys","/studio/groups"):
                return self.json({"id":db.save(table,d)})
            if path=="/studio/reveal":
                table=d["table"]
                if table not in ("keys","channels"):
                    raise ValueError("无效的密钥类型")
                rows=db.rows("SELECT secret FROM "+table+" WHERE id=?",(d["id"],))
                if not rows:raise Fault(404,"记录不存在")
                return self.json(rows[0])
            if path=="/studio/preview":
                return self.json(assemble(d["messages"],d["prompt"],d["mode"]))
            if path=="/studio/model-path":
                return self.json(self.server.models.add_path(d.get("path")))
            if path=="/studio/model-settings":
                return self.json(self.server.models.detail(d["name"],d))
            if path=="/studio/start":
                if self.server.testing:
                    raise Fault(403,"自检期间禁用模型启动")
                self.server.models.start(d["name"])
            elif path=="/studio/stop":
                self.server.models.stop()
            else:raise Fault(404,"未知管理接口")
            return self.json({"ok":True})
        if path=="/health" and not post:return self.json({"service":"localai-studio","ready":True})
        if post:raise Fault(404,"未知地址")
        web=HERE/"frontend"/"dist"
        file=(web/(path.lstrip("/") or "index.html")).resolve()
        if not file.is_relative_to(web.resolve()) or not file.is_file():raise Fault(404,"资源不存在")
        raw=file.read_bytes()
        self.send_response(200)
        self.send_header("Content-Type",mimetypes.guess_type(file.name)[0] or "application/octet-stream")
        self.send_header("Content-Length",str(len(raw)))
        self.end_headers()
        self.wfile.write(raw)

    def gateway(self,path,post):
        begin=time.monotonic()
        status=500;route={};model=""
        try:
            auth=self.headers.get("Authorization","")
            route=self.server.db.route(auth[7:]) if auth.startswith("Bearer ") else None
            if not route:raise Fault(401,"客户端密钥无效或已停用")
            if hasattr(self.server,"allowed") and route["group_id"] not in self.server.allowed:
                raise Fault(403,"该分组仅允许本机调用")
            if not route["channel_enabled"]:raise Fault(503,"上游渠道已停用")
            if path=="/v1/models" and not post:
                status=200
                return self.json({"object":"list","data":[{"id":m,"object":"model","owned_by":"localai"} for m in route["models"]]})
            if path!="/v1/chat/completions" or not post:raise Fault(404,"未知模型接口")
            d=self.body();model=d.get("model","")
            if model not in route["models"]:
                model="[未授权模型]"
                raise Fault(403,"分组无权使用此模型")
            for key in ("group","group_id","channel","channel_id"):
                d.pop(key,None)
            d["messages"]=assemble(d.get("messages"),route["prompt"],route["mode"])
            u=urlsplit(route["url"])
            conn=(http.client.HTTPSConnection if u.scheme=="https" else http.client.HTTPConnection)(u.hostname,u.port,timeout=300)
            with closing(conn):
                headers={"Content-Type":"application/json","Accept":"text/event-stream" if d.get("stream") else "application/json"}
                if route["secret"]:headers["Authorization"]="Bearer "+route["secret"]
                conn.request("POST",u.path.rstrip("/")+"/chat/completions",json.dumps(d,ensure_ascii=False).encode(),headers)
                res=conn.getresponse();status=res.status
                self.send_response(status)
                self.send_header("Content-Type",res.getheader("Content-Type","application/json"))
                self.send_header("Cache-Control","no-store")
                self.end_headers()
                self.sent_upstream=True
                while chunk:=res.read1(32768):
                    self.wfile.write(chunk);self.wfile.flush()
        except Fault as e:
            status=e.code;raise
        except (ValueError,KeyError,TypeError):
            status=400;raise
        except (OSError,http.client.HTTPException) as e:
            status=502
            if not getattr(self,"sent_upstream",False):raise Fault(502,"上游未连接或响应中断") from e
        finally:
            self.server.db.log(route or {},model if isinstance(model,str) else "",status,round(1000*(time.monotonic()-begin)))

    def dispatch(self):
        try:self.handle_api()
        except Fault as e:self.json({"error":{"message":str(e)}},e.code)
        except sqlite3.IntegrityError:self.json({"error":{"message":"名称或密钥重复，或所选记录不存在"}},409)
        except (ValueError,KeyError,TypeError) as e:self.json({"error":{"message":str(e)}},400)
        except (BrokenPipeError,ConnectionResetError):pass
        except Exception:self.json({"error":{"message":"服务操作失败，请检查运行文件与配置"}},500)
    do_GET=do_POST=dispatch

class LanHandler(Handler):
    def handle_api(self):
        path=urlsplit(self.path).path
        if path not in ("/v1/models","/v1/chat/completions"):
            raise Fault(404,"未知模型接口")
        return self.gateway(path,self.command=="POST")

def create_server(address,data,token):
    server=ThreadingHTTPServer(address,Handler)
    server.db=Store(data)
    server.models=Models(data)
    server.admin=token
    server.testing=False
    server.lan=LanGateway(server,data)
    return server

if __name__=="__main__":
    p=argparse.ArgumentParser()
    p.add_argument("--desktop",action="store_true")
    p.add_argument("--ui-test",action="store_true")
    p.add_argument("--port",type=int,default=18089)
    p.add_argument("--listen",default="127.0.0.1")
    p.add_argument("--data",type=Path,default=HERE/"data")
    opts=p.parse_args()
    token=os.environ.pop("LOCALAI_DESKTOP_TOKEN",None) or secrets.token_urlsafe(32)
    with create_server((opts.listen,opts.port),opts.data.resolve(),token) as server:
        if opts.ui_test:
            server.testing=True
            from tests.mock import start_mock
            start_mock()
        if opts.desktop:
            import sys
            def on_exit():
                sys.stdin.buffer.read()
                server.shutdown()
            threading.Thread(target=on_exit,daemon=True).start()
        try:server.serve_forever()
        finally:
            server.lan.close()
            server.models.stop()

