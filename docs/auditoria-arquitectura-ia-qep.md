# Auditoría de la arquitectura de IA de QEP (estado actual)

| | |
|---|---|
| Fecha | 2026-12-13 |
| Backend | `qep-backend`, rama `develop`, commit `a74967335` |
| Frontend | `qep-frontend`, rama `develop`, commit `c81276c8` |
| Método | Lectura de código, configuración y documentos. No se ejecutó la aplicación ni las pruebas, y no se consultó producción. |
| Alcance no verificado | Qué módulos están encendidos en producción, qué hay detrás del colector OpenTelemetry, si las pruebas citadas pasan hoy |

Rutas: `AA` = `src/Modules/Ai/Modules.Ai.Application`, `AI` = `src/Modules/Ai/Modules.Ai.Infrastructure`, `BC` = `src/Bootstrapper/Copilot`.

---

## 1. Resumen ejecutivo

La implementación es **más madura de lo que sugiere la premisa de "Copilot básico con Tool Calling"**. Hay un módulo `Ai` propio, con capas verificadas, puerto multiproveedor (Anthropic y OpenAI), cola asíncrona durable, ledger de consumo y de herramientas, y dos productos sobre el mismo bucle:

1. **Copiloto interno**: de solo lectura, con los permisos del usuario, 22 herramientas.
2. **Agente de atención al cliente** (WhatsApp e Instagram): configurable y versionado por tenant, 9 herramientas, 4 de ellas de escritura, delegable desde el motor de chatbots.

Además existe un puerto de análisis estructurado que hoy consume WMS.

**No existe** RAG, embeddings, streaming, memoria de largo plazo, multiagente, MCP de producto, evaluación continua, costo en dinero ni feedback de usuario.

**Estado de uso:** según `docs/estado.md:175` falta la prueba manual de los agentes y el copiloto está apagado. Los módulos `ai` y `copilot` no vienen encendidos en tenants nuevos (`Modules.Tenancy.Domain/TenantModuleKey.cs:144-145`). Es código construido, sin validación con usuarios reales.

**Principales riesgos:**
- El agente de cara al cliente no tiene tope de gasto por tenant.
- Las escrituras de agenda se confirman solo por instrucción de prompt.
- La respuesta al cliente no se neutraliza.
- Salen datos personales al proveedor sin redacción.

No se encontró fuga entre tenants en los caminos revisados.

**Correcciones a las premisas del encargo:**
- El backend **no usa MediatR**: tiene CQ propio (`IRequestDispatcher`, `IQuery`, `ICommand`).
- No se encontraron herramientas de ERP contable, WMS, Help Desk, Booking distinto de la Agenda, ni LMS.

---

## 2. Inventario de componentes de IA

| Componente | Ubicación | Estado |
|---|---|---|
| Puerto de modelo neutral (`IAiModelClient`, resolver) | `AA/ModelClient.cs:10-139` | Implementado |
| Adaptador Anthropic (SDK oficial 13.3.0) | `AI/Model/Anthropic/ClaudeModelClient.cs` | Implementado |
| Adaptador OpenAI (`HttpClient`, Responses API) | `AI/Model/OpenAi/OpenAiModelClient.cs` | Implementado |
| Catálogo curado de modelos | `src/Api/appsettings.json:90-157` | Implementado (estático) |
| Bucle de tool calling acotado | `AA/ModelToolLoop.cs` | Implementado |
| Copiloto (handlers, turno, prompt) | `AA/CopilotThreads.cs`, `CopilotTurnRunner.cs`, `CopilotPromptBuilder.cs` | Implementado, apagado |
| Ejecutor y herramientas del copiloto | `BC/*` | Implementado |
| Agente de atención (turno, prompt, herramientas) | `AA/AgentTurnRunner.cs`, `AgentPromptBuilder.cs`, `AgentTools.cs`, `AgentSchedulingTools.cs` | Implementado, sin prueba manual |
| Delegación desde chatbots | `Modules.Automations` (`AiAgentNode`), `AA/AgentBlockReturn.cs`, `Bootstrapper/AiDelegationSweep.cs` | Implementado |
| Playground con escrituras simuladas | `AA/AgentTests.cs` | Implementado |
| Análisis estructurado para otros módulos | `AA/StructuredAnalysis.cs`, `Bootstrapper/WmsAiAnalyst.cs` | Implementado (en `develop`) |
| Cola de trabajos y workers | tabla `ai.model_jobs`, `AiModelWorker`, `AiInboxWorker` | Implementado |
| Ledger de consumo y de herramientas | `ai.usage_records`, `ai.tool_calls` (`AI/Persistence/AiRunModel.cs:245-295`) | Implementado |
| Credenciales BYOK cifradas | `Modules.Integrations` (AES-GCM), `Bootstrapper/AiProviderCredentials.cs` | Implementado |
| Evaluación offline | `tests/Modules/Ai/Modules.Ai.Eval` | Parcial |
| UI copiloto y agentes | `qep-frontend`: `features/copilot`, `features/ai-agents` | Implementado |
| RAG, embeddings, base vectorial | — | Ausente |
| MCP de producto, multiagente | — | Ausente |

