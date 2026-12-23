# Proyectos: factura a mano y pago de un cobro

Tarjeta 635 (Trello, `[backend]`): <https://trello.com/c/sLAKhgi9>. Rebanada 3 de 21. Rama `feature/projects-invoice-payment-635`, desde
`develop` `6af9898e1`, que ya trae la 633. Habilita la tarjeta frontend 636: <https://trello.com/c/q6QTFdeW>.

Risk: medio. Escribe el estado del dinero de un cobro. Lo mitigan el token de concurrencia del cobro, las reglas en el agregado y las pruebas
de los pasos 1 y 7 a 10. La migración sólo agrega columnas que admiten nulo.

## 1. Qué y por qué

Copia literal de la tarjeta:

> **Qué y por qué.** Registrar el número de la factura hecha por fuera y marcar el cobro como pagado. Con esto un proyecto por hitos se cobra de
> principio a fin. Rebanada 3 de 21.
>
> **Contrato aprobado por el owner (2026-12-22):** bajo `/api/v1/tenants/{tenantId}/projects/{id}/charges/{chargeId}`, todo propuesto, con
> `projects.billing.manage` e `If-Match` sobre la versión del cobro.
> - `PUT …/invoice` {`number`, `issuedOn`} y `DELETE …/invoice` {`reason`}.
> - `PUT …/payment` {`paidOn`, `note`} y `DELETE …/payment`.
> - Errores: 422 `projects.charge.not_confirmed`, `projects.charge.paid`, `projects.charge.invoice_electronic` y
>   `projects.charge.not_invoiced`; 422 `validation.failed` en `number`, `reason` o `paidOn` (fecha futura); 412 `concurrency.conflict` y 428.
> - Lo que no cambia: las facturas de pedidos.
>
> **Fuera de esta rebanada:** la factura electrónica desde QEP (19 a 21) y la prefactura (12).
>
> **Decisiones pendientes del owner:** ninguna.

Criterios de aceptación, numerados para citarlos en la sección 6:

- **CA-1.** El pago sólo se marca con el cobro facturado, también el del anticipo.
- **CA-2.** Quitar la factura escrita a mano pide motivo y deja el cobro otra vez como cobrable.
- **CA-3.** No se quita la factura de un cobro pagado: primero se quita el pago.
- **CA-4.** `totals` refleja lo pagado y lo pendiente.
- **CA-5.** Las cuatro acciones quedan en la auditoría.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa 15 (Cobros)
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: API

## 2. Diseño

### Precisiones del contrato

**Desviaciones del contrato aprobado: ninguna.** Rutas, permiso, cuerpos y códigos son los de la tarjeta. No hay atajos ni permisos nuevos. Lo
que sigue es lo que el contrato no fija; el owner lo ve en Code Review.

- **D-1. «Cobrable» es `Confirmed`.** El ciclo queda `Confirmed` → `Invoiced` → `Paid`, y hacia atrás de a un paso. Los estados ya existen en
  `ProjectChargeStatus`; no se agrega ninguno.
- **D-2. De dónde salió la factura se guarda en `invoice_source`,** con el enum nuevo `ProjectInvoiceSource` (`Manual`, `Electronic`). Es el
  patrón de `TimeEntrySource`. Esta rebanada sólo escribe `Manual`; `Electronic` se declara para poder responder
  `projects.charge.invoice_electronic`, como la 633 declaró `Invoiced` y `Paid` antes de que alguien los escribiera. No viaja en el DTO: la
  pantalla decide con `allowedActions`.
- **D-3. `invoice` es {`number`, `issuedOn`} y `payment` es {`paidOn`, `note`},** los mismos nombres del cuerpo que los escribe. `null` sigue
  significando «no aplica todavía».
- **D-4. `PUT …/invoice` sobre una factura escrita a mano la reemplaza,** para corregir un número mal digitado sin motivo. El contrato no trae un
  código para «ya facturado». `Draft` y `Voided` dan `not_confirmed`; `Paid`, `paid`; una electrónica sin pagar, `invoice_electronic`.
- **D-5. `PUT …/payment` sobre un cobro pagado corrige la fecha o la nota,** por lo mismo. `Draft`, `Confirmed` y `Voided` dan `not_invoiced`.
  Una factura electrónica también se paga por aquí: el pago no la toca.
- **D-6. Un `PUT` con los mismos valores responde 200 sin subir la versión ni auditar.** Es la regla de `UpdateTimeEntryHandler`.
- **D-7. `DELETE …/invoice` mira primero el pago.** `Paid` da `paid` (CA-3), también si es electrónica; una electrónica sin pagar,
  `invoice_electronic`; `Draft`, `Confirmed` y `Voided`, `not_invoiced`.
