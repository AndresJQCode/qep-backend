# 757 — Facturación electrónica: decir de qué cobro es una factura abierta

- Tarjeta: <https://trello.com/c/aykIFAgC>. Viene de <https://trello.com/c/8ItPojCQ> (frontend).
- Rama: `feature/open-invoice-project-charge-757`, desde `develop` 39772fb89. Sin migración.

Abreviaturas: `I` es `src/Modules/Invoicing/Modules.Invoicing`, `P` es `src/Modules/Projects/Modules.Projects`, `B` es `src/Bootstrapper`,
`TI` es `tests/Modules/Invoicing/Modules.Invoicing` y `TP`, `tests/Modules/Projects/Modules.Projects`. `I.Application/X.cs` es
`src/Modules/Invoicing/Modules.Invoicing.Application/X.cs`.

## 1. Qué y por qué

Cambiar el Proveedor de facturación de una empresa con facturas abiertas responde 409 con la lista. La entrada de un **Cobro** llega sin nada
que diga de qué cobro es, y la pantalla no puede llevar a resolverla.

Prototipo: ninguno
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

Criterios de aceptación (derivados del contrato; el número es para citarlos):

- (CA-1) En el 409 `invoicing.assignment.open_invoices`, la entrada de un cobro lleva `projectId`, `projectChargeId` y `projectName`, con `orderId` y `orderNumber` en `null`.
- (CA-2) La entrada de un pedido lleva los tres campos nuevos en `null`, y su `orderId`, `orderNumber` y `status` no cambian.
- (CA-3) Las dos rutas que asignan (`PUT /invoicing/companies/{companyId}/provider` y `PUT /siigo/connections/{connectionId}/company`) responden lo mismo.
- (CA-4) A quien no tiene permisos de Proyectos, o con el módulo `projects` apagado, le llega el mismo 409 con los mismos datos; nunca un 403 ni un 404.
- (CA-5) Un cobro que no se encuentra en la empresa (también si es de otro tenant) no revela nada: `projectId` y `projectName` en `null`, y sigue siendo 409.
- (CA-6) Sigue habiendo una entrada por origen, en el mismo orden, y no cambia ninguna ruta, permiso ni código de error.

Pedido, literal:

> **Qué y por qué.** En el 409 `invoicing.assignment.open_invoices`, la factura abierta de un cobro de proyecto llega con `orderId` y `orderNumber` en `null` y nada que diga de qué cobro es: la pantalla no puede llevar a resolverla. Criterio de la 678: «Las facturas de proyectos no rompen la lista de facturas electrónicas y abren su cobro». Viene de https://trello.com/c/8ItPojCQ. Necesidad: https://trello.com/c/fU1UAO7s.
> Contrato (propuesto; el record actual está en `InvoicingPorts.cs:15`, se arma en `InvoicingAssignments.cs`):
> - Rutas: ninguna nueva ni cambia de permiso. Cambia el cuerpo de cada entrada de facturas abiertas (409 `invoicing.assignment.open_invoices` y la lista de facturas abiertas que use el mismo `InvoicingOpenInvoice`).
> - Campos nuevos en cada entrada: `projectId` (uuid | null), `projectChargeId` (uuid | null) y `projectName` (texto | null). Los tres en `null` en la factura de un pedido. En la de un cobro, `projectId` y `projectChargeId` van con valor; `projectName` en `null` si no se puede leer.
> - Errores: sin cambios.
> - Lo que no cambia: `orderId`, `orderNumber`, `status` y el agrupado por origen.
>
> Requisitos: la pantalla enlaza `/projects/{projectId}/charges/{projectChargeId}/electronic-invoice`. Con los campos ausentes (backend viejo) muestra la entrada sin enlace.
> Decisiones pendientes del owner: ninguna.

Atajos aprobados por el owner: ninguno.

## 2. Diseño

### 2.1 Lo verificado en el código

