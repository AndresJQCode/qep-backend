# Deuda de las guardas de los workers (tarjeta 716) — diseño

Tarjeta: 716 - [backend] Deuda: exclusión por lotes duplicada, grupo de datos de las lecturas de Soporte y copia pública huérfana de
comprobante (hallazgos de la 623). Rama `refactor/worker-guard-debt-716`, desde `develop` `681850b62`.

Risk: bajo. Dos bloques: una refactorización sin cambio de comportamiento y una corrección en el retiro de comprobantes. Sin contrato HTTP,
sin permisos y sin migraciones.

## 1. Qué y por qué

La 623 ([spec](2026-12-22-worker-guards-623-design.md)) dejó cuatro hallazgos menores. Uno puede dejar público el comprobante de pago de una
empresa ya eliminada; los otros son duplicación y una decisión sin escribir.

Criterios de aceptación (copiados de la tarjeta):

> - Una sola implementación del bucle de exclusión, o el motivo escrito de dejar dos.
> - Las lecturas reciben el take una sola vez.
> - Una prueba cubre el retiro sin fila y la copia pública se borra.
> - Decisión escrita sobre el aviso de eliminaciones Failed.

Se numeran CA-1 a CA-4, en ese orden.

Prototipo: ninguno
Necesidad: ninguna
Evidencia: ninguna

**Lo que dice el código frente a la tarjeta:**

| Afirmación de la tarjeta | Código |
| --- | --- |
| El bucle está dos veces | **Está tres veces** en la forma «leer, preguntar, volver a leer sin las bloqueadas»: también en `AppointmentReminderProcessor.ListDueAsync` (Scheduling). Otros dos bucles se parecen, pero trabajan la fila dentro del ciclo (§2.2) |
| `take` y `excludedTenants` viajan juntos en cinco lecturas | Cierto: `ListPendingAsync`, `ListReassignableUnclassifiedAsync`, `ListTapsAsync`, `ListCommentsAsync` y `ListPromptPendingAsync`. En las cinco llamadas a `ListRunnableAsync` el `take` va dos veces |
| `DetachEntryAsync` sale por `resource is null` sin borrar la copia | Cierto (`PaymentProofDetachProcessor.cs:557`). Ese `null` también es «el archivo es de otra empresa», y ahí la copia **no** se puede borrar (§2.4) |
| Los huérfanos privados de una eliminación `Failed` se conservan hasta reintentar | Cierto: la guarda pregunta por la solicitud en cualquier estado |

## 2. Diseño

Término del glosario: **Eliminación de empresa** (`TenantDeletion`), el borrado de un **Espacio de trabajo**. Términos nuevos del dominio:
ninguno; `TenantBatch` es técnico y no entra a `docs/glosario.md`.

### 2.1 La lectura por lote: `TenantBatchReader` y `TenantBatch`

Van en `BuildingBlocks.Application`, junto a `ITenantWorkGuard` y `PeriodicLoop`: `SupportWorkGuard` es de la capa Application y no puede
referenciar `BuildingBlocks.Infrastructure`. Es una función pura, sin EF ni inyección, como `PeriodicLoop`.

```csharp
/// Cuántas filas y de qué empresas no: lo que una lectura de varias empresas aplica antes de su LIMIT.
public sealed record TenantBatch(int Take, IReadOnlyCollection<Guid> ExcludedTenants);

public static class TenantBatchReader
{
    public static Task<IReadOnlyList<T>> ReadRunnableAsync<T>(
        int take,
        Func<TenantBatch, CancellationToken, Task<IReadOnlyList<T>>> read,
        Func<T, Guid> tenantOf,
        Func<Guid, CancellationToken, Task<bool>> canRun,
        CancellationToken cancellationToken);
}
```

- El cuerpo es el de `SupportWorkGuard.ListRunnableAsync` de hoy: pregunta una vez por empresa en cada llamada, quita las filas de las
  bloqueadas y vuelve a leer sólo si la página vino llena y apareció una bloqueada nueva. Termina porque cada vuelta excluye una más.
