"""뎁스플레이어 Windows VFX 런타임을 공용 CPU 작업 대기열에서 묶는다."""

import argparse
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import time


ROOT = Path(__file__).resolve().parent
BUNDLE_NAME = "DepthPlayerVfx"
STAGES = {
    "Analysis": "의존성 분석",
    "PYZ": "Python 모듈 묶기",
    "PKG": "런타임 자료 묶기",
    "EXE": "실행 파일 생성",
    "COLLECT": "동적 라이브러리 복사",
}


def write_json(path, payload):
    with tempfile.NamedTemporaryFile(
        dir=path.parent, suffix=".tmp", mode="w", encoding="utf-8", delete=False
    ) as output:
        json.dump(payload, output, ensure_ascii=False, indent=2)
        temporary = Path(output.name)
    try:
        for attempt in range(5):
            try:
                os.replace(temporary, path)
                return
            except PermissionError:
                if attempt == 4:
                    raise
                time.sleep(0.1 * (attempt + 1))
    finally:
        temporary.unlink(missing_ok=True)


def progress(output, done, stage):
    write_json(output / "progress.json", {"done": done, "total": len(STAGES) + 1, "stage": stage})


def write_job(output, path, request_key):
    if not request_key:
        raise ValueError("--job-spec에는 고유한 --request-key가 필요합니다.")
    path.parent.mkdir(parents=True, exist_ok=True)
    progress(output, 0, "CPU 대기 · VFX 런타임 묶음")
    write_json(path, {
        "request_key": request_key,
        "project": "뎁스플레이어",
        "title": "VFX 작업 공간 Windows 실행 패키지 생성",
        "resource": "cpu",
        "argv": [sys.executable, "-B", "-u", str(Path(__file__).resolve()), "--output", str(output)],
        "cwd": str(ROOT),
        "after": [],
        "resources": {
            "parallel": False,
            "write_paths": [str(output)],
            "progress": {
                "path": str(output / "progress.json"),
                "label": "완료 단계",
                "scope": "PyInstaller 생성 및 런타임 파일 확인",
            },
        },
    })
    print(path)


def build(output):
    bundle = output / "dist" / BUNDLE_NAME
    if bundle.exists():
        raise FileExistsError(f"기존 묶음을 보존합니다. 새 출력 폴더를 지정하세요. {bundle}")

    environment = os.environ.copy()
    temporary = output / "temp"
    temporary.mkdir(exist_ok=True)
    environment.update(
        TEMP=str(temporary),
        TMP=str(temporary),
        PYINSTALLER_CONFIG_DIR=str(output / "pyinstaller-cache"),
        PYTHONDONTWRITEBYTECODE="1",
        PYTHONUTF8="1",
    )
    command = [
        sys.executable, "-B", "-m", "PyInstaller",
        "--workpath", str(output / "work"),
        "--distpath", str(output / "dist"),
        str(ROOT / "DepthPlayerVfx.spec"),
    ]
    progress(output, 0, "Python 및 PyInstaller 준비 · 남은 시간 추정 전")
    completed = set()
    with (output / "build.log").open("w", encoding="utf-8") as log:
        with subprocess.Popen(
            command, cwd=ROOT, env=environment, stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT, encoding="utf-8", errors="replace",
        ) as process:
            for line in process.stdout:
                log.write(line)
                log.flush()
                match = re.search(r"Building (Analysis|PYZ|PKG|EXE|COLLECT)\b", line)
                if not match:
                    continue
                phase = match[1]
                if "completed successfully" in line:
                    completed.add(phase)
                progress(output, len(completed), STAGES[phase])
            code = process.wait()
    if code:
        progress(output, len(completed), f"패키지 생성 실패 · 종료 코드 {code}")
        return code

    progress(output, len(STAGES), "실행 파일 및 동적 라이브러리 확인")
    product = bundle / f"{BUNDLE_NAME}.exe"
    internal = bundle / "_internal"
    if not product.is_file() or not internal.is_dir() or not any(internal.rglob("qwindows.dll")):
        raise RuntimeError(f"Windows 실행 파일 또는 Qt 플랫폼 동적 라이브러리가 없습니다. {bundle}")
    notice_files = (
        internal / "THIRD_PARTY_NOTICES.md",
        internal / "licenses" / "GPL-3.0-only.txt",
        internal / "licenses" / "LGPL-3.0-only.txt",
    )
    if not all(path.is_file() for path in notice_files):
        raise RuntimeError("제삼자 라이브러리 고지가 빠졌습니다.")
    write_json(output / "result.json", {
        "bundle": str(bundle),
        "executable": str(product),
        "files": sum(path.is_file() for path in bundle.rglob("*")),
    })
    progress(output, len(STAGES) + 1, "VFX 런타임 묶음 완료")
    print(bundle)
    return 0


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=ROOT / ".build")
    parser.add_argument("--job-spec", type=Path, help="빌드 대신 CPU 대기열 등록 JSON을 생성")
    parser.add_argument("--request-key", help="이번 빌드 작업의 고유 이름")
    args = parser.parse_args()
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    if args.job_spec:
        write_job(output, args.job_spec.resolve(), args.request_key)
        return 0
    return build(output)


if __name__ == "__main__":
    sys.exit(main())
