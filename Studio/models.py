import hashlib
import json
import math
import os
import subprocess
import threading
from pathlib import Path

HERE=Path(__file__).resolve().parent
ROOT=HERE.parent
BASALT=ROOT/"Basalt"

MODEL_FIELDS = {"max-context", "kv", "gpu"}
OPTIONS = {"kv": ("int8", "fp16"), "vision": ("off", "dynamic", "cpu"), "ple-io": ("direct", "ram")}
SWITCHES = {"fit-max-tokens", "resident-experts"}
LIMITS = {
    "max-context": (1, 1048576), "max-running": (1, 64),
    "vram-reserve-mib": (256, 2147483647), "ram-reserve-mib": (0, 2147483647),
    "ple-row-cache": (0, 2147483647), "expert-profile-save-every": (0, 2147483647),
    "prompt-cache": (0, 2147483647), "checkpoint-pool-mib": (0, 2147483647),
    "conversation-cache-disk-mib": (0, 2147483647)
}
FIELDS = MODEL_FIELDS | set(OPTIONS) | SWITCHES | set(LIMITS) | {"resident-budget-gib"}


def validate(values):
    if not isinstance(values, dict) or set(values) != FIELDS:
        raise ValueError("配置字段不完整，请重新打开模型配置")
    for key, value in values.items():
        if key in OPTIONS:
            valid = value in OPTIONS[key]
        elif key in SWITCHES:
            valid = type(value) is bool
        elif key == "gpu":
            valid = isinstance(value, str) and value.isascii() and value.isdigit()
        elif key == "resident-budget-gib":
            valid = type(value) in (float, int) and 0 <= value <= 2147483647 and math.isfinite(value)
        else:
            low, high = LIMITS[key]
            valid = type(value) is int and low <= value <= high
        if not valid:
            raise ValueError("参数值无效，请检查 " + key)


def write_json(path, data):
    raw = json.dumps(data, ensure_ascii=False, indent=2)
    if path.exists() and path.read_text(encoding="utf8") == raw:
        return
    temp = path.with_suffix(".tmp")
    temp.write_text(raw, encoding="utf8")
    temp.replace(path)


class Models:
    def __init__(self, data):
        self.data=data
        self.lock=threading.RLock()
        self.child=None
        self.active=None

    def detail(self, name, changes=None):
        with self.lock:
            return self._detail(name, changes)

    def _paths(self):
        registry = self.data / "model-paths.json"
        return json.loads(registry.read_text(encoding="utf8")) if registry.exists() else {}

    def add_path(self, raw):
        if not isinstance(raw, str) or not Path(raw).drive or raw.startswith(("\\", "/")):
            raise ValueError("请选择本机磁盘上的 .basalt 文件")
        path = Path(raw)
        if not path.is_absolute() or path.suffix.lower() != ".basalt" or not path.is_file():
            raise ValueError("请选择已存在的 .basalt 模型文件")
        path = path.resolve()
        with self.lock:
            models = self.catalog()
            if any(Path(m["config"]["models"][0]["model"]) == path for m in models):
                raise ValueError("该模型路径已在列表中")
            if any(m["name"].casefold() == path.stem.casefold() for m in models):
                raise ValueError("已有同名模型，请先为新文件改名")
            paths = self._paths()
            paths[path.stem] = str(path)
            write_json(self.data / "model-paths.json", paths)
            return self._detail(path.stem, None)

    def _detail(self, name, changes):
        custom = self._paths().get(name)
        template = "Qwen4-35B-A3B-NVFP4" if custom else name
        if template not in [p.stem for p in (HERE/"models").glob("*.json")]:
            raise ValueError("未知本地模型")
        source=HERE/"models"/(template+".json")
        cfg=json.loads(source.read_text(encoding="utf-8-sig"))
        digest=hashlib.sha256(source.read_bytes()).hexdigest()
        hashes=json.loads((HERE/"model-hashes.json").read_text(encoding="utf-8-sig"))
        if hashes.get(template,"").lower()!=digest:
            raise ValueError("模型配置与归档校验值不一致")
        if custom:
            if Path(custom).stem != name or Path(name).name != name:
                raise ValueError("模型路径记录无效")
            cfg["models"][0]["model"] = custom
            for key in ("expert-profile", "expert-profile-save"):
                cfg["engine"].pop(key, None)
        runtime=self.data/"runtime"/name
        runtime.mkdir(parents=True,exist_ok=True)
        cfg["models"][0]["model"]=str((ROOT/cfg["models"][0]["model"]).resolve())
        for field in ("expert-profile","expert-profile-save"):
            if cfg["engine"].get(field):
                cfg["engine"][field]=str((ROOT/cfg["engine"][field]).resolve())
        config_path=runtime/"model.json"
        model = cfg["models"][0]
        engine = cfg["engine"]
        defaults = {key: (model if key in MODEL_FIELDS else engine)[key] for key in sorted(FIELDS)}
        settings = runtime / "settings.json"
        values = json.loads(settings.read_text(encoding="utf8")) if settings.exists() else defaults
        if changes is not None:
            if changes.get("previous") != values:
                raise ValueError("此模型配置已更新，请重新选择模型后再编辑")
            values = changes["values"]
            validate(values)
            write_json(settings, values)
        validate(values)
        for key, value in values.items():
            (model if key in MODEL_FIELDS else engine)[key] = value
        write_json(config_path, cfg)
        command=[str(BASALT/"python/python.exe"),"-B","-m","serve.server","--engine-bin",
                 str(BASALT/"engine/bin/basalt.exe"),"--config",str(config_path)]
        return dict(name=name,config=cfg,values=values,defaults=defaults,hash=digest,command=command,exists=Path(cfg["models"][0]["model"]).is_file(),
                    running=self.active==name and self.child is not None and self.child.poll() is None)

    def catalog(self):
        with self.lock:
            names = [f.stem for f in sorted((HERE/"models").glob("*.json"))]
            return [self._detail(name, None) for name in names + list(self._paths())]

    def start(self,name):
        import socket
        with self.lock:
            detail=self.detail(name)
            if not detail["exists"]:
                raise ValueError("找不到模型权重")
            if self.child and self.child.poll() is None:
                raise ValueError("请先停止当前模型")
            with socket.socket() as sock:
                if sock.connect_ex(("127.0.0.1",18080))==0:
                    raise ValueError("推理端口已被占用")
            work=self.data/"runtime"/name
            scratch=work/"tmp"
            for p in (scratch,scratch/"vision",work/"cache",work/"profile",work/"local",work/"roaming"):
                p.mkdir(exist_ok=True)
            env=dict(os.environ,TEMP=str(scratch),TMP=str(scratch),USERPROFILE=str(work/"profile"),
                     LOCALAPPDATA=str(work/"local"),APPDATA=str(work/"roaming"),CUDA_CACHE_PATH=str(work/"cache"),
                     PYTHONPATH=str(BASALT/".venv/Lib/site-packages"),PYTHONUTF8="1",BASALT_VISION_SCRATCH_DIR=str(scratch/"vision"),
                     PATH=str(BASALT/"cuda")+os.pathsep+os.environ["PATH"])
            with (work/"engine.log").open("ab") as log:
                self.child=subprocess.Popen(detail["command"],cwd=BASALT/"engine",env=env,stdin=subprocess.DEVNULL,stdout=log,stderr=log,
                      creationflags=getattr(subprocess,"CREATE_NO_WINDOW",0))
            self.active=name

    def stop(self):
        with self.lock:
            if self.child and self.child.poll() is None:
                self.child.terminate()
                self.child.wait(timeout=10)
            self.active=None

