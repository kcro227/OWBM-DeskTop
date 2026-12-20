param(
    [ValidateSet("framework-dependent", "self-contained", "both")]
    [string]$Mode = "both",
    [string]$Runtime = "win-x64",
    [string]$Configuration = "Release",
    [string]$OutputBase = ""
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$Proj = Join-Path $RepoRoot "src\Owbm.Desktop\Owbm.Desktop.csproj"
$OutBase = if ([string]::IsNullOrWhiteSpace($OutputBase)) { Join-Path $RepoRoot "publish" } else { $OutputBase }

function Write-SilentDotnetLauncher([string]$Dir) {
    # Silent WSH launcher invoking Medium-Integrity dotnet.exe directly on owbm-desktop.dll.
    # Guarantees double-click launch + WSL access even when the repo folder has a Low Integrity NTFS label.
    $vbsPath = Join-Path $Dir "启动-owbm工作台.vbs"
    $vbs = @'
Set fso = CreateObject("Scripting.FileSystemObject")
Set sh = CreateObject("WScript.Shell")
dir = fso.GetParentFolderName(WScript.ScriptFullName)
dll = fso.BuildPath(dir, "owbm-desktop.dll")
sh.CurrentDirectory = dir
sh.Run "dotnet """ & dll & """", 0, False
'@
    [System.IO.File]::WriteAllText($vbsPath, $vbs, [System.Text.Encoding]::Unicode)
}

if ($Mode -eq "framework-dependent" -or $Mode -eq "both") {
    $OutDir = Join-Path $OutBase "framework-dependent-$Runtime"
    Write-Host "Publishing framework-dependent build -> $OutDir" -ForegroundColor Cyan
    dotnet publish $Proj -c $Configuration -r $Runtime --self-contained false -p:UseAppHost=true -o $OutDir
    Write-SilentDotnetLauncher $OutDir
}

if ($Mode -eq "self-contained" -or $Mode -eq "both") {
    $OutDir = Join-Path $OutBase "self-contained-$Runtime"
    Write-Host "Publishing single-file self-contained build -> $OutDir" -ForegroundColor Cyan
    dotnet publish $Proj -c $Configuration -r $Runtime --self-contained true `
        -p:UseAppHost=true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $OutDir
}

# Check if output directory inherited Low Mandatory Integrity Level (e.g., from sandbox tools)
$aclText = (icacls $OutBase 2>$null | Out-String)
if ($aclText -match "Low Mandatory Level") {
    Write-Warning "输出目录 $OutBase 继承了 NTFS Low Mandatory Level 标记："
    Write-Warning "  - 在此目录内可直接双击「framework-dependent-$Runtime\启动-owbm工作台.vbs」（通过 Medium 完整性 dotnet.exe 启动，可正常访问 WSL）"
    Write-Warning "  - 若需直接双击 owbm-desktop.exe，请将产物复制到普通目录（如桌面 / C:\Tools），或以管理员执行："
    Write-Warning "    icacls `"$OutBase`" /setintegritylevel (OI)(CI)Medium"
}

Write-Host "Publish complete." -ForegroundColor Green
