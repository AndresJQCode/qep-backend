# Dos reglas para el nombre visible de un miembro: interna (nombre → correo) y hacia el cliente (sólo nombre)

Tarjeta: Trello `Pe33Ln1e`, «[backend] Unificar los *MemberDirectory: nombre interno (nombre ?? correo) y nombre hacia el
cliente (sólo nombre)». Origen: caso 2 de `90kCT8jL` (merge `3c87238cf`), que quedó fuera por ser decisión de producto.
Rama: `feature/member-name-rules`, desde `develop` `e53fce177`. Sin migraciones, sin contrato HTTP nuevo, sin permiso nuevo.

## 1. Qué y por qué

Pedido literal de la tarjeta:

> **Decisión del owner, 2026-12-13: opción A.**
> Unos 15 adaptadores en `src/Bootstrapper/*MemberDirectory.cs` y `*MemberNames.cs` muestran de forma distinta a un miembro sin
> `Membership.DisplayName`. […]
> 1. **Interna (consola):** `DisplayName ?? correo`.
> 2. **Hacia el cliente** (WhatsApp, PDF, correo al cliente, tienda): sólo `DisplayName`; sin nombre, nunca el correo (texto o
>    vacío según lo que hoy hace cada caso).
>
> - Un helper compartido (p. ej. en Bootstrapper) con las dos reglas, y cada adaptador clasificado en una de las dos.
> - Inventario en el spec: cada adaptador, qué hace hoy, a qué regla pasa y si cambia lo que se ve. Un cambio visible se registra
>   en el cierre.
> - Las etiquetas fijas de hoy («Miembro eliminado», la del miembro sin nombre) se conservan.
> - Pruebas: una por regla y una por adaptador que cambie.

La recomendación que el owner aprobó como «opción A» (comentario en `90kCT8jL`, 2026-12-12, D-2) dice el orden completo:
**`DisplayName` → correo → «Sin nombre» en la consola, y nunca el correo en lo que sale de la empresa.** Por eso la regla
interna conserva la etiqueta fija como último recurso: «las etiquetas fijas se conservan» no choca con «nombre ?? correo»,
se aplica cuando no hay ni nombre ni correo (o cuando el miembro ya no existe).

Verificado en el código (`develop` `e53fce177`):

- El dominio guarda `Membership.DisplayName` recortado o `null` (`Membership.NormalizeDisplayName`,
  `EnsureValidOwnerDisplayName`); las filas heredadas pueden traer `null` (lo dice `PosCashierLookupTests`). Todos los
  adaptadores ya comparan con `string.IsNullOrWhiteSpace`, salvo `QuotationPdfDocumentMapper.AdvisorLabelFor` y
  `QuotationAdvisor.Label`, que usan `??`.
- `StoreMemberDirectory.NamesAsync` sólo lo lee `StoreSettingsComposer` (ajustes de la tienda en la consola). La tienda pública no
  nombra miembros: el spec 2026-12-12 §2.4 lo contaba como «tienda pública» y no lo es.
- `SupportMemberDirectory.NamesAsync` tiene un consumidor que llega al cliente: la firma de la respuesta formal
  (`SupportFormalReplies.PrepareAsync`, PDF y texto por WhatsApp o correo). Los demás (notas, hilo, ticket, documentos legales)
  son de la consola.
- El nombre del cajero (`PosCashierLookup`) se congela en la caja y viaja en `PosSaleResponse.CashierName`, que es «la respuesta de
  la venta y a la vez los datos del ticket» (`PosDtos.cs`): llega al cliente impreso.
- El PDF de cotización y de pedido imprime al asesor con `AdvisorLabelFor(name, email) => name ?? email ?? ""`
  (`QuotationPdfDocumentMapper.cs:280`, spec 2026-09-11 D6). La decisión del owner del 2026-12-13 nombra el PDF en la regla 2: la
  reemplaza.
- `ReportingPeopleLookup` (reportes de pedidos, cotizaciones y cambios de precio) muestra **siempre** el correo, aun con nombre,
  por una decisión de alcance del 2026-09-11 («llevarlo a reportes es un trabajo aparte»). Queda fuera de esta tarjeta: ver
  § 1.2.

### 1.1 Inventario

«Hoy» es lo que se ve de un miembro **sin** `DisplayName`. Un miembro con nombre se ve igual antes y después en todos los casos.

