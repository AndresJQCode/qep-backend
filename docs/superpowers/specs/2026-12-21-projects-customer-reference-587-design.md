# Proyectos: el cliente se comprueba bajo el candado, también que esté activo

Tarjeta 587: `[backend] Deuda: proyecto en blanco, carrera con la fusión de clientes y alta desde cotización con cliente huérfano`.
Rama `fix/projects-customer-reference-587`, desde `develop` `c79bd2284`. Sale de https://trello.com/c/oSyxTCzl (merge `714e0071c`,
spec `docs/superpowers/specs/2026-12-19-projects-blank-project-design.md`).

> **Decisión abierta: Mensajería no puede exigir `is_active`.** El owner aprobó exigirlo a todos los escritores que toman el
> candado. Los que guardan con su unidad de trabajo lo admiten. Mensajería no: toma el mismo candado para recibir cada mensaje, y un
> cliente desactivado a mano conserva su conversación. Con la regla literal, su mensaje se reintentaría hasta 8 veces
> (`WebhookDeliveryWorker.MaxAttempts`) y se perdería. **Recomendación, y lo que este spec diseña:** exigir `is_active` en Quotations,
> Loans, ServiceContracts, Support, Scheduling y Projects, y dejar a Mensajería con la comprobación de hoy (que la fila exista). Queda
> pendiente la carrera de Mensajería con la fusión, que se registra como deuda aparte (sección 2, «Mensajería»).

## 1. Qué y por qué

Tres pendientes de la tarjeta:

- El alta de un proyecto mira `IsActive` **antes** del candado compartido del cliente, y bajo el candado sólo comprueba que la fila
  exista. La fusión no borra al fusionado: lo deja con `is_active = false` y `merged_into_id` (`Customer.ApplyMergedInto`). Si
  confirma entre los dos pasos, el proyecto queda apuntando al fusionado.
- `POST /projects/from-quotation` con un cliente que ya no existe responde 422 `projects.project.customer_not_found` con
  `errors.customerId`, un campo que ese formulario no tiene. Ninguna prueba cubre ese camino.
- Quien tiene `projects.manage` sin `customers.customer.read` ve el nombre de un cliente de su tenant al crear un proyecto en blanco.

Decisiones del owner (2026-12-21, «aprobado»):

- **D-1.** El cliente huérfano en from-quotation sigue siendo 422 `projects.project.customer_not_found`, con la clave de `errors` en
  el campo de la cotización.
- **D-2.** El alta en blanco no exige permiso de lectura de clientes, sólo `projects.manage`.
- **D-3.** Bajo el candado compartido se exige también `is_active`, en `CustomerReferenceLock`, con prueba de carrera. Alcance: ver la
  decisión abierta.

Criterios de aceptación (copiados de la tarjeta):

1. **CA-1.** Hay una prueba de carrera alta de proyecto contra fusión del mismo cliente y el resultado es el decidido (el proyecto no
   queda apuntando a un cliente fusionado).
2. **CA-2.** El comportamiento de `POST /projects/from-quotation` con un cliente huérfano está decidido y cubierto por una prueba.
3. **CA-3.** La decisión sobre `customers.read` en el alta en blanco queda escrita en el spec o en la regla del módulo.

Prototipo: ninguno
Necesidad: https://trello.com/c/Xz3nDjlk
Evidencia: API

## 2. Diseño

Sin migraciones, rutas, permisos ni códigos de error nuevos, y sin referencias nuevas entre módulos.

Términos del glosario (`docs/glosario.md`): **Proyecto** (`Project`), **Proyecto en blanco** (`Project` con `QuotationId` nulo) y
**Cotización de proyecto** (`Quotation` con `ProjectPlan`). El candado de referencias no tiene término: es un mecanismo técnico
(`ReferenceLock`) y no se agrega.

### El candado (BuildingBlocks.Infrastructure, patrón `ReferenceLock`)

`CustomerReferenceLock` pasa a declarar dos instancias con el **mismo** prefijo `customers.customer-reference`, así que toman el mismo
candado y siguen excluyéndose con el borrado y la fusión, también contra réplicas viejas en un rollout:

- `Protocol`: su consulta suma `AND is_active`. Un fusionado siempre está inactivo, así que no hace falta leer `merged_into_id`. La usan
  `SaveHoldingAsync` y `HoldAsync` de `CustomerReferenceWrites`, y `QuotationsUnitOfWork`, que la nombra directo.
- `ExistenceOnly`: la consulta de hoy. Se llega a ella por `CustomerReferenceWrites.HoldExistingAsync`, y sólo la usa
  `MessagingCustomerReferenceLock`.

`ReferenceLock` no cambia de comportamiento. `Collect` sólo junta entidades nuevas o con la referencia modificada, por lo que editar,
pagar, anular o mover un registro cuyo cliente quedó inactivo sigue funcionando.

### Quién toma el candado y qué le pasa

| Escritor | Hoy, antes del candado | Con `is_active` bajo el candado |
| --- | --- | --- |
| `ProjectsUnitOfWork`, en blanco | exige activo | sólo cambia la carrera: 422 `customer_not_found` |
| `ProjectsUnitOfWork`, desde cotización | no mira al cliente | **cambia**: cliente inactivo pasa de 201 a 422 |
| `LoansUnitOfWork` | exige activo al crear y al cambiar de cliente | sólo la carrera |
| `QuotationsUnitOfWork` | exige activo en cotizar, cambiar cliente, convertir y en los pedidos manuales, externos, de tienda y mayoristas | sólo la carrera |
| `SchedulingUnitOfWork` | exige activo al reservar | sólo la carrera |
| `SupportUnitOfWork` y `HoldCustomerReferenceAsync` | exige activo, o crea el ticket sin cliente | sólo la carrera |
| `ServiceContractsUnitOfWork`, servicio e importación | exige activo | sólo la carrera |
| `ServiceContractsUnitOfWork`, perfil de cobro nuevo por `PUT …/profile` | no mira si está activo | **cambia**: de 200 a 422 |
| Mensajería (webhook, coexistencia, abridor, vínculo, cambio de cliente, campañas) | acepta inactivos | no cambia (`ExistenceOnly`) |

`CustomerMergeReferences`, `CustomerDeletionReferences` y `WholesaleUnitOfWork.LockCustomerReferencesAsync` toman el exclusivo y no
corren la consulta: no cambian. La fusión mueve las referencias con SQL propio, hacia el que queda.

En la carrera, cada módulo responde el `…_not_found` que ya usa para el borrado, no su código de inactivo: el candado devuelve un sí o
un no. Desactivar a mano no toma el candado, así que puede confirmar justo después de un alta; no es un problema, porque un cliente
inactivo conserva sus registros.

### Cliente huérfano o inactivo desde cotización (Projects.Application)

- `ProjectWriteRules.QuotationCustomerNotFound()`: mismo código `ProjectsErrorCodes.CustomerNotFound`, con `errors.quotationId`, que
  es el campo real de `CreateProjectFromQuotationRequest`. Mensaje nuevo: «El cliente de esta cotización no está disponible.» El
  actual («…elige otro») no sirve, porque ahí no se elige cliente.
- `CreateProjectFromQuotationHandler` atrapa `ProjectsDomainException` con ese código alrededor de `SaveChangesAsync` y lanza la
  nueva, junto al `catch` que ya traduce `QuotationHasProject`. La unidad de trabajo no sabe qué formulario la llamó; el caso de uso sí.
- No se agrega una comprobación previa: la del candado es la única fuente.
- Un cliente inactivo sin fusionar también da 422. Es coherente con el alta en blanco y con convertir en pedido
  (`quotation.quotation.client_inactive`). La salida es reactivarlo.
- Si la causa fue una fusión, reintentar funciona: la fusión ya movió `quotations.client_id` al que queda.
- La vista previa no cambia: sigue mostrando «Sin nombre» si el cliente no existe.

### Perfil de cobro de un cliente inactivo (ServiceContracts.Application)

