# `If-Match` en BuildingBlocks: una lectura común y un trinquete

Tarjeta 585 — `[backend] Deuda: If-Match en BuildingBlocks, todas las copias por módulo`. Rama `chore/if-match-buildingblocks-585`,
parte de `develop` `8a001052f`. Viene del spec `docs/superpowers/specs/2026-12-19-projects-story-debt-cleanup-design.md` § 2 f.
Repo: `qep-backend` (nada en `qep-frontend`: no cambia ningún contrato HTTP).

Risk: medio. Toca 24 módulos (Wms queda igual), `src/Api` y `BuildingBlocks.Application`, todos con un cambio mecánico de la misma forma. Lo
mitigan una prueba unitaria por semántica, el trinquete de arquitectura y la integración filtrada de cada módulo.

## 1. Qué y por qué

Pedido de la tarjeta, literal:

> 585 - [backend] Deuda: If-Match en BuildingBlocks, todas las copias por módulo. Necesidad: https://trello.com/c/Xz3nDjlk. Prototipo: no aplica (sin UI).
> Hay 30 lecturas del `If-Match` copiadas en 25 módulos y `src/Api` (inventario en el spec) con cinco semánticas: versión `> 0`, versión `>= 0`, las dos por parámetro (Payroll, Ai), ETag opaco (Tenancy) y lista (Wms). Extraer a `BuildingBlocks.Application` una lectura común sin `HttpContext` (recibe el texto del header, para que Hr, Payroll y Scheduling la usen en Application) que normalice `W/` y comillas, con la regla del cero explícita por llamada y el mensaje del 428 de cada módulo; migrar todas las copias idénticas en semántica y dejar un trinquete en `tests/ArchitectureTests/` que liste las que queden y por qué.
> Criterios de aceptación:
> - Ningún módulo cambia qué `If-Match` acepta ni su 428 (mismo código y mensaje); lo fija una prueba unitaria de la lectura común por cada semántica.
> - `ProjectsIfMatch`, `PurchasesIfMatch` y las demás copias de la misma semántica desaparecen.
> - El trinquete de arquitectura falla si aparece una copia nueva.
> Avisos esperados del gate: «Requiere autorización del owner» por la prueba de arquitectura nueva; cambio transversal por BuildingBlocks. Decisiones pendientes del owner: ninguna.

Criterios de aceptación:

- **CA-1** Ningún módulo cambia qué `If-Match` acepta ni su 428 (mismo código y mensaje); lo fija una prueba unitaria de la lectura
  común por cada semántica.
- **CA-2** `ProjectsIfMatch`, `PurchasesIfMatch` y las demás copias de la misma semántica desaparecen.
- **CA-3** El trinquete de arquitectura falla si aparece una copia nueva.

Prototipo: no aplica (sin UI)
Necesidad: https://trello.com/c/Xz3nDjlk
Evidencia: ninguna (no cambia contrato ni UI)

## 2. Diseño

### 2.1 Inventario real (verificado en `8a001052f`)

Búsqueda: `grep -rn 'StartsWith("W/"' src` da **30 archivos**, uno por sitio: 25 módulos más `src/Api`. También se revisaron
`grep -rn "Trim('\"')" src` (los mismos 29 de `If-Match` más `R2ObjectStorage.cs`, que no lee `If-Match`) y los tipos con `IfMatch`
en el nombre (11). Todas las copias normalizan igual: `IsNullOrWhiteSpace` → inválido; `Trim()`; quitan `W/` con
`OrdinalIgnoreCase` y vuelven a `Trim()`; `Trim('"')`; `long.TryParse`. El código del 428 es siempre
`precondition.if_match_required`.

| #  | Archivo                                                                     | Capa        | Semántica                                                                         | Mensaje del 428 (`A valid If-Match header containing the loaded … is required.`)                                   | Decisión                                         |
| -- | --------------------------------------------------------------------------- | ----------- | --------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------ | ------------------------------------------------ |
| 1  | `src/Api/RoleEndpoints.cs`                                                  | Api         | `> 0`                                                                             | `role version`                                                                                                     | migra                                            |
| 2  | `src/Modules/Ai/Modules.Ai.Api/AiEndpoints.cs`                              | Api         | por parámetro (`allowZero`): `RequireVersion` `> 0`, `RequireCopilotVersion` `>= 0` | `agent version` / `version` (sin sustantivo)                                                                     | migra                                            |
| 3  | `src/Modules/Automations/Modules.Automations.Api/AutomationsEndpoints.cs`  | Api         | `> 0`                                                                             | `chatbot version`                                                                                                  | migra                                            |
| 4  | `src/Modules/Catalog/Modules.Catalog.Api/CatalogIfMatch.cs`                 | Api         | `> 0`                                                                             | `{resource} version`: `category`, `product`, `price list`                                                          | migra; el archivo se borra                       |
| 5  | `src/Modules/Companies/Modules.Companies.Api/CompaniesIfMatch.cs`           | Api         | `> 0`                                                                             | `company version`                                                                                                  | migra; el archivo se borra                       |
| 6  | `src/Modules/Coordinadora/Modules.Coordinadora.Api/CoordinadoraEndpoints.cs`| Api         | `>= 0`                                                                            | `settings version`                                                                                                 | migra                                            |
| 7  | `src/Modules/Customers/Modules.Customers.Api/CustomerEndpoints.cs`          | Api         | `> 0`                                                                             | `customer version`                                                                                                 | migra                                            |
| 8  | `src/Modules/Hr/Modules.Hr.Application/HrIfMatch.cs`                        | Application | `> 0`                                                                             | `record version`                                                                                                   | migra; el archivo se borra                       |
| 9  | `src/Modules/Integrations/Modules.Integrations.Api/IntegrationsEndpoints.cs`| Api         | `> 0`                                                                             | `connection version`                                                                                               | migra                                            |
| 10 | `src/Modules/Invoicing/Modules.Invoicing.Api/InvoicingIfMatch.cs`           | Api         | `>= 0`                                                                            | `assignment version`                                                                                               | migra; el archivo se borra                       |
| 11 | `src/Modules/Loans/Modules.Loans.Api/LoansEndpoints.cs`                     | Api         | `> 0`                                                                             | `loan version`                                                                                                     | migra                                            |
| 12 | `src/Modules/Messaging/Modules.Messaging.Api/MessagingEndpoints.cs`         | Api         | `> 0`                                                                             | `conversation version`                                                                                             | migra                                            |
| 13 | `src/Modules/Payroll/Modules.Payroll.Application/PayrollIfMatch.cs`         | Application | por parámetro: `Require` `> 0`, `RequireAllowingZero` `>= 0`                      | `record version`                                                                                                   | migra; el archivo se borra                       |
| 14 | `src/Modules/Pos/Modules.Pos.Api/PosEndpoints.cs`                           | Api         | `> 0`                                                                             | `cash session version`                                                                                             | migra                                            |
| 15 | `src/Modules/Projects/Modules.Projects.Api/ProjectsIfMatch.cs`              | Api         | `> 0`                                                                             | `{resource} version`: `project`                                                                                    | migra; el archivo se borra                       |
| 16 | `src/Modules/Purchases/Modules.Purchases.Api/PurchasesIfMatch.cs`           | Api         | `> 0`                                                                             | `{resource} version`: `purchase order` (`PurchaseOrderEndpoints.Resource`)                                         | migra; el archivo se borra                       |
| 17 | `src/Modules/Quotations/Modules.Quotations.Api/CarrierEndpoints.cs`         | Api         | `> 0`                                                                             | `carrier version`                                                                                                  | migra                                            |
| 18 | `src/Modules/Quotations/Modules.Quotations.Api/OrderEndpoints.cs`           | Api         | `> 0`                                                                             | `order version` (dos llamadas)                                                                                     | migra                                            |
| 19 | `src/Modules/Quotations/Modules.Quotations.Api/OrdersExportLayoutEndpoints.cs` | Api      | `> 0`                                                                             | `layout version`                                                                                                   | migra                                            |
| 20 | `src/Modules/Quotations/Modules.Quotations.Api/QuotationsIfMatch.cs`        | Api         | `> 0`                                                                             | `{what} version`: `quotation`                                                                                      | migra; el archivo se borra                       |
| 21 | `src/Modules/Scheduling/Modules.Scheduling.Application/SchedulingSupport.cs` (`SchedulingIfMatch`) | Application | `> 0`, con `CultureInfo.InvariantCulture`                  | `record version`                                                                                                   | migra; la clase queda sólo con `EnsureVersion`, renombrada (§ 2.4) |
| 22 | `src/Modules/ServiceContracts/Modules.ServiceContracts.Api/ServiceContractsEndpoints.cs` | Api | `> 0`                                                                         | `service version`                                                                                                  | migra                                            |
| 23 | `src/Modules/Shopify/Modules.Shopify.Api/ShopifyEndpoints.cs` (`TryParseVersion` `internal`, también la usa `ShopifyOrderEditEndpoints.cs:91`) | Api | `> 0` | `store version` / `order version` (en `ShopifyOrderEditEndpoints`)                                           | migra                                            |
| 24 | `src/Modules/Siigo/Modules.Siigo.Api/SiigoEndpoints.cs`                     | Api         | `>= 0`                                                                            | `settings version`                                                                                                 | migra                                            |
| 25 | `src/Modules/Store/Modules.Store.Api/StoreEndpoints.cs`                     | Api         | `>= 0`                                                                            | `store version`                                                                                                    | migra                                            |
| 26 | `src/Modules/Support/Modules.Support.Api/SupportEndpoints.cs`               | Api         | por parámetro (`allowZero`): `> 0` en `ticket`, `ticket type`, `support settings`; `>= 0` en `public form`, `legal document` | `{resource} version`                                                    | migra                                            |
| 27 | `src/Modules/Tenancy/Modules.Tenancy.Api/IfMatchHeader.cs`                  | Api         | `> 0` (`RequireVersion`) y **ETag opaco** (`RequireETag`)                         | `version` (sin sustantivo) / `section etag`                                                                        | migra; el archivo se borra                       |
| 28 | `src/Modules/Tenancy/Modules.Tenancy.Api/MembershipEndpoints.cs`            | Api         | `> 0`                                                                             | `membership version` (dos llamadas)                                                                                | migra                                            |
| 29 | `src/Modules/Wholesale/Modules.Wholesale.Api/WholesaleIfMatch.cs`           | Api         | `> 0`                                                                             | `{resource} version`: `distributor` (`WholesaleEndpoints.DistributorResource`)                                     | migra; el archivo se borra                       |
| 30 | `src/Modules/Wms/Modules.Wms.Api/LocationEndpoints.cs:94`                   | Api         | **lista**, pero de `If-None-Match`                                                | no aplica: responde 304                                                                                            | **queda en el trinquete**                        |

