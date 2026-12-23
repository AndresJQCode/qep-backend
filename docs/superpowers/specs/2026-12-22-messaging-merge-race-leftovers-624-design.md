# Restos de la carrera de Mensajería con la fusión: un solo ayudante, cadena acotada y carreras en vivo

- **Tarjeta:** 624 `[backend]`. Viene de <https://trello.com/c/UMV7gTgs> (602, merge `98b63c852`).
- **Rama:** `chore/messaging-merge-race-leftovers-624`, desde `develop` `3b53c3ddb`.
- **Contrato HTTP:** no cambia. **Migración:** ninguna. **Variables de entorno:** ninguna.
- **Spec anterior:** `docs/superpowers/specs/2026-12-22-messaging-merge-race-602-design.md`.

## 1. Qué y por qué

Copia literal de la tarjeta:

> Deuda: restos de la carrera de Mensajería con la fusión (602). Viene de https://trello.com/c/UMV7gTgs (ya mergeada: merge 98b63c852). Necesidad: https://trello.com/c/Xz3nDjlk.
> Pendientes:
> - Olor «posible código duplicado»: el bloque «sostener, comparar con el que queda, repuntar la conversación o cambiar el cliente resuelto» está casi igual en InboundIngestion.ResolveHoldingCustomerAsync y en CoexistenceIngestion.IngestThreadAsync; podría vivir en un ayudante de MessagingCustomerReferenceLock. No se hizo porque son pocas líneas y cada sitio actualiza un estado distinto.
> - CustomerReferenceWrites.HoldSurvivorAsync sigue la cadena merged_into_id con un while (true) sin tope y sin prueba del caso de varios saltos (el que queda se fusiona mientras se espera). No hay forma conocida de formar un ciclo con datos escritos por la aplicación, pero el caso no está probado ni acotado.
> - La prueba de coexistencia sobre una conversación del fusionado y la de campaña UTILITY usan una fila vieja devuelta por SQL, no una carrera en vivo (como la prueba existente de entrante).
> - CampaignDispatchStore no tiene prueba de carrera propia; su ruta queda cubierta por la prueba del abridor y por el descarte como inactive de plantillas MARKETING.

Criterios de aceptación:

1. **CA-1.** Los dos bloques duplicados usan un solo ayudante, o queda escrito por qué no.
2. **CA-2.** La cadena de saltos tiene tope o una prueba con dos fusiones encadenadas.
3. **CA-3.** Las pruebas de coexistencia y UTILITY ejercen la fusión en vivo, o queda escrito como riesgo aceptado.

Decisiones pendientes del owner: ninguna. Atajos aprobados: ninguno. Términos nuevos: ninguno.

Prototipo: ninguno
Necesidad: https://trello.com/c/Xz3nDjlk
Evidencia: ninguna

Los tres criterios se cumplen por el camino completo: ayudante único, corte de ciclo **y** prueba de dos fusiones, y carreras en vivo.

## 2. Diseño

Sin migraciones, rutas, permisos, códigos de error ni contratos nuevos, y sin referencias nuevas entre módulos. El único
comportamiento nuevo es el corte de un ciclo, que la aplicación no puede formar.

### Pieza 1. El ayudante del webhook (CA-1)

En `MessagingCustomerReferenceLock` (`Modules.Messaging.Infrastructure/Persistence`), una variante estática más:

```csharp
internal static async Task<HeldThreadCustomer> HoldForThreadAsync(
    MessagingDbContext dbContext, Guid tenantId, Guid? conversationId, Guid? owner, Guid? resolved, CancellationToken cancellationToken)

/// Owner: el cliente que la conversación ya tenía. Resolved: el resuelto afuera. Los dos, ya cambiados por el que queda.
internal readonly record struct HeldThreadCustomer(Guid? Owner, Guid? Resolved)
{
    public Guid? Held => Owner ?? Resolved;
}
```

