# 909 - Restaurante 3: cocina y salón en vivo

- **Tarjeta:** https://trello.com/c/39b6Vm2e (`[backend]`, rebanada 3 de 8) · **Clase:** compleja
- **Rama:** `feature/restaurant-kitchen-909` · **Habilita:** https://trello.com/c/Vt2SXlEt
- **Parte de:** los specs 905 (`2026-12-30-restaurant-floor-design.md`), 907 (`2026-12-30-restaurant-rounds-907-design.md`) y 927
  (`2026-12-30-restaurant-debt-927-design.md`), ya en la rama

## Qué y por qué

> Cocina recibe las comandas y marca lo que está listo; el salón se entera sin recargar.

Necesidad: https://trello.com/c/JIcuaSjm
Evidencia: ninguna

**Contrato aprobado por el owner (2026-12-28),** literal de la tarjeta, bajo `/api/v1/tenants/{tenantId}`, errores de negocio en 422:

> - `GET /restaurant/kitchen` y `POST /restaurant/items/{id}/ready`, permiso `restaurant.kitchen.operate`.
> - `POST /restaurant/items/{id}/served`, permiso `restaurant.table.serve`.
> - `GET` y `PUT /restaurant/settings`, permiso `restaurant.layout.manage`: `kitchenExcludedCategoryIds`.
> - Tópicos en vivo `restaurant:floor` y `restaurant:kitchen`, en el hub de la app que ya existe (patrón: `WmsRealtimeAuthorizer`).
>   Avisan; la pantalla relee.
> - Errores: `restaurant.item.invalid_status`, `restaurant.realtime.topic_forbidden`.
> - Lo que no cambia: el hub y los tópicos de los demás módulos.

**Criterios de aceptación:**

| CA | Criterio | Pasos |
| --- | --- | --- |
| CA-1 | La cocina lista las comandas por antigüedad | 5, 7 |
| CA-2 | Un plato de una categoría excluida no llega a cocina y aun así se puede entregar y cobrar | 1, 3, 4, 5, 7 |
| CA-3 | Enviar, cancelar, marcar listo y marcar entregado avisan a los tópicos que corresponden, después de guardar | 8, 10 |
| CA-4 | Un plato cancelado no se puede marcar listo ni entregado (`restaurant.item.invalid_status`) | 1, 6, 7 |
| CA-5 | Sin permiso, suscribirse responde `restaurant.realtime.topic_forbidden`; nadie recibe avisos de otro espacio de trabajo | 9, 10 |
| CA-6 | `GET /restaurant/floor` distingue una mesa con platos listos | 1, 6, 7 |

Escenarios de la tarjeta: ninguno. Los de la necesidad que habilita son E4 (cocina avisa) y E5 (cancelar un plato enviado: «cocina la
ve cancelada»). Fuera: cobro y propina (4), división (5), varias estaciones de cocina.

De CA-2, «cobrar» se cubre dejando el plato en `Served`, que es lo que pedirá la rebanada 4; el cobro no se construye aquí.

## Diseño

**Términos de la tarjeta** (mandan sobre el glosario, que ya los tiene):

- **Comanda** (`KitchenRound`): platos de una **Cuenta de mesa** enviados juntos. _Evitar:_ orden, ronda.
- **Plato** (`CheckItem`): producto pedido en una **Cuenta de mesa**, también una bebida.
- **Salón** (`Floor`): conjunto de zonas y mesas del restaurante.

Todo va en el módulo Pos, en las carpetas `Restaurant` que ya existen. `TableCheck` sigue siendo la raíz.

### Estados del plato (`Modules.Pos.Domain/Restaurant`)

`CheckItemStatus` suma `Ready` y `Served`. Se guarda como texto de 16 y sin `CHECK`: no pide migración.

| Desde | Marcar listo | Marcar entregado | Cancelar (907, no cambia) |
| --- | --- | --- | --- |
| `Sent` | `Ready` | `Served` | `Cancelled` |
| `Ready` | sin efecto, 200 | `Served` | `Cancelled` |
| `Served` | sin efecto, 200, si pasó por listo (`ReadyAt`); si no, `invalid_status` | sin efecto, 200 | `Cancelled` |
| `Cancelled` | `invalid_status` | `invalid_status` | `already_cancelled` |

Un plato que no pasa por cocina (`SkipsKitchen`) tampoco se puede marcar listo: `invalid_status`.

```csharp
// CheckItem.cs (se agrega)
public bool SkipsKitchen { get; }          // foto de la configuración al enviar
public DateTimeOffset? ReadyAt { get; }  public MemberId? ReadyBy { get; }
public DateTimeOffset? ServedAt { get; } public MemberId? ServedBy { get; }
internal bool CanMarkReady();              // false: ya estaba; lanza restaurant.item.invalid_status si no cabe
internal bool CanMarkServed();
internal void MarkReady(MemberId member, DateTimeOffset now);
internal void MarkServed(MemberId member, DateTimeOffset now);

// CheckItemInputs.cs: CheckItemInput suma al final  bool SkipsKitchen = false

// TableCheck.cs (se agrega)
public int ReadyItemsCount { get; }                                         // lo calcula RecalculateTotals
public CheckItem FindItem(CheckItemId id);                                  // sale de CancelItem, con su mismo error
public bool MarkItemReady(CheckItemId id, MemberId member, DateTimeOffset now);   // false: ya estaba así
public bool MarkItemServed(CheckItemId id, MemberId member, DateTimeOffset now);

// KitchenRound.cs (se agrega)
public IReadOnlyList<CheckItem> KitchenItems                                // Items sin los SkipsKitchen, en su orden
```

Orden dentro de `MarkItemReady` y `MarkItemServed`: primero el estado del plato (`CanMark…`: sin efecto → `false`; no cabe →
`invalid_status`), después `EnsureOpen()` y sólo entonces el cambio y `RecalculateTotals()`. Así un plato cancelado responde
`invalid_status` aunque la cuenta ya esté liberada, y el reintento de lo ya marcado no falla. `CancelItem` conserva su orden.

`ItemsCount` y `Total` no cambian con listo ni entregado. `Release` tampoco: sigue rechazando con `ItemsCount > 0`.

### Categorías que no pasan por cocina

**Configuración.** Entidad `RestaurantSettings` (una fila por tenant), calcada de `BirthdayNoticeSetting`:

```csharp
public sealed class RestaurantSettings
{
    public Guid TenantId { get; }
    public IReadOnlyList<Guid> KitchenExcludedCategoryIds { get; }   // campo _kitchenExcludedCategoryIds
    public DateTimeOffset UpdatedAt { get; }
    public static RestaurantSettings CreateDefault(Guid tenantId);   // sin exclusiones; no guarda
    public bool Replace(IReadOnlyCollection<Guid> kitchenExcludedCategoryIds, DateTimeOffset now); // false: mismo conjunto
}
```

