# Proyectos: deuda del plan de cobro (montos en un tipo, disparador tipado y dos pruebas HTTP)

Tarjeta 681 (Trello, `[backend]`): <https://trello.com/c/7CA6aWNo>. Viene de la 631 (<https://trello.com/c/zWdaZkuD>). Rama
`chore/project-billing-plan-debt-681`, desde `develop` `d6daf5dd5`.

Risk: bajo. Es un cambio interno: ni el JSON, ni la ruta, ni los permisos, ni la base cambian. Lo que puede salir mal es que el JSON cambie sin
querer, y lo fija la prueba del paso 1.

## Qué y por qué

Copia literal de la tarjeta:

> **Pendientes:**
> 1. `pending` filtra por `ChargeId is null`, que hoy siempre es null: da siempre lo mismo que `agreed`; `ProjectChargeDto(Guid Id)` no se
>    instancia — `src/Modules/Projects/Modules.Projects.Application/ProjectBilling.cs` (`Compose`) y `ProjectBillingDtos.cs`. No se hizo porque
>    la rebanada 2 (tabla de cobros) lo usa y cambiarlo ahora contradice D-9 del spec 631; decidir si se deja hasta entonces o se simplifica a
>    `pending = agreed`.
> 2. Posible grupo de datos: `Base, TaxableBase, ExemptBase, TaxAmount, Total, ChargeId` se repiten en `ProjectBillingMilestoneDto` y
>    `ProjectBillingSupportDto`, y `Compose` calcula dos veces `Base + TaxAmount`; el puerto ya los agrupa en `ProjectsBillingAmounts` —
>    `ProjectBillingDtos.cs`.
> 3. Obsesión por primitivos: `ProjectsBillingMilestone.Trigger` cruza el puerto como `string` (`milestone.Trigger.ToString()`): si Quotations
>    renombra un disparador, el contrato HTTP cambia sin error de compilación; `Closing` no aparece en ningún hito de las pruebas —
>    `src/Modules/Projects/Modules.Projects.Application/ProjectsPorts.cs`, `src/Bootstrapper/ProjectsBillingPlanSource.cs`.
> 4. La prueba HTTP `ABlankProjectIsExecutedWithoutMilestones` afirma `milestones` y `charges` pero no `allowedActions` vacío —
>    `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectBillingApiTests.cs`.
> 5. Falta una prueba de API que pida el id de un proyecto real de otro tenant con la ruta del tenant propio (hoy: tenant ajeno en la ruta →
>    403, id inexistente → 404) — mismo archivo.

Criterios de aceptación, numerados para citarlos en `Pasos`:

- **CA-1.** `pending` y `agreed` se calculan sin filtros que nunca descartan nada, o el spec de la rebanada 2 los reemplaza por el cálculo con
  cobros reales.
- **CA-2.** Los seis campos de montos viven en un solo tipo reutilizado por hito y soporte, y el JSON sigue igual.
- **CA-3.** El disparador del hito cruza el puerto como enum propio y hay una prueba para cada valor (incluido `Closing`).
- **CA-4.** Las dos pruebas HTTP faltantes existen y pasan.

Prototipo: no aplica
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna (sin cambio de contrato HTTP; el JSON no cambia)

### Lo que la tarjeta describe y ya cambió

La tarjeta se escribió antes de que la 633 y la 635 llegaran a `develop`. Verificado en `d6daf5dd5`:

- **`ChargeId` ya no es siempre `null`.** `GetProjectBillingHandler.Compose` lo llena con `ProjectChargeSet.LatestOfMilestone` y
  `LatestOfSupport`, y `ProjectChargeDto` ya se instancia en `ProjectChargeComposer.ToDto` con todos sus campos.
- **`Closing` ya aparece** en `ProjectChargesHandlerTests.EveryTriggerCanBeMarkedByHand` y, por HTTP, en
  `ProjectChargesApiTests.DeliveryAndClosingMilestonesAreMarkedByHand`. Falta la prueba que amarra la traducción de cada valor.
