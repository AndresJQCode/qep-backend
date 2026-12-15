# Proyectos, entrega 1: la cotización — diseño (backend)

Fecha: 2026-12-14. Repo: `qep-backend`. Rama: `feature/proyectos-cotizacion`. Revisado contra `develop` en `698f04210`.
Prototipo: <https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL>, pantallas 0 a 6 y 10. El frontend recibe su tarjeta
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

### Entregas

1. **Cotización** (este spec): tareas, alcance y horas, precio, plan de pagos, envío y aprobación.
2. Proyecto y tablero. 3. Cobros. 4. Entrega y cierre. Cada una con su spec.

Al cerrar esta entrega, una cotización llega a «Aprobada» y ahí espera. **No se crea pedido ni proyecto.** La entrega 2
crea el proyecto de las que se aprueben desde entonces y de las que ya estén aprobadas.

## 2. Qué existe hoy

| Pieza | Hoy | Cambia |
| --- | --- | --- |
| `Quotation.Kind = Project`, `ProjectScope` | Fases e ítems de texto, precio global o por fase **con IVA incluido**, una sola línea | Plan nuevo, §4 |
| Enviar (`SendQuotationHandler`) | Sólo WhatsApp | Se agrega correo, sólo para proyecto |
| Aprobar | No existe; se convierte en pedido | Estado `Approved`, §7 |
| Módulo `projects` | Clave de tenant y `ProjectModuleGuard`; no hay `Modules.Projects` | Nace el módulo, §3 |
| Tareas internas (`SupportTicket.IsInternal`, `POST /support/tasks`) | Exigen el módulo `support` | Se les agrega un origen, §8 |
| Encuesta de Soporte por enlace | Token de 43 caracteres, se guarda su SHA-256, viaja en el cuerpo | Se copia el patrón |

## 3. Dónde vive cada cosa

- **La cotización sigue en `Modules.Quotations`.** Ahí están la numeración, las partes, las retenciones, el PDF, el
  historial y el vencimiento. Una cotización en otro módulo duplicaría todo eso.
- **Nace `Modules.Projects`** (cuatro capas, esquema `projects`, `ProjectsLayerTests.cs`, purgador de empresa en
  `ITenantDataPurger`). En esta entrega sólo guarda la configuración: roles, tipos de servicio y plantillas. El tablero
  y los cobros llegan ahí en las entregas 2 y 3.
- Quotations lee esa configuración por el puerto `IProjectCatalogLookup`, declarado en `Quotations.Application` e
  implementado en Bootstrapper. Ningún módulo referencia al otro.

## 4. Modelo

### `projects` (configuración)

- `roles`: `id`, `tenant_id`, `name` (1 a 80, único por empresa sin distinguir mayúsculas), `hourly_rate numeric(14,2)`,
  `archived_at`. Se archiva y se restaura; no se borra.
- `service_types`: `id`, `tenant_id`, `name` (1 a 80, único), `variant_id`, `archived_at`. La variante es un servicio
  activo del catálogo: **de ella salen el IVA, las retenciones y el producto de Siigo**, que hoy ya viven ahí. No se
  copian en el tipo de servicio, porque serían dos fuentes para la misma tasa. La pantalla 10 los muestra, no los edita.
- `scope_templates`: `id`, `tenant_id`, `name` (1 a 120), `content jsonb` (fases, ítems y horas por rol, sin precios).

Un cambio en un rol o un tipo no toca las cotizaciones existentes: cada una guarda su foto.

### `quotations.quotations`

Columnas nuevas, todas nullable (`null` en lo que existe):

- `project_stage text`, CHECK `IN ('Estimating','Pricing','Ready')`.
- `project_plan jsonb`: el plan completo, §4.1. Va en columna aparte y no dentro de `project_scope`: un pod anterior que
  guarde un `project_scope` con campos que no conoce los perdería sin error.
- `lead_member_id uuid`, `estimator_member_id uuid`, `promised_on date`, `client_request text` (5000).
- `approved_at timestamptz`, `approval_channel text`, `approval_recorded_by uuid`.

**`project_plan` distinto de `null` es lo que distingue una cotización nueva de una de noviembre.** Las de noviembre
siguen su camino (§9).

Tablas nuevas: `project_approval_links` (§7) y `project_quotation_comments` (autor, texto de 1 a 5000, adjuntos por
Storage, fecha). Todo el `Up` es aditivo: no borra ni reescribe datos.

### 4.1 El plan

- `name` (1 a 200), `assumptions` y `exclusions` (hasta 5000 cada uno).
- `phases[]` (máximo 30): `id`, `name`, `optional`, `price`, `items[]`. `items[]` sueltos, sin fase.
- Ítem (máximo 300 en total): `id`, `text` (1 a 2000), `detail` (hasta 5000; lo ve el cliente y será la descripción de
  la historia), `estimates[] { roleId, hours }`, `serviceTypeId`, `value`.
