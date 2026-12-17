#Requires -Version 7.0
param([ValidateRange(1, 1000)][int]$Requests = 200,
      [ValidateRange(1, 100)][int]$Concurrency = 20)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$name = 'momentbee-load-' + [guid]::NewGuid().ToString('N').Substring(0,12)
$password = [guid]::NewGuid().ToString('N')
$logDir = Join-Path ([IO.Path]::GetTempPath()) $name
$process = $null
$started = $false
$variables = @('MOMENTBEE_TEST_DATABASE','ConnectionStrings__MomentBee','ASPNETCORE_URLS',
    'ASPNETCORE_ENVIRONMENT','Authentication__Jwt__SigningKey','Storage__R2__AccountId',
    'Storage__R2__Bucket','Storage__R2__AccessKeyId','Storage__R2__SecretAccessKey')
$previous = @{}
foreach ($v in $variables) { $previous[$v] = [Environment]::GetEnvironmentVariable($v) }
try {
    docker run --rm -d --name $name -e "POSTGRES_PASSWORD=$password" -e POSTGRES_DB=momentbee_test_load -p 127.0.0.1::5432 postgres:16-alpine | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Unable to start disposable PostgreSQL.' }
    $started = $true
    $ready = $false
    for ($i=0; $i -lt 60; $i++) {
        docker exec $name pg_isready -U postgres *> $null
        if ($LASTEXITCODE -eq 0) { $ready = $true; break }
        Start-Sleep -Milliseconds 500
    }
    if (-not $ready) { throw 'PostgreSQL did not become ready.' }
    $dbPort = (docker port $name 5432/tcp).Split(':')[-1]
    $env:MOMENTBEE_TEST_DATABASE = "Host=127.0.0.1;Port=$dbPort;Database=momentbee_test_load;Username=postgres;Password=$password"
    dotnet test (Join-Path $PSScriptRoot 'MomentBee.Tests.csproj') --nologo --filter FullyQualifiedName~GuestGalleryIntegrationTests
    if ($LASTEXITCODE -ne 0) { throw 'Test data setup failed.' }
    # Exercise backup and restore only inside the disposable container.
    docker exec $name pg_dump -U postgres -Fc -f /tmp/momentbee.dump momentbee_test_load
    if ($LASTEXITCODE -ne 0) { throw 'Local database dump failed.' }
    docker exec $name createdb -U postgres momentbee_test_restore
    if ($LASTEXITCODE -ne 0) { throw 'Local restore database creation failed.' }
    docker exec $name pg_restore -U postgres --exit-on-error -d momentbee_test_restore /tmp/momentbee.dump
    if ($LASTEXITCODE -ne 0) { throw 'Local database restore failed.' }
    $restoredCount = docker exec $name psql -U postgres -d momentbee_test_restore -Atc 'SELECT count(*) FROM photos'
    if ($LASTEXITCODE -ne 0 -or $restoredCount -ne '125') { throw 'Restored photo count did not match.' }
    Write-Host 'Local backup and restore verified: 125 photos.'
    $env:ConnectionStrings__MomentBee = $env:MOMENTBEE_TEST_DATABASE
    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    $env:Authentication__Jwt__SigningKey = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    $env:Storage__R2__AccountId = 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa'
    $env:Storage__R2__Bucket = 'test-bucket'
    $env:Storage__R2__AccessKeyId = 'testkey'
    $env:Storage__R2__SecretAccessKey = 'testsecret'
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $port = $listener.LocalEndpoint.Port
    $listener.Stop()
    $env:ASPNETCORE_URLS = "http://127.0.0.1:$port"
    New-Item -ItemType Directory -Path $logDir | Out-Null
    $dll = Join-Path $root 'bin/Debug/net10.0/MomentBee.Api.dll'
    $start = @{ FilePath='dotnet'; ArgumentList=@('"' + $dll + '"'); WorkingDirectory=$root
        WindowStyle='Hidden'; PassThru=$true; RedirectStandardOutput=(Join-Path $logDir 'stdout.log')
        RedirectStandardError=(Join-Path $logDir 'stderr.log') }
    $process = Start-Process @start
    $base = "http://127.0.0.1:$port"
    $ready = $false
    for ($i=0; $i -lt 60; $i++) {
        if ($process.HasExited) { throw "API exited. Inspect $logDir" }
        try { $null = Invoke-WebRequest "$base/health/ready" -TimeoutSec 2; $ready = $true; break } catch {}
        Start-Sleep -Milliseconds 500
    }
    if (-not $ready) { throw "API readiness timed out. Inspect $logDir" }
    $url = "$base/api/gallery/integration-test-token-with-at-least-32-characters?pageSize=50"
    $null = Invoke-WebRequest $url -TimeoutSec 15
    $results = 1..$Requests | ForEach-Object -Parallel {
        $watch = [Diagnostics.Stopwatch]::StartNew()
        try {
            $response = Invoke-WebRequest $using:url -TimeoutSec 30
            $ok = $response.StatusCode -eq 200 -and (($response.Content | ConvertFrom-Json).photos.Count -eq 50)
        } catch { $ok = $false }
        $watch.Stop()
        [pscustomobject]@{ Ok = $ok; Ms = $watch.Elapsed.TotalMilliseconds }
    } -ThrottleLimit $Concurrency
    $latencies = @($results.Ms | Sort-Object)
    $failed = @($results | Where-Object { -not $_.Ok }).Count
    [pscustomobject]@{ Requests = $Requests; Concurrency = $Concurrency; Failures = $failed
        P50ms = [math]::Round($latencies[[math]::Ceiling($Requests * .50)-1])
        P95ms = [math]::Round($latencies[[math]::Ceiling($Requests * .95)-1])
        Scope = 'Local HTTP gallery metadata only; no R2 image transfers' } | Format-List
    if ($failed -gt 0) { throw 'Some gallery requests failed.' }
} finally {
    if ($process -and -not $process.HasExited) { Stop-Process -Id $process.Id; $process.WaitForExit() }
    if ($started) { docker stop $name *> $null }
    foreach ($v in $variables) { [Environment]::SetEnvironmentVariable($v, $previous[$v]) }
    if (Test-Path $logDir) { Write-Host "Test logs: $logDir" }
}