Hace, en este orden, lo que hoy hacen los dos bloques:

1. El cliente a sostener es `owner ?? resolved`. Si no hay ninguno, no toma candado y devuelve los dos en `null`.
2. `HoldOrVanishAsync`. Si devuelve el mismo id, devuelve `owner` y `resolved` como entraron.
3. Si devuelve otro (lo fusionaron) y había `owner`: `RepointMergedAsync` sobre `conversationId` y devuelve `(survivor, resolved)`.
4. Si devuelve otro y no había `owner`: devuelve `(null, survivor)`.

Un `owner` sin `conversationId` es un error de quien llama: `ArgumentException`. Los tres `Guid?` seguidos se pasan con nombre.

Cada llamador conserva sólo lo suyo, que es lo que de verdad es distinto:

| Llamador | Qué pasa | Qué hace con el resultado |
| --- | --- | --- |
| `InboundIngestion.ResolveHoldingCustomerAsync` | `candidate?.Id`, `candidate?.CustomerId`, `context.CustomerId` | `candidate with { CustomerId = Owner }` si hay candidata; si `Resolved` cambió, `context with { CustomerId = Resolved, CustomerCreated = false }` |
| `CoexistenceIngestion.IngestThreadAsync` | `existing`, `owner` (de `OwnerOfAsync`), `customerId` | `customerId = Resolved` |

Los dos le pasan `Held` a `EnsureAttachedIsHeld`, que no cambia. `HoldOrVanishAsync` y `RepointMergedAsync` sólo los usan esos dos
bloques, así que pasan a `private`: el protocolo del webhook tiene una sola entrada. La búsqueda de la conversación y la creación
siguen en cada ingesta.

El reparo de la 602 («cada sitio actualiza un estado distinto») se resuelve porque el ayudante devuelve valores y no toca el estado de nadie.

### Pieza 2. La cadena de fusiones (CA-2)

`CustomerReferenceWrites.HoldSurvivorAsync` guarda los ids por los que ya pasó. Si `merged_into_id` lleva a uno repetido, lanza
`InvalidOperationException` (mensaje en inglés, con el id) en vez de seguir. Lo demás no cambia.

- **Por qué repetido y no un número máximo.** Cada salto legítimo necesita otra fusión confirmada mientras se espera, y un fusionado no
  vuelve a quedar libre: ningún código de `src` pone `merged_into_id` en `NULL` y `CustomerMergePlan.Create` rechaza a un fusionado
  (`customers.merge.already_merged`). Volver a un id ya visto es siempre un ciclo; un número fijo cortaría una cadena válida o sería arbitrario.
- **Por qué acotar algo que la aplicación no forma.** Con datos dañados a mano, hoy la vuelta no termina: el worker del webhook queda
  pegado con una conexión y una transacción abiertas. Con el corte, la entrega falla como cualquier otra excepción
  (`WebhookDeliveryWorker`, `MaxAttempts`) y queda con su error.
- **No es `CustomerVanishedException` ni `null`.** Las dos significan «el cliente ya no existe», y taparían datos dañados.

La cadena real de dos saltos sí ocurre, sin dejar nunca dos niveles guardados: quien escribe lee que B se fusionó en A, suelta a B y espera
a A; mientras tanto A se fusiona en C. Al despertar lee que A está en C y sostiene a C.

### Pieza 3. Las carreras en vivo (CA-3)

La costura ya existe: `CustomerMergeRaceTests.RaceAsync` toma a mano el exclusivo del fusionado, pone en cola la fusión real por HTTP
(`CustomerMergeRequest`), pone detrás la escritura, lo confirma en `pg_locks` (`AdvisoryLockQueue`) y suelta. Se agregan cuatro carreras:

- **Coexistencia sobre una conversación del fusionado.** El dueño se lee antes del candado (el fusionado) y la fusión mueve la conversación
  mientras el eco espera. Hoy sólo está en vivo el eco a un número sin conversación.