- La tarjeta cita «D-9 del spec 631» para `pending`. D-9 es la `version`; la regla de los totales es **D-7**, que el spec 633 conserva
  («La regla de `agreed` y `pending` no cambia»).

## Diseño

Sin migración, tablas, rutas, permisos, eventos ni códigos de error nuevos, y sin referencias nuevas entre módulos.

| Pieza | Capa | Nombre | Patrón |
| --- | --- | --- | --- |
| Montos de lo que se cobra del plan | `Modules.Projects.Application` | `ProjectBillingAmountsDto` (nuevo, `abstract record`) | DTO base; hito y soporte heredan |
| Hito y soporte de la respuesta | `Modules.Projects.Application` | `ProjectBillingMilestoneDto`, `ProjectBillingSupportDto` | Cambian de forma por dentro, no en el JSON |
| Disparador del **Hito** | `Modules.Projects.Domain` | `ProjectMilestoneTrigger { Approval, PhaseDelivery, Closing, Date }` (nuevo) | Enum propio, declarado también en Quotations, como `ProjectBillingMode` |
| Puerto | `Modules.Projects.Application` | `ProjectsBillingMilestone.Trigger` pasa de `string` a `ProjectMilestoneTrigger` | Puerto con adaptador en Bootstrapper |
| Traducción | `Bootstrapper` | `ProjectsBillingPlanSource.TriggerOf` (nuevo, `internal static`) | `switch` por nombre, como `ModeOf` |

Del glosario (`docs/glosario.md`): **Plan de pagos** e **Hito** (`ProjectMilestone`), **Cobro** (`ProjectCharge`), **Por cotización** (`Fixed`)
y **Por lo ejecutado** (`Executed`). La rama no toca el glosario.

### Punto 1: `pending` se queda como está

**Decisión: no se cambia el cálculo.** CA-1 ya se cumple por su segunda rama: la rebanada 2 (633) lo convirtió en el cálculo con cobros reales.
El filtro `ChargeId is null` hoy sí descarta: con el anticipo cobrado, `agreed` es 12500000 y `pending` 8500000. En `agreed` no hay filtro. Lo
fijan pruebas que ya existen (paso 5). La rama no agrega una prueba igual a esas.

Descartado, `pending = agreed`: rompe la D-7 del spec 631 y la D-3 del 633. Un hito cobrado o anulado volvería a contar como «por cobrar», y en
`Executed` `agreed` es `null` mientras `pending` es la base del anticipo.

### Punto 2: un solo tipo para los seis campos

`ProjectBillingAmountsDto` es un `abstract record` **no posicional** en `ProjectBillingDtos.cs`, con propiedades de sólo lectura declaradas en
este orden: `Base`, `TaxableBase`, `ExemptBase`, `TaxAmount`, `Total`, `ChargeId`. Su constructor `protected` recibe
`(ProjectsBillingAmounts amounts, Guid? chargeId)` y es el único sitio de la respuesta donde el plan calcula `Base + TaxAmount`.

- `ProjectBillingSupportDto` es un `sealed record` que hereda y recibe `(ProjectsBillingAmounts amounts, Guid? chargeId)`.
- `ProjectBillingMilestoneDto` es un `sealed record` que hereda y recibe `(ProjectsBillingMilestone milestone, Guid? chargeId)`. Declara, en este
  orden, `Id`, `Name`, `Trigger`, `PhaseId`, `Date` y `Percent`. `Trigger` sigue siendo `string` en la respuesta: `milestone.Trigger.ToString()`.
- Los parámetros de los constructores **no** pueden volverse propiedades (por eso no son records posicionales): saldrían en el JSON.
- `Compose` deja de copiar montos: `new ProjectBillingMilestoneDto(milestone, charges.LatestOfMilestone(milestone.Id)?.Id)` y lo mismo con el
  soporte.

**Por qué el JSON no cambia.** `System.Text.Json` escribe primero las propiedades del tipo derivado y después las de la base. El orden actual del
hito ya es ése: lo propio y después los seis montos. Se comprobó con .NET 10 y las opciones `Web` en un programa aparte que imita esta forma: los campos
salen planos y en el mismo orden. La prueba del paso 1 lo fija sobre los tipos reales.

