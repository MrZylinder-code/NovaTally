# Erzeugt den Programmordner dist\NovaTally\ von NovaTally 2.0 (C#): dotnet publish der Windows-App,
# self-contained, kein Single-File, kein Trimming, ohne .pdb/.xml (siehe dotnet/NovaTally.App/NovaTally.App.csproj).
# Dazu die Dateiliste Programmdateien.txt: Der Installer loescht beim naechsten Update die Dateien daraus, die es in
# der neuen Version nicht mehr gibt - so bleiben keine Bibliotheken einer aelteren Version liegen.
# Aufruf:  pwsh tools/publish_app.ps1 [-Out dist\NovaTally]
param([string]$Out = "dist\NovaTally")
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$dotnet = if (Get-Command dotnet -ErrorAction SilentlyContinue) { "dotnet" } else { Join-Path $HOME ".dotnet\dotnet.exe" }
if (Test-Path $Out) { Remove-Item -Recurse -Force $Out }
& $dotnet publish dotnet/NovaTally.App/NovaTally.App.csproj -c Release -r win-x64 --self-contained -o $Out -nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish ist mit Fehler $LASTEXITCODE abgebrochen." }

$list = "Programmdateien.txt"
$full = (Resolve-Path $Out).Path.TrimEnd('\') + '\'
$files = Get-ChildItem $Out -Recurse -File | ForEach-Object { $_.FullName.Substring($full.Length) } | Where-Object { $_ -ne $list } | Sort-Object
@("# Von NovaTally installierte Dateien (fuer das naechste Update). Bitte nicht aendern.") + $files + $list |
  Out-File -Encoding ascii (Join-Path $Out $list)
$mb = [math]::Round(((Get-ChildItem $Out -Recurse -File | Measure-Object Length -Sum).Sum) / 1MB, 1)
Write-Host "Fertig: $Out - $($files.Count + 1) Dateien, $mb MB (Version $(& (Join-Path $PSScriptRoot 'version.ps1')))"