| # | Sitio | Dónde se ve | Hoy, sin nombre | Regla | Después, sin nombre | ¿Cambia lo que se ve? |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | `MessagingMemberNames.FindAsync` | `sentBy` de Mensajería, Pipeline (`IPipelineMemberNames`), presencia del hub (`IRealtimeMemberNames`), `/operator/usage` | correo; sin correo, no viene (el consumidor pone «Miembro eliminado» o «Sin nombre») | Interna | igual | No |
| 2 | `MessagingMemberNames.FindDisplayNameAsync` | `{asesor}` de respuestas rápidas y variables fijas de plantillas (`TemplateSenderValues`): llega al cliente | `null` | Cliente | igual | No |
| 3 | `MessagingAssignees.ListAsync` (y `AutomationMembers`, `AiConnections`, que lo reusan) | listas de asesores de la consola | correo; sin correo, no viene | Interna | igual | No |
| 4 | `CopilotMemberNames.FindAsync` | copiloto | correo; sin correo, no viene | Interna | igual | No |
| 5 | `CustomersAuthorNames.FindAsync` | autor de las notas del cliente | correo; sin correo, no viene | Interna | igual | No |
| 6 | `IntegrationsConnectionAuthorNames.FindAsync` | `createdBy` de conexiones | correo; sin correo, no viene | Interna | igual | No |
| 7 | `AiQuotationAdvisors.ListAsync` (`AiQuotationDrafts.cs`) | editor del agente de IA | correo; sin correo, no viene | Interna | igual | No |
| 8 | `ShopifyMemberDirectory.NameAsync` y `ListActiveAsync` | asesor de la tienda Shopify, decisiones de edición, paso «Asesor» | correo; sin correo, `null` u omitido | Interna | igual | No |
| 9 | `TaskNoticeRecipients.FindAsync` | aviso de tarea al propio miembro | correo; sin correo, «Miembro» | Interna | igual | No |
| 10 | `RealtimePresenceNames.ComposeAsync` | presencia «está respondiendo» | «Sin nombre» para quien `FindAsync` no trae | Interna | igual (usa la constante del helper) | No |
| 11 | `HrMemberDirectory` (`FindAsync`, `ListActiveAsync`, `ListWithPermissionAsync`, `FindBySubjectAsync`) | persona del empleado, `/members-available`, avisos, actor de las fotos de `ActivityWriter` y `LegalParameterWriter` | «Sin nombre» | Interna | correo; sin correo, «Sin nombre» | **Sí** |
| 12 | `LoansMemberDirectory` (`FindAsync`, `ListManagersAsync`) | encargado del préstamo, `/assignees`, copiloto | «Sin nombre» | Interna | correo; sin correo, «Sin nombre» | **Sí** |
| 13 | `SchedulingMemberDirectory` (`FindAsync`, `FindBySubjectAsync`) | actores de la cita, remitente del recordatorio en ajustes | «Sin nombre» | Interna | correo; sin correo, «Sin nombre» | **Sí** |
| 14 | `ServiceContractsMemberDirectory` (`FindAsync`, `ListManagersAsync`) | encargado, `/assignees`, saludo del resumen diario al propio encargado, copiloto | «Sin nombre» (el correo va aparte, en `Email`) | Interna | correo; sin correo, «Sin nombre» | **Sí** |
| 15 | `StoreMemberDirectory.NamesAsync` | asesor en los ajustes de la tienda (consola) | «Sin nombre» | Interna | correo; sin correo, «Sin nombre» | **Sí** |
| 16 | `SupportMemberDirectory` (`FindAsync`, `ListManagersAsync`, `ListTaskMembersAsync`, `NamesAsync`) | responsables, notas, hilo, ticket, documentos legales | «Sin nombre» | Interna | correo; sin correo, «Sin nombre» | **Sí** |
| 17 | Firma de la respuesta formal de Soporte (`SupportFormalReplies.PrepareAsync`, hoy por `NamesAsync`) | PDF y texto al cliente | «Sin nombre» (`SignerName(null)`) | Cliente, por el método nuevo `ISupportMemberDirectory.FindDisplayNameAsync` | igual | No |
| 18 | `WholesaleMemberDirectory.ListActiveAsync` | elegir asesor del distribuidor | «Sin nombre» | Interna | correo; sin correo, «Sin nombre» | **Sí** |
| 19 | `WholesaleMemberDirectory.FindNamesAsync` | asesor del distribuidor (`DistributorComposer`) | no viene; el composer pone «Sin nombre» | Interna | correo; sin correo, no viene | **Sí** |
| 20 | `PurchasesMemberDirectory.FindNamesAsync` | creador y pasos de la orden de compra (consola; el PDF al proveedor no nombra miembros) | no viene; el composer pone «Sin nombre» | Interna | correo; sin correo, no viene | **Sí** |
| 21 | `WmsMemberDirectory.FindNamesAsync` | tareas, tablero, operarios, ajustes, recepción, novedades | no viene; los consumidores ponen «Sin nombre», `""` o `null` | Interna | correo; sin correo, no viene | **Sí** |
| 22 | `PayrollMemberDirectory.FindDisplayNameAsync` | actor de la foto de un período (`PeriodActors`) | `null`; `PeriodActors` guarda «Sin nombre» | Interna | correo; sin correo, `null` | **Sí** (sólo las fotos nuevas) |
| 23 | `PosCashierLookup.FindNameAsync` | caja y ticket de venta: llega al cliente | correo; sin correo, «Cajero» | Cliente | «Cajero» | **Sí** (sólo las cajas que se abran después) |
| 24 | `QuotationPdfDocumentMapper.AdvisorLabelFor` (Quotations.Application) | PDF de cotización y de pedido: llega al cliente | correo; sin correo, vacío | Cliente | vacío (la plantilla pinta su guion) | **Sí** (sólo los PDF que se generen después) |
| 25 | `QuotationAdvisorLookup` | — | no arma el nombre: devuelve nombre y correo aparte | no aplica | — | No |
| 26 | `QuotationAdvisor.Label` (listado de cotizaciones y su Excel), `IExternalOrderInvoicing.AdvisorLabel` (faltante de Siigo) | consola | correo | Interna (ya cumple; vive en un módulo, que no puede usar el helper de Bootstrapper) | igual | No |
| 27 | `SiigoMemberDirectory` | — | no arma el nombre: nombre crudo y correo aparte, decide el frontend | no aplica | — | No |
| 28 | `MembershipEndpoints` (Tenancy, `MembershipResponse`) | panel de Personas | `DisplayName: null` y el correo aparte; el frontend pinta «Sin nombre» | no aplica | — | No |
| 29 | `ReportingPeopleLookup` | reportes | siempre el correo, aun con nombre | fuera de alcance (§ 1.2) | — | No |
| 30 | Etiquetas de los composers de módulo para un id que ya no resuelve (`PurchaseOrderComposer`, `DistributorComposer`, `LoanDtoComposer`, `SupportTicketDtoComposer`, `EmployeeDetailComposer`, `PeriodActors`, composers de Wms, `DealCardMapper`, `MessagingSupport`, `MessagingReportAggregator`, `CopilotSettingsHandlers`, `PlatformUsageSource`) | varias | «Sin nombre» o «Miembro eliminado» | se conservan | igual | No |

