# Festivos, lectura de celdas de Excel y zona IANA compartidos

Rama `fix/shared-holidays-excel-iana`. Plan cerrado: el implementador no decide nada fuera de la sección 8.

## 1. Qué y por qué

Tarjeta, copiada tal cual:

> [backend] Compartir festivos, lectura de celdas de Excel y normalización de zona IANA. Origen: revisión global de duplicación, 2026-12-11. Esfuerzo S por cada parte.
> 1. Festivos: `ColombianHolidays` vive en `Messaging.Domain`, y Payroll y Scheduling copian el bucle por años y la comprobación "CO". Mover el calendario a BuildingBlocks y agregar `HolidayCalendar.Between(desde, hasta)`.
> 2. Celdas de Excel: `ClosedXmlServiceContractsImporter` no tiene la protección de ceros a la izquierda (`PaddedDigits`) que sí tienen Hr y Payroll: una cédula o un código con ceros adelante se pierde al importar. Crear un `ExcelCell.ReadText` compartido.
> 3. Zona horaria: hay tres variantes de `TryNormalize` IANA. La de Quotations (`OrderListing.cs`) captura menos excepciones que las otras dos. Dejar un `IanaTimeZone.TryNormalize` único.
> Bug derivado: el caso 2 es un bug real en ServiceContracts. Agregar una prueba con una cédula `0012345`.

Prototipo: no aplica
Necesidad: ninguna
Evidencia: ninguna

Criterios de aceptación:

- **C1.** `ColombianHolidays` vive en `BuildingBlocks.Domain` y existe `HolidayCalendar.Between(desde, hasta)`; Payroll, Scheduling y Soporte dejan de copiar el bucle por años y la comprobación `"CO"`.
- **C2.** Existe `ExcelCell.ReadText` compartido y lo usan los importadores de Hr, Payroll y ServiceContracts.
- **C3.** Existe un único `IanaTimeZone.TryNormalize` y lo usan Tenancy, Wms y Quotations; Quotations rechaza con `order.time_zone_invalid` también cuando el sistema lanza `InvalidTimeZoneException` (hoy sale 500).
- **C4.** Una celda de «Número de documento» con el valor `12345` y formato `0000000` se importa en ServiceContracts como `0012345`.

Verificado en el código (2026-12-11, rama recién salida de `develop`):

- `src/Modules/Messaging/Modules.Messaging.Domain/ColombianHolidays.cs`: `For(year)`, `EasterSunday`, `Upcoming`, con caché por año.
- Bucle por años copiado en `src/Bootstrapper/PayrollHolidayCalendar.cs` (`Between`, sin país) y `src/Bootstrapper/SchedulingHolidayCalendar.cs` (`SchedulingHolidays.Between`, con `"CO"` y `from > to`). La comprobación `"CO"` también está en `src/Bootstrapper/SupportBusinessCalendarSource.cs` (`SupportBusinessCalendar.From`). `HrBusinessCalendarSource` reutiliza `SupportBusinessCalendar` y no copia nada.
- `PaddedDigits` + `DigitsOnlyFormat` (`^0+$`) en `Modules.Hr.Infrastructure/Excel/ClosedXmlEmployeeImporter.cs`, `ClosedXmlMedicalExamImporter.cs` y `Modules.Payroll.Infrastructure/Excel/ClosedXmlInputsImporter.cs`. `ClosedXmlServiceContractsImporter.Cell` lee el número con `"0.##########"`: `12345` con formato `0000000` sale `12345`.
- Las tres validaciones IANA: `Tenant.ValidateTimeZone` (`Modules.Tenancy.Domain/Tenant.cs:565`, captura `TimeZoneNotFoundException` e `InvalidTimeZoneException`), `ShiftTimeZones.TryNormalize` (`Modules.Wms.Domain/Shifts/ShiftTimeZones.cs`, las dos más un tope de 64) y `OrderListing.EnsureValidTimeZone` (`Modules.Quotations.Application/OrderListing.cs:16`, sólo `TimeZoneNotFoundException`). Scheduling no tiene variante propia.

## 2. Diseño

### Parte 1: festivos

