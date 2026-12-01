$ErrorActionPreference = "Stop"
Import-Module (Join-Path $PSScriptRoot "..\SuiteProgress.psm1") -Force
$script:failed = 0
function Assert-Equal($name, $expected, $actual) {
    if ("$expected" -ne "$actual") { $script:failed++; Write-Host "FALLA $name`n  esperado: $expected`n  obtenido: $actual" -ForegroundColor Red }
}
function Assert-Like($name, $pattern, $actual) {
    if ("$actual" -notlike $pattern) { $script:failed++; Write-Host "FALLA $name`n  patron: $pattern`n  obtenido: $actual" -ForegroundColor Red }
}

function Row($project, $status, $total, $passed, $failed, $secs) {
    [pscustomobject]@{ Project = $project; Status = $status; Total = $total; Passed = $passed; Failed = $failed; Secs = $secs }
}
function Result($total, $failed) { [pscustomobject]@{ Total = $total; Passed = $total - $failed; Failed = $failed; Failures = @() } }

# --- Duraciones
Assert-Equal "duracion: segundos" "45 s" (Format-Elapsed ([timespan]::FromSeconds(45)))
Assert-Equal "duracion: minutos" "8 min" (Format-Elapsed ([timespan]::FromSeconds(8 * 60 + 20)))
Assert-Equal "duracion: horas" "11 h 31 min" (Format-Elapsed ([timespan]::FromMinutes(11 * 60 + 31)))

# --- Estado de un proyecto
Assert-Equal "estado: sin trx" "sin trx" (Get-ProjectStatus -Result $null -ExitCode 1)
Assert-Equal "estado: verde" "verde" (Get-ProjectStatus -Result (Result 10 0) -ExitCode 0)
Assert-Equal "estado: rojo" "ROJO" (Get-ProjectStatus -Result (Result 10 2) -ExitCode 1)
# Sin fallas en el .trx y con salida distinta de cero: el host de pruebas murió (cuelgue cortado) antes de terminar.
Assert-Equal "estado: abortado" "abortado" (Get-ProjectStatus -Result (Result 10 0) -ExitCode 1)
Assert-Equal "estado: sin pruebas" "sin pruebas" (Get-ProjectStatus -Result (Result 0 0) -ExitCode 0)
# Con fallas y además cortado: la tabla tiene que decir que el resto del proyecto no corrió.
Assert-Equal "estado: rojo y cortado" "ROJO, abortado" (Get-ProjectStatus -Result (Result 10 2) -ExitCode 1 -Cut $true)
Assert-Equal "estado: cortado sin fallas" "abortado" (Get-ProjectStatus -Result (Result 10 0) -ExitCode 1 -Cut $true)

