# Proyectos: deuda de pruebas y de tipos de los cobros

Tarjeta 685 (Trello, `[backend]`). Viene de la 633 (merge `6af9898e1`). Rama `chore/charges-test-debt-685`, desde `develop` `ef0de7740`, que ya
trae la 635 (merge `392a9824d`).

Risk: bajo. Tres pruebas de integración y un cambio de visibilidad dentro de un ensamblado. No cambian el contrato HTTP, el JSON, los permisos ni
la base.

## Qué y por qué

Criterios de aceptación, copiados de la tarjeta y numerados para citarlos en `Pasos`:

- **CA-1.** Dos `POST …/charges/{chargeId}/void` a la vez dejan una sola anulación: una responde 200 y la otra 412 (o 422
  `projects.charge.already_voided`).
- **CA-2.** Un proyecto y un cobro reales de otro tenant, pedidos desde la ruta propia, responden 403 en las cuatro rutas (charge milestone, charge
  support, void milestone, void charge).
- **CA-3.** `Invoice` y `Payment` tienen tipo propio, o se declaran en la rebanada que los escribe.
- **CA-4.** `ProjectChargeTarget` es interno o está nombrado en el spec.

Prototipo: ninguno
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

(`ninguna` porque nada cambia para quien usa la API: son pruebas y la visibilidad de un tipo.)

Lo que hay hoy en el código:

| CA | Estado verificado |
|---|---|
| CA-1 | `AStaleVersionIs412AndAMissingOneIs428` manda una versión vieja, en secuencia. Ninguna prueba solapa dos anulaciones. |
| CA-2 | `AnotherTenantInTheRouteIs403Never404` usa `Guid.CreateVersion7()` como proyecto y cobro. Con ids inventados, quitar la comprobación de tenant daría 404 y no mostraría que se puede escribir en otra empresa. |
| CA-3 | **Ya resuelto por la 635** (commit `068db0463`). `ProjectChargeDto` declara `ProjectChargeInvoiceDto? Invoice` y `ProjectChargePaymentDto? Payment` (`ProjectBillingDtos.cs`), y `ProjectChargeComposer.ToDto` los llena. En el merge de la 633 eran `object?`. |
| CA-4 | `ProjectChargeTarget` es `public`. Sólo lo nombra `ProjectCharges.cs`: ni Bootstrapper, ni Api, ni Infrastructure, ni las pruebas. |

**CA-2 tiene una lectura que contradice el contrato.** «La ruta propia» puede ser dos cosas, y el código responde distinto en cada una:

| Quien llama es de B; el proyecto es de A | Respuesta hoy |
|---|---|
| Ruta de A, la propia del proyecto: `/tenants/A/projects/{id}/…` | 403 `authorization.denied` |
| Ruta de B, la propia de quien llama: `/tenants/B/projects/{id}/…` | 404 `projects.project.not_found` |

El 404 de la segunda es el contrato: D-13 del spec 631 («Un proyecto de otra empresa pedido por la ruta propia es 404»), y lo fijan
`AProjectOfAnotherTenantIs404InTheOwnRoute`, `AProjectOfAnotherTenantIs404` y `AStoryOutsideTheProjectIs404`. No filtra nada: es la misma respuesta
de un id que no existe. Un 403 ahí sí confirmaría que el id existe en otra empresa, y exigiría buscar sin filtrar por tenant. CA-2 se cumple con la
primera lectura, que es la prueba que la tarjeta pide corregir, y la segunda queda fijada en 404 con datos reales. Dar 403 en la segunda sería un
cambio de contrato: sólo si el owner lo decide.

## Diseño

| Pieza | Capa | Patrón |
|---|---|---|
| Anulaciones simultáneas (CA-1) | `Modules.Projects.IntegrationTests`, `ProjectChargesApiTests` | Fila retenida con `FOR UPDATE` desde otra conexión hasta que los dos `UPDATE` esperan |
| Otro tenant en la ruta ajena (CA-2) | la misma clase | Se corrige `AnotherTenantInTheRouteIs403Never404` con datos reales |
| Otro tenant en su ruta (CA-2) | la misma clase | Prueba nueva, 404 en las cuatro rutas |
| Tipos de factura y pago (CA-3) | ninguna | No aplica: ya existen |
| `ProjectChargeTarget` (CA-4) | `Modules.Projects.Application` | `internal sealed record`, usado por métodos `internal` de una clase pública |

