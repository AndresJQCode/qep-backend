# 647 y 648 — Proyectos: horas del proyecto, no facturables y horas sin cobrar

- Tarjetas: <https://trello.com/c/nfHTIrKF> (647) y <https://trello.com/c/0JTc2gwG> (648). En la misma rama van tres deudas: 683, 696 y 706.
- Rama: `feature/project-time-billing-647`, desde `develop` `9aecc7732` (ya trae 645, 675 y 666).
- Rebanada 8 de 21 de la necesidad del cobro de proyectos (<https://trello.com/c/fU1UAO7s>).

En las rutas de este documento, `P` es `src/Modules/Projects` y `T` es `tests/Modules/Projects`.

## 1. Qué y por qué

Pedido, literal de la 647:

> **Qué y por qué.** Ver las horas de un proyecto con su estado de cobro y apartar las que no se le cobran al cliente.
>
> - `GET /projects/{id}/time-entries?from&to&memberId&state&page&pageSize` con `projects.read` (propuesto): historia, persona, fecha, `minutes`, `outOfScope`, `state` (`Unbilled`, `InDraft`, `Billed`, `NonBillable`), `chargeId`, `value` (`null` = sin `projects.billing.manage`, o sin rol).
> - `PUT /projects/{id}/time-entries/billable` {`entryIds[]`, `billable`} con `projects.billing.manage` (propuesto). 422 `projects.time_entry.billed`; 404 `projects.time_entry.not_found` (ya existe).
> - `PUT` y `DELETE` de un registro de tiempo (ya existen, cambian): 422 `projects.time_entry.billed` (propuesto) si ya se cobró.
> - El listado de tiempo por historia (ya existe, cambia): suma `billable` y `billed`.
> - Lo que no cambia: quién puede registrar, editar y borrar tiempo.
>
> Criterios de aceptación:
>
> - (A-1) Lo marcado como no facturable no entra en ningún cobro, y se puede revertir mientras no se haya cobrado.
> - (A-2) Si un registro de la lista ya se cobró, no cambia ninguno.
> - (A-3) Un registro cobrado no se edita ni se borra, tampoco con `projects.manage`.
> - (A-4) Sin `projects.billing.manage` ningún valor viaja en la respuesta.

Pedido, literal de la 648:

> **Qué y por qué.** Ver en un solo lugar las horas sin cobrar de todos los proyectos por lo ejecutado, para no dejar trabajo sin facturar.
>
> - `GET /projects/unbilled-time?projectId&memberId&through` con `projects.billing.manage` (propuesto).
> - Totales {`minutes`, `value`, `oldest`} y filas por colaborador {`projects[]`, `minutes`, `value`, `oldestDate`, `overdue`, `nonBillableMinutes`}.
> - El detalle por tarea de una fila sale de `GET /projects/{id}/time-entries`, de la tarjeta anterior.
>
> Criterios de aceptación:
>
> - (B-1) Sólo entran proyectos por lo ejecutado.
> - (B-2) Lo que está en un borrador cuenta como sin cobrar hasta que se confirme.
> - (B-3) Una hora anterior al último corte sale marcada con `overdue`.
> - (B-4) Las horas de alguien sin rol se cuentan en minutos y no suman valor.
> - (B-5) Los totales son de todo el filtro, no de una página.
> - (B-6) Sin permiso, o desde otro tenant, responde 403.

Fuera: cobrar las horas (650 y 651). Nada de esta rama escribe `charge_id` con un cobro: sólo lo lee, y lo suelta al marcar no facturable.

## 2. Diseño

### 2.1 Datos

`projects.project_time_entries` gana `billable boolean NOT NULL DEFAULT true` y `charge_id uuid NULL`. Un registro lo reclama a lo sumo un cobro.

- FK `charge_id → project_charges(id)` con `ON DELETE SET NULL`: el purgador borra los cobros **antes** que los registros, y un pod viejo también; con `NO ACTION` ese orden fallaría. Índice parcial `IX_project_time_entries_charge` con `charge_id IS NOT NULL`.
- CHECK `CK_project_time_entries_claim`: `billable OR charge_id IS NULL`.
- La migración sólo agrega. Un pod viejo inserta sin nombrar las columnas y toma el valor por defecto.

### 2.2 Estado de un registro

Se deriva al leer, nunca se guarda (`TimeEntryBilling.StateOf(billable, chargeStatus)` en Domain):

| `billable` | Cobro | Estado |
| --- | --- | --- |
| `false` | — | `NonBillable` |
| `true` | `Confirmed`, `Invoiced` o `Paid` | `Billed` |
| `true` | `Draft` | `InDraft` |
| `true` | ninguno o `Voided` | `Unbilled` |

La regla vive en un solo sitio para memoria y otro para SQL (el filtro `state`); una prueba de integración recorre los cinco estados de `ProjectChargeStatus` por los dos caminos. `chargeId` viaja sólo con `InDraft` y `Billed`.

### 2.3 Escribir

- **`PUT …/time-entries/billable`**: validador (`entryIds` entre 1 y 500 sin `Guid` vacío, `billable` obligatorio; ids repetidos se unifican); proyecto 404; registro que no está en ese proyecto 404 `projects.time_entry.not_found`; alguno cobrado 422 `projects.time_entry.billed`. Todo o nada, y el 404 va antes que el 422. Funciona con el proyecto pausado: apartar horas es cobro, no trabajo. Un registro que ya tiene ese valor no cambia. Marcar no facturable uno que está en un borrador lo suelta (`charge_id` a `null`). Sube `Version` del registro que cambia; auditoría `projects.time_entry.updated` con el campo `billable`, una por registro que cambió, en la misma transacción. Responde `204`: la pantalla está en una lista filtrada y paginada que sólo ella conoce, y la vuelve a pedir. Una carrera da 412 `concurrency.conflict`.
- **`PUT` y `DELETE` de un registro**: el 422 `billed` lo decide el agregado (`Project.EditTimeEntry`, `Project.RemoveTimeEntry`), después del 404, del 403 de dueño y del 422 `paused`, y antes que la fecha futura. No depende de `projects.manage`.
- **Listado por historia**: cada ítem suma `billable` y `billed`; `canEdit` es `false` si está cobrado.

### 2.4 Valor de una hora

`HourValue.Of(minutes, hourlyRate) = Round(minutes * rate / 60, 2, AwayFromZero)`, por registro. Un total suma valores ya redondeados: así la suma de la lista coincide con el total y con la futura línea del cobro. La tarifa sale de `ProjectRateCard` con el rol de la persona en ese proyecto. Es `null` sin rol, sin permiso o cuando la tarifa no es comparable (abajo).

**Moneda.** La tarifa de la configuración no guarda moneda: se entiende en la de la empresa. Si el rol no se cotizó y el proyecto está en otra moneda, la hora **no se valora** (`null`), en vez de rotular pesos como dólares.

### 2.5 `GET /projects/{id}/time-entries`

`projects.read`. `from` y `to` inclusivos (`from > to` es 422 en `to`), `state` por nombre (desconocido es 422 en `state`), página 25 por defecto y 100 como máximo (valores fuera de rango se normalizan, como en `ApiKeyRequestPaging`). Orden: fecha y creación descendentes, después `id`.

```
{ items: [{ id, storyId, storyKey, storyTitle, memberId, memberName, date, minutes, note, outOfScope, state, chargeId, value }],
  total, page, pageSize, currency }
```

`currency` es `null` sin `projects.billing.manage`; sin ese permiso tampoco se lee el plan ni las tarifas.

### 2.6 `GET /projects/unbilled-time`

`projects.billing.manage`. `through` es inclusivo.

```
{ totals: { minutes, values: [{ currency, value }], unpricedMinutes, nonBillableMinutes, oldest: { date, memberId, memberName, projectId, storyId, storyKey } | null },
  items: [{ memberId, memberName, projects: [{ id, name }], minutes, values, unpricedMinutes, oldestDate, overdue, nonBillableMinutes }],
  projectOptions: [{ id, name }], memberOptions: [{ id, name }] }
```

- Cuenta `Unbilled` e `InDraft`; `nonBillableMinutes` va aparte y no suma en `minutes`. Quien sólo tiene no facturables también sale, con `minutes` 0 y `oldestDate` `null`.
- Sin paginar: una fila por persona. Orden por nombre.
- `overdue`: alguna hora sin cobrar con fecha igual o anterior al último corte de **su** proyecto. El último corte es la fecha de corte más reciente estrictamente anterior a hoy (la del tenant).
- `projectOptions` y `memberOptions` no dependen de los filtros: son los proyectos por lo ejecutado y las personas con algo que no se ha cobrado. `memberOptions` incluye también a quien sólo tiene horas no facturables (sale en `items` con `minutes` 0, y sin la opción no se podría filtrar por esa persona). Sin ellas, al filtrar por un proyecto el selector perdería los demás.
- Un `projectId` o `memberId` sin coincidencias, de otra empresa o de un proyecto por cotización da la vista vacía, no 404.
- Un proyecto cotizado sin plan congelado es un dato roto: la vista lo omite y registra un `LogError` con el id del proyecto y el de su cotización (sin otros datos), como `ProjectAdvanceReader.ListWaitingAsync` y `ProjectDueMilestones`, en vez de caerse para toda la empresa. `GET …/billing`, que mira un solo proyecto, sigue lanzando.
- Consultas constantes: agrupar registros por proyecto, persona, `billable` y minutos con conteo y fecha mínima; proyectos; planes en lote (`FindManyAsync`); equipos en lote; roles; nombres. Nunca una por fila.

### 2.7 Día de corte

`ProjectPricing.CutDay` (637) entra a `ProjectsBillingPlan` como `int? CutDay`, **sin valor por defecto** para que cada constructor lo decida. `BillingCut.NextOn(today, cutDay)` y `BillingCut.LastBefore(today, cutDay)`; `null` es el último día del mes y un día que el mes no tiene cae en el último. `GET …/billing` deja de responder `cutDay: null` fijo y usa el del plan en `cutDay` y `nextCutOn`: si no, las dos pantallas darían cortes distintos.

## 3. Desviaciones del contrato aprobado

1. `value` de los totales y las filas de `unbilled-time` pasa a `values[] {currency, value}`: los proyectos pueden estar en monedas distintas y sumarlas da una cifra falsa.
2. Campos de más (`memberOptions` incluye a quien sólo tiene no facturables, ver §2.6): `unpricedMinutes` (explica por qué el valor no cubre todos los minutos), `nonBillableMinutes` en los totales (fila Total del prototipo), `oldest` como objeto (el prototipo muestra persona e historia), `projectOptions` y `memberOptions`, `currency` en la lista del proyecto.
3. `value` también es `null` si la tarifa de la configuración está en otra moneda que el proyecto. Queda abierta para el owner la decisión de la 645: si las tarifas de la configuración deben llevar moneda.
4. `GET …/billing` responde el `cutDay` real.

## 4. Deudas del lote

- **706:** se quita `ThePlanCarriesTheRatesFrozenInTheQuotation` después de comprobar que `AQuotedRoleKeepsItsRateAfterTheSettingsChange` cubre lo que afirma; lo que no cubra se pasa a esa prueba.
- **683:** `sql-entre-modulos.md` nombra `IX_invoices_tenant_project_charge` en `InvoicingOpenInvoiceCheck`; la auditoría de una factura de cobro lleva `projectChargeId`, y la de una factura de pedido sale igual que hoy. El **Cobro** ya está en el glosario. `Invoice.PendingForProjectCharge` se queda: lo usará la 677.
- **696:** la descripción de `reporting.orders.read` nombra pedidos, ventas del POS y cobros de proyecto; `projects.md` documenta que el informe de ventas lee `projects.project_charges` sin `projects.billing.manage`.

## 5. Bloques

1. **A — deudas:** 706, 683, 696. Un commit cada una.
2. **B — 647:** migración y mapeo; dominio (estado, no facturable, cobrado); valor de la hora; listado del proyecto; `PUT billable`; `PUT`, `DELETE` y listado por historia; README y glosario («Hora no facturable»).
3. **C — 648:** día de corte y `BillingCut`; `GET …/billing`; `unbilled-time`; README, regla `projects.md` y glosario («Por lo ejecutado»).

## 6. Pruebas

| Criterio | Dónde |
| --- | --- |
| A-1, A-2, A-3 | Unitarias del dominio y del handler; integración por HTTP con un cobro sembrado en cada estado |
| A-4 | Integración: con `projects.read` y sin `projects.billing.manage`, `value` y `currency` son `null` |
| B-1 a B-5 | Unitarias del compositor e integración con un proyecto en blanco, uno `Executed` cotizado y uno `Fixed` |
| B-6 | Integración: 403 sin permiso y desde otro tenant |
| Migración | Una fila insertada sin las columnas nuevas queda facturable; el CHECK rechaza no facturable con cobro; el purgador borra una empresa con horas cobradas |