- Sin fila previa, leer da la lista vacía y no crea la fila (como `GetFloor`).
- Se guardan los ids elegidos, sin repetidos y sin expandir a las hijas. La fila no conoce las categorías hijas.
- La rebanada 4 le suma `suggestedTipPercentage` como una columna con valor por defecto.

**Cuándo se decide.** Al **enviar** la comanda, y queda guardado en el plato (`skips_kitchen`). Cambiar la configuración o la categoría
del producto afecta sólo a lo que se envíe después: un plato no aparece ni desaparece de cocina a mitad de servicio.

**Hijas.** Excluir una categoría excluye también a todas sus descendientes, como el filtro `categoryId` de `/restaurant/products`. Un
producto sin categoría siempre va a cocina.

**De dónde sale la categoría.** `PosProductRef` suma al final `Guid? CategoryId = null`, que `PosProductLookup.MapAsync` llena con
`pair.Product.CategoryId?.Value`. `IPosCategoryLookup` suma la expansión:

```csharp
// Las pedidas y sus descendientes; un id que no es del tenant no aparece.
Task<IReadOnlySet<Guid>> ExpandAsync(Guid tenantId, IReadOnlyCollection<Guid> categoryIds, CancellationToken cancellationToken);
```

El adaptador de Bootstrapper la resuelve con `ProductCategoryTree.WithDescendants` (Catalog), que corta los ciclos.
`SendKitchenRoundHandler` lee la configuración sin candado y **sólo si hay exclusiones** expande. Son a lo sumo dos consultas por
envío, no una por plato. El `GET` y el `PUT` de la configuración usan la misma llamada para saber qué categorías siguen existiendo.

### Persistencia (esquema `pos`)

Migración `AddKitchenBoard`, sólo aditiva: una tabla, seis columnas y dos índices. Su `Up` no borra, no acorta ni pisa datos.

| Tabla | Cambio |
| --- | --- |
| `restaurant_settings` (nueva) | `PK_restaurant_settings (tenant_id)`, `kitchen_excluded_category_ids uuid[]` no nula, `updated_at` |
| `check_items` (suma) | `skips_kitchen boolean` no nula `DEFAULT false`; `ready_at`, `ready_by`, `served_at`, `served_by` nulas |
| `table_checks` (suma) | `ready_items_count integer` no nula `DEFAULT 0` |

- `IX_check_items_kitchen_pending` sobre `(tenant_id)` con filtro `status = 'Sent' AND NOT skips_kitchen`.
- `IX_check_items_cancelled` sobre `(tenant_id, cancelled_at)` con filtro `status = 'Cancelled'`.
- **Cuidado:** no declares un índice sobre `(TenantId, RoundId)`. Son las columnas de la FK, y EF quitaría o volvería parcial el
  `IX_check_items_tenant_id_round_id` que ya existe. La migración no puede traer `DropIndex` en su `Up`.
- La bandera se llama `skips_kitchen`, con `false` por defecto, y no `goes_to_kitchen` con `true`: con `true` EF omite el `false` del
  `INSERT` (el caso de `company_charges_vat`), y un pod viejo que inserte durante el rollout manda el plato a cocina.
- Sin FK a `catalog` ni a `tenancy`, como el resto del restaurante.

También se extienden:

- **`PosTenantDataPurger`**: `restaurant_settings` en `Tables` y en `PurgeAsync`.
- **`PosUserReferenceProbe`**: `check_items.ready_by` y `served_by`.
- **`PosUnitOfWork`**: el 23505 de `PK_restaurant_settings` se traduce por nombre al código interno
  `restaurant.settings.already_created`. Lo consume el handler y nunca sale por HTTP, como `restaurant.check.id_taken`.

### Cocina: `GET /restaurant/kitchen`

**Qué comandas salen.** Una comanda está en la lista mientras tenga, entre los platos que pasan por cocina:

1. alguno en `Sent`; o
2. alguno cancelado hace 10 minutos o menos (`RestaurantLimits.KitchenCancelledVisibleFor`) que no se había entregado.

La regla 2 es la que cumple E5: si el plato cancelado era el único pendiente, o ya estaba listo, cocina todavía lo ve cancelado y no
lo prepara ni lo entrega. Sale sola en la siguiente lectura pasado ese tiempo. Una comanda sale de la lista cuando todo quedó listo,
entregado o cancelado hace rato. La consulta **no** filtra por el estado de la cuenta: con un `Sent` la cuenta no se puede liberar (ni
cobrar, en la rebanada 4), y una cuenta liberada porque todo se canceló también tiene que mostrar esa cancelación.

Mientras la comanda está en la lista trae todos sus platos de cocina con su estado, para tacharlos; los que no pasan por cocina no van.

**Orden:** `sent_at` ascendente y, al empatar, el id de la comanda.

**Lectura.** Puerto nuevo en Application, con su implementación en Infrastructure:

```csharp
public interface IKitchenBoardReader
{
    /// <summary>Las comandas de la cocina, de la más antigua a la más nueva, con sus platos.</summary>
    Task<IReadOnlyList<KitchenBoardRound>> ListAsync(Guid tenantId, DateTimeOffset cancelledSince, CancellationToken ct);
}
public sealed record KitchenBoardRound(KitchenRound Round, string TableName);
```

`KitchenBoardReader` hace **dos consultas fijas**, sin importar cuántas comandas haya:

1. Comandas del tenant cuyo id está en `pendientes.Union(canceladas)` (dos subconsultas sobre `check_items`, una por índice parcial, no
   un `OR`), con `Include(Items)`, `AsSingleQuery()` y `AsNoTracking()`.
2. De esas cuentas, `status`, `table_name` y el nombre vigente de la mesa (`LEFT JOIN` a `dining_tables`). La regla del nombre es la de
   `TableCheckDetails`: cuenta abierta, el vigente y si falta la foto; cuenta cerrada, la foto.

No se pagina: los platos en `Sent` de cuentas abiertas ya tienen tope (200 mesas, 200 platos por cuenta).

### Aplicación (`Modules.Pos.Application/Restaurant`)

Cada handler empieza con `PosAuthorization.EnsureAuthorized` y no lee nada antes.

**`MarkCheckItemReadyCommand(TenantId, ItemId)`** → `KitchenTicketDto`, permiso `KitchenOperate`. **`MarkCheckItemServedCommand(TenantId,
ItemId)`** → `TableCheckDetailDto`, permiso `TableServe`. Los dos calcan `CancelCheckItemHandler`: membresía (`PosCashierResolver`),
transacción, `FindIdByItemAsync` (nulo → `TableCheckErrors.ItemNotFound`), `FindWithRoundsAsync(forUpdate: true)`, cambio, auditoría,
guardar, commit y aviso. Si el dominio devuelve `false`, no guardan, no auditan ni avisan. No tienen cuerpo ni validador.

Listo devuelve la comanda y no la cuenta: el rol Cocina no tiene `restaurant.table.read` y la cuenta lleva precios.