`ProjectChargeDto` no hereda: es un cobro, no algo que apunta a un cobro, así que no tiene `ChargeId`, y su `Total` ya sale de
`ProjectCharge.Total`.

### Punto 3: el disparador tipado

`ProjectMilestoneTrigger` vive en `Modules.Projects.Domain`, al lado de `ProjectBillingMode` y con el mismo motivo en su comentario: Projects no
referencia Quotations. El nombre es el del código de Quotations; el adaptador ve los dos y usa alias en los `using`, como ya hace con la forma
de cobro (`ProjectsBillingMode` y `QuotationsBillingMode`).

`TriggerOf` traduce los cuatro valores con un `switch` por nombre y lanza `ArgumentOutOfRangeException` en el último brazo. Desde ahí el nombre
que viaja por HTTP es el del enum de Projects:

- Si Quotations **renombra** un valor, el `switch` no compila hasta que alguien lo ajuste, y el JSON no cambia.
- Si Quotations **agrega** un valor, compila, y lo atrapa la prueba `EveryQuotationTriggerIsCoveredByTheTable`. En ejecución lanza: no se
  inventa un disparador.

`TriggerOf` es `internal` para probar los cuatro valores sin levantar Postgres; `Bootstrapper` ya abre sus internos a `Bootstrapper.UnitTests`
y `OrdersReportSource.MapSource` es el precedente. Que `FindAsync` de verdad la use lo cubren las pruebas HTTP del paso 3.

### Puntos 4 y 5: pruebas HTTP

Sólo pruebas: el código ya se comporta así. En el punto 5, el tenant ajeno con un proyecto real y la ruta propia es **404** y no 403, según la
D-13 del spec 631: en su propia empresa ese proyecto no existe. El 403 es para la ruta de otra empresa.

### Cruce con la tarjeta 638

`feature/project-advance-block-638` está sin mergear y reconoce el anticipo comparando texto: `ProjectsBillingPlan.ApprovalTrigger = "Approval"`,
`AdvanceMilestones` y la prueba `ProjectAdvanceTriggerParityTests`. Con el enum, esa constante y esa prueba sobran. La rama que mergee segunda se
adapta, y no puede pasar en silencio: `milestone.Trigger == ApprovalTrigger` compara un enum con un `string` y no compila. El paso 6 dice qué hacer si
la 638 ya está en `develop`.

### Alternativas descartadas

- **Camino corto: cerrar la tarjeta sin tocar código porque la 633 ya usa `ChargeId`.** Sólo cumple CA-1.
- **Camino corto: dejar el `string` y agregar una prueba de paridad de nombres.** Avisa del renombre, pero el puerto sigue aceptando cualquier
  texto. CA-3 pide un enum propio.
- **Un objeto anidado `amounts` en el hito y el soporte.** Cambia el JSON aprobado.
- **Aplanar con un `JsonConverter` propio.** Agrega una pieza de serialización, que hay que mantener también para OpenAPI, por algo que la
  herencia ya resuelve.
- **Heredar de `ProjectsBillingAmounts` (el puerto).** Ataría la respuesta HTTP al puerto: un campo nuevo del puerto saldría en el JSON.
- **Records posicionales que repiten los seis parámetros y se los pasan a la base.** El grupo de datos seguiría escrito tres veces.
- **`Enum.Parse` o una conversión por número en el adaptador.** Renombrar rompería en ejecución, o reordenar cambiaría el significado sin aviso.
- **Usar el enum de Quotations en el puerto.** Projects no referencia Quotations (`ProjectsLayerTests`).

## Código a imitar