Resumen: **migran 29** (22 de `> 0`, 4 de `>= 0`, 3 por parámetro; el ETag opaco vive en el mismo archivo que una de `> 0`) y
**quedan 2 entradas en el trinquete**: Wms (fila 30) y un falso positivo de la firma, `R2ObjectStorage.cs` (§ 2.5).

**Dos correcciones al inventario del spec previo** (gana el código):

- **Support no es `>= 0`, es por parámetro.** `SupportEndpoints.RequireVersion(httpContext, resource, bool allowZero = false)`: su
  `TryParseVersion` acepta `>= 0` y el `RequireVersion` rechaza el 0 salvo `allowZero: true` (`public form` y `legal document`,
  `SupportEndpoints.cs:532,558`). Hay entonces tres módulos por parámetro: Payroll, Ai y Support.
- **La «lista» de Wms no es un `If-Match`.** `LocationEndpoints.IfNoneMatchMatches` lee `If-None-Match` del `GET` de ubicaciones
  escaneables y responde 304: separa por comas, quita `W/` **distinguiendo mayúsculas** (`StringComparison.Ordinal`), no quita
  comillas y compara ordinal contra el ETag opaco con sus comillas. Es otro header con otra comparación: no migra. La concurrencia de
  Wms va por `version` en el cuerpo (`.claude/rules/wms.md`, `WmsVersions.Ensure`), no por `If-Match`.

**Cultura.** 28 copias parsean con `long.TryParse(texto, out v)` (cultura del proceso) y Scheduling con
`CultureInfo.InvariantCulture`. En un entero con `NumberStyles.Integer` la cultura sólo decide los símbolos de signo. No hay
`CultureInfo.DefaultThreadCurrentCulture` ni `RequestLocalization` en `src/` (grep), y la imagen `mcr.microsoft.com/dotnet/aspnet:10.0.13`
del `Dockerfile` no fija `LANG` (tampoco `k8s/`), así que en producción la cultura del proceso ya es la invariante; en `es-CO` y
`en-US` los signos son `+` y `-`, los mismos. La lectura común parsea con `NumberStyles.Integer` y `CultureInfo.InvariantCulture`:
ningún módulo cambia lo que acepta, y la lectura de un header HTTP deja de depender de la máquina. Las pruebas fijan `+7` → 7 y
`-1` → 428.

### 2.2 La lectura común (`BuildingBlocks.Application`)

`BuildingBlocks.Application` existe (`src/BuildingBlocks/BuildingBlocks.Application/BuildingBlocks.Application.csproj`, sólo
referencia `BuildingBlocks.Domain`) y no referencia ASP.NET Core. Ahí vive ya `PreconditionRequiredException`
(`ApplicationExceptions.cs:51`), que `ApiExceptionHandler` mapea a 428 (`src/Api/ApiExceptionHandler.cs:216`). Lo referencian los 25
módulos y `src/Api`: todas las copias ya lanzan esa excepción. Hr, Payroll y Scheduling Application lo referencian en su `.csproj`
(p. ej. `Modules.Hr.Application.csproj`), y sus `*LayerTests` sólo prohíben Infrastructure, Api, EF/Npgsql y otros módulos de
negocio: **no hace falta ninguna referencia nueva**.

Archivo nuevo `src/BuildingBlocks/BuildingBlocks.Application/IfMatchPrecondition.cs`, espacio de nombres `BuildingBlocks.Application`
(el de `PreconditionRequiredException`). API pública exacta:

```csharp
namespace BuildingBlocks.Application;

/// Si el 0 vale como versión cargada (el recurso que todavía no tiene fila). Cada llamada lo dice: no hay valor por defecto.
public enum IfMatchZero
{
    Rejected,
    Accepted,
}

public static class IfMatchPrecondition
{
    /// La versión del If-Match. Acepta "7", 7, W/"7" y w/"7", con espacios alrededor. Sin header, vacío, no entero, negativo,
    /// varios valores o el 0 con IfMatchZero.Rejected: PreconditionRequiredException("precondition.if_match_required", message).
    public static long RequireVersion(string? ifMatch, IfMatchZero zero, string message);

    /// El ETag opaco del If-Match, sin W/ ni comillas. Sin header o vacío tras normalizar: la misma excepción con message.
    /// Si el valor es el vigente lo decide quien llama (412).
    public static string RequireOpaque(string? ifMatch, string message);
}
```

