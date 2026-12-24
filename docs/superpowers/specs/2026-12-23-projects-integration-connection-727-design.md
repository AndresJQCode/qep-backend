# La integración falla a veces porque el pool de Npgsql reutiliza conexiones de un contenedor ya borrado (727)

Tarjeta 727 (Trello, `[backend]`, deuda): <https://trello.com/c/kytZYrNL>.

Risk: bajo. Sólo toca el apoyo de pruebas; no cambia producción, contratos ni migraciones.

## Qué y por qué

`Modules.Projects.IntegrationTests` falla a veces al arrancar el host, en la primera migración, con `NpgsqlException : Exception while writing to
stream` y `SocketException` 10053 («Se ha anulado una conexión establecida por el software en su equipo host»). La prueba no alcanza a ejecutar nada
suyo y repetida pasa, así que ensucia el gate de cualquier rama.

Criterios de aceptación, copiados de la tarjeta:

- La causa del corte (Kiri, el contenedor o el host de pruebas) queda escrita en esta tarjeta, con evidencia.
- `Modules.Projects.IntegrationTests` completo pasa en tres corridas seguidas con Kiri.
- Si el arreglo es un reintento, sólo cubre el corte de conexión al arrancar: una migración rota sigue fallando al instante.

Necesidad: https://trello.com/c/fU1UAO7s

Pedido del owner, literal: «agrupa todas las tarjetas que puedas trabajar en esta sesion y así correr un solo gate»

Evidencia: ninguna

## Diseño

### Causa (confirmada)

No es la red, ni un Postgres que no estaba listo, ni un defecto de Proyectos. Es el proceso de pruebas:

1. Npgsql guarda un pool **por cadena de conexión** y por proceso. Todas las pruebas usan la misma base, usuario y clave, así que lo único que
   distingue una cadena de otra es el puerto publicado.
2. Al terminar una prueba, su host y su contenedor se van, pero las conexiones ociosas siguen en el pool (Npgsql las suelta a los 300 s por defecto).
3. Kiri publica cada contenedor en un puerto al azar. Si en esa ventana le toca a otro contenedor un puerto ya usado, su cadena es idéntica y el host
   nuevo recibe del pool una conexión del contenedor borrado. La primera sentencia falla.

Por eso cae siempre en `InitializeTenancyDatabaseAsync` → `GetAppliedMigrationsAsync`: es el primer uso **del pool** en el arranque.
`MigratedPostgres.AnswersPostgresAsync` y `StartupLock` se conectan antes, pero con `Pooling = false`, y por eso pasan.

### Evidencia (2026-12-23, Kiri, imagen `qep-postgres-migrada`)

| Experimento | Resultado |
| --- | --- |
| Dos contenedores seguidos en el mismo puerto fijo, consulta con pool | 4 de 4 fallan con el 10053; la consulta sin pool pasa y la segunda con pool también |
| Lo mismo, con `NpgsqlConnection.ClearPool` tras arrancar el segundo | 4 de 4 pasan |
| 500 contenedores con puerto al azar, 8 a la vez | 4 puertos repetidos y 4 fallas: exactamente esos 4 y ninguna más. Salieron las dos variantes (`reading from stream` y `writing to stream`) |
| `ProjectsApiHarness.QepApiFactory` real, dos hosts en el mismo puerto | Sin `ClearPool`, falla en `GetAppliedMigrationsAsync` dentro de `InitializeTenancyDatabaseAsync`, como la tarjeta; con `ClearPool`, pasa |
| Host real sobre una migración que choca | `PostgresException` 42P07, un solo host armado |

Los 500 puertos quedaron entre 32797 y 46863, todos impares: unos 7.000 valores posibles.

**No es sólo Proyectos.** En la suite completa del 2026-12-22 (`qep-backend-worktrees/suite-completa/TestResults`, commit `11f1c008b`, 54 de 75
proyectos) las 7 rojas tienen la misma excepción en el mismo punto: Ai 1, Buyers 1, Companies 2, Geography 1, Hr 1 e Identity 1. Con esos ~7.000
puertos y la ventana de 300 s, los horarios de esos `.trx` predicen unas 6,8 repeticiones. Los proyectos con un servidor compartido (Customers,
Catalog, Automations, Integrations, Coordinadora, Invoicing) salieron verdes: no cambian de contenedor y sueltan su pool.

