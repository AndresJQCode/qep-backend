# 798 - Cotización de proyecto: duración de cada fase, también para el cliente

Plan cerrado para implementar. Lo citado del código es de `develop` en `5bbabf4d0`. Rama: `feat/project-quotation-phase-duration-798`.

Rutas cortas: `Q.` = `src/Modules/Quotations/Modules.Quotations.`, `P.` = `src/Modules/Projects/Modules.Projects.`,
`TU` y `TI` = `tests/Modules/Quotations/Modules.Quotations.UnitTests` e `.IntegrationTests`,
`PU` y `PI` = `tests/Modules/Projects/Modules.Projects.UnitTests` e `.IntegrationTests`,
`BU` = `tests/Bootstrapper/Bootstrapper.UnitTests`, `AT` = `tests/ArchitectureTests/ArchitectureTests`.

Risk: bajo. Campos opcionales dentro de fotos `jsonb` que ya existen; sin migración. Lo más delicado es que un cliente anterior, que no
manda la clave, no borre la duración guardada, y que la duración no salga al cliente si el líder no la prende.

## Qué y por qué

Pedido literal de la tarjeta (https://trello.com/c/wf9mlyM7):

> **Qué y por qué.** El cliente pregunta cuánto tarda y la cotización no lo dice en ninguna parte: ni la fase ni la vista del cliente tienen
> duración. Necesidad: https://trello.com/c/aw4OxL2E. Rebanada 5 de 5.
>
> **Prototipo:** https://claude.ai/artifact/F6wH4V3FKp1Z6hUMaohwwQ, mesas `1-cronograma` y `3-cotizacion`.
>
> **Contrato** (propuesto; lo decidió el agente el 2026-12-25 con la autonomía que dio el owner):
> - El alcance (`…/projects/quotations/{id}/scope`, ya existe) gana por fase `durationBusinessDays`: entero de 1 a 1000 o nulo. Clave
>   ausente conserva el valor guardado. 422 en `phases[i].durationBusinessDays`.
> - `ProjectClientViewSettingsDto` y `PUT …/client-view` ganan `showSchedule` (booleano, `false` por defecto; ausente conserva).
> - Con `showSchedule`, la página pública y el PDF muestran la duración de cada fase y `totalBusinessDays`, la suma de las fases incluidas:
>   las opcionales que el cliente no elige no suman. Las fases van una tras otra.
> - Con `showSchedule` en `false`, la duración no viaja en la respuesta pública.
> - Las plantillas de alcance también guardan la duración.
>
> **Términos:** ninguno.
>
> **Criterios de aceptación:**
> - Una fase sin duración se muestra sin ella, y el total no sale si falta alguna de las incluidas.
> - Duplicar (794) copia la duración.
> - Las cotizaciones existentes quedan en nulo y su PDF no cambia.
> - El spec verifica si el servicio de PDF necesita un cambio de plantilla y, si lo necesita, dice en qué orden se despliega.
>
> **Escenarios:** ninguno.
>
> **Fuera de esta rebanada:** fechas de calendario en la cotización y fases en paralelo. Pasar la duración a las fechas del proyecto:
> «Proponer fechas» (784) usa las horas.
>
> **Habilita:** https://trello.com/c/APTTIqro.
>
> **Decisiones pendientes del owner:** ninguna.

Criterios de aceptación, con el paso que cubre cada uno:

- **CA-1** Una fase sin duración se muestra sin ella, y el total no sale si falta alguna de las incluidas. (Pasos 1, 6, 7 y 8)
- **CA-2** Duplicar copia la duración. (Paso 2)
- **CA-3** Las cotizaciones existentes quedan en nulo y su PDF no cambia. (Pasos 1, 5 y 8)
- **CA-4** El spec verifica si el PDF necesita un cambio de plantilla y el orden de despliegue. (Diseño, «PDF»; el cambio, paso 8)

Del contrato: **R1** `durationBusinessDays` en el alcance (pasos 1 y 3); **R2** `showSchedule` (paso 5); **R3** duración y total en la página y
el PDF (pasos 6, 7 y 8); **R4** apagado, no sale (paso 6); **R5** plantillas (paso 4).

Prototipo: https://claude.ai/artifact/F6wH4V3FKp1Z6hUMaohwwQ, mesas `1-cronograma` y `3-cotizacion` (el recorrido en texto: «Cotización:
duración en días hábiles por fase; el cliente la ve si el líder la prende»)
Necesidad: https://trello.com/c/aw4OxL2E
Evidencia: ninguna

