# Builds Dockside's built-in engine: Alpine Linux + the open-source Docker Engine,
# packed as engine\dockside-engine.tar.gz (which publish.ps1 puts inside Dockside.exe).
# Needs WSL on the build PC. Run again whenever you want newer Docker parts, raising $EngineVersion.
param(
    [string]$EngineVersion = "1",
    [string]$AlpineVersion = "3.24.4",
    [string]$AlpineSha256  = "cdaa38cb8de3537967ee5b6c9b6cd00cc962da2b018e6eea48696bb274923012"
)

$ErrorActionPreference = "Stop"
$env:WSL_UTF8 = "1"
$here  = Split-Path -Parent $MyInvocation.MyCommand.Path
$cache = Join-Path $here "cache"
$out   = Join-Path $here "dockside-engine.tar.gz"
$name  = "dockside-engine-build"
New-Item -ItemType Directory -Force $cache | Out-Null

$file   = "alpine-minirootfs-$AlpineVersion-x86_64.tar.gz"
$rootfs = Join-Path $cache $file
$branch = "v" + (($AlpineVersion -split '\.')[0..1] -join '.')
if (-not (Test-Path $rootfs)) {
    curl.exe -fL --retry 3 -o $rootfs "https://dl-cdn.alpinelinux.org/alpine/$branch/releases/x86_64/$file"
    if ($LASTEXITCODE -ne 0) { throw "Couldn't download $file." }
}
if ((Get-FileHash $rootfs -Algorithm SHA256).Hash -ne $AlpineSha256) {
    Remove-Item $rootfs
    throw "$file didn't match its checksum, so it was deleted. Run this again."
}

if ((wsl -l -q) -contains $name) { wsl --unregister $name | Out-Null }
wsl --import $name (Join-Path $cache "build-distro") $rootfs --version 2
if ($LASTEXITCODE -ne 0) { throw "WSL couldn't import Alpine." }
try {
    wsl -d $name -u root --cd $here -e sh ./provision.sh $EngineVersion
    if ($LASTEXITCODE -ne 0) { throw "Setting up the engine failed." }
    wsl --terminate $name | Out-Null
    if (Test-Path $out) { Remove-Item $out }
    wsl --export $name $out --format tar.gz
    if ($LASTEXITCODE -ne 0) { throw "WSL couldn't pack the engine." }
} finally {
    wsl --unregister $name | Out-Null
}
Write-Host ("Built engine {0} ({1} MB): {2}" -f $EngineVersion, [math]::Round((Get-Item $out).Length / 1MB, 1), $out) -ForegroundColor Green
