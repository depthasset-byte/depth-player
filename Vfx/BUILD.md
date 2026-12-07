# 뎁스플레이어 VFX Windows 묶음

빌드 PC에서 `requirements.lock.txt`의 패키지가 설치된 64비트 Python 3.12 환경을 사용한다. PyInstaller가 Python과 Qt·이미지·색관리 라이브러리를 앱 옆에 묶는다.

## VFX 실행 파일 만들기

전용 Python 실행기 경로를 `$vfxPython`에 지정한 뒤 저장소에서 공용 CPU 대기열에 등록한다. 빌드마다 새 작업 키를 쓴다.

```powershell
$queuePython = (Get-Content "$env:APPDATA\DepthWorkQueue\python-path.txt" -Raw).Trim()
& $vfxPython -B .\Vfx\build_bundle.py --job-spec .\Vfx\.build\build-job.json --request-key depth-player-vfx-build-001
& $queuePython -B -X utf8 "$env:APPDATA\DepthWorkQueue\runtime\queue_cli.py" submit --spec .\Vfx\.build\build-job.json
```

출력은 `Vfx/.build/dist/DepthPlayerVfx`다. 패키지 생성 로그와 대기열 진행 상태는 `Vfx/.build`에 기록한다. 같은 출력 위치에 이미 완료된 묶음이 있으면 `--output`으로 다른 경로를 지정한다. 공용 대기열에서 CPU·메모리 사용량을 실측하기 전에는 단독 CPU 작업으로 등록한다.

## WPF 앱에 담기

```powershell
dotnet publish .\Flyleaf\Flyleaf.csproj -c Release -r win-x64 --self-contained '-p:DepthPlayerRequireVfxBundle=true'
```

다른 경로에서 만든 묶음은 `-p:DepthPlayerVfxBundleDirectory=<DepthPlayerVfx 폴더>`로 지정한다. 게시 결과의 `Vfx/DepthPlayerVfx.exe`와 `Vfx/_internal`을 함께 배포한다. 개발 환경에서 소스 실행을 시험할 때는 `DEPTHPLAYER_VFX_PYTHON`에 전용 Python 실행 파일을, `DEPTHPLAYER_VFX_SOURCE`에 저장소의 `Vfx` 폴더를 지정할 수 있다.

실사용 검증은 WPF 앱에서 동영상을 연 뒤 `Tab`으로 VFX 창을 띄우고, VFX에서 다시 `Tab`으로 영상 모드에 돌아오는 방식으로 한다. 배포 파일을 확인할 때는 함께 제공된 런타임을 실제로 쓰는지 확인한다.
