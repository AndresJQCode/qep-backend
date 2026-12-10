# Pruebas: Kiri por defecto en Windows, Docker Desktop en macOS

Tarjeta: <https://trello.com/c/rqNjkOV8> — «[backend] Pruebas: Kiri por defecto en Windows, Docker Desktop en macOS».
Rama: `chore/kiri-por-defecto-windows`.

Pedido literal (decisión del owner, 2026-12-08, por chat): «cambialo a kiri en pc windows, docker desktop en el macos».
Reemplaza la del 2026-12-07 (Docker Desktop en los dos, Kiri sólo con `-Engine Kiri`). Con el defecto viejo, una ronda
bloqueó <https://trello.com/c/oYyY9O2s> pidiendo abrir Docker Desktop en el PC R9.

## 1. Qué y por qué

Los dos scripts de pruebas (`scripts/test-feature.ps1` y `scripts/run-all-tests.ps1`) eligen hoy Docker como motor de
contenedores sin mirar el sistema. El owner quiere que en el PC con Windows la integración corra en Kiri sin pedirlo, y
que el Mac siga en Docker Desktop. Además, la comprobación de que el motor responde no puede volver a colgarse: el
`CLAUDE.md` registra un `docker info` colgado en Kiri que retuvo el turno del gate más de tres horas, y con Kiri como
defecto ese camino pasa a ser el de todos los días.

Comportamiento verificado hoy en el código:

- **Defecto fijo.** `[ValidateSet("Docker", "Kiri")][string]$Engine = "Docker"` en `scripts/test-feature.ps1:24`,
  `scripts/run-all-tests.ps1:36` y `Get-ContainerEngine` (`scripts/TestSelection.psm1:351`).
- **El sistema ya se detecta, pero sólo para Kiri.** `Get-ContainerEngine` recibe
  `[bool]$OnWindows = ($PSVersionTable.PSEdition -eq "Desktop" -or $IsWindows)` (`TestSelection.psm1:352`) y lo usa sólo
  para armar `DOCKER_HOST`: `npipe://./pipe/kiri` en Windows y `unix://$KiriSocket` (por defecto
  `~/.kiri/run/docker.sock`) en el Mac (`TestSelection.psm1:364`). El valor viaja como `TestArguments = @("-e",
  "DOCKER_HOST=...")` a `dotnet test`; `docker info` va por `InfoArguments = @("--context", "kiri")`. Con Docker, los dos
  arreglos van vacíos.
- **La comprobación de disponibilidad no tiene tiempo límite.** Está duplicada en los dos scripts
  (`test-feature.ps1:76-84`, sólo si el plan trae integración o `Bootstrapper`; `run-all-tests.ps1:47-54`, salvo
  `-Kind Unit`): `docker @($containers.InfoArguments) info *> $null`, en primer plano, y si el código de salida no es 0
  lanza `$containers.Unavailable`. Si el CLI se queda esperando al motor (lo que pasó con Kiri), el script espera para
  siempre: no hay `WaitForExit` con plazo ni proceso que lo corte. Si el motor está apagado y el CLI falla rápido, el
  aviso ya es el correcto (el de Kiri cuando el motor es Kiri), y no hay caída a Docker Desktop: `docker info` va por el
  contexto `kiri` y las pruebas por `DOCKER_HOST`.

Criterios de aceptación (los requisitos de la tarjeta):

1. Sin `-Engine`: en Windows el motor es Kiri; en macOS, Docker Desktop. `-Engine Docker` o `-Engine Kiri` explícito
   sigue mandando en los dos sistemas.
2. `scripts/tests/TestSelection.Tests.ps1` tiene una prueba del defecto de cada sistema.
3. La comprobación de disponibilidad no queda colgada: si el motor no responde en un tiempo corto, el script falla con
   el aviso del motor elegido (el de Kiri, si es Kiri) y dice que no respondió a tiempo. No cae a Docker Desktop en
   silencio.
