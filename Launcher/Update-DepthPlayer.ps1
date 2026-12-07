[CmdletBinding()]
param(
    [string]$InstallRoot = (Join-Path $env:LOCALAPPDATA 'DepthHub\DepthPlayer')
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$repository = 'depthasset-byte/depth-player'
$headers = @{ 'User-Agent' = 'DepthHub-DepthPlayer'; Accept = 'application/vnd.github+json' }
$root = [IO.Path]::GetFullPath($InstallRoot)
[void][IO.Directory]::CreateDirectory($root)

function New-InstallationResult([string]$version, [string]$folder) {
    $exe = Join-Path $folder 'DepthPlayer\DepthPlayer.exe'
    $native = Join-Path $folder 'DepthPlayer\FFmpeg'
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf) -or -not (Test-Path -LiteralPath $native -PathType Container)) { return }
    if (-not (Get-ChildItem -LiteralPath $native -File -Filter 'avformat-*.dll' | Select-Object -First 1)) { return }
    $info = (Get-Item -LiteralPath $exe).VersionInfo
    if (-not $info.ProductVersion -or $info.ProductVersion.Split('+')[0] -ne $version -or $info.ProductName -ne '뎁스플레이어') { return }
    [pscustomobject]@{ Version = $version; Executable = $exe; Notice = '' }
}

function Get-InstalledVersion {
    foreach ($folder in Get-ChildItem -LiteralPath $root -Directory | Where-Object Name -Match '^\d+\.\d+\.\d+$' | Sort-Object { [version]$_.Name } -Descending) {
        $result = New-InstallationResult $folder.Name $folder.FullName
        if ($result) { return $result }
    }
}

function Get-LatestVersion {
    $release = Invoke-RestMethod -Uri "https://api.github.com/repos/$repository/releases/latest" -Headers $headers -TimeoutSec 12
    if ($release.draft -or $release.prerelease -or $release.tag_name -notmatch '^depth-player-v(\d+\.\d+\.\d+)$') {
        throw '정식 릴리스의 버전 표기를 확인할 수 없습니다.'
    }
    $version = $Matches[1]
    $name = "DepthPlayer-$version-win-x64.zip"
    $asset = $release.assets | Where-Object name -eq $name | Select-Object -First 1
    if (-not $asset -or $asset.digest -notmatch '^sha256:([0-9a-f]{64})$') {
        throw '릴리스에 Windows x64 압축 파일 또는 SHA-256이 없습니다.'
    }
    [pscustomobject]@{
        Version = $version
        Name = $name
        Sha256 = $Matches[1]
        Uri = "https://github.com/$repository/releases/download/$($release.tag_name)/$name"
    }
}

function Install-DepthPlayer($release) {
    $temporary = [IO.Path]::GetFullPath((Join-Path $root ('_stage-' + [Guid]::NewGuid().ToString('N'))))
    $destination = [IO.Path]::GetFullPath((Join-Path $root $release.Version))
    foreach ($path in @($temporary, $destination)) {
        if (-not $path.StartsWith($root.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
            throw '설치 경로가 뎁스플레이어 폴더를 벗어났습니다.'
        }
    }
    if (Test-Path -LiteralPath $destination) { throw '버전 폴더가 이미 있습니다. 설치 로그를 확인해 주세요.' }
    [void][IO.Directory]::CreateDirectory($temporary)
    try {
        $zip = Join-Path $temporary $release.Name
        Invoke-WebRequest -Uri $release.Uri -UseBasicParsing -TimeoutSec 180 -OutFile $zip
        if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $release.Sha256) { throw '다운로드 SHA-256이 릴리스와 다릅니다.' }
        $extracted = Join-Path $temporary 'app'
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, $extracted)
        if (-not (New-InstallationResult $release.Version $extracted)) { throw '압축에서 해당 버전의 뎁스플레이어를 찾지 못했습니다.' }
        Move-Item -LiteralPath $extracted -Destination $destination
        New-InstallationResult $release.Version $destination
    }
    finally {
        Remove-Item -LiteralPath $temporary -Recurse -Force -ErrorAction SilentlyContinue
    }
}

$lock = New-Object System.Threading.Mutex($false, 'Local\DepthHub.DepthPlayer.Update')
$held = $false
try {
    try { $held = $lock.WaitOne([TimeSpan]::FromMinutes(4)) }
    catch [System.Threading.AbandonedMutexException] { $held = $true }
    if (-not $held) { throw '다른 뎁스플레이어 설치가 진행 중입니다. 잠시 뒤 다시 열어 주세요.' }

    $installed = Get-InstalledVersion
    try {
        $release = Get-LatestVersion
        if ($installed -and [version]$installed.Version -ge [version]$release.Version) { $installed }
        else { Install-DepthPlayer $release }
    }
    catch {
        if (-not $installed) { throw }
        $installed.Notice = "최신 버전을 확인하거나 설치하지 못했습니다. 저장된 $($installed.Version) 버전을 엽니다."
        $installed
    }
}
finally {
    if ($held) { $lock.ReleaseMutex() }
    $lock.Dispose()
}
