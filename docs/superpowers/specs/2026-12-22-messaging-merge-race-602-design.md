# Mensajería: una fusión en medio deja la conversación en el cliente que queda

Tarjeta 602: deuda de la 587 (https://trello.com/c/wcFh0j9H). Rama `fix/messaging-merge-race-602`, desde `develop` `698477194`.
Spec anterior: `docs/superpowers/specs/2026-12-21-projects-customer-reference-587-design.md`.

## 1. Qué y por qué

La fusión no borra al fusionado: lo deja con `is_active = false` y `merged_into_id`. Bajo el candado del cliente, Mensajería sólo
comprueba que la fila exista (`CustomerReferenceLock.ExistenceOnly`), así que una fusión que confirma mientras la ingesta espera deja la
conversación nueva apuntando al fusionado. No puede exigir `is_active`, porque perdería los entrantes de un cliente desactivado a mano.
La tarjeta trae además cuatro pendientes de comentarios y pruebas de la 587.

La ruta de la tarjeta (`src/Bootstrapper/MessagingCustomerReferenceLock.cs`) no existe. El archivo es
`src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessagingCustomerReferenceLock.cs`.

Criterios de aceptación (copiados de la tarjeta):

1. **CA-1.** Hay una prueba de Mensajería contra la fusión y la conversación no queda apuntando al fusionado, sin perder el mensaje entrante.
2. **CA-2.** Ningún comentario de esos archivos describe el candado como una comprobación de sólo existencia.
3. **CA-3.** La guarda del perfil tiene prueba unitaria y el montaje de las carreras de Loans no está duplicado.
4. **CA-4.** El reintento de la Tienda sin documento tiene prueba, y Soporte y Tienda tienen una prueba con la fusión real por HTTP.

Prototipo: ninguno
Necesidad: https://trello.com/c/Xz3nDjlk
Evidencia: ninguna

## 2. Diseño

Sin migraciones, rutas, permisos, códigos de error ni contratos nuevos, y sin referencias nuevas entre módulos. No hay decisión
pendiente del owner. El glosario (`docs/glosario.md`) no cambia: el candado es un mecanismo técnico.

**Decisión:** bajo el candado, Mensajería sigue `merged_into_id` y sostiene al **cliente que queda**. Un desactivado a mano, sin fusionar,
sigue valiendo.

### Hechos verificados

- `MergeCustomersHandler` toma el exclusivo del que queda, de los fusionados y de su cadena, en orden de id, y mueve
  `messaging.conversations` antes de confirmar (`CustomerMergeReferences.MoveAsync`). Lo que Mensajería escriba después no lo mueve nadie.
- `merged_into_id` apunta siempre a un no fusionado: basta un salto, salvo que otra fusión confirme entretanto.
- `messaging.messages` no guarda cliente: el mensaje cuelga de la conversación. `campaign_recipients` conserva a propósito el id del
  fusionado, y hoy un destinatario pendiente abre después de la fusión una conversación del fusionado, aun sin carrera.
- Si la conversación ya existía y la fusión la movió, hoy la entrega se reintenta (`EnsureAttachedIsHeld`). Si quedó en el fusionado por
  una carrera vieja, hoy recibe mensajes y sigue mal.
- Deshacer hasta un savepoint suelta el candado advisory de transacción tomado después de él (comprobado en `postgres:18-alpine`,
  leyendo `pg_locks`).

### El candado (`BuildingBlocks.Infrastructure`)

- `CustomerReferenceLock.NotMerged` reemplaza a `ExistenceOnly`: mismo prefijo de clave; la consulta es «existe
  `AND merged_into_id IS NULL`». Se agrega `CustomerReferenceLock.MergedInto(tenantId, customerId)`, que lee `merged_into_id`.
- `CustomerReferenceWrites.HoldSurvivorAsync(database, tenantId, customerId, ct)` devuelve `Task<Guid?>` y reemplaza a
  `HoldExistingAsync`. Devuelve el cliente que quedó sostenido: el mismo, el que queda, o `null` si no existe. En cada vuelta:
  1. crea un savepoint y toma el candado con `NotMerged.HoldAsync`;
  2. si da `true`, libera el savepoint y devuelve ese id;
  3. si da `false`, lee `MergedInto` todavía con el candado. Sin fila, o con `merged_into_id` nulo, devuelve `null`; si no, vuelve al
     savepoint (suelta el candado) y repite con el que queda.
- No lleva tope de vueltas: cada una necesita otra fusión ya confirmada.
- El savepoint conserva la regla de «un solo candado de cliente»: nunca se espera el del que queda con el del fusionado en la mano. Eso
  sería un ciclo con el borrado y la fusión, que los piden en orden de id. Cuesta dos sentencias más por escritura.
- Sin transacción abierta lanza `InvalidOperationException`, como hoy. `ReferenceLock` y `Protocol` no cambian.

### Mensajería (Infrastructure, y el puerto en Application)

`IMessagingCustomerReferenceLock.HoldAsync` y las variantes estáticas de `MessagingCustomerReferenceLock` pasan de `bool` a `Guid?`.
`HoldOrVanishAsync` devuelve `Guid`. **Quien escribe usa el id devuelto, nunca el que pidió.**

| Camino | Qué cambia |
| --- | --- |
| `InboundIngestion.ResolveHoldingCustomerAsync` (WhatsApp, Instagram y eco) | Ver abajo |
| `CoexistenceIngestion.IngestThreadAsync` | Lo mismo, con su `customerId` y el dueño de `OwnerOfAsync` |
| `ConversationOpener.OpenAsync` y `OpenByPhoneAsync` | El `INSERT` lleva el id devuelto; `HoldOrNotFoundAsync` lo devuelve |
| `ConversationRepository.LinkCustomerAsync` | Vincula y anota el id devuelto; si no es el pedido, el evento es `CustomerLinked` |
| `ChangeConversationCustomerHandler` | `ChangeCustomer` recibe el id devuelto. Responde 200, como ya hace si la fusión terminó antes |
| `CampaignDispatchStore`, reintento de un destinatario | Sólo mira si es `null`; sostiene al dueño real de la conversación |

En la ingesta, si el id devuelto no es el pedido:

- El pedido era el dueño de la conversación candidata: `MessagingCustomerReferenceLock.RepointMergedAsync` corre
  `UPDATE messaging.conversations SET customer_id = <queda> WHERE id = … AND customer_id = <fusionado>`, y la candidata sigue con el
  que queda. Va después del candado y antes de `ResolveConversationAsync`, porque la adopción de una fila vieja compara `customer_id`.
  Cero filas es normal: la fusión ya la movió. Es lo mismo que hace la fusión, y tampoco sube versión ni deja evento.
- El pedido era el resuelto afuera: el contexto pasa a `context with { CustomerId = <queda>, CustomerCreated = false }`.

`ResolveHoldingCustomerAsync` devuelve también el contexto resultante, y sus dos llamadores lo usan en el `COALESCE` y en el evento.
`EnsureAttachedIsHeld` y `CustomerVanishedException` siguen igual para el borrado y para una conversación que cambió de dueño.

`ConversationCustomerResolver` (Bootstrapper) avisa a la bandeja sólo si el vinculado es el que pidió. Pasa a avisar siempre que
`LinkCustomerAsync` devuelva un cliente: repetir el aviso ya era inocuo.

**Límite:** una conversación que ya quedó en un fusionado se corrige con su próximo mensaje. No hay un barrido de las existentes.

### Los otros pendientes

- **Comentarios (CA-2).** Dicen que bajo el candado se comprueba que el cliente exista **y siga activo**, y que el otro lado es el
  borrado o la fusión. Modelo: `ProjectsUnitOfWork.cs:21-26`.
- **Guarda del perfil (CA-3).** Pasa a `ServiceContracts.UnitTests` con puertos dobles, y la prueba con host se borra.
  `PutOnTheExistingProfileOfAnInactiveCustomerStillWorks` se queda: ejercita el candado real.
- **Loans (CA-3).** Un ayudante privado monta la carrera y recibe lo que hace quien tiene el candado.
- **Fusión por HTTP (CA-4).** `CustomerMergeRequest` (`tests/Shared`) sale del `SendMergeAsync` de Projects y lo usan Projects,
  Mensajería, Soporte y Tienda. Reemplaza el SQL que simula la fusión en Soporte y Tienda.
- **Reintento de la Tienda (CA-4).** Sin documento no se sabe el id antes de tiempo (cada envío crea un incompleto), así que esa carrera
  va en unitaria. El caso «queda incompleto» va en unitaria y también en la prueba con la fusión real.

### Alternativas descartadas

- **Camino corto: exigir «no fusionado» y dejar que la entrega se reintente.** Una conversación que ya quedó en un fusionado fallaría en
  los 8 intentos y perdería sus mensajes; y campañas, abridor y vínculo no tienen ese reintento.
- **Exigir `is_active`.** Pierde los entrantes de clientes desactivados.
- **Tomar el candado del que queda sin soltar el otro.** Abre un ciclo de espera con el borrado y la fusión.
- **Resolver al que queda antes del candado** (`IMessagingCustomerDirectory.ResolveSurvivorAsync`). Es otra conexión: deja la misma ventana.
- **Que cada llamador deshaga su transacción y reintente.** Repite el protocolo en seis sitios.
- **Repuntar después de confirmar, o con un worker.** Deja una ventana visible y suma una pieza nueva.
- **Una migración que corrija lo ya guardado.** Pisaría valores en un `Up`, y la conversación se corrige sola.

## 3. Código a imitar

| Pieza | Archivo |
| --- | --- |
| `NotMerged`, `MergedInto` | `src/BuildingBlocks/BuildingBlocks.Infrastructure/CustomerReferenceLock.cs` |
| `HoldSurvivorAsync` | `HoldAsync` en `src/BuildingBlocks/BuildingBlocks.Infrastructure/CustomerReferenceWrites.cs` |
| Savepoint: crear, liberar y volver | `src/Bootstrapper/PurchasesCatalogWriter.cs` |
| `RepointMergedAsync` | el `UPDATE messaging.conversations` de `src/Bootstrapper/CustomerMergeReferences.cs` |
| Comentarios | `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsUnitOfWork.cs` |
| Carreras de Mensajería | `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/CustomerDeletionRaceTests.cs` |
| `CustomerMergeRequest` y las colas | `SendMergeAsync` y sus usos en `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsCustomerReferencesApiTests.cs` |
| Archivo enlazado de pruebas | `tests/Shared/AdvisoryLockQueue.cs` |
| Dobles de un handler | `tests/Modules/Purchases/Modules.Purchases.UnitTests/PurchasesFakes.cs` |
| Reintento de la Tienda | `ACustomerThatVanishesBeforeTheOrderIsResolvedAgainAndTheOrderGoesOut` en `tests/Modules/Store/Modules.Store.UnitTests/SubmitOrderRequestHandlerTests.cs` |

## 4. Reglas del repo que aplican

- `.claude/rules/customers.md`: el protocolo vive una sola vez, no se cambia el prefijo de clave, `READ COMMITTED`, y en Mensajería un solo
  candado de cliente antes de cualquier fila. Un fusionado se sigue de un solo salto.
- `.claude/rules/messaging.md`: una fila que cambió antes del candado no es un borrado; las carreras se prueban con el orden forzado; todo
  entrante pasa por `IngestOnceAsync`, que escribe el aviso en su transacción.
- `.claude/rules/sql-entre-modulos.md`: `CustomerReferenceLock` lee `customers.customers` por nombre; ahora también `merged_into_id`.
- `.claude/rules/pruebas-y-entorno-local.md`: un handler con puertos dobles va en `*.UnitTests`; en Mensajería se pide el par con
  `RentAsync()`.
- `CLAUDE.md`: TDD con RED y GREEN literales, `Up` sin borrados, `docs/estado.md` sólo en `develop`, mensajes tuteando y el trailer `Session:`.

## 5. Archivos

Modificar en `src/`:

- `src/BuildingBlocks/BuildingBlocks.Infrastructure/CustomerReferenceLock.cs`: `NotMerged` y `MergedInto`; sale `ExistenceOnly`.
- `src/BuildingBlocks/BuildingBlocks.Infrastructure/CustomerReferenceWrites.cs`: `HoldSurvivorAsync`; sale `HoldExistingAsync`.
- `src/Modules/Messaging/Modules.Messaging.Application/IMessagingCustomerReferenceLock.cs`: devuelve el cliente sostenido.
- `src/Modules/Messaging/Modules.Messaging.Application/ConversationAssignment.cs`: `ChangeConversationCustomerHandler` usa el id devuelto.
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessagingCustomerReferenceLock.cs`: los tipos nuevos y `RepointMergedAsync`.
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/ConversationOpener.cs`: inserta con el id devuelto.
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/ConversationRepository.cs`: `LinkCustomerAsync` vincula el id devuelto.
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Campaigns/CampaignDispatchStore.cs`: el reintento compara con `null`.
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Webhook/InboundIngestion.cs`: repunta y sigue con el que queda.
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Webhook/CoexistenceIngestion.cs`: lo mismo para el hilo de coexistencia.
- `src/Bootstrapper/ConversationCustomerResolver.cs`: avisa también si se vinculó al que queda.
- Sólo comentarios:
  - `src/Modules/Loans/Modules.Loans.Infrastructure/Persistence/LoansUnitOfWork.cs`
  - `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsUnitOfWork.cs`
  - `src/Modules/ServiceContracts/Modules.ServiceContracts.Infrastructure/Persistence/ServiceContractsUnitOfWork.cs`
  - `src/Modules/Support/Modules.Support.Infrastructure/Persistence/SupportUnitOfWork.cs` (también el de `HoldCustomerReferenceAsync`)
  - `src/Modules/Scheduling/Modules.Scheduling.Infrastructure/Persistence/SchedulingUnitOfWork.cs` (está en inglés y sigue en inglés)
  - `src/Modules/Support/Modules.Support.Application/ISupportUnitOfWork.cs` (los dos)
  - `src/Modules/Support/Modules.Support.Application/Tickets/SupportTicketRules.cs` (sobre `EnsureCustomerAsync`)

Crear en `tests/`:

- `tests/Shared/CustomerMergeRequest.cs`: manda la vista previa y la fusión reales, y devuelve la petición en curso.
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/CustomerReferenceRaceRig.cs`: montaje común de las carreras (sale de `CustomerDeletionRaceTests`).
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/CustomerMergeRaceTests.cs`: Mensajería contra la fusión real.
- `tests/Modules/ServiceContracts/Modules.ServiceContracts.UnitTests/UpsertCustomerProfileHandlerTests.cs`: la guarda, con sus dobles.

Modificar en `tests/`:

- `tests/Directory.Build.props`: enlaza `CustomerMergeRequest.cs`.
- `tests/Shared/AdvisoryLockQueue.cs`: `WaitAsync` acepta cualquier `Task`; si es HTTP, sigue mostrando la respuesta.
- `tests/Bootstrapper/Bootstrapper.UnitTests/CustomerReferenceWritesTests.cs`: `HoldSurvivorAsync`; su réplica suma `merged_into_id uuid`.
- `tests/Bootstrapper/Bootstrapper.UnitTests/AiSchedulingTests.cs`: el aviso cuando se vincula al que queda.
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/CustomerDeletionRaceTests.cs`: usa el montaje común.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsCustomerReferencesApiTests.cs`: usa `CustomerMergeRequest`.
- `tests/Modules/Loans/Modules.Loans.IntegrationTests/CustomerReferenceLockApiTests.cs`: un solo montaje de la carrera.
- `tests/Modules/ServiceContracts/Modules.ServiceContracts.IntegrationTests/ServiceContractsProfileApiTests.cs`: sale la prueba que pasó a unitaria.
- `tests/Modules/Support/Modules.Support.IntegrationTests/SupportCustomerReferenceLockApiTests.cs`: fusión real en sus tres pruebas.
- `tests/Modules/Store/Modules.Store.IntegrationTests/PublicOrderRequestApiTests.cs`: fusión real en su prueba.
- `tests/Modules/Store/Modules.Store.UnitTests/SubmitOrderRequestHandlerTests.cs`: los dos reintentos que faltan.

Documentación:

- `.claude/rules/customers.md`: Mensajería sostiene al que queda; sale «queda pendiente la carrera».
- `.claude/rules/sql-entre-modulos.md`: `NotMerged` y `MergedInto` leen `merged_into_id` por nombre.
- `.claude/rules/messaging.md`: quien escriba `customer_id` usa el id que devuelve el candado.

## 6. Pasos

Cada paso escribe primero la prueba y la ve fallar por el motivo esperado. Un commit por paso, con el build en verde.

### Bloque A: Mensajería contra la fusión (CA-1)

1. **El candado sigue al que queda** (`CustomerReferenceWritesTests`, Postgres real).
   - `HoldingAMergedCustomerHoldsOnlyItsSurvivor`: devuelve el que queda y, en `pg_locks`, la transacción tiene su candado y no el del fusionado.
   - `HoldingAnInactiveCustomerIsRefusedUnlessMergesAreFollowed` (reemplaza a `…UnlessOnlyExistenceIsAsked`): con un desactivado sin fusionar,
     `HoldAsync` da `false` y `HoldSurvivorAsync` devuelve su mismo id; con un id inexistente, `false` y `null`.
   - `HoldingWithoutATransactionIsRefused` cubre también `HoldSurvivorAsync`.
   - RED: el método no existe. Cambio: `NotMerged`, `MergedInto` y `HoldSurvivorAsync`. `ExistenceOnly` sale en el paso 4.
2. **Entrante en vivo.** Primero, sin cambiar comportamiento: `CustomerReferenceRaceRig`, `CustomerMergeRequest` y la firma de `WaitAsync`,
   con las pruebas de borrado y de Projects en verde. Después, `CustomerMergeRaceTests`. En las carreras, el exclusivo del fusionado se toma a
   mano, la fusión real queda en cola (1), la ingesta detrás (2), y se suelta.
   - `AnInboundFromANewContactDuringTheMergeLandsOnTheSurvivor`: la fusión da 200, el mensaje está guardado, su conversación es del que
     queda, ninguna apunta al fusionado y no hay entregas pendientes. RED: la conversación queda en el fusionado.
   - `AnInboundDuringTheMergeOfItsConversationCustomerIsStoredWithoutARetry`: con conversación previa del fusionado, lo mismo y en la misma
     conversación. RED: la entrega queda pendiente.
   - `AnInboundOnAConversationLeftOnAMergedCustomerMovesItToTheSurvivor` (con BSUID y como fila vieja sin BSUID): fusión terminada y la
     conversación devuelta por SQL al fusionado. El mensaje entra y la conversación pasa al que queda. RED: sigue en el fusionado.
   - `AnInboundFromAnInactiveCustomerIsStoredInItsConversation` y las carreras con el borrado siguen en verde.
   - Cambio: `HoldOrVanishAsync`, `RepointMergedAsync` e `InboundIngestion`.
3. **Coexistencia.** `ACoexistenceEchoDuringTheMergeLandsOnTheSurvivor`: un eco a un número sin conversación queda en una del que queda, sin
   entregas pendientes. RED: queda en el fusionado. Cambio: `CoexistenceIngestion`.
4. **Los demás escritores** (`CustomerMergeRaceTests`; RED de los cuatro primeros: queda el fusionado).
   - `ChangingTheConversationCustomerToOneBeingMergedAttachesTheSurvivor`: el `PUT …/customer` da 200 y guarda al que queda.
   - `LinkingAConversationToACustomerBeingMergedLinksTheSurvivor`: `LinkCustomerAsync` devuelve y guarda al que queda.
   - `OpeningByPhoneForACustomerBeingMergedAttachesTheSurvivor`: `OpenByPhoneAsync` crea la conversación del que queda.
   - `ACampaignRecipientMergedBeforeItsTurnOpensOnTheSurvivor`: sin carrera; el destinatario conserva el id del fusionado y la conversación
     es del que queda.
   - `AConversationLinkedToTheSurvivorIsAnnounced` (`AiSchedulingTests`, que ya arma el resolvedor real con dobles): el vínculo a otro id también avisa. RED: no hay aviso.
   - Cambio: el puerto, `ConversationOpener`, `LinkCustomerAsync`, `ChangeConversationCustomerHandler`, `CampaignDispatchStore` y
     `ConversationCustomerResolver`. Salen `ExistenceOnly` y `HoldExistingAsync`.

### Bloque B: los pendientes de la 587 (CA-2, CA-3 y CA-4)

5. **Comentarios y reglas (CA-2).** Sin prueba: es texto. Se corrigen los siete archivos y las tres reglas. Comprobación: ningún comentario
   sobre el candado en esos archivos habla sólo de existencia, y `ExistenceOnly` y `HoldExistingAsync` no aparecen en `src`, `tests` ni `.claude`.
6. **Guarda del perfil (CA-3).** `UpsertCustomerProfileHandlerTests.AnInactiveCustomerWithoutProfileIsRejectedAndNothingIsSaved`: con el
   cliente inactivo y alcanzable y un encargado válido, lanza `billing.customer.inactive`, sin perfil agregado, auditoría ni guardado. RED:
   quitando la guarda localmente. Después se borra `PutForAnInactiveCustomerWithoutProfileAnswers422CustomerInactive`.
7. **Loans (CA-3).** Refactor: `CreatingALoanWaitsForTheDeletionAndThenFails` y `CreatingALoanWaitsForTheMergeAndThenFails` llaman a un mismo
   ayudante. Afirman lo mismo que hoy. RED: con `Protocol` sin `is_active` localmente, falla sólo la de la fusión.
8. **Reintento de la Tienda (CA-4)** (`SubmitOrderRequestHandlerTests`). RED de las dos: quitando el `catch` localmente.
   - `ACustomerWithoutDocumentThatVanishesIsCreatedAgainAndTheOrderGoesOut`: documento opcional y sin documento; el pedido sale con el segundo
     incompleto, sin buscar por documento.
   - `ACustomerThatVanishesAndLeavesItsDocumentTakenGoesOutOnAnIncompleteOne`: al resolver otra vez, el alta da `DocumentOwnerUnavailable`; el
     pedido sale con el incompleto.
9. **Fusión real en Soporte y Tienda (CA-4).** Las pruebas conservan nombre y afirmaciones, y suman que la fusión dio 200.
   - Soporte: `APublicFilingWhoseCustomerIsMergedMidwayIsFiledWithoutCustomer`,
     `ATicketFromAConversationWhoseCustomerIsMergedMidwayIsCreatedWithoutCustomer` y
     `AMergeMidwayOnAConversationWithoutNameAnswersRequesterRequired`. RED: con `TryHoldCustomerAsync` sin su `catch` localmente.
   - Tienda: `AnOrderWhoseCustomerIsMergedMidwayGoesOutOnAnotherCustomer` afirma además que el cliente del pedido es `Incomplete` y sin
     documento, porque el fusionado completo conserva el suyo. RED: sin el `catch` del reintento.
   - Se borran `MergeCustomerAndCommitAsync` de Soporte y el `UPDATE` de la Tienda.

El implementador corre sólo sus pruebas filtradas; el gate lo corre quien cierra la rama. Avisos esperados: el de cambio transversal
(`BuildingBlocks` y `Bootstrapper`); «no corre ninguna prueba de integración» en Quotations y Scheduling, donde sólo cambian
comentarios; y, tal vez, los de apoyo de pruebas cambiado. Ninguno de «Requiere autorización del owner».

## 7. Atajos prohibidos

- Exigir `is_active` en Mensajería, o rechazar al fusionado y confiar en los reintentos.
- Sostener a la vez el candado del fusionado y el del que queda.
- Escribir con el id pedido en vez del devuelto, en cualquiera de los caminos.
- Atrapar `CustomerVanishedException` o un deadlock para tapar un orden de candados malo.
- Repetir la consulta de `merged_into_id` o el savepoint dentro de Mensajería.
- Cambiar el prefijo de la clave del candado.
- Simular la fusión con un `UPDATE` en las pruebas de Mensajería, Soporte o Tienda, o esperar un tiempo fijo en vez de la cola.
- Copiar `SendMergeAsync` o el montaje de las carreras en otro archivo.
- Dejar la prueba con host de la guarda junto a la unitaria.
- Una migración o un script que corrija las conversaciones existentes.

## 8. Lo que queda al criterio del implementador

- Los nombres de `NotMerged`, `MergedInto`, `HoldSurvivorAsync`, `RepointMergedAsync` y `CustomerReferenceRaceRig`, si encuentra uno más claro.
- La forma en que `ResolveHoldingCustomerAsync` devuelve el contexto (tupla o record).
- La redacción de comentarios y reglas, y dónde van los dobles de ServiceContracts.
- Cómo compartir la siembra de la campaña entre las pruebas de borrado y de fusión.
- El orden dentro de cada bloque, si cada commit compila y pasa.
