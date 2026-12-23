# Proyectos, entrega 1: la cotización — diseño (backend)

> **Histórico (2026-12-22).** Las seis rebanadas ya están en `develop`, cada una con su propio spec `2026-12-15-…` o su rama. Si algo
> de aquí difiere del código, manda el código. Diferencia conocida: el enlace del cliente lleva el token en el fragmento
> (`/cotizacion/{tenantSlug}#token=…`), no en `?token=…`.

Fecha: 2026-12-14. Repo: `qep-backend`. Rama: `feature/proyectos-cotizacion`. Revisado contra `develop` en `698f04210`.
Prototipo: <https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL>, pantallas 1 a 6 y 10. El frontend recibe sus tarjetas
aparte; este repo no escribe allá.

Reemplaza, para las cotizaciones nuevas, las decisiones P1, P3, P4 y P9 y el «un servicio por cotización» de
`2026-11-26-cotizaciones-de-proyecto-design.md`, que ya está en `main`.

## 1. Intención

Una empresa que vende proyectos prepara la cotización entre varias personas: un técnico arma el alcance y las horas, el
líder pone precio y plan de pagos, y el cliente la aprueba por un enlace. La cotización aprobada es la base del proyecto.

### Pedido del owner (literal)

- «no quiero tener un ticket de cotización, sería directametne se crea la cotización y desde la cotización poder generar
  tareas»
- A «¿Confirmas que una cotización de proyecto aprobada ya no crea pedido y los cobros viven en el proyecto?»: «seguir el
  lienzo»
- A «¿Corrijo el spec con todo esto y las tareas sobre Soporte, o prefieres las tareas sin Soporte?»: «Voy a dormir
  Corrige spec, crea plan y crea las cards»

### Entregas

1. **Cotización** (este spec): tareas, alcance y horas, precio, plan de pagos, envío y aprobación.
2. Proyecto y tablero. 3. Cobros. 4. Entrega y cierre. Cada una con su spec.

Al cerrar esta entrega, una cotización llega a «Aprobada» y ahí espera. **No se crea pedido ni proyecto.** La entrega 2
**ofrece** crear el proyecto (pantalla 6, «Crear proyecto» o «Ahora no») en las que se aprueben desde entonces y en las
que ya lo estén.

**Lo que esto deja abierto hasta la entrega 3 (Cobros):** los informes de ventas y margen y la factura de Siigo salen de
los pedidos. Una cotización aprobada no aparece en ellos ni se factura desde QEP hasta que existan los cobros.

## 2. Qué existe hoy

| Pieza | Hoy | Cambia |
| --- | --- | --- |
| `Quotation.Kind = Project`, `ProjectScope` | Fases e ítems de texto, precio global o por fase **con IVA incluido**, una sola línea | Plan nuevo, §4 |
| Enviar (`SendQuotationHandler`) | Sólo WhatsApp | Envío por correo propio de estas cotizaciones, §7 |
| Aprobar | No existe; se convierte en pedido. `QuotationHistoryEventType.Approved` existe sin uso | `QuotationStatus.Approved`, §7 |
| Módulo `projects` | Clave de tenant (depende de `quotations` y `orders`) y `ProjectModuleGuard`; no hay `Modules.Projects` | Nace el módulo, §3 |
| Tareas internas (`SupportTicket.IsInternal`, `POST /support/tasks`) | Exigen el módulo `support`; el responsable necesita `support.task.use` o `support.ticket.manage` | Se les agrega un origen, §8 |
| Encuesta de Soporte por enlace | Token de 43 caracteres, se guarda su SHA-256, viaja en el cuerpo | Se copia el patrón |
| PDF de la cotización (`quotation.typ`) | Ya dibuja el alcance con precio por fase | Se adapta al plan, §5 |

## 3. Dónde vive cada cosa

- **La cotización sigue en `Modules.Quotations`.** Ahí están la numeración, las partes, las retenciones, el PDF, el
  historial y el vencimiento. Una cotización en otro módulo duplicaría todo eso.
- **Nace `Modules.Projects`** (cuatro capas, esquema `projects`, `ProjectsLayerTests.cs`, purgador en
  `ITenantDataPurger`). En esta entrega sólo guarda la configuración: roles, tipos de servicio y plantillas. El tablero y
  los cobros llegan ahí en las entregas 2 y 3.
