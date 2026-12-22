# Deuda de Proyectos: 692, 694, 697, 699 y 702

## Qué y por qué

Cinco tarjetas chicas del mismo módulo, en una sola rama, con un commit (o más) por tarjeta. Pedido literal del owner (2026-12-22): «trata de tomar
varias tarjetas que se puedan trabajar en una sesión».

- 692 <https://trello.com/c/RrleC4cz>: restos de la 682.
- 694 <https://trello.com/c/1X7nlktN>: `ProjectAdvanceReader` repite la lectura del anticipo.
- 697 <https://trello.com/c/FVFyKke7>: el orden del candado de los cobros vive en dos sitios.
- 699 <https://trello.com/c/KZvHAcOb>: `ProjectsMemberDirectory` repite el bucle de miembros con permiso.
- 702 <https://trello.com/c/2U2dzpGf>: `advanceHold` no trae la moneda.

Evidencia: ninguna

Sólo la 702 cambia un contrato, y sólo suma un campo. No hay migraciones, permisos ni códigos de error nuevos.

## Diseño

### 702: `advanceHold.currency`

- `ProjectPendingAdvance` suma `string Currency`, tomada de `ProjectsBillingPlan.Currency` (la congelada en la cotización).
- `ProjectAdvanceHoldDto` suma `string? Currency`, después de `Amount`. Es `null` en los mismos casos que `Amount`: sin
  `projects.billing.manage`. Con el permiso viaja siempre, también si `Percent` es `null`.
- El motivo se escribe en el resumen del DTO: el tablero no trae la moneda en ningún otro sitio y la pantalla no la puede suponer.
- README («El tablero») y la regla del dinero del tablero se ponen al día.

### 694: una sola lectura del anticipo pendiente

Un método privado de `ProjectAdvanceReader` recibe el tenant y un lote de `(projectId, plan)`, y devuelve los ids que esperan el anticipo:
aplica la guarda (`AdvanceRequired` y algún hito de anticipo), lee una vez las exigencias quitadas y una vez los pagos, arma los hitos pagados por
proyecto y evalúa `ProjectAdvance.IsPending`. `FindPendingAsync` lo llama con un lote de uno; `ListWaitingAsync`, con toda la lista. Sin
candidatos no hay consultas de exigencias quitadas ni de pagos, como hoy.

### 697: un solo sitio para el orden del candado

Un método privado de `ProjectChargeWriter` hace, en este orden: abrir la transacción, tomar el consecutivo, leer el cobro más reciente, decidir,
`charges.Add`, dejar la auditoría y el evento, `SaveChanges` y commit. Lo que cambia entre marcar a mano y el proceso programado entra como
argumento: cómo se lee el más reciente, cómo se decide y se crea (devuelve `null` para salir sin confirmar, o lanza) y qué se publica.
`CreateUnderLockAsync` y `ChargeDueMilestoneAsync` lo usan.

- Marcar a mano sigue buscando al autor (`caller.FindAsync`) y el reloj **antes** de abrir la transacción, y armando la respuesta después del
  commit, ya sin la transacción.
- El proceso programado sigue sin tocar `IExecutionContext` ni `ProjectsCaller`, y con **cualquier** cobro, también anulado, devuelve `false`.

### 699: el bucle de miembros, en un solo sitio

`ActiveMembersWithPermission` gana un método que recibe el predicado de los roles y devuelve las membresías. `ListAsync` (un permiso, ids) y
`ProjectsMemberDirectory.ListEligibleAsync` (`projects.work` o `projects.manage`) delegan en él. El predicado se sigue preguntando una vez por
combinación de roles. El comentario de la clase deja de nombrar la copia.

### 692: restos de la 682

1. **412 en OpenAPI.** Toda escritura de `ProjectsEndpoints` que guarda por `ProjectsUnitOfWork` declara el 412. Hoy no lo declaran
   `POST /timer/stop`, `POST /`, `POST …/milestones/{milestoneId}/charge`, `POST …/support/charge`, `POST …/milestones/{milestoneId}/void`,
   `POST …/advance-requirement/waive`, `POST /scope-templates` y `DELETE /scope-templates/{id}`. Se comprueba en el handler que cada una guarda por
   ahí. Una prueba unitaria recorre los endpoints del grupo y exige el 412 en todo lo que no sea `GET`, para que una ruta nueva no lo olvide.
2. **`IsWriteRace` se extrae** a `BuildingBlocks.Infrastructure` (`WriteRaces.IsRace`), con `DbException.SqlState` (`40P01`, `40001`), sin
   referenciar Npgsql. Son cuatro copias idénticas de una regla que no es de ningún módulo. Se borran las de Projects, Ai (también la usa
   `AgentSessionRepository`) y Automations; `CustomersWriteRaces.IsRace` se borra y sus usos internos y `CustomersUnitOfWork` llaman a la compartida.
   `CustomersWriteRaces.RunAsync` y `ToConflict` se quedan: los usa Bootstrapper y su mensaje es de Clientes. Cada módulo conserva su mensaje.
