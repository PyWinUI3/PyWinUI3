# 打出可发布的 Python wheel（只含 Python 代码，不含宿主 exe）
#
# 宿主 exe 由 tools/package_host.ps1 单独打成 zip 发到 GitHub Release，
# 用户安装后运行 `python -c "import uniiewinui3; uniiewinui3.install_host()"` 下载。
#
# 为什么还要 retag：wheel 内容虽然是纯 Python，但包只支持 Windows，
# setuptools 默认给 py3-none-any 会让 pip 在 Linux/macOS 上装成功、启动才炸；
# 把平台标签改成 win_amd64 / win_arm64 后，非 Windows 在安装阶段就被拒绝。
#
# 用法：
#   ./tools/build_wheel.ps1                 # x64
#   ./tools/build_wheel.ps1 -Platform ARM64 # ARM64

param(
    [ValidateSet("x64", "ARM64")]
    [string]$Platform = "x64",

    [string]$OutDir = "dist"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root $OutDir
New-Item -ItemType Directory -Path $dist -Force | Out-Null

Write-Host "[wheel] 打包 Python wheel ..." -ForegroundColor Cyan
# 清掉旧的 build/lib 和 egg-info（SOURCES.txt 里可能残留 runtime 宿主）
if (Test-Path "$root\python\build") {
    Remove-Item "$root\python\build" -Recurse -Force
}
if (Test-Path "$root\python\uniiewinui3.egg-info") {
    Remove-Item "$root\python\uniiewinui3.egg-info" -Recurse -Force
}
Push-Location "$root\python"
try {
    python -m build --wheel --outdir $dist
    if ($LASTEXITCODE -ne 0) { throw "python -m build 失败（确认已安装 build 包：pip install build）" }
}
finally {
    Pop-Location
}

# 只处理刚生成的那个 none-any wheel
$wheel = Get-ChildItem "$dist\uniiewinui3-*-py3-none-any.whl" -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1

if (-not $wheel) {
    throw "$dist 下没有找到 uniiewinui3-*-py3-none-any.whl"
}

$tag = if ($Platform -eq "ARM64") { "win_arm64" } else { "win_amd64" }

Write-Host "[wheel] 修正平台标签 -> $tag ..." -ForegroundColor Cyan
python "$PSScriptRoot\retag_wheel.py" $wheel.FullName --platform $tag
if ($LASTEXITCODE -ne 0) { throw "平台标签修正失败" }

$final = Get-ChildItem "$dist\uniiewinui3-*-$tag.whl" |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1

Write-Host ""
Write-Host "[wheel] 完成：$($final.Name)  ($([math]::Round($final.Length / 1KB, 1)) KB)" -ForegroundColor Green
Write-Host "[wheel] 安装：pip install `"$($final.FullName)`""
Write-Host "[wheel] 宿主需另行下载：python -c `"import uniiewinui3; uniiewinui3.install_host()`""
