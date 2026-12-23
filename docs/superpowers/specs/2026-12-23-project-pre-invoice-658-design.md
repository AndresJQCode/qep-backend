# 658 — Proyectos: generar la prefactura y registrar la respuesta

- Tarjeta: 658, <https://trello.com/c/SzJ3fjaV>. Rebanada 12 de 21, segunda de cuatro tarjetas de backend. Le siguen 659 (correo), 660 (PDF) y 662/663 (enlace público).
- Rama: `feature/project-pre-invoice-658`, desde `develop` `b8aac2fe9`.

En las rutas de este documento, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

Algunos clientes revisan el cobro antes de que se les facture. La prefactura es ese resumen, y su aceptación abre el paso a la factura.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesas 14 (Prefactura) y 15 (Cobros)
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

Del recorrido: la prefactura se genera, se envía por correo y se registra la respuesta. Muestra la cuenta a la que se transfiere; sin cuenta no se puede enviar. Si el cliente pide cambios, se anula y se genera otra con número nuevo. Un cobro va de Pendiente a Cobrable, Prefacturado (si el proyecto la pide), Facturado y Pagado; o Anulado, con motivo.

Criterios de aceptación (copiados de la tarjeta; el número es para citarlos):

- (CA-1) Con la opción activa, dejar un cobro listo para cobrar genera su prefactura sola, sea de hito o de horas.
- (CA-2) Con la opción activa, sin aceptación no se factura.
- (CA-3) Pedir cambios la anula; la siguiente lleva otro número. Los números no se repiten en la empresa.
- (CA-4) Anular el cobro anula también su prefactura.
- (CA-5) Queda registrado quién respondió: el cliente o alguien del equipo.
- (CA-6) Activar la opción no afecta los cobros ya facturados.
- (CA-7) Sin cuenta bancaria la prefactura se genera igual y lo dice.
- (CA-8) La cuenta se puede elegir en los ajustes sólo si la cotización no la trae.

Contrato aprobado por el owner (2026-12-22): bajo `/api/v1/tenants/{tenantId}/projects/{id}`, con `projects.billing.manage`.

- `PUT …/billing/settings` suma `preInvoiceEnabled`. Un campo ausente en un PUT que ya existe conserva su valor.
- `PUT …/billing/settings`: `billingAccountId` se acepta también en un proyecto con cotización cuando ésta no trae cuenta. Si la trae, sigue 422 `projects.billing.from_quotation`.
- El cobro suma `preInvoice` {`number`, `status` (`Generated`, `Sent`, `Accepted`, `ChangesRequested`, `Voided`), `sentAt`, `respondedAt`, `respondedBy` (`Client`, `Member`), `comment`}; `null` = no tiene.
- La prefactura trae la cuenta bancaria a la que se transfiere; `null` = no hay.
- `POST …/charges/{chargeId}/pre-invoice`; `POST …/pre-invoice/respond` {`answer`, `comment`}; `POST …/pre-invoice/void` {`reason`}.
- Errores: 422 `projects.pre_invoice.closed`; 422 `projects.charge.pre_invoice_not_accepted` al registrar la factura; 422 `validation.failed` en `comment` y `reason`; 412 `concurrency.conflict` y 428. `If-Match`: el cobro usa su `version`; los ajustes, la de `GET …/billing`.
- Lo que no cambia: un proyecto sin la opción activa factura sin prefactura; 403 `authorization.denied` y 404 `projects.project.not_found`.

Fuera de esta rebanada: el correo (659), el PDF (660) y la respuesta por el enlace público (662/663). Atajos aprobados por el owner: ninguno.

## 2. Diseño

### 2.1 Términos

- **Prefactura** (`PreInvoice`): resumen de un **Cobro** que el cliente acepta antes de facturar; sin valor fiscal. Evitar: proforma. nuevo
- **Cobro** (`ProjectCharge`), **Hito** (`ProjectMilestone`) y **Por lo ejecutado** (`Executed`), como en `docs/glosario.md`, que no se edita en la rama.

En este documento, «la opción» es `preInvoiceEnabled`. Una prefactura está **abierta** en `Generated` o `Sent`, y **vigente** si está abierta o `Accepted`. `ChangesRequested` y `Voided` son finales.

### 2.2 Lo verificado en el código

- Un cobro queda `Confirmed` por cuatro caminos: marcar un hito y marcar el soporte (`ProjectChargeWriter.MarkAsync`), el hito por fecha (`ChargeDueMilestoneAsync`, sin petición) y confirmar un borrador de horas (`ProjectChargeDraftWriter.ConfirmAsync`). El corte mensual sólo crea un `Draft`; un hito anulado sin cobrar nace `Voided`. Quitar la factura **devuelve** el cobro a `Confirmed` (§2.4).
- Desde `Confirmed` los montos, las líneas y las fases no cambian.
- Se factura por un solo camino, `ProjectCharge.SetInvoice`. La factura electrónica (676/677) no existe para cobros.
- `PUT …/billing/settings` responde hoy 422 `projects.charge.mode_invalid` a un proyecto `Fixed`, que es donde viven casi todos los hitos. Sin abrirlo, CA-1 no se puede activar para ellos.
- Una cuenta de empresa **no tiene id**: el cuerpo que existe es `billingAccount` {`bankName`, `accountNumber`, `currency`}.
- La cotización siempre trae empresa al aprobarse (`ProjectPricingGapCode.BillingAccountMissing`), pero puede ser una empresa sin cuenta: `ProjectsBillingIssuer` con `BankName` y `AccountNumber` nulos. En `Fixed`, `CutDay` es siempre nulo (`ProjectBillingTerms`).
- No existe borrar un proyecto; sólo la eliminación de la empresa (`ProjectsTenantDataPurger`).
- `qep-frontend` todavía no consume `PUT …/billing/settings` de proyectos (comprobado en su `develop`).

### 2.3 Piezas