| Pieza nueva | Archivo que ya hace lo mismo |
| --- | --- |
| `ProjectBillingAmountsDto` y sus derivados | `src/Modules/Messaging/Modules.Messaging.Application/CampaignDtos.cs` (`CampaignDetailDto` hereda de `CampaignSummaryDto` y el JSON sale plano) |
| `ProjectMilestoneTrigger` | `src/Modules/Projects/Modules.Projects.Domain/ProjectBillingMode.cs` |
| `TriggerOf` | `src/Bootstrapper/ProjectsBillingPlanSource.cs` (`ModeOf`) y, por `internal static`, `src/Bootstrapper/OrdersReportSource.cs` (`MapSource`) |
| `ProjectsBillingPlanSourceTests` | `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectQuotationTaskStateTests.cs` (tabla escrita a mano y prueba de que cubre el enum) |
| `AProjectOfAnotherTenantIs404InTheOwnRoute` | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsReadApiTests.cs` (`AProjectOfAnotherTenantIs404`) |

## Reglas del repo que aplican

- `CLAUDE.md`, «Convenciones del backend»: backend for frontend (el motivo de cada decisión va en el DTO; los enums viajan por nombre) y
  aislamiento de tenant (403 en la ruta ajena).
- `CLAUDE.md`, «Reglas duras»: TDD con evidencia literal, no inventar, la autoridad es el código, y el cierre del mensaje de commit.
- `CLAUDE.md`, «Verificación»: el implementador corre el build, las unitarias y la integración **filtrada por nombre**; **no corre el gate**.
- `CLAUDE.md`, «Gotchas generales»: los `.cs` se editan con la herramienta de edición, y el código de salida del build no se lee detrás de un pipe.
- `.claude/rules/projects.md`: el dinero sale sólo por `IProjectsBillingPlanSource` y de lo congelado; el adaptador no calcula ni decide. Traducir
  un enum no es decidir. El total (`Base + TaxAmount`) se queda en Application.
- `.claude/rules/sql-entre-modulos.md`: no se agrega SQL crudo; el adaptador sigue siendo LINQ tipado.
- `tests/ArchitectureTests`: `ProjectsLayerTests` no se toca.
- `docs/atajos.md` del plugin `qcode-dev-ai` 0.36.0: la tarjeta no tiene atajos aprobados.

## Archivos

Crear:

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Projects/Modules.Projects.Domain/ProjectMilestoneTrigger.cs` | El disparador de un hito, visto desde Projects |
| `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectsBillingPlanSourceTests.cs` | Cada disparador de Quotations llega al suyo, y ninguno queda sin traducir |