- `rates[] { roleId, name, hourlyRate }`: foto de los roles al crear la cotización. El líder la cambia sólo aquí.
- `serviceTypes[]`: foto de nombre, variante y tasa de los que usa el documento.
- `pricingMode` (`PerPhase` o `Global`), `globalPrice`, `billingMode` (`Fixed` o `Executed`), `milestones[]`,
  `support { days, price, serviceTypeId }`, `clientView { showPhasePrices, showHours }`.

Los ids de fase e ítem los genera la pantalla y no cambian: la entrega 2 los usa para épicas e historias.

## 5. Reglas

### Etapas

`Estimating` → `Pricing` → `Ready`.

- **Pasar a precio** exige al menos un ítem, todas las fases con nombre y todos los ítems con horas. Si falta algo:
  `422 quotation.project.scope_incomplete`.
- **Pasar a vista del cliente** exige precio, tipo de servicio y valor en cada ítem, y plan de pagos cuadrado:
  `422 quotation.project.pricing_incomplete`.
- **Devolver a estimación** se puede desde `Pricing` y `Ready`, con una nota opcional que queda como comentario.
- En `Estimating` sólo se edita el alcance; en las otras dos, alcance y precio. Un ítem que se queda sin horas o sin
  valor después de avanzar impide enviar, con el mismo código.
- Aprobada, anulada o vencida: de sólo lectura (`quotation.quotation.not_editable`, ya existe).

### Precio

- Los precios se escriben y se guardan **antes de IVA**, en la moneda del documento. Es distinto de noviembre.
- El sugerido de un ítem es la suma de horas por tarifa. El de una fase, la suma de sus ítems. Lo calcula el backend.
- El precio manda y el valor de los ítems lo reparte: la suma de los ítems de una fase tiene que ser igual al precio de
  la fase, o al global. Si el líder escribe el precio y no los valores, el backend lo reparte en proporción al sugerido
  y deja el residuo en el último ítem.
- En `PerPhase` no hay ítems sueltos. En `Global` no hay fases opcionales.
- **Una línea del documento por tipo de servicio usado**, con la variante de ese tipo, cantidad 1 y la suma de sus
  ítems. Respeta «una línea por variante» y deja IVA, retenciones y PDF en el cálculo de siempre. Dos tipos con la misma
  variante caen en la misma línea.
- `QuotationItem.UnitPrice` lleva el IVA adentro. La línea guarda `valor × (1 + tasa)` a dos decimales y **no** pasa por
  `PriceRounding`: redondear el precio con IVA movería la base que el líder escribió. La base de la línea tiene que dar
  exacto el valor.
- Si la compañía no cobra IVA, o la moneda no es la de su país, la tasa efectiva es 0 y la línea vale lo mismo que su base.
- El total no incluye las fases opcionales. `totalWithOptional` va aparte.

### Plan de pagos (`Fixed`)

- Hito: `name` (1 a 120), `trigger` (`Approval`, `PhaseDelivery` con `phaseId`, `Closing`, `Date` con `date`) y `unit`
  (`Percent` o `Amount`) con su `amount`.
- Los hitos suman exacto el total sin opcionales y sin soporte. El último por porcentaje absorbe el residuo.
- Un hito `PhaseDelivery` no puede apuntar a una fase opcional ni a una que ya no existe.
- El soporte con precio se suma al total y agrega un hito `Closing` propio, fuera de la suma anterior.
- En `Executed` no hay hitos, salvo un anticipo opcional con `trigger: Approval`. El documento dice que el precio es un
  estimado por fase.
- **Una fase opcional que el cliente acepta al aprobar** suma un hito por su precio, que se cobra con la entrega de esa
  fase. Los demás hitos no cambian: el cliente aprueba los montos que leyó.

## 6. Contrato HTTP

Prefijo `/api/v1/tenants/{tenantId}/projects`. Todo es nuevo. Las escrituras sobre la cotización llevan `If-Match`.

| Ruta | Permiso |
| --- | --- |
| `GET`, `POST /roles` · `PUT /roles/{id}` · `POST /roles/{id}/archive`, `/restore` | leer `projects.read`, escribir `projects.manage` |
| Lo mismo en `/service-types` | igual |
| `GET`, `POST /scope-templates` · `PUT`, `DELETE /scope-templates/{id}` | igual |
| `GET /quotations` · `GET /quotations/{id}` | `projects.read` |
| `POST /quotations` (cliente, nombre, qué pidió, líder, fecha prometida) | `projects.manage` |
| `PUT /quotations/{id}/scope` | `projects.manage`, o el estimador con `projects.read` |
| `POST /quotations/{id}/submit-scope` (pasar a precio) | igual que `/scope` |
| `PUT /quotations/{id}/pricing` · `POST /quotations/{id}/pricing/preview` | `projects.manage` |
| `POST /quotations/{id}/ready`, `/return-to-estimation` | `projects.manage` |
| `PUT /quotations/{id}/client-view` | `projects.manage` |
| `POST /quotations/{id}/send` (por correo) · `POST /quotations/{id}/approve` (a mano) | `projects.manage` |
| `POST /quotations/{id}/pdf`, `/void` | `projects.read` · `projects.manage` |
| `GET`, `POST /quotations/{id}/tasks` | leer `projects.read`, crear `projects.manage` |
| `GET`, `POST /quotations/{id}/comments` | `projects.read` |