---

## 3. Arquitectura actual (AS-IS)

**Capas.** `Modules.Ai` sigue `Domain → Application → Infrastructure → Api`. `Application` solo referencia `Tenancy.Application` y BuildingBlocks. El SDK de Anthropic está encerrado en `Infrastructure`.

**Aislamiento de dominios.** El módulo `Ai` no conoce a los demás módulos de negocio. Declara puertos y `Bootstrapper` los adapta (19 archivos consumen `Ai`). No hay dependencias circulares a nivel de proyecto. Lo verifica `tests/ArchitectureTests/ArchitectureTests/AiLayerTests.cs`.

**Ejecución asíncrona.** El HTTP nunca llama al modelo: encola un trabajo en PostgreSQL y un worker lo reclama con `SKIP LOCKED` y lease. El frontend sondea.

**Dos registros de herramientas distintos.** `ICopilotTool` en Bootstrapper e `IAgentTool` en `AI`, con contratos y modelos de autorización diferentes. Comparten el bucle y el formato neutral `AiToolDefinition`.

**Modularidad.** Es compatible con el monolito modular. El costo es que cada capacidad nueva de IA sobre un dominio se escribe en `Bootstrapper`, no en el módulo dueño, así que ese composition root crece con cada herramienta.

**Componentes reutilizables hoy:** puerto de modelo, `ModelToolLoop`, ledger de uso y herramientas, cola `ai.model_jobs` e `IAiStructuredAnalysis`.

---

## 4. Diagrama de componentes

```mermaid
flowchart LR
  subgraph FE["qep-frontend (React)"]
    CP["features/copilot"]
    AG["features/ai-agents"]
  end

  subgraph API["qep-backend (monolito modular)"]
    EP["Ai.Api: AiEndpoints"]
    subgraph APP["Ai.Application"]
      H["Handlers y CopilotAsking"]
      JP["Procesadores de trabajos"]
      RUN["CopilotTurnRunner / AgentTurnRunner"]
      LOOP["ModelToolLoop"]
      SA["StructuredAnalysis"]
      AT["IAgentTool"]
    end
    subgraph INF["Ai.Infrastructure"]
      W["AiModelWorker / AiInboxWorker"]
      CL["ClaudeModelClient"]
      OA["OpenAiModelClient"]
    end
    subgraph BOOT["Bootstrapper (adaptadores)"]
      CT["CopilotToolExecutor + 22 ICopilotTool"]
      AD["AiAgentSources, AiScheduling, AiQuotationDrafts, AiConversations"]
      CR["AiProviderCredentials"]
      WMS["WmsAiAnalyst"]
    end
    MOD["Módulos: Orders, Quotations, Customers, Catalog, Reporting, Loans, ServiceContracts, Messaging, Scheduling"]
    AUT["Automations: AiAgentNode"]
    INT["Integrations: secretos AES-GCM"]
  end

  DB[("PostgreSQL: esquema ai")]
  ANT["Anthropic API"]
  OPA["OpenAI API"]
  WA["WhatsApp / Instagram"]

  CP --> EP
  AG --> EP
  EP --> H --> DB
  W --> JP --> RUN --> LOOP
  LOOP --> CL --> ANT
  LOOP --> OA --> OPA
  LOOP --> CT
  LOOP --> AT
  CT --> MOD
  AT --> AD --> MOD
  LOOP --> DB
  WMS --> SA --> CL
  SA --> OA
  CR --> INT
  LOOP -.-> CR
  WA --> W
  AUT --> AD
```

---

## 5. Diagramas de secuencia

### 5.1 Copiloto

```mermaid
sequenceDiagram
  actor U as Usuario
  participant R as React (features/copilot)
  participant API as AiEndpoints
  participant H as CopilotAsking
  participant DB as PostgreSQL
  participant W as AiModelWorker
  participant P as CopilotJobProcessor
  participant L as ModelToolLoop
  participant T as CopilotToolExecutor
  participant Q as Query del módulo
  participant LLM as Anthropic / OpenAI

  R->>API: GET /ai/copilot/status
  API-->>R: available, reason, tools
  U->>R: Pregunta
  R->>API: POST /ai/copilot/threads[/{id}/messages]
  API->>H: valida permiso, módulo, hilo propio, límites, presupuesto, credencial
  H->>DB: pg_advisory_xact_lock + mensaje + respuesta Pending + ModelJob
  API-->>R: 201/202 pending
  loop sondeo 1 s (10 s), luego 2 s
    R->>API: GET /threads/{id}
    API-->>R: pending, progress
  end
  W->>DB: reclama trabajo (SKIP LOCKED, lease 3 min)
  W->>P: procesa
  P->>T: ListAvailableAsync (permiso y módulo)
  P->>L: prompt + historial + herramientas
  loop máx. 8 llamadas al modelo y 12 a herramientas, 120 s
    L->>LLM: request (sin streaming)
    LLM-->>L: tool_use
    L->>DB: usage_records, progress
    L->>T: ejecutar
    T->>T: revalida permisos, DelegatedExecutionContext
    T->>Q: misma IQuery del endpoint
    Q-->>T: datos
    T-->>L: JSON + refs
    L->>DB: tool_calls
    L->>LLM: tool_result
  end
  LLM-->>L: answer / cannot_answer
  L->>P: valida citas, neutraliza enlaces
  P->>DB: RememberResult, luego Done o Failed
  R->>API: GET /threads/{id}
  API-->>R: respuesta + citas
  R-->>U: markdown restringido + chips de citas
```