- **Campaña UTILITY.** El despacho ya reclamó al destinatario y espera el candado dentro del abridor cuando la fusión confirma.
- **Reintento de un destinatario** (`CampaignDispatchStore.PrepareAsync` con `MessageId` y `ConversationId`). Es el único candado que
  `CampaignDispatchStore` toma por su cuenta, y hoy sólo tiene carrera contra el borrado. Cierra el cuarto pendiente.
- **Dos fusiones encadenadas** (CA-2), con `OpenByPhoneAsync`, que recibe el id del cliente sin resolverlo antes.

`RaceCoreAsync` recibe quién queda y a quién fusionan (hoy fijos en `m.Survivor` y `m.Merged`) para poder correr la segunda fusión.

El orden de la doble fusión es determinista. La primera (`Merged` en `Survivor`) ya terminó. La segunda (`Survivor` en `Other`) pide también
el candado de `Merged`, que es su cadena, en orden de id (`CustomerMergeReferences.LockAsync`). Los ids son UUID v7 y `Survivor` se crea
antes que `Merged`, en otra petición, así que la segunda fusión se detiene en `Survivor` sin tener a `Merged`: la escritura toma a
`Merged`, da el primer salto y queda detrás de ella en `Survivor`. Si ese orden cambiara, la espera de la cola falla con su mensaje.

### Riesgos aceptados

- **Las pruebas con la fila devuelta por SQL se quedan, y ese caso no tiene versión en vivo.** Son
  `AnInboundOnAConversationLeftOnAMergedCustomerMovesItToTheSurvivor` y `ACoexistenceEchoOnAConversationLeftOnAMergedCustomerMovesItToTheSurvivor`.
  El `UPDATE` no simula la fusión, que ahí es la real: reproduce una conversación que la carrera vieja, anterior a la 602, dejó en el fusionado.
  Hoy no se llega a ese estado: todos los escritores de `customer_id` toman el candado y usan el id devuelto, y la fusión mueve las
  conversaciones antes de confirmar. En una carrera en vivo `RepointMergedAsync` toca cero filas, así que estas dos son las únicas que prueban
  que mueve la fila.
- **`AUtilityCampaignRecipientMergedBeforeItsTurnOpensOnTheSurvivor` se queda** junto a la carrera nueva. Su fusión también es la real;
  prueba otro orden, el del destinatario cuyo turno llega después de la fusión.
- **No se agrega una carrera para MARKETING.** Si el despacho leyó al cliente activo antes de la fusión, sigue por el mismo abridor que UTILITY;
  si lo lee después, lo descarta como `inactive`, que ya tiene prueba.

### Alternativas descartadas

- **Camino corto: dejar los dos bloques y escribir por qué.** La tarjeta lo permite, pero es duplicar un protocolo de candados: un arreglo en
  uno se olvida en el otro.
- **Que el ayudante reciba delegados para actualizar cada estado.** Más indirección que las dos líneas que ahorra.
- **Unir también la búsqueda, `EnsureAttachedIsHeld` y la creación.** Las dos ingestas buscan y crean con reglas distintas.
- **Sólo la prueba de dos fusiones, sin corte.** Cumple la letra de CA-2, pero deja la vuelta infinita ante datos dañados.
- **Un tope de N saltos.** Es un número arbitrario; el repetido es exacto.
- **Una CTE recursiva que lea toda la cadena.** Lee eslabones sin su candado, que es la carrera que la 602 cerró.
- **Declarar CA-3 como riesgo aceptado sin carreras nuevas.** La costura ya existe y cuesta una prueba por caso.

### Avisos esperados del gate

- «Cambio transversal: conviene la corrida completa antes de seguir», por `src/BuildingBlocks/`.
- «Apoyo de pruebas cambiado, sus clases no se infieren», por `CustomerReferenceRaceRig.cs`. Sus dos usuarios,
  `CustomerMergeRaceTests` y `CustomerDeletionRaceTests`, también cambian, así que corren igual.
