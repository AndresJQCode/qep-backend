# `OverridePropertyName` redundantes: diseño

Tarjeta: `[backend] Quitar los OverridePropertyName redundantes (las claves de errors ya salen en camelCase)`
(<https://trello.com/c/sKEMSdb7>) · Rama: `refactor/redundant-override-property-name` · Base: `develop` `01ceaa2ba`.
Antecedente: tarjeta <https://trello.com/c/yuwe8OiS> y su spec `docs/superpowers/specs/2026-12-11-errors-map-camelcase-design.md`
(Paso 3.3, que creó esta tarjeta).

## 1. Qué y por qué

**Pedido (de la tarjeta):** `ApiExceptionHandler` normaliza a camelCase todas las claves del mapa `errors` del 422. Los
`OverridePropertyName` que sólo forzaban camelCase quedan de sobra y conviene quitarlos. Alcance: quitar **únicamente** los
que dan la misma clave sin ellos; se conservan los que cambian el nombre de verdad (otra palabra u otra ruta). Sin cambio de
contrato: las claves que salen por HTTP quedan idénticas, y eso se comprueba con pruebas.

**Lo verificado en el código (`01ceaa2ba`):**

- La normalización es `ErrorKeyCasing.ToCamelCasePath` (`src/Api/ErrorKeyCasing.cs`), aplicada en
  `src/Api/ApiExceptionHandler.cs:92` (`ValidationException`) y `:105` (`IHasFieldErrors`). Parte la clave por `.`; un segmento
  **sin ninguna minúscula** queda igual (`COP`, `Q`); a los demás les aplica `JsonNamingPolicy.CamelCase.ConvertName`, que baja
  el tramo inicial de mayúsculas y para antes del corchete (`Items[0]` → `items[0]`, `IDNumber` → `idNumber`, `[0]` igual).
- `OverridePropertyName`: 348 líneas en 88 archivos de `src/`; 19 son comentarios (`<summary>` y `//`), quedan **329 usos en
  código en 77 archivos con al menos un redundante**. Clasificación con un script sobre el Grep (cabeza `RuleFor(x => x.Ruta)`
  del encadenamiento, comparando `ToCamelCasePath(ruta)` con `ToCamelCasePath(literal)`): **≈272 redundantes** y **≈57 se
  conservan**. El número exacto lo fija la lista del guard del Paso 1.2, no el script.
- Lo que **se conserva** (no redundante), por clase:
  - *Otra ruta u otra palabra (36):* `Body.PricingMode` → `pricingMode` (Store), `Request.Export.*` → `export.*` (Automations),
    `Data.DisplayName` → `DisplayName` (Tenancy), `Phone.Value` → `Phone`, `MaxWeightKg.Value` → `MaxWeightKg` (Wms
    `EquipmentRules`), `TemplateName` → `template.name`, `Audio` → `file`, `Statuses` → `status`, `VariantIds` → `VariantId`,
    `CreditPaymentTypeId` → `creditDays`…
  - *Segmento sin minúsculas:* `SearchMessages` `Q` → `q`. Sin el override la clave HTTP sería `Q` (el normalizador no toca
    un segmento sin minúsculas), así que **cambia** y se conserva.
  - *Sin nombre por defecto:* `RuleFor(x => x)` (`ScheduledMessages` `text`, `ConversationLifecycle` `reasonName`,
    `ListSerials` `filter`), `RuleFor(x => func(x))` (`CustomerRegionRules` `RegionName`, `ProjectScopeContract` `Kind`,
    `Chatbots` `EffectiveName`), `InlineValidator<string>` sobre `text => text` (`CreateTicket` `Email`). FluentValidation no
    deduce nombre: el override es obligatorio.
  - *Nombre armado:* `$"{prefix}.heightCm"` (`CoordinadoraPackageInputValidator`), `TemplatePrefix + "name"`
    (`SendExternalTemplate`), `CustomerContactsRule.ParameterName`, `nameof(RackBlockRequest.ZoneId)` sobre `ZoneId.Value`.
- Overrides que pasan por un **helper con parámetro de nombre**: `ShopifyStores.RequiredText`/`PairedText` (`string name`),
  `UpdateStoreSettings.Text` (todas sus llamadas renombran `Body.X` → `x`: se conserva), `ChatbotRules.*` con `Keyed(rule,
  key)` (sus llamadas renombran a `export.*` o no tienen nombre: se conserva). Las de `ShopifyStores` pasan nombres que
  coinciden con el de la propiedad (`documentAttributeKey`): redundantes en la llamada.
- Un override que es **idéntico** al nombre por defecto (`ProjectScopeContract` `RuleFor(edits => edits.Project)` con
  `"Project"`) no cambia ni `PropertyName`: se quita por lectura y ninguna prueba lo puede ver.
- **Consumidores de `PropertyName` fuera de `ApiExceptionHandler`** (Grep `\.PropertyName\b` en `src/`):
  - `ImportCustomers.cs:422` copia el `PropertyName` de `ExcelCustomerRowRules` a la fila del Excel (no se normaliza) y
    `ServiceContractsImportAnalyzer.cs:68` hace lo mismo con su validador. Ninguno de los dos validadores tiene un override
    redundante (el único de Customers que aplica es `ListCustomersValidator` `isComplete`, de un query string), pero el
    guard los excluye con su motivo para que nadie los toque por la regla.
  - `SendExternalTemplate.cs:52` y `CreateService.cs:210` anteponen un prefijo al `PropertyName` de un validador interno y lo
    relanzan como `ValidationException`: el manejador normaliza por segmento, así que el prefijo no cambia el resultado.
  - `ProductVariantReferences.cs:182` y `OperatingProfileDraftValidator.cs:31` agrupan en un `IHasFieldErrors`: también pasan
    por el normalizador.
  - `AiScheduling.FieldOf` (`src/Bootstrapper/AiScheduling.cs:273`) compara con `OrdinalIgnoreCase`; Scheduling no tiene
    overrides.
  - `CopilotToolExecutor` traga la `ValidationException` (`invalid_arguments`, sin nombres); `QuotationsExportProcessor` guarda
    `exception.Message` de `QuotationListing.ParseKind`, que no tiene overrides.
  - El frontend (`DOMAIN_CODE_FIELDS`, mapas por clave) lee la clave HTTP, que no cambia.
- **Pruebas que leen `PropertyName` directo del validador** (unitarias, sin manejador): al quitar el override ven el nombre de
  FluentValidation (`ClientId`, `Vat[1]`). Son 39 archivos (lista en la sección 5). Precedente: el Bloque 3 del spec del
  2026-12-11 pasó las unitarias de Hr, Payroll y Scheduling al nombre de FluentValidation por la misma razón.
- **Efecto lateral registrado (no es contrato):** FluentValidation deriva el nombre visible del mensaje de `PropertyName`
  (`SplitPascalCase`). En una regla sin `WithMessage`, o con `{PropertyName}` en el mensaje, el texto pasa de
  `'sender Name' …` a `'Sender Name' …`. Las claves no cambian; ninguna prueba de `tests/` afirma un mensaje por defecto (Grep
  de `must not be empty`, `must be … characters`, `'<camel> <Pascal>'`: cero). `CLAUDE.md` § «Cómo se escriben los mensajes»
  marca como contrato los identificadores y códigos, no el texto. Se nombra en el comentario de cierre.

**Criterios de aceptación:**

1. Ninguna clave del mapa `errors` cambia: el snapshot de claves HTTP de todas las reglas de todos los validadores
   alcanzables (Paso 1.2), generado sobre `01ceaa2ba` antes de quitar nada, sigue idéntico al final de la rama, sin editar el
   archivo del snapshot después del Bloque 1.
2. No queda ningún override redundante: el guard (Paso 1.2) pasa en verde, y vuelve a ponerse rojo si alguien agrega uno.
3. Se conservan todos los overrides que cambian la clave (las clases de arriba) y los que no tienen nombre por defecto.
4. Las pruebas existentes que leen la clave por HTTP (integración) pasan **sin tocarlas**; las unitarias que leían
   `PropertyName` del validador pasan al nombre de FluentValidation y nada más cambia en ellas.
5. Los `<summary>` y comentarios que citan el override como la fuente de la clave camelCase se corrigen en los archivos
   tocados.

Prototipo: no aplica (sin pantalla).
Necesidad: ninguna (tarjeta de revisión técnica, derivada del Paso 3.3 del spec del 2026-12-11).
Evidencia: ninguna (refactor sin cambio de contrato; la prueba de que las claves no cambian es el snapshot del Paso 1.2).

## 2. Diseño

**Capa:** las reglas viven en `Modules.<Modulo>.Application` (validadores de FluentValidation); la guarda vive en
`tests/ArchitectureTests/`, que ya referencia `src/Api`, `src/Bootstrapper` y todos los `Application`, y que el gate corre
siempre (`scripts/TestSelection.psm1:112`). No hay migración ni cambio de contrato.

**Regla exacta de «redundante».** Un override sobre una regla es redundante si y sólo si:

1. FluentValidation deduce un nombre por defecto para la regla: `ValidatorOptions.Global.PropertyNameResolver(typeof(T),
   rule.Member, rule.Expression)` no es nulo ni vacío; y
2. `ErrorKeyCasing.ToCamelCasePath(rule.PropertyName) == ErrorKeyCasing.ToCamelCasePath(nombrePorDefecto)` (ordinal).

En una regla de colección (`RuleForEach`) el índice lo agrega FluentValidation igual con y sin override, así que la regla
sirve tal cual. Un override en un validador hijo (`SetValidator`, `ChildRules`, `Include`) también: el prefijo del padre es el
mismo con y sin override y el normalizador trabaja por segmento.

**Pieza 1 — guarda y snapshot por reflexión (`ValidationErrorKeyTests`, en `ArchitectureTests`).**

- *Recorrido:* se arma el contenedor con `CompositionRootTests.BuildPlatformServices()` (ya existe, `internal static`), se
  resuelve cada servicio `IValidator<T>` registrado (`AddValidatorsFromAssemblyContaining` de cada módulo) y se recorre
  `CreateDescriptor().Rules`: por cada `IValidationRule`, su `PropertyName`, `Member`, `Expression`, si es de colección, y sus
  `Components` cuyo `Validator` sea un `ChildValidatorAdaptor` (se baja al validador hijo; cubre `SetValidator(new X(...))`,
  `ChildRules` e `Include`). Las `DependentRules` también se recorren.
- *Cobertura cerrada:* se buscan por reflexión todos los tipos concretos que implementan `IValidator` en `Modules.*.Application`
  y `Bootstrapper`; cada uno debe quedar alcanzado por el recorrido, o construido a mano en una tabla explícita de la prueba
  (los que no están en DI o tienen parámetros no resolubles: `CoordinadoraPackageInputValidator("defaultPackage")`,
  `ExcelCustomerRowRules(CustomerFieldPolicy.Default)`…), o listado en una exclusión con su motivo. Así un validador fuera de
  DI no se salta en silencio.
- *Prueba 1, snapshot:* una línea por regla alcanzada, `<validador> | <ruta del recorrido> | <ToCamelCasePath(PropertyName)>`
  (`[]` si es de colección, `<sin nombre>` si `PropertyName` es nulo o vacío), ordenadas ordinalmente, contra
  `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`. El archivo se genera **una vez**, sobre el
  código sin tocar, y se commitea en el Bloque 1. Es la evidencia del criterio 1: si quitar un override cambiara una clave
  HTTP, cambiaría su línea.
- *Prueba 2, guarda:* lista las reglas con override redundante (regla de arriba) como `<validador>: <por defecto> → <override>`;
  falla si la lista no está vacía. Excluye `ExcelCustomerRowRules` y el validador de filas de `ServiceContractsImportAnalyzer`
  (su `PropertyName` sale por la fila del Excel, no por el manejador). No ve un override idéntico al nombre por defecto
  (`"Project"`): no cambia nada observable y se quita por lectura.
- *Prueba 3, la regla misma:* un `[Theory]` sobre validadores de juguete (`InlineValidator<T>` en la prueba) con valores
  literales: `SenderName` con `"senderName"` → redundante; con `"sender"` → no; `Q` con `"q"` → no (el segmento `Q` no se
  baja); `x => x` con `"text"` → no (sin nombre por defecto); `Data.Name` con `"name"` → no (otra ruta); `RuleForEach(Lines)`
  con `"lines"` → redundante; `Project` con `"PROJECT"` → no (segmento sin minúsculas). Fija la regla con ejemplos resueltos a
  mano, no con el normalizador.
- *Ancla:* el recorrido encuentra al menos los validadores conocidos (por ejemplo `UpdateCoordinadoraSettingsValidator`,
  `CoordinadoraPackageInputValidator` como hijo, `ListSiigoCallFailuresValidator`) y un mínimo de reglas, para que la guarda no
  pase por vacía (mismo criterio que `CompositionRootTests.MessageDiscoveryFindsTheApplicationAssemblies`).
- `ErrorKeyCasing` es `internal`: se agrega `<InternalsVisibleTo Include="ArchitectureTests" />` en `src/Api/Api.csproj`
  (precedente: `Modules.Messaging.IntegrationTests`, línea 9). La guarda usa el normalizador real, porque lo que se afirma es la
  clave que sale por HTTP.

**Pieza 2 — quitar los overrides.** Por módulo, se borra el `.OverridePropertyName("…")` de cada regla que la guarda lista
(más el `"Project"` idéntico). En los helpers con parámetro de nombre: si **todas** las llamadas pasan un nombre redundante
se quita el parámetro y el override del helper (`ShopifyStores.RequiredText`, y `PairedText` si sus dos llamadas lo son); si
hay mezcla, el parámetro pasa a opcional nulo y sólo las llamadas redundantes lo dejan de pasar, como ya hace
`ChatbotRules` (`string? key = null` y `Keyed`). Las unitarias que leían `PropertyName` pasan al nombre de FluentValidation. Los
comentarios que decían «claves del JSON (`OverridePropertyName`)» pasan a decir que las normaliza `ApiExceptionHandler`.

**Alternativas descartadas:**

- *Camino corto: quitar con el script sobre el Grep y confiar en las pruebas de integración existentes.* El gate sólo corre
  las pruebas de los archivos cambiados (`TestSelection.psm1`), así que las de integración que no se tocan no corren; y la
  mayoría de los 272 overrides no tiene una prueba HTTP que lea su clave. No da evidencia de que ninguna clave cambió, y el
  script ya se equivoca en los casos de helper, `RuleFor(x => x)` y `Q`.
- *Quitar los 347 sin distinguir.* Rompe las 36 claves que renombran y los overrides obligatorios.
- *Snapshot por pruebas HTTP de cada validador.* Exige armar una entrada inválida por regla (≈330) y contenedores; el
  descriptor de FluentValidation da lo mismo sin base ni red.
- *Guarda por texto (regex sobre `src/`) o por IL (`IlScanner`).* No resuelve la ruta del lambda ni los helpers con parámetro;
  el descriptor sí, con el mismo resolver que usa FluentValidation.
- *Copiar la regla de normalización en la prueba.* Dos copias se desalinean; la guarda usa `ErrorKeyCasing` por
  `InternalsVisibleTo`.
- *Cambiar el override por `WithName` para conservar el mensaje por defecto.* Cambia una línea por otra igual de ruidosa y
  el texto por defecto no es contrato; se registra el efecto en vez.
- *`ValidatorOptions.Global.PropertyNameResolver` en camelCase.* Ya descartado en el spec del 2026-12-11: cambia
  `PropertyName` para la importación por Excel y no cubre `IHasFieldErrors`.

Glosario: `docs/glosario.md` no tiene entrada para el mapa de errores; se usa «mapa `errors`», como el spec antecedente.

## 3. Código a imitar

- Contenedor de la plataforma en una prueba de arquitectura: `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs`
  (`BuildPlatformServices`, línea 2516; descubrimiento por reflexión sobre `Modules.*.Application.dll`, línea 2573; el ancla
  contra el «pasa por vacía»).
- Mensaje de falla que lista lo que sobra, ordenado y de una vez: `CompositionRootTests.EveryCommandAndQueryHasItsHandlerRegistered`.
- Encontrar la raíz del repo desde la prueba (para leer el snapshot): `AdvisoryLockNamespaceTests.cs:66`, o copiarlo al
  output como `Golden\**\*.json` en `tests/Modules/Payroll/Modules.Payroll.UnitTests/Modules.Payroll.UnitTests.csproj:13`.
- Parámetro de nombre opcional en un helper de reglas: `ChatbotRules.Keyed` en
  `src/Modules/Automations/Modules.Automations.Application/Chatbots.cs:135-146` (`string? key = null` en el método público, `Keyed` aplica el override sólo si hay clave).
- Validador sin overrides tras la normalización: cualquiera de Hr tras el Bloque 3 del spec del 2026-12-11.

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: el 422 lleva el mapa `errors`, el único que el formulario sabe leer; el mapeo es
  central en `src/Api/ApiExceptionHandler.cs`. BFF: las claves son las que el cliente manda.
- `CLAUDE.md` § «Specs, planes y contratos no piden aprobación»: la prueba nueva en `tests/ArchitectureTests/` dispara el aviso
  «Requiere autorización del owner: cambió una prueba de arquitectura» de `test-feature.ps1`; no bloquea, se registra en el
  cierre con su motivo (guarda contra reintroducir overrides y snapshot de claves).
- `CLAUDE.md` § Reglas duras: TDD con evidencia literal de RED y GREEN; no inventar; la autoridad es el código.
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición, nunca con `Set-Content`/`Out-File` de
  PowerShell 5.1 (mojibake); revisar `git diff --cached` sin tildes rotas. El cwd del subagente arranca en el checkout
  principal: rutas absolutas del worktree y `git status --short` también en el checkout principal tras cada tarea.
- `CLAUDE.md` § Verificación: el implementador corre build, unitarias y ArchitectureTests, e integración sólo filtrada por
  nombre; nunca el gate.
- `.claude/rules/pruebas-y-entorno-local.md`: corridas de integración con Kiri en Windows
  (`-e DOCKER_HOST=npipe://./pipe/kiri`), una a la vez.
- `.claude/rules/customers.md` (importación por Excel): el `PropertyName` de `ExcelCustomerRowRules` sale por la fila del
  Excel; no entra en la regla.
- `.claude/rules/messaging.md`, `shopify.md`, `siigo.md`, `wms.md`, `coordinadora.md`, `tenancy-y-servicios.md`,
  `automatizaciones.md`, `buyers-store.md`, `quotations-pos-catalog.md`, `ai-copiloto.md`: se abren antes de tocar su módulo;
  ninguna cita un `OverridePropertyName` (Grep), así que no cambian.
- No hay migración: la regla del `Up` no aplica.

## 5. Archivos

Producción:

- `src/Api/Api.csproj`: `InternalsVisibleTo` para `ArchitectureTests`.
- Se quitan overrides redundantes en estos 77 archivos (`Modules/<M>/Modules.<M>.Application/…`; entre paréntesis, redundantes
  según el script / los que se conservan en el archivo):
  - **Ai:** `AgentActivity.cs` (2/0), `CopilotThreads.cs` (1/0).
  - **ApiAccess:** `CreateApiKey.cs` (4/0).
  - **Automations:** `ChatbotMedia.cs` (3/0), `Chatbots.cs` (2/8).
  - **Coordinadora:** `Settings/UpdateCoordinadoraSettings.cs` (11/5), `Shipments/CoordinadoraShipmentOverridesInput.cs` (1/0),
    `Shipments/CoordinadoraShipmentWrites.cs` (2/0).
  - **Customers:** `ListCustomers.cs` (1/1).
  - **Integrations:** `CompleteWhatsAppSignup.cs` (7/0), `ConnectInstagram.cs` (2/0), `Shopify/CompleteShopifyInstall.cs` (4/0),
    `Shopify/LinkShopifyStore.cs` (1/0), `Shopify/StartShopifyInstall.cs` (4/0).
  - **Messaging:** `Campaigns.cs` (15/2), `ConversationAssignment.cs` (2/0), `ConversationLifecycle.cs` (1/1),
    `CreateMediaUploadSession.cs` (3/0), `External/SendExternalTemplate.cs` (3/2), `GetMessagingReportSummary.cs` (5/0),
    `ListConversations.cs` (8/0), `ListMessages.cs` (2/0), `OpenCustomerConversation.cs` (1/0), `QuickReplies.cs` (4/0),
    `ReplaceTemplateHeaderImage.cs` (1/0), `ResolutionReasons.cs` (1/0), `ScheduledMessageManagement.cs` (7/0),
    `ScheduledMessages.cs` (10/2), `SearchMessages.cs` (4/1), `SendAudioMessage.cs` (2/1), `SendMediaMessage.cs` (7/0),
    `SendMessage.cs` (3/0), `SendTemplateMessage.cs` (3/0), `StartConversation.cs` (3/2), `TemplateHeaderImages.cs` (3/0),
    `TemplateManagement.cs` (6/1).
  - **Notifications:** `InApp/ListInAppNotifications.cs` (2/0), `InApp/MarkAllNotificationsRead.cs` (1/0),
    `InApp/MarkResourceNotificationsRead.cs` (2/0), `Push/PushDevices.cs` (2/0).
  - **Quotations:** `ProjectScopeContract.cs` (1/1, el `"Project"` idéntico), `WhatsAppChannels.cs` (1/0).
  - **Shopify:** `ShopifyCustomLineMappings.cs` (2/0), `ShopifyOrderCorrections.cs` (12/0), `ShopifyOrderEditDecisions.cs` (2/1),
    `ShopifyOrders.cs` (2/2), `ShopifyProductImports.cs` (1/0), `ShopifySetup.cs` (9/0), `ShopifyStores.cs` (10/2 más las
    llamadas de `RequiredText`/`PairedText`), `SyncShopifyStore.cs` (1/0).
  - **Siigo:** `CallFailures/ListSiigoCallFailures.cs` (6/0), `Invoicing/IssueSiigoInvoice.cs` (3/0),
    `Invoicing/ResolveSiigoInvoice.cs` (3/0), `Invoicing/SiigoInvoiceBatches.cs` (4/0), `Invoicing/StampSiigoInvoice.cs` (1/0),
    `Products/LinkSiigoVariant.cs` (4/0), `Products/ListSiigoVariantLinks.cs` (3/0), `Products/SearchSiigoProducts.cs` (2/0),
    `Settings/AssignSiigoCompany.cs` (2/0), `Settings/UpdateSiigoDocument.cs` (6/0), `Settings/UpdateSiigoPayments.cs` (9/1),
    `Settings/UpdateSiigoSellers.cs` (6/0), `Settings/UpdateSiigoTaxes.cs` (9/0).
  - **Store:** `PublishStore.cs` (1/0), `QuotePublicCart.cs` (2/0), `UpdateStoreSettings.cs` (1/7).
  - **Tenancy:** `ChangeModuleMenuVisibility.cs` (1/0), `CopyTenantModules.cs` (4/0), `GetModuleCopyPreview.cs` (1/0),
    `RequestTenantDeletion.cs` (2/0); los comentarios «sale con la tarjeta de los OverridePropertyName» se van con el override.
  - **Wms:** `Availability/MyAvailability.cs` (5/0), `Inbound/WmsSettingsHandlers.cs` (3/0), `Productivity/MyProductivity.cs` (1/0),
    `Shifts/MyShiftExtension.cs` (2/0), `Shifts/OperatorShiftsOfDay.cs` (1/0), `Shifts/ShiftSettings.cs` (2/0),
    `Shifts/WarehouseShiftSchedules.cs` (1/0).
- **No se tocan** (sólo overrides que se conservan, o sólo comentarios): `Customers/CustomerRegionRules.cs`,
  `Support/Tickets/CreateTicket.cs`, `Tenancy/CreateMemberWorkspace.cs`, `Tenancy/UpdateMemberProfile.cs`,
  `Wms/Inventory/ListSerials.cs`, `Wms/Warehousing/EquipmentRules.cs`, `Wms/Warehousing/Layout/LayoutQueries.cs`,
  `Wms/Warehousing/Layout/RackBlockHandlers.cs`, `Identity/PasswordRegistration.cs`, `Identity/PasswordReset.cs`,
  `src/Api/ErrorKeyCasing.cs`.

Pruebas:

- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeyTests.cs` (nuevo): recorrido, snapshot, guarda, la regla con
  validadores de juguete y el ancla.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` (nuevo): claves HTTP de todas las reglas sobre
  `01ceaa2ba`; no se edita después del Bloque 1.
- `tests/ArchitectureTests/ArchitectureTests/ArchitectureTests.csproj`: sólo si el snapshot se copia al output (alternativa a
  leerlo desde la raíz del repo).
- Unitarias que leen `PropertyName` del validador y pasan al nombre de FluentValidation (39 archivos, Grep de cada literal
  quitado junto a `PropertyName` en `tests/Modules/<M>`):
  - Ai: `AgentActivityHandlersTests`, `CopilotThreadsHandlersTests`.
  - Automations: `ChatbotMediaHandlersTests`.
  - Integrations: `CompleteShopifyInstallHandlerTests`, `CompleteWhatsAppSignupHandlerTests`, `ConnectInstagramHandlerTests`,
    `StartShopifyInstallHandlerTests`.
  - Messaging: `CampaignHandlersTests`, `CampaignValidatorsTests`, `CreateScheduledMessageHandlerTests`,
    `CreateScheduledMessageValidatorTests`, `CreateScheduledVoiceNoteHandlerTests`, `CreateTemplateCommandValidatorTests`,
    `OpenCustomerConversationHandlerTests`, `QuickReplyOrderTests`, `QuickReplyValidatorsTests`,
    `ReplaceTemplateHeaderImageTests`, `ScheduledMessageManagementTests`, `SendAudioMessageValidatorTests`,
    `SendMediaMessageHandlerTests`, `SendMediaMessageValidatorTests`, `SendMessageHandlerTests`, `SendMessageValidatorTests`,
    `TemplateHeaderImageSessionTests`, y `Modules.Messaging.IntegrationTests/MessagingReportSessionRowsTests` (línea 181, lee
    el validador, no HTTP).
  - Notifications: `MarkResourceReadValidatorTests`.
  - Shopify: `ShopifyProductImportHandlersTests`, `ShopifySetupCompanyHandlerTests`, `ShopifyStoreHandlersTests`.
  - Siigo: `SiigoSettingsNullElementValidatorTests`, `UpdateSiigoDocumentValidatorTests`.
  - Store: `UpdateStoreSettingsValidatorTests`.
  - Tenancy: `ChangeModuleMenuVisibilityHandlerTests`, `GetModuleCopyPreviewHandlerTests`, `RequestTenantDeletionHandlerTests`.
  - Wms: `Productivity/GetMyProductivityValidatorTests`, `Shifts/ExtendMyShiftHandlerTests`,
    `Shifts/ListOperatorShiftsHandlerTests`, `Shifts/ShiftSettingsTests`.

  La lista se cierra con la corrida: tras quitar los overrides de un módulo se corren **todas** sus unitarias; un archivo que
  falle fuera de la lista sólo se ajusta si la falla es una aserción de `PropertyName` sobre un override quitado, y se nombra
  en el comentario de cierre. Cualquier otra falla detiene el bloque.
- **No se tocan** las pruebas de integración que leen la clave por HTTP (criterio 4).

Documentación: ninguna fuera del código. README (línea 1324) y `.claude/rules/` ya describen la normalización y no citan
`OverridePropertyName`. `docs/estado.md` no se toca en la rama.

## 6. Pasos

Dos bloques, un implementador por bloque, un commit por tarea. El implementador nunca corre `.\scripts\test-feature.ps1`;
filtra la integración por nombre. Commits con las líneas `Session:` y `Co-Authored-By:` que le pase quien lo lanza.

### Bloque 1 — la red: snapshot y guarda (criterios 1 y 2, antes de tocar un validador)

1.1. **RED de la regla:** `ValidationErrorKeyTests.TheGuardFlagsOnlyOverridesThatChangeNothingOverHttp` (`[Theory]` de la
sección 2, Prueba 3) con validadores de juguete; RED por compilación (el helper de la guarda no existe; sin
`InternalsVisibleTo`, `ErrorKeyCasing` tampoco se ve). Evidencia: salida del build. GREEN: `InternalsVisibleTo` en
`src/Api/Api.csproj` y el helper que decide «redundante». Commit `test(architecture): rule for redundant OverridePropertyName`.

1.2. **Snapshot y guarda sobre el código real:**
   - `EveryValidatorRuleKeepsItsHttpKey`: RED porque `ValidationErrorKeys.snapshot.txt` no existe (la falla escribe el
     `actual` y lo nombra). Se genera el snapshot **desde `01ceaa2ba` sin cambios en `src/` salvo `Api.csproj`** y se commitea:
     GREEN.
   - `EveryReachableValidatorIsCoveredOrExcluded` y el ancla `TheWalkFindsTheKnownValidators`: GREEN tras completar la tabla
     de validadores construidos a mano y las exclusiones con motivo.
   - `NoValidatorOverridesAPropertyNameOnlyToCamelCaseIt`: **queda RED** al cerrar el bloque, y su mensaje es la lista exacta
     de redundantes (validador, nombre por defecto, override). Se copia el número y la lista por módulo al comentario de
     avance de la tarjeta; ese número reemplaza al ≈272 del script.
   Correr `dotnet test tests/ArchitectureTests/ArchitectureTests/ArchitectureTests.csproj --filter
   "FullyQualifiedName~ValidationErrorKeyTests"` (sin contenedores). Commit `test(architecture): snapshot of 422 errors keys and
   guard against redundant overrides`.

Revisión del bloque (una): que el snapshot cubra los 77 archivos de la sección 5 (cada validador tocado aparece) y que la
regla de 1.1 coincida con la sección 2.

### Bloque 2 — quitar los redundantes, por módulo (criterios 2 a 5)

Para cada módulo, en este orden: Siigo, Messaging, Shopify, Integrations, Wms, Coordinadora, Tenancy, Notifications,
Automations, ApiAccess, Store, Ai, Quotations, Customers.

2.N.a. **RED:** en las unitarias del módulo (lista de la sección 5), cambiar las aserciones de `PropertyName` de los overrides
que la guarda lista al nombre de FluentValidation (`"clientId"` → `"ClientId"`, `["vat[1]", "vat[2]"]` → `["Vat[1]",
"Vat[2]"]`), a mano, sin calcularlo. Correrlas filtradas: fallan porque el override sigue.
2.N.b. **GREEN:** quitar los overrides de ese módulo que la guarda lista (y el `"Project"` idéntico en Quotations); en
`ShopifyStores`, quitar o volver opcional el parámetro `name` de `RequiredText`/`PairedText` según la sección 2; corregir los
`<summary>` que citan el override. Correr: build de la solución, todas las unitarias del módulo, y
`ValidationErrorKeyTests` (el snapshot sigue verde **sin regenerarlo**; la lista de la guarda pierde ese módulo). De
integración, una prueba por módulo que lea por HTTP la clave de un validador tocado, filtrada por nombre, con Kiri y sin
tocarla (por ejemplo, Siigo `SiigoInvoiceBatchApiTests`; las demás las elige el implementador con
`grep -rn '"<clave>"' tests/Modules/<M>/*IntegrationTests`).
Commit por módulo `refactor(<modulo>): drop OverridePropertyName that only camelCased the errors key` (Siigo y Messaging
pueden ir solos; módulos chicos, agrupados).

2.Z. **Cierre del bloque:** `NoValidatorOverridesAPropertyNameOnlyToCamelCaseIt` en verde; `ValidationErrorKeyTests`
completo en verde; `git diff <sha del commit 1.2>..HEAD -- tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`
vacío (criterio 1, se pega la salida en el comentario de cierre); `git grep -c OverridePropertyName -- src` y la diferencia
contra 348 coinciden con el número de la guarda (más el `"Project"` y los comentarios corregidos).

Revisión del bloque (una), y la revisión fuerte de toda la rama al final.

**Cobertura:** criterio 1 → 1.2 (snapshot) y 2.Z (diff vacío); criterio 2 → 1.2 (guarda RED) y 2.Z (guarda GREEN); criterio 3
→ 1.1 (la regla) y el snapshot; criterio 4 → 2.N.a/b y las de integración sin tocar; criterio 5 → 2.N.b. Evidencia: ninguna.

**Al cerrar (sesión que cierra):** el comentario de cierre nombra el aviso de `tests/ArchitectureTests/` con su motivo, el
efecto lateral sobre los mensajes por defecto (sección 1), el número final de overrides quitados y conservados, y el diff vacío
del snapshot.

## 7. Atajos prohibidos

- Regenerar o editar `ValidationErrorKeys.snapshot.txt` después del Bloque 1, por cualquier motivo. Si el snapshot se pone
  rojo en el Bloque 2, se quitó un override que no era redundante: se repone.
- Quitar overrides con el script del Grep o por búsqueda y reemplazo sin la lista de la guarda.
- Quitar un override que renombra (otra ruta u otra palabra), uno sobre `RuleFor(x => x)` o `func(x)`, el `"q"` de
  `SearchMessages`, o los de `ExcelCustomerRowRules` y del validador de filas de ServiceContracts.
- Copiar la normalización en la prueba en vez de usar `ErrorKeyCasing`, o calcular el valor esperado de la Prueba 3 con el
  normalizador.
- Excluir de la guarda o del snapshot un validador para que pase, sin motivo escrito en la exclusión.
- Comparar sin mayúsculas en las unitarias para que pasen con las dos formas, o borrar una aserción de `PropertyName` en vez
  de pasarla al nombre de FluentValidation.
- Tocar una prueba de integración que lee la clave por HTTP: tiene que pasar sin cambios.
- `ValidatorOptions.Global.PropertyNameResolver` o cualquier cambio de la regla global de nombres.
- Cambiar `ApiExceptionHandler` o `ErrorKeyCasing` en esta rama.

## 8. Lo que queda al criterio del implementador

- Cómo baja al validador hijo desde un `ChildValidatorAdaptor` (reflexión sobre `GetValidator` con contexto nulo para los de
  instancia fija, u otra vía), siempre que el ancla y la cobertura cerrada lo prueben.
- Si un validador registrado no se resuelve desde el contenedor de `BuildPlatformServices`, construirlo a mano en la tabla con
  dependencias de juguete (reloj fijo, catálogos vacíos) en vez de excluirlo.
- El formato exacto de cada línea del snapshot y si se lee desde la raíz del repo o se copia al output.
- El agrupado de commits de los módulos chicos del Bloque 2 y qué prueba de integración elige por módulo.
- Si `PairedText` de `ShopifyStores` pierde el parámetro o lo vuelve opcional, según lo que digan sus llamadas.
- Observación fuera de alcance, sin verificar: `UpdateCoordinadoraSettingsValidator` aplica
  `SetValidator(new CoordinadoraPackageInputValidator("defaultPackage"))` sobre `DefaultPackage` y el hijo antepone
  `defaultPackage.` en su override, así que la clave podría salir con el prefijo doble. El snapshot lo deja escrito tal como
  está; si se confirma, va en una tarjeta aparte, no en esta rama.
