---
paths:
  - "src/Modules/Projects/**"
  - "tests/Modules/Projects/**"
  - "src/Modules/Notifications/Modules.Notifications.Infrastructure/InApp/ProjectsInAppConsumer.cs"
  - "src/Bootstrapper/ProjectBillingNoticeRecipients.cs"
  - "src/Bootstrapper/ProjectNoticeRecipients.cs"
  - "src/Bootstrapper/ModuleNoticeRecipients.cs"
  - "src/Bootstrapper/ProjectsPdfGateway.cs"
  - "src/Bootstrapper/ProjectsTenantLogo.cs"
  - "src/Bootstrapper/ProjectsWorkCalendar.cs"
---

# Proyectos

Reglas de `qep-backend` que no se deducen leyendo el código. Se cargan solas al leer o editar un
archivo que coincide con `paths` (arriba). Las reglas generales están en [`CLAUDE.md`](../../CLAUDE.md).
Spec: `docs/superpowers/specs/2026-12-21-projects-customer-reference-587-design.md`.

- **El alta en blanco (`POST /projects`) exige sólo `projects.manage`, no `customers.customer.read`** (decisión del owner, 2026-12-21). La
  respuesta muestra `customerName`, un nombre de la propia empresa y sólo de un id que ya se conoce; exigir además el permiso de Clientes
  impediría crear proyectos a quien sólo gestiona proyectos. El aislamiento no cambia: un cliente de otra empresa da 422. Lo fija
  `CreatingABlankProjectDoesNotNeedToReadCustomers`.
- **El 422 `projects.project.customer_not_found` marca el campo que el formulario tiene.** El alta en blanco responde `errors.customerId`
  (`ProjectWriteRules.CustomerNotFound`); desde cotización no hay campo de cliente y responde `errors.quotationId`
  (`QuotationCustomerNotFound`). La unidad de trabajo, que comprueba el cliente bajo candado, no sabe qué formulario la llamó y lanza el de
  cliente: `CreateProjectFromQuotationHandler` lo traduce. No agregues ahí una comprobación previa ni hagas que la unidad de trabajo elija la
  clave mirando `QuotationId`.
- **Cambiar el nombre y el responsable** (tarjeta 800, spec `2026-12-25-project-update-800-design.md`). `Project.Update` no llama a
  `EnsureWritable` a propósito (en pausa se edita): llama a `EnsureNotFinished`. El responsable se valida sólo si cambia. Nadie copia el nombre en otra tabla, y quien copie el nombre o el
  responsable tiene que decidir qué pasa al cambiarlo.
- **El cobro facturado congela al responsable del proyecto, y a él le cuenta la venta el informe** (tarjeta 817, spec
  `2026-12-25-project-charge-advisor-817-design.md`). `ProjectCharge.InvoicedResponsibleMemberId` lo asignan sólo `SetInvoice` (si el cobro estaba
  `Confirmed`; corregir no lo toca) y `MarkInvoicedElectronically`, y lo sueltan `RemoveInvoice` y `ReleaseElectronicInvoice`. Se lee con
  `IProjectRepository.FindResponsibleAsync`, justo antes de escribir (con el candado del cobro, o después de la llamada al proveedor y en cada
  reintento): **no** uses el `Project` ya cargado, que `FindAsync` rastrea y sigue con el anterior. Puede ser `null` en un cobro facturado (un pod
  viejo durante el despliegue), y el informe lo respalda con el responsable vigente. Un pod viejo que quita y vuelve a poner la factura puede dejar
  al anterior: README, «De quién es la venta». `SetInvoice` devuelve los campos que cambiaron (tarjeta 818) y de ahí sale la auditoría
  (`ProjectInvoiceFields.ContractNames`): facturar nombra los cinco y una corrección, sólo el número o la fecha, nunca al responsable.
- **El dinero de un proyecto sale sólo por `IProjectsBillingPlanSource` y de lo congelado** (spec `2026-12-22-project-billing-plan-631-design.md`,
  tarjeta 631). Los hitos y el soporte se leen de `ProjectApproval`, que `Quotation.ApproveProject` congeló; nunca de `ProjectPricing.Milestones` ni
  de `ProjectMilestoneAllocation.Allocate`, que no garantizan lo congelado. No sumes montos a `IProjectsQuotationSource`, a
  `ProjectsQuotationFacts` ni al tablero (`ProjectBoardDto`): el tablero no muestra dinero y lo fija `TheBoardRoutesStillCarryNoMoney`. La ruta pide
  `projects.billing.manage`, no `projects.manage`. El adaptador no calcula ni decide: las sumas y las reglas de cobro van en el handler. El disparador de un hito (`ProjectsBillingMilestone.Trigger`)
  cruza el puerto como enum y se traduce **por nombre** en `ProjectsBillingPlanSource.TriggerOf`; el nombre que viaja por HTTP es el de
  `Modules.Projects.Domain.ProjectMilestoneTrigger`, y no se compara como texto (tarjeta 681). **Una
  sola excepción** (tarjeta 638, contrato aprobado por el owner): `ProjectBoardDto.AdvanceHold` lleva `percent`, `amount` y `currency` (la moneda congelada, tarjeta 702) del anticipo pendiente,
  y sólo con `projects.billing.manage` (sin él, `null`); la prueba no se relaja, afirma además que el aviso viene sin cifras.
- **La rentabilidad se calcula sólo en `ProjectProfitabilityCalculator` y no se guarda** (spec `2026-12-23-project-profitability-673-design.md`,
  tarjeta 673). El costo se redondea **por registro** y los totales suman lo redondeado: minutos, costo y minutos sin costo cuadran por fase más fuera
  del alcance y por persona; los márgenes no cuadran entre sí (total: lo cobrado; fase: su valor; persona: su tarifa) y no se «arreglan». El valor de
  una fase por cotización es la suma de sus ítems (`ListItemValuesAsync`, único consumidor `ProjectBillingPlanReader`; el adaptador no suma), no el
  estimado ni la base de un hito. Lo cobrado y lo acordado salen de `ProjectChargeTotals`, el mismo del plan de cobro; `revenueCharges` sale de
  `ProjectChargeTotals.BilledIn` y la suma de sus `value` es `revenue`.