Sin más cambios, `PUT …/profile` respondería `billing.customer.not_found` para un cliente que sí existe. `UpsertCustomerProfileHandler`
responde antes `ServiceContractsErrorCodes.CustomerInactive` (`billing.customer.inactive`), **sólo si va a crear el perfil**. Editar el
perfil existente de un cliente inactivo sigue permitido.

### Permiso del alta en blanco (D-2)

`POST /projects` exige sólo `projects.manage`. La respuesta muestra `customerName`, un nombre del propio tenant y sólo si ya se conoce
el id. Exigir además el permiso de Clientes impediría crear proyectos a quien sólo gestiona proyectos. El tenant sigue aislado: un
cliente de otro da 422. No hay código que cambiar; queda aquí y en la regla nueva `.claude/rules/projects.md`.

### Mensajería (deuda que queda)

Un entrante que resolvió a un cliente antes de su fusión todavía puede crear la conversación apuntando al fusionado. Exigir «no
fusionado» no se agrega a ciegas: `messaging.campaign_recipients` conserva a propósito el id del fusionado, y una conversación que ya
quedó así dejaría de recibir mensajes. Necesita diseño por camino, en una tarjeta aparte que crea quien cierra la rama.

### Alternativas descartadas

- **Camino corto: `is_active` sólo en Projects.** Contradice D-3 y deja la misma carrera en los otros cinco módulos.
- **`is_active` literal en todos los escritores.** Pierde mensajes entrantes de clientes desactivados.
- **`merged_into_id IS NULL` en vez de `is_active`.** Cierra la fusión, pero no es lo que aprobó el owner.
- **Un parámetro booleano en `HoldAsync`.** Dos instancias con nombre dicen cuál regla aplica cada escritor.
- **Volver a leer `IProjectsCustomerLookup` tras el candado.** Va por otra conexión y duplica el protocolo en cada módulo.
- **Reapuntar solo al cliente que queda.** Cambiaría en silencio el cliente que la persona eligió.
- **Que la unidad de trabajo elija la clave mirando `QuotationId`.** Pone conocimiento del formulario en Infrastructure.

## 3. Código a imitar

| Pieza | Archivo |
| --- | --- |
| Segunda instancia de `ReferenceLock` | `src/BuildingBlocks/BuildingBlocks.Infrastructure/CompanyReferenceLock.cs` |
| `HoldExistingAsync` | `HoldAsync` en `src/BuildingBlocks/BuildingBlocks.Infrastructure/CustomerReferenceWrites.cs` |
| `QuotationCustomerNotFound` | `CustomerNotFound` en `src/Modules/Projects/Modules.Projects.Application/ProjectWriteRules.cs` |
| Traducción en el handler | `catch` de `QuotationHasProject` en `src/Modules/Projects/Modules.Projects.Application/ProjectsFromQuotation.cs` |
| Guarda de cliente inactivo | `src/Modules/ServiceContracts/Modules.ServiceContracts.Application/CreateService.cs` |
| Carrera en Projects | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsCustomerReferencesApiTests.cs` |
| Petición real de fusión | `PreviewVersionAsync` y `PostMergeAsync` en `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerMergeApiTests.cs` |
| Entrante de Mensajería | `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/CustomerDeletionRaceTests.cs` |
| Regla de módulo | `.claude/rules/companies.md` |

## 4. Reglas del repo que aplican

- `.claude/rules/customers.md`: el protocolo vive una sola vez en `ReferenceLock`, no se cambia un prefijo de clave y todo corre en
  `READ COMMITTED`. En Mensajería, un solo candado de cliente antes de cualquier fila.
- `.claude/rules/sql-entre-modulos.md`: la consulta lee `customers.customers` por nombre; ahora también la columna `is_active`.
- `.claude/rules/companies.md`: `QuotationsUnitOfWork` sostiene cliente y compañía en un mismo guardado; el orden no cambia.
- `.claude/rules/messaging.md`: se lee antes de tocar `MessagingCustomerReferenceLock`.
- `.claude/rules/pruebas-y-entorno-local.md`: harness y contenedores de las pruebas de integración.
- `CLAUDE.md`: el error de base se traduce en Infrastructure; el formulario marca el campo con el mapa `errors` del 422; TDD con RED y
  GREEN literales; mensajes tuteando; una regla nueva va en `.claude/rules/` y se lista en la tabla; `docs/estado.md` sólo en `develop`.

## 5. Archivos

Modificar en `src/`:

- `src/BuildingBlocks/BuildingBlocks.Infrastructure/CustomerReferenceLock.cs`: `Protocol` con `is_active` y `ExistenceOnly`.
- `src/BuildingBlocks/BuildingBlocks.Infrastructure/CustomerReferenceWrites.cs`: `HoldExistingAsync`.
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessagingCustomerReferenceLock.cs`: usa `HoldExistingAsync` y dice por qué.
- `src/Modules/Projects/Modules.Projects.Application/ProjectWriteRules.cs`: `QuotationCustomerNotFound` y el comentario de `CustomerNotFound`.
- `src/Modules/Projects/Modules.Projects.Application/ProjectsFromQuotation.cs`: el `catch` que traduce.
- `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsUnitOfWork.cs`: sólo el comentario del candado.
- `src/Modules/ServiceContracts/Modules.ServiceContracts.Application/UpsertCustomerProfile.cs`: la guarda al crear el perfil.

