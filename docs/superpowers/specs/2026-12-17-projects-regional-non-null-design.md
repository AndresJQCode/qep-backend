# `regional` no nulo en la página pública de cotización de proyecto

Tarjeta 530 - [backend] Deuda: probar regional null en la página pública de cotización de proyecto.
<https://trello.com/c/njvN6QpF>. Viene de <https://trello.com/c/nrUIgDcH> (mergeada, `32fd338cb`).
Rama `feature/projects-regional-non-null`, desde `develop` `32fd338cb`.

## 1. Qué y por qué

La rama `regional is null` de `PublicProjectApprovals.ComposeAsync`
(`src/Modules/Quotations/Modules.Quotations.Application/PublicProjectApproval.cs:159-161`) no se alcanza:
`TenantDirectory.GetRegionalSettingsAsync` (`src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/TenantDirectory.cs:45-63`)
sólo da `null` si no existe la fila del tenant, y antes `ProjectPublicResolver.ServedTenantAsync` (estado, módulos y nombre) y
`TenantClock.GetAsync` (vía `EnsureStillValidAsync`) ya exigen esa fila. La única prueba de esa rama reemplazaba `ITenantDirectory`
con un proxy (doble de pieza propia) y se quitó en `e49f07fe6`.

**Decisión del owner (2026-12-17, «A»):** quitar la rama muerta. `regional` del DTO público pasa a no nulo y se elimina el ternario.
Cambio de producción; reemplaza el criterio de aceptación original de la tarjeta:

- **CA-1.** `lookup` y `approve` públicos devuelven siempre `regional` con valor (`timeZone`, `dateFormat`, `numberFormat`), nunca
  `null`; la rama `regional is null` no existe y no queda código muerto en producción.
- **CA-2.** Las pruebas que dependían de la nulabilidad quedan coherentes y en verde; ninguna prueba nueva usa dobles de piezas
  propias. (Verificado: hoy ninguna prueba afirma `regional: null`; la única se borró en `e49f07fe6`. No hay snapshot OpenAPI en el
  repo y `ValidationErrorKeys.snapshot.txt` no cambia: no se toca ningún validador.)
- **CA-3.** El JSON observable de `lookup`/`approve` no cambia con un tenant real: `TheLookupCarriesTheTenantRegionalFormat`
  (`tests/Modules/Quotations/Modules.Quotations.IntegrationTests/PublicProjectApprovalApiTests.cs:218-244`) sigue afirmando el valor.

Prototipo: ninguno.
Necesidad: https://trello.com/c/UvP1xZpE
Evidencia: ninguna (el JSON no cambia con un tenant real y la evidencia API de la 529 ya existe).

## 2. Diseño

- `PublicProjectQuotationDto.Regional` pasa de `PublicProjectRegionalFormatDto? Regional = null` a `PublicProjectRegionalFormatDto Regional`
  (sin default; su único constructor es `ComposeAsync`).
- En `ComposeAsync`: `var regional = await tenantDirectory.GetRegionalSettingsAsync(...) ?? throw ProjectPublicResolver.ApprovalNotFound();`
  y el DTO se arma sin ternario. Sin fila no hay empresa que servir: es el 404 uniforme de la página pública, igual que el nombre
  en `ProjectPublicResolver` y el formato regional en `SupportPublicResolver`. En la práctica nunca se alcanza (`TenantClock` falla antes),
  pero el compilador exige decidir y la decisión es la del grupo público, no un formato inventado.
- `ITenantDirectory.GetRegionalSettingsAsync` sigue nullable: tiene más de 40 consumidores en otros módulos que manejan `null`.
- La lectura se queda en `ComposeAsync` y no se muda a `ProjectPublicResolver`: la vista previa (`PreviewPublicProjectQuotationHandler`)
  no la necesita y sumaría una consulta a cada llamada.
- El frontend no necesita tarjeta: su tipo `regional: {...} | null` sigue aceptando la respuesta (ahora siempre del lado no nulo).

Descartadas:
- Probar la rama con un doble propio de `ITenantDirectory`: prohibido por `atajos.md` («Dobles fuera de los bordes»); ya se quitó en `e49f07fe6`.
- Dejar la rama muerta: código de producción sin prueba posible, que es la deuda que cierra esta tarjeta.
- Un valor por defecto (formato colombiano) o un `!`: inventa un formato que la empresa no guardó, o silencia al compilador.

## 3. Código a imitar

- `src/Modules/Quotations/Modules.Quotations.Application/ProjectPublicResolver.cs:46`:
  `var name = await tenants.GetDisplayNameAsync(tenantId, cancellationToken) ?? throw ApprovalNotFound();` — lectura del directorio que
  da `null` sin fila, convertida en el 404 uniforme del grupo público.
- `src/Modules/Support/Modules.Support.Application/Public/SupportPublicResolver.cs:47`:
  `var regional = await tenants.GetRegionalSettingsAsync(tenantId, cancellationToken) ?? throw NotFound();` — el mismo puerto, en la
  página pública de Soporte, de la que `ProjectPublicResolver` es calco.

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con RED y GREEN literales; «El RED no levanta contenedores cuando el fallo esperado es de compilación» (raíz del workspace);
  `TreatWarningsAsErrors` + `Nullable` en `Directory.Build.props`, así que una advertencia de nulabilidad es un build rojo.
