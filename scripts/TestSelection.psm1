# Selección de pruebas del nivel rápido. Funciones sin efectos: reciben rutas y contenidos, no leen el disco ni git.

$script:CrossCuttingWarning = "Cambio transversal: conviene la corrida completa antes de seguir"

# Declaraciones de primer nivel (columna 0: los namespaces son de archivo). El grupo opcional entre paréntesis
# salta el constructor primario, con paréntesis anidados, antes de leer la clase base.
$script:ClassPattern = '(?m)^(?:public|internal)\s+(?<mods>(?:(?:sealed|abstract|partial|static)\s+)*)class\s+(?<name>\w+)' +
    '(?:<[^>\r\n]*>)?(?:\s*\((?>[^()]+|\((?<p>)|\)(?<-p>))*(?(p)(?!))\))?(?:\s*:\s*(?<base>\w+))?'

# Todo tipo de primer nivel: marca dónde termina cada clase y qué apoyo declara un archivo.
$script:TypePattern = '(?m)^(?:public|internal)\s+(?:(?:sealed|abstract|partial|static|readonly)\s+)*' +
    '(?:record(?:\s+(?:class|struct))?|class|struct|interface|enum)\s+(?<name>\w+)'

function Get-ClassMap([hashtable]$Sources, [string]$ProjectDir) {
    $classes = @{}
    foreach ($path in $Sources.Keys) {
        $normalized = $path -replace '\\', '/'
        if (-not $normalized.StartsWith("$ProjectDir/")) { continue }
        $content = [string]$Sources[$path]
        $starts = @([regex]::Matches($content, $script:TypePattern) | ForEach-Object { $_.Index })
        foreach ($m in [regex]::Matches($content, $script:ClassPattern)) {
            $name = $m.Groups["name"].Value
            if (-not $classes.ContainsKey($name)) {
                $classes[$name] = @{ Abstract = $false; HasFacts = $false; Base = ""; Files = @() }
            }
            $class = $classes[$name]
            if ($m.Groups["mods"].Value -match '\babstract\b') { $class.Abstract = $true }
            # Sólo cuentan las pruebas dentro de esta clase: un archivo puede declarar además un doble o un host.
            $end = $content.Length
            foreach ($start in $starts) { if ($start -gt $m.Index) { $end = $start; break } }
            if ($content.Substring($m.Index, $end - $m.Index) -match '\[(Fact|Theory)\b') { $class.HasFacts = $true }
            if ($m.Groups["base"].Success) { $class.Base = $m.Groups["base"].Value }
            $class.Files += $normalized
        }
    }
    return $classes
}

# La clase y todo lo que herede de ella.
function Get-WithDescendants($Classes, [string]$Name) {
    $found = @($Name)
    for ($i = 0; $i -lt $found.Count; $i++) {
        foreach ($other in $Classes.Keys) {
            if ($Classes[$other].Base -eq $found[$i] -and $found -notcontains $other) { $found += $other }
        }
    }
    return $found
}

# Con pruebas propias o heredadas.
function Test-IsTestClass($Classes, [string]$Name) {
    $seen = @()
    while ($Classes.ContainsKey($Name) -and $seen -notcontains $Name) {
        if ($Classes[$Name].HasFacts) { return $true }
        $seen += $Name
        $Name = $Classes[$Name].Base
    }
    return $false
}

# ¿El archivo declara un tipo sin pruebas (propias ni en derivadas) que otro archivo del proyecto usa?
function Test-DeclaresSharedSupport($Classes, [hashtable]$Sources, [string]$ProjectDir, [string]$File) {
    if (-not $Sources.ContainsKey($File)) { return $false }
    foreach ($m in [regex]::Matches([string]$Sources[$File], $script:TypePattern)) {
        $name = $m.Groups["name"].Value
        if ($Classes.ContainsKey($name) -and
            (Get-WithDescendants $Classes $name | Where-Object { Test-IsTestClass $Classes $_ })) { continue }
        foreach ($other in $Sources.Keys) {
            if ($other -ne $File -and $other.StartsWith("$ProjectDir/") -and $Sources[$other] -cmatch "\b$name\b") { return $true }
        }
    }
    return $false
}