- **D-8. `DELETE …/payment` sobre un cobro facturado y sin pago responde 200 sin cambios,** sin versión nueva ni auditoría: ya está como se pidió.
  El contrato no trae un código «sin pago» y no se inventa. `Draft`, `Confirmed` y `Voided` dan `not_invoiced`.
- **D-9. El motivo de quitar la factura se guarda en el cobro,** en `invoice_removed_reason` e `invoice_removed_at`. La auditoría sólo lleva
  nombres de campos, así que sin columna el motivo se perdería. Queda el de la última vez. No viaja en el DTO, porque el contrato no trae ese
  campo. El número quitado no se conserva.
- **D-10. Las cuatro rutas responden 200 con el cobro,** también los `DELETE`. Es D-13 de la 633: la pantalla repinta sin otro viaje.
- **D-11. `issuedOn` es obligatoria y su falta es 422 `validation.failed` en `issuedOn`.** Una fecha de factura futura no se rechaza: el contrato
  sólo lo pide en `paidOn`. Tampoco se comparan las dos fechas, porque un anticipo puede haberse recibido antes de facturarlo.
- **D-12. «Fecha futura» es posterior a hoy en la zona de la empresa** (`ITenantClock`). Responde `validation.failed` con `errors.paidOn`, no un
  código propio como `projects.time_entry.future_date`. El estado se mira antes que la fecha.
- **D-13. Topes:** `number`, 40 caracteres, como `Order.InvoiceNumberMaxLength`; `note`, 500, como `TimeEntry.NoteMaxLength`, opcional; `reason`,
  500 (`ProjectCharge.ReasonMaxLength`). Se miden recortados. Una nota en blanco se guarda como `null`.
- **D-14. Dos cobros pueden llevar el mismo número de factura.** Una factura hecha por fuera puede cubrir varios cobros, y el contrato no trae un
  error de repetida.
- **D-15. `totals` no cambia de regla.** `paid` suma la base de los `Paid`; `charged`, la de `Confirmed`, `Invoiced` y `Paid`; `pending`, lo que nadie
  ha tocado. Facturar no mueve ningún total; pagar mueve sólo `paid`. No se agrega un total «facturado sin pagar», que el contrato no trae.
- **D-16. `allowedActions` del cobro suma seis nombres,** para que corregir no se confunda con marcar:

  | Estado | Acciones, en este orden |
  | --- | --- |
  | `Confirmed` | `Void`, `Invoice` |
  | `Invoiced`, a mano | `EditInvoice`, `RemoveInvoice`, `MarkPaid` |
  | `Invoiced`, electrónica | `MarkPaid` |
  | `Paid` | `EditPayment`, `RemovePayment` |
  | `Voided` | sin cambio: `Charge` si es el más reciente |
  | `Draft` | vacío, como hoy |

- **D-17. Se factura y se paga con el proyecto pausado,** como D-15 de la 633. Tampoco sube la versión del proyecto.
- **D-18. Quién facturó o registró el pago queda en la auditoría,** no en columnas. Así `ProjectsUserReferenceProbe` no cambia.
- **D-19. `DELETE …/invoice` lleva cuerpo, y es el primero del repo.** Las minimal APIs no infieren el cuerpo de un `DELETE`: el parámetro lleva
  `[FromBody]` explícito, o el host falla al armar la ruta.

### Términos (copiados de la tarjeta)

- **Cobro** (`ProjectCharge`): lo que se le cobra al cliente de un **Proyecto** en un momento dado, antes y después de facturarlo.
  _Evitar:_ cuenta de cobro.

Ya está en `docs/glosario.md`, junto a **Anticipo**. La rama no toca el glosario.

### Piezas

| Pieza | Capa | Nombre y patrón |
| --- | --- | --- |
| Reglas de factura y pago | `Modules.Projects.Domain` | `ProjectCharge`: `SetInvoice`, `RemoveInvoice`, `SetPayment` y `RemovePayment`; enum `ProjectInvoiceSource` |
| Códigos de error | `Modules.Projects.Domain` | `ProjectsErrorCodes`: `not_confirmed`, `not_invoiced` e `invoice_electronic`; `paid` ya existe |
| Casos de uso | `Modules.Projects.Application` | `SetProjectChargeInvoice`, `RemoveProjectChargeInvoice`, `SetProjectChargePayment` y `RemoveProjectChargePayment` (`Command` y `Handler` de cada uno) |
| Validadores | `Modules.Projects.Application` | `SetProjectChargeInvoiceValidator`, `RemoveProjectChargeInvoiceValidator` y `SetProjectChargePaymentValidator` |
| Escritura | `Modules.Projects.Application` | `ProjectChargeWriter`: buscar, 404, 412, cambiar, auditar y guardar pasa a un método privado que también usa `VoidChargeAsync` |
| Cobro como lo dibuja la pantalla | `Modules.Projects.Application` | `ProjectChargeComposer`, `ProjectChargeAction`, `ProjectChargeInvoiceDto` y `ProjectChargePaymentDto` |
| Persistencia | `Modules.Projects.Infrastructure` | columnas en `ConfigureCharge` y migración `AddProjectChargeInvoiceAndPayment` |
| Rutas | `Modules.Projects.Api` | dos `MapPut` y dos `MapDelete` en `ProjectsEndpoints` |
| Registro | `Bootstrapper/Registration` | cuatro handlers en `ProjectsRegistration` |

