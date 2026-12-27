# 881 - Proyectos: la hora sin precio del borrador dice si está desmarcada

- Tarjeta: <https://trello.com/c/h0wi1bbO>. Viene de <https://trello.com/c/6YnEK1wE>.
- Rama: `feature/project-charge-unpriceable-excluded-881`, desde `develop` `da0aa5904`.

En las rutas, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

Pedido literal de la tarjeta:

> Qué y por qué. En el borrador de un cobro por horas, una hora desmarcada que pierde la tarifa pasa de `lines` a `unpriceable`. El frontend no puede
> saber que estaba excluida, y como `PUT …/lines` reemplaza la lista entera, el siguiente guardado borra su exclusión y la hora vuelve marcada al
> recuperar la tarifa. Viene de https://trello.com/c/6YnEK1wE.
>
> Contrato:
> - Rutas: `GET …/projects/{id}/charges/{chargeId}` y las escrituras que responden ese detalle. Sin cambios de ruta ni de permiso.
> - Campos: `ProjectChargeUnpriceableDto` (`Modules.Projects.Application/ProjectBillingDtos.cs:277`) gana `bool Excluded`, `true` si la hora está en
>   las excluidas del cobro. No nulo. En un cobro confirmado la lista sigue vacía.
> - Errores: ninguno nuevo.
> - Lo que no cambia: `PUT …/charges/{chargeId}/lines`, `lines` y los totales.
>
> Requisitos: el frontend ya lee `unpriceable[].excluded` (ausente = `false`) e incluye esas horas en `excludedEntryIds`.
>
> Criterios de aceptación:
> - El detalle de un borrador con una hora excluida y sin precio la trae con `excluded: true`, con una prueba.
>
> Decisiones pendientes del owner: ninguna.

Criterios de aceptación:

- (CA-1) El detalle de un borrador con una hora excluida y sin precio la trae con `excluded: true`, con una prueba.

Prototipo: no trae.
Necesidad: ninguna
Evidencia: ninguna

Atajos aprobados por el owner: ninguno. Términos nuevos: ninguno. Se usan los de `docs/glosario.md`: **Cobro** (`ProjectCharge`), **Tarifa**
(`HourlyRate`), **Rol** (`ProjectRole`) y **Tipo de servicio** (`ServiceType`).

## 2. Diseño

### 2.1 Lo verificado en el código

- **`PUT …/lines` ya acepta y conserva una hora sin precio.** `ProjectChargeDraftWriter.SetLinesAsync` sólo exige que cada id sea una hora reclamada
  por el borrador (`ITimeEntryRepository.ListByChargeAsync`); no mira tarifa, rol ni tipo de servicio. `ProjectCharge.ExcludeEntries` guarda la lista
  tal cual llega. Con devolver el campo alcanza: no hay que tocar la escritura.
- **Nada más suelta una exclusión mientras el borrador está abierto.** `_excludedEntryIds` se escribe sólo en `ExcludeEntries` (reemplazo completo, el
  del `PUT`) y en `Confirm` (la vacía). Perder o recuperar la tarifa no la toca, porque el borrador se calcula al leer.
- El conjunto de excluidas ya llega a `ChargeDraftCalculator.Compute` (`ProjectChargeDraftReader` le pasa `charge.ExcludedEntryIds`), que hoy lo usa
  sólo para `ChargeDraftLine.Included`.
- `UnpriceableHour` se construye sólo en ese cálculo (tres razones) y `ProjectChargeUnpriceableDto` sólo en `ProjectChargeDetailComposer.ComposeAsync`.
  Las pruebas los leen, no los construyen.
- El composer es el único camino a la respuesta: `GET …/charges/{chargeId}`, `POST …/charges/drafts`, `PUT …/lines` y `POST …/confirm` ganan el campo
  a la vez.
- Al confirmar, `FrozenAsync` arma la lista vacía. No cambia.

### 2.2 Piezas

| Pieza | Capa y patrón | Cambio |
| --- | --- | --- |
| `UnpriceableHour` | Domain, record del cálculo | `UnpriceableHour(ClaimedHour Hour, UnpriceableReason Reason, bool Excluded)` |
| `ChargeDraftCalculator.Compute` | Domain, función pura | Llena `Excluded` con `excluded.Contains(hour.EntryId)` en las tres razones |
| `ProjectChargeUnpriceableDto` | Application, DTO de la pantalla | Gana `bool Excluded` al final, no nulo |
| `ProjectChargeDetailComposer` | Application, composer | Copia `hour.Excluded`; no decide nada |

En JSON sale `"excluded": true|false`. El motivo queda escrito en el `<summary>` del DTO: la lista de `PUT …/lines` es completa, y sin este campo la
pantalla borraría la exclusión de una hora que hoy no tiene precio. Se dice también que `Excluded` no cambia los totales, porque una hora sin precio
nunca suma.

