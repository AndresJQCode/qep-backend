# Deuda de la asignación de facturación electrónica (tarjeta 516)

Rama `feature/invoicing-assignment-debt`, parte de `develop` en `62add502a`. Tarjeta de deuda que viene de
<https://trello.com/c/6NJXVrOw>. Plan cerrado: el implementador no decide el diseño, sólo lo que dice la sección 8.

Pedido (copia literal de la descripción de la tarjeta):

> Deuda. Viene de https://trello.com/c/6NJXVrOw. Necesidad: https://trello.com/c/5uc6XOmg.
> Pendientes:
> - [ ] Carrera en la guarda de facturas abiertas: `EnsureNoOpenInvoicesAsync` lee `siigo.invoices` (Pending/Unknown) antes de abrir la transacción y sin candado; si el worker de tandas crea una factura `Pending` sobre la conexión A entre la comprobación y el commit que mueve la asignación a B, queda una factura abierta en la conexión soltada — src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingAssignments.cs:35-40 y :132-148. No se hizo porque exige serializar emisión y asignación (candado o FOR UPDATE de la fila de la asignación que la emisión también tome): cambia el diseño, no sólo archivos de la rama.
> - [ ] `PUT /siigo/connections/{id}/company` ya no garantiza `If-Match` al escribir: la versión sólo se compara en memoria contra una lectura vieja y el espejo (`SiigoCompanyMirror`, scope hijo) relee y guarda contra la versión que acaba de leer, así que un cambio concurrente de la configuración ya no da 412 — src/Modules/Siigo/Modules.Siigo.Application/Settings/AssignSiigoCompany.cs:49-67. Impacto bajo (el espejo sólo toca company_id). No se hizo porque requiere pasar la versión esperada al espejo.
> - [ ] `SiigoOpenInvoiceCheck` sólo mira el módulo `siigo`: con `invoicing` prendido y `siigo` apagado las rutas de Siigo emiten, pero una factura Pending/Unknown ya no frena la marca manual ni la anulación del pedido (riesgo de doble factura) — src/Bootstrapper/SiigoOpenInvoiceCheck.cs:23-27. Mismo patrón, menor impacto: src/Modules/Projects/Modules.Projects.Application/ServiceTypes.cs:84 sólo mira TenantModuleKeys.Siigo.
> - [ ] `GET /invoicing/companies/{companyId}/options` omite el proveedor sin conexiones disponibles; la regla BFF de CLAUDE.md pide que las colecciones de tamaño fijo viajen completas aun en cero. Discutible (la lista de proveedores no es un enum) — src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingCompanies.cs (GetInvoicingOptionsHandler). Decidir con el frontend.
> - [ ] La descripción del permiso `invoicing.settings.manage` dice «elegir con qué proveedor y con qué conexión factura cada empresa», pero con la equivalencia de las políticas habilita TODA la configuración de Siigo — src/Bootstrapper/Registration/InvoicingRegistration.cs:49-50. Aclarar la descripción hasta la rebanada 7. (Lo de apagar `siigo` sin `invoicing` es transitorio: SiigoAuthorization.cs:16,22,27, SiigoRegistration.cs:139-145; documéntalo, no lo arregles.)
>
> Criterios de aceptación: (abajo, tal cual). Decisiones pendientes del owner: ninguna.

## 1. Qué y por qué

Cinco deudas que dejó la rebanada de la asignación por empresa (`feature/invoicing-provider-per-company`, ya en `develop`). La que
importa es la primera: hoy una reasignación y una emisión que corren a la vez pueden dejar una factura `Pending` en la conexión que la
empresa acaba de soltar, y esa factura ya no la ve ninguna pantalla de la empresa (riesgo de doble factura al reemitir con la nueva).

Criterios de aceptación (tal cual la tarjeta):

- Una prueba de integración con la emisión concurrente a un PUT de reasignación demuestra que nunca queda una factura abierta en la conexión soltada.
- El PUT viejo con If-Match desactualizado vuelve a responder 412 aunque la configuración cambie entre la lectura y el espejo (prueba).
- SiigoOpenInvoiceCheck (y ServiceTypes) tratan activo el módulo siigo o invoicing, con prueba.
- Decisión registrada sobre los proveedores sin conexión en options (se incluyen vacíos o se deja documentado el motivo en el DTO).
- La descripción del permiso refleja lo que habilita realmente.

Prototipo: ninguno (deuda sin pantalla)

Necesidad: https://trello.com/c/5uc6XOmg

Evidencia: ninguna. Ningún criterio cambia la forma de un contrato: el 412 del `PUT …/company` y el 409
`invoicing.assignment.open_invoices` ya existen y vuelven a cumplirse; `options` no cambia (se documenta el motivo, sección 2); la
descripción del permiso es texto del catálogo de roles, no un campo nuevo ni un código.

## 2. Diseño

### 2.1 Pendiente 1: serializar la emisión contra la reasignación

**Verificado en el código.**

- La emisión crea la factura `Pending` en `IssueSiigoInvoiceHandler.BuildNewAsync`
  (`src/Modules/Siigo/Modules.Siigo.Application/Invoicing/IssueSiigoInvoice.cs:211-223`, `SiigoInvoice.PendingFor` + `invoices.Add`),
  dentro de `PrepareAsync` (`:117-144`): transacción de `SiigoDbContext`, candado del pedido (`LockOrderAsync`, `:121`), guardado
  (`:139`) y commit (`:142`). El worker de tandas pasa por el mismo handler (`SiigoBatchItemInvoker.cs:70`). No hay otro `PendingFor`
  de Siigo en `src/`.
