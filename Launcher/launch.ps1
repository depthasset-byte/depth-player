param([switch]$CheckOnly)

$ErrorActionPreference = 'Stop'
$updater = Join-Path $PSScriptRoot 'Update-DepthPlayer.ps1'
if ($CheckOnly) {
    & $updater
    exit
}

function Test-DepthPlayerWindow {
    param([string]$Executable)

    $players = @(Get-Process -Name DepthPlayer -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -ieq $Executable })
    if (-not $players) { return $false }
    if ($players | Where-Object { $_.MainWindowHandle -ne 0 }) { return $true }

    $vfxExecutable = Join-Path (Split-Path -Parent $Executable) 'Vfx\DepthPlayerVfx.exe'
    $visibleVfx = Get-Process -Name DepthPlayerVfx -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -ieq $vfxExecutable -and $_.MainWindowHandle -ne 0 }
    foreach ($vfx in $visibleVfx) {
        $child = Get-CimInstance Win32_Process -Filter "ProcessId = $($vfx.Id)" -ErrorAction SilentlyContinue
        if (-not $child -or $child.ExecutablePath -ine $vfxExecutable) { continue }
        $parent = $players | Where-Object { $_.Id -eq $child.ParentProcessId }
        # 운영체제가 종료된 부모의 프로세스 ID를 재사용할 수 있으므로 시작 시간도 확인한다.
        if ($parent -and $parent.StartTime -le $child.CreationDate) { return $true }
    }
    return $false
}

function Test-AnyDepthPlayerWindow {
    [bool](Get-Process -Name DepthPlayer, DepthPlayerVfx -ErrorAction SilentlyContinue |
        Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1)
}

function Get-LocalDepthPlayer {
    # 설치된 뎁스플레이어 중 가장 새 버전을 고른다. 이미 실행 중인 설치본이 있으면 그것을 쓴다.
    $root = [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'DepthHub\DepthPlayer'))
    if (-not (Test-Path -LiteralPath $root -PathType Container)) { return '' }
    $running = Get-Process -Name DepthPlayer -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase) } |
        Select-Object -First 1
    if ($running) { return $running.Path }
    $folders = Get-ChildItem -LiteralPath $root -Directory | Where-Object Name -Match '^\d+\.\d+\.\d+$' |
        Sort-Object { [version]$_.Name } -Descending
    foreach ($folder in $folders) {
        $exe = Join-Path $folder.FullName 'DepthPlayer\DepthPlayer.exe'
        $native = Join-Path $folder.FullName 'DepthPlayer\FFmpeg'
        if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { continue }
        if (-not (Get-ChildItem -LiteralPath $native -File -Filter 'avformat-*.dll' -ErrorAction SilentlyContinue | Select-Object -First 1)) { continue }
        $info = (Get-Item -LiteralPath $exe).VersionInfo
        if ($info.ProductVersion -and $info.ProductVersion.Split('+')[0] -eq $folder.Name -and $info.ProductName -eq '뎁스플레이어') { return $exe }
    }
    return ''
}

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()

$form = New-Object Windows.Forms.Form
$form.Text = '뎁스플레이어'
$form.Size = New-Object Drawing.Size(500, 145)
$form.StartPosition = 'CenterScreen'
$form.FormBorderStyle = 'FixedDialog'
$form.MaximizeBox = $false
$form.MinimizeBox = $false
$label = New-Object Windows.Forms.Label
$label.SetBounds(18, 18, 450, 42)
$label.Text = '뎁스플레이어 여는 중… 최신 버전을 확인하고 있습니다.'
$bar = New-Object Windows.Forms.ProgressBar
$bar.SetBounds(18, 69, 446, 14)
$bar.Style = 'Marquee'
$form.Controls.AddRange(@($label, $bar))