`IProjectChargeRepository` no cambia: `FindAsync` ya busca por empresa, proyecto e id, con seguimiento. `ProjectsUnitOfWork` tampoco: no hay
índices nuevos y ya traduce el choque de versión a 412.

### Columnas

Migración `AddProjectChargeInvoiceAndPayment` sobre `projects.project_charges`. Su `Up` sólo agrega siete columnas que admiten nulo, sin valor por
defecto, sin SQL y sin índices:

| Columna | Tipo |
| --- | --- |
| `invoice_number` | `varchar(40)` |
| `invoice_issued_on` | `date` |
| `invoice_source` | `varchar(16)`, por nombre y sin CHECK, como los demás enums del módulo |
| `invoice_removed_reason` | `varchar(500)` |
| `invoice_removed_at` | `timestamptz` |
| `paid_on` | `date` |
| `payment_note` | `varchar(500)` |

**Rollout.** Es aditiva. Un pod viejo no conoce las columnas, pero sí los estados `Invoiced` y `Paid`: lista el cobro con `invoice` y `payment` en
`null`, y no deja anularlo. El purgador borra por fila, así que no cambia. El backend se despliega antes que el frontend.

### Orden de cada escritura

1. El endpoint exige `If-Match` (428) antes del handler, con el `ChargeIfMatchRequired` de la 633.
2. `ProjectsAuthorization.EnsureAsync` con `BillingManage`: 403 `authorization.denied`, después 403 `tenancy.module_not_enabled`.
3. Validador del cuerpo: 422 `validation.failed`. `DELETE …/payment` no tiene cuerpo.
4. Proyecto, 404 `projects.project.not_found`; cobro, 404 `projects.charge.not_found`; versión distinta, 412 `concurrency.conflict`.
5. El agregado: primero el estado (D-4, D-5, D-7, D-8) y después la fecha futura (D-12). Falla antes de tocar nada.
6. Si cambió algo, auditoría y guardado en el mismo `SaveChanges`. La versión sube en uno.
7. Se devuelve el cobro armado por `ProjectChargeComposer.ComposeOneAsync`.

No se toma el candado del consecutivo: aquí no nace ningún cobro. Dos escrituras a la vez las separa el token de concurrencia de `version`, y la
segunda es 412. Quitar la factura limpia sus tres columnas y vuelve a `Confirmed`; quitar el pago limpia las dos suyas y vuelve a `Invoiced`.

### Auditoría

Por `IProjectsAuditPublisher`, recurso `charge` con el id del cobro. Lleva nombres de campos; nunca el número, las fechas, la nota ni el motivo:

| Acción | Cuándo |
| --- | --- |
| `projects.charge.invoice_set` | Escribir o corregir la factura |
| `projects.charge.invoice_removed` | Quitar la factura |
| `projects.charge.payment_set` | Marcar o corregir el pago |
| `projects.charge.payment_removed` | Quitar el pago |

No se llaman `projects.charge.invoiced` ni `projects.charge.paid` porque esos textos ya son códigos de error.

### Alternativas descartadas

- **Camino corto: distinguir la electrónica preguntándole a Facturación, o por la forma del número.** Lo primero ata Projects a otro módulo antes
  de la rebanada 19; lo segundo adivina.
- **Camino corto: no guardar el motivo, porque la auditoría ya registra la acción.** La auditoría no lleva valores: se pediría un dato para
  botarlo.
- **Camino corto: cuatro handlers que repiten buscar, 412, auditar y guardar.** Es código duplicado; `ProjectChargeWriter` ya es ese sitio.
- **Pasar el motivo por la query de `DELETE`.** Contradice el contrato y deja texto libre en los logs.
- **Una tabla de facturas y pagos.** El contrato trae una factura y un pago por cobro, y las tablas de la factura legal son de Facturación.
- **Una tabla con el historial de facturas quitadas.** Nadie la lee en ninguna rebanada aprobada.
- **Validar la fecha futura en FluentValidation.** «Hoy» depende de la zona de la empresa y pide I/O; el repo la deja en el dominio.
- **Un evento de outbox.** Nadie lo consume en esta rebanada.

