<#
.SYNOPSIS
    Сборка service4jar.exe и управление java-приложением как службой Windows.
.EXAMPLE
    .\Manage-JarService.ps1 build
    .\Manage-JarService.ps1 install -ServiceName MyApp -Java 'C:\Program Files\Java\jre\bin\java.exe' `
        -Jar 'C:\app\app.jar' -JvmArgs '-Xmx512m -Dfile.encoding=UTF-8' -AppArgs '--server.port=8080'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true, Position=0)]
    [ValidateSet('build','install','uninstall','start','stop','restart','status')]
    [string]$Action,

    [Parameter(Position=1)]
    [string]$ServiceName,

    [string]$Java,
    [string]$Jar,
    [string]$WorkDir,
    [string]$JvmArgs = '',
    [string]$AppArgs = '',
    [string[]]$EnvVars = @(),
    [string]$LogFile,
    [int]$LogMaxMB = 10,
    [int]$LogKeep = 5,
    [int]$StopTimeoutSec = 30,
    [string]$ShutdownUrl = '',
    [int]$RestartDelaySec = 5,
    [int]$RestartMaxInWindow = 5,
    [int]$RestartWindowMin = 10,
    [string]$DisplayName,
    [string]$Description,
    [string]$Account = 'LocalSystem',
    [string]$Password = '',
    [switch]$Force,
    [switch]$NoStart
)

$ErrorActionPreference = 'Stop'

$here = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
$exe  = Join-Path $here 'service4jar.exe'
$src  = Join-Path $here 'service4jar.cs'

function Assert-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    $p  = New-Object Security.Principal.WindowsPrincipal($id)
    if (-not $p.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'нужны права администратора (запустите PowerShell от имени администратора)'
    }
}

# ------------------------------------------------------------------ build
if ($Action -eq 'build') {
    if (-not (Test-Path -LiteralPath $src)) { throw "не найден исходник: $src" }
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    if (-not (Test-Path -LiteralPath $csc)) {
        $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
    }
    if (-not (Test-Path -LiteralPath $csc)) { throw 'не найден csc.exe из состава .NET Framework 4.x' }

    & $csc /nologo /target:exe /optimize+ /codepage:65001 "/out:$exe" `
           /r:System.dll /r:System.Core.dll /r:System.ServiceProcess.dll $src
    if ($LASTEXITCODE -ne 0) { throw "сборка не удалась, код $LASTEXITCODE" }
    Write-Host "собрано: $exe"
    return
}

if (-not $ServiceName) { throw 'укажите -ServiceName' }
$conf = Join-Path $here ("{0}.conf" -f $ServiceName)

