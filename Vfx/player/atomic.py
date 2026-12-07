import json
import os
import tempfile
import time
from pathlib import Path


def atomic_json(filename,payload):
    path=Path(filename)
    path.parent.mkdir(parents=True,exist_ok=True)
    fd,name=tempfile.mkstemp(prefix=path.stem+'-',suffix='.tmp',dir=path.parent)
    try:
        with os.fdopen(fd,'w',encoding='utf-8') as f:json.dump(payload,f,ensure_ascii=False)
        for attempt in range(5):
            try:os.replace(name,path);return
            except PermissionError:
                if attempt==4:raise
                time.sleep(.1*(attempt+1))
    finally:
        if os.path.exists(name):os.unlink(name)