- `canRun` la pone quien llama, porque las reglas son distintas: Soporte mira eliminación y módulo; Storage, sólo eliminación; la Agenda,
  eliminación y dos módulos.
- Un error de `canRun` sube y corta la lectura: si no se sabe, no se escribe. Quien quiera otra cosa la decide en su `canRun`, como ya hace
  `ModulesAllowAsync` de la Agenda, que lo registra y devuelve `false`.
- Las respuestas y las excluidas duran una llamada. No es la caché que prohíbe `tenancy-y-servicios.md`: quien escribe vuelve a preguntar
  donde ya lo hace hoy.

Lo usan tres:

- **`SupportWorkGuard.ListRunnableAsync`** queda como una delegación que pone `CanRunAsync`. `read` pasa a ser
  `Func<TenantBatch, CancellationToken, Task<IReadOnlyList<T>>>`.
- **`StagingCleanupProcessor`** (Storage): `PurgeAbandonedUploadsAsync` llama al lector, y `ListAbandonedUploadsAsync(cutoff, batch, ct)`
  queda como la consulta sola.
- **`AppointmentReminderProcessor.ListDueAsync`** (Scheduling): llama al lector con `AppointmentReminderRules.BatchSize`, `QueryDueAsync` y
  `ModulesAllowAsync`. Hoy vuelve a leer también cuando la página no vino llena; con el lector filtra en memoria. Las citas que salen son las
  mismas: si la página no vino llena, no hay nada escondido detrás.

Decisión tomada: el bucle de lectura sube a `BuildingBlocks.Application` como `TenantBatchReader` y lo usan Soporte, Storage y la Agenda; alternativa: dejar una copia por módulo con el motivo escrito; se deshace con: revertir los commits de los pasos 1, 3 y 4.

Decisión tomada: se incluye la tercera copia, la de `AppointmentReminderProcessor`, que la tarjeta no nombra; alternativa: dejarla y anotarla como deuda, con CA-1 a medias; se deshace con: revertir el commit del paso 4.

Es un cambio de arquitectura (una pieza nueva compartida). No pide aprobación (`CLAUDE.md`, «Specs, planes y contratos no piden aprobación»),
pero se nombra en el comentario de cierre de la tarjeta.

### 2.2 Los dos bucles que se quedan aparte (motivo que pide CA-1)

No son la misma operación: **trabajan la fila dentro del ciclo**, no sólo la leen.

- **`LeasedClaimLoop`** (Notifications): cada vuelta es un `UPDATE` que reclama, con `now` y fin de lease recalculados, y procesa antes de
  reclamar otra vez. Leer todo primero dejaría vencer reclamos y otra réplica mandaría dos veces.
- **`AiSessionSweeper.SweepIdleAsync`** (Ai): pregunta por la eliminación justo antes de abrir la transacción de cada sesión y cierra dentro
  del ciclo. Pasarlo al lector alejaría la pregunta de la escritura y agrandaría la ventana que `tenancy-y-servicios.md` deja abierta a
  propósito en milisegundos. Compensarlo obligaría a preguntar dos veces.

Decisión tomada: `LeasedClaimLoop` y `AiSessionSweeper.SweepIdleAsync` conservan su bucle, con el motivo en `tenancy-y-servicios.md`; alternativa: un bucle genérico con efecto por fila que cubra los cinco; se deshace con: migrarlos a `TenantBatchReader` en otra tarjeta.

### 2.3 El `take` una sola vez

Las cinco lecturas cambian `int take, IReadOnlyCollection<Guid> excludedTenants` por `TenantBatch batch`:

```csharp
Task<IReadOnlyList<SupportPendingInbound>> ListPendingAsync(TenantBatch batch, CancellationToken cancellationToken);
Task<IReadOnlyList<SupportPendingInbound>> ListReassignableUnclassifiedAsync(TenantBatch batch, CancellationToken cancellationToken);
Task<IReadOnlyList<SupportSurveyTap>> ListTapsAsync(TenantBatch batch, CancellationToken cancellationToken);
Task<IReadOnlyList<SupportSurveyComment>> ListCommentsAsync(TenantBatch batch, CancellationToken cancellationToken);
Task<IReadOnlyList<SupportPendingPrompt>> ListPromptPendingAsync(TenantBatch batch, DateTimeOffset now, CancellationToken cancellationToken);
```

