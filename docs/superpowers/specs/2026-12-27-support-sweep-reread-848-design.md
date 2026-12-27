# 848 - Proyectos: el barrido del soporte no relee los cierres que hoy no pueden avisar

- Tarjeta: 848 `[backend]`, <https://trello.com/c/oCIVJbMz>. Deuda de la 806 (<https://trello.com/c/J2FsiHp1>).
- Rama: `fix/support-sweep-reread-848`, desde `develop` `7ba5f517e`.

En las rutas, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

Pedido, literal de la tarjeta:

> **Deuda: el barrido del soporte relee siempre los cierres que ya no pueden avisar**
>
> `ProjectsSupportEndingWorker` vuelve a leer cada 15 minutos, para siempre, los proyectos cerrados que nunca van a avisar: los de 0 días de soporte y
> los de plazo vencido sin aviso — `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectSupportFeed.cs`, `ListProjectsAsync`. Por
> cada uno relee su plan (los jsonb de precio y aprobación), y uno con el plan ilegible deja además un `LogError` por corrida. El resultado es
> correcto; el costo crece con los cerrados.
>
> Pistas: acotar en SQL por el plazo máximo (3650 días, `ProjectPricingLimits.MaxSupportDays`, de Cotizaciones: Projects no referencia ese módulo)
> quita los muy viejos, pero no los de 0 días. No marques como «avisado» un cierre que no avisó: el spec de la 806 lo prohíbe, porque la marca
> significa que el aviso salió.
>
> **Criterios de aceptación:**
>
> - Un proyecto cerrado con 0 días de soporte, o con el plazo vencido, no se relee en cada corrida del barrido, con una prueba.
> - Un cierre que todavía puede avisar no se pierde, también si el proceso estuvo apagado varios días.
> - Reabrir y volver a cerrar avisa como hoy.

Prototipo: ninguno
Necesidad: https://trello.com/c/l0pZYDbq
Evidencia: ninguna

Con número, para citarlos: CA-1, CA-2 y CA-3, en ese orden. Escenarios: ninguno. Decisiones pendientes del owner: ninguna. Atajos aprobados: ninguno.

## 2. Diseño

### 2.1 Lo verificado en el código

- `ListProjectsAsync` devuelve todo cierre vigente y cotizado sin marca. Los días sólo se saben después de leer el plan, así que cada corrida relee
  también los que vencen dentro de meses, no sólo los de la tarjeta.
- **Los días no cambian después de aprobar.** `Quotation` asigna `ProjectPricing` en dos sitios (líneas 851 y 1079) y los dos pasan antes por
  `EnsureProjectPricingStageCore`, que exige `Draft`. Ningún método devuelve una cotización a `Draft`: sólo la creación asigna ese estado. Un proyecto
  sólo nace de una cotización aprobada (`ProjectBillingPlanReader`).
- **La fecha de cierre tampoco cambia dentro de un cierre.** `ClosedOn` sólo lo escriben `Project.Close` y `Reopen`, y cada cierre deja su propia fila en
  `project_status_changes`. Entonces, las fechas en que un cierre puede avisar son fijas desde que se cierra.
- Lo único que se mueve es «hoy», que depende de la zona de la empresa.
- `ReadManyAsync` omite por igual un plan que falta y uno ilegible: el barrido no los distingue.
- `ProjectDueMilestoneFeed.ListProjectsAsync` lee todo proyecto cotizado, también los cerrados. Un plan ilegible ya deja su error por corrida desde ahí.

### 2.2 La ventana del aviso, por cierre

**Ventana del aviso** (`SupportNoticeWindow`): del primer al último día en que un cierre puede avisar. nuevo

La primera vez que el barrido lee el plan de un cierre, guarda su ventana. Desde ahí la consulta sólo trae ese cierre si «hoy» cae dentro. Es fija, así que
la fila se inserta una vez y nunca se actualiza ni se borra.

En `P.Domain/SupportTerm.cs`:

```csharp
/// nuevo
public readonly record struct SupportNoticeWindow(DateOnly From, DateOnly Until)
{
    public bool Contains(DateOnly today) => From <= today && today <= Until;
}

// en SupportTerm, nuevo: null mientras el proyecto no esté cerrado
public SupportNoticeWindow? NoticeWindow { get; }
// IsEndingOn queda expresado con ella: una sola regla
public bool IsEndingOn(DateOnly today) => NoticeWindow?.Contains(today) ?? false;
```