Lo que hereda un cambio sin tocarse: `CopilotFinanceTools` (encargados de Loans y ServiceContracts), `SupportSystemAuthor` (el
primer gestor por nombre puede ser otro, porque ordena por `DisplayName`), los órdenes alfabéticos de las listas de Hr, Loans,
ServiceContracts y Wholesale.

### 1.2 Fuera de alcance

- **Reportes (`ReportingPeopleLookup`).** Muestran siempre el correo por una decisión de alcance del 2026-09-11. Aplicarles la regla
  interna toca `OrdersReportSource`, `QuotationsReportSource` y `PriceChangeReportSource` y sus exportaciones. Va como decisión
  abierta en el cierre (tarjeta aparte si el owner la quiere).
- **Lo ya guardado no se reescribe:** las fotos de `PayrollActor`, de la actividad de Hr y de `CashSession.CashierName` conservan lo
  que guardaron (regla dura: el `Up` nunca pisa un valor guardado). Un PDF de cotización ya emitido sigue sirviendo el objeto de R2
  hasta que la cotización se edite (`QuotationPdf.IsStaleFor`, `quotations-pos-catalog.md`).

### 1.3 Criterios de aceptación

- **CA-1.** Existe un helper en Bootstrapper con las dos reglas y la etiqueta «Sin nombre» en un solo lugar; las copias de
  `NoName = "Sin nombre"` de `src/Bootstrapper/` lo usan.
- **CA-2.** Regla interna: nombre de la membresía; sin él (vacío o en blanco), el correo de Identity; sin ninguno, la etiqueta
  que el sitio usa hoy, o no viene si hoy no viene. La aplican los sitios 1, 3-16 y 18-22 del inventario.
- **CA-3.** Regla hacia el cliente: sólo el nombre de la membresía; sin él, la etiqueta o el vacío de hoy; nunca el correo. La
  aplican los sitios 2, 17, 23 y 24.
- **CA-4.** Las etiquetas fijas se conservan: «Sin nombre», «Miembro eliminado», «Cajero» y «Miembro».
- **CA-5.** Una lista resuelve los correos de los miembros sin nombre en un solo viaje a Identity, y no consulta Identity si
  todos tienen nombre.
- **CA-6.** Sin cambio de contrato HTTP (mismos campos y tipos), sin migración, sin permiso nuevo; el aislamiento por empresa no
  cambia (toda lectura sigue acotada al tenant).
- **CA-7.** Una prueba por regla y una por sitio que cambia (11-16 y 18-24); los sitios que no cambian siguen en verde con sus
  pruebas de hoy.
- **CA-8.** El comentario de cierre lista cada cambio visible (filas con «Sí» del inventario) y la decisión abierta de § 1.2.

Prototipo: no aplica
Necesidad: no aplica
Evidencia: ninguna (ningún endpoint ni contrato cambia: cambia el valor de un texto que ya viajaba, y lo cubren pruebas
unitarias y de integración del adaptador)

## 2. Diseño

**Pieza 1: `MemberDisplayName`** (`src/Bootstrapper/MemberDisplayName.cs`, `internal static class`, composition root). Dos
reglas puras y un ayudante de lote, sin estado:

```csharp
internal static class MemberDisplayName
{
    public const string NoName = "Sin nombre";

    // Regla 1, interna (consola): el nombre; sin él, el correo; sin ninguno, null o la etiqueta.
    public static string? ForConsole(string? displayName, string? email);
    public static string ForConsole(string? displayName, string? email, string fallback);

    // Regla 2, hacia el cliente: sólo el nombre; sin él, null o la etiqueta. Nunca recibe el correo.
    public static string? ForCustomer(string? displayName);
    public static string ForCustomer(string? displayName, string fallback);

    // Los correos de los miembros sin nombre, en un solo IUserDirectory.GetEmailsAsync; sin ninguno sin nombre, no consulta.
    public static Task<IReadOnlyDictionary<Guid, string>> EmailsOfUnnamedAsync(
        IUserDirectory users, IEnumerable<(Guid UserId, string? DisplayName)> members, CancellationToken cancellationToken);
}
```

`ForCustomer` no tiene parámetro de correo a propósito: la regla 2 queda garantizada por la firma, no por disciplina.

