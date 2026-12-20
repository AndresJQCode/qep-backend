# Hr: la prueba de `ListByIdsAsync` no depende del orden de los ids v7

Tarjeta 580 — `[backend] Deuda: ListByIdsReturnsOnlyTheRequestedEmployeesOfTheTenant compara ids v7 en orden de Guid (roja ajena)`.
Rama `fix/hr-listbyids-order-580`, parte de `develop` `40d71d2f6`. Clase: simple. Sólo `tests/`: sin código de producción ni
`tests/ArchitectureTests/`.

## 1. Qué y por qué

Pedido de la tarjeta, literal:

> 580 - [backend] Deuda: ListByIdsReturnsOnlyTheRequestedEmployeesOfTheTenant compara ids v7 en orden de Guid (roja ajena)
> Pendiente: `Modules.Hr.IntegrationTests.HrPersistenceTests.ListByIdsReturnsOnlyTheRequestedEmployeesOfTheTenant`
> (`tests/Modules/Hr/Modules.Hr.IntegrationTests/HrPersistenceTests.cs:194-215`) es intermitente: espera `[first.Id, third.Id]` tras
> `OrderBy(id => id.Value)` (línea 209), pero los ids son `Guid.CreateVersion7()` (`EmployeeId.New()`) y el orden de `Guid` de .NET
> compara primero los campos int/short, no el timestamp; el resultado depende del instante en que se generan los ids. Compararla sin
> orden (conjunto) o con el orden explícito de los ids creados.
> Criterio de aceptación: «La prueba pasa en cualquier orden de generación de los ids (por ejemplo 20 corridas seguidas del proyecto Hr).»
> Decisiones pendientes del owner: ninguna. Prototipo: no aplica. Necesidad: ninguna. Clase: simple.

Criterios de aceptación:

- **CA-1** La prueba pasa en cualquier orden de generación de los ids. Se traduce así: la prueba siembra a propósito ids cuyo orden de
  `Guid` es el **inverso** al de creación (determinista, sin depender del reloj) y pasa; y el implementador corre 5 veces seguidas el
  filtro de la clase `HrPersistenceTests`, todas en verde (no el gate ni las 20 corridas del proyecto entero).
- **CA-2** La prueba sigue protegiendo lo mismo que hoy: salen exactamente los dos empleados pedidos del tenant (ni el de otro tenant ni
  el id inexistente, ni duplicados), y el empleado leído conserva sus datos de pago.

Prototipo: no aplica
Necesidad: ninguna
Evidencia: ninguna

## 2. Diseño

**Lo que hace el código hoy (verificado):**

- `EmployeeId` (`src/Modules/Hr/Modules.Hr.Domain/EmployeeId.cs`) es `readonly record struct EmployeeId(Guid Value)` con
  `New() => new(Guid.CreateVersion7())`. El constructor público `new EmployeeId(Guid)` existe, y `Employee.Hire` recibe el `EmployeeId`
  como primer argumento, así que la prueba puede fijar el id.
- `EmployeeRepository.ListByIdsAsync` (`src/Modules/Hr/Modules.Hr.Infrastructure/Persistence/EmployeeRepository.cs:132-145`) filtra
  `TenantId == tenantId && wanted.Contains(employee.Id)` y hace `ToListAsync` **sin `OrderBy`**: Postgres no garantiza ningún orden de
  filas. El contrato (`IEmployeeRepository.ListByIdsAsync`, `src/Modules/Hr/Modules.Hr.Application/IEmployeeRepository.cs`) tampoco
  promete orden, y quien lo usa (`src/Bootstrapper/PayrollHrDirectory.cs`, `ListEmployeeNamesAsync` y `ListPaymentsAsync`) sólo mapea
  cada fila. **El repositorio devuelve las filas en un orden no definido, y así se queda:** esta tarjeta no toca producción.

**La causa, precisada contra el código.** La prueba ordena el resultado por `Guid` y lo compara con la lista literal
`[first.Id, third.Id]`, en orden de creación. Esa comparación supone que el orden de `Guid` de .NET sigue al de creación. El pendiente
dice que `Guid.CompareTo` mira primero los campos int/short y no el timestamp; medido el 2026-12-19 con el SDK del repo, el matiz es
otro y la conclusión es la misma:

- Con milisegundos distintos el orden de `Guid` **sí** sigue al timestamp: en un v7 los campos int y short (`_a`, `_b`) son los 48 bits
  del timestamp, y se comparan sin signo. `Guid.CreateVersion7(t)` y `Guid.CreateVersion7(t + 1 s)` salen en orden.
