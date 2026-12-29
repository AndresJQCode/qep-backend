<#
.SYNOPSIS
  Corre las pruebas de todos los proyectos, uno a la vez, y genera un reporte de fallas.

.PARAMETER Filter
  Texto que debe contener la ruta del proyecto (por ejemplo "Quotations"). Vacío = todos.

.PARAMETER Kind
  Unit, Integration o All (por defecto).

.PARAMETER MaxThreads
  Hilos de xUnit para los proyectos que no declaran los suyos (4 es cómodo con Testcontainers). Los que declaran
  MaxParallelThreads usan su valor, salvo que pases este parámetro: entonces manda en todos.

.PARAMETER HangMinutes
  Minutos sin que empiece ni termine ninguna prueba para dar un proyecto por colgado y matar su host (15 por defecto).
  El proyecto queda «abortado» y la corrida sigue con el siguiente. 0 lo apaga.

.PARAMETER NoBuild
  Omite la compilación previa.

.PARAMETER Engine
  Motor de contenedores de la integración. Sin este parámetro es Kiri en Windows y Docker Desktop en el Mac;
  -Engine Docker o -Engine Kiri manda en los dos. Si el motor no responde en 20 s, el script falla.

.OUTPUTS
  TestResults/report.md (resumen y fallas) y TestResults/progress.log, que se actualizan al empezar y al terminar cada
  proyecto, y un .trx y un output.log por proyecto en TestResults/<proyecto>/. Para ver el avance en la tarjeta de Trello
  del tablero, corre este script con `tablero-pruebas.ps1` del plugin qcode-dev-ai, que copia report.md a la tarjeta.
#>
param(
    [string]$Filter = "",
    [ValidateSet("Unit", "Integration", "All")][string]$Kind = "All",
    [int]$MaxThreads = 4,
    [int]$HangMinutes = 15,
    [switch]$NoBuild,
    [ValidateSet("Docker", "Kiri")][string]$Engine
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
Import-Module (Join-Path $PSScriptRoot "TestSelection.psm1") -Force
Import-Module (Join-Path $PSScriptRoot "SuiteProgress.psm1") -Force

# Pre-requisitos: sin motor de contenedores las pruebas de integración fallan todas por conexión.
$engineArguments = @{}
if ($PSBoundParameters.ContainsKey("Engine")) { $engineArguments.Engine = $Engine }
$containers = Get-ContainerEngine @engineArguments
if ($Kind -ne "Unit") {
    $check = Test-EngineResponds -Arguments (@($containers.InfoArguments) + "info")
    if ($check.TimedOut) { throw "$($containers.Unavailable) No respondió a tiempo (20 s)." }
    if (-not $check.Responds) { throw $containers.Unavailable }
}
if (Get-Process testhost -ErrorAction SilentlyContinue) {
    throw "Hay un testhost corriendo (otra sesión). Espera a que termine; no lo detengas."
}
# Sólo la API que corre desde los bin de este checkout bloquea la compilación; la de otro checkout no estorba.
if (-not $NoBuild) {
    # Get-LiveProcesses: CIM en Windows, Get-Process en el Mac (pwsh 7 no tiene CIM).
    $apis = @(Get-LiveProcesses | Where-Object { $_.Name -in 'Api.exe', 'dotnet.exe' })
    $blocking = @(Get-BlockingApiProcess -Processes $apis -Root $root)
    if ($blocking) {
        $ids = ($blocking | ForEach-Object { "$($_.Name) ($($_.ProcessId))" }) -join ", "
        throw "La API de este checkout está corriendo y bloquea la compilación: $ids. Detenla tú y vuelve a correr."
    }
}

# Antes de compilar: es el árbol que se va a probar.
# El motor va en el encabezado: Kiri es más lento que Docker Desktop, y sin el dato la diferencia se le atribuye al código.
$stamp = "$(Get-GitStamp) · motor $($containers.Name)"
$started = Get-Date

$out = Join-Path $root "TestResults"
if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Recurse -Force }
New-Item -ItemType Directory $out | Out-Null
$report = Join-Path $out "report.md"
$log = Join-Path $out "progress.log"