Detalle del frontend: `_authenticated.tsx` → `CopilotPanelHost` → `useCopilotAccess` → `useCopilotSend` → `useCopilotThread`. Ante fallo: `describeCopilotFailure` y `POST .../messages/{id}/retry`.

### 5.2 Agente de atención al cliente

```mermaid
sequenceDiagram
  actor C as Cliente
  participant M as Messaging
  participant I as AiInboxWorker
  participant J as AgentSessionJobProcessor
  participant L as ModelToolLoop
  participant S as Adaptadores (Bootstrapper)
  participant LLM as Proveedor

  C->>M: Mensaje entrante
  M->>I: automation_inbox (bot_kind = 2)
  I->>J: sesión y trabajo (debounce 2 s)
  J->>L: versión publicada del agente + turnos de la sesión
  loop máx. 6 llamadas al modelo y 8 a herramientas
    L->>LLM: request
    LLM-->>L: tool_use
    L->>S: herramienta (tenant y cliente salen del trabajo)
    S-->>L: resultado
  end
  LLM-->>L: send_reply / handoff_to_human / finish_objective
  L->>J: resultado guardado antes de enviar
  J->>M: respuesta o traspaso
  M->>C: Mensaje
```

---

## 6. Inventario de herramientas

**37 declaradas:** 22 de lectura del copiloto, 2 finales del copiloto, 9 del agente, 3 finales del agente y 1 de análisis estructurado. Las gemelas simuladas del playground reutilizan nombre y contrato. Estado de todas: implementadas y registradas, no probadas en ejecución durante esta auditoría.

Parámetros comunes: `P` = `from`, `to` (rango máximo 400 días). `pg` = `page` (20 filas). `?` = admite nulo.

### 6.1 Copiloto (todas de lectura)

| Herramienta | Módulo | Descripción | Parámetros | Permiso | Ruta |
|---|---|---|---|---|---|
| `get_orders_summary` | Reporting | Totales de ventas | P, advisorId?, clientId?, paymentStatus?, source? | OrdersRead (reporting) | `BC/CopilotReportTools.cs:163` |
| `list_orders_report` | Reporting | Lista de pedidos | P, advisorId?, clientId?, paymentStatus?, source?, pg | OrdersRead (reporting) | `:192` |
| `get_quotations_summary` | Reporting | Totales de cotizaciones | P, advisorId?, clientId?, status? | QuotationRead (reporting) | `:235` |
| `list_quotations_report` | Reporting | Lista de cotizaciones | P, advisorId?, clientId?, status?, pg | QuotationRead (reporting) | `:260` |
| `get_customers_summary` | Reporting | Cartera de clientes | P, isActive?, classificationId?, departmentId? | CustomerRead (reporting) | `:302` |
| `get_margin_summary` | Reporting | Margen bruto | P, source? | MarginRead | `:325` |
| `get_price_changes_summary` | Reporting | Cambios de precio | P, productId?, variantId?, field?, currency? | PriceChangeRead | `:346` |
| `search_orders` | Orders | Buscar pedidos | P, clientId?, advisorId?, status?, paymentStatus?, source?, orderNumber?, pg | OrderRead | `BC/CopilotDocumentTools.cs:56` |
| `get_order` | Orders | Detalle de pedido | orderId | OrderRead | `:109` |
| `search_quotations` | Quotations | Buscar cotizaciones | P, clientId?, advisorId?, status?, quotationNumber?, pg | QuotationRead | `:177` |
| `get_quotation` | Quotations | Detalle de cotización | quotationId | QuotationRead | `:225` |
| `search_customers` | Customers | Buscar clientes | search?, identificationNumber?, phone?, pg | CustomerRead | `BC/CopilotDirectoryTools.cs:38` |
| `get_customer` | Customers | Ficha con teléfono, correo y documento | customerId | CustomerRead | `:81` |
| `search_products` | Catalog | Buscar productos | search?, isActive?, pg | ProductRead | `:126` |
| `get_product` | Catalog | Detalle con hasta 50 variantes | productId | ProductRead | `:164` |
| `get_messaging_summary` | Messaging | Agregados, sin texto de mensajes | from, to, groupBy, channel? | ConversationRead | `:210` |
| `search_loans` | Loans | Buscar préstamos | status?, search?, pg | Loans.Read | `BC/CopilotFinanceTools.cs:63` |
| `get_loan` | Loans | Detalle de préstamo | loanId | Loans.Read | `:108` |
| `list_installments` | Loans | Cuotas por cobrar | search?, pg | Loans.Read | `:167` |
| `search_services` | ServiceContracts | Buscar contratos | status?, customerId?, search?, pg | ServiceContracts.Read | `:203` |
| `get_service` | ServiceContracts | Detalle de contrato | serviceId | ServiceContracts.Read | `:246` |
| `list_charges` | ServiceContracts | Cobros | status?, mine?, customerId?, search?, pg | ServiceContracts.Read | `:294` |