- **El costo de un rol no cuelga de `ProjectRole`** (spec `2026-12-23-project-role-cost-672-design.md`, tarjeta 672). Vive en `role_costs` con su
  propio repositorio y sus dos rutas con `projects.billing.manage` (no `CanSeeRates`, que es `projects.manage`); ninguna otra respuesta lo trae, ni
  con el permiso. Cuál rige en una fecha lo decide **sólo** `ProjectRoleCosts.InForce`: no en el SQL ni en un handler; sin costo no es 0 y no se toma
  el de otra moneda. La cifra no va a la auditoría, los logs ni el mensaje o `actualValue` de una excepción.
- **El hito de una fase opcional agregada se une sólo en `ProjectBillingPlanReader`** (spec `2026-12-23-project-optional-phase-milestone-670-design.md`,
  tarjeta 670). Vive en `project_added_milestones`, fuera del agregado, con su monto **congelado al agregar**: no se recalcula ni se guarda en
  `Project`, `QuotedScope`, el tablero o la auditoría. Nadie más que ese lector consume `IProjectsBillingPlanSource` (lo fija
  `OnlyThePlanReaderDependsOnTheBillingPlanSource`): quien lea el plan por el puerto no ve los hitos agregados y marcarlos daría 404. Los
  porcentajes se calculan al leer (`ProjectAddedMilestonePlan.Merge`), no se guardan. Su id es propio, no el de la fase.
- **Segunda excepción a «el dinero sale sólo por `IProjectsBillingPlanSource`»: el informe de ventas lee `projects.project_charges` por SQL**
  (tarjeta 666, contrato aprobado; tarjeta 696). `OrdersReportSource` (Bootstrapper) toma los cobros `Invoiced` y `Paid` con sus montos
  congelados (`base`, `tax_amount`, `currency`) y los suma al informe como ventas con origen `Project`. Lo pide `reporting.orders.read`, **no**
  `projects.billing.manage`: quien lee el informe ve el dinero ya facturado de los proyectos sin poder ver el plan ni las tarifas. No es una
  fuga que haya que cerrar ni un motivo para sumar el permiso del cobro al informe; tampoco abre otro camino a lo que aún no se cobró (el plan,
  las tarifas y las horas siguen detrás de `projects.billing.manage`). Las columnas leídas están en `sql-entre-modulos.md`.
- **Horas facturables: el cobro reclama el registro por `charge_id` y el estado se deriva, no se guarda** (spec `2026-12-22-project-time-billing-647-648-design.md`,
  tarjeta 647). `project_time_entries.charge_id` es el reclamo; el FK a `project_charges` es `ON DELETE SET NULL` porque el purgador de la empresa
  borra los cobros antes que los registros y un `Restrict` lo trabaría. `CK_project_time_entries_claim` impide un registro no facturable con cobro.
  El estado (`Unbilled`, `InDraft`, `Billed`, `NonBillable`) lo decide `TimeEntryBilling.StateOf` en memoria y, en SQL, el filtro `state` de
  `TimeEntryRepository.ListByProjectAsync`, `UnbilledRows` y `ListClaimableAsync`: **cuatro sitios con la misma regla**; si cambias uno, cambian los
  otros (las pruebas de integración recorren los cinco estados del cobro por los cuatro; no comparten predicado porque proyectan filas distintas). Un cobro anulado (`Voided`) o sin cobro cuenta como `Unbilled`. La tarifa de una persona
  la arma `ProjectMemberRates` (rol del equipo y `ProjectRateCard`: la cotizada, o la de la configuración en la moneda del proyecto; sin tarifa en esa moneda no hay valor); la reutiliza el corte.
- **El borrador por horas no guarda montos ni líneas: se calculan al leer** (spec `2026-12-23-project-charge-drafts-650-design.md`, tarjeta 650).
  `project_charges` de un `Draft` vale 0 en sus montos; el único camino a sus cifras es `ProjectChargeDraftReader` + `ChargeDraftCalculator`. No
  los guardes «para la lista» ni los sumes en otro sitio. Crear el borrador reclama las horas bajo el candado del consecutivo
  (`ProjectChargeWriter.CreateDraftAsync`), subiendo su `Version`; nunca por `UPDATE` directo. Un borrador abierto por proyecto
  (`IX_project_charges_open_draft`, de cualquier `kind`).
- **El corte vigente sale sólo de `BillingCutSchedule`** (tarjeta 650): plan de cobro, horas sin cobrar, borrador y detalle de un cobro (tarjeta 725; el
  corte que muestran el plan y el detalle sale de `ProjectBillingCutFacts`, con `nextCutOn` sólo en `Executed`, y no es parte de lo congelado). Nadie vuelve a llamar a
  `BillingCut` directo; un día cambiado guarda el último corte que de verdad pasó y el anterior a ése con el día que regía antes del cambio
  (`PreviousCutBeforeChange`): ese corte puede seguir pendiente, y con el día nuevo su período empezaría mal. Se calcula antes de mutar los ajustes.
- **Confirmar congela y desde ahí nada se recalcula** (spec `2026-12-23-project-charge-confirm-651-design.md`, tarjeta 651): montos, empresa, fases y una
  línea por hora en `project_charge_lines`. El detalle de lo confirmado sale de ahí (`charge.Phases` no nulo) y `billed` suma esas líneas. Las horas
  se leen **una sola vez, con seguimiento** (`ListByChargeForUpdateAsync`), y esas instancias calculan y suben su `Version`. Confirmar, borrar el borrador y
  anular pasan por `HoldTimeEntry`/`ReleaseTimeEntry`: toda hora que queda o sale sube su `Version`; nunca por `ExecuteUpdate` ni confiando en el
  `SET NULL` de la FK. Dos confirmaciones a la vez chocan en `PK_project_charge_lines` antes que en la versión del cobro; `ProjectsUnitOfWork` la
  traduce a 412, igual que la FK de las líneas al cobro (confirmar mientras otra petición borra el borrador). Editar una hora de un borrador no sube la versión del cobro: confirmar congela lo que vale en ese instante.
