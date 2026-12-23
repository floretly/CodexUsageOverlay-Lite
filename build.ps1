$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$outputDir = Join-Path $projectRoot 'bin'
$iconPath = Join-Path $projectRoot 'installer-assets\app-icon.ico'
$manifestPath = Join-Path $projectRoot 'app.manifest'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    throw "Missing .NET Framework compiler: $compiler"
}
if (-not (Test-Path -LiteralPath $iconPath) -or
    -not (Test-Path -LiteralPath $manifestPath)) {
    throw 'Missing installer asset.'
}

New-Item -ItemType Directory -Path $outputDir -Force | Out-Null

& $compiler /nologo /target:winexe /optimize+ /platform:anycpu `
    "/out:$outputDir\QuotaBar.exe" `
    "/win32icon:$iconPath" `
    "/win32manifest:$manifestPath" `
    /reference:System.dll `
    /reference:System.Core.dll `
    /reference:System.Drawing.dll `
    /reference:System.Web.Extensions.dll `
    /reference:System.Windows.Forms.dll `
    (Join-Path $projectRoot 'AssemblyInfo.cs') `
    (Join-Path $projectRoot 'ProductInfo.cs') `
    (Join-Path $projectRoot 'AppDataPaths.cs') `
    (Join-Path $projectRoot 'UiRendering.cs') `
    (Join-Path $projectRoot 'OverlayInteraction.cs') `
    (Join-Path $projectRoot 'UsageData.cs') `
    (Join-Path $projectRoot 'UsageTrustPolicy.cs') `
    (Join-Path $projectRoot 'GitHubReleaseUpdateService.cs') `
    (Join-Path $projectRoot 'UpdateInstaller.cs') `
    (Join-Path $projectRoot 'Program.cs') `
    (Join-Path $projectRoot 'OverlaySettings.cs') `
    (Join-Path $projectRoot 'ResetRadarService.cs') `
    (Join-Path $projectRoot 'ResetRadarBannerForm.cs') `
    (Join-Path $projectRoot 'CodexAppServerClient.cs')

if ($LASTEXITCODE -ne 0) {
    throw "Build failed with exit code $LASTEXITCODE"
}

& $compiler /nologo /target:winexe /optimize+ /platform:anycpu `
    "/out:$outputDir\QuotaBarLauncher.exe" `
    "/win32icon:$iconPath" `
    "/win32manifest:$manifestPath" `
    /reference:System.dll `
    /reference:System.Drawing.dll `
    /reference:System.Web.Extensions.dll `
    /reference:System.Windows.Forms.dll `
    (Join-Path $projectRoot 'AssemblyInfo.cs') `
    (Join-Path $projectRoot 'ProductInfo.cs') `
    (Join-Path $projectRoot 'OverlayLauncher.cs') `
    (Join-Path $projectRoot 'GitHubReleaseUpdateService.cs') `
    (Join-Path $projectRoot 'UpdateInstaller.cs')

if ($LASTEXITCODE -ne 0) {
    throw "Launcher build failed with exit code $LASTEXITCODE"
}

Get-Item -LiteralPath (Join-Path $outputDir 'QuotaBar.exe')
Get-Item -LiteralPath (Join-Path $outputDir 'QuotaBarLauncher.exe')