Finales: `answer` (`text`, `citations[]`, `AA/CopilotTurnRunner.cs:57`) y `cannot_answer` (`reason`, `text`, `:64`).

### 6.2 Agente de cara al cliente

| Herramienta | Módulo | Parámetros | Operación | Ruta |
|---|---|---|---|---|
| `search_catalog` | Catalog | query, limit (1..10) | Lectura | `AA/AgentTools.cs:142` |
| `get_order_status` | Orders (solo del cliente) | orderNumber? | Lectura | `:184` |
| `create_quotation_draft` | Quotations | lines[1..20], note? | **Escritura** | `:246`, `:412` |
| `list_bookable_services` | Scheduling | — | Lectura | `AA/AgentSchedulingTools.cs:251` |
| `check_availability` | Scheduling | serviceId, fromDate, toDate, resourceId? | Lectura | `:305` |
| `book_appointment` | Scheduling | serviceId, startsAt, resourceId?, note? | **Escritura** | `:367` |
| `list_my_appointments` | Scheduling | — | Lectura | `:427` |
| `cancel_appointment` | Scheduling | appointmentId, reason? | **Escritura** | `:487` |
| `reschedule_appointment` | Scheduling | appointmentId, startsAt, resourceId? | **Escritura** | `:574` |

Finales (`AA/AgentTurnRunner.cs:164-179`): `send_reply`, `handoff_to_human`, `finish_objective`.
Análisis: `submit_analysis` (`AA/StructuredAnalysis.cs:90,149`), una sola llamada con esquema dado por el consumidor.

### 6.3 Ejemplo real

`BC/CopilotReportTools.cs:163-190` (resumido). Es la herramienta que responde "cuántos pedidos hubo este mes":

```csharp
internal sealed class GetOrdersSummaryTool : ICopilotTool
{
    public CopilotToolContract Contract { get; } = CopilotReportTools.Contract(
        "get_orders_summary",
        "Resumen de ventas (pedidos) del período: cantidad y totales por moneda, ...",
        ReportingPermissions.OrdersRead,
        CopilotReportTools.Period,
        "... advisorId, clientId, paymentStatus, source ...");

    public async Task<CopilotToolResult> ExecuteAsync(CopilotToolCall call, CancellationToken ct)
    {
        var (from, to) = CopilotArguments.Period(call.Arguments);
        var summary = await call.Dispatcher.QueryAsync(
            new GetOrdersReportSummaryQuery(new OrdersReportFilter(call.Principal.TenantId, from, to, ...)), ct);
        return CopilotToolResult.Ok(new { scope = CopilotReportTools.ScopeOf(call), summary }, /* citas */);
    }
}
```

El `TenantId` sale del principal del hilo, nunca de un argumento del modelo.

### 6.4 Mecanismo de tool calling

| Aspecto | Comportamiento real |
|---|---|
| Registro | Lista cerrada en código, sin reflexión ni catálogo dinámico: `BC/CopilotRegistration.cs:15-21` y `AI/AiInfrastructureExtensions.cs:63-77` |
| Descubrimiento | Copiloto: filtro por permiso y módulo del miembro. Agente: flags de la versión publicada (`AgentConfig.cs:74`) |
| Entrega al modelo | `AiToolDefinition` neutral (`AA/ModelClient.cs:75`), traducida por cada adaptador. Sin `tool_choice` forzado. Se envían todas las permitidas, sin selección por relevancia |
| Modo estricto | Copiloto sin `strict` por el límite de 20 herramientas estrictas de Anthropic; finales y de escritura, con `strict` |
| Validación | Manual por herramienta (`CopilotArguments`, validadores del handler). No hay validador genérico de JSON Schema |
| Resultados | JSON. Errores como `{"error":"code"}` con `is_error`. Máximo 20 filas con `total` y `truncated`. No se vio tope global en bytes |
| Encadenamiento | Sí, secuencial dentro de `ModelToolLoop` |
| Topes | Copiloto: 8 llamadas al modelo y 12 a herramientas. Agente: 6 y 8. Superar el tope falla el trabajo completo, sin respuesta parcial |
| Escrituras | Máximo una por respuesta del modelo (`one_write_per_response`), con llaves de idempotencia |
| Autorización | Copiloto: revalida en cada llamada. Agente: capacidades fijas del principal de servicio más flags. El filtro de capacidades hoy no restringe nada; el control efectivo es el flag |
| Confirmación humana | Ningún mecanismo en código |

---

## 7. Integración con Anthropic (y OpenAI)

