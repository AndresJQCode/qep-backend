# Banco del catálogo en el pago del empleado y en su importación

Tarjeta: Trello `ZX0PQADv` (<https://trello.com/c/ZX0PQADv>), «[backend] Banco del catálogo en el pago del empleado y en su
importación». Rebanada 2 de 3. Rama: `feature/employee-bank-code` (desde la rebanada 1 ya mergeada, `54d77ac26`). Contrato
aprobado por el owner el 2026-12-13 (en la tarjeta). Habilita <https://trello.com/c/BlTAq6vJ>. Migración: **aditiva** (una
columna nula en `hr.employees` y un `UPDATE` que sólo llena esa columna).

Evidencia: API

## 1. Qué y por qué

Pedido literal de la tarjeta:

> El pago del empleado guarda `bankCode` del catálogo; hoy el banco es texto libre y el archivo plano necesita el código.

Contrato aprobado (copia de la tarjeta):

- **Rutas:** las de Hr que ya existen (`POST /api/v1/tenants/{tenantId}/hr/employees` y
  `PUT /api/v1/tenants/{tenantId}/hr/employees/{id}/payment`, más la importación). El catálogo es
  `GET /api/v1/tenants/{tenantId}/banks` (rebanada 1, merge `54d77ac26`: `BuildingBlocks.Domain/Banking/BankCatalog.cs`, spec
  `docs/superpowers/specs/2026-12-13-bank-catalog-design.md`).
- **Campos:** `PaymentRequest` y `PaymentDto` suman `bankCode` (string, `null` = sin enlazar). Con `bankCode`, el `bankName` lo
  pone el catálogo.
- **Errores:** `bankCode` desconocido → `422 validation.failed` en `bankCode`; en el Excel, banco fuera del catálogo →
  `hr.import.row.bank_unknown` en la fila.
- **Lo que no cambia:** sin `bankCode` la API sigue aceptando `bankName` (frontend actual) y lo enlaza si coincide exacto; no se
  borra ningún texto; `PaymentMethod` y sus reglas.
- **Migración:** columna nueva nula, llena sólo por coincidencia exacta del nombre.

Criterios de aceptación (de la tarjeta):

- **CA-1.** Crear o editar un empleado con `bankCode` lo guarda y devuelve.
- **CA-2.** El Excel con un banco del catálogo lo enlaza; con uno desconocido la fila da `hr.import.row.bank_unknown`.
- **CA-3.** La migración enlaza las coincidencias exactas y deja intacto lo demás.

Fuera de esta rebanada: archivo plano (rebanada 3).

Prototipo: ninguno.
Necesidad: <https://trello.com/c/lzGwUQTe>.

### Lo que el contrato no fija y este spec decide (se registra en el comentario de cierre)

1. **Clave del 422 en el alta.** En `PUT .../payment` el cuerpo es el `PaymentRequest`, así que la clave es `bankCode`. En el
   alta el pago viaja anidado (`CreateEmployeeRequest.Payment`), y la clave es `payment.bankCode`, igual que hoy
   `payment.bankName` (`ValidationErrorKeys.snapshot.txt`, líneas de `CreateEmployeeRequestValidator`). Es el mismo campo.
2. **«Coincide exacto» en la API** = sin distinguir mayúsculas ni espacios de borde, el mismo criterio que la migración de la
   rebanada 1 (`lower(btrim(bank_name)) = lower(name)`). Sin tildes no cuenta: «Banco de Bogota» no enlaza.
3. **Al enlazar, el nombre pasa a ser el del catálogo** (`"bancolombia"` → `"Bancolombia"`), en la API y en el Excel: es la
   regla del contrato «con `bankCode`, el `bankName` lo pone el catálogo», y la misma que aplica Companies
   (`CompanyBankAccount.Normalized`). Es la normalización de un dato que llega, no el borrado de uno guardado: la migración no
   toca `bank_name`.
4. **En el Excel el banco se compara como el resto de las listas de la hoja,** sin mayúsculas ni tildes (`HrText.Fold`, como
   `HrLabels.TryParse`): la hoja ya trae la lista desplegable «Bancos», y un «Banco de Bogota» tecleado a mano es el mismo
   banco de la lista. La columna `BANCO` deja de aceptar texto libre: fuera del catálogo es `bank_unknown` (contrato).