- **Pieza:** `ColombianHolidays` se mueve sin cambios de lógica a `src/BuildingBlocks/BuildingBlocks.Domain/Calendar/ColombianHolidays.cs`, namespace `BuildingBlocks.Domain.Calendar`. Al lado, `HolidayCalendar` (estática, pública):
  - `IReadOnlySet<DateOnly> Between(DateOnly from, DateOnly to)`: los festivos nacionales de Colombia en `[from, to]`, cruzando años; vacío si `from > to`.
  - `bool IsColombia(string? country)`: `country?.Trim()` igual a `"CO"` sin distinguir mayúsculas. Es la comprobación que hoy repiten Scheduling y Soporte.
- **Capa:** `BuildingBlocks.Domain`, que ya referencian todos los `Modules.*.Domain` (y por transitividad Application y Bootstrapper): no hace falta ninguna referencia nueva entre proyectos. Es BCL puro (`ConcurrentDictionary`).
- **Patrón:** regla compartida en `BuildingBlocks.Domain`, como `DocumentTypesByCountry` y `DocumentNumberFormat` (carpeta `Identification`) o `SupportedLanguages` (`Localization`).
- **Adaptadores:** siguen en Bootstrapper con sus puertos (`IPayrollHolidayCalendar`, `ISchedulingHolidayCalendar`, `ISupportBusinessCalendarSource`): Scheduling y Soporte leen el país con `ITenantDirectory` de Tenancy. `PayrollHolidayCalendar.Between` y `SchedulingHolidays.Between` quedan como una línea que delega en `HolidayCalendar`, para que sus pruebas actuales sigan amarrando el comportamiento. `SupportBusinessCalendar.From` usa `HolidayCalendar.IsColombia`.
- **Consumidores del namespace que cambia** (`Modules.Messaging.Domain` → `BuildingBlocks.Domain.Calendar`):
  - `src/Modules/Messaging/Modules.Messaging.Domain/BusinessHoursSchedule.cs` (líneas 167 y 193; hoy lo ve sin `using` por estar en el mismo namespace).
  - `src/Bootstrapper/PayrollHolidayCalendar.cs`, `src/Bootstrapper/SchedulingHolidayCalendar.cs`, `src/Bootstrapper/SupportBusinessCalendarSource.cs`.
  - `tests/Bootstrapper/Bootstrapper.UnitTests/SchedulingHolidayCalendarTests.cs` (cref), `tests/Bootstrapper/Bootstrapper.UnitTests/SupportBusinessCalendarTests.cs` (línea 58), `tests/Modules/Messaging/Modules.Messaging.UnitTests/ColombianHolidaysTests.cs` (se mueve).
  - Comentarios que dicen «vive en Mensajería»: `src/Modules/Payroll/Modules.Payroll.Application/IPayrollHolidayCalendar.cs`, `src/Modules/Scheduling/Modules.Scheduling.Application/ISchedulingHolidayCalendar.cs`, los tres adaptadores, `src/Bootstrapper/QepServiceCollectionExtensions.cs:3266` y `.claude/rules/soporte-tickets.md:28`. `tests/Shared/TestHostPool/TestHostPool.cs:72` sólo nombra la clase y sigue siendo cierto.
- **Descartadas:** mover los adaptadores a la Infrastructure de cada módulo (cambia el registro en DI y no lo pide la tarjeta); dejar `ColombianHolidays` en Messaging con un reenvío (deja dos nombres para lo mismo); un `HolidayCalendar.Between(country, from, to)` único (Payroll es ley colombiana sin mirar el país, y la tarjeta nombra `Between(desde, hasta)`).

### Parte 2: celdas de Excel