- La conexión con la que se crea sale de `SiigoInvoiceSupport.LoadAsync` → `FindSettingsAsync` → `ISiigoCompanyAssignments.FindConnectionOfCompanyAsync`
  (`src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoiceSupport.cs:43-67`), que el adaptador `SiigoCompanyAssignments`
  (Bootstrapper) resuelve con `InvoicingAssignments.FindConnectionAsync`: una lectura de `invoicing.company_providers` por **otra**
  conexión (`InvoicingDbContext`), sin candado.
- El escritor (`AssignmentWriter.ApplyAsync`, `InvoicingAssignments.cs:30-66`) comprueba las facturas abiertas de lo que se suelta
  (`EnsureNoOpenInvoicesAsync`, `:132-148`) **antes** de `BeginTransactionAsync` (`:40`), sin candado. Entre esa lectura y el commit una
  emisión que ya leyó «la empresa factura con A» confirma su `Pending` en A, y la asignación queda en B.

**Decisión: un candado de Postgres por empresa, compartido para emitir y exclusivo para reasignar.** Se llama `InvoicingAssignmentLock`
y vive en `src/BuildingBlocks/BuildingBlocks.Infrastructure/InvoicingAssignmentLock.cs`, porque lo toman dos módulos que no se ven
(Invoicing y Siigo), igual que `CompanyReferenceLock` (`BuildingBlocks.Infrastructure`) y `ConversationBotLock`
(`BuildingBlocks.Application`). Forma de una clave, la misma de `ReferenceLock`
(`src/BuildingBlocks/BuildingBlocks.Infrastructure/ReferenceLock.cs:73-85`): clave `invoicing.company-assignment:{tenantId:N}:{companyId:N}`,
`pg_advisory_xact_lock(hashtextextended(clave, 0))` el exclusivo y `pg_advisory_xact_lock_shared(...)` el compartido. Esa forma es otro
espacio de claves y no entra en `AdvisoryLockNamespaces` (lo dice su propio comentario), así que `AdvisoryLockNamespaceTests` no cambia.
El candado es de transacción: quien lo toma exige una abierta, como `SiigoUnitOfWork.LockOrderAsync`.

- **Escritor (Invoicing), exclusivo.** `IInvoicingUnitOfWork` gana `LockAssignmentsAsync(Guid tenantId, IReadOnlyCollection<Guid> companyIds, CancellationToken)`
  (implementado en `InvoicingUnitOfWork`, que ya referencia `BuildingBlocks.Infrastructure`). `AssignmentWriter.ApplyAsync` queda así:
  1. la comprobación barata de facturas abiertas, como hoy, antes de abrir la transacción (rechazo sin candado);
  2. `BeginTransactionAsync`;
  3. **justo después**, `LockAssignmentsAsync` con las empresas de **todos** los pasos, distintas y **ordenadas por id** (dos
     reasignaciones con pasos cruzados no se abrazan), antes de cualquier `SaveChangesAsync` (que toma el compartido de
     `CompanyReferenceLock`: el orden fijo es asignación → referencia de la empresa);
  4. **la misma comprobación otra vez, en sentencia aparte, ya con el candado**: si una emisión confirmó su `Pending` mientras tanto, la
     ve y responde 409 `invoicing.assignment.open_invoices` sin cambiar nada (la transacción se deshace);
  5. lo demás como hoy (filas, guardado, espejo, auditoría, commit).

  Es el patrón de `companies.md` para borrar una compañía: consultar antes (barato) y volver a consultar dentro de la transacción, bajo
  el candado, en sentencia aparte.
- **Emisión (Siigo), compartido.** `ISiigoUnitOfWork` gana `HoldCompanyAssignmentAsync(Guid tenantId, Guid companyId, CancellationToken)`
  (implementado en `SiigoUnitOfWork`, junto a `LockOrderAsync`; exige transacción abierta). Se toma en el tramo con candado de la emisión
  (`PrepareAsync` → `BuildNewAsync`) **después del candado del pedido y antes de leer la asignación**: `LoadAsync` lee el pedido (de ahí
  sale `CompanyId`), toma el compartido de esa empresa y recién entonces llama a `FindConnectionOfCompanyAsync`. Lo sostiene hasta el
  commit de las filas `Pending` (`:142`). Compartido: dos emisiones de pedidos de la misma empresa (una tanda) no hacen fila entre ellas.
  `ResumeAsync` no lo toma: no lee la asignación ni crea filas, reenvía las que ya existen en su conexión, y esas ya las ve la
  comprobación del escritor. La vista previa y la disponibilidad (`PreviewSiigoInvoiceHandler`, `SiigoInvoiceAvailabilityHandler`) no lo
  toman: no escriben facturas.

**Por qué cierra la carrera, en los dos órdenes.**

- Emisión primero: tiene el compartido de la empresa; la reasignación espera el exclusivo en el paso 3; la emisión confirma su `Pending`
  en A y suelta; la reasignación despierta, el paso 4 ve la `Pending` (el commit ya es visible en READ COMMITTED, sentencia aparte) y
  responde 409.
- Reasignación primero: tiene el exclusivo; la emisión espera el compartido antes de leer la asignación; la reasignación confirma B;
  la emisión despierta y lee B (la lectura es en otra conexión, en autocommit, con foto nueva): crea la `Pending` en B.
