# 672 — Proyectos: costo por hora de cada rol

- Tarjeta: 672. Rebanada 18 de 21, primera de dos tarjetas de backend. Le sigue la 673 (rentabilidad), que la consume.
- Rama: `feature/project-billing-lot-662`, desde `develop` `b97d86ca9`. Orden del lote: 725, 662, 664, 668, 670, **672**, 673, 676.

En las rutas de este documento, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

Para saber si un proyecto deja ganancia hay que conocer lo que cuesta cada hora, no sólo lo que se cobra.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa 10 (Configuracion).
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

Pedido del owner, literal: «agrupa todas las tarjetas que puedas trabajar en esta sesion y así correr un solo gate».

Criterios de aceptación (copiados de la tarjeta; el número es para citarlos):

- (CA-1) Sin `projects.billing.manage` ninguna respuesta del módulo trae costos, tampoco la de roles.
- (CA-2) Subir un costo desde marzo no mueve enero.
- (CA-3) Un rol sin costo se distingue de uno con costo cero.
- (CA-4) El cambio queda en la auditoría.

Contrato aprobado por el owner (2026-12-22): bajo `/api/v1/tenants/{tenantId}`, con `projects.billing.manage`.

- `GET /projects/roles/costs`: el costo vigente de cada rol y su historial {`hourlyCost`, `effectiveFrom`}.
- `PUT /projects/roles/{roleId}/cost` {`hourlyCost`, `effectiveFrom`}. Con la misma fecha, reemplaza.
- Errores: 422 `validation.failed` en `hourlyCost` y `effectiveFrom`.
- Lo que no cambia: las rutas de roles y tarifas, que nunca muestran el costo.
- Arquitectura aprobada (P24): el costo tiene ruta y permiso propios, no un campo más en el rol.

Fuera de esta rebanada: la rentabilidad (673). Atajos aprobados por el owner: ninguno.

## 2. Diseño

### 2.1 Términos

- **Costo por hora** (`HourlyCost`): lo que le cuesta a la empresa una hora de un **Rol** desde una fecha. _Evitar:_ tarifa. nuevo
- **Tarifa** (`HourlyRate`): valor de venta de una hora de un **Rol**. cambia: se distingue del Costo por hora

En este documento, el costo **vigente** en una fecha es el de fecha `effectiveFrom` más reciente que no pasa de ella.

### 2.2 Lo verificado en el código

- Un rol tiene una tarifa por moneda desde la 713 (`RoleRates`, `ProjectRole.RateIn`) y no se convierte entre monedas. Un proyecto cotizado en dólares se
  cobra en dólares (`ProjectsBillingPlan.Currency`).
- `IProjectRoleRepository.ListAsync` lo usan roles, plantillas, equipo, horas, borradores y el adaptador `ProjectRoleDirectory` hacia Cotizaciones. Un costo
  colgado de `ProjectRole` viajaría a todos.
- Los roles se archivan y nunca se borran; sólo los borra `ProjectsTenantDataPurger`, y los borra **de primeros**.
- `ProjectsUnitOfWork` traduce los choques por nombre de restricción. La auditoría sólo guarda nombres de campos (`ProjectsAuditPublisher`).
- `ProjectsRoutesTests` exige que toda escritura del módulo declare su 412.
- No existe un código para «rol no encontrado».

### 2.3 Piezas

| Pieza | Capa | Qué hace |
| --- | --- | --- |
| `ProjectRoleCost` | `P.Domain` | Un costo de un rol en una moneda desde una fecha. Raíz propia: `ProjectRole` no la conoce. |
| `ProjectRoleCosts` | `P.Domain` | Función pura: el costo vigente de un rol en una moneda y una fecha. Único sitio de la regla; la usa también la 673. |
| `IProjectRoleCostRepository` | `P.Application`, adaptador en `P.Infrastructure` | Lista los costos de la empresa, busca uno por su llave y agrega. |
| `ListProjectRoleCostsHandler` | `P.Application` | El `GET`. |
| `SetProjectRoleCostHandler` y `SetProjectRoleCostValidator` | `P.Application` | El `PUT`. |
| `ProjectRoleCostMapping` | `P.Application` | Arma la fila de un rol, la misma en las dos rutas. |
| Dos rutas | `P.Api` | Con `projects.billing.manage`. |
| Migración `AddProjectRoleCosts` | `P.Infrastructure` | Una tabla. |