**Pieza 2: adaptadores de Bootstrapper.** Cada uno conserva su consulta (repositorio o `TenancyDbContext`) y su filtro por
tenant, y sólo cambia cómo arma el nombre: los de la regla 1 suman `IUserDirectory` (si no lo tenían), piden los correos con
`EmailsOfUnnamedAsync` y nombran con `ForConsole`; los de la regla 2 nombran con `ForCustomer`. Las proyecciones que hoy traen
`{ Id, DisplayName }` suman `UserId`. El registro en DI no cambia (constructor por tipo).

**Pieza 3: puerto de Soporte.** `ISupportMemberDirectory` gana
`Task<string?> FindDisplayNameAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken)`: el nombre de la membresía
del tenant, `null` sin nombre o si no es del tenant, nunca el correo. Calco de `IMessagingMemberNames.FindDisplayNameAsync`, que ya
separa las dos reglas en un mismo puerto. `SupportFormalReplies.PrepareAsync` firma con él; `NamesAsync` pasa a la regla 1.

**Pieza 4: PDF de Quotations.** `QuotationPdfDocumentMapper.AdvisorLabelFor` deja de recibir el correo: nombre, o vacío. Vive en
`Modules.Quotations.Application`, que no referencia Bootstrapper; la regla es una línea y su comentario cita la decisión del
2026-12-13 y el helper.

Alternativas descartadas:

- **Camino corto: copiar el ternario corregido en cada adaptador**, sin helper. La tarjeta pide el helper y es justo la deuda que
  dejó el caso 2 (quince copias que divergieron).
- **El helper en `BuildingBlocks.Application`** para que también lo use el mapper de Quotations. Sumaría una regla de Tenancy a la
  capa compartida de todos los módulos por una sola línea en un módulo, y `EmailsOfUnnamedAsync` necesita `IUserDirectory`, que
  BuildingBlocks no puede referenciar: quedaría partido en dos lugares.
- **Un servicio inyectable (`IMemberNames`)** en vez de la clase estática. Las reglas son puras; el único colaborador
  (`IUserDirectory`) ya lo inyecta cada adaptador, y `RealtimePresenceNames` es el precedente de ayudante estático que recibe el
  puerto por parámetro.
- **Migrar los adaptadores de `TenancyDbContext` a `IMembershipRepository`** para probarlos sin base. Cambia la consulta de diez
  adaptadores (estados, `FindBySubject` por usuario) en una tarjeta de texto visible: es trabajo aparte.
- **Que Soporte filtre el correo del resultado de `NamesAsync`** para la firma. Depende de reconocer un correo por su forma; el
  puerto con dos métodos ya es el patrón de Mensajería.
- **Agregar un campo al contrato** (`nameSource`, el correo aparte) para que el frontend decida. Contradice el BFF del repo (la
  pantalla no arma lógica) y pide cambios en `qep-frontend`.

Riesgos que el implementador debe saber: los correos de compañeros pasan a viajar en las respuestas del copiloto de Loans y
ServiceContracts (ya viajaban por `CopilotMemberNames`); `WmsMemberDirectory.FindNamesAsync` está en caminos calientes (tablero,
tiempo real), por eso `EmailsOfUnnamedAsync` no consulta Identity cuando todos tienen nombre.

## 3. Código a imitar

| Pieza | Archivo |
| --- | --- |
| `MemberDisplayName` (reglas puras) | `src/BuildingBlocks/BuildingBlocks.Domain/SnapshotText.cs` (regla de texto estática y comentada) |
| `MemberDisplayName.EmailsOfUnnamedAsync` (ayudante estático con puerto) | `src/Bootstrapper/Realtime/RealtimePresenceSweeper.cs` (`RealtimePresenceNames.ComposeAsync`) y el lote de `src/Bootstrapper/MessagingMemberNames.cs` |
| Adaptador interno que suma el correo | `src/Bootstrapper/MessagingAssignees.cs` |
| Puerto con regla interna y regla al cliente | `src/Modules/Messaging/Modules.Messaging.Application/IMessagingMemberNames.cs` y `src/Bootstrapper/MessagingMemberNames.cs` |
| Pruebas unitarias del helper | `tests/Bootstrapper/Bootstrapper.UnitTests/MemberEmailBatchingTests.cs` (`StubUserDirectory`, `InMemoryMembershipRepository`) |
| Pruebas de adaptador contra el contenedor real | `tests/Modules/Wms/Modules.Wms.IntegrationTests/WmsMemberDirectoryAdapterTests.cs` y `tests/Modules/ServiceContracts/Modules.ServiceContracts.IntegrationTests/ServiceContractsDirectoriesTests.cs` |
| Prueba de la firma formal | `tests/Modules/Support/Modules.Support.IntegrationTests/SupportTicketRepliesApiTests.cs` (la de «Beto Asesor», línea ~817) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar; la autoridad es el código; el `Up` nunca borra ni pisa
  datos (por eso las fotos guardadas no se reescriben); commits con `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` § Convenciones del backend: BFF (la forma de la respuesta la decide la pantalla; aquí no cambia); aislamiento de
  tenant en doble capa (los adaptadores siguen filtrando por tenant); el motivo de una decisión discutible se escribe en el
  código, por eso el comentario del sitio dice qué regla aplica y por qué.