- `InvoicingOpenInvoice` se construye en un solo lugar de producción, `AssignmentWriter.EnsureNoOpenInvoicesAsync`, y sólo viaja en `InvoicingOpenInvoicesException`. **No hay otra lista** que lo use, aunque dos comentarios la nombren.
- La ruta vieja de Siigo llega al mismo punto (`AssignSiigoCompanyHandler` → `SiigoCompanyAssignments` → `InvoicingAssignments.MoveConnectionAsync` → `AssignmentWriter`), y nadie traduce ese 409: `SiigoCompanyAssignments` sólo atrapa `InvoicingDomainException`. Hereda los campos sin tocarla.
- `ApiExceptionHandler` copia `ProblemExtensions` al cuerpo, y los nulos viajan como `null` (lo afirma `ChangingTheProviderWithAnOpenProjectChargeInvoiceIs409`).
- `Invoice` guarda `ProjectChargeId` y no el proyecto. `IInvoicingProjectCharges` no sirve: su clave exige el `ProjectId`, y todo lo suyo exige `projects.billing.manage` y el módulo (403), y da 404 sin el cobro.
- **Los pedidos se nombran sin pedir permiso de pedidos:** `ExternalOrderInvoicingService.ListLabelsAsync` no autoriza, filtra por `tenantId`, y un id que no es del tenant no aparece. El número sale en este mismo 409, y en las tandas salen el número y el nombre del cliente a quien sólo tiene `invoicing.invoice.issue`.
- Un cobro con factura no se borra: sólo se borra un borrador (`EnsureDraft`), y `project_charges.project_id` tiene llave foránea. Por eso, un cobro del tenant siempre tiene proyecto y nombre.
- Ninguna prueba compara el JSON entero de `openInvoices`; las unitarias comparan el record (§5).
- El frontend (`qep-frontend`, `develop`, `openInvoicesOf`) hoy descarta las entradas sin `orderId`: los campos nuevos no lo rompen.

### 2.2 Piezas

| Pieza | Capa y patrón | Qué hace |
| --- | --- | --- |
| `IProjectChargeLabels` y `ProjectChargeLabel` | puerto de `P.Application`, archivo nuevo | De unos cobros, el proyecto y su nombre. No autoriza: lo dice su comentario |
| `ProjectChargeLabels` | `P.Infrastructure/Persistence`, lector sobre `ProjectsDbContext`, como `ProjectDueMilestoneFeed` | Una consulta LINQ sin seguimiento, filtrada por tenant |
| `IInvoicingProjectChargeLabels` e `InvoicingProjectChargeLabel` | puerto de `I.Application/InvoicingPorts.cs` | Lo mismo, visto desde Invoicing |
| `InvoicingProjectChargeLabels` | adaptador en `B` | Sólo traduce |
| `AssignmentWriter` | `I.Application`, servicio existente | Pide las etiquetas de los cobros junto a las de los pedidos y arma la entrada |

Projects e Invoicing siguen sin referenciarse.

```csharp
// P.Application/IProjectChargeLabels.cs
public sealed record ProjectChargeLabel(Guid ProjectId, string ProjectName);
public interface IProjectChargeLabels
{
    Task<IReadOnlyDictionary<Guid, ProjectChargeLabel>> ListAsync(
        Guid tenantId, IReadOnlyCollection<Guid> chargeIds, CancellationToken cancellationToken);
}

// I.Application/InvoicingPorts.cs
public sealed record InvoicingProjectChargeLabel(Guid ProjectId, string ProjectName);
public interface IInvoicingProjectChargeLabels
{
    Task<IReadOnlyDictionary<Guid, InvoicingProjectChargeLabel>> ListAsync(
        Guid tenantId, IReadOnlyCollection<Guid> chargeIds, CancellationToken cancellationToken);
}

public sealed record InvoicingOpenInvoice(
    Guid? OrderId, string? OrderNumber, InvoicingOpenInvoiceStatus Status,
    Guid? ProjectId = null, Guid? ProjectChargeId = null, string? ProjectName = null);
```

La clave de los diccionarios es el id del cobro. Con una lista vacía, `ProjectChargeLabels` devuelve vacío sin ir a la base, como
`OrderRepository.FindNumbersAndClientsAsync`. El `tenantId` se filtra en las dos tablas, `Charges` y `Projects`.