- La conexión A sólo factura para la empresa del paso que la suelta (índice único de la conexión en `invoicing.company_providers`), así
  que ninguna emisión de otra empresa puede crear filas en A.

**Orden de candados y abrazos.** Emisión: pedido (`SiigoInvoiceLock`) → asignación compartida. Escritor: asignación exclusiva (ordenada)
→ referencia de la empresa compartida (`CompanyReferenceLock`, al guardar) → filas de `siigo.settings` (espejo). El borrado de una
compañía toma el exclusivo de la referencia y no toma ni el del pedido ni el de la asignación. La emisión no guarda `siigo.settings` ni
toma la referencia de la empresa. No hay ciclo. El implementador lo comprueba con las dos pruebas de integración del paso 1, que
cruzan los dos órdenes.

**Costo aceptado** (mismo criterio que `.claude/rules/siigo.md`, «El HTTP a Siigo de la emisión … corre dentro del candado del pedido»):
la emisión sostiene el compartido mientras crea el cliente en Siigo (`EnsureCustomerAsync`, `:206`, plazo de 30 s por llamada). Una
reasignación de **esa** empresa espera a las emisiones en curso con el plazo de comando de Npgsql (30 s, sin cambiarlo); si Siigo se
cuelga más que eso, el `PUT` falla y no queda nada a medias (la transacción se deshace). Las emisiones de otras empresas no compiten. En
Postgres un exclusivo que espera pone en fila a los compartidos que llegan después, así que una tanda larga no deja a la reasignación
esperando para siempre.

**Alternativas descartadas.**

- *Quitar la guarda, o dejar sólo la comprobación previa* (camino corto): es lo que hay hoy y es la carrera.
- *`SELECT … FOR UPDATE` de la fila de `invoicing.company_providers` desde la emisión*: la emisión vive en Siigo, que no ve el esquema de
  Invoicing (`SiigoLayerTests`); sería SQL crudo entre módulos por nombre, y una empresa sin fila (nunca asignada) no tiene qué
  bloquear. El candado de Postgres no necesita fila.
- *Tomar el candado por conexión y no por empresa*: la emisión no sabe la conexión hasta leer la asignación, y leerla antes del candado
  es justo la carrera.
- *Tomar el compartido después de crear el cliente y releer la asignación*: acorta la espera de la reasignación, pero si la asignación
  cambió la emisión necesita un resultado nuevo (otro código de error o rearmar con la conexión nueva y crear otra vez el cliente bajo
  candado). Inventa contrato; se descarta.
- *Reintentar la emisión o la reasignación cuando choquen*: arregla el síntoma; el orden de los candados es la causa
  (`companies.md`, «Atrapar el `40P01` y reintentar sería arreglar el síntoma»).
- *Nivel SERIALIZABLE*: son dos conexiones y dos `DbContext`; no las abarca, y cambiaría el aislamiento del que dependen `ReferenceLock`
  y los demás candados.

**Registro de arquitectura** (no bloquea; decisión del owner del 2026-12-06): es un candado nuevo compartido entre dos módulos y un
método nuevo en dos unidades de trabajo. Se nombra en el comentario de cierre con estos archivos y el motivo.

### 2.2 Pendiente 2: el `If-Match` del `PUT …/company` llega al espejo

**Verificado.** `AssignSiigoCompanyHandler` (`src/Modules/Siigo/Modules.Siigo.Application/Settings/AssignSiigoCompany.cs:49-50`) lee la
configuración por su contexto y compara `Version` en memoria (`SiigoSettingsSupport.EnsureVersion`). La escritura la hace
`SiigoCompanyMirror.ApplyAsync` (`src/Modules/Siigo/Modules.Siigo.Application/Settings/SiigoCompanyMirror.cs:68-75`) en un scope hijo
(`SiigoInvoicingProvider.ApplyAssignmentAsync`, `src/Bootstrapper/SiigoInvoicingProvider.cs:57-74`), que relee la fila
(`FindOrCreateAsync`) y guarda con el token de concurrencia (`SiigoDbContext.cs:106`, `version` es `IsConcurrencyToken`) contra la
versión **que acaba de leer**. Un cambio confirmado entre la lectura del handler y la relectura del espejo no da 412.

**Decisión: la versión esperada viaja hasta el espejo y el espejo la compara contra lo que relee, dentro de la transacción.**

- `ISiigoCompanyAssignments.AssignAsync` gana `long expectedSettingsVersion` (`SiigoPorts.cs:145`); `AssignSiigoCompanyHandler` le pasa
  `command.ExpectedVersion`. La comparación en memoria del handler se queda (rechazo barato).
- `SiigoCompanyAssignments` (Bootstrapper) la pasa a `InvoicingAssignments.MoveConnectionAsync`, que gana `long? expectedConnectionVersion`.
- `AssignmentStep` gana `long? ExpectedConnectionVersion = null` e `InvoicingAssignmentChange` (`InvoicingPorts.cs:22-23`) gana
  `long? ExpectedConnectionVersion`. **Invoicing no la interpreta:** es «la versión que quien llama vio de la configuración del proveedor
  para la conexión que nombró», opaca, y viaja **una sola vez**, en el primer cambio de la operación que toca esa conexión: el que la
  suelta de su empresa anterior si lo hay y, si no, el que la asigna (ver «Desviaciones»). Sólo la llena la ruta vieja; el
  `PUT /invoicing/companies/{id}/provider` la deja nula (su versión es la de la asignación, que ya se protege con el token de la fila).
