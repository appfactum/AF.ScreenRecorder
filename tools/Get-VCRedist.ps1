<#
.SYNOPSIS
  Downloads the Microsoft Visual C++ 2015–2022 Redistributable (x64) into installer\Redist –
  the setup installs it silently when it is missing (needed by ONNX Runtime for the AI camera background).
.PARAMETER Destination
  Target folder (default: installer\Redist relative to this script).
.PARAMETER Url
  Alternative download URL of vc_redist.x64.exe.
#>
param(
    [string]$Destination = (Join-Path $PSScriptRoot "..\installer\Redist"),
    [string]$Url = "https://aka.ms/vs/17/release/vc_redist.x64.exe"
)

$ErrorActionPreference = "Stop"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$Destination = [IO.Path]::GetFullPath($Destination)
New-Item -ItemType Directory -Force -Path $Destination | Out-Null
$target = Join-Path $Destination "vc_redist.x64.exe"
$temp = "$target.download"

Write-Host "Downloading the Visual C++ runtime from $Url ..."
$ProgressPreference = "SilentlyContinue"   # much faster Invoke-WebRequest
Invoke-WebRequest -Uri $Url -OutFile $temp -UseBasicParsing

# only accept a file signed by Microsoft
$signature = Get-AuthenticodeSignature $temp
if ($signature.Status -ne "Valid" -or $signature.SignerCertificate.Subject -notmatch "O=Microsoft Corporation") {
    Remove-Item $temp -Force -ErrorAction SilentlyContinue
    throw "The downloaded vc_redist.x64.exe has no valid Microsoft signature."
}
Move-Item $temp $target -Force
Write-Host ("vc_redist.x64.exe {0} is ready in {1}" -f (Get-Item $target).VersionInfo.ProductVersion, $Destination)
