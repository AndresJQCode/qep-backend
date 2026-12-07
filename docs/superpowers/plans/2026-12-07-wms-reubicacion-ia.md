# Plan — WMS: reubicación asistida por IA, explicación y analista (Warehouse Studio, rebanada 8)

Spec: `docs/superpowers/specs/2026-12-07-wms-reubicacion-ia-design.md`. Tarjeta: <https://trello.com/c/Db6dkaWs>. Rama
`feature/wms-reubicacion-ia` (worktree `../qep-backend-worktrees/wms-reubicacion-ia`), desde `develop` `4f9f3553f`.

Reglas (CLAUDE.md, «Ejecución de planes: por bloques»): tres bloques, **un implementador por bloque** (Sonnet), un commit por tarea
(conventional commits en inglés, terminados con las líneas `Session:` y `Co-Authored-By:` que pase quien lanza), una revisión por bloque y la
revisión fuerte de la rama al final. TDD: RED antes que GREEN con la salida literal (la del build cuando el RED es de compilación). El
implementador corre **sólo** los filtros de su tarea, **nunca** el gate ni la suite: `.\scripts\test-feature.ps1` lo corre quien cierra la
rama. El `Up` de la migración nunca borra datos. `docs/estado.md` y su registro los toca quien mergea, en `develop`. Nada de la API de Claude:
las pruebas usan dobles del modelo, nunca un proveedor real, y **ninguna clave se imprime ni se escribe en un log**.

**Rutas absolutas siempre** (el cwd de un subagente es el checkout principal): todo archivo va bajo
`/Users/andresjaramillo/datos/repositories/qep/qep-backend-worktrees/wms-reubicacion-ia/` (abajo, `<wt>/`). Cada comando arranca con `cd <wt>`
(o `Set-Location <wt>` en PowerShell). Tras cada tarea, `git status --short` también en el checkout principal
(`/Users/andresjaramillo/datos/repositories/qep/qep-backend`), que debe seguir limpio.

Un build sin pipe (`dotnet build src/Api`), o con `${PIPESTATUS[0]}`: un `| tail` siempre da 0. Los `.cs` se editan con la herramienta de
edición (UTF-8 sin BOM); antes de cada commit, `git diff --cached` sin mojibake en las tildes.

Filtros por proyecto (cada tarea dice cuál):

```
dotnet test tests/Modules/Ai/Modules.Ai.UnitTests --filter "FullyQualifiedName~<Prueba>"
dotnet test tests/Bootstrapper/Bootstrapper.UnitTests --filter "FullyQualifiedName~<Prueba>"
dotnet test tests/ArchitectureTests/ArchitectureTests --filter "FullyQualifiedName~<Prueba>"
dotnet test tests/Modules/Wms/Modules.Wms.UnitTests --filter "FullyQualifiedName~<Prueba>"
dotnet test tests/Modules/Wms/Modules.Wms.IntegrationTests --filter "FullyQualifiedName~<Prueba>"
```

## Bloque 1 — El puerto de Ai, el adaptador y las pruebas de capas

Antes de empezar, lee `.claude/rules/ai-copiloto.md` (abre un archivo de `src/Modules/Ai/` para que cargue). Nada de este bloque toca Wms
salvo el puerto de la tarea 4.

1. **Contrato del puerto y opciones.** Archivos: `<wt>/src/Modules/Ai/Modules.Ai.Application/StructuredAnalysis.cs` (sólo el contrato de
   spec §5.1: `IAiStructuredAnalysis`, `AiAnalysisAvailability`, `AiAnalysisUnavailableReasons`, `AiAnalysisRequest`, `AiAnalysisOutcome`,
   `AiAnalysisResult`, y el record `AiAnalysisLimits(int MaxOutputTokens)`); `<wt>/src/Modules/Ai/Modules.Ai.Infrastructure/Options/AiOptions.cs`
   (`AiAnalysisOptions` anidado como `Analysis`, `MaxOutputTokens = 4000`, validado positivo dentro de `AiOptions.Validate`);
   `<wt>/src/Api/appsettings.example.json` (`Ai:Analysis:MaxOutputTokens`).
   RED: `AiOptionsTests.AnalysisMaxOutputTokensMustBePositive` (filtro `AiOptionsTests`, proyecto Ai.UnitTests) y
   `ConfigurationExampleTests` (ArchitectureTests) en rojo hasta tocar el ejemplo. GREEN los dos.
   Commit `feat(ai): structured analysis port contract and options`.

