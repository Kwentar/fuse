param([string]$NetworkConfig='', [ValidatePattern('^[A-Za-z0-9._-]+$')][string]$Serial='emulator-5554', [ipaddress]$LanAddress,[switch]$RelayOnly,[switch]$UsbBootstrap,[string]$WindowsClient)
$ErrorActionPreference='Stop'
$project=Split-Path -Parent $PSScriptRoot
Push-Location $project
$processes=@()
$reversePorts=@()
try {
    $adb=Join-Path $project '.tools/android/sdk/platform-tools/adb.exe'
    $physical=$Serial -notmatch '^emulator-[0-9]+$'
    if($UsbBootstrap -and (!$physical -or $RelayOnly -or $NetworkConfig)){throw 'USB bootstrap is only for a physical LAN test with a disposable local relay'}
    if($RelayOnly -and !$NetworkConfig){throw '-RelayOnly requires an explicit test -NetworkConfig'}
    if($physical -and !$LanAddress -and !$RelayOnly){throw 'Pass the local Windows Wi-Fi IPv4 address with -LanAddress'}
    $bindAddress=if($LanAddress){$LanAddress.IPAddressToString}else{'127.0.0.1'}
    $phoneHost=if($physical){$bindAddress}else{'10.0.2.2'}
    $testPackage='org.p2pmessenger.app.uitest'
    . "$PSScriptRoot/go-env.ps1"
    $folder=Join-Path $project ('.local/android-integration-'+[guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory $folder | Out-Null
    if($WindowsClient){
        $exe=(Resolve-Path -LiteralPath $WindowsClient).Path
    }else{
        $exe=Join-Path $folder 'messenger.exe'
        go build -trimpath -ldflags '-s -w -checklinkname=0' -o $exe ./cmd/client
        if($LASTEXITCODE){throw 'Windows engine build failed'}
    }
    if($NetworkConfig){
        $network=Get-Content -LiteralPath $NetworkConfig -Raw | ConvertFrom-Json
        $androidRelay=@($network.relay_nodes)[0]
        if(-not $androidRelay){throw 'A test relay is required'}
    }else{
        $server=Join-Path $folder 'bootstrap.exe'
        go build -trimpath -ldflags '-s -w -checklinkname=0' -o $server ./cmd/bootstrap
        if($LASTEXITCODE){throw 'Local relay build failed'}
        $relayBind=if($UsbBootstrap){'127.0.0.1'}else{$bindAddress}
        foreach($name in 'initial','invited'){
            $cfg=Join-Path $folder "$name.json"
            $serverConfig=@{data_dir=(Join-Path $folder $name);listen_addrs=@("/ip4/$relayBind/tcp/0");allow_private_addresses=$true}
            [IO.File]::WriteAllText($cfg,($serverConfig|ConvertTo-Json),[Text.UTF8Encoding]::new($false))
            $relayProcess=Start-Process $server -ArgumentList "-config `"$cfg`"" -PassThru -WindowStyle Hidden -RedirectStandardOutput "$folder/$name.log" -RedirectStandardError "$folder/$name.err"
            $processes+=$relayProcess
            $until=(Get-Date).AddSeconds(20)
            do {Start-Sleep -Milliseconds 200;$line=Get-Content "$folder/$name.log" -TotalCount 1}while(!$line -and !$relayProcess.HasExited -and (Get-Date) -lt $until)
            if(!$line){throw "Test relay $name did not start"}
            $localAddress=(($line|ConvertFrom-Json).addresses|Select-Object -First 1)
            $deviceAddress=$localAddress.Replace("/ip4/$bindAddress/","/ip4/$phoneHost/")
            if($UsbBootstrap){
                $relayPort=$localAddress.Split('/')[4]
                & $adb -s $Serial reverse --no-rebind "tcp:$relayPort" "tcp:$relayPort"
                if($LASTEXITCODE){throw 'USB bootstrap port unavailable'}
                $reversePorts+=$relayPort
                $deviceAddress=$localAddress
            }
            if($name -eq 'initial'){
                $network=@{relay_nodes=@($localAddress);bootstrap_nodes=@($localAddress)}
                $androidRelay=$deviceAddress
            }else{$invitedRelay=$deviceAddress}
        }
    }
    $data=Join-Path $folder 'windows'
    function Client($arguments){$out=& $exe --data-dir $data --json @arguments;if($LASTEXITCODE){throw "Client failed: $out"};@($out|ForEach-Object{$_|ConvertFrom-Json})}
    $winID=(Client @('init')).peer_id
    $configPath=Join-Path $data 'config.json'
    $config=Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
    $listen=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Parse($bindAddress),0)
    $listen.Start();$directPort=$listen.LocalEndpoint.Port;$listen.Stop()
    $config.direct_listen_addrs=@("/ip4/$bindAddress/tcp/$directPort")
    $config.smart_routing=!$RelayOnly
    if($RelayOnly){$config.direct_listen_addrs=@()}
    $config.allow_private_addresses=!$RelayOnly
    $config.bootstrap_nodes=@($network.bootstrap_nodes)
    $config.relay_nodes=@($network.relay_nodes)
    [IO.File]::WriteAllText($configPath,($config|ConvertTo-Json -Depth 10),[Text.UTF8Encoding]::new($false))
    $processes+=Start-Process $exe -ArgumentList "--data-dir `"$data`" run" -PassThru -WindowStyle Hidden -RedirectStandardOutput "$folder/windows.log" -RedirectStandardError "$folder/windows.err"
    $apk=if($physical){'dist/android/fuse-0.5.2-preview-test-arm64.apk'}else{'dist/android/fuse-0.5.2-preview-emulator-x86_64.apk'}
    & $adb -s $Serial install -r $apk
    if($LASTEXITCODE){throw 'APK install failed'}
    & $adb -s $Serial shell pm grant --user current $testPackage android.permission.POST_NOTIFICATIONS
    $mode=if($RelayOnly){'relay'}else{'lan'}
    $invitationOption=if($invitedRelay){"-e invited $invitedRelay"}else{''}
    $test=Start-Process $adb -ArgumentList "-s $Serial shell am instrument --user current -w $invitationOption -e mode $mode -e endpoint ${phoneHost}:$directPort -e relay $androidRelay -e peer $winID $testPackage/org.p2pmessenger.app.SmokeTest" -PassThru -WindowStyle Hidden -RedirectStandardOutput "$folder/test.log" -RedirectStandardError "$folder/test.err"
    $processes+=$test
    $end=(Get-Date).AddSeconds(120);$androidID=''
    do {
        Start-Sleep -Seconds 1
        $log=Get-Content "$folder/test.log" -Raw -ErrorAction SilentlyContinue
        if($log -match 'peer_id=(12D3KooW\w+)'){$androidID=$Matches[1];break}
        if($test.HasExited){throw "Instrumentation exited: $log"}
    }while((Get-Date)-lt $end)
    if(-not $androidID){throw 'No Android ID'}
    Client @('add-contact',$androidID,'Android test') | Out-Null
    do {
        Start-Sleep -Seconds 1
        $log=Get-Content "$folder/test.log" -Raw
        if($log -match 'pair=ready'){break}
        if($physical -and !$RelayOnly -and !$introduced -and $log -match 'discovery=explicit' -and $log -match 'local_endpoint=([0-9.]+:[0-9]+)'){
            $endpoint=$Matches[1];try{Client @('connect-lan',$androidID,$endpoint)|Out-Null;$introduced=$true}catch{}
        }
        if($test.HasExited){throw "Instrumentation exited: $log"}
    }while((Get-Date)-lt $end)
    if($log -notmatch 'pair=ready'){throw "Android did not pair with the test client: $log"}
    if($invitedRelay){
        $invite="Fuse relay v1`n$androidRelay`n$invitedRelay"
        $sentInvite=$invite | & $exe --data-dir $data --json send $androidID --stdin
        if($LASTEXITCODE -or ($sentInvite|ConvertFrom-Json).status -ne 'delivered'){throw 'Relay invitation was not delivered'}
    }
    $reply=Client @('send',$androidID,'Hello from Windows')
    if($reply.status -ne 'delivered'){throw 'Windows text not delivered'}
    $source=Join-Path $folder 'from-windows.bin';$f=[IO.File]::Create($source);$f.SetLength(20MB);$f.Dispose()
    $sent=Client @('send-file',$androidID,$source)
    $end=(Get-Date).AddMinutes(5)
    while(-not $test.HasExited -and (Get-Date)-lt $end){Start-Sleep -Seconds 2}
    $log=Get-Content "$folder/test.log" -Raw
    if($log -notmatch 'result=PASS'){throw "Android test failed: $log"}
    $rows=Client @('files',$androidID)
    $incoming=$rows|Where-Object { $_.direction -eq 'in' -and $_.name -eq 'from-android.bin' }
    $outgoing=$rows|Where-Object file_id -eq $sent.file_id
    if($incoming.status -ne 'stored' -or $outgoing.status -ne 'delivered'){throw 'Windows file states invalid'}
    if((Get-FileHash $incoming.path).Hash.ToLowerInvariant() -ne $incoming.sha256){throw 'Windows inbound hash mismatch'}
    if($RelayOnly -and ($incoming.route -ne 'relay' -or $outgoing.route -ne 'relay')){throw 'Transfers did not use the relay'}
    $results=@{android='PASS';text='both directions';file_bytes_each=20MB;sha256='verified at both receivers';outgoing_route=$outgoing.route;incoming_route=$incoming.route;folder=$folder}
    $results|ConvertTo-Json|Set-Content "$folder/results.json"
    $results|ConvertTo-Json
} finally {foreach($reversePort in $reversePorts){& $adb -s $Serial reverse --remove "tcp:$reversePort"|Out-Null};foreach($p in $processes){if(-not $p.HasExited){Stop-Process -Id $p.Id}};Pop-Location}