# --- Pruebas que quedaron corriendo cuando se cortó un cuelgue (archivo Sequence_*.xml del recopilador Blame)
$results = Join-Path ([IO.Path]::GetTempPath()) ("suite-progress-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory (Join-Path $results "abc") | Out-Null
Assert-Equal "colgadas: sin archivo" 0 @(Get-HangingTests -Directory $results).Count
@"
<?xml version="1.0"?>
<TestSequence>
  <Test Name="N.A.Passes" DisplayName="N.A.Passes" Source="x.dll" Completed="True" />
  <Test Name="N.A.Hangs" DisplayName="N.A.Hangs" Source="x.dll" Completed="False" />
  <Test Name="N.B.AlsoHangs" DisplayName="N.B.AlsoHangs" Source="x.dll" Completed="False" />
</TestSequence>
"@ | Set-Content -LiteralPath (Join-Path $results "abc\Sequence_1.xml") -Encoding utf8
# Blame deja una segunda copia del mismo archivo en otra carpeta: no se cuentan dos veces.
New-Item -ItemType Directory (Join-Path $results "In\PC") | Out-Null
Copy-Item -LiteralPath (Join-Path $results "abc\Sequence_1.xml") -Destination (Join-Path $results "In\PC\Sequence_1.xml")
Assert-Equal "colgadas: las que no terminaron" "N.A.Hangs,N.B.AlsoHangs" ((Get-HangingTests -Directory $results) -join ",")
Assert-Equal "colgadas: carpeta inexistente" 0 @(Get-HangingTests -Directory (Join-Path $results "no-existe")).Count
# El host puede morir mientras Blame escribe: un archivo a medias no detiene la corrida, y los buenos se siguen leyendo.
'<?xml version="1.0"?><TestSequence><Test Name="N.C.Cut" Compl' | Set-Content -LiteralPath (Join-Path $results "abc\Sequence_2.xml") -Encoding utf8
Assert-Equal "colgadas: un archivo dañado se salta" "N.A.Hangs,N.B.AlsoHangs" ((Get-HangingTests -Directory $results) -join ",")
Remove-Item -LiteralPath $results -Recurse -Force

# --- Reporte en curso
$stamp = "Rama develop · commit abc1234 · árbol limpio"
$started = [datetime]"2026-11-28T23:39:00"
$rows = @(
    (Row "ArchitectureTests" "verde" 362 362 0 20),
    (Row "Modules.Customers.IntegrationTests" "ROJO" 556 448 108 6420)
)
$text = Format-SuiteProgress -Stamp $stamp -Started $started -Now ([datetime]"2026-11-29T11:10:00") -Rows $rows `
    -ProjectCount 67 -Current "Modules.Reporting.IntegrationTests" -CurrentSince ([datetime]"2026-11-29T11:02:00")
$lines = $text -split "`r?`n"
Assert-Equal "en curso: titulo" "# Reporte de pruebas: en curso, 2 de 67 proyectos" $lines[0]
Assert-Equal "en curso: sello" $true ($lines -contains $stamp)
Assert-Equal "en curso: inicio" $true ($lines -contains "- Inicio: 2026-11-28 23:39")
Assert-Equal "en curso: actualizado" $true ($lines -contains "- Actualizado: 2026-11-29 11:10 (11 h 31 min)")
Assert-Equal "en curso: proyecto" $true ($lines -contains "- En curso: Modules.Reporting.IntegrationTests, desde las 11:02 (8 min)")
Assert-Equal "en curso: totales" $true ($lines -contains "- Pruebas: 918 · pasan 810 · fallan 108 · proyectos que no quedaron en verde: 1")
Assert-Equal "en curso: fila" $true ($lines -contains "| Modules.Customers.IntegrationTests | ROJO | 556 | 448 | 108 | 6420 |")
Assert-Equal "en curso: fila de total" $true ($lines -contains "| **Total** | | **918** | **810** | **108** | **6440** |")

# --- Reporte terminado
$text = Format-SuiteProgress -Stamp $stamp -Started $started -Now ([datetime]"2026-11-29T00:09:00") -Rows $rows -ProjectCount 2
$lines = $text -split "`r?`n"
Assert-Equal "terminado: titulo" "# Reporte de pruebas: terminado, 2 proyectos" $lines[0]
Assert-Equal "terminado: sin linea en curso" 0 @($lines | Where-Object { $_ -like "- En curso:*" }).Count
Assert-Equal "terminado: actualizado" $true ($lines -contains "- Actualizado: 2026-11-29 00:09 (30 min)")

# --- Sin filas todavía, y una fila sin .trx no rompe las sumas
$text = Format-SuiteProgress -Stamp $stamp -Started $started -Now $started -Rows @() -ProjectCount 67 -Current "ArchitectureTests" -CurrentSince $started
Assert-Equal "vacio: titulo" "# Reporte de pruebas: en curso, 0 de 67 proyectos" (($text -split "`r?`n")[0])
Assert-Like "vacio: totales" "*- Pruebas: 0 · pasan 0 · fallan 0 · proyectos que no quedaron en verde: 0*" $text

$text = Format-SuiteProgress -Stamp $stamp -Started $started -Now $started -ProjectCount 2 `
    -Rows @((Row "A" "verde" 5 5 0 1), (Row "B" "sin trx" "-" "-" "-" 3600))
Assert-Like "sin trx: fila" "*| B | sin trx | - | - | - | 3600 |*" $text
Assert-Like "sin trx: totales" "*- Pruebas: 5 · pasan 5 · fallan 0 · proyectos que no quedaron en verde: 1*" $text

# --- Procesos de prueba huérfanos tras cortar un cuelgue
function Proc($id, $parent, $path, $created) {
    [pscustomobject]@{ ProcessId = $id; ParentProcessId = $parent; ExecutablePath = $path; CreationDate = [datetime]$created }
}
$bin = "C:\repo\tests\Modules\X\Modules.X.UnitTests\bin"
$all = @(
    (Proc 10 999 "$bin\Debug\net10.0\Modules.X.UnitTests.exe" "2026-11-29T11:51:23"),   # su host (999) ya no existe
    (Proc 11 20 "$bin\Debug\net10.0\Modules.X.UnitTests.exe" "2026-11-29T11:52:00"),    # su host sigue vivo: otra corrida
    (Proc 20 1 "C:\Program Files\dotnet\dotnet.exe" "2026-11-29T11:52:00"),
    (Proc 12 999 "$bin\Debug\net10.0\Modules.X.UnitTests.exe" "2026-11-29T11:40:00"),   # anterior a este proyecto
    (Proc 13 999 "C:\repo\tests\Modules\X\Modules.X.UnitTests\binarios\otro.exe" "2026-11-29T11:52:00"),
    (Proc 14 999 $null "2026-11-29T11:52:00"),
    (Proc 1 0 "C:\Windows\System32\wininit.exe" "2026-11-01T00:00:00")
)
$orphans = @(Get-OrphanTestProcesses -Processes $all -BinDirectory $bin -Since ([datetime]"2026-11-29T11:51:00"))
Assert-Equal "huerfanos: solo el de este proyecto, de esta corrida y sin host" "10" (($orphans | ForEach-Object { $_.ProcessId }) -join ",")
Assert-Equal "huerfanos: mayusculas de la ruta" 1 @(Get-OrphanTestProcesses -Processes $all -BinDirectory $bin.ToUpperInvariant() -Since ([datetime]"2026-11-29T11:51:00")).Count
$macBin = "/Users/dev/repo/tests/Modules/X/Modules.X.UnitTests/bin"
$mac = @((Proc 30 999 "$macBin/Debug/net10.0/Modules.X.UnitTests" "2026-11-29T11:51:23"))
Assert-Equal "huerfanos: rutas de macOS" "30" ((@(Get-OrphanTestProcesses -Processes $mac -BinDirectory $macBin -Since ([datetime]"2026-11-29T11:51:00")) | ForEach-Object { $_.ProcessId }) -join ",")
# Windows recicla los PID: un proceso nacido después del huérfano con el PID de su host muerto no es su padre.
$reused = @(
    (Proc 30 777 "$bin\Debug\net10.0\Modules.X.UnitTests.exe" "2026-11-29T11:51:23"),
    (Proc 777 1 "C:\Windows\System32\notepad.exe" "2026-11-29T11:53:00")
)
Assert-Equal "huerfanos: un PID de padre reciclado no lo esconde" "30" ((Get-OrphanTestProcesses -Processes $reused -BinDirectory $bin -Since ([datetime]"2026-11-29T11:51:00") | ForEach-Object { $_.ProcessId }) -join ",")
Assert-Equal "huerfanos: ninguno" 0 @(Get-OrphanTestProcesses -Processes @() -BinDirectory $bin -Since ([datetime]"2026-11-29T11:51:00")).Count

# --- Escribir el avance mientras otro proceso lee el archivo (un tail, un editor, el espejo de Trello)
$shared = Join-Path ([IO.Path]::GetTempPath()) ("suite-progress-" + [guid]::NewGuid().ToString("N") + ".log")
Write-SharedFile -Path $shared -Text "uno`n"
Write-SharedFile -Path $shared -Text "dos`n" -Append
Assert-Equal "compartido: agrega" "uno`ndos`n" ([IO.File]::ReadAllText($shared))
Write-SharedFile -Path $shared -Text "nuevo`n"
Assert-Equal "compartido: reescribe" "nuevo`n" ([IO.File]::ReadAllText($shared))
# Un lector que no comparte escritura bloquea el archivo: la corrida avisa y sigue, no se cae.
$reader = [IO.FileStream]::new($shared, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
try {
    $thrown = $null
    try { Write-SharedFile -Path $shared -Text "bloqueado`n" -Append -Retries 2 -WarningAction SilentlyContinue } catch { $thrown = $_ }
    Assert-Equal "compartido: bloqueado no lanza" "" "$thrown"
} finally { $reader.Dispose() }
Assert-Equal "compartido: bloqueado no escribe" "nuevo`n" ([IO.File]::ReadAllText($shared))
# Un lector que sí comparte escritura no estorba.
$reader = [IO.FileStream]::new($shared, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
try { Write-SharedFile -Path $shared -Text "con lector`n" -Append } finally { $reader.Dispose() }
Assert-Equal "compartido: con lector que comparte" "nuevo`ncon lector`n" ([IO.File]::ReadAllText($shared))
Remove-Item -LiteralPath $shared -Force

if ($script:failed) { Write-Host "$($script:failed) fallas"; exit 1 }
Write-Host "OK" -ForegroundColor Green