5. **`bankCode` en blanco (`""`, `"  "`) es «sin enlazar»,** como todo texto de Hr (`HrText.Clean`).
6. **El historial de actividad no suma un campo `bankCode`.** Enlazar o cambiar de banco siempre cambia `bankName` (el nombre
   enlazado es el del catálogo y un texto libre nunca coincide con él, porque coincidir lo enlazaría), así que `bankName` ya
   deja el rastro. Un campo nuevo en `changes` obligaría además a la pantalla del historial a conocerlo.

## 2. Diseño

Términos (de la tarjeta; `docs/glosario.md` ya lo tiene desde la rebanada 1):

- **Catálogo de bancos** (`BankCatalog`): Lista de bancos con su código de compensación.

Piezas (repo `qep-backend`):

| Pieza | Capa / módulo | Patrón | Término → nombre en código |
| --- | --- | --- | --- |
| Búsqueda por nombre en el catálogo | `BuildingBlocks.Domain/Banking` | método estático del catálogo compartido, junto a `Find` | `BankCatalog.FindByName(string?)` (recorta, `StringComparison.OrdinalIgnoreCase`) |
| Pago con código | `Modules.Hr.Domain` | value object (`PaymentDetails`) con fábrica que aplica el invariante, como `CompanyBankAccount.Normalized` | `PaymentDetails` suma `string? BankCode = null` (posicional final con default) y `static PaymentDetails BankTransfer(string? bankCode, string? bankName, BankAccountType? accountType, string? accountNumber)` |
| Columna en el agregado | `Modules.Hr.Domain` (`Employee`) | propiedad con `private set`, escrita sólo por `ApplyPayment` | `Employee.BankCode`; `Employee.Payment` la pasa al `PaymentDetails` |
| Contrato HTTP | `Modules.Hr.Application` | `PaymentRequest` y `PaymentDto` suman `string? BankCode` como último parámetro posicional (en el request, con `= null`, para no tocar las construcciones existentes, como `CompanyBankAccountPayload`) | — |
| Validación | `PaymentRequestValidator` | FluentValidation: `bankCode` desconocido → `ValidationException` → `422 validation.failed` con el mapa `errors` (`ApiExceptionHandler`) | — |
| Mapeo request → dominio | `EmployeeRules.ToPayment` | usa la fábrica `PaymentDetails.BankTransfer` para `BankTransfer`; `Other` como hoy | — |
| Respuesta | `EmployeeDetailComposer` | `PaymentDto` con `BankCode` (enmascarado con todo el pago sin `hr.contract.read`, como hoy) | — |
| Excel | `EmployeeImportRowParser.Payment()` | regla pura por fila, con código de fila `HrErrorCodes.ImportRow.BankUnknown` | `hr.import.row.bank_unknown`, campo `bankName` (el de la columna `BANCO`) |
| Plantilla | `ClosedXmlEmployeeImportTemplateBuilder` | una lista más en «Valores válidos» con validación de lista sobre `BANCO` | `HrImportColumns.ValuesTitles.Banks = "Bancos"`, valores `BankCatalog.All` (nombres, en su orden) |
| Persistencia | `Modules.Hr.Infrastructure` (`HrDbContext`) | columna `bank_code varchar(4) NULL` (`HasMaxLength(BankCatalog.BankCodeMaxLength)`); migración EF con `UPDATE` de llenado escrito a mano | migración `AddEmployeeBankCode` |

Reglas que fija este diseño:

- **Dónde vive el invariante.** En el dominio (`PaymentDetails.BankTransfer`): con código, `BankName` = nombre del catálogo;
  sin código, si `BankCatalog.FindByName(bankName)` encuentra el banco, se enlaza (código y nombre del catálogo); si no, queda
  `BankCode = null` y el nombre recortado tal cual. Un código desconocido en la fábrica lanza `ArgumentException`: los dos
  caminos que llegan (API y Excel) ya lo resolvieron antes (validador y parser), así que es un error de programación, no un
  422 de dominio con un código que el contrato no tiene.
- **El 422 lo da el validador, no el dominio.** El contrato pide `validation.failed` en `bankCode`; un `HrDomainException`
  saldría con otro código. En `PaymentRequestValidator`:
  - rama `BankTransfer`: `RuleFor(BankCode).Must(code => HrText.Clean(code) is null || BankCatalog.IsKnown(code))`
    («Elige un banco de la lista.»); `BankName` obligatorio y de hasta 80 **sólo cuando no hay `BankCode`**;
  - rama `Other`: `BankCode` nulo («Con «Otro» no se elige banco.»);
  - método nulo: la regla que exige los cuatro nulos suma `BankCode`.
