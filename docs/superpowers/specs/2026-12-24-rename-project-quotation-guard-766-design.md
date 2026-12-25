# 766 - El nombre de la guarda de cotizaciones de proyecto dice «sin plan» y mira el tipo

Plan cerrado para implementar. Las líneas citadas son de `develop` en `e8851511c`. Tarjeta: <https://trello.com/c/cQtNWnOZ>; viene de
<https://trello.com/c/4yza6aBV> (756).

Rutas cortas: `Q.` = `src/Modules/Quotations/Modules.Quotations.`, `TU` = `tests/Modules/Quotations/Modules.Quotations.UnitTests`,
`TI` = `tests/Modules/Quotations/Modules.Quotations.IntegrationTests`.

## 1. Qué y por qué

`Quotation.EnsureNoProjectPlan()` y `ProjectPlanGuard.EnsureNone` dicen «sin plan», pero desde la 756 rechazan toda cotización con
`Kind = Project`, tenga plan o no. Quien lea el nombre puede creer que una fila histórica sin plan pasa.

Criterios de aceptación:

- **CA-1** El método del dominio y la guarda se llaman por lo que comprueban (que la cotización no es de proyecto), en los quince handlers, en
  `DeleteQuotation` (comentario), en las pruebas y en `.claude/rules/quotations-pos-catalog.md`.
- **CA-2** Sólo cambian nombres: mismo código `quotation.project.plan_required`, mismo mensaje y mismo orden de guardas (módulo y después
  proyecto).

Prototipo: ninguno
Necesidad: ninguna
Evidencia: ninguna

## 2. Diseño

| Hoy | Queda | Dónde |
| --- | --- | --- |
| `Quotation.EnsureNoProjectPlan()` | `Quotation.EnsureNotProject()` | `Q.Domain/Quotation.cs`: definición (1138) y 5 llamadas (1187, 1362, 1373, 1910, 1980) |
| `ProjectPlanGuard` | `ProjectQuotationGuard` | `Q.Application/ProjectQuotationGuard.cs` (archivo renombrado) |
| `ProjectPlanGuard.EnsureNone(Quotation)` y `(QuotationHeader)` | `ProjectQuotationGuard.EnsureNotProject(...)`, las dos sobrecargas | igual |
| «la guarda de plan», «la de plan», «la del plan» | «la guarda de proyecto», «la de proyecto» | comentarios y documentos de la sección 5 |
| `EnsureNoProjectPlanRejectsOnlyPlanQuotations` | `EnsureNotProjectRejectsAProjectQuotationAndLetsAStandardOneThrough` | `TU/ProjectPlanQuotationTests.cs` |

Ninguno de los nombres nuevos existe hoy en `src` ni en `tests`. Visibilidad, firmas y cuerpos quedan iguales.

No cambian, porque su nombre es correcto o es contrato: `ProjectErrors.PlanRequired`, `PlanRequiredMessage`, el código
`quotation.project.plan_required`, `ProjectModuleGuard`, `RequireProjectPlan()` (ése sí exige el plan),
`EveryNovemberRouteByIdAnswersPlanRequired` (nombra el código de la respuesta) y `ANovemberRowIsNotServedNorChangedByAnyGuardedRoute`.

Descartadas: `EnsureStandard` (si aparece otro `QuotationKind`, dice algo distinto de lo que comprueba); `EnsureNone` en la guarda
renombrada (no dice «ninguno» de qué); juntarla con `ProjectModuleGuard` (cambia estructura, no nombres, y una es 403 y la otra 422).

Decisión tomada: los nombres son `Quotation.EnsureNotProject()` y `ProjectQuotationGuard.EnsureNotProject(...)`, aunque Projects tenga un `ProjectQuotationGate` (otro módulo y otra comprobación); alternativa: `EnsureStandard` y `StandardQuotationGuard`; se deshace con: otro renombrado, no hay contrato ni datos de por medio.

Decisión tomada: también se corrigen los comentarios que llaman «de plan» a esta guarda en `IQuotationRepository.cs`, `ListQuotationHistory.cs`, `ExportProjectQuotationPdf.cs` y `ProjectPlanNovemberRoutesApiTests.cs`, y el `README.md`, que la tarjeta no nombra; alternativa: dejarlos para otra tarjeta; se deshace con: revertir esas líneas, que son sólo texto.