- Quotations lee esa configuración por el puerto `IProjectCatalogLookup`, declarado en `Quotations.Application` e
  implementado en Bootstrapper. Ningún módulo referencia al otro.
- **Permisos.** `projects.read` y `projects.manage` se declaran en `ProjectsPermissions` (`Projects.Application`), que es
  donde se registran su definición y su política. Los handlers y las rutas de Quotations no pueden referenciar ese
  módulo, así que leen los mismos códigos de `ProjectQuotationPermissions` (`Quotations.Application`).
  `CompositionRootTests` amarra que los dos valores son iguales. Los dos entran en el rol `admin` y en ninguna plantilla.

## 4. Modelo

### `projects` (configuración)

- `roles`: `id`, `tenant_id`, `name` (1 a 80, único por empresa sin distinguir mayúsculas), `hourly_rate numeric(14,2)`,
  `position`, `archived_at`. Se archiva y se restaura; no se borra.
- `service_types`: `id`, `tenant_id`, `name` (1 a 80, único), `variant_id`, `is_default`, `archived_at`. La variante es un
  servicio activo del catálogo. `is_default` es el «servicio por defecto» de la pantalla 4; a lo sumo uno por empresa.
- `scope_templates`: `id`, `tenant_id`, `name` (1 a 120), `content jsonb` (fases, ítems y horas por rol, sin precios).

**El IVA y el producto de Siigo no se escriben aquí.** La pantalla 10 los dibuja editables por tipo de servicio. Hoy el
IVA vive en el producto del catálogo (`Product.TaxRateId`) y el producto de Siigo en `SiigoVariantLink`; copiarlos daría
dos fuentes para la misma tasa, y la factura saldría con la del catálogo. La respuesta los trae de sólo lectura
(`taxPercentage`, `taxKind`, `siigoCode`, este último `null` sin el módulo `siigo`), y la pantalla enlaza al producto. Las
retenciones salen del cliente y del tipo de línea, como en toda cotización.

Un cambio en un rol o un tipo no toca las cotizaciones existentes: cada una guarda su foto.

### `quotations.quotations`

Columnas nuevas, todas nullable (`null` en lo que existe):

- `project_stage text`, CHECK `IN ('Estimating','Pricing','Ready')`.
- `project_plan jsonb`: el plan completo, §4.1. Va en columna aparte y no dentro de `project_scope`: un pod anterior que
  guarde un `project_scope` con campos que no conoce los perdería sin error.
- `lead_member_id`, `estimator_member_id`, `estimation_task_id uuid`, `promised_on date`, `client_request text` (5000).
- `approved_at timestamptz`, `approval_channel text`, `approval_recorded_by uuid`.

**`project_plan` distinto de `null` es lo que distingue una cotización con plan de una de noviembre** (§9). Una con plan
conserva `project_scope` en `ProjectScope.Empty`, que es lo que el agregado exige a todo `Kind = Project`.

Tablas nuevas: `project_approval_links` (§7) y `project_quotation_comments` (autor, texto de 1 a 5000, adjuntos por
Storage, fecha). Todo el `Up` es aditivo: no borra ni reescribe datos.

### 4.1 El plan

- `name` (1 a 200), `assumptions` y `exclusions` (hasta 5000 cada uno).
- `phases[]` (máximo 30): `id`, `name` (hasta 200), `optional`, `price`, `items[]`. Más `items[]` sueltos, sin fase.
- Ítem (máximo 300 en total): `id`, `text` (1 a 2000), `detail` (hasta 5000; lo ve el cliente y será la descripción de
  la historia), `estimates[] { roleId, hours }`, `serviceTypeId`, `value`.
- `rates[] { roleId, name, hourlyRate }`: foto de los roles. Nace con los activos al crear. Si el estimador usa un rol
  que no está, el backend agrega su nombre y su tarifa de ese momento; el estimador no ve la tarifa. El líder la cambia
  sólo aquí.
- `serviceTypes[] { id, name, variantId, taxPercentage }`: foto de los que usa el documento, tomada al guardar el precio.
- `defaultServiceTypeId`, `pricingMode` (`PerPhase` o `Global`), `globalPrice`, `billingMode` (`Fixed` o `Executed`),
  `milestones[]`, `support { days, price, serviceTypeId }`, `clientView { showPhasePrices, showHours }`.