2. **Disponibilidad y elección del proveedor.** En `StructuredAnalysis.cs`, la clase `AiStructuredAnalysis(IAiModuleStatus,
   IAiProviderCredentials, IAiModelCatalog, IAiModelClientResolver, AiAnalysisLimits, ILogger<AiStructuredAnalysis>)` con `DescribeAsync` y
   la elección de spec §5.2 (privada, reutilizada por la tarea 3). RED en
   `<wt>/tests/Modules/Ai/Modules.Ai.UnitTests/AiStructuredAnalysisTests.cs`: `WithTheAiModuleOffItIsModuleOffAndCallsNothing`,
   `WithoutAnActiveConnectionItIsNoProviderKey`, `ThePlatformDefaultProviderWinsWhenBothAreActive`,
   `WithOnlyTheOtherProviderActiveItUsesThatOneAndItsDefaultModel`, `AProviderWithoutAvailableModelsIsSkipped` (dobles propios o los de
   `LoopTestDoubles.cs`). Filtro `AiStructuredAnalysisTests`. Commit `feat(ai): availability and provider choice for structured analysis`.

3. **La llamada.** `AnalyzeAsync` de spec §5.3: validación de la petición, preámbulo fijo (`AiStructuredAnalysis.Preamble`, texto literal del
   spec), un solo mensaje `User` con `<datos>` y `<pregunta>` sin ángulos, herramienta `submit_analysis` estricta, `VolatileContext` vacío,
   `MaxOutputTokens` de `AiAnalysisLimits`; resultado `Ok` con cada string neutralizado (`CopilotAnswerText.Neutralize`) y control chars
   fuera; la tabla de excepciones (con `MarkNeedsAttentionAsync` en clave, permiso y saldo, mismo mapeo que `ModelToolLoop`); log con
   `LoggerMessage` sólo de ids, propósito, proveedor, modelo, resultado, `RequestId` y tokens. Registro en
   `<wt>/src/Modules/Ai/Modules.Ai.Infrastructure/AiInfrastructureExtensions.cs`: `AddScoped<IAiStructuredAnalysis, AiStructuredAnalysis>()`
   y el singleton `AiAnalysisLimits` desde `AiOptions.Analysis`.
   RED (mismo archivo de pruebas): `TheRequestCarriesOnlyThePreambleTheInstructionsTheDataAndTheQuestion`,
   `TheQuestionLosesItsAnglesSoItCannotCloseItsMark`, `ASubmitAnalysisCallComesBackAsOkWithItsJsonAndUsage`,
   `LinksInsideTheAnswerAreNeutralized`, `ATextReplyInsteadOfTheToolIsAnInvalidAnswer`, `ArgumentsWithoutARequiredKeyAreAnInvalidAnswer`,
   `AProviderRateLimitComesBackWithItsRetryAfter`, `ARejectedKeyMarksTheConnectionAndIsUnavailable`,
   `AFailedProviderIsProviderFailedAndTheOtherProviderIsNeverCalled`, `NothingButIdsAndTheOutcomeIsLogged` (logger que captura todo; la clave
   del doble es un texto marcado que no puede aparecer). Filtro `AiStructuredAnalysisTests`.
   Commit `feat(ai): structured analysis call with a strict submit tool`.

