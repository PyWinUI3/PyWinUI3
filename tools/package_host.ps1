# 把宿主发布产物打成按架构区分的 zip + sha256，上传到 GitHub Release。
#
# 产物：dist\UniieWinUI3.Host-<version>-win-<x64|arm64>.zip
#       dist\UniieWinUI3.Host-<version>-win-<x64|arm64>.zip.sha256
# zip 根目录直接是 UniieWinUI3.Host.exe 等文件，install_host 会解压到
# %LOCALAPPDATA%\UniieWinUI3\Host\<version>\<arch>\。
#
# 用法：
#   ./tools/package_host.ps1                 # x64
#   ./tools/package_host.ps1 -Platform ARM64 # ARM64

param(
    [ValidateSet("x64", "ARM64")]
    [string]$Platform = "x64",

    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",

    [switch]$SkipRestore,

    [string]$OutDir = "dist"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

# 先构建宿主（publish + 拷进 python/uniiewinui3/runtime 供本地开发）
$buildArgs = @{ Platform = $Platform; Configuration = $Configuration }
if ($SkipRestore) { $buildArgs["SkipRestore"] = $true }
& "$PSScriptRoot\build_host.ps1" @buildArgs
if ($LASTEXITCODE -ne 0) { throw "宿主构建失败" }

$pyproject = Get-Content (Join-Path $root "python\pyproject.toml") -Raw -Encoding UTF8
if ($pyproject -notmatch '(?m)^version\s*=\s*"([^"]+)"') {
    throw "无法从 python/pyproject.toml 读取版本号"
}
$version = $Matches[1]
$arch = if ($Platform -eq "ARM64") { "arm64" } else { "x64" }
$rid = if ($Platform -eq "ARM64") { "win-arm64" } else { "win-x64" }

$publishDir = Join-Path $root "host/UniieWinUI3.Host/bin/$Configuration/publish-$rid"
if (-not (Test-Path (Join-Path $publishDir "UniieWinUI3.Host.exe"))) {
    throw "找不到宿主发布产物：$publishDir"
}

$distDir = Join-Path $root $OutDir
New-Item -ItemType Directory -Path $distDir -Force | Out-Null
$zipName = "UniieWinUI3.Host-$version-win-$arch.zip"
$zipPath = Join-Path $distDir $zipName
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }

Write-Host "[host-zip] 压缩 $zipName ..." -ForegroundColor Cyan
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $publishDir,
    $zipPath,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $false)

if (-not (Test-Path $zipPath)) { throw "压缩失败：$zipPath" }

$hash = (Get-FileHash $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$shaPath = "$zipPath.sha256"
[System.IO.File]::WriteAllText(
    $shaPath,
    "$hash  $zipName`n",
    (New-Object System.Text.UTF8Encoding($false)))

$sizeMb = [math]::Round((Get-Item $zipPath).Length / 1MB, 1)
Write-Host "[host-zip] 完成：$zipPath（$sizeMb MB）" -ForegroundColor Green
Write-Host "[host-zip] sha256：$hash"
