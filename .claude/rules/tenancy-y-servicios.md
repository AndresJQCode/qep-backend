---
paths:
  - "src/Modules/Tenancy/**"
  - "tests/Modules/Tenancy/**"
  - "src/Modules/Identity/**"
  - "tests/Modules/Identity/**"
  - "src/Modules/ServiceContracts/**"
  - "tests/Modules/ServiceContracts/**"
  - "src/Modules/ApiAccess/**"
  - "tests/Modules/ApiAccess/**"
  - "src/Modules/Authorization/**"
  - "tests/Modules/Authorization/**"
  - "src/Bootstrapper/Registration/AuthorizationRegistration.cs"
  - "src/Bootstrapper/Registration/TenancyRegistration.cs"
  - "src/Bootstrapper/Registration/IdentityRegistration.cs"
  - "src/Bootstrapper/Registration/ServiceContractsRegistration.cs"
  - "src/Bootstrapper/Registration/ApiAccessRegistration.cs"
  - "src/Bootstrapper/Authentication/QepAuthenticationRegistration.cs"
---

# Tenancy, Identidad, contratos de servicio y API externa

Reglas de `qep-backend` que no se deducen leyendo el código. Se cargan solas al leer o editar un
archivo que coincide con `paths` (arriba). Las reglas generales están en [`CLAUDE.md`](../../CLAUDE.md).

- **Defecto conocido sin cerrar:** un registro de tenant que falla después de aprovisionar
  deja el usuario en `identity.users` **sin membresía**. `RegistrationEndpoints.cs:89-104`
  aprovisiona antes de crear el tenant, en módulos con unidades de trabajo distintas y sin
  compensación.
- **Sólo `admin` es rol de sistema** (spec 2026-11-25, roles por tenant). `advisor`, `billing`, `cashier`,
  `scheduling_manager` y `scheduling_provider` son plantillas (`RoleTemplate`, en `AuthorizationRegistration`) con las
  que `TenantRoleSeeder` crea filas de `authorization.roles` en cada tenant: en el alta (`TenantRolesProvisioning`; si falla,
  queda un log `Error` y el alta sigue) y al arrancar (`SeedTenantRolesAsync`; si falla, el arranque falla). La marca de
  `authorization.role_seeds` hace que se siembre una sola vez: no revive un rol borrado ni pisa uno editado. **Las plantillas
  con módulo** (`warehouse_supervisor` y `warehouse_operator`, módulo `wms`, spec 2026-11-28 plantillas de rol; `employee`,
  módulo `hr`, spec 2026-12-13: sin `payroll` el rol existe pero invitar con él da `422 tenancy.membership.role_unavailable`,
  porque su único permiso es de nómina) no se siembran en
  el alta: se siembran al prender el módulo (`ITenantModulesActivated`; si falla, sólo log `Error`) y en la reparación al arrancar,
  con su propia marca en `authorization.role_template_seeds` por (tenant, plantilla). Una empresa que nace con `wms` ya prendido
  recibe esos roles en el siguiente arranque. **Un permiso nuevo
  en una plantilla sólo llega a los tenants nuevos** (decisión 2 del owner): en los existentes lo marca el administrador. **Renombrar
  o partir un permiso exige una migración de datos sobre `authorization.roles`** (precedente: `RenamePermissionsToOrders`); sin ella
  los roles guardados siguen nombrando el código viejo. Toda plantilla es un subconjunto de `admin`
  (`CompositionRootTests.EveryRoleTemplateIsASubsetOfAdmin`): lo que `admin` no lleva no se puede marcar ni guardar. **Un rol no se
  borra si lo tiene una membresía `Invited`, `Active` o `Suspended`** (`422 authorization.role.in_use`); `Removed` y `Expired` no
  cuentan.