Reglas de la implementación:

- **Recibe el texto del header (`string?`), nunca `HttpContext`, `StringValues` ni `IHeaderDictionary`.** En Api se llama con
  `httpContext.Request.Headers.IfMatch`, que se convierte solo a `string?` como hoy (varios valores llegan unidos por coma, `"7,8"`,
  y fallan el parseo: igual que hoy). En Hr, Payroll y Scheduling se llama con el `IfMatch` crudo del comando, en el mismo punto del
  handler que hoy: **después** de autorizar (403 antes que 428).
- **Normalización única, privada:** `IsNullOrWhiteSpace` → inválido; `Trim()`; si empieza con `W/` (`OrdinalIgnoreCase`) se quita y
  `Trim()`; `Trim('"')`. Idéntica a las 29 copias.
- **Versión:** `long.TryParse(normalizado, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)` y `v > 0`, o `v >= 0` con
  `IfMatchZero.Accepted`. El enum se recibe sin valor por defecto: la regla del cero queda escrita en cada llamada.
- **El 428:** lanza `new PreconditionRequiredException("precondition.if_match_required", message)`. El código es el único que usa el
  repo hoy (30 de 30) y es constante privada de la clase; **el mensaje lo pone siempre quien llama** y la lectura común no tiene uno
  por defecto. `message` vacío o en blanco es error de programación: `ArgumentException.ThrowIfNullOrWhiteSpace(message)`. El status
  sigue saliendo del mapeo central de `ApiExceptionHandler`: ningún endpoint arma el 428.
- **No hay `TryParse` público.** Ningún sitio lo necesita (los `if (!TryParseVersion(...)) throw …` de Role, Membership, Pos, Order,
  Carrier, OrdersExportLayout y ShopifyOrderEdit pasan a `RequireVersion` con su mismo mensaje) y exponerlo dejaría a un módulo
  armar su propio 428.

### 2.3 Cómo conserva cada módulo su mensaje

- El mensaje de cada sitio es **el texto literal de la columna «Mensaje del 428» de § 2.1**, carácter por carácter. Donde hoy se
  interpola (`{resource}`, `{what}`), el resultado debe ser el mismo texto que sale hoy con el argumento que se pasa hoy.
- Va en un `const string` del módulo, junto a las llamadas:
  - todas las llamadas en un archivo de endpoints → `private const string` en esa clase (p. ej. `ProjectsEndpoints`,
    `PurchaseOrderEndpoints`, `WholesaleEndpoints`, cada uno de `CategoryEndpoints`/`ProductEndpoints`/`PriceListEndpoints`);
  - Support y Catalog, con varios recursos en un archivo: un método privado de una línea que arma el mensaje del recurso y llama a la
    lectura común (Support conserva su `RequireVersion` privado; § 2.4);
  - **Hr:** `src/Modules/Hr/Modules.Hr.Application/HrPreconditions.cs`, `internal static class HrPreconditions` con
    `public const string IfMatchRequired` (no hay una clase de soporte general en Hr Application; `HrSettingsSupport` es de ajustes);
  - **Payroll:** `internal const string IfMatchRequired` en `PayrollSupport` (`PayrollSupport.cs`, que ya tiene `EnsureVersion`);
  - **Scheduling:** en la clase que queda de `SchedulingIfMatch` (§ 2.4).
- Un sitio puede llamar directo a `IfMatchPrecondition.RequireVersion(…)` o mediante un método **privado de una línea** en la misma
  clase (los `RequireVersion(HttpContext)` privados de Customers, Loans, Shopify, etc. pueden quedar así). Ese método no parsea, no
  normaliza y no decide nada más que el mensaje y la regla del cero.

### 2.4 Decisiones por módulo que no son sólo «cambiar la llamada»

- **Payroll:** `PayrollIfMatch.Require` → `IfMatchZero.Rejected`; `RequireAllowingZero` (`UpdateVacationBalance.cs:35`,
  `UpdatePayrollSettings.cs:35`) → `IfMatchZero.Accepted`. El archivo se borra.
- **Ai:** `RequireVersion` → `Rejected` con `agent version`; `RequireCopilotVersion` → `Accepted` con el mensaje sin sustantivo
  (`A valid If-Match header containing the loaded version is required.`). Se borra su `TryParseVersion` con `allowZero`.
- **Support:** el `RequireVersion(HttpContext, string resource, bool allowZero = false)` privado cambia el `bool` con valor por
  defecto por `IfMatchZero zero` **sin** valor por defecto, y cada una de sus llamadas lo pasa: `Accepted` en `public form` y
  `legal document`, `Rejected` en las demás. Así la regla del cero queda explícita en cada llamada, como pide la tarjeta.
- **Tenancy:** `IfMatchHeader.RequireVersion` (`TenantSettingsEndpoints` ×3, `OperatorEndpoints` ×2) → `Rejected` con
  `A valid If-Match header containing the loaded version is required.`; `IfMatchHeader.RequireETag` (`TenantSettingsEndpoints` ×6) →
  `RequireOpaque` con `section etag`. El archivo se borra. El handler sigue comparando ordinal (`TenantSettingsPreconditions`).
- **Shopify:** `ShopifyEndpoints.TryParseVersion` (`internal`) se borra; `ShopifyOrderEditEndpoints` llama a la lectura común con su
  mensaje `order version`.
- **Scheduling:** `SchedulingIfMatch` pierde `Require` y `TryParse` y se renombra `SchedulingPreconditions` (sigue en
  `SchedulingSupport.cs`), con `EnsureVersion` (412, sin cambios) y `public const string IfMatchRequired`. El renombre es para que el
  nombre no diga que lee el header y para que el trinquete (firma de tipos `*IfMatch*`) no lo cuente. Siete archivos llaman a
  `EnsureVersion`.
- **Quotations:** `QuotationsIfMatch.Require(…, "quotation")` (`ProjectQuotationEndpoints` ×10, `QuotationEndpoints` ×1) → constante
  en cada clase. `OrderEndpoints`, `CarrierEndpoints` y `OrdersExportLayoutEndpoints` pierden su `TryParseVersion` privado.

### 2.5 El trinquete (`tests/ArchitectureTests/`)

Archivo nuevo `tests/ArchitectureTests/ArchitectureTests/IfMatchConsolidationTests.cs`, calco de `InboxOutboxConsolidationTests`
(texto de `src/**/*.cs` fuera de `src/BuildingBlocks` y de `bin`/`obj`, raíz por `Backend.slnx`, rutas relativas con `/`, orden
ordinal). Una lectura propia es un archivo que contiene **cualquiera** de estas tres firmas:

1. el literal `"W/"` (quitar el prefijo débil);
2. el literal `Trim('"')` (quitar las comillas de un ETag);
3. un tipo con `IfMatch` en el nombre: regex `\b(class|record|struct)\s+\w*IfMatch\w*\b`.

La lista es un diccionario `ruta → motivo`; al cerrar la rama tiene exactamente dos entradas:

| Ruta                                                                         | Motivo (texto de la entrada)                                                                                                                                   |
| ---------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `src/Modules/Wms/Modules.Wms.Api/LocationEndpoints.cs`                       | `If-None-Match` del `GET` de ubicaciones escaneables (304), no `If-Match`: lista separada por comas, `W/` sensible a mayúsculas y comparación ordinal con el ETag opaco y sus comillas. |
| `src/Modules/Storage/Modules.Storage.Infrastructure/ObjectStorage/R2ObjectStorage.cs` | Quita las comillas del ETag que responde R2 (metadatos S3) para usarlo de checksum; no lee `If-Match`.                                                 |