# Referencias de proyecto que un diff unificado agrega entre módulos. Bootstrapper, Api y las pruebas componen módulos
# a propósito: sólo cuentan los proyectos de src/Modules. Una referencia que se quita y se vuelve a poner en la misma
# capa del mismo módulo sólo se movió: así renombrar un proyecto no pide autorizar lo que ya existía.
function Get-NewModuleReferences([string[]]$Diff) {
    $added = @(); $removed = @{}; $path = ""
    foreach ($line in $Diff) {
        if ($line -match '^diff --git a/.+ b/(?<path>.+)$') { $path = $Matches.path; continue }
        if ($path -notmatch '^src/Modules/(?<module>[^/]+)/') { continue }
        $source = $Matches.module
        if ($line -notmatch '^(?<sign>[+-])\s*<ProjectReference\s+Include="[^"]*?Modules\.(?<target>\w+)\.(?<layer>\w+)\.csproj"') { continue }
        if ($Matches.target -eq $source) { continue }
        # La capa es el último segmento del nombre del .csproj que declara la referencia.
        $sourceLayer = ($path -replace '\.csproj$', '') -replace '^.*[./]', ''
        $key = "$source.$sourceLayer|$($Matches.target).$($Matches.layer)"
        if ($Matches.sign -eq "-") { $removed[$key] = $true }
        else { $added += [pscustomobject]@{ Key = $key; Source = $source; Target = $Matches.target; Path = $path } }
    }
    return @($added | Where-Object { -not $removed.ContainsKey($_.Key) })
}