| Aspecto | Hallazgo |
|---|---|
| Mecanismo | SDK oficial `Anthropic` 13.3.0, Messages API beta. OpenAI por `HttpClient` a `/v1/responses` |
| Modelos Anthropic | `claude-opus-5-5` (por defecto), `claude-sonnet-5-5`, `claude-haiku-5-5`, esfuerzo `medium` |
| Modelos OpenAI | `gpt-6-luna` (por defecto), `gpt-6.1-terra`, `gpt-6.1-sol` |
| Configuración | `appsettings.json` (catálogo y límites); proveedor y modelo por versión de agente y por settings del copiloto |
| API keys | BYOK por tenant, conexiones de Integrations cifradas con AES-GCM, rotación por `keyId` y AAD. Un cliente por llamada |
| Construcción | `system` estable con `cache_control`, herramientas ordenadas, contexto volátil al final (`ClaudeModelClient.cs`, `BuildParams`) |
| Parámetros | 16.000 tokens de salida, 45 s por llamada, 120 s por trabajo. Sin temperatura |
| Respuesta | Tipada; `refusal` y `max_tokens` son excepciones con consumo adjunto; bloques opacos (thinking) reenviados intactos |
| Reintentos | `MaxRetries = 0` en el SDK. Reintenta el worker (4 intentos, 10 reclamos), respetando `retry-after` |
| Errores de cuenta | Clave rechazada o sin saldo marcan la conexión `NeedsAttention` |
| Respaldo | Solo fallback server-side de Anthropic por rechazo (Opus y Sonnet). Nunca se cae al otro proveedor (decisión deliberada) |
| Streaming | **No existe** (decisión explícita) |
| Circuit breaker | No se encontró |

**¿Se puede sumar Gemini u otro sin tocar la lógica de negocio?** Sí en el bucle y los dominios: basta un adaptador de `IAiModelClient` y su registro. También hay que sumarlo a `AiProviders.All`, al catálogo curado y, previsiblemente, a Integrations (no verificado) y a las restricciones de base de datos de proveedor.

---

## 8. Seguridad y multi-tenancy

### 8.1 Controles verificados

- **Tenant:** el principal de cada herramienta sale del hilo o del trabajo, nunca del modelo.
- **Permisos:** `BC/CopilotToolExecutor.cs:80-150` revalida permiso y módulo en cada llamada, en un scope con `DelegatedExecutionContext`, y despacha la misma consulta del endpoint.
- **Solo lectura:** `ArchitectureTests` lee el IL y prohíbe comandos, Integrations y consultas de operador en las herramientas del copiloto.
- **Conversaciones:** filtradas por `tenant_id` y `user_id` (`CopilotRepository.cs:18,35`).
- **Agente:** `get_order_status` filtra por tenant y cliente de la conversación; el borrador de cotización toma cliente, asesor y cuenta de la configuración.
- **Secretos y egress:** clientes HTTP de IA sin redirecciones ni loggers; OpenAI con `store: false`; política anti-SSRF en APIs externas.
- **Salida:** enlaces neutralizados en el copiloto; el frontend usa un parser de markdown sin HTML, enlaces ni imágenes; las citas navegan a una lista cerrada de rutas.
- **Pruebas:** `CopilotSecurityTests` (dos tenants, permiso retirado, miembro desactivado, inyección por nombre) y pruebas de no filtración de claves y texto.

### 8.2 Prompt injection

El texto del cliente viaja solo como turno de usuario y los contextos delimitados van sin `<>`. La regla "los resultados de herramientas son datos" es una instrucción de prompt. No hay clasificador, moderación ni filtro de entrada. La defensa real es la **limitación de capacidades**, que es sólida en el copiloto y parcial en el agente.

### 8.3 Riesgos

| # | Riesgo y escenario | Evidencia | Estado | Severidad |
|---|---|---|---|---|
| R1 | **Gasto sin tope en el agente.** Inundar un WhatsApp consume la clave del tenant. `MonthlyTokenBudget` y los límites por hora y día son solo del copiloto | `AA/CopilotThreads.cs:157-175`; el agente solo tiene topes por sesión y turno | Confirmado (ausencia) | Alta |
| R2 | **Escrituras de agenda sin confirmación en código.** Un modelo confundido o inducido cancela o reprograma sin el "sí" del cliente. Mitigado: solo citas propias, una escritura por respuesta, reglas de plazo del dominio | `AA/AgentSchedulingTools.cs:346,472`; `AgentPromptBuilder.cs:127` | Confirmado | Media |
| R3 | **La respuesta al cliente no se neutraliza.** Una FAQ, descripción de catálogo o inducción puede hacer que el negocio envíe un enlace malicioso | `Neutralize` solo en `CopilotTurnRunner.cs:151,173` y `StructuredAnalysis.cs:304` | Ausencia confirmada; explotación plausible | Media |
| R4 | **Datos personales al proveedor sin redacción** ni minimización configurable: historial del cliente; teléfono, correo y documento en `get_customer` | `BC/CopilotDirectoryTools.cs:81-114` | Confirmado; impacto legal (Ley 1581) por validar | Media |
| R5 | **Trazas del agente sin retención por antigüedad.** `tool_calls` y trabajos del agente se borran al eliminar el cliente o el tenant, no por tiempo | `CopilotRepository.cs:126-183`, `AiTenantDataPurger.cs:41-63` | Confirmado en `ai.*` | Media |
| R6 | **Inyección indirecta en el copiloto** por notas o nombres de terceros: puede sesgar cifras o instrucciones al empleado, no escribir | `CopilotPromptBuilder.cs:37` | Plausible | Baja |
| R7 | **La autorización del copiloto no pasa por la política del endpoint.** Depende del permiso declarado en el contrato y de la guarda del handler | `CopilotToolExecutor.cs:135,153` | Plausible (diseño) | Baja |
| R8 | **Identidad del cliente = vínculo de la conversación.** Número reasignado o mal vinculado expone pedidos y citas de otra persona | `Bootstrapper/AiAgentSources.cs:45-62` | Plausible | Baja |
| R9 | Límites y presupuesto se comprueban antes de encolar; concurrencia puede excederlos | `CopilotThreads.cs:157-175` | Plausible | Baja |
| R10 | El `system` del agente (instrucciones, FAQ) es extraíble; solo lo protege una instrucción | `AgentPromptBuilder.cs:146-165` | Plausible | Baja |

