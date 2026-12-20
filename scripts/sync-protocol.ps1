param(
    [string]$WslDistro = "openwrt",
    [string]$WorkspaceRoot = "/home/ikun/openwrt",
    [switch]$GenerateCSharp
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$ProtocolDir = Join-Path $RepoRoot "protocol"

Write-Host "[1/2] Exporting OpenAPI 3.1 & WS Schema from WSL ($WslDistro)..." -ForegroundColor Cyan
wsl.exe -d $WslDistro --exec /bin/sh -c "cd '$WorkspaceRoot/scripts/owbm' && cargo run -p xtask-schema"

$WslProto = "\\wsl.localhost\$WslDistro$($WorkspaceRoot.Replace('/', '\'))\scripts\owbm\protocol"
Copy-Item (Join-Path $WslProto "openapi.json") (Join-Path $ProtocolDir "openapi.json") -Force
Copy-Item (Join-Path $WslProto "ws-events.schema.json") (Join-Path $ProtocolDir "ws-events.schema.json") -Force
Write-Host "[2/2] Synced openapi.json and ws-events.schema.json into $ProtocolDir" -ForegroundColor Green

if ($GenerateCSharp) {
    if (Get-Command nswag -ErrorAction SilentlyContinue) {
        Push-Location $ProtocolDir
        try {
            nswag run nswag.json
        } finally {
            Pop-Location
        }
    } else {
        Write-Warning "nswag CLI not found. Install via: dotnet tool install -g NSwag.ConsoleCore"
    }
}
