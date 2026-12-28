# 835 - Un proyecto terminado no espera el anticipo

- Tarjeta: 835 `[backend]` <https://trello.com/c/TPFO3JjM>. Deuda de la 804 (<https://trello.com/c/7Oi31XCG>).
- Rama: `fix/finished-project-advance-hold-835`, desde `develop` `ed57bb8df`. Clase simple.

## 1. Qué y por qué

Pedido, literal: el owner respondió «Sí, apágalo» (2026-12-26) a «¿Apago «espera el anticipo» en los proyectos cerrados o cancelados?».

El aviso significa «ninguna historia pasa a En progreso» y en un proyecto terminado ya no se mueve ninguna. Hoy el tablero trae `advanceHold` y
la lista `waitingAdvance: true` si el anticipo obligatorio sigue sin pagar. El anticipo sin pagar se sigue viendo en «Cobros».

Evidencia: ninguna.

## 2. Diseño

- **Tablero:** `ProjectBoardComposer.ComposeAsync` no pide el anticipo con `project.IsFinished`; `advanceHold` sale `null`.
- **Lista:** `ProjectAdvanceReader.ListWaitingAsync` descarta las filas con `Project.IsFinishedStatus(row.Status)` antes de leer planes. De ahí
  salen `waitingAdvance` y el filtro: `?waitingAdvance=true` no las trae y `?waitingAdvance=false` sí.
- **No cambia `FindPendingAsync`:** también lo usa `WaiveProjectAdvanceHandler`, y quitar la exigencia es dinero, que sigue con el proyecto
  terminado (spec de la 804, §2.4). Tampoco cambian mover una historia (409 `finished` antes), «Cobros» ni un proyecto pausado.
- **Reabrir** devuelve el aviso solo: se calcula al leer y no se guarda.
- Sin ruta, campo, permiso, código de error ni migración nuevos. Cambia el valor de dos campos que ya existen.

Decisión tomada: `POST …/advance-requirement/waive` sigue respondiendo en un terminado; alternativa: 422 `advance_not_pending`; se deshace con:
mover la guarda a `FindPendingAsync`.

## 3. Código a imitar

`ProjectBoardComposer.ClosingMilestonesAsync`, que corta con `project.IsFinished` antes de consultar.

## 4. Archivos

- `src/Modules/Projects/Modules.Projects.Application/ProjectReads.cs`
- `src/Modules/Projects/Modules.Projects.Application/ProjectAdvances.cs`
- `src/Modules/Projects/Modules.Projects.Application/ProjectBoardDtos.cs` (sólo comentarios XML: `WaitingAdvance` y `ProjectAdvanceHoldDto`)
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectAdvanceHandlerTests.cs` (la tarjeta nombraba `ProjectReadsHandlerTests`; el plan con
  anticipo, los pagos y la lista ya están preparados aquí)
- `README.md` (§ del anticipo) y `.claude/rules/projects.md` (regla del anticipo)

## 5. Pasos

1. RED, en `ProjectAdvanceHandlerTests`:
   - `AFinishedProjectShowsNoHoldUntilItIsReopened`, teoría cerrado y cancelado: `AdvanceHold` nulo terminado; al reabrir, vuelve.
   - `AFinishedProjectIsNotWaitingInTheList`, teoría cerrado y cancelado: con `status=Finished`, `WaitingAdvance` es `false`;
     `waiting=true` no lo trae; `waiting=false` sí; ninguna consulta de planes, exigencias quitadas ni pagos.
   - `TheRequirementCanStillBeWaivedOnAFinishedProject`: guarda la exigencia quitada. Ya pasa hoy; protege la decisión de §2.
2. GREEN: las dos guardas de §2. Las pruebas del pausado no se tocan y siguen en verde.
3. Comentarios XML, README y regla.

## 6. Atajos prohibidos

- Comparar `Status` con `Closed` o `Cancelled` fuera del dominio: lo responde `IsFinished` o `IsFinishedStatus`.
- Apagar el aviso después de calcularlo, dejando las consultas.
- Cambiar una prueba existente para que pase.