`Until` es `EndsOn` y `From` es `EndsOn` menos `NoticeDays`, sin bajar de `DateOnly.MinValue` (se resta sobre `DayNumber`): un cierre absurdamente viejo no
puede lanzar, como hoy.

Tabla nueva `projects.project_support_notice_windows`:

| Columna | Tipo |
| --- | --- |
| `closing_id` | `uuid`, llave primaria: el `Id` de la fila `Closed` de `project_status_changes` |
| `tenant_id` | `uuid` |
| `project_id` | `uuid`, FK a `projects.projects` `ON DELETE CASCADE` |
| `notify_from` | `date`, `null` si no hay plazo de soporte |
| `notify_until` | `date`, `null` si no hay plazo de soporte |
| `recorded_at` | `timestamptz` |

| Cierre | Fila | ¿Se lee el plan otra vez? |
| --- | --- | --- |
| Sin fila (recién cerrado, o de antes de este cambio) | No hay | Sí, una vez |
| 0 días de soporte | Las dos fechas en `null` | Nunca |
| La ventana no ha empezado | Con fechas | No, hasta `notify_from` |
| Hoy está dentro y sin marca | Con fechas | Sí, hasta que avise |
| Avisado | La marca de la 806 lo excluye, como hoy | No |
| Ventana vencida | Con fechas | No |

La fila **no significa «avisado» ni «descartado»**: sólo dice cuándo vale la pena mirar. Quién avisa lo siguen decidiendo `SupportTerm.IsEndingOn`, con el
plan leído, y `ProjectSupportNoticeWriter`, que no cambia. La pantalla y el evento siguen calculando `endsOn`; nadie más lee esta tabla.

**Desviación de la 806,** que prohíbe guardar `endsOn`: `notify_until` vale lo mismo. Se acepta porque es un filtro del barrido, no la fuente del plazo, y
porque sus dos entradas no cambian. La regla de `.claude/rules/projects.md` se ajusta para decirlo.

### 2.3 Las piezas

En `P.Application/ProjectSupport.cs`:

```csharp
// IProjectSupportFeed: gana today
Task<IReadOnlyList<ProjectSupportProject>> ListProjectsAsync(
    Guid tenantId, DateOnly today, Guid? afterProjectId, int take, CancellationToken cancellationToken);

/// nuevo. Dates es null si el cierre no tiene plazo de soporte.
public sealed record ProjectSupportNoticeWindow(Guid ProjectId, Guid ClosingId, SupportNoticeWindow? Dates);

/// nuevo
public interface IProjectSupportNoticeWindowStore
{
    /// Guarda las ventanas que falten; una que ya está no se toca.
    Task RecordAsync(
        Guid tenantId, IReadOnlyList<ProjectSupportNoticeWindow> windows, DateTimeOffset now, CancellationToken cancellationToken);
}

/// nuevo
internal sealed record ProjectSupportPage(
    IReadOnlyList<ProjectSupportEnding> Ending, IReadOnlyList<ProjectSupportNoticeWindow> Windows);

// ProjectSupportEndingReader: ListEndingAsync se parte en dos y sigue sin escribir
internal Task<DateOnly> TodayAsync(Guid tenantId, DateTimeOffset now, CancellationToken cancellationToken);
internal Task<ProjectSupportPage> ReadPageAsync(
    Guid tenantId, DateOnly today, IReadOnlyList<ProjectSupportProject> page, CancellationToken cancellationToken);
```

- **Lector:** una ventana por cada proyecto de la página con plan legible, y ninguna para los demás.
- **Feed:** al filtro de la marca se suma, **antes de cortar la página**, que no exista una ventana de ese cierre que deje fuera a hoy:
  `NotifyFrom == null || today < NotifyFrom || NotifyUntil < today`. Filtrar la página ya cortada la dejaría corta y `ProjectDueSweep` creería que
  terminó. El cierre vigente se elige una sola vez por proyecto y sirve a los dos filtros y al resultado; por eso el feed filtra por `Id` y corta la
  página él mismo, sin `PageAfter`, que no cambia. La condición repite en SQL los bordes de `SupportNoticeWindow.Contains`: cambian juntos.
- **Almacén** (`P.Infrastructure/Persistence/ProjectSupportNoticeWindowStore.cs`): un solo `INSERT … SELECT … FROM unnest(…) ON CONFLICT (closing_id) DO NOTHING`
  por página, en el orden de la página. Sin ventanas no va a la base.