```csharp
// P.Domain/ProjectRoleCost.cs
public sealed class ProjectRoleCost
{
    // Su propio nombre; el mismo tope que la tarifa, porque las dos columnas son numeric(14,2).
    public const decimal MaxHourlyCost = ProjectRole.MaxHourlyRate;

    public Guid TenantId { get; }
    public Guid RoleId { get; }
    public string Currency { get; }
    public DateOnly EffectiveFrom { get; }
    public decimal HourlyCost { get; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset UpdatedAt { get; }

    public static ProjectRoleCost Create(
        Guid tenantId, Guid roleId, string currency, DateOnly effectiveFrom, decimal hourlyCost, DateTimeOffset now);

    // false, sin tocar nada, si ya valía lo mismo.
    public bool Replace(decimal hourlyCost, DateTimeOffset now);
}

// P.Domain/ProjectRoleCosts.cs
public sealed class ProjectRoleCosts(IEnumerable<ProjectRoleCost> costs)
{
    // null: el rol no tiene costo en esa moneda en esa fecha. 0 es un costo.
    public ProjectRoleCost? InForce(Guid roleId, string currency, DateOnly on);
}
```

`Create` y `Replace` son la red del dominio (moneda de tres letras mayúsculas, 0 a `MaxHourlyCost`): lanzan `ArgumentException` y
`ArgumentOutOfRangeException`, **sin el valor en el mensaje ni como `actualValue`**, porque las excepciones llegan al log. El 422 con campo lo da antes el
validador.

### 2.4 La moneda

El costo se guarda **con su moneda**, uno por moneda, como la tarifa (713).

- Sin `currency` en el cuerpo, es el de la moneda de la empresa **al guardar** (`ITenantDefaultCurrency`): el contrato aprobado funciona tal cual.
- Con `currency` se escribe el de otra moneda del catálogo (D-1). Es lo que deja calcular un proyecto cotizado en dólares.
- Nunca se convierte ni se toma el de otra moneda. Sin costo en la moneda del proyecto, las horas van en `minutesWithoutCost` de la 673.
- Si la empresa cambia su moneda por defecto, lo guardado conserva la suya: 65.000 COP no pasan a ser 65.000 USD. `hourlyCost` de la fila queda en `null`
  hasta que alguien escriba uno en la moneda nueva.

### 2.5 El historial (CA-2, CA-3)

- La llave es rol, moneda y fecha. Guardar otra fecha agrega; guardar la misma reemplaza. Nada más se toca: un costo desde el 1 de marzo no cambia lo que
  valía en enero.
- `effectiveFrom` puede ser pasada o futura. Una pasada sí mueve lo que va desde esa fecha hasta el siguiente costo: es corregir el historial. Una futura sale en el
  historial y no como vigente hasta que llegue, con «hoy» en la zona de la empresa (`ITenantClock`).
- Sin costo es `hourlyCost: null`; cero es `0`. `hourlyCost` ausente o `null` en el `PUT` es 422, no «quitar».
- Un rol **archivado** sale en la lista y admite costo: sus horas pasadas todavía cuestan, y la mesa 10 se lo muestra.
- No hay ruta para borrar una fila. Una fecha mal escrita se arregla guardando en esa fecha el costo que regía antes.

### 2.6 Contrato

`GET /projects/roles/costs` → 200, un arreglo con **todos** los roles de la empresa, también los que no tienen costo y los archivados, en el orden guardado:

| Campo | Tipo | Qué es |
| --- | --- | --- |
| `roleId` | uuid | El rol. El nombre y si está archivado ya los trae `GET /projects/roles`, que la misma pantalla pide. |
| `hourlyCost` | decimal o `null` | El vigente hoy en la moneda de la empresa; `null` = no tiene |
| `effectiveFrom` | fecha o `null` | Desde cuándo rige ese costo; `null` junto con `hourlyCost` |
| `costs[]` | `{ currency, hourlyCost, effectiveFrom }` | El vigente hoy en cada moneda que lo tiene, en el orden del catálogo de monedas |
| `history[]` | `{ currency, hourlyCost, effectiveFrom }` | Todo lo guardado, también lo futuro: de la fecha más nueva a la más vieja y, en la misma fecha, en el orden del catálogo |

`costs` y `history` viajan vacíos, nunca `null`.

