"""Persistent gateway configuration. Each request reads a consistent snapshot."""
import json
import secrets
import sqlite3
from contextlib import closing
from urllib.parse import urlsplit

MODES = ("before", "after", "replace", "off")

def assemble(messages, prompt, mode):
    if not isinstance(messages, list) or not messages or any(
        not isinstance(m, dict) or not isinstance(m.get("role"), str) for m in messages
    ):
        raise ValueError("请提供有效的消息列表")
    if mode not in MODES:
        raise ValueError("未知的提示词策略")
    if mode == "off":
        return list(messages)
    extra = [{"role": "system", "content": prompt}] if prompt else []
    instructions = {"system", "developer"}
    if mode == "replace":
        return extra + [m for m in messages if m["role"] not in instructions]
    index = 0
    if mode == "after":
        while index < len(messages) and messages[index]["role"] in instructions:
            index += 1
    return messages[:index] + extra + messages[index:]


class Store:
    def __init__(self, directory):
        directory.mkdir(parents=True, exist_ok=True)
        self.file = directory / "studio.sqlite"
        with closing(self.connect()) as db:
            db.executescript("""
              CREATE TABLE IF NOT EXISTS channels(id INTEGER PRIMARY KEY,name TEXT NOT NULL UNIQUE,url TEXT NOT NULL,secret TEXT NOT NULL,models TEXT NOT NULL,enabled INTEGER NOT NULL);
              CREATE TABLE IF NOT EXISTS groups(id INTEGER PRIMARY KEY,name TEXT NOT NULL UNIQUE,channel INTEGER NOT NULL REFERENCES channels(id),models TEXT NOT NULL,prompt TEXT NOT NULL,mode TEXT NOT NULL);
              CREATE TABLE IF NOT EXISTS keys(id INTEGER PRIMARY KEY,name TEXT NOT NULL,secret TEXT NOT NULL UNIQUE,group_id INTEGER NOT NULL REFERENCES groups(id),enabled INTEGER NOT NULL);
              CREATE TABLE IF NOT EXISTS logs(id INTEGER PRIMARY KEY,ts TEXT DEFAULT CURRENT_TIMESTAMP,group_name TEXT,key_name TEXT,channel_name TEXT,model TEXT,status INTEGER,ms INTEGER);
            """)

    def connect(self):
        db = sqlite3.connect(self.file, timeout=10)
        db.row_factory = sqlite3.Row
        db.execute("PRAGMA foreign_keys=ON")
        return db

    def rows(self, query, args=()):
        with closing(self.connect()) as db:
            return [dict(r) for r in db.execute(query, args)]

    def catalog(self):
        result = {t: self.rows("SELECT * FROM " + t + " ORDER BY id") for t in ("channels","groups","keys")}
        for table in ("channels","keys"):
            for row in result[table]:
                row.pop("secret")
        for row in result["channels"] + result["groups"]:
            row["models"] = json.loads(row["models"])
        return result

    def save(self, table, d):
        if table not in ("channels","groups","keys"):
            raise ValueError("未知类型")
        name = d["name"].strip()
        if not name:
            raise ValueError("请填写名称")
        with closing(self.connect()) as db, db:
            previous = None
            if d.get("id"):
                previous = db.execute("SELECT * FROM "+table+" WHERE id=?", (d["id"],)).fetchone()
                if previous is None:
                    raise ValueError("记录不存在")
            fields = {"name": name}
            if table in ("channels","groups"):
                models = d["models"]
                if not isinstance(models,list) or not models or not all(isinstance(x,str) and x.strip() for x in models):
                    raise ValueError("请至少选择一个模型")
                fields["models"] = json.dumps(list(dict.fromkeys(models)),ensure_ascii=False)
            if table in ("channels","keys"):
                secret = d.get("secret")
                if secret is None:
                    secret = previous["secret"] if previous else (secrets.token_urlsafe(32) if table=="keys" else "")
                if table=="keys" and (not secret or any(ord(c)<33 or ord(c)>126 for c in secret)):
                    raise ValueError("客户端 Key 需为非空可见 ASCII 字符")
                fields.update(secret=secret, enabled=int(bool(d.get("enabled",True))))
            if table=="channels":
                u=urlsplit(d["url"])
                if u.scheme not in ("http","https") or not u.hostname or u.username or u.password or u.query or u.fragment:
                    raise ValueError("请输入 HTTP(S) 上游地址，例如 http://127.0.0.1:18080/v1")
                fields["url"]=d["url"].strip().rstrip("/")
            elif table=="groups":
                ch=db.execute("SELECT models FROM channels WHERE id=?",(d["channel"],)).fetchone()
                if not ch or not set(models)<=set(json.loads(ch[0])):
                    raise ValueError("分组模型必须来自所选渠道")
                if d["mode"] not in MODES:
                    raise ValueError("无效的提示词策略")
                fields.update(channel=d["channel"],prompt=d["prompt"],mode=d["mode"])
            else:
                fields["group_id"]=d["group_id"]
            if previous:
                db.execute("UPDATE "+table+" SET "+",".join(k+"=?" for k in fields)+" WHERE id=?",(*fields.values(),d["id"]))
                return d["id"]
            cols=",".join(fields)
            return db.execute("INSERT INTO "+table+"("+cols+") VALUES("+",".join("?" for _ in fields)+")",tuple(fields.values())).lastrowid

    def route(self, key):
        rows=self.rows("""SELECT k.name key_name,g.id group_id,g.name group_name,c.name channel_name,c.url,c.secret,
               c.models available,g.models,g.prompt,g.mode,c.enabled channel_enabled
               FROM keys k JOIN groups g ON g.id=k.group_id JOIN channels c ON c.id=g.channel
               WHERE k.secret=? AND k.enabled=1""",(key,))
        if not rows:
            return None
        row=rows[0]
        allowed=set(json.loads(row.pop("available")))
        row["models"]=[m for m in json.loads(row["models"]) if m in allowed]
        return row

    def log(self, route, model, status, ms):
        with closing(self.connect()) as db, db:
            db.execute("INSERT INTO logs(group_name,key_name,channel_name,model,status,ms) VALUES(?,?,?,?,?,?)",
                       (route.get("group_name",""),route.get("key_name",""),route.get("channel_name",""),model,status,ms))