## 3. Código a imitar

| Pieza nueva | Archivo que ya hace lo mismo |
| --- | --- |
| Transiciones del cobro | `src/Modules/Projects/Modules.Projects.Domain/ProjectCharge.cs` (`Void`) y `src/Modules/Loans/Modules.Loans.Domain/LoanInstallment.cs` (`RemovePayment`, `ValidatePayment`) |
| `ProjectInvoiceSource` | `src/Modules/Projects/Modules.Projects.Domain/TimeEntry.cs` (`TimeEntrySource`) |
| Editar sin cambios y fecha futura | `src/Modules/Projects/Modules.Projects.Domain/TimeEntry.cs` (`Edit`, `EnsureNotFuture`); el `validation.failed` con campo, `RequireMinutes` |
| Comandos y handlers | `src/Modules/Projects/Modules.Projects.Application/ProjectCharges.cs` (`VoidProjectChargeHandler`) |
| «Hoy» de la empresa en un handler | `src/Modules/Projects/Modules.Projects.Application/ProjectTimeEntries.cs` (`LogTimeEntryHandler`) |
| Regla del motivo compartida | `src/Modules/Projects/Modules.Projects.Application/ProjectWriteRules.cs` (`ProjectName`) |
| Validadores de fecha y nota | `src/Modules/Projects/Modules.Projects.Application/ProjectTimeEntries.cs` (`TimeEntryWriteValidator`) |
| Escritura con versión | `src/Modules/Projects/Modules.Projects.Application/ProjectCharges.cs` (`ProjectChargeWriter.VoidChargeAsync`) |
| Acciones y DTO | `src/Modules/Projects/Modules.Projects.Application/ProjectChargeComposer.cs` y `ProjectBillingDtos.cs` |
| Rutas | `src/Modules/Projects/Modules.Projects.Api/ProjectsEndpoints.cs` (`VoidChargeAsync`) y `src/Modules/Loans/Modules.Loans.Api/LoansEndpoints.cs` (`RemoveInstallmentPaymentAsync`) |
| Prueba de la migración | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsMigrationTests.cs` (`TheRunningLongNoticeUpOnlyAddsOneNullableColumn`) |
| Pruebas HTTP con evidencia | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectChargesApiTests.cs` |
| Reloj movible en integración | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectTimeEntriesApiTests.cs` (`OpenWithClockAsync`) |

## 4. Reglas del repo que aplican

De `CLAUDE.md`:

- **El `Up` de una migración nunca borra datos.** Se revisa y se le informa al owner antes del merge, aunque no borre.
- **Aislamiento de tenant, doble capa.** 403, nunca 404. El handler revalida empresa y permiso antes del repositorio, y todo método de
  repositorio recibe `tenantId`.
- **Un permiso nuevo necesita dos mitades.** Aquí no hay permiso nuevo: `projects.billing.manage` ya está en `ProjectsPermissions` y su política
  en `AddProjectsModulePolicies`.
- **Texto libre lleva validador de FluentValidation aunque el dominio valide.** Aplica a `number`, `note` y `reason`.
- **Ningún status se arma a mano en un handler:** el mapeo es central en `src/Api/ApiExceptionHandler.cs`, que no cambia.
- **Auditoría en la misma transacción.** Una prueba que sólo mira el status deja pasar el efecto que importa.
- **Backend for frontend:** el motivo de cada decisión discutible va en el DTO. Los enums viajan por nombre.
- **TDD con evidencia literal** de RED y GREEN. El implementador no corre el gate.
- **Textos al usuario en español colombiano, tuteando.** Los mensajes de excepción van en inglés. Los `.cs` se editan con la herramienta de
  edición, nunca con `Set-Content`.

De `.claude/rules/` y de las pruebas:

- `.claude/rules/projects.md`: el dinero sale sólo de lo congelado y el tablero no lo muestra. El candado del consecutivo es de crear cobros; estas
  rutas no crean ninguno.
- `.claude/rules/build-y-despliegue.md`: migración expand/contract, generada con
  `dotnet ef migrations add AddProjectChargeInvoiceAndPayment --project src/Modules/Projects/Modules.Projects.Infrastructure --context ProjectsDbContext -o Persistence/Migrations`.
- `.claude/rules/pruebas-y-entorno-local.md`: los permisos de Proyectos se piden por `X-Permissions`. En Windows, una corrida a mano lleva
  `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `.claude/rules/sql-entre-modulos.md` e `invoicing.md`: no se agrega SQL entre módulos ni se toca Facturación.
- `tests/ArchitectureTests`: `ValidationErrorKeys.snapshot.txt` suma cinco claves y es el único archivo que cambia ahí; se nombra en el comentario
  de cierre. `CompositionRootTests` exige el handler registrado en el mismo commit que su comando. `ProjectsLayerTests`,
  `PermissionPolicyCoverageTests` e `IfMatchConsolidationTests` siguen en verde sin cambios.