- **Pieza:** `ExcelCell` (estática, pública, `partial` por el `GeneratedRegex`) en `src/BuildingBlocks/BuildingBlocks.Infrastructure/Excel/ExcelCell.cs`, namespace `BuildingBlocks.Infrastructure.Excel`, con `string? ReadText(IXLCell cell)`. Es exactamente el `Cell` de `ClosedXmlEmployeeImporter`: fecha → `yyyy-MM-dd` invariante; número con formato de sólo ceros → `PaddedDigits` (relleno a la longitud del formato, entero exacto hasta 2^53, si no `GetFormattedString`); otro número → `"0.##########"` invariante; lo demás → `GetString()`; recortado, y `null` si queda vacío.
- **Capa:** `BuildingBlocks.Infrastructure`. `BuildingBlocks.Domain` no puede llevar ClosedXML. No existe hoy un proyecto compartido con ClosedXML: lo referencian sólo los `Modules.*.Infrastructure`. Los tres importadores que lo usan (Hr, Payroll y ServiceContracts Infrastructure) **ya referencian** `BuildingBlocks.Infrastructure`, así que no hay referencia nueva entre proyectos.
- **Cambio de dependencias, registrado:** `BuildingBlocks.Infrastructure.csproj` suma `<PackageReference Include="ClosedXML" />` (la versión ya está en `Directory.Packages.props`). Los `packages.lock.json` de los proyectos que dependen de `BuildingBlocks.Infrastructure` y no tenían ClosedXML cambian y se regeneran con `dotnet restore --force-evaluate` en el mismo commit. Precedente del patrón: `BuildingBlocks.Infrastructure` ya envuelve librerías compartidas (`HtmlSanitizer` en `RichText`, `SixLabors.ImageSharp` en `Imaging`). No toca `tests/ArchitectureTests/` ni agrega referencias entre módulos, así que no debería disparar el aviso «Requiere autorización del owner»; si el gate lo da igual, se registra en el cierre.
- **Consumidores:** `ClosedXmlEmployeeImporter`, `ClosedXmlMedicalExamImporter` (Hr), `ClosedXmlInputsImporter` (Payroll) y `ClosedXmlServiceContractsImporter` reemplazan su `Cell` privado por `ExcelCell.ReadText(row.Cell(column))` y borran `PaddedDigits` y `DigitsOnlyFormat`.
- **Cambio de comportamiento deliberado:** ServiceContracts conserva ahora los ceros a la izquierda de una celda numérica con formato de sólo ceros (C4).
- **Desviación declarada:** `ClosedXmlInputsImporter` (Payroll) no tenía la rama de fecha. Con `ExcelCell` una celda con tipo fecha llega como `yyyy-MM-dd` en vez del texto regional de `GetString()`. Las novedades no tienen columnas de fecha (`InputsImportColumns`), y el analizador no repite el texto crudo en sus mensajes. Una fecha en una columna numérica se rechazaba antes y se sigue rechazando. Se nombra en el comentario de cierre.
- **Fuera de alcance:** `ClosedXmlLegalParameterImporter` (Hr), `ClosedXmlCustomerImporter` y `ClosedXmlInitialBalanceSheetReader` (Wms). El de parámetros legales no tiene `PaddedDigits`, y aplicarlo redondearía un decimal con formato `0` (`GetFormattedString`). Los otros dos no los nombra la tarjeta, y Wms Infrastructure no referencia `BuildingBlocks.Infrastructure`.
- **Descartadas:** un proyecto nuevo `BuildingBlocks.Excel` (capa nueva y tres referencias nuevas entre proyectos; cambio de arquitectura); copiar `PaddedDigits` en ServiceContracts (es la duplicación que la tarjeta quita); formatear como texto la columna de documento en la plantilla (no arregla los archivos ya hechos y la tarjeta no lo pide).

### Parte 3: zona IANA

- **Pieza:** `IanaTimeZone` (estática, pública) en `src/BuildingBlocks/BuildingBlocks.Domain/TimeZones/IanaTimeZone.cs`, namespace `BuildingBlocks.Domain.TimeZones`:
  - `bool TryNormalize(string? value, [NotNullWhen(true)] out string? id)`: vacío o espacios → `false`. Si no, `TimeZoneInfo.FindSystemTimeZoneById(value.Trim())`: `HasIanaId` → `true` con `id = zone.Id`; sin IANA, `TimeZoneNotFoundException` o `InvalidTimeZoneException` → `false`.
  - `internal` sobrecarga con `Func<string, TimeZoneInfo> findSystemTimeZone`, para que la prueba simule el borde del sistema (datos de zona corruptos, que no se pueden provocar de forma portable). `BuildingBlocks.Domain.csproj` suma `<InternalsVisibleTo Include="Bootstrapper.UnitTests" />`, como ya lo tiene `BuildingBlocks.Infrastructure.csproj:17`.
