# WMS: productividad de los operarios para el supervisor — plan (backend)

Spec: [`2026-12-02-wms-productividad-supervisor-design.md`](../specs/2026-12-02-wms-productividad-supervisor-design.md), aprobado por el owner
el 2026-12-02. Rama `feature/wms-productividad-supervisor`. Tres bloques, un commit por tarea, RED antes que GREEN. Sin migración. En
`tests/ArchitectureTests/` sólo cambia `CompositionRootTests` (§10 del spec).

## Bloque 1 — Cálculo y períodos (Application, puro)

- **Tarea 1.1, cálculo del equipo.** `ProductivityCalculator`: se extrae la acreditación (`Credit`: persona, líneas, segundos, tipo y `shared`)
  y la usan `Compute` («Mi día», sin cambios) y `ComputeTeam`. Los turnos del equipo entran a la misma acreditación con su fin efectivo
  (§5.2). Tipos y DTO nuevos en `Productivity/TeamProductivity.cs`. Pruebas: `TeamProductivityCalculatorTests` (§11, cada fila de §5.3, tiempos,
  `byType`, `totals`, orden, lista de 200). `ProductivityCalculatorTests` no se toca.
- **Tarea 1.2, períodos y validador.** `TeamProductivityPeriods` (today, week, month, range; días que de verdad se leen) y el validador compartido
  con cada `errors` de §6.3. Pruebas: `TeamProductivityPeriodTests`.

## Bloque 2 — Permiso, lecturas, rutas y auditoría

- **Tarea 2.1, permiso.** `wms.productivity.read`: constante, definición, política, `admin` y «Supervisor de bodega». RED: `CompositionRootTests`;
  después `WarehouseRoleTemplatesTests`.
- **Tarea 2.2, lecturas y rutas.** Filtro por firmante, conteo, turnos del tenant; `TeamProductivityReader` (lo común de los dos handlers), los dos
  handlers, tope inyectable, registro y rutas. RED: `ProductivityRoutesTests` y `TeamProductivityApiTests` (resumen = detalle = «Mi día»,
  suspendido y quitado, aislamiento de bodega y tenant, 403, 422, tope, turno olvidado, medianoche, número de consultas).
- **Tarea 2.3, auditoría.** Puerto `IWmsProductivityAuditQueries`, una fila por clave y día local, guardada antes de responder. RED: las pruebas de
  auditoría de `TeamProductivityApiTests`. Se commitea junto con 2.2: así ningún commit deja las rutas respondiendo sin auditar.

## Bloque 3 — Documentación

- **Tarea 3.1.** README (las tres rutas de productividad, el permiso, los roles), `.claude/rules/wms.md` y el comentario de `IWmsProvisioner`
  (segunda excepción a «un GET no escribe»).

## Fuera de este plan

El gate, `docs/estado.md`, el merge, las tarjetas `[frontend]` y `[android]` y agregar el permiso a los roles de los tenants que ya tienen `wms`
(§12) los hace la sesión que cierra la rama o el owner.

## Desviaciones del spec

- **V-1, 403 sin cuerpo.** Sin el permiso, o con `wms` apagado, la respuesta es un 403 **sin cuerpo**: la política (`wms.productivity.read`, con
  `RequiredModules: [wms]`) responde antes del handler porque la máscara de módulos quita el permiso. El spec (§6.3) dice `authorization.denied`
  y `tenancy.module_not_enabled` con cuerpo. Pendiente de la respuesta del owner; el spec no se edita hasta entonces.
- **V-2, días extremos.** Los días que se **leen** (turnos, disponibilidad, tareas) de un rango extremo se recortan a `[2000-01-01, pasado mañana]`; los
  que se **responden** (`from` y `to` del contrato) no se recortan. Así `0001-01-01` o `9999-12-31` responden vacío en vez de reventar la lectura.
- **V-3, un solo commit.** Las lecturas (tarea 2.2) y la auditoría (tarea 2.3) van en un solo commit, para que ningún commit deje las rutas
  respondiendo sin auditar.