**CA-1, forzar el solape.** `ChangeChargeAsync` compara `charge.Version` con la del `If-Match` y después guarda; el token de concurrencia de
`version` es la segunda defensa. Si las dos peticiones no se solapan, la segunda ya lee la versión 2 y recibe 412 por la comparación: la prueba
quedaría verde sin tocar el token. Por eso la prueba:

1. Marca el anticipo; el cobro queda en la versión 1.
2. Abre una `NpgsqlConnection` y, en una transacción, hace `SELECT id FROM projects.project_charges WHERE id = @id FOR UPDATE`. Las lecturas de las
   peticiones no se bloquean; sus `UPDATE`, sí.
3. Lanza las dos anulaciones, ambas con `If-Match: "1"` y con motivos distintos.
4. Espera, con tope de 30 s, a que `pg_stat_activity` muestre **2** sesiones de la base con `wait_event_type = 'Lock'` y una consulta
   `UPDATE projects.project_charges`. Si las peticiones terminan antes, falla y lo dice.
5. Suelta la fila con `RollbackAsync`. Gana una y la otra afecta 0 filas: `DbUpdateConcurrencyException`, que `ProjectsUnitOfWork` traduce a 412.

La perdedora es siempre 412 `concurrency.conflict`: la versión se compara antes de la regla del agregado, así que con el mismo `If-Match` no puede
salir 422 `already_voided`. CA-1 admite los dos; la prueba afirma el que el código da.

**CA-4.** `ProjectChargeWriter` sigue `public`, porque Bootstrapper lo registra y los handlers públicos lo reciben en el constructor. Sus métodos
`MarkAsync` y `VoidMilestoneAsync` reciben un `ProjectChargeTarget`, así que pasan a `internal`; si no, el compilador da `CS0051`. Los llaman sólo los
handlers del mismo ensamblado. Los demás métodos del escritor no cambian.

Descartado:

- **Sólo `Task.WhenAll`, como `TwoPaymentsAtOnceLeaveOne` (el camino corto).** No garantiza el solape y puede pasar sin ejercitar el token.
- **Un `Barrier` antes de enviar.** Alinea la salida de las peticiones, no su lectura del cobro.
- **Un decorador de `IProjectChargeRepository` con punto de encuentro, como `BuyerSignupRaceTests`.** Sirve, pero reemplaza un servicio del host; la
  fila retenida deja el código real intacto.
- **Afirmar «412 o 422».** Acepta un resultado que el código no da y esconde un cambio de orden.
- **Una prueba aparte para la ruta ajena, dejando la de ids inventados.** Duplicaría la afirmación y dejaría viva la que no protege.
- **Responder 403 en la ruta de quien llama.** Cambia el contrato y revela que el id existe.
- **Dejar `ProjectChargeTarget` público y sólo nombrarlo acá.** CA-4 lo admite, pero nadie fuera del ensamblado lo usa.
- **Quitar `PeriodFrom` y `PeriodTo`.** Salen siempre `null`, pero ya tienen tipo (`DateOnly?`), el contrato de la 633 los declara y CA-3 no los
  nombra. Quitarlos cambia el JSON.

## Código a imitar

| Pieza | Archivo |
|---|---|
| Dos escrituras retenidas hasta que ambas esperan | `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerDataConsentsServiceTests.cs` (`WaitForBlockedInsertsAsync` y la prueba que lo usa) |
| Fila retenida con `FOR UPDATE` | `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerMergeApiTests.cs` (`WaitForWaitersAsync`) |
| Afirmaciones de «una gana, la otra 412» en cobros | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectChargeInvoicePaymentApiTests.cs` (`TwoPaymentsAtOnceLeaveOne`) |
| Otro tenant con datos reales: 403 en la ruta ajena y 404 en la suya | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsReadApiTests.cs` (`AProjectOfAnotherTenantIs404`) |
| 404 en la ruta de quien llama, con el permiso de cobros | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectBillingApiTests.cs` (`AProjectOfAnotherTenantIs404InTheOwnRoute`) |
| Record `internal` recibido por un método `internal` de una clase pública | `src/Modules/Wms/Modules.Wms.Application/Warehousing/Intelligence/IntelligenceAiRunner.cs` (`IntelligenceAiCall`, `RunAsync`) |

## Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: aislamiento de tenant en doble capa, 403 y nunca 404 cuando la ruta es de otra empresa; auditoría en la
  misma transacción, y una prueba que sólo mira el status deja pasar el efecto que importa.
- `CLAUDE.md` § Reglas duras: TDD con evidencia literal; no inventar; la autoridad es el código.
- `CLAUDE.md` § Verificación: el implementador corre sólo pruebas filtradas por nombre, nunca el gate; en Windows, con
  `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `CLAUDE.md` § Gotchas generales: los `.cs` se editan con la herramienta de edición, no con PowerShell.