- **Worker:** `RunTenantAsync` lee «hoy» una vez por empresa y corrida, y lo usa en la consulta y en el lector. En `listDue`, lee la página, guarda las
  ventanas y devuelve `Ending`. Si guardarlas falla, registra el error con la empresa (`LogWindowsFailed`) y devuelve `Ending` igual; la cancelación
  sí sube. `ProjectDueSweep` no cambia.

`ListTenantIdsAsync` no cambia: en ese punto todavía no se sabe el «hoy» de cada empresa. Una empresa sin nada que mirar cuesta sus guardas y una consulta
vacía, sin leer planes.

### 2.4 Casos

| Caso | Qué pasa |
| --- | --- |
| Reabrir y volver a cerrar (CA-3) | Es otro `closing_id`: no hereda la ventana ni la marca, y se lee de nuevo |
| Se reabre entre leer la página y guardar la ventana | Queda la ventana de un cierre que ya no es el vigente. No estorba |
| Proceso apagado varios días (CA-2) | La consulta compara con el hoy de la vuelta: si sigue en la ventana, avisa; si venció, no, como hoy |
| Módulo apagado, empresa suspendida o con eliminación pedida | No se lee ni se guarda. Al volver, lee los cierres sin ventana y los de ventana abierta: avisa los que sigan en ella y los vencidos ya no |
| La empresa cambia de zona | Las fechas son de calendario y no se recalculan. Si «hoy» retrocede al último día, el cierre vuelve a salir |
| Dos réplicas | Calculan la misma ventana y la segunda no inserta. El aviso único lo sigue dando la marca |
| Falla al avisar | La ventana ya está, pero sin marca y con hoy adentro el cierre sale en la corrida siguiente |
| Falla al guardar las ventanas | La corrida avisa igual y registra el error con la empresa (`LogWindowsFailed`); esos cierres se releen en la siguiente. Que no falle la empresa evita perder el aviso si el error persiste hasta el último día (CA-2) |
| Pod viejo durante el despliegue | No conoce la tabla: relee todo y avisa con su marca. Lo que cierre queda sin fila y lo lee un pod nuevo. Su purgador borra el proyecto y la FK se lleva la fila |
| Primera corrida tras desplegar | Lee una vez todos los cierres sin avisar y guarda sus ventanas |

**Plan ausente o ilegible: no se guarda nada y se relee en cada corrida, con su `LogError`.** No es «no puede avisar nunca»: se repara corrigiendo el dato, o
con una versión que entienda ese valor, y entonces todavía puede avisar. Sin los días no se sabe si ya venció. Es un dato roto que alguien tiene que mirar,
y su número no crece con los cerrados. Callarlo sólo aquí no quita el ruido, porque el barrido de hitos ya registra el mismo plan en cada corrida.

### 2.5 La base

**Migración `AddProjectSupportNoticeWindows`:** su `Up` es una `CreateTable` y el índice de la FK. **No borra, no pisa y no rellena datos.** El `Down` quita la tabla.
Es aditiva: sirve con pods viejos y nuevos, y en un rollback sobra sin estorbar. La tabla entra a `ProjectsTenantDataPurger`, en `Tables` y en `PurgeAsync`,
antes que `projects`. No guarda personas: `ProjectsUserReferenceProbe` no cambia.

`ArchitectureTests` no cambia: no hay worker nuevo, y `MultiReplicaInventory` cita `ProjectSupportNoticeMarks.cs:13`, un archivo que no se toca. Tampoco
cambian rutas, permisos, eventos ni configuración.

### 2.6 Decisiones tomadas

- Decisión tomada: guardar por cierre la ventana de fechas en que puede avisar, en una tabla propia; alternativa: guardar «próximo día en que hay que mirarlo»; se deshace con: quitar el filtro del feed y dejar de escribir la tabla, que es aditiva.
- Decisión tomada: la ventana la guarda el barrido la primera vez que lee el plan; alternativa: escribirla en la transacción del cierre; se deshace con: llamar al almacén desde `CloseProjectHandler`.
- Decisión tomada: un plan ausente o ilegible no guarda ventana, se relee y sigue registrando su error en cada corrida; alternativa: reintentarlo una vez al día; se deshace con: guardar una fecha de reintento para ese cierre.
- Decisión tomada: `ListTenantIdsAsync` sigue listando toda empresa con un proyecto cerrado y cotizado; alternativa: filtrar también ahí por ventana, con margen de zona horaria; se deshace con: sumar ese filtro a la consulta.
- Decisión tomada: si falla guardar las ventanas, la corrida avisa igual y registra el error; alternativa: que falle la empresa en esa corrida; se deshace con: quitar el `catch` del worker.

