$ErrorActionPreference = "Stop"
Import-Module (Join-Path $PSScriptRoot "..\TestSelection.psm1") -Force
$script:failed = 0
function Assert-Equal($name, $expected, $actual) {
    if ("$expected" -ne "$actual") { $script:failed++; Write-Host "FALLA $name`n  esperado: $expected`n  obtenido: $actual" -ForegroundColor Red }
}

$arch = "tests/ArchitectureTests/ArchitectureTests/ArchitectureTests.csproj"
$boot = "tests/Bootstrapper/Bootstrapper.UnitTests/Bootstrapper.UnitTests.csproj"
$unit = "tests/Modules/Catalog/Modules.Catalog.UnitTests/Modules.Catalog.UnitTests.csproj"
$int = "tests/Modules/Catalog/Modules.Catalog.IntegrationTests/Modules.Catalog.IntegrationTests.csproj"
$projects = @($arch, $boot, $unit, $int)
$dir = "tests/Modules/Catalog/Modules.Catalog.IntegrationTests"
$sources = @{
    "$dir/ProductApiTests.cs"       = "public sealed partial class ProductApiTests`n{`n    [Fact]`n    public void A() { }`n}"
    "$dir/ProductApiTests.Extra.cs" = "public sealed partial class ProductApiTests`n{`n    private void Help() { }`n}"
    "$dir/OrderBase.cs"             = "public abstract class OrderBase`n{`n}"
    "$dir/OrderReadTests.cs"        = "public sealed class OrderReadTests(Host h)`n    : OrderBase`n{`n    [Theory]`n    public void B() { }`n}"
    "$dir/CatalogTestDatabase.cs"   = "internal static class CatalogTestDatabase`n{`n}"
}
function Plan([string[]]$files) { Get-TestPlan -ChangedFiles $files -Projects $projects -TestSources $sources }
function Names($p) { ($p.Steps | ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_.Project) }) -join "," }
function FilterOf($p) { ($p.Steps | Where-Object Project -eq $int).Filter }

$p = Plan @()
Assert-Equal "vacio: solo arquitectura" "ArchitectureTests" (Names $p)
Assert-Equal "vacio: sin avisos" 0 @($p.Warnings).Count

$p = Plan @("src/Modules/Catalog/Modules.Catalog.Domain/Product.cs")
Assert-Equal "produccion: unitarias" "ArchitectureTests,Modules.Catalog.UnitTests" (Names $p)
Assert-Equal "produccion: aviso sin integracion" "Catalog: cambió producción y no corre ninguna prueba de integración" ($p.Warnings -join ";")

$p = Plan @("$dir/ProductApiTests.cs")
Assert-Equal "clase: filtro" "FullyQualifiedName~.ProductApiTests." (FilterOf $p)

$p = Plan @("$dir/ProductApiTests.Extra.cs")
Assert-Equal "partial sin Fact" "FullyQualifiedName~.ProductApiTests." (FilterOf $p)

$p = Plan @("$dir/OrderBase.cs")
Assert-Equal "base abstracta" "FullyQualifiedName~.OrderReadTests." (FilterOf $p)
Assert-Equal "base abstracta: sin aviso" 0 @($p.Warnings).Count

$p = Plan @("$dir/ProductApiTests.cs", "$dir/OrderReadTests.cs")
Assert-Equal "dos clases" "FullyQualifiedName~.OrderReadTests.|FullyQualifiedName~.ProductApiTests." (FilterOf $p)

$p = Plan @("$dir/CatalogTestDatabase.cs")
Assert-Equal "harness: sin paso" "" (FilterOf $p)
Assert-Equal "harness: aviso" $true (($p.Warnings -join ";") -like "*Apoyo de pruebas cambiado*CatalogTestDatabase.cs*")

$p = Plan @("$dir/packages.lock.json")
Assert-Equal "lock file: sin aviso" 0 @($p.Warnings).Count

$p = Plan @("$dir/BorradaTests.cs")
Assert-Equal "borrado: sin paso" "" (FilterOf $p)