- **El último corte es estrictamente anterior a hoy, y las horas sin cobrar se suman por moneda y por registro** (spec `2026-12-22-project-time-billing-647-648-design.md`,
  tarjeta 648). `BillingCut.LastBefore(today, cutDay)` (envuelta por `BillingCutSchedule`) no incluye hoy: el día de corte, el último corte es el del mes pasado, porque las horas de hoy aún no
  están cortadas; `NextOn` sí devuelve hoy. `ProjectsBillingPlan.CutDay` no lleva valor por defecto (un `null` callado sería «último día»). `GET …/billing` y
  `GET /projects/unbilled-time` usan el mismo día, o las dos pantallas darían cortes distintos. La vista no suma minutos × tarifa de un total: agrupa por
  minutos y multiplica el valor **redondeado de un registro** por el conteo (`HourValue.Of`), para que coincida con la lista de horas. `values` va por moneda
  (nunca un solo número) y una moneda sin nada valorado no sale; lo no valorado va en `unpricedMinutes`. Lo sin cobrar es el tercer sitio de la regla del
  estado (`TimeEntryBilling`, filtro `state`, `UnbilledRows`): si cambia uno, cambian los tres. Un proyecto `Fixed` no entra ni en las opciones, y
  `oldest` y `oldestDate` son sólo de lo facturable sin cobrar. Las consultas son constantes (`ProjectMemberRatesLoader.LoadManyAsync` arma varios proyectos en
  lote): no lo llames en un bucle.
- **Quien cobre horas debe subir la `Version` de los registros o tomar un candado común** (revisión final de la tarjeta 647). El reclamo lo pone el
  borrador (`Project.ClaimTimeEntry`, tarjeta 650). Si confirma o reclama registros sin subir su `Version` (concurrencia
  optimista) ni tomar un candado que compartan `PUT`, `DELETE` y `PUT …/billable`, uno de ellos en vuelo suelta, edita o borra una hora de un cobro
  ya confirmado, y nadie recibe el 412. Esas tres rutas dependen de la `Version` del registro (token de concurrencia): una prueba de persistencia
  (`TwoScopesSettingTheSameEntryAsideTheSecondOneGetsTheConcurrencyConflict`) fija el comportamiento.
- **Una vista de toda la empresa no se cae por un proyecto roto** (tarjetas 648 y 720): `ProjectBillingPlanReader.ReadManyAsync` omite al cotizado sin plan o con un plan
  ilegible y registra un `LogError` con el id del proyecto y el de su cotización; `ReadAsync` (un solo proyecto, `GET …/billing`) sigue lanzando. El
  aislamiento vive en `ProjectsBillingPlanSource.FindManyAsync`: un jsonb ilegible (un nombre de enum desconocido) tumba la consulta al materializar,
  así que ahí se relee cotización por cotización y se omite sólo la rota; un número desconocido materializa y se aísla al traducir (`PlanOf`). Las
  fallas de base y la cancelación suben siempre. Los hitos por fecha y el anticipo pendiente de la lista leen por el mismo `ReadManyAsync`, que es
  quien registra; la lista muestra ese proyecto sin anticipo pendiente y sin plazo de soporte. Lo mismo con el alcance cotizado (tarjeta 812): `ProjectRepository.ListAsync`
  lee los `quoted_scope` en una consulta aparte y, ante un jsonb ilegible, relee proyecto por proyecto; el estimado que no se puede calcular lo aísla
  `ProjectEstimate.MinutesOf`. Ese proyecto sale sin estimado y registrado, y su tablero sigue fallando: no vuelvas tolerante el converter ni el dominio.
  La relectura de a una vive sólo en `ReadableRows` (`BuildingBlocks.Infrastructure`): no la copies. Las cotizaciones aprobadas sin proyecto pasan por
  ahí también (`ListApprovedProjectPlansAsync`).
- **El anticipo no se guarda: se calcula al leer** (spec `2026-12-22-projects-advance-hold-638-design.md`, tarjeta 638). El proyecto espera el
  anticipo si la cotización lo exige (`ProjectsBillingPlan.AdvanceRequired`, del plan, **nunca copiada al proyecto**), nadie quitó la exigencia
  (`project_advance_waivers`) y algún hito `Approval` congelado no tiene un cobro `Paid` (`ProjectAdvance.IsPending`). No guardes un «esperando
  anticipo» ni lo actualices desde los handlers de pago: se desincroniza, y sube la versión del tablero con cada pago. Los pagos se buscan por
  **proyecto e hito**, nunca sólo por hito (los ids de hito salen de la foto de cada cotización y la siembra los repite). La regla de mover vive en
  `Project.MoveStory(…, advancePending, …)`, no en el handler; la lectura compartida, en `ProjectAdvanceReader`. La lista la pide en lote (una
  consulta de planes, de exigencias quitadas y de pagos, nunca una por fila): los planes los lee `ListProjectsHandler` una vez y los pasa a
  `ListWaitingAsync`, porque también dan el plazo de soporte. Nunca pauses el proyecto por el anticipo (CA-4) ni bloquees el tiempo.
  En un proyecto terminado el tablero y la lista no lo preguntan (tarjeta 835); `FindPendingAsync` sigue respondiendo ahí porque quitar la
  exigencia es dinero: no muevas la guarda a él.
- **Quitar la exigencia no pide `If-Match` ni sube la versión del proyecto, y vale para siempre.** Su fila vive fuera del agregado
  (`ProjectAdvanceWaiver`, llave primaria por proyecto) justo para no usar el token de versión del tablero: quien cobra chocaría con quien mueve
  historias. El motivo se guarda ahí y no viaja a la auditoría (sólo nombres de campos). Dos quitas a la vez las separa la llave primaria, que
  `ProjectsUnitOfWork` traduce por nombre a `projects.project.advance_not_pending`.
- **Marcar un hito toma el candado del consecutivo ANTES de leer el cobro del hito** (spec `2026-12-22-project-charge-milestone-633-design.md`,
  tarjeta 633). `ProjectChargeWriter` abre la transacción, pide el número (`ProjectChargeNumberGenerator`, cuyo `UPDATE … RETURNING` deja bloqueada la
  fila del contador de la empresa hasta el commit) y sólo entonces lee el cobro más reciente del hito: así dos clics a la vez dejan uno solo y el
  segundo recibe el 409 del contrato. Si la lectura va antes, o se quita el candado porque «los índices ya alcanzan», el segundo clic puede saltar
  primero el índice del número y recibir un 412 que no es el del contrato. Los índices únicos parciales de `project_charges` son la red, no la
  defensa. Lo fija `TwoClicksAtOnceLeaveOneCharge`. Anular un hito pendiente usa el mismo candado.
