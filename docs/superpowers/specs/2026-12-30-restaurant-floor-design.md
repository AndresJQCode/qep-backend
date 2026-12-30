# 905 - Restaurante 1: salón, mesas y cuentas de mesa

- **Tarjeta:** https://trello.com/c/FOLkOZ6l (`[backend]`, rebanada 1 de 8)
- **Necesidad:** https://trello.com/c/JIcuaSjm · **Habilita:** https://trello.com/c/EMVvNLQu
- **Rama:** `feature/restaurant-floor-905`
- **Prototipo:** `docs/superpowers/prototypes/2026-12-28-restaurante-salon-3d.html` en `qep-frontend` (`develop`)
- **Clase:** compleja. Las pruebas se escriben y **no se ejecutan** (decisión del owner, 2026-12-30): quedan sin verificar hasta el
  gate de noche.

## Pedido, literal de la tarjeta

> **Qué y por qué.** Base del POS para restaurantes: el salón con sus zonas, mesas y elementos (paredes, puertas, barra…), y abrir,
> mover o liberar la cuenta de una mesa. Hoy el POS no tiene mesas y una venta nace pagada. El salón guarda medidas y giros porque lo
> arma el editor 3D (rebanadas 7 y 8).
>
> **Contrato aprobado por el owner (2026-12-28):** todo propuesto, bajo `/api/v1/tenants/{tenantId}`. Errores de negocio en 422, como
> en el POS.
>
> - `GET /restaurant/floor`, permiso `restaurant.table.read`: `version`, medidas del local, zonas, mesas, `elements` y cifras del
>   salón (mesas ocupadas y comensales).
> - `PUT /restaurant/layout`, permiso `restaurant.layout.manage`, con `If-Match` (412 si alguien guardó antes; 428 si falta). Recibe
>   el salón entero: medidas, zonas, mesas y `elements`.
> - Local: `widthM`, `lengthM`. Un salón nuevo empieza en 18 × 12 m.
> - Mesa: `id`, `name`, `seats` (1 a 20), `shape` (redonda, cuadrada o rectangular), `x`, `z`, `widthM`, `depthM`, `rotationDeg`. En
>   la lectura suma `zoneId`, `status` y el resumen de la cuenta, nulo si está libre.
> - `zoneId` lo calcula el backend según la posición del centro de la mesa; nulo es sin zona. No se envía en el `PUT`.
> - Zona: `id`, `name`, `x`, `z`, `widthM`, `depthM`, `floorStyle` (tipo de piso).
> - Elemento (`elements`): `id`, `kind` (pared, puerta, ventana, barra, columna o planta), `name` opcional, `x`, `z`, `widthM`,
>   `depthM`, `rotationDeg`.
> - `x` y `z` son metros desde una esquina del local y marcan el centro de cada pieza.
> - `POST /restaurant/checks` (`id`, `tableId`, `guestCount`), `POST /restaurant/checks/{id}/move` y
>   `POST /restaurant/checks/{id}/release`, permiso `restaurant.table.serve`.
> - Errores: `restaurant.table.occupied`, `restaurant.table.in_use`, `restaurant.table.name_taken` (campo nombre),
>   `restaurant.check.has_items`, `restaurant.layout.out_of_bounds` y `restaurant.layout.overlap`. Los dos últimos traen el `id` de lo
>   que falla.
> - Lo que no cambia: rutas, permisos y errores actuales de `/pos`.
>
> **Decisiones de arquitectura aprobadas:** Capacidad nueva `restaurant`, apagada al inicio, que depende de `pos`; el código va dentro
> del módulo Pos. Roles nuevos «Mesero» y «Cocina». Cajero suma `restaurant.table.read`; el administrador recibe todos los permisos.
> Cada permiso necesita su política.

Fuera de esta rebanada: platos y comandas (2), cocina y tiempo real (3), cobro y propina (4), división (5), 3D (6), editor 3D (7 y 8).

