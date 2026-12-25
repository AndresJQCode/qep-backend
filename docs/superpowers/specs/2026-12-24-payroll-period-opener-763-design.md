# Abrir quincenas con un servicio inyectado y medir su transacción (tarjeta 763)

## Qué y por qué

Desde la 761, `ensure-current` y `open-next` guardan y arman la respuesta en una sola transacción (`PeriodOpener.OpenAndComposeAsync`).
Quedaron dos cosas: el método es estático y recibe 12 parámetros, casi todos dependencias que los dos handlers le pasan igual; y la
transacción sigue abierta mientras se arma **toda** la lista, así que una segunda petición de la misma empresa espera en el índice único
`IX_periods_tenant_company_start` todo ese tiempo.

Criterios de aceptación (copia literal de la tarjeta):

- CA-1: Está medido cuánto dura la transacción con una empresa de muchas quincenas y empleados. Si se acerca al tiempo límite, se acorta sin perder que un 422 no deje nada guardado; si no, queda comentada la medida y no se cambia.
- CA-2: Los dos handlers usan un servicio inyectado para abrir y armar la respuesta, sin repetir la lista de dependencias.
- CA-3: `PayrollOpenPeriodAtomicApiTests` sigue en verde sin cambiar lo que afirma.

Prototipo: ninguno
Necesidad: ninguna
Evidencia: ninguna

## Diseño

Sin rutas, campos, códigos, permisos ni migraciones nuevos.

### 1. `PeriodOpener`, servicio inyectado (Application)

- `public sealed class PeriodOpener` en su propio archivo, registrado como `Scoped` por su clase concreta, igual que `PeriodComposer`.
- **Constructor (6):** `IExecutionContext`, `IPayrollPeriodRepository`, `IPayrollUnitOfWork`, `IPayrollAuditPublisher`, `PeriodActors`,
  `PeriodComposer`.
- **Método:** `OpenAndComposeAsync(missing, existing, tenantId, company, calendar, cancellationToken)`, con los tipos de hoy. El cuerpo se mueve
  sin cambiar: mismo orden, misma transacción, mismo camino de quien pierde la carrera.
- **Los dos handlers** quedan con `IExecutionContext`, `ITenantModules`, `ITenantClock`, `PayrollCompanies`, `IPayrollPeriodRepository` y
  `PeriodOpener`. Siguen autorizando, validando la compañía y decidiendo qué falta con `PeriodPlan`.
- **`ListComposer` no cambia:** sigue estático e interno en `EnsureCurrentPeriods.cs`, y `ListPeriodsHandler` lo sigue usando.

### 2. La medida (CA-1)

**El límite que aplica es 30 s.** Verificado en el código: `PayrollInfrastructureExtensions` registra `UseNpgsql` sin `CommandTimeout`, y en `src` los únicos que
lo cambian son de otros usos (observabilidad, semillas, purga, Messaging y la conciliación de WMS). La cadena sale de un secreto; la
revisión del 2026-11-13 que cita `docs/superpowers/specs/2026-10-29-replicas-multiples-design.md` encontró en producción sólo `Host, Port,
Database, Username, Password`. Rige entonces el valor por defecto de Npgsql. No se volvió a mirar producción: es un secreto. El arnés
imprime el valor efectivo de su host.

**Qué se consulta por quincena** (leído en el código; el número real lo da la medida):

- `Approved` o `Closed`: resultados guardados, compañía y configuración, más la primera quincena si es una segunda.
- `Draft` o `Reopened`: eso, más empleados de Hr con sus contratos, salarios y cargos, las ocho consultas de la configuración de Hr, vacaciones y ausencias.
- `Liquidated`: todo lo anterior y además el plan completo (`PeriodApprovals` → `LiquidationPlanner`), que vuelve a leer Hr y hace una
  consulta **por cada empleado con recurrentes**, sobre todos sus resultados anteriores. Es la cara.

**Arnés:** `PeriodOpeningTransactionMeasurement`, una prueba apagada que se enciende con `QEP_PAYROLL_MEASURE=1`, contra Postgres real por
Testcontainers y el host del harness de Payroll. Queda en el repo **sin umbral de tiempo**: no corre en la suite ni en el gate, y sólo
afirma que la escena es la esperada (200, 121 quincenas en la respuesta y 300 empleados en la nueva).