- `SiigoInvoicingProvider.ApplyAssignmentAsync` la pasa a `SiigoCompanyMirror.ApplyAsync`, que gana `long? expectedConnectionVersion`.
  Con valor, compara con `SiigoSettingsSupport.EnsureVersion` la configuración de la conexión asignada, después de `FindOrCreateAsync` y
  **antes** de modificarla; o, si el cambio sólo suelta, la de la conexión soltada, antes de soltarla. Si no coincide, 412
  `concurrency.conflict` (`RequestConcurrencyException`), que sube por el escritor sin atraparse (`MoveConnectionAsync` sólo atrapa
  `ResourceConflictException`) y deshace la asignación, su auditoría y el espejo. El token de concurrencia de `version` cubre lo que
  cambie entre esa relectura y el guardado (lo traduce `SiigoUnitOfWork.Translate` a 412).

**Desviaciones.** El plan original pasaba la versión sólo en el cambio que asigna la conexión (`ExpectedAssignedVersion`). Cuando la
conexión venía de otra empresa, el cambio que la suelta corre antes y sube la versión de su configuración, así que el que la asigna la
releía ya subida y respondía 412 aunque nadie más hubiera escrito (`TheOldRouteMovesTheConnectionFromItsPreviousCompany`). Por eso el
campo es `ExpectedConnectionVersion` y viaja una sola vez, en el primer cambio que toca la conexión. Lo fijan
`TheExpectedVersionTravelsOnceOnTheFirstChangeThatTouchesTheConnection` y
`TheOldPutThatMovesAConnectionFromAnotherCompanyWithAStaleIfMatchIs412`.

**Alternativas descartadas.**

- *Un objeto con ámbito (scoped) que el handler llene y el espejo lea*: el espejo corre en un scope hijo, con sus propios servicios; sería
  estado ambiental escondido entre scopes.
- *`FOR UPDATE` de la fila de `siigo.settings` desde el handler*: el handler usa otra conexión que la transacción del escritor; el espejo
  esperaría una fila bloqueada por la misma petición y se colgaría.
- *Quitar el 412 o documentar que ya no aplica*: rompe el contrato de la ruta vieja.

**Registro de contrato interno:** `InvoicingAssignmentChange` (puerto de Invoicing hacia sus proveedores) gana un campo. No es contrato
HTTP. Se nombra en el comentario de cierre.

### 2.3 Pendiente 3: `siigo` o `invoicing` cuentan como prendidos

**Verificado.** `SiigoOpenInvoiceCheck.HasOpenInvoiceAsync` (`src/Bootstrapper/SiigoOpenInvoiceCheck.cs:23-27`) devuelve `false` si el
módulo `siigo` está apagado. `ServiceTypeComposer.ComposeAsync`
(`src/Modules/Projects/Modules.Projects.Application/ServiceTypes.cs:84`) sólo pide los códigos de Siigo con `siigo` prendido. Mientras
tanto `SiigoAuthorization` (`src/Modules/Siigo/Modules.Siigo.Application/SiigoAuthorization.cs:16,27`) ya acepta `siigo` **o**
`invoicing`, así que con sólo `invoicing` se emite pero la factura viva no frena la marca manual ni la anulación.

**Decisión:** las dos piezas tratan como prendido `siigo` **o** `invoicing` (`TenantModuleKeys.Invoicing` existe en
`src/Modules/Tenancy/Modules.Tenancy.Domain/TenantModuleKey.cs:144`). Con los dos apagados, el comportamiento de hoy (no bloquea; sin
códigos). Un tenant sin fila de módulos (stub) sigue como hoy. Ninguna toma la lista de `SiigoAuthorization` (es `internal` de Siigo y ni
Bootstrapper ni Projects deben verlo para esto): cada una escribe las dos claves y un comentario que diga que es la misma regla que
`SiigoAuthorization` hasta la rebanada 7.

### 2.4 Pendiente 4: `options` sigue omitiendo el proveedor sin conexiones

**Decisión: se deja como está y el motivo se escribe en el DTO** (`InvoicingOptionsDto` y `InvoicingProviderOptionDto`,
`src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingDtos.cs:34-37`, y el `summary` de `GetInvoicingOptionsHandler`). Motivo:
la regla BFF de `CLAUDE.md` existe para que la pantalla no tenga que conocer el enum del backend para dibujar el elemento que falta. Los
proveedores no son un enum que tenga el frontend: el nombre y la clave vienen de este mismo endpoint, y un proveedor sin conexiones
elegibles no tiene nada que dibujar en un selector de conexiones. Incluirlo vacío obligaría a la pantalla a filtrarlo o a dibujar un grupo
deshabilitado sin acción. Que el tenant no tenga **ninguna** conexión ya lo dice `InvoicingCompaniesDto.HasConnections`.

Verificado del lado del cliente: en `qep-frontend` (`develop`, `8426ba2f`) no hay todavía ningún consumidor de `/invoicing/companies`
(`git grep` sin resultados), así que no hay pantalla que rompa ni que pida otra forma. Si el frontend la necesita distinta, es una tarjeta
`[backend]` nueva con su contrato.

### 2.5 Pendiente 5: la descripción del permiso y lo transitorio