- Ninguno de «Requiere autorización del owner»: no se toca `tests/ArchitectureTests/` ni hay `ProjectReference` nuevas.
- El gate sólo elige las clases de integración que cambian: las de la ingesta que protegen la pieza 1 se corren aparte (paso 2).

## 3. Código a imitar

| Pieza | Archivo |
| --- | --- |
| `HoldForThreadAsync` | `HoldOrVanishAsync` y `RepointMergedAsync` en `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessagingCustomerReferenceLock.cs` |
| Los dos bloques que reemplaza | `src/Modules/Messaging/Modules.Messaging.Infrastructure/Webhook/InboundIngestion.cs` y `…/Webhook/CoexistenceIngestion.cs` |
| Corte del ciclo | la excepción «needs an open transaction» del mismo `src/BuildingBlocks/BuildingBlocks.Infrastructure/CustomerReferenceWrites.cs` |
| Pruebas de la cadena con Postgres real | `HoldingAMergedCustomerHoldsOnlyItsSurvivor` e `IsHeldAsync` en `tests/Bootstrapper/Bootstrapper.UnitTests/CustomerReferenceWritesTests.cs` |
| Carreras en vivo | `ACoexistenceEchoDuringTheMergeLandsOnTheSurvivor` y `OpeningByPhoneForACustomerBeingMergedAttachesTheSurvivor` en `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/CustomerMergeRaceTests.cs` |
| Reintento de un destinatario | `ARetriedCampaignRecipientWhoseCustomerIsDeletedIsSkippedWithoutSending` en `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/CustomerDeletionRaceTests.cs` |
| Límite de tiempo en una prueba | `CancelAfter` en `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/DeleteSupplierApiTests.cs` |

## 4. Reglas del repo que aplican

- `.claude/rules/customers.md`: el protocolo del candado vive una sola vez, no se cambia el prefijo de clave, `READ COMMITTED`, un solo candado
  de cliente a la vez y antes de cualquier fila; ningún otro escritor pasa a `NotMerged`.
- `.claude/rules/messaging.md`: quien escribe `customer_id` usa el id que devuelve el candado; la conversación se repunta antes de resolverla;
  una carrera con la fusión se prueba con la fusión real por HTTP en cola, nunca con un `UPDATE` que la simule.
- `.claude/rules/sql-entre-modulos.md`: `CustomerReferenceLock` lee `customers.customers` por nombre. Las consultas no cambian.
- `.claude/rules/pruebas-y-entorno-local.md`: en Mensajería el host y la base se piden con `RentAsync()`.
- `CLAUDE.md`: TDD con RED y GREEN literales, el implementador no corre el gate, `docs/estado.md` sólo en `develop`, comentarios
  tuteando, commits con `Session:` y sin `Co-Authored-By:`.

## 5. Archivos

Crear: ninguno.

Modificar en `src/`:

- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessagingCustomerReferenceLock.cs`: `HoldForThreadAsync` y
  `HeldThreadCustomer`; `HoldOrVanishAsync` y `RepointMergedAsync` pasan a `private`.
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Webhook/InboundIngestion.cs`: `ResolveHoldingCustomerAsync` usa el ayudante.
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Webhook/CoexistenceIngestion.cs`: `IngestThreadAsync` usa el ayudante.
- `src/BuildingBlocks/BuildingBlocks.Infrastructure/CustomerReferenceWrites.cs`: `HoldSurvivorAsync` corta un ciclo; su comentario lo dice.

Modificar en `tests/`:

- `tests/Bootstrapper/Bootstrapper.UnitTests/CustomerReferenceWritesTests.cs`: la cadena de dos saltos y el ciclo.
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/CustomerMergeRaceTests.cs`: las cuatro carreras y `RaceCoreAsync` con los dos clientes por parámetro.
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/CustomerReferenceRaceRig.cs`: la siembra del destinatario reintentado, compartida.
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/CustomerDeletionRaceTests.cs`: usa esa siembra; no cambia lo que afirma.