**Escena.** Una compañía con **300 empleados** y **120 quincenas** seguidas, del 2021-11-01 al 2026-10-31: cinco años, el uso prolongado
de una empresa mediana. 60 empleados (20 %) tienen un concepto recurrente activo. Hoy es 2026-11-10, así que `ensure-current` abre exactamente una, la del
2026-11-01. Se mide en dos estados, sobre la misma base:

| Caso | Últimas quincenas | Las demás |
| --- | --- | --- |
| A, al día | 2 `Liquidated` | 118 `Closed` |
| B, un año liquidando sin aprobar | 24 `Liquidated` | 96 `Closed` |

**Siembra:** la API crea un original de cada cosa y SQL lo clona, para que el JSON guardado sea el del motor y no uno inventado.

1. Por API: tenant, `SeedSetupAsync`, un empleado contratado desde el 2021-01-15 y un recurrente sin tope (`cap` nulo).
2. Por SQL, `INSERT … SELECT … FROM generate_series`: 299 clones de la ficha, el contrato, el salario y el cargo (cambian los ids y el documento,
   único por tenant), y el recurrente para 59 de ellos.
3. Por API, moviendo el reloj a octubre de 2026: abrir y liquidar las dos quincenas de octubre con los 300.
4. Por SQL: clonar `payroll.periods` y `payroll.employee_results` hacia atrás, las primeras desde la primera de octubre y las segundas desde la segunda. El caso
   se fija con un `UPDATE` de `status` y termina con `ANALYZE` de las tablas sembradas.

**Dónde se toma el tiempo.** Un interceptor de EF en el `PayrollDbContext` anota `TransactionStarted` y `TransactionCommitted`: **T** es ese
lapso, que cubre toda la espera posible del rival. Mientras está abierta cuenta también los comandos de los cinco contextos que intervienen
(Payroll, Hr, Companies, Tenancy, Identity): **N**. Sólo cuenta lo que corre con un `HttpContext` presente, para no sumar los workers del host. La duración de
la petición HTTP se imprime como referencia, no decide.

**Repeticiones.** Por caso, una de calentamiento que se descarta y tres medidas, en serie. Entre una y otra se borra por SQL la quincena que se abrió (sus
eventos caen en cascada). Se imprime cada T, el máximo, N y la petición. Con T de pocos segundos la corrida ronda el minuto; si tarda más, se
deja terminar.

**Umbral.** La base local no tiene latencia de red, y aquí las consultas van en serie, así que se proyecta:

`T proyectado = T máximo + N × 2 ms`

Los 2 ms por ida y vuelta son un **supuesto conservador** para una base en el mismo clúster detrás del pooler, no una medida.
**«Se acerca al límite» es que A o B pase de 10 s proyectados**, un tercio de los 30 s: el resto cubre una CPU más lenta, carga simultánea y
empresas más grandes.

- **Ninguno pasa de 10 s:** no se cambia nada más. La tabla (caso, T de cada repetición, máximo, N, proyectado) y el costo por quincena
  liquidada, `(B − A) / 22`, van en el reporte del implementador, y quien cierra la rama los copia en el comentario de la tarjeta.
- **Alguno pasa:** se aplica la sección 3, se vuelve a medir y se reportan las dos tablas.

La escena no tiene vacaciones, ausencias ni capturas, y se dice junto a la medida. Las dos primeras suman consultas por empleado, como los recurrentes.

### 3. Sólo si pasa el umbral: componer lo ya guardado antes de la transacción

`PeriodOpener`, con quincenas por abrir:

1. Compone los encabezados de `existing` **antes** de abrir la transacción. Si uno da 422, no se ha escrito nada.
2. Abre la transacción, agrega las nuevas con su auditoría y hace `FlushAsync`, como hoy.
3. Relee con `ListAsync` y compone **sólo las que abrió**. Si da 422, soltar la transacción las deshace, como hoy.
4. Confirma con `SaveChangesAsync` y responde con los dos grupos en el orden de siempre.
5. Quien pierde la carrera hace lo de hoy: suelta, `DiscardPendingChanges`, relee y compone todo fuera.

Es correcto porque las nuevas siempre van después de la última guardada, y un encabezado sólo mira su propia quincena y las anteriores.
La transacción pasa a depender de cuántas se abren, no de la historia. Para no repetir el armado, `ListComposer` se parte en dos: componer
encabezados y armar el `PayrollPeriodListDto` con ellos; `ComposeAsync` llama a los dos y `ListPeriodsHandler` no cambia.

Si aun así pasa de 10 s, el implementador se detiene y lo reporta: el siguiente paso ya no está en este spec.

### Decisiones