Comentario del owner (2026-12-25): «La idea es Que no se corran las pruebas de Integracion ni completas se hace al final cuando no se tengan
más cards» y «No crear video todo esto es del mismo módulo». Se verifica con build, unitarias de Quotations, Projects y Bootstrapper,
`ArchitectureTests` y `.\scripts\test-feature.ps1 -DryRun`. La integración se escribe y debe compilar; no se corre.

## Diseño

Sin términos nuevos. Del glosario: **Fase**, **Fase opcional**, **Alcance**, **Plantilla de alcance**, **Líder**.

### Lo verificado en el código

- **El alcance es una foto `jsonb`** (`project_plan`), y la vista del cliente vive en `ProjectPricing.ClientView` (`project_plan_pricing`).
  Las dos usan `QuotationsDbContext.Jsonb<T>`. La plantilla es otra foto, `projects.scope_templates.content`.
- **El alcance sólo se edita en borrador y en `Estimating`** (`ReplaceProjectPlanScope`); la vista, en borrador y en `Pricing` o `Ready`
  (`SetProjectClientView`). Fuera de ahí, `422 quotation.project.stage_invalid`.
- **Ninguna acción lleva una enviada de vuelta a borrador**, salvo `RevertProjectSend` cuando el correo se rechaza. Una enviada, entonces,
  no cambia ni de duración ni de `showSchedule`; para agregarlas se duplica.
- **El enlace se cierra por la versión** (`ProjectApprovalLink.IsOpenFor`), no en cada handler. Guardar el alcance y la vista ya suben la
  versión con `Touch`.
- **Todo lo que copia fases usa `with`:** `WithPricingOf`, `CopyForNewQuotation`, `ProjectPlanPricer.Price` y `ProjectPlanScope.Create`. Un campo
  nuevo pasa solo. Las igualdades (`Equals` y `GetHashCode`) están escritas a mano y hay que ampliarlas.
- **`preview` público devuelve sólo `Totals`** (`ProjectClientTotalsDto`), y la página reemplaza ese objeto cada vez que el cliente marca una
  fase opcional.
- **El PDF se arma en este repo.** `quotation.typ` es un recurso embebido de `Q.Infrastructure` y su texto viaja entero en cada `POST /pdf`;
  `qcode-pdf` no guarda plantillas.

### Dominio

En `Q.Domain/ProjectPlan.cs`:

- `ProjectPlanLimits` gana `MinPhaseBusinessDays = 1` y `MaxPhaseBusinessDays = 1000`.
- `ProjectPlanPhase` gana, al final, `int? DurationBusinessDays = null`, y entra en `Equals` y `GetHashCode`. El valor por defecto hace que un
  `jsonb` anterior se lea en nulo.
- `ProjectPlanScope.Create` rechaza un valor fuera de rango con `ArgumentException`, como las horas: es la red, el 422 lo da el validador.
- `WithPricingOf` **no** toca la duración: no es un precio y la decide quien guarda.
- `CopyForNewQuotation` no cambia de código; su `<summary>` dice que la duración se copia.
- Método nuevo, puro:

  ```csharp
  /// Los días hábiles de las fases incluidas, una tras otra: las obligatorias y las opcionales aceptadas.
  /// Nulo si falta la duración de alguna o si no hay ninguna fase incluida.
  public int? TotalBusinessDays(IReadOnlySet<Guid> acceptedOptionalPhaseIds)
  ```

En `Q.Domain/ProjectPricing.cs`, `ProjectClientViewSettings` gana al final `bool ShowSchedule = false`; `Default` queda apagado.

En `P.Domain/ScopeTemplate.cs`, los mismos dos topes en `ScopeTemplateLimits` y `int? DurationBusinessDays = null` al final de `ScopePhase`, con su
igualdad. Los topes se repiten porque los módulos no se ven; los amarra `ProjectPlanLimitsParityTests`.

### Guardar el alcance: ausente, `null` y valor

El repo ya distingue «ausente» de `null`: un `JsonElement` como propiedad `init`, leído con `JsonFieldChoice`. Se imita `CutDay` (tarjeta 637).

- `ProjectPlanPhaseRequest` gana cuerpo con la propiedad `JsonElement DurationBusinessDays { get; init; }`, `[JsonFieldType(typeof(int))]` y
  `[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]`. No va en el constructor: el exportador de OpenAPI respondería 500.
- `ProjectPhaseDurationChoice(bool Keeps, int? Days)` en Application, calco de `ProjectCutDayChoice`, con `TryRead` y `Read`. `Read` lanza
  `ArgumentException` si el valor no se lee: no se inventa un código, porque el validador siempre corre antes.