if (-not $NoBuild) {
    # En un worktree nuevo (el gate de noche) no hay paquetes restaurados y --no-restore fallaría.
    dotnet restore --locked-mode -v q
    if ($LASTEXITCODE -ne 0) { throw "La restauración de paquetes falló; no hay pruebas que correr." }
    dotnet build --no-restore -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "La compilación falló; no hay pruebas que correr." }
}

$projects = @(Get-ChildItem tests -Recurse -Filter *.csproj |
    Where-Object { $_.Name -ne "Modules.Ai.Eval.csproj" } |   # eval con IA real: se corre aparte
    Where-Object { $Kind -eq "All" -or $_.Name -like "*.$Kind*" } |
    Where-Object { $_.FullName -like "*$Filter*" } |
    Sort-Object { $_.Name -like "*Integration*" }, FullName)   # unitarias primero

# Un filtro mal escrito no corre nada: eso no es una corrida en verde.
if ($projects.Count -eq 0) { throw "Ningún proyecto de pruebas coincide con -Filter '$Filter' y -Kind $Kind." }

$rows = @(); $failures = @(); $hung = @()

function Write-ProgressLog([string]$Text) {
    Write-SharedFile -Path $log -Text "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') $Text`r`n" -Append
}

# Reescribe el reporte con lo que va hasta ahora. Se llama al empezar y al terminar cada proyecto: quien mire a mitad de
# la corrida ve en qué proyecto va, desde cuándo y qué falló ya.
function Save-Progress([string]$Current = "", [datetime]$Since = [datetime]::MinValue) {
    $progress = Format-SuiteProgress -Stamp $stamp -Started $started -Now (Get-Date) -Rows $rows `
        -ProjectCount $projects.Count -Current $Current -CurrentSince $Since

    $sb = [Text.StringBuilder]::new()
    [void]$sb.AppendLine($progress)
    if ($hung) {
        [void]$sb.AppendLine("")
        [void]$sb.AppendLine("## Pruebas colgadas")
        [void]$sb.AppendLine("")
        [void]$sb.AppendLine("Seguían corriendo cuando el proyecto pasó $HangMinutes min sin actividad y se cortó. Lo que venía después no corrió.")
        [void]$sb.AppendLine("")
        foreach ($h in $hung) { [void]$sb.AppendLine("- ``$($h.Test)`` ($($h.Project))") }
    }
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("## Causas más repetidas")
    [void]$sb.AppendLine("")
    foreach ($g in $failures | Group-Object Message | Sort-Object Count -Descending | Select-Object -First 15) {
        [void]$sb.AppendLine("- **$($g.Count)** × ``$($g.Name)``")
    }
    [void]$sb.AppendLine("")
    [void]$sb.AppendLine("## Fallas por proyecto")
    foreach ($g in $failures | Group-Object Project) {
        [void]$sb.AppendLine("")
        [void]$sb.AppendLine("### $($g.Name) ($($g.Count))")
        foreach ($f in $g.Group | Select-Object -First 50) { [void]$sb.AppendLine("- ``$($f.Test)`` — $($f.Message)") }
        if ($g.Count -gt 50) { [void]$sb.AppendLine("- … y $($g.Count - 50) más en el .trx") }
    }
    Write-SharedFile -Path $report -Text $sb.ToString()
}

$hang = @()
if ($HangMinutes -gt 0) { $hang = @("--blame-hang-timeout", "${HangMinutes}m", "--blame-hang-dump-type", "none") }

Write-ProgressLog "INICIO $($projects.Count) proyectos. $stamp"
$index = 0
foreach ($p in $projects) {
    $index++
    $name = $p.BaseName
    $dir = Join-Path $out $name
    New-Item -ItemType Directory $dir -Force | Out-Null
    Write-Host ">> [$index/$($projects.Count)] $name" -ForegroundColor Cyan
    Write-ProgressLog "EMPIEZA [$index/$($projects.Count)] $name"
    $since = Get-Date
    Save-Progress -Current $name -Since $since

    $sw = [Diagnostics.Stopwatch]::StartNew()
    $sources = @(Get-ChildItem -LiteralPath $p.DirectoryName -Recurse -Filter *.cs |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' } |
        ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8 })
    $threads = @(Get-ThreadArguments -Sources $sources -MaxThreads $MaxThreads -Explicit $PSBoundParameters.ContainsKey("MaxThreads"))
    # Sin tubería de PowerShell: una tubería espera a que se cierre la salida, y el ejecutable de pruebas que sobrevive a
    # un cuelgue cortado la deja abierta, así que la corrida entera se quedaría esperando. Start-Process le da al proceso
    # un archivo, y WaitForExit espera sólo a `dotnet test`.
    $arguments = Get-SuiteTestArguments -Base @("test", $p.FullName, "--no-build", "-nologo", "--logger", "trx;LogFileName=$name.trx", "--results-directory", $dir) -Hang $hang -Threads $threads -Containers $containers
    $quoted = @($arguments | ForEach-Object { if ($_ -match '\s') { "`"$_`"" } else { $_ } })
    $process = Start-Process dotnet -ArgumentList $quoted -NoNewWindow -PassThru `
        -RedirectStandardOutput (Join-Path $dir "output.log") -RedirectStandardError (Join-Path $dir "error.log")
    $null = $process.Handle   # sin esto, ExitCode llega vacío con -PassThru
    $process.WaitForExit()
    $exit = $process.ExitCode
    $sw.Stop()

    $binDirectory = Join-Path $p.DirectoryName "bin"
    $live = @(Get-LiveProcesses)
    $orphans = @(Get-OrphanTestProcesses -Processes $live -BinDirectory $binDirectory -Since $since)
    foreach ($orphan in $orphans) {
        Stop-Process -Id $orphan.ProcessId -Force -ErrorAction SilentlyContinue
        Write-ProgressLog "HUERFANO detenido: pid $($orphan.ProcessId) de $name (su host murió y seguía vivo)"
    }
    $secs = [int]$sw.Elapsed.TotalSeconds

    $stuck = @(Get-HangingTests -Directory $dir)
    $result = Read-TrxResult -Directory $dir
    $status = Get-ProjectStatus -Result $result -ExitCode $exit -Cut ($orphans.Count -gt 0 -or $stuck.Count -gt 0)
    if ($result) {
        $rows += [pscustomobject]@{ Project = $name; Status = $status; Total = $result.Total; Passed = $result.Passed; Failed = $result.Failed; Secs = $secs }
        foreach ($f in $result.Failures) {
            $failures += [pscustomobject]@{ Project = $name; Test = $f.Test; Message = $f.Message }
        }
    }
    else {
        $rows += [pscustomobject]@{ Project = $name; Status = $status; Total = "-"; Passed = "-"; Failed = "-"; Secs = $secs }
    }
    foreach ($test in $stuck) { $hung += [pscustomobject]@{ Project = $name; Test = $test } }

    $color = if ($status -eq "verde") { "Green" } else { "Red" }
    Write-Host "   $status ($secs s)" -ForegroundColor $color
    Write-ProgressLog "TERMINA [$index/$($projects.Count)] ${name}: $status, $secs s"
    Save-Progress
}

Write-ProgressLog "FIN"
Save-Progress
Write-Host "Reporte: $report" -ForegroundColor Green
# Con código de salida: quien lanza la suite (la tarjeta de estado, una tarea programada) sabe si quedó en verde sin leer el reporte.
if (@($rows | Where-Object { $_.Status -ne "verde" }).Count -gt 0) { exit 1 }
exit 0