Documentación:

- `.claude/rules/messaging.md`: la entrada de la ingesta es `HoldForThreadAsync`; salen los dos nombres que quedan privados.
- `.claude/rules/customers.md`: `HoldSurvivorAsync` sigue los saltos que haya y corta un ciclo con `InvalidOperationException`.

## 6. Pasos

Un commit por paso, con el build en verde. Varios casos ya funcionan y sólo les falta prueba: ahí el RED se saca rompiendo localmente la línea
que se indica, se guarda la salida literal y se restaura antes del commit.

### Bloque A: el ayudante y la cadena (CA-1, CA-2 y la mitad de CA-3)

1. **Coexistencia en vivo sobre una conversación del fusionado (CA-3).** Va primero porque protege el refactor del paso 2.
   - `CustomerMergeRaceTests.ACoexistenceEchoDuringTheMergeOfItsConversationCustomerIsStoredWithoutARetry`: con una conversación del fusionado
     y el eco en cola detrás de la fusión real, la fusión da 200, el mensaje queda en esa misma conversación, ya del que queda, y no hay
     entregas pendientes.
   - RED: sin `held = survivor` en `CoexistenceIngestion` localmente, `EnsureAttachedIsHeld` lanza y la entrega queda pendiente.
   - Cambio: sólo pruebas. El calentamiento y el envío del eco se comparten con `ACoexistenceEchoDuringTheMergeLandsOnTheSurvivor`.
2. **Un solo ayudante (CA-1).** Refactor: no hay comportamiento nuevo, así que no hay prueba nueva.
   - Pruebas que lo protegen, en verde antes y después: `CustomerMergeRaceTests`, `CustomerDeletionRaceTests`, `InboundRaceTests`,
     `InboundIngestionTests`, `InboundBsuidTests`, `InstagramInboundTests`, `CoexistenceEchoAndContactsTests` y `HistoryIngestionTests`.
   - RED: con el ayudante puesto, devolver localmente el id pedido en vez del que queda. Fallan las carreras de entrante y de eco.
   - Cambio: `HoldForThreadAsync`, los dos llamadores y los dos métodos a `private`. Comprobación: `HoldOrVanishAsync` y
     `RepointMergedAsync` no aparecen en `src` fuera de `MessagingCustomerReferenceLock.cs`.
3. **La cadena y el ciclo (CA-2)** (`CustomerReferenceWritesTests`, Postgres real).
   - `HoldingACustomerOfAChainOfMergesHoldsOnlyTheLastSurvivor`: con B en A y A en C, devuelve C, y en `pg_locks` la transacción tiene el
     candado de C y no el de A ni el de B. RED: devolviendo localmente al que queda tras el primer salto, sin otra vuelta.
   - `ACycleOfMergesIsRefusedInsteadOfLoopingForever`: con A en B y B en A, lanza `InvalidOperationException`. La llamada lleva un token con
     `CancelAfter`, para que el RED termine. RED real: hoy da `OperationCanceledException`, porque la vuelta no acaba.
   - Cambio: los ids visitados en `HoldSurvivorAsync`.
4. **Dos fusiones encadenadas en vivo (CA-2).**
   - `CustomerMergeRaceTests.OpeningByPhoneForACustomerWhoseSurvivorIsMergedMidwayAttachesTheLastSurvivor`: `Merged` ya está fusionado en
     `Survivor`; con el exclusivo de `Survivor` tomado a mano se ponen en cola la fusión real de `Survivor` en `Other` y, detrás,
     `OpenByPhoneAsync` con `Merged`. La fusión da 200, la conversación creada es de `Other` y ninguna es de `Merged` ni de `Survivor`.
   - RED: con el mismo cambio local del paso 3, queda en `Survivor`.
   - Cambio: `RaceCoreAsync` recibe quién queda y a quién fusionan; las pruebas de hoy siguen con `Survivor` y `Merged`.

