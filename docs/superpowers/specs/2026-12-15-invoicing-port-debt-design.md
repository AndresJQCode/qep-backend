# Deuda de la rebanada 2: restos de mover las facturas de Siigo a Facturación electrónica

- Fecha: 2026-12-15
- Tarjeta: 520 — «[backend] Deuda: restos de mover las facturas de Siigo a Invoicing» (viene de https://trello.com/c/AvQZhxwp, tarjeta 502)
- Rama: `feature/invoicing-port-debt` (worktree `qep-backend-worktrees/invoicing-port-debt`, desde `develop` `cc392ecd6`)
- Spec anterior: [`2026-12-15-invoicing-facturas-y-tandas-puerto-design.md`](2026-12-15-invoicing-facturas-y-tandas-puerto-design.md) (rebanada 2)
- Estado: plan cerrado (los specs no piden aprobación, decisión del owner del 2026-12-06)
- Corrección (2026-12-15, tras el reporte del implementador del bloque 1): el caso «pedido sin empresa» no se puede armar con un pedido
  guardado (ver §1, ítem 1). Salen su fila de la prueba de CA-1, sus dos evidencias y sus dos filas de «Contratos que cambian»; el pedido
  en USD se arma por las APIs con una cuenta de cobro en USD y un precio en USD (paso 1.1).

## 1. Qué y por qué

Pendientes que dejó la rebanada 2 (copia de la tarjeta, con lo verificado en el código entre corchetes):

1. La vista previa y la disponibilidad de Siigo usan `SiigoInvoiceSupport.LoadAsync` (moneda → empresa → conexión) y la emisión
   `IssueInvoice` + `SiigoInvoicingOperations.PrepareAsync` (empresa → conexión → moneda): un pedido en USD sin empresa sale
   `currency_unsupported` en una y `no_company` en la otra. Además duplican moneda y configuración. [Verificado:
   `SiigoInvoiceSupport.cs` 27-55 y `SiigoInvoicingOperations.cs` 138-159 tienen cada uno su `SupportedCurrency = "COP"` y su
   `FindByConnectionForInvoiceAsync`; `IssueInvoiceHandler.BuildNewAsync` (`IssueInvoice.cs` 189-236) va pedido → `no_company` →
   asignación (`no_connection`) → `provider.PrepareAsync` (moneda, configuración). Pasa también con un pedido en USD con empresa y sin
   conexión: la vista previa dice `currency_unsupported` y la emisión `no_connection`. **El caso «sin empresa» no es alcanzable con un
   pedido guardado:** `quotations.orders.billing_company_id` es `NOT NULL` (`20261015181704_AddOrderOwnData.cs` 262, nunca se relajó), el
   snapshot exige la cuenta de cobro del pedido (`Navigation("BillingAccount").IsRequired()`), `Order.BillingAccount` lo dice
   («Un pedido guardado siempre la tiene»: `FromQuotation`, `CreateManual` y `CreateExternal` la exigen) y
   `QuotationBillingAccountRequest.CompanyId` es `Guid` no anulable (`QuotationsDtos.cs` 387). El puerto sí lo admite
   (`IExternalOrderInvoicing.CompanyId` y `SiigoInvoiceInput.CompanyId` son `Guid?`), así que la comprobación se conserva y se prueba en
   unitaria; el caso que el criterio cubre por HTTP es el de la empresa sin conexión.]
2. `InvoicePreparationMode.Check` / `SiigoPreparationMode.Check` no los usa nadie. [Verificado: el único que nombra
   `InvoicePreparationMode.Check` es la traducción de `SiigoInvoicingProvider.cs` 89, y `SiigoPreparationMode.Check` sólo lo usan las
   pruebas de `SiigoInvoicingOperationsTests`.]
3. Los alias de `invoicing.settings.manage` y `invoicing.calls.read` se registran y ningún caso de uso los consulta. [Verificado:
   `InvoicingRegistration.cs` 62-64; todo caso de uso que recibe `InvoicingAccess` pide `InvoicingPermissions.InvoiceIssue`
   (`InvoiceSupport.cs` 20), `InvoicingBatchItemInvoker.cs` 60 sólo pregunta por `InvoiceIssue`, y los de la asignación
   (`InvoicingCompanies.cs` 102, 135, 198) usan la sobrecarga **sin** alias de `InvoicingAuthorization.EnsureAsync`.]
4. `InvoiceBatchPaging` copia `SiigoCallFailurePaging` e `InvoicePaymentInputRules` copia `SiigoPaymentChoiceRules`.
5. Los handlers viejos de Siigo autorizan y validan, y el gateway vuelve a hacerlo en Invoicing. Es el diseño hasta la rebanada 7.
6. El `Down` de `MoveInvoicesFromSiigo` borra `provider_key` y devuelve todo a `siigo.invoices`: con un segundo proveedor registrado, un
   rollback las trataría como de Siigo.
7. `CoordinadoraApiHarness` sigue fijando la clave vieja `Siigo:Batches:PollSeconds`. [Verificado: `CoordinadoraApiHarness.cs` 368; es
   el único archivo del repo con esa clave en código.]

Criterios de aceptación (copia literal de la tarjeta):

- **CA-1.** Disponibilidad, vista previa y emisión responden el mismo código para el mismo pedido.
- **CA-2.** No quedan modos ni alias sin uso, o una prueba explica quién los usa.
- **CA-3.** El paginado y las reglas de pago tienen una sola copia, o queda escrito por qué no.
- **CA-4.** Con las rutas viejas retiradas (rebanada 7) no queda el doble paso de autorización.
- **CA-5.** El `Down` se detiene si hay facturas de otro proveedor.
- **CA-6.** El harness de Coordinadora usa la clave nueva.

Prototipo: ninguno

Necesidad: https://trello.com/c/5uc6XOmg

Evidencia: API

Motivo: CA-1 cambia el código que devuelven dos rutas que ya existen para un caso alcanzable, el pedido en USD cuya empresa no tiene
conexión asignada (contrato de `qcode-dev-ai/docs/evidencia.md`, «crea o
cambia un endpoint o su contrato»). Ver «Contratos que cambian» en el §2.

## 2. Diseño

### Glosario

| Término | Nombre en código | Dónde |
| --- | --- | --- |
| Facturación electrónica | `Invoicing` (módulo y esquema `invoicing`) | `src/Modules/Invoicing/` |
| Proveedor de facturación | `IInvoicingProvider` (puerto); Siigo lo implementa con `SiigoInvoicingProvider` | `Modules.Invoicing.Application`, `src/Bootstrapper/` |
| Tanda de facturación | `InvoiceBatch`, `InvoiceBatchItem` | `Modules.Invoicing.Domain` |
| Empresa | `Company` (la de la cuenta de cobro del pedido, `CompanyId`) | `Modules.Companies` |
| Disponibilidad (de la ruta vieja) | `SiigoInvoiceAvailabilityHandler`, `GET …/siigo-invoice/availability` | `Modules.Siigo.Application/Invoicing/` |
| Vista previa (de la ruta vieja) | `PreviewSiigoInvoiceHandler`, `GET …/siigo-invoice/preview` | `Modules.Siigo.Application/Invoicing/` |

### Pendiente 1 (CA-1): un solo orden, el de la emisión, y una sola copia de moneda y configuración

**El orden que manda es el de la emisión** (`IssueInvoiceHandler.BuildNewAsync`):

1. el pedido, con las precondiciones de la marca manual (`order.order.not_found` y las de Quotations);
2. la empresa de la cuenta de cobro → `invoice.no_company`;
3. la conexión con que factura esa empresa (la asignación vigente) → `invoice.no_connection`;
4. lo que decide el proveedor con esa conexión: la moneda → `invoice.currency_unsupported`; la conexión sin configuración →
   `invoice.no_connection`;
5. sólo la disponibilidad: las credenciales de la conexión → `connection_unavailable`.

Motivo para elegir este orden y no el de la vista previa: la moneda que se puede facturar **es del proveedor** (hoy sólo Siigo dice
«COP»), así que no se puede preguntar antes de saber qué proveedor y qué conexión factura. Invoicing no puede comprobar la moneda antes
de la empresa sin nombrar una moneda de un proveedor, y CA-5 de la rebanada 2 (`InvoicingSourceNeverNamesSiigo`) lo prohíbe en espíritu.
El mismo orden lo tendrán que seguir la disponibilidad y la vista previa neutras de la tarjeta 503 (ver «Choques con 503»).

**Cambios en Siigo (Application, servicio público `SiigoInvoicingOperations` y soporte interno `SiigoInvoiceSupport`):**

- `SiigoInvoicingOperations` es la **única** copia de la moneda soportada y de la carga de la configuración por conexión. Un método
  privado (`LoadSettingsAsync`, nombre al criterio del implementador) hace moneda → configuración y lo usan:
  - `PrepareAsync(Guid tenantId, Guid connectionId, Guid orderId, IReadOnlyList<SiigoPaymentOverride> payments, SiigoPreparationMode mode, CancellationToken ct)`
    — la de hoy, sin cambio de firma: carga el pedido y delega en la nueva sobrecarga.
  - `PrepareAsync(Guid tenantId, Guid connectionId, SiigoInvoiceInput input, IReadOnlyList<SiigoPaymentOverride> payments, SiigoPreparationMode mode, CancellationToken ct)`
    — **nueva**: la misma preparación con el pedido ya leído (la vista previa ya lo tiene; no se lee dos veces).
  - `Task<SiigoPreparationRefusal?> RefusalOfAsync(Guid tenantId, Guid connectionId, SiigoInvoiceInput input, CancellationToken ct)`
    — **nueva**: sólo moneda y configuración, sin armar ni escribir; `null` si ninguna rechaza. La usa la disponibilidad, que no arma
    (`SiigoInvoiceAvailability.cs` 18-23: lo que no es de la conexión no se evalúa ahí).
- `SiigoInvoiceSupport.LoadAsync` y `SiigoInvoicingContext` **salen**. Entran:
  - `internal sealed record SiigoInvoiceTarget(SiigoInvoiceInput Input, Guid ConnectionId)`;
  - `SiigoInvoiceSupport.ResolveTargetAsync(ISiigoOrderSource orders, ISiigoCompanyAssignments assignments, Guid tenantId, Guid orderId, CancellationToken ct)`
    — pedido (`order.order.not_found`) → empresa (`siigo.invoice.no_company`) → `FindConnectionOfCompanyAsync` (`siigo.invoice.no_connection`),
    los dos como `SiigoDomainException` (422), igual que hoy. La comprobación de la empresa se queda aunque hoy ningún pedido guardado
    llegue sin ella (§1, ítem 1): el puerto `ISiigoOrderSource` la admite nula y la emisión (`IssueInvoice.cs` 201) la comprueba igual;
  - `SiigoInvoiceSupport.Refuse(SiigoPreparationRefusal reason)` → `SiigoDomainException` con `siigo.invoice.currency_unsupported` o
    `siigo.invoice.no_connection` (`NotConfigured`), la misma traducción que hace `IssueInvoiceHandler` 231-234 con los códigos de
    Invoicing. Con esto, `SiigoInvoiceSupport` ya no conoce la moneda ni el repositorio de configuración.
- `PreviewSiigoInvoiceHandler`: autoriza → `ResolveTargetAsync` → `operations.PrepareAsync(…, input, [], SiigoPreparationMode.Check)` →
  `Refused` lanza con `Refuse`; si no lo es, anota la ciudad del exterior (`SiigoForeignCityAnnotation.AnnotateAsync`, como hoy) y
  devuelve el DTO de `Ready`/`NotReady`/`TotalsMismatch` igual que hoy. La anotación queda en el handler, **después** de saber que no es
  un rechazo: hoy también corre sólo cuando `LoadAsync` pasó moneda y configuración, y el resultado del armado no depende de ella (el
  armador lee `input.BilledParty.UnlinkedCity`, no la bandeja). Deja de recibir `ISiigoSettingsRepository`; recibe
  `SiigoInvoicingOperations`.
- `SiigoInvoiceAvailabilityHandler`: autoriza → tanda en cola (como hoy) → `ResolveTargetAsync` → `RefusalOfAsync` → credenciales.
  Atrapa `SiigoDomainException` con `no_company`/`no_connection` de `ResolveTargetAsync` y traduce el `SiigoPreparationRefusal` a su
  código sin excepción. Deja de recibir `ISiigoSettingsRepository`; recibe `SiigoInvoicingOperations`.

**Lo que no cambia:** la emisión (`IssueInvoiceHandler`, `SiigoInvoicingProvider.PrepareAsync`), los códigos (todos existen hoy en
`SiigoErrorCodes` e `InvoicingErrorCodes`), el armador (`SiigoInvoiceBuilder` conserva su propio faltante `currency_unsupported`: es una
función pública probada sola en `SiigoInvoiceBuilderTests`, y por `PrepareAsync` nunca llega a dispararse porque el rechazo va antes).

**Fuera de CA-1, a propósito:** con la empresa asignada a **otro** proveedor de facturación, la vista previa y la disponibilidad viejas
responden `no_connection` (sólo ven la asignación de Siigo, `SiigoCompanyAssignments` filtra por su clave) y la emisión factura con ese
otro proveedor. Hoy no pasa (Siigo es el único proveedor registrado en producción) y las rutas neutras de la 503 resuelven con la
asignación de cualquier proveedor. Las rutas `/siigo-invoice` son de Siigo y se retiran en la 511.

### Contratos que cambian (se registran; no piden aprobación, decisión del owner del 2026-12-06)

| Ruta (ya existe) | Pedido | Antes | Después |
| --- | --- | --- | --- |
| `GET /api/v1/tenants/{tenantId}/orders/{orderId}/siigo-invoice/availability` | en USD, empresa sin conexión asignada | `200`, `reason: "siigo.invoice.currency_unsupported"` | `200`, `reason: "siigo.invoice.no_connection"` |
| `GET /api/v1/tenants/{tenantId}/orders/{orderId}/siigo-invoice/preview` | en USD, empresa sin conexión asignada | `422 siigo.invoice.currency_unsupported` | `422 siigo.invoice.no_connection` |

El pedido en USD con la cuenta de cobro sin empresa cambiaría igual (a `no_company`), pero no es alcanzable (§1, ítem 1): no se registra
como contrato que cambia ni lleva evidencia.

Ningún campo ni status nuevo; los códigos ya están en el diccionario del frontend (`qep-frontend` en `develop`:
`src/features/siigo/utils/siigo-errors.ts` 69-73). **No hace falta tarjeta `[frontend]`.** La emisión (ítem de la tanda) no cambia.

### Pendiente 2 (CA-2): los dos `Check` quedan, cada uno con quien lo usa

- `SiigoPreparationMode.Check` pasa a tener consumidor: `PreviewSiigoInvoiceHandler` (arriba). Su contrato no cambia (no escribe en
  Siigo ni en la bandeja; `PrepareIssueAnnotatesAnUnlinkedForeignCityButCheckDoesNot` y `PrepareCheckNeverWritesInSiigo` siguen como
  están): la vista previa anota la ciudad por su cuenta, como hoy.
- `InvoicePreparationMode.Check` (puerto) **se queda**: es el modo de la vista previa neutra `GET …/electronic-invoices/preview` de la
  tarjeta 503, que la está construyendo ahora sobre el puerto («mismo cuerpo y comportamiento» que `/siigo-invoice/preview`). Quitarlo
  aquí obligaría a la 503 a volver a meterlo en `InvoicingProviderContracts.cs` y en la traducción de `SiigoInvoicingProvider`, los dos
  archivos donde más choca. Una prueba de integración por la composición real fija qué promete el modo a su consumidor (paso 1.3) y su
  resumen nombra la vista previa neutra; si la 503 termina sin usarlo, la 503 lo quita junto con esa prueba (queda dicho en
  `.claude/rules/invoicing.md`).

### Pendiente 3 (CA-2): los alias que nadie consulta salen

`InvoicingRegistration.AddInvoicingModuleAdapters` deja **sólo** `InvoicingAccessAlias(InvoicingPermissions.InvoiceIssue,
SiigoPermissions.InvoiceIssue)` y `InvoicingModuleAlias(ModuleKeys.Siigo)`. Salen los de `SettingsManage` y `CallsRead`.

Por qué quitar y no dejar: un alias registrado sin consumidor es exactamente el riesgo de la tarjeta (el día que alguien llame a la
sobrecarga con alias para la configuración, `siigo.settings.manage` abriría reasignar proveedores sin que nadie lo decida). La
asignación ya usa a propósito la sobrecarga sin alias. Lo que queda vivo hasta la 511 es en la **otra** dirección y no se toca: las
rutas `/siigo…` aceptan los permisos `invoicing.*` (`SiigoAuthorization`, `SiigoRegistration`, tarjeta 500). La tarjeta 509 (llamadas
fallidas, rebanada 6) decide si su ruta neutra necesita el alias de `calls.read`; si lo necesita, lo registra con su caso de uso y su
prueba (queda escrito en `.claude/rules/invoicing.md`). La 503 sólo usa `invoicing.invoice.issue`, que se queda.

### Pendiente 4 (CA-3): dos copias de cada una, y por qué

**Paginado (`InvoiceBatchPaging` y `SiigoCallFailurePaging`): se quedan las dos.**

- El patrón del repo es una clase de paginado **por módulo** (`ApiKeyRequestPaging`, `CustomerPaging`, `CustomerAnomalyPaging`,
  `ProductPaging`, `CityOperatorInput`…); no hay paginado común en `BuildingBlocks`. Invoicing y Siigo no se pueden ver
  (`SiigoLayerTests.SiigoDoesNotReferenceInvoicing`, `InvoicingLayerTests`).
- Juntarlas exigiría una pieza nueva en `BuildingBlocks` (cambio de patrón) para una duplicación que se va sola: las llamadas fallidas
  pasan a Invoicing en la 509 y la ruta vieja se retira en la 511; entonces `SiigoCallFailurePaging` desaparece o queda una sola en
  Invoicing.
- Se escribe en los dos `<summary>`: `SiigoCallFailurePaging` (hoy dice «las fallas y las tandas», ya falso: la lista de tandas la pagina
  Invoicing) y `InvoiceBatchPaging`.

**Reglas de pago (`InvoicePaymentInputRules` y `SiigoPaymentChoiceRules`): se quedan las dos, y una prueba exige que acepten lo mismo.**

- No son la misma regla de contrato: la de Siigo da las claves del 422 de la ruta vieja (`payments[0].siigoPaymentTypeId`, spec de la
  rebanada 2, «Se queda en Siigo») y la de Invoicing las del cuerpo neutro (`providerPaymentTypeId`). Una sola copia obligaría a
  traducir las claves del mapa `errors` en el gateway (más pegamento que se va en la 511) o a que un módulo vea al otro.
- El riesgo real de dos copias es que se separen: la ruta vieja valida con la de Siigo y el gateway vuelve a validar con la de
  Invoicing, así que si la de Invoicing fuera más estricta, la ruta vieja respondería un 422 con la clave neutra. Hoy coinciden
  (`SiigoSettings.IdMaxLength` = 50 = `InvoicePaymentInput.ProviderPaymentTypeIdMaxLength`; mismo `IsKind`; `ProofId` no vacío). La
  prueba de paridad del paso 2.2 lo amarra; el `<summary>` de `SiigoPaymentChoiceRules` lo dice y nombra la prueba.

### Pendiente 5 (CA-4): el doble paso se va con la 511; aquí queda escrito dónde

Hoy cada ruta vieja autoriza dos veces (fachada de Siigo: `SiigoInvoiceSupport.AuthorizeAsync`; caso de uso de Invoicing:
`InvoiceSupport.AuthorizeAsync`) y valida dos veces el cuerpo. Es el diseño de la rebanada 2 y **no se cambia ahora**:

- Quitar la autorización de la fachada y dejar su validador cambiaría el orden de las respuestas (un usuario sin permiso con un cuerpo
  malo recibiría 422 en vez de 403). Quitar los dos haría que el 422 saliera con las claves neutras. Las dos cosas son contrato de la
  ruta vieja.
- La retirada de la 511 (https://trello.com/c/S4DrND1u) borra las fachadas, `ISiigoInvoicing` y `SiigoInvoicingGateway`; las rutas
  neutras de la 503 despachan directo a los casos de uso de Invoicing, que autorizan una vez.

CA-4 se verifica en la 511. Lo que entrega esta tarjeta para que no se pierda:

1. `.claude/rules/invoicing.md` gana la lista de lo que se retira **junto** (las diez fachadas que reciben `ISiigoInvoicing`
   —`SiigoInvoiceAvailabilityHandler`, `GetSiigoInvoicesHandler`, `StampSiigoInvoiceHandler`, `ResolveSiigoInvoiceHandler`,
   `ConfirmSiigoAnnulmentHandler`, `GetSiigoInvoicePdfHandler`, `SendSiigoInvoiceWhatsAppHandler`, `CreateSiigoInvoiceBatchHandler`,
   `GetSiigoInvoiceBatchHandler`, `ListSiigoInvoiceBatchesHandler`—, `ISiigoInvoicing`, `SiigoInvoicingGateway`, `SiigoLegacyCodes`,
   `SiigoPaymentChoiceRules` y los validadores viejos, y los alias de `InvoicingAccess`), con la regla «una ruta nueva no pasa por una
   fachada que autorice antes que el caso de uso».
2. La sesión que cierre esta rama comenta en la tarjeta 511 el criterio y esa lista (paso 3.2).

### Pendiente 6 (CA-5): el `Down` se frena antes de tocar nada

`MoveInvoicesFromSiigo.RevertSql` pasa a un bloque `DO $$ … $$` que **antes** de cualquier `DROP`/`RENAME`/`SET SCHEMA`:

- cuenta `invoicing.invoices` con `provider_key <> 'siigo'` y, si hay alguna, `RAISE EXCEPTION 'Hay % facturas de otro proveedor de
  facturación: el rollback las dejaría como de Siigo. Resuélvelo a mano antes de revertir.'` (texto al criterio del implementador, con el
  conteo);
- cuenta `invoicing.invoice_batch_items` con `status IN ('Pending', 'Sending')` y, si hay, aborta igual: es la misma guarda del `Up`, por el
  mismo motivo al revés (un ítem abierto creado después del `Up` guarda `payments_json` con `providerPaymentTypeId`, y el código viejo lo
  leería como `SiigoPaymentChoice` sin `SiigoPaymentTypeId`).

Con las guardas en verde, el resto del `RevertSql` corre igual que hoy. El literal `'siigo'` es legal ahí: `InvoicingSourceNeverNamesSiigo`
excluye `Persistence/Migrations/`. Cambiar el texto de un `Down` ya mergeado es seguro: EF no guarda el `Down` en el historial, y esta
migración está en `develop`, no en `main`. El `Up` **no se toca**.

### Pendiente 7 (CA-6): la clave nueva en el harness de Coordinadora

`CoordinadoraApiHarness.QepApiFactory` fija `Invoicing:Batches:PollSeconds` en `3600` (la sección que lee `InvoiceBatchOptions.SectionName`).
Con la clave vieja el worker de tandas del host de Coordinadora consulta cada 5 s durante sus pruebas. Otros harnesses que no fijan
ninguna de las dos (Shopify, Pipeline, Messaging, Automations) **no** se tocan: no son de esta tarjeta y no tenían la clave vieja.

### Choques con la tarjeta 503 (rama `feature/electronic-invoices-routes`, en paralelo)

| Archivo | Esta tarjeta | 503 (por su contrato) | Cómo se evita el choque |
| --- | --- | --- | --- |
| `InvoicingProviderContracts.cs`, `SiigoInvoicingProvider.cs` | no se tocan | probablemente sí (vista previa por el puerto) | `Check` se queda; la prueba del paso 1.3 entra por la composición, no por esos archivos |
| `InvoicingRegistration.cs` | quita dos líneas (63-64) | registra casos de uso nuevos en `AddInvoicingModule` | métodos distintos; un choque sería de contexto, trivial |
| `Batches/InvoiceBatches.cs` | sólo el `<summary>` de `InvoiceBatchPaging` | puede tocar DTO de la tanda (`provider`) | una línea; si choca, gana lo de la 503 y se reescribe el `<summary>` |
| `IssueInvoice.cs` | no se toca | puede tocarlo | — |
| `.claude/rules/invoicing.md` | regla del orden, alias, lista de la 511 | puede sumar reglas | secciones distintas |

**Lo que la 503 tiene que heredar (va en `.claude/rules/invoicing.md`):** la disponibilidad y la vista previa neutras usan el orden del
§2 (pedido → empresa → asignación → proveedor) y el `Check` del puerto. Si la 503 se mergea antes, esta rama trae `develop` y vuelve a
correr el paso 1.1: el criterio es sobre las rutas viejas, y las nuevas tienen su propio criterio en la 503 («las rutas viejas y las
nuevas dan el mismo resultado sobre el mismo pedido»).

### Alternativas descartadas

- **Camino corto para CA-1: invertir el orden de la emisión** (moneda antes que empresa) para igualarla a la vista previa. Invoicing
  tendría que saber la moneda de un proveedor antes de elegirlo (o preguntar al «proveedor por defecto»), y el código que viaja con
  un pedido sin empresa sería de Siigo aunque el tenant use otro.
- **Camino corto para CA-1: reordenar `SiigoInvoiceSupport.LoadAsync` y dejar su copia de moneda y configuración.** Cumple el criterio
  hoy pero deja las dos copias que la tarjeta nombra: la próxima regla de moneda se cambiaría en una y no en la otra.
- **Que la vista previa vieja despache a Invoicing** (como las demás fachadas). No hay caso de uso de vista previa en Invoicing todavía:
  lo crea la 503. Hacerlo aquí es construir la mitad de la 503 en otra rama.
- **Que `Check` anote la ciudad del exterior** (para que la vista previa no la anote a mano). Cambia la promesa del modo («no escribe
  nada») que la 503 va a usar y el caso de dos pruebas que existen.
- **Quitar `InvoicePreparationMode.Check` del puerto.** Choca con la 503 en los dos archivos que más va a tocar y la obliga a volver a
  meterlo.
- **Dejar los alias de `settings.manage` y `calls.read` con una prueba que los describa.** La prueba explicaría un permiso que no abre
  nada; es el riesgo que la tarjeta pide cerrar.
- **Un paginado común en `BuildingBlocks`** o **una regla de pago parametrizada** compartida por los dos módulos: pieza nueva (cambio de
  patrón) para duplicaciones que se van con la 509 y la 511.
- **Quitar ahora la autorización de las fachadas** (CA-4): cambia el orden 403/422 de la ruta vieja, ver Pendiente 5.
- **Prueba de arquitectura que cierre la lista de consumidores de `ISiigoInvoicing`.** Nace verde sin RED posible y no prueba CA-4 (que
  es sobre la 511); la lista escrita en la regla y en la tarjeta 511 cumple lo mismo sin una prueba más en `ArchitectureTests`.
- **Guardas sólo por `provider_key`** en el `Down`: deja pasar el ítem abierto con la forma nueva de `payments_json`, el mismo daño por
  otro lado.

## 3. Código a imitar

| Pieza | Imitar |
| --- | --- |
| Sobrecarga de `PrepareAsync` con el pedido leído y `RefusalOfAsync` | `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoicingOperations.cs` (`PrepareAsync`, 138-185) |
| `SiigoInvoiceTarget`, `ResolveTargetAsync`, `Refuse` | `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoiceSupport.cs` (`LoadAsync`, 27-55) |
| Traducción de un rechazo a código | `src/Modules/Invoicing/Modules.Invoicing.Application/Invoices/IssueInvoice.cs` 226-236 |
| Prueba de integración que compara rutas y deja evidencia | `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoInvoicingCompatibilityApiTests.cs` (`TheEmissionReadsTheAssignmentOfInvoicingNotTheMirror`, 279-301, y `ApiEvidence.WriteAsync`, 340) |
| Quitar la asignación sin pasar por la ruta | el `UPDATE invoicing.company_providers` de esa misma prueba (285-288) |
| Empresa con una cuenta en USD por la API | `CreateCompanyAsync` de `tests/Modules/Ai/Modules.Ai.IntegrationTests/AgentsApiTests.cs` (752: `bankAccounts` con `currency` por cuenta) |
| Producto con precio en USD por la API | `prices = new Dictionary<string, decimal> { ["COP"] = …, ["USD"] = … }` de `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/CurrenciesInUseApiTests.cs` (42) |
| Pruebas unitarias de las operaciones de Siigo | `tests/Modules/Siigo/Modules.Siigo.UnitTests/SiigoInvoicingOperationsTests.cs` (`Harness`, `PrepareRefusesAnOrderThatIsNotInPesos`) |
| Prueba de la composición de `InvoicingAccess` | `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/InvoicingAccessTests.cs` y `tests/Bootstrapper/Bootstrapper.UnitTests/InvoicingBatchItemInvokerTests.cs` |
| Prueba que cruza validadores de los dos módulos | `tests/Bootstrapper/Bootstrapper.UnitTests/SiigoInvoicingGatewayTranslationTests.cs` (Bootstrapper ve los dos) |
| Guardas que abortan en SQL | `MoveSql` en `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/Migrations/20261215212141_MoveInvoicesFromSiigo.cs` |
| Pruebas de la migración | `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoiceMoveMigrationTests.cs` (`AnOpenBatchItemAbortsTheMoveAndChangesNothing`, `RevertingReturnsEveryRowToSiigo`) |
| Leer una opción del host de prueba | `factory.Services.CreateAsyncScope()` + `GetRequiredService` en `SiigoInvoicingHarness.ConfigureSettingsAsync` (`tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoInvoicingHarness.cs` 215) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: el `Up` de una migración nunca borra datos (aquí no se toca ningún `Up`; el `Down` sólo gana guardas que
  abortan); antes del merge se revisan los `Up` nuevos (ninguno) y se informa al owner; TDD con RED y GREEN literales; no inventar
  (todos los códigos existen); la autoridad es el código; commits con `Session:` y `Co-Authored-By:`; nada a `main`, nada de push;
  specs y contratos no piden aprobación (el cambio de código de las dos rutas se registra en el cierre).
- `CLAUDE.md` § Convenciones del backend: BFF (la disponibilidad sigue dando el motivo en `reason`, sin excepción); aislamiento de
  tenant en doble capa (no cambia: la fachada y el caso de uso siguen autorizando hasta la 511); ningún status a mano (los 422 siguen
  saliendo de `SiigoDomainException` por `ApiExceptionHandler`); un permiso nuevo necesita sus dos mitades (no se crea ninguno; se quitan
  dos alias, no permisos ni políticas).
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición; `dotnet build | tail` esconde el exit code; rutas
  absolutas del worktree y `git status --short` también en el checkout principal; `Api.exe` bloquea la integración.
- `CLAUDE.md` § Ejecución de planes por bloques y § Verificación: tres bloques, un implementador cada uno, commit por tarea, integración
  filtrada por nombre; la clase completa una vez por bloque; el gate (`.\scripts\test-feature.ps1`) lo corre quien cierra la rama. Kiri
  con `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `.claude/rules/invoicing.md`: «`Invoicing` no nombra a un proveedor» (el literal `'siigo'` sólo en la migración); «la asignación de una
  empresa y la emisión se serializan… reanudar, la vista previa y la disponibilidad no lo toman» (la vista previa y la disponibilidad
  siguen sin tomar el candado compartido); «La equivalencia con Siigo … es transitoria hasta la rebanada 7 y se quita junta»;
  «`invoicing.invoices` es el registro de un documento legal… su `Down` no se corre salvo el rollback manual de la ventana»; § Pruebas:
  «los harness fijan `Invoicing:Batches:PollSeconds` en 3600».
- `.claude/rules/siigo.md`: «Ciudades del exterior: resolver es lectura, anotar es escritura, y sólo la vista previa y la emisión
  escriben» (la vista previa sigue anotando; la disponibilidad sigue sin recibir el puerto; `TheAvailabilityCheckNeverAnnotates` en
  verde).
- `.claude/rules/build-y-despliegue.md`: la migración no se regenera ni se renombra; sólo cambia el texto del `Down`.
- `.claude/rules/pruebas-y-entorno-local.md`: lógica en `*.UnitTests`; Postgres sólo para base o HTTP.
- `qcode-dev-ai/docs/atajos.md` (plugin 0.36.0): camino largo; pruebas sin tautologías, sin acoplarse a la implementación y con dobles
  sólo en los bordes (`ISiigoApi`, `FakeSiigoApi`, los puertos de Siigo hacia otros módulos como en las pruebas vecinas).
- `qcode-dev-ai/docs/evidencia.md` (plugin 0.36.0): los `.json` en `TestResults/evidencia/`, con `{ prueba, peticion, respuesta }`, sólo
  datos de seed (`tests/Shared/ApiEvidence.cs` ya cumple el contrato).

## 5. Archivos

Producción:

- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoicingOperations.cs` (cambia): única copia de moneda y configuración;
  sobrecarga de `PrepareAsync` con el pedido leído; `RefusalOfAsync`.
- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoiceSupport.cs` (cambia): sale `LoadAsync`/`SiigoInvoicingContext` y su
  `SupportedCurrency`; entran `SiigoInvoiceTarget`, `ResolveTargetAsync` y `Refuse`.
- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/PreviewSiigoInvoice.cs` (cambia): resuelve con `ResolveTargetAsync` y prepara con
  `SiigoPreparationMode.Check`.
- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoiceAvailability.cs` (cambia): resuelve con `ResolveTargetAsync` y
  `RefusalOfAsync`; el `<summary>` dice el orden.
- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoiceBatches.cs` (cambia): `<summary>` de `SiigoPaymentChoiceRules` con el
  porqué de la segunda copia y el nombre de la prueba de paridad.
- `src/Modules/Siigo/Modules.Siigo.Application/CallFailures/ListSiigoCallFailures.cs` (cambia): `<summary>` de `SiigoCallFailurePaging`
  (sólo las fallas; por qué no se junta con la de Invoicing).
- `src/Modules/Invoicing/Modules.Invoicing.Application/Batches/InvoiceBatches.cs` (cambia): `<summary>` de `InvoiceBatchPaging` (por qué
  hay otra copia y cuándo se va), sin nombrar al proveedor.
- `src/Bootstrapper/Registration/InvoicingRegistration.cs` (cambia): salen los alias de `SettingsManage` y `CallsRead`; el comentario dice
  quién usa los que quedan.
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/Migrations/20261215212141_MoveInvoicesFromSiigo.cs` (cambia):
  `RevertSql` con las dos guardas antes de revertir; su `<summary>` las nombra.

Registro (sólo si hace falta): `src/Bootstrapper/Registration/SiigoRegistration.cs` no debería cambiar (`SiigoInvoicingOperations` ya está
registrado: lo usa `SiigoInvoicingProvider`); el implementador lo confirma.

Pruebas:

- `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoInvoicingCompatibilityApiTests.cs` (cambia): el `[Theory]` de CA-1 con su
  evidencia; la prueba del `Check` del puerto.
- `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoInvoicingHarness.cs` (cambia): `ArrangeAsync` admite la moneda del pedido
  (`currency = "COP"` por defecto: ninguna prueba existente cambia) y la pasa a la empresa, al producto y a la cuenta de cobro del
  `POST /orders`.
- `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoApiHarness.cs` (cambia): `CreateCompanyAsync` admite la moneda de su cuenta
  (`"COP"` por defecto) y `CreateProductAsync` un precio en USD opcional (`null` por defecto: sin él, el producto sale como hoy).
- `tests/Modules/Siigo/Modules.Siigo.UnitTests/SiigoInvoicingOperationsTests.cs` (cambia): pruebas de `RefusalOfAsync` y de la sobrecarga.
- `tests/Modules/Siigo/Modules.Siigo.UnitTests/SiigoInvoiceTargetTests.cs` (nuevo): el orden de `ResolveTargetAsync`.
- `tests/Bootstrapper/Bootstrapper.UnitTests/InvoicingAccessRegistrationTests.cs` (nuevo): qué alias registra la composición.
- `tests/Bootstrapper/Bootstrapper.UnitTests/PaymentChoiceRulesParityTests.cs` (nuevo): las dos reglas de pago aceptan y rechazan lo mismo.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoiceMoveMigrationTests.cs` (cambia): las dos guardas del `Down`.
- `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraApiHarness.cs` (cambia): la clave nueva.
- `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraHarnessTests.cs` (nuevo): el host de Coordinadora no
  corre el worker de tandas.

Documentación:

- `.claude/rules/invoicing.md` (cambia): el orden de las precondiciones (para la 503), quién usa cada `Check`, alias que quedan y quién
  decide el de `calls.read`, la lista de lo que la 511 retira junto.
- `.claude/rules/siigo.md` (cambia, una línea): la vista previa y la disponibilidad resuelven con `ResolveTargetAsync` y comparten con la
  emisión la moneda y la configuración de `SiigoInvoicingOperations`.

## 6. Pasos

Tres bloques, un implementador cada uno, en orden; cada tarea es un commit. RED de compilación con la salida del build, sin
contenedores; integración filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`, `-e DOCKER_HOST=npipe://./pipe/kiri`); la
clase completa una vez al final del bloque. Datos de prueba sólo del harness y del seed (nombres inventados, NIT 900123456), nunca datos
reales. `send_to_dian` nunca se prende.

### Bloque 1: mismo código en las tres (CA-1) y los dos `Check` con dueño (CA-2)

**Tarea 1.1: la prueba de CA-1, en rojo.** Primero, el pedido en USD **por las APIs**, como el resto del mundo del harness. La API lo
exige así (verificado en el código): con banco y número, la moneda del pedido es la de la cuenta de cobro (`Order.cs` 111) y la cuenta
tiene que existir en la empresa con esa moneda (`QuotationBillingAccountVerifier`, si no `quotation.billing.account_not_found`); sin
banco ni número, la moneda del request se ignora y manda la por defecto del tenant (`QuotationBillingAccountResolver`); y cada línea
necesita precio en la moneda del pedido (`QuotationProductPricingResolver` 141, si no `quotation.item.product_price_unavailable`). Así que:

- `SiigoApiHarness.CreateCompanyAsync` gana `string currency = "COP"` para su única cuenta (la API de empresas acepta cuentas en USD:
  `AgentsApiTests.CreateCompanyAsync`);
- `SiigoApiHarness.CreateProductAsync` gana `decimal? priceUsd = null`, que suma `["USD"]` a `prices`;
- `SiigoInvoicingHarness.ArrangeAsync` gana `string currency = "COP"`: crea la empresa con una cuenta en esa moneda, el producto con
  precio en USD cuando la moneda es USD (un valor inventado, p. ej. `3.25m`), y manda `billingAccount.currency = currency`. La
  configuración de Siigo vincula esa cuenta como hoy (`BankAccountKey.Normalize` del `CompanyRef`).

Con los valores por defecto ninguna prueba existente cambia. Si un paso del armado (crear el pedido, `mark-paid`) rechaza el pedido en
USD, el implementador se detiene y lo reporta con el código: **no** se cambia la moneda por SQL (§7). Después, en
`SiigoInvoicingCompatibilityApiTests`:

```csharp
[Theory]
[InlineData("NoConnection", "siigo.invoice.no_connection")]
[InlineData("Currency", "siigo.invoice.currency_unsupported")]
public async Task AvailabilityPreviewAndIssueAnswerTheSameCodeForTheSameOrder(string shape, string expected)
```

- `NoConnection`: pedido en USD con empresa, y la asignación quitada con el `UPDATE invoicing.company_providers` de
  `TheEmissionReadsTheAssignmentOfInvoicingNotTheMirror`.
- `Currency`: pedido en USD con empresa asignada y configurada (el control: hoy ya da el mismo código en las tres).

No hay fila «sin empresa»: un pedido guardado siempre la tiene (§1, ítem 1). Ese orden (empresa antes que moneda) lo fija la unitaria
`SiigoInvoiceTargetTests.TheCompanyAndItsConnectionAreCheckedBeforeTheCurrency` de la 1.2, por el puerto que sí lo admite.

Afirma, para el mismo pedido: `GET …/availability` → `available: false` y `reason == expected`; `GET …/preview` → `422` y `code ==
expected`; `RunBatchOfOneAsync` → ítem `Skipped` con `errorCode == expected`; y ninguna fila en `invoicing.invoices`. El valor esperado
es el literal de la tabla (sale del orden del §2, no de la implementación).

**Evidencia:** en el caso `NoConnection` (el único contrato que cambia) la prueba
`AvailabilityPreviewAndIssueAnswerTheSameCodeForTheSameOrder` deja, con `ApiEvidence.WriteAsync` (`tests/Shared/ApiEvidence.cs`,
contrato `{ prueba, peticion, respuesta }` de `qcode-dev-ai/docs/evidencia.md`, en `<raíz>/TestResults/evidencia/`):

- `siigo_invoice_availability_usd_no_connection.json`
- `siigo_invoice_preview_usd_no_connection.json`

Las peticiones se mandan como `HttpRequestMessage` para poder pasarlas a `ApiEvidence.WriteAsync` (precedente: la misma clase, línea 340).

RED esperado (filtrado por el nombre de la prueba, con contenedores porque no es de compilación): `NoConnection` falla en la
disponibilidad y en la vista previa con `siigo.invoice.currency_unsupported` (la emisión ya da `no_connection`); `Currency` pasa. La 1.1 no se commitea en rojo: va en
el mismo commit que la 1.2, y su salida en rojo se guarda literal para el comentario de cierre.

**Tarea 1.2: una sola copia de moneda y configuración, y el orden de la emisión.** Primero, sin base:

- `SiigoInvoicingOperationsTests.RefusalOfChecksTheCurrencyBeforeTheSettings` (`[Theory]`): USD con configuración → `CurrencyUnsupported`;
  USD sin configuración → `CurrencyUnsupported` (la moneda va primero, como en `PrepareAsync`); COP sin configuración → `NotConfigured`;
  COP con configuración → `null`. Y en ninguno se busca ni se crea el cliente (`CustomerSearches` y `CustomersCreated` en 0: es el borde,
  `ISiigoApi`).
- `SiigoInvoicingOperationsTests.PrepareWithTheOrderAtHandGivesTheSameDraftAsByItsId`: con el mismo pedido, la sobrecarga con
  `SiigoInvoiceInput` devuelve un `Ready` con el mismo `Request.Json`, `Total` y `OrderVersion` que la que recibe `orderId` (dos rutas de
  cálculo comparadas, no una constante).
- `SiigoInvoiceTargetTests.TheCompanyAndItsConnectionAreCheckedBeforeTheCurrency` (`[Theory]`, dobles de `ISiigoOrderSource` y
  `ISiigoCompanyAssignments`, los puertos que las pruebas vecinas ya simulan): pedido inexistente → `ResourceNotFoundException`
  `order.order.not_found`; USD con `CompanyId` nulo (el puerto lo admite) → `SiigoDomainException` `siigo.invoice.no_company`; USD con empresa y sin conexión →
  `siigo.invoice.no_connection`; USD con empresa y conexión → devuelve el `SiigoInvoiceTarget` con esa conexión (sin mirar la moneda).
- `SiigoInvoiceTargetTests.EveryRefusalHasTheCodeTheIssueGives`: `Refuse(CurrencyUnsupported)` → `siigo.invoice.currency_unsupported`;
  `Refuse(NotConfigured)` → `siigo.invoice.no_connection` (los literales que `SiigoLegacyCodes` da para los códigos que lanza
  `IssueInvoiceHandler`).

RED: no compila (`RefusalOfAsync`, la sobrecarga, `SiigoInvoiceTarget`, `ResolveTargetAsync` y `Refuse` no existen). Cambio: lo del §2,
Pendiente 1, en `SiigoInvoicingOperations`, `SiigoInvoiceSupport`, `PreviewSiigoInvoiceHandler` y `SiigoInvoiceAvailabilityHandler`.
GREEN: estas pruebas y la de la 1.1 (filtrada), más `SiigoForeignCityInvoiceTests` filtrada por `TheAvailabilityCheckNeverAnnotates` y
por las de la vista previa (la anotación sigue igual).

**Tarea 1.3: el `Check` del puerto tiene una prueba que dice quién lo usa (CA-2).** Primero, en `SiigoInvoicingCompatibilityApiTests`:

- `ACheckPreparationThroughTheProviderPortNeverWritesInSiigo`: con el mundo de siempre (cliente inexistente en `FakeSiigoApi`), resuelve
  del host el `IInvoicingProvider` cuya `Key` es la de la asignación del mundo y llama `PrepareAsync` con `InvoicePreparationMode.Check`;
  afirma `InvoicePreparation.Ready` con un borrador del pedido y que `FakeSiigoApi` no recibió ninguna petición a `/v1/customers` (el
  borde). Su `<summary>` dice que es la promesa del modo para la vista previa neutra de la tarjeta 503.
- `ThePreviewNeverWritesInSiigo`: `GET …/preview` del mismo mundo, `200`, y ninguna petición a `/v1/customers` (fija que la vista previa
  ahora pasa por `Check` sin cambiar lo que promete).

Son **pruebas de caracterización**: fijan una promesa que el código ya cumple (la 1.2 no la cambia), así que nacen verdes y no hay RED
honesto que mostrar; su evidencia es la corrida verde. Cambio: ninguno de producción; el `<summary>` de `InvoicePreparationMode.Check`
**no** se toca (es de la 503).

Cierre del bloque: la clase completa `SiigoInvoicingCompatibilityApiTests` una vez, y `SiigoInvoiceApiTests` filtrada por
`availability` y `preview`.

### Bloque 2: alias (CA-2), copias (CA-3), `Down` (CA-5) y harness (CA-6)

**Tarea 2.1: sólo queda el alias que alguien consulta.** Primero `InvoicingAccessRegistrationTests.OnlyTheIssuePermissionAcceptsTheOldOne`
(Bootstrapper.UnitTests): arma `new ServiceCollection()` con `AddInvoicingModule()` y `AddInvoicingModuleAdapters()` (Bootstrapper ve
los internos), resuelve `InvoicingAccess` y afirma:

- `Accepted(InvoicingPermissions.InvoiceIssue)` es `["invoicing.invoice.issue", "siigo.invoice.issue"]`;
- `Accepted(InvoicingPermissions.SettingsManage)` es sólo `["invoicing.settings.manage"]`;
- `Accepted(InvoicingPermissions.CallsRead)` es sólo `["invoicing.calls.read"]`;
- `AcceptedModules` es `invoicing` y `siigo`.

Su `<summary>` nombra a los que consultan el que queda: `InvoiceSupport.AuthorizeAsync` (facturas y tandas) e `InvoicingBatchItemInvoker`.
RED: falla en la segunda y la tercera aserción (hoy traen el permiso de Siigo). Cambio: quitar las líneas 63-64 de
`InvoicingRegistration.cs` y dejar el comentario de las que quedan. GREEN: la prueba; además, filtradas, `InvoicingAccessTests`,
`InvoicingBatchItemInvokerTests` y en `SiigoInvoicingCompatibilityApiTests` las de permisos viejos y nuevos (deben seguir verdes: la otra
dirección no cambia).

**Tarea 2.2: las dos reglas de pago aceptan lo mismo (CA-3).** Primero `PaymentChoiceRulesParityTests.TheOldAndTheNewRulesAgree`
(Bootstrapper.UnitTests, `[Theory]`): para cada caso arma una tanda de un pedido con una forma de pago, valida con
`CreateSiigoInvoiceBatchValidator` y con `CreateInvoiceBatchValidator`, y afirma que **las dos** dan el `IsValid` esperado de la columna
del caso (un literal, no el resultado de una contra la otra):

| Caso | `Kind` | `ProofId` | id de la forma de pago | Esperado |
| --- | --- | --- | --- | --- |
| válida | `null` | uno | `"5101"` | válida |
| de flete | `"Freight"` | uno | `"5101"` | válida |
| tipo desconocido | `"Gift"` | uno | `"5101"` | inválida |
| sin comprobante | `null` | `Guid.Empty` | `"5101"` | inválida |
| sin id | `null` | uno | `""` | inválida |
| id de 50 | `null` | uno | 50 caracteres | válida |
| id de 51 | `null` | uno | 51 caracteres | inválida |

Prueba de caracterización (hoy coinciden): nace verde. Cambio: los tres `<summary>` del §2, Pendiente 4 (`SiigoPaymentChoiceRules`,
`SiigoCallFailurePaging`, `InvoiceBatchPaging`), sin código.

**Tarea 2.3: el `Down` se frena (CA-5).** Primero, en `InvoiceMoveMigrationTests` (misma preparación que `RevertingReturnsEveryRowToSiigo`):

- `RevertingStopsWhenAnotherProviderHasInvoices`: tras el `Up`, inserta por SQL una factura `Created` con `provider_key = 'fake'` (las
  columnas de `invoicing.invoices` que ya siembra la clase); revertir a `InitialInvoicing` lanza `PostgresException` cuyo mensaje trae el
  conteo `1`; después, `invoicing.invoices` sigue existiendo con **todas** sus filas (mismo conteo que antes de intentar), `provider_key`
  sigue ahí y `siigo.invoices` no existe.
- `RevertingStopsWithAnOpenBatchItem`: tras el `Up`, un ítem `Pending` en `invoicing.invoice_batch_items`; revertir lanza y nada cambia.
- `RevertingReturnsEveryRowToSiigo` sigue verde sin tocar sus aserciones (con sólo facturas de Siigo y los ítems cerrados el `Down`
  corre como hoy).

RED (filtrado, con contenedores): las dos nuevas fallan porque hoy el `Down` revierte sin preguntar (la primera deja la factura `fake` en
`siigo.invoices`). Cambio: `RevertSql` como `DO $$ … $$` con las dos guardas antes de lo de hoy. **El `Up` no se toca.**

**Tarea 2.4: el harness de Coordinadora usa la clave nueva (CA-6).** Primero `CoordinadoraHarnessTests.TheHostDoesNotRunTheInvoiceBatchWorker`
(Coordinadora.IntegrationTests, con la base de la clase como sus vecinas): levanta `QepApiFactory`, resuelve
`IOptions<InvoiceBatchOptions>` y afirma `PollSeconds == 3600` (el valor que el harness quiere fijar; sin la clave el host usa 5).
RED: `5`. Cambio: `CoordinadoraApiHarness.cs` 368 → `Invoicing:Batches:PollSeconds`. Si el proyecto no ve `InvoiceBatchOptions` (es
`public` en `Modules.Invoicing.Infrastructure`; llega por la referencia a `src/Api`), el implementador lo confirma en el build.

Cierre del bloque: las clases completas `InvoiceMoveMigrationTests` y `CoordinadoraHarnessTests` una vez, y `Bootstrapper.UnitTests`.

### Bloque 3: documentación y lo que hereda la 503 y la 511

**Tarea 3.1: reglas.** Sin prueba nueva (no hay código de producción). `.claude/rules/invoicing.md`:

- regla nueva en «Puerto y proveedores»: el orden de las precondiciones de la disponibilidad, la vista previa y la emisión (pedido →
  empresa → asignación → proveedor: moneda y configuración → credenciales sólo en la disponibilidad), con
  `AvailabilityPreviewAndIssueAnswerTheSameCodeForTheSameOrder` como la que lo fija; una ruta nueva (la 503) lo sigue;
- `InvoicePreparationMode.Check` es de la vista previa y no escribe en el proveedor (`ACheckPreparationThroughTheProviderPortNeverWritesInSiigo`);
  si nadie lo usa al cerrar la 503, sale con su prueba;
- alias: sólo `invoice.issue` y el módulo; el de `calls.read` lo decide la 509 con su caso de uso;
- la lista de lo que la 511 retira junto (§2, Pendiente 5) y la regla «una ruta nueva no pasa por una fachada que autorice antes que el
  caso de uso»;
- el `Down` de `MoveInvoicesFromSiigo` se frena con facturas de otro proveedor o ítems abiertos.

`.claude/rules/siigo.md`: la línea del §5.

**Tarea 3.2: cierre (lo hace la sesión que cierra la rama, no el implementador).** Además del comentario de cierre en la 520: un
comentario en la tarjeta 511 (https://trello.com/c/S4DrND1u) con CA-4 de esta tarjeta («con las rutas viejas retiradas no queda el doble
paso de autorización») y la lista de la regla. Las dos evidencias de la 1.1 se suben con `evidencia.ps1`. El comentario de cierre dice
que el caso «sin empresa» de la tarjeta no es alcanzable con un pedido guardado y dónde quedó fijado (unitaria de la 1.2).

**Cobertura:** CA-1 → 1.1 (por HTTP, el caso alcanzable), 1.2 (el orden completo, con la empresa nula del puerto); CA-2 → 1.2 (`SiigoPreparationMode.Check` con consumidor), 1.3 (`InvoicePreparationMode.Check`), 2.1
(alias); CA-3 → 2.2 (y lo escrito en los `<summary>` y la regla); CA-4 → 3.1, 3.2 (se verifica en la 511); CA-5 → 2.3; CA-6 → 2.4.

## 7. Atajos prohibidos

- Igualar los códigos **sólo en la vista previa y la disponibilidad reordenando `SiigoInvoiceSupport`** y dejar la segunda copia de la
  moneda (`SupportedCurrency`) o de `FindByConnectionForInvoiceAsync` fuera de `SiigoInvoicingOperations`.
- Cambiar el orden de la emisión, o comprobar la moneda dentro de Invoicing (un `"COP"` en `src/Modules/Invoicing`).
- Un `catch` que convierta cualquier excepción en `reason` de la disponibilidad; sólo los tres códigos de hoy y el rechazo del proveedor.
- Que la vista previa llame a `PrepareAsync` en modo `Issue`, o que la disponibilidad arme o anote la ciudad.
- Cambiar el contrato de `Check` (que escriba) o quitar `InvoicePreparationMode.Check` del puerto.
- Dejar los alias que nadie consulta «por si acaso», o mover la autorización de la asignación a la sobrecarga con alias.
- Juntar las copias con una pieza nueva en `BuildingBlocks`, o borrar una regla de pago y traducir las claves del 422 en el gateway.
- Tocar el `Up` de `MoveInvoicesFromSiigo`, o regenerar la migración, para meter las guardas.
- Una guarda del `Down` que borre o reescriba filas (`DELETE`, `UPDATE provider_key`) en vez de abortar.
- Fijar la clave del harness y no probar que el host la lee (o probar leyendo el archivo fuente del harness).
- Pruebas tautológicas (la paridad comparando un validador contra el otro en vez de contra el literal del caso) o acopladas (contar
  lecturas de `ISiigoOrderSource`).
- Cambiar una aserción de las pruebas existentes de la vista previa, la disponibilidad o `SiigoForeignCityInvoiceTests` para que pase.
- Saltarse el RED donde lo hay, o escribir la prueba después del código.
- Evidencia tomada a mano.
- Armar el pedido en USD con un `UPDATE quotations.orders SET currency = 'USD'`: deja la cuenta de cobro y los precios de las líneas en
  COP, un estado que el dominio no permite (`Order.cs` 111). Tampoco sembrar por SQL un pedido sin empresa (la columna es `NOT NULL`), ni
  un `billing_company_id` que no exista para simularlo.
- Datos reales en un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

Decisiones tomadas en este spec (no se reabren sin motivo escrito): el orden de la emisión manda; moneda y configuración sólo en
`SiigoInvoicingOperations`; la vista previa usa `SiigoPreparationMode.Check` y anota la ciudad por su cuenta; `InvoicePreparationMode.Check`
se queda para la 503; salen los alias de `settings.manage` y `calls.read`; las dos copias de paginado y de reglas de pago se quedan con
su porqué; el doble paso se va con la 511; el `Down` aborta con otro proveedor o con ítems abiertos.

Al criterio del implementador:

- El nombre del método privado que comparten `PrepareAsync` y `RefusalOfAsync`, y si `RefusalOfAsync` devuelve el enum anulable o un
  record.
- Los nombres de los parámetros nuevos del harness y el precio en USD inventado del producto (el pedido en USD sale siempre por las
  APIs, paso 1.1).
- Si la prueba del `Check` del puerto resuelve el proveedor por `IEnumerable<IInvoicingProvider>` filtrando por la clave de la asignación
  o por otro camino de la composición, mientras no construya `SiigoInvoicingProvider` a mano.
- El texto de los `RAISE EXCEPTION` (en español, con el conteo) y de los `<summary>`.
- Si `SiigoInvoiceTargetTests` va en un archivo propio o dentro de una clase vecina de `Modules.Siigo.UnitTests`.

**Requiere autorización del owner** (se registra en el cierre, no bloquea, decisión del 2026-12-06): ninguna prueba de
`tests/ArchitectureTests/` cambia; ninguna referencia nueva entre módulos. El cambio de contrato de las dos rutas viejas (tabla del §2) va
nombrado en el comentario de cierre.

Decisiones abiertas: ninguna. No hay decisión de producto, ningún `Up` cambia, no hay secretos.

Riesgo: bajo (refactor en Siigo detrás de rutas que conservan forma y status; el código cambia sólo para pedidos en USD cuya
empresa no tiene conexión asignada; el `Down` sólo gana guardas que abortan).
