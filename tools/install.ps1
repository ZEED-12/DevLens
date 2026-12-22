# Per-user install: copies DevLens to %LOCALAPPDATA%\Programs\DevLens and adds a Start Menu shortcut.
$dest = Join-Path $env:LOCALAPPDATA 'Programs\DevLens'
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item "$PSScriptRoot\*" $dest -Recurse -Force
$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'DevLens.lnk'
$s = (New-Object -ComObject WScript.Shell).CreateShortcut($lnk); $s.TargetPath = "$dest\DevLens.Desktop.exe"; $s.WorkingDirectory = $dest; $s.Save()
Write-Host "Installed to $dest. Requires the .NET 8 Desktop Runtime."
