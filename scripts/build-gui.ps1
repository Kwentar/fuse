param([string]$OutputDir='dist/windows-0.4')
. "$PSScriptRoot/go-env.ps1"
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    New-Item -ItemType Directory -Force $OutputDir | Out-Null
    go build -trimpath -ldflags '-s -w' -o "$OutputDir/messenger.exe" ./cmd/client
    if ($LASTEXITCODE) { throw 'Engine build failed' }
    $relayDir=Join-Path $OutputDir 'relay'
    New-Item -ItemType Directory -Force $relayDir | Out-Null
    go build -trimpath -ldflags '-s -w' -o "$OutputDir/relay-setup.exe" ./cmd/relay-setup
    if ($LASTEXITCODE) { throw 'Relay installer build failed' }
    $priorOS=$env:GOOS
    $priorArch=$env:GOARCH
    try {
        $env:GOOS='linux'
        $env:GOARCH='amd64'
        go build -trimpath -ldflags '-s -w' -o "$relayDir/bootstrap-node-linux-amd64" ./cmd/bootstrap
        if ($LASTEXITCODE) { throw 'Linux relay build failed' }
    } finally { $env:GOOS=$priorOS; $env:GOARCH=$priorArch }
    $guiOut='/out:'+([IO.Path]::GetFullPath((Join-Path $OutputDir 'fuse.exe')))
    $sources = @(Get-ChildItem -LiteralPath gui -Filter *.cs -File | ForEach-Object FullName)
    & 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe' /nologo /target:winexe /win32icon:gui\fuse.ico /platform:x64 $guiOut /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll /reference:System.Core.dll @sources
    if ($LASTEXITCODE) { throw 'GUI build failed' }
} finally { Pop-Location }