**`GetKitchenQuery(TenantId)`** → `KitchenBoardDto`, permiso `KitchenOperate`.

**`GetRestaurantSettingsQuery(TenantId)`** y **`UpdateRestaurantSettingsCommand(TenantId, KitchenExcludedCategoryIds)`** →
`RestaurantSettingsDto`, permiso `LayoutManage`. Puerto `IRestaurantSettingsRepository`: `FindAsync(tenantId, forUpdate, ct)` y `Add`.

- La lectura muestra sólo las categorías que hoy existen: una borrada en Catálogo sale de la lista, y así la pantalla nunca reenvía un
  id que el `PUT` rechazaría. Con la lista guardada vacía no consulta categorías.
- `UpdateRestaurantSettingsValidator`: lista no nula, máximo `RestaurantLimits.MaxKitchenExcludedCategories` (500) y sin ids vacíos.
  Repetidos se aceptan y se guardan una vez.
- Un id que no es una categoría del tenant: `ValidationException` en `KitchenExcludedCategoryIds` (422 `validation.failed`, clave
  `kitchenExcludedCategoryIds`), «Esta categoría ya no existe. Recarga la página.». Mismo mecanismo que el tope de platos de
  `SendKitchenRoundHandler`.
- Un guardado con el mismo conjunto no escribe ni audita.

**Respuestas** (`RestaurantDtos.cs`; el motivo de cada forma va en el comentario del DTO):

```csharp
public sealed record KitchenBoardDto(IReadOnlyList<KitchenTicketDto> Rounds);
// Sin precios: la cocina no los usa y su rol no ve la cuenta.
public sealed record KitchenTicketDto(Guid Id, Guid CheckId, string TableName, string WaiterName,
    DateTimeOffset SentAt, DateTimeOffset SentAtLocal, IReadOnlyList<KitchenTicketItemDto> Items);
public sealed record KitchenTicketItemDto(Guid Id, string ProductName, decimal Quantity, string? Note, string Status);
public sealed record RestaurantSettingsDto(IReadOnlyList<Guid> KitchenExcludedCategoryIds);
```

- `CheckItemDto` suma al final `bool SkipsKitchen`: sin él, la cuenta pintaría «en cocina» una bebida que nadie prepara. Su `Status`
  ahora es `Sent`, `Ready`, `Served` o `Cancelled`.
- `TableCheckSummaryDto` (el `check` de cada mesa en `GET /floor`) suma al final `bool HasReadyItems` (`ReadyItemsCount > 0`). El
  `Status` de la mesa sigue siendo `Free` u `Occupied`. El salón no carga platos: lee el contador de la cuenta.

**Auditoría,** por `IPosAuditPublisher` en la misma transacción:

| Acción | Recurso | `changedFields` |
| --- | --- | --- |
| `restaurant.item.ready`, `restaurant.item.served` | `check_item`, id del plato | `check:{checkId}`, `item:{productCode}:{quantity:0.##}` |
| `restaurant.settings.updated` | `restaurant_settings`, id del tenant | `kitchenExcludedCategoryIds` |

Los dos campos del plato salen de `CheckItemAudit.FieldsOf(check, item)`, que se extrae de `CancelCheckItemHandler`.

### Concurrencia

| Carrera | Qué la cierra |
| --- | --- |
| Listo o entregado contra cancelar, entre sí o repetidos | `FOR UPDATE` de la cuenta; el plato se lee por primera vez después del candado |
| Cancelar primero, listo después | 422 `restaurant.item.invalid_status` |
| Listo primero, cancelar después | Los dos 200; el plato queda `Cancelled` y sale de `ReadyItemsCount` |
| Dos «listo» del mismo plato a la vez | Los dos 200, una sola auditoría y un solo aviso |
| Enviar contra guardar la configuración | Sin candado: la comanda usa la de antes o la de después, y las dos son válidas |
| Dos `PUT /settings` con fila | `FOR UPDATE` de la fila; queda el último |
| Dos primeros `PUT /settings` | `PK_restaurant_settings`: el que pierde hace `ResetAsync` y reintenta **una** vez, ya con la fila |

El `PUT` no lleva `If-Match`: el contrato lo pide para `/layout` y no para `/settings`. El candado de la configuración nunca se toma
junto con el del salón ni el de la cuenta, así que no cambia el orden salón → cuenta.

### Tiempo real

**Tópicos y eventos** (`RestaurantRealtime.cs` en Application, como `WmsRealtime.cs`):

| Tópico | Permiso | Evento | Cuerpo |
| --- | --- | --- | --- |
| `restaurant:floor` | `restaurant.table.read` | `restaurantFloorChanged` | `{ checkId }` |
| `restaurant:kitchen` | `restaurant.kitchen.operate` | `restaurantKitchenChanged` | `{ checkId }` |

`checkId` es nulo cuando el cambio es del salón entero. Sólo viaja el id: nunca nombre, nota, total ni estado. La cuenta abierta en la
pantalla del mesero escucha `restaurant:floor` y relee si `checkId` es el suyo o es nulo.

**Qué avisa cada acción:**

| Acción | `restaurant:floor` | `restaurant:kitchen` |
| --- | --- | --- |
| Enviar una comanda | sí | si algún plato pasa por cocina |
| Cancelar, marcar entregado | sí | si el plato pasa por cocina |
| Marcar listo | sí | sí (hay otras pantallas de cocina) |
| Abrir o liberar una cuenta | sí | no |
| Mover una cuenta | sí | si algún plato pasa por cocina, también cancelado (cambia el nombre de la mesa) |
| Guardar el salón | sí, `checkId` nulo | sí, `checkId` nulo (puede cambiar un nombre de mesa) |
| Guardar la configuración | no | no (no cambia lo ya enviado) |

Una repetición reconocida o una acción sin efecto no avisa.

**Publicar.** Puerto en Application e implementación en Infrastructure, calco de `ISupportRealtime` y `SupportRealtimeNotifier`:

```csharp
public interface IRestaurantRealtime
{
    Task FloorChangedAsync(Guid tenantId, Guid? checkId);
    Task KitchenChangedAsync(Guid tenantId, Guid? checkId);
}
```

- El handler lo llama **justo después de `CommitAsync`** y antes de armar la respuesta: quien relee ya ve el cambio, y un fallo al armar
  la respuesta no se traga el aviso.
- No recibe `CancellationToken` y publica con `CancellationToken.None`: que el mesero cierre la pestaña no deja a cocina sin aviso.
- `RestaurantRealtimeNotifier` envuelve cada publicación en su `try` y sólo loguea ids: un aviso que falla nunca rompe lo ya guardado.
- `IRealtimePublisher` ya reparte entre réplicas por `pg_notify` y arma el grupo `{tenant}:{tópico}`. No hay estado por pod, `LISTEN`
  ni área de Valkey nuevos, y nada que sumar a `MultiReplicaInventory`.