La traza del gate de la 658 no se guardó en disco: la coincidencia con ella es por la excepción y la pila copiadas en la tarjeta.

### Hipótesis descartadas

- **Postgres aún no estaba listo (el reinicio tras `initdb`).** La imagen migrada ya trae la base, y la comprobación por el puerto publicado pasó
  antes de cada falla. En los 500 arranques, la conexión sin pool no falló nunca.
- **Kiri corta conexiones vivas.** Ninguna falla en los 496 contenedores con puerto nuevo.
- **Carga o falta de puertos efímeros.** El caso se reproduce con un solo contenedor a la vez.
- **Contenedor caído.** La segunda consulta con pool, sobre el mismo contenedor, pasa.

### Arreglo

No hay reintento. Un apoyo nuevo, `tests/Shared/PostgresContainerStartup.cs`, arranca el contenedor y suelta el pool de su cadena antes de entregarlo:

```csharp
internal static async Task StartWithCleanPoolAsync(this PostgreSqlContainer container, CancellationToken cancellationToken)
{
    await container.StartAsync(cancellationToken);
    await using var connection = new NpgsqlConnection(container.GetConnectionString());
    NpgsqlConnection.ClearPool(connection);
}
```

Al volver `StartAsync` el puerto ya es de este contenedor, así que lo que quede en el pool con esa cadena es de uno anterior. `ClearPool` cierra las
ociosas y marca las prestadas para que no vuelvan. La cadena es la misma que las factorías le pasan al host.

Lo usa **todo contenedor de Postgres de `tests/`**, sin excepciones: `MigratedPostgres.StartAsync` (como su `start`) y la semilla con la que
construye la imagen, los contenedores por prueba, los propios de una clase y los servidores compartidos por proceso, incluidos los de
`Bootstrapper.UnitTests`. El defecto es de cualquier par de contenedores del mismo proceso con la misma cadena salvo el puerto, y un compartido
puede quedar en el puerto de uno anterior. `IntegrationTestPostgresStartupTests` (ArchitectureTests) recorre los `.cs` de `tests/` y falla si un
contenedor de Postgres se arranca sin el apoyo; el único sitio permitido es el apoyo.

`MigratedPostgres.StartAsync` recibe dos parámetros opcionales: `Func<PostgreSqlBuilder, PostgreSqlBuilder>? configure`, para que la prueba fije el
puerto repetido, y `ImageCache? cache`, la imagen de la que arranca (lo que antes eran campos estáticos). La prueba de la migración rota pasa una
propia: construye de verdad, falla y el fallo no queda guardado para las demás pruebas del proceso.

### Alternativas descartadas

- **Reintentar el arranque del host ante un `SocketException`.** Esconde la causa y obliga a distinguir una migración rota de un corte.
- **`Pooling = false` en las pruebas.** El host dejaría de correr con pool, como en producción, y cada sentencia abriría una conexión.
- **`ClearAllPools` al arrancar.** También suelta las conexiones ociosas de las pruebas que corren en paralelo.
- **Limpiar al soltar el contenedor.** `PostgreSqlContainer` se dispone con `await using` en cientos de pruebas; habría que envolverlo en todas.
- **Una cadena única por contenedor (`Application Name`).** Los llamadores usan `container.GetConnectionString()` directo; habría que cambiarlos todos.
- **Fijar los puertos.** Chocan entre procesos de prueba.

Decisión tomada: se corrige la causa soltando el pool, sin reintento; alternativa: reintentar el arranque del host ante el corte; se deshace con: revertir el commit de `PostgresContainerStartup.cs` y sus usos.
Decisión tomada: el arreglo cubre todos los arneses con contenedor por prueba, no sólo Proyectos, porque las 7 rojas del 2026-12-22 son la misma falla en otros seis módulos; alternativa: sólo `MigratedPostgres`, que deja fuera a Buyers y a las bases vacías; se deshace con: devolver `container.StartAsync` en esos arneses.
Decisión tomada: los servidores compartidos, los contenedores de clase y la semilla de la imagen también pasan por el apoyo (cambiada en la revisión), porque el puerto repetido no depende de cada cuánto se cambie de contenedor; alternativa: sólo los de una prueba; se deshace con: devolver `StartAsync` en ellos y exceptuarlos en la guarda.