4. La corrida a mano en Windows queda documentada: `dotnet test ... -e DOCKER_HOST=npipe://./pipe/kiri` (con
   `DOCKER_CONTEXT=kiri` o con la forma `npipe:////`, Testcontainers cae a Docker Desktop sin avisar).
5. Los textos con la regla vieja quedan actualizados: `CLAUDE.md` (§ Verificación, «Motor de contenedores»),
   `.claude/flujo.md` (§ Tablero de pruebas), `README.md` («Pruebas en dos niveles», «Motor de contenedores», «Correr
   todas las pruebas…» y sus requisitos), `.claude/rules/pruebas-y-entorno-local.md`, la ayuda `.PARAMETER Engine` de los
   dos scripts y el comentario de `Get-ContainerEngine`. `docs/estado.md` y `docs/estado/registro-2026-12.md` no se
   tocan en la rama: la entrada nueva del registro la escribe el cierre en `develop`.

Lo que no cambia: el `postgres18` del developer ni el contexto docker de la terminal. Nada de esto toca contratos HTTP
ni código de producción.

Prototipo: ninguno.
Necesidad: ninguna.

## 2. Diseño

Todo vive en `scripts/`, donde ya está la pieza: `TestSelection.psm1` concentra la lógica probable y los dos scripts sólo
la llaman. No hay capas nuevas.

**Defecto por sistema, en `Get-ContainerEngine`.** El parámetro `$Engine` pierde su valor por defecto. Si no llega,
la función lo resuelve con el `$OnWindows` que ya recibe: `Kiri` en Windows, `Docker` fuera de Windows. Si llega
(`Docker` o `Kiri`), manda tal cual, como hoy. Así la regla queda en un solo sitio y se prueba con `-OnWindows $true` y
`-OnWindows $false`, igual que las pruebas actuales del socket del Mac.

**Los scripts sólo pasan `-Engine` si lo recibieron.** `test-feature.ps1` y `run-all-tests.ps1` declaran
`[ValidateSet("Docker", "Kiri")][string]$Engine` sin valor por defecto, y llaman a `Get-ContainerEngine` con `-Engine`
sólo cuando `$PSBoundParameters.ContainsKey("Engine")` (splatting de un hashtable). Es el mismo criterio con que
`run-all-tests.ps1:152` distingue un `-MaxThreads` explícito del defecto. El nombre del motor resuelto ya sale en el
reporte (`Motor: ...` en `test-feature.ps1:146`, `motor ...` en el encabezado de `run-all-tests.ps1:71`) y en
`Motor de contenedores: ...` (`test-feature.ps1:83`), así que se ve cuál eligió.

**Comprobación con plazo: función nueva `Test-EngineResponds` en `TestSelection.psm1`.** Recibe `-FilePath` (por defecto
`docker`), `-Arguments` y `-TimeoutSeconds` (por defecto 20). Lanza el proceso con `Start-Process -PassThru
-NoNewWindow`, stdout y stderr redirigidos a archivos temporales (para no ensuciar la consola ni disparar el error de
stderr de PowerShell 5.1), lee `$process.Handle`, espera con `WaitForExit(<ms>)` y, si se vence el plazo, detiene ese
proceso (`Stop-Process -Id ... -Force`; sólo el que lanzó). Los temporales se borran en un `finally`. Devuelve
`[pscustomobject]@{ Responds = <exit 0 dentro del plazo>; TimedOut = <se venció el plazo> }`. Los dos scripts
reemplazan su bloque `docker ... info *> $null` por:

```powershell
$check = Test-EngineResponds -Arguments (@($containers.InfoArguments) + "info")
if ($check.TimedOut) { throw "$($containers.Unavailable) No respondió en 20 s." }
if (-not $check.Responds) { throw $containers.Unavailable }
```

(el texto exacto del plazo, al criterio del implementador; ver § 8). Con Kiri, `InfoArguments` sigue siendo
`--context kiri`, así que un Kiri apagado o colgado da el aviso de Kiri y nunca se prueba contra Docker Desktop. La
función recibe `-FilePath` para que la prueba la ejercite con un proceso real de PowerShell que duerme o sale con un
código, el mismo recurso que ya usan las pruebas de `Invoke-ParallelRuns`; no se simula nada propio. Funciona en
Windows PowerShell 5.1 y en `pwsh` 7 del Mac, porque `Start-Process` con redirección existe en los dos.