- `ProjectPlanScopeValidator`, dentro de `ChildRules` de la fase: `RuleFor(value => value!.DurationBusinessDays)`, sólo si la clave viene y no
  es `null`. Falla lo que no sea un entero (texto, booleano, decimal) y lo que no esté de 1 a 1000. Clave CLR
  `Phases[0].DurationBusinessDays`, que `ApiExceptionHandler` baja a `phases[0].durationBusinessDays`. Mensaje: «La duración de la fase va de 1 a
  1000 días hábiles, sin decimales; déjala vacía si no la sabes.»
- `SaveProjectScopeHandler.ToScope(request, saved)` recibe el alcance guardado. Con `Keeps`, toma la duración de la fase guardada **con el
  mismo id** (nulo si la fase es nueva); si no, `Days`. El orden de errores no cambia: 403, 422 de campos, 412, roles.

| Clave en la fase | Queda |
| --- | --- |
| ausente | la guardada de ese id; nulo en una fase nueva |
| `null` | nulo |
| `1` a `1000` | ese valor |
| `0`, `1001`, `2.5`, `"5"`, `true` | `422 validation.failed` en `phases[i].durationBusinessDays` |

El detalle lo devuelve en `scope.phases[]`: `ProjectPlanPhaseDto` gana `int? DurationBusinessDays` al final. Lo ve también quien sólo lee: no es un
precio. No es un hueco de `missing[]`: la duración es opcional y no frena «Pasar a precio» ni «Lista».

### Vista del cliente

- `SaveProjectClientViewRequest` gana `public bool? ShowSchedule { get; init; }`, como `AdvanceRequired`: ausente o `null` conserva. No lleva regla en
  el validador. El handler resuelve `request.ShowSchedule ?? quotation.ProjectPricing?.ClientView.ShowSchedule ?? false`.
- `ProjectClientViewSettingsDto` gana `ShowSchedule`. Cambiarlo sigue la regla de los otros dos ajustes: mismos permisos y etapas, exige
  `If-Match`, sube la versión, audita `quotation.project.client_view_changed`, no deja historial y no mueve la etapa.
- `ProjectClientPhaseDto` gana `int? DurationBusinessDays` y `ProjectClientTotalsDto` gana `int? TotalBusinessDays`, los dos al final.
- `ProjectClientView.Build` es el único que decide. Con `ShowSchedule`, cada fase lleva la suya (también una opcional sin elegir, que el cliente
  necesita para decidir) y el total es `plan.Scope.TotalBusinessDays(accepted)`. Apagado, todo es `null`, como las horas.

El mismo `Build` sirve a todas las superficies, sin código propio en ninguna:

| Superficie | Fases incluidas en el total |
| --- | --- |
| `GET` y `PUT …/client-view` (vista previa de la consola) | las obligatorias |
| `POST …/quotation/lookup`, abierta o rechazada | las obligatorias |
| `POST …/quotation/preview` con fases marcadas | las obligatorias y las marcadas (aprueba en memoria) |
| `approve`, y `lookup` de una aprobada | las obligatorias y las aceptadas |
| PDF | las del estado de la cotización: las aceptadas si está aprobada |

**Cuando el total no sale**, `totals.totalBusinessDays` viaja en `null`; nunca 0 ni una suma parcial. La página sabe por qué con
`settings.showSchedule`: en `false`, el líder no la muestra; en `true`, falta la duración de una fase incluida, o no hay ninguna.

### Las demás copias de fases

- **Aprobación:** `ProjectApproval` no copia las fases, sólo los ids aceptados. La duración se lee del plan, que ya no se edita. Nada que congelar.
- **Proyecto:** `ProjectsQuotationSource` no pasa la duración y `QuotedPhase` no la tiene. Está fuera de esta rebanada.
- **Precio:** `ProjectPlanPricer.Price` la conserva por el `with`; se amarra con una prueba.
- **Correo:** no aplica: lleva el enlace y no arma la vista del cliente.
- **Historial y eventos:** no aplica: guardar el alcance o la vista no deja fila, y ningún evento lleva fases.

### Plantillas de alcance

`ScopePhaseRequest`, `ScopePhaseDto` y `ScopePhase` ganan `int? DurationBusinessDays` al final, y `ScopeTemplateMapping` lo pasa en los dos sentidos.
`ScopeTemplateWriteValidator` exige de 1 a 1000 si viene, con la clave `content.phases[i].durationBusinessDays` y el mismo mensaje. Aquí ausente es
nulo: la plantilla se reemplaza entera y sus fases no tienen id con que conservar. Un valor que no es entero es el error de lectura del JSON
de cualquier otro campo tipado de ese cuerpo. Copiar la plantilla a la cotización lo hace la pantalla.

