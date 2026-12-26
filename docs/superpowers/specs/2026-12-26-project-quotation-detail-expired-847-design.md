# 847 - `expired` en el detalle de la cotización de proyecto

- Tarjeta: 847 `[backend]` <https://trello.com/c/M8cR70FV>. Viene de <https://trello.com/c/0ZH6atny>.
- Rama: `feat/project-quotation-detail-expired-847`, desde `develop` `c05d8f95e`. Clase simple.
- Risk: bajo. Un campo de lectura que se suma a una respuesta; sin migración, ruta, permiso ni código de error nuevos.

Rutas cortas: `Q.` = `src/Modules/Quotations/Modules.Quotations.`, `TU` = `tests/Modules/Quotations/Modules.Quotations.UnitTests`,
`TI` = `tests/Modules/Quotations/Modules.Quotations.IntegrationTests`.

## 1. Qué y por qué

El detalle de una cotización de proyecto no dice si la vigencia ya pasó: sólo la fila de la lista trae `expired`. Una enviada con la vigencia
pasada y el barrido sin correr dice «Todavía no la abre» en el detalle aunque ya no se pueda aprobar, porque el frontend no calcula vigencias
en el navegador.

**Contrato.** `GET /api/v1/tenants/{tenantId}/projects/quotations/{id}`, misma ruta y mismo permiso. `ProjectQuotationDto` gana `expired`
(bool, nunca nulo), con el mismo significado que en la fila: `quotation.IsPastValidity(today)`, con el día del calendario de la empresa. Sin
errores nuevos. No cambia ningún otro campo del detalle ni de la fila. Las escrituras que devuelven el detalle (crear, duplicar, editar,
guardar, enviar, aprobar, anular…) lo traen también, porque responden el mismo DTO.

**Criterios de aceptación** (de la tarjeta):

- CA-1. El detalle trae siempre `expired`, calculado con el mismo día y la misma regla que la lista.
- CA-2. El frontend lo lee con «ausente = backend anterior». Es de `qep-frontend`; aquí basta con que el campo nunca falte ni sea `null`.

Prototipo: ninguno
Necesidad: https://trello.com/c/8WD1W2Sy
Evidencia: ninguna

## 2. Diseño

- **Dominio:** no cambia. `Quotation.IsPastValidity(DateOnly today)` ya es la regla de la lista y del enlace del cliente: `Expired`, o `Sent`
  con `ValidUntil` anterior a hoy. El día de la vigencia todavía vale.
- **`Q.Application/ProjectQuotationComposer`:** recibe `ITenantClock tenantClock` como último parámetro del constructor. `ComposeAsync` pide el
  calendario de `tenantId` y pasa `quotation.IsPastValidity(calendar.Today)` al DTO. Ningún handler cambia, y ninguno puede olvidarlo.
- **`ProjectQuotationDto`:** `bool Expired`, **sin valor por defecto**, justo después de `long Version` y antes de `EstimationTaskId`, que es
  donde empiezan los opcionales. Si alguien arma el DTO sin él, no compila; al final y con `= false` se olvidaría en silencio. Cambia el orden
  de las propiedades en el JSON, que no es contrato.
- **Registro:** ninguno. `AddScoped<ProjectQuotationComposer>()` resuelve `ITenantClock`, que Tenancy ya registra como scoped.
- **Costo:** `TenantClock` lee el huso una vez por empresa y por petición. Es una consulta escalar más en las rutas que hoy no usan el reloj, y
  ninguna en las que ya lo usan (aprobar, guardar precio, crear, duplicar).
- **Glosario:** sin término nuevo. `Expired` es el nombre que ya usa la fila; no es `Status`, que sigue en `Sent` hasta el barrido.

Decisión tomada: el compositor recibe `ITenantClock` y calcula «hoy» él mismo, como `QuotationResponseComposer` y `OrderResponseComposer`; alternativa: pasar `today` desde cada uno de los handlers que devuelven el detalle, que obliga a inyectar el reloj en los que no lo tienen y deja que alguno pase un día en UTC; se deshace con: quitar el parámetro del constructor y sumar `DateOnly today` a `ComposeAsync`.

