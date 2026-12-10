# Eliminar una empresa con nómina, RRHH, préstamos, contratos de servicio y WMS (rebanada 4 de 5): diseño

Tarjeta: [backend] Eliminar empresa: nómina, RRHH, préstamos, contratos de servicio y WMS, <https://trello.com/c/uOI4ebIB> · Rama:
`feature/tenant-deletion-payroll-wms` · Base: `develop` `3a246ee83` (rebanadas 1, 2 y 3 mergeadas:
[`2026-12-08-tenant-deletion-core-design.md`](2026-12-08-tenant-deletion-core-design.md),
[`2026-12-09-tenant-deletion-sales-design.md`](2026-12-09-tenant-deletion-sales-design.md),
[`2026-12-09-tenant-deletion-messaging-design.md`](2026-12-09-tenant-deletion-messaging-design.md))

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta):**

> Qué y por qué. Que se pueda eliminar una empresa con nómina o inventario: purgadores de Payroll, Hr, Loans, ServiceContracts
> (`billing`) y Wms. Necesidad: https://trello.com/c/eGkNd96U. Rebanada 4 de 5.

**Contrato aprobado por el owner (2026-12-08), copiado:**

- Rutas, campos y errores: los de la rebanada 1; aquí se llena `payrollPeriods`.
- Arquitectura: excepción al trigger de inmutabilidad de `wms.stock_movements` que sólo funcione durante la eliminación de esa
  empresa; la migración no borra datos en su `Up`. La tabla está particionada por mes y mezcla empresas: nada de TRUNCATE ni de soltar
  particiones.
- Lo que no cambia: fuera de una eliminación el ledger sigue sin admitir UPDATE ni DELETE.

**Criterios de aceptación (copiados):**

1. Se elimina una empresa con periodos de nómina, contratos con PDF y movimientos de inventario.
2. Los movimientos de otras empresas quedan intactos.
3. Un DELETE sobre el ledger fuera de una eliminación sigue fallando.
4. Ningún módulo responde ya `deletion_unsupported_data`; la prueba de cobertura no tiene tablas pendientes.

«Contratos con PDF» son los contratos laborales de RRHH (`hr.employment_contracts.document_file_id`, y los demás PDF de Hr): el
esquema `billing` de ServiceContracts no guarda archivos (verificado: sin `IObjectStorage`, `file_id` ni PDF en ese módulo).

Fuera: la baja en los proveedores (rebanada 5). Habilita: ninguna. Decisiones pendientes del owner en la tarjeta: ninguna.

Prototipo: no aplica (backend)
Necesidad: https://trello.com/c/eGkNd96U
Evidencia: ninguna. No se crea ni cambia ningún endpoint ni campo. `payrollPeriods` ya viaja en la vista previa desde la rebanada 1
(hoy lo cuenta `TenantDeletionPendingData`); aquí sólo cambia quién lo cuenta. `tenancy.tenant.deletion_unsupported_data` sigue en el
código y en el contrato, pero con la lista pendiente vacía ninguna empresa real lo recibe (§2.7).

Regla dura: el `Up` de la única migración nueva **no borra datos**. Sólo reemplaza el cuerpo de la función `wms.reject_ledger_mutation()`
con `CREATE OR REPLACE FUNCTION`: no hay `DELETE`, `TRUNCATE`, `DROP` de tabla o columna, conversión con pérdida ni `UPDATE`. Las filas
del ledger las borra el purgador en tiempo de ejecución, no la migración (§2.5). Antes del merge se le informa al owner el resultado de
revisar ese `Up`.

## 2. Diseño

### 2.1 Términos (de `docs/glosario.md`, sin términos nuevos)

- **Empresa** (`Tenant`): Espacio de trabajo con sus propios datos y usuarios.
- **Eliminación de empresa** (`TenantDeletion`): Borrado irreversible de una **Empresa**, distinto de inactivarla.

Como en las rebanadas anteriores, «purgador» es una implementación de `ITenantDataPurger` (`BuildingBlocks.Application`). «Excepción
del ledger» es el permiso, limitado a una transacción y a una empresa, que §2.5 abre en `wms.reject_ledger_mutation()`.

### 2.2 Piezas, capa y patrón

| Pieza | Capa / módulo | Patrón del repo |
| --- | --- | --- |
| `PayrollTenantDataPurger` (cuenta `PayrollPeriods`) | `Modules.Payroll.Infrastructure/Persistence` | Purgador SQL por `tenant_id`, idempotente, como `SchedulingTenantDataPurger`; conteo como el de `MessagingTenantDataPurger` |
| `HrTenantDataPurger` | `Modules.Hr.Infrastructure/Persistence` | Purgador SQL |
| `LoansTenantDataPurger` | `Modules.Loans.Infrastructure/Persistence` | Purgador SQL |
| `ServiceContractsTenantDataPurger` (`Source => "service_contracts"`, esquema `billing`) | `Modules.ServiceContracts.Infrastructure/Persistence` | Purgador SQL. El `Source` va en snake_case como `"api_access"` |
| `WmsTenantDataPurger` | `Modules.Wms.Infrastructure/Persistence` | Purgador SQL; el ledger por lotes commiteados, como el avance por lotes de `QuotationsTenantDataPurger` y `StorageTenantDataPurger` |
| Migración `AllowLedgerPurgeOnTenantDeletion` y su SQL en `LedgerTenantPurgeSql` (`Up`, `Down`) | `Modules.Wms.Infrastructure/Persistence` (+ `Migrations/`) | Migración con SQL propio en una clase de constantes, como `DeleteExistingWarehousesSql` + `20261205031323_DeleteExistingWarehouses`. `InventoryLedgerSql` no se edita: es historia de `AddInventoryLedger` |
| Guarda en `WmsInventoryEventsProcessor.ProcessAsync` | `Modules.Wms.Infrastructure/Messaging` | La guarda de eliminación de la rebanada 3 (`ITenantDeletionState`), como `RunProcessor` o `MediaCopyProcessor`; el mensaje se marca procesado sin efecto, como un payload malformado (`LogMalformed`) |
| `TenantDeletionPendingData` | `src/Bootstrapper` | Queda con la lista vacía y `CountAsync` en cero (§2.7) |

Cada purgador nuevo se registra con `services.AddScoped<ITenantDataPurger, …>()` en el `*InfrastructureExtensions.cs` de su módulo y
declara `Stage => TenantDataPurgeStage.Default` (§2.4). Ninguno cuenta otra cosa que `PayrollPeriods`: `TenantDataCounts` no tiene
campo para RRHH, préstamos, contratos de servicio ni bodega, y el contrato no suma campos.

### 2.3 Qué borra cada purgador