- **Un rol que no concede ningún permiso ofrecido en el tenant no se agrega ni se invita** (spec 2026-11-15): `422
tenancy.membership.role_unavailable`, y el catálogo lo marca `assignable: false`. Cajero sin `pos` es el caso típico,
  pero vale también para un rol custom de sólo permisos de un módulo apagado. Quien ya tiene el rol lo conserva: el `PUT`
  sólo rechaza los roles **agregados**, porque la pantalla reenvía todos al guardar. La regla vive en `RoleAssignability`
  y la comparten `/authorization/catalog` y `RoleReferenceValidator`; no la copies en un handler. Una prueba que invite o
  asigne un rol de módulo prende el módulo antes (`PosApiHarness.InviteCashierAsync` ya lo hace).
- **Techo de privilegios: nadie concede un permiso que no tiene** (spec 2026-12-11, D-1): invitar, asignar roles, reactivar una
  membresía, crear y editar un rol responden `403 authorization.role.exceeds_own_permissions`, y el catálogo lo anticipa con
  `grantable`. Sólo se mide lo que se **agrega**: conservar o quitar un rol o un permiso no se revisa. **Reactivar** (spec
  2026-12-13) mide **todos** los roles guardados, porque una suspendida no concede nada y todo lo que devuelve es concesión, y sólo
  sobre una `Suspended`: cualquier otro estado sigue siendo `422 tenancy.membership.not_reactivatable`. Quien pide se mide por sus
  claims; al **invitar, asignar o reactivar**, el rol se compara por sus permisos **efectivos**
  (`IRolePermissionChecker.EffectivePermissionsAsync`: máscara de módulos y filtro de `operator.*`, sin eso un admin no podría invitar a otro admin), y al **editar o crear** un rol, por los permisos **crudos** que
  gana, para que no se guarde uno de un módulo apagado que concedería sin techo al prenderlo. La regla vive en
  `PrivilegeCeiling` y `EffectivePermissions`; no la copies en un handler. Una prueba que concede declara sus permisos en
  `X-Permissions` (`StubPermissions.Admin`); **no se cambia el default del stub**. El stub enmascara por módulos: un rol con
  permisos de un módulo apagado se siembra directo (`TenantModulesApiTests.SeedCustomRoleAsync`). Lo amarran
  `PrivilegeCeilingApiTests` (para reactivar, `ReactivatingAMemberWithARoleThatGrantsAPermissionTheManagerLacksIs403`,
  `ReactivatingAMemberWhoseRolesTheManagerHoldsIsAllowed` y `ReactivatingAMemberThatIsNotSuspendedKeepsTheNotReactivatable422`) y
  `AuthorizationCatalogApiTests.TheCatalogMarksWhatTheCallerCanGrant`.
- **Un permiso de núcleo (`RequiredModules: []`) cuyo handler revisa una capacidad declara `OfferedWith` con esa clave**
  (spec 2026-12-08), para que el catálogo de roles sólo lo ofrezca con ella prendida; no lo pases a `RequiredModules`, que cambia
  el 403. Lo exige `CompositionRootTests.EveryCorePermissionOutsideThePlatformDeclaresItsCapability`.
- **El módulo de cobros recurrentes se llama `ServiceContracts` en el código y `billing` en todo lo desplegado** (owner,
  2026-10-30). Carpeta `src/Modules/ServiceContracts/`, namespaces `Modules.ServiceContracts.*`, agregado `ServiceContract`
  (antes `BillingService`), tipos `ServiceContracts*` (`ServiceContractsDbContext`, `ServiceContractsPermissions`,
  `IServiceContractsAuditPublisher`…), en pantalla «Contratos de servicio». **No cambiaron, y no se cambian sin migración de
  datos ni despliegue conjunto con el frontend:** el esquema `billing`, la clave de módulo `billing` (`TenantModuleKey.ServiceContracts`),
  los permisos `billing.service.read|manage`, las rutas `/api/v1/tenants/{id}/billing` y `/billing` del SPA, las acciones de
  auditoría y los códigos de error `billing.*`, la sección `Billing` de configuración (`ServiceContractsOptions.SectionName`) y el id
  de la migración `20261029180546_InitialBilling`. Conservan «Billing» a propósito porque nombran el cobro y no el módulo, o son de
  otro módulo: `BillingCycle`, `BillingChannel`, `CustomerBillingProfile`; `MessageTemplateKind.BillingReminder|BillingOverdue`
  (persistidos como texto), `IBillingTemplateOutbound` y `BillingTemplateDefinitions` (Messaging), las plantillas `Billing*Email*`
  (Notifications), `BillingAccount`/`BillingParty` (Quotations: la facturación de un pedido) y el rol sembrado `billing`
  (`RoleTemplateKeys.Billing`). Un `grep Billing` que encuentre algo fuera de esa lista dentro del módulo es un resto del renombre.