function Get-TestPlan {
    param(
        [string[]]$ChangedFiles = @(),
        [string[]]$Projects = @(),
        [hashtable]$TestSources = @{},
        [string[]]$ProjectDiff = @()
    )

    $files = @($ChangedFiles | Where-Object { $_ } | ForEach-Object { $_ -replace '\\', '/' } | Sort-Object -Unique)
    $all = @($Projects | ForEach-Object { $_ -replace '\\', '/' })
    $steps = New-Object System.Collections.ArrayList
    $warnings = New-Object System.Collections.ArrayList

    function Add-Step([string]$Project, [string]$Filter = "") {
        [void]$steps.Add([pscustomobject]@{ Project = $Project; Filter = $Filter })
    }

    $all | Where-Object { $_ -like "*/ArchitectureTests.csproj" } | ForEach-Object { Add-Step $_ }

    $touched = @($files | ForEach-Object { if ($_ -match '^(?:src|tests)/Modules/([^/]+)/') { $Matches[1] } } | Sort-Object -Unique)
    foreach ($module in $touched) {
        $all | Where-Object { $_ -like "*/Modules.$module.UnitTests.csproj" } | ForEach-Object { Add-Step $_ }
    }

    if ($files -match '^(src/Bootstrapper|src/Api|tests/Bootstrapper)/') {
        $all | Where-Object { $_ -like "*/Bootstrapper.UnitTests.csproj" } | ForEach-Object { Add-Step $_ }
    }

    $integrationModules = @()
    foreach ($project in $all | Where-Object { $_ -like "*.IntegrationTests.csproj" } | Sort-Object) {
        $dir = $project.Substring(0, $project.LastIndexOf('/'))
        $changed = @($files | Where-Object { $_.StartsWith("$dir/") })
        if (-not $changed) { continue }

        $classes = Get-ClassMap $TestSources $dir
        $selected = @()
        foreach ($file in $changed) {
            $declared = @($classes.Keys | Where-Object { $classes[$_].Files -contains $file })
            $targets = @($declared | ForEach-Object { Get-WithDescendants $classes $_ } |
                Where-Object { -not $classes[$_].Abstract -and (Test-IsTestClass $classes $_) })
            $selected += $targets
            # Un .cs que ya no está en TestSources se borró: no hay nada que inferir ni que avisar.
            $unresolved = -not $targets -and $file -notlike "*/packages.lock.json" -and
                ($file -notlike "*.cs" -or $TestSources.ContainsKey($file))
            if ($unresolved -or (Test-DeclaresSharedSupport $classes $TestSources $dir $file)) {
                [void]$warnings.Add("Apoyo de pruebas cambiado, sus clases no se infieren: $file")
            }
        }

        if ($selected) {
            $filter = ($selected | Sort-Object -Unique | ForEach-Object { "FullyQualifiedName~.$_." }) -join "|"
            Add-Step $project $filter
            if ($dir -match '^tests/Modules/([^/]+)/') { $integrationModules += $Matches[1] }
        }
    }

    $production = @($files | ForEach-Object { if ($_ -match '^src/Modules/([^/]+)/') { $Matches[1] } } | Sort-Object -Unique)
    foreach ($module in $production | Where-Object { $integrationModules -notcontains $_ }) {
        [void]$warnings.Add("${module}: cambió producción y no corre ninguna prueba de integración")
    }

    $migrated = @($files | ForEach-Object { if ($_ -match '^src/Modules/([^/]+)/.*/Migrations/') { $Matches[1] } } | Sort-Object -Unique)
    if (($files -match '^(src/(BuildingBlocks|Bootstrapper|Api)/|Directory\.[^/]*\.props$)') -or $migrated.Count -gt 1) {
        [void]$warnings.Add($script:CrossCuttingWarning)
    }

    # Lo que ninguna prueba puede decidir sola: aflojar una regla de arquitectura o acoplar dos módulos lo autoriza el owner.
    foreach ($file in $files | Where-Object { $_ -like "tests/ArchitectureTests/*" -and $_ -notlike "*/packages.lock.json" }) {
        [void]$warnings.Add("Requiere autorización del owner: cambió una prueba de arquitectura: $file")
    }
    foreach ($ref in Get-NewModuleReferences $ProjectDiff) {
        [void]$warnings.Add("Requiere autorización del owner: referencia nueva entre módulos, $($ref.Source) -> $($ref.Target): $($ref.Path)")
    }

    return [pscustomobject]@{ Steps = @($steps); Warnings = [string[]]@($warnings) }
}

# Lee el .trx de una carpeta de resultados; $null si no hay ninguno.
function Read-TrxResult {
    param([Parameter(Mandatory)][string]$Directory)

    $trx = Get-ChildItem -LiteralPath $Directory -Filter *.trx -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $trx) { return $null }
    [xml]$x = Get-Content -LiteralPath $trx.FullName -Raw -Encoding UTF8
    $c = $x.TestRun.ResultSummary.Counters
    $failures = @($x.TestRun.Results.UnitTestResult | Where-Object outcome -eq "Failed" | ForEach-Object {
        [pscustomobject]@{ Test = $_.testName; Message = ("$($_.Output.ErrorInfo.Message)".Trim() -split "`r?`n")[0] }
    })
    return [pscustomobject]@{ Total = [int]$c.total; Passed = [int]$c.passed; Failed = [int]$c.failed; Failures = $failures }
}

# Un paso sólo está verde si ejecutó pruebas: un filtro que no coincide con nada no prueba nada.
function Test-StepPassed {
    param($Result, [int]$ExitCode)

    return [bool]($null -ne $Result -and $Result.Total -gt 0 -and $Result.Failed -eq 0 -and $ExitCode -eq 0)
}

