# Un solo contador de comandos en Wms y un solo mirador de candados (tarjeta 900)

**Pedido literal:** «trabaja card pendiente». La tarjeta es <https://trello.com/c/drPNrA49>.

## 1. Qué y por qué

Deuda de la tarjeta 899: cinco copias privadas de `CommandCounter` en las pruebas de integración de Wms, y una consulta a `pg_locks`
en `OrphanUserCleanupTests` que se parece a `tests/Shared/AdvisoryLockQueue.cs`.

Criterios de aceptación:

- C1. Las pruebas de integración de Wms usan un solo contador de comandos, que cuenta lecturas y comandos sin resultado, sin cambiar lo
  que cada una afirma.
- C2. `AdvisoryLockQueue` sirve para los dos casos y la prueba de Identity lo usa, o queda escrito en el ayudante por qué no puede.
- C3. Las clases tocadas quedan en verde.

Prototipo: no aplica. Necesidad: ninguna. Evidencia: ninguna.

## 2. Diseño

**Contador.** `CommandCounter`, `internal sealed`, en su propio archivo del proyecto de pruebas de Wms, espacio de nombres
`Modules.Wms.IntegrationTests` (los subespacios lo ven sin `using`). Seguro entre hilos (`lock`), porque un host comparte la instancia:

- `IReadOnlyList<string> Reads`: copia de los textos de los comandos con lector (`ReaderExecutingAsync`).
- `int Count`: todos, con lector y sin resultado (`NonQueryExecutingAsync`).
- `void Clear()`: vacía los dos.

`Reads` separado de `Count` porque cuatro de las cinco pruebas afirman sobre lecturas y dos comparan conteos exactos en un host vivo: si
su lista incluyera los comandos sin resultado, cambiaría lo que afirman. Sólo `WarehouseLayoutWriteApiTests` usa `Count`.

**Candado.** `AdvisoryLockQueue` recibe una segunda entrada, `WaitBehindAsync(NpgsqlConnection holder, Task request, TimeSpan timeout)`:
espera a que alguna transacción espere un candado asesor que `holder` tiene tomado. Cruza `pg_locks` consigo mismo por la clave, con la
consulta que hoy está en `OrphanUserCleanupTests`, así que no le importa si la clave salió de `hashtext` o de `hashtextextended`. Diferencias
con `WaitAsync`, dichas en su comentario:

- Si `request` falla, relanza su error. Si termina bien sin encolarse, sigue esperando: en Identity el tick del timer puede ganar el
  reclamo, y entonces es ese el que espera.
- El límite lo da quien llama: Identity lo deriva de `PollInterval` (regla de `pruebas-y-entorno-local.md`).

El ciclo de espera (consultar, revisar la tarea, límite, pausa de 50 ms) se comparte en un método privado; `WaitAsync` conserva firma,
mensajes y límite de 30 s.

Descartado: llevar el contador a `tests/Shared` y unificar también las copias de Customers, Quotations, Tenancy y Bootstrapper (la tarjeta
sólo pide Wms); un parámetro con la función de hash en `WaitAsync` (no resuelve que la tarea pueda terminar antes).

## 3. Código a imitar

- Contador: el `CommandCounter` de `Outbound/OutboundTotalsApiTests.cs` (lista con `lock`) y el de `WarehouseLayoutWriteApiTests.cs`
  (las dos sobrecargas).
- Candado: `AdvisoryLockQueue.WaitAsync` y `CountWaitingForOurLockAsync` de `OrphanUserCleanupTests.cs`.

## 4. Reglas del repo que aplican

- `CLAUDE.md`: nunca `Set-Content` sobre `.cs`; conventional commits con `Session:`; comentarios en español, tuteo.
- `.claude/rules/pruebas-y-entorno-local.md`: el límite de una espera a un worker se deriva; un N+1 se vigila contando comandos.

## 5. Archivos

Bajo `tests/Modules/Wms/Modules.Wms.IntegrationTests/`:

- `CommandCounter.cs` (nuevo): el contador único.
- `StockProbeTests.cs`, `Outbound/OutboundTotalsApiTests.cs`, `Productivity/MyProductivityApiTests.cs`,
  `Productivity/TeamProductivityApiTests.cs`, `WarehouseLayoutWriteApiTests.cs`: sin su copia ni los `using` que sobren.

Y además:

- `tests/Shared/AdvisoryLockQueue.cs`: la segunda entrada.
- `tests/Modules/Identity/Modules.Identity.IntegrationTests/OrphanUserCleanupTests.cs`: usa la segunda entrada y pierde
  `CountWaitingForOurLockAsync`.

Nada en `src`.

## 6. Pasos

Es una refactorización de pruebas: las que ya existen son la red, y el RED es de compilación y por mutación. Las mutaciones nunca se
commitean y se deshacen con la herramienta de edición.

1. **C1.** Quita las cinco copias y apunta las pruebas a `Reads`/`Count`/`Clear`. RED: el build del proyecto falla con `CS0246` por
   `CommandCounter`. Crea `CommandCounter.cs`. GREEN: el build y estas cinco pruebas:
   `TheBatchProbeAnswersTwoHundredVariantsInOneQuery`, `TheListMixesStatesWithTheRightCountAndItsQueriesDoNotGrowWithTheOrders`,
   `TheInheritedAvailabilityIsOneQueryForEveryone`, `TheNumberOfQueriesDoesNotDependOnThePeople`,
   `GeneratingExactlyTheCapDoesNotSendACommandPerLocation`. Mutación: con el registro de lecturas apagado fallan cuatro; con el de comandos sin resultado también apagado, la quinta (usa `Count`).
2. **C2.** Cambia la espera de `AnInviteCommittedWhileTheLockIsHeldKeepsTheUser` por `WaitBehindAsync` con `PollTimeout`. RED: `CS0117`.
   Agrega la entrada. GREEN: esa prueba y, por `WaitAsync`, una consumidora: las de `ProjectsCustomerReferencesApiTests` que lo usan.
   Mutación: sin el `pg_advisory_xact_lock` de `OrphanUserCleanupWorker`, la prueba de la invitación falla.
3. **C3.** Las seis clases tocadas, completas, una vez al final.

## 7. Atajos prohibidos

- Aflojar una afirmación o un tope para que pase.
- Que `Reads` incluya los comandos sin resultado.
- Una copia nueva de la consulta o del ciclo de espera.
- Commitear una mutación.

## 8. Lo que queda al criterio del implementador

Nombres privados, cómo se comparte el ciclo de espera y la redacción de los comentarios.