Modificar:

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Projects/Modules.Projects.Application/ProjectBillingDtos.cs` | `ProjectBillingAmountsDto`, y el hito y el soporte que heredan de él |
| `src/Modules/Projects/Modules.Projects.Application/ProjectBilling.cs` | `Compose` arma el hito y el soporte sin copiar montos ni sumar el IVA |
| `src/Modules/Projects/Modules.Projects.Application/ProjectsPorts.cs` | `ProjectsBillingMilestone.Trigger` tipado, con su comentario al día |
| `src/Bootstrapper/ProjectsBillingPlanSource.cs` | `TriggerOf` y los alias del enum |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectBillingHandlerTests.cs` | La forma del JSON, cada disparador por su nombre y las siembras con el enum |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectChargesHandlerTests.cs` | Siembra y `EveryTrigger` con el enum |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectChargeInvoicePaymentHandlerTests.cs` | Siembra con el enum |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectBillingApiTests.cs` | `allowedActions` vacío en el proyecto en blanco y el proyecto de otra empresa |
| `.claude/rules/projects.md` | El disparador se traduce por nombre; el que viaja es el de Projects |

Sólo si la 638 ya está en `develop` al traerla a la rama (paso 6):

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Projects/Modules.Projects.Application/ProjectsPorts.cs` | `AdvanceMilestones` compara con `ProjectMilestoneTrigger.Approval`; se borra `ApprovalTrigger` |
| `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectAdvanceTriggerParityTests.cs` | Se borra: la reemplaza `ProjectsBillingPlanSourceTests` |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectAdvanceHandlerTests.cs` | Siembras con el enum |

`README.md` no se toca: describe el contrato, que no cambia. `docs/estado.md` y su registro se actualizan en `develop`, al mergear.

## Pasos

Un solo bloque y un commit por paso con cambios. El implementador corre el build y las pruebas filtradas; **no corre el gate**.

1. **La forma del JSON, antes de mover nada (CA-2).** Prueba nueva en `ProjectBillingHandlerTests`,
   `TheMilestoneAndSupportJsonKeepTheirShape`: con `SeedFixedPlan()`, serializa el primer hito y el soporte de la respuesta con
   `new JsonSerializerOptions(JsonSerializerDefaults.Web)` y los compara, como texto completo, con estos literales:

   ```json
   {"id":"01900000-0000-7000-8000-000000000b01","name":"Anticipo","trigger":"Approval","phaseId":null,"date":null,"percent":40,"base":4000000,"taxableBase":3000000,"exemptBase":1000000,"taxAmount":570000,"total":4570000,"chargeId":null}
   ```

   ```json
   {"base":500000,"taxableBase":500000,"exemptBase":0,"taxAmount":95000,"total":595000,"chargeId":null}
   ```

   Es de caracterización: nace en **verde** con el código actual y se commitea antes del paso 2. No hay RED que mostrar; se guarda la salida en
   verde de antes y de después.
2. **Un solo tipo para los montos (CA-2).** Es un refactor, protegido por la prueba del paso 1 y por
   `AFixedProjectShowsItsMilestonesSupportAndTotals` y `AnExecutedProjectKeepsItsAdvanceAndHasNoAgreedTotal`, que no se tocan. Cambio:
   `ProjectBillingAmountsDto`, los dos derivados y `Compose`. Los comentarios XML de los seis campos pasan a la base. Las tres pruebas quedan en
   verde.
3. **El disparador tipado (CA-3).** Pruebas primero:
   - `ProjectsBillingPlanSourceTests.EveryQuotationTriggerMapsToItsOwn` (`Theory` con una tabla escrita a mano): `Approval`, `PhaseDelivery`,
     `Closing` y `Date` de Quotations dan, cada uno, el del mismo nombre en Projects.
   - `ProjectsBillingPlanSourceTests.EveryQuotationTriggerIsCoveredByTheTable`: la tabla tiene exactamente los valores del enum de Quotations.
   - `ProjectBillingHandlerTests.EveryTriggerTravelsByItsName` (`Theory`): un plan con un hito de cada disparador responde los literales
     `"Approval"`, `"PhaseDelivery"`, `"Closing"` y `"Date"`.
   - `ProjectChargesHandlerTests.EveryTriggerCanBeMarkedByHand` recibe el enum en vez del texto, y las demás siembras también. Ninguna afirmación
     se pierde.

   El RED es de compilación (`ProjectMilestoneTrigger` no existe en Projects y `TriggerOf` tampoco): la evidencia es la salida del build, sin
   levantar contenedores. Cambio: el enum, el tipo en el puerto, `TriggerOf` y el `ToString()` en el DTO.

   En GREEN, además de las unitarias, dos pruebas HTTP que ya existen y no se tocan, para ver el adaptador real sobre Postgres:
   `TheMilestonesAreTheOnesFrozenAtApproval` (`Approval`, `PhaseDelivery`, `Date`) y `DeliveryAndClosingMilestonesAreMarkedByHand` (`Closing`).
4. **Las dos pruebas HTTP (CA-4),** en `ProjectBillingApiTests`:
   - `ABlankProjectIsExecutedWithoutMilestones` afirma también que `allowedActions` viene y tiene 0 elementos.
   - `AProjectOfAnotherTenantIs404InTheOwnRoute` (nueva): siembra un proyecto en `TenantId` (`SeedMembersAsync` e `InsertBlankProjectAsync`) y el
     tenant `OtherTenantId`. Con `CreateBillingClient`, el dueño lo lee: 200, para probar que el proyecto existe. Con un cliente de `OtherTenantId` que
     tiene `projects.billing.manage`, `BillingUrl(projectId, OtherTenantId)` da 404 `projects.project.not_found`.

   Las dos nacen en verde: fijan un comportamiento que ya existe, y así se reporta. No llevan archivo de evidencia nuevo.
5. **`pending` con cobros reales (CA-1).** Sin cambio de código ni prueba nueva. Se corren y se deja su salida en verde:
   `AFixedProjectShowsItsMilestonesSupportAndTotals` (sin cobros, `agreed` y `pending` 12500000), `AChargedMilestoneLeavesPendingAndCountsAsCharged`
   y `AVoidedChargeCountsNowhereAndStaysInTheHistory` (`pending` 8500000) y `APaidChargeCountsAsPaidAndKeepsPending` (`agreed` 12500000, `pending`
   3500000).
6. **Si la 638 ya está en `develop`.** Se trae `develop` a la rama. El RED es la compilación de `AdvanceMilestones`. Cambio: lo de la segunda tabla de
   `Archivos`. Quedan en verde `ProjectAdvanceHandlerTests` y `ProjectsBillingPlanSourceTests`. Si la 638 no está, el paso no se hace, y quien cierra la
   rama avisa en la tarjeta de la 638 que `Trigger` ahora es un enum.
7. **Regla del módulo.** En `.claude/rules/projects.md`, dentro de la viñeta de `IProjectsBillingPlanSource`: el disparador del hito se traduce por
   nombre en `ProjectsBillingPlanSource.TriggerOf`, el nombre que viaja por HTTP es el de `Modules.Projects.Domain.ProjectMilestoneTrigger`, y no se
   compara como texto. Sin prueba: no cambia comportamiento.

Las corridas, en PowerShell y desde el worktree. La integración usa Kiri y corre sólo por nombre de prueba:

```powershell
dotnet build src/Api/Api.csproj
dotnet test tests/Modules/Projects/Modules.Projects.UnitTests
dotnet test tests/Bootstrapper/Bootstrapper.UnitTests --filter "FullyQualifiedName~ProjectsBillingPlanSourceTests"
dotnet test tests/Modules/Projects/Modules.Projects.IntegrationTests -e DOCKER_HOST=npipe://./pipe/kiri --filter "FullyQualifiedName~TheMilestonesAreTheOnesFrozenAtApproval|FullyQualifiedName~DeliveryAndClosingMilestonesAreMarkedByHand|FullyQualifiedName~ABlankProjectIsExecutedWithoutMilestones|FullyQualifiedName~AProjectOfAnotherTenantIs404InTheOwnRoute"
```

Cobertura: CA-1 en el paso 5; CA-2 en 1 y 2; CA-3 en 3 (y 6); CA-4 en 4.

## Atajos prohibidos

- Cambiar `pending` o `agreed`, o hacer `pending = agreed`.
- Cambiar los literales del paso 1 para que la prueba pase, u ordenar los campos con `[JsonPropertyOrder]` para tapar un orden distinto.
- Anidar los montos en el JSON, o agregar un `JsonConverter`.
- Dejar `Base + TaxAmount` repetido en el hito y en el soporte, o llevar esa suma al adaptador.
- Traducir el disparador con `ToString()`, `Enum.Parse` o una conversión por número.
- Un último brazo del `switch` que devuelva un disparador por defecto en vez de lanzar.
- Referenciar `Modules.Quotations.*` desde Projects, o relajar `ProjectsLayerTests`.
- Calcular el esperado de una prueba con el código que prueba: `trigger.ToString()` o `TriggerOf` no son un esperado.
- Fabricar un RED para las pruebas que nacen en verde, o reportarlas como si lo hubieran tenido.
- Silenciar un aviso del analizador con `#pragma` o `SuppressMessage`.

## Lo que queda al criterio del implementador

- La redacción de los comentarios XML y de la regla, sin perder el motivo de cada decisión que ya está escrito.
- Cómo se valida el argumento nulo en los constructores de los DTO, si el analizador lo pide (`CampaignDetailDto` lo hace con `?? throw`).
- Si `Compose` junta el hito y el soporte en una sola lista de `ProjectBillingAmountsDto` para sumar `agreed` y `pending`, siempre que el resultado
  sea el mismo.
- Los nombres de los alias en `ProjectsBillingPlanSource.cs` y en su prueba.
- Los ids y los montos de la siembra de `EveryTriggerTravelsByItsName`.