- **Antes y después del historial salen de la fábrica:** `UpdateEmployeePaymentHandler` y `CreateEmployeeHandler` ya
  calculan `after` con `EmployeeRules.ToPayment` y lo pasan al agregado; como la fábrica normaliza antes, el `Diff` compara lo
  que se guarda. `ActivityChanges` no cambia (decisión 6 de §1).
- **BFF:** `bankCode` viaja siempre dentro de `payment` (`null` explícito si no está enlazado). La nota en `PaymentDto` dice
  por qué: el archivo plano y el selector de la pantalla trabajan con el código; el nombre se sigue mandando para dibujar sin
  cruzar con `/banks`.
- **Migración:** `UPDATE hr.employees SET bank_code = bank.code FROM (VALUES …31 pares congelados…) AS bank(code, name) WHERE
  employees.bank_code IS NULL AND employees.bank_name IS NOT NULL AND lower(btrim(employees.bank_name)) = lower(bank.name)`.
  Lista **congelada como literales** (copia de la de `20261213212527_AddCompanyBankCodeAndAccountType`), no lee
  `BankCatalog`. Sólo escribe la columna recién creada: no pisa ningún valor guardado y no toca `bank_name`. El `Down` suelta
  la columna.
- **Rollout (expand/contract):** aditiva. Un pod viejo no conoce `bank_code`; si en la ventana del rollout cambia el banco de un
  empleado ya enlazado, el código queda viejo hasta la próxima edición. Ventana corta, sin pérdida de datos; se registra.

Alternativas descartadas:

- *Camino corto: enlazar en `EmployeeRules.ToPayment` (Application) y dejar el dominio como bolsa de campos:* el invariante
  «con código, el nombre es el del catálogo» quedaría fuera del agregado y el Excel tendría que repetirlo; Companies lo puso en
  el dominio.
- *Validar el código en el dominio con un código propio (`hr.employee.bank_code_unknown`):* el contrato fija
  `validation.failed`, y un código nuevo sería inventado.
- *Agregar `bankCode` a `ActivityChanges.Diff`:* redundante con `bankName` (§1, decisión 6) y obliga a la pantalla del
  historial a conocer un campo más.
- *Excel con el mismo criterio que la API (sólo mayúsculas y espacios):* rompería la convención de la hoja, donde todas las
  listas se comparan sin tildes; la API no tiene lista desplegable y conserva el criterio de la migración.
- *Aceptar el código (`1007`) en la columna `BANCO`:* el contrato no lo pide y la plantilla ofrece nombres.
- *Una columna nueva `CÓDIGO DE BANCO` en la plantilla:* cambia los 35 encabezados (contrato de la plantilla) sin necesidad;
  el nombre del catálogo ya identifica el banco.
- *Llenar `bank_code` con coincidencia aproximada:* el contrato pide coincidencia exacta.

## 3. Código a imitar