| Pieza | Capa | Qué hace |
| --- | --- | --- |
| `ProjectPreInvoice` | `P.Domain` | Entidad hija de `ProjectCharge`: número, estado, cuenta congelada, respuesta y motivo. Sólo el cobro la crea y la cambia. |
| `ProjectCharge` (crece) | `P.Domain` | Dueño de las reglas: generar, responder, anular, completar la cuenta y no facturar sin aceptación. |
| `ProjectBillingSettings.PreInvoiceEnabled` | `P.Domain` | La opción, con la misma `Version` de los ajustes. |
| `ProjectPreInvoiceGenerator` | `P.Application` | El único sitio que lee la opción y la cuenta, pide el número y genera. Lo usan los cuatro caminos y el `POST`. |
| `IProjectPreInvoiceNumberGenerator` | `P.Application`, adaptador en `P.Infrastructure` | El consecutivo por empresa. |
| Tres comandos con su handler | `P.Application` | Generar, responder y anular. |
| Tres rutas | `P.Api` | Con `If-Match` del cobro. |
| Migración `AddProjectPreInvoices` | `P.Infrastructure` | Dos tablas y una columna. |

La prefactura vive **dentro** del agregado del cobro, como `ProjectTeamMember` en `ProjectBillingSettings`: el contrato la versiona con el `If-Match` del cobro, y facturar o anular el cobro necesita verla. Todo cambio de una prefactura sube la `Version` del cobro.

### 2.4 El agregado

```csharp
// P.Domain/ProjectPreInvoice.cs
public enum ProjectPreInvoiceStatus { Generated, Sent, Accepted, ChangesRequested, Voided }
public enum ProjectPreInvoiceAnswer { Accepted, ChangesRequested }
public enum ProjectPreInvoiceResponder { Client, Member }

/// La empresa que factura y su cuenta en este momento; Account nulo = no hay cuenta.
public sealed record ProjectBillingPayee(Guid? CompanyId, ProjectBillingAccount? Account);

public sealed class ProjectPreInvoice
{
    public const int CommentMaxLength = 500;
    // Id, TenantId, ChargeId, Number, Status, BankName, AccountNumber, AccountCurrency,
    // RespondedAt, RespondedBy, Comment, VoidReason, VoidedAt, CreatedAt
    public ProjectBillingAccount? BillingAccount { get; }   // las tres columnas, entera o nada
    public bool IsOpen { get; }                             // Generated o Sent
    public bool IsLive { get; }                             // IsOpen o Accepted
}

// P.Domain/ProjectCharge.cs
public IReadOnlyList<ProjectPreInvoice> PreInvoices { get; }
public ProjectPreInvoice? LatestPreInvoice { get; }         // la de número mayor
public bool CanInvoice(bool preInvoiceRequired);            // deja de ser propiedad
public bool CanGeneratePreInvoice(bool preInvoiceRequired);
public bool CanRespondPreInvoice { get; }
public bool CanVoidPreInvoice { get; }

public ProjectPreInvoice GeneratePreInvoice(long number, ProjectBillingPayee payee, bool preInvoiceRequired, DateTimeOffset now);
public void RespondPreInvoice(ProjectPreInvoiceAnswer answer, string? comment, ProjectPreInvoiceResponder responder, DateTimeOffset now);
public void VoidPreInvoice(string reason, DateTimeOffset now);
public bool CompletePreInvoiceAccount(ProjectBillingPayee payee, DateTimeOffset now);
public bool SetInvoice(string number, DateOnly issuedOn, bool preInvoiceRequired, DateTimeOffset now);
```

| Acción | Se permite | Si no |
| --- | --- | --- |
| Generar | Cobro `Confirmed`, opción activa y sin prefactura vigente | Por estado del cobro: `Draft` o `Voided`, `projects.charge.not_confirmed`; `Invoiced`, `projects.charge.invoiced`; `Paid`, `projects.charge.paid`. Después, opción apagada: `projects.pre_invoice.not_enabled`. Después, ya hay una vigente: `projects.pre_invoice.already_generated`. |
| Responder | Cobro `Confirmed` y prefactura abierta | `projects.pre_invoice.closed`, también si no hay ninguna |
| Anular | Cobro `Confirmed` y prefactura vigente, también aceptada | `projects.pre_invoice.closed`, también si no hay ninguna |
| Facturar | Cobro `Confirmed` y, con la opción activa, prefactura `Accepted` | `projects.charge.pre_invoice_not_accepted`. Los demás errores no cambian y van antes. |
| Corregir la factura | Igual que hoy: no mira la prefactura | — |

- **Pedir cambios (CA-3).** Se guarda y viaja `ChangesRequested`, con su comentario. Es un estado final: ya no cuenta como vigente, no se responde ni se anula otra vez, y deja generar la siguiente. Eso es «anularla» sin perder qué pidió el cliente. `Voided` queda para la que alguien anula a mano o cae con su cobro.
- **Cuál muestra el cobro.** La más reciente (número mayor), también si es final; la misma regla con que un hito muestra su último cobro. `null` es que nunca tuvo. Las anteriores se conservan en la tabla.
- **Anular el cobro (CA-4).** `ProjectCharge.Void` anula la vigente con el mismo motivo, también una aceptada, que conserva `RespondedAt`, `RespondedBy` y `Comment`. Una final no se toca.
- **Quitar la factura** deja el cobro `Confirmed` con la prefactura que tenía: si estaba aceptada, se puede volver a facturar. Si no tenía y la opción está activa, no nace sola; se ofrece generarla.
- **Quién respondió (CA-5).** Se guarda `RespondedBy`. Esta rebanada pasa siempre `Member`; qué persona fue queda en la auditoría (actor), como ya pasa con quien factura o paga. No hay columna de membresía, así que `ProjectsUserReferenceProbe` no cambia.

**`Sent` y `Client` se declaran y nadie los escribe todavía.** Están en el contrato, y un pod anterior a 659 o 662 tiene que poder leer la fila durante ese despliegue. Es el precedente de `ProjectInvoiceSource.Electronic`. No se crea la columna `sent_at`, ni un método para enviar: 659 los trae. `sentAt` viaja `null`, como viajaron `periodFrom` y `periodTo` antes de su rebanada.

### 2.5 Qué se congela y qué se lee vivo