- **El origen de la factura de un cobro decide qué se puede tocar a mano** (spec `2026-12-22-projects-charge-invoice-payment-635-design.md`,
  tarjeta 635). `ProjectCharge.InvoiceSource` (`Manual` o `Electronic`) es lo único que separa una factura escrita a mano de la que vendrá de la
  factura electrónica de QEP: corregirla o quitarla es 422 `projects.charge.invoice_electronic`, y un cobro pagado da `projects.charge.paid` primero,
  también con factura electrónica (el pago se mira antes). Nunca deduzcas el origen de la forma del número ni preguntándole a Facturación (Projects
  no la referencia). La rebanada de la factura electrónica escribe `Electronic` por el agregado, no por SQL: las pruebas de hoy lo ponen por SQL
  (`AnElectronicInvoiceIsNotTouchedByHand`). La marca la escribe `MarkInvoicedElectronically` al emitir (tarjeta 677). «Hoy» para rechazar una fecha de pago futura es el de la empresa
  (`ITenantClock`, pasado al agregado como `today`), nunca `DateTime.UtcNow`: a las 22:00 en Bogotá ya es mañana en UTC.
- **Una factura electrónica viva frena anular el cobro, escribirle la factura a mano y anular su prefactura aceptada** (tarjetas 677 y 740): `ProjectInvoiceGate.LiveElectronicInvoices`,
  que lee `IProjectChargeElectronicInvoices` (con el módulo apagado, vacío). `void`, `PUT …/invoice`, `…/pre-invoice/void` y `PUT …/payment` toman **antes** el candado del cobro
  (`LockChargeInvoicingAsync`) y deciden dentro de la transacción; sin él, anular y emitir a la vez dejan las dos cosas. Marcar el cobro con la
  factura ya emitida no mira el gate: la factura existe afuera. La prefactura vigente sin aceptar sí se anula: no respalda la factura (`CanVoidPreInvoice`).
- **`DELETE …/invoice` lleva cuerpo (el motivo) y el parámetro lleva `[FromBody]` explícito.** Las minimal APIs no infieren el cuerpo de un
  `DELETE`: sin el atributo el host falla al armar la ruta. El motivo no viaja a la auditoría (sólo nombres de campos) y por eso se guarda en
  `invoice_removed_reason`; quitar la factura de un cobro pagado exige quitar antes el pago, y no se quita el pago «por debajo».
- **Dos creaciones a la vez del mismo proyecto: el índice, el interbloqueo y el 500 del 2026-12-22** (spec `2026-12-22-project-creation-race-409-682.md`,
  tarjeta 682). El choque ya se traduce por nombre de índice (`IX_projects_tenant_quotation` → 409 con el `projectId` del ganador); la hipótesis de la
  tarjeta, que saliera 500 por no traducirlo, no se sostuvo (`TwoCreationsPastTheGateAreSeparatedByTheIndex` lo fuerza). Lo que sí faltaba es el
  interbloqueo (`40P01`) y la falla de serialización (`40001`) al guardar: llegan envueltos en `InvalidOperationException`, así que
  `ProjectsUnitOfWork` los traduce con `WriteRaces.IsRace` (`BuildingBlocks.Infrastructure`, compartida con Ai, Automations y Clientes) a 412 `concurrency.conflict`, y `CreateProjectFromQuotationHandler` los vuelve 409 si ya hay
  un proyecto de la cotización guardado. La causa del 500 intermitente original **no se confirmó** (el cuerpo no se guardó); si reaparece, el
  mensaje de `TwoCreationsAtOnceLeaveOneProject` trae los cuerpos y la excepción de `platform.request_failures`: si es una carrera sin traducir,
  se traduce; si es una falla de conexión, un 500 es lo correcto. No traduzcas toda excepción transitoria a 409.
- **El proceso de los hitos por fecha no vuelve a marcar un hito con CUALQUIER cobro, y por eso difiere de marcar a mano** (spec
  `2026-12-22-project-milestone-auto-charge-640-design.md`, tarjeta 640). `ProjectChargeWriter.ChargeDueMilestoneAsync` devuelve `false` si el hito
  tiene un cobro en el estado que sea, también `Voided`; marcar a mano (`latest is { CanChargeAgain: false }` en `CreateUnderLockAsync`, y `CanChargeAgain` es `Status == Voided`) deja volver a marcar uno anulado. Reusar la condición de
  la mano vuelve a cobrar lo que una persona anuló. La guarda está dos veces a propósito: `ListTouchedMilestonesAsync` (cualquier estado) evita
  trabajo, y la lectura bajo el candado del consecutivo es la defensa; para ver `AVoidedMilestoneOrChargeIsNotMarkedAgain` en rojo hay que
  relajar las dos. Esa lectura va **después** del `NextAsync` (como en `TwoClicksAtOnceLeaveOneCharge`): si va antes, con dos réplicas el índice
  `IX_project_charges_live_milestone` deja un solo cobro pero la que pierde falla, y lo único que lo delata es el error registrado, que
  `TwoReplicasAtOnceLeaveOneChargeAndOneEvent` afirma que no existe. Lo demás: no usa `IExecutionContext` ni `ProjectsCaller` (fuera de una petición
  `SubjectId` lanza), audita con `PublishSystem` (actor `Guid.Empty`, `System`), «hoy» es el de la empresa en el instante del tick (`<=`, no `==`:
  recupera los días con el proceso apagado) y la empresa que no está `Active` no se toca.
- **Qué permite un cobro lo dicen sus `Can…`, y el composer no mira el estado** (spec `2026-12-22-project-charge-debt-687-design.md`, tarjeta 687).
  `ProjectCharge.CanVoid`, `CanInvoice`, `CanEditInvoice`… son la única regla: los métodos del agregado deciden con ellas y
  `ProjectChargeComposer.ActionsOf` sólo nombra las que dan `true`. Para decidir qué se permite no compares `Status` ni `InvoiceSource` (ni
  `InvoiceNumber is null`) en el composer ni en un handler (sumar totales por estado, como `ProjectBilling`, no es decidir), y una acción nueva empieza por su propiedad `Can…` (más su `Ignore` en `ProjectsDbContext`). Lo único que el
  composer sigue decidiendo es que el cobro anulado sea **el más reciente** de su hito o del soporte, porque necesita los demás cobros. Por lo mismo,
  `RemovePayment` de un anticipo lo cruza también con `ProjectAdvance.IsInUse` (tarjeta 655): si otro cobro vigente lo descontó, no se ofrece.