Los ids de fase e ítem los genera la pantalla y no cambian: la entrega 2 los usa para épicas e historias.

## 5. Reglas

### Etapas

`Estimating` → `Pricing` → `Ready`. En pantalla: «En estimación», «Falta el precio», «Lista para enviar».

- **Pasar a precio** exige al menos un ítem, todas las fases con nombre y todos los ítems con horas. Si falta algo:
  `422 quotation.project.scope_incomplete`. Avisa al líder con un aviso dentro de la app.
- **Pasar a vista del cliente** exige empresa facturadora, vigencia, precio, tipo de servicio y valor en cada ítem, y plan
  de pagos cuadrado: `422 quotation.project.pricing_incomplete`.
- **Devolver a estimación** se puede desde `Pricing` y `Ready`, con una nota opcional que queda como comentario.
- En `Estimating` sólo se edita el alcance; en las otras dos, alcance y precio. Un ítem que se queda sin horas o sin
  valor devuelve la etapa a `Pricing` y no deja enviar.
- Editar una ya enviada la devuelve a `Draft`, conserva la etapa y revoca su enlace.
- Aprobada, anulada o vencida: de sólo lectura (`quotation.quotation.not_editable`, ya existe).

**Quién edita el alcance.** Quien tiene `projects.manage`, o el **estimador** con `projects.read`. El estimador es el
responsable actual de la tarea de estimación, leído por el puerto en cada request; sin tarea, el `estimator_member_id` de
la cotización. No se guarda una copia del responsable de la tarea: al reasignarla desde «Tareas», el anterior conservaría
el acceso. `PUT /scope` escribe sólo fases, ítems, horas, supuestos y exclusiones; nunca toca `price`, `value`,
`serviceTypeId` ni los hitos, que conserva por id.

### Precio

- Los precios se escriben y se guardan **antes de IVA**, en la moneda del documento. Es distinto de noviembre.
- El sugerido de un ítem es la suma de horas por la tarifa de `rates[]`, nunca la tarifa vigente del rol. El de una fase,
  la suma de sus ítems. Lo calcula el backend.
- El precio manda y el valor de los ítems lo reparte: la suma de los ítems de una fase tiene que ser igual al precio de
  la fase, o al global. Si el líder escribe el precio y no los valores, el backend lo reparte en proporción al sugerido
  (en partes iguales si el sugerido es 0) y deja el residuo en el último ítem.
- Un ítem sin `serviceTypeId` toma `defaultServiceTypeId`.
- En `PerPhase` no hay ítems sueltos. En `Global` no hay fases opcionales. Incumplirlo es `validation.failed` en su campo.
- **Una línea del documento por variante usada**, con cantidad 1 y la suma de sus ítems y del soporte con precio. Respeta
  «una línea por variante» y deja IVA, retenciones y PDF en el cálculo de siempre. Dos tipos con la misma variante caen en
  la misma línea.
- **Redondeo.** `QuotationItem.Compute` siempre aplica el `PriceRounding` del documento, y en COP el de por defecto es a
  pesos enteros: movería la base que el líder escribió. Una cotización con plan fija `PriceRounding(2, Nearest)` al nacer,
  y `UsePriceRounding` no lo cambia. La línea guarda `Round(valor × (1 + tasa), 2)` y su `Subtotal` da exacto el valor.
- Si la empresa facturadora no cobra IVA, o la moneda no es la de su país, la tasa efectiva es 0 y la línea vale lo mismo
  que su base. Cambiar la empresa o la moneda vuelve a armar las líneas desde el plan, no desde el precio con IVA.
- El total no incluye las fases opcionales. `totalWithOptional` va aparte. Las retenciones del cliente se calculan como
  siempre y no cambian el plan de pagos: los hitos van antes de retenciones.

### Plan de pagos (`Fixed`)

- Hito: `name` (1 a 120), `trigger` (`Approval`, `PhaseDelivery` con `phaseId`, `Closing`, `Date` con `date`) y `unit`
  (`Percent` con dos decimales, o `Amount`) con su `amount`.
- Los porcentajes van sobre el total antes de IVA, sin opcionales y sin soporte, como dice la pantalla 4. Entre hitos por
  porcentaje y por monto suman ese total. El último por porcentaje absorbe la diferencia si no pasa de 0,01 % del total
  por cada hito de porcentaje; si pasa, `validation.failed` en `errors.Milestones`.
