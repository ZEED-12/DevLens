# Builds a release zip (framework-dependent, needs .NET 8 Desktop Runtime) and the example .zplugin files.
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
dotnet test tests/DevLens.Tests -c Release; if ($LASTEXITCODE) { exit 1 }
dotnet publish src/DevLens.Desktop -c Release -r win-x64 --self-contained false -p:DebugType=none "-p:PathMap=$root=/_/" -o dist/DevLens; if ($LASTEXITCODE) { exit 1 }
dotnet publish src/DevLens.Mcp -c Release -r win-x64 --self-contained false -p:DebugType=none "-p:PathMap=$root=/_/" -o dist/DevLens/mcp; if ($LASTEXITCODE) { exit 1 }
New-Item -ItemType Directory -Force dist/plugins | Out-Null
New-Item -ItemType Directory -Force dist/DevLens/bundled-plugins | Out-Null
foreach ($d in Get-ChildItem plugins -Directory) {
  $out = "$root\dist\plugins\$($d.Name).zplugin"
  # DevLens.Desktop is a window app, so PowerShell must be told to wait for it
  Start-Process dist/DevLens/DevLens.Desktop.exe -Wait -ArgumentList '--pack-plugin', "`"$($d.FullName)`"", "`"$out`"", '"DevLens Examples"'
  if (-not (Test-Path $out)) { Write-Error "Plugin not packed: $($d.Name)"; exit 1 }
  Copy-Item $out dist/DevLens/bundled-plugins/
}
Copy-Item tools/install.ps1, LICENSE, THIRD_PARTY_NOTICES.md dist/DevLens/
Compress-Archive -Path dist/DevLens/* -DestinationPath dist/DevLens-win-x64.zip -Force
Write-Host "Done: dist/DevLens-win-x64.zip"