## 3. Código a imitar

- Nombre, visibilidad y forma de la guarda: `Q.Application/ProjectModuleGuard.cs` (`internal static class`, un `Ensure…`).
- Nombre del método del dominio: los `Ensure…` públicos de `Q.Domain/Quotation.cs` (`EnsureProjectApprovable`, `EnsureSendable`).
- Nombre de la prueba: sus vecinas de `TU/ProjectPlanQuotationTests.cs` (`APlanQuotationRejectsManualLinesSendingAndConversion`).

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal; el implementador no corre el gate; editar los `.cs` con la herramienta de edición; commits
  convencionales que terminan en `Session: <nombre de la sesión>`, sin `Co-Authored-By`; `docs/estado.md` sólo se toca en `develop`, al mergear.
- `.claude/rules/quotations-pos-catalog.md`: viñeta «Un handler nuevo de `/quotations/{id}`…» (orden de guardas y pruebas que lo amarran).
- `.claude/rules/pruebas-y-entorno-local.md`: cómo se corre la integración.

## 5. Archivos

Lista cerrada: 25 archivos. En los marcados «comentario» no cambia ninguna línea ejecutable.

**Renombrar con `git mv` y modificar**

- `Q.Application/ProjectPlanGuard.cs` → `Q.Application/ProjectQuotationGuard.cs`: la clase y sus dos sobrecargas. El `<summary>` ya describe
  bien la guarda; queda igual.

**Modificar en `Q.Domain`**

- `Quotation.cs`: definición y 5 llamadas. El `<summary>` ya habla del tipo; queda igual.

**Modificar en `Q.Application`: la llamada, en la misma línea (los quince handlers)**

- `AddQuotationItem.cs`, `BatchUpdateQuotationItems.cs`, `ChangeQuotationClient.cs`, `ConvertQuotationToOrder.cs`, `ExportQuotationPdf.cs`,
  `GetQuotation.cs`, `MarkQuotationSent.cs`, `PreviewQuotation.cs`, `PreviewQuotationConversion.cs`, `RemoveQuotationItem.cs`,
  `SaveQuotation.cs`, `SendQuotation.cs`, `UpdateQuotationItem.cs`, `VoidQuotation.cs`.
- `ListQuotationHistory.cs`: la llamada con `header` (55) y el comentario «las guardas de módulo y de plan» (50) → «de módulo y de proyecto».

**Modificar en `Q.Application`: comentario**

- `DeleteQuotation.cs` (17): `ProjectPlanGuard.EnsureNone` → `ProjectQuotationGuard.EnsureNotProject`.
- `IQuotationRepository.cs` (21-22): «El tipo de la cotización y si tiene plan» → «El tipo de la cotización» (`QuotationHeader` sólo lleva
  `Kind`), y «la de plan» → «la de proyecto».
- `ExportProjectQuotationPdf.cs` (12): «la guarda de plan» → «la guarda de proyecto».

**Modificar en pruebas**

- `TU/ProjectPlanQuotationTests.cs` (224-231): nombre de la prueba y sus dos llamadas; las afirmaciones quedan iguales.
- `TI/QuotationDeleteApiTests.cs` (139): comentario.
- `TI/ProjectPlanNovemberRoutesApiTests.cs` (165 y 238-239): comentarios, «la del plan» → «la de proyecto» y «guarda de plan» → «guarda de
  proyecto».

**Modificar en documentos**

- `.claude/rules/quotations-pos-catalog.md`: 208, 215 y 309 (nombre) y 221 («la guarda de plan»).
- `README.md` (7324): nombre.

No se tocan: los specs y planes de `docs/superpowers/` ni `docs/estado/` (son historia), migraciones, `ProjectErrors.cs` ni `src/Bootstrapper`.

## 6. Pasos

1. **RED (CA-1).** En `TU/ProjectPlanQuotationTests.cs` renombra la prueba y cambia sus dos llamadas a `EnsureNotProject()`. Corre
   `dotnet build tests/Modules/Quotations/Modules.Quotations.UnitTests/Modules.Quotations.UnitTests.csproj` y guarda la salida: tiene que
   fallar con `CS1061` porque `Quotation` no tiene `EnsureNotProject`. No levantes contenedores.
