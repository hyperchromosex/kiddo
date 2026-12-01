<#
  Compila kiddo y arma el .zip listo para usar en windows\dist.

  Requisitos: .NET SDK 8 (https://dotnet.microsoft.com/download).
  Uso (desde la carpeta del proyecto):
      powershell -ExecutionPolicy Bypass -File windows\build.ps1
#>
$ErrorActionPreference = 'Stop'

& (Join-Path $PSScriptRoot 'get-tools.ps1')

$project = Join-Path $PSScriptRoot 'Kiddo\Kiddo.csproj'
Write-Host "Compilando kiddo..."
dotnet build $project -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw "La compilación falló." }

$out     = Join-Path $PSScriptRoot 'Kiddo\bin\Release\net48'
$version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$dist    = Join-Path $PSScriptRoot 'dist'
$stage   = Join-Path $dist 'kiddo'
$zip     = Join-Path $dist "kiddo-v$version-windows.zip"

if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage | Out-Null
Copy-Item (Join-Path $out 'kiddo.exe') $stage
Copy-Item (Join-Path $out 'kiddo.exe.config') $stage -ErrorAction SilentlyContinue
Copy-Item (Join-Path $PSScriptRoot 'tools') (Join-Path $stage 'tools') -Recurse
# App del teléfono (la compila GitHub; kiddo la instala en el teléfono con un clic)
$apk = Join-Path $PSScriptRoot 'kiddo.apk'
if (Test-Path $apk) { Copy-Item $apk $stage } else { Write-Warning "No hay kiddo.apk: el .zip va sin la app del teléfono." }

if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path $stage -DestinationPath $zip
Write-Host "Listo: $zip"