Pruebas del archivo:

- `OnlyListedFilesReadAnEntityTagOnTheirOwn`: el conjunto de archivos con alguna firma es **igual** a las claves del diccionario.
  Falla con una copia nueva (CA-3) y con una entrada que ya no tiene copia (la lista sólo encoge).
- `EveryListedFileSaysWhyAndNoneIsPendingMigration`: ningún motivo vacío y ninguno empieza con `Pendiente` (se agrega en el bloque C,
  cuando ya no quedan pendientes).
- `TheCommonIfMatchReadingTakesTheHeaderTextWithoutAspNetCore`: en `BuildingBlocks.Application.dll` existe
  `BuildingBlocks.Application.IfMatchPrecondition`, el primer parámetro de cada método público es `string`, y el ensamblado no
  referencia ningún `Microsoft.AspNetCore.*`. Protege «sin `HttpContext`» para Hr, Payroll y Scheduling.

Durante la rama las 29 copias que faltan por migrar están en el diccionario con motivo `Pendiente de migrar (tarjeta 585)`, y cada
lote las saca. Es archivo transversal como `InboxOutboxConsolidationTests`, no un `<Modulo>LayerTests`.

### 2.6 Dónde van las pruebas de la lectura común

`tests/Bootstrapper/Bootstrapper.UnitTests/Preconditions/IfMatchPreconditionTests.cs`. BuildingBlocks no tiene proyecto de pruebas
propio y sus piezas se prueban ahí (`Messaging/InboxClaimsCurveTests.cs` lo dice en su `<summary>`; `Colors/HexColorTests.cs` prueba
`BuildingBlocks.Domain.Colors.HexColor`). El gate selecciona `Bootstrapper.UnitTests` cuando cambia `tests/Bootstrapper/` o
`src/Api/` (`scripts/TestSelection.psm1:119`), y esta rama cambia los dos.

### 2.7 Avisos esperados del gate (se registran en el cierre, no bloquean)

- `Requiere autorización del owner: cambió una prueba de arquitectura: tests/ArchitectureTests/ArchitectureTests/IfMatchConsolidationTests.cs`.
- `Cambio transversal: conviene la corrida completa antes de seguir` (por `src/BuildingBlocks/` y `src/Api/`).
- `<Módulo>: cambió producción y no corre ninguna prueba de integración`, uno por cada módulo tocado: la rama no cambia pruebas de
  integración, así que el gate no las selecciona. Lo cubre la integración filtrada que corre el implementador por bloque (§ 6).

### 2.8 Alternativas descartadas

- **Camino corto: dejar las copias.** La deuda sigue creciendo: Projects copió `PurchasesIfMatch` hace días y cada módulo nuevo suma
  otra. La tarjeta pide eliminarlas.
- **Camino corto: helper común sin trinquete.** Nada impide la copia 31; el precedente `InboxOutboxConsolidationTests` existe porque
  sin trinquete las copias reaparecen.
- **Recibir `HttpContext` o `StringValues`.** `BuildingBlocks.Application` no referencia ASP.NET Core, y Hr, Payroll y Scheduling
  leen en Application después de autorizar; obligaría a referenciar ASP.NET Core desde Application o a mover su lectura antes del 403.
- **Ponerla en `BuildingBlocks.Infrastructure`, `Bootstrapper` o `src/Api`.** Application de los módulos no puede referenciarlos
  (`*LayerTests`), y `src/Api` no lo referencia ningún módulo.
- **`bool allowZero = false`.** El valor por defecto esconde la regla del cero en cada llamada; la tarjeta la pide explícita.
- **Un mensaje por defecto o uno genérico.** Cambia el 428 de los 30 sitios (CA-1).
- **Unificar la regla del cero** (todos `> 0` o todos `>= 0`). Cambia lo que aceptan Invoicing, Coordinadora, Siigo, Store, Payroll,
  Ai y Support, o lo que rechazan los demás.
- **Una variante «lista» para Wms.** Es `If-None-Match` con 304 y otra comparación: ensanchar la API común para un uso que no es
  `If-Match` y cambiaría la comparación de Wms.
- **Dejar `ProjectsIfMatch` y compañía como envoltorios que delegan.** La tarjeta pide que desaparezcan, y un archivo `*IfMatch` por
  módulo sigue invitando a copiar.
- **Un proyecto `tests/BuildingBlocks/BuildingBlocks.UnitTests`.** El gate no lo seleccionaría sin tocar `scripts/TestSelection.psm1`,
  y el repo ya prueba BuildingBlocks en `Bootstrapper.UnitTests`.
- **Parsear con la cultura del proceso.** Deja dos semánticas (Scheduling invariante) y la lectura de un header HTTP dependiendo de
  la máquina.

## 3. Código a imitar

- Lectura común, clase estática pura en BuildingBlocks que varios módulos llaman: `src/BuildingBlocks/BuildingBlocks.Domain/Colors/HexColor.cs`.
  La excepción que lanza y su comentario: `src/BuildingBlocks/BuildingBlocks.Application/ApplicationExceptions.cs`.
- La normalización y el parseo de hoy (lo que se mueve, sin cambiarlo): `src/Modules/Tenancy/Modules.Tenancy.Api/IfMatchHeader.cs`
  (`Normalize` separado de `TryParseVersion`, más `RequireETag`); el parseo con cultura invariante:
  `src/Modules/Scheduling/Modules.Scheduling.Application/SchedulingSupport.cs`.
- Pruebas unitarias de una pieza de BuildingBlocks en `Bootstrapper.UnitTests`: `tests/Bootstrapper/Bootstrapper.UnitTests/Colors/HexColorTests.cs`
  (teorías con `InlineData`, nombres que dicen qué pasa) y `tests/Bootstrapper/Bootstrapper.UnitTests/Messaging/InboxClaimsCurveTests.cs`
  (el `<summary>` que dice por qué la prueba vive ahí, valores esperados literales).
- Trinquete: `tests/ArchitectureTests/ArchitectureTests/InboxOutboxConsolidationTests.cs` (lista que sólo encoge, escaneo de texto
  fuera de BuildingBlocks, `RepositoryRoot()` por `Backend.slnx`, `IsBuildOutput`, `Assembly.LoadFrom` sobre el binario).
- Sitio de Application que lee el crudo después de autorizar: `src/Modules/Hr/Modules.Hr.Application/UpdateEmployee.cs:36`.
- Constante de módulo junto a sus llamadas: `PurchaseOrderEndpoints.Resource` (`src/Modules/Purchases/Modules.Purchases.Api/PurchaseOrderEndpoints.cs:12`).
- Párrafo de README de una pieza movida a BuildingBlocks: README § «Outbox e Inbox (ADR 0009)», el párrafo «El reclamo por
  consumidor vive en `BuildingBlocks.Infrastructure.Messaging`».

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: **TDD obligatorio** (RED y GREEN con evidencia literal); **no inventar** (códigos, mensajes y rutas
  salen del código: § 2.1); **la autoridad es el código** (por eso § 2.1 corrige Support y Wms); **commits** convencionales con las
  líneas `Session:` y `Co-Authored-By:` que pasa el encargo; **comprobar la rama** antes de cada commit; **prohibido mergear a
  `main`**; **specs no piden aprobación**: el aviso «Requiere autorización del owner» y el cambio transversal se registran en el
  cierre; `docs/estado.md` **no** se toca en la rama.