$state = @{ Job = $null; Executable = ''; Notice = ''; Error = ''; Started = [DateTime]::UtcNow }
$timer = New-Object Windows.Forms.Timer
$timer.Interval = 250
$form.add_Shown({
    try {
        $local = Get-LocalDepthPlayer
        if ($local) {
            # 설치본이 있으면 업데이트 확인을 기다리지 않고 바로 연다.
            # 새 버전은 숨은 별도 프로세스가 받아 두고, 다음에 열 때 적용된다.
            $state.Executable = $local
            $state.Process = Start-Process -FilePath $local -WorkingDirectory (Split-Path -Parent $local) -WindowStyle Normal -PassThru
            $state.LaunchStarted = [DateTime]::UtcNow
            $label.Text = '뎁스플레이어 창을 여는 중…'
            $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
            Start-Process -FilePath $powershell -WindowStyle Hidden -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-WindowStyle', 'Hidden', '-File', "`"$updater`"")
        } else {
            $state.Job = Start-Job -FilePath $updater
        }
        $timer.Start()
    } catch {
        $state.Error = $_.Exception.Message
        $form.Close()
    }
})
$timer.add_Tick({
    try {
        if (-not $state.Executable -and $state.Job.State -notin @('Running', 'NotStarted')) {
            $installation = Receive-Job $state.Job -ErrorAction Stop
            if (-not $installation.Executable) { throw '설치 결과에서 실행 파일을 찾지 못했습니다.' }
            $state.Executable = $installation.Executable
            $state.Notice = $installation.Notice
            $installedRoot = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $state.Executable))
            $running = Get-Process -Name DepthPlayer -ErrorAction SilentlyContinue |
                Where-Object { $_.Path -and $_.Path.StartsWith($installedRoot + '\', [StringComparison]::OrdinalIgnoreCase) } |
                Select-Object -First 1
            if ($running -and $running.Path -ine $state.Executable) {
                $state.Executable = $running.Path
                $state.Notice = "새 버전 $($installation.Version)을 설치했습니다. 뎁스플레이어를 종료하고 뎁스허브에서 다시 열면 적용됩니다."
            }
            $state.Process = Start-Process -FilePath $state.Executable -WorkingDirectory (Split-Path -Parent $state.Executable) -WindowStyle Normal -PassThru
            $state.LaunchStarted = [DateTime]::UtcNow
            $label.Text = '뎁스플레이어 창을 여는 중…'
        }

        if ($state.Executable) {
            if (Test-DepthPlayerWindow $state.Executable) { $form.Close(); return }
            # 이미 실행 중인 뎁스플레이어가 있으면 새 프로세스는 파일을 넘기고 바로 끝난다.
            # 그때는 설치 경로와 상관없이 떠 있는 뎁스플레이어 창이 있으면 열린 것으로 본다.
            if ($state.Process -and $state.Process.HasExited -and (Test-AnyDepthPlayerWindow)) { $form.Close(); return }
            # VFX에 주어진 60초와 시작 실패 후 영상 창을 준비할 시간을 함께 허용합니다.
            if (([DateTime]::UtcNow - $state.LaunchStarted).TotalSeconds -ge 75) { throw '뎁스플레이어 창이 열리지 않았습니다.' }
        }
        if (([DateTime]::UtcNow - $state.Started).TotalSeconds -ge 15) {
            $label.Text = '아직 여는 중입니다. 연결이 느리면 시간이 더 걸립니다. 창을 닫고 다시 시도할 수 있습니다.'
        }
    } catch {
        $state.Error = $_.Exception.Message
        $form.Close()
    }
})

try { [void]$form.ShowDialog() }
finally {
    $timer.Dispose()
    $form.Dispose()
    if ($state.Job) {
        if ($state.Job.State -eq 'Running') { Stop-Job $state.Job }
        Remove-Job $state.Job -Force
    }
}
if ($state.Error) {
    [void][Windows.Forms.MessageBox]::Show("뎁스플레이어를 열지 못했습니다.`n$($state.Error)`n`n인터넷 연결을 확인한 뒤 뎁스허브에서 다시 열어 주세요.", '뎁스플레이어', 'OK', 'Error')
    exit 1
}
if ($state.Notice) {
    [void][Windows.Forms.MessageBox]::Show($state.Notice, '뎁스플레이어', 'OK', 'Information')
}