| Pieza nueva | Imitar |
| --- | --- |
| `BankCatalog.FindByName` | `src/BuildingBlocks/BuildingBlocks.Domain/Banking/BankCatalog.cs` (`Find`: recorta y devuelve `null` en vacío) |
| `PaymentDetails.BankTransfer` | `src/Modules/Companies/Modules.Companies.Domain/CompanyBankAccount.cs` (`Normalized`: con código, nombre del catálogo) |
| `Employee.BankCode` | `src/Modules/Hr/Modules.Hr.Domain/Employee.cs` (`BankAccountNumber` y `ApplyPayment`) |
| Campo final con default en el request | `src/Modules/Companies/Modules.Companies.Application/CompaniesDtos.cs` (`CompanyBankAccountPayload.BankCode`) |
| Regla del validador | `src/Modules/Hr/Modules.Hr.Application/HrRequestValidators.cs` (`PaymentRequestValidator`, ramas `When`) |
| Código de fila | `src/Modules/Hr/Modules.Hr.Domain/HrErrorCodes.cs` (`ImportRow.BankAccountTypeInvalid`) |
| Lista de la plantilla | `src/Modules/Hr/Modules.Hr.Infrastructure/Excel/ClosedXmlEmployeeImportTemplateBuilder.cs` (`ValueList` de `BankAccountTypes`) |
| Columna en `HrDbContext` | `src/Modules/Hr/Modules.Hr.Infrastructure/Persistence/HrDbContext.cs` (`bank_account_number`) |
| Migración con SQL a mano | `src/Modules/Companies/Modules.Companies.Infrastructure/Persistence/Migrations/20261213212527_AddCompanyBankCodeAndAccountType.cs` |
| Prueba de migración | `tests/Modules/Companies/Modules.Companies.IntegrationTests/CompanyBankCodeMigrationTests.cs` |
| Prueba de API con evidencia | `tests/Modules/Hr/Modules.Hr.IntegrationTests/HrFileDownloadPermissionApiTests.cs` (`ApiEvidence.WriteAsync`) y `tests/Modules/Hr/Modules.Hr.IntegrationTests/EmployeeApiTests.cs` (`ThePaymentNeedsContractManageAndIfMatch`) |
| Pruebas del parser | `tests/Modules/Hr/Modules.Hr.UnitTests/EmployeeImportRowParserTests.cs` (`EachRuleReportsItsCodeAndField`) |
| Pruebas del validador | `tests/Modules/Hr/Modules.Hr.UnitTests/HrRequestValidatorsTests.cs` (`Failed`, `FailedHire`) |
| Pruebas del catálogo | `tests/Modules/Companies/Modules.Companies.UnitTests/BankCatalogTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: **el `Up` nunca borra datos** (aquí `ADD COLUMN` nula y un `UPDATE` que sólo llena la columna
  nueva, `WHERE bank_code IS NULL`); antes del merge se revisa el `Up` y se informa al owner. TDD con RED y GREEN literales. No
  inventar: ningún código de error fuera del contrato (`hr.import.row.bank_unknown` es el del contrato).
- `CLAUDE.md` § Convenciones del backend: BFF (motivo escrito en el DTO; `null` explícito); un caso de uso con texto libre
  lleva validador; ningún status armado a mano (`src/Api/ApiExceptionHandler.cs`); el 422 que marca un campo lleva `errors`.
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición, nunca `Set-Content`; `dotnet build` sin pipe;
  `Api.exe` corriendo bloquea; subagente con rutas absolutas del worktree y `git status --short` también en el checkout
  principal.
- `CLAUDE.md` § Cómo se escriben los mensajes: los mensajes nuevos del validador y del parser en español colombiano, tuteando.
- `.claude/rules/rrhh.md`: se carga al tocar Hr; ninguna de sus reglas se activa (no hay `document_file_id`, ni días de
  contrato, ni PDF).
- `.claude/rules/build-y-despliegue.md`: migración expand/contract (aditiva, §2 «Rollout»); se genera con
  `dotnet ef migrations add AddEmployeeBankCode --project src/Modules/Hr/Modules.Hr.Infrastructure --context HrDbContext -o Persistence/Migrations`.
- `.claude/rules/sql-entre-modulos.md`: ningún adaptador de Bootstrapper lee las columnas de banco de `hr.employees`
  (verificado: `HrUserReferenceProbe` sólo lee `member_id`; ningún `bank_name`/`bank_account_number` de Hr fuera del
  módulo). La columna nueva no crea esa dependencia.
- `.claude/rules/pruebas-y-entorno-local.md`: integración con Testcontainers, filtrada por nombre mientras se itera
  (`-e DOCKER_HOST=npipe://./pipe/kiri`).
- `tests/ArchitectureTests/`: `ValidationErrorKeyTests` exige sumar al snapshot `ValidationErrorKeys.snapshot.txt` las claves
  nuevas (`bankCode` en `PaymentRequestValidator` y `payment.bankCode` en `CreateEmployeeRequestValidator`); `HrLayerTests` en
  verde (Hr.Domain ya ve `BuildingBlocks.Domain.Banking`).
- `docs/evidencia.md` del plugin: evidencia sólo de pruebas automáticas, en `TestResults/evidencia/`, con datos de seed.

## 5. Archivos

Crear:

- `tests/Modules/Hr/Modules.Hr.UnitTests/PaymentDetailsTests.cs` — la fábrica `PaymentDetails.BankTransfer`.
- `tests/Modules/Hr/Modules.Hr.IntegrationTests/EmployeeBankCodeApiTests.cs` — alta y edición del pago con `bankCode`, 422 y
  compatibilidad con `bankName`, con evidencia.
