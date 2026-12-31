# 902 - Deuda de los borradores que siguen la ficha del cliente

- Tarjeta: 902 `[backend]` (https://trello.com/c/KuyzCtvm). Rama `fix/draft-customer-tax-debt-902`, desde `develop` `bce4a8d14`.
- Origen: spec 901 (`2026-12-28-draft-quotation-live-tax-901-design.md`).

Pedido, literal del owner: «trabaja card 902 921».

`Q/X` es `src/Modules/Quotations/Modules.Quotations.X`.

## 1. Qué y por qué

Los seis pendientes que dejó la 901. Criterio de la tarjeta: «Cada pendiente corregido con su prueba, o descartado con evidencia».

- **CA-1.** Un borrador creado, cambiado de cliente o guardado mientras se edita la ficha del cliente termina con los datos vigentes.
- **CA-2.** El historial no afirma que cambió el cliente cuando la ReteICA aparece porque la empresa recibió su tasa después.
- **CA-3.** Hay una prueba de la fusión de clientes contra el candado de fila del consumidor.
- **CA-4.** Un cliente con muchos borradores no pierde el reclamo del mensaje a mitad de camino.
- **CA-5.** Desaparecen las tres duplicaciones: worker, ofertas municipales y lectura de los datos tributarios.
- **CA-6.** El comentario de `EditingTheCustomerDoesNotMoveADraft` dice la verdad.

Prototipo: ninguno. Necesidad: ninguna. Evidencia: ninguna

Sin contrato HTTP, sin evento nuevo y sin migración.

## 2. Diseño

### CA-1. La carrera

Hoy: la creación lee al cliente viejo; el cliente se guarda; el consumidor lista los borradores y no ve el que aún no se confirmó; la
creación confirma con los datos viejos.

Se cierra con el candado que ya existe, `CustomerReferenceLock`:

1. **Quien escribe el borrador** toma el compartido **antes de leer al cliente** y lo sostiene hasta el commit. Puerto nuevo
   `IQuotationsUnitOfWork.HoldCustomerReferenceAsync(tenantId, customerId, ct)`, que exige transacción abierta y llama a
   `CustomerReferenceWrites.HoldAsync`. Ignora el `false` (no existe o inactivo): los errores los sigue dando la validación de hoy.
2. **El consumidor**, antes de listar, toma el exclusivo del cliente en una transacción propia y la confirma enseguida. Eso espera a todo
   el que leyó antes. Quien tome el compartido después lee al cliente ya confirmado, porque el evento sólo se ve tras ese commit.

Lo toman: `CreateQuotationHandler` (ya tiene transacción; antes de `BuildAsync`), `ExternalQuotationService` (dentro del armado de
`KeyedQuotationCommit`, antes de `BuildAsync`), `ChangeQuotationClientHandler` (abre transacción; el cliente **nuevo**, antes de
`customerLookup.FindAsync`) y `SaveQuotationHandler` (abre transacción; el cliente de la cotización, antes de `ApplyAsync`, que relee si
es agente al cambiar la empresa o el municipio). `PreviewNewQuotation` no: no guarda.

**Orden de candados.** El consumidor no tiene nada tomado cuando pide el exclusivo. La fusión y el borrado piden el exclusivo del cliente
y después las filas; los escritores, el compartido y después las filas. Nadie toma el exclusivo de cliente y el de compañía a la vez.

- Decisión tomada: candado temprano en Quotations; alternativa: un evento al crear cada borrador, descartado porque re-sincronizar
  uno recién creado devolvería la ReteICA que el asesor quitó con «Sin retención»; se deshace con: revertir el commit; fuente:
  `QuotationEditsApplication` (`ClearMunicipalWithholdings`) y `MunicipalReResolver.FollowCustomer`.
- Decisión tomada: el guardado también lo toma, aunque la tarjeta no lo nombra: es el mismo hueco (el consumidor no ve cambio, no sube
  la versión, y el guardado confirma encima); alternativa: dejarlo documentado; se deshace con: quitar la llamada; fuente: `SaveQuotation.cs`.

### CA-2. El texto

`QuotationChangeSummary.CustomerTaxDataSynced` empieza por «Se actualizó con los datos tributarios vigentes del cliente: …» en vez de
«Cambiaron los datos tributarios del cliente: …». Es cierto en los dos casos. El resultado no cambia: es la regla de la 901 §3.3.

- Decisión tomada: texto neutro; alternativa: guardar la causa de cada fila, descartada porque exige una migración para un matiz del
  historial; se deshace con: volver al texto anterior; fuente: `MunicipalReResolver.FollowCustomer`. Las entradas ya guardadas no cambian.

### CA-4. Renovar el reclamo

- `InboxClaims.RenewAsync<TInbox>(dbContext, consumer, messageId, attempt, now, lease, ct)`: `UPDATE … SET claimed_until = now + lease
  WHERE consumer, message_id, processed_at IS NULL AND attempts = attempt`. Devuelve si movió la fila: `false` es que otra réplica
  reclamó el mensaje.
- `ClaimedOutboxConsumer.RenewClaimAsync(message, ct)`: en scope propio, con la hora de ese momento y `options.ClaimLease`.
- `SyncDraftsAsync` renueva cada `DraftsPerRenewal = 10` borradores. Si perdió el reclamo, deja de recorrer y no marca el mensaje: lo termina quien lo tiene.

Tandas, descartadas: la lista trae sólo ids, cada borrador ya va en su scope y su transacción, y repetir no cambia nada.

### CA-5. Duplicación

- `Q/Infrastructure/Messaging/QuotationsOutboxWorker.cs`: clase base abstracta con el bucle (timbre `Outbox`, 10 s, red de seguridad,
  un tick fallido se registra y sigue) y `ProcessBatchAsync` abstracto. Heredan los cuatro: Wms, Support, Customer y Catalog. Conservan
  su nombre, que está en `MultiReplicaInventory`. Un solo mensaje de log; la categoría del `ILogger` dice cuál falló.
- `MunicipalReResolver`: un método privado para «las ofertas de los tipos que no están ya, por la regla del cliente» (tres copias) y
  otro para buscar la oferta de un tipo (dos copias).
- `Q/Application/CustomerTaxSnapshot.cs`: lee la fecha del documento, las retenciones del cliente y el contexto municipal de una
  cotización existente. Lo usan `CustomerTaxDataApplier` y `ChangeQuotationClientHandler`.

Los workers iguales de otros módulos quedan fuera: la tarjeta sólo nombra los de Quotations.

## 3. Código a imitar

- Candado temprano: `IWholesaleUnitOfWork.HoldCompanyReferenceAsync` y `WholesaleUnitOfWork.cs`.
- Reclamo: `InboxClaims.ScheduleRetryAsync` y sus pruebas, `GenericInboxClaimsTests` y `GenericClaimedOutboxConsumerTests`.
- Concurrencia: `ASecondReplicaWaitsForTheFirstToSaveBeforeReadingTheDraft` y `HoldSaveInterceptor`.

## 4. Reglas del repo que aplican

`CLAUDE.md` (TDD, capas, errores de base en Infrastructure), `.claude/rules/customers.md` y `companies.md` (candados),
`quotations-pos-catalog.md`, `pruebas-y-entorno-local.md`.

## 5. Archivos

- `src/BuildingBlocks/BuildingBlocks.Infrastructure/Messaging/InboxClaims.cs`, `ClaimedOutboxConsumer.cs`: la renovación.
- `Q/Application/`: `IQuotationsUnitOfWork.cs`, `CreateQuotation.cs`, `IExternalQuotationWriter.cs`, `ChangeQuotationClient.cs`,
  `SaveQuotation.cs`, `CustomerTaxDataApplier.cs`, `CustomerTaxSnapshot.cs` (nuevo), `QuotationChangeSummary.cs`.
- `Q/Domain/MunicipalReResolution.cs`.
- `Q/Infrastructure/`: `Persistence/QuotationsUnitOfWork.cs`; en `Messaging/`, `QuotationsCustomerEventsProcessor.cs`,
  `QuotationsOutboxWorker.cs` (nuevo) y los cuatro workers.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/`: `QuotationChangeSummaryTests.cs`, `CustomerTaxDataApplierTests.cs` y los
  dobles de `IQuotationsUnitOfWork` que dejen de compilar, aquí o en otros proyectos de prueba.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/`: `QuotationsCustomerEventsConsumerTests.cs`, `QuotationWithholdingsApiTests.cs`.
- `tests/Modules/Storage/Modules.Storage.IntegrationTests/`: `GenericInboxClaimsTests.cs`, `GenericClaimedOutboxConsumerTests.cs`.
- `README.md`: en «Los borradores siguen los datos tributarios del cliente», sale el caso (a) de «Tampoco siguen».
- `.claude/rules/quotations-pos-catalog.md`: una línea con el orden «candado del cliente, después leerlo».

## 6. Pasos

Bloque A (refactor con las pruebas de hoy en verde):

1. CA-5: `MunicipalReResolver`, `CustomerTaxSnapshot` y `QuotationsOutboxWorker`. Pruebas: las unitarias de Quotations y `ArchitectureTests`.
2. CA-2: primero cambian los textos esperados de las unitarias (RED), después el código.
3. CA-6: el comentario: el borrador no cambia **en esta prueba** porque su host no corre el consumidor; en producción sí lo hace.

Bloque B:

4. CA-4: pruebas en Storage: `RenewAsync` extiende el reclamo propio; no toca uno con otro número de intento ni uno terminado. En el
   consumidor: con 11 borradores, al guardar el último el reclamo ya se había renovado; y si otra réplica lo reclamó, no marca el mensaje.
5. CA-1: una prueba por escritor (crear, crear externo, cambiar de cliente, guardar con empresa nueva), con `HoldSaveInterceptor`: el
   escritor leyó al cliente y espera antes de guardar; se edita la ficha; se vacía el lote en paralelo; se suelta. El borrador
   termina con los datos nuevos y no queda nada pendiente. Cada una falla sin el candado. Si la del creador externo no se puede armar en
   este arnés, basta una unitaria que compruebe que pide el candado antes de leer al cliente.
6. CA-3: el consumidor tiene la fila y no ha guardado; la fusión espera; al soltar, el borrador termina con el cliente que queda y sus
   datos. Pasa desde el principio: no hay RED, y el reporte lo dice. Compruébala quitando el `LockAsync` un momento y devolviéndolo con Edit.
7. README y regla.

## 7. Atajos prohibidos

Un `Task.Delay` en vez de esperar el candado; tomar el candado después de leer al cliente; un candado consultivo a mano en vez de
`CustomerReferenceLock`; quitar pruebas de la 901; un evento o una migración nuevos.

## 8. Lo que queda al criterio del implementador

Nombres privados, la forma del registro que devuelve `CustomerTaxSnapshot` y el texto del log.