Decisión tomada: el campo se llena en el cálculo del dominio, junto a `Included`; alternativa: que el composer consulte `charge.ExcludedEntryIds`; se
deshace con: revertir el commit.

Decisión tomada: `Excluded` va de último en el record y en el DTO; alternativa: antes de `Reason`; se deshace con: revertir el commit (el orden no es
parte del contrato JSON).

Alternativas descartadas:

- Que el composer cruce `charge.ExcludedEntryIds`: la regla de qué está desmarcado quedaría en dos sitios.
- Que `PUT …/lines` conserve solo las excluidas que hoy no tienen precio: cambia el significado de «lista completa», que la tarjeta dice que no cambia.
- Una lista `excludedEntryIds` en la raíz del detalle: es otro contrato, y repite lo que ya dice `lines[].included`.
- `Included` en vez de `Excluded`: la tarjeta fija `Excluded`, y una hora sin precio nunca está «incluida» en el total.

Sin migración, sin error, permiso ni evento nuevos. Un frontend que no conoce el campo lo ignora.

## 3. Código a imitar

No hay piezas nuevas, sólo campos en piezas que existen:

- Campo del cálculo: `Included` de `ChargeDraftLine` en `P.Domain/ProjectChargeDraft.cs`.
- Campo del DTO y su motivo: `Included` de `ProjectChargeLineDto` en `P.Application/ProjectBillingDtos.cs`.
- Prueba del cálculo: `EveryUnpriceableEntrySaysOneReasonAndStaysOutOfTheTotal` y el helper `ComputeWithout` en `T.UnitTests/ChargeDraftCalculatorTests.cs`.
- Prueba del handler: `TheSameListIsNotAudited` en `T.UnitTests/ProjectChargeDraftWritesHandlerTests.cs`.
- Prueba de integración: `WhatWasUnmarkedOrUnpriceableComesInTheNextDraft` y
  `ChangingRatesRolesServiceTypesOrTheCompanyDoesNotMoveAConfirmedCharge` (cuerpo de `PUT …/roles`) en `T.IntegrationTests/ProjectChargeConfirmationApiTests.cs`.

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Convenciones del backend»: la respuesta se decide por lo que dibuja la pantalla, y el motivo se escribe en el DTO.
- `CLAUDE.md`, «Reglas duras»: TDD con evidencia de RED y GREEN; no inventar campos.
- `CLAUDE.md`, «Verificación»: el implementador corre sólo sus pruebas filtradas por nombre, no el gate. Integración en Windows con
  `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `CLAUDE.md`, «Gotchas generales»: los `.cs` se editan con la herramienta de edición; un subagente usa rutas absolutas del worktree.
- `.claude/rules/projects.md`, «El borrador por horas no guarda montos ni líneas: se calculan al leer»: el único camino es `ProjectChargeDraftReader` +
  `ChargeDraftCalculator`.
- `.claude/rules/projects.md`, «Confirmar congela y desde ahí nada se recalcula»: lo confirmado no gana campos.
- `docs/estado.md` no se toca en la rama: se actualiza en `develop`, al mergear.

## 5. Archivos

Modificar:

| Archivo | Responsabilidad |
| --- | --- |
| `P.Domain/ProjectChargeDraft.cs` | `Excluded` en `UnpriceableHour`, con su `<summary>`, y las tres construcciones de `Compute` |
| `P.Application/ProjectBillingDtos.cs` | `bool Excluded` en `ProjectChargeUnpriceableDto` y el motivo en su `<summary>` |
| `P.Application/ProjectChargeDrafts.cs` | `ProjectChargeDetailComposer.ComposeAsync` copia `hour.Excluded` |
| `T.UnitTests/ChargeDraftCalculatorTests.cs` | Prueba del paso 1 |
| `T.UnitTests/ProjectChargeDraftWritesHandlerTests.cs` | Prueba unitaria del paso 2 |
| `T.IntegrationTests/ProjectChargeConfirmationApiTests.cs` | Prueba de integración del paso 2 |
| `README.md` | Contrato: `unpriceable[]` en «Mientras está abierto, el borrador no guarda…» (~línea 8523) y `excludedEntryIds` en «Editar y confirmar el borrador» (~línea 8553) |

Crear: ninguno. Los specs viejos que nombran `unpriceable` (650, 651, 653, 668) son historia y no se tocan.

## 6. Pasos

Dos commits de código y uno de documentación, en un solo bloque.

### Paso 1. El cálculo dice qué hora sin precio está desmarcada (CA-1)

1. RED, en `ChargeDraftCalculatorTests`: `AnUnpriceableEntrySaysWhetherItWasExcluded`. Con `noRole = Hour(60, Nobody)`, `noRate = Hour(60, Lina)`,
   `noType = Hour(60, noServiceType: true)`, `kept = Hour(60, Lina)` y `priced = Hour(60)`, y
   `ComputeWithout([noRole, noRate, noType, kept, priced], [noRole, noRate, noType])`, afirma por `EntryId`:
   - `Excluded` es `true` en `noRole`, `noRate` y `noType` (una por razón) y `false` en `kept`;
   - `draft.Amounts.Base` es `95_000m`: marcarlas no mueve el total.

   El fallo esperado es de compilación (`CS1061`, `Excluded` no existe): la evidencia es la salida del build.
2. GREEN: `UnpriceableHour` gana `bool Excluded` y `Compute` lo llena en las tres ramas.
3. Commit: `feat(projects): say which unpriceable hours are excluded from the draft (881)`.

### Paso 2. El detalle lo devuelve y la exclusión sobrevive a otro guardado (CA-1)

1. RED, las dos pruebas se escriben antes del cambio:
   - Unitaria, en `ProjectChargeDraftWritesHandlerTests`: `AnHourWithoutAPriceCanBeExcludedAndTheDetailSaysSo`. Con `Open()`,
     `out = Claimed(ready, 60, Stranger)` y `kept = Claimed(ready, 30, Stranger)` (sin rol), `SetLinesAsync(..., [out.Id])` responde con
     `Unpriceable` de `out` en `Excluded == true` y el de `kept` en `false`; `Lines` vacía. Falla al compilar: esa es la evidencia del RED y no hace
     falta levantar contenedores. (`out` es palabra reservada: nómbrala distinto.)
   - Integración, en `ProjectChargeConfirmationApiTests`: `AnExcludedHourThatLosesItsRateStaysExcluded`. Un solo recorrido, por HTTP:
     1. `ReadyBlankAsync`, `PriceTheBlankHourAsync`, `DraftIdAsync` y `SetLinesAsync(client, ready.Project, id, 1, ready.Entry)`.
     2. `PUT …/roles` como manager con «Desarrollo» sólo en `USD` (35) y los otros dos roles como en `PutRolesWithDollarRatesAsync`; responde 200.
     3. `ChargeAsync`: `lines` vacía y en `unpriceable` sólo `ready.Entry`, con `reason` `NoRate` y `excluded` `true`.
     4. `SetLinesAsync` otra vez con `ready.Entry` y versión 2, lo que manda la pantalla: 200 y `charge.version` sigue en 2 (la misma lista no cambia nada).
     5. `PutRolesWithDollarRatesAsync(factory)` devuelve la tarifa; `ChargeAsync` trae la hora en `lines` con `included` `false` y `unpriceable` vacía.
2. GREEN: `ProjectChargeUnpriceableDto` gana `bool Excluded` y el composer pasa `hour.Excluded`. Corre la unitaria y la de integración, filtradas por
   nombre.
3. Al final del bloque, una vez: las unitarias de Projects y las clases de integración `ProjectChargeConfirmationApiTests` y
   `ProjectChargeDraftsApiTests`. La lista vacía de un cobro confirmado ya la fija `WhatWasUnmarkedOrUnpriceableComesInTheNextDraft`.
4. Commit: `feat(projects): return the excluded flag of the unpriceable hours (881)`.

### Paso 3. README (CA-1)

Sin prueba: es documentación. En `unpriceable[]`, agrega que cada una trae `reason` y `excluded` (`true` si está desmarcada en el borrador, tarjeta 881).
En `excludedEntryIds`, agrega que también acepta una hora sin precio, y que quien guarda debe reenviar las de `unpriceable[]` con `excluded: true` o su
exclusión se pierde. Commit: `docs: document the excluded flag of unpriceable hours (881)`.

## 7. Atajos prohibidos

- Dar a `Excluded` un valor por defecto en `UnpriceableHour` o en el DTO para no tocar las tres construcciones: una razón olvidada diría `false` en silencio.
- Calcular `Excluded` en el composer o en el handler: la regla vive en `ChargeDraftCalculator`.
- Arreglar el síntoma en `PUT …/lines` (unir la lista que llega con la guardada).
- Devolver `Excluded` nulo o sólo cuando es `true`.
- Probar sólo una de las tres razones, o comparar contra `ready.Draft.ExcludedEntryIds` en vez de un `true`/`false` escrito.
- Leer `excluded_entry_ids` por SQL en la prueba de integración: se afirma sobre la respuesta HTTP.

## 8. Lo que queda al criterio del implementador

- Si `Compute` guarda `excluded.Contains(hour.EntryId)` en una variable local al inicio del ciclo o lo repite.
- Los nombres de variables de las pruebas y un helper privado para el `PUT …/roles` sin COP, si queda más claro.
- La redacción exacta de los `<summary>` y del README, en español y con el motivo.