- **Las tarifas, el sugerido y los precios sólo viajan a quien tiene `projects.manage`.** Para los demás, `pricing` es
  `null`. Ocultarlos en la pantalla no alcanza: el técnico los vería en la respuesta.
- El detalle trae `progress` (fases, ítems, horas, ítems sin estimar) y `allowedActions`: la pantalla no repite las reglas.
- Las horas aceptan dos decimales y van de 0 a 9999,99. Un ítem «estimado» tiene más de 0 horas.

Permisos nuevos en `ProjectsPermissions`, con `RequiredModules: [Projects]` y su política: `projects.read` y
`projects.manage`. Los otros dos del lienzo, `projects.time.log` y `projects.billing.manage`, nacen con lo que protegen
(entregas 2 y 3). Con `projects` apagado, todo responde `403 tenancy.module_not_enabled`.

Códigos nuevos (422 salvo indicación): `projects.role.name_taken`, `projects.service_type.name_taken`,
`projects.service_type.variant_invalid`, `quotation.project.scope_incomplete`, `quotation.project.pricing_incomplete`,
`quotation.project.stage_invalid`, `quotation.project.customer_email_required`, `quotation.project.tasks_unavailable`,
`quotation.approval.not_found` (404), `quotation.approval.closed` (409). Los errores de campo van por `validation.failed`
con el mapa `errors`, incluido el plan que no suma (`errors.Milestones`).

Las rutas de noviembre (`/quotations/{id}`, `/items`, `/send`, `/order`…) rechazan una cotización con plan con
`422 quotation.project.stage_invalid`: si no, se podría editar o convertir por el lado.

## 7. Envío y aprobación

- **Enviar** exige `Ready`, vigencia y correo del cliente. Toma el lease de envío que ya existe (`IDocumentSendLeases`),
  guarda el enlace nuevo, manda el correo en el mismo request por un puerto propio y, si el proveedor lo acepta, deja la
  cotización en `Sent`. Si lo rechaza, revoca el enlace y la cotización queda como estaba. El enlace sólo aprueba una
  cotización en `Sent`.
- El token en claro sólo existe en ese correo. No va a la base, a un evento del outbox, a un log, a la auditoría ni al
  historial: es la regla de la encuesta de Soporte (`SupportSurveySender`). Por eso el correo no sale por el outbox.
- `project_approval_links`: `quotation_id`, `token_hash` (SHA-256, único), `quotation_version`, `created_at`, `revoked_at`.
  Reenviar o editar revoca el enlace anterior: **el cliente sólo aprueba la versión que se le mandó.**
- Público, sin sesión, con CORS y limitador propio, en `/api/v1/public/projects/{tenantSlug}`:
  - `POST /quotation/lookup { token }`: la vista del cliente. Trae sólo lo que la pantalla 5 muestra, según `clientView`.
    Nunca tarifas, sugerido, comentarios ni «qué pidió el cliente».
  - `POST /quotation/approve { token, acceptedOptionalPhaseIds[] }`.
  - Token mal formado, inexistente o de otra empresa: el mismo `404 quotation.approval.not_found`. Revocado, vencido o
    de una cotización anulada: `409 quotation.approval.closed`. Aprobar dos veces devuelve la aprobada, sin cambios.
- **A mano:** fecha (no futura), medio (`Phone`, `Meeting`, `WhatsApp`, `Email`, `Other`) y fases opcionales aceptadas.
  Por el enlace, el medio es `Link`.
- Aprobar pasa a `QuotationStatus.Approved`, recalcula líneas y total con las fases aceptadas, congela el plan, revoca
  el enlace, deja historial y auditoría, y publica `quotations.project-quotation.approved.v1` con ids. **No crea `Order`.**
- `Approved` es un valor nuevo del enum y hay que revisar a todos sus lectores: `ReportFilterEnums` y
  `QuotationsReportSource` (filtro y reporte), `ExportStatusLabels`, `QuotationExpirationProcessor` (no la vence) y la
  foto de Pipeline, cuyo CHECK sólo admite `Sent` y `Converted`: en esta entrega el negocio la sigue viendo enviada.