### PDF

**`qcode-pdf` no cambia ni se despliega** (CA-4). Cambia `quotation.typ`, que sale con el backend.

- `QuotationPdfPlanPhase` gana `int? DurationBusinessDays = null` y `QuotationPdfProjectPlan` gana `int? TotalBusinessDays = null`, al final.
  `QuotationPdfDocumentMapper.PlanFor` los toma de la vista. No hace falta un `ShowSchedule`: apagado, ya llegan nulos.
- La plantilla escribe la duración junto al precio y las horas de la fase, y al final de «Alcance» el total: «Duración total: 60 días hábiles.»
  Singular «1 día hábil». Si el documento muestra alguna fase opcional, agrega «(sin las fases opcionales)». Sin duración no imprime nada.
- **Las existentes no cambian** (CA-3): `Fingerprint` no se toca, así que ningún PDF guardado se regenera, y con todo en nulo la plantilla
  imprime lo de antes. Prender `showSchedule` sube la versión y eso vence el PDF.

### Migración y rollout

**Sin migración.** Los tres campos entran en columnas `jsonb` que ya existen, sin tocar el snapshot de EF. No hay `Up` que revisar.

- **Pod nuevo, dato viejo:** las claves faltan y se leen en nulo y `false`.
- **Pod viejo, dato nuevo:** ignora las claves y no falla. Pero si reescribe el plan (precio, etapa, estimador) pierde las duraciones, y si
  reescribe el precio o la vista pierde `showSchedule`. También puede dejar guardado un PDF sin la duración para esa versión.
- **Orden:** el backend completo primero y el frontend después. El frontend es el único que manda los campos, así que mientras conviven los
  pods no hay duraciones que perder. Es el riesgo ya aceptado para `cutDay` (README, «El corte y el anticipo»). Devolver el backend a la versión
  anterior tiene la misma pérdida para lo que se edite después.
- **Frontend anterior con backend nuevo:** en el alcance y en la vista, ausente conserva. En una plantilla, guardarla la deja sin duraciones.

### Desviaciones del contrato

Ninguna cambia lo pedido; son precisiones de lo que la tarjeta no fija:

- `totalBusinessDays` va dentro de `totals`, no suelto en la vista: es lo que `preview` devuelve y la página reemplaza al marcar una fase.
- «No viaja» es la clave en `null`, como `hours` y `price`, no la clave ausente. El valor no sale nunca.
- `showSchedule: null` conserva, igual que ausente (precedente: `advanceRequired`).
- En las plantillas, ausente es nulo; conservar sólo aplica al alcance de la cotización.

### Decisiones tomadas

- Decisión tomada: los ítems sueltos no cuentan para el total ni lo apagan, porque la duración es de la fase; alternativa: ocultar el total si hay ítems sueltos; se deshace con: una condición en `TotalBusinessDays`.
- Decisión tomada: sin ninguna fase incluida el total es nulo y no 0; alternativa: 0; se deshace con: quitar esa condición en `TotalBusinessDays`.
- Decisión tomada: el PDF aclara «(sin las fases opcionales)» cuando muestra alguna; alternativa: sólo el número; se deshace con: borrar ese texto de `quotation.typ`.
- Decisión tomada: `ProjectPhaseDurationChoice.Read` lanza `ArgumentException` y no un código de dominio nuevo; alternativa: un código como el de `cutDay`; se deshace con: cambiar esa línea.

### Descartadas

- **`int?` en la fase del alcance (el camino corto):** ausente y `null` llegan iguales, y el frontend anterior borraría la duración.
- **Conservar en `WithPricingOf`:** ese método siempre gana sobre quien guarda; no se podría cambiar ni borrar.
- **Una columna o una tabla propia:** protege del pod viejo, pero parte la fase en dos sitios por un riesgo que el orden de despliegue ya cubre.
- **Sumar en la página o en la plantilla:** la consola, la página y el PDF podrían decir totales distintos.
- **Una marca en `Fingerprint`:** sólo serviría para un PDF hecho por un pod viejo con `showSchedule` prendido, y el orden de despliegue lo evita.
- **Congelar la duración en `ProjectApproval`:** el plan de una aprobada no se edita.

## Código a imitar