## Criterios de aceptación

| CA | Criterio | Dónde se prueba |
| --- | --- | --- |
| CA-1 | Dos meseros no abren la misma mesa a la vez: el segundo recibe `restaurant.table.occupied` | integración |
| CA-2 | Una mesa con cuenta abierta no se borra (`restaurant.table.in_use`), pero sí se mueve y conserva su cuenta | dominio, integración |
| CA-3 | Repetir el mismo `id` no duplica la cuenta | handler, integración |
| CA-4 | Dos mesas con el mismo nombre responden `restaurant.table.name_taken` | dominio, integración |
| CA-5 | Liberar sólo funciona si no hubo consumo | dominio, integración |
| CA-6 | Con `restaurant` apagada, ninguna ruta de `/restaurant` responde datos | integración |
| CA-7 | Lo guardado con `PUT` vuelve igual en `GET`: medidas, giros, piso y elementos | integración |
| CA-8 | Algo fuera del local responde `restaurant.layout.out_of_bounds` | dominio, integración |
| CA-9 | Una mesa que se cruza con mesa, pared, barra, columna o planta, contando su giro, responde `restaurant.layout.overlap`; una zona no cuenta | dominio, integración |

## Términos

Todos nuevos y aprobados en la tarjeta: **Salón** (`Floor`), **Zona del salón** (`DiningZone`, no es una zona de bodega), **Mesa**
(`DiningTable`), **Elemento del salón** (`FloorElement`, no se le abre cuenta), **Cuenta de mesa** (`TableCheck`), **Comensales**
(`guestCount`), **Mesero** (`Waiter`).

## Contrato HTTP

Todo bajo `/api/v1/tenants/{tenantId}/restaurant`. Los enums viajan por su nombre en inglés; el texto en español lo pone el frontend.

| Enum | Valores |
| --- | --- |
| `shape` | `Round`, `Square`, `Rectangular` |
| `kind` | `Wall`, `Door`, `Window`, `Bar`, `Column`, `Plant` |
| `floorStyle` | `Oak`, `Terracotta`, `Terrace`, `Stone` (Roble, Terracota, Terraza y Piedra en el prototipo) |
| `status` de la mesa | `Free`, `Occupied` |
| `status` de la cuenta | `Open`, `Released` |

### `GET /floor` · `restaurant.table.read` · 200

```json
{
  "version": 4,
  "widthM": 18,
  "lengthM": 12,
  "zones": [
    { "id": "0198…a1", "name": "Terraza", "x": 15, "z": 6, "widthM": 6, "depthM": 12, "floorStyle": "Terrace" }
  ],
  "tables": [
    {
      "id": "0198…b1", "name": "Mesa 10", "seats": 4, "shape": "Round",
      "x": 14.2, "z": 2.7, "widthM": 1.02, "depthM": 1.02, "rotationDeg": 0,
      "zoneId": "0198…a1", "status": "Occupied",
      "check": {
        "id": "0198…c1", "guestCount": 3,
        "openedAt": "2026-12-30T18:05:00+00:00", "openedAtLocal": "2026-12-30T13:05:00-05:00",
        "waiterName": "Laura Gómez", "hasItems": false
      }
    }
  ],
  "elements": [
    { "id": "0198…d1", "kind": "Wall", "name": null, "x": 9, "z": 0, "widthM": 18, "depthM": 0.14, "rotationDeg": 0 }
  ],
  "summary": { "tableCount": 1, "occupiedTableCount": 1, "guestCount": 3 }
}
```

- `x` corre a lo ancho (`widthM` del local) y `z` a lo largo (`lengthM`).
- Las listas vuelven completas y en el orden en que se guardaron.
- Un tenant que nunca guardó recibe 200 con `version: 0`, 18 × 12, listas vacías y cifras en cero. El `GET` no crea la fila.

### `PUT /layout` · `restaurant.layout.manage` · 200