switch ($Action) {

# ------------------------------------------------------------------ install
'install' {
    Assert-Admin
    if (-not (Test-Path -LiteralPath $exe)) { throw "нет $exe - сначала выполните: $($MyInvocation.MyCommand.Name) build" }
    if (-not $Java) { throw '-Java обязателен' }
    if (-not $Jar)  { throw '-Jar обязателен' }
    if (-not (Test-Path -LiteralPath $Java)) { throw "не найден java: $Java" }
    if (-not (Test-Path -LiteralPath $Jar))  { throw "не найден jar: $Jar" }

    $Java = (Resolve-Path -LiteralPath $Java).Path
    $Jar  = (Resolve-Path -LiteralPath $Jar).Path
    if (-not $WorkDir) { $WorkDir = Split-Path -Parent $Jar }
    if (-not (Test-Path -LiteralPath $WorkDir)) { throw "нет рабочего каталога: $WorkDir" }
    if (-not $LogFile) { $LogFile = Join-Path $WorkDir ("{0}.log" -f $ServiceName) }
    if (-not $DisplayName) { $DisplayName = $ServiceName }
    if (-not $Description) { $Description = "Запускает $Jar как службу Windows" }

    # --- конфиг ---
    $lines = New-Object 'System.Collections.Generic.List[string]'
    $lines.Add("# service4jar.conf, создан " + (Get-Date).ToString('yyyy-MM-dd HH:mm:ss'))
    $lines.Add("java=$Java")
    $lines.Add("jar=$Jar")
    $lines.Add("workdir=$WorkDir")
    if ($JvmArgs) { $lines.Add("jvmArgs=$JvmArgs") }
    if ($AppArgs) { $lines.Add("appArgs=$AppArgs") }
    foreach ($kv in $EnvVars) {
        if ($kv -notmatch '^[^=]+=.+$') { throw "неверный элемент -EnvVars: '$kv' (ожидается ИМЯ=значение)" }
        $lines.Add("env.$kv")
    }
    $lines.Add("log=$LogFile")
    $lines.Add("log.maxBytes=$([int64]$LogMaxMB * 1048576)")
    $lines.Add("log.keep=$LogKeep")
    $lines.Add("stop.timeoutSec=$StopTimeoutSec")
    if ($ShutdownUrl) { $lines.Add("stop.url=$ShutdownUrl") }
    $lines.Add("restart.delaySec=$RestartDelaySec")
    $lines.Add("restart.maxInWindow=$RestartMaxInWindow")
    $lines.Add("restart.windowMin=$RestartWindowMin")

    [System.IO.File]::WriteAllLines($conf, $lines)   # UTF-8 без BOM
    Write-Host "конфиг: $conf"

    # --- пересоздание службы ---
    $existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if ($existing) {
        if (-not $Force) {
            throw "служба '$ServiceName' уже есть. Добавьте -Force (перезаписать конфиг и перезарегистрировать службу)"
        }
        if ($existing.Status -ne 'Stopped') {
            $existing.Stop()
            $existing.WaitForStatus('Stopped', [TimeSpan]::FromSeconds($StopTimeoutSec + 30))
        }
        sc.exe delete $ServiceName | Out-Null
        $deadline = (Get-Date).AddSeconds(15)
        while ((Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) -and (Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 300
        }
        if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
            throw 'не удалось удалить старую службу (заняты дескрипторы?) - перезагрузите систему и повторите'
        }
    }

    $binPath = '"{0}" --config "{1}"' -f $exe, $conf
    New-Service -Name $ServiceName -BinaryPathName $binPath `
                -DisplayName $DisplayName -StartupType Automatic | Out-Null
    sc.exe config    $ServiceName start= delayed-auto | Out-Null
    sc.exe description $ServiceName $Description    | Out-Null
    sc.exe failure   $ServiceName reset= 86400 actions= restart/5000/restart/5000/restart/30000 | Out-Null

    if ($Account -ne 'LocalSystem') {
        $wmiSvc = Get-CimInstance -ClassName Win32_Service -Filter ("Name='{0}'" -f $ServiceName)
        $r = Invoke-CimMethod -InputObject $wmiSvc -MethodName Change `
             -Arguments @{ StartName = $Account; StartPassword = $Password }
        if ($r.ReturnValue -ne 0) { throw "не удалось задать учётную запись '$Account', ReturnValue=$($r.ReturnValue)" }
    }

    Write-Host "служба '$ServiceName' зарегистрирована"
    if (-not $NoStart) {
        $svc = Get-Service -Name $ServiceName
        $svc.Start()
        $svc.WaitForStatus('Running', [TimeSpan]::FromSeconds(30))
        Write-Host 'служба запущена'
    }
    & sc.exe qc $ServiceName | Out-Host
}

# ---------------------------------------------------------------- uninstall
'uninstall' {
    Assert-Admin
    $svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if (-not $svc) { Write-Host "службы '$ServiceName' нет"; break }
    if ($svc.Status -ne 'Stopped') {
        $svc.Stop()
        $svc.WaitForStatus('Stopped', [TimeSpan]::FromSeconds($StopTimeoutSec + 30))
    }
    sc.exe delete $ServiceName | Out-Null
    Write-Host "служба '$ServiceName' удалена (конфиг оставлен: $conf)"
}

'start' {
    $svc = Get-Service -Name $ServiceName
    $svc.Start()
    $svc.WaitForStatus('Running', [TimeSpan]::FromSeconds(30))
    Write-Host "служба '$ServiceName' запущена"
}

'stop' {
    $svc = Get-Service -Name $ServiceName
    $svc.Stop()
    $svc.WaitForStatus('Stopped', [TimeSpan]::FromSeconds($StopTimeoutSec + 30))
    Write-Host "служба '$ServiceName' остановлена"
}

'restart' {
    $svc = Get-Service -Name $ServiceName
    if ($svc.Status -ne 'Stopped') {
        $svc.Stop()
        $svc.WaitForStatus('Stopped', [TimeSpan]::FromSeconds($StopTimeoutSec + 30))
    }
    $svc.Start()
    $svc.WaitForStatus('Running', [TimeSpan]::FromSeconds(30))
    Write-Host "служба '$ServiceName' перезапущена (конфиг перечитан)"
}

# ------------------------------------------------------------------ status
'status' {
    $svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if (-not $svc) { Write-Host "службы '$ServiceName' нет"; break }
    $svc | Format-List Name, DisplayName, Status, StartType
    & sc.exe qc $ServiceName | Out-Host

    if (Test-Path -LiteralPath $conf) {
        $logLine = Get-Content -LiteralPath $conf -Encoding UTF8 |
                   Where-Object { $_ -match '^\s*log\s*=' } | Select-Object -First 1
        if ($logLine) {
            $logPath = ($logLine -split '=', 2)[1].Trim()
            if (Test-Path -LiteralPath $logPath) {
                Write-Host "--- последние 40 строк: $logPath ---"
                Get-Content -LiteralPath $logPath -Tail 40 -Encoding UTF8
            } else {
                Write-Host "лог ещё не создан: $logPath"
            }
        }
    }
}

}