- `tests/Modules/Hr/Modules.Hr.IntegrationTests/EmployeeBankCodeMigrationTests.cs` — CA-3.
- `src/Modules/Hr/Modules.Hr.Infrastructure/Persistence/Migrations/<timestamp>_AddEmployeeBankCode.cs` (+ `.Designer.cs`) —
  columna y `UPDATE` de llenado con la lista congelada.

Modificar:

- `src/BuildingBlocks/BuildingBlocks.Domain/Banking/BankCatalog.cs` — `FindByName`.
- `src/Modules/Hr/Modules.Hr.Domain/PaymentDetails.cs` — `BankCode` y la fábrica `BankTransfer`.
- `src/Modules/Hr/Modules.Hr.Domain/Employee.cs` — propiedad `BankCode`, `Payment` y `ApplyPayment`.
- `src/Modules/Hr/Modules.Hr.Domain/HrErrorCodes.cs` — `ImportRow.BankUnknown = "hr.import.row.bank_unknown"`.
- `src/Modules/Hr/Modules.Hr.Application/HrRequests.cs` — `PaymentRequest` con `BankCode`.
- `src/Modules/Hr/Modules.Hr.Application/HrDtos.cs` — `PaymentDto` con `BankCode` y la nota BFF.
- `src/Modules/Hr/Modules.Hr.Application/HrRequestValidators.cs` — reglas de `BankCode` y `BankName` condicional.
- `src/Modules/Hr/Modules.Hr.Application/EmployeeRules.cs` — `ToPayment` con la fábrica.
- `src/Modules/Hr/Modules.Hr.Application/EmployeeDetailComposer.cs` — `PaymentDto` con el código.
- `src/Modules/Hr/Modules.Hr.Application/EmployeeImportRowParser.cs` — banco por catálogo y `bank_unknown`.
- `src/Modules/Hr/Modules.Hr.Application/HrImportColumns.cs` — `ValuesTitles.Banks`.
- `src/Modules/Hr/Modules.Hr.Infrastructure/Excel/ClosedXmlEmployeeImportTemplateBuilder.cs` — lista «Bancos» sobre `BANCO`;
  el resumen de la clase dice que el catálogo de bancos también sale de ahí.
- `src/Modules/Hr/Modules.Hr.Infrastructure/Persistence/HrDbContext.cs` — mapeo de `bank_code`.
- `src/Modules/Hr/Modules.Hr.Infrastructure/Persistence/Migrations/HrDbContextModelSnapshot.cs` — regenerado por EF.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` — las claves nuevas.
- `tests/Modules/Companies/Modules.Companies.UnitTests/BankCatalogTests.cs` — casos de `FindByName` (es donde viven las del
  catálogo).
- `tests/Modules/Hr/Modules.Hr.UnitTests/EmployeeLifecycleTests.cs` — el agregado guarda y devuelve el código.
- `tests/Modules/Hr/Modules.Hr.UnitTests/HrRequestValidatorsTests.cs` — reglas de `BankCode`.
- `tests/Modules/Hr/Modules.Hr.UnitTests/EmployeeImportRowParserTests.cs` — enlace y `bank_unknown`; el caso
  `text_too_long`/`bankName` pasa a `bank_unknown` (un texto de 300 letras no está en el catálogo).
- `tests/Modules/Hr/Modules.Hr.IntegrationTests/EmployeeImportApiTests.cs` — lista «Bancos» de la plantilla y punta a punta del
  Excel, con evidencia.

## 6. Pasos

Dos bloques; cada paso es un commit. El RED que es fallo de compilación se evidencia con la salida del build, sin
contenedores. La integración se corre filtrada por nombre de prueba (`--filter "FullyQualifiedName~<Prueba>"`,
`-e DOCKER_HOST=npipe://./pipe/kiri`); el gate lo corre quien cierra la rama.

### Bloque 1 — catálogo por nombre, dominio y contrato de la API (CA-1)

1. **Búsqueda por nombre.** RED en `BankCatalogTests`:
   - `FindByNameIgnoresCaseAndEdgeSpaces` — `"  BANCOLOMBIA "` → código `"1007"`; `"banco de bogotá"` → `"1001"`.
   - `FindByNameIsExact` — `"Banco de Bogota"` (sin tilde), `"Bogotá"`, `"Bancolombia S.A."`, `""`, `"   "` y `null` → `null`.
   GREEN: `public static Bank? FindByName(string? name)` en `BankCatalog`.