# El parámetro de hilos pisa el [assembly: CollectionBehavior(MaxParallelThreads = n)] del proyecto: sólo se manda si
# el proyecto no declara el suyo o si quien corre lo pidió.
function Get-ThreadArguments {
    param([string[]]$Sources, [int]$MaxThreads, [bool]$Explicit)

    $declares = @($Sources) -match '(?m)^\s*\[assembly:\s*(Xunit\.)?CollectionBehavior\([^\]]*MaxParallelThreads\s*='
    if ($declares -and -not $Explicit) { return @() }
    return @("--", "xUnit.MaxParallelThreads=$MaxThreads")
}

# Los argumentos de `dotnet test` de un proyecto de la suite. El separador «--» y lo que le sigue (los hilos de xUnit) van
# al final: `dotnet test` pasa lo que sigue a «--» al ejecutor de pruebas y descarta un `-e DOCKER_HOST=...` que llegue
# después, y Testcontainers cae a Docker Desktop sin avisar.
function Get-SuiteTestArguments {
    param([string[]]$Base, [string[]]$Hang = @(), [string[]]$Threads = @(), $Containers, [string]$Filter = "")

    $filtering = @()
    if ($Filter) { $filtering = @("--filter", $Filter) }
    return @($Base) + @($Hang) + @($Containers.TestArguments) + $filtering + @($Threads)
}

# Hilos de xUnit para la integración del nivel rápido que no declara los suyos.
$script:StepMaxThreads = 4

# Los argumentos de `dotnet test` de un paso del nivel rápido. A la integración que no declara su tope se le manda
# $StepMaxThreads: sin tope xUnit usa un hilo por procesador y los hosts saturan la máquina. Los demás pasos no lo
# reciben, y para mirar la declaración sólo cuentan las fuentes de la carpeta de ese proyecto.
function Get-StepTestArguments {
    param($Step, [string[]]$Base, [hashtable]$TestSources, $Containers)

    $threads = @()
    if ($Step.Project -like "*.IntegrationTests.csproj") {
        $dir = $Step.Project.Substring(0, $Step.Project.LastIndexOf('/'))
        $sources = @($TestSources.Keys | Where-Object { $_.StartsWith("$dir/") } | ForEach-Object { $TestSources[$_] })
        $threads = @(Get-ThreadArguments -Sources $sources -MaxThreads $script:StepMaxThreads -Explicit $false)
    }
    return Get-SuiteTestArguments -Base $Base -Threads $threads -Containers $Containers -Filter $Step.Filter
}

