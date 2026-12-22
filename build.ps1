$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$project = Join-Path $root 'Source\Nightwave.csproj'
$checks = Join-Path $root 'Tests\Checks.csproj'
if (Get-Process -Name Nightwave -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $root 'Nightwave.exe') }) {
    throw 'Close this copy of Nightwave before building.'
}
dotnet run --project $checks -c Release
if ($LASTEXITCODE) { throw 'Radio checks failed.' }
dotnet publish $project -c Release -o $root --nologo
if ($LASTEXITCODE) { throw 'Publish failed.' }
Get-FileHash -LiteralPath (Join-Path $root 'Nightwave.exe') -Algorithm SHA256
