# WMS: productividad de los operarios para el supervisor — diseño (backend)

Fecha: 2026-12-02. Estado: **aprobado por el owner el 2026-12-02** con un comentario en la tarjeta («aprobado»): el contrato de §6, D-1 a D-5
según la recomendación (§13) y el cambio de `CompositionRootTests` de §10 (137 a 138 permisos y la plantilla «Supervisor de bodega»).
Repo: `qep-backend`, rama `feature/wms-productividad-supervisor` (desde `develop` `f9027d9d5`). Tarjeta: <https://trello.com/c/RMW035rv>.
Base: [`2026-12-02-wms-mi-dia-design.md`](2026-12-02-wms-mi-dia-design.md) («Mi día», tarjeta <https://trello.com/c/ub6gvlJB>), ya en
`develop` (merge `668515d46`).

## 1. Pedido literal

> **Qué y por qué.** El owner quiere una pantalla donde el supervisor vea la productividad de cada operario de la bodega (2026-12-02, por chat). Decisión del owner: en este tema prima un proceso eficiente y con buenas prácticas; lo legal (Ley 1581) se revisa después y, si hace falta, los empleados firman un otrosí.
>
> **Base que ya existe:** el cálculo de «Mi día» (https://trello.com/c/ub6gvlJB, rama `feature/wms-mi-dia`). Ya tiene la duración por tramos de reclamo menos pausa y fuera de turno, la acreditación a quien cerró, «Hoy» por día de turno y la semana de lunes a hoy.
>
> **Propuesta (la confirma el spec):**
> - Un permiso nuevo, por ejemplo `wms.productivity.read`, para supervisores.
> - Un endpoint por bodega y período, con las cifras por operario: tareas terminadas, líneas por hora, minutos promedio por tarea, tiempo trabajado, tiempo en pausa, extensiones de turno y desglose por tipo de tarea.
> - El detalle de un operario: sus tareas del período, con duración.
> - Auditoría de quién consulta la productividad de quién.
>
> **Decisiones pendientes (para el spec):** el permiso nuevo o reutilizar `wms.task.manage`; los períodos (hoy, semana, mes, rango); si entran las comparaciones y un ranking; y el formato de exportación.
>
> **Para el cliente:** crear la tarjeta `[frontend]` con el contrato final.
>
> TDD. Spec y plan antes de implementar.

## 2. Alcance

**Primera entrega:** dos lecturas (resumen de la bodega y detalle de una persona), el permiso y la auditoría de la consulta.

**Fuera, a propósito:** exportación y ranking (D-5), metas, comparación con el período anterior, serie por día, desglose de pausas por
motivo, tiempo sin señal, avisos en vivo, vista de varias bodegas juntas, materializar cifras, copiloto y purga de historial. Nada de eso
exige rehacer este contrato: se agregaría.

**No cambia:** `GET …/me/productivity` (ruta, cifras, promedio anónimo con 3 personas además de quien consulta y múltiplos de 5),
`GET …/operators`, `GET …/operator-shifts`, el resumen del turno de `GET /me/availability`, el motor de tareas, el ledger ni la
disponibilidad. El promedio anónimo sigue protegiendo entre compañeros; el permiso nuevo es para otro público.

## 3. Estado actual (verificado en `f9027d9d5`)

- **Cálculo:** `ProductivityCalculator` (`Modules.Wms.Application/Productivity/ProductivityCalculator.cs`) es puro y ya acredita **todas** las
  tareas de la bodega para el promedio (`credited`), pero `Compute` sólo devuelve las cifras de una persona. No calcula tiempo de turno, de
  pausa, extensiones ni desglose por tipo: eso es nuevo.
- **Lecturas:** `ProductivityReadQueries` (`Infrastructure/Persistence`) se apoya en `IX_tasks_completed (tenant_id, warehouse_id,
  completed_at) WHERE status = 'Done'`, `IX_task_events_task` e `IX_operator_availability_events_member`. `ListShiftsAsync` pide turnos
  **por membresía** y no trae bodega, fin vigente ni extensiones.
- **Particiones:** en el WMS sólo `wms.stock_movements` está particionada (`InventoryLedgerSql.cs:26`), y esta feature **no la lee**. Tareas,
  hechos, turnos y disponibilidad son tablas normales.
- **Turnos:** `OperatorShift` (`Domain/Shifts/OperatorShift.cs`) tiene `WarehouseId` (donde inició; cambiar de bodega no la mueve),
  `BusinessDay`, `EndsAt`, `EndedAt`, `ExtendedMinutes` y `ClosesAt(tolerancia)`. Las extensiones son filas (`ListExtensionsAsync`). **El
  cierre automático está apagado por defecto** (`WmsShiftOptions.AutoCloseEnabled`), así que puede haber turnos abiertos por días.
- **Membresías:** el WMS no escucha `membership-suspended` ni `membership-removed`: suspender o quitar a alguien no cierra su turno.
  `FindNamesAsync` trae el nombre en cualquier estado. `WmsUserReferenceProbe` impide purgar a quien tiene historia en el WMS.
- **Tipos:** nueve (`Move, Count, Putaway, Replenish, Pick, Pack, Stage, Exchange, CrossDock`). `Pack` cierra con `FinishPack`, firmado por
  quien empaca, y empacar graba `LineConfirmed`: se acredita con la misma regla.
- **Hora del cierre:** `completed_at` es la hora del escaneo y puede llegar hasta 30 días tarde (`LedgerEntryRules.MaxPastDays`): **las
  cifras de un período pasado pueden cambiar** cuando un celular sincroniza.
- **Auditoría:** `IWmsAuditRecorder` acumula en `WmsDbContext` y guarda `changed_fields` como objeto JSON. El único índice de `audit.entries`
  además de la clave es `(tenant_id, occurred_at)`. No encontré un `GET` que la muestre: hoy se consulta en la base. Precedente para no
  auditar de más: `AutomationsAuditQueries.HasDraftSavedSinceAsync`.
- **Permisos:** 22 constantes en `WmsPermissions`. Las plantillas de rol de bodega se siembran al prender `wms` y **nunca pisan un rol
  existente** (README). `admin` es rol de sistema en código.
- **Android:** «Mi día» muestra la nota fija «Solo tú ves esta pantalla. Las esperas entre tareas no cuentan.» (`MyDayScreen.kt:127`,
  `develop` `893bc5a`). Con esta feature el supervisor verá esas cifras: la frase queda engañosa (§12).

## 4. Períodos

| `period` | `from` – `to` |
|---|---|
| `today` (por defecto) | la fecha local de ahora en la **zona efectiva de la bodega** (`ShiftZones.EffectiveAsync`) |
| `week` | del lunes de esa semana a hoy |
| `month` | del día 1 del mes a hoy |
| `range` | los que lleguen, ambos incluidos, **31 días como máximo** |

- El «Hoy» de «Mi día» sale del turno de una persona y **no sirve para un equipo**. Aquí es la fecha local, como en la lista de turnos del
  supervisor (`ListOperatorShiftsHandler`). Consecuencia: a la 01:30, la Noche que empezó ayer sale en ayer; el supervisor pide un `range` de
  ayer a hoy. Un `to` futuro se acepta (no hay datos) y no hay límite de antigüedad.
- Cada tarea va al `business_day` del turno de la persona que contiene el cierre; sin turno, a su fecha local (regla de «Mi día»).
- La ventana de tareas es la de «Mi día»: `[StartOfDayUtc(from), EndOfDayExclusiveUtc(to) + 24 h)`, con turnos desde `from − 1` para excluir
  lo que es del día anterior.
- Enum propio para el período: agregar `Month` a `ProductivityPeriod` haría que `ProductivityPeriods.Resolve` lo tratara como `Today`, sin
  error.

## 5. Definición de cada cifra

### 5.1 Las de «Mi día», con la misma regla

| Cifra | Regla |
|---|---|
| `tasksCompleted` | Tareas `Done` de la bodega acreditadas a la persona: firmó el `Completed` **y** tiene al menos un hecho de línea propio. |
| `lineCount` | Líneas `Done` o `Short` de esas tareas. |
| `taskSeconds` | Σ tramos de reclamo unidos, menos pausa y fuera de turno. |
| `linesPerHour` | `lineCount` entre `taskSeconds` en horas, entero `AwayFromZero`; `0` sin tiempo. **Es por hora en tarea, no por hora de turno.** |
| `avgTaskMinutes` | `taskSeconds / tasksCompleted` en minutos, entero `AwayFromZero`; `0` sin tareas. |

Van exactas, no en múltiplos de 5: quien tiene el permiso ve a personas con nombre.

### 5.2 Las del turno (nuevas)

Salen de los turnos **iniciados en esta bodega** con `business_day` en `[from, to]`:

- **Fin efectivo** = `min(ended_at ?? ahora, ClosesAt(tolerancia))`, nunca antes del inicio, con la tolerancia vigente de `wms.settings`. Sin
  ese tope, un turno olvidado con el cierre automático apagado sumaría días enteros «trabajados». El costo: quien siguió de verdad sin tocar
  «Seguir trabajando» pierde ese excedente (D-4).
- `workedSeconds` = Σ (fin efectivo − inicio) menos (`Paused` ∪ `OffShift`) dentro de ellos. Incluye las esperas entre tareas: es tiempo
  disponible, no tiempo en tarea.
- `pausedSeconds` = Σ `Paused` dentro de los turnos, con cualquier motivo.
- `extensions` y `extendedMinutes` = cuántas extensiones tienen esos turnos y cuántos minutos concedieron (concedidos, no trabajados).
- `openShifts` = turnos sin `ended_at`: la cifra todavía sube, o la persona olvidó cerrar.

`taskSeconds` puede superar a `workedSeconds` (tareas hechas aquí con el turno iniciado en otra bodega, sin turno o después del tope), así que
**no se manda un porcentaje de ocupación**.

### 5.3 Casos con trampa

| Caso | Qué pasa |
|---|---|
| Tarea `Cancelled` | No cuenta. El tiempo gastado en ella sólo se ve en `workedSeconds`. |
| Cerrada por el supervisor (cancela la última línea) o por el sistema | No es de nadie. Va a `uncreditedTasks`, por la fecha local del cierre: un total que no cierra se explica con un campo. |
| Reasignada o compartida | Entera para quien la cerró, con sólo sus tramos: su `linesPerHour` sube y el anterior no recibe nada. Se marca con `shared` (otra membresía tiene un hecho de línea en la tarea) y `sharedTasks`. Contar líneas propias haría que supervisor y operario vieran números distintos. |
| `Short` | Cuenta como terminada y su línea suma. |
| Cruce de medianoche | Todo va al `business_day` del turno: tareas y tiempo. |
| Cierre en la ventana de inicio anticipado | 2026-12-03 (decisión del owner, tarjeta YH7rd6K2, opción A): una tarea que no cayó dentro de ningún turno pero se cerró a lo sumo `shift_grace_minutes` antes de que abriera uno (el turno de las 00:00 abierto a las 23:50) es del `business_day` de ese turno, en el equipo y en «Mi día»; sin turno, la fecha local del cierre. Cambian las cifras, no la forma de las respuestas. |
| Turno abierto | Cuenta hasta ahora, con el tope de §5.2. El mismo fin efectivo decide el día de una tarea; si no, un turno olvidado del lunes se llevaría las tareas del martes. Sólo lo cerrado después de ese fin puede caer en otro día que en «Mi día», que no se toca. |
| Varias bodegas | La tarea va a su bodega y el turno a donde inició: sumar bodegas no duplica. `shiftsElsewhere` dice cuántos turnos del período inició en otra, y por qué `shift` puede ser nulo con tareas hechas. |
| App vieja o sin turnos | `shift: null`, no ceros; las cifras de tarea salen igual. |
| En turno y sin tareas cerradas | Sale, con ceros: es justo lo que el supervisor busca. Una tarea en curso no cuenta hasta cerrarse. |
| Suspendido o quitado | Su historia no desaparece: sale con su nombre y `active: false`. |
| Sincronización tardía | Cambia cifras pasadas (§3). No se congela nada. |
| Tipos distintos | Una línea de `Stage` es una placa y una de `Pick`, un producto: comparar totales engaña. Por eso va `byType`. |

**Población:** quienes tienen al menos una tarea acreditada **o** un turno iniciado en la bodega en el período.

## 6. Contrato

Prefijo `/api/v1/tenants/{tenantId:guid}/wms`. Política `wms.productivity.read` en las dos rutas; no exige permiso de tipo de tarea.

### 6.1 Resumen: `GET /warehouses/{warehouseId:guid}/productivity?period=&from=&to=`

```jsonc
{
  "warehouseId": "…",
  "period": "Week",                       // Today | Week | Month | Range
  "from": "2026-11-30", "to": "2026-12-02",
  "timeZone": "America/Bogota",
  "totals": { "tasksCompleted": 41, "lineCount": 310, "taskSeconds": 27000, "linesPerHour": 41, "avgTaskMinutes": 11 },
  "uncreditedTasks": 2,
  "operators": [
    {
      "memberId": "…",
      "name": "Ana Ruiz",                 // null si el directorio ya no lo tiene
      "active": true,
      "figures": { "tasksCompleted": 20, "lineCount": 160, "taskSeconds": 13200, "linesPerHour": 44, "avgTaskMinutes": 11 },
      "sharedTasks": 1,
      "shift": {                          // null sin turnos iniciados aquí en el período
        "shifts": 3, "openShifts": 1, "workedSeconds": 75600, "pausedSeconds": 5400, "extensions": 1, "extendedMinutes": 60
      },
      "shiftsElsewhere": 0,
      "byType": [                         // los nueve tipos, siempre
        { "type": "Move", "figures": { "tasksCompleted": 0, "lineCount": 0, "taskSeconds": 0, "linesPerHour": 0, "avgTaskMinutes": 0 } }
      ]
    }
  ]
}
```

- Todo entero; los segundos, `long`. **Nulos posibles:** sólo `name` y `shift`.
- `totals` suma lo acreditado y sus tasas son agregadas (total de líneas entre total de horas): la pantalla no puede sumar tasas.
- `byType` viaja **completo** y en el orden del enum, también en cero.
- `active`: membresía activa con `wms.document.read` hoy (la regla del tablero de operarios).
- Orden: `name` sin distinguir mayúsculas, los nulos al final, luego `memberId`. Sin operarios: lista vacía y `totals` en ceros.
- Sin paginar: es el equipo de una bodega y la pantalla ordena la tabla completa.

### 6.2 Detalle: `GET /warehouses/{warehouseId:guid}/productivity/{memberId:guid}?period=&from=&to=`

```jsonc
{
  "warehouseId": "…", "period": "Week", "from": "2026-11-30", "to": "2026-12-02", "timeZone": "America/Bogota",
  "operator": { },                        // el mismo objeto de operators[]
  "completed": [
    { "taskId": "…", "number": "T-0041", "type": "Putaway", "lineCount": 8, "completedAt": "2026-12-01T15:32:10Z", "durationSeconds": 540, "shared": false }
  ],
  "completedTruncated": false
}
```

La más reciente primero, hasta **200**; `completedTruncated` explica la diferencia con `figures.tasksCompleted`, y la salida es acotar el
período. Las cifras son las mismas del resumen. Una persona del tenant sin actividad: 200 con ceros, `shift: null` y lista vacía.

### 6.3 Errores

| Status | Código | `errors` | Cuándo |
|---|---|---|---|
| 403 | `authorization.denied` | — | Tenant ajeno, bodega ajena o inexistente; `memberId` sin nombre en el directorio del tenant **ni** datos en esta consulta. Nunca 404. |
| 403 | **sin cuerpo** | — | Falta el permiso o `wms` está apagado: responde la política antes que el handler, como en todo el WMS (V-1, aceptada por el owner el 2026-12-02: «Si»). |
| 422 | `validation.failed` | `period` | No es `today`, `week`, `month` ni `range` (sin distinguir mayúsculas; ausente = `today`). |
| 422 | `validation.failed` | `from`, `to` | Con `range`: falta o no es `yyyy-MM-dd`; `from` posterior a `to` (en `from`); más de 31 días (en `to`). Con otro `period`: la fecha que sobra. |
| 422 | `wms.productivity.too_many_tasks` (**nuevo**) | sin campo: es código de dominio | Más de 10 000 tareas cerradas en la ventana (§9). «Hay demasiadas tareas en el período. Escoge uno más corto.» |

`period`, `from` y `to` se enlazan como texto, como `day` en `operator-shifts`, para que un valor malo sea un 422 con su campo.

## 7. Diseño

1. **Api:** las dos rutas en `ProductivityEndpoints`.
2. **Application** (`Productivity/`): dos consultas con su handler y un validador compartido. Orden del handler: `WmsAuthorization` → bodega
   propia → validador → zona y período → lecturas → cálculo → auditoría (§8.2) → respuesta.
3. **`ProductivityCalculator`:** se extrae la acreditación (persona, líneas, segundos, tipo y `shared` por tarea) y la usan `Compute`, que
   responde igual que hoy, y el cálculo del equipo. **Una sola regla, dos vistas:** no se copia en SQL.
4. **`IProductivityReadQueries`:** `ListCompletedTasksAsync` gana un filtro opcional por firmante del `Completed` (detalle); un conteo de tareas
   de la ventana (el tope); y los turnos **del tenant** con `business_day` en `[from − 1, to]`, con bodega, `ends_at`, `end_kind` y
   `extended_minutes`. Las extensiones salen de `ListExtensionsAsync`.
5. **Disponibilidad:** la ventana abarca los tramos **y** los turnos, para las membresías de los dos grupos. Se conservan los filtros
   `KnownTaskValues`, `KnownShiftValues` y `KnownAvailabilityValues`.
6. **Aislamiento:** toda lectura recibe `tenantId`; hechos y líneas se leen por ids de tareas ya filtradas por tenant y bodega. El permiso vale
   para todas las bodegas del tenant: el alcance por bodega es de la fase 3 (`member_scopes`, que hoy nadie lee) y `EnsureAsync` ya recibe
   `warehouseId`.
7. **Realtime, outbox, workers y estado por pod:** ninguno.

## 8. Permiso y auditoría

### 8.1 Permiso `wms.productivity.read` (D-1)

- Constante en `WmsPermissions`; `PermissionDefinition` «Ver la productividad de los operarios», categoría `Bodegas`, riesgo `high` (datos de
  personas), `RequiredModules: [wms]`, `Shape("wms.productivity", "Productividad de operarios", "read")`; **y su política** en
  `AddAuthorization`: sin ella el síntoma es 500, no 403.
- Roles: `admin` (código, llega solo) y la plantilla «Supervisor de bodega». **No** va en «Operario de bodega».
- **Tenants que ya tienen `wms`:** su «Supervisor de bodega» no se toca. Hasta que alguien lo agregue en la consola de roles, sólo `admin` ve
  la pantalla. Es lo mismo que se hizo con recepción, picking y empaque; editar roles por migración pisaría los que el tenant cambió.

### 8.2 Auditoría (D-2)

- Acción `wms.productivity.viewed`, actor `SubjectId`, `changed_fields` con `period`, `from`, `to` y `warehouseId`. En el detalle, el recurso es
  `wms.operator_productivity` con la membresía consultada; en el resumen, `wms.warehouse` con la bodega (significa «vio a todo el equipo en
  ese período»; no se lista a cada persona).
- **Sin inundar:** se escribe **una vez por día local** para el mismo actor, recurso, bodega, `from` y `to`. Refrescar o volver a la pestaña no
  suma filas; abrir a 20 personas son 20 filas, y ése es el dato pedido.
- La consulta previa se acota por `tenant_id` y `occurred_at` desde el inicio del día (índice existente) y va en un puerto propio del WMS, como
  el de Automations. Dos peticiones simultáneas pueden dejar dos filas: inofensivo, sin candado ni índice único.
- Se guarda **antes** de responder: si la auditoría falla, no salen datos. Un 403 o un 422 no audita.
- Es la **segunda excepción** a «un GET no escribe» del módulo (la primera es `IWmsProvisioner`, P-8). Se anota ahí y en
  `.claude/rules/wms.md`.

## 9. Coste y migración

**Migración: ninguna.**

- **Tareas:** `IX_tasks_completed` acota por bodega y fecha; hechos y líneas van por tarea. El costo crece con las tareas del período y se
  calcula en memoria: 10 000 tareas con unos 15 hechos son ~150 000 filas livianas (**estimación, sin medir**). De ahí el tope, que se
  comprueba con un conteo antes de leer hechos (en el detalle, con el filtro de la persona).
- **Turnos:** `IX_operator_shifts_day` es `(tenant_id, warehouse_id, business_day)`; sin bodega sólo aprovecha el tenant. Es una fila por
  persona y turno: aceptable hoy, y «Mi día» ya los lee sin bodega.
- **Disponibilidad:** el último cambio anterior a la ventana recorre la historia previa de cada persona (`ROW_NUMBER`, heredado de «Mi día») y
  crece sin purga. Si pesa, se cambia la consulta (un `LATERAL … LIMIT 1` por persona, con el índice actual), no el esquema.
- **Siguiente paso si el mes choca con el tope o tarda demasiado:** materializar por persona y día, en otra tarjeta. No ahora: metería una
  escritura en el cierre de tareas.

## 10. Arquitectura: requiere autorización del owner

- Cambia `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs`: el total de permisos (137 → 138, o el que haya al mergear), la
  lista del WMS con su `Shape`, los que lleva una plantilla de bodega y el conjunto exacto del supervisor. `test-feature.ps1` lo marcará.
- `WmsLayerTests` **no** cambia: todo vive en Application, Infrastructure y Api, sin referencias nuevas entre módulos ni adaptador nuevo en
  Bootstrapper (`IWmsMemberDirectory` alcanza). `MultiReplicaInventory` tampoco.
- Contrato HTTP nuevo (§6); ninguno existente cambia.

## 11. Pruebas (TDD, RED antes que GREEN)

**Unitarias**
- El equipo y «Mi día» dan las mismas cifras con los mismos datos; las pruebas actuales de `Compute` pasan sin tocarlas.
- Cada fila de §5.3: cancelada, cierre del supervisor en `uncreditedTasks`, reasignada con `shared`, `Short`, medianoche, turno en otra
  bodega, sin turno (`shift` nulo), en turno sin tareas, `Pack`.
- Tiempo: pausa dentro, a caballo y heredada de antes del turno; turno abierto; turno olvidado con tope, también para el día de la tarea;
  extensiones; un turno de `from − 1` no suma tiempo.
- `byType` completo en cero, `totals` agregado, orden con nombre nulo, lista cortada en 200.
- Períodos: lunes, día 1, 31 días sí y 32 no, y cada `errors` de §6.3.

**Integración** (`MovableClock`, Postgres, filtradas por nombre)
- Resumen y detalle coinciden, y el detalle coincide con `me/productivity` de esa persona.
- Suspendido y quitado salen con `active: false`; lo de otra bodega y de otro tenant no sale.
- 403: tenant ajeno, bodega ajena o inexistente, `memberId` de otro tenant, sólo `wms.task.manage`, módulo apagado. 422 por campo y por tope
  (tope inyectable, no 10 001 tareas).
- Auditoría: la primera consulta escribe y la repetida no; otro período, otra persona, otro actor u otro día local, sí; un 403, no; si la
  escritura falla, no hay datos en la respuesta.

**Roles:** `WarehouseRoleTemplatesTests` (conjunto del supervisor; un rol existente no se pisa) y `CompositionRootTests`.

## 12. Despliegue y clientes

1. Backend, sin migración: pods viejos y nuevos conviven (los viejos responden 404 a las rutas nuevas).
2. Con **todos** los pods nuevos, agregar `wms.productivity.read` al «Supervisor de bodega» de los tenants que ya tienen `wms`.
3. Frontend: oculta la entrada sin el permiso y puede ordenar la tabla por cualquier columna.

Al mergear, con `qcode-dev-ai:entregar-al-otro-repo`: tarjeta `[frontend]` con §6, y tarjeta `[android]` para cambiar la nota de «Mi día»
(§3), que conviene publicar **antes** de dar el permiso a los supervisores. Texto sugerido: «Tus compañeros no ven estas cifras; tu supervisor
sí. Las esperas entre tareas no cuentan.» El README documenta las rutas y el permiso; hoy tampoco trae `me/productivity`, y se agrega en el
mismo cambio.

**Rollback:** revertir el código; no queda esquema. Antes conviene quitar el permiso de los roles editados (no verifiqué cómo trata el código
viejo un permiso desconocido en un rol).

## 13. Decisiones del owner (aprobadas el 2026-12-02 según la recomendación)

1. **D-1 Permiso.** *Recomiendo* `wms.productivity.read` nuevo, en `admin` y «Supervisor de bodega», a mano en los tenants que ya tienen `wms`:
   separa repartir tareas de ver el rendimiento de las personas. *Alternativa:* reutilizar `wms.task.manage`; no hay trabajo de roles ni
   cambia `CompositionRootTests`, pero lo ve todo el que asigna tareas y separarlo después le quita acceso a alguien.
2. **D-2 Auditoría.** *Recomiendo* una fila por actor, persona (o bodega, en el resumen), período y día, y no responder si no se puede auditar.
   *Alternativa:* una fila por petición: exacta en número de vistas, pero crece con cada refresco.
3. **D-3 Períodos y topes.** *Recomiendo* hoy, semana, mes y rango de hasta 31 días, 10 000 tareas, y «hoy» como fecha local de la bodega.
   *Alternativa:* sólo hoy y semana en la primera entrega, sin tope de tareas.
4. **D-4 Turno olvidado abierto.** *Recomiendo* contar hasta el fin vigente más la tolerancia. *Alternativa:* hasta la hora real de cierre: no
   pierde el tiempo extra sin registrar, pero un olvido infla el tiempo trabajado.
5. **D-5 Ranking y exportación.** *Recomiendo* ninguno en esta entrega: los totales y ordenar la tabla por columna bastan para comparar, y un
   puesto único mezcla tipos de trabajo. Si se pide exportar, será Excel por correo con el molde de `ExportStock`. *Alternativa:* incluir ya el
   Excel, que agrega un constructor de libro, otra ruta y su auditoría.

Aprobar el spec incluye el contrato de §6, el permiso y el cambio de `CompositionRootTests` de §10.

Risk: medio. Sin migración ni cambios en el motor de tareas, pero expone rendimiento individual (lo crítico es permiso, aislamiento y auditoría), un GET pasa a escribir auditoría y el costo de un mes está estimado, no medido.