- `CLAUDE.md` § Convenciones del backend: **ningún status HTTP se arma a mano**; el mapeo es central en `src/Api/ApiExceptionHandler.cs`.
  **Aislamiento de tenant, doble capa**: en Hr, Payroll y Scheduling el 403 sale antes que el 428; la llamada no cambia de lugar.
  `tests/ArchitectureTests/` va **un archivo por módulo** para las capas; el trinquete es transversal, como `InboxOutboxConsolidationTests`.
- `CLAUDE.md` § Cómo se escriben los mensajes: comentarios y `<summary>` en español, tuteando; **no se traduce lo que es contrato**:
  el código `precondition.if_match_required` y los mensajes del 428 quedan en inglés, tal cual.
- `CLAUDE.md` § Gotchas generales: **editar los `.cs` con la herramienta de edición**, nunca con `Get-Content`/`Set-Content` ni un
  `sed` masivo (mojibake); revisar `git diff --cached` antes de cada commit. **`dotnet build … | tail` miente el exit code**: correr
  sin pipe. **`dotnet format --verify-no-changes` no sirve como gate.** **`Api.exe`/`Api.dll` corriendo bloquea el build.**
  **Subagente en worktree**: rutas absolutas del worktree y `git status --short` también en el checkout principal tras cada tarea.