- **El aviso del hito por fecha: los destinatarios salen del permiso, la clave es el cobro y no lleva montos** (spec `2026-12-22-project-milestone-due-notice-641-design.md`, tarjeta 641).
  `ProjectsInAppConsumer` pregunta quién recibe el aviso a `IProjectBillingNoticeRecipients` (adaptador `ProjectBillingNoticeRecipients` de Bootstrapper, con
  `ModuleNoticeRecipients` y `ProjectsPermissions.BillingManage`): nunca compares el rol `admin` ni leas `tenancy.memberships` desde Notifications, porque dejas
  por fuera los roles propios que conceden el permiso. Lo pide con `InAppOutboxConsumer.AskAsync`, en un scope propio por mensaje (`TenantRoleCatalog` recuerda los roles durante su scope), que **lanza** si
  falla: un `catch` que devuelva vacío pierde el aviso sin rastro. Sin tope de destinatarios. La clave `project-milestone-due:{chargeId}` es el cobro, no el mensaje ni sólo
  el `milestoneId` (los ids de hito se repiten entre cotizaciones). `data` lleva nombres y ninguna cifra: el permiso se revisa al crear el aviso, no al leerlo. El aviso no
  se resuelve solo. Una prueba de destinatarios no usa un doble del puerto (seguiría en verde con el adaptador roto) y la de otra empresa necesita que esa empresa tenga a
  alguien con el permiso.
- **Un aviso de la campana de Proyectos dirigido a una persona pasa por `CanReceiveAsync`, y el módulo se pregunta aparte** (tarjeta 815). El método
  de `ProjectsInAppConsumer` pregunta a `IProjectNoticeRecipients` con `AskAsync`, en un scope propio; lo usan el aviso de horas, el del plazo de soporte y los
  cuatro al líder de una cotización, y un aviso nuevo a una persona también. La excepción es `ProjectTimerRunningLong`, que no pregunta (la tarjeta 815 no lo incluía)
  y cuyas tres pruebas registran la empresa con `RegisterOwnerAsync`. Los adaptadores (también el de Compras) componen por `ModuleNoticeRecipients`, que pregunta el módulo con `ITenantWorkGuard.IsModuleEnabledAsync`: los permisos
  `projects.*` son de núcleo y `EffectivePermissionsAsync` no los apaga. Una prueba de la campana de Proyectos registra la empresa con
  `RegisterProjectsOwnerAsync` (ninguna nace con `projects`): con `RegisterOwnerAsync`, la que espera «ningún aviso» pasa sin probar nada.

- **Las tarifas de los roles de un proyecto salen congeladas del plan y se calculan al leer; el equipo vive en ajustes con versión propia** (spec
  `2026-12-22-project-team-645-design.md`, tarjeta 645). La tarifa cotizada llega por `ProjectsBillingPlan.RoleRates` (`IProjectsBillingPlanSource`, de
  `ProjectPricing.Rates`) y la decide `ProjectRateCard`: un rol cotizado usa la congelada (`Quoted`), uno que no, y todo proyecto en blanco, la de la
  configuración al leer, **en la moneda del proyecto** (`Settings`; tarjeta 713). **Nunca copies la tarifa en `project_team_members`** (la cotizada ya está congelada en su fuente y la de la
  configuración debe seguir a la configuración), ni la pases por `IProjectsQuotationSource`, `ProjectsQuotationFacts` o el tablero (lo fija
  `TheBoardRoutesStillCarryNoMoney` con una tarifa trampa). `RoleRates` no lleva valor por defecto: un plan sin tarifas sería en silencio «todo es de la
  configuración». La tarifa se oculta en `ProjectTeamComposer` con `projects.billing.manage`, no con `CanSeeRates` (que es `projects.manage`) ni en el
  endpoint. El equipo y su `version` viven en `ProjectBillingSettings`, **no en `Project`**: guardar el equipo no choca con quien mueve historias, y la
  rebanada 9 suma ahí sus columnas con la misma versión (`GET …/billing` devuelve la real; sin fila, 0). `member_id` y `role_id` son referencias blandas,
  sin llave foránea (el purgador borra los roles primero y los roles sólo se archivan); `ProjectsTenantDataPurger` y `ProjectsUserReferenceProbe` conocen
  las dos tablas. El primer guardado a la vez lo separa la llave primaria de los ajustes (`PK_project_billing_settings`: con la llave foránea del equipo EF
  inserta primero el padre; la del equipo queda traducida como red de seguridad) y `ProjectsUnitOfWork` la traduce por **nombre de índice** a 412: no lo
  captures en Application ni por `SqlState`.

- **El tipo de servicio de una historia es obligatorio al crearla en todo proyecto, y `null` en el `PUT` no completa ni borra** (spec `2026-12-22-blank-story-service-type-643-design.md`, tarjeta 643).
  `POST /stories` busca el tipo enviado en cualquier proyecto (`ProjectStoryServiceTypes.EnsureUsableAsync`, con `tenantId`: uno de otra empresa es `service_type_not_found`, no 403);
  sin él, **sólo un proyecto en blanco** toma el de por defecto (`FindDefaultAsync`) y uno con cotización sigue en `service_type_required`; el agregado exige el tipo en un solo sitio y
  Application decide el valor porque lo lee de un puerto. Nunca se elige «el primero» ni «el único» si no hay por defecto. En el `PUT`, `serviceTypeId` ausente o `null` es «no cambia»
  (a diferencia de `epicId` y `dueDate`, donde `null` borra): un tipo se completa o se cambia, no se quita, y el frontend viejo sigue editando. La regla de una historia del alcance
  cotizado (`SourceItemId`) vive en `Project.EnsureStoryAcceptsServiceType`, que el handler anticipa antes de buscar el tipo para que responda `from_quoted_scope` y no `service_type_not_found`.
  Hay historias cotizadas sin tipo y son normales (el ítem lo puede traer vacío si la cotización tiene `DefaultServiceTypeId`): se completan una vez.
- **Un corte queda atendido aunque no nazca borrador, y la marca sólo avanza** (spec `2026-12-23-project-monthly-cut-653-design.md`, tarjeta 653).
  `projects.project_billing_cuts.handled_through` se mueve con `IProjectBillingCutMarks.TryHandleAsync` cuando nace el borrador, cuando no hay horas
  (una hora tardía espera al corte siguiente) y cuando ya hay un borrador abierto (si no, al borrarlo o confirmarlo nacería otro con lo que alguien
  acababa de soltar). **No** se mueve sin empresa que factura (el corte espera) ni si el alta falló. No deduzcas el corte atendido de los cobros ni lo
  guardes en memoria o en `project_billing_settings` (su `version` es el `If-Match` de los ajustes): un borrador se puede borrar y un corte sin horas
  no deja cobro. La marca, el borrador abierto y las horas se leen **después** del candado del consecutivo; si no nace borrador, la transacción se
  deshace (el número vuelve) y la marca se escribe aparte.