| Pieza | Archivo |
| --- | --- |
| Tres estados en el cuerpo | `Q.Application/ProjectPricingContract.cs` (`CutDay`) y `Q.Application/ProjectCutDayChoice.cs` |
| Conservar lo guardado | `Q.Application/ProjectPricingApplication.cs` (`ToEdit`) |
| Regla del validador sobre un `JsonElement` | `Q.Application/ProjectQuotationValidators.cs` (`ProjectPricingValidator`, `CutDay`) |
| Booleano que ausente conserva | `Q.Application/ProjectPricingContract.cs` (`AdvanceRequired`) |
| Ocultar un dato al cliente | `Q.Application/ProjectClientView.cs` (`Hours`) |
| Singular y plural en la plantilla | `Q.Infrastructure/Pdf/quotation.typ` (sección «Soporte») |
| Campo de la plantilla de alcance | `P.Application/ScopeTemplates.cs` (`Optional`) |
| Pruebas del cuerpo | `TU/SaveProjectPricingRequestTests.cs` |
| Pruebas de la página pública | `TU/PublicProjectClientResponseHandlerTests.cs` (`World`) |

## Reglas del repo que aplican

- `CLAUDE.md`: TDD, no inventar, API para la pantalla con el motivo en el DTO, validador que da el campo, `Up` que no borra datos.
- `CLAUDE.md` § Verificación, excepción temporal de Proyectos: esta tarjeta no corre integración.
- `.claude/rules/quotations-pos-catalog.md`: `quotation.typ` nunca hace `eval`; cambiarla no regenera PDF; precio aparte del plan; el enlace se
  cierra por la versión; el alta pasa por `ProjectQuotationOpening`; la vista del cliente nunca trae datos internos.
- `.claude/rules/build-y-despliegue.md`: compatibilidad con pods viejos.
- `.claude/rules/pruebas-y-entorno-local.md`: integración con el host compartido.
- `.claude/rules/sql-entre-modulos.md`: no aplica: ningún SQL lee la duración, y los que abren `project_plan` leen otras rutas.

## Archivos

Producción:

- `Q.Domain/ProjectPlan.cs`: topes, campo de la fase con su igualdad, red en `Create` y `TotalBusinessDays`.
- `Q.Domain/ProjectPricing.cs`: `ShowSchedule`.
- `Q.Application/ProjectQuotationDtos.cs`: `durationBusinessDays` en el cuerpo y en el detalle.
- `Q.Application/ProjectPhaseDurationChoice.cs` (nuevo): ausente, nulo o días.
- `Q.Application/ProjectQuotationValidators.cs`: regla de la fase y `<summary>` del validador de la vista.
- `Q.Application/SaveProjectScope.cs`: resolver la duración contra lo guardado.
- `Q.Application/ProjectQuotationComposer.cs`: la duración en el detalle.
- `Q.Application/ProjectPricingContract.cs`: `ShowSchedule` en el cuerpo.
- `Q.Application/SaveProjectClientView.cs`: conservar `ShowSchedule`.
- `Q.Application/ProjectClientViewDtos.cs`: campos nuevos y su nota.
- `Q.Application/ProjectClientView.cs`: duración y total según la vista.
- `Q.Application/PublicProjectQuotationDtos.cs`: el `<summary>` de la vista previa nombra `totalBusinessDays`.
- `Q.Application/QuotationPdfDocument.cs`: campos del plan impreso.
- `Q.Application/QuotationPdfDocumentMapper.cs`: pasarlos.
- `Q.Infrastructure/Pdf/quotation.typ`: imprimirlos.
- `P.Domain/ScopeTemplate.cs`: topes y campo con su igualdad.
- `P.Application/ProjectsDtos.cs`: campo en el cuerpo y en el detalle.
- `P.Application/ScopeTemplates.cs`: regla y mapeo.

Pruebas:

- `TU/ProjectPlanScopeTests.cs`: topes, igualdad, JSON viejo, copia y total.
- `TU/ProjectPlanQuotationTests.cs`: guardar el precio conserva la duración.
- `TU/DuplicateProjectQuotationHandlerTests.cs`: duplicar la copia y no copia `showSchedule`.
- `TU/SaveProjectScopeRequestTests.cs` (nuevo): los tres estados y el esquema de OpenAPI.
- `TU/ProjectQuotationValidatorsTests.cs`: la clave del 422.
- `TU/ProjectQuotationHandlerTests.cs`: guardar el alcance.
- `TU/SaveProjectClientViewHandlerTests.cs` (nuevo): `showSchedule`.
- `TU/ProjectPricingFixtures.cs`: duraciones opcionales en el prototipo.
- `TU/ProjectClientViewTests.cs`: lo que ve el cliente.
- `TU/PublicProjectClientResponseHandlerTests.cs`: consulta, vista previa y aprobación.
- `TU/QuotationPdfDocumentMapperTests.cs` y `TU/QuotationTemplateTests.cs`: el PDF.
- `TI/ProjectQuotationScopeApiTests.cs`, `TI/ProjectClientViewApiTests.cs`, `TI/PublicProjectQuotationPreviewApiTests.cs`: el contrato por HTTP.
- `PU/ScopeTemplateTests.cs`, `PU/ScopeTemplateValidatorTests.cs`, `PI/ScopeTemplatesApiTests.cs`: plantillas.
- `BU/ProjectPlanLimitsParityTests.cs`: los topes nuevos.
- `AT/ValidationErrorKeys.snapshot.txt`: dos líneas nuevas.