---

## 9. Memoria y contexto

| Aspecto | Estado |
|---|---|
| Persistencia de conversaciones | Implementada: `ai.copilot_threads`, `copilot_messages` |
| Contexto entre sesiones | El hilo se conserva; no hay memoria entre hilos |
| Límite de contexto | Copiloto: 20 mensajes. Agente: 30 turnos. `MaxContextTokens` sin valor por defecto |
| Qué se reenvía | Solo texto de mensajes `Done`; no viajan citas ni resultados de herramientas anteriores |
| Resumen automático | Ausente |
| Memoria persistente por usuario, cliente o módulo | Ausente. Solo hay instrucciones estáticas del tenant |
| Memoria del agente | Acotada a la sesión (se abandona a las 24 h) |
| Retención | Hilos 7 a 365 días (90 por defecto); `tool_calls` del copiloto 30 días |

Limitación: la estimación de contexto (4 caracteres por token) no cuenta `system`, herramientas ni resultados. Como los resultados viejos no se reenvían, una pregunta de seguimiento obliga a consultar de nuevo.

---

## 10. Estado de RAG

**No existe (nivel 0).** Búsquedas sin resultados de uso de `pgvector`, `embedding`, `qdrant`, `pinecone`, `weaviate`, `rerank`, `SemanticKernel`, `Microsoft.Extensions.AI` y `LangChain` en `src`, `tests` y `Directory.Packages.props`. Las extensiones de PostgreSQL presentes son `pg_trgm`, `unaccent`, `btree_gin` y `btree_gist`.

- Sin indexación documental, chunking, recuperación semántica ni re-ranking.
- El `tsvector` de mensajes es búsqueda léxica para la bandeja, no recuperación para el modelo.
- El "conocimiento" del agente va completo en el `system`: instrucciones (hasta 10.000 caracteres), hasta 50 FAQ y las respuestas rápidas. Es inserción directa de contexto con caché de prompt, no RAG.
- Hay citación de fuentes estructuradas (`sourceIds` del agente, `citations` del copiloto), no de documentos.
- `answerOnlyFromSources` es una instrucción no verificable, como reconoce el propio código (`AgentPromptBuilder.cs:77`).

---

## 11. Estado de Agentic AI

Es **tool calling acotado, con un agente conversacional delegado desde un motor de flujos determinista**. No es una arquitectura multiagente.

| Capacidad | Estado |
|---|---|
| Bucle de herramientas multi-paso | Implementado |
| Workflows multi-paso | Deterministas, en Automations (`Flow/FlowDefinition.cs:125`, `Engine/Effect.cs:41`) |
| Delegación flujo → agente y retorno | Implementada (`finish_objective`, `AiDelegationSweep`) |
| Human-in-the-loop | Parcial: traspaso a persona y revisión posterior del borrador. No hay aprobación previa de acciones ni respuestas |
| Agentes especializados por dominio | Ausente; la especialización es configuración por tenant |
| Coordinador, delegación entre agentes, memoria compartida | Ausente |
| Planificación explícita | Ausente |
| Agentes proactivos | Ausente: reaccionan a un mensaje o a un nodo de flujo |
| MCP en el producto | Ausente |

---

## 12. Observabilidad y LLMOps