- **«Admin» para vincular un tenant a un mayorista es el rol de sistema `admin` en una membresía activa** (spec 2026-11-19,
  `ITenantOwnership.ListAdministeredActiveTenantsAsync`), además del owner (`owner_membership_id`). Un rol custom con permisos
  parecidos no cuenta, y una membresía suspendida o pendiente tampoco. Es una consulta de Tenancy, no un cruce con
  Authorization: no la reemplaces por una pregunta de permisos.
- **Los términos se aceptan por usuario y la versión sale de `Terms:CurrentVersion`** (`ITermsAcceptances`). Sin versión
  configurada el alta de un distribuidor nuevo falla cerrado (`identity.terms.unavailable`); nunca se acepta una versión
  inventada. `RecordAsync` se confirma solo, con FK a `identity.users`: el usuario tiene que estar ya guardado.
- **La API externa no usa `IExecutionContext` sino `IApiCaller`** (spec 2026-10-30). El tenant sale de la clave, no de la ruta ni de
  un header, y una clave nunca recibe claims `permission`: ninguna política interna pasa con ella. Un scope nuevo se registra con
  `ApiScopeDefinition` en DI (la constante vive en el módulo dueño) y sus rutas cuelgan del grupo de `ExternalApiEndpoints`, que fija
  el esquema `ApiKey`; una ruta externa fuera de ese grupo no recibe ese esquema. Los `code` `external.*` son contrato público con
  los integradores: no se renombran.
- **Un tenant nace con la moneda de su país y con compra mínima de 1 unidad** (owner, 2026-11-23). `Tenant.Create` con país toma
  `TenantCurrencies.ForCountry` (CO → COP, eurozona → EUR, el resto → USD); sin país (el signup público no lo trae) queda la de la
  columna, COP. Después del commit, `TenantRegistrationService` llama `INewTenantProvisioning` (signup e invitación, sólo si el alta
  crea el tenant) y `QuotationsNewTenantProvisioning` guarda 1 unidad y ningún monto mínimo. **No es atómico con el alta:** si falla,
  el tenant queda con el por defecto de Quotations (6 unidades, 500.000 COP / 200 USD). Un tenant viejo sin fila no se toca.
- **El idioma (`es-419`/`es-ES`) se resuelve en un solo lugar: `SupportedLanguages.Effective(elegido, delTenant)`** (spec
  2026-11-22, i18n). Lo usan `/auth/preferences`, `/auth/me` y los correos (`OutboxDeliveryWorker.ResolveLanguageAsync`); un camino
  nuevo que arme la regla a mano puede decir en el correo otro idioma que en la pantalla, sin error. El idioma **no** es el formato
  regional: no lo derives de `DefaultCulture` (`es-CO`) ni cambies separadores con él. La preferencia guarda `null` («el del
  tenant»), nunca una copia del idioma del tenant. El glosario de España del backend («presupuesto», «número de caso», «comercial»;
  `QuotationsExportKindText`, `SupportOpeningEmailTemplate`, `QuotationsExportProcessor`, `QuotationPdfFileName` y `quotation.typ`)
  tiene que coincidir con el diccionario `es-ES` del frontend: si cambia uno, cambian los dos. Y el idioma entra a la huella del PDF
  **sólo** cuando no es `es-419` (`QuotationPdfSectionsBuilder.Fingerprint`): hacerlo siempre cambia la huella de todos los PDF
  guardados y el siguiente export los regenera a todos.
