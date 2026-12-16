# EnvManager 发布脚本
# 产物:
#   publish\install   安装版(framework-dependent,供 Inno Setup 打包)
#   publish\portable  便携版(单文件 self-contained,免装 .NET)
# 用法: powershell -File scripts\publish.ps1
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$proj = Join-Path $root "src\EnvManager.App\EnvManager.App.csproj"
$outInstall = Join-Path $root "publish\install"
$outPortable = Join-Path $root "publish\portable"

$version = (Select-String -Path $proj -Pattern '<Version>([^<]+)</Version>').Matches[0].Groups[1].Value
Write-Host "==> 安装版(framework-dependent, v$version)..." -ForegroundColor Cyan
dotnet publish $proj -c Release -r win-x64 --self-contained false -p:Version=$version -o $outInstall
if ($LASTEXITCODE -ne 0) { throw "安装版发布失败" }

Write-Host "==> 便携版(单文件 self-contained)..." -ForegroundColor Cyan
dotnet publish $proj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:Version=$version -o $outPortable
if ($LASTEXITCODE -ne 0) { throw "便携版发布失败" }

Write-Host "==> 完成" -ForegroundColor Green
Write-Host "  安装版: $outInstall"
Write-Host "  便携版: $outPortable"
Write-Host "  安装包: 安装 Inno Setup 6 后运行  iscc /DMyAppVersion=$version installer\envmanager.iss"