- `CLAUDE.md` § Cómo se escriben los mensajes: los textos visibles quedan en español colombiano («Sin nombre», «Cajero»,
  «Miembro»).
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición (no `Set-Content`); el subagente trabaja con
  rutas absolutas del worktree.
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador corre unitarias e integración **filtrada por nombre**,
  nunca el gate; un plan en bloques, una revisión por bloque.
- `.claude/rules/pruebas-y-entorno-local.md`: lógica nueva con pruebas unitarias; host con Postgres sólo para lo que toca la base
  (aquí, la lectura del adaptador); una prueba no edita filas sembradas (se siembra un miembro propio y se le quita el nombre);
  `DOCKER_HOST=npipe://./pipe/kiri` en Windows.
- `.claude/rules/sql-entre-modulos.md`: se carga por `src/Bootstrapper/**`. Esta tarjeta no agrega SQL crudo de producción: los
  adaptadores siguen leyendo `tenancy.memberships` por `TenancyDbContext` (EF), así que renombrar una columna no rompe en
  silencio. Una prueba que quite el nombre con `UPDATE tenancy.memberships SET display_name = NULL` sigue el precedente de
  `WmsMemberDirectoryAdapterTests` y `InvitationAcceptanceApiTests`.
- `.claude/rules/messaging.md`: `{asesor}` y las variables fijas salen de `FindDisplayNameAsync` (sitio 2); no se tocan.
- `.claude/rules/quotations-pos-catalog.md`: «Cambiar `quotation.typ` no regenera ningún PDF ya emitido» (sitio 24).
- `.claude/rules/tenancy-y-servicios.md`: leída; no tiene regla sobre el nombre de una membresía.
- `docs/glosario.md`: «Empresa» (`Tenant`) y «backoffice»; la consola de la tarjeta es el backoffice.
- `qcode-dev-ai` `docs/atajos.md`: el camino que respeta los patrones, aunque sea más largo.

## 5. Archivos

Crear:

- `src/Bootstrapper/MemberDisplayName.cs`: las dos reglas, la etiqueta «Sin nombre» y el lote de correos.
- `tests/Bootstrapper/Bootstrapper.UnitTests/MemberDisplayNameTests.cs`: una prueba por regla y las del lote.
- `tests/Modules/Hr/Modules.Hr.IntegrationTests/HrMemberDirectoryAdapterTests.cs`: sitio 11 contra el contenedor real.
- `tests/Modules/Loans/Modules.Loans.IntegrationTests/LoansMemberDirectoryAdapterTests.cs`: sitio 12.
- `tests/Modules/Scheduling/Modules.Scheduling.IntegrationTests/SchedulingMemberDirectoryAdapterTests.cs`: sitio 13.
- `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/PurchasesMemberDirectoryAdapterTests.cs`: sitio 20.
- `tests/Modules/Wholesale/Modules.Wholesale.IntegrationTests/WholesaleMemberDirectoryAdapterTests.cs`: sitios 18 y 19.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollMemberDirectoryAdapterTests.cs`: sitio 22.

Modificar (producción):

- `src/Bootstrapper/MessagingMemberNames.cs`: sitios 1 y 2 por el helper, sin cambio visible.
- `src/Bootstrapper/MessagingAssignees.cs`, `CopilotMemberNames.cs`, `CustomersAuthorNames.cs`,
  `IntegrationsConnectionAuthorNames.cs`, `AiQuotationDrafts.cs` (`AiQuotationAdvisors`), `ShopifyMemberDirectory.cs`,
  `TaskNoticeRecipients.cs`: sitios 3-9 por el helper, sin cambio visible.
- `src/Bootstrapper/Realtime/RealtimePresenceSweeper.cs`: `RealtimePresenceNames` usa `MemberDisplayName.NoName`.
- `src/Bootstrapper/HrMemberDirectory.cs`, `LoansMemberDirectory.cs`, `SchedulingMemberDirectory.cs`,
  `ServiceContractsMemberDirectory.cs`, `StoreMemberDirectory.cs`: regla 1 con correo (sitios 11-15); suman `IUserDirectory` donde
  falte.
- `src/Bootstrapper/SupportMemberDirectory.cs`: regla 1 en los cuatro métodos (sitio 16) y `FindDisplayNameAsync` con la regla 2
  (sitio 17).
- `src/Bootstrapper/WholesaleMemberDirectory.cs`, `PurchasesMemberDirectory.cs`, `WmsMemberDirectory.cs`,
  `PayrollMemberDirectory.cs`: regla 1 con correo (sitios 18-22).
- `src/Bootstrapper/PosCashierLookup.cs`: regla 2 con «Cajero» (sitio 23).
- `src/Modules/Support/Modules.Support.Application/ISupportMemberDirectory.cs`: método nuevo `FindDisplayNameAsync` y doc de
  `NamesAsync` (regla 1).
- `src/Modules/Support/Modules.Support.Application/Replies/SupportFormalReplies.cs`: la firma sale de `FindDisplayNameAsync`.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationPdfDocumentMapper.cs`: `AdvisorLabelFor` sólo con el nombre
  (sitio 24).
