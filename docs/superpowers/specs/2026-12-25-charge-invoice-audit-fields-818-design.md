# 818 - Deuda de Proyectos: la auditoría de corregir una factura nombra sólo lo que cambió

- Tarjeta: <https://trello.com/c/nY7FUGnZ>. Viene de la 817 (<https://trello.com/c/HjQzNxDI>).
- Rama: `fix/charge-invoice-audit-fields-818`, desde `develop` `f9513ffb4`.

En las rutas, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

Pedido, literal de la tarjeta:

> [backend] Deuda: Proyectos, la auditoría de corregir una factura nombra campos que no cambiaron
>
> Pendiente: Al corregir el número o la fecha de una factura a mano, la entrada `projects.charge.invoice_set` lista también `status`,
> `invoiceSource` e `invoicedResponsibleMemberId`, que no cambian. Quien la lea puede creer que la venta cambió de vendedor —
> `src/Modules/Projects/Modules.Projects.Application/ProjectCharges.cs`, `InvoiceSetFields` y `SetInvoiceAsync`. No se hizo porque el spec de la
> 817 fijó que una corrección lleva la lista completa: cambiarlo altera el plan.

Criterios de aceptación (el número es para citarlos):

- (CA-1) Facturar un cobro confirmado audita la lista completa, como hoy.
- (CA-2) Corregir el número audita sólo `invoiceNumber`; corregir la fecha, sólo `invoiceIssuedOn`; las dos, los dos campos.
- (CA-3) La auditoría sigue llevando nombres de campos, nunca valores.

Prototipo: ninguno.
Necesidad: <https://trello.com/c/QsZy88pJ>
Evidencia: ninguna

Atajos aprobados por el owner: ninguno. Decisiones pendientes del owner: ninguna. Términos nuevos: ninguno.

## 2. Diseño

Se sigue el patrón de editar un proyecto, una historia o un registro de tiempo: el dominio devuelve qué campos cambiaron como enum y Application los
traduce a los nombres del contrato.

**Domain (`P.Domain/ProjectCharge.cs`)**

- Enum nuevo `ProjectInvoiceField`, junto a los demás del archivo, en el orden de la auditoría de hoy: `Status`, `Number`, `IssuedOn`, `Source`,
  `InvoicedResponsible`.
- `ProjectCharge.InvoicedFields`, propiedad estática `IReadOnlyList<ProjectInvoiceField>` con los cinco: lo que escribe facturar un cobro confirmado,
  a mano o con la factura electrónica.
- `SetInvoice` pasa de `bool` a `IReadOnlyList<ProjectInvoiceField>`:
  - cobro `Confirmed`: `InvoicedFields`;
  - corrección: `Number` si cambió el número **normalizado** e `IssuedOn` si cambió la fecha, en ese orden;
  - mismos valores: lista vacía, sin tocar nada ni subir la versión, como hoy.

  No cambian las validaciones, su orden, los códigos de error ni lo que se guarda. Se actualiza su `<summary>`, que hoy dice que devuelve `false`.

**Application (`P.Application/ProjectCharges.cs`)**

- `ProjectInvoiceFields.ContractNames(IReadOnlyList<ProjectInvoiceField>)`, clase `internal static` al final del archivo: `status`, `invoiceNumber`,
  `invoiceIssuedOn`, `invoiceSource`, `invoicedResponsibleMemberId`, y `ArgumentOutOfRangeException` para uno sin nombre.
- El cuerpo de `ApplyChargeAsync` pasa a una sobrecarga sin `auditFields`, cuyo `change` es
  `Func<ProjectCharge, DateTimeOffset, IReadOnlyCollection<string>>`: devuelve los nombres que cambiaron, y con la lista vacía no audita ni guarda. La
  firma de hoy (`bool` más `auditFields`) queda y delega en ella con `change(charge, now) ? auditFields : []`. Anular, pagar, quitar el pago y quitar
  la factura no se tocan.
- `SetInvoiceAsync` usa la sobrecarga nueva con `ProjectInvoiceFields.ContractNames(charge.SetInvoice(...))`.
- `InvoiceSetFields` se conserva para la factura electrónica, pero sale de `ProjectInvoiceFields.ContractNames(ProjectCharge.InvoicedFields)`: los
  nombres quedan escritos una sola vez.