4. **Puerto de Wms, adaptador y capas.** Archivos: `<wt>/src/Modules/Wms/Modules.Wms.Application/Warehousing/Intelligence/WarehouseAiPorts.cs`
   (spec §6.1); `<wt>/src/Bootstrapper/WmsAiAnalyst.cs` (copia campo a campo, enum por nombre); registro en
   `<wt>/src/Bootstrapper/QepServiceCollectionExtensions.cs` junto a `IWmsOrderReader`
   (`services.AddScoped<Modules.Wms.Application.IWarehouseAiAnalyst, WmsAiAnalyst>()`).
   RED: `<wt>/tests/Bootstrapper/Bootstrapper.UnitTests/WmsAiAnalystTests.cs` (`TheAvailabilityIsCopiedAsIs`, `EachOutcomeMapsByName`,
   `TheAskTravelsFieldByField`; filtro `WmsAiAnalystTests`); en ArchitectureTests `[InlineData("Modules.Ai")]` en
   `WmsLayerTests.NoLayerReferencesTheModulesBehindThePorts`, `[InlineData("Modules.Wms")]` en
   `AiLayerTests.NoLayerReferencesAnotherBusinessModule` y `CompositionRootTests.TheWarehouseAiAnalystResolvesThroughTheAiPort` (filtro
   `WmsLayerTests|AiLayerTests|CompositionRootTests`; las dos `InlineData` nacen verdes —documentan la regla— y la de composición es la RED).
   Commit `feat(wms): warehouse AI analyst port wired to the AI module through Bootstrapper`.

Revisión del bloque: ningún assembly de Wms referencia Ai ni al revés; ningún texto de la petición al modelo lleva el `tenantId`, la clave o
algo fuera de instrucciones, resumen y pregunta; ningún log escribe contenido; un error nunca llama al otro proveedor; `dotnet build src/Api`
sin pipe.

## Bloque 2 — Wms: dominio, piezas puras, persistencia y migración

Antes de empezar, lee `.claude/rules/wms.md` (abre un archivo de `src/Modules/Wms/`), en especial la entrada «Reubicación (spec 2026-12-07)».
Todo lo puro va con pruebas unitarias en `<wt>/tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/`.

5. **Dominio.** Archivos: `<wt>/src/Modules/Wms/Modules.Wms.Domain/Warehousing/IntelligenceAiRequest.cs` (entidad y enums
   `IntelligenceAiKind`, `IntelligenceAiStatus`; spec §7.3), `<wt>/src/Modules/Wms/Modules.Wms.Domain/Warehousing/IntelligenceAiErrorCodes.cs`
   (`ai_unavailable`, `ai_rate_limited`, `ai_invalid_answer`, `ai_provider_failed` y `wms.relocation.ai_request_invalid`); en
   `RelocationProposal.cs`, `RelocationOrigin.AiAssisted` al final, `AiExplanation`, `AiRequestId`, `RelocationAiOrigin` y el parámetro
   opcional de `CreateDraft`.
   RED: `IntelligenceAiRequestTests` (`StartIsPendingWithoutAnswer`, `OnlyAQuestionCarriesTextAndOnlyAnExplanationAProposal`,
   `CompletingOkNeedsTheAnswerAndOtherStatusesForbidIt`, `ARequestCompletesOnce`) y, en `RelocationProposalTests`,
   `AnAiAssistedDraftKeepsItsExplanationAndRequest` y `ARulesDraftHasNoAiExplanation`. Filtro
   `IntelligenceAiRequestTests|RelocationProposalTests`. Commit `feat(wms): AI request log entity and AI-assisted proposal origin`.

6. **Resumen, pregunta y tope (puros).** Archivos en `<wt>/src/Modules/Wms/Modules.Wms.Application/Warehousing/Intelligence/`:
   `IntelligenceDtos.cs` (spec §4.1, con el motivo BFF en cada DTO), `IntelligenceBrief.cs` (`ForWarehouse`, `ForProposal`, catálogo de hechos
   de §6.3, `IntelligenceBriefText.Code` con alias estable, fuentes), `IntelligenceQuestionText.cs` (§6.5), `IntelligenceAiLimits.cs` (§7.4,
   algoritmo de `CopilotLimits`), `IntelligenceAiRateLimitedException` (con `retryAfterSeconds`).
   RED: `IntelligenceBriefTests` (`TheBriefCarriesNoGuidNoNameAndNoFreeText`, `CodesThatAreNotPlainAreReplacedByAStableAlias`,
   `FactsComeInTheCatalogOrderWithStableIds`, `TheProposalBriefCarriesOrdinalsCodesAndMetricsButNoProductNames`,
   `SourcesNameLayoutProfileAndWindow`; foto armada con `RelocationTestData`), `IntelligenceQuestionTextTests` (`EmailsAreRedacted`,
   `LongDigitRunsAreRedacted`, `ShortNumbersAndCodesStay`, `ControlCharactersGo`), `IntelligenceAiLimitsTests`
   (`UnderBothLimitsThereIsNoWait`, `TheHourWindowWaitsForTheOldestToLeave`, `TheDayWindowWins`). Filtro
   `IntelligenceBriefTests|IntelligenceQuestionTextTests|IntelligenceAiLimitsTests`.
   Commit `feat(wms): personal-data-free AI brief, question redaction and member limits`.