Encabezado `If-Match: "<version>"`; `"0"` es el primer guardado. El cuerpo es el salón entero:

```json
{
  "widthM": 18,
  "lengthM": 12,
  "zones": [{ "id": "…", "name": "Terraza", "x": 15, "z": 6, "widthM": 6, "depthM": 12, "floorStyle": "Terrace" }],
  "tables": [{ "id": "…", "name": "Mesa 10", "seats": 4, "shape": "Round", "x": 14.2, "z": 2.7, "widthM": 1.02, "depthM": 1.02, "rotationDeg": 0 }],
  "elements": [{ "id": "…", "kind": "Wall", "name": null, "x": 9, "z": 0, "widthM": 18, "depthM": 0.14, "rotationDeg": 0 }]
}
```

Responde la misma forma que `GET /floor`, con la versión nueva. Lo que no viene en el cuerpo se quita del salón.

**Reglas de forma** (422 `validation.failed` con `errors` por campo): las tres listas presentes, aunque vacías; `id` no vacío y único
en todo el cuerpo; `name` obligatorio en zona y mesa (hasta 40), opcional en elemento (hasta 40); `seats` de 1 a 20; enums con un
nombre conocido; local de 2 a 100 m por lado; `widthM` y `depthM` de cada pieza de 0,05 a 100; hasta 30 zonas, 200 mesas y 300
elementos. `rotationDeg` acepta cualquier valor entre -360 y 360 y se guarda en [0, 360).

**Reglas de negocio,** en este orden; responde la primera que falle, recorriendo zonas, mesas y elementos en el orden del cuerpo:

| # | Código | Estado | Datos extra |
| --- | --- | --- | --- |
| 1 | `concurrency.conflict` (la versión cambió) | 412 | |
| 2 | `restaurant.table.name_taken` | 422 | `errors["tables[i].name"]` de la segunda mesa y su `id` |
| 3 | `restaurant.table.in_use` | 422 | `id` de la mesa que se quiso quitar |
| 4 | `restaurant.layout.out_of_bounds` | 422 | `id` de la pieza |
| 5 | `restaurant.layout.overlap` | 422 | `id` de la mesa y `otherId` de lo que cruza |

Sin `If-Match`: 428 `precondition.if_match_required`.

### `POST /checks` · `restaurant.table.serve` · 201, o 200 al repetir

Entrada `{ "id": "…", "tableId": "…", "guestCount": 3 }`. `guestCount` va de 1 a 99. Los tres `POST` responden la cuenta:

```json
{
  "id": "0198…c1", "tableId": "0198…b1", "tableName": "Mesa 10", "guestCount": 3, "status": "Open",
  "openedAt": "2026-12-30T18:05:00+00:00", "openedAtLocal": "2026-12-30T13:05:00-05:00",
  "waiterName": "Laura Gómez", "hasItems": false
}
```

### `POST /checks/{id}/move` · `restaurant.table.serve` · 200

Entrada `{ "tableId": "…" }`: la mesa de destino. Moverla a la mesa donde ya está responde 200 sin cambiar nada.

### `POST /checks/{id}/release` · `restaurant.table.serve` · 200

Sin cuerpo. La mesa queda libre. Repetirlo sobre una cuenta ya liberada responde 200 con la misma cuenta.

### Errores de las cuentas

| Código | Estado | Cuándo |
| --- | --- | --- |
| `restaurant.table.occupied` | 422 | Abrir o mover a una mesa con cuenta abierta |
| `restaurant.check.has_items` | 422 | Liberar una cuenta con consumo |
| `restaurant.table.not_found` | 422 | `tableId` no es una mesa del salón |
| `restaurant.check.id_conflict` | 422 | El `id` ya es de otra apertura (otra mesa u otro mesero) |
| `restaurant.check.closed` | 422 | Mover una cuenta liberada |
| `restaurant.check.not_found` | 404 | La cuenta no existe en este tenant |
| `authorization.denied` | 403 | Otro tenant, sin permiso o sin membresía activa |