- Evidencia (`docs/evidencia.md` del plugin `qcode-dev-ai` 0.36.0): `.json` en `TestResults/evidencia/`, escritos por las pruebas con
  `tests/Shared/ApiEvidence.cs`, sólo con datos de seed.

## 5. Archivos

Crear:

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Projects/Modules.Projects.Application/ProjectChargeInvoicePayment.cs` | Los cuatro comandos, sus cuerpos, handlers y validadores |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/Migrations/<fecha>_AddProjectChargeInvoiceAndPayment.cs` y su `.Designer.cs` | Las siete columnas |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectChargeInvoicePaymentTests.cs` | Reglas del agregado |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectChargeInvoicePaymentHandlerTests.cs` | Los cuatro casos de uso |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectChargeInvoicePaymentValidatorTests.cs` | Los tres validadores |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectChargeInvoicePaymentApiTests.cs` | Pruebas HTTP con evidencia |

Modificar:

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Projects/Modules.Projects.Domain/ProjectCharge.cs` | Campos, enum de origen y las cuatro transiciones; comentarios al día |
| `src/Modules/Projects/Modules.Projects.Domain/ProjectsErrorCodes.cs` | Tres códigos nuevos |
| `src/Modules/Projects/Modules.Projects.Application/ProjectCharges.cs` | Método común de `ProjectChargeWriter` y regla del motivo compartida |
| `src/Modules/Projects/Modules.Projects.Application/ProjectChargeComposer.cs` | Seis acciones nuevas; llena `invoice` y `payment` |
| `src/Modules/Projects/Modules.Projects.Application/ProjectBillingDtos.cs` | `ProjectChargeInvoiceDto` y `ProjectChargePaymentDto` en lugar de `object?`, con el porqué |
| `src/Modules/Projects/Modules.Projects.Application/ProjectsAuditActions.cs` | Cuatro acciones |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsDbContext.cs` | Mapeo de las siete columnas |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/Migrations/ProjectsDbContextModelSnapshot.cs` | Lo regenera la migración |
| `src/Modules/Projects/Modules.Projects.Api/ProjectsEndpoints.cs` | Las cuatro rutas con sus respuestas declaradas |
| `src/Bootstrapper/Registration/ProjectsRegistration.cs` | Los cuatro handlers |
| `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` | Claves `reason`, `issuedOn`, `number`, `note` y `paidOn` |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectBillingHandlerTests.cs` | Acciones y totales con cobros facturados y pagados |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectChargesHandlerTests.cs` | Un `Confirmed` ahora da `Void` e `Invoice` |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectChargesApiTests.cs` | La misma aserción; facturado y pagado se logran por las rutas y no por SQL |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectChargePersistenceTests.cs` | Las columnas nuevas van y vuelven de Postgres |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsMigrationTests.cs` | El `Up` sólo agrega columnas que admiten nulo |
| `README.md` | Subsección «Factura a mano y pago (tarjeta 635)» y lo que la 633 daba por pendiente |
| `.claude/rules/projects.md` | Regla: el origen de la factura decide qué se puede tocar a mano, y el `DELETE` con cuerpo lleva `[FromBody]` |

`docs/estado.md`, su registro y `docs/glosario.md` no se tocan en la rama. `ProjectsTenantDataPurger`, `ProjectsUserReferenceProbe` y
`ProjectsUnitOfWork` no cambian.

## 6. Pasos

Cada paso escribe primero la prueba, la ve fallar y después hace el cambio. Un commit por paso. Las corridas van filtradas por nombre, en
primer plano, y el implementador no corre el gate. Si el RED es de compilación, la evidencia es la salida del build.

Los montos son los literales de la siembra `Fixed` de la 633: Anticipo 4000000, Entrega de Descubrimiento 5000000, Cierre 1000000, App móvil
2000000 y Soporte 500000; `agreed` 12500000. La factura de ejemplo es `FV-1024`, del 2026-12-20, y el pago, del 2026-12-21. El reloj de las pruebas
que miran «hoy» es fijo.

### Bloque A: el cobro y sus columnas