2. **Fábrica del pago y agregado.** RED en `PaymentDetailsTests`:
   - `AKnownBankCodeTakesTheCatalogName` — `BankTransfer("1007", "lo que sea", Savings, "123")` → `BankCode` `"1007"`,
     `BankName` `"Bancolombia"`, `Method` `BankTransfer`, tipo y número intactos.
   - `ABankNameThatMatchesExactlyIsLinked` — `BankTransfer(null, " bancolombia ", Savings, "123")` → `"1007"` y `"Bancolombia"`.
   - `AFreeBankNameStaysUnlinked` — `BankTransfer(null, "  Banco de mi pueblo ", Savings, "123")` → `BankCode` `null`,
     `BankName` `"Banco de mi pueblo"`.
   - `ABlankBankCodeIsUnlinked` — `BankTransfer("  ", "Bancolombia", …)` → se comporta como sin código (`"1007"` por nombre).
   - `AnUnknownBankCodeIsAProgrammingError` — `BankTransfer("9999", null, …)` lanza `ArgumentException`.
   Y en `EmployeeLifecycleTests`: `SetPaymentKeepsTheBankCode` — `SetPayment(PaymentDetails.BankTransfer("1051", …))` →
   `employee.BankCode` `"1051"` y `employee.Payment!.BankCode` `"1051"`; luego `SetPayment(new PaymentDetails(Other, null,
   null, null))` → `BankCode` `null`.
   GREEN: `PaymentDetails` (campo y fábrica), `Employee` (propiedad, `Payment`, `ApplyPayment`). El RED es de compilación.
3. **Validador.** RED en `HrRequestValidatorsTests` (con `Failed`/`FailedHire`):
   - `AnUnknownBankCodeFailsOnBankCode` — `new PaymentRequest("BankTransfer", null, "Savings", "123", "9999")` →
     `["BankCode"]`.
   - `ABankCodeNeedsNoBankName` — `("BankTransfer", null, "Savings", "123", "1007")` → sin errores.
   - `WithoutABankCodeTheBankNameIsStillRequired` — `("BankTransfer", null, "Savings", "123")` → `["BankName"]`.
   - `OtherRejectsABankCode` — `("Other", null, null, null, "1007")` → `["BankCode"]`.
   - `NoMethodRejectsABankCode` — `(null, null, null, null, "1007")` → `["PaymentMethod"]` (la regla de los nulos).
   - `AnUnknownBankCodeFailsOnTheHire` — `FailedHire(Hire(payment: new PaymentRequest("BankTransfer", null, "Savings", "123",
     "9999")))` → `["Payment.BankCode"]`.
   GREEN: `PaymentRequest` con `string? BankCode = null`, reglas en `PaymentRequestValidator`, líneas nuevas en
   `ValidationErrorKeys.snapshot.txt` (correr `ValidationErrorKeyTests` filtrada para ver el RED y luego el GREEN).
4. **Contrato, mapeo y persistencia.** RED en `EmployeeBankCodeApiTests` (harness de Hr: `NewTenantAsync`, `SeedSetupAsync`,
   `HireBody`, `HireAsync`, `PutAsync`, `Version`, `EmployeeUrl`; la petición de la evidencia es `response.RequestMessage`):
   - `HireWithABankCodeStoresAndReturnsIt` — alta con `payment = { paymentMethod: "BankTransfer", bankCode: "1007",
     bankAccountType: "Savings", bankAccountNumber: "12345678901" }`, sin `bankName` → `201`, `employee.payment.bankCode`
     `"1007"`, `bankName` `"Bancolombia"`; el `GET` del detalle devuelve lo mismo. Deja
     `Employees_post_con_bank_code_devuelve_201.json`.
   - `UpdatingThePaymentWithABankCodeStoresAndReturnsIt` — `PUT .../payment` con `If-Match`, `bankCode` `"1051"`,
     `bankAccountType` `"Checking"`, sin `bankName` → `200` con `bankCode` `"1051"` y `bankName` `"Banco Davivienda"`; el `GET`
     posterior los trae. Deja `Employees_put_payment_con_bank_code_devuelve_200.json`.
   - `AnUnknownBankCodeIs422OnItsField` — `PUT .../payment` con `bankCode` `"9999"` → `422`, `code` `validation.failed`,
     `errors` con la clave `bankCode`; y un alta con el mismo pago → `422` con `payment.bankCode`. Deja
     `Employees_put_payment_bank_code_desconocido_devuelve_422.json` (el del `PUT`).
   - `ABankNameAloneIsLinkedWhenItMatchesExactly` — el cuerpo del frontend actual (sin `bankCode`), `bankName`
     `" bancolombia "` → `200`, `bankCode` `"1007"`, `bankName` `"Bancolombia"`. Deja
     `Employees_put_payment_solo_bank_name_enlaza_200.json`.
   - `AFreeBankNameStaysUnlinked` — `bankName` `"Banco de mi pueblo"` → `200`, `bankCode` `null` (presente en el JSON como
     `null`), `bankName` `"Banco de mi pueblo"`.
   GREEN: `EmployeeRules.ToPayment` con la fábrica, `PaymentDto` (+ nota BFF) y `EmployeeDetailComposer`, mapeo de `bank_code`
   en `HrDbContext` y migración `AddEmployeeBankCode` generada con `dotnet ef` (sólo la columna en este paso).