- Un hito `PhaseDelivery` no puede apuntar a una fase opcional ni a una que ya no existe.
- **El IVA de cada hito sale de lo que falta por asignar**, para que la suma dé el IVA del documento:
  1. Los hitos por monto atados a una fase toman la mezcla de tasas de los ítems de esa fase, hasta agotar cada base.
  2. Los demás por monto, y después los de porcentaje en orden, toman la mezcla de lo que queda.
  3. El último hito toma todo el resto, base e IVA.
- El soporte con precio se suma al total del documento y agrega un hito `Closing` propio, con el IVA de su tipo de
  servicio, fuera de la suma anterior.
- En `Executed` no hay hitos, salvo un anticipo opcional con `trigger: Approval`. El documento dice «Mes vencido por horas,
  estimado por fase».
- **Una fase opcional que el cliente acepta al aprobar** suma un hito por su precio y su IVA, que se cobra con la entrega
  de esa fase. Los demás hitos no cambian: el cliente aprueba los montos que leyó.
- Al aprobar, cada hito guarda `taxableBase`, `exemptBase` y `taxAmount`. La entrega 3 cobra esos números; no los recalcula.

### PDF

Es la vista del cliente: exige `projects.manage`. Sale en `Ready`, `Sent` y `Approved`. Adapta la sección «Alcance» que
`quotation.typ` ya tiene y agrega detalle por ítem, marca «Opcional», plan de pagos, soporte, supuestos y exclusiones. El
plan entra en la huella del PDF sólo cuando existe, para no regenerar los guardados.

## 6. Contrato HTTP

Prefijo `/api/v1/tenants/{tenantId}/projects`. Todo es nuevo. Las escrituras sobre la cotización llevan `If-Match`.

| Ruta | Permiso |
| --- | --- |
| `GET /roles` · `PUT /roles` (guarda la lista entera: crea, renombra, cambia tarifa, archiva y restaura) | leer `projects.read`, escribir `projects.manage` |
| `GET`, `POST /service-types` · `PUT /service-types/{id}` · `POST /service-types/{id}/archive`, `/restore` | igual |
| `GET`, `POST /scope-templates` · `GET`, `PUT`, `DELETE /scope-templates/{id}` | igual |
| `GET /quotations` · `GET /quotations/{id}` · `GET /quotations/{id}/history` | `projects.read` |
| `POST /quotations` (cliente, nombre, qué pidió, líder, estimador, fecha prometida) | `projects.manage` |
| `PUT /quotations/{id}` (nombre, qué pidió, líder, estimador, fecha prometida) | `projects.manage` |
| `PUT /quotations/{id}/scope` · `POST /quotations/{id}/submit-scope` (pasar a precio) | `projects.manage`, o el estimador |
| `PUT /quotations/{id}/pricing` · `POST /quotations/{id}/pricing/preview` | `projects.manage` |
| `POST /quotations/{id}/ready`, `/return-to-estimation` | `projects.manage` |
| `GET`, `PUT /quotations/{id}/client-view` · `POST /quotations/{id}/pdf` | `projects.manage` |
| `POST /quotations/{id}/send` · `/approve` (a mano) · `/void` | `projects.manage` |
| `GET`, `POST /quotations/{id}/tasks` | leer `projects.read`, crear `projects.manage` |
| `GET`, `POST /quotations/{id}/comments` · `POST …/comments/attachments` y `/{fileId}/complete` · `GET …/attachments/{fileId}/download` | `projects.read` |

- **Tarifas, sugerido, precios, valores, tipos de servicio, hitos y totales sólo viajan a quien tiene `projects.manage`.**
  Para los demás `pricing` es `null`, en el detalle y en la lista; la tarifa de `GET /roles` también es `null`. El historial
  omite los montos. Ocultarlos en la pantalla no alcanza: el técnico los vería en la respuesta.
- El detalle trae `progress` (fases, ítems, horas, horas por rol, ítems sin estimar), `missing[]` (lo que falta para
  avanzar, por código) y `allowedActions`: la pantalla no repite las reglas.