Quien llama escribe el `take` una vez: `guard.ListRunnableAsync(take, feed.ListPendingAsync, item => item.TenantId, cancellationToken)`. El
SQL no cambia: `batch.ExcludedTenants.ToArray()` va en `<> ALL(...)` y `batch.Take` en `LIMIT`. Los métodos públicos de
`SupportThreadFollower` y `SupportSurveyAnswers` siguen recibiendo `int take`; los workers no cambian.

`IAgentSessionRepository.ListIdleAsync` también recibe exclusión y lote, pero no usa el lector (§2.2) y no se toca.

Decisión tomada: el par viaja en el record `TenantBatch`; alternativa: que `read` reciba `(excluded, take)` sueltos, que quita la repetición pero deja el grupo de datos en las cinco firmas; se deshace con: revertir el commit del paso 2.

### 2.4 El retiro de un comprobante sin fila

**Cómo queda huérfana la copia.** El comprobante se adjunta y se suelta, y se pide la eliminación antes del siguiente tick. El movimiento
salta el mensaje (623), así que la fila nunca registra la clave pública. Quotations ya no la guarda, porque el pedido soltó el adjunto. La purga
de Storage borra la fila sin conocer la copia, y el retiro que llega después sale por `resource is null` y marca el mensaje. La única red sería
`PaymentProofOrphanCleanupProcessor`, que arranca en `DryRun`.

**La corrección**, en `PaymentProofDetachProcessor.DetachEntryAsync` (Storage, Infrastructure): sin fila, borra la copia que nombra el evento
por el mismo camino de las copias adicionales, `DeleteExtraAttachmentCopyAsync`. Ese método deja de recibir el `FileResource` y recibe
`string? registeredKey`, la única parte que usa; sin fila va `null`.

**Por qué ese camino y no `DeleteAttachmentCopyAsync` directo.** `resource is null` también ocurre cuando el archivo es de otra empresa, porque
el tenant va en la consulta. `DeleteExtraAttachmentCopyAsync` pregunta antes a todas las `IPublicObjectReferenceProbe`, que buscan la clave sin
filtrar por empresa: `FilePublicObjectReferenceProbe` retiene la de cualquier archivo y `OrderPaymentProofPublicObjectReferenceProbe` la de
cualquier comprobante. Sin sondas no borra. Por eso `AnEntryWhoseFileBelongsToAnotherTenantIsSkipped` sigue en verde sin tocarla.

- **La carrera con la purga queda cubierta.** Si la purga borra la fila entre la lectura y el guardado, el `UPDATE` no encuentra fila, el
  mensaje vuelve en el tick siguiente y entra por el camino nuevo.
- **Auditoría.** Se publica `storage.public_object.purged` con `payment_proof_detached`, como en los demás casos. `audit.entries` se conserva al
  eliminar la empresa (`TenantDeletionCoverage.Kept`), y el retiro ya está eximido de la guarda (623). Si la purga ya había borrado la copia,
  borrar una clave que no existe no falla y queda una entrada de más, sin otro efecto.

Decisión tomada: el retiro sin fila borra la copia sólo si ninguna sonda pública la referencia; alternativa: que `PaymentProofMoveProcessor` borre la copia al saltar el mensaje, que además se llevaría la de un comprobante todavía adjunto antes que su purgador; se deshace con: revertir el commit del paso 5.

### 2.5 Aviso de una eliminación `Failed` (CA-4)

**No se agrega un aviso.** Lo que ya existe alcanza:

- Al agotar los intentos, `TenantDeletionWorker.LogGaveUp` escribe un `Error` con la excepción y el id. `ErrorCountingLoggerProvider` lo cuenta
  en `qep.log.error_entries`, el instrumento hecho para la alerta; las reglas de alerta viven en el repo de plataforma.