Decisión tomada: `Expired` es un parámetro obligatorio antes de los opcionales; alternativa: al final con `= false`, como los campos anteriores, que son nulos por naturaleza; se deshace con: moverlo de lugar en el record.

Decisión tomada: `ComposeRowsAsync` y `ListProjectQuotationsHandler` no cambian y siguen pasando `calendar.Today`, que sale del mismo `ITenantClock`; alternativa: que la lista use también el reloj del compositor, un refactor de la lista que la tarjeta no pide; se deshace con: quitar `today` de `ComposeRowsAsync` y el reloj del handler.

Descartado: que el detalle mire sólo `Status == Expired` (es el defecto de la tarjeta) y correr el barrido al leer (una lectura no escribe).

## 3. Código a imitar

- `Q.Application/ProjectQuotationComposer.cs`, `ComposeRowsAsync`: `quotation.IsPastValidity(today)`.
- `Q.Application/QuotationResponseComposer.cs`: un compositor que recibe `ITenantClock` y pide `GetAsync(tenantId, cancellationToken)`.
- `Q.Application/ProjectQuotationDtos.cs`: la nota BFF de `Overdue` y `Expired` en `ProjectQuotationListItemDto`.
- `TU/ProjectQuotationHandlerTests.cs`: `OverdueAndExpiredFollowTheCalendarOfTheTenant` (dos husos para el mismo instante) y
  `TheDetailAndTheRowSayWhenTheClientOpenedIt` (detalle y fila en la misma prueba).

## 4. Reglas del repo que aplican

- `CLAUDE.md`: APIs como backend for frontend, con el motivo escrito en el DTO; TDD con evidencia de RED y GREEN; tuteo en los comentarios.
- `.claude/rules/quotations-pos-catalog.md`: el vencimiento es del dominio (`IsPastValidity`) y «hoy» es el de `ITenantClock`, no
  `DateTime.Today` ni UTC.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica va en unitarias; la integración, sólo para lo que toca HTTP o la base.

## 5. Archivos

Modificar; no se crea ninguno.

| Archivo | Responsabilidad |
| --- | --- |
| `Q.Application/ProjectQuotationComposer.cs` | Recibir `ITenantClock` y llenar `Expired` en `ComposeAsync` |
| `Q.Application/ProjectQuotationDtos.cs` | `bool Expired` después de `Version`, y su `<item>` en el `<summary>` de `ProjectQuotationDto` |
| `TU/ProjectQuotationHandlerTests.cs` | Pruebas nuevas; `NewComposer` y `GetAsync` ganan `ITenantClock? clock = null` (por defecto `new FixedTenantClock(Now)`); `NewSaveScopeHandler` arma el compositor a mano y le pasa el reloj |
| `TU/DuplicateProjectQuotationHandlerTests.cs` | Los dos compositores armados a mano (`Harness.DuplicateAsync` y `SaveScopeAsync`) pasan `new FixedTenantClock(Now)` |
| `TI/ProjectQuotationListApiTests.cs` | El detalle por HTTP, en la prueba que ya recorre enviada, vencida sin barrido y `Expired` |
| `README.md` | Fila `GET /{id}` de la tabla de cotizaciones de proyecto: suma `expired`, con la misma regla y el mismo «hoy» de la lista |
| `.claude/rules/quotations-pos-catalog.md` | En la viñeta de la lista (tarjeta 777): el detalle lo calcula `ProjectQuotationComposer` con su `ITenantClock`; un handler no pasa «hoy» |

Revisado y sin cambios: esos cuatro son los únicos lugares de `tests/` que construyen el compositor; el compositor es el único que construye el
DTO; ninguna prueba ni snapshot (tampoco en `tests/ArchitectureTests/`) afirma la lista exacta de propiedades del detalle.