`PUT /projects/roles/{roleId}/cost` con `{ hourlyCost, effectiveFrom, currency? }` → 200 con la fila de ese rol, la misma forma del `GET`.

Orden de errores del `PUT`:

1. 403 `authorization.denied` (otra empresa en la ruta o sin permiso) o `tenancy.module_not_enabled`.
2. 422 `validation.failed` en `hourlyCost` (falta, negativo, muy alto o con más de dos decimales), `effectiveFrom` (falta) o `currency` (viene y no está en el
   catálogo; `""` no está).
3. 404 `projects.role.not_found` (D-2). Un rol de otra empresa da el mismo: la búsqueda va por empresa y no se distingue de uno inexistente.
4. 412 `concurrency.conflict` (§2.7).

Una fecha con otra forma es el 400 del binding, como `paidOn`. El motivo de cada campo se escribe en el DTO.

#### Desviaciones del contrato

- **D-1. El costo lleva moneda:** `currency` opcional en el `PUT`, y presente en `costs[]` e `history[]`. El owner decidió «una tarifa por moneda» (713); sin
  moneda en el costo, un proyecto en dólares nunca tendría rentabilidad. El cuerpo aprobado sigue valiendo sin ella.
- **D-2. 404 `projects.role.not_found`,** que el contrato no nombra: el rol va en la ruta.
- **D-3. 412 `concurrency.conflict`** en el `PUT`, que ya es de toda escritura del módulo.
- **D-4. 422 `validation.failed` también en `currency`.**

### 2.7 Concurrencia

Sin `If-Match`: el contrato no lo pide, y cada guardado escribe una sola celda del historial sin pisar las demás.

| Carrera | Qué pasa |
| --- | --- |
| Dos fechas o dos monedas distintas a la vez | Quedan las dos. |
| Dos altas a la vez de la misma celda | Gana una; la otra choca con `PK_role_costs`, que `ProjectsUnitOfWork` traduce **por nombre** a 412 `concurrency.conflict`. |
| Dos reemplazos a la vez de la misma celda | Queda el último, igual que si hubieran ido uno tras otro, y los dos en la auditoría. |
| Guardar un costo y archivar el rol | No chocan: son filas distintas. |

El mismo costo en la misma fecha no guarda, no audita y responde 200.

### 2.8 Permisos y fugas (CA-1)

- Doble capa: la ruta con `RequireAuthorization(ProjectsPermissions.BillingManage)` y el handler con `ProjectsAuthorization.EnsureAsync`. No basta
  `projects.manage`, que sí ve tarifas. No hay permiso nuevo.
- La defensa es de forma: `ProjectRole` no tiene navegación ni propiedad de costo, así que nada de lo que lee roles lo carga, tampoco `ProjectRoleDirectory`.
- Tampoco lo muestran con el permiso: `GET`/`PUT /roles`, el equipo, las horas, los cobros, la prefactura y su PDF.
- **Auditoría (CA-4):** `projects.role_cost.set`, recurso nuevo `role` con el id del rol, en el mismo `SaveChanges`. Los campos son `["currency",
  "effectiveFrom", "hourlyCost"]` al agregar y `["hourlyCost"]` al reemplazar. Sólo nombres: ni la cifra anterior ni la nueva.
- **Logs:** ningún log ni mensaje de excepción lleva la cifra. `EnableSensitiveDataLogging` no está prendido y sigue así.

### 2.9 Migración `AddProjectRoleCosts`

Tabla nueva `projects.role_costs`:

| Columna | Tipo |
| --- | --- |
| `role_id` | `uuid`, FK `FK_role_costs_roles_role_id` a `projects.roles`, `ON DELETE CASCADE` |
| `currency` | `varchar(3)`, `CK_role_costs_currency`: `currency ~ '^[A-Z]{3}$'` |
| `effective_from` | `date` |
| `tenant_id` | `uuid` |
| `hourly_cost` | `numeric(14,2)`, `CK_role_costs_hourly_cost`: `hourly_cost >= 0` |
| `created_at`, `updated_at` | `timestamptz` |

Llave primaria `PK_role_costs` (`role_id`, `currency`, `effective_from`) e índice `IX_role_costs_tenant_id`. El `Up` sólo crea la tabla: no toca filas, no inventa
costos y no borra nada. El `Down` la quita.

