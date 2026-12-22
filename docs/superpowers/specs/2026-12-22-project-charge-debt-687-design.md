# Proyectos: limpiezas menores de la factura a mano y el pago de un cobro

Tarjeta 687 (Trello, `[backend]`). Viene de la 635 (<https://trello.com/c/sLAKhgi9>). Rama `chore/project-charge-debt-687`, desde `develop`
`8eb12518c`.

Risk: bajo. Una regla de validación nueva sobre campos que ya se validan y dos refactors dentro de Projects. No cambian rutas, permisos,
códigos de error, claves del 422, el JSON ni la base.

**DECISIONES ABIERTAS:** ninguna.

## 1. Qué y por qué

Criterios de aceptación, copiados de la tarjeta y numerados para citarlos en `Pasos`:

- **CA-1.** Un `number`, `note` o `reason` con `\u0000` responde 422 `validation.failed` con el mapa `errors`, con prueba, y la clave nueva en
  `ValidationErrorKeys.snapshot.txt` si aplica.
- **CA-2.** `ActionsOf` no repite las reglas de estado y origen del agregado, con la prueba de acciones por estado en verde.
- **CA-3.** Las firmas del writer agrupan los cuatro datos comunes y las pruebas siguen en verde.

Prototipo: ninguno
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: API

(`API` porque CA-1 cambia lo que ve quien llama: un 500 pasa a 422. Las pruebas de Projects ya dejan el `.json` al pasar `evidenceFile` a
`ProjectsApiHarness.SendAsync`. CA-2 y CA-3 no se ven desde afuera y no dejan evidencia.)

Lo que hay hoy en el código:

| CA | Estado verificado |
|---|---|
| CA-1 | `SetProjectChargeInvoiceValidator`, `SetProjectChargePaymentValidator` y `ProjectWriteRules.ChargeReason` sólo miran vacío y largo. PostgreSQL no guarda el carácter NUL en un texto: el guardado falla. |
| CA-1, clave | No aplica: `number`, `note` y `reason` ya están en el snapshot, que lleva una línea por `RuleFor`, no por comprobación. El snapshot no cambia. |
| CA-2 | `ProjectChargeComposer.ActionsOf` hace `switch (charge.Status)` y mira `InvoiceSource == Electronic`; `ProjectCharge` decide lo mismo en cinco métodos y en `EnsureManualInvoice`. |
| CA-3 | Cinco métodos públicos de `ProjectChargeWriter` y `ChangeChargeAsync` reciben sueltos `tenantId, project, chargeId, expectedVersion`. |

`ChargeReason` lo usan tres validadores: anular (`VoidProjectChargeValidator`, en sus dos rutas), quitar la factura
(`RemoveProjectChargeInvoiceValidator`) y quitar la exigencia del anticipo (`WaiveProjectAdvanceValidator`, tarjeta 638). Los tres quedan
corregidos, también el tercero, que la tarjeta no nombra y tiene el mismo hueco.

## 2. Diseño

| Pieza | Capa | Qué es |
|---|---|---|
| `ProjectWriteRules.WithoutNullCharacter` | Application | Extensión de regla: rechaza `'\0'` con el mensaje que recibe |
| `ProjectCharge.CanVoid` y las otras siete | Domain | Lo que el cobro permite, leído por sus métodos y por el composer |
| `ProjectChargeReference` | Application | `internal sealed record` con los cuatro datos comunes |

### El carácter NUL (CA-1)

`WithoutNullCharacter<T>(this IRuleBuilder<T, string?> rule, string message)` devuelve `IRuleBuilderOptions<T, string?>`. Es un `Must` que deja
pasar `null` y comprueba `Contains('\0', StringComparison.Ordinal)` sobre el texto **sin recortar**. Se encadena al final de la regla que ya
existe, nunca en un `RuleFor` aparte: ese agregaría una línea al snapshot.

| Dónde | Clave | Mensaje |
|---|---|---|
| `SetProjectChargeInvoiceValidator` | `number` | «El número de la factura tiene un carácter no permitido.» |
| `SetProjectChargePaymentValidator` | `note` | «La nota tiene un carácter no permitido.» |
| `ProjectWriteRules.ChargeReason` | `reason` | «El motivo tiene un carácter no permitido.» |

El texto es el de `EmployeeInputsRequestValidator` («La nota tiene un carácter no permitido.»). No se usa «no puede llevar caracteres de
control», que también existe en Payroll: aquí un salto de línea es un carácter de control y sigue siendo válido.

En `note`, el `.When(request => request.Note is not null)` que ya existe cubre sólo lo que va antes de él. La comprobación nueva va después de
su `WithMessage` y no lo necesita, porque deja pasar `null`.

### Lo que el cobro permite (CA-2)

`ProjectCharge` declara una propiedad de sólo lectura por acción:

| Propiedad | Regla | Acción |
|---|---|---|
| `CanVoid` | `Status` es `Confirmed` | `Void` |
| `CanInvoice` | `Status` es `Confirmed` | `Invoice` |
| `CanEditInvoice` | `Status` es `Invoiced` y `InvoiceSource` no es `Electronic` | `EditInvoice` |
| `CanRemoveInvoice` | `CanEditInvoice` | `RemoveInvoice` |
| `CanMarkPaid` | `Status` es `Invoiced` | `MarkPaid` |
| `CanEditPayment` | `Status` es `Paid` | `EditPayment` |
| `CanRemovePayment` | `CanEditPayment` | `RemovePayment` |
| `CanChargeAgain` | `Status` es `Voided` | `Charge`, si es el más reciente |

**Los métodos usan esas mismas propiedades para decidir si pasan.** El estado sólo se vuelve a mirar para elegir **qué error** dar:

- `Void`: sin `CanVoid`, lanza el error de hoy según el estado, con el `InvalidOperationException` del borrador.
- `SetInvoice`: sin `CanInvoice` ni `CanEditInvoice`, lanza `paid`, `invoice_electronic` o `not_confirmed`. Con `CanEditInvoice` y los mismos
  valores, devuelve `false`.
- `RemoveInvoice`: sin `CanRemoveInvoice`, lanza `paid`, `invoice_electronic` o `not_invoiced`.
- `SetPayment`: sin `CanMarkPaid` ni `CanEditPayment`, lanza `not_invoiced`, antes de mirar la fecha. Con `CanEditPayment` y los mismos
  valores, devuelve `false`.
- `RemovePayment`: con `CanMarkPaid` (facturado y sin pago) devuelve `false`; sin eso ni `CanRemovePayment`, lanza `not_invoiced`.

`EnsureManualInvoice` desaparece: su condición queda en `CanEditInvoice` y su error, en la elección del error. Se conservan los códigos, los
mensajes, el orden (pagado antes que electrónica) y que los argumentos se normalizan antes de mirar el estado.

`RemovePayment` acepta un cobro facturado sin pago (200 sin cambios), pero la acción no se ofrece ahí, igual que hoy. `CanRemovePayment` dice
que hay un pago que quitar.

`ActionsOf` queda como una lista de `if (charge.CanX)` que agrega el nombre, en este orden: `Void`, `Invoice`, `EditInvoice`, `RemoveInvoice`,
`MarkPaid`, `EditPayment`, `RemovePayment`, `Charge`. Ese orden da las mismas listas de D-16 del spec 635. Que el cobro sea **el más reciente**
de su hito o del soporte sigue en el composer: necesita los demás cobros, que el agregado no conoce. `ProjectChargeWriter.CreateUnderLockAsync`
también usa `CanChargeAgain` donde hoy compara con `Voided`, para que ofrecer `Charge` y aceptarlo salgan de la misma regla.

`ProjectsDbContext` ignora las ocho propiedades, como ya hace con `Total`. No hay columnas ni migración.

### Los cuatro datos comunes (CA-3)

`internal sealed record ProjectChargeReference(Guid TenantId, Project Project, Guid ChargeId, long ExpectedVersion)`, en `ProjectCharges.cs`:
el cobro que se va a cambiar y la versión que leyó el cliente. Es el primer parámetro de `VoidChargeAsync`, `SetInvoiceAsync`,
`RemoveInvoiceAsync`, `SetPaymentAsync`, `RemovePaymentAsync` y `ChangeChargeAsync`, que baja de 8 parámetros a 5. Los cinco primeros pasan de
`public` a `internal`, como `MarkAsync` y `VoidMilestoneAsync` desde la 685: sólo los llaman los handlers del mismo ensamblado, y un método
público no puede recibir un tipo interno (`CS0051`). `ProjectChargeWriter` sigue `public`, porque Bootstrapper lo registra.

`MarkAsync`, `VoidMilestoneAsync` y `CreateUnderLockAsync` no cambian: ahí el cobro todavía no existe, así que no hay id ni versión.

### Descartado

- **Copiar el `Must` en los tres sitios (el camino corto).** Triplica la misma condición.
- **Quitar el NUL en silencio.** Cambia lo que escribió la persona sin decírselo.
- **Traducir el error de PostgreSQL a 422 en `ProjectsUnitOfWork`.** No sabe qué campo lo trae, y el formulario necesita la clave.
- **Rechazar todo carácter de control.** Prohibiría el salto de línea en la nota y el motivo, que hoy se aceptan.
- **Repetir la comprobación en `ProjectCharge`.** El precedente de Payroll la deja sólo en el validador, y todo texto llega por él.
- **Una prueba que compare el `switch` del composer con el agregado (el camino corto de CA-2).** Avisa del desfase, pero deja dos reglas.
- **Que el composer llame al método y atrape la excepción.** Cambia el cobro para preguntar, y usa excepciones como condición.
- **Mover `ProjectChargeAction` al dominio y devolver ahí la lista.** Los nombres son contrato de la pantalla; el agregado dice si se puede.
- **Sólo `CanSetInvoice` y `CanSetPayment`.** El composer tendría que mirar el estado para distinguir marcar de corregir.
- **Dejar `ProjectChargeReference` público y no tocar la visibilidad.** Expone un tipo que nadie de afuera usa.
- **Pasar el comando entero al writer.** Cada ruta tiene el suyo y ninguno lleva el `Project` ya cargado.

**Fuera de alcance.** Otros textos de Projects (`ProjectWriteRules.ProjectName`, por ejemplo) tampoco rechazan el NUL. La tarjeta nombra tres
campos y no se extiende a los demás; si se quiere, es otra tarjeta y puede usar `WithoutNullCharacter`.

## 3. Código a imitar

| Pieza | Archivo |
|---|---|
| Rechazo del NUL en una cadena de `Must` | `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestValidators.cs` (`LeaveRequestRejectRequestValidator`) |
| Texto del mensaje | `src/Modules/Payroll/Modules.Payroll.Application/PayrollInputsValidators.cs` (`AddNoteFailure`) |
| Extensión de regla compartida | `src/Modules/Projects/Modules.Projects.Application/ProjectWriteRules.cs` (`ChargeReason`) |
| Propiedades `Can…` que el método también usa | `src/Modules/Messaging/Modules.Messaging.Domain/ScheduledMessage.cs` (`CanEdit`, `CanCancel`, `RequireStatus`) |
| Ignorar esas propiedades en EF | `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessagingDbContext.cs` (`scheduled.Ignore`) |
| Record interno que recibe el writer | `src/Modules/Projects/Modules.Projects.Application/ProjectCharges.cs` (`ProjectChargeTarget`) |
| Prueba unitaria del NUL | `tests/Modules/Payroll/Modules.Payroll.UnitTests/EmployeeInputsRequestValidatorTests.cs` |
| Prueba HTTP de un 422 por campo, con evidencia | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectChargeInvoicePaymentApiTests.cs` (`InvalidInvoiceAndPaymentBodiesAre422InTheirField`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: texto libre lleva validador, que da el campo; ningún status se arma a mano en un handler; las
  capas las verifica `tests/ArchitectureTests/`.
- `CLAUDE.md` § Reglas duras: TDD con evidencia literal de RED y GREEN; no inventar; el `Up` de una migración nunca borra datos (aquí no hay
  migración).
- `CLAUDE.md` § Cómo se escriben los mensajes: español colombiano, tuteando; las excepciones, en inglés como las de hoy.
- `CLAUDE.md` § Verificación: el implementador corre sólo pruebas filtradas por nombre, nunca el gate; en Windows, la integración lleva
  `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `CLAUDE.md` § Gotchas generales: los `.cs` se editan con la herramienta de edición, no con PowerShell.
- `.claude/rules/projects.md`: el origen de la factura decide qué se toca a mano y el pago se mira antes que el origen; marcar toma el candado
  del consecutivo antes de leer el cobro; el motivo no viaja a la auditoría.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica se prueba con unitarias; Postgres, sólo para lo que toca la base o el HTTP.
- `docs/glosario.md`: **Cobro** (`ProjectCharge`). No hay términos nuevos.

## 5. Archivos

No se crea ningún archivo. Modificar:

| Archivo | Responsabilidad |
|---|---|
| `src/Modules/Projects/Modules.Projects.Application/ProjectWriteRules.cs` | `WithoutNullCharacter`, y su uso en `ChargeReason` |
| `src/Modules/Projects/Modules.Projects.Application/ProjectChargeInvoicePayment.cs` | La regla en `number` y `note`; sus cuatro handlers arman `ProjectChargeReference` |
| `src/Modules/Projects/Modules.Projects.Domain/ProjectCharge.cs` | Las ocho propiedades `Can…`, usadas por los cinco métodos; sale `EnsureManualInvoice` |
| `src/Modules/Projects/Modules.Projects.Application/ProjectChargeComposer.cs` | `ActionsOf` sólo nombra lo que el cobro permite |
| `src/Modules/Projects/Modules.Projects.Application/ProjectCharges.cs` | `ProjectChargeReference`, las firmas del writer, el handler de anular y `CanChargeAgain` en `CreateUnderLockAsync` |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsDbContext.cs` | `Ignore` de las ocho propiedades |
| `.claude/rules/projects.md` | Una regla: qué permite un cobro lo dicen sus `Can…`, y el composer no mira el estado |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectChargeInvoicePaymentValidatorTests.cs` | El NUL en `number`, en `note` y en el motivo de quitar la factura |
| `tests/Modules/Projects/Modules.Projects.UnitTests/VoidProjectChargeValidatorTests.cs` | El NUL en el motivo de anular |
| `tests/Modules/Projects/Modules.Projects.UnitTests/WaiveProjectAdvanceValidatorTests.cs` | El NUL en el motivo de quitar la exigencia |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectChargeTests.cs` | Lo que el cobro permite en cada estado |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectChargeInvoicePaymentApiTests.cs` | El 422 del NUL por HTTP, con evidencia |

No cambian `ValidationErrorKeys.snapshot.txt`, los DTO, los endpoints, Bootstrapper ni las migraciones.

## 6. Pasos

Dos bloques, un solo implementador y un commit por paso.

### Bloque A: el carácter NUL

1. **Rechazar el NUL (CA-1).** Primero la prueba HTTP, en `ProjectChargeInvoicePaymentApiTests`: `ANullCharacterIs422InItsField`. Con
   `OpenWithClockAsync` y `OpenChargeAsync`, manda en este orden, para que cada petición llegue hoy al guardado:

   | Petición | Cuerpo | Clave | Evidencia |
   |---|---|---|---|
   | `POST …/charges/{id}/void`, versión 1 | `reason` = `"Se marcó\u0000por error"` | `reason` | `projects_charge_void_reason_null_character.json` |
   | `PUT …/invoice`, versión 1 | `number` = `"FV-\u00001024"` | `number` | `projects_charge_invoice_number_null_character.json` |
   | `PUT …/invoice` válida, versión 1 | `FV-1024` | 200 | |
   | `DELETE …/invoice`, versión 2 | `reason` = `"Número\u0000mal digitado"` | `reason` | `projects_charge_invoice_remove_reason_null_character.json` |
   | `PUT …/payment`, versión 2 | `note` = `"Transfe\u0000rencia"` | `note` | `projects_charge_payment_note_null_character.json` |

   Afirma en las cuatro inválidas 422, `validation.failed` y la clave en `errors`; al final, el cobro sigue `Invoiced`, en la versión 2, con
   factura `FV-1024` y sin pago. RED esperado: 500 en las cuatro. Si alguna no da 500, se dice con su salida literal antes de seguir.

   Después las unitarias, cada una con el campo y el mensaje exactos de la tabla de `Diseño`:
   - `ANullCharacterFailsInNumber`, `ANullCharacterFailsInNote` y `ANullCharacterFailsInTheReasonOfRemovingTheInvoice`. La de la nota afirma
     también que una nota `null` y una con salto de línea son válidas.
   - `ANullCharacterFailsInReason`, en `VoidProjectChargeValidatorTests` y en `WaiveProjectAdvanceValidatorTests`.

   Cambio: `WithoutNullCharacter` y su uso en los tres sitios. `EveryValidatorRuleKeepsItsHttpKey` sigue en verde sin tocar el snapshot.
   Commit: `fix(projects): reject the null character in charge texts (687)`.

### Bloque B: las reglas en el agregado y las firmas

2. **El cobro dice qué permite (CA-2).** Prueba, en `ProjectChargeTests`: `TheChargeSaysWhatItAllowsInEachState`. Lleva cobros reales a
   `Confirmed`, `Invoiced` a mano, `Paid` y `Voided`, y compara las ocho propiedades con literales escritos en la prueba. RED: no compila. El
   borrador y la factura electrónica no se pueden crear todavía con el agregado; la electrónica la cubre por HTTP
   `AnElectronicInvoiceIsNotTouchedByHand`, y del borrador se dice en el cierre que queda sin prueba, como hoy.

   Cambio: las ocho propiedades, sus `Ignore` y los cinco métodos decidiendo con ellas. Siguen en verde, sin tocarlas, el resto de
   `ProjectChargeTests` y `ProjectChargeInvoicePaymentTests`, que fijan los códigos y el orden de los errores.
   Commit: `refactor(projects): let the charge say what it allows (687)`.
3. **El composer sólo nombra (CA-2).** Es un refactor: no hay comportamiento nuevo ni RED. Lo protegen, sin tocarlas y en verde antes y
   después, `TheAllowedActionsFollowEachState` (`ProjectBillingHandlerTests`, las listas por estado, en orden) y
   `AnElectronicInvoiceIsNotTouchedByHand` (`["MarkPaid"]` con factura electrónica). Para demostrar que protegen, se cambia a mano
   `CanEditInvoice` por `false`, se ve el rojo de la primera y se deshace; la rotura no se commitea.

   Cambio: `ActionsOf`, `CanChargeAgain` en `CreateUnderLockAsync` y la regla en `.claude/rules/projects.md`. En `ProjectChargeComposer.cs` no
   queda ninguna mención de `ProjectChargeStatus` ni de `ProjectInvoiceSource`.
   Commit: `refactor(projects): name the charge actions from the aggregate (687)`.
4. **Los cuatro datos comunes (CA-3).** También es un refactor sin RED de comportamiento. Lo protegen, sin tocarlas, `ProjectChargesHandlerTests` y
   `ProjectChargeInvoicePaymentHandlerTests`, que entran por los handlers: versión vieja 412, cobro inexistente 404 y los cambios guardados.

   Cambio: `ProjectChargeReference`, las seis firmas y los cinco handlers que las llaman. Compila `src/Api`, que incluye Bootstrapper.
   Commit: `refactor(projects): group the charge reference in the writer (687)`.

Las corridas, en PowerShell, desde el worktree y en primer plano:

```powershell
$env:Seed__Enabled = "false"
dotnet build src/Api/Api.csproj
dotnet test tests/Modules/Projects/Modules.Projects.UnitTests --filter "FullyQualifiedName~ProjectCharge|FullyQualifiedName~ProjectBillingHandlerTests|FullyQualifiedName~WaiveProjectAdvanceValidatorTests"
dotnet test tests/ArchitectureTests/ArchitectureTests --filter "FullyQualifiedName~ValidationErrorKeyTests"
dotnet test tests/Modules/Projects/Modules.Projects.IntegrationTests -e DOCKER_HOST=npipe://./pipe/kiri --filter "FullyQualifiedName~ProjectChargeInvoicePaymentApiTests.ANullCharacterIs422InItsField|FullyQualifiedName~ProjectChargeInvoicePaymentApiTests.AnElectronicInvoiceIsNotTouchedByHand"
```

Al final del bloque B corren una vez las clases `ProjectChargeInvoicePaymentApiTests` y `ProjectChargesApiTests` completas.

Cobertura: CA-1 en el paso 1; CA-2 en 2 y 3; CA-3 en 4.

## 7. Atajos prohibidos

- Copiar el `Contains('\0')` en cada validador, o quitar el carácter del texto en vez de rechazarlo.
- Atrapar el error de PostgreSQL y devolverlo como 422.
- Un `RuleFor` aparte para el NUL, o editar el snapshot de claves para que pase.
- Agregar las `Can…` y dejar los métodos del agregado con su propio `switch` de permiso: son otra vez dos reglas.
- Dejar en `ActionsOf` una comparación con `Status` o con `InvoiceSource`, también escrita de otra forma (`InvoiceNumber is null`).
- Cambiar un código, un mensaje o el orden de los errores para que el refactor quede más corto.
- Tocar las pruebas de los pasos 3 y 4 para que pasen, o reportarlas como RED y GREEN de algo nuevo.
- Calcular el valor esperado de una `Can…` a partir del estado: los esperados son literales.
- Fijar `InvoiceSource` por reflexión en una unitaria.
- Una prueba que afirme la forma de `ProjectChargeReference` o cuántas veces se llama al writer.
- Mover la lectura del cobro antes del candado al tocar `CreateUnderLockAsync`.
- Evidencia tomada a mano, o datos reales en un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- Cómo se elige el error cuando no se permite: un método privado por operación o un `switch` dentro de cada una.
- La forma de `ActionsOf` (lista con `if` o expresión de colección), mientras conserve el orden.
- Si `TheChargeSaysWhatItAllowsInEachState` es un `Fact` con cuatro casos o una `Theory`.
- Los textos de ejemplo con NUL en las unitarias.
- La redacción de los comentarios XML que cambian y de la regla en `.claude/rules/projects.md`.
