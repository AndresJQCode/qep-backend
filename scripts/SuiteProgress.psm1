# Avance de la corrida completa: el texto del reporte parcial y lo que deja un cuelgue cortado. Funciones sin efectos,
# salvo Get-HangingTests, que lee los archivos de resultados. Llevar el reporte a la tarjeta de Trello no es de este
# repo: lo hace `tablero-pruebas.ps1` del plugin qcode-dev-ai, que lee TestResults\report.md.

$script:Invariant = [Globalization.CultureInfo]::InvariantCulture

function Format-Elapsed {
    param([Parameter(Mandatory)][timespan]$Span)

    if ($Span.TotalSeconds -lt 60) { return "$([int][math]::Floor($Span.TotalSeconds)) s" }
    $minutes = [int][math]::Floor($Span.TotalMinutes)
    if ($minutes -lt 60) { return "$minutes min" }
    return "$([int][math]::Floor($minutes / 60)) h $($minutes % 60) min"
}

# Cómo quedó un proyecto. «abortado» es una salida distinta de cero sin fallas en el .trx: el host de pruebas murió antes
# de terminar (por ejemplo, un cuelgue que cortó --blame-hang-timeout) y lo que no alcanzó a correr no está en el conteo.
function Get-ProjectStatus {
    param($Result, [int]$ExitCode, [bool]$Cut = $false)

    if ($null -eq $Result) { return "sin trx" }
    # -Cut: se cortó un cuelgue. Con fallas además, la tabla dice las dos cosas: lo que venía después no corrió.
    if ($Result.Failed -gt 0) { if ($Cut) { return "ROJO, abortado" } else { return "ROJO" } }
    if ($ExitCode -ne 0) { return "abortado" }
    if ($Result.Total -eq 0) { return "sin pruebas" }
    return "verde"
}

# Las pruebas que seguían corriendo cuando --blame-hang-timeout mató el host: el recopilador Blame deja un Sequence_*.xml
# con Completed="False" en cada una. Un cuelgue en un fixture de clase no deja ninguna: sus pruebas no alcanzaron a empezar.
function Get-HangingTests {
    param([Parameter(Mandatory)][string]$Directory)

    if (-not (Test-Path -LiteralPath $Directory)) { return @() }
    $names = foreach ($file in Get-ChildItem -LiteralPath $Directory -Recurse -Filter "Sequence_*.xml") {
        # El host puede morir mientras Blame escribe el archivo: uno a medias se salta, no detiene la corrida.
        try { [xml]$sequence = Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8 } catch { continue }
        $sequence.TestSequence.Test | Where-Object { $_.Completed -eq "False" } | ForEach-Object { $_.Name }
    }
    return @($names | Sort-Object -Unique)
}

# El encabezado y la tabla del reporte. Sirve igual a mitad de la corrida (con -Current) que al final: el título dice
# cuál de los dos es, para que un reporte parcial no se lea como una corrida completa.
function Format-SuiteProgress {
    param(
        [Parameter(Mandatory)][string]$Stamp,
        [Parameter(Mandatory)][datetime]$Started,
        [Parameter(Mandatory)][datetime]$Now,
        [object[]]$Rows = @(),
        [int]$ProjectCount,
        [string]$Current = "",
        [datetime]$CurrentSince = [datetime]::MinValue
    )

    $done = @($Rows).Count
    $sum = { param($field) [int](@($Rows) | Where-Object { $_.$field -is [int] } | Measure-Object $field -Sum).Sum }
    $notGreen = @(@($Rows) | Where-Object { $_.Status -ne "verde" }).Count

    $lines = New-Object System.Collections.Generic.List[string]
    if ($Current -or $done -lt $ProjectCount) { $lines.Add("# Reporte de pruebas: en curso, $done de $ProjectCount proyectos") }
    else { $lines.Add("# Reporte de pruebas: terminado, $done proyectos") }
    $lines.Add("")
    $lines.Add($Stamp)
    $lines.Add("")
    $lines.Add("- Inicio: $($Started.ToString('yyyy-MM-dd HH:mm', $script:Invariant))")
    $lines.Add("- Actualizado: $($Now.ToString('yyyy-MM-dd HH:mm', $script:Invariant)) ($(Format-Elapsed ($Now - $Started)))")
    if ($Current) {
        $lines.Add("- En curso: $Current, desde las $($CurrentSince.ToString('HH:mm', $script:Invariant)) ($(Format-Elapsed ($Now - $CurrentSince)))")
    }
    $lines.Add("- Pruebas: $(& $sum Total) · pasan $(& $sum Passed) · fallan $(& $sum Failed) · proyectos que no quedaron en verde: $notGreen")
    $lines.Add("")
    $lines.Add("| Proyecto | Estado | Total | Pasan | Fallan | Seg |")
    $lines.Add("| --- | --- | ---: | ---: | ---: | ---: |")
    foreach ($row in @($Rows)) {
        $lines.Add("| $($row.Project) | $($row.Status) | $($row.Total) | $($row.Passed) | $($row.Failed) | $($row.Secs) |")
    }
    $lines.Add("| **Total** | | **$(& $sum Total)** | **$(& $sum Passed)** | **$(& $sum Failed)** | **$(& $sum Secs)** |")
    return ($lines -join "`n")
}

