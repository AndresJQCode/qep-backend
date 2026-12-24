# No anular la prefactura aceptada con la factura del cobro por confirmar (tarjeta 740)

## Qué y por qué

Pedido del owner (2026-12-24, por chat): «Si», a «¿Impedimos anular la prefactura aceptada mientras la factura del cobro esté por confirmar?».

Si Siigo no contesta al emitir, la factura queda por confirmar y el cobro sigue `Confirmed`. QEP ya impide anular el cobro y facturarlo a mano, pero
deja anular la prefactura aceptada. Si la factura sí existe, el cobro queda facturado sin una aceptación que lo respalde.

Criterios de aceptación:
- CA-1. Con una factura del cobro por confirmar, anular la prefactura aceptada responde 422 y no cambia nada.
- CA-2. Resuelta como inexistente, la prefactura se puede volver a anular.
- CA-3. `allowedActions` deja de ofrecer la acción mientras tanto.

Prototipo: no aplica.
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

## Diseño

- **Dominio** (`ProjectCharge`): `CanVoidPreInvoice` pasa de propiedad a método `CanVoidPreInvoice(ProjectInvoiceGate gate)`, como `CanVoid(gate)`.
  Es `Confirmed`, con una prefactura vigente, y no a la vez «aceptada» y `HasLiveElectronicInvoice(gate)`. `VoidPreInvoice(reason, gate, now)` decide
  con él: si lo que lo impide es la factura electrónica lanza `ElectronicInvoiceError()` (422 `projects.charge.invoice_electronic`, ya existe); en los
  demás casos, `projects.pre_invoice.closed`, como hoy. Falla antes de tocar nada.
- **Application** (`ProjectChargeWriter.VoidPreInvoiceAsync`): usa `ChangeUnderInvoicingLockAsync` (transacción, candado y gate; lo comparten los tres métodos que lo necesitan) y dentro de ella lee el cobro, cambia,
  audita y guarda; confirma y después compone la respuesta. Es el mismo orden de `VoidChargeAsync`. Sin el candado común, emitir y anular la
  prefactura a la vez dejarían las dos cosas. Responder la prefactura no toma el candado: no cambia.
- **Composer**: `ActionsOf` usa `charge.CanVoidPreInvoice(gate)`, con la compuerta que ya recibe.
- Sin rutas, permisos, códigos ni migración nuevos. **Cambio de contrato:** `POST …/charges/{chargeId}/pre-invoice/void` puede responder además 422
  `projects.charge.invoice_electronic`, aprobado por el owner.

Decisión tomada: sólo se protege la prefactura **aceptada**, que es lo que el owner aprobó. Una vigente sin aceptar (la opción se apagó y se facturó sin
ella) se sigue pudiendo anular, porque no respalda la factura; alternativa: impedir cualquiera; se deshace con: quitar la condición del estado.

Descartado: decidir en el handler (la regla vive en los `Can…`); mirar el gate sin el candado (deja la carrera); un código nuevo (ya hay uno).

## Código a imitar

- Regla: `ProjectCharge.CanVoid(gate)` y `Void`.
- Escritura: `ProjectChargeWriter.VoidChargeAsync`.
- Pruebas: `ALiveElectronicInvoiceStopsVoidingAndTheManualInvoice`, `VoidingAsksForTheLiveInvoiceAfterTheLock`,
  `TheActionsOfAChargeWithALiveInvoiceDoNotOfferVoidNorInvoice` y `AnUnconfirmedInvoiceBlocksTheCharge`.

## Reglas del repo que aplican

- `.claude/rules/projects.md`: «Qué permite un cobro lo dicen sus `Can…`», «Una factura electrónica viva frena anular el cobro» y «La prefactura decide en
  el cobro» (el gate sale de `ProjectInvoiceGateReader`, nunca armado a mano).
- `CLAUDE.md`: TDD, textos tuteando, edición de `.cs` sin `Set-Content`.

## Archivos

- `src/Modules/Projects/Modules.Projects.Domain/ProjectCharge.cs`: regla y error.
- `src/Modules/Projects/Modules.Projects.Application/ProjectCharges.cs`: transacción, candado y compuerta.
- `src/Modules/Projects/Modules.Projects.Application/ProjectChargeComposer.cs`: la acción.
- `src/Modules/Projects/Modules.Projects.Application/ProjectPreInvoices.cs`: el resumen del handler nombra el error nuevo.
- `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsDbContext.cs`: sobra el `Ignore` de la propiedad, que ahora es método.
- `.claude/rules/projects.md`: la regla de la factura viva incluye la prefactura aceptada.
- Pruebas de `Modules.Projects.UnitTests` que llaman a `VoidPreInvoice` o `CanVoidPreInvoice` (firma nueva), más `ProjectChargeInvoiceBlockersTests.cs` y
  `ProjectChargesHandlerTests.cs`.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectPreInvoicePersistenceTests.cs`: firma nueva.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/ProjectChargeElectronicInvoiceApiTests.cs` e `InvoicingProjectSeed.cs`: prueba HTTP y, si
  hace falta, la semilla de un cobro con prefactura aceptada.
- `tests/ArchitectureTests/MultiReplicaInventory.cs`: sólo si cambian números de línea que ya cita.

## Pasos

1. Unitaria de dominio `ALiveElectronicInvoiceStopsVoidingTheAcceptedPreInvoice` (CA-1): código, `CanVoidPreInvoice(gate)` falso, y prefactura, estado y
   `Version` sin cambio. En la misma clase, `WithoutALiveInvoiceTheAcceptedPreInvoiceIsVoided` (CA-2) y
   `AnUnacceptedPreInvoiceIsVoidedEvenWithALiveInvoice`. Luego la regla.
2. Unitaria del handler `VoidingThePreInvoiceAsksForTheLiveInvoiceAfterTheLock` (CA-1): la factura aparece al tomar el candado; 422, candado del cobro
   tomado, sin guardar, confirmar ni auditar. Luego el escritor.
3. Unitaria del composer `TheActionsOfAnAcceptedPreInvoiceWithALiveInvoiceDoNotOfferVoidingIt` (CA-3). Luego el composer.
4. Integración `AnUnconfirmedInvoiceKeepsTheAcceptedPreInvoice` (CA-1, CA-2 y CA-3), en `ProjectChargeElectronicInvoiceApiTests`: cobro con prefactura
   aceptada y Siigo sin contestar; `allowedActions` sin `VoidPreInvoice`; `POST …/pre-invoice/void` da 422 `projects.charge.invoice_electronic` y el
   cobro conserva versión y prefactura aceptada. Resuelta como inexistente (`/resolve` con `missing`, moviendo por SQL la fecha que exige la espera),
   la acción vuelve y anular responde 200.
5. Regla del repo.

## Atajos prohibidos

- Mirar la factura en el handler o el composer en vez del `Can…`.
- Leer el gate antes del candado o fuera de la transacción.
- Un parámetro opcional o una sobrecarga sin compuerta para no tocar las pruebas.
- Marcar la factura como resuelta por SQL en vez de pasar por `/resolve`.

## Lo que queda al criterio del implementador

Nombres privados, cómo se parte `ChangePreInvoiceAsync` para no duplicar la auditoría y cómo se siembra la prefactura aceptada.