- **Capa:** `BuildingBlocks.Domain` (BCL puro), visible desde `Modules.Tenancy.Domain`, `Modules.Wms.Domain` y `Modules.Quotations.Application`. No hay referencias nuevas entre proyectos.
- **Consumidores:**
  - `Tenant.ValidateTimeZone`: `IanaTimeZone.TryNormalize(value, out var id) ? id : throw new TenantDomainException("tenancy.settings.time_zone.invalid", "Time zone must be a valid IANA time zone.")`.
  - `ShiftTimeZones.TryNormalize`: conserva `MaxLength = 64` y su chequeo (es el largo de la columna en Wms), y delega el resto en `IanaTimeZone.TryNormalize`.
  - `OrderListing.EnsureValidTimeZone`: vacío → `return`; `IanaTimeZone.TryNormalize` → `return`; si no, el mismo `QuotationsDomainException("order.time_zone_invalid", …)`.
- **Cambio de comportamiento deliberado:** en Quotations, una `InvalidTimeZoneException` pasa de 500 a 422 `order.time_zone_invalid`.
- **Desviación declarada:** `Tenant.ValidateTimeZone` tenía un mensaje propio para `InvalidTimeZoneException` («Time zone data is invalid.»). Desde ahora usa el mismo de zona inválida. El código (`tenancy.settings.time_zone.invalid`) y el 422 no cambian. Sólo pasa con los datos de zona del sistema corruptos, nunca por lo que mande un cliente. Se nombra en el comentario de cierre.
- **Descartadas:** que `TryNormalize` devuelva el `TimeZoneInfo` (los tres consumidores guardan o comparan el id); llevar el tope de 64 al helper (es de la columna de Wms, no de IANA); un resultado de tres estados para conservar el mensaje de Tenant (complica el helper por un caso que ningún cliente provoca).

## 3. Código a imitar