- **Eliminar una empresa:** `ProjectsTenantDataPurger` suma la tabla y la borra antes que `roles`. El `CASCADE` es por el purgador de un pod viejo, que no la
  conoce y borra los roles.
- **`ProjectsUserReferenceProbe` no cambia:** la tabla no guarda membresías; quién lo cambió está en la auditoría.
- **Convivencia:** aditiva. Un pod viejo responde 404 en las dos rutas nuevas; el frontend viejo no las llama. El backend se despliega antes que el frontend.

### 2.10 Depende de

Nada de las tarjetas anteriores del lote. La 673 espera de ésta `ProjectRoleCosts.InForce` e `IProjectRoleCostRepository.ListAsync`.

### 2.11 Decisiones tomadas

Decisión tomada: el costo se guarda por moneda, sin convertir, y sin `currency` es el de la moneda de la empresa al guardar; alternativa: un solo costo en la moneda de la empresa; se deshace con: rechazar `currency` en el validador (la columna se queda).
Decisión tomada: un proyecto en una moneda sin costo del rol no lo tiene, y sus horas quedan sin costo; alternativa: convertir con una tasa; se deshace con: resolver la tasa en `ProjectRoleCosts`.
Decisión tomada: `effectiveFrom` acepta fechas pasadas y futuras; alternativa: sólo desde hoy; se deshace con: una regla en el handler.
Decisión tomada: no hay ruta para borrar un costo del historial; alternativa: un `DELETE` por fecha; se deshace con: agregar la ruta.
Decisión tomada: un rol archivado sale en la lista y admite costo; alternativa: ocultarlo o rechazarlo; se deshace con: un filtro en los dos handlers.
Decisión tomada: dos reemplazos a la vez dejan el último; alternativa: `If-Match` con una versión; se deshace con: una columna `version` aditiva.
Decisión tomada: la fila lleva `roleId` sin nombre; alternativa: repetir nombre y archivado; se deshace con: dos campos en el DTO.
Decisión tomada: el `PUT` responde la fila del rol; alternativa: 204; se deshace con: cambiar el resultado del endpoint.

### 2.12 Alternativas descartadas

- **Camino corto: columna `hourly_cost` en `roles`.** Sin historial (CA-2), y cada lector de roles lo cargaría.
- **Camino corto: `cost` en `ProjectRoleDto`, oculto sin permiso.** Contradice P24.
- **Historial en `jsonb` dentro del rol.** Dos guardados a la vez se pisan, y vuelve a colgar del rol.
- **Guardar también la fecha final.** Se deriva de la siguiente; guardada, se desincroniza.
- **`INSERT … ON CONFLICT` crudo.** Evita el 412, pero saltaría el agregado; el patrón del módulo es traducir el choque.

## 3. Código a imitar