Verificado en `*DbContextModelSnapshot.cs`, las migraciones con FK a mano y `TenantDeletionPendingData`. Las tablas de `Tables` son
exactamente las que hoy declara la lista pendiente para cada esquema; cada tarea las saca de la lista y las pone en su purgador en el
mismo commit, o `TenantDeletionCoverageTests` falla por duplicada o faltante.

| Purgador | `Tables` (columna `tenant_id`) | Orden de borrado (por FK) |
| --- | --- | --- |
| Payroll | `payroll.absences`, `company_settings`, `concepts`, `periods`, `recurring_concepts`, `vacations` | `periods` (cascada a `period_events`, `period_inputs`, `period_notes` y `employee_results`, sin `tenant_id`) → `absences` en **una** sentencia (la FK `ExtensionOf` a sí misma es RESTRICT y se revisa al final de la sentencia, mismo caso que `FK_incidents_parent` en `DeleteExistingWarehousesSql`) → `vacations` → `recurring_concepts` → `concepts` → `company_settings` |
| Hr | `hr.areas`, `birthday_notice_digests`, `birthday_notice_runs`, `birthday_notice_settings`, `daily_digests`, `employee_activity`, `employees`, `exit_exam_requirements`, `medical_exams`, `positions`, `sites`, `tenant_runs`, `workplaces` | `employees` (cascada a `employment_contracts` → `salary_records`, `contract_renewals`, `assignment_records`; y a `medical_exams`, `exit_exam_requirements`, `employee_activity`) → `workplaces` (RESTRICT a `sites`) → `sites` → `positions` → `areas` → `birthday_notice_settings`, `birthday_notice_digests`, `birthday_notice_runs`, `daily_digests`, `tenant_runs`. `assignment_records` es RESTRICT hacia `areas`, `positions`, `sites` y `workplaces`, por eso los empleados van primero. `hr.legal_parameters*` son globales (sin `tenant_id`) y se quedan |
| Loans | `loans.capital_payments`, `installments`, `loans`, `tenant_runs` | `loans` (cascada a `capital_payments` e `installments` → `installment_segments`) → `tenant_runs`; los `DELETE` de `capital_payments` e `installments` por `tenant_id` quedan como red por si una fila perdió su préstamo |
| ServiceContracts | `billing.charges`, `customer_messages`, `customer_profiles`, `daily_digests`, `ipc_rates`, `reminder_steps`, `service_price_changes`, `service_price_schedules`, `services`, `settings`, `tenant_runs` | `customer_messages` (cascada a `reminder_steps`) → el resto; el esquema no tiene otras FK |
| Wms | las 48 de la lista pendiente (`wms.adjustments` … `wms.warehouses`, incluida `balance_change_queue`, que EF no modela y crea `InventoryLedgerSql.CreateBalanceChangeQueue`) | 1. `stock_movements` por lotes, con la excepción del ledger (§2.5). Va primero porque tiene FK RESTRICT a `locations`, `owners`, `lots` y `serial_units`.<br>2. `balance_change_queue`, `balance_checks`.<br>3. `task_events` (RESTRICT a `tasks`) → `tasks` (cascada a `task_lines` y `task_dependencies`).<br>4. `incidents` en una sentencia (cascada a `incident_events` e `incident_evidence`; padre RESTRICT a sí misma).<br>5. `receipt_counts` → `receipts` → `inbound_documents` (cascada a sus líneas).<br>6. `outbound_orders` (cascada a sus líneas) → `outbound_rules`.<br>7. `reservations` → `stock_balances` → `adjustments` (cascada a `adjustment_lines`) → `serial_units` → `handling_units`.<br>8. `document_stock_states`, `import_previews`, `member_scopes`, `assignment_wakeups`, `operation_receipts`, `operator_availability_events`, `operator_availability`, `operator_shifts` (cascada a `operator_shift_extensions`), `warehouse_shift_schedules` (cascada a `warehouse_shifts`), `relocation_proposals` (cascada a `relocation_moves`), `warehouse_layouts` (cascada a `layout_elements`), `equipment` → `equipment_types`, `equipment_type_seeds`, `intelligence_ai_requests`, `operating_profile_versions`.<br>9. `locations` en una sentencia (padre RESTRICT a sí misma) → `warehouses`.<br>10. `lots`, `uom_conversions` → `variant_profiles`, `units_of_measure`, `identifiers`, `settings` (cascada a `task_assignment_modes`), `inventory_event_stops`, y `owners` al final (`lots`, `serial_units`, `reservations`, `adjustments`, `tasks`, `incidents`, `handling_units`, `inbound_documents` y `outbound_orders` la referencian con RESTRICT).<br>`wms.inbox_messages` no tiene `tenant_id` y se queda |

El orden de Wms es el de `DeleteExistingWarehousesSql.Up`, que ya corrió en producción, más las tablas que esa migración conservaba
porque no colgaban de una bodega. Las cascadas son sólo las FK `CASCADE` que ya existen: ningún `DELETE … CASCADE` ni `TRUNCATE`.

`PurgeAsync` devuelve la suma de filas borradas (sin las cascadas, como los demás purgadores) y es idempotente: en un reintento
devuelve 0.

**Conteo.** `PayrollTenantDataPurger.CountAsync` devuelve `PayrollPeriods` = filas de `payroll.periods` de la empresa, la misma
definición que hoy usa `TenantDeletionPendingData.CountAsync` (spec 2026-12-08 §2.6). Al moverlo, `TenantDeletionPendingData.CountAsync`
devuelve `TenantDataCounts.Zero`: si siguiera contando, la vista previa sumaría los periodos dos veces.

### 2.4 Orden entre módulos

Las únicas FK que salen de estos esquemas hacia otro van a `companies.companies`, todas RESTRICT y agregadas a mano (EF no modela
relaciones entre `DbContext`):

- `hr.sites.company_id` y `hr.employment_contracts.company_id` (`20261121024518_AddHrEmployees.cs:472-491`);
- `payroll.company_settings.company_id` (`20261122050400_InitialPayroll.cs:83-91`), `payroll.periods.company_id`
  (`20261122052709_AddPayrollPeriods.cs:175-183`), `payroll.vacations.company_id` (`20261124022719_AddVacations.cs:73-81`) y
  `payroll.absences.company_id` (`20261203135133_AddAbsences.cs:69-77`).

Hr y Payroll corren en `Default` y `CompaniesTenantDataPurger` en `AfterReferrers`, así que borran antes; no hace falta otra etapa.
Ninguna tabla de otro módulo apunta por FK a `hr`, `payroll`, `loans`, `billing` o `wms` (verificado: ningún `principalSchema` ni
`REFERENCES` hacia ellos fuera de sus módulos), y `InventoryLedgerSql.CreateInternalForeignKeys` declara «sin FKs a otros esquemas».

