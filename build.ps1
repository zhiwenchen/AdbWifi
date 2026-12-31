param([switch]$SelfContained, [string]$OutputDirectory = '')
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
$env:MSBuildEnableWorkloadResolver = 'false'
$projectRoot = $PSScriptRoot
& "$projectRoot\restore-tools.ps1"
$publishDirectory = if (!$OutputDirectory) { Join-Path $projectRoot 'artifacts\AdbWifi' } elseif ([IO.Path]::IsPathRooted($OutputDirectory)) { $OutputDirectory } else { Join-Path $projectRoot $OutputDirectory }
$archivePath = Join-Path (Split-Path $publishDirectory -Parent) ((Split-Path $publishDirectory -Leaf) + '-win-x64.zip')
dotnet run --project "$projectRoot\AdbWifi.Tests\AdbWifi.Tests.csproj" -c Release -p:NuGetAudit=false
if ($LASTEXITCODE -ne 0) { throw '验证失败，停止打包。' }
$selfContainedValue = if ($SelfContained) { 'true' } else { 'false' }
dotnet publish "$projectRoot\AdbWifi.App\AdbWifi.App.csproj" -c Release -r win-x64 --self-contained $selfContainedValue -p:PublishSingleFile=true -p:NuGetAudit=false --ignore-failed-sources -o $publishDirectory
if ($LASTEXITCODE -ne 0) { throw '编译失败。' }
foreach ($uiCheck in @('menu', 'tray', 'tray-startup', 'repaint', 'forget', 'devices', 'monitor', 'install', 'mirror', 'themes', 'qrcode')) {
    $uiReport = "$projectRoot\artifacts\$uiCheck-checks.txt"
    $uiTest = Start-Process -FilePath "$publishDirectory\AdbWifi.exe" -ArgumentList @("--smoke-$uiCheck", ('"' + $uiReport + '"')) -WindowStyle Hidden -PassThru -Wait
    if ($uiTest.ExitCode -ne 0) { throw "界面 $uiCheck 验证失败：$uiReport.error.txt" }
    if ($uiCheck -ne 'qrcode') { Get-Content -LiteralPath $uiReport }
}
$qrReport = "$projectRoot\artifacts\qrcode-checks.txt"
dotnet run --project "$projectRoot\AdbWifi.Tests\AdbWifi.Tests.csproj" -c Release --no-build -- --decode-qr $qrReport
if ($LASTEXITCODE -ne 0) { throw '二维码解码验证失败，停止打包。' }
Copy-Item -LiteralPath "$projectRoot\README.md" -Destination "$publishDirectory\使用说明.md" -Force
$images = New-Item -Path "$publishDirectory\docs\images" -ItemType Directory -Force
Copy-Item -Path "$projectRoot\docs\images\*.png" -Destination $images.FullName -Force
Copy-Item -LiteralPath "$projectRoot\DEVELOPING.md" -Destination $publishDirectory -Force
Copy-Item -LiteralPath "$projectRoot\docs\UI_DESIGN_SYSTEM.md" -Destination "$publishDirectory\docs" -Force
Copy-Item -LiteralPath "$projectRoot\THIRD-PARTY-LICENSES.txt" -Destination "$publishDirectory\THIRD-PARTY-LICENSES.txt" -Force
Compress-Archive -Path "$publishDirectory\*" -DestinationPath $archivePath -Force
Write-Host "生成完成：$publishDirectory\AdbWifi.exe"