- La consola de operador recibe `deletion.state = "Failed"` en la lista y en el detalle (`OperatorTenantDetails.DeletionOf`), y `qep-frontend`
  ya lo pinta como error. El operador reintenta con `POST …/deletion/retry`.
- Lo que se conserva mientras tanto (`HrDocumentOrphanSweep`, `StagingCleanupProcessor`) está en el bucket **privado**, y el reintento lo borra
  entero con `StorageTenantDataPurger`. No se expone nada: sólo ocupa espacio.

La decisión se escribe en `.claude/rules/tenancy-y-servicios.md`. No se verificó que la regla de alerta esté activa en el repo de plataforma:
desde acá sólo se ve la métrica.

Decisión tomada: no se crea un aviso operativo nuevo para las eliminaciones `Failed`; alternativa: una métrica con las que siguen abiertas, muestreada por `QueueSamplerWorker`; se deshace con: agregar esa lectura en una tarjeta aparte.

### 2.6 Alternativas descartadas

- **Camino corto: escribir el motivo y dejar las copias.** CA-1 lo admite, pero son la misma operación y ya van tres.
- **Poner el lector en `ITenantWorkGuard`.** No, porque el puerto lo implementa Tenancy y sólo responde preguntas; el bucle no depende de ella.
- **Ponerlo en `BuildingBlocks.Infrastructure/Workers`, junto a `TenantSweep`.** No, porque Soporte lo usa desde Application.
- **Que Storage y la Agenda usen `SupportWorkGuard`.** No, porque es de otro módulo y pregunta por el módulo `support`.
- **Camino corto: borrar la copia sin preguntar a las sondas.** No, porque borraría la de un archivo de otra empresa.
- **Que `StorageTenantDataPurger` espere a que se procesen los retiros.** No, porque ata la eliminación al ritmo de otro worker.
- **Apagar el `DryRun` del barrido de huérfanos.** No, porque es una decisión de operación y borra objetos de todas las empresas.
- **Correo a los operadores por una eliminación `Failed`.** No, porque escribe a personas reales y repite lo que la consola ya muestra.

Decisiones pendientes del owner: ninguna.

## 3. Código a imitar

