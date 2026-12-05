$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
$output = Join-Path $root 'dist'

Remove-Item $output -Recurse -Force -ErrorAction SilentlyContinue
dotnet publish (Join-Path $root 'MagicTray.csproj') `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $output
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

Get-ChildItem $output -File | Where-Object Name -ne 'MagicTray.exe' | Remove-Item -Force
$exePath = Join-Path $output 'MagicTray.exe'
$hash = (Get-FileHash -Path $exePath -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Path (Join-Path $output 'SHA256SUMS.txt') -Value "$hash  MagicTray.exe" -Encoding Ascii
Write-Host "Done: $exePath (SHA256: $hash)"