1. **Las reglas del cobro (CA-1, CA-2 y CA-3).** Pruebas en `ProjectChargeInvoicePaymentTests`:
   - `AConfirmedChargeIsInvoicedByHand`: queda `Invoiced`, número recortado, fecha, origen `Manual` y versión 2.
   - `CorrectingTheInvoiceReplacesItAndTheSameOneChangesNothing`: otro número sube la versión; los mismos valores, no.
   - `RemovingTheInvoiceKeepsTheReasonAndIsChargeableAgain`: `Confirmed`, sin número, fecha ni origen, con el motivo recortado y su fecha.
     Después se puede anular.
   - `OnlyAnInvoicedChargeIsPaid`: `Confirmed` y `Voided` dan `projects.charge.not_invoiced`; `Invoiced` pasa a `Paid` con fecha y nota.
   - `CorrectingThePaymentReplacesItAndTheSameOneChangesNothing`: lo mismo que la factura, y una nota en blanco queda `null`.
   - `APaymentAfterTodayFailsInPaidOn`: `validation.failed` con el campo, y no toca nada; el día de hoy pasa.
   - `APaidChargeKeepsItsInvoice`: escribirla o quitarla da `projects.charge.paid`. Quitado el pago, vuelve a `Invoiced` con la misma factura y
     ya se puede quitar.
   - `RemovingAPaymentThatIsNotThereChangesNothing`: en `Invoiced`, misma versión; en `Confirmed` y `Voided`, `projects.charge.not_invoiced`.
   - `AVoidedChargeIsNotInvoiced`: `projects.charge.not_confirmed`. Quitarle la factura a uno `Confirmed` o `Voided` da
     `projects.charge.not_invoiced`.

   Cambio: `ProjectCharge.cs` y `ProjectsErrorCodes.cs`. La factura electrónica se prueba en el paso 9, porque nada la escribe todavía.
2. **Las columnas.** Pruebas:
   - `ProjectsMigrationTests.TheChargeInvoiceAndPaymentUpOnlyAddsNullableColumns`: las siete operaciones son `AddColumnOperation` que admiten
     nulo sobre `project_charges`; ninguna borra, altera ni corre SQL.
   - `ProjectChargePersistenceTests.TheInvoiceAndThePaymentSurviveTheRoundTrip`: guarda un cobro facturado y pagado, lo lee en otro scope con los
     mismos valores, y al quitar el pago y la factura las columnas quedan en nulo, con el motivo guardado.

   Cambio: `ConfigureCharge` y la migración.

### Bloque B: los casos de uso (sin contenedores)

Los comandos se registran en `ProjectsRegistration` en el mismo commit que los crea.

3. **Los validadores.** Pruebas en `ProjectChargeInvoicePaymentValidatorTests`:
   - `TheInvoiceNeedsANumberOfUpTo40CharactersAndADate`: vacío, espacios y 41 fallan en `Number`; 40 pasa; sin fecha falla en `IssuedOn`.
   - `RemovingTheInvoiceNeedsAReasonOfUpTo500Characters`: vacío, espacios y 501 fallan en `Reason`; 500 pasa.
   - `ThePaymentNeedsADateAndItsNoteIsOptional`: sin fecha falla en `PaidOn`; sin nota pasa; 501 falla en `Note`.
   - `ValidationErrorKeyTests.EveryValidatorRuleKeepsItsHttpKey`: roja al nacer los validadores; el snapshot suma sólo sus cinco líneas.

   Cambio: los cuerpos, los tres validadores y la regla del motivo compartida. `VoidProjectChargeValidatorTests` sigue en verde sin tocarla.
4. **Factura (CA-2, CA-3 y CA-5).** Pruebas en `ProjectChargeInvoicePaymentHandlerTests`:
   - `InvoicingAChargeShowsItsInvoiceAndIsAudited`: `Invoiced`, `Invoice` con número y fecha, y una entrada `projects.charge.invoice_set` sobre el
     id del cobro, sólo con nombres de campos.
   - `TheSameInvoiceAgainIsNotAudited`: 200 con la misma versión y sin entrada nueva.
   - `RemovingTheInvoiceLeavesTheChargeConfirmedAndIsAudited`: `Confirmed`, `Invoice` nulo y `projects.charge.invoice_removed`.
   - `TheInvoiceOfAPaidChargeIsNotRemoved`: `projects.charge.paid`, sin auditoría.

   Cambio: los dos comandos de factura, el método común de `ProjectChargeWriter`, las acciones de auditoría, los DTO y el compositor.
5. **Pago (CA-1 y CA-5).** Pruebas en el mismo archivo:
   - `ThePaymentOfTheAdvanceNeedsItsInvoice`: el Anticipo `Confirmed` da `projects.charge.not_invoiced`; facturado, pasa a `Paid` y deja
     `projects.charge.payment_set`.
   - `TodayIsTheOneOfTheTenant`: a las 03:00 UTC del 23, en Bogotá es 22: el 23 falla en `PaidOn` y el 22 pasa.
   - `RemovingThePaymentLeavesTheChargeInvoicedAndIsAudited`: `Invoiced`, `Payment` nulo y `projects.charge.payment_removed`; quitarlo otra vez no
     audita.
   - `AStaleVersionIsAConflictInTheFourCommands`: `concurrency.conflict`, y nada cambia.
   - `AChargeOfAnotherProjectIsNotFoundInTheFourCommands`: `projects.charge.not_found`.
   - `WithoutBillingManageOrInAnotherTenantNothingChanges`: `authorization.denied` en los cuatro.
   - `APausedProjectCanBeInvoicedAndPaid`.

   Cambio: los dos comandos de pago.