**Textos.** Cada sitio con la regla del 2026-12-07 pasa a decir: Kiri por defecto en Windows, Docker Desktop por defecto
en el Mac, `-Engine` explícito manda, la comprobación corta a los 20 s con el aviso del motor. El `CLAUDE.md` además
documenta la corrida a mano en Windows (`dotnet test ... -e DOCKER_HOST=npipe://./pipe/kiri`), porque el implementador
corre la integración filtrada con `dotnet test` directo, y sin esa línea iría a Docker Desktop.

**Alternativas descartadas:**

- *Camino corto: cambiar sólo `"Docker"` por `"Kiri"` en los dos `param` de los scripts.* Rompe el Mac (Kiri sería el
  defecto también allá), deja la regla repartida en tres sitios, no tiene prueba por sistema y no arregla el cuelgue. No
  hay atajo aprobado en la tarjeta.
- *Calcular el defecto en cada script con su propio `$IsWindows`.* Duplica la regla en dos archivos sin prueba; la
  detección ya vive en `Get-ContainerEngine` y está probada por parámetro.
- *Agregar un valor `Auto` al `ValidateSet`.* Cambia la interfaz que el owner ya usa y aparece en la ayuda sin
  necesidad; el criterio de «explícito manda» se logra con `$PSBoundParameters`, que ya es patrón del repo.
- *Plazo con `Start-Job` o `Wait-Job -Timeout`.* Un job no detiene al `docker.exe` hijo al vencer: queda vivo. Con
  `Start-Process` el proceso es nuestro y se detiene. También descartado `--blame-hang-timeout`: es de `dotnet test`, no
  sirve para `docker info`.
- *Si Kiri no responde, probar Docker Desktop.* Es exactamente la caída silenciosa que la tarjeta prohíbe.
- *Tocar el comentario de `tests/Shared/MigratedPostgres.cs:298`* (cita `scripts/test-feature.ps1 -Engine Kiri`). Lo que
  dice sigue siendo cierto (con `-Engine Kiri` el script pone la forma de Testcontainers, y en Windows ahora también
  sin pedirlo), y editar un archivo de `tests/Shared/`, enlazado en todos los proyectos de integración, no aporta nada a
  esta tarjeta. Queda como está.

## 3. Código a imitar

| Pieza nueva o cambiada | Imitar |
| --- | --- |
| Defecto por sistema en `Get-ContainerEngine` | El uso de `$OnWindows` en la misma función, `scripts/TestSelection.psm1:352` y `:364` |
| `-Engine` sólo si se recibió, en los dos scripts | `$PSBoundParameters.ContainsKey("MaxThreads")`, `scripts/run-all-tests.ps1:152` |
| `Test-EngineResponds` (proceso con plazo, detenerlo si se vence) | `Invoke-ParallelRuns`, `scripts/TestSelection.psm1:291-339` (`Start-Process -PassThru -NoNewWindow`, `$null = $process.Handle`, `Stop-Process` en `finally` sólo de lo propio), y `scripts/run-all-tests.ps1:153-161` |
| Prueba del defecto por sistema | `scripts/tests/TestSelection.Tests.ps1:254-270` (`Get-ContainerEngine ... -OnWindows`, `Assert-Equal`) |
| Prueba de `Test-EngineResponds` con procesos reales | `scripts/tests/TestSelection.Tests.ps1:205-241` (`$shell`, `Start-Sleep`, `exit <n>`, cronómetro y conteo de procesos que quedaron vivos) |
| Exportar la función | `Export-ModuleMember`, `scripts/TestSelection.psm1:373` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: **TDD obligatorio**, RED antes que GREEN con evidencia literal de ambos.
- `CLAUDE.md` § Verificación: el implementador no corre el gate; la corrida de los propios scripts es
  `powershell -NoProfile -File scripts\tests\TestSelection.Tests.ps1` (`README.md` § Pruebas en dos niveles).