| Pieza nueva | Imitar |
| --- | --- |
| `BuildingBlocks.Domain/Calendar/ColombianHolidays.cs` | se mueve con `git mv` desde `src/Modules/Messaging/Modules.Messaging.Domain/ColombianHolidays.cs` |
| `BuildingBlocks.Domain/Calendar/HolidayCalendar.cs` | `SchedulingHolidays.Between` en `src/Bootstrapper/SchedulingHolidayCalendar.cs` (bucle y `from > to`) y `SupportBusinessCalendar.From` en `src/Bootstrapper/SupportBusinessCalendarSource.cs` (`"CO"`) |
| `BuildingBlocks.Infrastructure/Excel/ExcelCell.cs` | `Cell`, `PaddedDigits` y `DigitsOnlyFormat` de `src/Modules/Hr/Modules.Hr.Infrastructure/Excel/ClosedXmlEmployeeImporter.cs` |
| `BuildingBlocks.Domain/TimeZones/IanaTimeZone.cs` | `src/Modules/Wms/Modules.Wms.Domain/Shifts/ShiftTimeZones.cs` |
| `Bootstrapper.UnitTests/Calendar/HolidayCalendarTests.cs` | `tests/Bootstrapper/Bootstrapper.UnitTests/PayrollHolidayCalendarTests.cs` y `SchedulingHolidayCalendarTests.cs` |
| `Bootstrapper.UnitTests/Excel/ExcelCellTests.cs` | `NumericCellsKeepTheirDisplayedDigits` en `tests/Modules/Hr/Modules.Hr.IntegrationTests/EmployeeImportApiTests.cs:416-444`; carpeta como `tests/Bootstrapper/Bootstrapper.UnitTests/Imaging/` |
| `Bootstrapper.UnitTests/TimeZones/IanaTimeZoneTests.cs` | `ShiftScheduleCalculatorTests.TimeZonesAreNormalizedAndOnlyIanaPasses` en `tests/Modules/Wms/Modules.Wms.UnitTests/Shifts/ShiftScheduleCalculatorTests.cs:226` |
| `Modules.ServiceContracts.IntegrationTests/ClosedXmlServiceContractsImporterTests.cs` | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/ClosedXmlInputsImporterTests.cs` (lector puro, sin contenedor, en el proyecto de integración que tiene `InternalsVisibleTo`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; «No inventar»; «La autoridad es el código» (se corrigen los comentarios y las reglas que dicen «vive en Mensajería» o «repetido»); commits con `Session:` y `Co-Authored-By:`; comprobar la rama antes de commitear.
- `CLAUDE.md` § Convenciones del backend: capas verificadas por `tests/ArchitectureTests/`. Este cambio no las toca.
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición y nunca con `Set-Content`; revisar `git diff --cached` sin mojibake; `dotnet build | tail` oculta el exit code; un subagente en un worktree trabaja con rutas absolutas del worktree.
- `CLAUDE.md` § Verificación y § Ejecución de planes: TDD filtrado por nombre de prueba, el implementador no corre el gate, un bloque por parte.
- `.claude/rules/build-y-despliegue.md:45-53`: un cambio de paquetes se commitea **junto** con los `packages.lock.json` regenerados (`dotnet restore --force-evaluate`), o el `docker build` en `--locked-mode` muere con `NU1004`.
- `.claude/rules/build-y-despliegue.md:85`: precedente de `BuildingBlocks.Infrastructure` como dueño de una librería compartida (ImageSharp).
- `.claude/rules/soporte-tickets.md:26-30`: el calendario de Soporte no se «unifica» con `BusinessHoursSchedule`. Se respeta: sólo cambia de dónde sale `ColombianHolidays`. La frase «en Bootstrapper por `ColombianHolidays`» se corrige (sigue en Bootstrapper por `ITenantDirectory`).
- `.claude/rules/wms.md:340-343`: la zona de los turnos se valida como `Tenant.ValidateTimeZone`. Se corrige «repetido porque el dominio de Wms no ve el de Tenancy»: ahora los dos usan `IanaTimeZone`.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada por nombre mientras se itera, nunca dos corridas de Testcontainers a la vez.
- Atajos base: `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.33.0/docs/atajos.md` (sección 7).

## 5. Archivos

Parte 1:

- Mover `src/Modules/Messaging/Modules.Messaging.Domain/ColombianHolidays.cs` a `src/BuildingBlocks/BuildingBlocks.Domain/Calendar/ColombianHolidays.cs`: el calendario de festivos de Colombia, namespace `BuildingBlocks.Domain.Calendar`.
- Crear `src/BuildingBlocks/BuildingBlocks.Domain/Calendar/HolidayCalendar.cs`: `Between(from, to)` e `IsColombia(country)`.
- Modificar `src/Modules/Messaging/Modules.Messaging.Domain/BusinessHoursSchedule.cs`: sólo el `using` nuevo.
- Modificar `src/Bootstrapper/PayrollHolidayCalendar.cs`: `Between` delega en `HolidayCalendar.Between`, con `using` y comentario corregidos.
- Modificar `src/Bootstrapper/SchedulingHolidayCalendar.cs`: `SchedulingHolidays.Between` = `IsColombia ? Between : vacío`, con `using` y comentario corregidos.
- Modificar `src/Bootstrapper/SupportBusinessCalendarSource.cs`: `From` usa `IsColombia`, con `using` y comentario corregidos.
- Modificar `src/Modules/Payroll/Modules.Payroll.Application/IPayrollHolidayCalendar.cs` y `src/Modules/Scheduling/Modules.Scheduling.Application/ISchedulingHolidayCalendar.cs`: sólo el comentario sobre dónde vive el calendario.
- Modificar `src/Bootstrapper/QepServiceCollectionExtensions.cs:3266`: sólo el comentario.
- Modificar `.claude/rules/soporte-tickets.md:28`: el motivo de que el adaptador viva en Bootstrapper.
- Crear `tests/Bootstrapper/Bootstrapper.UnitTests/Calendar/HolidayCalendarTests.cs`: pruebas de `Between` e `IsColombia`.
- Mover `tests/Modules/Messaging/Modules.Messaging.UnitTests/ColombianHolidaysTests.cs` a `tests/Bootstrapper/Bootstrapper.UnitTests/Calendar/ColombianHolidaysTests.cs`: las mismas pruebas, con namespace y `using` nuevos.
- Modificar `tests/Bootstrapper/Bootstrapper.UnitTests/SchedulingHolidayCalendarTests.cs` y `SupportBusinessCalendarTests.cs`: sólo el `using` (y el comentario que dice «vive en Mensajería»).

Parte 2:

- Modificar `src/BuildingBlocks/BuildingBlocks.Infrastructure/BuildingBlocks.Infrastructure.csproj`: `PackageReference` a ClosedXML.
- Crear `src/BuildingBlocks/BuildingBlocks.Infrastructure/Excel/ExcelCell.cs`: `ReadText(IXLCell)`, la lectura de una celda como texto invariante con los ceros a la izquierda.
- Modificar `src/Modules/Hr/Modules.Hr.Infrastructure/Excel/ClosedXmlEmployeeImporter.cs` y `ClosedXmlMedicalExamImporter.cs`: usan `ExcelCell.ReadText` y borran `Cell`, `PaddedDigits` y `DigitsOnlyFormat`.
- Modificar `src/Modules/Payroll/Modules.Payroll.Infrastructure/Excel/ClosedXmlInputsImporter.cs`: lo mismo.
- Modificar `src/Modules/ServiceContracts/Modules.ServiceContracts.Infrastructure/Excel/ClosedXmlServiceContractsImporter.cs`: usa `ExcelCell.ReadText` (arregla los ceros a la izquierda).
- Modificar los `packages.lock.json` que cambie `dotnet restore --force-evaluate`: el grafo con ClosedXML transitivo.
- Crear `tests/Bootstrapper/Bootstrapper.UnitTests/Excel/ExcelCellTests.cs`: pruebas de `ReadText`.
- Crear `tests/Modules/ServiceContracts/Modules.ServiceContracts.IntegrationTests/ClosedXmlServiceContractsImporterTests.cs`: la cédula `0012345` (C4).

Parte 3:

- Modificar `src/BuildingBlocks/BuildingBlocks.Domain/BuildingBlocks.Domain.csproj`: `InternalsVisibleTo` de `Bootstrapper.UnitTests`.
- Crear `src/BuildingBlocks/BuildingBlocks.Domain/TimeZones/IanaTimeZone.cs`: `TryNormalize` único.
- Modificar `src/Modules/Tenancy/Modules.Tenancy.Domain/Tenant.cs`: `ValidateTimeZone` usa `IanaTimeZone`.
- Modificar `src/Modules/Wms/Modules.Wms.Domain/Shifts/ShiftTimeZones.cs`: tope de 64 más `IanaTimeZone`, con el comentario corregido.
- Modificar `src/Modules/Quotations/Modules.Quotations.Application/OrderListing.cs`: `EnsureValidTimeZone` usa `IanaTimeZone`.
- Modificar `.claude/rules/wms.md:343`: ya no está «repetido».
- Crear `tests/Bootstrapper/Bootstrapper.UnitTests/TimeZones/IanaTimeZoneTests.cs`: pruebas de `TryNormalize`.

## 6. Pasos

Tres bloques, uno por parte, en este orden. Cada paso es un commit. El RED de un tipo que no existe es un fallo de compilación, y su evidencia es la salida del build. Las pruebas que ya existen y amarran el comportamiento (`PayrollHolidayCalendarTests`, `SchedulingHolidayCalendarTests`, `SupportBusinessCalendarTests`, `HrBusinessCalendarSourceTests`, `ListOrdersHandlerTests.ListRejectsATimeZoneThatIsNotIana`, `TenantTests.*TimeZone*`, `ShiftScheduleCalculatorTests.TimeZonesAreNormalizedAndOnlyIanaPasses`, `ReplaceWarehouseShiftsValidatorTests.AnUnknownTimeZoneNamesItsField`, `EmployeeImportApiTests.NumericCellsKeepTheirDisplayedDigits`) **no se editan**, salvo un `using`, y deben quedar en verde.

### Bloque 1: festivos (C1)

1. **Prueba primero:** `HolidayCalendarTests`.
   - `BetweenTakesTheColombianHolidaysOfARangeThatCrossesNewYear`: con 2026-12-01 a 2027-01-31 contiene 2026-12-08, 2026-12-25, 2027-01-01 y 2027-01-11, y no contiene 2027-01-06.
   - `BetweenAnInvertedRangeIsEmpty`: 2026-12-31 a 2026-01-01 da vacío.
   - `IsColombiaComparesWithoutCaseOrSpaces`: teoría que da `true` para `"CO"` y `" co "`, y `false` para `"ES"`, `""`, `"  "` y `null`.

   RED: no compila (`HolidayCalendar` no existe). **Cambio:** `git mv` de `ColombianHolidays.cs` a `BuildingBlocks.Domain/Calendar/` con el namespace nuevo; crear `HolidayCalendar`; `git mv` de `ColombianHolidaysTests.cs` a `Bootstrapper.UnitTests/Calendar/`; actualizar los `using` de los consumidores de §2. GREEN: `Bootstrapper.UnitTests` filtrado por `HolidayCalendarTests` y `ColombianHolidaysTests`, más `dotnet build` de `src/Api`.
2. **Prueba primero:** ninguna nueva. El paso cambia cómo se calcula y no qué: lo amarran `PayrollHolidayCalendarTests.ColombianHolidaysAcrossTheYear`, `SchedulingHolidayCalendarTests` (país, mayúsculas, cruce de año) y `SupportBusinessCalendarTests.TheCalendarIsMondayToFridayLessColombianHolidaysOnEveryDayOfAYear`, en verde antes y después. **Cambio:** `PayrollHolidayCalendar.Between`, `SchedulingHolidays.Between` y `SupportBusinessCalendar.From` delegan en `HolidayCalendar`, y se corrigen los comentarios y `soporte-tickets.md`. Verde: `Bootstrapper.UnitTests` filtrado por esas tres clases y por `HrBusinessCalendarSourceTests`, más `Modules.Messaging.UnitTests` completo (son unitarias).

### Bloque 2: celdas de Excel (C2, C4)

3. **Prueba primero:** `ExcelCellTests`.
   - `ADigitsOnlyFormatKeepsTheLeadingZeros`: `12345` con formato `0000000` da `"0012345"`.
   - `ASixteenDigitNumberWithFormatZeroIsNotRounded`: `1234567890123456` con formato `0` da `"1234567890123456"`.
   - `ADateReadsAsIsoDate`: 2026-03-10 da `"2026-03-10"`.
   - `AnyOtherNumberReadsInvariant`: `1234.5` con formato `#,##0.00` da `"1234.5"`.
   - `TextIsTrimmed`: `"  abc "` da `"abc"`.
   - `ABlankCellIsNull`: vacía y con sólo espacios dan `null`.

   Las celdas se arman con un `XLWorkbook` en memoria. RED: no compila (`ExcelCell` no existe). **Cambio:** `PackageReference` en `BuildingBlocks.Infrastructure.csproj`, `dotnet restore --force-evaluate` y crear `ExcelCell`. GREEN: `Bootstrapper.UnitTests` filtrado por `ExcelCellTests`. Los lock files van en este commit.