# Los procesos de prueba que quedaron sin host. xunit v3 corre las pruebas en un ejecutable propio
# (bin\...\<Proyecto>.exe): cuando --blame-hang-timeout mata el host, ese ejecutable sobrevive con sus contenedores y su
# memoria. Sólo cuentan los de este proyecto, nacidos en esta corrida y cuyo proceso padre ya no existe: uno con el host
# vivo es de otra corrida (una sesión que prueba por nombre en el mismo checkout) y no se toca.
function Get-OrphanTestProcesses {
    param(
        [object[]]$Processes = @(),
        [Parameter(Mandatory)][string]$BinDirectory,
        [Parameter(Mandatory)][datetime]$Since
    )

    # Se compara con «\» en los dos lados: así también casan las rutas de macOS («/Users/…/bin/…»).
    $prefix = ($BinDirectory.TrimEnd('\', '/') + '\').Replace('/', '\')
    $born = @{}
    foreach ($process in @($Processes)) { $born[[int]$process.ProcessId] = $process.CreationDate }
    return @(@($Processes) | Where-Object {
            $parent = [int]$_.ParentProcessId
            # Un padre de verdad nació antes que su hijo: Windows recicla los PID, y otro proceso puede haber heredado el del host muerto.
            $hasParent = $born.ContainsKey($parent) -and $born[$parent] -le $_.CreationDate
            $_.ExecutablePath -and
            ([string]$_.ExecutablePath).Replace('/', '\').StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -and
            $_.CreationDate -ge $Since -and
            -not $hasParent
        })
}

# Escribe el reporte o el log de avance sin cortar la corrida si otro proceso lo tiene abierto (un tail, un editor, el
# espejo de Trello). Add-Content y Set-Content lanzan con el archivo bloqueado, y con ErrorActionPreference = Stop eso
# mataba la suite entera a mitad de camino (2026-11-29). Reintenta unas veces; si sigue bloqueado, avisa y sigue: el
# avance es informativo, las pruebas no.
function Write-SharedFile {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][AllowEmptyString()][string]$Text,
        [switch]$Append,
        [int]$Retries = 5
    )

    $mode = if ($Append) { [IO.FileMode]::Append } else { [IO.FileMode]::Create }
    $bytes = [Text.UTF8Encoding]::new($false).GetBytes($Text)
    for ($attempt = 1; $attempt -le $Retries; $attempt++) {
        try {
            $stream = [IO.FileStream]::new($Path, $mode, [IO.FileAccess]::Write, [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
            try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
            return
        } catch [IO.IOException] {
            if ($attempt -lt $Retries) { Start-Sleep -Milliseconds (200 * $attempt) }
        } catch {
            # Las excepciones de .NET llegan envueltas en MethodInvocationException.
            if (-not ($_.Exception.InnerException -is [IO.IOException])) { throw }
            if ($attempt -lt $Retries) { Start-Sleep -Milliseconds (200 * $attempt) }
        }
    }
    Write-Warning "No se pudo escribir ${Path}: otro proceso lo tiene abierto. La corrida sigue."
}

Export-ModuleMember -Function Format-Elapsed, Get-ProjectStatus, Get-HangingTests, Format-SuiteProgress, Get-OrphanTestProcesses, Write-SharedFile
