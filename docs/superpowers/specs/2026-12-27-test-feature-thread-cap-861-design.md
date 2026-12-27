# 861 - `test-feature.ps1`: tope de hilos en la integración que no lo declara

- Tarjeta: <https://trello.com/c/yra3gSCS> (`Deuda:`).
- Rama: `chore/test-feature-thread-cap-861`, desde `develop` `a2c135f25`.

## 1. Qué y por qué

`test-feature.ps1` no pasa `-- xUnit.MaxParallelThreads` a los proyectos de integración que no declaran tope; `run-all-tests.ps1:152` sí
lo pasa. Sin tope, xUnit usa un hilo por procesador: el 2026-12-27 `Modules.Projects.IntegrationTests` corrió a mano con 32 hosts a la vez y
110 de 632 pruebas salieron rojas por el tope de 100 s de `HttpClient`. Las mismas pasaron con 4 hilos.

Criterios de aceptación:

- (CA-1) «`test-feature.ps1` pasa `-- xUnit.MaxParallelThreads=4` sólo a los proyectos de integración que no declaran su propio `MaxParallelThreads`, al final de los argumentos (después de `-e DOCKER_HOST=…` y de `--filter`).»
- (CA-2) «Un proyecto que declara su tope (Quotations, por ejemplo) conserva el suyo.»
- (CA-3) «Las pruebas de los scripts cubren los dos casos.»
- (CA-4) «`.claude/rules/pruebas-y-entorno-local.md` deja de decir que `test-feature.ps1` no lo pasa.»

Prototipo: no aplica.
Necesidad: ninguna.
Evidencia: ninguna

Atajos aprobados por el owner: ninguno. Términos nuevos: ninguno.

## 2. Diseño

### 2.1 Lo verificado

- **Las fuentes ya están cargadas.** `test-feature.ps1` llena `$sources` (ruta relativa con `/` → contenido) con todos los `.cs`, sin
  `bin` ni `obj`, de cada `*.IntegrationTests.csproj` con cambios en su carpeta. `Get-TestPlan` sólo crea un paso de integración si hubo
  cambios en esa misma carpeta, así que todo paso de integración tiene sus fuentes completas. No hay que leer más disco.
- **«Proyecto de integración»** es `*.IntegrationTests.csproj`, el mismo patrón del script y de `Get-TestPlan`. Son 36 proyectos: 12
  declaran su tope y 24 no. Las 12 declaraciones usan la forma que reconoce `Get-ThreadArguments`; no hay `xunit.runner.json`.
- **`Bootstrapper.UnitTests`** va en `Serial` por su contenedor, pero no es de integración: no recibe el tope, como pide CA-1. Por eso no se
  decide con `Split-TestSteps`. (`run-all-tests.ps1` sí se lo pasa, porque lo manda a todos.)
- **`--` sobrevive a `Start-Process` en Windows PowerShell 5.1.** Comprobado con `Invoke-ParallelRuns` contra un programa que imprime
  sus argumentos: llegan `-e`, `DOCKER_HOST=npipe://./pipe/kiri`, `--filter`, el filtro con `|` en un solo argumento, `--` y
  `xUnit.MaxParallelThreads=4`, en ese orden. En `pwsh` no se probó: este PC no lo tiene.
- **`--filter` va antes de `--`:** es opción de `dotnet test`, y lo que sigue a `--` va al ejecutor de pruebas.

### 2.2 Cambio

En `scripts/TestSelection.psm1`:

1. `Get-SuiteTestArguments` gana `[string]$Filter = ""`. El orden queda: `Base`, `Hang`, `Containers.TestArguments`, `--filter <Filter>` (sólo
   si no está vacío), `Threads`. Sin `-Filter`, el resultado es el de hoy y `run-all-tests.ps1` no cambia.
2. Función nueva y exportada `Get-StepTestArguments -Step -Base -TestSources -Containers`, que devuelve los argumentos de un
   paso del plan (el tope, 4, es una constante con nombre del módulo):
   - si `Step.Project` casa con `*.IntegrationTests.csproj`, toma de `TestSources` sólo lo que empieza por `<carpeta del proyecto>/` y llama
     `Get-ThreadArguments -Explicit $false`; si no casa, no hay hilos;
   - arma todo con `Get-SuiteTestArguments`, pasándole `Step.Filter`.