## Código a imitar

- `tests/Shared/MigratedPostgres.cs`: el arranque con comprobación por el puerto publicado y el estilo de los comentarios.
- `tests/Bootstrapper/Bootstrapper.UnitTests/PostgresTestServer.cs`, `TestDatabase.DisposeAsync`: `ClearPool` con una conexión de la misma cadena.
- `tests/Modules/Loans/Modules.Loans.IntegrationTests/MigratedDatabaseTests.cs`: dónde y cómo se prueba el apoyo con un Postgres real.
- `tests/Directory.Build.props`: el enlace de un archivo de `Shared` a todo `*.IntegrationTests`, con su comentario.
- `tests/ArchitectureTests/ArchitectureTests/IntegrationTestSeedPinTests.cs`: la guarda que recorre los `.cs` de `tests/`.

## Reglas del repo que aplican

- TDD con RED y GREEN literales. La integración se filtra por nombre de prueba; el implementador no corre el gate.
- El contenedor de Postgres no se comparte entre clases: el arreglo no lo cambia.
- Toda corrida en Windows lleva `-e DOCKER_HOST=npipe://./pipe/kiri` y `$env:Seed__Enabled = "false"`.
- Los `.cs` se editan con la herramienta de edición, en UTF-8, no con `Set-Content`.
- `docs/estado.md` no se toca en la rama. Una lección de pruebas va en `.claude/rules/pruebas-y-entorno-local.md`.
- Nada de `DELETE` sin `WHERE` en las pruebas: el guardia del plugin lo bloquea, y la de la migración rota no lo necesita.

## Archivos

Nuevos:

- `tests/Shared/PostgresContainerStartup.cs`
- `tests/Modules/Loans/Modules.Loans.IntegrationTests/RecycledPortTests.cs`
- `tests/ArchitectureTests/ArchitectureTests/IntegrationTestPostgresStartupTests.cs`: la guarda.

Modificados:

- `tests/Directory.Build.props` y `tests/Bootstrapper/Bootstrapper.UnitTests/Bootstrapper.UnitTests.csproj`: enlazan el apoyo.
- `tests/Shared/MigratedPostgres.cs`: `start`, la semilla, `configure` e `ImageCache`.
- `tests/Modules/Loans/Modules.Loans.IntegrationTests/LoansApiHarness.cs`: `StartDatabaseAsync(configure)` y `MigrateAsync`.
- Bajo `tests/Bootstrapper/Bootstrapper.UnitTests/`: `PostgresTestServer.cs`, `StartupLockTests.cs` y `Valkey/QueueDoorbellInterceptorTests.cs`.
- Bajo `tests/Modules/`, el arranque del contenedor en:
  - `Automations/Modules.Automations.IntegrationTests/AutomationsApiHarness.cs`
  - `Buyers/Modules.Buyers.IntegrationTests/BuyersApiHarness.cs`
  - `Catalog/Modules.Catalog.IntegrationTests/CatalogTestDatabase.cs`
  - `Companies/Modules.Companies.IntegrationTests/CompaniesSeedTests.cs`
  - `Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraApiHarness.cs`
  - `Customers/Modules.Customers.IntegrationTests/CustomersApiHarness.cs`
  - `Geography/Modules.Geography.IntegrationTests/GeographyApiHarness.cs`
  - `Identity/Modules.Identity.IntegrationTests/PasswordAuthApiHarness.cs`
  - `Integrations/Modules.Integrations.IntegrationTests/IntegrationsApiHarness.cs`
  - `Invoicing/Modules.Invoicing.IntegrationTests/InvoicingApiHarness.cs`
  - `Messaging/Modules.Messaging.IntegrationTests/MessagingApiHarness.cs`
  - `Pipeline/Modules.Pipeline.IntegrationTests/PipelineApiHarness.cs`
  - `Purchases/Modules.Purchases.IntegrationTests/ProductSuppliersMigrationTests.cs`
  - `Purchases/Modules.Purchases.IntegrationTests/SupplierProductsMigrationTests.cs`
  - `Quotations/Modules.Quotations.IntegrationTests/QuotationsApiHarness.cs`
  - `Scheduling/Modules.Scheduling.IntegrationTests/SchedulingDatabase.cs`
  - `ServiceContracts/Modules.ServiceContracts.IntegrationTests/ServiceContractsApiHarness.cs`
  - `Shopify/Modules.Shopify.IntegrationTests/ShopifyApiHarness.cs`
  - `Siigo/Modules.Siigo.IntegrationTests/SiigoApiHarness.cs`
  - `Storage/Modules.Storage.IntegrationTests/PaymentProofStorageHarness.cs`
  - `Support/Modules.Support.IntegrationTests/SupportApiHarness.cs`
  - `Tenancy/Modules.Tenancy.IntegrationTests/ReadinessApiTests.cs`
  - `Tenancy/Modules.Tenancy.IntegrationTests/TenancyTestDatabase.cs`
  - `Wms/Modules.Wms.IntegrationTests/WmsApiHarness.cs`