## 6. Pasos

1. **RED,** en `TU/ProjectQuotationHandlerTests.cs`. El fallo esperado es de compilación (`ProjectQuotationDto` no tiene `Expired` y el
   constructor no recibe el reloj), así que la evidencia es la salida del build.
   - `TheDetailExpiresWithTheCalendarOfTheTenant`, teoría `("America/Bogota", false)` y `("Asia/Tokyo", true)`. Cotización `Sent` con
     `ValidUntil` 2027-02-01, reloj en 2027-02-02 03:00 UTC, que en Bogotá todavía es el 1 y en Tokio ya es el 2. Afirma que el detalle sale
     con `Status` `"Sent"` y con `Expired` igual al literal, y que la fila de la lista, con el mismo reloj, trae el mismo literal. Cubre CA-1:
     Tokio es la enviada con vigencia pasada antes del barrido; Bogotá es el día mismo de la vigencia, que todavía vale, y también la
     prueba de que «hoy» no es el de UTC, donde ya es el 2 y daría `true`.
   - `TheDetailOfASweptQuotationIsExpiredAndADraftIsNot`: con `ValidUntil` ya pasada, `Expired` da `true` y `Draft` da `false`. La matriz
     completa de estados ya la cubre `ASentQuotationIsPastItsValidityFromTheNextDay` en el dominio; no se repite.
2. **GREEN:** el campo en el DTO, el reloj en el compositor y los cuatro compositores de las pruebas. Correr las dos clases tocadas de `TU` y
   dejarlas en verde sin cambiar ninguna afirmación que ya existía.
3. **HTTP,** en `TI/ProjectQuotationListApiTests.cs`, dentro de `TheRowFollowsTheQuotationFromPriceToSentExpiredAndApproved`: junto a cada
   afirmación de `expired` de la fila enviada, leer `GET {QuotationsOf(setup.TenantId)}/{ready.Id}` como `JsonElement` y afirmar `expired`
   `false` recién enviada, `true` con la vigencia de ayer y `status` todavía `Sent`, y `true` ya en `Expired`. Se lee el JSON y no el DTO, para que un
   campo ausente falle en vez de leerse como `false`. Comprueba el nombre del campo y que el contenedor real resuelve el reloj. Se escribe
   después del GREEN y no es un RED aparte. Correr sólo esa prueba, con
   `--filter "FullyQualifiedName~TheRowFollowsTheQuotationFromPriceToSentExpiredAndApproved"`.
4. **Documentación:** `<item>` del DTO (viaja resuelto porque la pantalla no conoce la zona horaria de la empresa ni sabe si el barrido ya
   corrió; `Status` puede seguir en `Sent`; viaja a todo lector), README y regla.
5. Build de `src/Api` y `ArchitectureTests`. El gate lo corre la sesión que cierra la rama.

## 7. Atajos prohibidos

- Dar un valor por defecto a `Expired` o al reloj del compositor en el código de producto para no tocar las pruebas.
- Calcular «hoy» con `IClock.UtcNow`, `DateTime.UtcNow` o `DateTime.Today`.
- Repetir la condición de vigencia en el compositor o en un handler en vez de llamar `IsPastValidity`.
- Llenar `Expired` sólo en `GetProjectQuotationHandler`: las demás respuestas con el detalle dirían otra cosa.
- Tocar el barrido, `Status`, `allowedActions` o la lista.
- Calcular el valor esperado de una prueba con `IsPastValidity`: va el literal.
- Cambiar una afirmación existente para que pase. Sumar el reloj a un ayudante sí vale.

## 8. Lo que queda al criterio del implementador

- En qué línea de `ComposeAsync` se pide el calendario, y si `today` va en una variable.
- La redacción exacta de los comentarios, el README y la regla.
- Los nombres de las pruebas nuevas, si conservan lo que afirman, y si la lectura del detalle en la integración va en un ayudante privado.