- Comentarios que describen la regla vieja, en el mismo commit que cambia su sitio:
  `src/Modules/Pos/Modules.Pos.Application/IPosCashierLookup.cs`,
  `src/Modules/Quotations/Modules.Quotations.Application/IQuotationAdvisorLookup.cs` (`Label`: «el mismo respaldo que aplica el
  PDF» deja de ser cierto), `src/Modules/Quotations/Modules.Quotations.Application/QuotationsDtos.cs` (~línea 882), y los
  `<summary>` de los adaptadores tocados («sin el correo», «el composer pone Sin nombre»).

Modificar (pruebas):

- `tests/Bootstrapper/Bootstrapper.UnitTests/MemberEmailBatchingTests.cs`: suma el lote de `MessagingMemberNames.FindAsync`.
- `tests/Bootstrapper/Bootstrapper.UnitTests/TaskNoticeRecipientsTests.cs`: caracteriza el respaldo correo → «Miembro».
- `tests/Bootstrapper/Bootstrapper.UnitTests/PosCashierLookupTests.cs`: el ticket ya no muestra el correo.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationPdfDocumentMapperTests.cs` y `OrderPdfDocumentMapperTests.cs`:
  el PDF ya no muestra el correo.
- `tests/Modules/ServiceContracts/Modules.ServiceContracts.IntegrationTests/ServiceContractsDirectoriesTests.cs`: el miembro sin
  nombre se llama por su correo.
- `tests/Modules/Store/Modules.Store.IntegrationTests/StoreMemberDirectoryTests.cs`: sitio 15.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/WmsMemberDirectoryAdapterTests.cs`: sitio 21.
- `tests/Modules/Support/Modules.Support.IntegrationTests/SupportBootstrapperAdaptersTests.cs`: sitios 16 y 17.
- `tests/Modules/Support/Modules.Support.IntegrationTests/SupportTicketRepliesApiTests.cs`: la firma formal sin nombre.
- `tests/Modules/Support/Modules.Support.UnitTests/SupportOpeningSenderTests.cs` y `SupportSurveySenderTests.cs`: sus
  `FakeMembers` implementan `FindDisplayNameAsync` (sólo para compilar).

## 6. Pasos

Bloque 1 (pasos 1-3): sólo pruebas unitarias, sin contenedores. Bloque 2 (pasos 4-6): adaptadores sobre la base, integración
filtrada por nombre. Cada paso es un commit. En las pruebas, los datos son de prueba (`ana@example.com`, «Ana Pérez»); los
valores esperados son literales, nunca calculados con `MemberDisplayName`.

### Paso 1. El helper con las dos reglas (CA-1, CA-2, CA-3, CA-5)

Primero, `tests/Bootstrapper/Bootstrapper.UnitTests/MemberDisplayNameTests.cs`:

- `TheConsoleRuleShowsTheNameWhenThereIsOne`: `ForConsole("Ana Pérez", "ana@example.com")` es `"Ana Pérez"`.
- `TheConsoleRuleFallsBackToTheEmailWhenTheNameIsMissingOrBlank` (`[Theory]` con `null`, `""`, `"   "`): es `"ana@example.com"`.
- `TheConsoleRuleWithoutNameNorEmailIsNullOrTheLabel`: `ForConsole(null, null)` y `ForConsole(" ", "")` son `null`;
  `ForConsole(null, null, "Sin nombre")` es `"Sin nombre"`; `ForConsole(null, "ana@example.com", "Sin nombre")` es el correo.
- `TheCustomerRuleShowsOnlyTheName`: `ForCustomer("Ana Pérez")` es `"Ana Pérez"`; `ForCustomer(null)` y `ForCustomer("  ")` son
  `null`; `ForCustomer(null, "Cajero")` es `"Cajero"`; `ForCustomer("Ana Pérez", "Cajero")` es `"Ana Pérez"`.
- `EmailsOfUnnamedAskIdentityOnceAndOnlyForTheUnnamed`: dos miembros sin nombre y uno con nombre, los tres con correo en el
  `StubUserDirectory`; el resultado trae sólo los dos sin nombre, `GetEmailsCalls == 1` y `GetEmailCalls == 0` (patrón de
  `MemberEmailBatchingTests`).
- `EmailsOfUnnamedDoNotAskIdentityWhenEveryoneHasAName`: resultado vacío, `GetEmailsCalls == 0`, `GetEmailCalls == 0`.

RED: el build falla porque `MemberDisplayName` no existe (evidencia: la salida del build, sin contenedores).
GREEN: crear `src/Bootstrapper/MemberDisplayName.cs` con las firmas de § 2; `ForConsole` y `ForCustomer` comparan con
`string.IsNullOrWhiteSpace`; `EmailsOfUnnamedAsync` filtra los sin nombre, quita repetidos y devuelve un diccionario vacío sin
llamar a Identity si no queda ninguno.

### Paso 2. Los sitios que ya cumplen, por el helper (CA-1, CA-2, CA-4; sin cambio visible)

Primero, pruebas de caracterización (pasan contra el código de hoy y tienen que seguir pasando; es un refactor, el RED no
aplica y la evidencia es verde antes y después):

- `MemberEmailBatchingTests.MessagingMemberNamesFindResolvesTheEmailsInOneBatch`: con el `Roster()` de la clase,
  `MessagingMemberNames.FindAsync` devuelve `"ana@example.com"` para `members[0]` y `"Zoe Named"` para `members[3]`, con un solo
  lote.