Se corrige la documentación que nombra a quien referencia `companies.companies`: el XML de `TenantDataPurgeStage.AfterReferrers`, el
de `CompaniesTenantDataPurger` y la entrada «Eliminar una empresa» de `.claude/rules/tenancy-y-servicios.md` suman las seis columnas de
arriba.

### 2.5 La excepción del ledger (criterios 2 y 3)

**Qué cambia en la base.** La migración `AllowLedgerPurgeOnTenantDeletion` reemplaza sólo el cuerpo de la función que ya ejecuta el
trigger `trg_stock_movements_immutable` (PostgreSQL clona el trigger a cada partición y todas llaman a la misma función, así que no se
toca ningún trigger ni partición):

```sql
-- LedgerTenantPurgeSql.Up
CREATE OR REPLACE FUNCTION wms.reject_ledger_mutation() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    -- Sólo DELETE, sólo filas de la empresa nombrada en la transacción (set_config(..., true) = SET LOCAL), y sólo mientras esa
    -- transacción dura. Sin el ajuste, current_setting(..., true) da NULL o '' y la comparación es falsa. UPDATE nunca pasa.
    IF TG_OP = 'DELETE' AND OLD.tenant_id::text = current_setting('wms.tenant_deletion_purge', true) THEN
        RETURN OLD;
    END IF;
    RAISE EXCEPTION 'wms.ledger.immutable' USING HINT = 'Stock movements are append-only; post a Reversal instead.';
END $$;
```

`LedgerTenantPurgeSql.Down` vuelve a poner la función original, con el mismo cuerpo de `InventoryLedgerSql.CreateImmutabilityTrigger`
y sin tocar el trigger. El nombre del ajuste va literal en el SQL de la migración (es historia y no se interpola) y como constante
`internal` en `WmsTenantDataPurger` (`LedgerPurgeSetting`). Las pruebas de §6 usan esa constante contra la base migrada, y así quedan
amarradas las dos.

**Cómo la usa el purgador.** `WmsTenantDataPurger.PurgeAsync`:

1. Pregunta `ITenantDeletionState.IsDeletionRequestedAsync(tenantId)` (puerto de la rebanada 3; `Modules.Wms.Infrastructure` ya
   referencia `Modules.Tenancy.Application`). Con `false` lanza `InvalidOperationException` sin abrir nada: purgar una empresa que no
   se está eliminando es un error del llamador, y la excepción del ledger no se abre fuera de una eliminación.
2. Por cada lote del ledger: abre una transacción en `WmsDbContext`, corre
   `SELECT set_config('wms.tenant_deletion_purge', {tenantId}, true)` y luego
   `DELETE FROM wms.stock_movements WHERE (id, occurred_at) IN (SELECT id, occurred_at FROM wms.stock_movements WHERE tenant_id = {tenantId} LIMIT {n})`.
   Después commitea. Con `is_local = true` el ajuste muere con la transacción, también en una conexión del pool. El `tenantId` va
   como parámetro, nunca concatenado. El `Guid` en formato `D` coincide con `uuid::text` (minúsculas con guiones).
3. Repite hasta que un lote borre 0 filas, y sigue con el resto del orden de §2.3, que no necesita la excepción.

**Por qué cumple el contrato.**

- *Sólo durante la eliminación de esa empresa.* El ajuste es local a una transacción que sólo abre el purgador, y el purgador sólo la
  abre si existe la `TenantDeletion` de esa empresa. Dentro de esa transacción, la comparación con `OLD.tenant_id` deja intactas las
  filas de cualquier otra empresa: un `DELETE` que las toque falla con `wms.ledger.immutable`.
- *Fuera de una eliminación, sin UPDATE ni DELETE.* Sin el ajuste la función es la de siempre, y `UPDATE` falla incluso con él.
- *Sin TRUNCATE ni particiones.* Se borra por fila, sobre la tabla madre y por lotes; ninguna partición se suelta ni se vacía.
- *El `Up` no borra datos* (§1).

**Rollout.** La función nueva sin el ajuste se comporta igual que la vieja, así que un pod viejo con la base nueva no cambia nada. Un
pod nuevo con la base vieja (migración no aplicada) haría fallar el purgador de Wms con `wms.ledger.immutable`: el intento cuenta como
fallido y se reintenta (rebanada 1), sin borrar nada a medias del ledger. No hay paso de contrato ni migración pendiente
(`.claude/rules/build-y-despliegue.md`).

**Regla `wms.md`, ledger inmutable.** La eliminación es la excepción que aprobó el owner: la corrección de un movimiento sigue siendo un
`Reversal` por la API. Se actualiza la primera viñeta de `wms.md` para decir que el único `DELETE` admitido es el de
`WmsTenantDataPurger`, con el ajuste local y la eliminación pedida, y que `TRUNCATE` sigue siendo la tarea pendiente de la plataforma.

**Regla `wms.md`, `stock_balances` sólo por el ledger.** El purgador borra saldos con SQL fuera de `InventoryLedger`. Eso no reabre los
deadlocks que la regla protege: el purgador no toma bloqueos de claves de otras empresas, y la empresa está `Suspended`, sin API que
escriba (la membresía exige `Active`). Además la guarda de §2.6 cierra la única escritura en segundo plano.

### 2.6 Guarda en el consumidor de eventos de inventario

`WmsInventoryEventsProcessor` consume eventos de Quotations y Purchases del outbox de plataforma y escribe reservas, asientos del ledger
y estado de documento. Un evento de la empresa que seguía en el outbox puede llegar después de `WmsTenantDataPurger`, y dejaría
movimientos de una empresa ya eliminada. Ninguna eliminación posterior podría borrarlos, porque una `Completed` no se reintenta.

La regla vigente de `.claude/rules/tenancy-y-servicios.md` («un consumidor del outbox que escriba filas de una empresa pregunta antes
`ITenantDeletionState`») lo cubre. En `ProcessAsync`, después de `InventoryEventPayloads.TryParse` y antes de
`IInventoryEventApplier.ApplyAsync`:

- se resuelve `ITenantDeletionState` del scope del mensaje y se pregunta por `parsed.TenantId`;
- con `true`, el mensaje se marca procesado sin efecto, con un log nuevo (`LogTenantDeleted`, `Warning`) como el de un payload
  malformado, y no se escribe nada de la empresa (ni reserva, ni ledger, ni detención en `inventory_event_stops`).

Los demás workers de estos módulos ya no escriben para una empresa en eliminación (verificado):

- `LoansGenerationProcessor`, `ServiceContractsReminderProcessor`, `HrBirthdayNoticesProcessor` y `HrMedicalExamsReminderProcessor`
  salen si la empresa no está `Active`, antes de reclamar su `tenant_runs`, y la eliminación exige `Suspended`.