Con la capacidad apagada el 403 lo corta la política, como en `/pos`, y no necesariamente trae `authorization.denied`.

## Capacidad, permisos y roles

**Capacidad.** `TenantModuleKeys.Restaurant` (`"restaurant"`), última de `All`, depende de `[Pos]` y queda fuera de
`DefaultForNewTenants`. No hay relleno: nadie la recibe hasta que el operador la prenda. Con `restaurant` contratada y `pos` apagada
cuenta como apagada (`TenantModuleSet`).

**Permisos,** en `RestaurantPermissions` (`Modules.Pos.Application`). Todos llevan categoría `"Pos"`,
`RequiredModules: [ModuleKeys.Restaurant]` y su `AddPolicy`; sin la política la ruta responde 500, no 403.

| Permiso | Nombre | Riesgo | `Shape` (entidad, nombre, acción) |
| --- | --- | --- | --- |
| `restaurant.table.read` | Ver el salón | `low` | `restaurant.table`, Mesas del restaurante, `read` |
| `restaurant.table.serve` | Atender mesas | `medium` | `restaurant.table`, Mesas del restaurante, `serve` |
| `restaurant.layout.manage` | Armar el salón | `medium` | `restaurant.layout`, Salón del restaurante, `manage` |
| `restaurant.kitchen.operate` | Trabajar en la cocina | `medium` | `restaurant.kitchen`, Cocina del restaurante, `work` |

`PermissionVocabulary.ActionLabels` suma `["serve"] = "Atender"`. La cocina usa la acción `work` («Trabajar») porque la etiqueta de
`operate` es «Abrir y cerrar», que es de la caja.

**Roles.**

| Clave | Nombre | Permisos | `RequiredModule` |
| --- | --- | --- | --- |
| `waiter` | Mesero | `restaurant.table.read`, `restaurant.table.serve` | `restaurant` |
| `kitchen` | Cocina | `restaurant.kitchen.operate` | `restaurant` |
| `cashier` | Cajero | los de hoy más `restaurant.table.read` | ninguno, como hoy |
| `admin` | Administrador | los de hoy más los cuatro | no aplica |

Mesero y Cocina se siembran al prender la capacidad o en el siguiente arranque, una sola vez. El Cajero de un tenant que ya existe
**no** cambia: su administrador le marca `restaurant.table.read` en la pantalla de roles.

## Diseño

### Dominio (`Modules.Pos.Domain/Restaurant`)

- **`Floor`** (agregado, uno por tenant): `TenantId`, `WidthM`, `LengthM`, `Version`, `UpdatedAt` y las colecciones ordenadas `Zones`,
  `Tables` y `Elements`. `Floor.CreateDefault(tenantId)` da 18 × 12 con versión 0. `Replace(layout, occupiedTableIds, now)` normaliza,
  aplica las reglas 2 a 5 y devuelve si algo cambió; sólo entonces sube `Version`.
- **`TableCheck`** (agregado): `Id`, `TenantId`, `TableId`, `OpenedTableId`, `TableName`, `GuestCount`, `WaiterId` (`MemberId`),
  `WaiterName`, `Status`, `ItemsCount`, `OpenedAt`, `ClosedAt`, `ClosedBy`. Métodos `Open`, `MoveTo` y `Release`.
- **`FloorGeometry`** (estática, pura): esquinas de una pieza a partir de su centro y su giro, dentro del local, cruce y zona de un
  punto.

**Normalización.** Metros a 3 decimales y grados a 2, `MidpointRounding.AwayFromZero`, **antes** de validar: así lo que se valida es lo
que se guarda y lo que vuelve. El giro queda en [0, 360).

