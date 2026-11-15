# Builds Dockside as one portable exe with its engine inside.
# Usage:  .\publish.ps1        -> Dockside.exe (+ Versions\Archive\Dockside-<version>.exe)
#         .\publish.ps1 -Run   -> same, then starts it
# Refuses a version that's already archived: raise <Version> in src\Dockside\Dockside.csproj first.
# The engine must exist first: run engine\build-engine.ps1 once (or download dockside-engine.tar.gz from a Release into engine\).
param([switch]$Run)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj = Join-Path $root "src\Dockside\Dockside.csproj"
$out  = Join-Path $root "dist"
# The x64 SDK; the dotnet on PATH can be the x86 one, which has no SDK on some PCs.
$dotnet = if (Test-Path "$env:ProgramFiles\dotnet\dotnet.exe") { "$env:ProgramFiles\dotnet\dotnet.exe" } else { "dotnet" }

$version = ([xml](Get-Content $proj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$archive = Join-Path $root "Versions\Archive\Dockside-$version.exe"
if (Test-Path $archive) { throw "Version $version is already archived. Raise <Version> in the csproj, then publish again." }
if (-not (Test-Path (Join-Path $root "engine\dockside-engine.tar.gz"))) { throw "The engine isn't built yet. Run engine\build-engine.ps1 first." }

# Not compressed on purpose: Windows then loads the exe's parts straight from disk as they're needed,
# which starts faster and uses less memory than unpacking everything (the 100 MB engine included) into memory on every launch.
& $dotnet publish $proj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=false -p:PublishReadyToRun=true -o $out
if ($LASTEXITCODE -ne 0) { throw "Publish failed." }
Get-ChildItem $out -File | Where-Object { $_.Name -ne "Dockside.exe" } | Remove-Item -Force

$exe = Join-Path $out "Dockside.exe"
$check = Start-Process $exe -ArgumentList "--selftest" -Wait -PassThru
if ($check.ExitCode -ne 0) {
    Get-Content "$env:LOCALAPPDATA\Dockside\selftest.log" | Where-Object { $_ -like "FAIL*" } | Write-Host -ForegroundColor Red
    throw "Dockside's self-check failed; nothing was archived."
}

New-Item -ItemType Directory -Force (Split-Path $archive) | Out-Null
Copy-Item $exe $archive
Write-Host ("Built Dockside {0} ({1} MB), copy kept in Versions\Archive" -f $version, [math]::Round((Get-Item $exe).Length / 1MB, 1)) -ForegroundColor Green

$top = Join-Path $root "Dockside.exe"
try { Copy-Item $exe $top -Force }
catch { throw "Dockside.exe is open, so it wasn't replaced. Close Dockside and copy dist\Dockside.exe over it." }
Write-Host "Dockside.exe is now $version." -ForegroundColor Green
if ($Run) {
    # Started through Windows (not as this script's child) so it keeps running after the build.
    Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = "`"$top`""; CurrentDirectory = $root } | Out-Null
}