4. **Prueba primero:** `ClosedXmlServiceContractsImporterTests.ADocumentNumberWithLeadingZerosKeepsThem`. Libro con los trece encabezados de `ServiceContractsImportColumns.Ordered` y una fila con «Número de documento» = `12345`, formato `0000000`, y el resto de las celdas con texto. Afirma que `ReadAsync` devuelve una fila con `IdentificationNumber == "0012345"`. RED: falla por aserción (`"12345"`); evidencia literal de la salida. **Cambio:** `ClosedXmlServiceContractsImporter` usa `ExcelCell.ReadText` y borra su `Cell`. GREEN: `Modules.ServiceContracts.IntegrationTests` filtrado por `ClosedXmlServiceContractsImporterTests`.
5. **Prueba primero:** ninguna nueva. Lo amarran `EmployeeImportApiTests.NumericCellsKeepTheirDisplayedDigits` (documento `00001234` y cuenta de 16 dígitos, líneas 416-444), `MedicalExamImportApiTests` y `ClosedXmlInputsImporterTests`. **Cambio:** Hr (dos importadores) y Payroll usan `ExcelCell.ReadText` y borran `Cell`, `PaddedDigits` y `DigitsOnlyFormat`. GREEN: build de `src/Api`; `Modules.Payroll.IntegrationTests` filtrado por `ClosedXmlInputsImporterTests`; `Modules.Hr.IntegrationTests` filtrado por `NumericCellsKeepTheirDisplayedDigits` y por `MedicalExamImportApiTests`, uno a la vez.

