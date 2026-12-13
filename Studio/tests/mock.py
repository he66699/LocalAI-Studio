import json
from http.server import BaseHTTPRequestHandler,ThreadingHTTPServer
from threading import Thread

class Echo(BaseHTTPRequestHandler):
    def do_POST(self):
        data=json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        assert data["messages"][0]["content"] in ("编程","翻译")
        self.send_response(200)
        self.send_header("Content-Type","text/event-stream")
        self.end_headers()
        for part in ("模拟","回复"):
            event={"choices":[{"delta":{"content":part}}]}
            self.wfile.write(("data: "+json.dumps(event)+"\n\n").encode())
        self.wfile.write(b"data: [DONE]\n\n")

def start_mock():
    mock=ThreadingHTTPServer(("127.0.0.1",18999),Echo)
    Thread(target=mock.serve_forever,daemon=True).start()

