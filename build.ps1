# Builds 404LeftTaskbar.exe with the C# compiler built into Windows (.NET Framework 4.8). No SDK needed.
#   powershell -ExecutionPolicy Bypass -File build.ps1            build dist\404LeftTaskbar.exe
#   powershell -ExecutionPolicy Bypass -File build.ps1 -Release   also write dist\404LeftTaskbar.exe.sha256 (release asset)
#   powershell -ExecutionPolicy Bypass -File build.ps1 -Install   also install for this user and restart it
param([switch]$Release, [switch]$Install)
$ErrorActionPreference = 'Stop'

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$name = '404LeftTaskbar'
$fw = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$wpf = Join-Path $fw 'WPF'
$dist = Join-Path $here 'dist'
$out = Join-Path $dist "$name.exe"
$icon = Join-Path $here "assets\$name.ico"
New-Item -ItemType Directory -Force $dist | Out-Null
if (-not (Test-Path $icon)) { & (Join-Path $here 'tools\make-icon.ps1') }

$sources = @(Get-ChildItem (Join-Path $here 'src') -Filter *.cs | ForEach-Object { $_.FullName })
Write-Host "[build] compiling $($sources.Count) files"
& "$fw\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /out:"$out" /win32icon:"$icon" `
    /r:"$wpf\PresentationFramework.dll" /r:"$wpf\PresentationCore.dll" /r:"$wpf\WindowsBase.dll" `
    /r:"$fw\System.Xaml.dll" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll `
    /r:System.Web.Extensions.dll `
    $sources
if ($LASTEXITCODE -ne 0) { throw "[build] csc failed with exit code $LASTEXITCODE" }
$version = (Get-Item $out).VersionInfo.FileVersion
Write-Host "[build] ok: $out (version $version)"

if ($Release) {
    $hash = (Get-FileHash $out -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$out.sha256", "$hash  $name.exe`n")
    Write-Host "[release] sha256 $hash"
}

if ($Install) {
    $dest = Join-Path $env:LOCALAPPDATA "Programs\$name"
    Write-Host "[install] stopping running copy"
    Get-Process -Name $name -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 1
    New-Item -ItemType Directory -Force $dest | Out-Null
    Copy-Item $out (Join-Path $dest "$name.exe") -Force
    Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name $name -Value ('"' + (Join-Path $dest "$name.exe") + '"')
    Start-Process (Join-Path $dest "$name.exe")
    Write-Host "[install] installed to $dest, autostart set, started"
}