### Bloque 3: zona IANA (C3)

6. **Prueba primero:** `IanaTimeZoneTests`.
   - `AnIanaIdIsNormalizedToTheSystemId`: `" America/Bogota "` da `true` e `id == "America/Bogota"`.
   - `AWindowsIdIsRejected`: `"SA Pacific Standard Time"` da `false`.
   - `AnUnknownIdIsRejected`: `"Marte/Olimpo"` da `false`.
   - `BlankIsRejected`: `null`, `""` y `"  "` dan `false`.
   - `CorruptTimeZoneDataIsRejected`: la sobrecarga `internal` con un `findSystemTimeZone` que lanza `InvalidTimeZoneException` da `false` y no lanza.

   RED: no compila (`IanaTimeZone` no existe). **Cambio:** `InternalsVisibleTo` en `BuildingBlocks.Domain.csproj` y crear `IanaTimeZone`. GREEN: `Bootstrapper.UnitTests` filtrado por `IanaTimeZoneTests`.
7. **Prueba primero:** ninguna nueva para el comportamiento que se conserva. Lo amarran `TenantTests` (`CreateWithANonIanaTimeZoneThrowsDomainException`, `UpdateSettingsWithAWindowsTimeZoneIdThrowsDomainException`, la teoría de la línea 419), `ShiftScheduleCalculatorTests.TimeZonesAreNormalizedAndOnlyIanaPasses`, `ReplaceWarehouseShiftsValidatorTests.AnUnknownTimeZoneNamesItsField`, `ListOrdersHandlerTests.ListRejectsATimeZoneThatIsNotIana` y `ListWithoutADateRangeIgnoresAnUnknownTimeZone`. La captura nueva de Quotations la cubre `CorruptTimeZoneDataIsRejected` del paso 6, porque `EnsureValidTimeZone` queda como un `if` sobre `IanaTimeZone.TryNormalize`. **Cambio:** `Tenant.ValidateTimeZone`, `ShiftTimeZones.TryNormalize` y `OrderListing.EnsureValidTimeZone` usan `IanaTimeZone`; se corrigen el comentario de `ShiftTimeZones` y `wms.md:343`. GREEN: `Modules.Tenancy.UnitTests`, `Modules.Wms.UnitTests` y `Modules.Quotations.UnitTests` filtrados por esas clases; build de `src/Api`.

