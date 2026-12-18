# Stella UI updater: fetches the newest build from the stella-ui repo and installs it.
param([string]$Install = "D:\Windows CodeBase\StellaUI")
$ErrorActionPreference = "Stop"
$repo = Join-Path $env:LOCALAPPDATA "StellaUI\updates"
if (!(Test-Path (Join-Path $repo ".git"))) {
    git clone --depth 1 --branch dist https://github.com/ShahezCreates/stella-ui.git $repo
    if ($LASTEXITCODE -ne 0) { throw "Couldn't reach GitHub to download Stella UI. Check your internet and run this again." }
} else {
    $ok = $false
    for ($t = 1; $t -le 4 -and -not $ok; $t++) {
        git -C $repo fetch --depth 1 origin dist
        if ($LASTEXITCODE -eq 0) { $ok = $true } else { Write-Host "Download failed, retrying ($t/4)..."; Start-Sleep -Seconds (2 * $t) }
    }
    if (-not $ok) { throw "Couldn't reach GitHub to download the update. Check your internet and run this again." }
    git -C $repo reset --hard FETCH_HEAD
    git -C $repo clean -fd
    # keep only the newest version on disk (old versions would otherwise pile up in the download folder)
    git -C $repo reflog expire --expire=now --all 2>$null
    git -C $repo gc --prune=now --quiet 2>$null
}
$new = Join-Path $repo "StellaUI.exe"
$cur = Join-Path $Install "StellaUI.exe"
New-Item -ItemType Directory -Force $Install | Out-Null
if ((Test-Path $cur) -and ((Get-FileHash $new).Hash -eq (Get-FileHash $cur).Hash)) { "Stella UI is already up to date."; exit 0 }
if (Get-Process StellaUI -ErrorAction SilentlyContinue) {
    if (Test-Path $cur) { Start-Process $cur -ArgumentList "--off" }
    for ($i = 0; $i -lt 20 -and (Get-Process StellaUI -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 500 }
    Get-Process StellaUI -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep 1
}
$copied = $false
for ($i = 0; $i -lt 30 -and -not $copied; $i++) {
    try { Copy-Item $new $cur -Force -ErrorAction Stop; $copied = $true }
    catch { Get-Process StellaUI -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep -Milliseconds 500 }
}
if (-not $copied) { throw "StellaUI.exe is still in use; close it and run the update again." }
Copy-Item (Join-Path $repo "README.txt") $Install -Force
Unblock-File $cur
Start-Process $cur
"Stella UI updated. SHA256: " + (Get-FileHash $cur).Hash