6. **Totales y acciones (CA-4).** Pruebas en `ProjectBillingHandlerTests`:
   - `APaidChargeCountsAsPaidAndKeepsPending`: Anticipo pagado y Entrega facturada dan `Charged` 9000000, `Paid` 4000000, `Pending` 3500000 y
     `Agreed` 12500000; al quitar el pago, `Paid` vuelve a 0 y lo demás no cambia. Pasa sin tocar el cálculo, que es de la 633: fija la regla D-15
     con las transiciones reales, y eso se dice en la evidencia del RED.
   - `TheAllowedActionsFollowEachState`: suma los casos de D-16 y corrige `Confirmed`. El caso electrónico va en el paso 9.

   Cambio: `ProjectChargeAction` y `ActionsOf`. En `ProjectChargesHandlerTests` y `ProjectChargesApiTests` sólo cambia la aserción de `Void`.

### Bloque C: las rutas (integración filtrada por nombre)

Pruebas en `ProjectChargeInvoicePaymentApiTests`, sobre un proyecto creado con `POST /from-quotation` y con **sólo** `projects.billing.manage`.

7. **Facturar y pagar por HTTP (CA-1, CA-4 y CA-5).**
   - `AChargeIsInvoicedAndPaid`: marca el Anticipo. `PUT …/payment` da 422 `not_invoiced`; `PUT …/invoice`, 200 con `invoice` y versión 2;
     `PUT …/payment`, 200 con `payment` y versión 3. `GET …/billing` da `charged` y `paid` en 4000000 y `pending` en 8500000. Hay una fila de
     auditoría por acción y la versión del tablero no cambia. Deja `projects_charge_payment_not_invoiced.json`,
     `projects_charge_invoice_set.json`, `projects_charge_payment_set.json` y `projects_billing_with_paid_charge.json`.
   - `InvalidInvoiceAndPaymentBodiesAre422InTheirField`: número vacío, 422 con `errors.number`; sin fecha, `errors.issuedOn`; pago con fecha de
     mañana según el reloj de Bogotá, `validation.failed` con `errors.paidOn`. Deja `projects_charge_invoice_number_required.json` y
     `projects_charge_payment_future_date.json`.

   Cambio: las dos rutas `PUT`.
8. **Quitar por HTTP (CA-2, CA-3, CA-4 y CA-5).**
   - `TheInvoiceOfAPaidChargeIsRemovedAfterItsPayment`: con el cobro pagado, `DELETE …/invoice` da 422 `paid`; `DELETE …/payment`, 200 e
     `Invoiced`, y `paid` vuelve a 0; `DELETE …/invoice` con motivo, 200 y `Confirmed`, con `Void` e `Invoice` en `allowedActions`. Hay una fila de
     auditoría por acción. Deja `projects_charge_invoice_remove_paid.json`, `projects_charge_payment_removed.json` y
     `projects_charge_invoice_removed.json`.
   - `RemovingTheInvoiceWithoutAReasonIs422`: `errors.reason`, y el cobro sigue `Invoiced`. Deja
     `projects_charge_invoice_remove_reason_required.json`.

   Cambio: las dos rutas `DELETE`, la de la factura con `[FromBody]`.
9. **Lo que no se deja tocar.**
   - `AVoidedChargeIsNotInvoiced`: 422 `not_confirmed`. Deja `projects_charge_invoice_not_confirmed.json`.
   - `AnElectronicInvoiceIsNotTouchedByHand`: con `invoice_source` puesto en `Electronic` por SQL, porque nada lo escribe todavía. `PUT` y
     `DELETE …/invoice` dan 422 `invoice_electronic`, sus acciones son sólo `MarkPaid`, y el pago pasa. Deja
     `projects_charge_invoice_electronic.json`.
   - `ProjectChargesApiTests.AnInvoicedPaidOrVoidedChargeCannotBeVoided`: llega a `Invoiced` y `Paid` por las rutas nuevas, con la versión al día.
     Conserva sus tres archivos de evidencia.

   Cambio: ninguno previsto. Si una falla, se corrige en el agregado.