`AssignmentWriter` recibe `IInvoicingProjectChargeLabels projectCharges` como último parámetro. `ProjectChargeId` sale de la fila de la
factura y siempre va; `ProjectId` y `ProjectName` salen de la etiqueta, o van en `null` si no está.

### 2.3 Permisos y aislamiento

La operación ya está autorizada (`invoicing.settings.manage`, o su equivalente de Siigo en la ruta vieja) antes de llegar a `AssignmentWriter`. El
lector no lanza por permiso, módulo ni ausencia, así que el 409 no puede volverse 403 ni 404. Sólo se nombran cobros con una factura abierta en la
conexión que esa persona administra. El nombre es de la propia empresa y es lo que le dice a quién pedirle que la resuelva; no viajan montos,
cliente ni concepto. Abrir el enlace sigue exigiendo los permisos de la pantalla del cobro: verlo no da acceso.

Con `projects` apagado los datos van igual, porque la factura sigue frenando el cambio.

Si la base de datos falla al leer, la respuesta es el 500 de siempre, como con las etiquetas de los pedidos: no se atrapa.

### 2.4 Candados y despliegue

La segunda comprobación corre dentro de la transacción de Invoicing, con el candado exclusivo de la asignación. La lectura de Projects va por otro
`DbContext` y otra conexión, y es un `SELECT` sin candados de aplicación ni de fila: no espera a nadie que espere la asignación. En Projects nadie
toma `InvoicingAssignmentLock`; el orden cobro → asignación compartida de la 677 no cambia porque aquí **no** se toma el candado del cobro. Las
etiquetas se leen después de las de los pedidos, no a la vez, así que no suben las conexiones simultáneas de hoy.

Campos nuevos y nada más: los pods viejos no los mandan, y la pantalla ya contempla que falten.

### 2.5 Contrato final

`PUT /api/v1/tenants/{tenantId}/invoicing/companies/{companyId}/provider` y `PUT /api/v1/tenants/{tenantId}/siigo/connections/{connectionId}/company`, 409:

```json
{
  "status": 409,
  "code": "invoicing.assignment.open_invoices",
  "openInvoices": [
    {
      "orderId": "0193a1b2-0000-7000-8000-000000000001",
      "orderNumber": "PED-1001",
      "status": "Sending",
      "projectId": null,
      "projectChargeId": null,
      "projectName": null
    },
    {
      "orderId": null,
      "orderNumber": null,
      "status": "ToConfirm",
      "projectId": "0193a1b2-0000-7000-8000-000000000002",
      "projectChargeId": "0193a1b2-0000-7000-8000-000000000003",
      "projectName": "Portal de clientes"
    }
  ]
}
```

El resto del cuerpo del problema no cambia. Precisión sobre lo propuesto: `projectId` también va en `null` si el cobro no se encuentra en el
tenant. No pasa con datos sanos (§2.1); la pantalla enlaza sólo si vienen los dos ids.

### 2.6 Decisiones tomadas

- Decisión tomada: el nombre y el id del proyecto se muestran sin exigir permisos de Proyectos ni el módulo, como el número del pedido; alternativa: `projectName` en `null` sin `projects.read`; se deshace con: comprobar el permiso en el adaptador y devolver el nombre vacío.
- Decisión tomada: puertos propios de etiquetas en los dos módulos; alternativa: agregar el método a `IInvoicingProjectCharges` e `IProjectChargeElectronicInvoicing`, que prometen 403 y 404 en todo y que la 753 está cambiando; se deshace con: mover el método y borrar los dos puertos.
- Decisión tomada: un cobro que no se encuentra deja `projectId` en `null` y conserva `projectChargeId`; alternativa: omitir la entrada, que escondería una factura que frena el cambio; se deshace con: cambiar una línea de `AssignmentWriter`.
- Decisión tomada: un fallo de la base al leer las etiquetas no se atrapa, igual que con los pedidos; alternativa: atraparlo y responder el 409 sin nombre; se deshace con: un `catch` con registro en `AssignmentWriter`, para las dos etiquetas.
- Decisión tomada: los tres campos del record llevan `null` por defecto; alternativa: exigirlos, que obliga a escribir tres nulos en cada pedido; se deshace con: quitar los valores por defecto.

### 2.7 Alternativas descartadas