Documentos:

- `README.md`: `PUT /{id}/scope`, `client-view`, `lookup`, `preview`, `scope-templates` y el orden de despliegue.
- `.claude/rules/quotations-pos-catalog.md`: una viñeta con la regla de ausente y con que el total sale sólo de `TotalBusinessDays`.

**Aviso del simulacro.** Tocar `AT/ValidationErrorKeys.snapshot.txt` hace que `test-feature.ps1 -DryRun` diga «Requiere autorización del owner:
cambió una prueba de arquitectura». Es el registro de las dos claves nuevas del contrato, no se afloja ninguna regla, y se nombra en el comentario
de cierre. No hay referencias nuevas entre módulos.

**Choque con `feat/project-story-dependencies-786`.** Comparten `README.md` y `AT/ValidationErrorKeys.snapshot.txt`, en líneas distintas: esa
rama agrega `SetStoryDependenciesValidator` y ésta `ScopeTemplateWriteValidator` y `ProjectPlanScopeValidator`. De `src/Modules/Projects` esta
rama sólo toca `ScopeTemplate.cs`, `ScopeTemplates.cs` y `ProjectsDtos.cs`, que la otra no cambia. Si el snapshot choca, quedan las líneas de las
dos, en orden ordinal.

## Pasos

Dos bloques encadenados, cada uno con un solo implementador. Un commit por paso, primero la prueba en rojo. Cuando el rojo es de
compilación, la evidencia es la salida del build. Duraciones del prototipo en las pruebas: Descubrimiento 10, Construcción 30, Pruebas 15,
Salida a producción 5 y App móvil (opcional) 20: **60** sin la opcional, **80** con ella.

### Bloque A: guardar la duración

**Paso 1. Dominio de la cotización** (R1, CA-1, CA-3)

- Rojo, en `TU/ProjectPlanScopeTests.cs`:
  - `CreateRejectsWhatTheLimitsForbid` gana los casos de duración `0`, `-1` y `1001`: `ArgumentException`.
  - `ThePhaseDurationTakesTheEdgesOrNothing`: `1`, `1000` y nulo se aceptan.
  - `TwoPhasesWithAnotherDurationAreDifferent`: 10 y 11 no son iguales; 10 y 10 sí, con el mismo hash.
  - `APlanSavedBeforeTheDurationReadsWithoutIt`: un JSON literal de fase, sin la clave, se lee en nulo. `ThePlanRoundTripsThroughJsonUnchanged`
    suma una fase con 10 y afirma `"durationBusinessDays":10`.
  - `TheTotalAddsTheIncludedPhases`: 60 sin aceptar y 80 con App móvil.
  - `TheTotalIsNullWhenAnIncludedPhaseHasNoDuration`: Pruebas sin duración da nulo; sólo App móvil sin duración da 60, y nulo al aceptarla; un
    alcance sin fases, o con todas opcionales sin aceptar, da nulo.
- Verde: los cambios de `Q.Domain/ProjectPlan.cs`.

**Paso 2. El precio y la copia la conservan** (CA-2)

- `ACopyForANewQuotationHasNewIdsAndNoPrices` suma duración 10 a la fase y afirma que la copia la trae.
- `TU/ProjectPlanQuotationTests.cs`, `SavingThePriceKeepsTheDurationOfEachPhase`: tras `ApplyProjectPricing` y `MarkProjectReady` siguen iguales.
- `TU/DuplicateProjectQuotationHandlerTests.cs`, `TheCopyKeepsTheDurationOfEachPhase`: la cotización duplicada por el handler trae 10.
- Estas pruebas pueden nacer en verde por el `with`. La evidencia de que protegen: ponerle `DurationBusinessDays = null` a `CopyForNewQuotation` y a
  `ProjectPlanPricer.Price`, ver el rojo y deshacerlo.

**Paso 3. `PUT …/scope` y el detalle** (R1)