**Autorizar.** `RestaurantRealtimeAccess` (Application) decide y `RestaurantRealtimeAuthorizer` (Api) sólo la llama, con
`Prefix = "restaurant"`, `ForbiddenCode = "restaurant.realtime.topic_forbidden"` y `CanSetPresenceAsync` siempre `false`.

1. El tópico es exactamente uno de los dos (comparación ordinal); otro, `false`.
2. El tenant tiene `restaurant` prendida (`ITenantModules`, `TenantModuleKeys.Restaurant`). Un tenant sin fila no se niega, la misma
   regla de `TenantModuleGuard` que siguen WMS y Soporte. Si falta `pos`, `IsEnabled` ya da `false`.
3. El miembro de la conexión tiene **ahora** el permiso del tópico: `IPosMemberPermissions.HasAsync(tenantId, memberId, permission, ct)`,
   con su adaptador `PosMemberPermissions` en Bootstrapper (membresía activa y roles, sin caché).

El tenant sale siempre de la conexión, nunca del cliente. El registro es `AddRestaurantRealtimeAuthorizer`, desde `Program.cs`, porque
Bootstrapper no referencia `Pos.Api`.

Límite aceptado, igual que en los demás tópicos: quitar el permiso o apagar la capacidad no corta una suscripción ya hecha hasta que se
reconecte. Lo que le llega es sólo un id, y al releer recibe 403.

### API (`RestaurantEndpoints.cs`)

| Ruta | Política | Respuesta |
| --- | --- | --- |
| `GET /kitchen` | `KitchenOperate` | 200 `KitchenBoardDto` |
| `POST /items/{itemId:guid}/ready` | `KitchenOperate` | 200 `KitchenTicketDto`, 404, 422 |
| `POST /items/{itemId:guid}/served` | `TableServe` | 200 `TableCheckDetailDto`, 404, 422 |
| `GET /settings` | `LayoutManage` | 200 `RestaurantSettingsDto` |
| `PUT /settings` | `LayoutManage` | 200 `RestaurantSettingsDto`, 422 |

```json
{
  "rounds": [
    {
      "id": "0198…e1", "checkId": "0198…c1", "tableName": "Mesa 4", "waiterName": "Laura Gómez",
      "sentAt": "2026-12-30T18:10:00+00:00", "sentAtLocal": "2026-12-30T13:10:00-05:00",
      "items": [
        { "id": "0198…f1", "productName": "Hamburguesa", "quantity": 2, "note": "sin cebolla", "status": "Sent" },
        { "id": "0198…f2", "productName": "Pasta", "quantity": 1, "note": null, "status": "Cancelled" }
      ]
    }
  ]
}
```

| Código | Estado | Cuándo |
| --- | --- | --- |
| `restaurant.item.invalid_status` | 422 | La transición no cabe, según la tabla de estados |
| `restaurant.check.closed` (existe) | 422 | El plato admite el cambio, pero su cuenta ya no está abierta |
| `restaurant.check.not_found` (existe) | 404 | El plato no existe en el tenant de la ruta |
| `validation.failed` (existe) | 422 | Lista ausente, muy larga, con un id vacío o con una categoría inexistente |
| `authorization.denied` | 403 | Otro tenant, sin permiso, capacidad apagada o sin membresía activa |

Marcar la comanda completa es una llamada a `ready` por plato: el contrato no trae una ruta de comanda, y el candado las serializa.

### Permisos y roles

No hay permisos nuevos: `restaurant.kitchen.operate` ya tiene definición, política y plantilla «Cocina». Sólo cambian dos descripciones
que ya no dicen todo: `restaurant.table.serve` («Permite abrir, mover y liberar la cuenta de una mesa, enviar sus comandas y marcar lo
entregado.») y `restaurant.layout.manage` («Permite cambiar las medidas, zonas, mesas y elementos del salón, y qué categorías no pasan por
cocina.»).

### Lo que queda listo para las rebanadas 4 y 5

- **4:** «platos sin entregar» es que alguno esté en `Sent` o `Ready`; sale de los platos que el cobro ya carga bajo el candado, así que
  no hace falta un contador. `RestaurantSettings` y su `PUT` reciben un campo más.
- **5:** nada de lo nuevo parte la cantidad de un plato: listo y entregado son del plato completo.

### Rollout

Un pod viejo no sabe leer `Ready` ni `Served` y fallaría al cargar esa cuenta. Vale el aviso que el README ya tiene: `restaurant` se
prende **después de terminar el rollout**. Si ya estuviera prendida en algún tenant, este despliegue va con el salón cerrado. Hoy está
apagada (`docs/estado.md`).

### Decisiones

Decisión tomada: la exclusión se fija al enviar, en `check_items.skips_kitchen`; alternativa: leerla al consultar cocina; se deshace con: calcularla en `KitchenBoardReader` y dejar de usar la columna; fuente: la 907 ya guarda la foto del producto al enviar, y leerla después haría aparecer o desaparecer platos a mitad de servicio y obligaría a cocina a consultar Catálogo.

Decisión tomada: excluir una categoría excluye a sus descendientes; alternativa: sólo los productos directos; se deshace con: no llamar `IPosCategoryLookup.ExpandAsync` al enviar; fuente: `PosProductLookup.SearchAsync` y `PosCategoryLookup`, donde una categoría ya significa ella y todas sus hijas.

Decisión tomada: una comanda sale de cocina cuando no le queda nada por preparar, y una cancelación sin entregar la mantiene 10 minutos; alternativa: dejarla hasta que se cierre la cuenta, o quitar el plato cancelado de inmediato; se deshace con: cambiar `KitchenCancelledVisibleFor`; fuente: E5 («cocina la ve cancelada») y que el contrato no trae una acción para que cocina confirme que la vio.

Decisión tomada: repetir «listo» o «entregado» responde 200 sin efecto; alternativa: `invalid_status`; se deshace con: lanzar en `CanMarkReady` y `CanMarkServed`; fuente: `TableCheck.MoveTo` y `Release`, y que con dos pantallas o un reintento de red el resultado ya es el pedido.

Decisión tomada: se puede entregar un plato que cocina no marcó listo; alternativa: exigir `Ready` si pasa por cocina; se deshace con: una condición en `CanMarkServed`; fuente: la tarjeta sólo prohíbe el cancelado, y exigirlo dejaría la mesa sin poder cobrarse si nadie tocó la pantalla de cocina.

Decisión tomada: marcar listo un plato entregado sin haber pasado por listo, o uno que no pasa por cocina, responde `restaurant.item.invalid_status` (si ya pasó por listo, el reintento responde 200 sin efecto); alternativa: ignorarlo siempre; se deshace con: devolver `false` en `CanMarkReady`; fuente: CA-2 y que devolvería la mesa a «con platos listos» sin que haya nada por llevar.

Decisión tomada: un plato listo o entregado todavía se puede cancelar; alternativa: rechazarlo; se deshace con: una regla en `CheckItem.Cancel`; fuente: spec 907 («`CancelItem` rechaza sólo lo ya cancelado») y que un plato devuelto por el cliente no se cobra.