- `TaskLeaseSweeper`, `WmsAssignmentWorker` y `BalanceReconciliationWorker` sólo recorren filas que el purgador borra.
- `PartitionMaintenanceWorker` no escribe filas de empresa.

### 2.7 La lista pendiente queda vacía (criterio 4)

`TenantDeletionPendingData.Pending` queda vacío y `CountAsync` devuelve `TenantDataCounts.Zero` sin consultar nada. El puerto
`ITenantPendingData`, `TenantDeletionGuard.EnsureNoPendingDataAsync` y el código `tenancy.tenant.deletion_unsupported_data` se
conservan: son la red para el próximo módulo que agregue una tabla con `tenant_id` sin su purgador (la regla de
`tenancy-y-servicios.md` lo manda a la lista pendiente), y el contrato de la rebanada 1 no se toca. El XML de la clase lo dice. Sus
pruebas:

- `TenantDeletionPendingDataTests.TheRealAdapterFindsAPendingRowAgainstTheMigratedSchema` pasa a `TheRealAdapterHasNoPendingTable`:
  con un área de RRHH sembrada, `Tables` está vacía y `FindTablesWithDataAsync` devuelve vacío.
- `TenantDeletionApiTests.APendingModuleRowBlocksTheDeletionAndChangesNothing` se retira: ya no hay tabla real pendiente que lo
  provoque. El 422 sigue cubierto por `RequestTenantDeletionHandlerTests` y `TenantDeletionProcessorTests` (unitarias, con un doble de
  `ITenantPendingData`).
- `TenantDeletionCoverageTests` suma `NoTableIsPendingAnyMore`.

### 2.8 Archivos en R2

Todos los archivos de estos módulos son filas de `storage.file_resources`, y `StorageTenantDataPurger` los borra desde la rebanada 1, en
cualquier estado, primero de R2:

- Los PDF de RRHH (`FileOwnerType.HrDocument`) que nombran `employment_contracts`, `salary_records`, `assignment_records`,
  `contract_renewals` y `medical_exams` (`IHrDocumentUsage`).
- La evidencia de novedades de bodega (`WmsEvidence`).
- El Excel exportado de saldos (`WmsExport`, bajo `exports/`, con ciclo de vida de dos días). `WmsExportStorage` lo registra como
  `FileResource`.

Ningún purgador de esta rebanada llama a R2. Payroll, Loans y ServiceContracts no guardan objetos (verificado).

**Regla `rrhh.md`.** `HrTenantDataPurger` no publica `hr.employee.documents-released.v1`. La regla pide publicarlo a quien suelta un PDF
que puede seguir usándose, para que Storage pregunte antes de purgar. En la eliminación no queda nadie que lo use: Storage borra todos
los archivos de la empresa, sin preguntar a `IHrDocumentReferences`, y un evento publicado aquí lo consumiría sobre filas ya borradas.
El `FileResource.SoftDelete` que la regla prohíbe para un `HrDocument` tampoco se usa: `StorageTenantDataPurger` borra la fila.
Se suma una viñeta a `rrhh.md` con esto.

### 2.9 Riesgos residuales y decisiones registradas (no bloquean; van en el comentario de cierre)

- **D1 — Mecanismo de la excepción del ledger.** Se usa un ajuste local de transacción (`set_config(…, true)`) comparado con
  `OLD.tenant_id`, más la pregunta del purgador a `ITenantDeletionState`. No hay precedente de un ajuste propio leído por un trigger. El
  repo sí usa `set_config(…, true)` (`MessageSearch.cs:65`) y la arquitectura la aprobó el owner en el contrato. Se nombra en el cierre
  como cambio de arquitectura.
- **D2 — Guarda en `WmsInventoryEventsProcessor`.** La tarjeta no la pide explícitamente; la exige la regla de la guarda (§2.6), y sin
  ella el criterio 1 se rompe con filas inmutables que nadie puede borrar.
- **D3 — `ITenantPendingData` se conserva vacío** en vez de retirarse (§2.7).
- **R1 — `TRUNCATE` sigue abierto en producción**, como dice `wms.md`: es tarea de la plataforma y esta rebanada no lo cambia.
- **R2 — Duración de la purga del ledger.** Un `DELETE` por `tenant_id` recorre cada partición por `IX_stock_movements_tenant_occurred`.
  Al commitear por lotes cada intento avanza, y los leases `[10, 15, 30] min` de la rebanada 1 dan tres intentos antes de `Failed`. Si
  una empresa real lo excede, el reintento del operador sigue desde ahí.
- **R3 — Carrera de la guarda.** Es la misma R1 de la rebanada 3: un evento que preguntó justo antes de la solicitud y escribe después
  del purgador deja filas huérfanas. Se acepta.
- **R4 — Detenciones en el outbox de plataforma.** Un evento de inventario detenido (`claimed_until = 9999-12-31`) de una empresa
  eliminada queda en `platform.outbox_messages`, que no tiene `tenant_id`. Si alguien lo reintenta, la guarda lo marca procesado sin
  efecto.
- **R5 — Consumidores de otros módulos sin guarda** (Pipeline, Quotations): siguen como los dejó la rebanada 2, fuera de esta tarjeta.

### 2.10 Pruebas de arquitectura y referencias

- No hay referencias nuevas entre módulos. Payroll, Hr, Loans y ServiceContracts Infrastructure ya referencian
  `BuildingBlocks.Application`, y Wms Infrastructure ya referencia `Modules.Tenancy.Application` (verificado en sus `.csproj`).
- No se modifica nada en `tests/ArchitectureTests/`. Si `test-feature.ps1` avisa «Requiere autorización del owner», se nombra en el
  cierre con su motivo.
- La prueba de punta a punta vive en `Modules.Tenancy.IntegrationTests`, que ya tiene `InternalsVisibleTo` de
  `Modules.Tenancy.Infrastructure`: no hace falta otro.

### 2.11 Alternativas descartadas

- **Camino corto: `ALTER TABLE wms.stock_movements DISABLE TRIGGER` alrededor del `DELETE`**, como `DeleteExistingWarehousesSql`. Apaga
  la inmutabilidad para todas las empresas mientras dura la transacción, y toma un `ACCESS EXCLUSIVE` que frena lecturas y escrituras
  del ledger de todas las empresas. Ese SQL dice «no se reutiliza en otra». El contrato pide que la excepción valga sólo para esa
  empresa.
- **`SET session_replication_role = replica`.** Exige superusuario y apaga todos los triggers y las FK de la sesión.
- **`TRUNCATE` o soltar las particiones.** Las particiones mezclan empresas, y el contrato lo prohíbe.
- **El trigger consulta `tenancy.tenant_deletions`.** Es SQL entre módulos escondido en una función de `wms`, fuera de los adaptadores
  de Bootstrapper que exige `sql-entre-modulos.md`, y un renombre en Tenancy rompería el ledger sin compilar. La misma comprobación la
  hace el purgador por el puerto `ITenantDeletionState`, que ya existe.