- `GET /roles` trae `quotationCount` («En N cotizaciones»), por un puerto que Quotations implementa.
- Las horas aceptan dos decimales y van de 0 a 9999,99. Un ítem «estimado» tiene más de 0 horas.
- `PUT /pricing` lleva `billingAccount` (la forma que ya existe) y `validUntil`. El lienzo no dibuja la empresa
  facturadora, pero sin ella no hay país, IVA ni retenciones, y la cotización no se puede enviar. También lleva
  `pricesCurrency`, como en noviembre: si no es la moneda del documento que queda, es `validation.failed` en ese campo. Sin eso,
  pasar a una empresa en dólares dejaría 68 millones de pesos como 68 millones de dólares.
- Con `projects` apagado, todo responde `403 tenancy.module_not_enabled`. Los otros dos permisos del lienzo,
  `projects.time.log` y `projects.billing.manage`, nacen con lo que protegen (entregas 2 y 3).

Códigos nuevos (422 salvo indicación): `projects.role.name_taken`, `projects.service_type.name_taken`,
`projects.service_type.variant_invalid`, `quotation.project.scope_incomplete`, `quotation.project.pricing_incomplete`,
`quotation.project.stage_invalid`, `quotation.project.plan_required`, `quotation.project.role_invalid`,
`quotation.project.service_type_invalid`, `quotation.project.member_invalid`, `quotation.project.comment_file_invalid`,
`quotation.project.customer_email_required`, `quotation.project.email_failed` (502), `quotation.project.tasks_unavailable`,
`quotation.approval.not_found` (404), `quotation.approval.closed` (409). Los errores de campo van por `validation.failed`
con el mapa `errors`.

**Las rutas de noviembre no abren una cotización con plan.** Mostrarían el total con sólo `quotations.quotation.read`, y
dejarían editarla o convertirla por el lado. Detalle, historial, PDF y toda escritura de `/quotations/{id}` responden
`422 quotation.project.plan_required`; la lista, el histórico por cliente y el Excel de cotizaciones no las traen. El
informe de cotizaciones sí: lo protege `reporting.quotation.read`. El negocio de Pipeline también muestra su total, que es
dato comercial de quien lee el embudo.

## 7. Envío y aprobación

### Envío por correo

1. Exige `Ready`, vigencia y correo del cliente (`quotation.project.customer_email_required`).
2. Toma el lease de `IDocumentSendLeases`.
3. Marca la cotización `Sent` y crea el enlace con la versión **ya incrementada** (`Quotation.Send` hace `Version++`), en el
   mismo commit, con su historial.
4. Manda el correo en el mismo request, por un puerto propio sobre `IEmailChannel`.
5. Si el proveedor lo rechaza: revoca el enlace, devuelve el estado anterior, deja `SendFailed` en el historial y responde
   `502 quotation.project.email_failed`. Si el proceso se cae entre 3 y 5, la cotización queda `Sent` y se reenvía; no queda
   un correo con un enlace que no abre.
6. `quotations.quotation.sent.v1` sale por el outbox sólo con el envío aceptado.

El token en claro sólo existe en ese correo. No va a la base, a un evento del outbox, a un log, a la auditoría ni al
historial: es la regla de la encuesta de Soporte (`SupportSurveySender`). Por eso el correo no sale por el outbox.

`project_approval_links`: `id`, `tenant_id`, `quotation_id`, `token_hash` (SHA-256, único), `quotation_version`,
`created_at`, `revoked_at`. Reenviar o editar revoca el enlace anterior: **el cliente sólo aprueba la versión que se le
mandó.**

### Enlace público

`{App}/cotizacion/{tenantSlug}?token=…`, una página sin sesión de la misma SPA. API en
`/api/v1/public/projects/{tenantSlug}`, anónima, con limitador propio por IP (`SharedRateLimitPartitions.FixedWindow`) y
`Cache-Control: no-store`:

- `POST /quotation/lookup { token }`: la vista del cliente. Trae sólo lo que la pantalla 5 muestra, según `clientView`. Nunca
  tarifas, sugerido, comentarios ni «qué pidió el cliente».
- `POST /quotation/approve { token, acceptedOptionalPhaseIds[] }`.
- Token mal formado, inexistente, de otra empresa, o empresa inactiva o con el módulo apagado: el mismo
  `404 quotation.approval.not_found`. Revocado, vencido o de una cotización anulada: `409 quotation.approval.closed`. Aprobar
  dos veces devuelve la aprobada, sin cambios.

### A mano

