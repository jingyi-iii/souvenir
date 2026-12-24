param(
    [string]$Path,
    [switch]$Release
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$configuration = if ($Release) { "Release" } else { "Debug" }
$exe = Join-Path $root "bin\x64\$configuration\net8.0-windows10.0.19041.0\win-x64\Souvenir.exe"

if (-not (Test-Path $exe)) {
    Write-Host "Building ($configuration)..." -ForegroundColor Cyan
    dotnet build (Join-Path $root "Souvenir.csproj") -c $configuration -p:Platform=x64 | Out-Host
}

if (-not (Test-Path $exe)) {
    throw "Build output not found: $exe"
}

if ($Path) {
    Start-Process -FilePath $exe -ArgumentList ('"' + $Path + '"')
}
else {
    Start-Process -FilePath $exe
}