- `CLAUDE.md` § Verificación, «Motor de contenedores»: el registro del `docker info` colgado en Kiri (más de tres horas
  con el turno del gate) es el motivo del criterio 3.
- `CLAUDE.md` § Verificación: la suite completa no se lanza en el PC de desarrollo en horas de trabajo. Nada de este
  plan la corre.
- `CLAUDE.md` § Reglas duras: **`docs/estado.md` se actualiza en `develop`, al mergear**; las ramas de feature no lo
  tocan, ni su registro.
- `CLAUDE.md` § Gotchas generales: editar con la herramienta de edición, nunca con `Set-Content`/`Out-File` de
  PowerShell 5.1 (mojibake en las tildes). Vale para los `.ps1`, `.psm1` y `.md` de esta rama, todos con tildes.
- `CLAUDE.md` § Cómo se escriben los mensajes: español colombiano, tuteo, también en los avisos que imprime el script.
- Espacio de trabajo (`CLAUDE.md` de la carpeta contenedora) § Reglas duras: **nunca detener un proceso que no
  lanzaste**. `Test-EngineResponds` sólo detiene el `docker` que ella misma lanzó.
- `.claude/rules/pruebas-y-entorno-local.md:111-117`: las dos formas del named pipe (Testcontainers `npipe://./pipe/kiri`,
  CLI `npipe:////./pipe/kiri`) y la caída silenciosa a Docker Desktop con `DOCKER_CONTEXT=kiri`. Se conservan.
- `docs/estado.md` y `docs/estado/registro-2026-12.md`: no se tocan en la rama (la tarjeta lo dice y la regla de arriba
  también).

## 5. Archivos

Modificar:

- `scripts/TestSelection.psm1`: `Get-ContainerEngine` sin defecto fijo (resuelve por `$OnWindows`), su comentario
  (`:341-348`) con la regla nueva, función nueva `Test-EngineResponds` y su entrada en `Export-ModuleMember`.
- `scripts/tests/TestSelection.Tests.ps1`: pruebas del defecto por sistema y de `Test-EngineResponds`.
- `scripts/test-feature.ps1`: `param` sin defecto, splat de `-Engine` sólo si se recibió, comprobación con
  `Test-EngineResponds`, ayuda `.PARAMETER Engine`.
- `scripts/run-all-tests.ps1`: lo mismo que `test-feature.ps1`.
- `CLAUDE.md`: § Verificación, viñeta «Motor de contenedores» (líneas ~377-379).
- `.claude/flujo.md`: § Tablero de pruebas (líneas ~53-54).
- `README.md`: § Pruebas en dos niveles (ejemplo `-Engine Kiri` de ~7748, párrafo «Motor de contenedores» de
  ~7751-7759, «Docker Desktop abierto» de ~7791) y § Correr todas las pruebas (ejemplo de ~7805 y el requisito de ~7823).
  La línea ~7740 (el Mac necesita Docker Desktop) sigue valiendo.
- `.claude/rules/pruebas-y-entorno-local.md`: línea ~194 («miles de errores en segundos son Docker Desktop apagado»
  pasa a ser el motor apagado: Kiri en Windows, Docker Desktop en el Mac).

Crear: ninguno (fuera de este spec).

No se tocan: `tests/Shared/MigratedPostgres.cs` (ver § 2), `docs/estado.md`, `docs/estado/registro-2026-12.md`, los
specs y planes viejos de `docs/superpowers/` (son historia).

## 6. Pasos

Correr las pruebas de los scripts con `powershell -NoProfile -File scripts\tests\TestSelection.Tests.ps1` (desde el
worktree). Cada paso es un commit propio, conventional commit en inglés, con los trailers que pase quien lanza.

