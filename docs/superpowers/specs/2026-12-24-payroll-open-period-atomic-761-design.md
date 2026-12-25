# Abrir una quincena sin valores legales no deja nada guardado (tarjeta 761)

## Qué y por qué

Abrir una quincena de un año sin valores legales responde 422 `payroll.legal_parameter.missing`, pero la quincena queda guardada:
`PeriodOpener.OpenAsync` guarda antes de `ListComposer.ComposeAsync`, que es donde salta el error. La persona ve un error y el dato cambió.

Copia literal de la tarjeta (<https://trello.com/c/fSv8pMzw>):

> [backend] Nómina: abrir una quincena sin valores legales responde 422 y deja la quincena guardada.
>
> Qué y por qué: abrir una quincena de un año sin valores legales responde 422 `payroll.legal_parameter.missing`, pero la quincena queda guardada. La persona ve un error y el dato cambió; repetir `open-next` abre además la quincena siguiente.
>
> Contrato: POST /api/v1/tenants/{tenantId}/payroll/companies/{companyId}/periods/ensure-current y …/open-next. Causa: PeriodOpener.OpenAsync guarda antes de ListComposer.ComposeAsync, donde salta el 422; no hay transacción. Mismo 422, ningún código nuevo. No cambian rutas, permisos ni respuesta.
>
> Requisitos: si la operación responde 422, no queda ninguna quincena nueva guardada. Revisar también qué devuelve GET …/periods cuando ya hay una quincena guardada de un año sin valores, porque usa el mismo armado.
>
> Criterios de aceptación:
> 1. Con un año sin valores legales, ensure-current y open-next responden 422 y la lista de quincenas queda igual que antes.
> 2. Tras cargar los valores, repetir la misma llamada abre las quincenas que habría abierto la primera vez.

Criterios de aceptación:

- CA-1. Con un año sin valores legales, `ensure-current` y `open-next` responden 422 y la lista de quincenas queda igual que antes.
- CA-2. Tras cargar los valores, repetir la misma llamada abre las quincenas que habría abierto la primera vez.

Prototipo: no aplica.
Necesidad: ninguna
Evidencia: ninguna

## Diseño

**Una transacción envuelve guardar y componer.** Es el orden que ya usa Bodegas: abrir la transacción, enviar los cambios sin confirmar
(`FlushAsync`), componer la respuesta y confirmar con `SaveChangesAsync`. Si componer falla, por lo que sea, soltar la transacción deshace
las quincenas, sus eventos y su auditoría.

- **Application, puerto `IPayrollUnitOfWork`.** Hoy `SaveChangesAsync` confirma la transacción abierta, así que envolver las dos llamadas con
  `BeginTransactionAsync` y nada más no arregla el error. Se suman dos métodos, con el mismo nombre y sentido que en `IWmsUnitOfWork`:
  - `FlushAsync`: envía lo acumulado a la transacción abierta, sin confirmarla, y traduce los errores igual que `SaveChangesAsync`. Sin
    transacción abierta lanza `InvalidOperationException`, como `LockCompensationRequestsAsync`: si no, confirmaría en silencio.
  - `DiscardPendingChanges`: suelta lo rastreado sin guardar.
- **Infrastructure, `PayrollUnitOfWork`.** El guardado con su traducción de errores pasa a un método privado que comparten `FlushAsync` y
  `SaveChangesAsync`; la confirmación queda sólo en `SaveChangesAsync`. Los demás casos de uso no cambian.
- **Application, `PeriodOpener`.** Pasa a abrir **y** componer, porque las dos cosas van en la misma transacción. Los dos handlers siguen
  decidiendo qué falta (`PeriodPlan`) y le pasan cómo componer:
  1. Sin quincenas que abrir, compone y responde, sin transacción (como hoy, no escribe nada).
  2. Si faltan, abre la transacción, agrega las quincenas y su auditoría, `FlushAsync`, relee con `ListAsync`, compone y confirma con
     `SaveChangesAsync`.
  3. Si `FlushAsync` da `PayrollErrorCodes.PeriodAlreadyExists`, va por el camino de la carrera.

**La carrera.** El índice único `IX_periods_tenant_company_start` sigue siendo el árbitro. La segunda petición espera en el `INSERT` a que la primera termine:

- La primera confirmó: la segunda recibe la violación. **Suelta la transacción completa**, llama a `DiscardPendingChanges`, relee lo que quedó
  y compone fuera de la transacción, sin guardar nada. Responde lo mismo que hoy. No sigue en la misma transacción por dos motivos: Postgres
  la deja abortada tras el error, y las quincenas fallidas siguen como `Added` en el `ChangeTracker`, así que el `SaveChangesAsync` que
  confirma las volvería a insertar. EF Core crea un savepoint propio al guardar dentro de una transacción y nadie lo apaga en `src`, pero el
  diseño no depende de eso.
- La primera se deshizo (su 422): la segunda inserta y sigue su propio camino, con el mismo resultado.

**Auditoría.** `PayrollAuditPublisher` acumula en el mismo `PayrollDbContext`, así que se deshace con la quincena. Abrir una quincena no
publica ningún mensaje de outbox.

**Reintentos.** `PayrollInfrastructureExtensions` no activa `EnableRetryOnFailure` y no hay ninguno en `src`: una transacción abierta a mano no
necesita `CreateExecutionStrategy`.

**Lecturas dentro de la transacción.** Los repositorios de Payroll comparten el `PayrollDbContext` y ven las quincenas enviadas, incluida la
primera del mes que mira una segunda (`PeriodApprovals`, `FirstHalfResults`). Hr y Compañías leen con su propia conexión y no necesitan
verlas. El nivel sigue en READ COMMITTED, que es lo que exige `ReferenceLock`.

**`GET …/periods` con una quincena ya guardada de un año sin valores.** Comprobado leyendo el código: responde 422
`payroll.legal_parameter.missing` para **toda** la lista, también para las quincenas de años con valores. `ComposeHeaderAsync` pide el
SMMLV de cada quincena que no esté `Approved` ni `Closed` y no tenga foto legal, y una sola que falle corta la lista. **No cambia aquí**:

- Con este arreglo ya no se crean quincenas así. Las que dejó el error se leen solas en cuanto el operador carga los valores del año.
- El encabezado lleva `employeeCount`, que depende del SMMLV (excluye a quien gana menos del mínimo). Mostrar la quincena sin ese dato cambia
  el contrato con el frontend. **Decisión abierta del owner, que no bloquea esta tarjeta.** Recomendación: dejarlo así y, si se quiere ver
  las demás quincenas mientras faltan los valores, hacerlo en una tarjeta propia con `[frontend]`.
- La quincena ya guardada no se borra: es un dato, y al cargar los valores queda correcta.

Mientras exista una de esas, `ensure-current` y `open-next` también responden 422, y ahora no guardan nada nuevo.

Sin rutas, permisos, códigos, campos ni migración nuevos.

Decisión tomada: transacción que envuelve guardar y componer, con `FlushAsync` y `DiscardPendingChanges` en el puerto de Payroll; alternativa: comprobar los valores antes de guardar; se deshace con: revertir el commit.
Decisión tomada: quien pierde la carrera suelta la transacción y relee fuera de ella; alternativa: seguir en la misma transacción con un savepoint; se deshace con: revertir el commit.
Decisión tomada: `GET …/periods` conserva su 422 y una prueba lo fija; alternativa: no dejar prueba; se deshace con: borrar la prueba.

Descartado:

- **Camino corto: resolver los valores legales de lo que falta antes de guardar.** Sólo cubre una causa de fallo: cualquier otro error al
  componer seguiría dejando la quincena guardada. Tampoco ve una quincena ya guardada sin valores, que hace fallar la respuesta después de
  guardar las nuevas, y repite una regla que ya vive en el compositor.
- **Componer antes de guardar, en memoria.** Las lecturas de la primera quincena del mes no la verían en la base, y quien pierde la carrera
  respondería ids que no existen.
- **Borrar la quincena al recibir el 422.** Es una compensación que puede fallar a medias y deja la auditoría.
- **Un candado por compañía.** El índice único ya resuelve la carrera.

## Código a imitar

- Transacción, `FlushAsync`, componer y confirmar: `src/Modules/Wms/Modules.Wms.Application/Inbound/StartReceipt.cs`.
- Los dos métodos del puerto: `src/Modules/Wms/Modules.Wms.Application/WmsPorts.cs` (`FlushAsync`, `DiscardPendingChanges`) y su implementación
  en `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WmsUnitOfWork.cs` (`PersistAsync` compartido; sin copiar su savepoint).
- Transacción y guarda de transacción abierta en Payroll: `src/Modules/Payroll/Modules.Payroll.Application/CreateLeaveRequest.cs` y
  `LockCompensationRequestsAsync` en `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollUnitOfWork.cs`.
- Pruebas HTTP: `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollPeriodApiTests.cs`.
- Cambiar la tabla legal en una prueba y restaurarla: `PayrollLegalPhotoApiTests.cs` (`finally`) y `PayrollApiSeeds.SeedIllnessRatesAsync`
  (SQL más `ILegalParameterCacheVersion.BumpAsync`), en la misma carpeta.
- Esperar a que una petición quede bloqueada: `WaitUntilApprovalWaitsOnTheEmployeeLockAsync` en `PayrollCompensatedVacationApiTests.cs`.
- Unidad de trabajo contra Postgres: `TwoPeriodsCannotShareAStart` en `PayrollPersistenceTests.cs`.

## Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia; auditoría en la misma transacción; traducir errores de base en Infrastructure y por nombre de índice;
  aislamiento por `tenantId`; edición de `.cs` sin `Set-Content`; commits con `Session:`.
- `.claude/rules/pruebas-y-entorno-local.md`: la integración es para lo que toca la base o el HTTP (este caso); `Seed__Enabled=false`; todo
  contenedor sale del harness.
- `.claude/rules/rrhh.md`: no aplica; cubre los documentos y tablas de Hr, que aquí sólo se leen.
- `docs/glosario.md`: no define quincena ni valores legales; se usan los nombres del código (`PayrollPeriod`, `IPayrollLegalValues`). No se
  agrega ningún término.

## Archivos

Modificar:

- `src/Modules/Payroll/Modules.Payroll.Application/IPayrollUnitOfWork.cs`: `FlushAsync` y `DiscardPendingChanges`, con su resumen.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollUnitOfWork.cs`: la implementación.
- `src/Modules/Payroll/Modules.Payroll.Application/EnsureCurrentPeriods.cs`: `PeriodOpener`, los dos handlers y sus resúmenes.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollPersistenceTests.cs`: los dos métodos nuevos.

Crear:

- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollOpenPeriodAtomicApiTests.cs`: clase y base propias, porque la tabla legal es
  global a la base.

`README.md` no documenta estas rutas y el contrato no cambia: no se toca. `ListPeriods.cs` y `PayrollLegalValues.cs` tampoco.

## Pasos

**Año sin valores en el harness.** Las migraciones siembran 2025 y 2026 completos, así que basta con mover `_fixture.Clock.UtcNow`: con hoy en 2027,
o con `open-next` desde la segunda quincena de diciembre de 2026, falta 2027. **Cargarlos:** un ayudante de la clase copia por SQL las filas con
`effective_from = '2026-01-01'` de `hr.legal_parameters` y `hr.legal_parameter_brackets` a `'2027-01-01'` y llama a
`ILegalParameterCacheVersion.BumpAsync` (sin eso la caché de 60 s las oculta). Quien los carga los borra en `finally`, con otro `BumpAsync`,
para que el orden de las pruebas no importe.

1. **CA-1, `ensure-current`.** Prueba `EnsuringAYearWithoutLegalValuesSavesNothing`: con la quincena del 2026-11-01 abierta y hoy en 2027-01-10,
   `POST ensure-current` da 422 `payroll.legal_parameter.missing`; `GET …/periods` responde 200 con la misma única quincena (mismo id y versión), o
   sea que tampoco quedan las intermedias de 2026; y `audit.entries` del tenant no suma ninguna `PayrollAuditActions.PeriodCreated`. RED: la lista ya
   no se puede leer, porque la quincena de 2027 quedó guardada.
2. **CA-1, `open-next`.** Prueba `OpeningNextIntoAYearWithoutLegalValuesSavesNothingEvenTwice`: con las dos de diciembre de 2026 abiertas y hoy en
   2026-12-20, dos `POST open-next` seguidos dan 422 y `GET …/periods` sigue igual, con `nextPeriodStartsOn` en 2027-01-01.
3. **Unidad de trabajo.** En `PayrollPersistenceTests`: `AFlushedPeriodIsGoneWhenTheTransactionIsDropped` (enviar y soltar sin guardar no deja
   quincena), `SavingAfterAFlushConfirmsIt`, `FlushingWithoutATransactionIsRejected` y `AFlushedDuplicateIsPeriodAlreadyExists` (tras soltar la
   transacción y `DiscardPendingChanges`, el mismo scope puede leer y guardar otra quincena). RED de compilación. Luego el puerto y
   `PayrollUnitOfWork`.
4. **El arreglo.** `PeriodOpener` abre y compone dentro de la transacción, con el camino de la carrera. Quedan en verde los pasos 1 y 2.
5. **CA-2.** Pruebas `AfterLoadingTheValuesEnsuringOpensWhatItWouldHaveOpened` (tras el 422 del paso 1, carga 2027 y repite: 200 con
   2027-01-01, 2026-12-16, 2026-12-01, 2026-11-16 y 2026-11-01) y `AfterLoadingTheValuesOpeningNextOpensOnlyTheNextOne` (tras dos 422, carga
   y repite: la más nueva es 2027-01-01, no 2027-01-16).
6. **Carrera.** En un scope de DI la prueba abre la transacción con `IPayrollUnitOfWork`, agrega la quincena actual y hace `FlushAsync`; lanza
   `ensure-current` por HTTP y espera a ver en `pg_locks` una espera `transactionid` no concedida (con tope de tiempo; si la petición termina
   antes, la prueba falla).
   - `EnsuringWhileAnotherRequestOpensTheSamePeriodAnswersWithTheOneThatStayed`: la prueba confirma; la petición responde 200 con una sola
     quincena, la del id confirmado, y no deja auditoría de una quincena suya.
   - `EnsuringWhileAnotherRequestRollsBackOpensThePeriod`: la prueba suelta la transacción; la petición responde 200 con la quincena que abrió ella.
7. **`GET` sin cambio.** Prueba `ListingWithASavedPeriodOfAYearWithoutLegalValuesIs422`: carga 2027, abre 2027-01-01, borra los valores y pide
   `GET …/periods`: 422 `payroll.legal_parameter.missing`. Al volver a cargarlos, responde 200 con la quincena. Nace en verde: fija lo que hoy pasa.
8. **Cierre del bloque.** `PayrollPeriodApiTests`, `PayrollPersistenceTests` y la clase nueva completas, una vez, más `ArchitectureTests`.

## Atajos prohibidos

- Comprobar los valores antes de guardar en vez de la transacción, o además de ella.
- Atrapar el 422 y borrar la quincena, o devolver 200 sin ella.
- Que `SaveChangesAsync` deje de confirmar la transacción abierta: las solicitudes de vacaciones dependen de eso.
- Tragar `PeriodAlreadyExists` y seguir en la misma transacción, o confirmar sin soltar las quincenas fallidas.
- Copiar el bloque de `catch` del guardado en `FlushAsync` en vez de compartirlo.
- Repetir el flujo de la transacción en cada handler.
- Cambiar el `GET`, el DTO o el puerto de valores legales.
- Simular `IPayrollLegalValues` o el unit of work en las pruebas, o probar la carrera con dos peticiones sueltas y esperas fijas.

## Lo que queda al criterio del implementador

- El nombre del método de `PeriodOpener` y cómo recibe la composición (un delegado o los datos de `ListComposer`), siempre en un solo sitio.
- Los nombres privados de `PayrollUnitOfWork` y los ayudantes de la clase de pruebas.
- Partir o juntar las pruebas de `PayrollPersistenceTests`, si cada afirmación queda cubierta.