- **El descuento del anticipo se calcula en un solo sitio y el saldo no se guarda** (spec `2026-12-23-project-advance-discount-655-design.md`,
  tarjeta 655). `ChargeDraftCalculator.Compute` recibe el disponible y devuelve los montos **ya descontados**: ni el DTO, ni el composer, ni el
  handler vuelven a restarlo de un total. Los fondos salen de `ProjectAdvance.FundsOf` sobre **una sola** `ListByProjectAsync` (pago y aplicado de
  la misma foto) y el saldo sólo se resta en `ProjectAdvanceDto.Of`. Cuánto se descontó a la base gravada y a la exenta sale de
  `ProjectChargeDraft.AdvanceSplit` (tarjeta 724), que lo deriva de las líneas y las bases, también las congeladas: **no se guarda** ni se vuelve a
  repartir. Confirmar con descuento sube la `Version` del cobro del anticipo
  (`HoldAsAdvance`, con la versión de la foto): nunca lo hagas por SQL ni `ExecuteUpdate`, o quitar el pago a la vez deja descontado dinero que
  nadie recibió. «En uso» es `ProjectAdvance.IsInUse`, el mismo en el handler de quitar el pago y en `allowedActions`. Quien cree la factura
  electrónica de un cobro toma los montos del cobro, **no** la suma de sus líneas: las líneas van sin descontar.
- **La prefactura decide en el cobro, y su número va después del candado de cobros** (spec `2026-12-23-project-pre-invoice-658-design.md`,
  tarjeta 658). Se congela la cuenta (una numerada se pudo entregar por fuera: para otra cuenta se anula y se genera) y los montos no se copian; la
  opción se lee viva y la cuenta sólo vale si es de la empresa que factura ese cobro. La única comprobación de aceptación es
  `ProjectCharge.CanInvoice`: la factura electrónica (676/677) tiene que decidir con `CanInvoice(ProjectInvoiceGate)`, leído por
  `ProjectInvoiceGateReader`, nunca armado a mano (`CanInvoice(preInvoiceRequired)` ya no existe). `ProjectPreInvoiceGenerator` genera **dentro de la transacción del cobro**, también en el proceso por fecha; el orden de candados es
  contador de cobros, contador de prefacturas y filas. En los caminos automáticos, con la opción apagada no se pide número; al generar a mano se pide
  siempre y, si el agregado rechaza, la transacción lo devuelve. Todo cambio va por el agregado y sube la `Version`
  del cobro (nunca SQL ni `ExecuteUpdate`), y quien cambie un cobro lo carga con sus prefacturas, o anularlo deja una vigente. La que nació sin
  cuenta (incluida la que se generó mientras alguien la elegía) la completa volver a guardar los ajustes.
- **La orden de compra del cliente se lee viva y se escribe bajo el candado de cobros** (spec `2026-12-23-client-purchase-orders-664-design.md`,
  tarjeta 664). La vigencia se compara con las órdenes leídas en el momento (`ProjectInvoiceGate.PurchaseOrdersInForce`), no porque el cobro tenga un
  id: uno puede quedar apuntando a una anulada. Toda escritura de órdenes toma primero `IProjectChargeNumberGenerator.LockAsync` (sin gastar número) y
  sólo entonces lee órdenes y cobros; hito y cobro van juntos (cubrir uno cubre el otro, moverlo lo mueve) y eso vive sólo en
  `ClientPurchaseOrderWriter`. Una orden anulada no se borra y sigue nombrando su archivo. No es la orden de compra de `Modules.Purchases`.
- **Lo fuera del alcance siempre pide aceptación, y eso lo decide el cobro** (spec `2026-12-23-project-out-of-scope-charge-668-design.md`,
  tarjeta 668). `ProjectCharge.RequiresPreInvoice(opción)` es el único sitio: lo usan `CanInvoice`, generar y el generador; nunca pases un `true`
  fijo ni prendas la opción del proyecto. «Por horas» es `IsByHours` (`Executed` u `OutOfScope`), nunca `Kind == Executed`. El borrador no lleva
  período ni se compara con lo estimado, y reclama por `ListClaimableAsync` con `outOfScopeOnly`, que sigue siendo el cuarto sitio de la regla del estado.
- **El PDF de la prefactura se arma al descargarlo y no calcula montos** (spec `2026-12-23-project-pre-invoice-pdf-660-design.md`, tarjeta 660).
  Número, estado, fecha y cuenta salen de `ProjectPreInvoice` (sin cuenta no se muestra la de los ajustes); montos, líneas, IVA y empresa del mismo
  `ProjectChargeDetailComposer` que dibuja la pantalla. **No sumes las líneas:** van sin el anticipo descontado y el cobro ya viene descontado. Un
  cobro en pesos puede traer centavos y entonces todo el documento va con dos decimales. No viajan al servicio la tarifa, la persona, el
  comentario del cliente ni el motivo de anulación.
- **La página pública de la prefactura decide 404 y 409 por el `SendId` y arma el cuerpo campo por campo** (spec `2026-12-23-project-pre-invoice-public-response-662-design.md`,
  tarjeta 662). La fila del enlace se encuentra por su hash y **lo único** que separa los errores es `ProjectCharge.PreInvoiceLinkStateOf`: si su envío ya no es el último de
  ninguna prefactura del cobro es 404 (`Replaced`); si no, abierto, leído o 409. No marques filas al reenviar, anular o responder, ni decidas en el handler. El 404 es
  uno solo (`PublicProjectPreInvoices.NotFound`), sin ids. El cuerpo público (`PublicProjectPreInvoiceMapper`) se copia campo por campo: nunca
  devuelvas `ProjectChargeDetailDto`, así un campo nuevo del detalle no sale solo. Qué filas y qué totales lleva el documento lo decide
  `ProjectPreInvoiceFigures`, el mismo sitio del PDF: no lo repitas ni sumes líneas. El token no va a logs, auditoría, errores ni rutas, y ninguna
  clase de ese camino recibe un `ILogger`.
- **Enviar la prefactura guarda antes de mandar, y deshace encima de lo que otro cambió** (spec `2026-12-23-project-pre-invoice-email-659-design.md`,
  tarjeta 659). Primero se guarda `Sent` y el hash del enlace, después sale el correo con `CancellationToken.None`; si el proveedor lo rechaza se
  deshace releyendo y repitiendo ante un 412, porque un anular o responder pudo llegar entretanto y su cambio gana. El enlace abre sólo si
  `CanRespondPreInvoice` y su id es el `SendId` de la prefactura vigente: cerrar no borra filas. El token sólo vive en memoria; nunca en un log, la
  auditoría ni la respuesta. Que la página exista lo sabe sólo `ProjectPreInvoiceUrls` (`Projects:PreInvoices:PublicLinks`), no el handler. Un envío
  en curso es 409 `projects.pre_invoice.send_in_progress` y se mira **después** de la versión: con la versión vieja es el 412 de siempre (tarjeta 872).