Desde `Ready` (sin haberla enviado) y desde `Sent`: fecha (no futura, en la zona de la empresa), medio (`Phone`, `Meeting`,
`WhatsApp`, `Email`, `Other`) y fases opcionales aceptadas. Por el enlace, el medio es `Link`.

### Qué hace aprobar

- Pasa a `QuotationStatus.Approved`, arma líneas y total con las fases aceptadas **con la foto de tarifas y tasas**,
  congela los hitos, revoca el enlace y deja historial y auditoría. **No crea `Order`.**
- Publica `quotations.project-quotation.approved.v1` con los campos de `sent.v1`.
- La versión del agregado decide las carreras: de una aprobación pública contra una edición, o de dos aprobaciones a la vez,
  gana la primera; la otra ve `409` en lo público y `412` en la consola.
- No se guarda IP ni navegador del cliente. La evidencia es el enlace, la versión, la fecha y las fases aceptadas.

### Pipeline

Aprobar **gana el negocio**, igual que hoy lo gana convertir: si no, quedaría abierto para siempre, porque ya no hay
conversión. La foto de Pipeline suma el estado `Approved`, sin pedido. Su CHECK se amplía: se quita y se crea con un valor
más, sin tocar filas.

### Los lectores del estado nuevo

`Approved` es un valor nuevo de un enum que se guarda como texto: un pod que no lo conoce falla al leer la fila. Por eso el
valor y sus lectores salen en la rebanada 2 y nadie lo escribe hasta la 5. Lectores: `QuotationsReportSource` (parte por
`Enum.GetValues` y el `switch` de `MapStatus`), `ReportFilterEnums`, `ExportStatusLabels` («Aprobada»),
`QuotationListing`, `QuotationsExportProcessor`, `DeletedVariantLineStore`, `QuotationExpirationProcessor` (no la vence) y
Pipeline. El informe de cotizaciones gana la parte «Aprobada», en cero si no hay. `QuoteStatus` del frontend es un tipo
cerrado y la parte nueva le llega desde la rebanada 2: su tarjeta de esa rebanada la tolera primero.

**Despliegue:** la rebanada 2 tiene que estar en producción antes que la 5. Después de aprobar la primera cotización no se
vuelve a una versión anterior a la 2.

## 8. Tareas

Se usa el motor de tareas internas de Soporte, no uno nuevo. El owner eligió un solo motor el 2026-11-22, y trae «Tareas»,
asignación, avisos, escalamiento y push. **No hay ticket de cotización:** el dueño del trabajo es la cotización, y la tarea
sólo la señala.

- `support.tickets` gana `origin_kind text` (`ProjectQuotation`) y `origin_id uuid`, nullable, con índice por
  `(tenant_id, origin_kind, origin_id)`. Con origen, la tarea trae `origin { kind, id, label }` en su detalle y en la
  bandeja, para que la pantalla enlace a la cotización. Soporte no sabe nada más de ella.
- Cuál es la tarea de estimación lo guarda la cotización (`estimation_task_id`).
- Quotations usa el puerto `IProjectQuotationTasks`, implementado en Bootstrapper sobre la aplicación de Soporte.
- **Son dos transacciones.** Crear lleva un `clientRequestId` que la pantalla genera; Soporte lo guarda en
  `origin_request_id` con índice único por empresa, y un reintento devuelve la misma tarea.
- Estados que ve la cotización: `New` es «Por hacer», `Open` y `WaitingInternal` «En curso», `Resolved` y `Closed` «Hecha».
- El detalle es obligatorio en Soporte y opcional en el lienzo: vacío, se guarda el número y el nombre de la cotización.
- **La tarea de estimación se mueve sola**, por eventos del outbox que Soporte consume (`ClaimedOutboxConsumer`, con su
  inbox nuevo): el primer guardado del alcance la pone «En curso»; pasar a precio la resuelve; devolver a estimación la
  reabre. Si ya estaba `Closed`, que no tiene salida, la cotización queda sin tarea de estimación y el líder genera otra.
- Un responsable sin `support.task.use` no recibe tareas (regla de hoy). La pantalla ofrece a quien puede recibirlas y tiene
  `projects.read`: sin ese permiso abriría la tarea y no la cotización.
- Quien tiene `support.ticket.read` ve todas las tareas internas, incluidas éstas, con su título y su detalle. Nunca
  precios.