### Bloque B: campañas en vivo y reglas (CA-3)

5. **Campaña UTILITY en vivo (CA-3).**
   - `CustomerMergeRaceTests.AUtilityCampaignRecipientMergedWhileOpeningOpensOnTheSurvivor`: el destinatario pendiente se despacha con
     `DrainCampaignsAsync` en cola detrás de la fusión. Queda `Sent` con el id del fusionado, su conversación es del que queda y
     ninguna es del fusionado.
   - RED: si `ConversationOpener.HoldOrNotFoundAsync` devuelve localmente el id pedido, la conversación queda en el fusionado.
   - Cambio: sólo pruebas. Usa `SeedPendingRecipientAsync`, que ya existe.
6. **Reintento de un destinatario en vivo (CA-3 y el cuarto pendiente).**
   - `CustomerMergeRaceTests.ARetriedCampaignRecipientMergedMidwayIsSentInTheSameConversation`: el destinatario ya tiene mensaje y
     conversación del fusionado, y el reintento queda en cola detrás de la fusión. Queda `Sent` con el mismo `message_id` y la misma
     `conversation_id`, la conversación es del que queda y sale un solo envío a Meta.
   - RED: si `CampaignDispatchStore.PrepareAsync` usa localmente `CustomerReferenceWrites.HoldAsync` (exige `is_active`), queda
     `Skipped|unreachable`.
   - Cambio: la siembra del reintento sale de `ARetriedCampaignRecipientWhoseCustomerIsDeletedIsSkippedWithoutSending` hacia
     `CustomerReferenceRaceRig`, y la usan las dos. La de borrado conserva sus afirmaciones.
7. **Reglas.** Sin prueba: es texto. `messaging.md` y `customers.md` como dice «Archivos». Comprobación: las reglas no nombran métodos que ya no se
   llaman desde fuera.

El implementador corre sus pruebas filtradas y, en el paso 2, las clases de esa lista. El gate lo corre quien cierra la rama.

## 7. Atajos prohibidos

- Simular la fusión con un `UPDATE` en una de las carreras nuevas, o esperar un tiempo fijo en vez de la cola de `pg_locks`.
- Borrar o reescribir las dos pruebas de la fila vieja para «cumplir» CA-3: son las únicas que prueban que `RepointMergedAsync` mueve la fila.
- Dejar uno de los dos bloques sin pasar al ayudante, o que el ayudante reciba una bandera que diga quién lo llama.
- Sostener a la vez el candado del fusionado y el del que queda, o tomar el candado después de una fila de conversación.
- Repuntar después de resolver la conversación: la adopción de una fila vieja compara `customer_id`.
- Cortar el ciclo devolviendo `null`, el último id visto o `CustomerVanishedException`.
- Atrapar la `InvalidOperationException` del ciclo en Mensajería.
- Cambiar `NotMerged`, `MergedInto`, `ReferenceLock` o el prefijo de la clave.
- Copiar la siembra del reintento o el montaje de la carrera en otra prueba.
- Commitear una de las roturas locales del RED.
- Tocar `docs/estado.md` en esta rama.

## 8. Lo que queda al criterio del implementador

- Los nombres de `HoldForThreadAsync`, `HeldThreadCustomer` y de las pruebas nuevas, si encuentra uno más claro.
- Si los ids visitados van en un `HashSet<Guid>` o en una lista, y la redacción del mensaje de la excepción.
- Si el resultado del ayudante es un `record struct` o una tupla con nombres.
- La forma de la siembra compartida del reintento y qué devuelve, y cómo comparten el montaje las dos pruebas de eco.
- El plazo del `CancelAfter` de la prueba del ciclo.
- La redacción de comentarios y reglas.
- El orden de los pasos 3 a 6, si cada commit compila y pasa. El paso 1 va antes del 2.