- **Lo que impide facturar un cobro sale de `ProjectCharge.InvoiceBlockers(gate)`** (spec `2026-12-23-project-charge-invoice-preview-676-design.md`,
  tarjeta 676): la lista completa y en orden, y `CanInvoice` es «está vacía». Una exigencia nueva entra ahí, no en el handler de Facturación. **Las líneas
  de la factura salen de `ProjectInvoiceLines`**, desde los montos del cobro (nunca sumando sus líneas, que van sin el anticipo descontado): una por tipo
  de servicio, IVA como lo calcula el proveedor desde la base, y si no da el del cobro la línea gravada mayor se parte; lo que aun así no cuadra no se tapa.
- **La base de cada tasa gravada de un hito se congela al aprobar y no se rellena** (tarjeta 731, `ProjectCharge.TaxedBases`, columna `taxed_bases`):
  con ella las líneas de la factura salen de `ProjectInvoiceLines.OfTaxedBases` y cuadran con cualquier número de tasas. Un cobro sin desglose
  (`null`: aprobación anterior, soporte, fuera de alcance, horas o hito agregado) sigue por `OfAmounts`, y con tres tasas o más queda
  `totals_mismatch` a la vista. No se reconstruye desde las líneas actuales.
- **Los totales de cobros por moneda salen de `ProjectChargeTotals.ByCurrency`** (tarjeta 731), que usan el plan de cobro y la rentabilidad: un monto
  de otra moneda no se suma ni se convierte.
- **Quien usa un solo cobro sin cambiarlo lo lee con `IProjectChargeRepository.FindUntrackedAsync`** (tarjeta 739); `ListByProjectAsync` es para quien
  necesita los demás cobros del proyecto. No aplica a los casos de uso que además escriben o recargan (borrador, detalle del cobro, envío de la
  prefactura).
- **El estimado de una historia sale de `Project.EstimatedMinutesOf`** (tarjeta 779), que lee la foto del alcance (`QuotedScope`) y no la
  cotización. Las horas se vuelven minutos sólo en `QuotedEstimate.MinutesOf` (la comparten el tablero y la rentabilidad): suma, por 60, un solo
  redondeo. Un ítem da una sola historia (`EachQuotedItemGivesItsEstimateToASingleStory`), así que el estimado no se reparte; partir una historia
  obliga a decidir el reparto. **El total del proyecto no se obtiene sumando historias**: se suman las horas del alcance y se redondea una vez.
- **Las fechas de una historia y el cronograma** (tarjeta 782): en el `PUT`, `startDate` ausente conserva y `null` borra, a diferencia de `dueDate`;
  la regla «el inicio no puede ser posterior al fin» vive en `ProjectStory.StartsAfterDue`. `GET …/schedule` muestra a `projects.read` el nombre y la
  fecha de los hitos por fecha y nunca un monto. Los días no laborables salen de `IProjectsWorkCalendar` (`ProjectsWorkCalendar`, sobre el calendario de
  Soporte) y la ventana se recorta en `ProjectSchedule.NonWorkingWindow`.
- **Guardar y proponer fechas del cronograma** (tarjeta 784): el lote pasa por `Project.RescheduleStories`, que revisa todas las filas antes de tocar
  alguna y sube la versión una sola vez (ninguna si no cambia nada); no llames a `EditStory` en un bucle. Audita una entrada `projects.story.updated`
  por historia que cambió. En el lote una fecha ausente borra, a diferencia del `PUT` de una historia. `suggest` no escribe, y su orden y sus filas
  viven sólo en `ProjectScheduleSuggestion`: 0 minutos es sin estimado y la ventana es de cinco años desde `startsOn`, con 422 en `hoursPerDay` si no cabe.
  El orden es el de dependencias y, dentro de él, épica y número (tarjeta 872); una historia con fechas no se mueve: si queda en choque se nombra en
  `conflicts`.
- **Dependencias y corrimiento** (spec `2026-12-25-project-story-dependencies-786-design.md`, tarjeta 786). La regla de choque vive sólo en
  `ProjectScheduleShift.Clash` (la usan `dependencyConflict`, `conflicts` y el corrimiento): no compares fechas en otro sitio. El ciclo lo mira el
  agregado (`Project.SetStoryDependencies`) y `projects.version` cubre la carrera; las foráneas de la tabla son `CASCADE` porque un pod viejo borra
  historias sin conocerla. El `PUT …/schedule` no corre nada: guarda lo que recibe. En `preview` las filas del cuerpo son fijas; una historia hecha no
  empuja a las que dependen de ella y una sin fechas corta la cadena. Para mostrar o recorrer dependencias usa `StoryDependencyGraph` (desde
  Application, `Project.DependsOnByStory`), no `ProjectStory.Dependencies` contra un diccionario de historias: la carga va partida en consultas y con
  una carrera llega una dependencia sin su historia. La propuesta de fechas usa los mismos `Clash` (vía `ConflictsTouching`),
  `LatestPreviousOf` e `InDependencyOrder` (tarjeta 872).
- **La línea base y el atraso** (spec `2026-12-25-project-schedule-baseline-788-design.md`, tarjeta 788). La línea base son columnas de `projects` y
  `project_stories` y sólo la escribe `Project.SetScheduleBaseline`. El atraso no se guarda: se calcula al leer, y sólo en `ScheduleDelay`. El fin del
  proyecto que se compara es `Project.StoriesEndOn`, sin los hitos de pago, en los dos lados; no lo cambies por el `endsOn` de la raíz, que un pago
  posterior dejaría quieto. `baseline_ends_on` se guarda porque una historia borrada no puede mover lo acordado.
