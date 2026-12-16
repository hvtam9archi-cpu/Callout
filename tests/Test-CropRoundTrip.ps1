param(
    [Parameter(Mandatory = $true)][string]$CoreConsolePath,
    [Parameter(Mandatory = $true)][string]$TemplatePath
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$assembly = Join-Path $PSScriptRoot 'AutoCAD\bin\x64\Release\net48\Callout.NativeTests.dll'
$plugin = Join-Path $repositoryRoot 'Callout\bin\x64\Release\Callout.dll'
$portabilityAssembly = Join-Path $PSScriptRoot 'Portability\bin\x64\Release\net48\Callout.PortabilityTests.dll'
if (!(Test-Path -LiteralPath $assembly)) { throw 'Build Callout.NativeTests.csproj first.' }
if (!(Test-Path -LiteralPath $portabilityAssembly)) { throw 'Build Callout.PortabilityTests.csproj first.' }
$testId = [Guid]::NewGuid().ToString('N')
$testRoot = Join-Path $env:TEMP ('CalloutNative-' + $testId)
New-Item -ItemType Directory -Path $testRoot | Out-Null
$testInput = Join-Path $testRoot ('input' + [IO.Path]::GetExtension($TemplatePath))
Copy-Item -LiteralPath $TemplatePath -Destination $testInput
$script = Join-Path $testRoot 'run.scr'
$lines = @(
    '(setq ctTestSecureLoad (getvar "SECURELOAD"))',
    '(setvar "SECURELOAD" 0)',
    '_.NETLOAD',
    ('"' + $assembly.Replace('\', '/') + '"'),
    '(setvar "SECURELOAD" ctTestSecureLoad)',
    'CTNATIVEREGRESSION',
    'CTCROPSETUP',
    'CTCROPCHECK',
    'CTCROPDEPTH',
    'CTCROPCHECKINVERTED',
    'CTCROPREAPPLY',
    'CTCROPCHECK',
    '_.U',
    '_.REDO',
    'CTCROPCHECK',
    'CTCROPREPLACE',
    'CTCROPCHECK',
    'CTCROPDELETE',
    'CTCROPCHECKDELETED',
    '_.U',
    '_.REDO',
    'CTCROPCHECKDELETED',
    '_.U',
    'CTCROPCHECK',
    'CTCROPBEFOREEXTRACT',
    '(setq ctOriginalArrow (getvar "DIMBLK"))',
    'CT',
    '(cttestsource)',
    '(cttestboundary)',
    '220,160,0',
    '1',
    '(if (not (equal ctOriginalArrow (getvar "DIMBLK"))) (princ "CT_DIMBLK_CHANGED"))',
    'CTCROPCAPTUREEXTRACT',
    '_.U',
    'CTCROPCHECKEXTRACTUNDO',
    '_.REDO',
    'CTCROPCHECKEXTRACT',
    'CTCROPBEFOREEXTRACT',
    'CT1',
    '(cttestsource)',
    '(cttestboundary)',
    '420,160,0',
    '1',
    'CTCROPCAPTUREEXTRACT',
    '_.U',
    'CTCROPCHECKEXTRACTUNDO',
    '_.REDO',
    'CTCROPCHECKEXTRACT',
    'CTCROPREPEATSETUP',
    'CTCROPBEFOREEXTRACT',
    'CT1',
    '(cttestsource)',
    '(cttestsecondboundary)',
    '620,160,0',
    '1',
    'CTCROPCAPTUREEXTRACT',
    'CTCROPCHECKEXTRACT',
    'CTCROPFINISH',
    'CTFIXCROP',
    'CTLEADERSETUP',
    'CTLEADEREDIT',
    'CTLEADERCHECKEDIT',
    '_.U',
    '_.REDO',
    'CTLEADERCHECKEDIT',
    '_.U',
    'CTLEADERCHECKUNDO',
    'CTLEADERFINISH',
    'CTERASEDSAVESETUP',
    '_.SAVEAS',
    '_2018',
    ('"' + (Join-Path $testRoot 'erased-qsave.dwg').Replace('\', '/') + '"'),
    '_.QSAVE',
    '_.QSAVE',
    '_.QSAVE',
    'CTERASEDSAVECHECK',
    'CTBUBSETUP',
    'CTBUBCHECKBASE',
    'CTBUBMOVE',
    'CTBUBCHECKMOVE',
    '_.U',
    '_.REDO',
    'CTBUBCHECKMOVE',
    '_.U',
    'CTBUBCHECKBASE',
    'CTBUBMOVE',
    'CTBUBDOT',
    'CTBUBCHECKDOT',
    'CTBUBHEAD',
    'CTBUBCHECKHEAD',
    'CTBUBSCALE',
    'CTBUBCHECKSCALE',
    'CTBUBCOPY',
    'CTBUBCOPYMOVE',
    'CTBUBCHECKCOPY',
    'CTCHECKSMARTDOTS',
    'CTBUBCHECKROUNDTRIP',
    'CTBUBCAPTUREUNLINK',
    'CT1UNLINK',
    '(cttestbubbleleader)',
    'CTBUBMOVE',
    'CTBUBCHECKUNLINK',
    'CT1LINK',
    '(cttestbubble)',
    '(cttestbubbleleader)',
    '(cttestbubbledot)',
    'CTBUBMOVE',
    'CTBUBCHECKRELINK',
    'CTBUBFINISH',
    'CTPOSSETUP',
    'CTPOSCHECKINITIAL',
    'CTPOSFRAMEEDIT',
    'CTPOSCHECKEDIT',
    '_.U',
    '_.REDO',
    'CTPOSCHECKEDIT',
    '_.U',
    'CTPOSCHECKINITIAL',
    'CTPOSFRAMEEDIT',
    'CTPOSCHECKEDIT',
    '_.QSAVE',
    'CTPOSCHECKSAVED',
    'CTPOSUNRELATED',
    'CTPOSFINISH',
    'CTFRAMEINDEXSETUP',
    'CTFRAMEINDEXEDIT',
    'CTFRAMEINDEXEDIT',
    'CTFRAMEINDEXEDIT',
    'CTFRAMEINDEXEDIT',
    'CTFRAMEINDEXEDIT',
    'CTFRAMEINDEXEDIT',
    'CTFRAMEINDEXEDIT',
    'CTFRAMEINDEXEDIT',
    'CTFRAMEINDEXEDIT',
    'CTFRAMEINDEXEDIT',
    'CTFRAMEINDEXISOLATION',
    'CTFRAMEINDEXEDIT',
    'CTFRAMEINDEXCHECK',
    'CTFRAMEINDEXMOVE',
    '_.U',
    '_.REDO',
    'CTFRAMEINDEXCHECKMOVE',
    'CTFRAMEINDEXEDIT',
    'CTFRAMEINDEXCHECKOLD',
    '_.U',
    '_.U',
    'CTFRAMEINDEXEDIT',
    'CTFRAMEINDEXCHECKRESTORED',
    'CTFRAMEINDEXMOVE',
    'CTFRAMEINDEXMOVEFRAME',
    'CTFRAMEINDEXCHECKFRAME',
    'CTFRAMEINDEXFINISH',
    '_.QUIT',
    '_N',
    ''
)
Set-Content -LiteralPath $script -Value $lines -Encoding ascii
$previousOutput = $env:CALLOUT_TEST_OUTPUT
$previousHash = $env:CALLOUT_EXPECTED_HASH
try {
    $env:CALLOUT_TEST_OUTPUT = $testRoot
    $env:CALLOUT_EXPECTED_HASH = (Get-FileHash -LiteralPath $plugin -Algorithm SHA256).Hash
    $arguments = @('/i', ('"' + $testInput + '"'), '/s', ('"' + $script + '"'),
        '/l', 'en-US', '/isolate', ('CalloutRegression-' + $testId), ('"' + (Join-Path $testRoot 'profile') + '"'), '/readonly')
    $process = Start-Process -FilePath $CoreConsolePath -ArgumentList $arguments -WindowStyle Hidden -PassThru `
        -RedirectStandardOutput (Join-Path $testRoot 'console.log') -RedirectStandardError (Join-Path $testRoot 'console.err')
    Write-Output "AutoCAD test logs: $testRoot"
    if (!$process.WaitForExit(45000)) {
        Stop-Process -Id $process.Id
        throw "Test-only Core Console timed out. See $testRoot"
    }
    $result = Join-Path $testRoot 'result.txt'
    if (!(Test-Path -LiteralPath $result)) { throw "Core Console did not run the tests. See $testRoot" }
    $text = Get-Content -LiteralPath $result -Raw
    Write-Output $text
    if (!$text.StartsWith('PASS:')) { throw "Native crop regression failed. See $result" }
    Get-Content -LiteralPath (Join-Path $testRoot 'erased-references.txt')
    Get-Content -LiteralPath (Join-Path $testRoot 'jig-preview.txt')
    Get-Content -LiteralPath (Join-Path $testRoot 'annotations.txt')
    $cropWatcherResult = Join-Path $testRoot 'crop-watcher.txt'
    if (!(Test-Path -LiteralPath $cropWatcherResult)) { throw 'Crop watcher tests did not run.' }
    $cropWatcherText = Get-Content -LiteralPath $cropWatcherResult -Raw
    Write-Output $cropWatcherText
    if (!$cropWatcherText.StartsWith('PASS:')) { throw "Crop watcher regression failed. See $cropWatcherResult" }
    $leaderResult = Join-Path $testRoot 'leader-commands.txt'
    if (!(Test-Path -LiteralPath $leaderResult)) { throw 'Native leader command tests did not run.' }
    $leaderText = Get-Content -LiteralPath $leaderResult -Raw
    Write-Output $leaderText
    if (!$leaderText.StartsWith('PASS:')) { throw "Native leader regression failed. See $leaderResult" }
    $erasedSaveText = Get-Content -LiteralPath (Join-Path $testRoot 'erased-save-commands.txt') -Raw
    Write-Output $erasedSaveText
    if (!$erasedSaveText.StartsWith('PASS:')) { throw 'Erased-reference QSAVE regression failed.' }
    $bubbleLinks = Get-Content -LiteralPath (Join-Path $testRoot 'bubble-leader-links.txt') -Raw
    Write-Output $bubbleLinks
    if (!$bubbleLinks.StartsWith('PASS:')) { throw 'CT/CT1 linked leader editing regression failed.' }
    $consoleText = Get-Content -LiteralPath (Join-Path $testRoot 'console.log') -Encoding Unicode -Raw
    if ($consoleText -match '(?m)^CT_DIMBLK_CHANGED|\[Callout\] Crop repair failed' -or
        $consoleText -notmatch '\[Callout\] Crop repair complete') {
        throw "DIMBLK preservation or CTFIXCROP failed. See $testRoot\console.log"
    }
    if ($consoleText -match '\[Callout Watcher[^\r\n]*\][^\r\n]*e(?:Was|Permanently)Erased') {
        throw "Watcher reported an erased-object error. See $testRoot\console.log"
    }
    $positionText = Get-Content -LiteralPath (Join-Path $testRoot 'positional-watcher.txt') -Raw
    Write-Output $positionText
    if (!$positionText.StartsWith('PASS:')) { throw 'CT1 positional watcher regression failed.' }
    Get-Content -LiteralPath (Join-Path $testRoot 'frame-index-benchmark.txt')
    $frameIndex = Get-Content -LiteralPath (Join-Path $testRoot 'frame-index.txt') -Raw
    Write-Output $frameIndex
    if (!$frameIndex.StartsWith('PASS:')) { throw 'CT1 per-frame index regression failed.' }
    Get-Content -LiteralPath (Join-Path $testRoot 'incremental-leaders.txt')

    # A fresh process and a separate assembly with no Callout reference are
    # essential: side databases in the first process still have the plugin loaded.
    $noPluginScript = Join-Path $testRoot 'no-plugin.scr'
    Set-Content -LiteralPath $noPluginScript -Encoding ascii -Value @(
        '(setvar "APPAUTOLOAD" 0)',
        '(setq ctTestSecureLoad (getvar "SECURELOAD"))',
        '(setvar "SECURELOAD" 0)',
        '_.NETLOAD',
        ('"' + $portabilityAssembly.Replace('\', '/') + '"'),
        '(setvar "SECURELOAD" ctTestSecureLoad)',
        '_.REGENALL',
        '_.ZOOM',
        '_E',
        'CTNOPLUGINTEST',
        '_.QUIT',
        '_N',
        ''
    )
    $portableDrawing = Join-Path $testRoot 'portable-callout.dwg'
    $noPluginArguments = @('/i', ('"' + $portableDrawing + '"'), '/s', ('"' + $noPluginScript + '"'),
        '/l', 'en-US', '/isolate', ('CalloutNoPlugin-' + $testId), ('"' + (Join-Path $testRoot 'no-plugin-profile') + '"'), '/readonly')
    $noPluginProcess = Start-Process -FilePath $CoreConsolePath -ArgumentList $noPluginArguments -WindowStyle Hidden -PassThru `
        -RedirectStandardOutput (Join-Path $testRoot 'no-plugin-console.log') -RedirectStandardError (Join-Path $testRoot 'no-plugin-console.err')
    if (!$noPluginProcess.WaitForExit(45000)) {
        Stop-Process -Id $noPluginProcess.Id
        throw "No-plugin Core Console timed out. See $testRoot"
    }
    $noPluginResult = Join-Path $testRoot 'no-plugin-result.txt'
    if (!(Test-Path -LiteralPath $noPluginResult)) { throw "No-plugin tests did not run. See $testRoot" }
    $noPluginText = Get-Content -LiteralPath $noPluginResult -Raw
    Write-Output $noPluginText
    if (!$noPluginText.StartsWith('PASS:')) { throw "No-plugin portability regression failed. See $noPluginResult" }
}
finally {
    $env:CALLOUT_TEST_OUTPUT = $previousOutput
    $env:CALLOUT_EXPECTED_HASH = $previousHash
}