- **Dentro del mismo milisegundo** el orden lo deciden los bits aleatorios (`_c` en adelante): de 20 000 pares creados seguidos,
  10 015 quedaron invertidos (≈50 %). `first`, `skipped` y `third` se crean uno tras otro en la misma prueba, casi siempre en el mismo
  milisegundo, así que el orden de `Guid` de `first` y `third` es una moneda al aire.

Así que la prueba no falla por lo que hace el repositorio, sino porque compara contra un orden que ella misma no fija.

**Lo que se hace.**

1. La prueba siembra `first` y `third` con ids de orden de `Guid` invertido a propósito: `third` con
   `new EmployeeId(Guid.CreateVersion7(Now))` y `first` con `new EmployeeId(Guid.CreateVersion7(Now.AddMilliseconds(1)))`. Con
   milisegundos distintos el orden es determinista (`first` > `third`) y los bits aleatorios mantienen únicos los ids entre corridas
   sobre la misma base. Con la aserción de hoy eso falla **siempre** (RED determinista, sin reloj).
2. La aserción ordena **los dos lados** con la misma clave:
   `Assert.Equal(new[] { first.Id, third.Id }.OrderBy(id => id.Value), found.Select(employee => employee.Id).OrderBy(id => id.Value))`.
   Es el patrón que ya usa `FileResourceRepositoryTests` para el mismo método en Storage.

Para fijar el id, el ayudante `Hire` de la clase gana un parámetro opcional `EmployeeId? id = null` (`id ?? EmployeeId.New()`); las
demás pruebas no cambian.

**Alternativas descartadas.**

- **Quitar el `OrderBy` y comparar contra la lista literal.** Cambia una moneda al aire por otra: Postgres no promete orden sin
  `ORDER BY`. Descartada.
- **Comparar como conjunto sin orden** (`Assert.Equivalent`, `ToHashSet()` o `Assert.Contains` por elemento). Un conjunto esconde un
  duplicado (una fila repetida por un `Include` mal puesto pasaría), y `Assert.Equivalent` no estricto deja pasar elementos de más en
  el resultado. Ordenar los dos lados con la misma clave y comparar con `Assert.Equal` exige el mismo número de elementos y los mismos
  valores sin depender del orden de llegada. Por eso se prefiere el orden explícito sobre ambos lados.
- **Hacer que el repositorio ordene** (`OrderBy(employee => employee.Id)`). Toca producción para acomodar una prueba, y el contrato no
  pide orden. Descartada (además está fuera del alcance de la tarjeta).
- **Sembrar Guids literales fijos** (`Guid.Parse("…0003")`). Funciona, pero dos corridas sobre la misma base, u otra prueba de la clase
  que los reuse, chocarían en la clave primaria. `Guid.CreateVersion7(DateTimeOffset)` da el mismo determinismo de orden sin ese
  riesgo.

## 3. Código a imitar

`tests/Modules/Storage/Modules.Storage.IntegrationTests/FileResourceRepositoryTests.cs` (la aserción de `ListByIds…`, líneas 35-37): ordena el
esperado y el leído con `OrderBy(id => id.Value)` antes del `Assert.Equal`.

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; «No inventar» (la API se nombra como existe: `new EmployeeId(Guid)`,
  `Guid.CreateVersion7(DateTimeOffset)`); «La autoridad es el código» (por eso este spec corrige la causa del pendiente);
  conventional commits con la línea `Session:`.
- `CLAUDE.md` § Verificación: el implementador corre sólo la integración filtrada, nunca el gate.
- `.claude/rules/pruebas-y-entorno-local.md`: si el host de pruebas no arranca con `Seed:OwnerEmail is required…`, se corre con
  `Seed__Enabled=false`; el motor de contenedores en el Mac es Docker Desktop.
- `~/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.37.0/docs/atajos.md` § Pruebas: la aserción sigue entrando por la interfaz
  pública del repositorio y no se vuelve tautológica (el esperado sale de los ids sembrados, no del resultado).

## 5. Archivos

- `tests/Modules/Hr/Modules.Hr.IntegrationTests/HrPersistenceTests.cs` — único archivo:
  - ayudante `Hire`: parámetro opcional `EmployeeId? id = null`, que pasa a `Employee.Hire` como `id ?? EmployeeId.New()`;
  - prueba `ListByIdsReturnsOnlyTheRequestedEmployeesOfTheTenant`: siembra `first` y `third` con ids de orden de `Guid` invertido y
    compara el resultado ordenando los dos lados, con un comentario de una línea del porqué (dentro del mismo milisegundo el orden de
    `Guid` de un v7 es aleatorio, y el repositorio no promete orden).