7. **Esquemas, instrucciones y respuestas (puros).** `IntelligenceAiSchemas.cs` (§6.4, sólo palabras clave del modo estricto),
   `IntelligenceAiPrompts.cs` (tres instrucciones fijas y los tres propósitos), `IntelligenceAiAnswers.cs` (§6.6).
   RED: `IntelligenceAiAnswersTests` (`AValidRecommendationParses`, `AnUnknownObjectiveIsInvalid`, `AnUnknownScopeIsInvalid`,
   `MaxMovesOutsideOneToTwoHundredIsInvalid`, `MissingRulesIsInvalid`, `EvidenceNotInTheBriefIsDropped`, `TooManyOrTooLongParagraphsAreInvalid`,
   `ASuggestedActionWithAnUnknownEnumMakesTheAnswerInvalid`, `ANullSuggestedActionIsFine`, `EvidenceValuesComeFromTheBriefNotFromTheModel`) y
   `IntelligenceAiSchemasTests.EverySchemaIsStrictShaped` (objeto, `additionalProperties: false`, todo en `required`, sin `minimum`,
   `maxLength` ni `maxItems`). Filtro `IntelligenceAiAnswersTests|IntelligenceAiSchemasTests`.
   Commit `feat(wms): AI answer schemas and validation against the relocation enums`.

8. **Persistencia y migración.** Archivos: `<wt>/src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/IntelligenceAiRequestModel.cs`,
   `IntelligenceAiRequestRepository.cs` (puerto `IIntelligenceAiRequestRepository` en
   `<wt>/src/Modules/Wms/Modules.Wms.Application/Warehousing/Intelligence/IntelligenceAiPorts.cs`, con `IntelligenceAiAudit`); en
   `RelocationProposalModel.cs` las dos columnas y los dos `CHECK`; `WmsDbContext.cs` (`DbSet` y `Configure`); registros en
   `WmsInfrastructureExtensions.cs` (repositorio, `WmsIntelligenceAiOptions` de `Wms:IntelligenceAi` validadas positivas, singleton
   `IntelligenceAiLimits`); `Wms:IntelligenceAi` en `<wt>/src/Api/appsettings.example.json`; `WmsUserReferenceProbe.cs` (`member_id`). Migración:
   `dotnet ef migrations add AddIntelligenceAiRequests --project src/Modules/Wms/Modules.Wms.Infrastructure --context WmsDbContext -o Persistence/Migrations`,
   y a mano `FK_intelligence_ai_requests_warehouse` (`RESTRICT`) en `Up` y su borrado en `Down`. **Revisar el `Up` contra spec §7.6** (sólo
   `CREATE TABLE`, índices, `ADD COLUMN` nulables y el `CHECK` de origen reemplazado por uno más amplio; ningún `DELETE`/`UPDATE`/`DROP COLUMN`)
   y dejar el resultado escrito para el comentario de cierre.
   RED → GREEN (integración, Postgres): `IntelligenceAiMigrationTests.TheUpOnlyAddsTheLogNullableColumnsAndWidensTheOriginCheck`,
   `IntelligenceAiRequestRepositoryTests` (`ARequestRoundTripsWithItsAnswer`, `MemberTimesAreOfThatTenantAndMemberOnly`,
   `TheLogIsNewestFirstAndPagesByKeyset`), `RelocationProposalRepositoryTests.AnAiAssistedProposalRoundTrips` y la de la sonda
   `AnAiRequestByTheUserRetainsIt` (en `WmsUserReferenceProbeTests`); además `TheModelHasNoChangesPendingAMigration` (UnitTests,
   `WmsDbContextMappingTests`) y `ConfigurationExampleTests` en verde. Filtros
   `IntelligenceAi|RelocationProposalRepositoryTests|WmsUserReferenceProbeTests` (IntegrationTests),
   `TheModelHasNoChangesPendingAMigration` (UnitTests) y `ConfigurationExampleTests` (ArchitectureTests). Si `develop` trajo otra migración de Wms: borrar ésta, traer `develop`, generarla encima y
   reescribir la FK.
   Commit `feat(wms): AI request log table and AddIntelligenceAiRequests migration`.