Modificar en `tests/`:

- `tests/Bootstrapper/Bootstrapper.UnitTests/CustomerReferenceLockTests.cs`: réplica con `is_active` y la carrera del protocolo.
- `tests/Bootstrapper/Bootstrapper.UnitTests/CustomerReferenceWritesTests.cs`: réplica con `is_active` y las dos comprobaciones.
- `tests/Bootstrapper/Bootstrapper.UnitTests/ReferenceLockOwnedSourcesTests.cs`: réplica con `is_active`.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/CustomerReferenceReplica.cs`: réplica con `is_active`.
- `tests/Modules/Scheduling/Modules.Scheduling.IntegrationTests/SchedulingPersistenceTests.cs`: réplica con `is_active`.
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/CustomerDeletionRaceTests.cs`: entrante de un cliente inactivo.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsCustomerReferencesApiTests.cs`: carreras con la fusión.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsFromQuotationApiTests.cs`: cliente huérfano e inactivo.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsBlankApiTests.cs`: alta sin permiso de clientes.
- `tests/Modules/Loans/Modules.Loans.IntegrationTests/CustomerReferenceLockApiTests.cs`: carrera con la fusión.
- `tests/Modules/ServiceContracts/Modules.ServiceContracts.IntegrationTests/ServiceContractsProfileApiTests.cs`: perfil de un cliente inactivo.

Documentación:

- Crear `.claude/rules/projects.md`: `paths` del módulo Projects, el permiso del alta en blanco (D-2) y la clave del 422 por formulario (D-1).
- `CLAUDE.md`: la fila de esa regla en la tabla «Reglas por módulo».
- `.claude/rules/customers.md`: qué exige cada instancia del candado y por qué Mensajería usa la otra.
- `.claude/rules/sql-entre-modulos.md`: `CustomerReferenceLock` lee `customers.customers.is_active` por nombre.
- `README.md`: el 422 nuevo de `POST /from-quotation`, el de `PUT …/profile` y la nota de permiso del alta en blanco.

## 6. Pasos

Cada paso escribe primero la prueba y la ve fallar por el motivo esperado. Un commit por paso, con el build en verde.

### Bloque A: el candado (CA-1)

1. **`Protocol` exige activo y Mensajería no.** Van juntos: separarlos dejaría un commit que pierde mensajes.
   - `CustomerReferenceLockTests.TheMergeCommittedWhileWaitingLeavesTheCustomerUnavailable`: el exclusivo pone `is_active = false` y
     confirma; el compartido despierta y `Exists` da `false`. RED: da `true`.
   - `CustomerReferenceWritesTests.HoldingAnInactiveCustomerIsRefusedUnlessOnlyExistenceIsAsked`: con la fila inactiva, `HoldAsync` da
     `false` y `HoldExistingAsync` da `true`; con un id inexistente, los dos dan `false`. RED: `HoldExistingAsync` no existe.
   - `CustomerDeletionRaceTests.AnInboundFromAnInactiveCustomerIsStoredInItsConversation`: el mensaje queda en la conversación que ya
     tenía, con el mismo cliente, y la entrega queda procesada. Hoy pasa; su RED se toma con `Protocol` ya cambiado y
     `MessagingCustomerReferenceLock` todavía en `HoldAsync`.
   - Cambio: las dos instancias, `HoldExistingAsync` y Mensajería. En las cinco réplicas la columna es
     `is_active boolean NOT NULL DEFAULT true`, para no tocar sus `INSERT`.
2. **Carrera real en Projects.** `ProjectsCustomerReferencesApiTests.CreatingABlankProjectWhileItsCustomerIsMergedFails`.
   - Con el exclusivo del cliente tomado a mano, manda la fusión real (`POST …/customers/{id}/merge`) y espera en `pg_locks` a que quede
     en cola; después manda el alta y espera a que quede detrás. En ese momento el cliente sigue activo, así que el alta ya pasó su
     comprobación previa. Suelta el candado: gana la fusión.
   - Afirma: fusión 200; alta 422 `projects.project.customer_not_found` con `errors.customerId`; ningún proyecto apunta al fusionado ni
     al que queda.
   - RED: con el paso 1 deshecho localmente, el alta da 201 y el proyecto apunta al fusionado. Se deja esa salida literal.
   - Evidencia: `projects_create_blank_customer_merged.json`.
3. **Carrera en Loans.** `CustomerReferenceLockApiTests.CreatingALoanWaitsForTheMergeAndThenFails`: el exclusivo a mano deja al cliente
   inactivo y con `merged_into_id`. Afirma 422 `loans.customer.not_found` y cero préstamos. RED como en el paso 2. Los otros módulos usan
   el mismo `Protocol`, probado en el paso 1, y su cableado ya lo prueban sus carreras con el borrado.

### Bloque B: los contratos (CA-2 y CA-3)

4. **Cliente huérfano o inactivo desde cotización** (`ProjectsFromQuotationApiTests`).
   - `AQuotationWhoseCustomerNoLongerExistsIs422OnTheQuotation`: cotización aprobada y la fila del cliente borrada por SQL. Afirma 422
     `projects.project.customer_not_found`, `errors` sólo con `quotationId` y el texto literal, y que no se creó el proyecto.
     RED: la clave es `customerId`. Evidencia: `projects_from_quotation_customer_gone.json`.
   - `AQuotationWhoseCustomerIsInactiveIs422OnTheQuotation`: lo mismo tras `POST …/deactivate`.
     Evidencia: `projects_from_quotation_customer_inactive.json`.
   - `AQuotationWhoseCustomerWasMergedMidwayWorksOnRetry` (en `ProjectsCustomerReferencesApiTests`, con la cola del paso 2): el primer
     intento da 422 en `quotationId`; el segundo, 201 con el cliente que queda.
   - Cambio: `QuotationCustomerNotFound` y el `catch`.
5. **Perfil de cobro de un cliente inactivo** (`ServiceContractsProfileApiTests`).
   - `PutForAnInactiveCustomerWithoutProfileAnswers422CustomerInactive`: afirma `billing.customer.inactive` y que no hay perfil.
     RED: responde `billing.customer.not_found`. Evidencia: `billing_profile_customer_inactive.json`.
   - `PutOnTheExistingProfileOfAnInactiveCustomerStillWorks`: afirma 200 y el canal nuevo. Protege que editar no se rompa.
   - Cambio: la guarda en la rama que crea.
6. **Permiso del alta en blanco.** `ProjectsBlankApiTests.CreatingABlankProjectDoesNotNeedToReadCustomers`: con sólo
   `projects.manage`, 201 y el `customerName` sembrado. Hoy pasa: fija D-2 para que nadie lo cambie sin decidirlo.
   Evidencia: `projects_create_blank_without_customer_read.json`.

### Bloque C: documentación

7. Regla `projects.md` y su fila en `CLAUDE.md`, `customers.md`, `sql-entre-modulos.md` y `README.md`. Sin prueba: es documentación.

Las evidencias quedan en `TestResults/evidencia/` por `ApiEvidence.WriteAsync` (`tests/Shared/ApiEvidence.cs`), que ya escribe el
contrato `{ prueba, peticion, respuesta }` sin las cabeceras de autenticación. En Projects se pasa el nombre a `SendAsync`; en
ServiceContracts se llama directo. El implementador corre sólo sus pruebas filtradas; el gate lo corre quien cierra la rama.

## 7. Atajos prohibidos

- Exigir `is_active` sólo en `ProjectsUnitOfWork`, o repetir la consulta del cliente en un módulo.
- Cambiar el prefijo de la clave del candado o darle uno distinto a `ExistenceOnly`.
- Pasar otro escritor a `ExistenceOnly` para que una prueba quede en verde.
- Atrapar `CustomerVanishedException` para esconder los reintentos.
- Quitar la comprobación previa del handler porque «ya lo hace el candado»: es la que da el error normal.
- Simular la fusión de Projects con un `UPDATE`: el paso 2 usa la ruta real. Tampoco sirve una espera fija sin comprobar la cola.
- Probar la carrera con dobles de la unidad de trabajo o del candado.
- Inventar un código de error o un permiso.
- Evidencia tomada a mano.
- Datos reales en una captura o un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- El nombre de `ExistenceOnly` y `HoldExistingAsync`, si encuentra uno más claro, y la redacción de comentarios y reglas.
- Cómo reutilizar entre las pruebas de Projects el ayudante que espera en `pg_locks` y el que manda la fusión.
- Si el `catch` nuevo va como filtro aparte o dentro del `try` que ya existe.
- El orden de los pasos dentro de cada bloque, si cada commit compila y pasa.

## Correcciones de la revisión

Exigir `is_active` bajo el candado abría dos carreras contra la fusión en caminos donde la persona no eligió al cliente.

- **G1, Soporte.** En el formulario público y en el alta desde conversación, si el candado responde `support.ticket.customer_not_found`
  (sólo ese código), el ticket se crea sin cliente, igual que con uno inactivo: desde conversación, con la foto de la conversación y las
  mismas reglas de solicitante. El alta manual sigue respondiendo 422.
- **G2, Tienda.** Si el motor rechaza el pedido porque el cliente resuelto ya no sirve (`order.order.client_not_found` o
  `order.order.client_inactive`), `SubmitOrderRequestHandler` vuelve a resolverlo y reintenta una vez. La señal es
  `StoreDomainException.CustomerUnavailable`, que no sale por el cable. Sin códigos, contratos ni referencias nuevas; un segundo rechazo
  responde como hoy (`store.order_request.line_unavailable`).

Archivos añadidos a la sección 5:

- `src/Modules/Support/Modules.Support.Application/Tickets/SupportTicketRules.cs`, `Public/FilePublicTicket.cs` y
  `Conversations/CreateTicketFromConversation.cs`.
- `src/Modules/Store/Modules.Store.Domain/StoreDomainException.cs`, `src/Modules/Store/Modules.Store.Application/SubmitOrderRequest.cs` y
  `src/Bootstrapper/StoreOrdersAdapter.cs`.
- `tests/Modules/Support/.../SupportCustomerReferenceLockApiTests.cs`, `tests/Modules/Store/.../PublicOrderRequestApiTests.cs`,
  `CheckoutRig.cs`, `SubmitOrderRequestHandlerTests.cs`, `tests/Bootstrapper/.../StoreOrdersAdapterTests.cs`,
  `tests/Shared/AdvisoryLockQueue.cs` y `tests/Directory.Build.props`.