**Fuera del local.** Se miran las cuatro esquinas ya giradas. Zonas, mesas, barras, columnas y plantas tienen que quedar dentro con
1 mm de tolerancia. Paredes, puertas y ventanas pueden asomarse hasta 0,20 m: su centro va sobre el borde del local y media pared queda
por fuera; es el margen que ya usa el prototipo.

**Cruce.** Ejes separadores (SAT) entre dos rectángulos girados, con 1 mm de tolerancia: tocarse no es cruzarse. Se compara cada mesa
contra las otras mesas y contra `Wall`, `Bar`, `Column` y `Plant`. Puertas, ventanas y zonas no cuentan, y los elementos no se comparan
entre sí. La mesa redonda se trata como el rectángulo `widthM` × `depthM` girado, igual que el prototipo.

**Zona de una mesa.** La **última** zona de la lista que contiene el centro, con el borde incluido; las zonas no giran. Es la regla del
prototipo: la zona dibujada encima gana. Se calcula al leer, no se guarda.

**Nombre repetido.** Se compara recortado y sin distinguir mayúsculas (`OrdinalIgnoreCase`), sólo entre mesas.

### Persistencia (esquema `pos`)

| Tabla | Clave | Columnas |
| --- | --- | --- |
| `restaurant_floors` | `tenant_id` | `width_m`, `length_m` `numeric(9,3)`; `version` `bigint`; `updated_at` |
| `dining_zones` | `tenant_id, id` | `position`, `name`, `x`, `z`, `width_m`, `depth_m`, `floor_style` |
| `dining_tables` | `tenant_id, id` | `position`, `name`, `seats`, `shape`, `x`, `z`, `width_m`, `depth_m`, `rotation_deg` `numeric(6,2)` |
| `floor_elements` | `tenant_id, id` | `position`, `kind`, `name` nulo, `x`, `z`, `width_m`, `depth_m`, `rotation_deg` |
| `table_checks` | `tenant_id, id` | `table_id`, `opened_table_id`, `table_name`, `guest_count`, `waiter_id`, `waiter_name`, `status`, `items_count` (0), `opened_at`, `closed_at` y `closed_by` nulos |

- Zonas, mesas y elementos tienen FK a `restaurant_floors(tenant_id)`. `table_checks.table_id` **no** tiene FK: una mesa libre se puede
  quitar y su cuenta vieja conserva `table_name`.
- Índice único parcial `IX_table_checks_one_open_per_table` sobre `(tenant_id, table_id) WHERE status = 'Open'`.
- La clave lleva `tenant_id` porque el `id` lo pone el cliente: un `id` igual en otro tenant ni choca ni delata que existe.
- `items_count` no lo mueve nadie en esta rebanada; la 2 lo incrementa y `Release` ya lo respeta.
- `PosTenantDataPurger` suma las cinco tablas y `PosUserReferenceProbe` mira `waiter_id` y `closed_by`.

### Migraciones

| Migración | Contexto | `Up` | ¿Borra datos? |
| --- | --- | --- | --- |
| `AddRestaurantModuleKey` | Tenancy | Cambia `CK_tenant_modules_module_key` por uno que suma `'restaurant'` y conserva `'siigo'` | No: sólo amplía los valores permitidos |
| `AddRestaurantFloor` | Pos | Crea las cinco tablas y sus índices | No: sólo agrega |

El `Down` de la primera borra las filas `restaurant` y repone el CHECK; el de la segunda quita las tablas. Sólo corren en un rollback
manual. Las dos son compatibles con pods viejos mientras nadie tenga la capacidad: la versión anterior no sabe leer la clave
`restaurant`, así que **se prende después de terminar el rollout**.

### Concurrencia

El orden de candados es siempre salón → cuenta.