- **Un solo purgador «de nómina y bodega» en Bootstrapper con SQL crudo.** Rompe que cada módulo borre lo suyo (rebanada 1, §2.9).
- **Dejar tablas de Wms en `TenantDeletionCoverage.Kept` (por ejemplo el ledger).** `Kept` sólo lo amplía el owner, y el criterio 1
  pide borrar los movimientos.
- **Retirar `ITenantPendingData` y el código `deletion_unsupported_data`.** Quita la red para la próxima tabla sin purgador y toca un
  contrato aprobado (§2.7).
- **Publicar `documents-released` desde el purgador de Hr.** Storage ya borra todos los archivos de la empresa (§2.8).

## 3. Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
| --- | --- |
| Purgadores SQL por tenant (Payroll, Hr, Loans, ServiceContracts) | `src/Modules/Scheduling/Modules.Scheduling.Infrastructure/Persistence/SchedulingTenantDataPurger.cs` |
| Conteo de la vista previa en un purgador | `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessagingTenantDataPurger.cs` (`CountAsync`) y el conteo actual de `src/Bootstrapper/TenantDeletionPendingData.cs` |
| Orden de borrado de Wms | `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/DeleteExistingWarehousesSql.cs` |
| Borrado por lotes commiteados | `src/Modules/Storage/Modules.Storage.Infrastructure/StorageTenantDataPurger.cs`, `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsTenantDataPurger.cs` |
| `set_config(…, true)` en una transacción de EF | `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessageSearch.cs` (líneas 60-66) |
| Migración con SQL propio y su clase de constantes | `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/Migrations/20261205031323_DeleteExistingWarehouses.cs` + `DeleteExistingWarehousesSql.cs`; la función original en `InventoryLedgerSql.CreateImmutabilityTrigger` |
| Guarda en un consumidor del outbox | `src/Modules/Messaging/Modules.Messaging.Infrastructure/Media/MediaCopyProcessor.cs` y `src/Modules/Automations/Modules.Automations.Application/Engine/RunProcessor.cs` (guarda de la rebanada 3) |
| Prueba de purgador por módulo | `tests/Modules/Scheduling/Modules.Scheduling.IntegrationTests/SchedulingTenantDataPurgerTests.cs`, `tests/Shared/TenantDataPurgerRows.cs` |
| Purgadores que corren antes de Companies | `tests/Modules/Support/Modules.Support.IntegrationTests/SupportTenantDataPurgerTests.cs` (`TheSupportPurgerRunsBeforeTheCompaniesOne`) |
| Pruebas del trigger | `tests/Modules/Wms/Modules.Wms.IntegrationTests/LedgerImmutabilityTests.cs`, `WmsApiHarness.Inventory.cs` (`SeedMovementAnchorsAsync`, `InsertRawMovementAsync`), `LedgerPartitionTests.cs` |
| Prueba de migración de Wms | `tests/Modules/Wms/Modules.Wms.IntegrationTests/DeleteExistingWarehousesMigrationTests.cs` |
| Prueba del consumidor de inventario | `tests/Modules/Wms/Modules.Wms.IntegrationTests/InventoryEventsConsumerTests.cs` |
| Empresa en eliminación por el agregado | `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/TenantDeletionIntakeTests.cs` (`TenantDeletion.Request` por `ITenantDeletionRepository` y la unidad de trabajo de Tenancy) |
| Punta a punta con archivos en R2 | `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantDeletionApiTests.cs` (`ATenantWithSalesIsDeletedWithItsFiles`, `Buckets`, `DrainAsync`) |
| PDF de RRHH | `tests/Modules/Hr/Modules.Hr.IntegrationTests/HrDocumentReleaseApiTests.cs` (cómo se pone un PDF en un contrato) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`:
  - el `Up` nunca borra datos (§1) y se informa la revisión al owner antes del merge;
  - TDD con evidencia literal;
  - no inventar (el ajuste `wms.tenant_deletion_purge`, la migración y los nombres nuevos están nombrados aquí);
  - aislamiento de tenant: todo purgador recibe `tenantId` y nunca toca otra empresa;
  - commits con `Session:` y `Co-Authored-By:`;
  - editar los `.cs` con la herramienta de edición;
  - un subagente en el worktree usa rutas absolutas.
- `.claude/rules/wms.md`:
  - el ledger inmutable, `trg_stock_movements_immutable` y el `TRUNCATE` pendiente de la plataforma (§2.5, R1);
  - las particiones por mes en UTC y la partición `DEFAULT`;
  - `stock_balances` sólo por el ledger (§2.5);
  - un evento de inventario detenido y el inbox (§2.6, R4).
- `.claude/rules/rrhh.md`: las tablas con `document_file_id` en `IHrDocumentUsage`, `HrDocument` sólo `Deleted` por la purga y los
  caminos que sueltan un PDF (§2.8).
- `.claude/rules/tenancy-y-servicios.md` (entrada «Eliminar una empresa»):
  - una tabla con `tenant_id` va en un purgador o en la lista pendiente;
  - `Kept` es sólo `audit.entries` y `tenancy.tenant_deletions`;
  - el orden lo declara `Stage` (§2.4);
  - el lease no se renueva (R2);
  - la guarda de eliminación (§2.6).
- `.claude/rules/sql-entre-modulos.md`: `TenantDeletionPendingData` lee por nombre; se queda sin tablas y sin conteo (§2.7).
- `.claude/rules/build-y-despliegue.md`: migraciones, rollout y el candado de arranque (§2.5, «Rollout»).
- `.claude/rules/pruebas-y-entorno-local.md`:
  - integración filtrada por nombre;
  - nunca dos corridas de integración a la vez;
  - motor Kiri en Windows (`-e DOCKER_HOST=npipe://./pipe/kiri`).

## 5. Archivos

**Purgadores** (crear el archivo y registrarlo en el `*InfrastructureExtensions.cs` del módulo, que se modifica)
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollTenantDataPurger.cs` (crear): tablas, orden y conteo
  `PayrollPeriods`.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/PayrollInfrastructureExtensions.cs` (modificar).
- `src/Modules/Hr/Modules.Hr.Infrastructure/Persistence/HrTenantDataPurger.cs` (crear): con el XML de por qué no publica
  `documents-released` (§2.8).