Al cerrar los tres bloques: `Modules.Messaging.UnitTests` y `Bootstrapper.UnitTests` completos (son unitarias). El gate (`.\scripts\test-feature.ps1`) lo corre la sesión que cierra la rama.

Cobertura: C1 → pasos 1 y 2; C2 → pasos 3, 4 y 5; C3 → pasos 6 y 7; C4 → paso 4.

## 7. Atajos prohibidos

Los de `atajos.md`, y en concreto para este cambio:

- Copiar `PaddedDigits` en `ClosedXmlServiceContractsImporter` en vez de usar `ExcelCell`.
- Agregar `catch (InvalidTimeZoneException)` en `OrderListing` en vez de usar `IanaTimeZone`.
- Dejar en `Modules.Messaging.Domain` un `ColombianHolidays` que reenvíe al nuevo, o un `global using`, para no tocar a los consumidores.
- Referenciar `Modules.Messaging.Domain` desde un módulo nuevo, o `ClosedXML` desde `BuildingBlocks.Domain`.
- Editar las pruebas que amarran el comportamiento (sección 6) para que pasen; sólo se les cambia el `using`.
- Cambiar el `PackageReference` sin commitear en el mismo commit los `packages.lock.json` regenerados.
- Una prueba de `ExcelCell` o de `HolidayCalendar` cuyo valor esperado se calcule con el mismo código (`ColombianHolidays.For` como esperado en `HolidayCalendarTests`): las fechas van literales.
- Simular algo que no sea el borde del sistema: la única simulación permitida es la de `FindSystemTimeZoneById` en `CorruptTimeZoneDataIsRejected`.
- Editar `.cs` con `Set-Content`, `Out-File` o `Get-Content`.
- Llevar a `ExcelCell` los importadores que quedaron fuera de alcance (parámetros legales, clientes, Wms).

## 8. Lo que queda al criterio del implementador

- El texto de los comentarios `<summary>` nuevos y corregidos (en español, tuteando, como los vecinos).
- Si una clase importadora conserva `partial`: se quita cuando ya no le queda ningún `GeneratedRegex`, y se deja si le queda otro.
- El orden de los `using` y si `HolidayCalendar.Between` arma el conjunto con un bucle o con LINQ, mientras el resultado sea un `IReadOnlySet<DateOnly>`.
- Los datos de relleno de las doce celdas restantes en `ADocumentNumberWithLeadingZerosKeepsThem`.
- El helper privado para armar celdas en `ExcelCellTests`.