| Operación | Candado | Qué cierra |
| --- | --- | --- |
| `PUT /layout` | `FOR UPDATE` de `restaurant_floors`; compara la versión ya bloqueada | Dos guardados a la vez, y quitar una mesa mientras se abre su cuenta |
| Primer `PUT` a la vez | `PK_restaurant_floors` → 412 | Todavía no hay fila que bloquear |
| `POST /checks` | `FOR SHARE` de `restaurant_floors` | Que la mesa desaparezca; dos aperturas no se esperan entre sí |
| `POST …/move` | `FOR SHARE` del salón y `FOR UPDATE` de la cuenta | Lo mismo, y mover contra liberar |
| `POST …/release` | `FOR UPDATE` de la cuenta | Liberar contra mover, y contra el consumo de la rebanada 2 |

**Mesa ocupada.** El handler consulta antes, y el índice parcial decide la carrera: `PosUnitOfWork` traduce el 23505 de
`IX_table_checks_one_open_per_table` a `restaurant.table.occupied`, por nombre de índice.

**Idempotencia por `id`.** La repetición se mira **antes** que la mesa ocupada; si no, un reintento de red recibiría `occupied` por su
propia cuenta. Es repetición si coinciden `OpenedTableId` y el mesero: responde 200 con la cuenta como esté hoy (movida o liberada). Si
no coinciden, `restaurant.check.id_conflict`. `guestCount` no se compara. Si el guardado choca, el handler hace `ResetAsync`, relee una
vez por `id` y sólo si no hay repetición deja salir el error, como `CreatePosSale`.

Abrir, mover o liberar no sube la versión del salón: un mesero no le tumba el guardado a quien lo está armando.

### Aplicación y API

Handlers `GetFloor`, `ReplaceFloorLayout`, `OpenTableCheck`, `MoveTableCheck` y `ReleaseTableCheck` en
`Modules.Pos.Application/Restaurant`. Cada uno revalida tenant y permiso con `PosAuthorization` antes de leer. Mesero y nombre salen de
`PosCashierResolver` e `IPosCashierLookup` (nunca el correo). Los endpoints van en `RestaurantEndpoints.cs`, mapeados en `Program.cs`
después de `MapPosEndpoints()`.

**Auditoría,** por `IPosAuditPublisher` en la misma transacción: `restaurant.layout.updated` (recurso `restaurant_floor`),
`restaurant.check.opened`, `restaurant.check.moved` y `restaurant.check.released` (recurso `table_check`). Una repetición o un guardado
sin cambios no audita.

## Decisiones tomadas

El contrato aprobado no se desvía. Esto es lo que no definía. Salvo que la fila diga otra cosa, la fuente es el agente, 2026-12-30.

