# 739 — Proyectos y Facturación electrónica: leer un solo cobro y nombrarlo con una sola referencia

- Tarjeta: 739, `Deuda:` del backend. Viene de <https://trello.com/c/s2ITrPtA>.
- Rama: `refactor/project-charge-reference-739`, desde `develop` `f1c6c93b6`.
- Sin cambio de contrato HTTP, sin migración y sin permisos ni códigos de error nuevos.

En las rutas de este documento, `src/Modules/<M>/Modules.<M>` se abrevia así: `P` Projects e `I` Invoicing; `B` es `src/Bootstrapper`. `P.Application/X.cs` es
`src/Modules/Projects/Modules.Projects.Application/X.cs`. `T<M>` es `tests/Modules/<M>/Modules.<M>` y `TB`, `tests/Bootstrapper/Bootstrapper.UnitTests`.

## 1. Qué y por qué

Tres mejoras internas: que las operaciones de la factura electrónica lean sólo el cobro pedido, que los puertos entre Facturación electrónica y
Proyectos reciban una referencia en vez de tres `Guid` intercambiables, y que la moneda de cada cobro quede protegida por una prueba HTTP.

Prototipo: ninguno
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

Términos: la tarjeta no trae. **Cobro** es el de `docs/glosario.md` (`ProjectCharge`).

Pedido, literal:

> 739 - [backend] Deuda: factura electrónica de un cobro, lectura de un solo cobro y prueba HTTP de la moneda. Viene de https://trello.com/c/s2ITrPtA. Necesidad: https://trello.com/c/fU1UAO7s.
>
> Mejoras internas que dejó la revisión de la factura electrónica de un cobro. Hoy nada falla por ellas.
>
> Pendientes:
> - Marcar o soltar un cobro carga todos los cobros del proyecto, con sus prefacturas, para usar uno solo; pasa unas tres veces por emisión — src/Modules/Projects/Modules.Projects.Application/ProjectChargeElectronicInvoicing.cs:78. No se hizo porque pide un método nuevo en el repositorio de Proyectos, fuera del plan.
> - (tenantId, projectId, chargeId) viaja suelto y junto en todos los métodos de IInvoicingProjectCharges e IProjectChargeElectronicInvoicing. No se hizo porque cambia los dos puertos y todos sus llamadores.
> - currency de cada elemento de charges[] en GET …/billing (https://trello.com/c/zFIvmA5f) sólo tiene prueba unitaria (EveryChargeSaysItsOwnCurrency). Falta afirmarlo por HTTP en ProjectBillingApiTests.
>
> Criterios de aceptación:
> - CA-1: Emitir, marcar y soltar leen sólo el cobro pedido, y las pruebas actuales siguen en verde.
> - CA-2: Los dos puertos reciben una sola referencia del cobro en vez de tres ids sueltos.
> - CA-3: Una prueba de integración falla si charges[].currency deja de viajar o trae la moneda del plan en un cobro de otra moneda.
>
> Decisiones pendientes del owner: ninguna.

### Lo verificado en el código

Los pasos de Proyectos por los que pasa una emisión, y qué cobros lee cada uno hoy:

| Paso | Método | Lee |
| --- | --- | --- |
| Acceso | `EnsureAccessAsync` → `ReadAsync` | **todos** (`ListByProjectAsync`) |
| Foto con que se arma la factura | `IProjectChargeInvoicing.GetAsync` (vía `ProjectChargeInvoiceSource`) | uno (`FindAsync`) |
| Versión después del envío | `GetVersionAsync` → `ReadAsync` | **todos** |
| Marca | `MarkInvoicedAsync` → `ChangeAndSaveAsync` | uno (`FindAsync`) |
| ¿Quedó marcado? (respuesta) | `IsMarkedAsync` → `ReadAsync` | **todos** |

Soltar usa `EnsureAccessAsync`, `EnsureCanReleaseInvoiceAsync` e `IsMarkedAsync` (todos) y `ReleaseInvoiceAsync` (uno). Todo lo que carga la lista pasa por el
único `ReadAsync` de `ProjectChargeElectronicInvoicing`: arreglarlo ahí cumple CA-1 completo.

- **La foto ya cumple.** `ProjectChargeInvoicing.GetAsync` lee el cobro por id. De lo demás que lee, `ProjectInvoiceGateReader` recibe sólo el id de ese
  cobro, `ListLinesAsync` va por cobro, y `ProjectBillingPlanReader` lee el plan congelado, la moneda de la empresa y los hitos agregados: ninguno lee otros cobros.
- **Ningún paso de la factura electrónica necesita los demás cobros.** Sí los necesitan, y no se tocan, `ProjectChargeWriter.RemovePaymentAsync`
  (`ProjectCharges.cs:696`: decide si otro cobro ya descontó el anticipo) y `ProjectChargeComposer` (las acciones de un cobro dependen de los otros). Son las rutas
  a mano y la pestaña Cobros, no emitir, marcar ni soltar la factura electrónica.

## 2. Diseño

```
handler de I.Application ──InvoicingProjectChargeKey──► IInvoicingProjectCharges
                                                             │ (puerto de I)
                                              B/InvoicingProjectCharges  traduce la referencia una vez
                                                             │ ProjectChargeKey
                          ┌──────────────────────────────────┴───────────────┐
        B/ProjectChargeInvoiceSource ► IProjectChargeInvoicing    IProjectChargeElectronicInvoicing   (puertos de P)
                                                                             │
                                                      IProjectChargeRepository.FindUntrackedAsync
```

| Pieza | Capa y patrón | Qué hace |
| --- | --- | --- |
| `IProjectChargeRepository.FindUntrackedAsync` | puerto de `P.Application`, implementado en `P.Infrastructure` | Un cobro con sus prefacturas, sin seguimiento |
| `ProjectChargeKey` | `public sealed record` de `P.Application` | La referencia de un cobro para quien llama desde afuera del módulo |
| `InvoicingProjectChargeKey` | `public sealed record` de `I.Application` | La misma, vista desde Facturación electrónica |
| `IProjectChargeElectronicInvoicing` e `IInvoicingProjectCharges` | puertos existentes | Cada método recibe la referencia como primer parámetro |
| `IProjectChargeInvoicing.GetAsync` | puerto existente de `P.Application` | Recibe también `ProjectChargeKey` |
| `B/InvoicingProjectCharges` | adaptador existente | Traduce una referencia en la otra, en un solo ayudante privado |

**Leer un solo cobro.** `FindUntrackedAsync` es `FindAsync` con `AsNoTracking`: mismo filtro por tenant, proyecto e id, y el mismo `Include` de prefacturas.
`ReadAsync` lo usa en vez de listar y filtrar. **Sigue sin seguimiento a propósito:** se lee antes del candado y de la llamada al proveedor, y una instancia
rastreada se quedaría con los valores viejos cuando `ChangeAndSaveAsync` la busque en el mismo `DbContext`. `ChangeAndSaveAsync` sigue con `FindAsync`, que sí
rastrea porque guarda, y el reintento con `DiscardPendingChanges` no cambia. El orden de errores tampoco: permiso y módulo (403), proyecto (404), cobro (404).

**La referencia.** Los dos tipos tienen la misma forma, `(Guid TenantId, Guid ProjectId, Guid ChargeId)`, y viven cada uno en la capa Application del módulo dueño
del puerto: los módulos de negocio no se referencian (`ArchitectureTests`), así que cada uno declara lo que recibe y Bootstrapper traduce, como ya pasa con
`InvoicingChargeLine` y `ProjectInvoiceLine`. El sufijo `Key` es el de `TenantOrderKey(TenantId, OrderId)` y `TenantCustomerKey` de Geografía: llaves públicas,
sólo de ids y siempre con su tenant. **No es `ProjectChargeReference`** (`ProjectCharges.cs:31`): ese es `internal`, lleva el `Project` ya cargado y la versión que
leyó el cliente, y no puede cruzar un puerto. El comentario de `ProjectChargeKey` lo dice.

**Los handlers de Facturación** arman la referencia una vez, en `HandleAsync`, después de autorizar, y sus métodos privados la reciben en lugar del comando cuando
sólo usaban esos tres ids (`IssueProjectChargeInvoiceHandler`, `ConfirmProjectChargeInvoiceAnnulmentHandler.TryReleaseAsync`). También la reciben los colaboradores que
hoy pasan el trío: `ProjectChargeInvoiceMark.TryAsync`, `ProjectChargeInvoiceView.ToDtoAsync` y `ProjectChargeInvoiceReader.ReadAsync`. En la vista, el id del
cobro sale de la referencia y no de `row.ProjectChargeId!.Value`; es el mismo, porque la fila se leyó por ese cobro. Los comandos y consultas no cambian de forma.

Lo que **no** recibe la referencia porque no usa los tres ids: `IProjectChargeRepository` (la convención de los repositorios es `tenantId` explícito),
`LockProjectChargeAsync` y `ListByProjectChargeAsync` (tenant y cobro), y la sobrecarga `ReadAsync(tenantId, charge, ct)` del lector, que recibe la foto.

### Decisiones

Decisión tomada: un método nuevo `FindUntrackedAsync` en el repositorio; alternativa: un parámetro `track` en `FindAsync`; se deshace con: borrar el método y volver `ReadAsync` a la lista.

Decisión tomada: `FindUntrackedAsync` trae las prefacturas, como `FindAsync` y `ListByProjectAsync`; alternativa: no traerlas, porque estas cuatro lecturas no las miran; se deshace con: quitar el `Include`.

Decisión tomada: un tipo de referencia por módulo, `ProjectChargeKey` e `InvoicingProjectChargeKey`; alternativa: uno compartido en `BuildingBlocks`; se deshace con: mover el record y cambiar los `using`.

Decisión tomada: `IProjectChargeInvoicing.GetAsync` y `ProjectChargeInvoiceSource.GetAsync` también reciben la referencia, aunque la tarjeta nombra dos puertos; alternativa: dejarlos con tres ids; se deshace con: restaurar esa firma. Motivo: es el puerto vecino, con el mismo adaptador, y dejarlo así obligaría a desarmar la referencia y repetiría esta misma deuda.

Decisión tomada: la siembra `SeedChargeAsync` recibe la moneda con `"USD"` por defecto; alternativa: un segundo ayudante de siembra; se deshace con: quitar el parámetro.

### Alternativas descartadas

- **Camino corto: que `ReadAsync` use `FindAsync`.** Cambia una línea, pero rastrea el cobro antes del envío y `GetVersionAsync` devolvería la versión vieja: no se enteraría de que el cobro cambió mientras el proveedor contestaba.
- **Filtrar la lista en el repositorio con un predicado o devolver `IQueryable`.** Saca la consulta de Infrastructure; ningún repositorio del módulo lo hace.
- **Una proyección con versión, estado y número.** Copiaría `CarriesElectronicInvoice` y `EnsureElectronicInvoiceReleasable`, que son reglas del agregado.
- **Reusar o hacer público `ProjectChargeReference`.** Obligaría a Facturación a conocer `Project` y a inventar una versión esperada.
- **Un tipo compartido en `BuildingBlocks`.** Metería ahí un concepto de Proyectos; el repo lo resuelve con un tipo por puerto y un adaptador.
- **Guardar el cobro leído en el servicio para no repetir la consulta.** Devolvería datos viejos justo donde se pregunta si algo cambió.

## 3. Código a imitar

| Pieza | Archivo real |
| --- | --- |
| `FindUntrackedAsync`, puerto y consulta | `src/Modules/Quotations/Modules.Quotations.Application/IQuotationRepository.cs` y `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationRepository.cs` (mismos `Include` que `FindAsync`, sin tracking) |
| Referencia sólo de ids con el tenant | `src/Modules/Geography/Modules.Geography.Application/ICityCorrectionInsights.cs` (`TenantOrderKey`); con el tenant y otro nombre, `AgentSessionRef` en `src/Modules/Ai/Modules.Ai.Application/AgentSessionPorts.cs` |
| Traducción en el adaptador | `B/InvoicingProjectCharges.cs`, su `GetAsync` |
| Una referencia que pasa por los privados de un caso de uso | `P.Application/ProjectCharges.cs` (`ProjectChargeWriter`) |
| Prueba del repositorio contra Postgres | `TProjects.IntegrationTests/ProjectChargePersistenceTests.cs` |
| Prueba de la factura electrónica por HTTP | `TInvoicing.IntegrationTests/ProjectChargeElectronicInvoiceApiTests.cs` (`AConfirmedAnnulmentLeavesItBillable`) |
| Prueba del plan de cobro por HTTP | `TProjects.IntegrationTests/ProjectBillingApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal; «Aislamiento de tenant, doble capa»; todo método de repositorio recibe `tenantId`; edición de `.cs` sin PowerShell; línea `Session:` en cada commit; el implementador no corre el gate.
- `.claude/rules/invoicing.md`, «Factura de un cobro de proyecto»: la foto se lee una sola vez y viaja hasta el proveedor; el cobro se marca y se suelta por el puerto, después del commit y sin candado.
- `.claude/rules/projects.md`: una factura electrónica viva frena la anulación; el origen de la factura lo decide el agregado.
- `.claude/rules/pruebas-y-entorno-local.md`: un host con Postgres sólo para lo que toca la base o el HTTP, que es el caso de las tres pruebas nuevas; `DOCKER_HOST` antes de cualquier `--`.
- `.claude/rules/sql-entre-modulos.md`: no aplica; no hay SQL entre módulos ni se renombra una columna.
- `tests/ArchitectureTests/ArchitectureTests/InvoicingLayerTests.cs` y `ProjectsLayerTests.cs`: ninguna referencia nueva entre módulos.
- `docs/atajos.md` del plugin `qcode-dev-ai`, sección «Pruebas».

## 5. Archivos

Crear:

- `P.Application/ProjectChargeKey.cs`: el record y el comentario que lo separa de `ProjectChargeReference`.

Modificar en `src/`:

- `P.Application/ProjectsPorts.cs`: `FindUntrackedAsync` en `IProjectChargeRepository`.
- `P.Infrastructure/Persistence/ProjectChargeRepository.cs`: su consulta.
- `P.Application/IProjectChargeElectronicInvoicing.cs`: los seis métodos reciben `ProjectChargeKey`.
- `P.Application/ProjectChargeElectronicInvoicing.cs`: `ReadAsync` lee un solo cobro; firmas y privados con la referencia.
- `P.Application/IProjectChargeInvoicing.cs` y `ProjectChargeInvoicing.cs`: `GetAsync` recibe la referencia; el cuerpo no cambia de lógica.
- `I.Application/InvoicingPorts.cs`: `InvoicingProjectChargeKey` y los siete métodos de `IInvoicingProjectCharges`.
- `I.Application/ProjectCharges/`: `ConfirmProjectChargeInvoiceAnnulment.cs`, `GetProjectChargeInvoice.cs`, `GetProjectChargeInvoiceAvailability.cs`, `GetProjectChargeInvoicePdf.cs`, `IssueProjectChargeInvoice.cs`, `PreviewProjectChargeInvoice.cs`, `ResolveProjectChargeInvoice.cs` y `StampProjectChargeInvoice.cs` arman la referencia; `ProjectChargeInvoiceMark.cs`, `ProjectChargeInvoiceReader.cs` y `ProjectChargeInvoiceView.cs` la reciben.
- `B/InvoicingProjectCharges.cs`: traduce la referencia.
- `B/ProjectChargeInvoiceSource.cs`: `GetAsync` recibe `ProjectChargeKey`.

Modificar en `tests/`:

- `TProjects.IntegrationTests/ProjectChargePersistenceTests.cs`: la prueba de `FindUntrackedAsync`.
- `TProjects.IntegrationTests/ProjectBillingApiTests.cs`: la prueba HTTP de la moneda.
- `TProjects.IntegrationTests/ProjectsApiHarness.cs`: `SeedChargeAsync` con la moneda opcional.
- `TProjects.UnitTests/ProjectsTestDoubles.cs`: `FindUntrackedAsync` en `FakeProjectChargeRepository`; devuelve `Snapshot`, como una consulta sin seguimiento.
- `TProjects.UnitTests/ProjectChargeElectronicInvoicingTests.cs` y `ProjectChargeInvoicingTests.cs`: sólo la forma de llamar.
- `TInvoicing.IntegrationTests/ProjectChargeElectronicInvoiceApiTests.cs`: la prueba del cobro vecino ilegible.
- `TInvoicing.UnitTests/ProjectChargeInvoiceHarness.cs` (`FakeProjectCharges`) y `ProjectChargeInvoiceReaderTests.cs` (`ChargeSource`): firmas de los dobles.
- `TB/NoElectronicInvoicing.cs`, `InvoicingProjectChargesTests.cs` y `SiigoProjectChargeInputTests.cs`: firmas de los dobles y llamadas.

Modificar en documentos:

- `.claude/rules/invoicing.md`: el punto del puerto `IInvoicingProjectCharges` dice que recibe `InvoicingProjectChargeKey` y que un método nuevo no vuelve a los tres ids.
- `.claude/rules/projects.md`: un punto corto: quien usa un solo cobro sin cambiarlo lo lee con `FindUntrackedAsync`; `ListByProjectAsync` es para quien necesita los demás.

No cambian: los registros de DI (mismas interfaces y clases), `ValidationErrorKeys.snapshot.txt` (ningún validador cambia) ni `MultiReplicaInventory.cs`. Este último fija
líneas de `ProjectCharges.cs` (308 y 497), así que **`ProjectCharges.cs` no se edita**; ninguno de los archivos de arriba aparece en él. `docs/estado.md` y su registro los
actualiza en `develop` quien cierra la rama.

## 6. Pasos

Dos bloques, un solo implementador; cada paso es un commit. En las pruebas de integración, el comando de Windows es:

```powershell
dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>" -e DOCKER_HOST=npipe://./pipe/kiri
```

Proyectos: `PI` = `tests/Modules/Projects/Modules.Projects.IntegrationTests`, `PU` = `tests/Modules/Projects/Modules.Projects.UnitTests`,
`II` = `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests`, `IU` = `tests/Modules/Invoicing/Modules.Invoicing.UnitTests`, `BU` = `tests/Bootstrapper/Bootstrapper.UnitTests`.

### Bloque A — leer un solo cobro (CA-1)

**Paso 1. El método del repositorio.**

Prueba primero, en `ProjectChargePersistenceTests`: `AnUntrackedReadBringsOnlyThatChargeAndDoesNotStayInTheContext`.

- Siembra un proyecto con dos cobros de hitos distintos (`AdvanceMilestone`, número 1; `DeliveryMilestone`, número 2) y genera una prefactura en el primero.
- En un scope lee el primero con `FindUntrackedAsync`: trae ese id, su número `1` y su única prefactura.
- Con otro tenant (`OtherTenantId`), con otro proyecto y con un id que no existe devuelve `null`.
- Con ese scope abierto, otro scope cambia el cobro (`ChangeChargeAsync` con `MarkInvoicedElectronically("FV-1024", …)`, que no mira el gate de la prefactura). El primer scope lo lee con `FindAsync` y ve `FV-1024` y la versión nueva; el objeto que ya tenía sigue con la vieja. Si la primera lectura lo hubiera rastreado, EF devolvería esa instancia con los valores viejos.

RED: no compila (`CS1061`, no existe `FindUntrackedAsync`); basta la salida del build. GREEN: el puerto, la consulta y el doble.

```csharp
/// <summary>Sin seguimiento y con sus prefacturas: para leer un cobro que no se va a cambiar. <c>null</c> si no existe en ese proyecto del
/// tenant.</summary>
Task<ProjectCharge?> FindUntrackedAsync(Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken);
```

Demostración de que protege el seguimiento: quitar `AsNoTracking()` por un momento la pone en rojo. Esa mutación no se commitea.

Comando: `dotnet test PI --filter "FullyQualifiedName~AnUntrackedReadBringsOnlyThatChargeAndDoesNotStayInTheContext" -e DOCKER_HOST=npipe://./pipe/kiri`

**Paso 2. Emitir, marcar y soltar leen sólo el cobro pedido.**

Prueba primero, en `ProjectChargeElectronicInvoiceApiTests`: `AnotherUnreadableChargeOfTheProjectDoesNotStopTheInvoice`.

- `ArrangeAsync()` y un segundo cobro en el mismo proyecto, guardado por el repositorio con `ProjectCharge.Mark` (número 2, hito), al que un `UPDATE` le deja `status = 'Unknown'`. La columna no tiene `CHECK`, y EF Core lanza al leer un nombre que no está en el enum: quien cargue ese cobro falla.
- `IssueAsync()`: `Created`, número `FV-1-123`, `orderMarkFailed` en `false`, y `SourceAsync()` es `Invoiced|Electronic|FV-1-123` (emitir y marcar).
- `POST …/annulment`: `Annulled`, `orderUnmarkFailed` en `false`, y `SourceAsync()` es `Confirmed||` (soltar).
- No llama a `ChargeAsync()` ni a `GET …/billing`: esa pantalla sí lee todos los cobros, y está bien que lo haga.

RED: la emisión responde 500, porque `EnsureAccessAsync` carga la lista. GREEN: `ReadAsync` queda así, y nada más del servicio cambia en este paso:

```csharp
await EnsureProjectAsync(tenantId, projectId, cancellationToken);
return await charges.FindUntrackedAsync(tenantId, projectId, chargeId, cancellationToken) ?? throw ProjectsNotFound.Charge(chargeId);
```

Esta prueba afirma CA-1 por lo que ve quien llama, sin contar llamadas. Las de `ProjectChargeElectronicInvoicingTests` (403, 404, fecha, reintento, auditoría y pagado) siguen en verde sin cambiar.

Comandos:

- `dotnet test II --filter "FullyQualifiedName~AnotherUnreadableChargeOfTheProjectDoesNotStopTheInvoice" -e DOCKER_HOST=npipe://./pipe/kiri`
- `dotnet test PU --filter "FullyQualifiedName~ProjectChargeElectronicInvoicingTests"`

### Bloque B — una sola referencia y la moneda (CA-2 y CA-3)

Los pasos 3 y 4 son un refactor sin comportamiento nuevo: no agregan pruebas. El RED es de compilación, al cambiar primero las pruebas y los dobles a la firma nueva, y
el GREEN son las pruebas que ya existen, **sin cambiar lo que afirman**.

**Paso 3. Los puertos de Proyectos.**

RED: `ProjectChargeElectronicInvoicingTests`, `ProjectChargeInvoicingTests`, `NoElectronicInvoicing`, `InvoicingProjectChargesTests` y `SiigoProjectChargeInputTests` usan `ProjectChargeKey` (`CS0246`). GREEN:

```csharp
public sealed record ProjectChargeKey(Guid TenantId, Guid ProjectId, Guid ChargeId);

public interface IProjectChargeElectronicInvoicing
{
    Task EnsureAccessAsync(ProjectChargeKey key, CancellationToken cancellationToken);
    Task<long> GetVersionAsync(ProjectChargeKey key, CancellationToken cancellationToken);
    Task<bool> IsMarkedAsync(ProjectChargeKey key, string number, CancellationToken cancellationToken);
    Task EnsureCanReleaseInvoiceAsync(ProjectChargeKey key, string number, CancellationToken cancellationToken);
    Task MarkInvoicedAsync(ProjectChargeKey key, string number, DateTimeOffset issuedAt, CancellationToken cancellationToken);
    Task ReleaseInvoiceAsync(ProjectChargeKey key, string number, CancellationToken cancellationToken);
}

// IProjectChargeInvoicing
Task<ProjectChargeInvoicingFacts> GetAsync(ProjectChargeKey key, CancellationToken cancellationToken);
```

Los comentarios `<summary>` de hoy se conservan. `ProjectChargeInvoiceSource.GetAsync(ProjectChargeKey key, …)` la pasa tal cual y usa `key.TenantId` para Cotizaciones. En este
paso el adaptador todavía recibe los tres ids y arma `ProjectChargeKey` en su ayudante.

Comandos:

- `dotnet test PU --filter "FullyQualifiedName~ProjectChargeElectronicInvoicingTests|FullyQualifiedName~ProjectChargeInvoicingTests"`
- `dotnet test BU --filter "FullyQualifiedName~InvoicingProjectChargesTests|FullyQualifiedName~SiigoProjectChargeInputTests"`

**Paso 4. El puerto de Facturación electrónica y sus llamadores.**

RED: `FakeProjectCharges` y `ChargeSource` implementan la firma nueva (`CS0246`). GREEN: `InvoicingProjectChargeKey(Guid TenantId, Guid ProjectId, Guid ChargeId)` junto a
`InvoicingProjectCharge`, los siete métodos de `IInvoicingProjectCharges` con ella como primer parámetro, y:

```csharp
// ProjectChargeInvoiceMark
TryAsync(IInvoicingProjectCharges charges, ILogger logger, InvoicingProjectChargeKey key, Invoice row, CancellationToken cancellationToken)
// ProjectChargeInvoiceView
ToDtoAsync(InvoicingProjectChargeKey key, Invoice row, DateTimeOffset now, CancellationToken cancellationToken)
// ProjectChargeInvoiceReader
ReadAsync(InvoicingProjectChargeKey key, CancellationToken cancellationToken)
```

El adaptador traduce en un solo sitio. Los tres `Guid` son intercambiables para el compilador; si quedaran cruzados, `IssuingCreatesTheInvoiceOfThePreview` lo muestra con un 403 o un 404.

En los handlers no cambia ni el orden (autorizar, acceso al cobro, membresía) ni el token de cada llamada: la marca al emitir sigue con `CancellationToken.None`.

Comandos:

- `dotnet test IU --filter "FullyQualifiedName~ProjectChargeInvoice"` (incluye `IssueProjectChargeInvoiceHandlerTests`)
- `dotnet test II --filter "FullyQualifiedName~IssuingCreatesTheInvoiceOfThePreview|FullyQualifiedName~AConfirmedAnnulmentLeavesItBillable" -e DOCKER_HOST=npipe://./pipe/kiri`
- `dotnet test tests/ArchitectureTests/ArchitectureTests --filter "FullyQualifiedName~InvoicingLayerTests|FullyQualifiedName~ProjectsLayerTests"`

**Paso 5. La moneda de cada cobro, por HTTP.**

Prueba, en `ProjectBillingApiTests`: `EveryChargeOfThePlanSaysItsOwnCurrency`.

- Un proyecto en blanco (`InsertBlankProjectAsync`; la moneda del plan es la de la empresa sembrada, `COP`, como afirma `ABlankProjectIsExecutedWithoutMilestones`) con dos cobros confirmados de `SeedChargeAsync`: el 1 en `USD` y el 2 en `COP`.
- `GET …/billing` con `CreateBillingClient`: la raíz dice `COP`, y `charges[]`, ordenado por `number`, es `[(1, "USD"), (2, "COP")]`. Los esperados son literales.

El comportamiento ya existe, así que la prueba nace en verde. Que falla se demuestra con dos mutaciones temporales, una a la vez; se guarda la salida roja de cada una y **no se commitean**:

- **M1, deja de viajar:** `[property: System.Text.Json.Serialization.JsonIgnore]` sobre `Currency` en `ProjectChargeDto` (`ProjectBillingDtos.cs`).
- **M2, trae la del plan:** en `ProjectBilling.cs`, `charges.Dtos` pasa a `[.. charges.Dtos.Select(dto => dto with { Currency = plan.Currency })]`. Falla en el cobro 1.

Después de cada una, `git diff --stat -- src` tiene que quedar vacío.

Comando: `dotnet test PI --filter "FullyQualifiedName~EveryChargeOfThePlanSaysItsOwnCurrency" -e DOCKER_HOST=npipe://./pipe/kiri`

**Paso 6. Reglas y cierre del bloque.**

Sin prueba: las dos reglas de §5. Después corren una vez, enteras y en fila, las clases tocadas: `ProjectChargePersistenceTests` y `ProjectBillingApiTests` en `PI`,
`ProjectChargeElectronicInvoiceApiTests` y `ProjectChargeInvoicePreviewApiTests` en `II`, y los proyectos `PU`, `IU` y `BU`.

| Criterio | Pasos | Qué lo prueba |
| --- | --- | --- |
| CA-1 | 1 y 2 | Las dos pruebas nuevas y las actuales de la factura electrónica |
| CA-2 | 3 y 4 | El compilador y las pruebas actuales, que no cambian lo que afirman |
| CA-3 | 5 | `EveryChargeOfThePlanSaysItsOwnCurrency` y sus dos mutaciones |

## 7. Atajos prohibidos

- Usar `FindAsync` en `ReadAsync` porque ya existe: rastrea el cobro antes del envío.
- Probar CA-1 contando llamadas: `ListByProjectCalls` del doble, un interceptor de SQL o el orden de las lecturas.
- Dejar las firmas viejas como sobrecargas, o `Obsolete`, para no tocar llamadores.
- Poner la referencia en los puertos y desarmarla de una vez en tres variables para volver a pasarlas sueltas a un método privado.
- Hacer que un módulo referencie al otro, o mover la referencia a `BuildingBlocks`, para ahorrar un tipo.
- Hacer público `ProjectChargeReference` o darle una versión inventada.
- Cambiar lo que afirma una prueba existente. En ellas sólo cambia cómo se llama.
- En CA-3, sembrar los dos cobros en la moneda del plan, comparar contra `body.currency` en vez de un literal, o afirmar sólo que la propiedad existe.
- Commitear una mutación, o decir que la prueba falla sin haberla corrido con ella.
- Aprovechar para tocar `RemovePaymentAsync`, el composer o cualquier parte de `ProjectCharges.cs`.
- Dejar algo de esto para otra tarjeta de deuda.

Ningún atajo está aprobado en la tarjeta.

## 8. Lo que queda al criterio del implementador

- El nombre y la forma del ayudante que traduce la referencia en `B/InvoicingProjectCharges.cs`, mientras sea uno solo.
- Dónde va `ArgumentNullException.ThrowIfNull(key)` en las clases públicas: lo que pida el analizador, como en `ProjectChargeInvoiceReader`.
- Si los privados de `ProjectChargeElectronicInvoicing` reciben la referencia entera o `EnsureProjectAsync` sigue con sus dos ids.
- Los campos de ayuda en las pruebas unitarias para no repetir `new ProjectChargeKey(…)`.
- Cómo se siembra el cobro ilegible (un ayudante privado o en línea) y sus montos.
- La redacción de los comentarios y de los dos puntos de las reglas.

Risk: bajo. No cambian contratos, datos ni reglas; toca el camino que emite documentos legales, y lo cubren las pruebas de emisión y anulación contra Postgres.
