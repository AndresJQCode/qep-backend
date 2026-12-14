# Archivo plano de Bancolombia para pagar la quincena

Tarjeta: Trello `HOO55Edx` (<https://trello.com/c/HOO55Edx>), rebanada 3 de 3. Rama: `feature/payroll-bank-file` (desde `develop`,
que ya trae la rebanada 1 «bank catalog», merge `54d77ac26`, y la 2 «employee bank code», merge `4625398e8`). Contrato aprobado por
el owner el 2026-12-13 (en la tarjeta). Habilita <https://trello.com/c/FhKi4iV0> (frontend). Migración: **ninguna**.

Evidencia: API

## 1. Qué y por qué

Pedido literal de la tarjeta:

> Generar el archivo plano con el que Bancolombia paga la quincena.

Contrato aprobado (copia de la tarjeta):

- **Rutas** (nuevas, `payroll.period.approve`), bajo `/api/v1/tenants/{tenantId}/payroll/periods/{periodId}`:
  - `GET /bank-file/preview` → `{ accounts: [{ accountNumber, bankName, accountType }], paidCount, total, excluded: [{ employeeId,
    fullName, reason: PaymentOther|ZeroNet }], missing: [{ employeeId, fullName, reason:
    PaymentMethodMissing|BankCodeMissing|AccountDataMissing|DocumentNotNumeric }] }`
  - `POST /bank-file` con `{ accountNumber, applicationDate, sequence }` → archivo `text/plain`,
    `bancolombia-nomina-<inicio>-a-<fin>.txt`.
- **Campos:** `PayrollPeriodCanDto.exportBankFile` (bool): estado `Approved` o `Closed` y permiso `payroll.period.approve`.
- **Errores:** `403`; `404 payroll.period.not_found`; `422 payroll.bank_file.period_not_approved`, `.account_invalid`
  (`accountNumber`), `.missing_data`, `.nobody_to_pay`, `.company_data_invalid`; `422 validation.failed` en `applicationDate` (de hoy
  a 90 días) o `sequence` (un carácter A-Z o 0-9).
- **Datos:** valores (`Net`) de lo guardado al liquidar; datos bancarios **actuales** de Hr al exportar. Cuentas pagadoras: cuentas de
  la compañía con `bankCode` `1007`, `accountType` definido y moneda COP. Número de más de 11 dígitos → `account_invalid`.
- **Lo que no cambia:** «Exportar a Excel».
- **Cada descarga queda en auditoría.**

Formato (copia de la tarjeta). Líneas de 95 caracteres, CRLF, última sin salto, ASCII, nombres en mayúsculas sin tildes ni símbolos,
truncados; números con ceros a la izquierda.

- **Control** (posiciones): 1 `1`; 2-11 NIT sin dígito de verificación; 12-27 nombre de la compañía; 28-30 `225`; 31-40 `NOMINA` con
  espacios; 41-46 fecha de transmisión AAMMDD (hoy del tenant); 47 secuencia; 48-53 fecha de aplicación; 54-59 número de detalles;
  60-71 ceros; 72-83 total; 84-94 cuenta pagadora; 95 `S` ahorros / `D` corriente.
- **Detalle:** 1 `6`; 2-16 documento; 17-34 nombre; 35-43 banco (código a 9 dígitos, `000001007`); 44-60 cuenta; 61 `S` (así lo trae
  el archivo aceptado, aunque el PDF diga blanco); 62-63 `37` ahorros / `27` corriente; 64-73 valor en pesos sin centavos; 74-82
  `Nomina` con espacios; 83-94 `Nom <último día de la quincena>` con espacios; 95 espacio.

Criterios de aceptación (de la tarjeta):

- **CA-1.** Con datos equivalentes al ejemplo sale la misma estructura, posición por posición.
- **CA-2.** En `Draft`, `Reopened` o `Liquidated` no hay `exportBankFile` y las rutas responden `period_not_approved`.
- **CA-3.** «Otro» y neto 0 salen en `excluded`; datos faltantes salen en `missing` y el `POST` responde `missing_data`.
- **CA-4.** Sin permiso, 403; la descarga queda auditada.