Decisión tomada: abrir, mover, liberar y guardar el salón también avisan; alternativa: sólo las cuatro acciones del criterio; se deshace con: quitar esas llamadas; fuente: la necesidad («todos lo ven igual en vivo») y que un tópico del salón que calla cuando una mesa se ocupa obligaría a la pantalla a seguir releyendo por tiempo.

Decisión tomada: `GET /floor` distingue la mesa con `hasReadyItems` en su cuenta, sobre un contador guardado; alternativa: un valor nuevo en `status`, o contar los platos al leer; se deshace con: quitar el campo y la columna; fuente: `HasItems` e `ItemsCount`, y que un `status` nuevo rompería la pantalla de la rebanada 1.

Decisión tomada: `CheckItemDto` suma `skipsKitchen`; alternativa: no decirlo; se deshace con: quitar el campo; fuente: «backend for frontend» en `CLAUDE.md`: la pantalla no puede saber que una bebida en `Sent` no está en cocina.

Decisión tomada: `ready` devuelve la comanda sin precios y `served` la cuenta entera; alternativa: la cuenta en las dos; se deshace con: cambiar el DTO; fuente: el rol «Cocina» sólo tiene `restaurant.kitchen.operate`.

Decisión tomada: `PUT /settings` sin `If-Match`, gana el último; alternativa: versión con 412 y 428, como `/layout`; se deshace con: sumar `version` a la tabla y al DTO; fuente: el contrato, que pide `If-Match` sólo para `/layout`.

Decisión tomada: una categoría inexistente en el `PUT` es `validation.failed` y una borrada después no se muestra en el `GET`; alternativa: guardarla sin mirar; se deshace con: quitar la comprobación y el filtro; fuente: la lista cerrada de errores de la tarjeta y el tope de platos de `SendKitchenRoundHandler`.

Decisión tomada: guardar quién y cuándo marcó listo y entregado; alternativa: sólo en la auditoría; se deshace con: dejar de escribir las cuatro columnas; fuente: `CancelledAt` y `CancelledBy`, y que `ServedAt` decide si cocina ve una cancelación.

**Descartado:**

- **Publicar desde `PosUnitOfWork.SaveChangesAsync`, como WMS:** en Pos el commit es una llamada aparte, así que avisaría antes de
  guardar; y la unidad de trabajo tendría que adivinar qué cambió.
- **Avisar por el outbox:** llega tarde y con entrega garantizada que una pantalla que relee no necesita.
- **Mandar el plato en el aviso (camino corto):** llegaría a quien ya perdió el permiso y el contrato dice «avisan; la pantalla relee».
- **Dar `restaurant.table.read` al rol Cocina:** vería cuentas y precios, y las plantillas ya sembradas no cambian.
- **Reusar `ISupportMemberPermissions` en Pos:** Pos no ve otros módulos; Soporte, Mensajería y WMS declaran cada uno su puerto.
- **Una comanda con estado propio:** sería un dato derivado de sus platos que habría que mantener al día.

## Código a imitar

| Pieza | Archivo |
| --- | --- |
| `MarkReady`, `MarkServed` y sus handlers | `CheckItem.Cancel`, `TableCheck.CancelItem` y `src/Modules/Pos/Modules.Pos.Application/Restaurant/CancelCheckItem.cs` |
| `RestaurantSettings` y su mapeo `uuid[]` | `src/Modules/Hr/Modules.Hr.Domain/BirthdayNoticeSetting.cs`; `ConfigureBirthdayNoticeSettings` en `HrDbContext.cs` |
| Repositorio con candado | `src/Modules/Pos/Modules.Pos.Infrastructure/Persistence/Restaurant/FloorRepository.cs` |
| Reintento tras el choque del primer guardado | `src/Modules/Pos/Modules.Pos.Application/Restaurant/OpenTableCheck.cs` |
| Consulta de cocina y handler | `TableCheckRepository.FindWithRoundsAsync`; `src/Modules/Pos/Modules.Pos.Application/Restaurant/GetFloor.cs` |
| Tópicos, eventos y decisión de acceso | `src/Modules/Wms/Modules.Wms.Application/Realtime/WmsRealtime.cs` |
| Autorizador y su registro | `src/Modules/Wms/Modules.Wms.Api/WmsRealtimeAuthorizer.cs` |
| Notificador | `src/Modules/Support/Modules.Support.Infrastructure/SupportRealtimeNotifier.cs` |
| Permiso del miembro | `src/Bootstrapper/SupportMemberPermissions.cs` |
| Pruebas del hub | `tests/Modules/Wms/Modules.Wms.IntegrationTests/Realtime/WmsRealtimeHarness.cs` y `WmsRealtimeTests.cs` |
| Pruebas del acceso y del notificador | `WmsRealtimeAccessTests.cs`, `SupportRealtimeNotifierTests.cs` |
| Carreras con candado retenido | `RestaurantRoundsApiTests.CancellingTwiceAtOnceCancelsOnce`; `LOCK TABLE … IN SHARE MODE` en `RestaurantChecksApiTests.TwoChecksMovingToTheSameTableOnlyOneArrives` |

## Reglas del repo que aplican

- `CLAUDE.md`, «Reglas duras»: el `Up` nunca borra datos, TDD con evidencia literal, línea `Session:` en cada commit y sin
  `Co-Authored-By`.
- `CLAUDE.md`, «Convenciones del backend»: backend para el frontend con el motivo en el DTO, 403 en doble capa, errores de base
  traducidos en Infrastructure por nombre de índice, auditoría en la misma transacción.
- `.claude/rules/infra-valkey-sesiones.md`: el aviso cruza réplicas por `pg_notify`, los cuerpos son ids, ningún prefijo empieza por `@`.
- `.claude/rules/quotations-pos-catalog.md`: candados salón → cuenta; una plantilla de rol se siembra una sola vez.
- `.claude/rules/sql-entre-modulos.md`: aquí no se lee ninguna tabla de otro módulo por nombre; la categoría entra por su puerto.
- `.claude/rules/build-y-despliegue.md` y `.claude/rules/pruebas-y-entorno-local.md`: migración aditiva, harness, esperas sobre
  `pg_stat_activity` filtradas por `current_database()`.
- `CLAUDE.md`, «Verificación»: el implementador filtra pruebas y no corre el gate; en Windows la integración lleva
  `-e DOCKER_HOST=npipe://./pipe/kiri`.

## Archivos

`P` = `src/Modules/Pos`, `T` = `tests/Modules/Pos`.

**Crear**