| Aspecto | Estado |
|---|---|
| OpenTelemetry (trazas y métricas OTLP) | Implementado a nivel de plataforma (`BuildingBlocks.Observability/QepObservability.cs:62-110`) |
| Métricas de IA | Parcial: solo `qep.ai.model.calls` y `.errors`, sin tenant (`AA/AiMetrics.cs:21-30`) |
| Spans propios de IA | Ausente |
| Latencia de modelo y herramientas | Parcial: duración por herramienta en `ai.tool_calls`; sin histograma |
| Logs | Implementado: ids, códigos, stop reason y tokens; sin prompts ni respuestas |
| Tokens | Implementado en `ai.usage_records`, también en errores |
| Costo en dinero | Ausente en producción (precios solo en el eval) |
| Análisis estructurado (WMS) | No escribe en `usage_records` ni en `AiMetrics`; lo debe guardar el consumidor |
| Trazabilidad de herramientas | Implementada: argumentos, resultado, outcome, duración |
| Versionado | Parcial: versión de agente inmutable; prompts base en código sin versión en el consumo |
| Evaluación offline | Parcial: 47 casos con juez LLM, manual, gasta dinero real, sin CI. **Los casos del copiloto se validan pero no se ejecutan** |
| Feedback de usuario, alucinaciones, muestreo en producción, A/B | Ausente |
| Alertas y dashboards de IA | No encontrados en el repositorio |

Como los logs no llevan texto, el diagnóstico de una mala respuesta depende de los datos en PostgreSQL y de su retención.

---

## 13. Matriz de madurez

Escala: 0 no existe, 1 inicial, 2 funcional, 3 estructurada, 4 empresarial, 5 optimizada y gobernada.

| Dimensión | Nivel | Justificación |
|---|---|---|
| Integración LLM | **3** | Puerto neutral, dos proveedores, errores tipados, reintentos durables, BYOK cifrado. Sin streaming, circuit breaker ni gateway |
| Copilot | **2** | Completo en backend y frontend, pero apagado, sin evaluación ejecutada ni usuarios reales |
| Tool Calling | **3** | Registro cerrado, autorización por llamada, topes, auditoría. Dos registros distintos, validación manual, sin selección de herramientas |
| Gestión de contexto | **2** | Caché de prompt y topes por turnos; sin presupuesto real de tokens ni resumen |
| Memoria | **1** | Solo historial persistido |
| RAG | **0** | No existe |
| Sistemas multiagente | **0** | Un agente por conversación; la delegación es desde un flujo |
| Seguridad | **3** | Capacidades mínimas, secretos cifrados, pruebas de arquitectura y de fuga. Faltan R1 a R5 |
| Multi-tenancy | **4** | Tenant desde el contexto, revalidación por llamada, datos y claves por tenant, purga. Probado en código, sin verificación independiente en ejecución |
| Observabilidad | **2** | Ledger rico en base de datos; métricas operativas mínimas |
| Evaluación de IA | **1** | Runner offline manual y parcial |
| LLMOps | **1** | Versionado de agente y catálogo curado; sin pipeline, canary ni regresión automática |
| Gobernanza | **2** | Auditoría de ciclo de vida, retención del copiloto, decisiones documentadas. Sin política de datos al proveedor, presupuesto del agente ni aviso de IA al cliente definido |

---

## 14. Riesgos y limitaciones

**De seguridad:** tabla R1 a R10 (§8.3).

**Operativos:**
- Sin streaming, la espera percibida puede llegar a 120 s.
- Superar el tope de herramientas descarta toda la respuesta.
- Un error del proveedor termina en traspaso o fallo; no hay respaldo entre proveedores (decisión deliberada).
- La calidad no se mide: un cambio de modelo o de prompt no tiene red de regresión automática.
- Trabajos, sondeo y trazas viven en PostgreSQL; su comportamiento con carga alta no está medido.

**De producto:** la cobertura es de CRM y comercial, finanzas menores y agenda. WMS, Help Desk, Compras, RRHH, nómina y Pipeline no tienen herramientas.

**De la auditoría:** nada se ejecutó; la configuración real de producción no se verificó.

---

## 15. Fortalezas

1. Puerto de modelo sin dependencia de SDK en `Application`.
2. El copiloto reutiliza las mismas consultas y reglas de autorización de la API, sin un camino paralelo de acceso a datos.
3. La condición de solo lectura se verifica automáticamente sobre el IL.
4. El tenant y el cliente nunca salen de argumentos del modelo.
5. Ejecución durable: la respuesta pagada se guarda antes del commit y las escrituras son idempotentes.
6. Consumo registrado por tenant, agente, miembro, modelo y caché, incluso en errores.
7. Secretos BYOK cifrados y pruebas de no filtración.
8. Frontera de módulos verificada por `ArchitectureTests`.
9. Frontend sin SDK ni claves de LLM, con render restringido.

---

## 16. Deuda técnica

| # | Deuda |
|---|---|
| D1 | Dos abstracciones de herramienta (`ICopilotTool`, `IAgentTool`) sin metadatos comunes |
| D2 | El esquema de argumentos se escribe como texto JSON y la validación aparte, a mano: pueden divergir |
| D3 | El filtro de capacidades del agente no restringe nada |
| D4 | Los adaptadores de IA se acumulan en `Bootstrapper` |
| D5 | `AiLayerTests.NoLayerReferencesAnotherBusinessModule` enumera prefijos; módulos nuevos pueden quedar sin cubrir en `Domain`, `Infrastructure` y `Api` |
| D6 | El análisis estructurado queda fuera del ledger y de las métricas de IA |
| D7 | Prompts base en código sin identificador de versión en el consumo |
| D8 | Casos de evaluación del copiloto sin ejecutor |
| D9 | `RetryCopilotMessageHandler` no toma el candado de preguntas; no se verificó que la concurrencia del hilo cubra dos reintentos paralelos |
| D10 | `MaxContextTokens` sin valor y sin tope en bytes para resultados de herramientas |

