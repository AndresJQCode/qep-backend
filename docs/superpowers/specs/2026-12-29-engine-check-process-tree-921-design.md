# 921 - El chequeo del motor de contenedores detiene también a los hijos del proceso colgado

- Tarjeta: 921 `[backend]` (https://trello.com/c/BezSm2v0). Rama `fix/engine-check-kills-children-921`, desde `develop` `bce4a8d14`.

Pedido, literal del owner: «trabaja card 902 921».

## 1. Qué y por qué

`Test-EngineResponds` corre `docker info` con plazo. Al vencer, hace `Stop-Process` sólo sobre el proceso que lanzó. Si ése es un
lanzador (`~/.dotnet/tools/pwsh` crea un hijo `dotnet`), el hijo sigue vivo.

Reproducido en el Mac el 2026-12-29 con PowerShell 7.6.5: `FALLA motor colgado: no deja el proceso vivo`, esperado `True`, obtenido `False`.

Criterios de aceptación (de la tarjeta):

- **CA-1.** `pwsh -NoProfile -File scripts/tests/TestSelection.Tests.ps1` termina en `OK` en el Mac.
- **CA-2.** La misma prueba sigue en verde en Windows PowerShell 5.1, o el cierre dice que no se pudo probar ahí.
- **CA-3.** No se detiene ningún proceso que la función no haya lanzado.

Prototipo: ninguno. Necesidad: ninguna. Evidencia: ninguna

## 2. Diseño

Dos funciones nuevas en `scripts/TestSelection.psm1`:

- `Get-DescendantProcesses -Processes <lista> -RootId <int> -RootStarted <DateTime>`: pura. Recorre `ParentProcessId` desde la raíz y
  devuelve los descendientes, sin la raíz. Un hijo sólo cuenta si su `CreationDate` no es anterior a la de su padre: Windows
  reutiliza los PID, y un huérfano viejo puede nombrar como padre un PID que hoy es del nuestro (CA-3). Sin `CreationDate`, no cuenta.
  Tolera ciclos.
- `Stop-ProcessTree -Process <Process>`: si `Process.Kill(bool)` existe (PowerShell 7), usa `Kill($true)`, que ya compara la hora de
  arranque. Si no (5.1), toma la foto con `Get-LiveProcesses` **antes** de detener la raíz, la detiene y después detiene a los
  descendientes de `Get-DescendantProcesses`. Un proceso que ya terminó no es un error.

`Test-EngineResponds` llama a `Stop-ProcessTree` en su `finally`, donde hoy está el `Stop-Process`.

Decisión tomada: `Kill($true)` con respaldo por CIM en 5.1; alternativa: `taskkill /T /F`, descartada porque no compara la hora de
arranque y puede detener un proceso ajeno por PID reutilizado; se deshace con: revertir el commit; fuente: `scripts/TestSelection.psm1`.

## 3. Código a imitar

`Get-LiveProcesses` y `Get-BlockingApiProcess` en `scripts/TestSelection.psm1`, y sus pruebas con listas de procesos inventadas en
`scripts/tests/TestSelection.Tests.ps1`.

## 4. Reglas del repo que aplican

`CLAUDE.md`: TDD con evidencia; texto en español con tuteo; UTF-8 sin cambiar el BOM ni el salto de línea que ya tenga el archivo.

## 5. Archivos

- `scripts/TestSelection.psm1`: las dos funciones, su uso, el comentario de `Test-EngineResponds` y el `Export-ModuleMember`.
- `scripts/tests/TestSelection.Tests.ps1`: las pruebas nuevas.

## 6. Pasos

1. RED ya existente: «motor colgado: no deja el proceso vivo» (CA-1).
2. Pruebas de `Get-DescendantProcesses`: hijo y nieto entran; un proceso con otro padre no; uno que nombra a la raíz pero arrancó antes
   no; uno sin `CreationDate` no; un ciclo termina. Después, la función (CA-3).
3. Prueba de `Stop-ProcessTree` por el camino de respaldo (un `switch` interno lo fuerza): lanza un `pwsh` que duerme y otro
   independiente; el primero y su hijo mueren y el independiente sigue vivo. La prueba detiene el suyo al final (CA-3).
4. `Test-EngineResponds` usa `Stop-ProcessTree`; la prueba del paso 1 pasa a verde.

## 7. Atajos prohibidos

Cambiar la prueba para que mire el PID del lanzador; detener procesos por nombre; saltarse la prueba en el Mac; tragarse los errores
de detener sin comprobar que el proceso murió.

## 8. Lo que queda al criterio del implementador

Nombres de variables, el nombre del `switch` y el texto de las aserciones.
