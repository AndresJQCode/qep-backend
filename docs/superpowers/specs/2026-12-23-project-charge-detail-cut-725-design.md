# 725 — Proyectos: mandar el corte en el detalle del cobro

- Tarjeta: 725. Viene de la 721 (`qep-frontend`). Primera del lote de cobros de proyectos (725, 662, 664, 668, 670, 672, 673, 676).
- Rama: `feature/project-billing-lot-662`, desde `develop` `b97d86ca9`.

En las rutas de este documento, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects`.

## 1. Qué y por qué

La mesa 16 (CobroMes) muestra en el encabezado del cobro el corte del proyecto, y el detalle del cobro no lo trae.

Prototipo: mesa 16 (CobroMes); la tarjeta no trae enlace propio
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

Pedido del owner (copia literal): «agrupa todas las tarjetas que puedas trabajar en esta sesion y así correr un solo gate»

Criterios (la tarjeta los trae como contrato; el número es para citarlos):

- (CA-1) `GET …/charges/{chargeId}` suma `cutDay` y `nextCutOn`: el corte vigente del proyecto, con los nombres y el significado de `GET …/billing`.
- (CA-2) Las escrituras que responden el mismo detalle también los traen.
- (CA-3) `cutDay` `null` = último día del mes; `nextCutOn` `null` = el proyecto no es por lo ejecutado.
- (CA-4) Es el corte vigente hoy, también en un cobro confirmado.
- (CA-5) No cambian las rutas, los campos que ya existen, el permiso (`projects.billing.manage`) ni los códigos de error.

## 2. Diseño

**Términos.** La tarjeta no trae términos nuevos. «Corte» y «Cobro» (`ProjectCharge`) son los de `docs/glosario.md`.

**Depende de:** nada del lote.

### 2.1 Lo verificado en el código

- `ProjectChargeDetailDto` lo arma sólo `ProjectChargeDetailComposer`. Lo responden `GET …/charges/{chargeId}`, `POST …/charges/drafts`, `PUT …/lines` y `POST …/confirm`; `DELETE` del borrador responde el plan de cobro, que ya trae el corte. El PDF de la prefactura también usa el composer y no imprime el corte.
- El corte vigente sale sólo de `BillingCutSchedule.Of(plan.CutDay, settings)`. La regla «`nextCutOn` sólo en `Executed`» está escrita dentro de `ProjectBillingComposer.Compose`.
- El composer lee el plan sólo si el cobro no es un borrador, y los ajustes sólo si es de hito o de soporte. En un borrador, `ProjectChargeDraftReader` ya leyó los dos, pero su vista sólo devuelve `Issuer`.
- En un proyecto `Fixed`, `plan.CutDay` siempre es nulo y los ajustes rechazan un día, así que los dos campos salen `null`.

### 2.2 Piezas

| Pieza | Capa | Qué hace |
| --- | --- | --- |
| `ProjectBillingCutFacts` (nueva) | `P.Application`, en `ProjectBilling.cs` | El único sitio de «qué corte se le muestra a la pantalla». Lo usan el plan de cobro y el detalle. |
| `ProjectChargeDraftView` (cambia) | `P.Application` | Cambia `Issuer` por `Plan` y `Settings`, lo que ya leyó: el detalle no los lee otra vez. `ConfirmAsync` usa `view.Plan.Issuer`. |
| `ProjectChargeDetailComposer` (cambia) | `P.Application` | Recibe `ITenantClock` y llena los dos campos. |
| `ProjectChargeDetailDto` (cambia) | `P.Application` | Suma `int? CutDay` y `DateOnly? NextCutOn`, al final y sin valor por defecto. |

```csharp
// P.Application/ProjectBilling.cs
internal sealed record ProjectBillingCutFacts(int? CutDay, DateOnly? NextCutOn)
{
    public static ProjectBillingCutFacts Of(ProjectsBillingPlan plan, ProjectBillingSettings? settings, DateOnly today);
}
```

«Hoy» es el de la empresa (`ITenantClock`), como en `GET …/billing`. El composer lo pide él mismo, no quien lo llama: son cinco llamadores y ninguno decide nada con esa fecha.

Un cobro que no es borrador pasa a leer siempre los ajustes, una consulta constante. Un borrador no suma lecturas de plan ni de ajustes.

### 2.3 Contrato

`GET …/charges/{chargeId}`, `POST …/charges/drafts`, `PUT …/charges/{chargeId}/lines` y `POST …/charges/{chargeId}/confirm`, en la raíz del cuerpo, junto a `currency` y `advance`:

| Campo | Tipo | Qué es |
| --- | --- | --- |
| `cutDay` | `int` 1 a 28, o `null` | El día de corte vigente. `null` es «último día del mes» si `nextCutOn` trae fecha; si no, no hay corte. |
| `nextCutOn` | `yyyy-MM-dd` o `null` | El próximo corte desde hoy, incluido hoy. `null` en un proyecto que no es por lo ejecutado. |

Un cobro confirmado, facturado, pagado o anulado también trae el corte de hoy: el período que cubrió ya está en `periodFrom` y `periodTo`.

Sin desviaciones del contrato.

### 2.4 Lo que no cambia

No hay migración, tabla, permiso, auditoría, evento ni SQL entre módulos; tampoco purga ni sondas de referencias. No hay escritura nueva, así que tampoco concurrencia nueva. El aislamiento es el de cada ruta: política y handler, 403 para otra empresa. Durante el despliegue un pod viejo no manda los campos y el frontend viejo los ignora; el nuevo los tiene que tratar como opcionales hasta que termine el despliegue.

### 2.5 Decisiones tomadas

Decisión tomada: el detalle muestra el corte vigente hoy, también en un cobro confirmado; alternativa: congelar el de su confirmación; se deshace con: dejar los dos campos en `null` si el cobro no es borrador.
Decisión tomada: los campos van en la raíz del detalle; alternativa: dentro de `charge`, que también viaja en la lista del plan y los repetiría por cobro; se deshace con: moverlos de DTO antes de que el frontend los use.

### 2.6 Alternativas descartadas

- **Camino corto: que la pantalla pida también `GET …/billing`.** Es otra petición y otra foto para dibujar un encabezado.
- **Camino corto: copiar en el detalle la condición `Executed ? NextOn(today) : null`.** Son dos sitios para la misma regla, y las dos pantallas podrían dar cortes distintos.
- **Camino corto: leer otra vez el plan en el composer para el borrador.** Duplica consultas que la vista ya hizo.

## 3. Código a imitar

| Pieza | Archivo del repo que hace lo mismo |
| --- | --- |
| Regla compartida por el plan y otra pantalla | `ProjectBillingIssuerFacts` en `P.Application/ProjectChargeDraftReader.cs` |
| Corte y «hoy» de la empresa | `GetProjectBillingHandler` y `ProjectBillingComposer` en `P.Application/ProjectBilling.cs` |
| Lo ya leído viaja en el resultado | `LoadedProjectRates` (`Plan`, `Settings`) en `P.Application/ProjectTimeBilling.cs` |
| Prueba de que dos pantallas dan el mismo corte | `BothScreensGiveTheSameCutAfterTheChange` en `T.IntegrationTests/ProjectBillingSettingsApiTests.cs` |

## 4. Reglas del repo que aplican

- `.claude/rules/projects.md`: «El corte vigente sale sólo de `BillingCutSchedule`»; «Confirmar congela» (el corte no es parte de lo congelado); el dinero y sus rutas, con `projects.billing.manage`.
- `CLAUDE.md`: BFF con el motivo escrito en el DTO; «hoy» es el de la empresa; TDD con evidencia; editar los `.cs` con la herramienta de edición.
- `.claude/rules/pruebas-y-entorno-local.md`: lo que no toca base ni HTTP va en unitarias.

## 5. Archivos

- `P.Application/ProjectBilling.cs`: `ProjectBillingCutFacts`, y el plan de cobro la usa.
- `P.Application/ProjectBillingDtos.cs`: los dos campos en `ProjectChargeDetailDto`, con su motivo.
- `P.Application/ProjectChargeDraftReader.cs`: `Plan` y `Settings` en la vista, en lugar de `Issuer`.
- `P.Application/ProjectChargeDraftWrites.cs`: `view.Plan.Issuer` al confirmar.
- `P.Application/ProjectChargeDrafts.cs`: el composer, con el reloj de la empresa.
- `T.UnitTests/ProjectChargeDraftWritesHandlerTests.cs`: los casos nuevos.
- `T.UnitTests/ProjectChargeDraftHandlerTests.cs` y `ProjectPreInvoicePdfHandlerTests.cs`: pasan el reloj al composer. `ProjectPreInvoicePdfMapperTests.cs`: su muestra pasa `null` en los dos campos.
- `T.IntegrationTests/ProjectChargeDraftsApiTests.cs`: un caso.
- `README.md`: los dos campos en el detalle de la sección del borrador (tarjeta 650).
- `.claude/rules/projects.md`: en la viñeta del corte vigente, el detalle del cobro se suma a la lista y se nombra `ProjectBillingCutFacts`.

## 6. Pasos

Un solo commit de código y pruebas, y otro de documentos.

**Paso 1. El corte en el detalle (CA-1, CA-3, CA-4).** Pruebas en `ProjectChargeDraftWritesHandlerTests` («hoy» es 23 de diciembre de 2026 y la cotización acordó el día 15):

- `TheDetailCarriesTheCutInForce`: el detalle del borrador trae `CutDay` 15 y `NextCutOn` 2027-01-15. Con el día cambiado a 10 en los ajustes (`ChangeBilling`), 10 y 2027-01-10.
- `AConfirmedChargeShowsTheCutOfToday`: se confirma el borrador, después se cambia el día a 10 y se relee: 10 y 2027-01-10; `charge.periodFrom` y `periodTo` no cambian.
- `ACutOnTheLastDayOfTheMonthTravelsAsNull`: con plan `Executed` y día nulo, `CutDay` nulo y `NextCutOn` 2026-12-31.
- `AFixedProjectHasNoCut`: el cobro de un hito de un proyecto `Fixed` trae los dos en `null`.

RED: no compila, faltan los campos. GREEN: §2.2. Las pruebas de `ProjectBillingHandlerTests` (`TheNextCutUsesTheTenantDay`, `TheCutDayOfTheFrozenPlanTravelsAndMovesTheNextCut`) siguen en verde sin tocarlas: fijan que extraer la regla no la cambió.

**Paso 2. Las cuatro respuestas (CA-2, CA-5).** Prueba `ProjectChargeDraftsApiTests.EveryAnswerWithTheDetailCarriesTheCutOfThePlan`: con el reloj fijo en 2026-12-22 y el día 10 guardado en los ajustes, crear el borrador (201), `PUT …/lines`, `GET` y `confirm` traen `cutDay` 10 y `nextCutOn` `"2027-01-10"`, lo mismo que `GET …/billing`.

**Paso 3. Documentos.** `README.md` y la regla.

| Criterio | Prueba | Paso |
| --- | --- | --- |
| CA-1 | `TheDetailCarriesTheCutInForce` | 1 |
| CA-2 | `EveryAnswerWithTheDetailCarriesTheCutOfThePlan` | 2 |
| CA-3 | `ACutOnTheLastDayOfTheMonthTravelsAsNull`, `AFixedProjectHasNoCut` | 1 |
| CA-4 | `AConfirmedChargeShowsTheCutOfToday` | 1 |
| CA-5 | Las pruebas de cobros que ya existen, sin cambiar sus aserciones | 1, 2 |

## 7. Atajos prohibidos

- Llamar a `BillingCut` directo, o copiar la condición de `nextCutOn`.
- Usar `DateTime.UtcNow` como «hoy».
- Dar valor por defecto a los dos campos del DTO: un `null` callado diría «último día del mes».
- Guardar el corte en el cobro.
- Volver a leer el plan de un borrador que la vista ya leyó.

Ningún atajo está aprobado en la tarjeta.

## 8. Lo que queda al criterio del implementador

- El orden de los parámetros nuevos del composer y los nombres locales.
- Los ayudantes de siembra de las pruebas.

Risk: bajo. Sólo suma dos campos de lectura.
