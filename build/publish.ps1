<#
  Builds the FieldProbe distribution (Windows x64, self-contained: no .NET install required).

  Usage (PowerShell, from the repository root):
      .\build\publish.ps1 -Version 1.0.0

  Output: artifacts\publish\  (then run Inno Setup with build\installer.iss)
#>
param(
    [string]$Version = "1.0.0"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "artifacts\publish"

if (Test-Path $out) { Remove-Item $out -Recurse -Force }

dotnet publish "$root\src\FieldProbe.App\FieldProbe.App.csproj" `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:Version=$Version `
    -p:InformationalVersion=$Version `
    -p:DebugType=none `
    -o $out

if ($LASTEXITCODE -ne 0) { throw "dotnet publish falhou." }

Write-Host ""
Write-Host "Publicado em $out" -ForegroundColor Green
Write-Host "Próximo passo: abrir build\installer.iss no Inno Setup e compilar (ou: iscc build\installer.iss /DAppVersion=$Version)."