- **Montos:** no se copian. La prefactura usa los del cobro, que ya son inmutables desde `Confirmed`; una copia sólo podría desviarse. 660 los lee de ahí.
- **Cuenta:** se congela al generar. Una prefactura numerada se puede entregar por fuera, así que no cambia de cuenta sola: si los ajustes pasan de la cuenta A a la B, conserva la A. Para usar la B se anula y se genera otra.
- **Cuenta que faltaba (CA-7):** nace con `billingAccount: null`. Cuando se elige la cuenta en los ajustes, ese mismo guardado la completa en las prefacturas `Generated` del proyecto que no tenían. Así «sin cuenta no se puede enviar» se resuelve eligiéndola, sin gastar otro número, y 659 y 660 leen siempre lo guardado. Una respondida o anulada no se toca.
- **La cuenta es de la empresa que factura el cobro.** Un cobro por horas congela su empresa. Si un proyecto en blanco cambia después de empresa, la cuenta nueva no es de quien factura ese cobro: `payee.CompanyId` distinto de `BillingCompanyId` deja la cuenta en `null`, al generar y al completar. La regla vive en el agregado.
- **La opción se lee viva.** Apagarla con una prefactura sin responder deja facturar (el contrato lo dice); la prefactura queda como estaba y se puede responder o anular mientras el cobro siga `Confirmed`. Facturado el cobro, está cerrada.

De dónde sale la cuenta, en un solo sitio que también usa `GET …/billing`:

```csharp
// ProjectBillingIssuerFacts, P.Application/ProjectChargeDraftReader.cs
public static bool BringsAccount(ProjectsBillingIssuer? issuer);       // BankName y AccountNumber no nulos
public static ProjectBillingPayee PayeeOf(bool quoted, ProjectsBillingIssuer? issuer, ProjectBillingSettings? settings);
// con cotización: su empresa, y su cuenta o, si no la trae, la de los ajustes; en blanco: las dos de los ajustes
```

### 2.6 Generar sola (CA-1)

```csharp
// P.Application/ProjectPreInvoices.cs
public sealed class ProjectPreInvoiceGenerator(IProjectBillingSettingsRepository settings, IProjectPreInvoiceNumberGenerator numbers)
{
    internal Task<bool> IsRequiredAsync(Guid tenantId, Guid projectId, CancellationToken ct);
    // Con la transacción abierta. Con la opción apagada no pide número y devuelve null.
    internal Task<ProjectPreInvoice?> GenerateIfRequiredAsync(
        Guid tenantId, bool quoted, ProjectsBillingIssuer? issuer, ProjectCharge charge, DateTimeOffset now, CancellationToken ct);
}
```

- **Hito a mano, soporte e hito por fecha.** `CreateUnderNumberLockAsync` gana un parámetro `alongside` (`Func<ProjectCharge, Task>?`), que corre después de `decide` y antes de agregar el cobro, como el de `ChangeChargeAsync`. Los dos caminos lo usan; anular un hito y los borradores pasan `null`. `ProjectChargeTarget` suma `ProjectsBillingIssuer? Issuer`, que sus dos fábricas toman del plan: así el proceso programado, que no carga el proyecto, tampoco hace otra consulta de planes. Si el proceso no llega a crear el cobro, no se pide número de prefactura.
- **Confirmar horas.** `ConfirmAsync` abre una transacción justo antes de generar, guarda y confirma. `ProjectChargeDraftView` suma `ProjectsBillingIssuer? Issuer`. Las lecturas y su orden no cambian.
- **A mano.** `POST …/pre-invoice` sirve para un cobro que ya estaba listo al activar la opción, y para la siguiente después de pedir cambios o anular. Activar la opción no genera nada hacia atrás.

Todo va en la misma transacción del cobro: si algo falla, no queda cobro sin prefactura ni número gastado.

### 2.7 Número, concurrencia y candados

El número es un entero por empresa, sin prefijo, en su propia serie. Se copia el mecanismo del cobro: una fila por empresa en `project_pre_invoice_number_counters` y `UPDATE … RETURNING` dentro de la transacción. El SQL de los dos generadores sale de una sola pieza, `ProjectNumberCounter`, con el nombre de la tabla como parámetro constante; no se copia el cuerpo.

**Orden de candados:** siempre contador de cobros → contador de prefacturas → filas. Nadie que tenga el segundo pide el primero.

| Carrera | Qué pasa |
| --- | --- |
| Dos generaciones a la vez | La segunda espera el contador, y al guardar encuentra otra `Version` del cobro: 412, y su número vuelve. Red: `IX_project_pre_invoices_live_charge`, traducido por nombre al mismo 412. |
| Aceptar y anular a la vez, o anular el cobro | Las dos escriben la `Version` del cobro: gana una, la otra recibe 412. |
| Completar la cuenta y responder a la vez | Igual: 412 a quien pierda. |
| Activar la opción mientras nace un cobro o se factura | Vale como si una hubiera ido antes. Un cobro que quedó sin prefactura la ofrece a mano. |
| Elegir la cuenta mientras nace una prefactura | Puede quedar sin cuenta. Volver a guardar los ajustes la completa, aunque no cambie nada más. |
| Dos réplicas del proceso por fecha | Como hoy: la segunda espera el contador de cobros, ve el cobro y sale sin confirmar. |

### 2.8 Los ajustes

- `UpdateProjectBillingSettingsRequest` suma `bool? PreInvoiceEnabled = null`; ausente o `null` conserva el guardado. Los otros tres campos siguen reemplazando, como documentó la 650: no se les cambia el significado. `ProjectBillingChange` suma `bool PreInvoiceEnabled`, sin valor por defecto.
- **Proyecto `Fixed`.** El `PUT` lo acepta. No tiene corte: con `cutDay` distinto de `null` sigue 422 `projects.charge.mode_invalid`, en el mismo lugar del orden (antes del 412).
- **Con cotización sin cuenta (CA-8).** Se acepta una cuenta de la empresa de la cotización en la moneda del proyecto; otra da 422 `projects.billing.company_invalid` en `billingAccount`, igual que en un proyecto en blanco. Se guarda la cuenta como la tiene la empresa, con `BillingCompanyId` nulo: la empresa sigue siendo la de la cotización. Con cuenta en la cotización nada cambia.
- **Completar prefacturas (§2.5).** Si queda una cuenta en los ajustes, el handler trae con seguimiento los cobros `Confirmed` cuya prefactura `Generated` no tiene cuenta (`ListMissingPreInvoiceAccountAsync`) y las completa. Guarda si cambió algún ajuste **o** se completó alguna; la `Version` de los ajustes sólo sube en el primer caso.
- Los campos auditados suman `preInvoiceEnabled`.

### 2.9 Contrato

`ProjectChargeDto` suma `preInvoice`, así que sale en `GET …/billing`, en el detalle y en todas las respuestas que ya traen un cobro:

| Campo | Qué es |
| --- | --- |
| `number`, `status` | El consecutivo y el estado por nombre |
| `sentAt` | `null` hasta la 659 |
| `respondedAt`, `respondedBy`, `comment` | `null` sin respuesta; `comment` también si se aceptó sin escribir nada |
| `billingAccount` | `{ bankName, accountNumber, currency }`, el `ProjectBillingAccountDto` que ya existe; `null` = no hay cuenta |

El motivo de anular se guarda y no viaja, como el de quitar la factura.

| Ruta | Cuerpo | Responde |
| --- | --- | --- |
| `POST …/charges/{chargeId}/pre-invoice` | — | 200 con el cobro |
| `POST …/charges/{chargeId}/pre-invoice/respond` | `{ answer: "Accepted" \| "ChangesRequested", comment }` | 200 con el cobro |
| `POST …/charges/{chargeId}/pre-invoice/void` | `{ reason }` | 200 con el cobro |

- Orden de errores, el de las rutas vecinas: 428, 403, 422 `validation.failed`, 404 del proyecto, 404 del cobro, 412 y la regla del agregado.
- `comment` es obligatorio al pedir cambios y opcional al aceptar; hasta 500 caracteres, medido recortado y sin carácter nulo. `reason` usa `ChargeReason` y el `VoidProjectChargeRequest` que ya existe.
- `allowedActions` del cobro suma `GeneratePreInvoice`, `RespondPreInvoice` y `VoidPreInvoice`, entre `Void` e `Invoice`. `Invoice` deja de ofrecerse si falta la aceptación. Con la opción apagada y sin prefactura, la lista es la de hoy.
- Se puede con el proyecto pausado, como el resto de los cobros.

#### Desviaciones del contrato

- **D-1. La cuenta viaja como `billingAccount`, no como `billingAccountId`.** Una cuenta de empresa no tiene id y ese cuerpo ya existe (650).
- **D-2. `GET …/billing` suma `preInvoiceEnabled`.** El `PUT` responde ese cuerpo, y sin él la pantalla no puede mostrar lo guardado.
- **D-3. `PUT …/billing/settings` acepta proyectos `Fixed`** y `allowedActions` del plan ofrece ahí `EditBillingSettings`. Sin esto la opción no se puede activar donde están los hitos (CA-1).
- **D-4. Acción nueva `ChooseBillingAccount`** en `allowedActions` del plan: con cotización que trae empresa y no cuenta. La pantalla no lo puede deducir, porque una vez elegida `billingAccount` deja de ser `null`.
- **D-5. Dos códigos nuevos al generar:** 422 `projects.pre_invoice.not_enabled` y 422 `projects.pre_invoice.already_generated`. `closed` diría lo contrario de lo que pasa.
- **D-6. 422 `validation.failed` también en `answer`,** si falta o no es uno de los dos nombres.

### 2.10 Auditoría, avisos y lo demás

- Recurso nuevo `pre_invoice` (su id), en el mismo `SaveChanges` y sólo con nombres de campos: `projects.pre_invoice.generated`, `.responded`, `.voided` y `.account_set`. Generar sola audita además de `projects.charge.created` o `.confirmed`; el proceso por fecha lo hace con `PublishSystem`. Anular el cobro audita las dos cosas si había una vigente.
- No hay avisos ni eventos nuevos: el contrato no los pide.
- Los totales, el informe de ventas (666) y el descuento del anticipo (655) no miran la prefactura. No hay SQL nuevo entre módulos ni referencias nuevas entre ellos.
- El tablero no cambia.
- Para la factura electrónica (676/677): tiene que decidir con `CanInvoice(preInvoiceRequired)`. Queda escrito en `.claude/rules/projects.md`.

### 2.11 Migración `AddProjectPreInvoices`

El `Up` no borra, no altera ni corre SQL:

- `projects.project_billing_settings.pre_invoice_enabled boolean NOT NULL DEFAULT false`. Toda fila existente queda con la opción apagada, y el pod viejo inserta sin nombrarla.
- `projects.project_pre_invoices`: `id uuid` PK, `tenant_id`, `charge_id` (FK a `project_charges`, `ON DELETE CASCADE`), `number bigint`, `status varchar(32)`, `bank_name varchar(120)`, `account_number varchar(32)`, `account_currency varchar(3)`, `responded_at`, `responded_by varchar(16)`, `comment varchar(500)`, `void_reason varchar(500)`, `voided_at`, `created_at`. Las tres de la cuenta y desde `responded_at` hasta `voided_at` admiten nulo. Índices: `IX_project_pre_invoices_tenant_number`, único (`tenant_id`, `number`); `IX_project_pre_invoices_live_charge`, único (`charge_id`) con filtro `status NOT IN ('ChangesRequested', 'Voided')`; e `IX_project_pre_invoices_charge` (`charge_id`).
- `projects.project_pre_invoice_number_counters`: `tenant_id` PK y `next_value bigint`.

El `CASCADE` es por el purgador de un pod viejo, que no conoce la tabla y borra los cobros; en ese caso sólo quedaría la fila del contador, sin datos personales. `ProjectsTenantDataPurger` suma las dos tablas, las prefacturas antes que los cobros.

**Convivencia.** Nadie puede activar la opción hasta que haya pods nuevos. Si se activa durante el despliegue, un pod viejo puede marcar un cobro sin prefactura (se genera a mano), facturar sin aceptación, o anular un cobro y dejar su prefactura sin anular; ésta queda cerrada igual, porque el cobro ya no está `Confirmed`. El backend se despliega antes que el frontend.

### 2.12 Decisiones tomadas