- **El consumo de horas tiene una sola regla y un solo camino de escritura** (tarjeta 790). Los umbrales viven sólo en `HoursConsumption`: ni el
  handler, ni el composer, ni el SQL, ni el consumidor los repiten. Todo camino que cambie minutos dentro del alcance o el estimado guarda por
  `ProjectHoursWriter`: un `SaveChangesAsync` directo deja el aviso sin salir y sin error. El candado del proyecto va **antes de sumar** y es el último
  que se toma; leer antes pierde el aviso cuando dos registros sólo juntos cruzan. El nivel avisado no se guarda en `projects` (subiría la versión del
  tablero), sino en `project_hours_notices`. Cuadra con Rentabilidad: `loggedMinutes` es `minutes - outOfScope.minutes` y cada épica es su fila de
  `byPhase`; difieren sólo en que Rentabilidad cuenta lo fuera del alcance y en que el estimado del proyecto se redondea una vez. La campana pregunta a
  `IProjectNoticeRecipients` (adaptador `ProjectNoticeRecipients`: módulo Proyectos encendido, tarjeta 815, `projects.read` y membresía activa; tarjeta 812) antes de crear la
  entrada: sin reemplazo para quien no puede, y sin `catch` (una lectura fallida reintenta el mensaje). Guardar horas nunca falla por el alcance roto:
  `ProjectHoursWriter` usa `ProjectEstimate.MinutesOf` y `FindHoursFactsAsync` devuelve `null` si no lo puede leer (tarjeta 812); sale sin aviso.
- **La entrega de una fase y su cobro** (spec `2026-12-25-project-phase-delivery-802-design.md`, tarjeta 802). El cobro del hito nace `Confirmed` con
  la entrega, bajo el candado del consecutivo y en la misma transacción. Revertir nunca anula ni borra un cobro: con uno vivo es 409. Entregar vuelve
  a cobrar un cobro que se marcó y se anuló, al revés que el proceso por fecha, pero no el que nació anulado (`ProjectCharge.CanChargeOnEvent`).
  Los hitos de una fase salen sólo de `ProjectPlanMilestones.OfPhase`, que quita los ids repetidos antes de filtrar. `Delivered` no se quita al reabrir
  una historia. `Project.EnsureEpicAcceptsStory` es la única regla de entrada a una fase entregada: fuera del alcance entra siempre; dentro, sólo la
  que nació en esa fase y está en `Done` (spec `2026-12-27-phase-delivery-moved-stories-832-design.md`, tarjeta 832). Cuáles historias cuentan para
  entregar lo define sólo `Project.StoriesOfDelivery`: las de dentro del alcance que están en la épica o nacieron en su fase, estén donde estén; de ahí
  salen `CanDeliverEpic`, el 422 y `deliveryOpenStoryIds`. En qué fase nació se deduce de `SourceItemId` contra la foto, sin columna. Una fase de la
  cotización (`SourcePhaseId`) en la que no cuenta ninguna no se entrega, para no cobrar el hito sin nada de lo cotizado. El estado de la fase en
  Rentabilidad no sigue esta regla: agrupa por dónde está hoy cada historia. Lo que el tablero avisa que se va a cobrar, `deliveryMilestones` y
  `closingMilestones`, sale de una sola lectura en `ProjectBoardComposer` con `ProjectPlanMilestones` e `IsChargedOnEvent`, las mismas reglas que
  cobran; no los calcules aparte (spec `2026-12-27-phase-delivery-milestone-859-design.md`, tarjeta 859).
- **Cerrar, cancelar y reabrir** (spec `2026-12-26-project-close-cancel-804-design.md`, tarjeta 804). `Project.EnsureWritable` es la única comprobación
  de estado de las escrituras (terminado y después pausado) y qué es «terminado» lo responde `Project.IsFinishedStatus`: no compares `Status` con
  `Closed` o `Cancelled` en un handler, el composer o un lector. El 409 sale de `ProjectConflicts` en Application; el dominio repite la guarda como red.
  Arrancar o registrar tiempo no sube la versión: quien escribe tiempo guarda por `ProjectHoursWriter.SaveTimeAsync`, que relee el estado con la fila
  del proyecto retenida (`HoldStatusAsync`), y quien cambia el estado mira los relojes sólo después de `LockStatusAsync`. **Orden de candados:**
  cerrar toma el contador de cobros (sólo con hitos), la fila del proyecto y el contador de prefacturas si aplica; cancelar y quien escribe tiempo,
  la fila del proyecto y después las horas. `SaveDeliveryAsync` no llama a `LockStatusAsync`: toma el contador de cobros, el de prefacturas si
  aplica y la fila del proyecto al final, en el `UPDATE`; no hay ciclo con el cierre porque el contador de cobros los pone en fila. Los hitos que
  un hecho cobra salen de `ProjectPlanMilestones` y se crean en `ProjectChargeWriter.ChargeMilestonesAsync` (entregar y cerrar). En un cancelado
  nada nace solo (`Project.IsChargedAutomatically`) y su corte no mueve la marca; Cobros sigue mostrando su `nextCutOn` aunque ese corte no cree
  borrador. El motivo y la nota viven en `project_status_changes`, nunca en la auditoría.
- **`project_support_notice_windows` es sólo el filtro del barrido del soporte** (spec `2026-12-27-support-sweep-reread-848-design.md`, tarjeta 848):
  guarda, por cierre, del primer al último día en que puede avisar (`SupportNoticeWindow`), para no releer su plan cuando hoy queda fuera. No es la
  fuente de `endsOn` ni significa «avisado», y nadie más la lee. Un plan ausente o ilegible no la escribe: se relee y registra su error en cada
  corrida. La fila no se actualiza porque las fechas de un cierre son fijas: quien cambie `NoticeDays` o la cuenta de `SupportTerm`, o haga
  editables los días cotizados o la fecha de un cierre, tiene que decidir qué pasa con las filas guardadas.
- **El plazo de soporte no se guarda y sale sólo de `SupportTerm`** (spec `2026-12-26-project-support-term-806-design.md`, tarjeta 806): no
  repitas la cuenta ni compares `endsOn` en otro sitio. **Una excepción** (tarjeta 848): `project_support_notice_windows.notify_until` guarda ese
  mismo día, sólo como filtro del barrido, y el SQL de `ProjectSupportFeed` repite los bordes de `SupportNoticeWindow.Contains` (los dos días
  incluidos): cambian juntos. Los días vienen de `ProjectsBillingPlan.SupportDays` (`ProjectPricing`), **no** del monto
  `plan.Support`, que es `null` sin precio. La marca (`project_support_notices`) y la clave de la campana son el **cierre**
  (`project_status_changes.id`), nunca el proyecto ni la fecha: reabrir y cerrar el mismo día avisa otra vez. Marcar y publicar pasa sólo por
  `ProjectSupportNoticeWriter`, en la misma transacción, y el barrido relee el cierre con la fila del proyecto retenida. Un plazo vencido no avisa
  ni se marca.