- `.claude/rules/projects.md`: marcar toma el candado del consecutivo antes de leer; anular un cobro no lo toma y depende de `version`.
- `.claude/rules/pruebas-y-entorno-local.md`: Postgres sólo para lo que toca la base o HTTP (las tres pruebas lo hacen); cada permiso se pide por
  `X-Permissions`; `$env:Seed__Enabled = "false"`.
- `docs/glosario.md`: **Cobro** (`ProjectCharge`) e **Hito** (`ProjectMilestone`).

## Archivos

| Archivo | Acción | Responsabilidad |
|---|---|---|
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectChargesApiTests.cs` | modificar | `TwoVoidsAtOnceLeaveOne` y su espera privada; `AnotherTenantInTheRouteIs403Never404` con datos reales; `AProjectOfAnotherTenantIs404InTheOwnRoute` |
| `src/Modules/Projects/Modules.Projects.Application/ProjectCharges.cs` | modificar | `ProjectChargeTarget`, `ProjectChargeWriter.MarkAsync` y `ProjectChargeWriter.VoidMilestoneAsync` pasan a `internal` |

No se crean archivos. No cambian `ProjectBillingDtos.cs`, el harness, el README ni las migraciones.

## Pasos

Un solo bloque y un commit por paso con cambios. Las pruebas de los pasos 1 a 3 nacen en verde, porque el código ya cumple. Su valor se demuestra
rompiendo a mano lo que protegen, viendo el rojo y deshaciendo el cambio. La rotura **no se commitea**: después de cada una, `git diff -- src` sale
vacío. Se guarda la salida literal del rojo y la del verde.

1. **Dos anulaciones a la vez (CA-1).** Prueba nueva `TwoVoidsAtOnceLeaveOne`, con el mecanismo de `Diseño`. Afirma:
   - los status, ordenados, son 200 y 412, y el 412 trae `concurrency.conflict`;
   - el plan de cobro trae un solo cobro, `Voided`, en la versión 2, con el `voidReason` de la petición que ganó;
   - `CountAuditEntriesAsync(factory, "projects.charge.voided", chargeId)` es 1.

   Rotura: quitar `.IsConcurrencyToken()` de `charge.Property(value => value.Version)` en `ProjectsDbContext.cs`. Rojo esperado: dos 200. Si el host
   falla al arrancar por el modelo cambiado, ese rojo **no** vale: se deshace y se quita el `catch (DbUpdateConcurrencyException)` de
   `ProjectsUnitOfWork.SaveChangesAsync`; el rojo esperado es entonces un 500 en vez del 412, que sólo sale si las dos llegaron al `UPDATE`.
2. **La ruta de otra empresa, con datos reales (CA-2).** Se reescribe `AnotherTenantInTheRouteIs403Never404`, con el mismo nombre y el mismo archivo
   de evidencia. Siembra en `TenantId` con `SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed)` y `CreateProjectAsync`, y `CreateBiller`
   marca el anticipo. Quien llama es `OtherSubjectId`, de `OtherTenantId`, con `projects.billing.manage`. Sobre la ruta de `TenantId`:
   - marcar `DiscoveryDeliveryMilestone`, marcar el soporte, anular `ClosingMilestone` y anular el cobro real con `If-Match: "1"` dan, las cuatro, 403
     `authorization.denied`;
   - nada cambió, leído por el dueño: sigue habiendo un solo cobro, `Confirmed` y en la versión 1.

   Rotura: quitar `executionContext.TenantId.Value != tenantId ||` de `ProjectsAuthorization.EnsureAnyAsync`. Rojo esperado: la primera ruta responde
   201, es decir, otra empresa cobra un hito ajeno. Con los ids inventados de antes, la misma rotura daba sólo un 404.
3. **La ruta de quien llama, con datos reales (CA-2, D-13 del spec 631).** Prueba nueva `AProjectOfAnotherTenantIs404InTheOwnRoute`, con la siembra del
   paso 2 y las mismas cuatro peticiones, ahora sobre la ruta de `OtherTenantId`. Las cuatro dan 404 `projects.project.not_found`, y el cobro del dueño
   sigue igual.

   Rotura: quitar `project.TenantId == tenantId &&` de `ProjectRepository.FindAsync` (`ProjectsRepositories.cs`). Rojo esperado: las rutas dejan de
   responder `projects.project.not_found` (anular el cobro, por ejemplo, da `projects.charge.not_found`).
4. **Tipos de factura y pago (CA-3).** No aplica: los resolvió la 635. Sin cambio ni prueba nueva. Lo fijan pruebas que ya existen y sólo se corren:
   las de `ProjectChargeInvoicePaymentHandlerTests`, que comparan con `new ProjectChargeInvoiceDto("FV-1024", IssuedOn)` y
   `new ProjectChargePaymentDto(PaidOn, "Transferencia")`, y `MarkingAMilestoneReturnsItsCharge`, que afirma que `invoice` y `payment` viajan en `null`
   en un cobro recién marcado.
5. **`ProjectChargeTarget` interno (CA-4).** Es un refactor de visibilidad: no hay comportamiento nuevo que probar. Lo protegen, sin tocarlas, las
   pruebas de `ProjectChargesHandlerTests`, que van en verde antes y después.
   - Primero cambia sólo el record. El build falla con `CS0051` en `MarkAsync` y `VoidMilestoneAsync`: esa salida es el RED.
   - Luego pasan los dos métodos a `internal` y compila `src/Api`, que incluye Bootstrapper: eso prueba que nadie de afuera lo usaba.

Las corridas, en PowerShell, desde el worktree y en primer plano:

```powershell
$env:Seed__Enabled = "false"
dotnet build src/Api/Api.csproj
dotnet test tests/Modules/Projects/Modules.Projects.UnitTests --filter "FullyQualifiedName~ProjectChargesHandlerTests|FullyQualifiedName~ProjectChargeInvoicePaymentHandlerTests"
dotnet test tests/Modules/Projects/Modules.Projects.IntegrationTests -e DOCKER_HOST=npipe://./pipe/kiri --filter "FullyQualifiedName~ProjectChargesApiTests.TwoVoidsAtOnceLeaveOne|FullyQualifiedName~ProjectChargesApiTests.AnotherTenantInTheRouteIs403Never404|FullyQualifiedName~ProjectChargesApiTests.AProjectOfAnotherTenantIs404InTheOwnRoute|FullyQualifiedName~ProjectChargesApiTests.MarkingAMilestoneReturnsItsCharge"
```

Cobertura: CA-1 en el paso 1; CA-2 en 2 y 3; CA-3 en 4; CA-4 en 5.

## Atajos prohibidos

- Sincronizar las anulaciones con un `Task.Delay` fijo, o confiar en que `Task.WhenAll` las solape. El `Task.Delay` corto dentro del sondeo con tope sí
  vale: es el patrón del repo.
- Reintentar la prueba de concurrencia hasta que pase, o subir el tope para taparla.
- Aceptar «412 o 422» en la afirmación.
- Usar ids inventados para el proyecto o el cobro de otra empresa.
- Afirmar sólo el status, sin comprobar que el cobro no cambió ni que hay una sola auditoría.
- Cambiar el 404 de la ruta de quien llama a 403, o buscar el proyecto sin filtrar por tenant.
- Reportar las pruebas de los pasos 1 a 3 como RED y GREEN de una función nueva, o decir que protegen sin haber visto el rojo.
- Commitear una rotura de demostración.
- Volver a `object?`, o «dejarlo y sólo comentar».
- Agregar un `InternalsVisibleTo`, o volver `internal` a `ProjectChargeWriter`, para que compile el paso 5.
- Evidencia tomada a mano.
- Datos reales en una captura o un `.json`: sólo datos de seed.

## Lo que queda al criterio del implementador

- El nombre y la forma de la espera privada del paso 1, y si cuenta con `pg_stat_activity` o con `pg_blocking_pids`, mientras exija los dos `UPDATE`
  esperando.
- Los textos de los dos motivos, siempre distintos entre sí.
- Extraer un ayudante privado con las cuatro peticiones de los pasos 2 y 3, parametrizado por el tenant de la ruta, y otro para la siembra que comparten.
- El orden de los commits, y si los pasos 2 y 3 van en uno solo.