1. **Defecto por sistema (criterios 1 y 2).**
   - Prueba primero, en `TestSelection.Tests.ps1`, junto a las de `Get-ContainerEngine`:
     - `Get-ContainerEngine -OnWindows $true` sin `-Engine` → `Name` es `Kiri` y `TestArguments` es
       `-e,DOCKER_HOST=npipe://./pipe/kiri` («motor por defecto en Windows: Kiri»).
     - `Get-ContainerEngine -OnWindows $false` sin `-Engine` → `Name` es `Docker` y `TestArguments` vacío («motor por
       defecto en el Mac: Docker Desktop»).
     - `Get-ContainerEngine -Engine Docker -OnWindows $true` → `Name` es `Docker` («explícito manda en Windows»), y
       `-Engine Kiri -OnWindows $false` → `Name` es `Kiri` («explícito manda en el Mac»).
   - RED: la primera falla (hoy el defecto es `Docker`). Guardar la salida literal (`FALLA motor por defecto en
     Windows ... esperado: Kiri obtenido: Docker`).
   - Cambio: `$Engine` sin defecto en `Get-ContainerEngine`; si `-not $PSBoundParameters.ContainsKey("Engine")`, se
     resuelve con `$OnWindows`. Actualizar el comentario de `:341-348`. GREEN: `OK`.
2. **Comprobación con plazo (criterio 3).**
   - Prueba primero, con procesos reales de `$shell` como en `:205-241`:
     - Un proceso que sale con 0 → `Responds` `$true`, `TimedOut` `$false` («motor responde»).
     - Un proceso que sale con 1 → `Responds` `$false`, `TimedOut` `$false` («motor apagado: falla rápido»).
     - Un proceso con `Start-Sleep 30` y `-TimeoutSeconds 2` → `Responds` `$false`, `TimedOut` `$true`, la llamada
       vuelve en menos de 10 s y no deja procesos `powershell`/`pwsh` nuevos vivos («motor colgado: corta a tiempo y
       no deja procesos»).
   - RED: `Test-EngineResponds` no existe (error de comando no reconocido); guardar la salida literal.
   - Cambio: `Test-EngineResponds` en `TestSelection.psm1`, exportada. GREEN: `OK`.
3. **Los scripts usan el defecto y el plazo (criterios 1 y 3).**
   - Prueba: no hay arnés para los scripts enteros (correrlos lanza compilación y Docker); la lógica ya quedó probada
     en los pasos 1 y 2. Evidencia de este paso:
     - Análisis sin errores de los dos scripts:
       `[System.Management.Automation.Language.Parser]::ParseFile("<ruta>", [ref]$null, [ref]$errores)` con
       `$errores.Count` en 0.
     - `.\scripts\test-feature.ps1 -DryRun` sigue imprimiendo el plan y sale con 0.
     - En una consola del PC: `Import-Module .\scripts\TestSelection.psm1 -Force; (Get-ContainerEngine).Name` da
       `Kiri`, y `Test-EngineResponds -Arguments @("--context", "kiri", "info")` da `Responds` `True` con Kiri abierto.
       Con Kiri cerrado, si se puede, anotar lo que da (falla rápida o plazo vencido); si no se puede cerrar Kiri sin
       estorbar a otra sesión, decirlo en el reporte en vez de forzarlo.
   - Cambio: en los dos scripts, `param` sin defecto, splat de `-Engine` sólo si `$PSBoundParameters.ContainsKey(
     "Engine")`, bloque `docker ... info *> $null` reemplazado por `Test-EngineResponds` con el aviso del motor y el del
     plazo. Ayuda `.PARAMETER Engine`: «Motor de contenedores de la integración: Kiri por defecto en Windows, Docker
     Desktop por defecto en el Mac. `-Engine Docker` o `-Engine Kiri` manda en los dos.» (redacción final al criterio
     del implementador).