- `TaskNoticeRecipientsTests.AMemberWithoutNameIsCalledByItsEmailOrMiembro`: sin nombre y con correo, `DisplayName` es el correo;
  sin nombre ni correo, `"Miembro"`.

Cambio: sitios 1-10 usan `MemberDisplayName` (`ForConsole` y `EmailsOfUnnamedAsync` en 1, 3-8; `ForConsole(..., "Miembro")` en 9;
`ForCustomer` en 2; `MemberDisplayName.NoName` en 10). Siguen en verde, sin tocarlas: `MessagingMemberNamesTests`
(`FindDisplayNameNeverFallsBackToTheEmail`), `CustomersAuthorNamesTests`, `MemberEmailBatchingTests`, `TaskNoticeRecipientsTests`,
`ShopifyAdaptersTests`, `AiQuotationDraftsTests`.

### Paso 3. Lo que llega al cliente deja de mostrar el correo (CA-3, CA-4)

Primero:

- En `PosCashierLookupTests`, reemplazar `WithoutDisplayNameTheEmailIsUsed` por
  `WithoutDisplayNameTheTicketShowsCajeroNeverTheEmail`: membresía sin nombre cuyo usuario tiene `cajera@example.com`; el nombre es
  `"Cajero"`. `TheDisplayNameWinsOverTheEmail`, `WithoutDisplayNameNorEmailTheNameIsTheFallbackLabel` y
  `AMembershipOfAnotherTenantIsNull` siguen.
- En `QuotationPdfDocumentMapperTests`, reemplazar `TheAdvisorLabelFallsBackToTheEmail` por
  `TheAdvisorLabelIsEmptyWhenTheAdvisorHasNoNameEvenWithAnEmail`: sin nombre y con `ana@qep.co`, `AdvisorLabel` es `""`.
- En `OrderPdfDocumentMapperTests`, `TheOrderAdvisorLabelIsEmptyWhenTheAdvisorHasNoNameEvenWithAnEmail`: lo mismo para el PDF del
  pedido.

RED: las tres fallan con el correo como valor real.
GREEN: `PosCashierLookup.FindNameAsync` devuelve `MemberDisplayName.ForCustomer(membership.DisplayName, "Cajero")` y deja de leer
el correo (si `IUserDirectory` queda sin uso, sale del constructor y las pruebas se ajustan). `AdvisorLabelFor(string? advisorName)
=> string.IsNullOrWhiteSpace(advisorName) ? string.Empty : advisorName`, con el comentario de la decisión del 2026-12-13 que
reemplaza a D6. Se corrigen los comentarios de `IPosCashierLookup`, `QuotationAdvisor.Label` y `QuotationsDtos.cs`.

### Paso 4. Soporte: regla interna en la consola y regla al cliente en la firma (CA-2, CA-3, CA-4)

Firma nueva en `ISupportMemberDirectory`:

```csharp
/// <summary>El nombre de la membresía tal cual, para lo que llega al cliente (la firma de la respuesta formal): null sin nombre o
/// si no es del tenant; nunca el correo (decisión del owner, 2026-12-13).</summary>
Task<string?> FindDisplayNameAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);
```

Primero, en `SupportBootstrapperAdaptersTests`:

- `AMemberWithoutNameIsNamedByItsEmailInTheConsole`: un gestor sembrado sin nombre (con correo en Identity); `NamesAsync`,
  `FindAsync` y `ListManagersAsync` lo nombran con su correo; uno con nombre sigue con su nombre.
- `FindDisplayNameNeverReturnsTheEmail`: el miembro sin nombre da `null`, el nombrado da su nombre, uno de otro tenant da `null`.

Y en `SupportTicketRepliesApiTests`:

- `AFormalReplyOfAnAssigneeWithoutNameIsSignedSinNombreNeverTheEmail`: responsable sin nombre; la respuesta formal renderiza
  `SignerName == "Sin nombre"`.

Orden para que cada prueba tenga su RED: (a) `AMemberWithoutNameIsNamedByItsEmailInTheConsole` falla («Sin nombre» en vez del
correo); (b) se pasa `SupportMemberDirectory` a la regla 1: (a) pasa y `AFormalReplyOfAnAssigneeWithoutNameIsSignedSinNombreNeverTheEmail`
falla con el correo como firma; (c) `FindDisplayNameNeverReturnsTheEmail` no compila; (d) se agrega `FindDisplayNameAsync` (regla
2, `ForCustomer`), `SupportFormalReplies.PrepareAsync` firma con él y los `FakeMembers` de `SupportOpeningSenderTests` y
`SupportSurveySenderTests` lo implementan: las tres pasan. `SupportFormalRepliesTests` sigue igual.

### Paso 5. Hr, Loans, Scheduling, ServiceContracts y Store (CA-2, CA-4, CA-5)

Cada prueba siembra un miembro propio y le quita el nombre (parámetro del harness o `UPDATE tenancy.memberships SET display_name
= NULL WHERE id = @id`), nunca una fila sembrada; resuelve el puerto del contenedor real.