- `.claude/rules/pruebas-y-entorno-local.md`: la causa, el síntoma, la regla y el nombre de la guarda.

## Pasos

1. **Un puerto repetido no rompe el arranque del host.** Prueba primero, en `RecycledPortTests`: levanta una base con
   `LoansApiHarness.StartDatabaseAsync`, arranca un host, guarda el puerto y suelta los dos; levanta otra en ese mismo puerto y arranca un host
   nuevo, que debe responder 200. RED sin soltar el pool: el 10053 en `GetAppliedMigrationsAsync`. GREEN: `PostgresContainerStartup` y su uso en
   `MigratedPostgres`.
2. **Una migración rota falla al instante, sin reintento.** La prueba entra por `MigratedPostgres.StartAsync` con una `ImageCache` propia y la
   migración del harness (`LoansApiHarness.MigrateAsync`) sobre una base que ya trae `tenancy.tenants`: sale `PostgresException` 42P07 tras **una**
   invocación y **un** host, y una segunda llamada recibe la misma causa sin volver a migrar. Nace en verde; se demuestra que protege con una
   mutación (reintento en la construcción de la imagen) que se deshace.
3. **Las bases vacías también arrancan con el pool limpio.** El caso del paso 1 con dos contenedores de `MigratedPostgres.BaseImage` en el mismo
   puerto y una consulta con pool en cada uno.
4. **Ningún contenedor de Postgres se arranca sin el apoyo.** La guarda, en rojo antes de cambiar los arranques que faltan, y en verde después; se
   corre además una prueba filtrada de cada arnés cambiado.
5. **La regla queda escrita** en `.claude/rules/pruebas-y-entorno-local.md`. No lleva prueba.
6. **Verificación de la sesión, no del implementador:** `Modules.Projects.IntegrationTests` completo, tres veces seguidas con Kiri. Tres verdes no
   demuestran por sí solas el arreglo, porque la falla es rara; lo demuestran las pruebas de los pasos 1 y 3, que fuerzan el puerto repetido.

El puerto fijo puede tomarlo otro contenedor entre los dos arranques: las pruebas de los pasos 1 y 3 repiten la preparación entera, hasta tres
veces, sólo ante el `port is already allocated` de Docker, y van en una colección sin paralelismo.

## Atajos prohibidos

- Reintentar la prueba, el host o la migración (salvo repetir la preparación ante un puerto ya ocupado, ver `Pasos`); `[Fact(Skip)]`; atrapar `NpgsqlException` o `SocketException`.
- Apagar el pool en las pruebas, o bajar `MaxParallelThreads` para que la falla sea menos frecuente.
- Subir esperas, o agregar un `Task.Delay` tras arrancar el contenedor.
- Tocar `src/` (`StartupLock`, los inicializadores o las cadenas de producción): en producción un puerto no cambia de base.
- Copiar la llamada a `ClearPool` en cada arnés en vez de usar el apoyo compartido.
- Dar por buena una prueba que no fuerce el mismo puerto: pasaría también sin el arreglo.

## Lo que queda al criterio del implementador

- Los nombres de `StartWithCleanPoolAsync` y de las pruebas, mientras digan qué pasa.
- Si `RecycledPortTests` es una clase o sus pruebas van dentro de `MigratedDatabaseTests`.
- Si los usos de los once arneses van en un commit o en dos.
- La redacción de la regla, en dos o tres líneas.