- Rojo:
  - `TU/SaveProjectScopeRequestTests.cs`: `AbsentNullAndNumberStayDistinct` (tres cuerpos JSON), `ItsJsonSchemaCanBeExported` y
    `ABodyWithoutTheDurationIsNotWrittenWithOne`.
  - `TU/ProjectQuotationValidatorsTests.cs`: `ADurationOutOfShapeIsAValidationErrorOnItsPhase` con `0`, `1001`, `2.5`, `"5"` y `true`: un solo error, en
    `Phases[0].DurationBusinessDays`. `AnAbsentNullOrValidDurationIsAccepted` con ausente, `null`, `1` y `1000`.
  - `TU/ProjectQuotationHandlerTests.cs`: `AnAbsentDurationKeepsTheSavedOneOfThatPhase` (guarda 10; un segundo guardado sin la clave y con otro nombre
    deja 10 en `scope.phases[0].durationBusinessDays`, y una fase nueva sin la clave queda en nulo), `ANullDurationClearsIt` y
    `ANewDurationReplacesTheSavedOne`.
- Verde: `ProjectPhaseDurationChoice`, el cuerpo, el validador, `ToScope(SaveProjectScopeRequest request, ProjectPlanScope saved)`, el DTO y el composer.
- `AT/ValidationErrorKeys.snapshot.txt`: `Modules.Quotations.Application.ProjectPlanScopeValidator | phases[] ChildRules | durationBusinessDays`, antes de la
  línea de `id`.
- Integración, sin correrla: `TI/ProjectQuotationScopeApiTests.cs`, `TheDurationOfAPhaseIsSavedKeptAndCleared` (con 10, sin la clave, con `null`) y
  `ADurationOutOfRangeMarksItsPhase` (`errors` trae sólo `phases[1].durationBusinessDays`).

**Paso 4. Plantillas de alcance** (R5)

- Rojo:
  - `PU/ScopeTemplateTests.cs`: `Sample()` lleva duración en una fase; `ContentRoundTripsThroughJsonUnchanged` la cubre. `TwoContentsWithTheSameListsAreEqual`
    afirma que cambiarla los hace distintos. `ATemplateSavedBeforeTheDurationReadsWithoutIt` parte de un JSON literal.
  - `PU/ScopeTemplateValidatorTests.cs`: `0` y `1001` fallan en `Content.Phases[0].DurationBusinessDays`; nulo, `1` y `1000` valen.
    `TheDurationGoesToTheContentAndBack`: `ScopeTemplateMapping.ToContent` y `ToDto` la llevan y la traen.
  - `BU/ProjectPlanLimitsParityTests.cs`: los dos topes nuevos coinciden.
- Verde: `ScopeTemplate.cs`, `ProjectsDtos.cs` y `ScopeTemplates.cs`.
- Snapshot: `Modules.Projects.Application.ScopeTemplateWriteValidator | content.phases[] ChildRules | durationBusinessDays`, antes de la de `items[]`.
- Integración, sin correrla: `CreatingATemplateReturnsItWithItsContent` suma la duración.

### Bloque B: mostrarla al cliente

**Paso 5. `showSchedule`** (R2, CA-3)

- Rojo, en `TU/SaveProjectClientViewHandlerTests.cs`:
  - `TheScheduleIsOffUntilTheLeadTurnsItOn`: sin mandarlo nunca, `settings.showSchedule` es `false`.
  - `AnAbsentScheduleKeepsTheSavedOne`: prendido, un guardado sin la propiedad lo deja prendido; con `false` lo apaga.
  - `ChangingTheScheduleRaisesTheVersionAndKeepsTheStage`: en `Ready` sube la versión en uno y sigue en `Ready`.
  - `AViewSavedBeforeTheScheduleReadsItOff`: `{"showPhasePrices":true,"showHours":false}` se lee con `ShowSchedule` en `false`.
- Verde: `ProjectClientViewSettings`, el cuerpo, el handler y `ProjectClientViewSettingsDto`. `CarriesTheMilestonesAndTotals` se ajusta al tercer
  ajuste, en `false`.

**Paso 6. La vista del cliente** (R3, R4, CA-1)