Decisión tomada: pedir cambios guarda y muestra `ChangesRequested` como estado final; alternativa: pasarla a `Voided` y perder qué se pidió; se deshace con: escribir `Voided` en `RespondPreInvoice`.
Decisión tomada: el cobro muestra la prefactura más reciente, también si es final; alternativa: sólo la vigente; se deshace con: filtrar por `IsLive` en el composer.
Decisión tomada: la cuenta se congela al generar y sólo se completa si faltaba; alternativa: leerla viva hasta enviar; se deshace con: resolverla en el composer.
Decisión tomada: una prefactura aceptada se puede anular mientras el cobro no esté facturado; alternativa: que sólo caiga anulando el cobro; se deshace con: usar `IsOpen` en `CanVoidPreInvoice`.
Decisión tomada: activar la opción no genera prefacturas de los cobros que ya estaban listos, y quitar una factura tampoco; alternativa: generarlas en el mismo guardado; se deshace con: llamar al generador en esos dos caminos.
Decisión tomada: con la opción apagada no se genera a mano, y una prefactura sin responder no frena la factura; alternativa: dejar generar siempre o exigir cerrarla; se deshace con: quitar o agregar esa condición en el agregado.
Decisión tomada: responder o anular sin ninguna prefactura es `projects.pre_invoice.closed`; alternativa: un 404 propio; se deshace con: un código nuevo en `ProjectsNotFound`.
Decisión tomada: la serie de números es propia y sin prefijo; alternativa: compartir la del cobro; se deshace con: usar el otro generador antes del primer despliegue.
Decisión tomada: las tres rutas responden 200 con el cobro; alternativa: 201 al generar, sin una ruta a la que apuntar; se deshace con: cambiar el resultado del endpoint.
Decisión tomada: qué persona del equipo respondió queda en la auditoría y no en una columna; alternativa: guardar su membresía; se deshace con: una columna aditiva y su entrada en `ProjectsUserReferenceProbe`.

No son reversibles con un solo commit: el contrato de D-1 a D-6 y las tablas. Se deciden aquí por la regla del 2026-12-06 de `CLAUDE.md` y se nombran para «Code Review».

### 2.13 Alternativas descartadas

- **Camino corto: columnas `pre_invoice_*` en `project_charges`.** Pedir cambios pisaría la anterior y su número.
- **Camino corto: generar desde los handlers.** Son cuatro sitios y el proceso programado no pasa por ninguno; quedaría fuera de la transacción.
- **Camino corto: comprobar la aceptación en `SetProjectChargeInvoiceHandler`.** La factura electrónica entraría por otro lado sin mirarla.
- **Raíz propia fuera del cobro.** Facturar, anular y responder tendrían que coordinar dos versiones, y el contrato usa una.
- **`MAX(number) + 1`.** Dos réplicas repiten número.
- **Copiar los montos a la prefactura.** Nada los puede cambiar en el cobro.
- **Guardar «prefacturado» como estado del cobro.** Rompe `BilledStatuses`, el informe de ventas y a los pods viejos; se deriva de `preInvoice`.
- **Una ruta aparte para la opción.** El contrato la puso en los ajustes.

## 3. Código a imitar