- `CLAUDE.md` § Verificación y § Ejecución de planes por bloques: el implementador corre build, unitarias e integración **filtrada**,
  nunca el gate ni la suite completa; una revisión por bloque; dos corridas de integración a la vez no. Motor: en el Mac, Docker
  Desktop; en Windows, `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica nueva se prueba con unitarias; un host con Postgres sólo para lo que toca la
  base o el HTTP. Por eso la semántica se fija en `IfMatchPreconditionTests` y no se agregan pruebas de integración.
- `.claude/rules/wms.md`: la concurrencia de Wms va por `version` en el cuerpo, no por `If-Match` (motivo de la entrada de Wms).
- `.claude/rules/siigo.md` («El `If-Match` del `PUT /siigo/connections/{id}/company` se compara otra vez en el espejo»): esta rama
  sólo cambia cómo se lee el header en `SiigoEndpoints`; la versión que viaja al espejo no se toca.
- `.claude/rules/tenancy-y-servicios.md`: se carga al tocar Tenancy y ServiceContracts; nada de lo que trae cambia con esta rama.
- Plugin `qcode-dev-ai`, `docs/atajos.md`: camino largo; «duplicar código en vez de extraer el helper» y «copiar y pegar con cambios
  menores en vez de parametrizar» son atajos; las pruebas no son tautológicas (valores esperados literales).

## 5. Archivos

Crear:

- `src/BuildingBlocks/BuildingBlocks.Application/IfMatchPrecondition.cs` — `IfMatchZero` y `IfMatchPrecondition` (`RequireVersion`,
  `RequireOpaque`): la única lectura de `If-Match` del repo.
- `tests/Bootstrapper/Bootstrapper.UnitTests/Preconditions/IfMatchPreconditionTests.cs` — una prueba por semántica (CA-1).
- `tests/ArchitectureTests/ArchitectureTests/IfMatchConsolidationTests.cs` — trinquete y guardián «sin ASP.NET Core» (CA-3).
- `src/Modules/Hr/Modules.Hr.Application/HrPreconditions.cs` — `HrPreconditions.IfMatchRequired`, el mensaje del 428 de Hr.

Borrar (CA-2):

- `src/Modules/Projects/Modules.Projects.Api/ProjectsIfMatch.cs`
- `src/Modules/Purchases/Modules.Purchases.Api/PurchasesIfMatch.cs`
- `src/Modules/Wholesale/Modules.Wholesale.Api/WholesaleIfMatch.cs`
- `src/Modules/Catalog/Modules.Catalog.Api/CatalogIfMatch.cs`
- `src/Modules/Companies/Modules.Companies.Api/CompaniesIfMatch.cs`
- `src/Modules/Quotations/Modules.Quotations.Api/QuotationsIfMatch.cs`
- `src/Modules/Invoicing/Modules.Invoicing.Api/InvoicingIfMatch.cs`
- `src/Modules/Tenancy/Modules.Tenancy.Api/IfMatchHeader.cs`
- `src/Modules/Hr/Modules.Hr.Application/HrIfMatch.cs`
- `src/Modules/Payroll/Modules.Payroll.Application/PayrollIfMatch.cs`

Modificar (sólo la lectura del header y su mensaje; nada más de cada archivo):

- `src/Api/RoleEndpoints.cs` — sin `TryParseVersion`; `role version`, `Rejected`.
- `src/Modules/Projects/Modules.Projects.Api/ProjectsEndpoints.cs` — 9 llamadas; `project version`, `Rejected`.
- `src/Modules/Purchases/Modules.Purchases.Api/PurchaseOrderEndpoints.cs` — 4 llamadas; `purchase order version`, `Rejected`.
- `src/Modules/Wholesale/Modules.Wholesale.Api/WholesaleEndpoints.cs` — 4 llamadas; `distributor version`, `Rejected`.
- `src/Modules/Catalog/Modules.Catalog.Api/CategoryEndpoints.cs` — 2 llamadas; `category version`, `Rejected`.
- `src/Modules/Catalog/Modules.Catalog.Api/ProductEndpoints.cs` — 1 llamada; `product version`, `Rejected`.
- `src/Modules/Catalog/Modules.Catalog.Api/PriceListEndpoints.cs` — 3 llamadas; `price list version`, `Rejected`.
- `src/Modules/Companies/Modules.Companies.Api/CompanyEndpoints.cs` — 1 llamada; `company version`, `Rejected`.
- `src/Modules/Quotations/Modules.Quotations.Api/ProjectQuotationEndpoints.cs` — 10 llamadas; `quotation version`, `Rejected`.
- `src/Modules/Quotations/Modules.Quotations.Api/QuotationEndpoints.cs` — 1 llamada; `quotation version`, `Rejected`.
- `src/Modules/Quotations/Modules.Quotations.Api/OrderEndpoints.cs` — sin `TryParseVersion`; 2 llamadas; `order version`, `Rejected`.
- `src/Modules/Quotations/Modules.Quotations.Api/CarrierEndpoints.cs` — sin `TryParseVersion`; `carrier version`, `Rejected`.
- `src/Modules/Quotations/Modules.Quotations.Api/OrdersExportLayoutEndpoints.cs` — sin `TryParseVersion`; `layout version`, `Rejected`.
- `src/Modules/Tenancy/Modules.Tenancy.Api/TenantSettingsEndpoints.cs` — 3 versiones (`version`, `Rejected`) y 6 ETag opacos (`section etag`).
- `src/Modules/Tenancy/Modules.Tenancy.Api/OperatorEndpoints.cs` — 2 llamadas; `version` (sin sustantivo), `Rejected`.
- `src/Modules/Tenancy/Modules.Tenancy.Api/MembershipEndpoints.cs` — sin `TryParseVersion`; 2 llamadas; `membership version`, `Rejected`.
- `src/Modules/Invoicing/Modules.Invoicing.Api/InvoicingEndpoints.cs` — 1 llamada; `assignment version`, `Accepted`.
- `src/Modules/Customers/Modules.Customers.Api/CustomerEndpoints.cs` — sin `TryParseVersion`; `customer version`, `Rejected`.
- `src/Modules/Loans/Modules.Loans.Api/LoansEndpoints.cs` — sin `TryParseVersion`; `loan version`, `Rejected`.
- `src/Modules/ServiceContracts/Modules.ServiceContracts.Api/ServiceContractsEndpoints.cs` — sin `TryParseVersion`; `service version`, `Rejected`.
- `src/Modules/Integrations/Modules.Integrations.Api/IntegrationsEndpoints.cs` — sin `TryParseVersion`; `connection version`, `Rejected`.
- `src/Modules/Messaging/Modules.Messaging.Api/MessagingEndpoints.cs` — sin `TryParseVersion`; `conversation version`, `Rejected`.
- `src/Modules/Automations/Modules.Automations.Api/AutomationsEndpoints.cs` — sin `TryParseVersion`; `chatbot version`, `Rejected`.
- `src/Modules/Shopify/Modules.Shopify.Api/ShopifyEndpoints.cs` — sin `TryParseVersion`; `store version`, `Rejected`.
- `src/Modules/Shopify/Modules.Shopify.Api/ShopifyOrderEditEndpoints.cs` — llama a la lectura común; `order version`, `Rejected`.
- `src/Modules/Pos/Modules.Pos.Api/PosEndpoints.cs` — sin `TryParseVersion`; `cash session version`, `Rejected`.
- `src/Modules/Coordinadora/Modules.Coordinadora.Api/CoordinadoraEndpoints.cs` — sin `TryParseVersion`; `settings version`, `Accepted`.
- `src/Modules/Siigo/Modules.Siigo.Api/SiigoEndpoints.cs` — sin `TryParseVersion`; `settings version`, `Accepted`.
- `src/Modules/Store/Modules.Store.Api/StoreEndpoints.cs` — sin `TryParseVersion`; `store version`, `Accepted`.
- `src/Modules/Support/Modules.Support.Api/SupportEndpoints.cs` — sin `TryParseVersion`; `RequireVersion(httpContext, resource, IfMatchZero zero)` y sus 18 llamadas.
- `src/Modules/Ai/Modules.Ai.Api/AiEndpoints.cs` — sin `TryParseVersion`; `agent version` `Rejected` y copiloto `version` `Accepted`.
- `src/Modules/Hr/Modules.Hr.Application/` — `UpdateEmployee.cs`, `UpdateEmployeePayment.cs`, `RemoveAssignment.cs`,
  `RewriteAssignment.cs`, `RewriteSalary.cs`, `SaveSite.cs`, `SaveWorkplace.cs`, `SaveNamedSetting.cs`,
  `MedicalExams/UpdateMedicalExam.cs`, `MedicalExams/DeleteMedicalExam.cs`, `MedicalExams/SetPositionExamFrequency.cs`,
  `BirthdayNotices/SaveBirthdayNotices.cs` — `HrIfMatch.Require(x)` → lectura común con `HrPreconditions.IfMatchRequired`, `Rejected`.
- `src/Modules/Payroll/Modules.Payroll.Application/PayrollSupport.cs` — `IfMatchRequired` (`record version`).
- `src/Modules/Payroll/Modules.Payroll.Application/` — `LiquidatePeriod.cs`, `CancelLeaveRequest.cs`, `UpdatePayrollSettings.cs`,
  `SaveVacation.cs`, `DeleteVacation.cs`, `UpdateVacationBalance.cs`, `DeleteAbsence.cs`, `SaveRecurringConcept.cs`,
  `SaveConcept.cs`, `PeriodTransitions.cs` (×3), `SaveAbsence.cs`, `ReviewLeaveRequest.cs` (×3), `UpdateEmployeeInputs.cs`,
  `Import/InputsImportHandlers.cs` — `Require` → `Rejected`, `RequireAllowingZero` → `Accepted` (18 llamadas: 16 `Rejected` y 2 `Accepted`).
- `src/Modules/Scheduling/Modules.Scheduling.Application/SchedulingSupport.cs` — `SchedulingIfMatch` → `SchedulingPreconditions`
  (`EnsureVersion` y `IfMatchRequired`), sin `Require` ni `TryParse`.
- `src/Modules/Scheduling/Modules.Scheduling.Application/` — `Blocks.cs`, `Locations.cs`, `Services.cs`, `Settings.cs`,
  `AppointmentTransitions.cs`, `Resources.cs`, `AppointmentCancellation.cs` — lectura común (`Rejected`) y `SchedulingPreconditions.EnsureVersion`.
- `README.md` — § «Concurrencia optimista»: un párrafo sobre `IfMatchPrecondition`, la regla del cero por llamada, el mensaje del
  módulo y el trinquete.

No se tocan: `src/Modules/Wms/Modules.Wms.Api/LocationEndpoints.cs`, `src/Modules/Storage/Modules.Storage.Infrastructure/ObjectStorage/R2ObjectStorage.cs`,
`src/Api/ApiExceptionHandler.cs`, ninguna prueba de integración, `docs/estado.md`.

## 6. Pasos

Tres bloques, un implementador por bloque, un commit por tarea. **Cada migración es TDD sobre el trinquete:** primero se sacan del
diccionario las entradas del lote (RED: `OnlyListedFilesReadAnEntityTagOnTheirOwn` falla nombrando exactamente esos archivos) y
después se migra (GREEN). La semántica ya la fijan las unitarias de A1, y la integración filtrada confirma que el 428 y el 412 de cada
módulo siguen igual.

Comandos, desde la raíz del worktree (cada llamada de shell empieza con `cd`/`Set-Location` a
`/Users/andresjaramillo/datos/repositories/qep/qep-backend-worktrees/if-match-buildingblocks-585`; sin pipe al final del build):

- Build: `dotnet build /Users/andresjaramillo/datos/repositories/qep/qep-backend-worktrees/if-match-buildingblocks-585/src/Api/Api.csproj`
- Lectura común: `dotnet test tests/Bootstrapper/Bootstrapper.UnitTests --filter "FullyQualifiedName~IfMatchPreconditionTests"`
- Trinquete: `dotnet test tests/ArchitectureTests/ArchitectureTests --filter "FullyQualifiedName~IfMatchConsolidationTests"`
- Capas del módulo: `dotnet test tests/ArchitectureTests/ArchitectureTests --filter "FullyQualifiedName~<Modulo>LayerTests"`
- Unitarias del módulo (los 24 módulos tocados tienen proyecto): `dotnet test tests/Modules/<Modulo>/Modules.<Modulo>.UnitTests`
- Integración filtrada del módulo, una a la vez:
  `dotnet test tests/Modules/<Modulo>/Modules.<Modulo>.IntegrationTests --filter "FullyQualifiedName~IfMatch|FullyQualifiedName~Precondition|FullyQualifiedName~428"`
  (Tenancy agrega `|FullyQualifiedName~RoleApiTests` para `src/Api/RoleEndpoints.cs`). Si el filtro de un módulo no selecciona
  ninguna prueba, se anota en el reporte del bloque; no se escribe una de integración nueva.

### Bloque A — la lectura común, el trinquete y los módulos con archivo propio

**A1. Lectura común (CA-1).**
RED: crear `IfMatchPreconditionTests` y la prueba `TheCommonIfMatchReadingTakesTheHeaderTextWithoutAspNetCore` del trinquete; no
compilan / falla «tipo no encontrado». Las pruebas, con valores esperados literales:
- `AVersionIsReadFromEveryFormTheSpaSends` (teoría, las dos reglas del cero): `"7"`, `"\"7\""`, `"W/\"7\""`, `"w/\"7\""`,
  `"  W/ \"7\"  "`, `"+7"`, `"\"\"7\"\""` → `7`.
- `ZeroIsRequiredPreconditionWhenTheRuleRejectsIt` (`> 0`): `"0"`, `"\"0\""`, `"W/\"0\""` con `Rejected` → `PreconditionRequiredException`
  con `Code == "precondition.if_match_required"` y `Message` igual al texto pasado.
- `ZeroIsAVersionWhenTheRuleAcceptsIt` (`>= 0`): `"0"`, `"\"0\""`, `"W/\"0\""` con `Accepted` → `0`.
- `AnInvalidHeaderIs428WithTheCallersMessage` (teoría, las dos reglas): `null`, `""`, `"   "`, `"\"\""`, `"W/"`, `"W/\"\""`, `"abc"`,
  `"-1"`, `"1.5"`, `"7,8"`, `"99999999999999999999"` → la excepción con el código literal y el mensaje del que llama, sin tocarlo
  (se prueba con `A valid If-Match header containing the loaded project version is required.` y con el de `section etag`).
- `AnOpaqueETagLosesOnlyItsWeakPrefixAndQuotes` (ETag opaco): `"\"abc\""`, `"W/\"abc\""`, `"abc"` → `"abc"`; `"\"7\""` → `"7"`.
- `AnEmptyOpaqueETagIs428WithTheCallersMessage`: `null`, `""`, `" "`, `"\"\""`, `"W/\"\""` → la excepción con código y mensaje.
- `AMissingMessageIsAProgrammingError`: `message` `""` o en blanco → `ArgumentException`, en las dos funciones.
GREEN: crear `IfMatchPrecondition.cs` según § 2.2.

**A2. Trinquete (CA-3).**
RED: `OnlyListedFilesReadAnEntityTagOnTheirOwn` con el diccionario **final** (Wms y R2, § 2.5): falla y lista las 29 copias (evidencia
literal). GREEN: agregar las 29 con motivo `Pendiente de migrar (tarjeta 585)`. Antes de seguir, demostrar CA-3 una vez: un archivo
temporal en `src/` con `Trim('"')` hace fallar la prueba; se borra y no se commitea.

**A3. Projects, Purchases y Wholesale** (copia literal entre sí, `{resource}`).
RED: sacar sus tres entradas. GREEN: migrar `ProjectsEndpoints`, `PurchaseOrderEndpoints` y `WholesaleEndpoints`; borrar los tres
`*IfMatch.cs`.

**A4. Catalog y Companies.**
RED: sacar sus dos entradas. GREEN: migrar `CategoryEndpoints`, `ProductEndpoints`, `PriceListEndpoints` y `CompanyEndpoints`;
borrar `CatalogIfMatch.cs` y `CompaniesIfMatch.cs`.

**A5. Quotations (cuatro sitios).**
RED: sacar sus cuatro entradas. GREEN: migrar `ProjectQuotationEndpoints`, `QuotationEndpoints`, `OrderEndpoints`, `CarrierEndpoints`
y `OrdersExportLayoutEndpoints`; borrar `QuotationsIfMatch.cs`.

**A6. Tenancy y `src/Api`** (incluye el ETag opaco).
RED: sacar `IfMatchHeader.cs`, `MembershipEndpoints.cs` y `src/Api/RoleEndpoints.cs`. GREEN: migrar `TenantSettingsEndpoints`
(versión y `RequireOpaque`), `OperatorEndpoints`, `MembershipEndpoints` y `RoleEndpoints`; borrar `IfMatchHeader.cs`.

Pruebas del bloque A: build; `IfMatchPreconditionTests`; `IfMatchConsolidationTests`; `ProjectsLayerTests`, `PurchasesLayerTests`,
`WholesaleLayerTests`, `CatalogLayerTests`, `CompaniesLayerTests`, `QuotationsLayerTests`, `TenancyLayerTests`; unitarias completas
de Projects, Purchases, Wholesale, Catalog, Companies, Quotations y Tenancy (todos tienen `*.UnitTests`); integración filtrada de
Projects, Purchases, Wholesale, Catalog, Companies, Quotations y Tenancy.

### Bloque B — copias privadas en endpoints

**B1. Customers, Loans y ServiceContracts** (`> 0`). RED: sacar sus tres entradas. GREEN: borrar sus `TryParseVersion`; su
`RequireVersion` privado llama a la lectura común con `Rejected` y su mensaje.

**B2. Integrations, Messaging y Automations** (`> 0`). Igual que B1. `MessagingEndpoints.RequireVersion` y
`AutomationsEndpoints.RequireVersion` son `internal`: conservan la firma si otro archivo las llama.

**B3. Shopify y Pos** (`> 0`). RED: sacar `ShopifyEndpoints.cs` y `PosEndpoints.cs`. GREEN: borrar los dos `TryParseVersion`;
`ShopifyEndpoints` (`store version`), `ShopifyOrderEditEndpoints` (`order version`) y `PosEndpoints` (`cash session version`) llaman a
la lectura común con `Rejected`.

**B4. Las de `>= 0`: Invoicing, Coordinadora, Siigo y Store.** RED: sacar `InvoicingIfMatch.cs`, `CoordinadoraEndpoints.cs`,
`SiigoEndpoints.cs` y `StoreEndpoints.cs`. GREEN: las cuatro con `IfMatchZero.Accepted` y su mensaje; borrar `InvoicingIfMatch.cs`.

**B5. Las por parámetro en Api: Support y Ai.** RED: sacar `SupportEndpoints.cs` y `AiEndpoints.cs`. GREEN: § 2.4 (Support:
`IfMatchZero zero` sin valor por defecto en su `RequireVersion` y en sus 18 llamadas, `Accepted` sólo en las dos de `public form` y
`legal document`; Ai: `Rejected` en `RequireVersion`, `Accepted` en `RequireCopilotVersion`).

Pruebas del bloque B: build; `IfMatchPreconditionTests`; `IfMatchConsolidationTests`; los `*LayerTests` y las unitarias completas de
los 14 módulos del bloque (todos tienen `*.UnitTests`); integración filtrada de Customers, Loans, ServiceContracts, Integrations,
Messaging, Automations, Shopify, Pos, Invoicing, Coordinadora, Siigo, Store, Support y Ai.

### Bloque C — Application (Hr, Payroll, Scheduling) y cierre

**C1. Hr.** RED: sacar `HrIfMatch.cs`. GREEN: crear `HrPreconditions.cs`; los 12 handlers llaman a la lectura común con
`HrPreconditions.IfMatchRequired` y `Rejected` en el mismo punto del handler (después de autorizar); borrar `HrIfMatch.cs`.

**C2. Payroll.** RED: sacar `PayrollIfMatch.cs`. GREEN: `PayrollSupport.IfMatchRequired`; `Require` → `Rejected`,
`RequireAllowingZero` → `Accepted` en las 18 llamadas; borrar `PayrollIfMatch.cs`.

**C3. Scheduling.** RED: sacar `SchedulingSupport.cs`. GREEN: `SchedulingIfMatch` → `SchedulingPreconditions` (sin `Require` ni
`TryParse`, con `IfMatchRequired` y `EnsureVersion`); sus llamadas a la lectura común con `Rejected`.

**C4. Cerrar el trinquete.** RED: agregar `EveryListedFileSaysWhyAndNoneIsPendingMigration`; si quedó una entrada `Pendiente`, falla
nombrándola. GREEN: el diccionario queda sólo con Wms y R2. Comprobar con
`grep -rn 'StartsWith("W/"' src` (sólo `src/BuildingBlocks/…/IfMatchPrecondition.cs` y Wms) y
`grep -rnE '\b(class|record|struct)\s+\w*IfMatch\w*' src` (sólo `IfMatchPrecondition`). **CA-2.**

**C5. Mensajes intactos y README.** Comparar los mensajes del 428 antes y después: en `develop` y en la rama,
`grep -rhoE '"A valid If-Match header containing the loaded [^"]*"' src | sort | uniq -c`, y para cada sitio de § 2.1 confirmar
que el texto que produce (literal o con su `{resource}`) es el de la columna «Mensaje del 428»; la tabla de antes y después va al
reporte. Después, el párrafo de README § «Concurrencia optimista».

Pruebas del bloque C: build; `IfMatchPreconditionTests`; `IfMatchConsolidationTests`; `HrLayerTests`, `PayrollLayerTests`,
`SchedulingLayerTests`; unitarias completas de Hr, Payroll y Scheduling; integración filtrada de Hr, Payroll y Scheduling.

Cobertura de los criterios: **CA-1** → A1 (una prueba por semántica: `> 0`, `>= 0`, por parámetro con las dos reglas en la misma
teoría, ETag opaco; la lista de Wms queda fuera por ser `If-None-Match`) más C5 (mensajes) y la integración filtrada de cada bloque.
**CA-2** → A3, A4, A5, A6, B4, C1, C2 (archivos borrados) y C4 (comprobación). **CA-3** → A2 (y la demostración con el archivo
temporal) y C4.

## 7. Atajos prohibidos

- **Unificar la regla del cero:** todos `> 0` o todos `>= 0`, o quitarle el parámetro a Payroll, Ai o Support. Cada sitio conserva la
  de § 2.1.
- **Un `bool allowZero = false` o cualquier valor por defecto** para la regla del cero en la lectura común o en el `RequireVersion` de
  Support.
- **Mover el 428 a la lectura común:** un mensaje por defecto, uno genérico o uno armado ahí con el recurso. El mensaje lo pone el
  módulo, y no cambia ni una letra respecto de § 2.1.
- **Cambiar el código `precondition.if_match_required`, armar el 428 a mano** (`Results.StatusCode(428)`, `Results.Problem`) o tocar
  `ApiExceptionHandler`.
- **Exponer un `TryParse` público** para que un módulo arme su propio 428.
- **Que la lectura común reciba `HttpContext`, `StringValues` o `IHeaderDictionary`,** o mover la lectura de Hr, Payroll o Scheduling a
  su capa Api para tener `HttpContext`.
- **Mover una llamada dentro del flujo:** antes o después de autorizar, de validar o de cargar. Cada llamada queda donde está hoy.
- **Dejar `ProjectsIfMatch`, `PurchasesIfMatch`, `IfMatchHeader` o cualquier `*IfMatch` como envoltorio que delega,** o un método
  privado de módulo que normalice, parsee o decida algo más que el mensaje y la regla del cero.
- **Meter Wms en la lectura común** o cambiarle la comparación del `If-None-Match`.
- **Un trinquete que sólo cuenta archivos** o compara un número, una lista sin motivo, excluir carpetas o rutas para que pase, o
  cambiar `R2ObjectStorage.cs` para esquivar la firma en vez de listarlo con su motivo.
- **Ajustar o reescribir una prueba de integración existente** para que pase. Si una se pone roja, cambió un comportamiento y se
  corrige el código.
- **Parsear con la cultura del proceso** (`long.TryParse(texto, out v)` sin cultura).
- **Reemplazos masivos con `sed`, `Get-Content`/`Set-Content` o scripts sin revisar** sobre los `.cs`; **`dotnet format`** mezclado con
  un commit funcional.
- **Correr el gate o la suite completa,** o dos corridas de integración a la vez.

## 8. Lo que queda al criterio del implementador

- Si cada sitio llama directo a `IfMatchPrecondition.RequireVersion` o mediante un método privado de una línea en la misma clase
  (§ 2.3).
- El nombre de las constantes del mensaje en cada clase de endpoints y si la constante guarda el texto completo o sólo el recurso,
  siempre que el texto final sea el de § 2.1.
- El orden de los lotes dentro de un bloque y cuántos módulos por commit, siempre que cada commit compile y deje verde el trinquete.
- El texto de los `<summary>` y comentarios (español, tuteando) y cómo agrupar los `InlineData`, sin quitar ningún caso de A1.
- La redacción del párrafo de README.
- El mensaje de cada commit (conventional commits en inglés, con las líneas `Session:` y `Co-Authored-By:` del encargo).

## 9. Desviaciones registradas

Cada una con su motivo; ninguna cambia un comportamiento (mensajes del 428, regla del cero y orden autorización → 428 quedan igual).

- **Commits por lote.** El plan agrupaba por bloque; los commits quedaron por lote de módulos (3836a67fe, 01885d4ee, 9d64b937c,
  e36970200), más el trinquete (e9c2b44e5), la lectura común (4f4739dd9) y el README (ad33d13af). Cada uno compila y deja verde el
  trinquete.
- **RED de migraciones = entrada obsoleta.** En vez de una prueba nueva por módulo, el RED de cada migración es la entrada del
  diccionario del trinquete que queda obsoleta al migrar el archivo: la prueba falla porque la lista pide un archivo que ya no lee el
  tag por su cuenta.
- **Mensaje en `const` y método privado de una línea.** § 8 lo deja al criterio: cada clase de endpoints guardó el texto del 428 en
  una `const` y una `RequireVersion(HttpContext)` privada de una línea. Este ciclo de corrección de la revisión lo unifica por
  módulo: `QuotationsPreconditions`, `CatalogPreconditions` y `TenancyPreconditions` (`RequireVersion(HttpContext, string message)`),
  y cada clase pasa su `IfMatchRequired`. En Hr, Payroll y Scheduling, `HrPreconditions.RequireVersion(string?)`,
  `SchedulingPreconditions.RequireVersion(string?)`, `PayrollSupport.RequireVersion(string?)` (rechaza el 0) y
  `PayrollSupport.RequireVersionOrZero(string?)` (el 0 vale, R-17); las constantes del mensaje quedaron privadas. Los nombres no
  contienen `IfMatch`, para no chocar con las firmas del trinquete.
- **Conteo.** Las llamadas de Application son 12 en Hr, 18 en Payroll (16 `Rejected`, 2 `Accepted`) y 6 en Scheduling; el spec decía 17
  en Payroll. Gana el código.
- **Constante `Pending` retirada.** El trinquete no necesita un estado «Pendiente» en la lista: `EveryListedFileSaysWhyAndNoneIsPendingMigration`
  exige motivo y rechaza cualquier entrada que diga «Pendiente».
- **Reemplazos masivos con scripts.** § 7 prohíbe los reemplazos masivos sin revisar; se hicieron con scripts de Python con aserción de
  conteo por módulo y revisión del diff y de las pruebas después, no con `sed` ni `Get-Content`/`Set-Content`.
- **Endurecimiento del trinquete (ciclo de corrección).** Además de `"W/"` y `Trim('"')`, detecta `TrimStart('W'`, `TrimStart("W/"`,
  `TrimStart`/`TrimEnd` de comillas, `Trim(new[] { ... })` y `Trim(new char[] ...)`, y mira todo `src/` (también
  `BuildingBlocks.Infrastructure` y los demás proyectos de BuildingBlocks), excluyendo sólo `IfMatchPrecondition.cs`. Wms y R2 siguen
  siendo las únicas entradas. El resumen del trinquete dice lo que la prueba garantiza (motivo en cada entrada, ninguna «Pendiente»,
  un archivo nuevo rompe la prueba) y no que la lista sólo pueda encoger.
- **Trailers de los commits anteriores.** Los commits previos a este ciclo llevan `Co-Authored-By`; `CLAUDE.md` lo quitó el 2026-12-19
  y los commits ya hechos no se reescriben. Los de este ciclo llevan sólo `Session:`.
