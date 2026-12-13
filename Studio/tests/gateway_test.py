import json,sys,threading,http.client,shutil,hashlib
from http.server import BaseHTTPRequestHandler,ThreadingHTTPServer
from pathlib import Path
from contextlib import closing
sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
from server import create_server,HERE
from store import assemble
from tempfile import TemporaryDirectory
from unittest.mock import patch
captured=[]
class Mock(BaseHTTPRequestHandler):
    def log_message(self,*args):pass
    def do_POST(self):
        payload=json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        captured.append((self.path,self.headers.get("Authorization"),payload))
        self.send_response(200)
        self.end_headers()
        self.wfile.write(b'data: {"choices":[{"delta":{"content":"ok"}}]}\n\ndata: [DONE]\n\n' if payload.get('stream') else b'{"choices":[{"message":{"content":"ok"}}]}')

def request(path,key='',body=None,admin=False,expected=200):
    with closing(http.client.HTTPConnection('127.0.0.1',server.server_port,timeout=6)) as c:
        headers={'X-Studio-Session':'test'} if admin else {'Authorization':'Bearer '+key}
        c.request('POST' if body is not None else 'GET',path,json.dumps(body).encode() if body is not None else None,headers)
        response=c.getresponse()
        data=response.read()
        assert response.status==expected,(path,response.status,data[:120])
        if data.startswith(b'data:'):return data
        return json.loads(data)
def save(table,row,expected=200):
    return request('/studio/'+table,body=row,admin=True,expected=expected)

with TemporaryDirectory(dir=HERE/'.cache') as tmp:
    root=Path(tmp)
    shutil.copyfile(HERE/'.cache/desktop-test/studio.sqlite',root/'studio.sqlite')
    with ThreadingHTTPServer(('127.0.0.1',0),Mock) as mock,create_server(('127.0.0.1',0),root,'test') as server:
        for instance in [mock,server]:
            threading.Thread(target=instance.serve_forever,daemon=True).start()
        state=request('/studio/state',admin=True)
        assert len(state['models'])==2 and all(m['exists'] for m in state['models'])
        for m in state['models']:
            assert Path(m['command'][0]).exists() and Path(m['command'][5]).exists()
            assert json.loads(Path(m['command'][-1]).read_text(encoding='utf8'))==m['config']
        ch=state['channels'][0]
        save('channels',dict(ch,url='http://127.0.0.1:%d/v1'%mock.server_port,secret='upstream-credential'))
        messages=[dict(role='system',content='client'),dict(role='developer',content='dev'),dict(role='user',content='hello')]
        body=dict(model='mock',messages=messages,group_id=9)
        for key,prompt in [('x','编程'),('b'*512,'翻译')]:
            assert request('/v1/models',key)['data'][0]['id']=='mock'
            request('/v1/chat/completions',key,body)
            path,auth,sent=captured[-1]
            assert path=='/v1/chat/completions' and auth=='Bearer upstream-credential'
            assert sent['messages']==[dict(role='system',content=prompt)]+messages and 'group_id' not in sent
        group=state['groups'][0]
        with patch("server.lan_addresses",return_value=["127.0.0.2"]):
            lan=dict(address="127.0.0.2",port=server.server_port,enabled=True,groups=[group["id"]])
            save("lan",dict(lan,groups=[]),400)
            save("lan",lan)
            def lan_call(path,key,status,payload=None):
                with closing(http.client.HTTPConnection(lan["address"],lan["port"],timeout=5)) as conn:
                    conn.request("POST" if payload else "GET",path,json.dumps(payload) if payload else None,
                                 {"Authorization":"Bearer "+key,"X-Studio-Session":"test"})
                    response=conn.getresponse()
                    assert response.status==status,(path,response.status)
                    return response.read()
            try:
                lan_call("/studio/state","x",404)
                lan_call("/","x",404)
                lan_call("/v1/models","bad",401)
                lan_call("/v1/models","b"*512,403)
                lan_call("/v1/chat/completions","x",200,body)
                assert captured[-1][2]["messages"][0]["content"]=="编程"
                server.lan.close()
                from server import LanGateway
                server.lan=LanGateway(server,root)
                lan_call("/v1/models","x",200)
                save("lan",dict(lan,groups=[state["groups"][1]["id"]]))
                lan_call("/v1/models","x",403)
                lan_call("/v1/chat/completions","b"*512,200,body)
                assert captured[-1][2]["messages"][0]["content"]=="翻译"
                save("lan",dict(lan,enabled=False))
                assert not server.lan.listeners
                with patch("server.ipv6_addresses",return_value=["::1"]):
                    dual=dict(lan,enabled6=True,address6="::1",port6=lan["port"])
                    save("lan",dual)
                    lan_call("/v1/models","x",200)
                    lan["address"]="::1"
                    lan_call("/studio/state","x",404)
                    lan_call("/v1/models","b"*512,403)
                    lan_call("/v1/chat/completions","x",200,body)
                    assert captured[-1][2]["messages"][0]["content"]=="编程"
                    save("lan",dict(dual,enabled=False))
                    assert list(server.lan.listeners)==[("::1",lan["port"])]
                    lan_call("/v1/models","x",200)
                    save("lan",dict(dual,enabled=False,enabled6=False))
                    assert not server.lan.listeners
                    print("PASS IPv6 loopback, dual stack, IPv6-only, auth, injection, shutdown")
                print("PASS isolated LAN listener, admin isolation, group switch, persistence, shutdown")
            finally:
                server.lan.close()
        for mode,expected in [('before',['updated','client','dev','hello']),('after',['client','dev','updated','hello']),('replace',['updated','hello']),('off',['client','dev','hello'])]:
            save('groups',dict(group,prompt='updated',mode=mode))
            preview=save('preview',dict(messages=messages,prompt='updated',mode=mode))
            assert [m['content'] for m in preview]==expected
            assert b'[DONE]' in request('/v1/chat/completions','x',dict(body,stream=True))
            assert captured[-1][2]['messages']==preview
        request('/v1/chat/completions','b'*512,body)
        assert captured[-1][2]['messages'][0]['content']=='翻译'
        request('/v1/chat/completions','x',dict(body,model='forbidden'),expected=403)
        save('keys',dict(name='duplicate',secret='x',group_id=group['id']),409)
        save('keys',dict(state['keys'][0],enabled=False))
        request('/v1/models','x',expected=401)
        request('/v1/models','b'*511+'x',expected=401)
        request('/studio/state',expected=403)
        assert request('/studio/logs?status=403',admin=True)
        assert 'upstream-credential' not in str(request('/studio/logs',admin=True))
        print('PASS persisted UI configuration, 2 model configs, key isolation, 4 modes, SSE, denied access, logs')
        server.shutdown()
        mock.shutdown()