| Pieza | Archivo del repo que hace lo mismo |
| --- | --- |
| Entidad hija que sólo su raíz crea | `ProjectTeamMember` en `P.Domain/ProjectBillingSettings.cs`, y su mapeo en `ConfigureBillingSettings` de `P.Infrastructure/Persistence/ProjectsDbContext.cs` |
| Cuenta en tres columnas, entera o nada | `ProjectBillingSettings.BillingAccount` en el mismo archivo |
| Reglas `Can…` y error según el estado | `CanVoid` y `VoidNotAllowed` en `P.Domain/ProjectCharge.cs` |
| Dato de fuera que entra como argumento | `RemovePayment(bool advanceInUse, …)` en `P.Domain/ProjectCharge.cs` |
| Consecutivo por empresa | `P.Infrastructure/Persistence/ProjectChargeNumberGenerator.cs` y `ProjectChargeNumberCounter.cs` |
| Lo que un cambio arrastra en el mismo guardado | `alongside` de `ChangeChargeAsync` en `P.Application/ProjectCharges.cs` |
| Comandos, validador y handlers | `P.Application/ProjectChargeInvoicePayment.cs` |
| Enum del cuerpo por nombre, 422 y no 400 | `MoveProjectStoryValidator` en `P.Application/ProjectStories.cs` |
| Rutas con `If-Match` | `VoidChargeAsync` en `P.Api/ProjectsEndpoints.cs` |
| Registro de servicios | `src/Bootstrapper/Registration/ProjectsRegistration.cs`, junto a `VoidProjectChargeHandler` |
| Choque de índice a 412 | La rama de `ChargeNumberIndex` en `P.Infrastructure/Persistence/ProjectsUnitOfWork.cs` |
| Pruebas del consecutivo | `T.IntegrationTests/ProjectChargePersistenceTests.cs` |
| Carrera entre dos scopes | `RemovingThePaymentAndConfirmingDoNotBothWin` en `T.IntegrationTests/ProjectAdvanceDiscountPersistenceTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: el `Up` no borra ni pisa datos; TDD con evidencia; no inventar; BFF con el motivo escrito en el DTO; texto libre con validador; errores de base en Infrastructure y por nombre de índice; auditoría en la misma transacción; editar los `.cs` con la herramienta de edición.
- `.claude/rules/projects.md`: el candado del consecutivo va antes de leer el cobro del hito; confirmar congela; las `Can…` deciden y el composer nombra; el proceso por fecha no usa `IExecutionContext`; los ajustes tienen su propia versión; el dinero no llega al tablero.
- `.claude/rules/build-y-despliegue.md`: migración expand/contract, generada con el factory de diseño.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada por nombre.
- `.claude/rules/companies.md`: la empresa que factura sigue protegida por `CompanyReferenceLock`; aquí no nace otra referencia a una empresa.
- `.claude/rules/sql-entre-modulos.md`: `OrdersReportSource` lee `project_charges`; no se renombra nada.
- `tests/ArchitectureTests/ArchitectureTests/ProjectsLayerTests.cs`: no se modifica.

## 5. Archivos

**`P.Domain`**

- `ProjectPreInvoice.cs` (nuevo): la entidad, los tres enums y `ProjectBillingPayee`.
- `ProjectCharge.cs`: la colección, las `Can…`, las cuatro operaciones, `Void` y `SetInvoice`.
- `ProjectBillingSettings.cs`: `PreInvoiceEnabled` y el campo nuevo de `ProjectBillingChange`.
- `ProjectsErrorCodes.cs`: `projects.pre_invoice.closed`, `.not_enabled`, `.already_generated` y `projects.charge.pre_invoice_not_accepted`.

**`P.Application`**

- `ProjectPreInvoices.cs` (nuevo): `ProjectPreInvoiceGenerator`, los tres comandos, el cuerpo y el validador de responder, y los tres handlers.
- `ProjectCharges.cs`: `Issuer` en `ProjectChargeTarget`; `alongside` al crear; generar, responder y anular en `ProjectChargeWriter`; la opción al facturar; la auditoría al anular.
- `ProjectChargeDraftWrites.cs`: la transacción y la prefactura al confirmar.
- `ProjectChargeDraftReader.cs`: `BringsAccount`, `PayeeOf` e `Issuer` en la vista.
- `ProjectChargeComposer.cs`: `preInvoice`, las tres acciones e `Invoice` según la opción, que lee de los ajustes una vez por lista.
- `ProjectBilling.cs`: la cuenta con `PayeeOf`, `preInvoiceEnabled` y las acciones de D-3 y D-4.
- `ProjectBillingDtos.cs`: `ProjectPreInvoiceDto` y los campos nuevos, con su motivo.
- `ProjectBillingSettingsUpdate.cs`: §2.8.
- `ProjectChargeInvoicePayment.cs`: el comentario del orden de errores de facturar.
- `ProjectsPorts.cs`: `IProjectPreInvoiceNumberGenerator` y `ListMissingPreInvoiceAccountAsync`.
- `ProjectsAuditActions.cs`: las cuatro acciones y el recurso.

**`P.Infrastructure`**

- `Persistence/ProjectNumberCounter.cs` (nuevo): el SQL compartido del consecutivo. `ProjectChargeNumberGenerator.cs`: lo usa.
- `Persistence/ProjectPreInvoiceNumberGenerator.cs` y `ProjectPreInvoiceNumberCounter.cs` (nuevos).
- `Persistence/ProjectChargeRepository.cs`: `Include` de las prefacturas en `FindAsync` y `ListByProjectAsync`, y la consulta nueva.
- `Persistence/ProjectsDbContext.cs`: los mapeos, los `Ignore` y las constantes de índice.
- `Persistence/ProjectsUnitOfWork.cs`: los dos índices a 412.
- `Persistence/ProjectsTenantDataPurger.cs`: las dos tablas.
- `ProjectsInfrastructureExtensions.cs`: el generador de números.
- `Persistence/Migrations/<fecha>_AddProjectPreInvoices.cs` (nuevo, con Designer) y `ProjectsDbContextModelSnapshot.cs`.

**`P.Api` y Bootstrapper**

- `ProjectsEndpoints.cs`: las tres rutas.
- `src/Bootstrapper/Registration/ProjectsRegistration.cs`: el generador y los tres handlers.

**Pruebas**

- `T.UnitTests/ProjectPreInvoiceTests.cs`, `ProjectPreInvoiceHandlerTests.cs` y `RespondProjectPreInvoiceValidatorTests.cs` (nuevos).
- `T.UnitTests/ProjectBillingSettingsTests.cs`, `UpdateProjectBillingSettingsHandlerTests.cs`, `ProjectBillingHandlerTests.cs`: casos nuevos; en el segundo cambia el caso de `mode_invalid` (§2.8).
- `T.UnitTests/ProjectsTestDoubles.cs`: el doble del consecutivo y la consulta nueva del repositorio.
- `T.IntegrationTests/ProjectPreInvoicesApiTests.cs` y `ProjectPreInvoicePersistenceTests.cs` (nuevos).
- `T.IntegrationTests/ProjectsMigrationTests.cs`, `ProjectsMilestoneDueWorkerTests.cs`, `ProjectBillingSettingsApiTests.cs` y `ProjectsTenantDataPurgerTests.cs`: casos nuevos.
- Los demás archivos que llaman `SetInvoice`, `CanInvoice` o `new ProjectBillingChange(` cambian sólo la firma y pasan `false`.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: `answer` y `comment`. `MultiReplicaInventory.cs`: las líneas citadas de `ProjectCharges.cs`, si se corren.

**Documentos**

- `README.md`: sección «Prefactura (tarjeta 658)» en Proyectos, y lo que cambia en el plan, los ajustes, anular y facturar.
- `.claude/rules/projects.md`: una regla con lo que no se ve en el código (§2.5, §2.6, §2.7 y la nota de 676/677).

## 6. Pasos

Cada paso es un commit y empieza por la prueba en rojo. Si el rojo es de compilación, basta la salida del build.

### Bloque 1 — El agregado y lo que se guarda

**Paso 1. La prefactura en el cobro (CA-3, CA-4, CA-5, CA-7).** Pruebas en `ProjectPreInvoiceTests`, sobre un cobro marcado en versión 1 y la cuenta `("Bancolombia", "100", "COP")`:

- `AGeneratedPreInvoiceFreezesTheAccount`: número 7 → `Generated`, esa cuenta, sin respuesta, versión 2.
- `WithoutAnAccountItIsGeneratedAndSaysSo`: `BillingAccount` nulo y estado `Generated`.
- `TheAccountOfAnotherCompanyIsNotUsed`: un cobro por horas confirmado con la empresa A y un `payee` de la B con cuenta → `BillingAccount` nulo; completarla con la B devuelve `false`, y con la A, `true`.
- `AskingForChangesClosesItAndLetsAnotherBeGenerated`: comentario `"  Falta la orden de compra  "` → `ChangesRequested`, `"Falta la orden de compra"`, `Member`, la hora dada; responder o anular otra vez es `projects.pre_invoice.closed`; generar con número 8 deja dos y la más reciente es la 8, `Generated`.
- `TheResponderIsKept` (`Client` y `Member`): `RespondedBy` es el que se pasó.
- `OnlyOneLivePreInvoiceExists`: con una `Generated` o `Accepted`, generar es `already_generated`; con la opción apagada, `not_enabled`.
- `OnlyAConfirmedChargeGetsOne`: borrador y anulado, `not_confirmed`; facturado, `invoiced`; pagado, `paid`.
- `VoidingTheChargeVoidsItsLivePreInvoice`: `Generated` y `Accepted` pasan a `Voided` con `"Cobro duplicado"`; la aceptada conserva su respuesta; una `ChangesRequested` queda igual.
- `AnAcceptedOneCanBeVoidedUntilTheChargeIsInvoiced`: antes, `Voided`; después, `closed`.
- `OnlyAMissingAccountOfAnUnansweredOneIsCompleted`: sin cuenta y `Generated`, `true` y sube la versión; con cuenta, o aceptada, `false` y la versión intacta.

**Paso 2. No facturar sin aceptación (CA-2, CA-6).** Pruebas en `ProjectPreInvoiceTests`:

- `WithTheOptionOnOnlyAnAcceptedPreInvoiceIsInvoiced`: sin prefactura, `Generated`, `ChangesRequested` y `Voided` → `projects.charge.pre_invoice_not_accepted` y el cobro intacto; `Accepted` → `Invoiced`.
- `WithTheOptionOffItIsInvoicedAsBefore`: sin prefactura y con una `Generated` → `Invoiced`.
- `AnAlreadyInvoicedChargeIsCorrectedWithTheOptionOn`: corregir `FV-1024` a `FV-1025` devuelve `true`.
- `TheStateErrorsComeFirst`: con la opción activa, un anulado sigue en `not_confirmed` y un pagado en `paid`.

**Paso 3. La opción en los ajustes.** Prueba en `ProjectBillingSettingsTests`: `TurningPreInvoicesOnRaisesTheVersionOnce` (nace en `false`; activar, `true` y versión 1; repetir, `false` y versión 1).

**Paso 4. Migración y persistencia (CA-3).** Pruebas:

- `ProjectsMigrationTests.ThePreInvoicesUpOnlyAddsTablesAndOneColumn`: un `AddColumnOperation` no nulo con `false` por defecto, dos `CreateTableOperation` y sólo `CreateIndexOperation` además.
- `ProjectPreInvoicePersistenceTests.ThePreInvoiceSurvivesTheRoundTrip`: las dos lecturas del repositorio traen las dos prefacturas de un cobro, con su cuenta, su respuesta y su motivo.
- `…TheNumberIsConsecutiveInTheCompanyAndReturnsIfNotCommitted`: 1, 2; una transacción soltada no gasta el 3; otra empresa empieza en 1. `…TheNumberNeedsATransaction`.
- `…TwoGenerationsAtOnceLeaveOne`: dos scopes con el cobro en la misma versión; el segundo guardado da `RequestConcurrencyException` y queda una fila.
- `…AcceptingAndVoidingDoNotBothWin`, en los dos órdenes, y `…ASecondLivePreInvoiceIsAConcurrencyConflict`, insertada por SQL detrás del agregado.
- `ProjectsTenantDataPurgerTests`: la siembra suma una prefactura y su contador. Las pruebas de `ProjectChargePersistenceTests` siguen en verde con el SQL compartido.

### Bloque 2 — Los ajustes y la generación automática

**Paso 5. Los ajustes (CA-8).** Pruebas:

- `UpdateProjectBillingSettingsHandlerTests.AnAbsentPreInvoiceFieldKeepsItsValue`: activada, un `PUT` sin el campo la deja en `true`; con `false`, la apaga. Auditoría `["preInvoiceEnabled"]`.
- `….AFixedProjectTurnsPreInvoicesOnButHasNoCut`: `cutDay` nulo, `preInvoiceEnabled` `true` y acciones con `EditBillingSettings`; con `cutDay: 10`, `projects.charge.mode_invalid`, también con una versión vieja. `TheErrorsComeInTheOrderOfTheContract` pasa a enviar ese día.
- `….AQuotationWithoutAccountTakesOneOfItsCompany`: emisor `(Company, null, null, "COP", "CO", true)`; `(" bancolombia", "100", "cop")` guarda `("Bancolombia", "100", "COP")` con `BillingCompanyId` nulo, y el plan ofrece `ChooseBillingAccount` antes y después. `("Davivienda", "200", "USD")` y un número ajeno son `projects.billing.company_invalid` en `BillingAccount`; otra empresa, `projects.billing.from_quotation`.
- `AQuotedProjectKeepsTheCompanyOfItsQuotation` sigue igual: con cuenta en la cotización, otra es `from_quotation`, y no se ofrece `ChooseBillingAccount`.
- `ProjectBillingSettingsApiTests.ThePreInvoiceOptionGoesAndComesBack`: `PUT` y `GET` en un proyecto `Fixed`, versión 1.

**Paso 6. Hitos y soporte (CA-1, CA-7).** Pruebas en `ProjectPreInvoicesApiTests`, con el proyecto `Fixed` de `SetUpApprovedWithBillingAsync` (cuenta `Bancolombia`, `100-USD`, `USD`):

- `MarkingAMilestoneOrTheSupportGeneratesItsPreInvoice`: el anticipo responde 201 con `preInvoice` número 1, `Generated`, esa cuenta, `sentAt`, `respondedAt`, `respondedBy` y `comment` nulos, y acciones `["Void", "RespondPreInvoice", "VoidPreInvoice"]`; el soporte, número 2. Hay una entrada `projects.pre_invoice.generated` por cada una.
- `WithTheOptionOffNothingIsGenerated`: `preInvoice` `null` y acciones `["Void", "Invoice"]`.
- `WithoutAnAccountThePreInvoiceSaysSo`: cotización sin cuenta (por SQL) → `billingAccount` `null`.
- `ProjectsMilestoneDueWorkerTests.TheMilestoneOfTheDayIsBornWithItsPreInvoice`: el cobro de «Cierre» trae la suya y la auditoría es del sistema. `…TwoReplicasAtOnceLeaveOnePreInvoice`: con el patrón de `TwoReplicasAtOnceLeaveOneChargeAndOneEvent`, una prefactura del hito, sin errores y sin hueco: la del cobro marcado a mano es la 1 y la del proceso, la 2.

**Paso 7. Confirmar horas (CA-1).** Pruebas en `ProjectPreInvoicesApiTests`:

- `ConfirmingHoursGeneratesItsPreInvoice`: con `OpenQuotedAsync` y `LogThreeAsync`, el borrador trae `null`; confirmado, número 1, cuenta `100-COP` y `charge.total` 287.258,34, el del borrador.
- `ARejectedConfirmationSpendsNoNumber`: confirmar sin líneas es `projects.charge.empty`; la siguiente prefactura es la 1.

**Paso 8. Completar la cuenta (CA-7, CA-8).** Pruebas:

- `ProjectPreInvoicesApiTests.ChoosingTheAccountCompletesTheOnesThatLackedIt`: dos prefacturas sin cuenta, una ya aceptada; al elegirla, la `Generated` la trae con el mismo número y la aceptada sigue en `null`. Cambiar después la cuenta no mueve la primera.
- `UpdateProjectBillingSettingsHandlerTests.SavingTheSameAccountStillCompletesAMissingOne`: la versión de los ajustes no sube y la prefactura queda con cuenta.

### Bloque 3 — Las rutas y los documentos

**Paso 9. Generar, responder y anular (CA-2, CA-3, CA-4, CA-5, CA-6).** Pruebas:

- `RespondProjectPreInvoiceValidatorTests`: `ChangesRequested` sin comentario o en blanco, `comment`; 501 caracteres o un carácter nulo, `comment`; `Accepted` sin comentario pasa; `answer` nulo, `"1"`, `"accepted"` o `"Voided"`, `answer`.
- `ProjectPreInvoicesApiTests.AcceptingOpensTheInvoice`: facturar antes es 422 `projects.charge.pre_invoice_not_accepted`; aceptar da `Accepted`, `respondedBy` `Member`, `respondedAt` y acciones `["Void", "VoidPreInvoice", "Invoice"]`; facturar da 200 e `Invoiced`, y anular la prefactura después es `projects.pre_invoice.closed`. La auditoría de `projects.pre_invoice.responded` tiene como actor a quien llamó.
- `….AskingForChangesNeedsAnotherNumber`: `ChangesRequested` con su comentario y acciones `["Void", "GeneratePreInvoice"]`; generar da la 2 `Generated`; un cobro de **otro** proyecto de la empresa recibe la 3.
- `….VoidingTheChargeVoidsItsPreInvoice`: `Voided`, y marcar otra vez el hito trae una prefactura nueva.
- `….TurningTheOptionOnDoesNotTouchWhatWasThere`: tres cobros anteriores: el facturado y el pagado siguen igual, con sus acciones, y se paga el primero; el listo ofrece `GeneratePreInvoice`, no `Invoice`, y se genera a mano.
- `….TurningTheOptionOffLetsItInvoice`: con una `Generated`, facturar da 200.
- `….TheVersionOfTheChargeIsRequired`: en las tres rutas, sin `If-Match` 428 y con uno viejo 412; `….WithoutThePermissionOrFromAnotherCompanyItIs403`; un cobro de otro proyecto, 404 `projects.charge.not_found`.
- `ProjectPreInvoiceHandlerTests.TheErrorsComeInTheOrderOfTheContract` y `ARejectedChangeIsNotAudited`.

**Paso 10. Documentos.** `README.md` y la regla. Se comprueba con `ProjectsLayerTests`, `MultiReplicaInventoryTests`, `ValidationErrorKeyTests` y `.\scripts\test-feature.ps1 -DryRun`; el gate lo corre la sesión que cierra la rama.

| Criterio | Prueba principal | Pasos |
| --- | --- | --- |
| CA-1 | `MarkingAMilestoneOrTheSupportGeneratesItsPreInvoice`, `TheMilestoneOfTheDayIsBornWithItsPreInvoice`, `ConfirmingHoursGeneratesItsPreInvoice` | 6, 7 |
| CA-2 | `WithTheOptionOnOnlyAnAcceptedPreInvoiceIsInvoiced`, `AcceptingOpensTheInvoice` | 2, 9 |
| CA-3 | `AskingForChangesNeedsAnotherNumber`, `TheNumberIsConsecutiveInTheCompanyAndReturnsIfNotCommitted` | 1, 4, 9 |
| CA-4 | `VoidingTheChargeVoidsItsLivePreInvoice`, `VoidingTheChargeVoidsItsPreInvoice` | 1, 9 |
| CA-5 | `TheResponderIsKept`, `AcceptingOpensTheInvoice` | 1, 9 |
| CA-6 | `AnAlreadyInvoicedChargeIsCorrectedWithTheOptionOn`, `TurningTheOptionOnDoesNotTouchWhatWasThere` | 2, 9 |
| CA-7 | `WithoutAnAccountThePreInvoiceSaysSo`, `ChoosingTheAccountCompletesTheOnesThatLackedIt` | 1, 6, 8 |
| CA-8 | `AQuotationWithoutAccountTakesOneOfItsCompany`, `AQuotedProjectKeepsTheCompanyOfItsQuotation` | 5, 8 |

## 7. Atajos prohibidos

- Comprobar la aceptación en el handler, el endpoint o el composer en vez de en `ProjectCharge.CanInvoice`.
- Generar la prefactura después del commit del cobro, o sólo en los caminos con petición y olvidar el proceso por fecha.
- Copiar el SQL del contador en vez de compartirlo, o pedir el número sin transacción o con `MAX`.
- Pedir el contador de prefacturas antes que el de cobros en los caminos que toman los dos.
- Gastar un número con la opción apagada.
- Escribir la prefactura por SQL o `ExecuteUpdate`, sin subir la `Version` del cobro.
- Leer un cobro para cambiarlo sin sus prefacturas: anularlo dejaría una vigente.
- Poner `false` por defecto a `preInvoiceRequired` para no tocar las llamadas existentes.
- Mostrar la cuenta de los ajustes cuando la prefactura guardó `null`, en vez de completarla al guardarlos.
- Tratar `preInvoiceEnabled` ausente como `false`.
- Crear `sent_at`, un método para enviar, el PDF o el enlace público.
- Capturar un índice por `SqlState` o en Application.
- Probar las carreras o el consecutivo con dobles: van contra Postgres.
- Relajar `TheErrorsComeInTheOrderOfTheContract` en vez de cambiar su caso.

Ningún atajo está aprobado en la tarjeta.

## 8. Lo que queda al criterio del implementador

- Los nombres de variables y ayudantes privados, y cómo `ProjectNumberCounter` arma el SQL, mientras el nombre de la tabla sea una constante y nunca un dato de fuera.
- Cómo comparten código generar, responder y anular en `ProjectChargeWriter`, mientras usen `FindExpectedAsync` y el mismo `SaveChanges` que la auditoría.
- Los textos en inglés de los errores y en español de las validaciones, en el estilo de los vecinos y tuteando.
- Los ayudantes de siembra y el orden de las propiedades nuevas en los DTO, mientras los nombres sean los del contrato.

Risk: medio. Cambia el paso a facturar y suma una escritura a los cuatro caminos que dejan listo un cobro. Lo mitiga que la opción nace apagada: sin activarla, las respuestas sólo ganan campos y las pruebas de cobros siguen en verde con los mismos valores.