En `scripts/test-feature.ps1`, el bucle que llena `$runs` deja de concatenar a mano y llama a `Get-StepTestArguments` con `$step`, la base
(`test` … `--results-directory $dir`), `$sources` y `$containers`.

Cuidado de PowerShell: `Get-ThreadArguments` devuelve `@()`, que al asignarse queda en `$null`, y `@($null)` tiene un elemento.
Envuelve la llamada en `@(...)`, como `run-all-tests.ps1:152`, o se colará un argumento vacío.

Decisión tomada: una función del módulo arma los argumentos del paso completos; alternativa: calcular los hilos y el filtro sueltos en `test-feature.ps1`, sin prueba que los ejercite; se deshace con: revertir el commit.

Decisión tomada: el 4 es una constante del módulo y ni la función ni `test-feature.ps1` ganan un parámetro, porque nadie lo pasaría; alternativa: exponer `-MaxThreads` como en `run-all-tests.ps1`, que la tarjeta no pide; se deshace con: agregar el parámetro a la función y al script y pasarlo.

### 2.3 Descartado

- Declarar `CollectionBehavior` en los 24 proyectos: cambia también las corridas a mano y no es lo que pide la tarjeta.
- Usar el tope en todo lo que va en `Serial`: incluiría `Bootstrapper.UnitTests`, contra CA-1.
- Una función nueva que repita el orden de los argumentos: `Get-SuiteTestArguments` ya lo tiene y lo prueba.

## 3. Código a imitar

- `scripts/run-all-tests.ps1:149-156`: cómo se encadenan `Get-ThreadArguments` y `Get-SuiteTestArguments`.
- `scripts/TestSelection.psm1`, `Get-ClassMap`: cómo se filtran las fuentes por `"$ProjectDir/"`.
- `scripts/tests/TestSelection.Tests.ps1`: `$declared`, `$plain` y `Threads` (108-116), `Step` (desde 188) y los casos
  «suite con hilos…» (303-314), con `Assert-Equal` y los argumentos unidos por comas.

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal de RED y GREEN; el implementador no corre el gate; commits convencionales con la línea `Session:`.
- `CLAUDE.md`, «Edita los `.cs` con la herramienta de edición»: aplica igual aquí. Los `.ps1` y `.psm1` tienen **BOM y CRLF, y se
  conservan**: sin BOM, Windows PowerShell 5.1 lee mal las tildes.
- Los scripts corren en Windows PowerShell 5.1 y en `pwsh` 7: nada de `??`, ternarios, `&&` ni `ForEach-Object -Parallel`.
- `.claude/rules/pruebas-y-entorno-local.md` y el comentario de `Get-SuiteTestArguments`: `-e DOCKER_HOST=…` va antes de `--`; después se
  ignora y Testcontainers cae a Docker Desktop sin avisar.
- `docs/estado.md` no se toca en la rama.

## 5. Archivos

| Archivo | Cambio |
| --- | --- |
| `scripts/TestSelection.psm1` | `-Filter` en `Get-SuiteTestArguments`; `Get-StepTestArguments`, con su comentario y en `Export-ModuleMember` |
| `scripts/test-feature.ps1` | El bucle de `$runs` usa `Get-StepTestArguments` |
| `scripts/tests/TestSelection.Tests.ps1` | El arreglo del paso 0 y los casos de los pasos 1 y 2 |
| `.claude/rules/pruebas-y-entorno-local.md` | Viñeta de la línea 230: lo pasan los dos scripts |
| `README.md` | «Pruebas en dos niveles»: una frase sobre el tope de la integración en el nivel rápido |

## 6. Pasos

Las pruebas de los scripts se corren así, desde la raíz del worktree (tardan ~50 s, sin contenedores):

```powershell
powershell -NoProfile -File scripts\tests\TestSelection.Tests.ps1
```

Verde es `OK` y salida 0. **No la corras antes de terminar el paso 0:** hoy detiene procesos ajenos.