Revisión del bloque: el `Up` revisado sin borrar nada; el resumen sin ningún `Guid`, nombre ni texto libre (lo prueba la tarea 6); los
parsers rechazan todo enum desconocido; todo método del repositorio recibe `tenantId`; Application sin EF ni Npgsql.

## Bloque 3 — Casos de uso, rutas, propuesta `AiAssisted` y cierre

9. **Runner, estado y recomendación.** Archivos en `.../Warehousing/Intelligence/`: `IntelligenceAiRunner.cs` (§6.7 en ese orden:
   disponibilidad → transacción corta con `LockAsync($"intelligence-ai-member:{memberId:N}")`, tope y fila `Pending` → llamada **fuera** de
   transacción → parser → transacción con `CancellationToken.None` que completa la fila y audita `wms.intelligence.ai_called` → respuesta o
   error de la tabla), `GetIntelligenceAiStatus.cs`, `RecommendRelocation.cs` (§6.8). Registros: el runner en `WmsInfrastructureExtensions.cs`;
   los dos handlers en `QepServiceCollectionExtensions.cs`, en un bloque «Spec 2026-12-07 (reubicación asistida por IA)» después del de la
   rebanada 7.
   RED: `IntelligenceAiRunnerTests` (los nueve de spec §10.1) y `RecommendRelocationHandlerTests` (`TheOrderIsPermissionWarehouseMemberAvailabilityLayoutProfile`,
   `WithoutLayoutOrProfileTheAiIsNeverCalled`, `TheAskCarriesTheRecommendationPurposeAndSchema`). Filtro
   `IntelligenceAiRunnerTests|RecommendRelocationHandlerTests`. Commit `feat(wms): AI runner, status and relocation recommendation`.

10. **Explicación, analista, registro y rutas.** `ExplainRelocationProposal.cs`, `AskIntelligenceQuestion.cs` (con
    `AskIntelligenceQuestionValidator`), `ListIntelligenceAiLog.cs` (cursor keyset `(created_at, id)`, 50 por página, nombres por
    `IWmsMemberDirectory.FindNamesAsync`); `<wt>/src/Modules/Wms/Modules.Wms.Api/IntelligenceAiEndpoints.cs` con las cinco rutas de spec §4 y
    sus políticas existentes (`ai-status`, `explanation`, `questions` y `ai-log` con `IntelligenceRead`; `recommendation` con
    `IntelligenceManage`), `IntelligenceAiEndpoints.Map(group);` al final de `WmsEndpoints.cs`; los tres handlers registrados en el mismo
    bloque. `FakeWarehouseAiAnalyst` en `<wt>/tests/Modules/Wms/Modules.Wms.IntegrationTests/` (captura cada `WarehouseAiAsk`), inyectado con
    `WmsApiHarness.OpenAsync(configureServices: …)`.
    RED unitarias: `ExplainRelocationProposalHandlerTests`, `AskIntelligenceQuestionHandlerTests` (orden de §6.8, la pregunta redactada en lo
    que recibe el puerto), `AskIntelligenceQuestionValidatorTests`, y `TheAiHandlersCannotTouchTasksTheLedgerOrReceipts` (reflexión). RED
    integración: `IntelligenceAiApiTests` completo (spec §10.2: criterios 1 a 5 con `ARecommendationCreatesNoProposalNorTask`,
    `AnUnknownEnumFromTheAiIs502InvalidAnswerAndLogged`, `NothingPersonalTravelsToTheAi`, `WithoutAProviderKeyStatusSaysNoProviderKeyAndEveryAiRouteIs422`,
    `EachCallIsInTheLogAndInTheAudit`, más `TheQuestionTravelsRedacted`, `WithTheModuleOffStatusSaysModuleOff`,
    `TheMemberLimitAnswers429WithRetryAfterSeconds`, `AReaderCanAskAndExplainButNotRecommend`, `AnotherTenantOrWarehouseIs403`,
    `ExplainingAnotherWarehousesProposalIs404`, `ABlankQuestionIs422WithItsField`, `TheLogPagesWithItsCursor`). Filtros
    `ExplainRelocationProposal|AskIntelligenceQuestion|TheAiHandlersCannotTouch` (UnitTests) e `IntelligenceAiApiTests` (IntegrationTests).
    Commit `feat(wms): proposal explanation, warehouse analyst and AI log endpoints`.