Al final del bloque 1: `ValidationErrorKeyTests` y `HrLayerTests` filtradas, y `EmployeeApiTests` y `EmployeeBankCodeApiTests`
completas una vez (las de pago existentes siguen en verde sin tocar).

### Bloque 2 — Excel y migración (CA-2, CA-3)

5. **Fila del Excel.** RED en `EmployeeImportRowParserTests`:
   - `ACatalogBankIsLinked` — `"MEDIO DE PAGO=Transferencia bancaria;BANCO=bancolombia;TIPO DE CUENTA=Ahorros;NÚMERO DE
     CUENTA=123"` → `Row.Payment.BankCode` `"1007"`, `BankName` `"Bancolombia"`; y con `BANCO=Banco de Bogota` (sin tilde) →
     `"1001"`, `"Banco de Bogotá"`.
   - `InlineData("bank_unknown", "bankName", "MEDIO DE PAGO=Transferencia bancaria;BANCO=Banco de mi pueblo;TIPO DE
     CUENTA=Ahorros;NÚMERO DE CUENTA=123")` en `EachRuleReportsItsCodeAndField`.
   - El caso existente `("text_too_long", "bankName", "…BANCO={long}…")` cambia a `("bank_unknown", "bankName", …)`.
   - `bank_incomplete` (sin banco) y `bank_not_allowed` (con «Otro») no cambian.
   GREEN: `HrErrorCodes.ImportRow.BankUnknown`; en `Payment()`, el banco se busca en `BankCatalog.All` comparando
   `HrText.Fold` de ambos lados; encontrado → `PaymentDetails.BankTransfer(bank.Code, …)`; no encontrado →
   `Error(BankUnknown, "bankName", "Elige un banco de la lista.")`. Se quita el `TooLong` del banco (todo nombre del catálogo
   cabe en 80).
6. **Plantilla y punta a punta del Excel.** RED en `EmployeeImportApiTests`:
   - `TheTemplateHasTheHeadersAndTheTenantLists` suma: `ListUnder(values, "Bancos")` tiene 31 nombres, empieza con
     `"BAN100 S.A"` y contiene `"Bancolombia"`; la celda `BANCO` de la fila 2 de «Empleados» tiene validación de lista.
     Los 35 encabezados no cambian.
   - `AnImportedCatalogBankIsLinked` — confirma un archivo con una fila (`MEDIO DE PAGO=Transferencia bancaria`,
     `BANCO=Bancolombia`, `TIPO DE CUENTA=Ahorros`, `NÚMERO DE CUENTA=123`) → `200`, y el detalle del importado trae
     `payment.bankCode` `"1007"`. Deja `Employees_import_banco_del_catalogo_enlaza.json` (cuerpo de la petición: el nombre del
     archivo y la fila como diccionario encabezado → valor; respuesta: la del `POST .../employees/import`).
   - `APreviewWithAnUnknownBankFlagsTheRow` — vista previa con `BANCO=Banco de mi pueblo` → `200`, `errors` con una entrada
     `code` `hr.import.row.bank_unknown`, `field` `bankName`, `rowNumber` `2`, y `validRows` vacío. Deja
     `Employees_import_preview_banco_desconocido.json` (mismo formato de petición).
   GREEN: `HrImportColumns.ValuesTitles.Banks` y el `ValueList` en `ClosedXmlEmployeeImportTemplateBuilder`.