Decisión tomada: `PeriodOpener` es una clase concreta inyectada, en su propio archivo; alternativa: dejarla en `EnsureCurrentPeriods.cs` o ponerle interfaz; se deshace con: revertir el commit.
Decisión tomada: `ListComposer` sigue estático; alternativa: volverlo servicio también; se deshace con: convertirlo en otra tarjeta.
Decisión tomada: el arnés de medida queda en el repo, apagado y sin umbral de tiempo; alternativa: prueba temporal sin commitear; se deshace con: borrar el archivo y el gancho del fixture.
Decisión tomada: 300 empleados, 120 quincenas y 10 s proyectados con 2 ms por consulta deciden si se acerca al límite; alternativa: otro volumen o margen; se deshace con: cambiar las constantes y volver a medir.
Decisión tomada: si pasa el umbral, lo guardado se compone antes de la transacción y lo nuevo adentro; alternativa: dejar la transacción como está y subir el tiempo límite; se deshace con: revertir el commit.

### Descartado

- **Camino corto: agrupar los 12 parámetros en un `record`.** Baja el conteo, pero los dos handlers seguirían inyectando y repitiendo las mismas dependencias.
- **Una clase base para los dos handlers.** El repo comparte con servicios (`PeriodComposer`, `PeriodActors`), no con herencia.
- **Aplicar la sección 3 sin medir.** CA-1 pide cambiar sólo si la medida lo justifica.
- **Subir el `CommandTimeout`.** El rival esperaría más, con una conexión ocupada: no acorta nada.
- **Traducir el vencimiento a otro código HTTP.** Cambia el contrato y no lo pide ningún criterio.
- **Componer todo después de confirmar.** Un 422 volvería a dejar la quincena guardada, que es el error de la 761.
- **Medir sólo la petición HTTP.** Incluye autorización y lecturas previas, que no hacen esperar a nadie.

## Código a imitar

- `PeriodOpener`: `src/Modules/Payroll/Modules.Payroll.Application/PeriodComposer.cs` (servicio concreto con constructor primario).
- Su registro: las líneas de `PeriodActors` y `PeriodComposer` en `src/Bootstrapper/Registration/PayrollRegistration.cs`.
- El arnés: `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/MessagingReportSummaryMeasurement.cs` (apagado con `SkipUnless`, base propia
  dentro de la prueba, cómo se enciende escrito en el resumen).
- Interceptor en un host de prueba: `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderRepositorySplitQueryTests.cs`
  (`ConfigureDbContext` con `AddInterceptors`). Uno que mira comandos y transacciones a la vez:
  `src/BuildingBlocks/BuildingBlocks.Infrastructure/QueueDoorbellInterceptor.cs`.
- Gancho del fixture: `OperatorTenant` en `PayrollApiFixture` (`PayrollApiSeeds.cs`), un miembro virtual que fija una subclase.
- Transacción que envuelve guardar y componer: `src/Modules/Wms/Modules.Wms.Application/Inbound/StartReceipt.cs`.

## Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia; auditoría en la misma transacción; edición de `.cs` sin `Set-Content`; el implementador no corre el gate; commits
  con `Session:`.
- `.claude/rules/pruebas-y-entorno-local.md`: todo contenedor sale del harness (`StartDatabaseAsync`); una prueba con interceptor levanta su
  propio host; `$env:Seed__Enabled = "false"`.
- `.claude/rules/sql-entre-modulos.md`: se carga al tocar `src/Bootstrapper`, pero aquí sólo se agrega un registro, sin SQL.
- `docs/superpowers/specs/2026-12-24-payroll-open-period-atomic-761-design.md`: el comportamiento que no puede cambiar.
- `docs/glosario.md`: sin términos nuevos.

## Archivos

Crear:

- `src/Modules/Payroll/Modules.Payroll.Application/PeriodOpener.cs`: el servicio.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PeriodOpeningTransactionMeasurement.cs`: el arnés, su fixture y el interceptor.

Modificar:

- `src/Modules/Payroll/Modules.Payroll.Application/EnsureCurrentPeriods.cs`: sale el `PeriodOpener` estático; los dos handlers reciben el servicio.
- `src/Bootstrapper/Registration/PayrollRegistration.cs`: `AddScoped<PeriodOpener>()`, junto a `PeriodComposer`.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollUnitOfWork.cs`: sólo el comentario de `PeriodStartIndex` que dice quién atrapa el código.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollApiSeeds.cs`: un método virtual vacío en `PayrollApiFixture` para que una subclase agregue servicios al host.

Sólo si pasa el umbral:

- `PeriodOpener.cs` y `ListComposer` en `EnsureCurrentPeriods.cs`: la sección 3.
- Crear `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollOpeningTransactionScopeTests.cs`: las dos pruebas del paso 4.

`PayrollOpenPeriodAtomicApiTests.cs`, `ListPeriods.cs` y `README.md` no se tocan.

## Pasos

1. **Línea base.** `PayrollOpenPeriodAtomicApiTests` (7) y `PayrollPeriodApiTests` en verde antes de tocar nada.
2. **El servicio (CA-2, CA-3).** Refactor puro: **no hay RED natural** y no se inventa uno. Lo amarran las del paso 1: 422 sin guardar
   nada, reintento tras cargar los valores, las dos salidas de la carrera, huecos, idempotencia, tope, permisos y auditoría
   (`EnsuringIsAudited`). También cubren un registro olvidado, porque las dos rutas dejarían de responder. Cambio: `PeriodOpener.cs`, handlers,
   registro y comentario. Después, las mismas pruebas en verde sin editarlas, y `ArchitectureTests`.
3. **La medida (CA-1).** `MeasureTheOpeningTransaction` en `PeriodOpeningTransactionMeasurement`: afirma la escena e imprime los números de A y B.
   Tampoco tiene RED: es un arnés, no un comportamiento. Se corre dos veces: apagada (sale como omitida) y encendida, con la salida literal en el reporte:

   ```powershell
   $env:Seed__Enabled = "false"
   $env:QEP_PAYROLL_MEASURE = "1"
   dotnet test tests/Modules/Payroll/Modules.Payroll.IntegrationTests -e DOCKER_HOST=npipe://./pipe/kiri --filter "FullyQualifiedName~PeriodOpeningTransactionMeasurement" --logger "console;verbosity=detailed"
   ```

   Antes se mira que no haya otra corrida de integración en la máquina: competiría por CPU y ensuciaría la medida.
4. **Sólo si A o B pasa de 10 s proyectados (CA-1).**
   - RED: `TheOpeningTransactionDoesNotGrowWithTheSavedPeriods`: abrir la quincena del 2026-11-16 en una compañía con una quincena guardada y en
     otra con tres hace la misma cantidad de comandos dentro de la transacción. Antes de cada apertura, un `GET …/periods` deja en caché los valores legales. Hoy
     falla: con tres hace más. Cuenta comandos y no tiempo, que sería frágil.
   - `EnsuringWithASavedPeriodWithoutLegalValuesSavesNothing`: con una quincena guardada de 2027 y los valores de 2027 borrados después,
     `ensure-current` con otra por abrir da 422 y no queda ninguna nueva. Nace en verde: fija que el 422 de lo ya guardado tampoco escribe.
   - GREEN: la sección 3. Se repiten el paso 3 y las pruebas del paso 1.
5. **Cierre.** `PayrollOpenPeriodAtomicApiTests`, `PayrollPeriodApiTests` y `PayrollPersistenceTests` completas una vez, `ArchitectureTests` y
   `.\scripts\test-feature.ps1 -DryRun`. El reporte lleva la tabla de la medida y dice cuál rama del umbral se tomó.

## Atajos prohibidos

- Cambiar el orden, la transacción o el camino de la carrera «de paso» al mover el código en el paso 2.
- Editar `PayrollOpenPeriodAtomicApiTests` para que pase.
- Pasar `IServiceProvider` a `PeriodOpener`, o crearlo con `new` en los handlers.
- Dejar dependencias sin uso en los handlers, o duplicar el armado de la lista en la sección 3.
- Afirmar un tiempo máximo en una prueba, o medir contra una base en memoria o puertos simulados.
- Reducir la escena, cambiar el umbral o quitar el caso B para que la medida «pase».
- Aplicar la sección 3 sin que la medida lo pida, o reportar un número que no salió de la corrida.
- Subir el `CommandTimeout`, o tragar el vencimiento con un reintento.

## Lo que queda al criterio del implementador

- El nombre del método virtual del fixture y los nombres privados del arnés.
- Si el interceptor es una clase o dos, y cómo se escribe el SQL que clona, mientras la escena sea la de la tabla.
- El valor y el tipo del recurrente, siempre que esté activo, sea sin tope y se aplique en las dos quincenas de octubre.
- Cómo se nombran las dos partes de `ListComposer`, si se llega a la sección 3.
