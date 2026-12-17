param(
    [string]$CoreConsolePath = 'C:\Program Files\Autodesk\AutoCAD 2023\accoreconsole.exe',
    [string]$TemplatePath = "$env:LOCALAPPDATA\Autodesk\AutoCAD 2023\R24.2\enu\Template\acadiso.dwt",
    [string]$AssemblyDirectory = "$PSScriptRoot\AutoCAD\bin\x64\Release\net48",
    [string]$DynamicSample = 'C:\Program Files\Autodesk\AutoCAD 2023\Sample\en-us\Dynamic Blocks\Architectural - Metric.dwg',
    [switch]$Plot
)
$ErrorActionPreference = 'Stop'
$testRoot = Join-Path $env:TEMP ('CropView-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testRoot | Out-Null
Write-Output "Logs: $testRoot"
$assembly = Join-Path $testRoot 'Callout.NativeTests.dll'
$plugin = Join-Path $testRoot 'Callout.dll'
Copy-Item -LiteralPath (Join-Path $AssemblyDirectory 'Callout.dll') -Destination $plugin
Copy-Item -LiteralPath (Join-Path $AssemblyDirectory 'Callout.NativeTests.dll') -Destination $assembly
Copy-Item -LiteralPath $TemplatePath -Destination (Join-Path $testRoot 'test.dwt')
$previous = $env:CALLOUT_TEST_OUTPUT
$previousSample = $env:CALLOUT_DYNAMIC_SAMPLE
$env:CALLOUT_DYNAMIC_SAMPLE = $DynamicSample
$env:CALLOUT_TEST_OUTPUT = $testRoot
function Invoke-CropViewTest([string]$phase, [string]$drawing, [string[]]$commands) {
    $scriptFile = Join-Path $testRoot "$phase.scr"
    $log = Join-Path $testRoot "$phase.log"
    $profile = Join-Path $testRoot "$phase-profile"
    $load = @(
        '(setq cvSecure (getvar "SECURELOAD"))', '(setvar "SECURELOAD" 0)',
        '_.NETLOAD', ('"' + $plugin.Replace('\', '/') + '"'),
        '_.NETLOAD', ('"' + $assembly.Replace('\', '/') + '"'),
        '(setvar "SECURELOAD" cvSecure)'
    )
    Set-Content -LiteralPath $scriptFile -Encoding ascii -Value ($load + $commands + @('_.QUIT', '_N', ''))
    $arguments = @('/i', ('"' + (Join-Path $testRoot $drawing) + '"'), '/s', ('"' + $scriptFile + '"'),
        '/l', 'en-US', '/isolate', ('CV-' + [guid]::NewGuid().ToString('N')), ('"' + $profile + '"'), '/readonly')
    $process = Start-Process -FilePath $CoreConsolePath -ArgumentList $arguments -WorkingDirectory $testRoot -WindowStyle Hidden -PassThru `
        -RedirectStandardOutput $log -RedirectStandardError (Join-Path $testRoot "$phase.err")
    if (!$process.WaitForExit(45000)) {
        Stop-Process -Id $process.Id
        throw "Test-only Core Console timed out. See $log."
    }
    $result = Join-Path $testRoot 'cropview.txt'
    if (!(Test-Path $result)) { throw "Tests did not run. See $log." }
    $checks = Get-Content -LiteralPath $result -Raw
    Write-Output $checks
    if ($checks.Contains('FAIL') -or $process.ExitCode -ne 0) { throw "Regression failed. See $log." }
}
try {
    $dwg = (Join-Path $testRoot 'view.dwg').Replace('\', '/')
    Invoke-CropViewTest 'create' 'test.dwt' @(
        'CVFIXTURE', '_.ZOOM', '_E',
        'CROPVIEWSETUP', 'Samples',
        '(ssget "_X" ''((0 . "LINE,LWPOLYLINE")(8 . "WALL")))', '',
        '(ssget "_X" ''((0 . "HATCH")(8 . "WALL")))', '', 'Pattern',
        '(ssget "_X" ''((0 . "INSERT")(2 . "COLUMN")))', '',
        '(ssget "_X" ''((0 . "TEXT,MTEXT")(8 . "TEXT")))', '',
        '(ssget "_X" ''((0 . "LINE")(8 . "GRID")))', '',
        '(ssget "_X" ''((0 . "INSERT")(2 . "GRID_HEAD")))', '', 'CODE', '3', '8',
        'CROPVIEW', '1000,2000', '11000,10000', '100', '50', 'Grid', 'Gap', '3', 'Place', '26000,2000',
        'CVCHECK', '_.U', 'CVUNDO', '_.REDO', 'CVCHECK',
        'CROPVIEWEDIT', '(cvinsert)', 'Grid', 'All', 'Both',
        'CROPVIEWEDIT', '(cvinsert)', 'Region', '1500,2500', '8500,10000', 'CVCHECKREGION',
        'CROPVIEWEDIT', '(cvinsert)', 'Region', '11000,10000', '1000,2000',
        'CROPVIEWEDIT', '(cvinsert)', 'Grid', 'Reset',
        'CROPVIEWEDIT', '(cvinsert)', 'Scale', '100', '200', 'CVCHECK200',
        'CROPVIEWEDIT', '(cvinsert)', 'Scale', '100', '100', 'CVCHECK100',
        'CROPVIEWEDIT', '(cvinsert)', 'Scale', '100', '50',
        'CROPVIEWEDIT', '(cvinsert)', 'Boundary', 'CVCHECKBORDER',
        'CROPVIEWREFRESH', '(cvinsert)', '', 'CVCHECK',
        '_.ZOOM', '_E', '_.SAVEAS', '_2018', ('"' + $dwg + '"')
    )
    if (!(Test-Path $dwg)) { throw 'Crop View was not saved.' }
    $second = @('CVCHECK', 'CROPVIEWREFRESH', '(cvinsert)', '', 'CVCHECK')
    if ($Plot) {
        $second += @('_.-PLOT','_Y','Model','DWG To PDF.pc3','ISO A3 (420.00 x 297.00 MM)','_M','_L','_N',
            '_W','22000,-1000','40000,13000','1=50','_C','_N','.','_Y','_A',
            ('"' + (Join-Path $testRoot 'plot.pdf').Replace('\', '/') + '"'),'_N','_Y')
    }
    $second += 'CVTESTCHANGES'
    if (Test-Path -LiteralPath $DynamicSample) { $second += 'CVTESTDYNAMIC' }
    Invoke-CropViewTest 'reopen' 'view.dwg' $second
    $checks = Get-Content -LiteralPath (Join-Path $testRoot 'cropview.txt')
    if (($checks -eq 'PASS view').Count -ne 5 -or $checks -notcontains 'PASS undo') { throw 'Missing checks.' }
    foreach ($case in 'fixture','scale 100','scale 200','boundary','changes','region') {
        if ($checks -notcontains "PASS $case") { throw "Missing $case." }
    }
    if ($second -contains 'CVTESTDYNAMIC' -and $checks -notcontains 'PASS dynamic') { throw 'Missing dynamic block test.' }
    if ($Plot -and !(Test-Path (Join-Path $testRoot 'plot.pdf'))) { throw 'Plot failed.' }
}
finally {
    $env:CALLOUT_TEST_OUTPUT = $previous
    $env:CALLOUT_DYNAMIC_SAMPLE = $previousSample
}
