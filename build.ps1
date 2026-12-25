$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$project = Join-Path $root 'Source\Nightwave.csproj'
$checks = Join-Path $root 'Tests\Checks.csproj'
if (Get-Process -Name Nightwave -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $root 'Nightwave.exe') }) {
    throw 'Close this copy of Nightwave before building.'
}
dotnet run --project $checks -c Release
if ($LASTEXITCODE) { throw 'Radio checks failed.' }
dotnet run --project $checks -c Release --no-build -- --live-check
if ($LASTEXITCODE) { throw 'Live set checks failed.' }
dotnet publish $project -c Release --nologo
if ($LASTEXITCODE) { throw 'Publish failed.' }
$binary = Join-Path $root 'Source\bin\Release\net8.0-windows\win-x64\publish\Nightwave.exe'
Copy-Item -LiteralPath $binary -Destination (Join-Path $root 'Nightwave.exe')
Get-FileHash -LiteralPath (Join-Path $root 'Nightwave.exe') -Algorithm SHA256