- `HrMemberDirectoryAdapterTests.AMemberWithoutNameIsNamedByItsEmail`: `FindAsync`, `ListActiveAsync` y `FindBySubjectAsync`
  devuelven el correo del miembro sin nombre; el nombrado conserva su nombre.
- `LoansMemberDirectoryAdapterTests.AManagerWithoutNameIsNamedByItsEmail`: `FindAsync` y `ListManagersAsync`.
- `SchedulingMemberDirectoryAdapterTests.AMemberWithoutNameIsNamedByItsEmail`: `FindAsync` y `FindBySubjectAsync`.
- `ServiceContractsDirectoriesTests.FindAsyncReturnsNameEmailActivityAndCanManageOfEachMember`: la afirmación de la línea 49 pasa de
  `"Sin nombre"` a `"sin-nombre@example.com"`.
- `StoreMemberDirectoryTests.NamesOfAMemberWithoutNameFallBackToTheEmail`: `NamesAsync` devuelve el correo.

RED: las cinco fallan con «Sin nombre». GREEN: los cinco adaptadores aplican `ForConsole(displayName, email, MemberDisplayName.NoName)`
con los correos de `EmailsOfUnnamedAsync` (en `ServiceContractsMemberDirectory` el correo ya se lee por miembro). Se quitan sus
copias de `NoName`.

### Paso 6. Wholesale, Purchases, Wms y Payroll (CA-2, CA-4, CA-5)

Mismas condiciones de siembra que el paso 5.

- `WholesaleMemberDirectoryAdapterTests.AnAdvisorWithoutNameIsNamedByItsEmail`: `ListActiveAsync` y `FindNamesAsync` devuelven el
  correo; un id inexistente no viene en `FindNamesAsync`.
- `PurchasesMemberDirectoryAdapterTests.FindNamesOfAMemberWithoutNameReturnsItsEmail`.
- `WmsMemberDirectoryAdapterTests.FindNamesOfAMemberWithoutNameReturnsItsEmail`: también con un id de otro tenant, que no viene.
- `PayrollMemberDirectoryAdapterTests.FindDisplayNameOfAnActorWithoutNameIsItsEmail`: por el usuario (`subjectId`).

RED: las de Wholesale (`ListActiveAsync`) fallan con «Sin nombre»; las de `FindNamesAsync` fallan porque el id no viene; la de
Payroll falla con `null`. GREEN: las proyecciones suman `UserId`, se piden los correos con `EmailsOfUnnamedAsync` y se nombra con
`ForConsole` (con `MemberDisplayName.NoName` en `ListActiveAsync`; sin etiqueta en `FindNamesAsync` y Payroll, donde el
consumidor ya pone la suya). Se corrigen los `<summary>` que dicen «una membresía sin nombre no viene».

Al cerrar el bloque 2, quien coordina corre la clase completa de cada prueba tocada una vez, de a una (nunca dos corridas de
integración a la vez).

## 7. Atajos prohibidos

- Copiar el ternario `nombre ?? correo` en cada adaptador en vez de usar `MemberDisplayName`.
- Un `GetEmailAsync` por miembro en un bucle en una lista nueva (N+1); las listas piden los correos con `EmailsOfUnnamedAsync`.
- Firmar la respuesta formal con `NamesAsync` y quitar el correo después (por ejemplo, «si contiene @»), o pasar el correo a
  `ForCustomer` por otra vía.
- Que un módulo referencie Bootstrapper, o mover la regla a los composers de los módulos.
- Cambiar el contrato HTTP (un campo nuevo, el correo aparte) para que el frontend decida.
- Una migración o un script que reescriba las fotos guardadas (`PayrollActor`, actividad de Hr, `CashSession.CashierName`) o que
  invalide los PDF en caché.
- Borrar o relajar una prueba que afirmaba «Sin nombre» o el correo sin reemplazarla por la afirmación nueva.
- Pruebas tautológicas: el esperado calculado con `MemberDisplayName` (`Assert.Equal(MemberDisplayName.ForConsole(...), real)`);
  va el literal.
- Dobles de `IUserDirectory` o de `TenancyDbContext` en las pruebas de integración de los adaptadores: van contra el contenedor
  real. En las unitarias, `StubUserDirectory` como las vecinas.
- Editar una fila sembrada para quitarle el nombre (rompe la línea base del harness).
- Correr la integración completa o la clase entera mientras se itera; se filtra por el nombre de la prueba.
- Evidencia tomada a mano (aunque esta tarjeta es `Evidencia: ninguna`, si alguna prueba deja archivos, los deja la prueba).
- Datos reales en un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- Los nombres exactos de las sobrecargas del helper y si `EmailsOfUnnamedAsync` recibe tuplas o una proyección propia, mientras
  `ForCustomer` no reciba el correo.
- Cómo sembrar el miembro sin nombre en cada harness (parámetro del ayudante existente o `UPDATE`), siguiendo a las vecinas.
- Si `ServiceContractsMemberDirectory` pasa sus correos a un lote; no es obligatorio (hoy ya lee uno por miembro).
- Si `PosCashierLookup` deja de recibir `IUserDirectory`.
- La redacción de los comentarios, mientras digan qué regla aplica y por qué (decisión del owner, 2026-12-13).
- Agrupar en un archivo de prueba existente del módulo en vez de crear uno nuevo, si el harness ya tiene una clase de adaptadores
  de Bootstrapper.