| # | Qué | Alternativa | Cómo se deshace | Fuente |
| --- | --- | --- | --- | --- |
| D-1 | Enums por nombre en inglés, con los cuatro pisos del prototipo | Texto libre para el piso | Sumar un valor no pide migración: se guarda como texto | Prototipo; convención de enums del repo |
| D-2 | Geometría propia en Pos | Compartir la de WMS en BuildingBlocks | Extraerla cuando haya un tercer uso | WMS mide desde la esquina y Pos desde el centro; un módulo no referencia al otro |
| D-3 | Redondear a milímetro y centésima de grado antes de validar | Rechazar más decimales | Quitar la normalización | Precedente `WarehouseLayout` |
| D-4 | El cliente genera el `id` de cada pieza y es único en todo el cuerpo | Que el backend lo asigne | Aceptar `id` nulo en piezas nuevas | El error tiene que poder nombrar una pieza que aún no existe |
| D-5 | Sin salón guardado, `GET` da `version: 0` e `If-Match: "0"` crea | Sembrar la fila al prender la capacidad | Sembrarla; el contrato no cambia | Evita escribir en un `GET` |
| D-6 | `PUT` responde el salón entero | 204 | Ignorar el cuerpo | «Una colección que se edita vuelve entera» (`CLAUDE.md`) |
| D-7 | Un `PUT` idéntico es 200, sin versión ni auditoría nuevas | Subir la versión siempre | Quitar la comparación | Precedente WMS |
| D-8 | Paredes, puertas y ventanas se asoman hasta 0,20 m; lo demás, 1 mm | 0,20 m para todo, como el prototipo | Cambiar una constante | CA-8: una mesa 15 cm por fuera sí está fuera del local |
| D-9 | La mesa redonda choca como rectángulo | Círculo exacto | Sumar círculo contra rectángulo; sólo acepta más | Prototipo: el editor y el backend dicen lo mismo |
| D-10 | Con zonas encimadas gana la última de la lista | La más pequeña | Cambiar `ZoneOf`; no se guarda | Prototipo, `zoneOf` |
| D-11 | Los elementos no se comparan entre sí | Compararlos, como el prototipo | Ampliar el filtro | La tarjeta sólo nombra «una mesa que se cruza» |
| D-12 | `overlap` suma `otherId` | Sólo `id` | Quitar el dato | El recorrido de la necesidad avisa «se cruza con Mesa 9» |
| D-13 | `guestCount` de 1 a 99, sin atarlo a los puestos | Limitarlo a `seats` | Cambiar el validador | Se arriman sillas; el contrato no lo limita |
| D-14 | Códigos auxiliares `restaurant.table.not_found`, `restaurant.check.not_found`, `.id_conflict` y `.closed` | Reusar `validation.failed` | Son aditivos | Espejo de `/pos`; `closed` ya está en la rebanada 2 |
| D-15 | `restaurant.kitchen.operate` se declara ya, sin ruta que lo use | Crear «Cocina» en la rebanada 3 | Quitar permiso y rol antes de desplegar | Una plantilla se siembra una sola vez: un rol vacío quedaría vacío en los tenants ya creados. El permiso es el del contrato de la rebanada 3 |
| D-16 | Mesero y Cocina no llevan `SupportPermissions.TaskUse` | Sumarlo, como en Cajero | Editar el rol en la consola | Con un permiso de otro módulo el rol sería asignable con `restaurant` apagada |
| D-17 | Categoría de permisos `"Pos"` | Categoría «Restaurante» | Cambiar el texto y la etiqueta | El código vive en Pos y el frontend ya traduce esa categoría |
| D-18 | Sin total en el resumen de la cuenta | Un total en cero | Sumar el campo | No hay consumo hasta la rebanada 2 |
| D-19 | Sin índice único de nombre de mesa | Índice sobre `lower(name)` | Crearlo | Intercambiar dos nombres en un `PUT` chocaría a mitad del guardado; el salón se valida entero bajo candado |
| D-20 | Topes: local de 2 a 100 m, 30 zonas, 200 mesas y 300 elementos | Sin topes | Cambiar constantes | Acotan el cruce, que es cuadrático |
| D-21 | Cualquier mesero mueve o libera cualquier cuenta | Sólo quien la abrió | Comparar `WaiterId` en el handler | El contrato pide un solo permiso |
| D-22 | La cuenta abierta conserva el nombre de mesa de cuando se abrió o movió: renombrar la mesa con un `PUT` no lo cambia. La rebanada 2 debe refrescarlo si imprime comandas | Actualizar las cuentas abiertas al guardar el salón | Refrescar `table_name` en `PUT /layout` | `TableCheck.Open` y `MoveTo` |

**Decisiones pendientes del owner:** ninguna.

## Riesgos

`Risk:` medio.

- Las pruebas no corren en esta tarjeta: SAT, los candados y la traducción de índices quedan sin verificar hasta el gate de noche. Son
  lo primero que hay que mirar en su reporte.
- Cambia `tests/ArchitectureTests/` (listas de roles y permisos). Es el aviso «Requiere autorización del owner» de
  `test-feature.ps1`: se registra en el comentario de cierre y no frena el merge.
- El editor 3D (rebanadas 7 y 8) debe usar los márgenes de D-8; el prototipo es más laxo con las mesas.