- **Un evento nuevo en `platform.outbox_messages` no necesita un `IIntegrationEventHandler` no-op para que el outbox no se
  atore.** `IntegrationEventDispatcher` recorre los handlers, no encuentra coincidencia por `EventName` y devuelve 0 sin lanzar,
  y `OutboxProcessor` marca `ProcessedAt`; `attempts` y `last_error` quedan intactos. Los workers de Notifications
  (`InvitationDeliveryWorker`, `CustomerExportDeliveryWorker`) no pasan por el dispatcher: leen la tabla filtrando por `EventName`
  y con anti-join contra su propio inbox, así que no compiten con el `OutboxProcessor`. Para que otro módulo dispare un correo,
  publica el evento en el outbox (patrón `CustomersAuditPublisher`/`CustomerExportEventPublisher`) y suma un worker en
  Notifications con su propio `Consumer` y `EventName`; nada que registrar en el dispatcher de Tenancy.
- **Ante «entró con un email que no está» o «no le toma el rol nuevo», la causa es de datos, no del email ni de un caché.** La
  identidad del login es el `sub` de Google: `ProviderLinkingService.LinkAndActivateAsync` consulta primero
  `FindByProviderAsync(provider, subject)` y, si hay fila en `identity.provider_links`, retorna sin volver a mirar el email;
  `users.email` se usa una sola vez en la vida de ese `sub`, para hacer match con la invitación (cambiarlo después no revoca ni
  rompe nada), y `User.NormalizeEmail` sólo exige un `@` y 3-254 caracteres (`alguien@gmail` es válido). Qué `user_id` está
  vinculado al `sub` y qué `tenant_id` manda el frontend en `X-Tenant-Id` son las preguntas. Mídelo directo con
  `GET /api/v1/tenants/{tenantId}/authorization/me`, que devuelve los permisos efectivos y sólo exige estar autenticado: un 403
  ahí significa que el tenant del header no es aquel donde el usuario tiene membresía activa (2026-09-01).
- **«No me deja reusar el código del asesor» con un asesor que tuvo ventas es el comportamiento correcto, no un bug**
  (decisión del owner, 2026-10-02, D4). `OrphanUserCleanupWorker` borra un usuario sin historia y su `IUserReferencePurger` de
  Tenancy borra también sus membresías `Removed`/`Expired` y libera el código; con historia, la membresía `Removed` se conserva y
  sigue bloqueando el código, porque el Excel de pedidos resuelve el código vía membresía. El purgador nunca toma el lock de
  ciclo de vida (espera infinita) y el worker evalúa a cada usuario **una** vez por baja: una sonda sobre filas efímeras lo
  retendría para siempre (por eso `product_price_changes.changed_by` tiene sonda y `export_jobs.requested_by` queda colgando a
  propósito, porque se autopurga). Los reintentos del worker son backoff de 1/5/15 min sin abandono, distinto de Notifications a
  propósito: abandonar volvería permanente una falla pasajera. Decisión del owner: el runner de exportaciones puede mandarle el
  Excel a un miembro ya quitado o suspendido que lo pidió antes; no se corrige, no vuelvas a proponerlo.
- **Un `kind` nuevo en `tenancy.tenant_changes` es aditivo para escribir, no para leer** (spec 2026-12-02). Un pod anterior lanza en
  `TenantChangeVocabulary.ParseKind` y su `GET …/operator/tenants/{id}/history` da 500 para ese tenant, en el rollout y
  después de un rollback: la consola no lo escribe hasta terminar el rollout. El valor cabe en `varchar(16)` (por eso `workspaces`).
  El interruptor (`tenants.allow_member_workspace_creation`) se escribe sólo por `ITenantWorkspaceCreation.SetAllowedAsync`, un `UPDATE` de esa columna sin el token `Version`; pasarlo por el agregado lo haría
  chocar en 412 con `/settings` (`WorkspaceCreationPersistenceTests`).