- `ProjectPricingFixtures.PricedQuotation` acepta las duraciones por fase, opcionales y al final; sin ellas nada cambia.
- Rojo, en `TU/ProjectClientViewTests.cs`:
  - `ShowsTheDurationOfEachPhaseAndTheTotal`: `[10, 30, 15, 5, 20]` y total 60.
  - `APhaseWithoutDurationLeavesNoTotal`: Pruebas en nulo da `[10, 30, null, 5, 20]` y total nulo.
  - `WithTheScheduleOffNoDurationTravels`: con duraciones guardadas, toda `durationBusinessDays` y `totalBusinessDays` del JSON serializado es `null`.
  - `AnApprovedQuotationAddsTheAcceptedOptionalPhase`: aprobada con App móvil, 80; sin ella, 60.
  - `NeverCarriesRatesSuggestionsCommentsNorTheRequest` se corre con `ShowSchedule` prendido.
- Verde: `ProjectClientViewDtos.cs` y `ProjectClientView.Build`.

**Paso 7. La página pública** (R3, R4)

- Rojo, si el paso 6 no la dejó ya en verde, en `TU/PublicProjectClientResponseHandlerTests.cs`. `World` recibe la vista y las duraciones, y
  `PreviewAsync` y `ApproveAsync`, las fases aceptadas:
  - `ThePreviewAddsTheDaysOfTheChosenOptionalPhases`: `lookup` da 60; `preview` con `[]`, 60; con App móvil, 80; `approve` con App móvil, 80.
  - `WithTheScheduleOffThePageHasNoDuration`: `lookup` y `preview` traen todo en nulo.
- Verde: no se espera código nuevo; los tres pasan por `Build`. Si algo falla, se corrige `Build`, no el handler. Se actualiza el `<summary>` de
  `PublicProjectQuotationPreviewDto`.
- Integración, sin correrla: `ThePublicPreviewIsWhatTheLinkApprovalFreezes` suma `totalBusinessDays`, y `TI/ProjectClientViewApiTests.cs` gana
  `TheScheduleIsInTheClientViewOnlyWhenTheLeadTurnsItOn`.

**Paso 8. El PDF** (R3, CA-1, CA-3, CA-4)

- Rojo:
  - `TU/QuotationPdfDocumentMapperTests.cs`, `APlanMapsTheDurationOfItsPhasesAndTheTotal`: 10 y 60 con la vista prendida; nulos apagada.
  - `TU/QuotationTemplateTests.cs`, `TheTemplatePrintsTheDurationOfEachPhaseAndTheTotal`: con `SamplePlan` de 10 días y total 10, el texto trae
    «10 días hábiles», «Duración total» y «(sin las fases opcionales)»; con 1, «1 día hábil».
  - `WithoutDurationsTheTemplatePrintsNoSchedule`: sin duraciones no sale «hábil» ni «Duración total»; con una fase sí y otra no, sale la de
    la primera y no el total.
- Verde: `QuotationPdfDocument.cs`, `PlanFor` y `quotation.typ`. El parámetro de un `any` sobre las fases se llama `etapa`: la prueba de contrato de
  la plantilla resuelve los campos por ese nombre.
- `WithoutHiddenItemsTheFingerprintIsAsItWas` y las pruebas de la plantilla que ya existen siguen en verde sin tocarlas (CA-3).

**Paso 9. Documentos y verificación**

- `README.md` y la viñeta de `.claude/rules/quotations-pos-catalog.md`.
- Build de la solución, unitarias de Quotations, Projects y Bootstrapper, y `ArchitectureTests`. Los proyectos de integración compilan. El simulacro
  lo corre la sesión que cierra la rama.

## Atajos prohibidos

- `int?` en la fase del alcance, o comentar que «el frontend siempre la manda», en vez de distinguir ausente de `null`.
- Conservar la duración por la posición de la fase y no por su id.
- Sumar los días en la plantilla, en el mapper, en un handler público o en dos sitios.
- Devolver 0 o una suma parcial cuando falta una duración.
- Mandar las duraciones con `showSchedule` en `false` y esperar que la página las esconda.
- Regenerar los PDF guardados o cambiar `Fingerprint`.
- `eval` en la plantilla.
- Aceptar `"5"` o `2.5` redondeando, o acomodar el valor al rango en silencio.
- Copiar el snapshot entero desde `ValidationErrorKeys.actual.txt` sin mirar: sólo entran las dos líneas nuevas.
- Probar el total con la misma suma del código en vez de 60 y 80.
- Decir que la integración pasó: no se corre.

## Lo que queda al criterio del implementador

- La redacción de los `<summary>`, el README y la viñeta de la regla.
- La separación entre precio, horas y duración en el PDF, mientras sin duración salga igual que hoy.
- Los nombres de los miembros privados, los ayudantes y los dobles de prueba.
- Cómo reciben las duraciones `ProjectPricingFixtures` y `World`, sin cambiar las pruebas que ya los usan.
- Agrupar casos en una teoría o dejarlos en pruebas aparte.