3. **Pruebas puras.** Con la función extraída, las de Projects, Ai y Automations probaban lo mismo: quedan una sola vez, en
   `tests/Bootstrapper/Bootstrapper.UnitTests/WriteRacesTests.cs`, junto a las demás de `BuildingBlocks.Infrastructure`. Por eso
   `Modules.Projects.UnitTests` no necesita la referencia a Infrastructure para ellas (se descarta esa parte del pendiente).
4. **Los dos `catch` de `ProjectsFromQuotation.cs`** comparten un método privado que relee al ganador y lanza el 409 con su id; sin ganador, el
   original sigue con `throw;` (se conserva la traza).
5. **Los `using`** de `ProjectsFromQuotationApiTests.cs`, en orden.
6. **Interbloqueo con ganador → 409.** Prueba de integración, hermana de `ADeadlockWhileCreatingIsAConflictAndNotA500`: la rival **confirma** en vez
   de deshacer. Para que no dependa del tiempo, el interceptor espera en `SaveChangesFailedAsync` a que la rival tome el candado y confirme, y sólo
   entonces deja que el handler relea. Se espera 409 `projects.project.quotation_has_project` con el `projectId` de la rival.

## Código a imitar

- `tests/Bootstrapper/Bootstrapper.UnitTests/SystemClockTests.cs` y `ReferenceLockOwnedSourcesTests.cs` para probar `BuildingBlocks.Infrastructure`.
- `tests/Modules/Wms/Modules.Wms.UnitTests/Tasks/TaskRoutesTests.cs` para recorrer los endpoints sin levantar el host.
- `src/BuildingBlocks/BuildingBlocks.Infrastructure/ReferenceLock.cs` para el estilo de una utilidad compartida.

## Archivos

- `src/BuildingBlocks/BuildingBlocks.Infrastructure/WriteRaces.cs` (nuevo).
- `src/Bootstrapper/ActiveMembersWithPermission.cs`, `ProjectsMemberDirectory.cs`.
- `src/Modules/Projects/Modules.Projects.Application/`: `ProjectAdvances.cs`, `ProjectBoardDtos.cs`, `ProjectReads.cs`, `ProjectCharges.cs`,
  `ProjectsFromQuotation.cs`.
- `src/Modules/Projects/Modules.Projects.Api/ProjectsEndpoints.cs`,
  `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsUnitOfWork.cs`.
- `src/Modules/Ai/Modules.Ai.Infrastructure/Persistence/AiUnitOfWork.cs`, `AgentSessionRepository.cs`.
- `src/Modules/Automations/Modules.Automations.Infrastructure/Persistence/AutomationsUnitOfWork.cs`.
- `src/Modules/Customers/Modules.Customers.Infrastructure/Persistence/CustomersWriteRaces.cs`, `CustomersUnitOfWork.cs`.
- `README.md`, `.claude/rules/projects.md`, y las pruebas de esos módulos y de `Bootstrapper.UnitTests`.

## Atajos prohibidos

- Leer el cobro más reciente antes de tomar el consecutivo, o unir las dos guardas de los cobros en una.
- Una consulta por fila en la lista de proyectos.
- Mandar la moneda sin `projects.billing.manage`.
- Un `Task.Delay` o un reintento para que la prueba del interbloqueo pase.
- Cambiar lo que exige una prueba existente para que el refactor pase (la forma de los dobles sí puede cambiar).

## Pasos

Un commit por paso, RED antes que GREEN donde hay comportamiento nuevo (702 y el 412 de la 692); en los refactors la evidencia son las pruebas
existentes, verdes antes y después.

1. 702. Pruebas: `ProjectAdvanceHandlerTests` y `ProjectAdvanceApiTests.TheBoardShowsTheAdvanceHold`.
2. 694. Pruebas: `ProjectAdvanceHandlerTests`, `ProjectReadsTests`, `ProjectAdvanceApiTests`.
3. 697. Pruebas: `ProjectChargesHandlerTests`, `ProjectChargesApiTests.TwoClicksAtOnceLeaveOneCharge`,
   `ProjectsMilestoneDueWorkerTests.TwoReplicasAtOnceLeaveOneChargeAndOneEvent` y `AVoidedMilestoneOrChargeIsNotMarkedAgain`.
4. 699. Pruebas: las que cubren miembros elegibles de Proyectos, el push de conversaciones, los asignables de WMS e `InAppProjectMilestoneDueTests`.
5. 692: el 412 en OpenAPI.
6. 692: `WriteRaces` y sus pruebas.
7. 692: los `catch`, los `using` y la prueba del interbloqueo con ganador.
