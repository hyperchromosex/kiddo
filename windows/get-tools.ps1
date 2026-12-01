<#
  Descarga scrcpy (que trae adb) en windows\tools.
  kiddo los usa por dentro para mostrar la pantalla del teléfono.

  Uso (desde la carpeta del proyecto):
      powershell -ExecutionPolicy Bypass -File windows\get-tools.ps1
#>
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # descargas mucho más rápidas

$Version = '5.0.1'
$Sha256  = 'B12A2C4EE8BE317422451FC7DCF8EE20A71B5EA7EF9AD73DDD825A25316227A5'
$Url     = "https://github.com/Genymobile/scrcpy/releases/download/v$Version/scrcpy-win64-v$Version.zip"

$ToolsDir = Join-Path $PSScriptRoot 'tools'
$Stamp    = Join-Path $ToolsDir "scrcpy-$Version.txt"

if (Test-Path $Stamp) {
    Write-Host "scrcpy $Version ya está en $ToolsDir"
    exit 0
}

$Temp = Join-Path ([IO.Path]::GetTempPath()) "kiddo-scrcpy-$Version"
$Zip  = "$Temp.zip"

Write-Host "Descargando scrcpy $Version..."
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Invoke-WebRequest -Uri $Url -OutFile $Zip -UseBasicParsing

$hash = (Get-FileHash $Zip -Algorithm SHA256).Hash
if ($hash -ne $Sha256) {
    Remove-Item $Zip -Force
    throw "La descarga no coincide con la huella esperada (SHA-256). Se canceló por seguridad."
}

Write-Host "Descomprimiendo..."
if (Test-Path $Temp) { Remove-Item $Temp -Recurse -Force }
Expand-Archive -Path $Zip -DestinationPath $Temp -Force

if (Test-Path $ToolsDir) { Remove-Item $ToolsDir -Recurse -Force }
New-Item -ItemType Directory -Path $ToolsDir | Out-Null
$inner = Get-ChildItem $Temp -Directory | Select-Object -First 1
Copy-Item -Path (Join-Path $inner.FullName '*') -Destination $ToolsDir -Recurse -Force
# Archivos de scrcpy que kiddo no necesita
Remove-Item (Join-Path $ToolsDir 'open_a_terminal_here.bat'), (Join-Path $ToolsDir 'scrcpy-noconsole.vbs') -ErrorAction SilentlyContinue
Set-Content -Path $Stamp -Value "scrcpy $Version`n$Url"

Remove-Item $Zip -Force
Remove-Item $Temp -Recurse -Force
Write-Host "Listo: herramientas en $ToolsDir"