Prototipo: la tarjeta no trae prototipo (las pantallas son de la tarjeta del frontend <https://trello.com/c/FhKi4iV0>).
Necesidad: https://trello.com/c/lzGwUQTe

### Verificado contra el archivo aceptado y el PDF

Se leyeron `bancolombia_Formato_Pagos_SAP_.pdf` y el archivo aceptado (580 bytes) de la carpeta contenedora; de ellos sólo se tomó la
estructura (ningún dato del ejemplo pasa a este spec ni a las pruebas). Coinciden con la tarjeta: 6 líneas de 95, CRLF entre líneas y
la última sin salto (5 × 2 + 6 × 95 = 580); control `1`, `225`, `NOMINA` + 4 espacios, 12 ceros en 60-71, total = suma de los detalles,
conteo = número de detalles, `S` en 95; detalle `6`, `000001007`, `S` en 61, `37`, `Nomina` + 3 espacios, 95 en blanco; NIT y
documentos con ceros a la izquierda, nombres en mayúsculas, sin tildes y truncados. El PDF confirma los anchos (control: 1+10+16+3+10+
6+1+6+6+12+12+11+1; detalle: 1+15+18+9+17+1+2+10+9+12+1), la clase `225` «Pago de Nómina», los tipos `27` «Abono a Cuenta Corriente»
y `37` «Abono a Cuenta de Ahorro», la fecha de aplicación «entre el día actual y máximo 90 días en el futuro» y la secuencia
alfanumérica «A B C D E 1 2 3…».

**Contradicciones** (gana la tarjeta, que el owner aprobó; se registran en el comentario de cierre):

1. **Posición 61 del detalle:** el PDF dice «debe de ser un espacio en blanco»; el archivo aceptado trae `S`. La tarjeta ya lo resolvió:
   `S`.
2. **Referencia 83-94:** el archivo aceptado trae `Nom 20` mientras su fecha de aplicación es un día 30 (fin de la segunda quincena de
   noviembre); con la regla de la tarjeta («Nom <último día de la quincena>») ese período habría dado `Nom 30`. El PDF dice que la
   referencia es «a criterio del cliente» (opcional), así que el banco no la valida. Se sigue la tarjeta: `Nom` + espacio + día de
   `period.EndDate` con dos dígitos.
3. **Campo 9 del control:** el PDF cuenta los registros «incluyendo las adendas». Este archivo no lleva adendas, así que el conteo es el
   número de detalles, como dice la tarjeta.

### Lo que el contrato no fija y este spec decide (se registra en el comentario de cierre)

1. **Permisos en el handler:** la política de las dos rutas es `payroll.period.approve` (contrato); el handler exige además
   `payroll.period.read`, como `ApprovePeriodHandler` (regla D-1 de `PayrollPermissions`: cada escritura exige también `PeriodRead`).
   `exportBankFile` sólo mira `approve` porque quien lee el detalle del período ya tiene `read`.
2. **Un solo motivo por empleado, en este orden:** neto 0 → `ZeroNet` (no se le paga, falte o no el dato); sin método →
   `PaymentMethodMissing`; «Otro» → `PaymentOther`; transferencia sin `bankCode` → `BankCodeMissing`; sin tipo de cuenta o con un número
   que no sea de 1 a 17 dígitos → `AccountDataMissing`; documento con letras u otro símbolo, o de más de 15 dígitos →
   `DocumentNotNumeric`.
3. **Nombre y documento del detalle salen de Hr al exportar,** igual que los datos bancarios: son la identidad del beneficiario ante el
   banco, y una corrección hecha después de liquidar tiene que llegar al archivo. Del resultado guardado sólo sale `Net`. `fullName` de
   `excluded` y `missing` es el mismo nombre de Hr (`FirstName LastName`, como `LiquidationPlanner.FullNameOf`).
4. **Texto del archivo:** `PayrollText.Fold` (recorta, quita tildes, colapsa espacios), mayúsculas, todo carácter fuera de `A-Z` y `0-9`
   pasa a espacio, se colapsan y recortan los espacios, se trunca al ancho y se rellena con espacios a la derecha. `S.A.S.` queda `S A S`
   y `O'Connor`, `O CONNOR`: el espacio conserva el corte de palabra con el que el banco compara el nombre.
5. **NIT de la compañía (2-11):** con tipo `NIT`, sin dígito de verificación con la regla que ya usa Siigo, extraída a
   `BuildingBlocks.Domain.Identification.ColombianNit` (Siigo pasa a llamarla); con otro tipo numérico (`CC`, `CE`), sólo los dígitos.
   `company_data_invalid` si el número no es numérico (`DocumentNumberFormat.IsNumeric`), si quedan 0 o más de 10 dígitos, o si el nombre
   de la compañía queda vacío tras normalizarlo.
6. **Cuentas pagadoras:** `preview.accounts` lista todas las de la compañía con `bankCode` `1007`, `accountType` definido y moneda `COP`,
   en el orden guardado, con `accountNumber` tal como está guardado, `bankName` el del catálogo y `accountType` por nombre (`Savings`,
   `Checking`). Una de más de 11 dígitos se lista igual (la pantalla la ve) y el `POST` responde `account_invalid`. En el `POST`,
   `accountNumber` se compara recortado y exacto contra el guardado; el archivo lleva sólo sus dígitos. `account_invalid` también si
   falta, si no es una cuenta pagadora de la compañía, o si tiene algo distinto de dígitos y los separadores `.`, `-` y espacio (los que
   acepta `DocumentNumberFormat.IsNumeric`).
7. **El preview no valida la compañía:** `company_data_invalid` sólo sale en el `POST`. El contrato del preview no tiene dónde decirlo, y
   un 422 ahí escondería las listas que la pantalla necesita para corregir empleados.
8. **Orden de los errores del `POST`:** 403 → `validation.failed` (`applicationDate`, `sequence`) → 404 → `period_not_approved` →
   `company_data_invalid` → `account_invalid` → `missing_data` → `nobody_to_pay`. El `GET` del preview: 403 → 404 →
   `period_not_approved`.
9. **`applicationDate` contra «hoy»:** el validador de FluentValidation exige que venga; el rango [hoy, hoy + 90] (hoy del tenant,
   `TenantCalendar.Today`) lo revisa el handler y lanza `ValidationException` con la clave `applicationDate`, como
   `ApiKeyRequestFilter.ParseResult` (un validador del contenedor no conoce el tenant). `sequence` en minúscula (`a`) es inválida: el
   contrato dice A-Z y no se corrige en silencio.
10. **Auditoría:** acción `payroll.period.bank_file_downloaded`, recurso `period`, id del período, `changedFields` vacío (`audit.entries`
    guarda nombres de campos, nunca valores), con el `PayrollSupport.PublishAudit` y el `SaveChangesAsync` de la unidad de trabajo,
    como `GetTicketAttachmentDownloadHandler`. Sólo la descarga (`POST` con 200) audita; el preview y un `POST` rechazado, no.
11. **Orden de los detalles:** el de los resultados guardados (`IPayrollResultStore.ListAsync`, por nombre), el mismo del Excel.
12. **Montos:** `Net` pasa por `PayrollRounding.ToPeso` (hoy no cambia nada: las líneas ya van al peso). Un neto negativo no puede
    llegar (aprobar lo frena con `negative_net`): si llega, `InvalidOperationException`. Un valor o un total que no cabe en su ancho, o
    más de 999 999 detalles, también.
13. **Un resultado cuyo empleado ya no está en Hr** no puede pasar (borrar un empleado con resultado lo frena,
    `EmployeeDeletionPayrollApiTests`): si pasa, `InvalidOperationException`, como `ExportSuppliersHandler.ResolveCity`.
14. **Respuesta del `POST`:** `Results.File(bytes, "text/plain", fileName)`, bytes ASCII; el escritor afirma que todo carácter es ASCII
    imprimible.

## 2. Diseño

Términos (copiados de la tarjeta; los tres nuevos se suman a `docs/glosario.md`, **Compañía** ya está):

- **Archivo plano** (`PayrollBankFile`): Archivo de texto con el que el banco dispersa los pagos de una quincena. nuevo
- **Cuenta pagadora** (`PayingAccount`): Cuenta de la **Compañía** de la que sale el dinero. nuevo
- **Secuencia de lote** (`BatchSequence`): Carácter que distingue los envíos de un mismo día. nuevo
- **Compañía** (`Company`): Persona jurídica que factura y paga dentro de una **Empresa**. nuevo

Piezas (repo `qep-backend`):

| Pieza | Capa / módulo | Patrón del repo | Término → nombre en código |
| --- | --- | --- | --- |
| NIT sin dígito de verificación | `BuildingBlocks.Domain/Identification` | regla compartida estática, como `DocumentNumberFormat` | `ColombianNit.WithoutCheckDigit(string)` (movida de `SiigoCustomerMapper`, que pasa a llamarla) |
| Texto y números del archivo | `Modules.Payroll.Domain/BankFile` | helper estático puro, sobre `PayrollText.Fold` | `BankFileText` |
| Secuencia de lote | `Modules.Payroll.Domain/BankFile` | value object con `TryParse` | **Secuencia de lote** → `BatchSequence` |
| Cuenta pagadora | `Modules.Payroll.Domain/BankFile` | value object con su invariante | **Cuenta pagadora** → `PayingAccount` |
| Quién se paga, quién no y por qué | `Modules.Payroll.Domain/BankFile` | regla pura del dominio, como `PayrollEngine`/`PeriodPlan` | `BankFilePlanner.Plan` → `BankFilePlan` (`BankFileExclusionReason`, `BankFileMissingReason`) |
| El archivo y su escritura | `Modules.Payroll.Domain/BankFile` | record + escritor puro (sin librería: no hace falta un puerto como `IPayrollWorkbookBuilder`) | **Archivo plano** → `PayrollBankFile`; `BancolombiaPayrollFile.Write` |
| Datos de la compañía para el archivo | `Modules.Payroll.Application` (puerto) + `src/Bootstrapper` (adaptador sobre `ICompanyRepository`) | puerto propio + adaptador en Bootstrapper, como `ISiigoCompanyDirectory`/`SiigoCompanyDirectory` | **Compañía** → `IPayrollCompanyBanking` / `PayrollCompanyBanking` |
| Pago actual de cada empleado | `IPayrollHrDirectory` (Application) + `PayrollHrDirectory` (Bootstrapper) + `IEmployeeRepository` (Hr) | el puerto por el que Payroll ya lee Hr (`PayrollLayerTests.NoPayrollLayerReferencesHr`); enums de Hr por **nombre** | `ListPaymentsAsync` → `HrPaymentSource`; Hr suma `ListByIdsAsync` |
| Carga común del preview y del `POST` | `Modules.Payroll.Application` | servicio scoped compartido, como `PeriodApprovals`/`PayrollCompanies` | `BankFileSources.LoadAsync` → `BankFileContext` |
| Preview | `Modules.Payroll.Application` | query + handler (CQ propio) | `PreviewBankFileQuery` / `PreviewBankFileHandler` → `PayrollBankFilePreviewDto` |
| Descarga | `Modules.Payroll.Application` | comando + handler que audita y guarda, como `GetTicketAttachmentDownloadHandler` | `GenerateBankFileCommand` / `GenerateBankFileHandler` → `PayrollBankFileDownload` |
| Validación del cuerpo | `PayrollRequestValidators.cs` | FluentValidation → `422 validation.failed` con `errors` | `BankFileRequestValidator` |
| Códigos de error | `Modules.Payroll.Domain/PayrollErrorCodes.cs` | constantes planas; 422 por `PayrollDomainException` (con campo en `account_invalid`, `IHasFieldErrors`) | `BankFilePeriodNotApproved`, `BankFileAccountInvalid`, `BankFileMissingData`, `BankFileNobodyToPay`, `BankFileCompanyDataInvalid` |
| `exportBankFile` | `PayrollPeriodCanDto` / `PeriodComposer.HeaderAsync` | el `can` del período ya cruza estado y permisos | `ExportBankFile` (último posicional) |
| Rutas | `Modules.Payroll.Api/PayrollEndpoints.cs` | `MapPeriods`, `RequireAuthorization(PayrollPermissions.PeriodApprove)`, `Results.File` como `ExportPeriodAsync` | `GetBankFilePreviewAsync`, `GenerateBankFileAsync` |
| Auditoría | `PayrollAuditActions` | auditoría atómica del módulo (`IPayrollAuditPublisher`) | `BankFileDownloaded = "payroll.period.bank_file_downloaded"` |

BFF: el preview trae todo lo que la pantalla dibuja sin calcular (cuentas ya filtradas y con el nombre del banco, conteo y total ya
sumados, motivos por nombre de enum), y `excluded`/`missing` viajan siempre, también vacíos. La nota va en `PayrollBankFilePreviewDto`.

Alternativas descartadas:

- *Camino corto: armar el archivo en el handler con `StringBuilder` y leer Hr y Companies por SQL crudo en Bootstrapper:* mezcla la regla
  del formato con la orquestación, no se puede probar posición por posición sin base, y el SQL crudo entre módulos es la deuda que
  `sql-entre-modulos.md` vigila; el repo ya lee Hr y Companies por puertos y repositorios.
- *Sumar las cuentas bancarias a `PayrollCompanyRef`/`IHrCompanyLookup`:* Hr no usa cuentas bancarias; meterlas en su puerto para que
  Payroll las lea es una dependencia de rebote. Siigo ya tiene su propio directorio de compañía.
- *Reusar `ListEmployeesAsync` (empleados con contrato en la quincena) en vez de `ListPaymentsAsync` por ids:* trae contratos, salarios
  y cargos que el archivo no usa, y amarra la corrección a que nadie cambie un contrato de una quincena congelada; los ids salen de los
  resultados guardados.
- *Copiar `NitWithoutCheckDigit` de Siigo en Payroll:* sería la tercera copia (Coordinadora tiene otra, más simple); se extrae la de
  Siigo, que reconoce el NIT de 10 dígitos sin guion.
- *Validar el rango de `applicationDate` en el dominio con un código propio:* el contrato fija `validation.failed`.
- *Validar el rango con `RootContextData` de FluentValidation:* no hay precedente en el repo; sí lo hay de `ValidationException` lanzada
  desde Application (`ApiKeyRequestFilter`).
- *Un puerto `IPayrollBankFileWriter` en Infrastructure, como el Excel:* el Excel lo necesita por ClosedXML; el texto plano no usa
  librería y su regla es del dominio.
- *Mostrar en el preview cualquier cuenta Bancolombia (sin tipo o en USD) para que la pantalla avise:* el contrato define cuenta pagadora
  con tipo y COP.

## 3. Código a imitar

| Pieza nueva | Imitar |
| --- | --- |
| `ColombianNit` | `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoCustomerMapper.cs` (`NitWithoutCheckDigit`, `CheckDigit`) y `src/BuildingBlocks/BuildingBlocks.Domain/Identification/DocumentNumberFormat.cs` |
| `BankFileText` | `src/Modules/Payroll/Modules.Payroll.Domain/PayrollText.cs` |
| `BatchSequence`, `PayingAccount` | `src/BuildingBlocks/BuildingBlocks.Domain/Banking/BankAccountType.cs` (`BankAccountTypes.TryParse`) y `src/Modules/Companies/Modules.Companies.Domain/CompanyBankAccount.cs` |
| `BankFilePlanner` | `src/Modules/Payroll/Modules.Payroll.Domain/Engine/PayrollSummary.cs` (regla pura que se deriva de su entrada) |
| `BancolombiaPayrollFile.Write` | `src/Modules/Coordinadora/Modules.Coordinadora.Application/Shipments/CoordinadoraGuideBuilder.cs` (armado a un formato externo, `Whole`) |
| `IPayrollCompanyBanking` / `PayrollCompanyBanking` | `src/Modules/Siigo/Modules.Siigo.Application/SiigoPorts.cs` (`ISiigoCompanyDirectory`) y `src/Bootstrapper/SiigoCompanyDirectory.cs` |
| `ListPaymentsAsync` | `src/Bootstrapper/PayrollHrDirectory.cs` (`ListEmployeesAsync`, enums por nombre) |
| `IEmployeeRepository.ListByIdsAsync` | `src/Modules/Hr/Modules.Hr.Infrastructure/Persistence/EmployeeRepository.cs` (`ListForPayrollAsync`, `AsNoTracking`) |
| `BankFileSources` | `src/Modules/Payroll/Modules.Payroll.Application/PayrollCompanies.cs` y `PeriodApprovals.cs` |
| `PreviewBankFileHandler` | `src/Modules/Payroll/Modules.Payroll.Application/Excel/ExportPeriod.cs` («Exportar a Excel»: autorización, 404, estado, lo guardado) |
| `GenerateBankFileHandler` (auditoría de descarga) | `src/Modules/Support/Modules.Support.Application/Tickets/GetTicketAttachmentDownload.cs` y `src/Modules/Payroll/Modules.Payroll.Application/PeriodTransitions.cs` (`ApprovePeriodHandler`: `PayrollSupport.PublishAudit` + `SaveChangesAsync`) |
| `BankFileRequestValidator` | `src/Modules/Payroll/Modules.Payroll.Application/PayrollRequestValidators.cs` |
| `ValidationException` desde Application | `src/Modules/ApiAccess/Modules.ApiAccess.Application/ListApiKeyRequests.cs` (`ApiKeyRequestFilter.ParseResult`) |
| Rutas y `Results.File` | `src/Modules/Payroll/Modules.Payroll.Api/PayrollEndpoints.cs` (`ExportPeriodAsync`, `ApproveAsync`) |
| Registro | `src/Bootstrapper/Registration/PayrollRegistration.cs` (`ExportPeriodHandler`, `AddPayrollModuleAdapters`) |
| Pruebas del dominio | `tests/Modules/Payroll/Modules.Payroll.UnitTests/PayrollPeriodTests.cs` y `PayrollCompaniesTests.cs` |
| Pruebas de API, auditoría y evidencia | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollExportApiTests.cs` (escena, liquidar, aprobar), `PayrollApiHarness.CountAuditEntriesAsync`, `tests/Shared/ApiEvidence.cs` |
| Pruebas de los adaptadores | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollHrDirectoryTests.cs` y `tests/Modules/Hr/Modules.Hr.IntegrationTests/HrPersistenceTests.cs` (`ListForPayrollAsync`) |
| Aislamiento | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollIsolationApiTests.cs` (`Routes`) |
| Pruebas de la regla de NIT | `tests/Modules/Siigo/Modules.Siigo.UnitTests/SiigoCustomerMapperTests.cs` (`ANitIsSentWithoutCheckDigitAndOnlyDigits`) y `tests/Modules/Companies/Modules.Companies.UnitTests/DocumentNumberFormatTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (ningún código, campo o ruta fuera del contrato: los cinco
  códigos `payroll.bank_file.*` y el campo `exportBankFile` son los de la tarjeta); conventional commits con `Session:` y
  `Co-Authored-By:`; comprobar la rama antes de cada commit; sin migración, así que la regla del `Up` no se activa.
- `CLAUDE.md` § Convenciones del backend: BFF (nota en el DTO; listas siempre presentes; enums por nombre); aislamiento de tenant en
  doble capa (política + `PayrollAuthorization.EnsureAsync`, 403 nunca 404, todo método de repositorio y de puerto recibe `tenantId`);
  ningún status armado a mano (`src/Api/ApiExceptionHandler.cs`); el 422 que marca un campo lleva `errors` (`account_invalid` con
  `accountNumber` por `IHasFieldErrors`); auditoría en la misma transacción que el guardado. **No hay permiso nuevo**: las dos rutas usan
  `PayrollPermissions.PeriodApprove`, que ya tiene su política en `AddPayrollModulePolicies`.
- `CLAUDE.md` § Cómo se escriben los mensajes: los mensajes nuevos del validador y de las excepciones con texto para la persona, en
  español colombiano tuteando; los códigos y enums no se traducen.
- `CLAUDE.md` § Gotchas generales: editar `.cs` sólo con la herramienta de edición; `dotnet build` sin pipe; `Api.exe` corriendo bloquea
  la integración; subagente con rutas absolutas del worktree y `git status --short` también en el checkout principal.
- `CLAUDE.md` § Verificación y `.claude/rules/pruebas-y-entorno-local.md`: integración con Testcontainers filtrada por nombre
  (`--filter "FullyQualifiedName~<Prueba>"`, `-e DOCKER_HOST=npipe://./pipe/kiri`); el implementador no corre el gate.
- `.claude/rules/companies.md`: Payroll sólo **lee** la compañía; no guarda ninguna referencia nueva a `companies.companies`, así que ni
  `CompanyUsageChecker` ni `CompanyReferenceLock` cambian.
- `.claude/rules/sql-entre-modulos.md`: no hay SQL crudo entre módulos; los dos adaptadores leen por `ICompanyRepository` e
  `IEmployeeRepository`. Nada que sumar a esa regla.
- `.claude/rules/rrhh.md`: se carga al tocar `IEmployeeRepository`; ninguna de sus reglas se activa (no hay `document_file_id`, días de
  contrato ni PDF).
- `.claude/rules/siigo.md` («El documento sale a Siigo sin separadores y el NIT sin dígito de verificación»): la regla se mueve sin
  cambiar de comportamiento; `SiigoCustomerMapperTests` sigue en verde sin tocarla. La regla cita `SiigoCustomerMapper.Identification`,
  que sigue siendo la entrada.
- `tests/ArchitectureTests/`: `PayrollLayerTests` (`NoPayrollLayerReferencesHr`, `NoPayrollLayerReferencesCompanies`,
  `ApplicationOnlyReferencesTenancyAmongTheBusinessModules`) en verde: Payroll ve `BuildingBlocks.Domain` (Banking, Identification),
  nunca Hr ni Companies. `ValidationErrorKeyTests` exige sumar al snapshot las claves de `BankFileRequestValidator`.
  `PermissionPolicyCoverageTests` no cambia (sin permiso nuevo).
- `docs/evidencia.md` del plugin: evidencia sólo de pruebas automáticas, en `TestResults/evidencia/`, contrato
  `{ prueba, peticion, respuesta }`, sólo datos de seed.
- `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.33.0/docs/atajos.md`: la regla del camino largo y la sección
  «Pruebas» (ninguna tautológica, ninguna acoplada, dobles sólo en los bordes).

## 5. Archivos

Crear:

- `src/BuildingBlocks/BuildingBlocks.Domain/Identification/ColombianNit.cs` — el NIT sin dígito de verificación (regla de Siigo, movida).
- `src/Modules/Payroll/Modules.Payroll.Domain/BankFile/BankFileText.cs` — nombre normalizado y truncado, números con ceros, dígitos de un
  número con separadores.
- `src/Modules/Payroll/Modules.Payroll.Domain/BankFile/BatchSequence.cs` — la secuencia de lote, un carácter A-Z o 0-9.
- `src/Modules/Payroll/Modules.Payroll.Domain/BankFile/PayingAccount.cs` — cuenta pagadora: qué cuenta lo es y sus dígitos para el
  archivo.
- `src/Modules/Payroll/Modules.Payroll.Domain/BankFile/BankFilePlanner.cs` — `PaymentCandidate`, `BankFilePayment`, `BankFileExcluded`,
  `BankFileMissing`, `BankFilePlan`, los dos enums de motivo y `BankFilePlanner.Plan`.
- `src/Modules/Payroll/Modules.Payroll.Domain/BankFile/PayrollBankFile.cs` — el archivo plano (record) y `BankFileCompany.TaxIdDigits`.
- `src/Modules/Payroll/Modules.Payroll.Domain/BankFile/BancolombiaPayrollFile.cs` — escribe el control y los detalles, 95 caracteres,
  CRLF, sin salto final.
- `src/Modules/Payroll/Modules.Payroll.Application/IPayrollCompanyBanking.cs` — puerto de la compañía con sus cuentas.
- `src/Modules/Payroll/Modules.Payroll.Application/BankFileDtos.cs` — `BankFileRequest`, `PayrollBankFilePreviewDto` (con la nota BFF),
  `PayingAccountDto`, `BankFileEmployeeDto`, `PayrollBankFileDownload`.
- `src/Modules/Payroll/Modules.Payroll.Application/BankFileSources.cs` — carga común: período, estado, compañía, resultados, pagos de Hr y
  plan.
- `src/Modules/Payroll/Modules.Payroll.Application/PreviewBankFile.cs` — query y handler del preview.
- `src/Modules/Payroll/Modules.Payroll.Application/GenerateBankFile.cs` — comando y handler de la descarga, con auditoría.
- `src/Bootstrapper/PayrollCompanyBanking.cs` — adaptador de `IPayrollCompanyBanking` sobre `ICompanyRepository`.
- `tests/Modules/Companies/Modules.Companies.UnitTests/ColombianNitTests.cs` — la regla movida (donde viven las de
  `BuildingBlocks.Domain.Identification`).
- `tests/Modules/Payroll/Modules.Payroll.UnitTests/BankFile/BankFileTextTests.cs` — normalización y números.
- `tests/Modules/Payroll/Modules.Payroll.UnitTests/BankFile/BatchSequenceTests.cs` — secuencias válidas e inválidas.
- `tests/Modules/Payroll/Modules.Payroll.UnitTests/BankFile/PayingAccountTests.cs` — qué cuenta es pagadora y sus dígitos.
- `tests/Modules/Payroll/Modules.Payroll.UnitTests/BankFile/BankFilePlannerTests.cs` — motivos, conteo y total.
- `tests/Modules/Payroll/Modules.Payroll.UnitTests/BankFile/BancolombiaPayrollFileTests.cs` — CA-1 posición por posición y NIT de la
  compañía.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollBankFileApiTests.cs` — punta a punta de las dos rutas, `exportBankFile`,
  errores, auditoría y evidencia.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollCompanyBankingTests.cs` — el adaptador real contra Companies.

Modificar:

- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoCustomerMapper.cs` — `Identification` llama a
  `ColombianNit.WithoutCheckDigit`; se borran `NitWithoutCheckDigit`, `CheckDigit` y `CheckDigitWeights` privados.
- `src/Modules/Payroll/Modules.Payroll.Domain/PayrollErrorCodes.cs` — los cinco códigos `payroll.bank_file.*`.
- `src/Modules/Payroll/Modules.Payroll.Application/IPayrollHrDirectory.cs` — `HrPaymentSource` y `ListPaymentsAsync`.
- `src/Modules/Payroll/Modules.Payroll.Application/PayrollDtos.cs` — `PayrollPeriodCanDto.ExportBankFile`.
- `src/Modules/Payroll/Modules.Payroll.Application/PeriodComposer.cs` — calcula `ExportBankFile`.
- `src/Modules/Payroll/Modules.Payroll.Application/PayrollAuditActions.cs` — `BankFileDownloaded`.
- `src/Modules/Payroll/Modules.Payroll.Application/PayrollRequestValidators.cs` — `BankFileRequestValidator`.
- `src/Modules/Payroll/Modules.Payroll.Api/PayrollEndpoints.cs` — las dos rutas.
- `src/Modules/Hr/Modules.Hr.Application/IEmployeeRepository.cs` — `ListByIdsAsync`.
- `src/Modules/Hr/Modules.Hr.Infrastructure/Persistence/EmployeeRepository.cs` — implementación de `ListByIdsAsync`.
- `src/Bootstrapper/PayrollHrDirectory.cs` — `ListPaymentsAsync`.
- `src/Bootstrapper/Registration/PayrollRegistration.cs` — `BankFileSources`, los dos handlers, el adaptador `PayrollCompanyBanking`, y la
  descripción de «Aprobar nómina» que suma la descarga del archivo plano.
- `docs/glosario.md` — **Archivo plano**, **Cuenta pagadora** y **Secuencia de lote**, en orden alfabético.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` — las claves de `BankFileRequestValidator`.
- `tests/Shared/ApiEvidence.cs` — una respuesta que no es JSON (el `text/plain` del archivo) se guarda como texto en `cuerpo`, en vez de
  romper al deserializar.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollApiHarness.cs` — `CreateCompanyAsync` acepta `taxId` y `bankAccounts`
  opcionales (sin ellos, lo de hoy).
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollApiSeeds.cs` — `SeedCompanyAsync` pasa esos dos opcionales;
  `StrippingHrDirectory` delega `ListPaymentsAsync`.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollHrDirectoryTests.cs` — `ListPaymentsAsync`.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollIsolationApiTests.cs` — las dos rutas nuevas en `Routes`.
- `tests/Modules/Payroll/Modules.Payroll.UnitTests/PayrollRequestValidatorsTests.cs` — casos de `BankFileRequestValidator`.
- `tests/Modules/Hr/Modules.Hr.IntegrationTests/HrPersistenceTests.cs` — `ListByIdsAsync`.

## 6. Pasos

Tres bloques, un implementador (Sonnet) por bloque; cada paso es un commit. El RED que es fallo de compilación se evidencia con la
salida del build, sin contenedores. La integración se corre filtrada por nombre de prueba; el gate lo corre quien cierra la rama.

### Bloque 1 — dominio puro del archivo (CA-1, y la clasificación de CA-3)

1. **NIT sin dígito de verificación.** RED en `ColombianNitTests`:
   - `TheCheckDigitAfterADashIsDropped` — `"900.123.456-7"` → `"900123456"`; `"900123456-7"` → `"900123456"`; `"900 123 456 - 7"` →
     `"900123456"`.
   - `ATenDigitCompanyNitLosesItsValidCheckDigit` — un NIT de 9 dígitos que empieza por 8 o 9 seguido de su dígito de la DIAN (calculado a
     mano en el comentario de la prueba: `"8001972684"` → `"800197268"`, pesos 3, 7, 13, 17, 19, 23, 29, 37, 41 desde la derecha, suma
     733, residuo 7, dígito 4) pierde el décimo; `"8001972685"` (décimo que no cuadra) queda entero.
   - `ADashElsewhereCutsNothing` — `"90-0123456"` → `"900123456"` (sólo quita separadores); `"1020304050"` (cédula de 10 que empieza por 1)
     → entera.
   GREEN: `public static class ColombianNit { public static string WithoutCheckDigit(string raw); }` en
   `BuildingBlocks.Domain.Identification`, con el código de `SiigoCustomerMapper` movido tal cual; `SiigoCustomerMapper.Identification`
   llama a `ColombianNit.WithoutCheckDigit(raw)` y se borran los privados. `SiigoCustomerMapperTests` completa en verde sin cambios.
2. **Texto, números, secuencia y cuenta pagadora.** RED:
   - `BankFileTextTests.NameIsUpperAsciiTruncatedAndPadded` — `Name("María José Gómez Ñáñez", 18)` → `"MARIA JOSE GOMEZ N"`;
     `Name("Ana Pérez", 18)` → `"ANA PEREZ         "`; `Name("Distribuidora Andina del Café S.A.S.", 16)` → `"DISTRIBUIDORA AN"`;
     `Name("Luis Ángel O'Connor", 18)` → `"LUIS ANGEL O CONNO"`; `Name("  ", 5)` → `"     "`; `Name(null, 3)` → `"   "`.
   - `BankFileTextTests.NumberIsZeroPaddedAndNeverCut` — `Number("1007", 9)` → `"000001007"`; `Number("12", 2)` → `"12"`;
     `Number("123", 2)` lanza `InvalidOperationException`.
   - `BankFileTextTests.DigitsDropTheSeparatorsAndRespectTheLimit` — `Digits("1.020.304-050", 15)` → `"1020304050"`; `Digits("AB123", 15)`,
     `Digits("", 15)`, `Digits(null, 15)` y `Digits("1234567890123456", 15)` → `null`.
   - `BatchSequenceTests` — `TryParse` acepta `"A"`, `"Z"`, `"0"`, `"9"` (con `Value` igual al carácter) y rechaza `null`, `""`, `" "`,
     `"a"`, `"AB"`, `"Ñ"`, `"-"`.
   - `PayingAccountTests.OnlyBancolombiaWithTypeInPesosPays` — `IsPaying("1007", Savings, "COP")` y `("1007", Checking, "COP")` → `true`;
     `("1051", Savings, "COP")`, `("1007", null, "COP")`, `("1007", Savings, "USD")`, `(null, Savings, "COP")` → `false`.
   - `PayingAccountTests.FileDigitsHaveAtMostElevenDigits` — `"123-456789-01"` → `"12345678901"`; `"123456789012"` y `"CTA-1"` → `null`.
   GREEN:
   - `public static class BankFileText { public static string Name(string? text, int width); public static string Number(string digits,
     int width); public static string? Digits(string? text, int maxLength); }` (`Name` sobre `PayrollText.Fold`, decisión 4 de §1;
     `Digits` sobre `DocumentNumberFormat.IsNumeric`).
   - `public readonly record struct BatchSequence { public char Value { get; } public static bool TryParse(string? text, out BatchSequence
     sequence); }`.
   - `public sealed record PayingAccount(string AccountNumber, BankAccountType AccountType) { public const string BancolombiaCode = "1007";
     public const string Currency = "COP"; public const int MaxDigits = 11; public static bool IsPaying(string? bankCode, BankAccountType?
     accountType, string currency); public string? FileDigits { get; } }` (`FileDigits` = `BankFileText.Digits(AccountNumber, MaxDigits)`).
     `BancolombiaCode` se comprueba contra `BankCatalog.Find("1007")` en la prueba (`"Bancolombia"`), no se copia el catálogo.
3. **Quién se paga.** RED en `BankFilePlannerTests` (candidatos armados a mano, con montos literales):
   - `ABankTransferWithCompleteDataIsPaid` — transferencia, `bankCode` `"1051"`, `Checking`, cuenta `"998877665544"`, documento
     `"79.000.111"`, neto `929965m` → un `BankFilePayment` con `DocumentDigits` `"79000111"`, `BankCode` `"1051"`, `AccountDigits`
     `"998877665544"`, `AccountType` `Checking`, `Amount` `929965m`; `PaidCount` 1, `Total` `929965m`, listas vacías.
   - `OtherAndZeroNetAreExcluded` — «Otro» con neto `500000m` → `PaymentOther`; transferencia completa con neto `0m` → `ZeroNet`; sin
     método y neto `0m` → `ZeroNet` (decisión 2); `PaidCount` 0, `Total` `0m`.
   - `EachMissingDataHasItsReason` — sin método → `PaymentMethodMissing`; transferencia sin `bankCode` → `BankCodeMissing`; sin tipo →
     `AccountDataMissing`; número `"12AB"` → `AccountDataMissing`; número de 18 dígitos → `AccountDataMissing`; documento `"AB123456"` →
     `DocumentNotNumeric`; documento de 16 dígitos → `DocumentNotNumeric`; transferencia sin `bankCode` **y** sin tipo → `BankCodeMissing`
     (el primero del orden).
   - `TheTotalIsTheSumOfThePaid` — tres pagados `1234567m`, `987654m`, `2000000m` y uno excluido → `PaidCount` 3, `Total` `4222221m`; el
     orden de `Payments` es el de los candidatos.
   - `ANegativeNetIsAProgrammingError` — neto `-1m` lanza `InvalidOperationException`.
   GREEN: `public sealed record PaymentCandidate(Guid EmployeeId, string FullName, decimal Net, string DocumentNumber, string?
   PaymentMethod, string? BankCode, BankAccountType? AccountType, string? AccountNumber) { public const string BankTransfer =
   "BankTransfer"; public const string Other = "Other"; }` (los nombres del enum de Hr, que Payroll recibe como texto);
   `BankFilePayment(Guid EmployeeId, string FullName, string DocumentDigits, string BankCode, string AccountDigits, BankAccountType
   AccountType, decimal Amount)`; `BankFileExcluded(Guid EmployeeId, string FullName, BankFileExclusionReason Reason)`;
   `BankFileMissing(Guid EmployeeId, string FullName, BankFileMissingReason Reason)`; `BankFilePlan(IReadOnlyList<BankFilePayment>
   Payments, IReadOnlyList<BankFileExcluded> Excluded, IReadOnlyList<BankFileMissing> Missing)` con `int PaidCount` y `decimal Total`
   derivados; `public static BankFilePlan Plan(IReadOnlyList<PaymentCandidate> candidates)` (montos con `PayrollRounding.ToPeso`).
4. **El archivo (CA-1).** RED en `BancolombiaPayrollFileTests`:
   - `AFileEquivalentToTheAcceptedOneMatchesPositionByPosition` — compañía `"Distribuidora Andina del Café S.A.S."`, NIT ya sin dígito
     `"900123456"`, transmisión `2026-11-27`, secuencia `'6'`, aplicación `2026-11-30`, cuenta pagadora `"12345678901"` `Savings`, fin de
     quincena `2026-11-30`, cinco pagos Bancolombia `Savings` (datos inventados): `("1020304050", "María José Gómez Ñáñez",
     "40512345678", 1234567)`, `("52123456", "Ana Pérez", "9876543210", 987654)`, `("1001002003", "Luis Ángel O'Connor",
     "11122233344", 2000000)`, `("79000111", "Beto Ramírez", "55566677788", 1500000)`, `("1144556677", "Sofía Castaño-Ruiz", "123456",
     750000)`. El resultado es exactamente `string.Join("\r\n", líneas)` con estas seis literales (sin `\r\n` al final):

     ```
     10900123456DISTRIBUIDORA AN225NOMINA    261127626113000000500000000000000000647222112345678901S
     6000001020304050MARIA JOSE GOMEZ N00000100700000040512345678S370001234567Nomina   Nom 30       
     6000000052123456ANA PEREZ         00000100700000009876543210S370000987654Nomina   Nom 30       
     6000001001002003LUIS ANGEL O CONNO00000100700000011122233344S370002000000Nomina   Nom 30       
     6000000079000111BETO RAMIREZ      00000100700000055566677788S370001500000Nomina   Nom 30       
     6000001144556677SOFIA CASTANO RUIZ00000100700000000000123456S370000750000Nomina   Nom 30       
     ```

     (cada línea tiene 95 caracteres; las de detalle terminan en espacios). Afirma además, por posición (`Substring`), en la línea de
     control: `[0]` `'1'`, `[27..30]` `"225"`, `[59..71]` doce ceros, `[94]` `'S'`; y en cada detalle: `[0]` `'6'`, `[34..43]`
     `"000001007"`, `[60]` `'S'`, `[61..63]` `"37"`, `[94]` `' '`.
   - `ACheckingPayerAndACheckingBeneficiaryUseDAnd27` — mismo archivo con la cuenta pagadora `Checking` y un pago `Checking` de
     `"1051"`: control `[94]` `'D'`; ese detalle `[34..43]` `"000001051"` y `[61..63]` `"27"`.
   - `TheReferenceCarriesTheLastDayWithTwoDigits` — fin `2026-11-15` → `[82..94]` `"Nom 15      "`; fin `2027-02-28` → `"Nom 28      "`.
   - `TheBytesAreAsciiAndTheLastLineHasNoBreak` — el texto no contiene caracteres > 0x7E, no termina en `\r\n` y separa con `\r\n`.
   - `CompanyTaxIdDigits` — `BankFileCompany.TaxIdDigits("NIT", "900.123.456-7")` → `"900123456"`; `("CC", "1.020.304.050")` →
     `"1020304050"`; `("NIT", "9001234567890")` → `null` (más de 10); `("PA", "AB12345")` → `null`; `("NIT", "")` → `null`.
   GREEN: `public sealed record PayrollBankFile(string CompanyTaxIdDigits, string CompanyName, DateOnly TransmissionDate, BatchSequence
   Sequence, DateOnly ApplicationDate, BankAccountType PayingAccountType, string PayingAccountDigits, DateOnly PeriodEnd,
   IReadOnlyList<BankFilePayment> Payments)`; `public static class BankFileCompany { public static string? TaxIdDigits(string
   documentType, string taxId); }` (NIT → `ColombianNit.WithoutCheckDigit`; otro tipo → `BankFileText.Digits`; vacío o más de 10 →
   `null`); `public static class BancolombiaPayrollFile { public const int LineLength = 95; public static string Write(PayrollBankFile
   file); }` (constantes `225`, `NOMINA`, `Nomina`, `Nom`; `InvalidOperationException` si una línea no da 95 o hay un carácter no ASCII).
   Y en `PayrollErrorCodes`: `BankFilePeriodNotApproved = "payroll.bank_file.period_not_approved"`, `BankFileAccountInvalid =
   "payroll.bank_file.account_invalid"`, `BankFileMissingData = "payroll.bank_file.missing_data"`, `BankFileNobodyToPay =
   "payroll.bank_file.nobody_to_pay"`, `BankFileCompanyDataInvalid = "payroll.bank_file.company_data_invalid"`.

Al final del bloque 1: `Modules.Payroll.UnitTests`, `Modules.Companies.UnitTests` y `Modules.Siigo.UnitTests` completas, y
`PayrollLayerTests` filtrada.

### Bloque 2 — puertos y adaptadores (lo que Payroll lee de Hr y de Companies)

5. **Empleados por id en Hr.** RED en `HrPersistenceTests.ListByIdsReturnsOnlyTheRequestedEmployeesOfTheTenant` — siembra tres empleados
   del tenant y uno de otro tenant con el mismo `documentNumber`; `ListByIdsAsync(tenant, [id1, id3, idDelOtroTenant, Guid nuevo])` →
   exactamente `id1` e `id3`, con su pago (`PaymentMethod`, `BankCode`, `BankAccountType`, `BankAccountNumber`) leído. GREEN:
   `Task<IReadOnlyList<Employee>> ListByIdsAsync(Guid tenantId, IReadOnlyCollection<EmployeeId> ids, CancellationToken cancellationToken);`
   en `IEmployeeRepository` (sin seguimiento; lista vacía sin consultar si `ids` está vacío) y su implementación en `EmployeeRepository`.
6. **Pagos por el puerto de Payroll.** RED en `PayrollHrDirectoryTests`:
   - `ListsThePaymentsOfTheRequestedEmployees` — dos empleados por la API de Hr, uno con `payment = { paymentMethod: "BankTransfer",
     bankCode: "1007", bankAccountType: "Savings", bankAccountNumber: "40512345678" }` y otro sin pago → `HrPaymentSource` con
     `PaymentMethod` `"BankTransfer"`, `BankCode` `"1007"`, `BankAccountType` `Savings`, número, `DocumentType` `"CC"`, nombre y documento;
     el otro con los cuatro en `null`.
   - `AnotherTenantSeesNoPayment` — los mismos ids pedidos con otro tenant → lista vacía.
   GREEN: `public sealed record HrPaymentSource(Guid EmployeeId, string FirstName, string LastName, string DocumentType, string
   DocumentNumber, string? PaymentMethod, string? BankCode, BankAccountType? BankAccountType, string? BankAccountNumber);` y
   `Task<IReadOnlyList<HrPaymentSource>> ListPaymentsAsync(Guid tenantId, IReadOnlyCollection<Guid> employeeIds, CancellationToken
   cancellationToken);` en `IPayrollHrDirectory`; implementación en `PayrollHrDirectory` (`PaymentMethod?.ToString()`,
   `DocumentType.ToString()`); `StrippingHrDirectory` de `PayrollApiSeeds` delega. El RED es de compilación más la prueba.
7. **Compañía con sus cuentas.** RED en `PayrollCompanyBankingTests`:
   - `MapsTheCompanyAndAllItsAccounts` — compañía creada por `POST /companies` con NIT `"900.123.456-7"` y cuentas `{ bankCode: "1007",
     accountType: "Savings", accountNumber: "12345678901", currency: "COP" }`, `{ bankCode: "1051", accountType: "Checking",
     accountNumber: "5544", currency: "COP" }` y `{ bankName: "Chase", accountNumber: "777", currency: "USD" }` →
     `PayrollCompanyBankingSource` con `Name`, `DocumentType` `"NIT"`, `TaxId` `"900.123.456-7"` y las tres cuentas en orden, con
     `BankName` `"Bancolombia"`/`"Banco Davivienda"`/`"Chase"`, `BankCode`, `AccountType` y `Currency` tal cual.
   - `AnotherTenantsCompanyIsNull` — el id pedido con otro tenant → `null`.
   GREEN: `public sealed record PayrollCompanyAccountSource(string AccountNumber, string BankName, string? BankCode, BankAccountType?
   AccountType, string Currency);`, `public sealed record PayrollCompanyBankingSource(Guid CompanyId, string Name, string DocumentType,
   string TaxId, IReadOnlyList<PayrollCompanyAccountSource> Accounts);`, `public interface IPayrollCompanyBanking {
   Task<PayrollCompanyBankingSource?> FindAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken); }`; adaptador
   `internal sealed class PayrollCompanyBanking(ICompanyRepository companies) : IPayrollCompanyBanking` en Bootstrapper
   (`DocumentType.ToWire()`), registrado en `AddPayrollModuleAdapters`. `PayrollApiHarness.CreateCompanyAsync(HttpClient client, Guid
   tenantId, string name = …, string? taxId = null, object[]? bankAccounts = null)` y `PayrollApiSeeds.SeedCompanyAsync(…, string? taxId =
   null, object[]? bankAccounts = null)`: sin los opcionales, el cuerpo de hoy.

Al final del bloque 2: `PayrollHrDirectoryTests`, `PayrollCompanyBankingTests` y `HrPersistenceTests` completas una vez, y
`PayrollLayerTests` filtrada.

### Bloque 3 — casos de uso, rutas, `exportBankFile` y auditoría (CA-1 a CA-4)

Escena de `PayrollBankFileApiTests` (calco de `PayrollExportApiTests.NewSceneAsync`; reloj del fixture en 2026-11-10 10:00 Bogotá; la
primera quincena es `2026-11-01`–`2026-11-15`): compañía `"Comercializadora QEP S.A.S."` con `SeedCompanyAsync(…, riskClass: "I",
taxId: "900.123.456-7", bankAccounts: [ { bankCode: "1007", accountType: "Savings", accountNumber: "12345678901", currency: "COP" },
{ bankCode: "1007", accountType: "Checking", accountNumber: "123456789012", currency: "COP" }, { bankCode: "1007", accountNumber:
"5550001", currency: "COP" }, { bankCode: "1007", accountType: "Savings", accountNumber: "5550002", currency: "USD" }, { bankCode:
"1051", accountType: "Savings", accountNumber: "5550003", currency: "COP" } ])`; empleados con `HireBody(setup, startDate: "2025-01-01",
amount: 1_750_905m, …)`: **Ana Pérez** (`1020304050`, Bancolombia `Savings` `40512345678`), **Carlos Díaz** (`79000111`, `bankCode`
`"1051"`, `Checking`, `998877665544`) y **Elena Ruiz** (`52123456`, `paymentMethod: "Other"`). El neto de cada uno es `929965`, el ancla
de `PayrollExportApiTests.TheFileHasTheHeaderTheRowsAndTheTotals` para ese salario y esa compañía; si el escenario cambia, el valor
esperado sale de ese ancla, nunca de la respuesta del endpoint. Los datos son inventados (seed).

8. **Validador.** RED en `PayrollRequestValidatorsTests`:
   - `ABankFileRequestNeedsAnApplicationDate` — `new BankFileRequest("12345678901", null, "A")` → error en `ApplicationDate`.
   - `TheSequenceIsOneUpperLetterOrDigit` — `"A"`, `"7"` sin errores; `null`, `""`, `"a"`, `"AB"`, `"Ñ"` → error en `Sequence`.
   - `TheAccountNumberIsNotTheValidatorsJob` — `new BankFileRequest(null, new DateOnly(2026, 11, 13), "A")` → sin errores (es
     `account_invalid` del handler, contrato).
   GREEN: `public sealed record BankFileRequest(string? AccountNumber, DateOnly? ApplicationDate, string? Sequence);` y
   `BankFileRequestValidator` (`Sequence` con `BatchSequence.TryParse`); líneas nuevas del snapshot (correr `ValidationErrorKeyTests`
   filtrada para ver el RED y luego el GREEN).
9. **`exportBankFile` (CA-2, CA-4).** RED en `PayrollBankFileApiTests.ExportBankFileFollowsTheStatusAndThePermission` — en `Draft` y en
   `Liquidated`, `period.can.exportBankFile` `false` para el cliente completo; tras aprobar, `true` para el completo y `false` para un
   cliente con sólo `payroll.period.read`; tras cerrar, `true`; tras reabrir (`Reopened`), `false`. GREEN: `PayrollPeriodCanDto(…, bool
   Export, bool ExportBankFile)` y en `PeriodComposer.HeaderAsync` `ExportBankFile: period.Status is PayrollPeriodStatus.Approved or
   PayrollPeriodStatus.Closed && permissions.Contains(PayrollPermissions.PeriodApprove)`.
10. **Preview (CA-2, CA-3).** RED en `PayrollBankFileApiTests`:
    - `ThePreviewListsThePayingAccountsAndWhoIsPaid` — aprobado → `GET …/bank-file/preview` `200` con `accounts` exactamente
      `[{ accountNumber: "12345678901", bankName: "Bancolombia", accountType: "Savings" }, { accountNumber: "123456789012", bankName:
      "Bancolombia", accountType: "Checking" }]`, `paidCount` `2`, `total` `1859930`, `excluded` `[{ employeeId: <Elena>, fullName:
      "Elena Ruiz", reason: "PaymentOther" }]`, `missing` `[]`. Deja `Payroll_bank_file_preview_devuelve_200.json`.
    - `ThePreviewNamesTheMissingData` — otra escena con tres empleados más, aprobada: uno sin pago → `PaymentMethodMissing`; uno con
      `bankName` `"Banco de mi pueblo"` (sin código) → `BankCodeMissing`; uno con `documentType` `"PA"`, `documentNumber` `"AB123456"` y
      pago Bancolombia completo → `DocumentNotNumeric`; cada uno con su `employeeId` y `fullName`.
    - `ThePreviewOfAnUnapprovedPeriodIs422` — en `Draft` → `422` `payroll.bank_file.period_not_approved`; en `Liquidated` y en
      `Reopened`, lo mismo. Deja `Payroll_bank_file_preview_sin_aprobar_devuelve_422.json` (el de `Liquidated`).
    GREEN: `BankFileDtos.cs` (`PayingAccountDto(string AccountNumber, string BankName, string AccountType)`,
    `BankFileEmployeeDto(Guid EmployeeId, string FullName, string Reason)`, `PayrollBankFilePreviewDto(IReadOnlyList<PayingAccountDto>
    Accounts, int PaidCount, decimal Total, IReadOnlyList<BankFileEmployeeDto> Excluded, IReadOnlyList<BankFileEmployeeDto> Missing)` con
    la nota BFF); `public sealed class BankFileSources(IPayrollPeriodRepository periods, IPayrollResultStore results, IPayrollHrDirectory
    hr, IPayrollCompanyBanking companies)` con `Task<BankFileContext> LoadAsync(Guid tenantId, Guid periodId, CancellationToken
    cancellationToken)` (404 `PayrollNotFound.Period`; `period_not_approved` fuera de `Approved`/`Closed`; compañía nula →
    `PayrollNotFound.Company`; candidatos de resultados + `ListPaymentsAsync`; `BankFilePlanner.Plan`; cuentas con
    `PayingAccount.IsPaying`) y `BankFileContext(PayrollPeriod Period, PayrollCompanyBankingSource Company, BankFilePlan Plan,
    IReadOnlyList<PayingAccount> Accounts)`; `PreviewBankFileQuery(Guid TenantId, Guid PeriodId) : IQuery<PayrollBankFilePreviewDto>` y
    su handler (`PayrollAuthorization.EnsureAsync(…, PeriodRead, PeriodApprove)`); ruta `GET /periods/{periodId:guid}/bank-file/preview`
    con `RequireAuthorization(PayrollPermissions.PeriodApprove)`, `Produces<PayrollBankFilePreviewDto>()`, 403, 404, 422; registro en
    `AddPayrollModule`.
11. **Descarga (CA-1, CA-3, CA-4).** RED en `PayrollBankFileApiTests`:
    - `TheDownloadIsTheBancolombiaFileOfTheApprovedPeriod` — aprobado → `POST …/bank-file` con `{ accountNumber: "12345678901",
      applicationDate: "2026-11-13", sequence: "A" }` → `200`, `Content-Type` `text/plain`, nombre
      `bancolombia-nomina-2026-11-01-a-2026-11-15.txt`, y el cuerpo es exactamente estas tres líneas unidas por `\r\n`, sin salto final:

      ```
      10900123456COMERCIALIZADORA225NOMINA    261110A26111300000200000000000000000185993012345678901S
      6000001020304050ANA PEREZ         00000100700000040512345678S370000929965Nomina   Nom 15       
      6000000079000111CARLOS DIAZ       00000105100000998877665544S270000929965Nomina   Nom 15       
      ```

      y `CountAuditEntriesAsync(factory, "payroll.period.bank_file_downloaded", periodId)` es `1`. Deja
      `Payroll_bank_file_post_devuelve_200.json`.
    - `AClosedPeriodDownloadsToo` — aprobado y cerrado → `200`, dos detalles.
    - `MissingDataBlocksTheDownload` — la escena de `ThePreviewNamesTheMissingData` → `422` `payroll.bank_file.missing_data`, y la auditoría
      sigue en `0`. Deja `Payroll_bank_file_post_datos_faltantes_devuelve_422.json`.
    - `NobodyToPayIs422` — escena con un solo empleado y pago «Otro», aprobada → `422` `payroll.bank_file.nobody_to_pay`.
    - `AnAccountThatIsNotPayingIs422OnItsField` — `"123456789012"` (12 dígitos), `"5550003"` (Davivienda), `"5550001"` (sin tipo),
      `"5550002"` (USD), `"999"` (no es de la compañía) y `null` → `422` `payroll.bank_file.account_invalid` con `errors.accountNumber`.
      Deja `Payroll_bank_file_post_cuenta_invalida_devuelve_422.json` (el de 12 dígitos).
    - `InvalidCompanyDataIs422` — compañía con NIT `"9001234567890"` (13 dígitos) → `422` `payroll.bank_file.company_data_invalid`.
    - `TheApplicationDateAndTheSequenceAreValidated` — `applicationDate` `"2026-11-09"` (ayer) y `"2027-02-09"` (hoy + 91) → `422`
      `validation.failed` con `errors.applicationDate`; `"2027-02-08"` (hoy + 90) → `200`; `sequence` `"a"` y `"AB"` → `errors.sequence`.
      Deja `Payroll_bank_file_post_fecha_invalida_devuelve_422.json` (el de ayer).
    - `TheDownloadOfAnUnapprovedPeriodIs422` — `Liquidated` y `Reopened` → `422` `payroll.bank_file.period_not_approved`.
    GREEN: `PayrollBankFileDownload(byte[] Content, string FileName)`; `GenerateBankFileCommand(Guid TenantId, Guid PeriodId,
    BankFileRequest Request) : ICommand<PayrollBankFileDownload>` y `GenerateBankFileHandler(IExecutionContext, ITenantModules,
    ITenantClock, BankFileSources, IValidator<BankFileRequest>, IPayrollAuditPublisher, IPayrollUnitOfWork)` en el orden de la decisión 8
    de §1 (`PayrollDomainException(BankFileAccountInvalid, …, { ["accountNumber"] = [mensaje] })` para la cuenta);
    `PayrollAuditActions.BankFileDownloaded`; ruta `POST /periods/{periodId:guid}/bank-file` con `Accepts<BankFileRequest>`,
    `Produces(200, contentType: "text/plain")`, 403, 404, 422, y `Results.File(file.Content, "text/plain", file.FileName)`; registro.
    `ApiEvidence.WriteAsync` guarda como texto el cuerpo de una respuesta que no es `application/json` ni `application/problem+json`.
12. **Permisos y aislamiento (CA-4).** RED:
    - `PayrollBankFileApiTests.WithoutApproveBothRoutesAre403` — cliente con `payroll.period.read` y `payroll.period.manage` → `403` en el
      `GET` y en el `POST`; cliente con sólo `payroll.period.approve` (sin `read`, decisión 1) → `403`; la auditoría sigue en `0`. Deja
      `Payroll_bank_file_post_sin_permiso_devuelve_403.json`.
    - `PayrollIsolationApiTests.AnotherTenantsPeriodIsForbiddenEverywhere` suma a `Routes` `new("bank-file-preview", HttpMethod.Get,
      "/bank-file/preview", false, null)` y `new("bank-file", HttpMethod.Post, "/bank-file", false, () => JsonContent.Create(new {
      accountNumber = "12345678901", applicationDate = "2026-11-10", sequence = "A" }))`: 403 con la sesión de otro tenant y 404 con el id
      del otro tenant en la ruta propia.
    GREEN: lo de los pasos 10 y 11 ya lo cumple; si algo falla, se corrige el orden de la autorización. Se cierra con
    `docs/glosario.md` (los tres términos) y la descripción de «Aprobar nómina» en `PayrollRegistration` («Permite aprobar una quincena
    liquidada y descargar su archivo plano para el banco.»).

Al final del bloque 3: `PayrollBankFileApiTests`, `PayrollIsolationApiTests`, `PayrollPeriodApiTests` y `PayrollExportApiTests`
completas una vez («Exportar a Excel» sigue igual), y `ValidationErrorKeyTests`, `PayrollLayerTests` y `CompositionRootTests` filtradas.

Cobertura: CA-1 → pasos 4 y 11 (`TheDownloadIsTheBancolombiaFileOfTheApprovedPeriod`); CA-2 → pasos 9, 10
(`ThePreviewOfAnUnapprovedPeriodIs422`) y 11 (`TheDownloadOfAnUnapprovedPeriodIs422`); CA-3 → pasos 3, 10 y 11
(`MissingDataBlocksTheDownload`); CA-4 → pasos 11 (auditoría) y 12. El neto 0 se cubre en el dominio (`OtherAndZeroNetAreExcluded`):
la API no tiene cómo producir un neto 0 aprobado sin sembrar a mano una deducción del tamaño exacto del neto.

Evidencia (cada archivo lo deja la prueba nombrada con `ApiEvidence.WriteAsync` de `tests/Shared/ApiEvidence.cs`, en
`TestResults/evidencia/`, contrato `{ prueba, peticion, respuesta }` de `docs/evidencia.md`, sólo con datos de seed de la escena):

| Archivo | Prueba |
| --- | --- |
| `Payroll_bank_file_preview_devuelve_200.json` | `PayrollBankFileApiTests.ThePreviewListsThePayingAccountsAndWhoIsPaid` |
| `Payroll_bank_file_preview_sin_aprobar_devuelve_422.json` | `PayrollBankFileApiTests.ThePreviewOfAnUnapprovedPeriodIs422` |
| `Payroll_bank_file_post_devuelve_200.json` | `PayrollBankFileApiTests.TheDownloadIsTheBancolombiaFileOfTheApprovedPeriod` |
| `Payroll_bank_file_post_datos_faltantes_devuelve_422.json` | `PayrollBankFileApiTests.MissingDataBlocksTheDownload` |
| `Payroll_bank_file_post_cuenta_invalida_devuelve_422.json` | `PayrollBankFileApiTests.AnAccountThatIsNotPayingIs422OnItsField` |
| `Payroll_bank_file_post_fecha_invalida_devuelve_422.json` | `PayrollBankFileApiTests.TheApplicationDateAndTheSequenceAreValidated` |
| `Payroll_bank_file_post_sin_permiso_devuelve_403.json` | `PayrollBankFileApiTests.WithoutApproveBothRoutesAre403` |

## 7. Atajos prohibidos

- Evidencia tomada a mano (un `curl` o una captura del agente): sólo la que dejan las pruebas.
- Datos reales en una captura o un `.json`: sólo datos de seed. Ningún nombre, documento, NIT ni número de cuenta del archivo de ejemplo
  de la carpeta contenedora entra en el código, las pruebas, la evidencia, los commits ni la tarjeta.
- Armar el archivo en el handler o en el endpoint (`StringBuilder` ahí): el formato vive en `BancolombiaPayrollFile`, en el dominio.
- Leer Hr o Companies por SQL crudo, o referenciar `Modules.Hr`/`Modules.Companies` desde Payroll: se lee por `IPayrollHrDirectory` e
  `IPayrollCompanyBanking`.
- Sumar las cuentas bancarias a `HrCompanyRef`/`IHrCompanyLookup`.
- Copiar `NitWithoutCheckDigit` en Payroll en vez de extraerlo, o cambiar su comportamiento al moverlo.
- Tomar el documento, el nombre o los datos bancarios del resultado guardado, o tomar el neto de Hr.
- Un código de error, un campo, un motivo o un estado fuera del contrato (por ejemplo un `payroll.bank_file.date_invalid` en vez de
  `validation.failed`, o un motivo `NegativeNet`).
- Corregir en silencio lo que el contrato rechaza: pasar `sequence` a mayúscula, recortar una cuenta de 12 dígitos a 11, o elegir otra
  cuenta pagadora.
- Auditar el preview o un `POST` rechazado, o auditar fuera de la unidad de trabajo.
- Pruebas tautológicas: el archivo esperado se escribe como literal (los de §6), nunca armado con `BankFileText` ni con el escritor; el
  total y el neto esperados son literales del ancla, nunca leídos de la respuesta.
- Simular el planificador, el escritor, `BankFileSources` o los adaptadores en las pruebas de API: base real con Testcontainers y
  empleados y compañías creados por sus APIs, como las vecinas. El único doble es el reloj del fixture (`MutableTenantClock`), que ya
  existe.
- `Set-Content`/`Out-File` sobre un `.cs`.

## 8. Lo que queda al criterio del implementador

- El texto de los mensajes nuevos (español colombiano, tuteando, sin el valor enviado) y la redacción de la nota BFF y de los
  comentarios.
- Si `BankFileContext` es un record público o interno, y si `BankFileSources` arma también los `PayingAccountDto` o lo hace el handler
  del preview, mientras ambos handlers usen la misma carga.
- Cómo calcula `BancolombiaPayrollFile.Write` cada línea (concatenación o `StringBuilder`), mientras el resultado sea el de las pruebas.
- Si `ListByIdsAsync` incluye los contratos (el archivo no los usa: sin `Include` es suficiente).
- El nombre de los métodos privados de los endpoints (`GetBankFilePreviewAsync`, `GenerateBankFileAsync` u otros parecidos).
- Cómo arma cada prueba de API su escena (helper privado en la clase o métodos compartidos), mientras use los seeds del harness y los
  valores literales de §6.
- Casos adicionales de `ColombianNitTests` y de `BankFileTextTests`, mientras los de §6 estén.
