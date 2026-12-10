<#
.SYNOPSIS
  Downloads a static FFmpeg build (gyan.dev "release essentials") and places ffmpeg.exe
  (plus its license text) into src\AF.ScreenRecorder\ffmpeg – used by the Release/setup build.
.PARAMETER Destination
  Target folder (default: src\AF.ScreenRecorder\ffmpeg relative to this script).
.PARAMETER Url
  Alternative download URL of a zip that contains bin\ffmpeg.exe.
#>
param(
    [string]$Destination = (Join-Path $PSScriptRoot "..\src\AF.ScreenRecorder\ffmpeg"),
    [string]$Url = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip"
)

$ErrorActionPreference = "Stop"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$Destination = [IO.Path]::GetFullPath($Destination)
New-Item -ItemType Directory -Force -Path $Destination | Out-Null

$work = Join-Path ([IO.Path]::GetTempPath()) ("afdvr-ffmpeg-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $work | Out-Null
try {
    $zip = Join-Path $work "ffmpeg.zip"
    Write-Host "Downloading FFmpeg from $Url ..."
    $ProgressPreference = "SilentlyContinue"   # much faster Invoke-WebRequest
    Invoke-WebRequest -Uri $Url -OutFile $zip -UseBasicParsing

    Write-Host "Extracting ..."
    Expand-Archive -Path $zip -DestinationPath $work -Force

    $exe = Get-ChildItem -Path $work -Recurse -Filter "ffmpeg.exe" | Select-Object -First 1
    if (-not $exe) { throw "ffmpeg.exe was not found in the downloaded archive." }
    Copy-Item $exe.FullName -Destination (Join-Path $Destination "ffmpeg.exe") -Force

    # FFmpeg is GPL software – ship its license with the setup
    $license = Get-ChildItem -Path $work -Recurse -Include "LICENSE", "LICENSE.txt" | Select-Object -First 1
    if ($license) { Copy-Item $license.FullName -Destination (Join-Path $Destination "FFmpeg-LICENSE.txt") -Force }

    & (Join-Path $Destination "ffmpeg.exe") -hide_banner -version | Select-Object -First 1
    Write-Host "ffmpeg.exe is ready in $Destination"
}
finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