- **Con `support` apagado** la cotización funciona igual y el bloque de tareas dice que no está disponible
  (`tasksAvailable: false`; crear responde `quotation.project.tasks_unavailable`). El líder elige el estimador en la
  cotización. No se agrega `support` a las dependencias de `projects`: rompería a las empresas que tienen uno sin otro.

Los comentarios de la cotización son suyos (`project_quotation_comments`). Los de una tarea siguen en la tarea; la pantalla 3
muestra el último comentario **de la cotización**.

## 9. Las cotizaciones de proyecto de noviembre

Sin migración de datos. Las que existen conservan sus rutas, su precio con IVA y su paso a pedido. Crear una nueva con
`POST /quotations` y `kind: "Project"` se cierra cuando el frontend nuevo esté en producción, en una tarjeta aparte. Así el
backend se puede desplegar primero.

## 10. Rebanadas

1. **Configuración:** módulo `Projects`, permisos, roles, tipos de servicio y plantillas.
2. **Alcance y horas:** crear, editar el alcance, comentarios, etapas, lista, plantillas; lectores de `Approved`.
3. **Tareas:** origen en Soporte, generar desde la cotización, movimiento automático.
4. **Precio y pagos:** servicio e IVA por ítem, modalidad, hitos, soporte, vista del cliente y PDF.
5. **Aprobar a mano:** estado `Approved`, hitos congelados, negocio ganado.
6. **Correo y enlace:** envío, página pública y aprobación del cliente.

Cada una espera a la anterior, porque comparten el agregado.

## 11. Pruebas

TDD, con RED y GREEN literales. El caso base es el del lienzo, con los valores escritos a mano en la prueba:

- Fases 12, 31, 16 y 9 millones, más una opcional de 9,5. Total 68.000.000; con opcional 77.500.000.
- Gravado al 19 %: 7.000.000 (4.000.000 en la fase 1 y 3.000.000 en la fase 4). Exento: 61.000.000. IVA 1.330.000. Total con
  IVA 69.330.000.
- Hitos 40/30/30: 27.200.000, 20.400.000 y 20.400.000; su IVA, 532.000, 399.000 y 399.000.
- Fase 1 por monto (12.000.000) y el resto al 82,35 %: IVA 760.000 y 570.000. Sin tomar lo que falta, daría 1.855.294.

Además: la base de una línea da exacto el valor en COP, USD y EUR; cambiar la regla de redondeo de la empresa no la mueve;
compañía sin IVA; el técnico no recibe ningún precio por ninguna ruta; el anterior estimador pierde el acceso al reasignar;
el enlace abre la versión enviada y no una editada; correo rechazado; dos aprobaciones a la vez dejan una; aprobar no crea
filas en `quotations.orders` y gana el negocio; otra empresa responde 403; `support` apagado; una cotización de noviembre se
sigue editando y convirtiendo; `ProjectsLayerTests`; purga de la empresa.

## 12. Decisiones

Del owner: sin ticket de cotización; tareas desde la cotización; sin pedido y con cobros en el proyecto; lo demás, como el
lienzo. Sobre las tareas en Soporte respondió «Corrige spec, crea plan y crea las cards», sin pedir lo contrario.

Tomadas en este diseño. Cada una se puede cambiar antes de construir su rebanada:

1. **Tarifa por rol, no por colaborador.** El lienzo lo marca como pendiente y dibuja rol.
2. **El IVA y el producto de Siigo salen del catálogo** (§4). Se aparta de la pantalla 10, que los edita.
3. **La empresa facturadora se elige en Precio** (§6). El lienzo no la dibuja.
4. **La fase opcional aceptada agrega su propio hito** (§5). El lienzo deja abierto recalcular los porcentajes.
5. **Aprobar gana el negocio en Pipeline** (§7).
6. **`support` sigue siendo opcional** (§8): sin él no hay tareas, pero sí cotización.
7. **Sin IP ni navegador como evidencia** de la aprobación (§7).
8. **`projects.read` y `projects.manage` reemplazan a `quotations.quotation.*`** en estas cotizaciones (P1 de noviembre).

Fuera de esta entrega: proyecto, tablero, horas trabajadas, cobros, prefactura, factura en Siigo, entrega y acta; aprobar por
WhatsApp; aceptar una fase opcional después de aprobar.

Risk: alto. Toca el cálculo de la cotización, agrega un estado que leen otros módulos y abre una ruta pública.