- `src/Modules/Hr/Modules.Hr.Infrastructure/HrInfrastructureExtensions.cs` (modificar).
- `src/Modules/Loans/Modules.Loans.Infrastructure/Persistence/LoansTenantDataPurger.cs` (crear).
- `src/Modules/Loans/Modules.Loans.Infrastructure/LoansInfrastructureExtensions.cs` (modificar).
- `src/Modules/ServiceContracts/Modules.ServiceContracts.Infrastructure/Persistence/ServiceContractsTenantDataPurger.cs` (crear).
- `src/Modules/ServiceContracts/Modules.ServiceContracts.Infrastructure/ServiceContractsInfrastructureExtensions.cs` (modificar).
- `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WmsTenantDataPurger.cs` (crear): pregunta a `ITenantDeletionState`, el ledger
  por lotes con el ajuste local, el orden de §2.3 y la constante `LedgerPurgeSetting`.
- `src/Modules/Wms/Modules.Wms.Infrastructure/WmsInfrastructureExtensions.cs` (modificar).

**Migración de Wms**
- `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/LedgerTenantPurgeSql.cs` (crear): `Up` y `Down` de §2.5, con el XML del motivo
  y de que el `Up` no borra datos.
- `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/Migrations/<timestamp>_AllowLedgerPurgeOnTenantDeletion.cs` y su
  `.Designer.cs` (crear con `dotnet ef migrations add`): `migrationBuilder.Sql(LedgerTenantPurgeSql.Up)` y `…Down`. El modelo no
  cambia, así que `WmsDbContextModelSnapshot.cs` queda igual (si `ef` lo toca, el diff tiene que salir vacío).

**Guarda**
- `src/Modules/Wms/Modules.Wms.Infrastructure/Messaging/WmsInventoryEventsProcessor.cs` (modificar): la guarda de §2.6 y
  `LogTenantDeleted`.

**Documentación en código**
- `src/BuildingBlocks/BuildingBlocks.Application/ITenantDataPurger.cs` (modificar): el XML de `AfterReferrers` suma las columnas de
  Hr y Payroll (§2.4).
- `src/Modules/Companies/Modules.Companies.Infrastructure/Persistence/CompaniesTenantDataPurger.cs` (modificar): ídem en su XML.
- `src/Bootstrapper/TenantDeletionPendingData.cs` (modificar): `Pending` vacío, `CountAsync` en cero sin SQL, XML de §2.7.

**Pruebas**
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollTenantDataPurgerTests.cs` (crear).
- `tests/Modules/Hr/Modules.Hr.IntegrationTests/HrTenantDataPurgerTests.cs` (crear).
- `tests/Modules/Loans/Modules.Loans.IntegrationTests/LoansTenantDataPurgerTests.cs` (crear).
- `tests/Modules/ServiceContracts/Modules.ServiceContracts.IntegrationTests/ServiceContractsTenantDataPurgerTests.cs` (crear).
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/LedgerImmutabilityTests.cs` (modificar): casos de la excepción.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/WmsTenantDataPurgerTests.cs` (crear).
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/InventoryEventsConsumerTests.cs` (modificar): caso de la guarda.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantDeletionPendingDataTests.cs` (modificar, §2.7).
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantDeletionApiTests.cs` (modificar): retirar
  `APendingModuleRowBlocksTheDeletionAndChangesNothing` y sumar la punta a punta.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantDeletionCoverageTests.cs` (modificar): `NoTableIsPendingAnyMore`.

**Reglas**
- `.claude/rules/wms.md`: la primera viñeta (la excepción y su único usuario) y la guarda del consumidor de inventario.
- `.claude/rules/rrhh.md`: viñeta de la eliminación de la empresa (§2.8).
- `.claude/rules/tenancy-y-servicios.md`: la lista pendiente está vacía; quién referencia `companies.companies` (§2.4).
- `.claude/rules/sql-entre-modulos.md`: `TenantDeletionPendingData` ya no lee tablas ni cuenta nada; una tabla nueva sin purgador entra
  ahí.

## 6. Pasos

Tres bloques, y cada tarea con su commit.

- **RED.** Si falla por compilación (clase o miembro inexistente), la evidencia es la salida del build, sin contenedores.
- **Integración.** Filtrada por el nombre de la prueba (`--filter "FullyQualifiedName~<Nombre>"`), una clase a la vez y nunca dos
  corridas a la vez.
- **Lista pendiente.** Cada tarea de purgador saca su grupo de `TenantDeletionPendingData` en el mismo commit y deja verde
  `TenantDeletionCoverageTests` (filtrada).

**El patrón de cada `<Modulo>TenantDataPurgerTests`** es el de `SchedulingTenantDataPurgerTests`:

1. Dos empresas sembradas por la API o el harness del módulo: la de purgar y una testigo.
2. Resolver el purgador por `IEnumerable<ITenantDataPurger>` con su `Source`.
3. `TenantDataPurgerRows.OfAsync` antes, con cada tabla sembrada (`> 0`).
4. `PurgeAsync`.
5. Afirmar 0 filas de la empresa en cada entrada de `Tables`, la testigo igual que antes, y un segundo `PurgeAsync` que devuelve 0.

Si una tabla sólo la llena un worker, se siembra corriendo ese procesador con la empresa `Active` (por ejemplo
`HrBirthdayNoticesProcessor`, `LoansGenerationProcessor`, `ServiceContractsReminderProcessor`). Si de verdad no hay entrada del módulo
que la llene, se nombra en un conjunto `NotSeeded` de la prueba, con el motivo en un comentario, y se excluye sólo del «`> 0`», no del
«0 después».

### Bloque A: nómina, RRHH, préstamos y contratos de servicio

**Tarea 1. Payroll.**
- RED (integración, filtrada, `PayrollTenantDataPurgerTests`):
  - `ThePurgeLeavesNoPayrollRowOfTheTenantAndKeepsTheOtherOne`. Siembra por `PayrollApiHarness` y las API de Hr y Payroll:
    - empresa (Companies) con ajustes de nómina;
    - concepto y concepto recurrente;
    - periodo con novedad, nota, evento y resultados por empleado;
    - vacaciones;
    - una ausencia y su prórroga (`ExtensionOf`).
  - `TheCountIsTheTenantPayrollPeriods`: con dos periodos sembrados, `CountAsync` da `PayrollPeriods: 2` y los demás campos 0.
  - `HrAndPayrollPurgersRunBeforeTheCompaniesOne`: con sedes, contratos y periodos que apuntan a una empresa de Companies, correr los
    purgadores `hr`, `payroll` y `companies` en el orden de `TenantDeletionProcessor` (por `Stage`) no lanza `23001`, y quedan 0
    filas de la empresa en `companies.companies`. Es la misma forma que `TheSupportPurgerRunsBeforeTheCompaniesOne`. Hasta la tarea 2
    corre sin el de Hr: se escribe completa en la tarea 2.

  Falla por compilación.
- GREEN: el purgador (orden de §2.3), el registro, la salida del grupo `payroll` de la lista pendiente y `CountAsync` de
  `TenantDeletionPendingData` en `TenantDataCounts.Zero`.
- Commit: `feat: purge payroll on tenant deletion`.

**Tarea 2. Hr.**
- RED (integración, filtrada):
  - `HrTenantDataPurgerTests.ThePurgeLeavesNoHrRowOfTheTenantAndKeepsTheOtherOne`. Siembra por `HrApiHarness`:
    - área, cargo, sede con lugar de trabajo;
    - un empleado con contrato que nombra un PDF (`FakeHrDocumentStore`), registro salarial, renovación y registro de cargo y lugar;
    - un contrato que sigue a otro del mismo empleado (`previous_contract_id`), si la API de Hr lo permite;
    - examen médico con requisito de examen de egreso;
    - actividad del empleado;
    - ajustes de cumpleaños;
    - las filas de `birthday_notice_*`, `daily_digests` y `tenant_runs` corriendo sus procesadores.
  - `PayrollTenantDataPurgerTests.HrAndPayrollPurgersRunBeforeTheCompaniesOne` completa, con el purgador de Hr.
  - `TenantDeletionPendingDataTests.TheRealAdapterFindsAPendingRowAgainstTheMigratedSchema` y
    `TenantDeletionApiTests.APendingModuleRowBlocksTheDeletionAndChangesNothing` dejan de sembrar `hr.areas`: siembran una fila de un
    grupo todavía pendiente (una bodega de Wms por su API) hasta la tarea 5.

  Falla por compilación.
- GREEN: el purgador, el registro y la salida del grupo `hr`.
- Commit: `feat: purge human resources on tenant deletion`.

**Tarea 3. Loans y ServiceContracts.**
- RED (integración, filtrada):
  - `LoansTenantDataPurgerTests.ThePurgeLeavesNoLoansRowOfTheTenantAndKeepsTheOtherOne`: un préstamo con cuotas generadas (con
    segmentos) y un abono a capital, y su `tenant_runs` corriendo `LoansGenerationProcessor`.
  - `ServiceContractsTenantDataPurgerTests.ThePurgeLeavesNoBillingRowOfTheTenantAndKeepsTheOtherOne`: ajustes, perfil de cliente,
    servicio con cambio y calendario de precio, IPC, un cobro, un mensaje al cliente con sus pasos de recordatorio, resumen diario y
    `tenant_runs` (corriendo `ServiceContractsReminderProcessor`).

  Falla por compilación.
- GREEN: los dos purgadores, el registro y la salida de los grupos `loans` y `billing`.
- Commit: `feat: purge loans and service contracts on tenant deletion`.

### Bloque B: WMS y la excepción del ledger

**Tarea 4. La excepción del ledger (migración).**
- RED (integración, filtrada, en `LedgerImmutabilityTests`, con `SeedMovementAnchorsAsync` e `InsertRawMovementAsync` para dos
  empresas):
  - `TheTenantDeletionSettingLetsOnlyThatTenantsMovementsBeDeleted`: en una transacción con
    `set_config(WmsTenantDataPurger.LedgerPurgeSetting, tenantA, true)`, el `DELETE` de un movimiento de A pasa.
  - `TheTenantDeletionSettingDoesNotOpenAnotherTenant`: con el ajuste en A, el `DELETE` de un movimiento de B falla con
    `wms.ledger.immutable` y la fila sigue.
  - `TheTenantDeletionSettingNeverAllowsAnUpdate`: con el ajuste en A, un `UPDATE` de A falla con `wms.ledger.immutable`.
  - `TheTenantDeletionSettingDiesWithItsTransaction`: después de commitear la transacción con el ajuste, un `DELETE` de A en la misma
    conexión falla con `wms.ledger.immutable`.
  - `TheDownMigrationRestoresTheStrictFunction`: bajar a la migración anterior a `AllowLedgerPurgeOnTenantDeletion` y, con el ajuste
    puesto, el `DELETE` de A falla.
  - Siguen en verde, sin tocarlas, `DeletingAMovementFailsWithTheImmutableCode`, `UpdatingAMovementFailsWithTheImmutableCode` y
    `TheDownMigrationKeepsTheTriggerAndTheRows` (criterio 3).

  El RED es de integración: el primer caso falla con `wms.ledger.immutable` contra la base sin la migración. Para que compile, la
  constante `LedgerPurgeSetting` va en un `WmsTenantDataPurger` mínimo, todavía sin registrar.
- GREEN: `LedgerTenantPurgeSql` y la migración.
- Commit: `feat: let a tenant deletion delete only that tenant's stock movements`.