| Pieza | Archivo del repo que hace lo mismo |
| --- | --- |
| Entidad pequeña fuera del agregado | `P.Domain/ProjectAdvanceWaiver.cs` |
| Función pura que resuelve la tarifa de un rol | `P.Domain/ProjectRateCard.cs` |
| Consulta, comando, validador, handlers y mapeo | `P.Application/ProjectRoles.cs` |
| Mapeo con llave nombrada y `CASCADE` | `ConfigureAdvanceWaiver`, y los `CHECK` de `ConfigureRole`, en `P.Infrastructure/Persistence/ProjectsDbContext.cs` |
| Repositorio | `P.Infrastructure/Persistence/ProjectBillingSettingsRepository.cs` |
| Choque de llave primaria a 412 | La rama de `BillingSettingsPrimaryKey` en `P.Infrastructure/Persistence/ProjectsUnitOfWork.cs` |
| Fecha obligatoria en el cuerpo | `SetProjectChargePaymentValidator` en `P.Application/ProjectChargeInvoicePayment.cs` |
| Rutas | `GET`/`PUT /roles` en `P.Api/ProjectsEndpoints.cs` |
| Carrera de dos altas | `TwoFirstSavesAtOnceLeaveOneAndTheOtherIs412` en `T.IntegrationTests/ProjectTeamPersistenceTests.cs` |
| Cifra trampa que no debe salir | `TheBoardRoutesStillCarryNoMoney` en `T.IntegrationTests/ProjectBillingApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: el `Up` no borra; TDD con evidencia; doble capa de tenant y 403; motivo en el DTO; texto y montos con validador; errores de base en
  Infrastructure y por nombre; auditoría en la misma transacción; editar los `.cs` con la herramienta de edición.
- `.claude/rules/projects.md`: la tarifa por moneda vive en un solo sitio; el tablero no muestra dinero; «hoy» es el de la empresa.
- `.claude/rules/build-y-despliegue.md`: migración expand/contract, generada con el factory de diseño.
- `.claude/rules/tenancy-y-servicios.md`: toda tabla con `tenant_id` va en el purgador (`TenantDeletionCoverageTests`).
- `.claude/rules/pruebas-y-entorno-local.md`: arnés y evidencia de las pruebas de integración.

## 5. Archivos

Crear:

- `P.Domain/ProjectRoleCost.cs`: la entidad.
- `P.Domain/ProjectRoleCosts.cs`: el costo vigente en una fecha.
- `P.Application/ProjectRoleCosts.cs`: DTO, petición, consulta, comando, validador, handlers y mapeo.
- `P.Infrastructure/Persistence/ProjectRoleCostRepository.cs`: el repositorio.
- `P.Infrastructure/Persistence/Migrations/<fecha>_AddProjectRoleCosts.cs` y su `.Designer.cs`: generados.
- `T.UnitTests/ProjectRoleCostTests.cs`: entidad y vigencia.
- `T.UnitTests/ProjectRoleCostsHandlerTests.cs`: los dos handlers y el validador.
- `T.IntegrationTests/ProjectRoleCostsApiTests.cs`: HTTP, fugas y persistencia.

Modificar:

- `P.Domain/ProjectsErrorCodes.cs`: `RoleNotFound`.
- `P.Application/ProjectsPorts.cs`: `IProjectRoleCostRepository`.
- `P.Application/ProjectsNotFound.cs`: `Role(Guid id)`.
- `P.Application/ProjectRoles.cs`: `HourlyRateAmount` pasa a una regla de monto por hora con los mensajes como argumento; los textos de la tarifa no cambian.
- `P.Application/ProjectsAuditActions.cs`: `RoleCostSet` y el recurso `Role`.
- `P.Api/ProjectsEndpoints.cs`: las dos rutas.
- `P.Infrastructure/Persistence/ProjectsDbContext.cs`: `DbSet`, mapeo y `RoleCostPrimaryKey`.
- `P.Infrastructure/Persistence/ProjectsUnitOfWork.cs`: el choque a 412.
- `P.Infrastructure/Persistence/ProjectsTenantDataPurger.cs`: la tabla.
- `P.Infrastructure/ProjectsInfrastructureExtensions.cs`: registra el repositorio.
- `P.Infrastructure/Persistence/Migrations/ProjectsDbContextModelSnapshot.cs`: generado.
- `src/Bootstrapper/Registration/ProjectsRegistration.cs`: registra los dos handlers.
- `T.UnitTests/ProjectsTestDoubles.cs`: `FakeProjectRoleCostRepository`.
- `T.IntegrationTests/ProjectsAccessApiTests.cs`: las dos rutas en otra empresa y con el módulo apagado.
- `T.IntegrationTests/ProjectsTenantDataPurgerTests.cs`: un costo en la siembra.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: las claves nuevas, sólo ésas.
- `README.md`: «Proyectos (configuración)», las rutas, la moneda, el historial y la migración.
- `.claude/rules/projects.md`: el costo nunca cuelga de `ProjectRole`, la vigencia se decide en `ProjectRoleCosts` y la auditoría no lleva la cifra.

## 6. Pasos

Bloque único, un implementador. Cada paso: prueba en rojo, cambio, verde.

1. **Vigencia (CA-2, CA-3).** `ProjectRoleCostTests`:
   - `ACostFromMarchDoesNotMoveJanuary`: 60.000 desde 2026-01-01 y 70.000 desde 2026-03-01 dan 60.000 el 28 de febrero y 70.000 el 1 de marzo.
   - `BeforeTheFirstDateThereIsNoCostAndZeroIsACost`: `null` el 31 de diciembre; un costo de 0 da una fila con 0.
   - `ACostInAnotherCurrencyIsNotUsed`: con sólo COP, en USD es `null`.
   - `ReplacingWithTheSameValueChangesNothing`: `false` y `UpdatedAt` igual; con otro valor, `true`.
   - `AnInvalidCostFailsWithoutNamingTheFigure`: -1, y el mensaje de la excepción no contiene la cifra.

   Cambio: `ProjectRoleCost` y `ProjectRoleCosts`.
2. **Validador.** `SetProjectRoleCostValidatorTests` (en el archivo de los handlers), con literales: sin `hourlyCost`, -1, 1,234 y el tope más un centavo dan
   `hourlyCost`; sin `effectiveFrom`, `effectiveFrom`; `"XXX"` y `""`, `currency`; `null` y `"USD"` pasan; 0 pasa. Las pruebas de `ReplaceProjectRolesValidator`
   siguen en verde sin tocarlas. Cambio: el validador y la regla de monto compartida.
3. **Leer.** `ProjectRoleCostsHandlerTests`:
   - `EveryRoleComesInOrderAndOneWithoutACostIsNull` (CA-3): tres roles, uno archivado, uno en 0 y uno sin costo.
   - `AFutureCostIsOnlyInTheHistory`: con el reloj en 2026-02-28 23:00 de Bogotá (ya marzo en UTC), un costo desde marzo no es el vigente.
   - `TheRowFollowsTheTenantCurrencyAndTheOthersGoInCosts`.
   - `WithoutBillingManageItIsDenied`: con `projects.read` y `projects.manage`, `authorization.denied`.

   Cambio: DTO, consulta, handler y mapeo.
4. **Guardar (CA-4).** En el mismo archivo:
   - `ANewDateAddsAndTheSameDateReplaces`: dos filas, y después una de ellas con otro valor.
   - `WithoutCurrencyItIsTheTenantCurrency` y `WithCurrencyTheOthersStay`.
   - `AnArchivedRoleTakesACost`; `ARoleOfAnotherTenantIsNotFound`.
   - `TheAuditNamesTheFieldsAndNeverTheFigure`: acción, recurso y las dos listas de campos de §2.8.
   - `TheSameCostSavesAndAuditsNothing`.

   Cambio: comando, handler, `RoleNotFound`, acción de auditoría y registro en Bootstrapper.
5. **Tabla, rutas y fugas.** `ProjectRoleCostsApiTests` (integración, filtrable por nombre):
   - `TheCostIsSavedListedAndAudited`: `PUT`, `GET` y una entrada en `audit.entries` sin la cifra; deja evidencia en `TestResults/evidencia`.
   - `NoOtherRouteShowsTheCost` (CA-1): con un costo trampa sembrado, `GET /roles`, `GET …/team`, `GET …/time-entries`, el tablero y `GET …/billing` no lo traen ni
     con todos los permisos; las dos rutas nuevas dan 403 con `read` y `manage`.
   - `TwoFirstSavesOfTheSameDateLeaveOneAndTheOtherIs412`: dos scopes, por el repositorio y la unidad de trabajo.

   Cambio: mapeo, migración, repositorio, rama de la unidad de trabajo, purgador y rutas. Se amplían `ProjectsAccessApiTests` y `ProjectsTenantDataPurgerTests`.
   Antes de seguir se lee el `Up` generado: sólo `CreateTable` y `CreateIndex`.
6. **Documentación:** README, regla y la foto de claves.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 3, 5 |
| CA-2 | 1, 4 |
| CA-3 | 1, 3 |
| CA-4 | 4, 5 |

## 7. Atajos prohibidos

- Poner el costo en `ProjectRole`, en su `jsonb` o en `ProjectRoleDto`, aunque se oculte sin permiso.
- Usar `CanSeeRates` (que es `projects.manage`) para el costo.
- Tratar «sin costo» como 0, o usar el costo de otra moneda.
- Copiar las reglas de monto de la tarifa en lugar de compartirlas.
- Decidir la vigencia en el SQL, el handler o la 673: sólo en `ProjectRoleCosts`.
- Escribir la cifra en la auditoría, un log o el mensaje de una excepción.
- `DateTime.UtcNow` como «hoy».
- Capturar el choque en Application o por `SqlState` sin el nombre.
- Una prueba de fugas que mire sólo el status.

## 8. Lo que queda al criterio del implementador

- Los nombres de los DTO y de los métodos del repositorio, y si los dos handlers comparten la lectura.
- La estructura interna de `ProjectRoleCosts`.
- La redacción de los mensajes de validación, tuteando.
- La cifra trampa y cómo sembrar los roles.