### 2.7 Alternativas descartadas

- **Fila de «descartado» por cierre:** no evita releer los que vencen dentro de meses, y un cambio de zona horaria podría descartar uno que aún puede avisar.
- **«Próximo día en que hay que mirarlo»:** obliga a actualizar la fila al vencer, con carreras entre réplicas, y tiene el mismo problema de zona.
- **Memoria del proceso:** se pierde en cada despliegue y cada réplica la rehace.
- **Tope de 3650 días en SQL:** no quita los de 0 días y copia una constante de Cotizaciones.
- **Columnas en `project_support_notices`:** una fila ahí significa «avisó», también para un pod viejo, que callaría el cierre.
- **Columnas en `projects`:** subirían la versión del tablero, y un pod viejo no las limpiaría al reabrir.

## 3. Código a imitar

| Pieza | Archivo que ya lo hace |
| --- | --- |
| `SupportNoticeWindow` y `NoticeWindow` | `P.Domain/SupportTerm.cs` |
| La fila y su configuración | `P.Infrastructure/Persistence/ProjectSupportNoticeMark.cs` y `ConfigureSupportNoticeMark` en `ProjectsDbContext.cs` |
| El almacén | `P.Infrastructure/Persistence/ProjectSupportNoticeMarks.cs`; el `unnest`, `src/Modules/Geography/Modules.Geography.Infrastructure/Seed/RegionSeeder.cs` |
| El filtro antes de paginar | El de la marca, en `P.Infrastructure/Persistence/ProjectSupportFeed.cs` |
| Migración y su prueba | `AddProjectSupportNotices` y `TheSupportNoticesUpOnlyCreatesItsTable` en `T.IntegrationTests/ProjectsMigrationTests.cs` |
| Pruebas del lector y del worker | `T.UnitTests/ProjectSupportEndingReaderTests.cs` y `T.IntegrationTests/ProjectsSupportEndingWorkerTests.cs` |
| Romper un plan en una prueba | `AProjectWithAnUnreadablePlanDoesNotStopTheOthers` en `T.IntegrationTests/ProjectsBillingCutWorkerTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Reglas duras»: TDD con RED y GREEN literales; el `Up` nunca borra datos; los commits terminan sólo con `Session:`.
- `CLAUDE.md`, «Verificación»: la 848 **no** está en la excepción temporal de Proyectos. El implementador corre la integración filtrada por nombre, y quien
  cierra la rama corre `.\scripts\test-feature.ps1`.
- `CLAUDE.md`, «Convenciones del backend»: todo método de repositorio recibe `tenantId`.
- `.claude/rules/projects.md`: el plan sale sólo por `ProjectBillingPlanReader`; el plazo sale sólo de `SupportTerm`; marca y evento pasan sólo por
  `ProjectSupportNoticeWriter`; un proyecto roto no tumba a los demás; «hoy» es el de la empresa.
- `.claude/rules/build-y-despliegue.md`: expand/contract y migración con el factory de diseño.
- `.claude/rules/pruebas-y-entorno-local.md`: el harness de integración.

## 5. Archivos

**Crear**

- `P.Infrastructure/Persistence/ProjectSupportNoticeWindowRow.cs`: la fila de la ventana de un cierre.
- `P.Infrastructure/Persistence/ProjectSupportNoticeWindowStore.cs`: el `INSERT` por página.
- `P.Infrastructure/Persistence/Migrations/<fecha>_AddProjectSupportNoticeWindows.cs` y su `.Designer.cs`: generados.

**Modificar en `src`**

- `P.Domain/SupportTerm.cs`: `SupportNoticeWindow`, `NoticeWindow`, e `IsEndingOn` expresado con ella.
- `P.Application/ProjectSupport.cs`: `today` en el feed, el puerto del almacén, sus records y el lector en dos métodos.
- `P.Infrastructure/Persistence/ProjectSupportFeed.cs`: el filtro por ventana.
- `P.Infrastructure/ProjectsSupportEndingWorker.cs`: «hoy» una vez, guardar las ventanas, y su comentario.
- `P.Infrastructure/ProjectsInfrastructureExtensions.cs`: el registro del almacén.
- `P.Infrastructure/Persistence/ProjectsDbContext.cs`, `ProjectsTenantDataPurger.cs` y `Migrations/ProjectsDbContextModelSnapshot.cs` (generado): la tabla.

**Modificar en pruebas**

- `T.UnitTests/SupportTermTests.cs` y `ProjectSupportEndingReaderTests.cs`: la ventana, y lo que devuelve el lector.
- `T.UnitTests/ProjectsTestDoubles.cs`: `FakeProjectSupportFeed` con la firma nueva.
- `T.IntegrationTests/ProjectsMigrationTests.cs` y `ProjectsTenantDataPurgerTests.cs`: la migración y la tabla sembrada.
- `T.IntegrationTests/ProjectsSupportEndingWorkerTests.cs`: los casos del paso 4.

**Documentos**

- `.claude/rules/projects.md`: la viñeta del plazo de soporte.
- `README.md`, § «Proyectos (plazo de soporte)»: qué relee el barrido, la migración y el despliegue.

`docs/estado.md` y `docs/glosario.md` no se tocan en la rama; al cerrar, el glosario gana **Ventana del aviso** (`SupportNoticeWindow`).

## 6. Pasos

Un solo bloque y un implementador. Cada paso deja su commit, con RED y GREEN literales; si el fallo esperado es de compilación, el RED es la salida del
build. Los esperados son literales.

1. **La ventana (CA-2). Unitaria,** `SupportTermTests`:
   - `TheNoticeWindowGoesFromSevenDaysBeforeToTheLastDay`: cerrado el 2026-12-26 con 30 días → 2027-01-18 a 2027-01-25.
   - `BeforeClosingThereIsNoNoticeWindow`: `Active`, 90 días → `null`.
   - `AnAbsurdClosingDateDoesNotFail` afirma además una ventana de 0001-01-01 a 0001-01-04 (cerrado el 0001-01-01 con 3 días).
   - `ItIsEndingFromSevenDaysBefore` y `AShortTermIsEndingOnTheClosingDay` siguen en verde sin cambiar.

   Cambio: `SupportTerm.cs`.

2. **La base. Integración:**
   - `ProjectsMigrationTests.TheSupportNoticeWindowsUpOnlyCreatesItsTable`: dos operaciones, una `CreateTableOperation` con llave `closing_id`, FK `Cascade` y sólo
     `notify_from` y `notify_until` anulables, y una `CreateIndexOperation` sobre `project_id`.
   - `ProjectsTenantDataPurgerTests`: la tabla en la lista esperada y una fila sembrada.

   Cambio: la fila, su configuración, el purgador y la migración:

   ```powershell
   dotnet ef migrations add AddProjectSupportNoticeWindows --project src/Modules/Projects/Modules.Projects.Infrastructure --context ProjectsDbContext -o Persistence/Migrations
   ```

3. **Qué ventana sale de cada cierre (CA-1, CA-2). Unitaria,** `ProjectSupportEndingReaderTests`, con hoy 2026-12-26:
   - `EveryClosingThatWasReadGetsItsWindow`: cerrado hoy con 7 días → 2026-12-26 a 2027-01-02; hoy con 30 → 2027-01-18 a 2027-01-25; hoy con 0 → `null`;
     cerrado el 2026-12-15 con 10 → 2026-12-18 a 2026-12-25. Cada una con su proyecto y su cierre, y `Ending` trae sólo el primero.
   - `AnUnreadablePlanDoesNotStopTheOthers` afirma además que el roto no trae ventana y el otro sí.
   - `TodayIsTheDayOfTheCompany` pasa por `TodayAsync`, con los mismos esperados. Las demás sólo cambian la llamada.

   Cambio: los records y el lector. El worker se adapta para compilar, todavía sin guardar.

4. **El barrido no relee (CA-1, CA-2, CA-3). Integración,** `ProjectsSupportEndingWorkerTests`. «Pendientes» es lo que devuelve
   `IProjectSupportFeed.ListProjectsAsync` para ese día: es de donde el barrido saca qué planes leer. Cierre el 2026-01-15.
   - `AClosingThatCannotNotifyTodayIsNotReadAgain`, teoría: 0 días, corrida del 2026-02-10; 30 días, corrida del 2026-02-15 (vencido); 30 días, corrida
     del 2026-01-20 (no ha empezado). Antes de correr hay un pendiente; después, ninguno. Cero avisos y **cero marcas**.
   - `AClosingReadEarlyStillNotifiesAfterDaysOff`: corrida el 2026-01-20, sin aviso; la siguiente es la del último día, 2026-02-14 → un aviso.
   - `AnEndedTermIsReadAgainIfTheCompanyDayGoesBack`: tras la corrida del 2026-02-15, pendientes del 2026-02-14 → el cierre.
   - `ClosingAgainAfterAnEndedTermNotifies`: corrida el 2026-02-15, sin aviso; se reabre y se cierra con fecha 2026-01-20; otra corrida el 2026-02-15 → un
     aviso con `endsOn` 2026-02-19.
   - `AnUnreadablePlanIsReadAgainAndNotifiesOnceRepaired`: ya cerrado, `billingMode` en `"Weekly"`; corrida del 2026-02-10 → cero avisos y sigue pendiente;
     se devuelve a `"Fixed"` y la siguiente corrida avisa.
   - Las que ya existen siguen en verde sin cambiar sus esperados. `TheNoticeGoesOutSevenDaysBeforeInTheCompanyZone` prueba además que un cierre ya leído
     vuelve al abrirse su ventana, y `EveryClosedProjectIsReachedAcrossPages`, que el filtro no acorta las páginas.

   Cambio: el puerto, el almacén, su registro, el filtro del feed y el worker.

   De la revisión, en la misma clase:
   - `AFailureSavingTheWindowsStillNotifiesAndTheyAreSavedOnTheNextRun`: el almacén falla en la primera corrida → un aviso y un error registrado, y el
     cierre de 0 días sigue pendiente; en la siguiente, con el almacén sano, deja de estarlo.
   - `AFailureSavingTheWindowsDoesNotStopTheNextPages`: con páginas de un proyecto y el almacén fallando siempre → un aviso y dos errores.
   - `AClosingLeftOutByItsWindowDoesNotHideTheNextPage`: con páginas de un proyecto, el de `Id` menor tiene una ventana que excluye a hoy → avisa el
     segundo.

5. **Cierre,** en un commit `docs:`. La viñeta de `projects.md` dice: `project_support_notice_windows` guarda por cierre cuándo puede avisar y es sólo el filtro del
   barrido; no es la fuente de `endsOn` ni significa «avisado»; un plan ilegible no la escribe; y quien cambie `NoticeDays`, la cuenta de `SupportTerm`, o
   haga editables los días o la fecha de un cierre tiene que decidir qué pasa con las filas guardadas. El README, lo de §2.2, §2.4 y §2.5.

   Después corren completos `Modules.Projects.UnitTests` y `ArchitectureTests`, y compila `src/Api`. El implementador corre
   `.\scripts\test-feature.ps1 -DryRun`; el gate lo corre quien cierra la rama.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 3, 4 |
| CA-2 | 1, 3, 4 |
| CA-3 | 4 |

## 7. Atajos prohibidos

- Escribir en `project_support_notices` un cierre que no avisó.
- Recordar los descartados en memoria, o por proyecto o fecha en vez de por cierre.
- Copiar los 3650 días en Proyectos, referenciar Cotizaciones o leer los días con SQL sobre `quotations`.
- Restar los siete días en el SQL o en el worker: la ventana sale sólo de `SupportTerm`.
- Avisar desde la ventana guardada sin leer el plan, o usarla para `support` en la pantalla o en el evento.
- Filtrar la página después de cortarla.
- Guardar una ventana, o las fechas en `null`, para un plan que no se pudo leer; o callar su error.
- Comparar la ventana con la fecha UTC.
- Un `INSERT` por proyecto, o rellenar la tabla en la migración.
- Editar a mano la migración o su snapshot.
- Probar CA-1 sólo con dobles: el filtro vive en SQL.

## 8. Lo que queda al criterio del implementador

- Los nombres de métodos privados y ayudantes de prueba, y si un caso de una teoría va en su propia prueba, mientras no falte ninguno.
- Cómo escribe el filtro en LINQ, mientras filtre en SQL antes de paginar y sea una consulta por página.
- Cómo pasa a `unnest` las fechas anulables, mientras sea un solo comando parametrizado por página.
- El texto de comentarios, README y viñeta, mientras digan lo de §2.

Risk: bajo. La migración es aditiva y no toca dinero ni contratos. Lo delicado es callar un cierre que todavía podía avisar: lo cubren las fechas fijas por
cierre, no guardar nada sin leer el plan, y las pruebas del paso 4.