11. **Propuesta `AiAssisted`.** En `CreateRelocationProposal.cs`: `Origin` y `AiRequestId` en el comando y en `From`, el validador de spec
    §4.2, la lectura de la fila del registro (tenant y bodega, `Ok`, tipo, 24 h) con 422 `wms.relocation.ai_request_invalid`, el
    `RelocationAiOrigin` a `CreateDraft` y `origin`/`aiRequestId` en la auditoría `wms.relocation.created`. En `RelocationDtos.cs`, los dos
    campos del request y los dos del DTO (al final); `RelocationComposer` los llena.
    RED: en `CreateRelocationProposalValidatorTests`, `OriginIsRulesOrAiAssisted`, `AiAssistedNeedsAnAiRequestId`, `RulesForbidsAnAiRequestId`,
    `AMissingOriginMeansRules`; en `RelocationProposalApiTests`, `AnAiAssistedProposalKeepsTheExplanationOfItsRecommendation`,
    `AnAiAssistedProposalWithAnUnknownFailedOrForeignRequestIs422`, `AnAiAssistedProposalIsApprovedLikeARulesOne`. Las pruebas existentes de
    la rebanada 7 siguen verdes (filtro `RelocationProposalApiTests|CreateRelocationProposalValidatorTests` en los dos proyectos).
    Commit `feat(wms): AI-assisted relocation proposals keep the recommendation explanation`.

12. **Cierre.** Reglas nuevas, cortas: en `<wt>/.claude/rules/wms.md`, la IA de la reubicación (la IA sólo propone parámetros y el motor de
    la rebanada 7 calcula; el resumen no lleva `Guid`, nombres ni texto libre y los códigos pasan por `IntelligenceBriefText.Code`; la evidencia
    sale de los hechos del servidor; la llamada va fuera de transacción con la fila `Pending` antes; el 422 y el 429 del miembro no escriben
    fila; `FK_intelligence_ai_requests_warehouse` a mano fuera del snapshot; `member_id` en la sonda; `CK_relocation_proposals_ai`); en
    `<wt>/.claude/rules/ai-copiloto.md`, el puerto `IAiStructuredAnalysis` (una llamada, herramienta `submit_analysis` estricta, sin
    `tool_choice`; nunca cae al otro proveedor; marca `NeedsAttention` como `ModelToolLoop`; consumo fuera de `ai.usage_records`; el log sin
    contenido). `dotnet build src/Api` sin pipe; `git diff --cached` sin mojibake. Commit `docs(wms): AI-assisted relocation rules and notes`.

Revisión del bloque y de la rama: cada criterio de aceptación con su prueba (1: `ARecommendationCreatesNoProposalNorTask`; 2:
`AnUnknownObjectiveIsInvalid`/`AnUnknownEnumFromTheAiIs502InvalidAnswerAndLogged`; 3: `NothingPersonalTravelsToTheAi`; 4:
`WithoutAProviderKeyStatusSaysNoProviderKeyAndEveryAiRouteIs422`; 5: `EachCallIsInTheLogAndInTheAudit`), el `Up` revisado, ninguna
escritura en `wms.tasks` ni en propuestas desde las rutas de IA, ningún log con la clave o el contenido, y los desvíos DV-1 a DV-20 nombrados
para el comentario de cierre (DV-2, DV-4 y DV-6 primero), con la tarjeta `[frontend]` <https://trello.com/c/gt3Z7bJd> y la lista de spec §11.
