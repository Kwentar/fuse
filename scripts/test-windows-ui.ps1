param([string]$OutputDir='dist/windows-next',[switch]$Integration,[switch]$SkipBuild)
$ErrorActionPreference='Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
$fixtureProcess=$null
$oldFixture=$env:P2PM_UI_FIXTURE
try {
    if (-not $SkipBuild) { & "$PSScriptRoot/build-gui.ps1" -OutputDir $OutputDir }
    $testRoot=Join-Path ([IO.Path]::GetFullPath('.local/windows-ui-tests')) ([Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force $testRoot | Out-Null
    $exe=Join-Path ([IO.Path]::GetFullPath($OutputDir)) 'WindowsTests.exe'
    $sources=@(Get-ChildItem gui -Filter *.cs -File | ForEach-Object FullName)
    $sources+=(Resolve-Path gui/tests/WindowsTests.cs).Path
    & 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe' /nologo /target:exe /platform:x64 /main:WindowsTests "/out:$exe" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll /reference:System.Core.dll @sources
    if($LASTEXITCODE){throw 'Windows test compilation failed'}
    $testArgs=@($testRoot)
    if($Integration){
        . "$PSScriptRoot/go-env.ps1"
        New-Item -ItemType Directory -Force .local/tests | Out-Null
        go test -c -o .local/tests/node.test.exe ./internal/node
        if($LASTEXITCODE){throw 'Fixture compilation failed'}
        $env:P2PM_UI_FIXTURE=Join-Path $testRoot 'fixture'
        New-Item -ItemType Directory -Force $env:P2PM_UI_FIXTURE | Out-Null
        $fixtureProcess=Start-Process -FilePath (Resolve-Path .local/tests/node.test.exe).Path -ArgumentList '-test.run=^TestDesktopUIFixture$','-test.v','-test.timeout=5m' -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $testRoot 'fixture.log') -RedirectStandardError (Join-Path $testRoot 'fixture-errors.log')
        $testArgs+=Join-Path $env:P2PM_UI_FIXTURE 'profile'
    }
    & $exe @testArgs
    if($LASTEXITCODE){throw 'Windows checks failed'}
    Write-Output "Artifacts: $testRoot"
} finally {
    if($fixtureProcess){
        New-Item -ItemType File -Force (Join-Path $env:P2PM_UI_FIXTURE 'stop') | Out-Null
        if(-not $fixtureProcess.WaitForExit(10000)){$fixtureProcess.Kill();$fixtureProcess.WaitForExit()}
        $fixtureProcess.Dispose()
    }
    $env:P2PM_UI_FIXTURE=$oldFixture
    Pop-Location
}
