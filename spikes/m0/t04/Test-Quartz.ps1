$ErrorActionPreference = 'Stop'
$container = 'bbasket-m0-t04-quartz-' + [Guid]::NewGuid().ToString('N')
$sdk = 'mcr.microsoft.com/dotnet/sdk:10.0.404'

function Invoke-CheckedDocker {
    & docker @args
    if ($LASTEXITCODE -ne 0) { throw "Docker command exit $LASTEXITCODE" }
}

try {
    Invoke-CheckedDocker run -d --name $container --network none -e POSTGRES_HOST_AUTH_METHOD=trust postgres:18.7 | Out-Null
    $ready = $false
    for ($attempt = 0; $attempt -lt 20; $attempt++) {
        & docker exec $container pg_isready -h 127.0.0.1 -U postgres > $null
        if ($LASTEXITCODE -eq 0) { $ready = $true; break }
        Start-Sleep -Milliseconds 500
    }
    if (-not $ready) { throw 'Disposable database did not become ready.' }
    Invoke-CheckedDocker cp quartz.sql "${container}:/tmp/quartz.sql"
    Invoke-CheckedDocker exec $container psql -U postgres -v ON_ERROR_STOP=1 -q -c 'CREATE SCHEMA quartz' -c 'SET search_path TO quartz' -f /tmp/quartz.sql
    $arguments = @(
        'run', '--rm', '--network', "container:$container", '--mount', "type=bind,source=$($PWD.Path),target=/probe,readonly", '--workdir', '/probe',
        '-e', 'BBASKET_T04_PROBE_CONNECTION=Host=127.0.0.1;Database=postgres;Username=postgres',
        $sdk, 'dotnet', '/probe/bin/Debug/net10.0/Probe.dll'
    )
    Invoke-CheckedDocker @arguments --enqueue
    Invoke-CheckedDocker @arguments
} finally {
    if (& docker ps -a --filter "name=$container" --format '{{.Names}}') {
        Invoke-CheckedDocker rm -f -v $container | Out-Null
    }
}