| Archivo | Responsabilidad |
| --- | --- |
| `P/Modules.Pos.Domain/Restaurant/RestaurantSettings.cs` | La configuración del tenant |
| `P/Modules.Pos.Application/Restaurant/IRestaurantSettingsRepository.cs` | Leer (con o sin candado) y agregar la fila |
| `P/Modules.Pos.Application/Restaurant/GetRestaurantSettings.cs` | Consulta de la configuración |
| `P/Modules.Pos.Application/Restaurant/UpdateRestaurantSettings.cs` | Comando, validador y handler con el reintento |
| `P/Modules.Pos.Application/Restaurant/CheckByItem.cs` | De un plato a su cuenta, con el candado |
| `P/Modules.Pos.Application/Restaurant/IKitchenBoardReader.cs` | Puerto de la lista de cocina y `KitchenBoardRound` |
| `P/Modules.Pos.Application/Restaurant/GetKitchen.cs` | Consulta de cocina |
| `P/Modules.Pos.Application/Restaurant/KitchenTickets.cs` | Arma `KitchenTicketDto` para la lista y para «listo» |
| `P/Modules.Pos.Application/Restaurant/MarkCheckItemReady.cs`, `MarkCheckItemServed.cs` | Los dos casos de uso |
| `P/Modules.Pos.Application/Restaurant/CheckItemAudit.cs` | Los campos de auditoría de un plato |
| `P/Modules.Pos.Application/Restaurant/RestaurantRealtime.cs` | Tópicos, eventos, código de rechazo, `IRestaurantRealtime` y `RestaurantRealtimeAccess` |
| `P/Modules.Pos.Application/IPosMemberPermissions.cs` | Puerto: si un miembro tiene hoy un permiso |
| `P/Modules.Pos.Infrastructure/Persistence/Restaurant/RestaurantSettingsRepository.cs`, `KitchenBoardReader.cs` | Implementaciones |
| `P/Modules.Pos.Infrastructure/Realtime/RestaurantRealtimeNotifier.cs` | Publica y se traga los fallos con log de ids |
| `P/Modules.Pos.Infrastructure/Persistence/Migrations/<fecha>_AddKitchenBoard.cs` | La migración (con su designer y el snapshot) |
| `P/Modules.Pos.Api/RestaurantRealtimeAuthorizer.cs` | Autorizador del prefijo `restaurant` y su registro |
| `src/Bootstrapper/PosMemberPermissions.cs` | Tenancy y Authorization → Pos |
| `T/Modules.Pos.UnitTests/Restaurant/CheckItemStatusTests.cs` | Transiciones y contador |
| `T/Modules.Pos.UnitTests/Restaurant/RestaurantSettingsTests.cs` | Entidad y handlers de configuración |
| `T/Modules.Pos.UnitTests/Restaurant/KitchenHandlersTests.cs` | Cocina, listo, entregado y salón |
| `T/Modules.Pos.UnitTests/Restaurant/RestaurantRealtimeTests.cs` | Avisos de cada handler, notificador y acceso |
| `T/Modules.Pos.IntegrationTests/RestaurantScene.cs` | Escena y ayudas que salen de `RestaurantRoundsApiTests`, sin cambiar lo que hacen |
| `T/Modules.Pos.IntegrationTests/RestaurantKitchenPersistenceTests.cs` | Consulta de cocina, configuración e ida y vuelta |
| `T/Modules.Pos.IntegrationTests/RestaurantKitchenApiTests.cs` | Rutas nuevas y carreras |
| `T/Modules.Pos.IntegrationTests/RestaurantRealtimeHarness.cs`, `RestaurantRealtimeApiTests.cs` | El hub de punta a punta |

**Modificar**

| Archivo | Cambio |
| --- | --- |
| `P/Modules.Pos.Domain/Restaurant/CheckItem.cs`, `CheckItemInputs.cs`, `KitchenRound.cs`, `TableCheck.cs` | Lo descrito en «Estados del plato» |
| `P/Modules.Pos.Domain/Restaurant/RestaurantEnums.cs`, `RestaurantLimits.cs` | `Ready` y `Served`; los dos límites nuevos |
| `P/Modules.Pos.Application/IPosCategoryLookup.cs`, `IPosProductLookup.cs` | `ExpandAsync`; `CategoryId` |
| `P/Modules.Pos.Application/Restaurant/RestaurantDtos.cs` | DTO nuevos, `SkipsKitchen` y `HasReadyItems` |
| `P/Modules.Pos.Application/Restaurant/FloorMapping.cs`, `TableCheckDetails.cs` | Llenar esos dos campos |
| `P/Modules.Pos.Application/Restaurant/RestaurantPermissions.cs` | Comentarios que decían que `KitchenOperate` no tenía ruta |
| `P/Modules.Pos.Application/Restaurant/SendKitchenRound.cs` | Fijar `SkipsKitchen` y avisar |
| `P/Modules.Pos.Application/Restaurant/CancelCheckItem.cs` | Avisar y usar `CheckItemAudit` |
| `P/Modules.Pos.Application/Restaurant/OpenTableCheck.cs`, `MoveTableCheck.cs`, `ReleaseTableCheck.cs`, `ReplaceFloorLayout.cs` | Avisar tras el commit |
| `P/Modules.Pos.Infrastructure/Persistence/PosDbContext.cs`, `PosUnitOfWork.cs` | Mapeo e índices; traducir `PK_restaurant_settings` |
| `P/Modules.Pos.Infrastructure/Persistence/PosTenantDataPurger.cs`, `PosUserReferenceProbe.cs` | Tabla y miembros nuevos |
| `P/Modules.Pos.Infrastructure/PosInfrastructureExtensions.cs` | Registrar repositorio, lector y notificador |
| `P/Modules.Pos.Api/RestaurantEndpoints.cs` | Cinco rutas |
| `src/Api/Program.cs` | `AddRestaurantRealtimeAuthorizer()` junto al de WMS |
| `src/Bootstrapper/PosCategoryLookup.cs`, `PosProductLookup.cs` | Los datos nuevos de Catálogo |
| `src/Bootstrapper/Registration/PosRegistration.cs` | Cinco handlers, el adaptador y dos descripciones |
| `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` | El autorizador reclama su prefijo |
| `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventoryTests.cs` | Repetir el registro nuevo de `Program.cs` |
| `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` | Derivado: las claves del validador nuevo |
| `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/AuthorizationCatalogApiTests.cs` | Las dos descripciones |
| `T/Modules.Pos.UnitTests/PosTestDoubles.cs` | `ExpandAsync` y la categoría en los dobles de Catálogo |
| `T/Modules.Pos.UnitTests/Restaurant/RestaurantTestDoubles.cs` | Dobles de configuración, lector, permisos y avisos en `RestaurantWorld` |
| `T/Modules.Pos.UnitTests/Restaurant/KitchenRoundHandlersTests.cs`, `TableCheckHandlersTests.cs`, `ReplaceFloorLayoutHandlerTests.cs` | Constructores con las dependencias nuevas; el envío con exclusiones |
| `T/Modules.Pos.IntegrationTests/RestaurantRoundsApiTests.cs` | Usar `RestaurantScene`; ninguna prueba cambia |
| `T/Modules.Pos.IntegrationTests/RestaurantTenant.cs` | `KitchenOperate` en `ManagerPermissions`; contar esperas de otra tabla |
| `T/Modules.Pos.IntegrationTests/RestaurantSeed.cs` | Una fila de configuración, para el purgador |
| `T/Modules.Pos.IntegrationTests/PosIsolationApiTests.cs`, `PosCategoryApiTests.cs` | Sonda de usuarios; nodos y categoría de los adaptadores |
| `T/Modules.Pos.IntegrationTests/Modules.Pos.IntegrationTests.csproj` | `Microsoft.AspNetCore.SignalR.Client`, sin versión (es central). Su `packages.lock.json` es derivado |
| `README.md` | Cinco rutas (10 → 15 operaciones), los tópicos y enlace a este spec |
| `.claude/rules/quotations-pos-catalog.md` | Regla de cocina, y corregir la que dice que nadie mueve `items_count` |