- `CLAUDE.md` § Convenciones: BFF; la nota del motivo vive en el DTO (actualizar la de `Regional`). Ningún status HTTP se arma a mano:
  el 404 sale de `ResourceNotFoundException` por `ApiExceptionHandler`.
- `.claude/rules/quotations-pos-catalog.md:280-284`: en las rutas públicas toda causa de «no existe» es el mismo
  `404 quotation.approval.not_found` por un solo método (`ProjectPublicResolver.ApprovalNotFound`).
- `atajos.md`: sin dobles de piezas propias; sin `!` para que compile.
- Edita los `.cs` con la herramienta de edición (no `Set-Content`): hay tildes en los comentarios.

## 5. Archivos

- `src/Modules/Quotations/Modules.Quotations.Application/PublicProjectQuotationDtos.cs` — `Regional` no nulo y sin default; la nota BFF
  de `Regional` deja de decir «Es `null` sólo si la empresa no tiene fila…» y dice que siempre viaja.
- `src/Modules/Quotations/Modules.Quotations.Application/PublicProjectApproval.cs` — `ComposeAsync`: `?? throw ProjectPublicResolver.ApprovalNotFound()`
  y sin ternario.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/PublicProjectApprovalApiTests.cs` — `TheLookupCarriesOnlyTheClientView`
  suma que `regional` es objeto con sus tres campos aunque la empresa no haya cambiado su formato (CA-1); `TheLookupCarriesTheTenantRegionalFormat`
  no se toca (CA-3).
- `README.md:7163` — la fila de `lookup` quita `| null` de `regional` y «`null` sin fila de configuración».
- `.claude/rules/quotations-pos-catalog.md:280-284` — una frase: `regional` siempre viaja; una empresa sin fila de configuración es el
  mismo 404 (`ComposeAsync`), no un formato inventado.

## 6. Pasos

1. **RED de compilación (CA-1).** En `PublicProjectQuotationDtos.cs`, `Regional` pasa a `PublicProjectRegionalFormatDto Regional` (sin `?` ni
   `= null`). Build: `dotnet build src/Modules/Quotations/Modules.Quotations.Application` debe fallar con la advertencia-error de
   nulabilidad (CS8604/CS8625 o equivalente) en el ternario de `ComposeAsync` (`PublicProjectApproval.cs:159-161`). Esa salida literal
   es la evidencia RED: el tipo ya no admite la rama `null`. Es el único RED honesto: con un tenant real el comportamiento no cambia y
   llegar a la rama exige un doble de `ITenantDirectory`, prohibido.
2. **GREEN.** En `ComposeAsync`, `?? throw ProjectPublicResolver.ApprovalNotFound()` sobre la lectura y `new PublicProjectRegionalFormatDto(...)`
   directo. Mismo build en verde.
3. **Afirmar que siempre viaja (CA-1, verde desde el inicio).** En `TheLookupCarriesOnlyTheClientView`, junto a `logoUrl`/`approval`:
   `regional` es `JsonValueKind.Object` con exactamente `timeZone`, `dateFormat`, `numberFormat`, cada uno string no vacío. Protege
   contra volver a hacerlo nullable; no fue RED y así se reporta.
   `dotnet test tests/Modules/Quotations/Modules.Quotations.IntegrationTests --filter "FullyQualifiedName~TheLookupCarriesOnlyTheClientView"`
4. **CA-3 sin cambios.**
   `dotnet test tests/Modules/Quotations/Modules.Quotations.IntegrationTests --filter "FullyQualifiedName~TheLookupCarriesTheTenantRegionalFormat"`
   en verde, sin tocar la prueba.
5. **CA-2.** `dotnet test tests/Modules/Quotations/Modules.Quotations.IntegrationTests --filter "FullyQualifiedName~PublicProjectApprovalApiTests"`
   (la clase, una vez al final) y `dotnet build` de la solución sin advertencias.
6. **Docs.** `README.md:7163`, la nota del DTO y la frase de `.claude/rules/quotations-pos-catalog.md`, en un commit `docs:` aparte.

Commits sugeridos: `refactor(quotations): public project page always carries the regional format` (pasos 1-2),
`test(quotations): assert the public lookup always carries regional` (paso 3), `docs(quotations): regional is never null on the public project page` (paso 6).

## 7. Atajos prohibidos

- Un doble de pieza propia sobre `ITenantDirectory` (proxy, stub, `ConfigureTestServices`) para alcanzar el `null`.
- `!` sobre la lectura, o un valor por defecto inventado (formato colombiano, `TenantDateFormats.DayMonthYear`…) cuando no hay fila.
- Dejar el ternario o un `regional is null` en cualquier forma.
- Cambiar la firma de `ITenantDirectory.GetRegionalSettingsAsync` u otros consumidores: no hace falta.
- Lanzar una excepción distinta de `ProjectPublicResolver.ApprovalNotFound()` (p. ej. `tenancy.tenant.not_found`) desde la página pública.

## 8. Lo que queda al criterio del implementador

- El código exacto del aviso del compilador en el RED (se copia el que salga).
- Si la afirmación del paso 3 va en `TheLookupCarriesOnlyTheClientView` o en una prueba nueva de la misma clase, siempre con un tenant real.
- La redacción de la nota BFF del DTO y de la frase de la regla.
