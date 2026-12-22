@echo off
setlocal EnableExtensions DisableDelayedExpansion
pushd "%~dp0" || exit /b 1
echo Checking the Nightwave release for this checkout...
powershell.exe -NoLogo -NoProfile -Command ^
  "$ErrorActionPreference = 'Stop'; $ProgressPreference = 'SilentlyContinue';" ^
  "$version = ([xml](Get-Content -LiteralPath 'Source\Nightwave.csproj' -Raw)).Project.PropertyGroup.Version;" ^
  "if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid project version.' };" ^
  "$dest = Join-Path (Get-Location) ('Nightwave ' + $version + '.exe');" ^
  "$repo = 'https://api.github.com/repos/Bl4ckh34d/nightwave/releases/tags/v';" ^
  "$release = Invoke-RestMethod ($repo + $version) -UseBasicParsing;" ^
  "$asset = $release.assets | Where-Object { $_.name -eq 'Nightwave.exe' } | Select-Object -First 1;" ^
  "if ($asset.digest -notmatch '^sha256:[a-f0-9]{64}$') { throw 'No verified EXE found on this release.' };" ^
  "$url = 'https://github.com/Bl4ckh34d/nightwave/releases/download/v' + $version + '/Nightwave.exe';" ^
  "if ($asset.browser_download_url -ne $url) { throw 'Unexpected release URL.' };" ^
  "$file = $dest; if (!(Test-Path -LiteralPath $dest)) {" ^
  "  $file = $dest + '.part'; Write-Host ('Downloading Nightwave ' + $version); Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $file };" ^
  "if (('sha256:' + (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash) -ne $asset.digest) { throw 'Checksum mismatch. Check the release and local file.' };" ^
  "if ($file -ne $dest) { [IO.File]::Move($file, $dest) };" ^
  "Start-Process -FilePath $dest"
if errorlevel 1 (
  echo Could not start Nightwave. See the error above or download Nightwave.exe from GitHub Releases.
  pause
  popd
  exit /b 1
)
popd
endlocal