0. **La prueba «falla a mitad: no deja procesos vivos» sólo mira y detiene su propio proceso.** Hoy toma cualquier `powershell` o `pwsh`
   nuevo de la máquina, falla por él y lo mata con `Stop-Process -Force`: puede ser la terminal del developer o la de otra sesión. El
   2026-12-27 salió roja así dos veces, sin cambios. Cambio, sólo en ese bloque: el `-Command` del proceso «lento» lleva una marca única de la
   corrida (el nombre de la carpeta `$tmp`, en un comentario); después del `catch`, la prueba busca con `Get-LiveProcesses` los procesos que
   cumplan **las dos** condiciones: `ParentProcessId -eq $PID` y `CommandLine` (puede venir nula) que contenga la marca, comparada literal con
   `Contains`. Las dos hacen falta: Windows recicla los PID y sólo con el padre se podría señalar un proceso ajeno. Afirma que no queda ninguno
   y, si queda, detiene **sólo** esos. No depende de que el hijo haya terminado de arrancar. Se quitan `$before` y la búsqueda por nombre. Vale
   en 5.1 y en `pwsh`.
   RED: sin correr la versión vieja completa. Comprueba en un script aparte del scratchpad, con esa búsqueda, que detecta un hijo propio vivo
   con la marca y que no señala otro `powershell` hijo sin ella.
1. **El filtro va entre el motor y los hilos.** Prueba primero, junto a los casos «suite…»: con `-Filter "FullyQualifiedName~.A."`, Kiri e hilos,
   `Get-SuiteTestArguments` da `test,p.csproj,--no-build,-e,DOCKER_HOST=npipe://./pipe/kiri,--filter,FullyQualifiedName~.A.,--,xUnit.MaxParallelThreads=4`.
   RED: el parámetro `Filter` no existe. Cambio: §2.2, punto 1. Los cuatro casos «suite…» de hoy siguen verdes sin tocarlos.
2. **El tope de cada paso (CA-1, CA-2, CA-3).** Pruebas primero, con `Get-StepTestArguments`, Kiri y valores esperados literales:
   - integración sin declaración: termina en `-e,DOCKER_HOST=npipe://./pipe/kiri,--filter,FullyQualifiedName~.A.,--,xUnit.MaxParallelThreads=4`;
   - integración que declara su tope: termina en el filtro, sin `--`;
   - la declaración está en las fuentes de **otro** proyecto: el paso sí recibe el tope;
   - unitarias, `ArchitectureTests` y `Bootstrapper.UnitTests`: ni `--`, ni `--filter`, ni argumentos vacíos.

   RED: la función no existe. Cambio: §2.2, punto 2, y su línea en `Export-ModuleMember`.
3. **`test-feature.ps1` la usa.** La prueba es la del paso 2, que ya fija la lista completa. Cambio: el bucle de `$runs`. Comprueba con
   `powershell -NoProfile -File scripts\test-feature.ps1 -DryRun` que el script carga y muestra el plan (no llega al bucle de `$runs`).
   Vuelve a correr las pruebas de los scripts.
4. **Documentos (CA-4).** Sin prueba: es texto. En la regla, la frase pasa a «como lo pasan `run-all-tests.ps1` y `test-feature.ps1`»; el resto
   de la viñeta se queda, porque sigue valiendo para la corrida a mano. En el README, la frase nueva dice que la integración que no declara
   tope corre con 4 hilos y la que lo declara, con el suyo.

Lo que ninguna prueba cubre: el cableado del bucle en una corrida real. Esta rama no toca integración, así que su gate tampoco pasa por ahí.
Quien cierre la rama lo dice en «No probado», o lo comprueba en la siguiente rama que traiga una clase de integración.

## 7. Atajos prohibidos

- Pegar `-- xUnit.MaxParallelThreads=4` a mano en `test-feature.ps1` o repetir allí la expresión que detecta la declaración.
- Pasar el tope a todos los pasos: pisa el 16 de Quotations y compañía.
- Poner `--` antes de `-e` o de `--filter`.
- Calcular el valor esperado de una prueba con las mismas funciones que se prueban: va literal.
- Cambiar los casos existentes (salvo el arreglo del paso 0), o quitar la prueba «falla a mitad», para llegar a verde.
- Buscar procesos por nombre, o detener uno que la prueba no lanzó.

## 8. Lo que queda al criterio del implementador

- Los nombres de los casos y si agrega un ayudante corto en el archivo de pruebas.
- La redacción de los comentarios y de la frase del README.
- Si va en uno o dos commits (código con pruebas, y documentos).
