[CmdletBinding()]
param([switch]$Test, [switch]$Stress)

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw '请使用已安装 .NET Framework 4.x 的 64 位 Windows。' }
$wpf = Join-Path (Split-Path $compiler) 'WPF'
$arguments = @('/nologo','/platform:anycpu','/optimize+','/codepage:65001',
    '/reference:System.Net.Http.dll','/reference:System.Web.Extensions.dll',
    '/reference:System.IO.Compression.dll','/reference:Accessibility.dll',
    "/reference:$wpf\UIAutomationClient.dll","/reference:$wpf\UIAutomationTypes.dll","/reference:$wpf\WindowsBase.dll")
$files = (Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot '源码') -File -Filter '*.cs').FullName
$target = Join-Path $PSScriptRoot 'artifacts\V2.1.0'
[void][IO.Directory]::CreateDirectory($target)
$binary = Join-Path $target 'MIDAS API 请求查看器 V2.1.0.exe'
& $compiler @arguments /target:winexe "/out:$binary" $files
if ($LASTEXITCODE -ne 0) { throw '查看器编译失败' }
Get-Item -LiteralPath $binary | Select-Object FullName,Length
Get-FileHash -LiteralPath $binary -Algorithm SHA256 | Select-Object -ExpandProperty Hash

if ($Test -or $Stress) {
    $testout = Join-Path $PSScriptRoot 'artifacts\checks-2.1.0'
    [void][IO.Directory]::CreateDirectory($testout)
    $tests = @('WatchChecks','ReviewChecks','NativeChecks','ExtendedChecks','RelayChecks','WindowsChecks')
    if ($Stress) { $tests += 'ScaleTest' }
    Push-Location $testout
    try {
        foreach ($suite in $tests) {
            $exe = Join-Path $testout "$suite.exe"
            $source = Join-Path $PSScriptRoot "测试\$suite.cs"
            & $compiler @arguments /target:exe "/main:$suite" "/out:$exe" $files $source
            if ($LASTEXITCODE -ne 0) { throw "$suite 编译失败" }
            Write-Output "[$suite]"
            if ($suite -eq 'ScaleTest') { & $exe 100000 100 } else { & $exe }
            if ($LASTEXITCODE -ne 0) { throw "$suite 未通过" }
        }
    } finally { Pop-Location }
}