2. **GREEN del dominio (CA-1).** Renombra el método y sus 5 llamadas en `Quotation.cs`, y en la guarda la llamada `quotation.EnsureNotProject()`.
   Corre `dotnet test` de ese proyecto con `--filter "FullyQualifiedName~ProjectPlanQuotationTests"`: verde, incluidas la renombrada y
   `APlanQuotationRejectsManualLinesSendingAndConversion` (la red del agregado, con el mismo código).
3. **La guarda (CA-1).** Es `internal` y su nombre no se ve desde fuera, así que no lleva prueba nueva: la prueba es la suite del paso 4 y el
   compilador señala lo que falte. Haz el `git mv`, renombra la clase y las dos sobrecargas, los quince handlers y los comentarios de `src` y
   `tests` de la sección 5. `dotnet build src/Api/Api.csproj` sin errores ni avisos nuevos.
4. **Nada más cambió (CA-2).** Corre completo el proyecto `TU` y, después, la integración por nombre de prueba. Ninguna afirmación se edita:
   - `EveryNovemberRouteByIdAnswersPlanRequired`: `422 quotation.project.plan_required` en las quince rutas, incluido el historial (sobrecarga
     de `QuotationHeader`).
   - `WithTheModuleOffEveryRouteByIdIsModuleNotEnabled`: con el módulo apagado sale `403 tenancy.module_not_enabled`; prueba el orden.
   - `ANovemberRowIsNotServedNorChangedByAnyGuardedRoute`: una fila de proyecto sin plan también se rechaza; prueba que mira el tipo.
   - `DeletingAQuotationWithAProjectPlanIsNotDeletable`: `DELETE` sigue en 409.
   - `AnApprovedQuotationCannotBeEditedVoidedExpiredNorConverted`: convertir una aprobada sigue en `plan_required`.

   El texto del mensaje no lo afirma ninguna prueba: lo demuestra que `ProjectErrors.cs` no salga en `git diff --name-only develop...HEAD`.
5. **Diff y primer commit.** `git diff --cached` sólo muestra nombres y comentarios, sin mojibake y sin archivos enteros cambiados por el salto
   de línea. Commit `refactor(quotations): name the project quotation guard after what it checks (766)` con `src` y `tests`.
6. **Documentos (CA-1) y segundo commit.** `quotations-pos-catalog.md` y `README.md`. Commit
   `docs(quotations): use the new name of the project quotation guard (766)`.
7. **Grep final (CA-1).** Los dos tienen que salir vacíos:

   ```powershell
   git grep -nE 'EnsureNoProjectPlan|ProjectPlanGuard|EnsureNone\b' -- . ':!docs/superpowers' ':!docs/estado' ':!docs/estado.md'
   git grep -nE 'guarda de plan|la de plan \(spec|la del plan\.|módulo y de plan' -- src/Modules/Quotations tests/Modules/Quotations .claude/rules/quotations-pos-catalog.md README.md
   ```

   Si el segundo trae algo, léelo: sólo se corrige si habla de esta guarda. Reporta la salida de los dos y la de
   `.\scripts\test-feature.ps1 -DryRun`.

## 7. Atajos prohibidos

- Dejar un alias o un reenvío con el nombre viejo (`[Obsolete]`, `using` con alias, método que llama al otro).
- Reemplazo masivo con `Get-Content`/`Set-Content`/`Out-File` de PowerShell, o cualquier script que rompa el UTF-8 sin BOM o los CRLF.
- Cambiar el código, el mensaje, `ProjectErrors.PlanRequired` o su comentario.
- Tocar lógica, mover una llamada de línea o alterar el orden de las guardas; agregar la guarda a `DeleteQuotation`.
- Editar afirmaciones de una prueba, o saltarla, para que pase; agregar una prueba que sólo compruebe que el nombre existe.
- Corregir los specs, planes o registros históricos, o corregir de paso código ajeno al nombre.
- Correr `dotnet format` sobre el proyecto entero.

## 8. Lo que queda al criterio del implementador

- El orden en que edita los quince handlers y si parte los pasos 2 y 3 en más corridas de build.
- Cómo reacomoda el corte de línea de un comentario o de un párrafo que cambia de largo, sin tocar las líneas vecinas que no lo necesiten.
- La redacción exacta de los comentarios de la sección 5, mientras digan «de proyecto» y no «de plan».