No se tocan el hub, `MultiReplicaInventory.cs`, las plantillas de roles, `docs/glosario.md` (ya tiene los términos) ni `docs/estado.md`.

## Pasos

Un commit por paso. **Tres bloques, un implementador cada uno:** A (1 a 4) datos y configuración; B (5 a 7) cocina y rutas; C (8 a 11)
tiempo real y documentación. En cada paso la prueba va primero; si el RED es de compilación, basta la salida del build.

### Bloque A

**1. Dominio** (CA-2, CA-4, CA-6). `CheckItemStatusTests`, con Hamburguesa 2 × 18.500 y Limonada 1 × 6.000 (`SkipsKitchen`):

- `AnItemGoesFromSentToReadyToServed`: devuelve `true` las dos veces, guarda miembro y fecha; el total sigue en 43.000 e `ItemsCount` en 2.
- `TheReadyCountFollowsTheItems`: 1 al marcar listo; 0 al entregar; 0 al cancelar un plato listo.
- `ACancelledItemCannotBeReadyNorServed`: `restaurant.item.invalid_status`, también con la cuenta ya liberada.
- `RepeatingAMarkChangesNothing`: `false`, y se conservan el primer miembro y la primera fecha.
- `AServedItemCannotGoBackToReady`, `AnItemThatSkipsTheKitchenIsServedButNeverReady` y `ASentItemCanBeServedDirectly`.
- `ACheckWithServedItemsCannotBeReleased`: `restaurant.check.has_items`.

**2. Persistencia** (CA-2). Pruebas primero:

- `RestaurantKitchenPersistenceTests`: `TheMarksOfAnItemComeBackAsSaved` y `SettingsComeBackAsSaved`.
- `PosIsolationApiTests.TheUserProbeKeepsWhoMarkedAnItem`, `Theory` listo y entregado.
- `PosTenantDataPurgerTests.ThePurgeLeavesNoPosRowOfTheTenantAndKeepsTheOtherOne`, en rojo al declarar la tabla sin sembrarla.

La migración se genera con
`dotnet ef migrations add AddKitchenBoard --project src/Modules/Pos/Modules.Pos.Infrastructure --context PosDbContext -o Persistence/Migrations`
y se lee entera: el `Up` sólo puede traer `CreateTable`, `AddColumn` y `CreateIndex`.

**3. Configuración** (CA-2). `RestaurantSettingsTests`:

- La expansión (tres niveles; una hermana queda fuera) se prueba contra el adaptador real en `PosCategoryApiTests`.
- `WithoutARowThereAreNoExclusions`: el `GET` responde vacío y no guarda.
- `SavingReplacesTheWholeListAndIsAuditedOnce`, `SavingTheSameSetChangesNothing` (otro orden y repetidos).
- `AnUnknownCategoryIsInvalid`: clave `KitchenExcludedCategoryIds`; nada se guarda.
- `ADeletedCategoryIsNotShown`, `InvalidListsAreRejected` (nula, id vacío, 501) y `WithoutLayoutPermissionBothAreForbidden`.
- `LosingTheFirstSaveRetriesOnce`: `FakeUnitOfWork.OnSave` lanza `restaurant.settings.already_created` y aparece la fila del otro; queda
  lo pedido, con `ResetCalls` en 1.

**4. Fijar la exclusión al enviar** (CA-2). En `KitchenRoundHandlersTests`: `AnItemOfAnExcludedCategorySkipsTheKitchen` (categoría hija
de la excluida; un producto sin categoría no la salta), `ChangingTheSettingsDoesNotTouchWhatWasSent` y
`WithoutExclusionsTheCategoriesAreNotRead`. En `PosCategoryApiTests`: `TheLookupsGiveTheTreeAndTheCategoryOfEachVariant`, con los
adaptadores reales.

### Bloque B

**5. Lista de cocina** (CA-1, CA-2). `RestaurantKitchenPersistenceTests`, contra `KitchenBoardReader`:

- `RoundsComeOldestFirst`: tres comandas de dos cuentas, guardadas en desorden.
- `ARoundLeavesWhenNothingIsLeftToPrepare`: todo listo, todo entregado o sólo platos que saltan cocina.
- `ACancelledItemStaysVisibleForAWhile`, `Theory`: cancelado hace 9 minutos sale; hace 11, no; cancelado ya entregado, no; cancelado
  estando listo, sí; con la cuenta liberada, sí.
- `ARenamedTableShowsItsCurrentName` y `RoundsOfAnotherTenantAreNotListed`.

`KitchenHandlersTests`: `TheBoardAsksForTheRoundsOnce` (tres comandas, una llamada al lector, con el corte en `Now` menos 10 minutos),
`ItemsThatSkipTheKitchenAreNotShown` y `AWaiterCannotSeeTheKitchen` (403 sin lecturas).

**6. Marcar listo y entregado** (CA-4, CA-6). `KitchenHandlersTests`:

- `MarkingReadyAnswersTheRound`, sin los platos que saltan cocina; `MarkingServedAnswersTheWholeCheck`.
- `ACancelledItemAnswersInvalidStatus` en los dos; `RepeatingNeitherSavesNorAudits`; `EachMarkIsAuditedWithItsItem`.
- `AnUnknownItemIsNotFound`; `TheKitchenCannotServeAndTheWaiterCannotMarkReady` (403 sin lecturas).
- `TheFloorShowsWhichCheckHasReadyItems`, con `GetFloorHandler`; `TheCheckSaysWhichItemsSkipTheKitchen`.

**7. HTTP y carreras** (CA-1, CA-2, CA-4, CA-6). Extrae `RestaurantScene` con `RestaurantRoundsApiTests` en verde antes y después.
`RestaurantKitchenApiTests`:

- `TheKitchenPreparesWhatTheWaiterSends`: dos comandas en orden, se marca listo, `GET /floor` da `hasReadyItems`, se entrega y vuelve a
  `false`.