- **Eliminar una empresa** (spec 2026-12-08). Una tabla nueva con `tenant_id` (o `%_tenant_id`) entra en un `ITenantDataPurger` de
  su módulo o en la lista pendiente de `TenantDeletionPendingData`; si no, `TenantDeletionCoverageTests` falla. Desde la rebanada 4
  (spec 2026-12-10) todos los módulos tienen purgador y la lista pendiente está vacía (`NoTableIsPendingAnyMore`): una tabla nueva
  va en el purgador de su módulo; la lista sólo es la red que responde 422 si alguien la olvida.
  `TenantDeletionCoverage.Kept` es sólo `audit.entries` y `tenancy.tenant_deletions`. Las cuentas no se borran desde la
  eliminación: cada membresía sale con su `tenancy.membership-removed.v1` y decide `OrphanUserCleanupWorker`. Una eliminación
  `Failed` bloquea los cambios igual que una `Running` (`TenantDeletionGuard`): un comando nuevo de la consola que escriba sobre una
  empresa lleva el guard. El lease del worker no se renueva: tiene que superar la peor purga (las de R2 de Quotations, que borran la
  copia pública de cada comprobante de pago y cada PDF de cotización guardado, van antes de borrar sus filas).
  **El orden entre módulos lo declara `ITenantDataPurger.Stage`** (spec 2026-12-09): `TenantDeletionProcessor` ordena los
  purgadores por esa etapa (orden estable; dentro de una etapa, el de registro). `TenantDataPurgeStage.Default` es de casi todos;
  `AfterReferrers` es de quien otro módulo referencia por FK (hoy `CompaniesTenantDataPurger`, que `pos.cash_sessions.company_id`,
  `support.form_versions.organization_company_id`, `hr.sites.company_id`, `hr.employment_contracts.company_id`,
  `payroll.company_settings.company_id`, `payroll.periods.company_id`, `payroll.vacations.company_id`, `payroll.absences.company_id`
  `payroll.vacation_balances.company_id` y `payroll.leave_requests.company_id` referencian con RESTRICT). Un purgador nuevo cuyas tablas referencia por FK otro módulo declara `AfterReferrers`; no se resuelve
  reordenando el composition root ni capturando el `23001`. Los vínculos a **otra** empresa (pedidos mayoristas, órdenes de compra,
  proveedores vinculados, distribuidores) no se borran: se sueltan por el agregado y se auditan en esa empresa con actor
  `Guid.Empty` (ver `mayorista-compras`).
  **El outbox de la empresa eliminada se purga** (tarjeta 720): los payload llevan nombres y `platform.outbox_messages` no tiene
  `tenant_id`, así que no entra en un purgador. `TenantDeletion.Complete` fija `outbox_purge_due_at` (15 min) y al final de cada pasada
  `TenantDeletionWorker` reclama las vencidas y llama a `ITenantOutboxPurge` hasta que no encuentra filas; va después de `Completed`
  porque el cierre publica los `membership-removed`. La fila es de la empresa por el `tenantId` de su payload, plano o `{ "value": … }`;
  las de otra que la nombren se quedan. **Un consumidor nuevo del outbox con efecto fuera de los datos de la empresa** (la auditoría que
  sobrevive, cuentas, objetos en R2) **se declara en `TenantOutboxPurge.Holds`** (Bootstrapper) con su prueba; sin eso, la purga le
  borra el mensaje sin procesar. Las eliminaciones anteriores a la tarjeta no se purgan (columna `null`).
  **Lo único de la empresa que se conserva en el outbox son las auditorías apartadas**: `AuditProjectionWorker` da por terminado un
  mensaje ilegible (o que Postgres rechaza) sin escribir `audit.entries`, así que el outbox es su única copia y reproyectarlo es borrar
  su fila del inbox. `processed_at` solo no prueba que se proyectó: una auditoría se borra sólo si además existe su entrada (misma empresa,
  actor, acción, recurso y fecha del payload). Si el worker cambia lo que copia del payload a `audit.entries`, ese cruce cambia con él o
  la purga deja las proyectadas en el outbox. Las apartadas no se borran ni cuentan, para que la purga termine. El retiro de comprobantes
  (`quotations.order.payment-proofs-detached.v1`) espera a Storage: su payload es la única referencia a la copia pública en R2.
  **La guarda de eliminación** (spec 2026-12-09 §2.5): un webhook, un worker o un consumidor del outbox que escriba filas de una
  empresa pregunta antes `ITenantDeletionState.IsDeletionRequestedAsync(tenantId)` (Tenancy.Application) y, con `true`, no escribe
  nada de esa empresa, en ningún módulo (ni el cliente por teléfono, ni el `StandDownAsync` del motor, ni la auditoría). Pregunta por
  la **solicitud** (`Running`, `Failed` o `Completed`), no por el estado: inactivar no descarta nada, y una empresa ya eliminada no tiene
  fila en `tenancy.tenants` (`ITenantDirectory.GetStatusAsync` da `null`, que es el tenant del stub). **Sin caché**, ni la de 60 s de
  rutas y módulos: esa ventana es justo la que deja escribir a una empresa ya purgada. Un webhook se da por procesado con su motivo
  (`tenant_deleted`); un trabajo reclamado se suelta sin efecto y vence su lease hasta que el purgador borre su fila. Un procesador
  nuevo que escriba filas de una empresa lleva la guarda y su prueba con la eliminación pedida por el agregado `TenantDeletion`
  (`TenantDeletionIntakeTests`, `ShopifyTenantDeletionIntakeTests`, `AutomationsTenantDeletionIntakeTests` y los casos
  `…TenantBeingDeleted…` junto a las pruebas de cada worker). Queda abierta la carrera de milisegundos entre la pregunta y la
  escritura (R1 del spec). Un barrido por lotes sin lease (`AiSessionSweeper.SweepIdleAsync`, `AiDelegationSweep`) excluye a la
  empresa **antes del `LIMIT`**: sus filas saltadas seguirían siendo las más viejas y, ocupando el lote, frenarían a las demás.
  Un barrido que **lee** por lotes de varias empresas y trabaja las filas después (tarjeta 716) no escribe ese bucle: usa
  `TenantBatchReader.ReadRunnableAsync` (`BuildingBlocks.Application`), que quita las empresas que su `canRun` rechaza, pasa a la
  lectura un `TenantBatch` (`Take` y `ExcludedTenants`, que van en el `WHERE` antes del `LIMIT`) y vuelve a leer sólo si la página vino
  llena. La regla de cada módulo va en `canRun`, no en una bandera del lector, y un error de `canRun` corta la lectura. Lo usan
  `SupportWorkGuard`, las subidas abandonadas de `StagingCleanupProcessor` y `AppointmentReminderProcessor`
  (`TenantBatchReaderTests`). Dos bucles se quedan aparte porque **trabajan la fila dentro del ciclo**: `LeasedClaimLoop`, donde cada
  vuelta reclama con un `UPDATE` y procesa antes de reclamar otra vez (leer todo primero dejaría vencer reclamos y otra réplica mandaría
  dos veces), y `AiSessionSweeper.SweepIdleAsync`, que pregunta justo antes de la transacción de cada sesión (pasarlo al lector
  alejaría la pregunta de la escritura y agrandaría la carrera de arriba).
  **Una eliminación `Failed` no tiene aviso propio** (tarjeta 716): al agotar los intentos `TenantDeletionWorker.LogGaveUp` deja un
  `Error` que cuenta `qep.log.error_entries`, la consola de operador muestra `deletion.state = "Failed"` y se reintenta con
  `POST …/deletion/retry`. Lo que se conserva mientras tanto está en el bucket privado y el reintento lo borra entero.
  **La guarda de módulo** (tarjeta 623): un worker la lleva cuando **empieza** algo nuevo por la empresa con datos de ese módulo
  (vincular, cerrar, encuestar, avisar). Queda eximido cuando **termina** algo que ya se pidió con el módulo prendido, cuando registra
  un hecho de la fecha o cuando sólo hace mantenimiento. Un conjunto de módulos `null` (el stub) no bloquea. Los dos de Notifications
  quedan eximidos porque mandan a lo sumo un aviso por una fila que nació con el módulo prendido y antes revisan que siga teniendo
  sentido: `TaskNoticeEscalationProcessor` (leída, cerrada o reasignada; `AnEscalationOfATenantWithSupportOffIsStillSent`) y
  `HrBirthdayDeliveryProcessor` (vencida ese mismo día; `ADeliveryOfATenantWithHrOffIsStillSent`).
  **Un worker periódico nuevo** (tarjeta 594) no escribe su propio ciclo: usa `PeriodicLoop.RunAsync` con un `PeriodicSchedule` que
  elige el primer tick (`Immediately`, `AfterInterval` o `AfterDelay`) y un `onFailure` con su `LoggerMessage`;
  `PeriodicWorkerLoopTests` rompe si aparece un `new PeriodicTimer(` o un `Task.Delay(` de ciclo fuera de ese archivo. Si recorre
  tenants uno a uno, usa `TenantSweep` con `TenantSweepGuards.ForModule(clave)`, que pregunta la eliminación pedida y el módulo
  prendido de cada tenant y aísla su fallo; una guarda que no aplica se exime con su motivo, nunca en blanco. Y declara sus dos guardas
  (eliminación y módulo) en `PeriodicWorkerGuardInventory`: `Sweep`, `AppliedBy` (otro tipo la pregunta, y la prueba lo busca en el IL),
  `NotNeeded` con motivo o `Gap` con su tarjeta. Un periódico sin entrada rompe `PeriodicWorkerGuardInventoryTests`.
  Un reclamo por lotes **con lease** (`PushDeliveryProcessor`, `TaskNoticeEscalationProcessor` y `HrBirthdayDeliveryProcessor`) también
  la excluye antes del `LIMIT`: dentro de un módulo, con el puerto y una lista de empresas excluidas que se arma en cada pasada
  (`AND tenant_id <> ALL(...)`) y se reclama otra vez si el lote vino lleno. Ese bucle es uno solo, `LeasedClaimLoop`
  (`Modules.Notifications.Infrastructure`): cada procesador le pasa su SQL y lo que hace con la fila, y **cada vuelta recalcula `now` y
  el fin del lease** (el tiempo que lleva la pasada sale de `IClock`), porque una segunda vuelta con el lease de la primera nace vencida
  y otra réplica tomaría esas filas. Un procesador nuevo de Notifications con lease lo usa en vez de copiarlo; en Bootstrapper, con `NOT EXISTS` sobre
  `tenancy.tenant_deletions`. Sin eso, 20 filas atascadas de una empresa vuelven a ocupar el lote cada vez que vence su lease. Las
  pruebas son `ManyDeliveriesOfATenantBeingDeletedDoNotHoldBackTheOthers` y las hermanas `ManyRowsOf…` de cada procesador.
  **La baja ante los proveedores** (spec 2026-12-10): antes del primer purgador, `TenantDeletionProcessor` corre cada
  `ITenantProviderOffboarding` (hoy sólo `IntegrationsTenantProviderOffboarding`: WABA, Instagram y Shopify), anota el resultado en
  `tenancy.tenant_deletions.provider_offboarding` (jsonb; `null` = el paso no corrió, `[]` = nada que dar de baja) y lo commitea
  **antes** de purgar. Corre **una sola vez** por eliminación: un reintento ve el registro y no vuelve a llamar (repetir un
  `appUninstall` daría un 401 falso, y los tokens pueden estar borrados). Lo que pase en la llamada a un proveedor **no lanza**:
  un fallo del proveedor vuelve `Failed` con un código fijo, y cualquier excepción de la llamada (incluido un bug del cliente del
  proveedor) vuelve `Failed` con `unexpected_error`; la eliminación sigue con las demás cuentas. Sólo suben, sin guardar nada y
  contando como intento, lo que lanza la base (las consultas de las cuentas, fuera de cada llamada) y el apagado del host. No es un
  purgador (no usa `Stage`): no lo metas en un `ITenantDataPurger` ni guardes el resultado en `last_error` o `purged_rows`. La baja
  entera cabe en 3 min (`IntegrationsTenantProviderOffboarding.DefaultBudget`) porque el lease no se renueva.