**La factura electrónica no cambia.** `ProjectChargeElectronicInvoicing.MarkInvoicedAsync` publica `InvoiceSetFields` sólo si
`MarkInvoicedElectronically` cambió algo, y eso exige un cobro `Confirmed`: siempre escribe los cinco. No hay corrección por ese camino.

No hay migración ni cambia el contrato HTTP. Las entradas ya guardadas no se reescriben: la auditoría es histórica.

Alternativas descartadas:

- Una segunda lista fija (`["invoiceNumber", "invoiceIssuedOn"]`) para toda corrección: es el camino corto y sigue nombrando un campo que no cambió.
- Comparar antes y después en `SetInvoiceAsync`, como `ProjectBillingSettingsUpdate.cs`: repite en Application la normalización del número y la
  distinción entre facturar y corregir, que son del agregado.
- Cambiar también `MarkInvoicedElectronically`, el pago y la anulación a listas: la tarjeta no lo pide.

Decisión tomada: `ProjectCharge.SetInvoice` devuelve los campos que cambiaron en vez de `bool`; alternativa: comparar antes y después en Application; se deshace con: revertir el commit.
Decisión tomada: corregir el pago sigue auditando su lista fija (`PaymentFields`), que queda fuera de esta tarjeta; alternativa: calcularla también; se deshace con: una tarjeta aparte.

## 3. Código a imitar

| Pieza | Ejemplo |
| --- | --- |
| Enum y método que devuelve lo que cambió | `P.Domain/Project.cs` (`ProjectEditField`, `Project.Update`) |
| Traducción a nombres del contrato | `P.Application/ProjectUpdate.cs` (`ProjectEditFields.ContractNames`) |
| Publicar sólo si la lista no está vacía | `P.Application/ProjectUpdate.cs` (`UpdateProjectHandler`) |
| Método que delega en otro más general | `P.Application/ProjectCharges.cs` (`ChangeChargeAsync` → `ApplyChargeAsync`) |
| Afirmar los campos auditados | `T.UnitTests/UpdateProjectHandlerTests.cs`, con `FakeProjectsAuditPublisher.ChangedFields` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Convenciones del backend»: auditoría en la misma transacción. Se conserva el mismo `SaveChanges`.
- `CLAUDE.md`, «Reglas duras»: TDD con evidencia de RED y GREEN, y la línea `Session:` en cada commit.
- `CLAUDE.md`, «Verificación»: el implementador corre el build y las unitarias; el gate lo corre la sesión que cierra la rama. La 818 no está en la
  excepción temporal de las tarjetas de Proyectos.
- `CLAUDE.md`, «Gotchas generales»: los `.cs` se editan con la herramienta de edición, nunca con `Set-Content`.
- `.claude/rules/projects.md`: corregir la factura no toca al responsable congelado (817), que se lee ya con el candado del cobro; a la auditoría
  sólo van nombres de campos.
- `docs/atajos.md` del plugin `qcode-dev-ai`, sección «Pruebas».

## 5. Archivos

Código:

- `P.Domain/ProjectCharge.cs`: `ProjectInvoiceField`, `InvoicedFields` y el nuevo retorno de `SetInvoice`.
- `P.Application/ProjectCharges.cs`: `ProjectInvoiceFields`, la sobrecarga de `ApplyChargeAsync`, `SetInvoiceAsync` e `InvoiceSetFields`.

Pruebas:

- `T.UnitTests/ProjectChargeInvoicePaymentHandlerTests.cs`: los campos de facturar y de corregir.
- `T.UnitTests/ProjectChargeElectronicInvoicingTests.cs`: marcar audita la lista completa.
- `T.UnitTests/ProjectChargeInvoicePaymentTests.cs`: lo que devuelve `SetInvoice`.
- `T.UnitTests/OutOfScopeChargeTests.cs`, `ProjectChargePurchaseOrderTests.cs` y `ProjectPreInvoiceTests.cs`: sólo adaptan las aserciones sobre el
  `bool` que devolvía `SetInvoice`.

Documentos:

- `README.md`, párrafo «Auditoría» de la factura y el pago (~línea 8440): facturar nombra los cinco campos y corregir, sólo los que cambiaron.
- `docs/superpowers/specs/2026-12-25-project-charge-advisor-817-design.md` (~línea 110): la frase «una corrección lleva la lista completa» dice que la
  reemplazó la 818, con el enlace a este spec.