## 6. Pasos

1. **RED — orden de `Guid` invertido a propósito.** En `HrPersistenceTests.cs`, agrega a `Hire` el parámetro `EmployeeId? id = null`
   (`id ?? EmployeeId.New()`). En `ListByIdsReturnsOnlyTheRequestedEmployeesOfTheTenant` crea `third` con
   `id: new EmployeeId(Guid.CreateVersion7(Now))` y `first` con `id: new EmployeeId(Guid.CreateVersion7(Now.AddMilliseconds(1)))`,
   **sin tocar todavía la aserción**. La prueba afirma, como hoy, que salen `[first.Id, third.Id]` tras ordenar por `Guid`; con los ids
   invertidos debe fallar siempre, con el `Assert.Equal` mostrando `[third, first]`. Córrela en primer plano y guarda la salida literal
   del fallo:
   `dotnet test tests/Modules/Hr/Modules.Hr.IntegrationTests --filter "FullyQualifiedName~ListByIdsReturnsOnlyTheRequestedEmployeesOfTheTenant"`.
   Si falla por otra cosa (arranque del host, compilación), no es el RED: arréglalo antes de seguir.
2. **GREEN — orden explícito sobre los dos lados (CA-1, CA-2).** Cambia la aserción de la línea 209 a
   `Assert.Equal(new[] { first.Id, third.Id }.OrderBy(id => id.Value), found.Select(employee => employee.Id).OrderBy(id => id.Value));`
   y agrega el comentario de una línea del porqué. Las aserciones de pago de `first` quedan igual. Corre el mismo filtro en primer plano
   y guarda la salida literal en verde.
3. **Estabilidad (CA-1).** Corre 5 veces seguidas, en primer plano, el filtro de la clase:
   `dotnet test tests/Modules/Hr/Modules.Hr.IntegrationTests --filter "FullyQualifiedName~HrPersistenceTests"`; las 5 en verde. Anota
   el resumen de cada corrida (pasadas/fallidas). Comprueba que el diff toca sólo `HrPersistenceTests.cs` y `git diff --cached` sin
   mojibake. Un commit `test(hr): …` con RED y GREEN descritos en el cuerpo y la línea `Session:`.

## 7. Atajos prohibidos

- `[Fact(Skip = …)]`, borrar la prueba o moverla a otro proyecto para que no corra.
- Reintentos, `Retry`, `Thread.Sleep`/`Task.Delay` entre los `Hire` para forzar milisegundos distintos, o subir tiempos: esconde la
  causa y sigue dependiendo del reloj.
- Quitar la aserción de orden sin cubrir el contenido: dejar sólo `Assert.Contains`, un `Count` o un conjunto que no detecte duplicados
  ni elementos de más.
- Calcular el esperado desde el resultado (`found.Select(...)` en los dos lados): sería tautológica.
- Cambiar producción para ordenar (`EmployeeRepository.ListByIdsAsync`, `EmployeeId`) o tocar `tests/ArchitectureTests/`.
- Ids literales compartidos con otras pruebas de la clase (choque de clave primaria según el orden de ejecución).

## 8. Lo que queda al criterio del implementador

- El texto exacto del comentario de una línea y si los dos ids se declaran en variables locales antes de los `Hire`.
- Si `Hire` recibe `EmployeeId? id` como último parámetro con nombre o en otra posición, siempre que sea opcional y las llamadas
  existentes no cambien.
- **Fuera de alcance, ya revisado:** en `tests/Modules/Hr` no hay otra prueba con el mismo defecto. `HrDocumentReferencesTests.cs:83`,
  `HrDocumentReleaseApiTests.cs:168` y `HrReleasedFilesTests.cs:89-90` ya ordenan los dos lados; la prueba vecina
  `ListForPayrollReturnsOnlyTheCompanyContractsThatCoverTheRange` compara en orden, pero `ListForPayrollAsync` ordena por apellido,
  nombre e id y los apellidos sembrados difieren, así que es determinista. Fuera de Hr, las comparaciones por `Guid` encontradas
  (`OperatorsBoardNoticeTests`, `WmsTaskNoticePlannerTests` de Wms) usan Guids constantes y no tienen esta trampa; no entran.