- `AnExcludedCategoryNeverReachesTheKitchenAndIsServed`: excluye la categoría madre por `PUT`, la bebida es de la hija; no sale en cocina
  y `served` la deja en `Served`.
- `TheKitchenSeesACancelledItem` (E5) y `ACancelledItemCannotBeMarked`.
- `MarkingReadyAndCancellingAtOnceAreServedOneAfterTheOther`, `Theory` con `cancelFirst`: con la fila de la cuenta retenida
  (`HoldCheckAsync`) se lanza la primera, se espera a que haga fila, se lanza la segunda, se espera a que haya dos y se suelta.
  `cancelFirst`: cancelar 200, listo 422 `invalid_status` y 0 auditorías `restaurant.item.ready`. Al revés: los dos 200, 1 auditoría. En
  los dos el plato queda `Cancelled` y `hasReadyItems` en `false`.
- `MarkingReadyTwiceAtOnceMarksOnce`, igual: dos 200 y una auditoría.
- `TwoFirstSettingsAtOnceKeepOneRow`: con `LOCK TABLE pos.restaurant_settings IN SHARE MODE` las dos pasan la lectura y esperan al
  insertar; al soltar, dos 200, una fila, dos auditorías, y el `GET` devuelve una de las dos listas completas.
- `AnotherTenantIsForbidden` (las cinco rutas, 403; un plato ajeno en la ruta propia, 404) y `WithRestaurantOffTheRoutesAreForbidden`.

Cambio: endpoints, registros, descripciones y `ValidationErrorKeys.snapshot.txt`. Para el snapshot, corre
`ValidationErrorKeyTests.EveryValidatorRuleKeepsItsHttpKey`, que deja `ValidationErrorKeys.actual.txt` en su carpeta de salida; las
únicas líneas nuevas tienen que ser las de `UpdateRestaurantSettingsValidator`.

Los RED de las dos carreras de platos, que nacen en verde: rompe a propósito `forUpdate: true` en `MarkCheckItemReady`, copia el fallo y
deshazlo con Edit. Para la de configuración, quita el `catch`.

### Bloque C

**8. Avisar después de guardar** (CA-3). `RestaurantRealtimeTests`, con un doble de `IRestaurantRealtime` que anota también si
`FakeUnitOfWork` ya había hecho commit:

- `EachActionTellsItsTopics`: `Theory` con las filas de «Qué avisa cada acción»; siempre después del commit.
- `ItemsThatSkipTheKitchenOnlyTellTheFloor`: enviar, cancelar y entregar.
- `WhatChangesNothingTellsNobody`: comanda repetida, apertura repetida, mover a la misma mesa, liberar otra vez, plato ya marcado, salón
  idéntico, y una acción rechazada.
- `TheNoticeCarriesOnlyTheCheckId` y `ABrokenPublisherDoesNotThrow`, contra `RestaurantRealtimeNotifier` con un `IRealtimePublisher`
  doble, que es el borde.

**9. Quién puede escuchar** (CA-5). En `RestaurantRealtimeTests`: `EachTopicNeedsItsPermission` (`Theory`, los dos tópicos con cada uno de
los dos permisos), `WithTheCapabilityOffItIsForbidden`, `ATenantWithoutARowIsNotDeniedByModule` y `AnotherTopicIsForbidden`
(`restaurant`, `restaurant:`, `restaurant:Floor`, `restaurant:floor:x`, `wms:floor`). En `CompositionRootTests`:
`TheRestaurantRealtimeAuthorizerClaimsTheRestaurantPrefix`. `MultiReplicaInventoryTests.EveryProgramRegistrationIsReplayed` se pone en
rojo al tocar `Program.cs` y pide su línea.

**10. El hub de punta a punta** (CA-3, CA-5). `RestaurantRealtimeApiTests`; el permiso sale del rol guardado y no del header: el dueño
puede los dos tópicos, un miembro `cashier` sólo el del salón.

- `TheFloorAndTheKitchenHearEachChange`: enviar, marcar listo, entregar y cancelar otro plato; llega el evento a los dos tópicos con el
  `checkId`, y al recibirlo el `GET` ya trae el cambio.
- `ACashierHearsTheFloorButNotTheKitchen`: `HubException` con `restaurant.realtime.topic_forbidden`.
- `WithRestaurantOffTheTopicsAreForbidden`.
- `NobodyHearsAnotherTenant`: dos tenants suscritos; se envía en A y luego en B; cuando a B le llega lo suyo, no tiene nada de A.

Espera a que el oyente esté listo con una sonda, como `WaitUntilDeliveredToTopicAsync`.

**11. Documentación.** `README.md` y `.claude/rules/quotations-pos-catalog.md`: la exclusión se fija al enviar, cuándo sale una comanda,
avisar tras el commit y no declarar índices de EF sobre las columnas de una FK. Al final: build de `src/Api`, las clases tocadas una vez y
`.\scripts\test-feature.ps1 -DryRun` leyendo sus avisos. El de `tests/ArchitectureTests/` se esperaba: se registra en el cierre y no
frena el merge.

Comandos: `dotnet test tests/Modules/Pos/Modules.Pos.UnitTests --filter "FullyQualifiedName~<Prueba>"` y, para integración,
`dotnet test tests/Modules/Pos/Modules.Pos.IntegrationTests --filter "FullyQualifiedName~<Prueba>" -e DOCKER_HOST=npipe://./pipe/kiri`.

## Atajos prohibidos

- Avisar antes del commit, dentro de la transacción o desde el endpoint.
- Mandar en el aviso el estado, el nombre, la nota o el total, o dejar que un aviso que falla tumbe la petición.
- Autorizar el tópico con las claims de la conexión, o sin mirar la capacidad `restaurant`.
- Leer el plato antes del candado de la cuenta, o cambiar su estado con un `UPDATE` directo.
- Ajustar `ready_items_count` a mano: sale de `RecalculateTotals`.
- Una consulta por comanda o por mesa en cocina, o cargar los platos de todas las cuentas para pintar el salón.
- Unir `catalog.*` por SQL desde Pos para saber la categoría.
- Expandir las hijas al guardar la configuración: una categoría hija creada después no quedaría excluida.
- Devolver precios a la cocina, o darle `restaurant.table.read` para salir del paso.
- Atrapar el 23505 en el handler o en el endpoint, o reintentar sin límite.
- Probar las carreras con `Task.WhenAll` a secas, `Task.Delay` fijo o una afirmación que acepte cualquier resultado.
- Regenerar el snapshot de claves sin leer su diff, o dejar commiteada una rotura hecha para ver el RED.

## Lo que queda al criterio del implementador

- Nombres de miembros privados, textos de los mensajes de error (los de campo, en español con tuteo) y comentarios.
- Cómo arma cada `Theory` sus datos y cómo se reparten los dobles nuevos.
- La forma exacta de las dos consultas de cocina, mientras sigan siendo dos y usen los índices parciales.
- Si `RestaurantRealtime.cs` queda en uno o en varios archivos.
