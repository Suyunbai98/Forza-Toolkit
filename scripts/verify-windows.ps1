param(
    [string]$Configuration = "Release",
    [switch]$SkipPublish
)

$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $true
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
Push-Location $root

function Invoke-Native([string]$StepName, [scriptblock]$Command) {
    $global:LASTEXITCODE = 0
    & $Command
    if ($LASTEXITCODE -ne 0) {
        throw "[$StepName] 执行失败，退出码：$LASTEXITCODE"
    }
}

function Assert-File([string]$Path) {
    if (-not (Test-Path $Path)) { throw "缺少预期文件: $Path" }
    Write-Host "  OK  $Path"
}

try {
    Write-Host "== dotnet =="
    Invoke-Native "dotnet --version" { dotnet --version }

    Write-Host "== restore =="
    Invoke-Native "dotnet restore" { dotnet restore FH6Manager.slnx }

    Write-Host "== build =="
    Invoke-Native "dotnet build" { dotnet build FH6Manager.slnx -c $Configuration --no-restore -v m }

    Write-Host "== tests =="
    Invoke-Native "Core.Tests" { dotnet test tests/FH6Manager.Core.Tests/FH6Manager.Core.Tests.csproj -c $Configuration --no-build -v m }
    Invoke-Native "Render.Tests" { dotnet test tests/FH6Manager.Render.Tests/FH6Manager.Render.Tests.csproj -c $Configuration --no-build -v m }
    Invoke-Native "App.Tests" { dotnet test tests/FH6Manager.App.Tests/FH6Manager.App.Tests.csproj -c $Configuration --no-build -v m }

    Write-Host "== package versions =="
    $cliPackages = Invoke-Native "dotnet list package" { dotnet list src/FH6Manager.Cli/FH6Manager.Cli.csproj package --include-transitive }
    if (-not ($cliPackages | Select-String "SkiaSharp\s+3\.119\.0")) {
        throw "CLI 的 SkiaSharp 版本不是 3.119.0（检查 Directory.Packages.props）"
    }

    Write-Host "== CLI smoke =="
    $cli = Join-Path $root "src/FH6Manager.Cli/bin/$Configuration/net10.0/FH6Manager.Cli.exe"
    Assert-File $cli
    Invoke-Native "CLI help" { & $cli help | Out-Null }

    if (-not $SkipPublish) {
        $out = Join-Path $root "artifacts/verify"
        Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue

        Write-Host "== publish app (multi-file, self-contained) =="
        Invoke-Native "publish app" { dotnet publish src/FH6Manager.App/FH6Manager.App.csproj -c $Configuration -r win-x64 --self-contained true -o "$out/app" -v m }

        Write-Host "== publish launcher =="
        Invoke-Native "publish launcher" { dotnet publish src/FH6Launcher/FH6Launcher.csproj -c $Configuration -r win-x64 --self-contained true -p:PublishSingleFile=true -p:PublishTrimmed=true -o "$out/launcher" -v m }

        Assert-File "$out/app/FH6Manager.exe"
        Assert-File "$out/app/FH6Manager.dll"
        Assert-File "$out/app/SkiaSharp.dll"
        Assert-File "$out/launcher/FH6Launcher.exe"

        $skiaVersion = (Get-Item "$out/app/SkiaSharp.dll").VersionInfo.FileVersion
        Write-Host "  SkiaSharp runtime: $skiaVersion"
        if (-not $skiaVersion.StartsWith("3.119")) {
            throw "发布的 SkiaSharp 版本不是预期的 3.119.x：$skiaVersion"
        }
    }

    Write-Host ""
    Write-Host "验证通过。"
}
finally {
    Pop-Location
}