- Camino corto: SQL crudo sobre `projects.project_charges` desde `B`. Renombrar una columna compilaría y rompería el 409; hay un `DbContext` que lo lee con LINQ.
- Camino corto: devolver sólo `projectChargeId`. La ruta de la pantalla necesita el proyecto.
- Guardar `project_id` en `invoicing.invoices`. Pide migración y rellenar filas de un registro legal para un dato que Projects ya sabe, y el nombre se leería aparte igual.
- Usar `IInvoicingProjectCharges` atrapando el 403 y el 404. Usa excepciones como flujo, y sin `ProjectId` ni siquiera se puede llamar.
- Un método en `IProjectChargeRepository`. Sirve, pero obliga a un servicio de aplicación que sólo reenvía; los lectores puntuales del módulo ya son puertos que implementa Infrastructure.

## 3. Código a imitar

| Pieza | Archivo del repo que hace lo mismo |
| --- | --- |
| Etiquetas en lote sin autorizar, y su contrato escrito | `ListLabelsAsync` en `src/Modules/Quotations/Modules.Quotations.Application/IExternalOrderInvoicing.cs` y `ExternalOrderInvoicingService.cs` |
| Lector que implementa Infrastructure | `P.Infrastructure/Persistence/ProjectDueMilestoneFeed.cs`; su puerto, en `P.Application/ProjectDueMilestones.cs` |
| Consulta en lote, con la salida temprana | `FindNumbersAndClientsAsync` en `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/OrderRepository.cs` |
| Adaptador que sólo traduce | `ListLabelsAsync` en `B/InvoicingOrders.cs`, y `B/InvoicingCompanyDirectory.cs` |
| Doble de las etiquetas | `FakeInvoicingOrders` en `TI.UnitTests/InvoicingTestDoubles.cs` |
| Prueba HTTP del 409 | `ChangingTheProviderWithAnOpenProjectChargeInvoiceIs409` en `TI.IntegrationTests/ProjectChargeInvoicesApiTests.cs` |
| Cobro real sembrado | `SeedProjectChargeAsync` en `TI.IntegrationTests/InvoicingProjectSeed.cs` |
| Apagar un módulo | `WithTheModuleOffALiveInvoiceDoesNotBlock` en `TI.IntegrationTests/ProjectChargeElectronicInvoiceApiTests.cs` |
| Persistencia de cobros, con otro tenant | `AnUntrackedReadBringsOnlyThatChargeAndDoesNotStayInTheContext` en `TP.IntegrationTests/ProjectChargePersistenceTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: el contrato se piensa para la pantalla y el motivo va en el DTO; todo método de repositorio recibe `tenantId`; TDD con evidencia; `.cs` editados con la herramienta de edición.
- `.claude/rules/invoicing.md`: Invoicing no nombra a un proveedor, **tampoco en comentarios** (`InvoicingSourceNeverNamesSiigo`); una factura abierta de un cobro sí frena el cambio; la comprobación se repite con el candado; nada de `!` ni `.Value` sobre `OrderId`.
- `.claude/rules/projects.md`: su autorización de cobros no cambia; el lector nuevo es la excepción y lo dice.
- `.claude/rules/sql-entre-modulos.md`: no se agrega SQL por nombre.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada por nombre.

## 5. Archivos

**Projects**

- `P.Application/IProjectChargeLabels.cs` (nuevo): el puerto y el record.
- `P.Infrastructure/Persistence/ProjectChargeLabels.cs` (nuevo): la consulta.
- `P.Infrastructure/ProjectsInfrastructureExtensions.cs`: su registro.

**Invoicing**

- `I.Application/InvoicingPorts.cs`: los tres campos con su documentación, y el puerto nuevo al final de `IInvoicingProjectCharges`.
- `I.Application/InvoicingAssignments.cs`: `AssignmentWriter` pide las etiquetas y arma la entrada.
- `I.Domain/InvoicingOpenInvoiceStatus.cs`: su comentario deja de nombrar una lista que no existe.

**Bootstrapper**

- `B/InvoicingProjectChargeLabels.cs` (nuevo): el adaptador.
- `B/Registration/InvoicingRegistration.cs`: su registro en `AddInvoicingModuleAdapters`.

**Pruebas**

- `TI.UnitTests/InvoicingTestDoubles.cs`: `FakeInvoicingProjectChargeLabels`, junto a `FakeInvoicingOrders`.
- `TI.UnitTests/InvoicingAssignmentsTests.cs`: el constructor y las dos pruebas de facturas de cobros.
- `TI.UnitTests/AssignInvoicingProviderHandlerTests.cs`: sólo la construcción de `AssignmentWriter`.
- `TI.IntegrationTests/InvoicingApiHarness.cs`: `SeedProjectChargeInvoiceAsync` acepta el id de un cobro que ya existe.
- `TI.IntegrationTests/ProjectChargeInvoicesApiTests.cs`: las pruebas HTTP.
- `TP.IntegrationTests/ProjectChargePersistenceTests.cs`: la prueba de la consulta.

**Documentación**

- `README.md`: la forma de `openInvoices` en «Errores del `PUT`» y la frase de «Origen de una factura» que dice que los dos campos del pedido van en `null`.
- `.claude/rules/invoicing.md`: una línea en «Origen de una factura»: la entrada de un cobro se nombra por `IInvoicingProjectChargeLabels`, que no autoriza, y por qué no por `IInvoicingProjectCharges`.

**Choque con la 753** (`fix/document-total-overflow-753`, sin mergear). Archivos comunes: `InvoicingPorts.cs`, `InvoicingTestDoubles.cs`, `README.md`
y `.claude/rules/invoicing.md`, los cuatro en zonas distintas. No se tocan los que ella cambia de fondo: `InvoicingProjectCharges.cs`,
`IProjectChargeElectronicInvoicing.cs`, `ProjectsPorts.cs`, `ProjectChargeInvoiceHarness.cs`, `ProjectsTestDoubles.cs` ni `.claude/rules/projects.md`.

## 6. Pasos

### Bloque 1: los puertos y la entrada

**Paso 1. Projects dice de qué proyecto es cada cobro** (CA-5). Prueba en `ProjectChargePersistenceTests`:
`TheLabelsNameTheProjectOfEachChargeOfTheTenant`. Dos proyectos con nombres distintos (`SaveNewProjectAsync(factory, name)`) y un cobro en cada
uno; `IProjectChargeLabels.ListAsync` con los dos ids y uno inventado devuelve exactamente dos, cada uno con el id y el nombre literal de su
proyecto. Con `OtherTenantId` y los mismos ids devuelve vacío, y con una lista vacía, también.
RED: no compila (sólo el build). Cambio: `IProjectChargeLabels`, `ProjectChargeLabels` y su registro.

**Paso 2. La entrada nombra el proyecto** (CA-1, CA-2, CA-5, CA-6). Pruebas en `InvoicingAssignmentsTests`, con `FakeInvoicingProjectChargeLabels`
(`Labels`, un diccionario por id de cobro):

- `EachProjectChargeInvoiceCountsOnItsOwnNextToTheOrders`: los dos cobros llevan etiquetas de proyectos distintos; la entrada del pedido sigue con los tres campos en `null`, y la de cada cobro lleva **su** proyecto, su id y su nombre, con `Sending` y `ToConfirm`.
- `AnOpenProjectChargeInvoiceStopsTheMoveWithoutAnOrder`: sin etiqueta, la entrada lleva `ProjectChargeId` y deja `ProjectId` y `ProjectName` en `null`; no se guarda nada.

Lo que afirman cambia porque cambia el contrato. `OpenInvoicesMapPendingToSendingAndUnknownToToConfirm` y
`OpenInvoicesOnTheReleasedConnectionAre409WithTheListAndNothingIsSaved` **no** cambian lo que afirman: son la prueba de CA-2.
RED: no compila. Cambio: el record, el puerto de Invoicing, el parámetro nuevo de `AssignmentWriter` y el armado:

```csharp
Guid[] chargeIds = [.. bySource.Select(group => group.Key.ProjectChargeId).OfType<Guid>()];
var projects = await projectCharges.ListAsync(tenantId, chargeIds, cancellationToken);
```

Los commits de este bloque compilan solos. Como el adaptador es obligatorio para arrancar la API, `InvoicingProjectChargeLabels` y su registro van en el commit del paso 2.

### Bloque 2: el JSON real y la documentación

**Paso 3. Por HTTP** (CA-1 a CA-6). `SeedProjectChargeInvoiceAsync(Guid connectionId, string status, string providerKey = "siigo", Guid? projectChargeId = null)`.
Pruebas en `ProjectChargeInvoicesApiTests`, con `InvoicingWorld.CreateAsync()`, `AssignAsync(CafeCompany, MainConnection, 0)` y el cobro de
`SeedProjectChargeAsync`:

- `TheOpenInvoiceOfAProjectChargeNamesItsProject(bool projectsEnabled)`, `[Theory]` con `true` y `false`: una factura `Pending` del cobro y otra de un pedido; con `false` se pone `inactive` el módulo `projects`. `world.Client` sólo tiene `invoicing.settings.manage`. El `PUT` sin proveedor responde 409 con dos entradas, cada una con **exactamente** los seis nombres de campo escritos como literales; la del cobro trae los ids sembrados y `"Portal de clientes"`, y la del pedido, los tres en `null` (CA-1, CA-2, CA-4).
- `AProjectChargeOfAnotherTenantIsNotNamed`: después de sembrar, el proyecto y su cobro pasan a otro tenant con un `UPDATE` de la prueba. Responde 409, con `projectChargeId` con valor, `projectId` y `projectName` en `null`, y el cuerpo no contiene `Portal de clientes` (CA-5).
- `TheOldRouteNamesTheProjectToo`: `PUT …/siigo/connections/{MainConnection}/company` hacia `NorthCompany`, con `{ companyId }`, el `If-Match` de la configuración y `invoicing.settings.manage`: el mismo 409 y los mismos tres datos (CA-3).
- `ChangingTheProviderWithAnOpenProjectChargeInvoiceIs409` (existente): además, `projectChargeId` es el id sembrado y `projectId` va en `null`, porque ese cobro es inventado. Lo que ya afirmaba se conserva.

El código que las hace pasar llegó en el bloque 1. Su RED se muestra quitando en local los tres argumentos nuevos de `AssignmentWriter`, y la de otro
tenant, quitando los dos filtros de `tenant_id` de `ProjectChargeLabels`. Nada de eso se commitea.

**Paso 4. Cierre.** `ProviderSwitchConcurrencyApiTests` y `TheOldRouteRefusesWithOpenInvoices` (Siigo) corren sin cambios, igual que `ArchitectureTests`
y las unitarias de Invoicing y Bootstrapper (CA-6). README, regla y comentarios, sin prueba.

Al cerrar, la tarjeta `[frontend]` recibe el contrato de §2.5 y el aviso de que `openInvoicesOf` hoy descarta las entradas sin `orderId`.

## 7. Atajos prohibidos

- Atrapar el 403 o el 404 de Projects, o cualquier excepción, para poder responder el 409.
- Pasar por `IInvoicingProjectCharges` con un `ProjectId` inventado, o relajar los permisos de sus métodos.
- SQL crudo entre módulos, o una referencia de Invoicing a Projects.
- Filtrar por tenant sólo en una de las dos tablas, o leer un cobro sin `tenantId`.
- Preguntar cobro por cobro dentro del `Select`: es una sola consulta para toda la lista.
- Tomar el candado del cobro para leer su nombre.
- Omitir la entrada de un cobro que no se encontró.
- Quitar una de las dos comprobaciones de `ApplyAsync` para no leer las etiquetas dos veces.
- Cambiar lo que afirma una prueba que §6 no nombra.
- Una prueba que arme los nombres de los campos a partir del record.

## 8. Lo que queda al criterio del implementador

- La forma de la consulta (`Join` o subconsulta), mientras sea una sola, sin seguimiento y con los dos filtros.
- Cómo se separa el armado de la entrada dentro de `AssignmentWriter`.
- La redacción de comentarios y documentación, que dice por qué el lector no autoriza.
- De dónde lee la prueba de la ruta vieja el `If-Match`, y si comparte un ayudante con las otras.
- Cuántos commits por bloque, cada uno compilando.