**Verificado.** `invoicing.settings.manage` (`src/Bootstrapper/Registration/InvoicingRegistration.cs:47-56`) describe sólo la elección de
proveedor y conexión. Pero la política `siigo.settings.manage` acepta también `invoicing.settings.manage`
(`src/Bootstrapper/Registration/SiigoRegistration.cs:137-139`, `AddAnyPermissionRequirement`) y esa política cubre todo el grupo de
configuración de `SiigoEndpoints.cs:27-108`: configuración, empresa, documento, impuestos, formas de pago, vendedores (y su vínculo
automático), listas de Siigo y vínculos de productos.

**Decisión:** la descripción pasa a decir las dos cosas, en tuteo neutro de producto:
«Permite elegir con qué proveedor y con qué conexión factura cada empresa y, mientras Siigo se configure por su lado, toda la configuración
de Siigo: empresa, documento, impuestos, formas de pago, vendedores y vínculos de productos.» El implementador puede ajustar la redacción
(sección 8) pero no lo que enumera.

**Lo transitorio se documenta, no se arregla:** que con sólo `invoicing` prendido (y `siigo` apagado) las rutas de Siigo respondan y
emitan es la equivalencia de la rebanada 7 (`SiigoAuthorization.cs:16,22,27`, `SiigoRegistration.cs:135-145`). Queda escrito en:

- un comentario en `InvoicingRegistration.AddInvoicingModulePermissions`, junto a la definición, que diga por qué la descripción nombra la
  configuración de Siigo y que se recorta cuando la rebanada 7 retire la equivalencia;
- `.claude/rules/siigo.md`: el punto «Una factura viva bloquea la marca manual y la anulación del pedido» (hoy dice «Con el módulo `siigo`
  apagado no bloquea nada») pasa a decir «con `siigo` **e** `invoicing` apagados», y nombra la equivalencia como transitoria hasta la
  rebanada 7; y un punto nuevo con el candado de la asignación (2.1): quién toma cuál, el orden, y que un camino nuevo que cree filas de
  `siigo.invoices` leyendo la asignación tiene que tomar el compartido antes de leerla.

## 3. Código a imitar