**Tarea 5. Purgador de Wms y lista vacía.**
- RED (integración, filtrada):
  - `WmsTenantDataPurgerTests.ThePurgeLeavesNoWmsRowOfTheTenantAndKeepsTheOtherOne`. Las dos empresas se siembran por la API y el
    harness de Wms: dueño, bodega con ubicaciones, variante (`CreateVariantAsync`), lote, serie, placa, ajuste contabilizado (ledger y
    saldos), reserva, tarea con líneas y eventos, novedad con evento, recepción con conteo, documento de entrada, pedido de salida y
    regla, equipo con su tipo.

    Con `InsertRawMovementAsync` se agregan movimientos de cada empresa en la partición del mes y en `stock_movements_default`. Es la
    única forma de poner una fila en `DEFAULT`, porque la API valida la ventana de `occurredAt`.

    La empresa a purgar tiene su `TenantDeletion` pedida por el agregado. Mínimo sembrado (`> 0`): todas las tablas que alguna FK
    RESTRICT referencia, más `stock_movements`, `stock_balances`, `tasks`, `task_events`, `incidents`, `receipts`, `receipt_counts`,
    `inbound_documents`, `outbound_orders`, `outbound_rules`, `adjustments` y `equipment`. El resto según §6 (`NotSeeded` con motivo).
  - `TheOtherTenantsMovementsStayInEveryPartition`: después de purgar, los movimientos de la testigo en las dos particiones siguen,
    con los mismos ids (criterio 2).
  - `ThePurgeRefusesATenantWithoutADeletionRequest`: sin `TenantDeletion`, `PurgeAsync` lanza `InvalidOperationException` y el
    conteo de `wms.stock_movements` de la empresa no cambia.
  - `TheLedgerIsImmutableAgainAfterThePurge`: después de `PurgeAsync`, un movimiento nuevo de la misma empresa
    (`InsertRawMovementAsync`) y uno de la testigo no se pueden borrar con `DELETE` por el `WmsDbContext` del mismo scope:
    `wms.ledger.immutable` (criterio 3).
  - `TenantDeletionCoverageTests.NoTableIsPendingAnyMore`: `ITenantPendingData.Tables` está vacía.
  - `TenantDeletionPendingDataTests.TheRealAdapterHasNoPendingTable` (§2.7).

  Falla por compilación (el purgador sin `ITenantDataPurger`) o por la cobertura.