- `.claude/rules/projects.md`, viñeta de la 817: `SetInvoice` devuelve los campos que cambiaron y de ahí sale la auditoría; una corrección no
  nombra al responsable.

`ProjectChargeInvoicePaymentApiTests.cs` (integración) no cambia: cuenta entradas, y ese número es el mismo. `docs/estado.md` lo actualiza la sesión
que cierra la rama, en `develop`.

## 6. Pasos

1. **Fijar lo que no cambia (CA-1, CA-3).** Pasan desde el principio; son la red del paso 2 y no cuentan como RED.
   - `ProjectChargeInvoicePaymentHandlerTests.InvoicingAChargeShowsItsInvoiceAndIsAudited`: gana la igualdad exacta de `_audit.ChangedFields[1]` con
     `["status", "invoiceNumber", "invoiceIssuedOn", "invoiceSource", "invoicedResponsibleMemberId"]`, escrita como literal. Reemplaza a las dos
     aserciones sobre el formato y sobre `FV-1024`, que quedan incluidas.
   - `ProjectChargeElectronicInvoicingTests.MarkingAndReleasingAuditTheResponsibleByNameOnly`: la misma igualdad para la entrada de marcar.
2. **Corregir audita sólo lo que cambió (CA-2, CA-3).**
   - Prueba primero: `ProjectChargeInvoicePaymentHandlerTests.CorrectingTheInvoiceAuditsOnlyWhatChanged`, `[Theory]` sobre una factura `FV-1024` del
     2026-12-20, con el responsable del proyecto ya cambiado a `Beto`. Afirma la igualdad exacta de `_audit.ChangedFields[^1]`:
     - `FV-1025`, misma fecha → `["invoiceNumber"]`;
     - `"  FV-1024  "`, 2026-12-19 → `["invoiceIssuedOn"]` (el número se compara normalizado);
     - `FV-1025`, 2026-12-19 → `["invoiceNumber", "invoiceIssuedOn"]`.

     `InvoiceAsync` gana un parámetro opcional de fecha. El RED es de aserción: hoy llegan los cinco campos.
   - Cambio: todo lo de Domain y Application del §2.
   - Con el nuevo retorno, `ProjectChargeInvoicePaymentTests` afirma listas exactas de `ProjectInvoiceField`:
     `AConfirmedChargeIsInvoicedByHand`, los cinco escritos uno por uno (no `ProjectCharge.InvoicedFields`, que sería tautológico);
     `CorrectingTheInvoiceReplacesItAndTheSameOneChangesNothing` y `CorrectingTheInvoiceKeepsTheResponsible`, `Number`, `IssuedOn` y vacía;
     `TheSameInvoiceDoesNotTouchTheVersion`, vacía. En los otros tres archivos, `Assert.True` pasa a `Assert.NotEmpty`.
   - GREEN: build y `Modules.Projects.UnitTests` completo. `TheSameInvoiceAgainIsNotAudited` sigue en verde sin tocarla.
   - Commit: `fix(projects): audit only the invoice fields a correction changed (818)`, con los pasos 1 y 2.
3. **Documentos.** Los tres del §5. No aplica prueba: es texto. Commit: `docs(projects): say what a corrected invoice audits (818)`.

## 7. Atajos prohibidos

- Una lista fija de dos campos para toda corrección, o quitar de `InvoiceSetFields` los tres que sobran: rompe CA-1 o CA-2.
- Comparar el número sin normalizar, o copiar la normalización en Application.
- Volver a escribir los nombres de los campos en `InvoiceSetFields` en vez de derivarlos.
- Duplicar el cuerpo de `ApplyChargeAsync` en `SetInvoiceAsync`: la versión, la auditoría y el guardado viven en un solo sitio.
- Afirmar con `Contains` donde va la igualdad exacta: no detecta el campo que sobra, que es justo este error.

## 8. Lo que queda al criterio del implementador

- Cómo pasar las fechas a la `[Theory]` y cómo armar la lista dentro de `SetInvoice`.
- La redacción de los `<summary>` y de los tres documentos, en español y tuteando.
- Convertir a cuerpo de expresión lo que quede de una línea.