| Pieza | Archivo |
| --- | --- |
| `TenantBatchReader` (cuerpo) | `src/Modules/Support/Modules.Support.Application/SupportWorkGuard.cs` (`ListRunnableAsync`) |
| `TenantBatchReader` (función estática en BuildingBlocks, con su record) | `src/BuildingBlocks/BuildingBlocks.Application/PeriodicLoop.cs` |
| `TenantBatch` en los feeds | `src/Bootstrapper/SupportThreadFeed.cs` (su SQL de hoy) |
| Retiro sin fila | `src/Modules/Storage/Modules.Storage.Infrastructure/PaymentProofs/PaymentProofDetachProcessor.cs` (rama «ya purgado») |
| `TenantBatchReaderTests` | `tests/Bootstrapper/Bootstrapper.UnitTests/Workers/TenantSweepTests.cs` y `tests/Modules/Support/Modules.Support.UnitTests/SupportWorkGuardTests.cs` |
| Prueba del retiro | `tests/Modules/Storage/Modules.Storage.IntegrationTests/PaymentProofDetachTests.cs` (`TheDetachedCopyOfAnAlreadyPurgedProofIsDeleted`) |
| Purga de la empresa en la prueba | `tests/Modules/Storage/Modules.Storage.IntegrationTests/StorageTenantDataPurgerTests.cs` (`PurgeAsync`) |
| Sin sondas | `PaymentProofDetachTests.WithoutProbesNothingIsPurgedAndTheMessageWaits` (`ActivatorUtilities`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal; los `.cs` se editan con la herramienta de edición; ejecución por bloques; el implementador no corre
  el gate; `docs/estado.md` no se toca en la rama; el commit termina con `Session:`.
- `.claude/rules/tenancy-y-servicios.md`: la guarda de eliminación pregunta por la solicitud, sin caché, y un barrido por lotes excluye antes
  del `LIMIT`; `Failed` bloquea igual que `Running`.
- `.claude/rules/storage-r2.md`: la guarda va por clase; el retiro sigue eximido.
- `.claude/rules/soporte-tickets.md` y `.claude/rules/soporte-hub-notas-encuestas.md`: los feeds excluyen antes del `LIMIT`; el lookback no se
  quita; cada elemento corre en su propio scope.
- `.claude/rules/sql-entre-modulos.md`: los feeds leen por nombre; no cambia ninguna columna.
- `.claude/rules/quotations-pos-catalog.md`: se lee por el evento de retiro; el payload no cambia.
- `.claude/rules/build-y-despliegue.md`: `MultiReplicaInventory` cita líneas y cambia en el mismo commit que su evidencia.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada por nombre y una corrida a la vez.

## 5. Archivos

**Crear**

| Archivo | Responsabilidad |
| --- | --- |
| `src/BuildingBlocks/BuildingBlocks.Application/TenantBatchReader.cs` | `TenantBatch` y la lectura que salta empresas bloqueadas |
| `tests/Bootstrapper/Bootstrapper.UnitTests/Workers/TenantBatchReaderTests.cs` | Pruebas del lector |

**Modificar, `src/`**

| Archivo | Cambio |
| --- | --- |
| `src/Modules/Support/Modules.Support.Application/SupportWorkGuard.cs` | `ListRunnableAsync` delega en el lector |
| `src/Modules/Support/Modules.Support.Application/ISupportThreadFeed.cs` | `TenantBatch` en dos lecturas |
| `src/Modules/Support/Modules.Support.Application/ISupportSurveyFeed.cs` | `TenantBatch` en dos lecturas |
| `src/Modules/Support/Modules.Support.Application/ISupportSurveyRepository.cs` | `TenantBatch` en `ListPromptPendingAsync` |
| `src/Modules/Support/Modules.Support.Application/Thread/SupportThreadFollower.cs` | Las dos llamadas, con el `take` una vez |
| `src/Modules/Support/Modules.Support.Application/Surveys/SupportSurveyAnswers.cs` | Las tres llamadas, igual |
| `src/Bootstrapper/SupportThreadFeed.cs` | Firma nueva, mismo SQL |
| `src/Bootstrapper/SupportSurveyFeed.cs` | Igual |
| `src/Modules/Support/Modules.Support.Infrastructure/Persistence/SupportSurveyRepository.cs` | Igual |
| `src/Modules/Storage/Modules.Storage.Infrastructure/ObjectStorage/StagingCleanupProcessor.cs` | Las subidas abandonadas usan el lector |
| `src/Modules/Scheduling/Modules.Scheduling.Infrastructure/Reminders/AppointmentReminderProcessor.cs` | `ListDueAsync` usa el lector |
| `src/Modules/Storage/Modules.Storage.Infrastructure/PaymentProofs/PaymentProofDetachProcessor.cs` | Sin fila, borra la copia del evento; `registeredKey`; comentario |
| `src/Modules/Storage/Modules.Storage.Infrastructure/PaymentProofs/PaymentProofMoveProcessor.cs` | Sólo el comentario de la 623: si el adjunto ya se soltó, la copia la borra el retiro |

**Modificar, `tests/`**

| Archivo | Cambio |
| --- | --- |
| `tests/Modules/Support/Modules.Support.UnitTests/SupportWorkGuardTests.cs` | Sus dos pruebas de lectura, con la firma nueva |
| `tests/Modules/Support/Modules.Support.IntegrationTests/SupportBootstrapperAdaptersTests.cs` | Firma nueva en `TheFeedsLeaveOutTheExcludedTenants` y en las demás llamadas a los feeds |
| `tests/Modules/Storage/Modules.Storage.IntegrationTests/PaymentProofDetachTests.cs` | Tres pruebas del retiro sin fila |
| `tests/Modules/Storage/Modules.Storage.IntegrationTests/PaymentProofStorageHarness.cs` | `PurgeTenantFilesAsync`, movido desde `StorageTenantDataPurgerTests` |
| `tests/Modules/Storage/Modules.Storage.IntegrationTests/StorageTenantDataPurgerTests.cs` | Usa el ayudante del harness |
| `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` | Las líneas citadas de `SupportSurveyRepository` (16-38 y 53) y `StagingCleanupProcessor` (86-92), si se corren |

**Modificar, reglas**

| Archivo | Qué se escribe |
| --- | --- |
| `.claude/rules/tenancy-y-servicios.md` | Un barrido que **lee** por lotes usa `TenantBatchReader`; por qué `LeasedClaimLoop` y `AiSessionSweeper` no; la decisión de §2.5 |
| `.claude/rules/soporte-tickets.md` | Los feeds reciben `TenantBatch` en vez de `excludedTenants` |
| `.claude/rules/storage-r2.md` | El retiro sin fila borra la copia si ninguna sonda la referencia, con su prueba |

No hay referencias de proyecto nuevas: los tres módulos ya referencian `BuildingBlocks.Application`.

## 6. Pasos

Un commit por paso. La integración corre filtrada, una a la vez:
`dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>" -e DOCKER_HOST=npipe://./pipe/kiri`. Si el RED esperado es de compilación, la
evidencia es la salida del build, sin contenedores.

### Bloque 1: el lector y el grupo de datos

1. **`TenantBatchReader`.** Pruebas primero (`TenantBatchReaderTests`, unitarias, sobre una lista de filas en memoria):
   - `AFullPageOfABlockedTenantDoesNotHideTheOthers`: `take` 2, filas `B1 B2 O3 O4 O5` y `B` bloqueada; devuelve `3, 4`.
   - `SeveralBlockedTenantsInARowAreAllSkipped`: tres empresas bloqueadas que llenan una página cada una; devuelve las de la cuarta.
   - `APageThatIsNotFullLeavesTheBlockedRowsOut`: `take` 5, filas `B1 O2`; devuelve `2`.
   - `WhenEveryTenantIsBlockedNothingIsReturned`: lista vacía, y termina.
   - `EveryReadGetsTheSameTake`: todos los `TenantBatch` que recibe `read` traen el `take` pedido.
   - `AFailingQuestionStopsTheRead`: `canRun` lanza y la excepción sube.
   - `ABlockedTenantIsAskedAgainOnTheNextCall`: bloqueada en la primera llamada y libre en la segunda, sus filas salen en la segunda.
   - `ATakeThatIsNotPositiveIsRejected`: `ArgumentOutOfRangeException` con 0.

   Cambio: la clase y el record. RED: compilación.
2. **`TenantBatch` en Soporte.** Prueba primero: `SupportWorkGuardTests` y `TheFeedsLeaveOutTheExcludedTenants` se escriben con las firmas
   nuevas (`new TenantBatch(50, excluded)`), con las mismas afirmaciones. Cambio: `ListRunnableAsync` delega; los tres puertos, sus tres
   implementaciones y las cinco llamadas. RED: compilación. GREEN: las unitarias de Soporte, `SupportBootstrapperAdaptersTests`,
   `AFullBatchOfATenantWithSupportOffDoesNotHoldBackTheOthers` y las clases `SupportThreadFollowerTests` y `SupportSurveyApiTests` una vez.
3. **Subidas abandonadas.** Refactorización: ya la amarran `ManyAbandonedUploadsOfATenantBeingDeletedDoNotHoldBackTheOthers` y
   `NothingOfATenantBeingDeletedIsPurgedAndTheOthersAre`, que no cambian. RED por mutación, ya con el lector puesto: `canRun` devuelve siempre
   `true`, las dos fallan, y se restaura. Cambio: `PurgeAbandonedUploadsAsync` y `ListAbandonedUploadsAsync`.
4. **Recordatorios de la Agenda.** Refactorización: la amarran `AppointmentsOfATenantWithoutMessagingDoNotStarveTheOthers`,
   `ATenantBeingDeletedGetsNoReminder` y `ATenantWithoutMessagingNeverReminds`, que no cambian. La misma mutación como RED. Cambio:
   `ListDueAsync`, y `QueryDueAsync` devuelve `IReadOnlyList<DueRow>`. GREEN: la clase `AppointmentReminderWorkerTests` una vez.

### Bloque 2: el retiro sin fila y las reglas

5. **Retiro sin fila.** Pruebas primero (`PaymentProofDetachTests`):
   - `TheCopyOfADetachedProofWhoseRowWasPurgedWithItsTenantIsDeleted`: un comprobante `Available` en `staging/`, su copia pública, el evento de
     adjunto y el de retiro, y la eliminación pedida (`completed: true`, para que no la tome el `TenantDeletionWorker` del host). Corre
     `RunMoveAsync` (1 procesado, sin mover), `PurgeTenantFilesAsync` (1 fila) y se comprueba que la copia **sigue** ahí. Después
     `RunDetachAsync` da 1, la copia ya no existe, el mensaje queda procesado y hay una auditoría `storage.public_object.purged` con esa clave y
     `payment_proof_detached`. RED: la copia sigue.
   - `ADetachedCopyWithoutARowThatIsStillReferencedIsKept`: con `PublicReferences.Reference(clave)` la copia se queda y el mensaje se marca. RED
     por mutación: llamar a `DeleteAttachmentCopyAsync` directo.
   - `WithoutPublicProbesTheCopyWithoutARowIsKept`: el procesador se crea con una lista vacía de `IPublicObjectReferenceProbe`; la copia se
     queda. La misma mutación.

   Cambio: `DetachEntryAsync` y la firma de `DeleteExtraAttachmentCopyAsync`, con sus tres llamadas de hoy pasando `resource.PublicStorageKey`;
   el comentario de `PaymentProofMoveProcessor`. GREEN: la clase completa, con `AnEntryWhoseFileBelongsToAnotherTenantIsSkipped` y
   `ADetachedCopyOfATenantBeingDeletedIsStillDeleted` sin tocar. La mutación también debe poner roja la de otra empresa: se guarda la salida.
6. **Reglas.** Los tres archivos de §5, en un commit `docs:`. No lleva prueba: es documentación.
7. **Cierre del implementador.** Build de `src/Api`, unitarias de Bootstrapper y de Soporte, `tests/ArchitectureTests` y
   `.\scripts\test-feature.ps1 -DryRun`.

**Cobertura.** CA-1: pasos 1 a 4 y 6. CA-2: pasos 1 y 2. CA-3: paso 5. CA-4: §2.5 y paso 6.

## 7. Atajos prohibidos

- Dejar la copia de la Agenda sin nombrarla, porque la tarjeta dice «dos».
- Meter `LeasedClaimLoop` o `AiSessionSweeper` en el lector para que «quede uno solo».
- Un parámetro opcional o una bandera en el lector para el caso de un módulo: la diferencia va en `canRun`.
- Atrapar en el lector el error de `canRun` y seguir.
- Guardar las empresas bloqueadas entre pasadas, o quitar la segunda pregunta que Soporte hace antes de escribir.
- Dejar una sobrecarga vieja con `take` y `excludedTenants`.
- Quitar la exclusión del SQL y filtrar sólo en memoria.
- Borrar la copia sin fila sin preguntar a las sondas, o cambiar `AnEntryWhoseFileBelongsToAnotherTenantIsSkipped` para que pase.
- Ponerle la guarda de eliminación al retiro.
- Probar el retiro borrando la fila con SQL en vez de correr el purgador, o comprobar sólo que el mensaje quedó procesado.
- Presentar una prueba que nació en verde como RED, sin la mutación.
- Encender el borrado de `PaymentProofOrphanCleanup`, o crear un aviso de `Failed` que este spec descartó.

## 8. Lo que queda al criterio del implementador

- La forma interna del lector, y si `TenantBatch` va en el mismo archivo o en uno propio.
- Si las validaciones de `Take` de los feeds se quedan o pasan al record, mientras un valor no positivo se siga rechazando.
- Pasar los métodos de los feeds como grupo de métodos o como lambda.
- Los nombres de los ayudantes de prueba, y la redacción de los comentarios y de las reglas, mientras digan clase, decisión, motivo y prueba.
- Juntar los pasos 3 y 4 en un commit si el diff queda mínimo.