10. **Accesos y concurrencia, en las cuatro rutas.**
    - `WithoutBillingManageTheInvoiceAndPaymentRoutesAre403`: con `projects.read`, `projects.manage` y `projects.work`.
    - `AnotherTenantInTheRouteIs403Never404`: `authorization.denied`. Deja `projects_charge_invoice_other_tenant_forbidden.json`.
    - `AStaleVersionIs412AndAMissingOneIs428`: el cobro no cambia. Deja `projects_charge_invoice_stale_version.json` y
      `projects_charge_invoice_missing_if_match.json`.
    - `TwoPaymentsAtOnceLeaveOne`: dos pagos con fechas distintas y la misma versión, con `Task.WhenAll`, dan un 200 y un 412, con una sola fila de
      auditoría.
    - `AnUnknownChargeIs404`: también con el cobro de otro proyecto de la misma empresa. Deja `projects_charge_invoice_charge_not_found.json`.

    Cambio: ninguno previsto; las rutas nacen con su política y su `If-Match` en los pasos 7 y 8.
11. **Documentación.** `README.md` y `.claude/rules/projects.md`. Sin prueba: no cambia comportamiento.

Al final de cada bloque se corren una vez las clases tocadas, y al final del C también `CompositionRootTests`, `ProjectsLayerTests` y
`ValidationErrorKeyTests`.

Archivos de evidencia esperados, todos en `TestResults/evidencia` y según el contrato de `docs/evidencia.md` del plugin:

- De `AChargeIsInvoicedAndPaid`: `projects_charge_payment_not_invoiced.json`, `projects_charge_invoice_set.json`,
  `projects_charge_payment_set.json` y `projects_billing_with_paid_charge.json`.
- De `InvalidInvoiceAndPaymentBodiesAre422InTheirField`: `projects_charge_invoice_number_required.json` y
  `projects_charge_payment_future_date.json`.
- De `TheInvoiceOfAPaidChargeIsRemovedAfterItsPayment`: `projects_charge_invoice_remove_paid.json`, `projects_charge_payment_removed.json` y
  `projects_charge_invoice_removed.json`.
- De `RemovingTheInvoiceWithoutAReasonIs422`: `projects_charge_invoice_remove_reason_required.json`.
- De `AVoidedChargeIsNotInvoiced`: `projects_charge_invoice_not_confirmed.json`.
- De `AnElectronicInvoiceIsNotTouchedByHand`: `projects_charge_invoice_electronic.json`.
- De `AnotherTenantInTheRouteIs403Never404`: `projects_charge_invoice_other_tenant_forbidden.json`.
- De `AStaleVersionIs412AndAMissingOneIs428`: `projects_charge_invoice_stale_version.json` y `projects_charge_invoice_missing_if_match.json`.
- De `AnUnknownChargeIs404`: `projects_charge_invoice_charge_not_found.json`.

Cobertura: CA-1 en los pasos 1, 5 y 7; CA-2 en 1, 4 y 8; CA-3 en 1, 4 y 8; CA-4 en 6, 7 y 8; CA-5 en 4, 5, 7 y 8.

## 7. Atajos prohibidos

- Poner las reglas de estado en el handler, el endpoint o el repositorio, y no en `ProjectCharge`.
- Copiar en cada handler buscar, 412, auditar y guardar, o copiar la regla del motivo en otro validador.
- Comparar la fecha del pago con `DateTime.UtcNow` o con la fecha de la máquina.
- Pedir el motivo y no guardarlo, o escribir en la auditoría el motivo, el número o la nota.
- Quitar el pago por debajo al quitar la factura de un cobro pagado.
- Omitir `invoice_electronic` porque «nadie la escribe todavía», o deducirla de la forma del número.
- Referenciar Facturación o Pedidos, o tocar las facturas de pedidos.
- Inventar un código para «ya facturado» o «sin pago», o agregar campos, rutas, permisos o totales fuera del contrato.
- Auditar por `IAuditRecorder`, en otra transacción o después del commit.
- Subir la versión del proyecto, o mostrar cobros en el tablero.
- Un `DROP`, `DELETE`, `UPDATE` o columna obligatoria en el `Up`.
- Editar el snapshot de claves más allá de las cinco líneas nuevas, o relajar una prueba de la 633 más allá de lo que dicen los pasos 6 y 9.
- Esperados calculados con el código bajo prueba: van los literales de la sección 6.
- Evidencia tomada a mano.
- Datos reales en un .json: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- Los nombres de los métodos privados y la firma del método común de `ProjectChargeWriter`.
- Cómo avisa el agregado que nada cambió: un `bool` o la lista de campos.
- Si los cuatro comandos viven en un archivo o en dos, mientras queden en Application.
- Los nombres de campos que lleva cada entrada de auditoría, sin valores.
- La redacción exacta de los mensajes, los comentarios XML, el README y la regla.
- Unir pruebas de un mismo paso si comparten la siembra, sin perder ninguna afirmación ni archivo de evidencia.