7. **Llenado en la migración.** RED en `EmployeeBankCodeMigrationTests.TheMigrationLinksTheEmployeesWhoseBankNameMatchesTheCatalog`
   — `StartDatabaseAsync`, `QepApiFactory`, `IMigrator` de `HrDbContext` hasta `20261203152625_AddGeneralIllnessRates`;
   inserta por SQL cuatro empleados del mismo tenant (columnas `NOT NULL` de `hr.employees`, documentos distintos):
   `payment_method='BankTransfer'` con `bank_name` `'bancolombia'`, `'  BANCO DE BOGOTÁ  '` y `'Banco de mi pueblo'` (con tipo y
   número), y uno con `payment_method='Other'` y banco nulo; migra al final y afirma con SQL: `bank_code` `1007`, `1001`, nulo,
   nulo; y `bank_name`, `bank_account_type` y `bank_account_number` **idénticos** a lo insertado. GREEN: el
   `migrationBuilder.Sql` del `Up` con la lista congelada; el `Down` suelta la columna.

Cobertura: CA-1 → pasos 2, 3 y 4 (crear y editar con `bankCode`, 422, compatibilidad); CA-2 → pasos 5 y 6; CA-3 → paso 7.

Al final del bloque 2: `EmployeeImportApiTests` y `EmployeeBankCodeMigrationTests` completas una vez.

Evidencia (cada archivo lo deja la prueba nombrada con `ApiEvidence.WriteAsync` de `tests/Shared/ApiEvidence.cs`, en
`TestResults/evidencia/`, contrato `{ prueba, peticion, respuesta }` de `docs/evidencia.md`, sólo con datos del harness):

| Archivo | Prueba |
| --- | --- |
| `Employees_post_con_bank_code_devuelve_201.json` | `EmployeeBankCodeApiTests.HireWithABankCodeStoresAndReturnsIt` |
| `Employees_put_payment_con_bank_code_devuelve_200.json` | `EmployeeBankCodeApiTests.UpdatingThePaymentWithABankCodeStoresAndReturnsIt` |
| `Employees_put_payment_bank_code_desconocido_devuelve_422.json` | `EmployeeBankCodeApiTests.AnUnknownBankCodeIs422OnItsField` |
| `Employees_put_payment_solo_bank_name_enlaza_200.json` | `EmployeeBankCodeApiTests.ABankNameAloneIsLinkedWhenItMatchesExactly` |
| `Employees_import_banco_del_catalogo_enlaza.json` | `EmployeeImportApiTests.AnImportedCatalogBankIsLinked` |
| `Employees_import_preview_banco_desconocido.json` | `EmployeeImportApiTests.APreviewWithAnUnknownBankFlagsTheRow` |

## 7. Atajos prohibidos

- Evidencia tomada a mano (un `curl` o una captura del agente): sólo la que dejan las pruebas.
- Datos reales en una captura o un `.json`: sólo datos de seed del harness (números de cuenta y documentos inventados).
- Enlazar el banco en `EmployeeRules` o en el handler en vez de la fábrica del dominio, o repetir la regla en el parser.
- Validar el código en el dominio con un código de error propio (el contrato fija `validation.failed`).
- Una copia del catálogo dentro de Hr (lista propia de bancos o nombres en `HrLabels`).
- Leer `BankCatalog` desde la migración, o un `UPDATE` que toque `bank_name` o filas con `bank_code` ya lleno.
- Que la columna `BANCO` siga aceptando texto libre «por compatibilidad»: fuera del catálogo es `bank_unknown`.
- Una prueba de la plantilla que compare la lista «Bancos» contra `BankCatalog.All` sin ningún literal (tautológica): lleva
  el conteo y nombres conocidos.
- Simular el validador, el catálogo u otra pieza propia en las pruebas de API: base real con Testcontainers, como las vecinas.
- `Set-Content`/`Out-File` sobre un `.cs`.

## 8. Lo que queda al criterio del implementador

- El texto de los mensajes nuevos (español colombiano, tuteando, sin el valor enviado).
- El timestamp de la migración y la forma del `VALUES` congelado (mismo resultado: `lower(btrim())`, `WHERE bank_code IS NULL`).
- Dónde vive la comparación por `HrText.Fold` del parser (en `Payment()` o en un helper privado), mientras use `BankCatalog`
  y no una copia.
- El tipo exacto de la excepción del guardia de la fábrica (`ArgumentException` o `ArgumentOutOfRangeException`).
- La redacción de la nota BFF de `PaymentDto` y de los comentarios.
- Cómo se arma el cuerpo de la petición en la evidencia de la importación (multipart), mientras no lleve datos reales.