| Pieza nueva | Imita |
| --- | --- |
| `InvoicingAssignmentLock` (clave, `Exclusive`, `Shared`, forma de una clave) | `src/BuildingBlocks/BuildingBlocks.Infrastructure/ReferenceLock.cs` (`KeyFor`, `Exclusive`, `Shared`) y `CompanyReferenceLock.cs` (lock compartido entre módulos, en BuildingBlocks) |
| `IInvoicingUnitOfWork.LockAssignmentsAsync` (exige transacción) | `src/Modules/Siigo/Modules.Siigo.Infrastructure/Persistence/SiigoUnitOfWork.cs` (`LockOrderAsync`) y `src/Bootstrapper/ConnectionSlotsLock.cs` |
| `ISiigoUnitOfWork.HoldCompanyAssignmentAsync` | `SiigoUnitOfWork.LockOrderAsync` (misma clase) |
| Re-comprobar dentro de la transacción, bajo el candado | `DeleteCompanyHandler` + `ICompaniesUnitOfWork.LockCompanyReferencesAsync` (descrito en `.claude/rules/companies.md`, primer punto) |
| Comparar la versión esperada en el espejo | `SiigoSettingsSupport.EnsureVersion` (`src/Modules/Siigo/Modules.Siigo.Application/Settings/SiigoSettingsSupport.cs:52-58`) |
| Prueba de integración que sostiene un candado desde otra conexión y espera a ver al otro en fila | `tests/Modules/Ai/Modules.Ai.IntegrationTests/AgentsApiTests.cs:512` y `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/CompanyReferenceLockApiTests.cs` |
| Prueba de concurrencia de emisión con el doble de Siigo frenado | `SiigoInvoiceApiTests.TwoConcurrentIssuesCreateTheCustomerOnce` (`tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoInvoiceApiTests.cs:588`) |
| Prueba de la marca manual bloqueada / con el módulo apagado | `SiigoInvoiceApiTests.ADocumentsServiceOnTheFirstAttemptBlocksTheManualMarkUntilResolved` y `WithTheModuleOffALiveSiigoInvoiceNoLongerBlocksTheManualMark` (`:851`, `:869`) |
| Prueba unitaria del compositor con módulos | `tests/Modules/Projects/Modules.Projects.UnitTests/ServiceTypeHandlerTests.cs` (`SiigoCodeIsNullWithTheSiigoModuleOffAndWithoutLink`, `:171`) |
| Prueba del catálogo de permisos | `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` (`TheInvoicingPermissionsRequireTheModuleAndGoToAdminAndBilling`, `:1678`) |
| Motivo de una forma de respuesta escrito en el DTO | `InvoicingCompaniesDto` (`InvoicingDtos.cs:31-32`, motivo de `HasConnections`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (ningún código de error nuevo); commits con `Session:` y
  `Co-Authored-By:`; la rama no toca `docs/estado.md`.
- `CLAUDE.md` § Convenciones: BFF (la decisión de `options` se escribe en el DTO); ningún status HTTP a mano en un handler (el 412 sale
  de `RequestConcurrencyException` y `ApiExceptionHandler`); traducir errores de base en Infrastructure; auditoría en la misma
  transacción (el 412 del espejo deshace también la auditoría del escritor).
- `CLAUDE.md` § Gotchas: editar `.cs` con la herramienta de edición, nunca con `Set-Content`; `dotnet build | tail` no sirve como verde.
- `CLAUDE.md` § Specs, planes y contratos no piden aprobación: el candado nuevo entre módulos y el campo nuevo del puerto se registran en
  el comentario de cierre, no bloquean.
- `.claude/rules/siigo.md`: «Una factura viva bloquea la marca manual y la anulación» (se actualiza); «El HTTP a Siigo de la emisión …
  corre dentro del candado del pedido» (precedente del costo aceptado); «Generar una factura no tiene ruta síncrona: toda emisión es una
  tanda» (las pruebas emiten con el harness, por tanda o con el atajo que ya usan las vecinas).
- `.claude/rules/companies.md`: consultar antes y volver a consultar bajo el candado, en sentencia aparte; orden fijo de candados en vez de
  reintentar.
- `.claude/rules/customers.md` (vía `ReferenceLock`): primero el candado y después leer, en sentencias aparte, en READ COMMITTED.
- `.claude/rules/sql-entre-modulos.md`: `SiigoOpenInvoiceCheck` sigue leyendo `siigo.invoices` por nombre; esta tarjeta no cambia la
  consulta, sólo la condición de módulos. `SiigoCompanyMirror` escribe `siigo.settings` dentro de la transacción de Facturación (punto
  de `CompanyUsageChecker` / `invoicing.company_providers`).
- `.claude/rules/tenancy-y-servicios.md`: un permiso con `RequiredModules: [invoicing]` (no cambia); el catálogo de roles muestra la
  descripción.
- `.claude/rules/pruebas-y-entorno-local.md` y `CLAUDE.md` § Verificación: el implementador corre la integración **filtrada por nombre**
  y nunca el gate.

## 5. Archivos

Producción:

- `src/BuildingBlocks/BuildingBlocks.Infrastructure/InvoicingAssignmentLock.cs` (nuevo): clave y sentencias del candado compartido/exclusivo de la asignación de una empresa.
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingPorts.cs`: `IInvoicingUnitOfWork.LockAssignmentsAsync`; `InvoicingAssignmentChange.ExpectedConnectionVersion` (una sola vez, en el primer cambio que toca la conexión; sección 2.2, «Desviaciones»).
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/InvoicingUnitOfWork.cs`: implementa `LockAssignmentsAsync` (exige transacción, orden por id).
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingAssignments.cs`: `AssignmentWriter` toma el exclusivo tras abrir la transacción y re-comprueba las abiertas; `AssignmentStep.ExpectedConnectionVersion`; `MoveConnectionAsync(…, expectedConnectionVersion)`; comentarios al día.
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingDtos.cs`: motivo de omitir proveedores sin conexiones elegibles.
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingCompanies.cs`: `summary` de `GetInvoicingOptionsHandler` con el mismo motivo (sin cambio de comportamiento).
- `src/Modules/Siigo/Modules.Siigo.Application/ISiigoUnitOfWork.cs`: `HoldCompanyAssignmentAsync`.
- `src/Modules/Siigo/Modules.Siigo.Infrastructure/Persistence/SiigoUnitOfWork.cs`: lo implementa (exige transacción).
- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoiceSupport.cs`: `LoadAsync` permite tomar el compartido entre leer el pedido y leer la asignación.
- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/IssueSiigoInvoice.cs`: `BuildNewAsync` toma el compartido por esa vía; comentario del costo aceptado.
- `src/Modules/Siigo/Modules.Siigo.Application/SiigoPorts.cs`: `ISiigoCompanyAssignments.AssignAsync(…, expectedSettingsVersion)`.
- `src/Modules/Siigo/Modules.Siigo.Application/Settings/AssignSiigoCompany.cs`: pasa `command.ExpectedVersion`; comentario al día.
- `src/Modules/Siigo/Modules.Siigo.Application/Settings/SiigoCompanyMirror.cs`: compara la versión esperada contra la relectura antes de modificar.
- `src/Bootstrapper/SiigoCompanyAssignments.cs`: reenvía la versión esperada.
- `src/Bootstrapper/SiigoInvoicingProvider.cs`: pasa `ExpectedConnectionVersion` al espejo.
- `src/Bootstrapper/SiigoOpenInvoiceCheck.cs`: `siigo` o `invoicing` prendido; comentario al día.
- `src/Modules/Projects/Modules.Projects.Application/ServiceTypes.cs`: `siigo` o `invoicing` prendido; `summary` al día.
- `src/Bootstrapper/Registration/InvoicingRegistration.cs`: descripción de `invoicing.settings.manage` y comentario de lo transitorio.
- `.claude/rules/siigo.md`: punto de la factura viva con los dos módulos y punto nuevo del candado de la asignación.

Pruebas:

- `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoInvoicingCompatibilityApiTests.cs`: las dos pruebas de concurrencia (2.1) y la del 412 (2.2).
- `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoInvoiceApiTests.cs`: la marca manual con sólo `invoicing` prendido, y la de «módulo apagado» con los dos apagados.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ServiceTypeHandlerTests.cs`: código de Siigo con sólo `invoicing`; la de «módulo apagado» con los dos apagados.
- `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/InvoicingAssignmentsTests.cs`: la re-comprobación bajo candado y el reenvío opaco de la versión (dobles de los puertos que ya usan las vecinas).
- `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs`: la descripción del permiso nombra la configuración de Siigo mientras dure la equivalencia.
- Los dobles de `IInvoicingUnitOfWork` / `ISiigoUnitOfWork` / `ISiigoCompanyAssignments` que ya existan en las pruebas unitarias: el método o el parámetro nuevo, para que compilen.

Sin migración: el candado no necesita tabla ni columna.

## 6. Pasos

Bloque A (Invoicing + Siigo, encadenados sobre los mismos archivos) — un implementador; un commit por paso.

1. **Carrera emisión / reasignación (criterio 1).**
   - RED, integración (Testcontainers, filtrada por nombre), en `SiigoInvoicingCompatibilityApiTests`:
     - `AReassignmentDuringAnIssueNeverLeavesAnOpenInvoiceOnTheReleasedConnection`: la empresa factura con A y B está libre. El doble de
       Siigo responde vacío al `GET /v1/customers` y frena el `POST /v1/customers` en una compuerta (avisa que entró). La emisión arranca;
       cuando entra a la compuerta, se lanza el `PUT /invoicing/companies/{id}/provider` hacia B. La prueba espera a que el `PUT` termine
       **o** a que aparezca un candado advisory sin conceder en `pg_locks` (máx. 10 s), suelta la compuerta y espera las dos. Afirma: no
       existe fila de `siigo.invoices` en `Pending`/`Unknown` cuya `connection_id` sea distinta de la conexión vigente de la empresa en
       `invoicing.company_providers`; y, con el arreglo, el `PUT` respondió 409 `invoicing.assignment.open_invoices` y la empresa sigue en A.
       Hoy falla: el `PUT` responde 200 y la `Pending` queda en A con la empresa en B.
     - `AnIssueThatStartsDuringAReassignmentInvoicesWithTheNewConnection`: la prueba toma desde otra conexión el exclusivo de
       `CompanyReferenceLock` de la empresa; lanza el `PUT` hacia B y espera a verlo en fila en `pg_locks`; lanza la emisión; suelta.
       Afirma que la factura creada tiene `connection_id` = B y el `PUT` respondió 200. Hoy falla: la emisión lee A antes del commit.
   - RED, unitaria, en `InvoicingAssignmentsTests`: `AnInvoiceOpenedAfterTheFirstCheckStillStopsTheChange` (un proveedor de prueba que
     responde vacío a la primera consulta de abiertas y con una factura a la segunda): `ApplyAsync` lanza `InvoicingOpenInvoicesException`
     y no confirma. Hoy falla (sólo consulta una vez).
   - GREEN: `InvoicingAssignmentLock`; `IInvoicingUnitOfWork.LockAssignmentsAsync` e implementación; `AssignmentWriter` (pasos 1-5 de
     2.1); `ISiigoUnitOfWork.HoldCompanyAssignmentAsync` e implementación; `LoadAsync`/`BuildNewAsync` toman el compartido antes de leer la
     asignación. Corre las cuatro pruebas por nombre, más `TwoConcurrentIssuesCreateTheCustomerOnce`, `TheOldRouteRefusesWithOpenInvoices`
     y las de `InvoicingOpenInvoicesApiTests` por nombre (no deben cambiar).
2. **`If-Match` hasta el espejo (criterio 2).**
   - RED, integración, en `SiigoInvoicingCompatibilityApiTests`: `TheOldPutWithAStaleIfMatchIs412EvenIfTheSettingsChangeBeforeTheMirror`:
     la prueba toma desde otra conexión el exclusivo de `CompanyReferenceLock` de la empresa destino; lanza el `PUT …/connections/{id}/company`
     con el `If-Match` vigente y lo espera en fila en `pg_locks` (ya pasó la comparación en memoria del handler); hace un `PUT …/taxes` real
     sobre la misma conexión con el `If-Match` vigente (sube la versión); suelta. Afirma: el primer `PUT` responde 412
     `concurrency.conflict`; `GET /invoicing/companies` muestra la asignación de antes; `siigo.settings.company_id` no cambió. Hoy responde 200.
     La conexión que se mueve no debe facturar para otra empresa: si la tuviera, el escritor soltaría antes su `siigo.settings` (fila
     bloqueada) y el `PUT …/taxes` quedaría esperando a una petición que espera a la prueba. (Si el implementador encuentra que el
     `PUT …/taxes` también espera ese candado, usa otra escritura real de la configuración que no lo tome; sección 8.) En la segunda
     prueba del paso 1, B tiene que estar lista para facturar (configuración completa), o la emisión fallará por otra razón.
   - RED, unitaria, en `InvoicingAssignmentsTests`: `TheExpectedVersionTravelsOpaqueToTheProviderOfTheAssignedConnection`: un proveedor de
     prueba recibe en `InvoicingAssignmentChange.ExpectedConnectionVersion` lo que se pasó a `MoveConnectionAsync` (si la conexión venía
     de otra empresa, sólo en el cambio que la suelta; sección 2.2, «Desviaciones»). Hoy no compila (falla de compilación: la evidencia es
     la salida del build).
   - GREEN: los cambios de 2.2. Corre por nombre las de `SiigoSettingsApiTests` y `SiigoInvoicingCompatibilityApiTests` que ejercitan el
     `PUT …/company` (incluidas `TheOldRouteWritesTheSameAssignment`, `TheOldRouteKeepsCompanyTakenAndCompanyInvalid`).

Bloque B (piezas sueltas) — un implementador; un commit por paso.

3. **`siigo` o `invoicing` (criterio 3).**
   - RED, integración, en `SiigoInvoiceApiTests`: `WithOnlyTheInvoicingModuleALiveSiigoInvoiceStillBlocksTheManualMark`: factura `Pending`
     (Siigo responde 503), `siigo` apagado e `invoicing` prendido; la marca manual responde 409 `order.order.external_invoice_pending`.
     Hoy responde 200. Ajusta `WithTheModuleOffALiveSiigoInvoiceNoLongerBlocksTheManualMark` para apagar **los dos** (si el mundo
     prende `invoicing`, hoy pasa por la razón equivocada).
   - RED, unitaria, en `ServiceTypeHandlerTests`: `SiigoCodeShowsWithOnlyTheInvoicingModuleOn` (sin `siigo`, con `invoicing`: el código
     `S-100` aparece). Ajusta `SiigoCodeIsNullWithTheSiigoModuleOffAndWithoutLink` para quitar los dos.
   - GREEN: `SiigoOpenInvoiceCheck` y `ServiceTypeComposer` con las dos claves; comentarios al día.
4. **Permiso y transitorio (criterio 5).**
   - RED, en `CompositionRootTests`: `TheInvoicingSettingsPermissionNamesTheSiigoSettingsWhileThePoliciesAreEquivalent`: si la política
     `siigo.settings.manage` acepta `invoicing.settings.manage` (lo lee de la política, como `AcceptedPermissions`), la descripción de
     `invoicing.settings.manage` menciona «Siigo». Hoy falla. Cuando la rebanada 7 quite la equivalencia, la prueba deja de exigirlo.
   - GREEN: la descripción de 2.5 y el comentario en `InvoicingRegistration`.
5. **`options` (criterio 4) y reglas.** Sin prueba nueva: no cambia comportamiento (`OptionsOfferFreeConnectionsAndTheOwnOne` sigue
   igual; córrela por nombre). Escribe el motivo en `InvoicingDtos.cs` y en el `summary` de `GetInvoicingOptionsHandler`, y actualiza
   `.claude/rules/siigo.md` (2.5). Commit `docs:` aparte para la regla.

Cobertura: criterio 1 → paso 1; criterio 2 → paso 2; criterio 3 → paso 3; criterio 4 → paso 5; criterio 5 → paso 4.

El implementador corre sólo las pruebas nombradas (integración **filtrada por nombre**, `--filter "FullyQualifiedName~<Nombre>"`), una
corrida de integración a la vez en la máquina, y nunca `test-feature.ps1` ni la clase completa: el gate lo corre la sesión que cierra
la rama.

## 7. Atajos prohibidos

- Quitar la guarda de facturas abiertas, o dejar sólo la comprobación previa sin la de dentro de la transacción.
- Comprobar en memoria (otra lectura del handler, un `if` antes de abrir la transacción) en vez de serializar con el candado.
- Reintentar la emisión o el `PUT` al chocar, o atrapar `40P01`/timeouts: la causa es el orden de los candados.
- Tomar el compartido **después** de leer la asignación, o en `PrepareAsync` sin que quede antes de esa lectura.
- Tomar los exclusivos sin orden fijo, o después del primer `SaveChangesAsync` del escritor.
- Usar `pg_advisory_lock` de sesión o tomar el candado fuera de una transacción (se suelta solo y no protege nada).
- Agregar el namespace al catálogo de dos claves o reutilizar uno existente (`SiigoInvoice`, `ConnectionSlots`…): choca con otros candados.
- SQL crudo desde Siigo sobre `invoicing.company_providers` (`FOR UPDATE` cruzado entre módulos).
- Apagar o tragar el 412: atrapar la `RequestConcurrencyException` del espejo, comparar sólo en el handler, o subir `Version` a mano para
  que cuadre.
- Que Invoicing interprete la versión esperada o sepa que es de Siigo (nombre de campo o comentario que diga «Siigo» en Invoicing).
- Un objeto scoped o estático para pasar la versión al espejo.
- Duplicar `SiigoAuthorization.AcceptedModules` haciéndolo público para que Bootstrapper o Projects lo lean.
- Incluir los proveedores vacíos en `options` sin tarjeta del frontend, o inventar un código de error nuevo para una carrera.
- Una migración: no hace falta ninguna. Si apareciera, su `Up` no puede borrar datos (regla dura) y se avisa antes.
- Pruebas: dobles de los módulos propios fuera de los puertos que ya simulan las vecinas; `Thread.Sleep` como única sincronización de la
  carrera (se espera a ver el candado en `pg_locks` o a que termine la otra petición); afirmar sólo el status HTTP sin mirar dónde quedó
  la factura y la asignación.

## 8. Lo que queda al criterio del implementador

- La firma exacta con la que `LoadAsync` toma el compartido entre leer el pedido y leer la asignación (un parámetro con el puerto de la
  unidad de trabajo, un delegado o separar la lectura del pedido), siempre que el orden sea pedido → candado → asignación y que la vista
  previa y la disponibilidad no lo tomen.
- Los nombres de los métodos nuevos de las unidades de trabajo y de la clase del candado, si encuentra uno más cercano a los vecinos.
- La redacción final de la descripción del permiso, sin quitar nada de lo que enumera 2.5, y de los comentarios.
- Cómo la prueba espera a ver la otra petición en fila (`pg_locks` con `locktype = 'advisory' AND NOT granted`, `pg_stat_activity` con
  `wait_event_type = 'Lock'`), con un plazo máximo; y qué escritura real de la configuración usa en el paso 2 si `PUT …/taxes` no sirve.
- Cómo responde el doble de Siigo a la factura en el paso 1 (creada o caída), siempre que la afirmación sea sobre filas `Pending`/`Unknown`
  y la conexión vigente.
- Si mueve o no a un helper la comprobación de abiertas, que ahora corre dos veces en `AssignmentWriter`.
