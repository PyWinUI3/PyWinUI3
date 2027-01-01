# 打出「包含宿主」的完整 wheel，仅供 GitHub Release 离线安装使用。
#
# PyPI 上的 wheel 只含 Python 代码（宿主由 install_host 单独下载），
# 但 GitHub Release 仍保留老形态的完整 wheel：安装一条命令、无需再联网下载宿主。
# 做法：先按 PyPI 同一套配置打出不含宿主的 wheel，再把宿主目录注入并重算 RECORD，
# 保证两份 wheel 除 runtime/ 外完全一致，不会出现打包配置漂移。
#
# 用法：
#   ./tools/build_full_wheel.ps1                          # x64
#   ./tools/build_full_wheel.ps1 -Platform ARM64 -SkipHostBuild  # 宿主 zip 已构建过时

param(
    [ValidateSet("x64", "ARM64")]
    [string]$Platform = "x64",

    [switch]$SkipHostBuild
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$hostDir = Join-Path $root "python\uniiewinui3\runtime\UniieWinUI3.Host"

if (-not $SkipHostBuild) {
    & "$PSScriptRoot\build_host.ps1" -Platform $Platform -Configuration Release
    if ($LASTEXITCODE -ne 0) { throw "宿主构建失败" }
}

if (-not (Test-Path (Join-Path $hostDir "UniieWinUI3.Host.exe"))) {
    throw "找不到 $hostDir\UniieWinUI3.Host.exe，请先构建宿主"
}

& "$PSScriptRoot\build_wheel.ps1" -Platform $Platform -OutDir "dist/release"
if ($LASTEXITCODE -ne 0) { throw "wheel 构建失败" }

$tag = if ($Platform -eq "ARM64") { "win_arm64" } else { "win_amd64" }
$wheel = Get-ChildItem "$root\dist\release\uniiewinui3-*-$tag.whl" |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $wheel) { throw "找不到 dist/release 下的 $tag wheel" }

python "$PSScriptRoot\add_host_to_wheel.py" $wheel.FullName $hostDir
if ($LASTEXITCODE -ne 0) { throw "注入宿主失败" }