---

## 17. Preguntas que requieren validación humana

1. ¿Los módulos `ai` y `copilot` están encendidos para algún tenant en producción?
2. ¿Hay base legal, aviso y contrato de tratamiento para enviar datos personales a Anthropic y OpenAI (Ley 1581, transferencia internacional)?
3. ¿Se informa al cliente final de que contesta una IA? (pendiente en `docs/estado.md`)
4. ¿Es aceptable que el agente gaste sin tope porque la clave es del tenant?
5. ¿BYOK es definitivo, o la plataforma revenderá consumo de IA? Cambia costos, facturación y la necesidad de un gateway.
6. ¿Qué retención deben tener las trazas del agente?
7. ¿Qué acciones exigen confirmación dura (botón o mensaje verificado)?
8. ¿Quién puede ver la actividad de los agentes?
9. ¿Hay presupuesto aprobado para correr el eval con modelos reales?
10. ¿Qué conocimiento documental necesitan los tenants y en qué volumen? Sin esa respuesta no se puede justificar RAG.

---

## 18. Recomendaciones preliminares (no implementadas)

### 18.1 Antes de cualquier evolución arquitectónica

El sistema no se ha validado con uso real. El mayor retorno está en: prueba manual, piloto del copiloto con uno o dos tenants (ya decidido por el owner), presupuesto de tokens para el agente (R1), confirmación en código para escrituras (R2), neutralización de salida (R3) y ejecutar el eval del copiloto. Todo cabe en el módulo actual.

### 18.2 Evaluación de opciones

| Opción | Problema que resuelve | Beneficio | Complejidad | Dependencias | ¿Necesaria? |
|---|---|---|---|---|---|
| **AI Governance** (política de datos, presupuestos, confirmaciones, aviso de IA, retención) | R1, R2, R4, R5 | Riesgo legal y de costo controlado | Baja a media | Decisiones del owner | **Sí, ya** |
| **AI Observability** (histogramas, tokens y costo por tenant en métricas, spans, alertas, feedback) | Operación a ciegas; calidad no visible | Diagnóstico y control de costo | Baja a media | OTel existente, tabla de precios | **Sí, corto plazo** |
| **LLMOps mínimo** (eval del copiloto y del agente en una corrida programada, versión de prompt en el consumo) | Sin regresión ante cambios de modelo o prompt | Cambiar de modelo con evidencia | Media | Presupuesto de eval, casos reales | **Sí, antes de ampliar** |
| **Tool Registry** (contrato único: módulo, permiso, lectura o escritura, confirmación, esquema tipado) | D1, D2, D3 | Cada módulo aporta herramientas con reglas uniformes | Media | Ninguna externa | **Sí, antes de sumar módulos**. En código, no dinámico |
| **Abstracción multiproveedor** | Ya existe | — | — | — | **No hace falta construirla.** Sumar proveedores solo ante demanda |
| **AI Gateway** separado | Centralizar claves, cuotas y ruteo | Bajo hoy: el puerto y el ledger ya cumplen | Alta | Nueva pieza operativa | **No.** Reconsiderar si la plataforma revende consumo o hay varios consumidores fuera del monolito |
| **AI Orchestrator** | Coordinar flujos complejos | Bajo: Automations orquesta y `ModelToolLoop` encadena | Alta | Casos de uso que no existen | **No** por ahora |
| **Agentes especializados por dominio** | Demasiadas herramientas por request, prompts genéricos | Posible mejora de precisión y costo | Media a alta | Métricas que demuestren degradación | **No todavía.** Primero selección de herramientas por módulo y medir |
| **RAG empresarial** | Conocimiento documental que no cabe en el prompt | Respuestas sobre manuales y políticas con citas | Alta: ingesta, permisos por documento, evaluación | `pgvector`, proveedor de embeddings, Storage, demanda validada | **Condicional** a la pregunta 10. Si aplica, en PostgreSQL, sin base vectorial aparte |
| **Knowledge Layer** (FAQ y fuentes compartidas entre copiloto y agente) | El conocimiento es por agente y el copiloto no lo usa | Reutilización y un solo lugar de mantenimiento | Media | Decisión de producto | **Probable a mediano plazo**, puede empezar sin embeddings |

### 18.3 Criterio de arquitectura

Para la visión AI-Native, la base actual alcanza: un módulo `Ai` transversal con puertos, herramientas aportadas por cada dominio y un bucle común, dentro del monolito modular. No se justifica microservicios ni multiagente con la evidencia disponible. Los disparadores para reconsiderarlo serían: métricas que muestren mala selección de herramientas al crecer el catálogo, casos con objetivos que crucen dominios y no se resuelvan con flujos, o consumo de IA que exija escalar aparte de la API.