- GREEN: el purgador completo y su registro; `Pending` vacío y el XML de `TenantDeletionPendingData`; se retira
  `APendingModuleRowBlocksTheDeletionAndChangesNothing`.
- Commit: `feat: purge the warehouse with its stock ledger on tenant deletion`.

**Tarea 6. Guarda del consumidor de inventario.**
- RED (integración, filtrada, en `InventoryEventsConsumerTests`):
  - `AnInventoryEventOfATenantBeingDeletedPostsNothing`: se encola un evento de inventario de la empresa (como las pruebas vecinas) y
    se pide su `TenantDeletion` por el agregado. Al drenar el consumidor:
    - el mensaje queda procesado (`processed_at` no nulo para `wms.inventory-events`);
    - ninguna fila nueva de la empresa en `stock_movements`, `stock_balances`, `reservations`, `document_stock_states` ni
      `inventory_event_stops`;
    - el mismo evento de la testigo sí se aplica.
- GREEN: la guarda de §2.6.
- Commit: `feat: skip inventory events of a tenant being deleted`.

### Bloque C: punta a punta y reglas

**Tarea 7. Punta a punta (criterios 1 a 4) y reglas.**
- RED (integración, `TenantDeletionApiTests`, con `Buckets` y `Host` del archivo):
  - `ATenantWithPayrollContractsAndInventoryIsDeletedWithItsFiles`. Dos empresas registradas (`RegisterAsync`), con los módulos `hr`,
    `payroll` y `wms` prendidos (`EnableAsync`). Cada una tiene:
    - una empresa de Companies;
    - un empleado con contrato y su PDF subido por el adaptador real de Storage al doble del bucket privado;
    - un periodo de nómina;
    - una bodega con un ajuste contabilizado (movimientos y saldos).

    Se inactiva una, la vista previa da `payrollPeriods: 1`, la solicitud de eliminación (`DeleteAsync` del archivo) responde 202 (no `deletion_unsupported_data`) y corre
    `DrainAsync`. Afirma:
    - `Completed`;
    - 0 filas de la empresa en cada `Tables` de los purgadores de esta rebanada (`PurgerRowsAsync`);
    - el PDF fuera del bucket (`KeysOf(buckets.Private.Keys, tenantId)` vacío) y 0 filas de Storage;
    - la testigo igual, con sus movimientos del ledger con los mismos ids (criterio 2) y su PDF en el bucket;
    - `audit.entries` conserva `tenancy.tenant.deleted`.
  - `ALedgerDeleteOutsideADeletionStillFails`: después del caso anterior, un `DELETE FROM wms.stock_movements WHERE tenant_id =
    <testigo>` por la conexión de la API falla con `wms.ledger.immutable` (criterio 3).

  Si la siembra deja filas que ningún purgador borra, el criterio 4 no se cumple: se reporta como hallazgo y no se borra a mano.
- GREEN: lo que falte en los purgadores; los XML de §2.4; las reglas de §5. La clase `TenantDeletionCoverageTests` completa y
  `TenantDeletionApiTests` completa corren una vez al final del bloque.
- Commit: `test: delete a tenant with payroll, contracts and inventory end to end`.

**Cobertura de criterios:**
- Criterio 1: tareas 1, 2, 3, 5 y 7.
- Criterio 2: tarea 4 (`TheTenantDeletionSettingDoesNotOpenAnotherTenant`), tarea 5 (`TheOtherTenantsMovementsStayInEveryPartition`)
  y tarea 7.
- Criterio 3: tarea 4, `TheLedgerIsImmutableAgainAfterThePurge` y `ALedgerDeleteOutsideADeletionStillFails`.
- Criterio 4: la salida de cada grupo (tareas 1, 2, 3 y 5), `NoTableIsPendingAnyMore`, `TheRealAdapterHasNoPendingTable` y el 202 de
  la tarea 7.

## 7. Atajos prohibidos

- `TRUNCATE` de `wms.stock_movements` o de una partición, `DETACH`/`DROP` de una partición, o `DELETE` por partición en vez de por
  `tenant_id`.
- `ALTER TABLE … DISABLE TRIGGER` (en código o en una migración), `session_replication_role = replica`, o quitar o reemplazar el trigger
  `trg_stock_movements_immutable`.
- Una función que deje pasar `UPDATE`, o `DELETE` sin comparar `OLD.tenant_id` con el ajuste, o un ajuste de sesión (`is_local =
  false`) que sobreviva a la transacción.
- Borrar filas en el `Up` de la migración, o editar `InventoryLedgerSql` en vez de una migración nueva.
- Que el purgador de Wms abra la excepción sin preguntar a `ITenantDeletionState`.
- Dejar una tabla en `TenantDeletionCoverage.Kept`, o declarar en `Tables` una columna que el purgador no deja sin filas, para que pase
  la cobertura.
- Un purgador que borre tablas de otro módulo, o uno solo en Bootstrapper con SQL crudo.
- `DELETE … CASCADE` o capturar el `23001` para resolver un orden: el orden va en el purgador (§2.3) o en `Stage` (§2.4).
- Publicar `hr.employee.documents-released.v1` desde el purgador, llamar a R2 desde un purgador de esta rebanada, o pasar un
  `HrDocument` por `SoftDelete`.
- Tragar un error de un purgador o de la guarda (`catch` vacío, log y seguir).
- Sembrar con `INSERT` lo que el módulo crea por API, harness o procesador. La excepción es el movimiento en `DEFAULT`
  (`InsertRawMovementAsync`, §6). Tampoco se pone la empresa en eliminación con `INSERT`, en vez del agregado `TenantDeletion`.
- Una prueba que sólo mire el status HTTP o un conteo sin comprobar filas y el bucket, o que calcule lo esperado con la misma consulta
  del purgador.

## 8. Lo que queda al criterio del implementador

- El tamaño de lote del ledger y si los demás borrados van en una o varias sentencias, siempre en el orden de §2.3.
- `ExecuteSqlAsync` o `ExecuteDeleteAsync` para los borrados.
- Cómo abre la transacción del lote (`Database.BeginTransactionAsync` del `WmsDbContext` o `IWmsUnitOfWork.BeginTransactionAsync`),
  siempre con el ajuste dentro de ella y commit por lote.
- El texto en inglés de los logs (`LoggerMessage`) y de la `InvalidOperationException`.
- Cómo se siembra cada prueba con los arneses de su proyecto, el conjunto `NotSeeded` justificado y cómo se sube el PDF en la punta a
  punta (siguiendo `UploadLogoAndAbandonedUploadAsync`).
- El timestamp de la migración.
- Nada de §2.9: son decisiones registradas. Se implementa lo propuesto y se nombra cada una en el comentario de cierre.