4. **Textos (criterios 4 y 5).**
   - Prueba: no aplica a texto; evidencia con Grep sobre el worktree, excluyendo `docs/estado*` y
     `docs/superpowers/`: ninguna coincidencia de `2026-12-07`, de «Kiri sólo» ni de «en Windows y en el Mac» referida
     al motor, y `npipe://./pipe/kiri` aparece en `CLAUDE.md` y en `README.md`.
   - Cambio:
     - `CLAUDE.md`, viñeta «Motor de contenedores»: decisión del owner, 2026-12-08 (reemplaza la del 2026-12-07); Kiri
       por defecto en Windows, Docker Desktop por defecto en el Mac, `-Engine` explícito manda; la comprobación corta a
       los 20 s con el aviso del motor (motivo: el `docker info` colgado de más de tres horas, que se conserva); corrida
       a mano en Windows con `dotnet test ... -e DOCKER_HOST=npipe://./pipe/kiri`, nunca con `DOCKER_CONTEXT=kiri` ni
       `npipe:////`.
     - `.claude/flujo.md` § Tablero de pruebas: la misma regla en una frase.
     - `README.md`: el ejemplo de ~7748 pasa a `-Engine Docker` (la integración corre en Docker Desktop en vez de
       Kiri); el párrafo «Motor de contenedores» dice el defecto por sistema, conserva lo de que no cambia el `docker`
       de la terminal ni el `postgres18`, la primera corrida en Kiri que baja imágenes, la medición de lentitud y las
       corridas a mano de Windows y del Mac, y suma el plazo de 20 s; ~7791 dice «el motor de contenedores abierto
       (Kiri en Windows, Docker Desktop en el Mac)»; el ejemplo de ~7805 pasa a `-Engine Docker`; el requisito de ~7823
       dice que el motor del sistema debe responder (Kiri en Windows, Docker Desktop en el Mac) y que `-Engine` cambia
       cuál.
     - `.claude/rules/pruebas-y-entorno-local.md:194`: «el motor de contenedores apagado (Kiri en Windows, Docker
       Desktop en el Mac)».

Cobertura: criterio 1 → pasos 1 y 3; criterio 2 → paso 1; criterio 3 → pasos 2 y 3; criterio 4 → paso 4 (`CLAUDE.md`
y `README.md`); criterio 5 → pasos 1, 3 y 4.

## 7. Atajos prohibidos

Base: `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.29.1/docs/atajos.md`. No hay atajos aprobados en
la tarjeta. En concreto:

- Cambiar sólo el literal `"Docker"` por `"Kiri"` en los `param` de los scripts, o calcular el defecto dentro de cada
  script en vez de en `Get-ContainerEngine`.
- Dejar la comprobación sin plazo, o ponerle plazo en un script y no en el otro (copiar el bloque en vez de usar la
  función compartida).
- Si Kiri no responde, intentar Docker Desktop o seguir sin motor: el script falla con el aviso de Kiri.
- Tragar el error de la comprobación (`try { } catch { }` vacío, `-ErrorAction SilentlyContinue` sobre el resultado)
  o convertir el plazo vencido en un aviso amarillo que deja seguir la corrida.
- Detener procesos `docker`, `com.docker.*` o de Kiri que la función no lanzó.
- Pruebas que simulen `Start-Process` o la propia `Test-EngineResponds`, o que afirmen el defecto comparando contra la
  misma expresión `$IsWindows` que usa el código (tautológica): el esperado es el literal `Kiri` o `Docker`.
- Escribir los archivos con `Set-Content`/`Out-File`, o tocar `docs/estado*` en la rama.

## 8. Lo que queda al criterio del implementador

- El texto exacto del aviso de plazo vencido y de la ayuda `.PARAMETER Engine`, en español colombiano con tuteo,
  siempre que nombre el motor y diga que no respondió a tiempo.
- El nombre de los archivos temporales de `Test-EngineResponds` y dónde se crean (`[IO.Path]::GetTempPath()` sirve).
- Si `-TimeoutSeconds` se expone también como parámetro de los scripts. Por defecto no: el plazo de 20 s vive en la
  función.
- Si el mensaje del plazo lleva el número de segundos tomado del parámetro o fijo, mientras coincida con el valor real.
- La redacción de los textos de § 6 paso 4, mientras digan lo mismo.
