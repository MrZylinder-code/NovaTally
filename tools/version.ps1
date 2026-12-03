# Gibt die NovaTally-Version aus (AppInfo.Version in dotnet/NovaTally.Core/AppInfo.cs - die eine Quelle;
# novatally/__init__.py ist daran gekoppelt, ein Test prueft das).
# Aufruf:  $version = & tools/version.ps1
$file = Join-Path (Split-Path -Parent $PSScriptRoot) "dotnet\NovaTally.Core\AppInfo.cs"
$m = Select-String -Path $file -Pattern 'const string Version = "([0-9.]+)"'
if (-not $m) { throw "Version in $file nicht gefunden" }
$m.Matches[0].Groups[1].Value