$p = Plan @(($dir -replace '/', '\') + "\ProductApiTests.cs")
Assert-Equal "barra invertida" "FullyQualifiedName~.ProductApiTests." (FilterOf $p)

$p = Plan @("src/Bootstrapper/X.cs")
Assert-Equal "bootstrapper" "ArchitectureTests,Bootstrapper.UnitTests" (Names $p)
Assert-Equal "bootstrapper: transversal" "Cambio transversal: conviene la corrida completa antes de seguir" ($p.Warnings -join ";")

$p = Plan @("src/Modules/Catalog/I/Persistence/Migrations/a.cs", "src/Modules/Pos/I/Persistence/Migrations/b.cs")
Assert-Equal "migraciones en dos modulos" $true ($p.Warnings -contains "Cambio transversal: conviene la corrida completa antes de seguir")

$p = Plan @("src/Modules/Catalog/I/Persistence/Migrations/a.cs")
Assert-Equal "migraciones en un modulo" $false ($p.Warnings -contains "Cambio transversal: conviene la corrida completa antes de seguir")

$sources["$dir/SyncTests.cs"] = "public sealed class SyncTests`n{`n    [Fact]`n    public void C() { }`n}`n`npublic sealed class FakeAdmin`n{`n}"
$sources["$dir/PushTests.cs"] = "public sealed class PushTests`n{`n    private readonly FakeAdmin _admin = new();`n    private SeedRow? _row;`n`n    [Fact]`n    public void D() { }`n}"
$sources["$dir/SeedTests.cs"] = "public sealed class SeedTests`n{`n    [Fact]`n    public void E() { }`n}`n`ninternal sealed record SeedRow(int Id);"
$sources["$dir/LocalTests.cs"] = "public sealed class LocalTests`n{`n    [Fact]`n    public void F() { }`n}`n`ninternal sealed class LocalDouble`n{`n}"

$p = Plan @("$dir/SyncTests.cs")
Assert-Equal "helper compartido: no entra al filtro" "FullyQualifiedName~.SyncTests." (FilterOf $p)
Assert-Equal "helper compartido: aviso" "Apoyo de pruebas cambiado, sus clases no se infieren: $dir/SyncTests.cs" ($p.Warnings -join ";")

$p = Plan @("$dir/SeedTests.cs")
Assert-Equal "record compartido: aviso" "Apoyo de pruebas cambiado, sus clases no se infieren: $dir/SeedTests.cs" ($p.Warnings -join ";")

$p = Plan @("$dir/LocalTests.cs")
Assert-Equal "helper local: no entra al filtro" "FullyQualifiedName~.LocalTests." (FilterOf $p)
Assert-Equal "helper local: sin aviso" 0 @($p.Warnings).Count

$ok = [pscustomobject]@{ Total = 3; Passed = 3; Failed = 0 }
Assert-Equal "paso verde" $true (Test-StepPassed -Result $ok -ExitCode 0)
Assert-Equal "sin trx" $false (Test-StepPassed -Result $null -ExitCode 0)
Assert-Equal "cero pruebas" $false (Test-StepPassed -Result ([pscustomobject]@{ Total = 0; Passed = 0; Failed = 0 }) -ExitCode 0)
Assert-Equal "con fallas" $false (Test-StepPassed -Result ([pscustomobject]@{ Total = 3; Passed = 2; Failed = 1 }) -ExitCode 1)
Assert-Equal "exit distinto de cero" $false (Test-StepPassed -Result $ok -ExitCode 1)

# GetTempPath y no $env:TEMP: en el Mac TEMP no existe (allá es TMPDIR) y Join-Path falla con la ruta nula.
$tmp = Join-Path ([IO.Path]::GetTempPath()) ("trx-" + [guid]::NewGuid())
New-Item -ItemType Directory $tmp | Out-Null
Assert-Equal "directorio sin trx" $true ($null -eq (Read-TrxResult -Directory $tmp))
@'
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
  <Results><UnitTestResult testName="N.C.Falla" outcome="Failed"><Output><ErrorInfo><Message>boom
detalle</Message></ErrorInfo></Output></UnitTestResult></Results>
  <ResultSummary><Counters total="2" passed="1" failed="1" /></ResultSummary>
</TestRun>
'@ | Set-Content -LiteralPath (Join-Path $tmp "a.trx") -Encoding utf8
$r = Read-TrxResult -Directory $tmp
Assert-Equal "trx: conteos" "2,1,1" "$($r.Total),$($r.Passed),$($r.Failed)"
Assert-Equal "trx: falla" "N.C.Falla|boom" "$($r.Failures[0].Test)|$($r.Failures[0].Message)"
Remove-Item -LiteralPath $tmp -Recurse -Force

$declared = "using Xunit;`n[assembly: CollectionBehavior(MaxParallelThreads = 16)]`nnamespace N;"
$plain = "namespace N;`npublic sealed class A { }"
$commented = "// [assembly: CollectionBehavior(MaxParallelThreads = 16)]`nnamespace N;"
function Threads([string[]]$sources, [bool]$explicit) { (@(Get-ThreadArguments -Sources $sources -MaxThreads 4 -Explicit $explicit) -join " ") }
Assert-Equal "hilos: sin declaracion" "-- xUnit.MaxParallelThreads=4" (Threads @($plain) $false)
Assert-Equal "hilos: el proyecto declara" "" (Threads @($plain, $declared) $false)
Assert-Equal "hilos: el parametro explicito manda" "-- xUnit.MaxParallelThreads=4" (Threads @($declared) $true)
Assert-Equal "hilos: declaracion comentada" "-- xUnit.MaxParallelThreads=4" (Threads @($commented) $false)
Assert-Equal "hilos: sin fuentes" "-- xUnit.MaxParallelThreads=4" (Threads @() $false)

Assert-Equal "sello" $true ((Get-GitStamp) -match '^Rama \S+ · commit [0-9a-f]{7,} · (árbol limpio|con cambios sin commitear)$')

# Avisos que piden autorización del owner.
function Approvals($p) { (@($p.Warnings) -like "Requiere autorización del owner*") -join ";" }

$p = Plan @("tests/ArchitectureTests/ArchitectureTests/CatalogLayerTests.cs")
Assert-Equal "prueba de arquitectura: aviso" "Requiere autorización del owner: cambió una prueba de arquitectura: tests/ArchitectureTests/ArchitectureTests/CatalogLayerTests.cs" (Approvals $p)

$p = Plan @("tests/ArchitectureTests/ArchitectureTests/packages.lock.json")
Assert-Equal "arquitectura, lock file: sin aviso" "" (Approvals $p)

$app = "src/Modules/Pipeline/Modules.Pipeline.Application/Modules.Pipeline.Application.csproj"
function Ref($sign, $module, $layer) { "$sign    <ProjectReference Include=`"..\..\$module\Modules.$module.$layer\Modules.$module.$layer.csproj`" />" }
function DiffPlan([string]$file, [string[]]$lines) {
    Get-TestPlan -ChangedFiles @($file) -Projects $projects -ProjectDiff (@("diff --git a/$file b/$file", "--- a/$file", "+++ b/$file", "@@ -3 +3 @@") + $lines)
}

$p = DiffPlan $app @((Ref "+" "Customers" "Application"))
Assert-Equal "referencia nueva a otro modulo: aviso" "Requiere autorización del owner: referencia nueva entre módulos, Pipeline -> Customers: $app" (Approvals $p)

$p = DiffPlan $app @((Ref "+" "Pipeline" "Domain"))
Assert-Equal "referencia del mismo modulo: sin aviso" "" (Approvals $p)

$p = DiffPlan $app @("+    <ProjectReference Include=`"..\..\..\BuildingBlocks\BuildingBlocks.Application\BuildingBlocks.Application.csproj`" />")
Assert-Equal "referencia a BuildingBlocks: sin aviso" "" (Approvals $p)

$p = DiffPlan $app @((Ref "-" "Customers" "Application"))
Assert-Equal "referencia quitada: sin aviso" "" (Approvals $p)

$p = DiffPlan $app @((Ref "-" "Customers" "Application"), (Ref "+" "Customers" "Application"))
Assert-Equal "referencia movida: sin aviso" "" (Approvals $p)

# Renombrar un proyecto llega como un borrado y un archivo nuevo (--no-renames).
function RenamePlan([string]$old, [string]$new) {
    Get-TestPlan -ChangedFiles @($old, $new) -Projects $projects -ProjectDiff @(
        "diff --git a/$old b/$old", (Ref "-" "Customers" "Application"),
        "diff --git a/$new b/$new", (Ref "+" "Customers" "Application"))
}

$p = RenamePlan $app "src/Modules/Pipeline/Pipeline.App/Modules.Pipeline.Core.Application.csproj"
Assert-Equal "proyecto renombrado: sin aviso" "" (Approvals $p)

$domain = "src/Modules/Pipeline/Modules.Pipeline.Domain/Modules.Pipeline.Domain.csproj"
$p = RenamePlan $app $domain
Assert-Equal "referencia pasada a otra capa: aviso" "Requiere autorización del owner: referencia nueva entre módulos, Pipeline -> Customers: $domain" (Approvals $p)

$other = "src/Modules/Catalog/Modules.Catalog.Application/Modules.Catalog.Application.csproj"
$p = RenamePlan $app $other
Assert-Equal "referencia pasada a otro modulo: aviso" "Requiere autorización del owner: referencia nueva entre módulos, Catalog -> Customers: $other" (Approvals $p)

$p = DiffPlan "src/Bootstrapper/Bootstrapper.csproj" @((Ref "+" "Customers" "Application"))
Assert-Equal "Bootstrapper compone modulos: sin aviso" "" (Approvals $p)

$p = DiffPlan $unit @((Ref "+" "Customers" "Application"))
Assert-Equal "proyecto de pruebas: sin aviso" "" (Approvals $p)

# Sólo bloquea la compilación la API que corre desde los bin de este checkout, no la de otro worktree.
$here = "C:\repos\qep-backend"
function Proc([string]$name, [string]$exe, [string]$cmd) { [pscustomobject]@{ Name = $name; ProcessId = 1; ExecutablePath = $exe; CommandLine = $cmd } }
function Blocking($procs) { (@(Get-BlockingApiProcess -Processes $procs -Root $here) | ForEach-Object { $_.Name }) -join "," }

Assert-Equal "Api.exe de este checkout: bloquea" "Api.exe" (Blocking @(Proc "Api.exe" "$here\src\Api\bin\Debug\net10.0\Api.exe" "`"$here\src\Api\bin\Debug\net10.0\Api.exe`""))
Assert-Equal "Api.exe de otro worktree: no bloquea" "" (Blocking @(Proc "Api.exe" "C:\repos\qep-backend-worktrees\otra\src\Api\bin\Debug\net10.0\Api.exe" ""))
Assert-Equal "Api.exe de un checkout con nombre que empieza igual: no bloquea" "" (Blocking @(Proc "Api.exe" "C:\repos\qep-backend2\src\Api\bin\Debug\net10.0\Api.exe" ""))
Assert-Equal "Api.exe con ruta en otra capitalizacion: bloquea" "Api.exe" (Blocking @(Proc "Api.exe" "c:\REPOS\qep-backend\src\Api\bin\Debug\net10.0\Api.exe" ""))
Assert-Equal "Api.exe sin ruta legible: bloquea por si acaso" "Api.exe" (Blocking @(Proc "Api.exe" $null $null))
Assert-Equal "debugger con Api.dll de este checkout: bloquea" "dotnet.exe" (Blocking @(Proc "dotnet.exe" "C:\Program Files\dotnet\dotnet.exe" "`"C:\Program Files\dotnet\dotnet.exe`" $here\src\Api\bin\Debug\net10.0\Api.dll"))
Assert-Equal "debugger con Api.dll de otro worktree: no bloquea" "" (Blocking @(Proc "dotnet.exe" "C:\Program Files\dotnet\dotnet.exe" "dotnet C:\repos\qep-backend-worktrees\otra\src\Api\bin\Debug\net10.0\Api.dll"))
Assert-Equal "dotnet build de este checkout: no bloquea" "" (Blocking @(Proc "dotnet.exe" "C:\Program Files\dotnet\dotnet.exe" "dotnet build $here\src\Api\Api.csproj"))
Assert-Equal "sin procesos: no bloquea" "" (Blocking @())

# Las unitarias del gate corren en paralelo; la integración, el Bootstrapper (Valkey con contenedor) y lo desconocido, de una en una.
function Step([string]$project, [string]$filter = "") { [pscustomobject]@{ Project = $project; Filter = $filter } }
function Names2($steps) { (@($steps) | ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_.Project) }) -join "," }
$mixed = @((Step $arch), (Step $unit), (Step $int "FullyQualifiedName~.A."), (Step $boot), (Step "tests/Modules/Pipeline/Modules.Pipeline.UnitTests/Modules.Pipeline.UnitTests.csproj"))
$groups = Split-TestSteps -Steps $mixed
Assert-Equal "grupos: paralelo" "ArchitectureTests,Modules.Catalog.UnitTests,Modules.Pipeline.UnitTests" (Names2 $groups.Parallel)
Assert-Equal "grupos: en fila" "Modules.Catalog.IntegrationTests,Bootstrapper.UnitTests" (Names2 $groups.Serial)
$groups = Split-TestSteps -Steps @()
Assert-Equal "grupos vacios: paralelo" 0 @($groups.Parallel).Count
Assert-Equal "grupos vacios: en fila" 0 @($groups.Serial).Count

Assert-Equal "tope: 8 procesadores" 4 (Get-ParallelLimit -ProcessorCount 8)
Assert-Equal "tope: 1 procesador" 1 (Get-ParallelLimit -ProcessorCount 1)
Assert-Equal "tope: 3 procesadores" 1 (Get-ParallelLimit -ProcessorCount 3)
Assert-Equal "tope: 32 procesadores" 6 (Get-ParallelLimit -ProcessorCount 32)

# Procesos reales: cada uno con su log y su código de salida, y de verdad a la vez.
# Windows PowerShell 5.1 se llama «powershell»; pwsh 7 (el del Mac) se llama «pwsh».
$shell = if ($PSVersionTable.PSEdition -eq 'Core') { 'pwsh' } else { 'powershell' }
$tmp = Join-Path ([IO.Path]::GetTempPath()) "gate-parallel-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $tmp | Out-Null
try {
    $runs = @(
        [pscustomobject]@{ Name = "a"; Arguments = @("-NoProfile", "-Command", "Start-Sleep 4; 'hola a'; exit 3"); LogPath = Join-Path $tmp "a.log" },
        [pscustomobject]@{ Name = "b"; Arguments = @("-NoProfile", "-Command", "Start-Sleep 4; 'hola b'; exit 0"); LogPath = Join-Path $tmp "b.log" },
        [pscustomobject]@{ Name = "c"; Arguments = @("-NoProfile", "-Command", "'hola c'; exit 5"); LogPath = Join-Path $tmp "c.log" })
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $results = Invoke-ParallelRuns -Runs $runs -FilePath $shell -Limit 3
    $sw.Stop()
    Assert-Equal "paralelo: salida de a" 3 $results["a"].ExitCode
    Assert-Equal "paralelo: salida de b" 0 $results["b"].ExitCode
    Assert-Equal "paralelo: salida de c" 5 $results["c"].ExitCode
    Assert-Equal "paralelo: log de b" "hola b" ((Get-Content -LiteralPath (Join-Path $tmp "b.log")) -join "").Trim()
    Assert-Equal "paralelo: duracion medida" $true ($results["a"].Seconds -ge 3)
    Assert-Equal "paralelo: a la vez, no en fila (< 7 s, en fila serian >= 8 s)" $true ($sw.Elapsed.TotalSeconds -lt 7)

    $sw = [Diagnostics.Stopwatch]::StartNew()
    $results = Invoke-ParallelRuns -Runs $runs[0..1] -FilePath $shell -Limit 1
    $sw.Stop()
    Assert-Equal "tope 1: en fila (>= 8 s)" $true ($sw.Elapsed.TotalSeconds -ge 8)
    Assert-Equal "tope 1: salidas" "3,0" "$($results['a'].ExitCode),$($results['b'].ExitCode)"

    # Si algo falla a mitad de camino, los procesos ya lanzados no quedan huérfanos.
    # El proceso lento lleva en su línea de comando una marca única de esta corrida. Se buscan sólo hijos propios que la
    # lleven: Windows recicla los PID y con el padre solo se podría señalar el proceso de otra sesión o del developer.
    $mark = Split-Path -Leaf $tmp
    $slow = [pscustomobject]@{ Name = "lento"; Arguments = @("-NoProfile", "-Command", "Start-Sleep 30 # $mark"); LogPath = Join-Path $tmp "lento.log" }
    $bad = [pscustomobject]@{ Name = "malo"; Arguments = @("-NoProfile"); LogPath = Join-Path $tmp "no-existe\malo.log" }
    try { $null = Invoke-ParallelRuns -Runs @($slow, $bad) -FilePath $shell -Limit 2 } catch { }
    Start-Sleep -Milliseconds 500
    $left = @(Get-LiveProcesses | Where-Object { $_.ParentProcessId -eq $PID -and $_.CommandLine -and $_.CommandLine.Contains($mark) })
    Assert-Equal "falla a mitad: no deja procesos vivos" 0 $left.Count
    $left | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
}
finally { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }

# --- macOS (pwsh 7): rutas con «/» y procesos sin «.exe»
$macRoot = "/Users/dev/qep-backend"
$macApi = [pscustomobject]@{ Name = 'Api.exe'; ProcessId = 1; ExecutablePath = "$macRoot/src/Api/bin/Debug/net10.0/Api"; CommandLine = $null }
$macOther = [pscustomobject]@{ Name = 'Api.exe'; ProcessId = 2; ExecutablePath = "/Users/dev/otro/src/Api/bin/Debug/net10.0/Api"; CommandLine = $null }
Assert-Equal "mac: la API de este checkout bloquea" "1" ((@(Get-BlockingApiProcess -Processes @($macApi, $macOther) -Root $macRoot) | ForEach-Object ProcessId) -join ",")
$live = @(Get-LiveProcesses -UseGetProcess)
$me = $live | Where-Object ProcessId -eq $PID
Assert-Equal "procesos portables: el actual aparece" $true ($null -ne $me)
Assert-Equal "procesos portables: nombre con .exe como en Windows" $true ([string]$me.Name -like '*.exe')
Assert-Equal "procesos portables: ruta y fecha" $true ([bool]$me.ExecutablePath -and $me.CreationDate -is [datetime])

$docker = Get-ContainerEngine -Engine Docker -OnWindows $true
Assert-Equal "motor docker: dotnet test sin variables" "" ($docker.TestArguments -join ",")
Assert-Equal "motor docker: docker info sin contexto" "" ($docker.InfoArguments -join ",")
Assert-Equal "motor docker: aviso de Docker Desktop" $true ($docker.Unavailable -like "*Docker Desktop*")
$kiri = Get-ContainerEngine -Engine Kiri -OnWindows $true
# Testcontainers (Docker.DotNet) sólo acepta la forma corta del npipe; el CLI de docker, sólo la de cuatro barras, que
# viaja en su contexto `kiri`.
Assert-Equal "motor kiri: DOCKER_HOST para Testcontainers" "-e,DOCKER_HOST=npipe://./pipe/kiri" ($kiri.TestArguments -join ",")
Assert-Equal "motor kiri: docker info por su contexto" "--context,kiri" ($kiri.InfoArguments -join ",")
Assert-Equal "motor kiri: aviso de kiri" $true ($kiri.Unavailable -like "*Kiri*")
# En el Mac Kiri expone un socket Unix bajo ~/.kiri; esa forma la aceptan tanto Testcontainers como el CLI.
$kiriMac = Get-ContainerEngine -Engine Kiri -OnWindows $false -KiriSocket "/Users/dev/.kiri/run/docker.sock"
Assert-Equal "motor kiri en el Mac: DOCKER_HOST al socket unix" "-e,DOCKER_HOST=unix:///Users/dev/.kiri/run/docker.sock" ($kiriMac.TestArguments -join ",")
Assert-Equal "motor kiri en el Mac: docker info por su contexto" "--context,kiri" ($kiriMac.InfoArguments -join ",")
Assert-Equal "motor kiri en el Mac: nombre" "Kiri" $kiriMac.Name
$kiriDefault = Get-ContainerEngine -Engine Kiri -OnWindows $false
Assert-Equal "motor kiri en el Mac: socket por defecto en el home" "-e,DOCKER_HOST=unix://$(Join-Path $HOME '.kiri/run/docker.sock')" ($kiriDefault.TestArguments -join ",")

# Sin -Engine, el motor sale del sistema (decisión del owner, 2026-12-08).
$onWindows = Get-ContainerEngine -OnWindows $true
Assert-Equal "motor por defecto en Windows: Kiri" "Kiri" $onWindows.Name
Assert-Equal "motor por defecto en Windows: DOCKER_HOST de Kiri" "-e,DOCKER_HOST=npipe://./pipe/kiri" ($onWindows.TestArguments -join ",")
$onMac = Get-ContainerEngine -OnWindows $false
Assert-Equal "motor por defecto en el Mac: Docker Desktop" "Docker" $onMac.Name
Assert-Equal "motor por defecto en el Mac: dotnet test sin variables" "" ($onMac.TestArguments -join ",")
Assert-Equal "explícito manda en Windows" "Docker" (Get-ContainerEngine -Engine Docker -OnWindows $true).Name
Assert-Equal "explícito manda en el Mac" "Kiri" (Get-ContainerEngine -Engine Kiri -OnWindows $false).Name

# La comprobación del motor tiene plazo: un CLI colgado no puede retener el turno del gate.
function Check([string]$command, [int]$seconds = 20) {
    $r = Test-EngineResponds -FilePath $shell -Arguments @("-NoProfile", "-Command", $command) -TimeoutSeconds $seconds
    "$($r.Responds),$($r.TimedOut)"
}
Assert-Equal "motor responde" "True,False" (Check "'listo'; exit 0")
Assert-Equal "motor apagado: falla rápido" "False,False" (Check "exit 1")
# El proceso colgado anota su PID: así se mira sólo el que lanzó la función, no los de otras sesiones.
$pidFile = Join-Path ([IO.Path]::GetTempPath()) "engine-hung-$([guid]::NewGuid().ToString('N')).pid"
try {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $hung = Check "Set-Content -LiteralPath '$pidFile' -Value `$PID; Start-Sleep 30" 5
    $sw.Stop()
    Assert-Equal "motor colgado: plazo vencido" "False,True" $hung
    Assert-Equal "motor colgado: corta a tiempo (< 10 s)" $true ($sw.Elapsed.TotalSeconds -lt 10)
    Start-Sleep -Milliseconds 500
    $hungId = [int](Get-Content -LiteralPath $pidFile)
    Assert-Equal "motor colgado: no deja el proceso vivo" $true ($null -eq (Get-Process -Id $hungId -ErrorAction SilentlyContinue))
}
finally { Remove-Item -LiteralPath $pidFile -Force -ErrorAction SilentlyContinue }

# Descendientes de un proceso, sobre una foto inventada: la raíz es el 10 y arrancó a las 12:00.
$rootStarted = [datetime]'2026-12-29T12:00:00'
function Node([int]$id, [int]$parent, $started) { [pscustomobject]@{ ProcessId = $id; ParentProcessId = $parent; CreationDate = $started } }
function Descendants($procs) { (@(Get-DescendantProcesses -Processes $procs -RootId 10 -RootStarted $rootStarted) | ForEach-Object ProcessId | Sort-Object) -join "," }
$tree = @(
    (Node 10 1 $rootStarted),
    (Node 11 10 $rootStarted.AddSeconds(1)),
    (Node 12 11 $rootStarted.AddSeconds(2)),
    (Node 20 1 $rootStarted.AddSeconds(3)))
Assert-Equal "descendientes: hijo y nieto, sin la raíz ni el de otro padre" "11,12" (Descendants $tree)
# Windows reutiliza los PID: un huérfano viejo puede nombrar como padre un PID que hoy es de la raíz.
Assert-Equal "descendientes: el que arrancó antes que la raíz no es hijo" "" (Descendants @((Node 30 10 $rootStarted.AddMinutes(-5))))
Assert-Equal "descendientes: el que arrancó antes que su padre no es nieto" "11" (Descendants @((Node 11 10 $rootStarted.AddSeconds(5)), (Node 31 11 $rootStarted.AddSeconds(2))))
Assert-Equal "descendientes: sin hora de arranque no cuenta" "" (Descendants @((Node 40 10 $null)))
$cycle = @((Node 10 12 $rootStarted), (Node 11 10 $rootStarted), (Node 12 11 $rootStarted))
Assert-Equal "descendientes: un ciclo termina" "11,12" (Descendants $cycle)

# El árbol por el camino de respaldo (el de Windows PowerShell 5.1, sin Process.Kill(bool)), con procesos reales: uno
# que lanza un hijo y otro independiente. Cada uno anota su PID, así sólo se tocan los que lanzó esta prueba.
$treeDir = Join-Path ([IO.Path]::GetTempPath()) "engine-tree-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $treeDir | Out-Null
function Encode([string]$command) { [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command)) }
function Sleeper([string]$pidPath) { "Set-Content -LiteralPath '$pidPath' -Value `$PID; Start-Sleep 60" }
function Start-Shell([string]$command) { Start-Process -FilePath $shell -ArgumentList "-NoProfile -EncodedCommand $(Encode $command)" -NoNewWindow -PassThru }
function Wait-Pid([string]$pidPath) {
    $deadline = [Diagnostics.Stopwatch]::StartNew()
    while ($deadline.Elapsed.TotalSeconds -lt 30) {
        $text = Get-Content -LiteralPath $pidPath -ErrorAction SilentlyContinue
        if ($text) { return [int]$text }
        Start-Sleep -Milliseconds 100
    }
    throw "El proceso de prueba no anotó su PID en $pidPath"
}
function Test-Alive([int]$id) { $null -ne (Get-Process -Id $id -ErrorAction SilentlyContinue) }
$launched = @()
try {
    $parentFile = Join-Path $treeDir "parent.pid"
    $childFile = Join-Path $treeDir "child.pid"
    $otherFile = Join-Path $treeDir "other.pid"
    $parentCommand = "`$null = Start-Process -FilePath '$shell' -ArgumentList '-NoProfile -EncodedCommand $(Encode (Sleeper $childFile))' -NoNewWindow; $(Sleeper $parentFile)"
    $root = Start-Shell $parentCommand
    $launched += $root.Id
    $other = Start-Shell (Sleeper $otherFile)
    $launched += $other.Id
    $parentId = Wait-Pid $parentFile
    $childId = Wait-Pid $childFile
    $otherId = Wait-Pid $otherFile
    $launched += $parentId, $childId, $otherId

    Stop-ProcessTree -Process $root -UseSnapshot
    Start-Sleep -Milliseconds 500
    Assert-Equal "árbol por respaldo: muere el que se lanzó" "False,False" "$(Test-Alive $root.Id),$(Test-Alive $parentId)"
    Assert-Equal "árbol por respaldo: muere su hijo" $false (Test-Alive $childId)
    Assert-Equal "árbol por respaldo: el independiente sigue vivo" $true (Test-Alive $otherId)

    # El que se cuelga puede haber lanzado otro: al vencer el plazo mueren los dos.
    $hungChildFile = Join-Path $treeDir "hung-child.pid"
    $hungCommand = "`$null = Start-Process -FilePath '$shell' -ArgumentList '-NoProfile -EncodedCommand $(Encode (Sleeper $hungChildFile))' -NoNewWindow; Start-Sleep 30"
    Assert-Equal "motor colgado con hijo: plazo vencido" "False,True" (Check $hungCommand 10)
    $hungChildId = Wait-Pid $hungChildFile
    $launched += $hungChildId
    Start-Sleep -Milliseconds 500
    Assert-Equal "motor colgado con hijo: el hijo muere" $false (Test-Alive $hungChildId)

    # El PID sólo se detiene si sigue siendo el proceso que arrancó a la hora de la foto.
    $sameFile = Join-Path $treeDir "same.pid"
    $launched += (Start-Shell (Sleeper $sameFile)).Id
    $sameId = Wait-Pid $sameFile
    $launched += $sameId
    $sameStarted = (Get-Process -Id $sameId).StartTime
    Stop-SameProcess -Id $sameId -Started $sameStarted.AddMinutes(-5)
    Start-Sleep -Milliseconds 500
    Assert-Equal "identidad: con otra hora de arranque no se toca" $true (Test-Alive $sameId)
    Stop-SameProcess -Id $sameId -Started $sameStarted
    Start-Sleep -Milliseconds 500
    Assert-Equal "identidad: con su hora de arranque se detiene" $false (Test-Alive $sameId)

    # Si la foto falla (WMI colgado), la raíz se detiene igual. La foto es el borde con el sistema: se reemplaza dentro
    # del módulo y se vuelve a importar después.
    $noSnapshotFile = Join-Path $treeDir "no-snapshot.pid"
    $noSnapshot = Start-Shell (Sleeper $noSnapshotFile)
    $launched += $noSnapshot.Id
    $launched += Wait-Pid $noSnapshotFile
    try {
        & (Get-Module TestSelection) { function script:Get-LiveProcesses { throw "WMI no responde" } }
        Stop-ProcessTree -Process $noSnapshot -UseSnapshot -WarningVariable treeWarnings -WarningAction SilentlyContinue
    }
    finally { Import-Module (Join-Path $PSScriptRoot "..\TestSelection.psm1") -Force }
    Start-Sleep -Milliseconds 500
    Assert-Equal "foto que falla: la raíz muere igual" $false (Test-Alive $noSnapshot.Id)
    Assert-Equal "foto que falla: se avisa" $true ("$treeWarnings" -like "*WMI no responde*")
}
finally {
    $launched | Where-Object { Test-Alive $_ } | ForEach-Object { Stop-Process -Id $_ -Force -ErrorAction SilentlyContinue }
    Remove-Item -LiteralPath $treeDir -Recurse -Force -ErrorAction SilentlyContinue
}

# El separador «--» y lo que le sigue van al final: `dotnet test` ignora un `-e` que llega después de «--»
# y Testcontainers cae a Docker Desktop.
$base = @("test", "p.csproj", "--no-build")
$hangArgs = @("--blame-hang-timeout", "5m")
$withThreads = Get-SuiteTestArguments -Base $base -Hang $hangArgs -Threads @("--", "xUnit.MaxParallelThreads=4") -Containers $kiri
Assert-Equal "suite con hilos y Kiri: -e antes de --" "test,p.csproj,--no-build,--blame-hang-timeout,5m,-e,DOCKER_HOST=npipe://./pipe/kiri,--,xUnit.MaxParallelThreads=4" ($withThreads -join ",")
$withoutThreads = Get-SuiteTestArguments -Base $base -Hang $hangArgs -Threads @() -Containers $kiri
Assert-Equal "suite sin hilos y Kiri" "test,p.csproj,--no-build,--blame-hang-timeout,5m,-e,DOCKER_HOST=npipe://./pipe/kiri" ($withoutThreads -join ",")
$dockerThreads = Get-SuiteTestArguments -Base $base -Hang @() -Threads @("--", "xUnit.MaxParallelThreads=2") -Containers $docker
Assert-Equal "suite con hilos y Docker" "test,p.csproj,--no-build,--,xUnit.MaxParallelThreads=2" ($dockerThreads -join ",")
$dockerPlain = Get-SuiteTestArguments -Base $base -Hang @() -Threads @() -Containers $docker
Assert-Equal "suite sin hilos y Docker" "test,p.csproj,--no-build" ($dockerPlain -join ",")
$filtered = Get-SuiteTestArguments -Base $base -Threads @("--", "xUnit.MaxParallelThreads=4") -Containers $kiri -Filter "FullyQualifiedName~.A."
Assert-Equal "suite con filtro: entre el motor y los hilos" "test,p.csproj,--no-build,-e,DOCKER_HOST=npipe://./pipe/kiri,--filter,FullyQualifiedName~.A.,--,xUnit.MaxParallelThreads=4" ($filtered -join ",")

# Cada paso del plan de test-feature: el tope de 4 hilos es sólo para la integración que no declara el suyo.
function StepArgs([string]$project, [string]$filter, [hashtable]$testSources) {
    (Get-StepTestArguments -Step (Step $project $filter) -Base $base -TestSources $testSources -Containers $kiri) -join ","
}
$engineOnly = "test,p.csproj,--no-build,-e,DOCKER_HOST=npipe://./pipe/kiri"
$onlyFiltered = "$engineOnly,--filter,FullyQualifiedName~.A."
$capped = "$onlyFiltered,--,xUnit.MaxParallelThreads=4"
$filterA = "FullyQualifiedName~.A."
$otherDir = "tests/Modules/Pipeline/Modules.Pipeline.IntegrationTests"
Assert-Equal "paso: integracion sin tope propio" $capped (StepArgs $int $filterA @{ "$dir/A.cs" = $plain })
Assert-Equal "paso: integracion que declara su tope" $onlyFiltered (StepArgs $int $filterA @{ "$dir/A.cs" = $plain; "$dir/Assembly.cs" = $declared })
Assert-Equal "paso: el tope de otro proyecto no cuenta" $capped (StepArgs $int $filterA @{ "$dir/A.cs" = $plain; "$otherDir/Assembly.cs" = $declared })
Assert-Equal "paso: unitarias sin tope" $engineOnly (StepArgs $unit "" @{})
Assert-Equal "paso: arquitectura sin tope" $engineOnly (StepArgs $arch "" @{})
Assert-Equal "paso: Bootstrapper.UnitTests sin tope" $engineOnly (StepArgs $boot "" @{})

if ($script:failed) { Write-Host "$($script:failed) fallas"; exit 1 }
Write-Host "OK" -ForegroundColor Green