## 8. Tareas

Se usa el motor de tareas internas de Soporte, no uno nuevo. El owner ya eligió un solo motor el 2026-11-22, y trae
«Tareas», asignación, avisos, escalamiento y push. **No hay ticket de cotización:** el dueño del trabajo es la
cotización, y la tarea sólo la señala.

- `support.tickets` gana `origin_kind text`, `origin_id uuid` y `origin_role text`, nullable. Con origen `ProjectQuotation`, la tarea trae el
  enlace a la cotización en su detalle y en la bandeja.
- Quotations usa el puerto `IProjectQuotationTasks`, implementado en Bootstrapper sobre la aplicación de Soporte.
- Estados que ve la cotización: `New` es «Por hacer», `Open` y `WaitingInternal` «En curso», `Resolved` y `Closed` «Hecha».
- El detalle es obligatorio en Soporte y opcional en el lienzo: vacío, se guarda el número y el nombre de la cotización.
- «Estimar alcance y horas» lleva `origin_role = ScopeEstimation`. Crearla o reasignarla fija `estimator_member_id`.
  Pasar a precio la resuelve, por un evento del outbox. Si se devuelve a estimación, se reabre;
  si ya estaba `Closed`, que no tiene salida, se crea otra.
- **Con `support` apagado** la cotización funciona igual y el bloque de tareas dice que no está disponible
  (`tasksAvailable: false`; crear responde `quotation.project.tasks_unavailable`). El líder elige el estimador en la
  cotización. No se agrega `support` a las dependencias de `projects`: rompería a las empresas que ya tienen uno sin otro.

## 9. Las cotizaciones de proyecto de noviembre

Sin migración de datos. Las que existen conservan sus rutas, su precio con IVA y su paso a pedido. Crear una nueva con
`POST /quotations` y `kind: "Project"` se cierra cuando el frontend nuevo esté en producción, en una tarjeta aparte. Así
el backend se puede desplegar primero.

## 10. Rebanadas

1. **Configuración:** módulo `Projects`, permisos, roles, tipos de servicio y plantillas.
2. **Alcance y horas:** crear la cotización, editar el alcance, comentarios, etapas y lista.
3. **Tareas:** origen en Soporte, generar desde la cotización, cierre automático.
4. **Precio y pagos:** tarifas, servicio e IVA por ítem, modalidad, hitos, soporte, PDF.
5. **Envío y aprobación:** correo, enlace público, aprobación a mano, estado `Approved`.

Cada una va detrás de la anterior, porque comparten el agregado. La 3 puede ir después de la 4.

## 11. Pruebas

TDD, con RED y GREEN literales. El caso base es el del lienzo, con los valores escritos a mano en la prueba:

- Fases 12, 31, 16 y 9 millones, más una opcional de 9,5. Total 68.000.000; con opcional 77.500.000.
- Gravado al 19 %: 7.000.000. Exento: 61.000.000. IVA 1.330.000. Total con IVA 69.330.000.
- Hitos 40/30/30: 27.200.000, 20.400.000 y 20.400.000.

Además: la base de una línea da exacto el valor con las reglas de redondeo de COP, USD y EUR; un porcentaje que no
divide exacto; compañía sin IVA; el técnico no recibe `pricing`; el enlace de una versión editada no aprueba; dos
aprobaciones a la vez dejan una; aprobar no crea filas en `quotations.orders`; otra empresa responde 403; `support`
apagado; una cotización de noviembre se sigue editando y convirtiendo; `ProjectsLayerTests`; purga de la empresa.

## 12. Decisiones

Del owner: sin ticket de cotización; tareas desde la cotización; sin pedido y con cobros en el proyecto; lo demás, como
el lienzo.

De este diseño, por revisar:

1. **Tareas sobre el motor de Soporte** (§8). La alternativa, un motor propio en Proyectos, funciona sin el módulo
   Soporte, pero deja dos bandejas de tareas y repite avisos, escalamiento y push.
2. **Tarifa por rol, no por colaborador.** El lienzo lo marca como pendiente y dibuja rol.
3. **El IVA y el producto de Siigo salen del catálogo** (§4), no se escriben en la configuración de Proyectos.
4. **La fase opcional aceptada agrega su propio hito** (§5). El lienzo deja abierto recalcular los porcentajes.
5. **`projects.read` y `projects.manage` reemplazan a `quotations.quotation.*`** en estas cotizaciones (P1 de noviembre).

Fuera de esta entrega: proyecto, tablero, horas trabajadas, cobros, prefactura, factura en Siigo, entrega y acta; aprobar
por WhatsApp; aceptar una fase opcional después de aprobar.

Risk: alto. Toca el cálculo de la cotización, agrega un estado que leen otros módulos y abre una ruta pública.
