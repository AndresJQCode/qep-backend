# Deuda: una sola búsqueda del proveedor de facturación por clave

- Fecha: 2026-12-15
- Tarjeta: 524 — «[backend] Deuda: búsqueda del proveedor de facturación duplicada en las asignaciones» (viene de
  https://trello.com/c/ifitCGuX)
- Rama: `feature/invoicing-provider-lookup` (worktree `qep-backend-worktrees/invoicing-provider-lookup`)
- Estado: plan cerrado (los specs no piden aprobación, decisión del owner del 2026-12-06). Tarjeta simple: refactor sin
  comportamiento nuevo.

## 1. Qué y por qué

Criterio de aceptación (copia de la tarjeta): «Hay una sola búsqueda de proveedor por clave en Modules.Invoicing.Application.»

Prototipo: ninguno
Necesidad: https://trello.com/c/5uc6XOmg
Evidencia: ninguna (no cambia UI ni contrato)

La búsqueda canónica es `InvoiceSupport.FindProvider` (`Invoices/InvoiceSupport.cs` 41: `FirstOrDefault` con
`StringComparison.Ordinal`); sobre ella están `ProviderOf` (409 si no está registrado) y `ProviderRefOf` (nombre, o la clave si no está
registrado). Inventario verificado en el proyecto `Modules.Invoicing.Application`:

| Punto | Qué hace | ¿Cae en el criterio? |
|---|---|---|
| `InvoicingAssignments.ConnectionExistsAsync` (`InvoicingAssignments.cs` 294) | `FirstOrDefault` por clave, copia literal de `FindProvider` | **Sí** (el de la tarjeta) |
| `AssignmentWriter.ApplyAsync` / `ReflectAsync` (`InvoicingAssignments.cs` 46, 124, 141) | `ToDictionary` por clave y `TryGetValue` para hallar el proveedor de cada clave que se suelta o asigna | **Sí**: es otra búsqueda de proveedor por clave, con otro mecanismo |
| `InvoicingCompanyComposer` (`InvoicingCompanies.cs` 14, 38-43, 66) | `_providers` por clave sólo para nombrar el proveedor de una fila, con la clave si no está registrado: es `ProviderRefOf` reescrito | **Sí**: el diccionario `_providers` sólo sirve a esa búsqueda |
| `InvoicingCompanyComposer._connections` / `_missingSteps` | datos que cada proveedor devuelve, guardados por su clave | No: no buscan un proveedor, cachean lo que ya devolvió |
| `InvoicingCompanies.cs` 48 | filtra filas de asignación por la clave del proveedor que se recorre | No: busca filas, no proveedor |
| `AssignInvoicingProviderHandler.OwnerAsync`, `GetInvoicingOptionsHandler` | recorren todos los proveedores, buscan por conexión | No: no es por clave |
| `InvoiceDtoReader.ProviderRefOf`, `GetInvoiceAvailability`, `IssueInvoice`, `StampInvoice`, `PreviewInvoice`, `ConfirmInvoiceAnnulment` | ya pasan por `InvoiceSupport` | Ya cumplen |
| `Batches/InvoiceBatches.cs` 166 | ya usa `reader.ProviderRefOf` | Ya cumple; no se toca (lo toca la rama `feature/electronic-invoices-multi-provider-batches`) |

## 2. Diseño

Capa `Application` de Invoicing, sin capa ni patrón nuevo. Las tres copias pasan a `InvoiceSupport` (término del glosario: «Proveedor de
facturación», `docs/glosario.md`):

- `InvoicingAssignments.ConnectionExistsAsync`: `var provider = InvoiceSupport.FindProvider(providers, providerKey);`.
- `AssignmentWriter`: se borra `byKey` (línea 46) y el parámetro `Dictionary<string, IInvoicingProvider> byKey` de `ReflectAsync`;
  `ReflectAsync` deja de ser `static`, o recibe `IEnumerable<IInvoicingProvider>` (a criterio, §8), y busca con
  `InvoiceSupport.FindProvider(providers, key) is { } provider`. El comentario «Un proveedor que ya no está registrado no tiene nada que
  reflejar» se conserva.
- `InvoicingCompanyComposer`: `_providers` pasa a ser la colección de proveedores (no un diccionario) y `Compose` arma el proveedor con
  `InvoiceSupport.ProviderRefOf(_providers, key)`. `LoadAsync` deja de llenar `byKey`; `_connections` y `_missingSteps` siguen igual.

Desviación aceptada (se nombra en el cierre): con dos proveedores registrados con la misma clave —configuración que nadie valida hoy—
`ToDictionary` lanzaba al aplicar una asignación y el composer se quedaba con el último; ahora los tres toman el primero, como el resto
del módulo. No es un escenario soportado y no lleva prueba.

Alternativas descartadas:

- **Camino corto: cambiar sólo la línea 294.** Cumple la letra de la tarjeta pero deja `byKey` y `_providers`, que son búsquedas de
  proveedor por clave: el criterio dice «una sola». Descartado.
- **Mover `FindProvider`/`ProviderRefOf` a una clase nueva (`InvoicingProviders`)** porque `InvoiceSupport` está en `Invoices/` y la usan
  las asignaciones. Es un renombre que toca seis casos de uso y `InvoiceBatches.cs` (rama ajena) sin ganar nada: `InvoiceSupport` ya es
  `internal` del mismo assembly y su resumen dice «lo que comparten los casos de uso de facturación». Descartado.
- **Conservar el diccionario por rendimiento.** Hay uno o dos proveedores y `ReflectAsync` busca a lo sumo dos claves por cambio: un
  `FirstOrDefault` no se nota. Descartado.

## 3. Código a imitar

- `src/Modules/Invoicing/Modules.Invoicing.Application/Invoices/GetInvoiceAvailability.cs` 65 (`InvoiceSupport.FindProvider` con
  `null` = no registrado).
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoiceDtoReader.cs` 10 (`InvoiceSupport.ProviderRefOf`).
- Pruebas: `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/InvoicingAssignmentsTests.cs` (dobles y forma) y
  `InvoiceDtoProviderTests.AnUnregisteredProviderShowsItsKey` (el caso «proveedor no registrado se nombra con su clave»).

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con evidencia literal; «La autoridad es el código»; commits con `Session:` y `Co-Authored-By:`;
  editar `.cs` con la herramienta de edición, nunca con `Set-Content` (§ Gotchas generales).
- `CLAUDE.md` § Verificación: el implementador corre build y unitarias de Invoicing; no corre el gate.
- `.claude/rules/invoicing.md` § Puerto y proveedores: el proveedor sólo se ve por `IInvoicingProvider` y Invoicing no nombra a un
  proveedor concreto (`InvoicingLayerTests.InvoicingSourceNeverNamesSiigo`): las pruebas nuevas usan claves neutras (`"retirado"`), no
  `"siigo"` como proveedor no registrado. Un proveedor que ya no está registrado no rompe la lectura (se nombra con su clave).

## 5. Archivos

Modificar:

- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingAssignments.cs` (`AssignmentWriter.ApplyAsync`, `ReflectAsync`,
  `InvoicingAssignments.ConnectionExistsAsync`).
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingCompanies.cs` (`InvoicingCompanyComposer`).
- `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/InvoicingAssignmentsTests.cs` (dos pruebas nuevas).

Crear:

- `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/ListInvoicingCompaniesHandlerTests.cs` (una prueba; no hay unitarias del
  listado hoy).

No se tocan: `Invoices/InvoiceSupport.cs`, `Batches/InvoiceBatches.cs`, contratos HTTP, migraciones.

## 6. Pasos

Refactor sin comportamiento nuevo: no hay RED de fallo. Los tres casos de «proveedor no registrado» que el refactor toca no tienen
prueba hoy (verificado: ninguna prueba de `InvoicingAssignmentsTests` ni del listado usa un proveedor no registrado), así que primero se
fijan con pruebas de caracterización que pasan sobre el código actual, y después se refactoriza con todo en verde. La evidencia del paso
1 es la corrida verde **antes** de tocar `src/`; para mostrar que cada prueba protege algo, el implementador rompe a mano la rama
correspondiente (por ejemplo, `return false` en `ConnectionExistsAsync` cuando no hay proveedor), copia la salida en rojo y revierte sin
commitear la rotura.

1. **Caracterización** (commit `test(invoicing): …`), entrando por la interfaz pública:
   - `InvoicingAssignmentsTests.ACompanyHeldByAnUnregisteredProviderIsCompanyTaken`: la empresa Y tiene una fila con clave `"retirado"`
     (no registrada) y una conexión; `MoveConnectionAsync` de `siigo`/A a Y devuelve `CompanyTaken`, la fila sigue igual y el proveedor
     registrado no recibe nada (`_provider.Applied` vacío, `_log.Events` vacío).
   - `InvoicingAssignmentsTests.ReleasingAConnectionOfAnUnregisteredProviderOnlyReachesTheRegisteredOne`: la conexión A de `siigo` la
     tiene X; la empresa Y tiene una fila de `"retirado"`. Se aplica por `AssignmentWriter.ApplyAsync` un paso que suelta X y otro que
     da A a Y (o el equivalente que la prueba arme con `AssignmentStep`); no lanza, las filas quedan escritas y `_provider.Applied`
     tiene sólo lo de `siigo` (ninguna llamada nombra la conexión de `"retirado"`). Si `MoveConnectionAsync` no permite armar el caso
     (porque `"retirado"` cuenta como viva y da `CompanyTaken`), la prueba usa `AssignmentWriter` directo con `CheckOpenInvoices` en su
     valor por defecto.
   - `ListInvoicingCompaniesHandlerTests.ACompanyOfAnUnregisteredProviderShowsItsKey`: una empresa activa con fila de `"retirado"`; el
     listado devuelve su `Provider` con `Key = "retirado"` y `Name = "retirado"`, y la de un proveedor registrado con su `Name`
     (`"Siigo"`). Dobles de `InvoicingTestDoubles.cs` (`FakeCompanyDirectory`, `FakeAssignmentRepository`, `FakeProvider`,
     `FakeExecutionContext` con `invoicing.settings.manage`, `FakeModules`).
   - Corre `dotnet test tests/Modules/Invoicing/Modules.Invoicing.UnitTests --filter "FullyQualifiedName~UnregisteredProvider"` en verde
     y la rotura a mano de cada una en rojo (evidencia literal).
2. **Refactor** (commit `refactor(invoicing): one provider lookup by key`): los tres cambios de §2. Cubren el paso, además de las tres
   del paso 1: `InvoicingAssignmentsTests` completa (11 pruebas: `ACompanyWithAnotherLiveConnectionIsCompanyTaken`,
   `ACompanyWhoseConnectionWasDeletedIsReassigned`, `MovingAConnectionClearsItsPreviousCompany`, las de versión esperada),
   `AssignInvoicingProviderHandlerTests` (el `PUT` compone con el composer y aplica con el writer), `InvoiceDtoProviderTests` y
   `GetInvoiceAvailabilityHandlerTests.AnUnregisteredProviderIsConnectionUnavailable` (no cambian, confirman que `InvoiceSupport` sigue
   igual). Verificación: `dotnet build src/Modules/Invoicing/Modules.Invoicing.Application` sin errores y
   `dotnet test tests/Modules/Invoicing/Modules.Invoicing.UnitTests` en verde, más
   `dotnet test tests/ArchitectureTests --filter "FullyQualifiedName~Invoicing"`. Comprobación del criterio, con la salida en el reporte:
   `git grep -n "\.Key, providerKey\|\.Key ==\|ToDictionary(provider => provider.Key" -- src/Modules/Invoicing/Modules.Invoicing.Application`
   sólo devuelve `InvoiceSupport.cs`.

## 7. Atajos prohibidos

- Cambiar sólo la línea 294 y dejar `byKey` o `_providers` (§2).
- Copiar `FindProvider` a otro helper local, o envolverlo en un método privado nuevo en cada clase en vez de llamar a `InvoiceSupport`.
- Tocar `Batches/InvoiceBatches.cs` o renombrar/mover `InvoiceSupport` (rama ajena activa; ver §2).
- Pruebas acopladas: afirmar que se llamó a `InvoiceSupport.FindProvider`, simular `InvoiceSupport` o el composer, o leer campos privados
  del composer. Las pruebas entran por `MoveConnectionAsync`, `AssignmentWriter.ApplyAsync` y `ListInvoicingCompaniesHandler.HandleAsync`
  y afirman lo que devuelven y lo que recibe el doble del proveedor (el borde).
- Usar `"siigo"` como clave del proveedor no registrado o nombrar a Siigo en `src/Modules/Invoicing` (regla de `invoicing.md`).
- Saltarse la caracterización porque «es un refactor».

## 8. Lo que queda al criterio del implementador

- Si `ReflectAsync` deja de ser `static` (usa el campo `providers` del constructor primario) o recibe la colección por parámetro.
- La forma exacta de armar el caso de la segunda prueba (por `MoveConnectionAsync` o por `AssignmentWriter` directo), siempre que
  ejercite un paso que suelta o asigna con una clave no registrada y afirme en el doble del proveedor registrado.
- Si el campo del composer se llama `_providers` o se renombra, y si es `IEnumerable<IInvoicingProvider>` o `IReadOnlyList<…>`
  (materializar una vez evita reenumerar).
- Nombres finales de las pruebas, siempre que digan qué pasa y no cómo.