# Sólo la API que corre desde los bin de este checkout bloquea su compilación. La de otro worktree tiene sus propios
# bin y no estorba. Cubre Api.exe (dotnet run, perfil de launchSettings) y dotnet.exe con Api.dll (debugger de VS Code).
# Un Api.exe cuya ruta no se puede leer se cuenta como bloqueante: así se comportaba el gate antes.
function Get-BlockingApiProcess {
    param([object[]]$Processes, [string]$Root)

    # Las rutas se comparan con «\»: así también casan las de macOS («/Users/…/src/Api/bin/…»).
    $bin = ($Root.TrimEnd('\', '/') + '\src\Api\bin\').Replace('/', '\')
    foreach ($process in @($Processes)) {
        if ($process.Name -eq 'Api.exe') {
            $path = $process.ExecutablePath
            if (-not $path) { $path = $process.CommandLine }
            if (-not $path -or $path.Replace('/', '\').IndexOf($bin, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $process }
        }
        elseif ($process.Name -eq 'dotnet.exe' -and $process.CommandLine) {
            $command = $process.CommandLine.Replace('/', '\')
            if ($command.IndexOf($bin, [StringComparison]::OrdinalIgnoreCase) -ge 0 -and $command -match '(?i)\bApi\.dll\b') { $process }
        }
    }
}

# Los procesos vivos con la forma de Win32_Process (Name, ProcessId, ParentProcessId, ExecutablePath, CommandLine,
# CreationDate). En Windows sale de CIM; en macOS y Linux (pwsh 7) no hay CIM, así que sale de Get-Process, con «.exe» al
# final del nombre para que los filtros por «Api.exe» o «dotnet.exe» funcionen igual. -UseGetProcess fuerza ese camino.
# -OperationTimeoutSec le pone plazo a la consulta de CIM y hace que su error lance; sin él (0), queda como siempre.
function Get-LiveProcesses {
    param([switch]$UseGetProcess, [int]$OperationTimeoutSec = 0)

    if (-not $UseGetProcess -and $env:OS -eq 'Windows_NT') {
        $deadline = @{}
        if ($OperationTimeoutSec -gt 0) { $deadline = @{ OperationTimeoutSec = $OperationTimeoutSec; ErrorAction = 'Stop' } }
        return @(Get-CimInstance Win32_Process @deadline | Select-Object Name, ProcessId, ParentProcessId, ExecutablePath, CommandLine, CreationDate)
    }
    return @(Get-Process -ErrorAction SilentlyContinue | ForEach-Object {
            $parent = $null
            if ($_.PSObject.Properties['Parent'] -and $_.Parent) { $parent = $_.Parent.Id }
            $started = $null
            try { $started = $_.StartTime } catch { }
            $commandLine = $null
            if ($_.PSObject.Properties['CommandLine']) { $commandLine = $_.CommandLine }
            [pscustomobject]@{
                Name            = if ($_.ProcessName -like '*.exe') { $_.ProcessName } else { "$($_.ProcessName).exe" }
                ProcessId       = $_.Id
                ParentProcessId = $parent
                ExecutablePath  = $_.Path
                CommandLine     = $commandLine
                CreationDate    = $started
            }
        })
}

# Los descendientes de un proceso en una foto como la de Get-LiveProcesses, sin la raíz. Windows reutiliza los PID: un
# huérfano viejo puede nombrar como padre un PID que hoy es de otro proceso. Por eso un hijo sólo cuenta si no arrancó
# antes que su padre, y sin hora de arranque no cuenta.
function Get-DescendantProcesses {
    param([object[]]$Processes, [int]$RootId, [datetime]$RootStarted)

    $seen = @{ $RootId = $true }
    $pending = New-Object System.Collections.Queue
    $pending.Enqueue(@{ Id = $RootId; Started = $RootStarted })
    while ($pending.Count -gt 0) {
        $parent = $pending.Dequeue()
        foreach ($process in @($Processes)) {
            if ($process.ParentProcessId -ne $parent.Id) { continue }
            if ($null -eq $process.CreationDate -or $process.CreationDate -lt $parent.Started) { continue }
            $id = [int]$process.ProcessId
            if ($seen.ContainsKey($id)) { continue }
            $seen[$id] = $true
            $pending.Enqueue(@{ Id = $id; Started = $process.CreationDate })
            $process
        }
    }
}

# Sobre qué se corrió: un reporte en verde sólo vale para ese commit.
function Get-GitStamp {
    $branch = git rev-parse --abbrev-ref HEAD
    $sha = git rev-parse --short HEAD
    if (git status --porcelain) { $tree = "con cambios sin commitear" } else { $tree = "árbol limpio" }
    return "Rama $branch · commit $sha · $tree"
}

# Qué pasos del plan pueden correr a la vez. Las unitarias y la arquitectura no tocan Docker ni puertos compartidos:
# van en paralelo. La integración (un Postgres por clase), Bootstrapper.UnitTests (su Valkey de prueba usa un contenedor)
# y cualquier proyecto que no se reconozca van de uno en uno, en el orden del plan.
function Split-TestSteps {
    param([object[]]$Steps = @())

    $parallel = @(); $serial = @()
    foreach ($step in @($Steps)) {
        $name = [IO.Path]::GetFileNameWithoutExtension($step.Project)
        if ($name -eq 'ArchitectureTests' -or ($name -like '*.UnitTests' -and $name -ne 'Bootstrapper.UnitTests')) { $parallel += $step }
        else { $serial += $step }
    }
    return [pscustomobject]@{ Parallel = $parallel; Serial = $serial }
}

# La mitad de los procesadores (cada `dotnet test` ya usa varios hilos), con tope de 6 para no agotar la RAM.
function Get-ParallelLimit {
    param([int]$ProcessorCount = [Environment]::ProcessorCount)

    return [int][math]::Max(1, [math]::Min(6, [math]::Floor($ProcessorCount / 2)))
}

# Un argumento tal como lo lee CreateProcess: entre comillas si lleva espacios, comillas o metacaracteres del shell.
function Format-NativeArgument {
    param([string]$Value)

    if ($Value -notmatch '[\s"|&<>^]' -and $Value.Length -gt 0) { return $Value }
    return '"' + ($Value -replace '(\\*)"', '$1$1\"' -replace '(\\+)$', '$1$1') + '"'
}

# Corre procesos con a lo sumo $Limit a la vez, cada uno con su log (stdout y stderr juntos). Funciona en Windows
# PowerShell 5.1: sin ForEach-Object -Parallel. Devuelve un hashtable Name -> { ExitCode, Seconds }.
function Invoke-ParallelRuns {
    param(
        [Parameter(Mandatory)][object[]]$Runs,
        [Parameter(Mandatory)][string]$FilePath,
        [int]$Limit = 1,
        [scriptblock]$OnStart
    )

    $results = @{}
    $pending = New-Object System.Collections.Queue
    foreach ($run in $Runs) { $pending.Enqueue($run) }
    $active = @()
    # Si algo lanza a mitad de camino (un Start-Process que falla, un error en el sondeo), los procesos ya lanzados por
    # esta función se detienen con lo que ellos hayan lanzado: nunca quedan `dotnet test` huérfanos. Sólo toca los suyos.
    try {
    while ($pending.Count -gt 0 -or $active.Count -gt 0) {
        while ($pending.Count -gt 0 -and $active.Count -lt [math]::Max(1, $Limit)) {
            $run = $pending.Dequeue()
            $line = ($run.Arguments | ForEach-Object { Format-NativeArgument ([string]$_) }) -join ' '
            $errPath = "$($run.LogPath).err"
            if ($OnStart) { & $OnStart $run }
            $process = Start-Process -FilePath $FilePath -ArgumentList $line -NoNewWindow -PassThru `
                -RedirectStandardOutput $run.LogPath -RedirectStandardError $errPath
            # Sin leer el Handle, ExitCode puede quedar vacío en 5.1 con -NoNewWindow.
            $null = $process.Handle
            $active += [pscustomobject]@{ Run = $run; Process = $process; Watch = [Diagnostics.Stopwatch]::StartNew(); ErrPath = $errPath }
        }
        Start-Sleep -Milliseconds 200
        $still = @()
        foreach ($item in $active) {
            if (-not $item.Process.HasExited) { $still += $item; continue }
            $item.Process.WaitForExit()
            $item.Watch.Stop()
            if ((Test-Path -LiteralPath $item.ErrPath) -and (Get-Item -LiteralPath $item.ErrPath).Length -gt 0) {
                Get-Content -LiteralPath $item.ErrPath -Raw | Add-Content -LiteralPath $item.Run.LogPath -Encoding UTF8
            }
            Remove-Item -LiteralPath $item.ErrPath -Force -ErrorAction SilentlyContinue
            $results[$item.Run.Name] = [pscustomobject]@{ ExitCode = [int]$item.Process.ExitCode; Seconds = [int][math]::Round($item.Watch.Elapsed.TotalSeconds) }
        }
        $active = $still
    }
    }
    finally {
        # Stop-ProcessTree no lanza: un fallo con uno no deja a los demás sin detener.
        foreach ($item in @($active)) { Stop-ProcessTree -Process $item.Process }
    }
    return $results
}

# El motor de contenedores de las pruebas de integración. Sin -Engine lo decide el sistema: Kiri en Windows y Docker
# (el contexto activo, Docker Desktop) en el Mac; un -Engine explícito manda en los dos (decisión del owner,
# 2026-12-08). Kiri está probado en Windows y en el Mac (2026-12-04, Kiri 0.3.0).
# - TestArguments van a `dotnet test`: `-e` le pasa DOCKER_HOST al host de pruebas sin tocar la sesión de quien corre
#   el script. En Windows, Testcontainers sólo acepta `npipe://./pipe/kiri`; con DOCKER_CONTEXT=kiri, o con la forma de
#   cuatro barras, cae a Docker Desktop sin avisar. En el Mac, Kiri expone el socket Unix `~/.kiri/run/docker.sock`
#   (`kiri doctor` lo muestra), y esa forma `unix://` la aceptan Testcontainers y el CLI por igual. En el Mac sin -e
#   las pruebas van a Docker Desktop: el contexto activo y /var/run/docker.sock apuntan allá.
# - InfoArguments van a `docker info`: el contexto `kiri` trae la forma que acepta el CLI en los dos sistemas.
function Get-ContainerEngine {
    param(
        [ValidateSet("Docker", "Kiri")][string]$Engine,
        [bool]$OnWindows = ($PSVersionTable.PSEdition -eq "Desktop" -or $IsWindows),
        [string]$KiriSocket = (Join-Path $HOME ".kiri/run/docker.sock")
    )

    if (-not $PSBoundParameters.ContainsKey("Engine")) {
        $Engine = if ($OnWindows) { "Kiri" } else { "Docker" }
    }
    if ($Engine -eq "Docker") {
        return [pscustomobject]@{
            Name          = "Docker"
            TestArguments = @()
            InfoArguments = @()
            Unavailable   = "Docker no responde. Abre Docker Desktop y espera a que el daemon esté listo."
        }
    }
    $dockerHost = if ($OnWindows) { "npipe://./pipe/kiri" } else { "unix://$KiriSocket" }
    return [pscustomobject]@{
        Name          = "Kiri"
        TestArguments = @("-e", "DOCKER_HOST=$dockerHost")
        InfoArguments = @("--context", "kiri")
        Unavailable   = "Kiri no responde. Ábrelo (o corre ``kiri start``) y revisa ``kiri doctor``."
    }
}

# Detiene un PID sólo si sigue siendo el proceso que arrancó a esa hora: entre la foto y este momento pudo terminar y el
# PID pasar a otro. La tolerancia cubre que CIM trunca la hora a microsegundos. Si ya no existe o es otro, no hace nada.
function Stop-SameProcess {
    param([int]$Id, [datetime]$Started)

    $live = Get-Process -Id $Id -ErrorAction SilentlyContinue
    if (-not $live) { return }
    try {
        # Con el handle abierto, la hora que se lee y el proceso que se detiene son el mismo.
        $null = $live.Handle
        # En PowerShell, una propiedad que no se puede leer llega como $null.
        $liveStarted = $live.StartTime
        if ($null -eq $liveStarted) {
            if (Get-Process -Id $Id -ErrorAction SilentlyContinue) {
                Write-Warning "No se detuvo el proceso ${Id}: no se pudo leer a qué hora arrancó."
            }
            return
        }
        if ([math]::Abs(($liveStarted - $Started).TotalMilliseconds) -gt 10) { return }
        $live.Kill()
    }
    catch {
        if (Get-Process -Id $Id -ErrorAction SilentlyContinue) {
            Write-Warning "No se pudo detener el proceso ${Id}: $($_.Exception.Message)"
        }
    }
}

# Detiene un proceso y todo lo que lanzó. Un lanzador (como el pwsh de `dotnet tool`) deja un hijo que sobrevive si se
# detiene sólo al padre. PowerShell 7 tiene Process.Kill($true), que ya compara las horas de arranque. Windows
# PowerShell 5.1 no: la foto de los procesos se toma antes de detener la raíz y sólo se detienen sus descendientes. En
# ese camino, un proceso creado después de la foto se escapa. Si la foto falla, se detiene igual la raíz.
# Un proceso que ya terminó no es un error; uno que sigue vivo se avisa. Nunca lanza: corre dentro de un `finally`.
# -UseSnapshot fuerza el camino de 5.1.
function Stop-ProcessTree {
    param([Parameter(Mandatory)][System.Diagnostics.Process]$Process, [switch]$UseSnapshot)

    try {
        if ($Process.HasExited) { return }
        if (-not $UseSnapshot -and [System.Diagnostics.Process].GetMethod('Kill', [type[]]@([bool]))) {
            $Process.Kill($true)
        }
        else {
            $descendants = @()
            try {
                $started = $Process.StartTime
                $snapshot = Get-LiveProcesses -OperationTimeoutSec 10
                $descendants = @(Get-DescendantProcesses -Processes $snapshot -RootId $Process.Id -RootStarted $started)
            }
            catch {
                Write-Warning "No se pudo leer qué lanzó el proceso $($Process.Id); se detiene sólo ése: $($_.Exception.Message)"
            }
            # La raíz se detiene por su propio handle: no depende de CIM ni de que el PID siga siendo suyo.
            try { $Process.Kill() }
            catch { if (-not $Process.HasExited) { Write-Warning "No se pudo detener el proceso $($Process.Id): $($_.Exception.Message)" } }
            foreach ($descendant in $descendants) {
                Stop-SameProcess -Id $descendant.ProcessId -Started $descendant.CreationDate
            }
        }
        if (-not $Process.WaitForExit(5000)) { Write-Warning "El proceso $($Process.Id) sigue vivo después de detenerlo." }
    }
    catch {
        Write-Warning "No se pudo detener todo el árbol del proceso $($Process.Id): $($_.Exception.Message)"
    }
}

# ¿Responde el motor? `docker info` con plazo: contra un motor colgado el CLI espera para siempre (en Kiri retuvo el
# turno del gate más de tres horas). La salida va a archivos temporales: no ensucia la consola ni dispara el error de
# stderr de PowerShell 5.1. Si se vence el plazo, detiene el proceso que lanzó y los que ése haya lanzado, nada más.
function Test-EngineResponds {
    param(
        [string]$FilePath = "docker",
        [Parameter(Mandatory)][string[]]$Arguments,
        [int]$TimeoutSeconds = 20
    )

    $line = ($Arguments | ForEach-Object { Format-NativeArgument $_ }) -join ' '
    $log = Join-Path ([IO.Path]::GetTempPath()) "engine-check-$([guid]::NewGuid().ToString('N'))"
    $process = $null
    try {
        $process = Start-Process -FilePath $FilePath -ArgumentList $line -NoNewWindow -PassThru `
            -RedirectStandardOutput "$log.out" -RedirectStandardError "$log.err"
        # Sin leer el Handle, ExitCode puede quedar vacío en 5.1 con -NoNewWindow.
        $null = $process.Handle
        $exited = $process.WaitForExit($TimeoutSeconds * 1000)
        return [pscustomobject]@{ Responds = ($exited -and $process.ExitCode -eq 0); TimedOut = (-not $exited) }
    }
    finally {
        if ($process) { Stop-ProcessTree -Process $process }
        Remove-Item -LiteralPath "$log.out", "$log.err" -Force -ErrorAction SilentlyContinue
    }
}

Export-ModuleMember -Function Get-TestPlan, Read-TrxResult, Test-StepPassed, Get-ThreadArguments, Get-SuiteTestArguments, Get-StepTestArguments, Get-GitStamp, Get-BlockingApiProcess, Get-LiveProcesses, Get-DescendantProcesses, Split-TestSteps, Get-ParallelLimit, Invoke-ParallelRuns, Get-ContainerEngine, Stop-SameProcess, Stop-ProcessTree, Test-EngineResponds
