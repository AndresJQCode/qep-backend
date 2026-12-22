# Restos de la reparación de «Lista base»: eliminación pedida a mitad, nombre del puerto y activación fallida

- **Tarjeta:** 622 `[backend]` (<https://trello.com/c/9WfIJSdo>). Viene de <https://trello.com/c/Mc7gSXTi> (596, merge `a463956fb`).
- **Rama:** `chore/base-price-list-repair-leftovers-622`, desde `develop` `e5770a540`.
- **Contrato HTTP:** no cambia. **Migración:** ninguna. **Variables de entorno:** ninguna.

## 1. Qué y por qué

Copia literal de la tarjeta:

> Deuda. Viene de https://trello.com/c/Mc7gSXTi (la reparación de «Lista base», 596, ya en develop; ver docs/superpowers/specs/ del 596 y la fila en docs/estado.md).
> Pendientes:
> 1. El reparador lee la lista de tenants una sola vez y `SeedBaseListOnceAsync` no vuelve a comprobar la eliminación abierta: si se pide eliminar un tenant justo después de leerlo y antes de provisionarlo, pueden quedar huérfanas una fila en `catalog.price_lists`, una en `catalog.base_price_list_seeds` y una auditoría (residuos genéricos, sin PII). — src/Bootstrapper/WholesaleBasePriceListStartupSeeding.cs (~28-41). Cerrarla exige decidir dónde consultar `ITenantDeletionState`.
> 2. Posible nombre misterioso: `IRoleSeedTenantSource` (Authorization) ahora también alimenta la siembra de listas de precios; el nombre habla sólo de roles. — WholesaleBasePriceListStartupSeeding.cs y el puerto. Renombrar el puerto toca otro módulo.
> 3. Un tenant con marca que borró todas sus listas, apagó y volvió a prender `wholesale` y falló la creación por un error transitorio no se repara solo (el arranque filtra por marca). Hoy se crea a mano y está escrito en .claude/rules/mayorista-compras.md; decidir si el fallo de activación debe dejar algo que el reparador vea.
>
> Criterios de aceptación:
> A. Con una eliminación pedida entre la lectura de tenants y la provisión, el reparador no escribe nada del tenant, con prueba.
> B. El puerto de la fuente de tenants por módulo tiene un nombre que no habla sólo de roles, sin cambiar su comportamiento.
> C. El caso del tercer pendiente queda resuelto con prueba o escrito como riesgo aceptado.
>
> Decisiones pendientes del owner: ninguna. Evidencia: ninguna (sin UI ni endpoint nuevo).
> Términos: ninguno.

Criterios de aceptación:

- **(A)** Con una eliminación pedida entre la lectura de tenants y la provisión, el reparador no escribe nada del tenant, con prueba.
- **(B)** El puerto de la fuente de tenants por módulo tiene un nombre que no habla sólo de roles, sin cambiar su comportamiento.
- **(C)** El caso del tercer pendiente queda resuelto con prueba o escrito como riesgo aceptado. Este spec lo deja como **riesgo
  aceptado** (§ 2, pieza 3).

Prototipo: ninguno

Necesidad: ninguna

Evidencia: ninguna

## 2. Diseño

### Lo que hay hoy (verificado en el código)

- `SeedBasePriceListsAsync` lee los tenants una vez con `ListTenantIdsWithModuleAsync(Wholesale)`, que ya excluye las eliminaciones
  abiertas en ese instante, y luego los provisiona en serie. El hueco crece con la cantidad de tenants por reparar.
- `ITenantDeletionState` (Tenancy.Application, sin caché) responde `true` con la eliminación en `Running`, `Failed` o `Completed`.
- El candado de arranque no protege: otro pod, ya arriba, puede recibir la solicitud y correr el purgador.
- El otro camino que crea la lista, prender el módulo, ya lo cubre `TenantDeletionGuard` en `ChangeTenantModules` y
  `CopyTenantModules`. `TenantModuleGrantService` (invitación de mayorista) no tiene guarda, pero sólo prende `catalog`, `suppliers` y
  `purchases`, así que no crea listas. No se tocan.

### Pieza 1. La guarda en el reparador (A) — Bootstrapper

`WholesaleBasePriceListStartupSeeding` pregunta `ITenantDeletionState.IsDeletionRequestedAsync(tenantId, …)` por cada tenant:

- **Dónde:** dentro del `try` y del scope de ese tenant, justo antes de `SeedBaseListOnceAsync` y, por tanto, antes de abrir la
  transacción. Es el orden de `AiSessionSweeper.SweepIdleAsync`.
- **Con `true`:** pasa al siguiente. No crea lista, marca ni auditoría, no cuenta como creada y no registra error.
- **Si la pregunta falla:** la trata el `catch` que ya existe (`Error` con el id; sigue con los demás). Ante la duda no escribe.
- El filtro de `ListTenantIdsWithModuleAsync` se queda: evita recorrer a los que ya se estaban eliminando.

**Queda abierta la carrera de milisegundos** entre la pregunta y la escritura: es R1 del spec
`2026-12-09-tenant-deletion-messaging-design.md`, ya aceptado para todas las guardas del repo. El hueco deja de ser lo que tarda
todo el recorrido y pasa a ser lo que tarda una provisión.

### Pieza 2. El nombre del puerto (B) — Authorization.Application y Bootstrapper

| Hoy | Nuevo |
| --- | --- |
| `IRoleSeedTenantSource` (Authorization.Application, dentro de `TenantRoleSeeder.cs`) | `IStartupSeedTenantSource`, mismo proyecto y namespace, en archivo propio |
| `TenancyRoleSeedTenantSource` (Bootstrapper) | `TenancyStartupSeedTenantSource` |

Dice para qué sirve: los tenants que una siembra del arranque tiene que revisar, sean roles o listas. Los dos métodos, sus firmas, las
consultas y el registro `Scoped` no cambian. Los comentarios XML que hoy hablan sólo de roles pasan a nombrar las dos siembras.

El renombre es completo, sin alias ni interfaz vieja. Usos en `src/` y `tests/` (búsqueda del 2026-12-22):

- **Authorization:** la declaración y el constructor de `TenantRoleSeeder`; el doble de `TenantRoleSeederTests`.
- **Bootstrapper:** la implementación, `AuthorizationRegistration`, `WholesaleBasePriceListStartupSeeding`; el doble y el registro de
  `WholesaleBasePriceListStartupSeedingTests`.
- **Tenancy:** sólo `TenantDeletionPersistenceTests`, cuya prueba pasa de `TheRoleSeedSourceSkipsATenantBeingDeleted` a
  `TheStartupSeedSourceSkipsATenantBeingDeleted`.

Catalog, Wholesale y las pruebas de arquitectura no lo nombran. Los specs y planes viejos no se editan: son historia.

### Pieza 3. La activación fallida de un tenant con marca (C) — sólo `.claude/rules/mayorista-compras.md`

**Decisión: riesgo aceptado.** El diseño que lo resuelve bien cambia qué significa la marca en dos módulos, para un caso que exige
cuatro hechos seguidos (borrar todas las listas, apagar, volver a prender y que justo ahí falle la base).

- **Qué pasa:** el módulo queda prendido, el tenant sin listas y ningún arranque lo repara. No se pierden datos; no hay lista que
  elegir al dar de alta un distribuidor.
- **Cómo se ve:** el `Error` de `WholesaleBasePriceListActivation`, con el id del tenant y la instrucción de crearla a mano.
- **Cómo se sale:** crear una lista a mano, o apagar y volver a prender `wholesale`, que reintenta `EnsureBaseListAsync`.
- **Cuándo se revisa:** si ese `Error` aparece en producción para un tenant con marca.

### Alternativas descartadas

- **(A) Camino corto: dejar la carrera escrita como riesgo.** No cumple el criterio, y la guarda ya es la regla del repo.
- **(A) Preguntar dentro de `BasePriceListProvisioning` (Catalog), con el candado tomado.** Ese candado no lo toma la eliminación, así
  que no cierra R1; y agrega la pregunta al camino de activación, que ya tiene su guarda.
- **(A) Volver a pedir la lista de tenants antes de cada uno.** Una consulta de toda la base por tenant para lo que el puerto de la
  guarda responde con una fila.
- **(A) Un segundo pase de purga.** Descartado en el spec 2026-12-09: achica el hueco, no lo cierra.
- **(B) Camino corto: dejar el nombre y aclararlo en un comentario.** No cumple el criterio.
- **(B) Un puerto nuevo para listas, con la misma consulta.** Duplica la consulta y su filtro de eliminaciones.
- **(B) Mover el puerto a Tenancy.Application.** Cambia de módulo un contrato; la tarjeta pide un nombre. Bootstrapper ya ve
  Authorization.Application.
- **(C) Que el fallo del gancho borre la marca o escriba un «pendiente».** Es otra escritura en la misma base que acaba de fallar: no
  garantiza nada y esconde el síntoma.
- **(C) Escribir el «pendiente» en la transacción que prende el módulo.** Tenancy tendría que saber de listas de precios, o hacer falta
  un evento de outbox con su consumidor: una pieza nueva para este caso.
- **(C) Comparar `tenant_modules.status_changed_at` con `seeded_at`.** Sin migración, y es la más viable si el caso aparece. Obliga a
  refrescar la marca en cada activación, a que el puerto devuelva fechas y a comparar relojes entre módulos. Si una activación falla
  con listas existentes, la marca queda vieja y el arranque revive una vez la lista que el tenant borre después: rompe lo que la marca
  protege.
- **(C) Reparar siempre que no haya listas, sin mirar la marca.** Revive en cada despliegue la lista borrada a propósito.

## 3. Código a imitar

| Pieza | Archivo que ya hace lo mismo |
| --- | --- |
| Guarda por tenant, antes de la transacción | `src/Modules/Ai/Modules.Ai.Application/AiSessionSweeper.cs` (`SweepIdleAsync`, `SweepDisabledModuleAsync`) |
| La guarda en Bootstrapper | `src/Bootstrapper/ShopifyConnectionDirectory.cs` |
| Puerto en archivo propio | `src/Modules/Tenancy/Modules.Tenancy.Application/ITenantDeletionState.cs` |
| Doble unitario de la guarda | `FakeTenantDeletionState`, en `tests/Bootstrapper/Bootstrapper.UnitTests/ShopifyAdaptersTestDoubles.cs` (se reutiliza) |
| Unitarias del reparador | `tests/Bootstrapper/Bootstrapper.UnitTests/WholesaleBasePriceListStartupSeedingTests.cs` |
| Integración: eliminación por el agregado, sin su worker | `tests/Shared/TenantDeletionTestSupport.cs`, usado en `TenantDeletionPersistenceTests.cs` |
| Integración: envolver un puerto real para meter algo a mitad | `Decorate`, en `tests/Modules/Buyers/Modules.Buyers.IntegrationTests/BuyerConcurrencyRaceTests.cs` |
| Integración: tenant con `wholesale` sin gancho | `BasePriceListStartupRepairTests` y `RoleTemplateTestSupport.InsertTenantAsync` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con evidencia literal de RED y GREEN; commits con la línea `Session:`.
- `CLAUDE.md` § Convenciones del backend: capas y puertos; Bootstrapper compone los módulos.
- `CLAUDE.md` § Verificación: el implementador no corre el gate; integración filtrada por nombre.
- `.claude/rules/tenancy-y-servicios.md`, «La guarda de eliminación»: se pregunta antes de escribir, sin caché, y se prueba con la
  eliminación pedida por el agregado `TenantDeletion`.
- `.claude/rules/mayorista-compras.md`, «El arranque repara a todo tenant con `wholesale` activo y sin marca»: se actualiza en esta rama.
  La marca y el filtro del reparador no se quitan.
- `.claude/rules/pruebas-y-entorno-local.md`: la regla se prueba con unitarias; el host con Postgres, sólo para lo que toca la base.
  La prueba que deriva el host usa uno propio, con el motivo en una línea.
- `.claude/rules/sql-entre-modulos.md`: no suma entradas; la eliminación se lee por su puerto.
- `docs/glosario.md`: **Espacio de trabajo** y **Eliminación de empresa** en los textos; `Tenant` y `TenantDeletion` en el código.

## 5. Archivos

**Crear**

- `src/Modules/Authorization/Modules.Authorization.Application/IStartupSeedTenantSource.cs` — el puerto con su nombre nuevo.

**Renombrar (con `git mv`)**

- `src/Bootstrapper/TenancyRoleSeedTenantSource.cs` → `src/Bootstrapper/TenancyStartupSeedTenantSource.cs` — la implementación; sólo
  cambian el nombre de la clase, el de la interfaz y su comentario.

**Modificar**

- `src/Modules/Authorization/Modules.Authorization.Application/TenantRoleSeeder.cs` — sale la declaración del puerto; el constructor usa
  el nombre nuevo.
- `src/Bootstrapper/Registration/AuthorizationRegistration.cs` — el registro con los nombres nuevos.
- `src/Bootstrapper/WholesaleBasePriceListStartupSeeding.cs` — el nombre nuevo, la guarda y su comentario.
- `tests/Modules/Authorization/Modules.Authorization.UnitTests/TenantRoleSeederTests.cs` — su doble implementa el nombre nuevo.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantDeletionPersistenceTests.cs` — la prueba del puerto, renombrada; lo que
  afirma no cambia.
- `tests/Bootstrapper/Bootstrapper.UnitTests/WholesaleBasePriceListStartupSeedingTests.cs` — nombre nuevo, registro de la guarda y las
  dos pruebas del paso 2.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/BasePriceListStartupRepairTests.cs` — la prueba del paso 3.
- `.claude/rules/mayorista-compras.md` — la guarda del reparador y el riesgo aceptado.

`docs/estado.md` y su registro no se tocan en la rama: se actualizan en `develop` al mergear (sale «restos en `9WfIJSdo`»).

## 6. Pasos

Un commit por paso; el 2 y el 3 pueden ir en uno solo.

### Bloque 1: código

1. **El nombre del puerto (B).**
   - Prueba primero: `TenantDeletionPersistenceTests.TheStartupSeedSourceSkipsATenantBeingDeleted` pide `IStartupSeedTenantSource` y
     afirma lo mismo que hoy: de tres tenants con el módulo `developer`, uno con la eliminación `Running` y otro `Failed`, los dos
     métodos devuelven sólo el tercero. RED: no compila, el tipo no existe.
   - Cambio: el renombre de § 2, pieza 2. GREEN: esa prueba, `TenantRoleSeederTests` y `WholesaleBasePriceListStartupSeedingTests`, sin
     cambiar ninguna afirmación. `grep -rn "RoleSeedTenantSource" src tests .claude` no devuelve nada.

2. **La guarda, unitaria (A).**
   - Pruebas primero, en `WholesaleBasePriceListStartupSeedingTests`:
     - `ATenantWhoseDeletionWasRequestedAfterTheListingIsSkipped`: la fuente devuelve `First` y `Second`, y la guarda dice que `First`
       tiene la eliminación pedida. Sólo se provisiona `Second` y no hay ninguna entrada `Error`. RED: se provisionan los dos.
     - `AFailingDeletionCheckIsLoggedAndTheTenantIsNotProvisioned`: la guarda lanza para `First`. Hay un `Error` con su id y esa
       excepción, `First` no se provisiona y `Second` sí. RED: hoy no se pregunta.
   - Cambio: la guarda de § 2, pieza 1. `Run` registra por defecto una guarda sin eliminaciones, para que las tres pruebas que ya
     estaban sigan iguales.

3. **La guarda contra la base (A).**
   - Prueba: `BasePriceListStartupRepairTests.ATenantWhoseDeletionIsRequestedDuringTheRepairIsLeftUntouched`.
     - Host propio con `TenantModulesApiTests.QepApiFactory`, sin el worker de eliminación (`RemoveTenantDeletionWorker`) y con
       `IStartupSeedTenantSource` envuelto: llama a la fuente real y, después de leer, corre una acción que la prueba arma una vez que
       el host ya arrancó.
     - Se insertan dos tenants con `catalog` y `wholesale` (`InsertTenantAsync`). La acción pide la eliminación del primero con
       `RequestTenantDeletionAsync`. Se llama `factory.Services.SeedBasePriceListsAsync(Ct)`.
     - Afirma, en la base, cero filas del primero en `catalog.price_lists` y en `catalog.base_price_list_seeds`, y ningún
       `platform.audit.recorded.v1` suyo en `platform.outbox_messages`. El segundo queda con una lista, una marca y una auditoría: es
       lo que demuestra que el recorrido sí corrió.
   - Como el cambio ya entró en el paso 2, su RED se demuestra quitando la guarda por un momento, y se registra esa salida: el primero
     aparece con una lista, una marca y una auditoría.

### Bloque 2: documentación

4. **El riesgo aceptado y la guarda en la regla (C y A).** Sin prueba nueva: es texto. El comportamiento que se acepta ya lo fija
   `BasePriceListProvisioningTests.SeedingOnceDoesNotReviveADeletedList`, que tiene que seguir en verde. En
   `.claude/rules/mayorista-compras.md`:
   - el reparador pregunta `ITenantDeletionState` por tenant justo antes de provisionar, con el nombre de la prueba del paso 3;
   - una viñeta propia, «**Riesgo aceptado (tarjeta 622)**», con qué pasa, cómo se ve, cómo se sale, el motivo y cuándo se revisa
     (§ 2, pieza 3). Reemplaza la frase entre paréntesis que hoy lo menciona de paso.

   Al final, `.\scripts\test-feature.ps1 -DryRun` para ver los avisos; el gate lo corre quien cierra la rama.

| Criterio | Pasos |
| --- | --- |
| A | 2, 3 y 4 |
| B | 1 |
| C | 4 |

## 7. Atajos prohibidos

Aplica la lista de `docs/atajos.md` del plugin `qcode-dev-ai` (0.37.0). No hay ningún atajo aprobado en la tarjeta. En concreto:

- No dejar `IRoleSeedTenantSource` como alias, interfaz heredada u `[Obsolete]`.
- No cambiar firmas, consultas ni filtros del puerto al renombrarlo.
- No leer `tenancy.tenant_deletions` con SQL ni con `TenancyDbContext` desde el reparador: se usa `ITenantDeletionState`.
- No preguntar una sola vez para todos los tenants, ni guardar la respuesta en caché.
- No quitar la marca ni el filtro del reparador para «resolver» (C).
- No dar por probado (A) sólo con la unitaria, ni pidiendo la eliminación antes de la lectura: ahí la excluye la fuente y la prueba
  pasa sin la guarda.
- No pedir la eliminación con un `INSERT`: va por el agregado.
- No aflojar ni borrar pruebas existentes. En el paso 1 sólo cambian nombres.
- No editar specs ni planes viejos para cambiarles el nombre del puerto.

## 8. Lo que queda al criterio del implementador

- La redacción de los comentarios XML y de la regla, si dicen todo lo de § 6.
- La forma de la envoltura de la fuente en la prueba de integración y dónde vive, si es privada de esa clase.
- Cómo reciben las unitarias la guarda, y el doble que lanza.
- Si el salto deja un log `Information` con el id del tenant, en inglés. No es obligatorio; `Error` no.

Decisiones abiertas: ninguna. Si el código contradice este spec, se avisa antes de desviarse.

### Para registrar

- **El gate no debería avisar «Requiere autorización del owner».** No cambia nada de `tests/ArchitectureTests/` ni hay referencias
  nuevas entre proyectos: Bootstrapper ya ve Authorization.Application y Tenancy.Application. Si avisa, algo se salió del spec.
- **Avisos que sí se esperan de `scripts/TestSelection.psm1`:** el transversal, por tocar `src/Bootstrapper/`; y «Authorization: cambió
  producción y no corre ninguna prueba de integración», porque ahí sólo cambia el nombre y su prueba está en Tenancy.
- **Para la tarjeta:** (C) se cierra como riesgo aceptado, no resuelto; si el owner prefiere resolverlo, el punto de partida es comparar
  `status_changed_at` con `seeded_at` (§ 2, alternativas).
