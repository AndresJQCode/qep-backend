# Siigo: HTTP dentro del candado del pedido y sellado guardado con el token del request — diseño

Rama: `fix/siigo-stamp-token-and-lock`. Tarjeta `[backend]` <https://trello.com/c/eH2910Lp>. Spec de una tarjeta de revisión:
plan cerrado, sin código de producción.

**Pedido literal (texto de la tarjeta):**

> [backend] Siigo: HTTP dentro del candado del pedido y StampSiigoInvoice con el token del request. Origen: resto de https://trello.com/c/FkqFi9Tl (caso 4a y un hallazgo del spec), 2026-12-11. Severidad media; verificar en el código.
> 1. `EnsureCustomerAsync` de Siigo y el sellado y la anulación mantienen el candado por pedido (advisory lock) durante la llamada HTTP a Siigo. Hoy es intencional en el módulo (ver `.claude/rules/siigo.md`): evaluar si se puede sacar el HTTP del candado sin perder la exclusión, o documentar por qué no.
> 2. `StampSiigoInvoice` (~l. 85-86) guarda el sellado de la DIAN con el token del request: mismo defecto del caso 2 ya corregido en `IssueSiigoInvoice` (guardado tras un 2xx de Siigo con `CancellationToken.None`).
> Lo que NO es defecto (descartado en el spec, no reabrir): `LinkShopifyStore` y `TransitionPurchaseOrder`.
> Spec de referencia: docs/superpowers/specs/2026-12-11-external-effects-after-commit-design.md en develop.

## Verificación en el código

| Punto | ¿Real? | Evidencia |
| --- | --- | --- |
| 1a. `EnsureCustomerAsync` con el candado | **Sí, y lo necesita** | `IssueSiigoInvoice.cs`: `PrepareAsync` (l. 116-143) abre la transacción, toma `LockOrderAsync` (l. 120) y, en `BuildNewAsync`, llama a `EnsureCustomerAsync` (l. 205), que hace `FindCustomerAsync` y `CreateCustomerAsync` (l. 232-245) antes de insertar las filas `Pending` con su reclamo (`BeginSend`, l. 221) y del commit (l. 141). `POST /v1/customers` **no lleva `Idempotency-Key`** (`ISiigoApi.cs`, l. 165-166; la clave sólo existe en `CreateInvoiceAsync`, l. 168-171). El candado es lo único que impide que dos emisiones del mismo pedido creen dos clientes en Siigo: la segunda espera, encuentra la fila `Pending` en envío y va por `ResumeAsync`, que no toca el cliente (l. 145-178). |
| 1b. Sellado con el candado | **Sí, y lo necesita** | `StampSiigoInvoice.cs`: transacción y `LockOrderAsync` (l. 47-49), `StampInvoiceAsync` (l. 63) y, en un rechazo sin errores, `GetStampErrorsAsync` (l. 77), todo antes del commit (l. 86). El doc de la clase lo dice: «con el candado del pedido, para no estampar dos veces a la vez» (l. 21-22). Lo que hace que el segundo sellado no salga es que, al tomar el candado, ve la fila ya `Stamped` y `CanStamp` es falso (`SiigoInvoice.cs`, l. 110) → 422 `siigo.invoice.state_invalid` (l. 55-59). No hay columna ni reclamo del sellado en `siigo.invoices`. |
| 1c. Anulación con el candado | **Sí, por diseño** | `ConfirmSiigoAnnulment.cs`: transacción y `LockOrderAsync` (l. 70-72), consulta de la tanda abierta (l. 85-88) y `GetInvoiceAsync` por cada factura viva (l. 159) antes de `MarkAnnulled`, `SaveChangesAsync` y el commit (l. 94-96). Sólo son lecturas, pero lo que deciden (pasar a `Annulled` y soltar el pedido) se escribe con el candado: entre leer y guardar no puede colarse una emisión, una resolución ni otro sellado del mismo pedido. |
| 2. `StampSiigoInvoiceHandler` guarda con el token del request | **Sí** | `StampSiigoInvoice.cs` l. 85-86: `SaveChangesAsync(cancellationToken)` y `transaction.CommitAsync(cancellationToken)` después de que Siigo contestó. Si el request se cancela entre la respuesta y el guardado, la DIAN ya aceptó (o rechazó) y la fila queda `Created`: la pantalla ofrece «Enviar a la DIAN» de una factura que ya está ante la DIAN. `IssueSiigoInvoiceHandler` ya corrigió lo mismo (`ApplyAsync`, l. 317-322; guardado ajustado, l. 306-307; commits `fd77e785a` y `c56fd59e6`). |

## 1. Qué y por qué

Lo que la DIAN ya contestó no se deshace. Hoy, si la persona cierra la pestaña o el request se corta justo después de que Siigo
responde el sellado, la respuesta se pierde: la fila sigue `Created` aunque la factura ya esté aceptada o rechazada ante la DIAN.
Es el mismo defecto que ya se corrigió en la emisión. Por otro lado, la tarjeta pide evaluar si el HTTP a Siigo puede salir del
candado por pedido. La verificación dice que no sin un cambio de arquitectura: en la emisión, el candado es lo único que evita
crear dos clientes en Siigo (su `POST` no es idempotente), y en el sellado es lo único que evita mandar dos veces a la DIAN. Esta
rama arregla el punto 2 y deja escrito, con pruebas que lo fijan, por qué el punto 1 se queda como está.

**Criterios de aceptación**

- **CA1.** El HTTP de `EnsureCustomerAsync`, del sellado y de la anulación **sigue dentro del candado del pedido**. El motivo
  queda escrito en el código (doc de `ISiigoUnitOfWork.LockOrderAsync` y comentario en cada uno de los tres handlers) y como regla
  en `.claude/rules/siigo.md`, con el costo que se acepta.
- **CA2.** Si la DIAN acepta el sellado y el token del llamador se cancela después de la respuesta, la fila queda guardada y
  confirmada `Stamped` con su CUFE.
- **CA3.** Si la DIAN rechaza el sellado (con errores en la respuesta) y el token del llamador se cancela después de la respuesta,
  la fila queda guardada y confirmada `StampRejected` con el código y el detalle del rechazo.
- **CA4.** Dos sellados a la vez de la misma factura llaman **una sola vez** a `POST /v1/invoices/{id}/stamp`; el segundo
  responde 422 `siigo.invoice.state_invalid`. Dos emisiones a la vez de un pedido cuyo cliente no existe en Siigo hacen **un solo**
  `POST /v1/customers`. Estas dos pruebas fijan la exclusión del punto 1: fallan si alguien saca el HTTP del candado.
- **CA5.** Sin cambio de contrato HTTP, sin migración y sin cambio en `tests/ArchitectureTests/`.

Prototipo: ninguno
Necesidad: ninguna
Evidencia: ninguna — los criterios se cubren con pruebas unitarias y de integración; no hay pantalla nueva ni contrato nuevo.

Risk: bajo. El cambio de producción es el token de dos llamadas del sellado; lo demás es documentación y pruebas.

## 2. Diseño

### Punto 2 — el sellado guarda lo que la DIAN contestó aunque el llamador se detenga

- **Capa:** Application (`StampSiigoInvoiceHandler`). Sin migración y sin contrato nuevo.
- **Cambio:** `SaveChangesAsync` y `transaction.CommitAsync` de l. 85-86 van con `CancellationToken.None`, con un comentario que
  cite la regla del módulo («todo guardado que registra una respuesta de Siigo ya recibida va con `CancellationToken.None`»,
  `siigo.md`) y este spec. Es lo mismo que hizo `ApplyAsync` en la emisión.
- **Lo que sigue con el token del llamador:** la autorización, la validación, `BeginTransactionAsync`, `LockOrderAsync`, la lectura
  de las filas, las credenciales, `StampInvoiceAsync` y `GetStampErrorsAsync`. Las llamadas a Siigo siguen cancelables, como en la
  emisión (spec de referencia, § Atajos: «la llamada … a Siigo sigue cancelable»). Si la cancelación llega durante
  `GetStampErrorsAsync`, la fila no cambia: la DIAN rechazó, así que reintentar «Enviar a la DIAN» no duplica nada (`CanStamp`
  acepta `Created` y `StampRejected`). El caso que importa, la aceptación, no hace esa segunda llamada.
- **Lo que va después del commit no cambia:** `SiigoSavedInvoice.ToDtoAsync` ya trata la cancelación del llamador como tal
  (`catch … when (!cancellationToken.IsCancellationRequested)`, `SiigoSavedInvoice.cs` l. 34): si el request se canceló, la
  respuesta no llega, pero el sellado ya quedó guardado.

### Punto 1 — el HTTP se queda dentro del candado (decisión con evidencia)

**Decisión:** no se saca. Se documenta y se fija con dos pruebas de integración (CA4). No cambia el contrato HTTP ni la arquitectura.

**Por qué no, en cada handler:**

- **Emisión (`EnsureCustomerAsync`).** `POST /v1/customers` no es idempotente. Sacarlo del candado obliga a partir `PrepareAsync`
  en dos tramos con el candado y a guardar una **intención** antes del HTTP. La única intención que ya existe es la fila `Pending`
  con su reclamo. Insertarla antes de crear el cliente cambia lo que ve la persona: un cliente rechazado por Siigo
  (`invalid_type`, `siigo.md`) dejaría una fila en el pedido, cuando hoy no deja ninguna (la transacción hace rollback). Además,
  `ResumeAsync` reenviaría esa fila sin cliente. Habría que agregar un estado o un camino de descarte para esas filas, cambiar cómo
  `SiigoBatchItemInvoker` traduce el fallo del ítem y volver a decidir qué hace la lista con ellas. Eso es un cambio de contrato
  (filas y códigos nuevos en la lista y en los ítems de las tandas) y de arquitectura, para una tarjeta de severidad media.
- **Sellado.** Sin el candado, dos «Enviar a la DIAN» a la vez leen la fila `Created` y llaman dos veces a la DIAN. Qué hace Siigo
  con un segundo sellado en vuelo no está documentado ni probado en el repo. Para sacarlo haría falta un reclamo persistido del
  sellado: una columna nueva en `siigo.invoices` (migración), métodos de dominio para tomarlo y soltarlo, y su vencimiento si el
  proceso muere, como `SendLease` y `RecoverInterruptedSend` en la emisión. Es arquitectura nueva para un documento legal.
- **Anulación.** Sólo hace lecturas, así que técnicamente se podría leer fuera y volver a tomar el candado para comprobar que las
  filas vivas no cambiaron. Pero lo que protege el candado es la decisión completa: que entre la lectura y el guardado no se cuele
  una emisión, una resolución o un sellado, y que la consulta de la tanda abierta (l. 85-88) siga siendo válida al guardar. Se
  mantiene la regla única del módulo: **lo que decide sobre un documento legal del pedido corre entero con el candado**.

**Costo que se acepta (queda escrito en la regla):**

- Mientras dura el HTTP, una conexión del pool queda ocupada con una transacción abierta. Cada llamada tiene su plazo
  (`SiigoApiClient.DefaultTimeout`, 30 s, l. 35-37), y el `/auth` previo, si hace falta, tiene el mismo plazo.
- Otra operación sobre el **mismo pedido** (emisión, sellado, resolución, anulación) espera el candado. La espera de
  `pg_advisory_xact_lock` está sujeta al plazo de comando por defecto de Npgsql (30 s): en `src/` no se configura ningún
  `CommandTimeout` para Siigo ni en las cadenas de conexión. Una espera más larga que eso falla. No se probó y no se cambia aquí:
  necesita dos operaciones simultáneas sobre el mismo pedido con Siigo lento, y no deja datos incorrectos.
- Pedidos distintos no compiten: la clave del candado es el id del pedido (`SiigoInvoiceLock.Key`).

### Alternativas descartadas

- **Sacar `EnsureCustomerAsync` con la fila `Pending` como intención.** Cambia el contrato de la lista y de los ítems (ver arriba)
  y deja filas que `ResumeAsync` reenviaría sin cliente.
- **Reclamo persistido del sellado (`stamping_since`).** Columna, migración, dominio y vencimiento nuevos, para cambiar sólo cuánto
  tiempo se ocupa una conexión. Sin datos incorrectos que corregir, no se justifica en esta tarjeta.
- **Leer la anulación fuera del candado y volver a tomarlo para comprobar.** Dos tramos y una comparación de filas a cambio de
  liberar la conexión unos segundos. Rompe la regla única del módulo.
- **`CancellationToken.None` en todo el handler de sellado.** Haría no cancelable la llamada a Siigo y la espera del candado. Lo
  prohíbe el precedente: `None` va **sólo** en lo que registra una respuesta ya recibida.
- **Subir el `CommandTimeout` de la espera del candado.** No está en la tarjeta, y cambia cuánto aguanta un request bloqueado. Si
  se quiere, va en otra tarjeta.

## 3. Código a imitar

| Pieza | Archivo del repo que hace lo mismo |
| --- | --- |
| Guardar con `None` lo que Siigo ya contestó | `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/IssueSiigoInvoice.cs` (`ApplyAsync`, l. 317-322: comentario y `var cancellationToken = CancellationToken.None;`; guardado ajustado, l. 306-307) |
| Prueba «guardado aunque el llamador se detenga» | `tests/Modules/Siigo/Modules.Siigo.UnitTests/IssueSiigoInvoiceHandlerTests.cs` (`AnInvoiceSiigoCreatedIsSavedEvenIfTheCallerIsStopping` y `ARejectionOrATimeoutIsSavedEvenIfTheCallerIsStopping`, desde l. 437; `ApiProxy.OnCall` l. 900-920; `FakeUnitOfWork` que lanza con el token cancelado, l. 851-873) |
| Armar el handler de sellado en una prueba unitaria | `tests/Modules/Siigo/Modules.Siigo.UnitTests/SiigoSavedInvoiceQueueReadTests.cs` (`Harness.Stamp`, l. 189-201; `StampingApi`, l. 395-405; dobles privados por archivo) |
| Carrera de dos emisiones contra la base | `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoInvoiceApiTests.cs` (`TwoConcurrentIssuesCreateOneInvoice`, l. 207-232: respuesta del doble con `Thread.Sleep(1500)` y `Task.WhenAll`) |
| Cliente inexistente y conteo de `POST /v1/customers` | mismo archivo, `AMissingCustomerIsCreatedBeforeTheInvoiceAndAnExistingOneIsNot` (l. 235-258) |
| Sellado por la API de punta a punta | mismo archivo, `StampRetryMovesCreatedToStamped` (l. 545-558) |
| Regla de `None` en `siigo.md` | `.claude/rules/siigo.md`, l. 228-230 («Todo guardado que registra una respuesta de Siigo ya recibida va con `CancellationToken.None`») |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (ningún código de error nuevo: `siigo.invoice.state_invalid`
  ya existe); conventional commits con los trailers `Session:` y `Co-Authored-By:`; comprobar la rama antes de cada commit.
- `CLAUDE.md` § Convenciones: ningún status HTTP a mano; el mapeo sigue en `ApiExceptionHandler`.
- `CLAUDE.md` § Gotchas: editar los `.cs` con la herramienta de edición, nunca con `Set-Content`; en un worktree, rutas absolutas
  y `git status --short` también en el checkout principal después de cada tarea.
- `CLAUDE.md` § Verificación y `CLAUDE.md` del workspace § Presupuesto de pruebas: el implementador corre las unitarias y la
  integración **filtrada por nombre** (`--filter "FullyQualifiedName~TwoConcurrentStamps"`, etc.) y nunca el gate; nunca dos
  corridas de integración a la vez; en Windows, `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `.claude/rules/siigo.md`: todo guardado que registra una respuesta de Siigo va con `CancellationToken.None`; el candado por
  pedido y la clave de idempotencia evitan duplicados; ninguna prueba ni seed prende `send_to_dian`; `FakeSiigoApi` es el único
  Siigo de las pruebas; `SiigoTimeoutBudgetTests` no cambia (no se toca ningún plazo).
- `.claude/rules/pruebas-y-entorno-local.md`: el harness de integración de Siigo (`RentAsync`, `ArrangeAsync`, `FakeSiigoApi`).
- `CLAUDE.md` § estado: `docs/estado.md` no se toca en la rama.

## 5. Archivos

- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/StampSiigoInvoice.cs` — `SaveChangesAsync` y `CommitAsync` con
  `CancellationToken.None` y su comentario; el doc de la clase dice además por qué el HTTP va con el candado (CA1).
- `src/Modules/Siigo/Modules.Siigo.Application/ISiigoUnitOfWork.cs` — el doc de `LockOrderAsync` deja de decir sólo «serializa
  dos Generar factura»: nombra las cuatro operaciones que lo toman (emisión, sellado, resolución, anulación), por qué el HTTP de
  tres de ellas va adentro y el costo aceptado.
- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/IssueSiigoInvoice.cs` — sólo comentario en `EnsureCustomerAsync`:
  `POST /v1/customers` no lleva `Idempotency-Key`, y el candado es lo que evita crear dos clientes.
- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/ConfirmSiigoAnnulment.cs` — sólo comentario en `AnnulAsync` o junto a
  `LockOrderAsync`: las lecturas van con el candado porque lo que deciden se guarda con él.
- `tests/Modules/Siigo/Modules.Siigo.UnitTests/StampSiigoInvoiceHandlerTests.cs` — **nuevo**: CA2 y CA3, con sus dobles privados
  (API de sellado que cancela al responder y unidad de trabajo que lanza con el token cancelado en `SaveChangesAsync` y en
  `CommitAsync`).
- `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoInvoiceApiTests.cs` — dos pruebas nuevas de CA4.
- `.claude/rules/siigo.md` — la regla del candado con el HTTP adentro (motivo y costo) y la mención de `StampSiigoInvoiceHandler`
  en la regla de `CancellationToken.None`.

## 6. Pasos

Un solo bloque y un solo implementador. Cada paso es su propio commit (conventional commits en inglés, con los trailers). En RED se
espera fallo de aserción, o de compilación si la prueba nombra algo que no existe. La evidencia es la salida literal.

- **Paso 1 (CA2, CA3).** Pruebas primero, en `StampSiigoInvoiceHandlerTests` (nuevo):
  - `ADianAcceptanceIsSavedEvenIfTheCallerIsStopping`: fila `Created` con id de Siigo. La API de sellado cancela el
    `CancellationTokenSource` del llamador y responde `SiigoStampOutcome.Stamped("cufe-1")`. La unidad de trabajo lanza
    `OperationCanceledException` si recibe un token cancelado, en `SaveChangesAsync` y en `CommitAsync` (como EF y Npgsql), y anota
    el estado de la fila en cada guardado y cuántos commits hubo. Afirma que un guardado vio la fila `Stamped` con CUFE `cufe-1` y
    que hubo un commit. Los dobles de después del commit (tanda, pedido) ignoran el token, como los de
    `SiigoSavedInvoiceQueueReadTests`, así que también afirma que la respuesta trae `Stamped`.
  - `ADianRejectionIsSavedEvenIfTheCallerIsStopping`: igual, con `SiigoStampOutcome.Rejected` y un error `stamp_rejected` (el código
    de `Fixtures/stamp-errors.json`). Afirma que un guardado vio la fila `StampRejected` con `ErrorCode` `stamp_rejected`, y que
    hubo un commit.

  RED esperado: las dos lanzan `OperationCanceledException` desde `SaveChangesAsync` (fallo de la prueba, no de compilación).
  Cambio: `SaveChangesAsync(CancellationToken.None)` y `CommitAsync(CancellationToken.None)` en `StampSiigoInvoiceHandler`, con el
  comentario. GREEN: las dos en verde, más `SiigoSavedInvoiceQueueReadTests` completo (también arma el handler).
  Commit: `fix(siigo): save the DIAN answer to a stamp even if the caller is stopping`.

- **Paso 2 (CA1, CA4).** Pruebas primero, de integración en `SiigoInvoiceApiTests`:
  - `TwoConcurrentStampsSendToTheDianOnce`: una factura del pedido ya creada (como `StampRetryMovesCreatedToStamped`). El doble
    responde `/v1/invoices/{id}/stamp` con `Thread.Sleep(1500)` y `Accepted`. Dos `POST …/stamp?kind=Order` con `Task.WhenAll`.
    Afirma que una respuesta es 200 `Stamped` y la otra 422 con `code` `siigo.invoice.state_invalid`, y que
    `world.Siigo.CallsTo("/v1/invoices/{id}/stamp")` es 1.
  - `TwoConcurrentIssuesCreateTheCustomerOnce`: el doble contesta `GET /v1/customers` vacío y `POST /v1/customers` con
    `Thread.Sleep(1500)` y el cliente creado (como `AMissingCustomerIsCreatedBeforeTheInvoiceAndAnExistingOneIsNot`). Dos emisiones
    con `Task.WhenAll` (como `TwoConcurrentIssuesCreateOneInvoice`). Afirma un solo `POST /v1/customers`, una sola llamada de
    factura y una fila en `siigo.invoices`.

  Son pruebas de caracterización: fijan un comportamiento que ya existe, así que pasan desde el inicio. **Evidencia RED:** se
  comenta temporalmente la línea `LockOrderAsync` del handler de cada prueba (sin commitear), se corre la prueba filtrada por
  nombre y se pega la salida (dos llamadas al sellado, dos `POST /v1/customers`). Se restaura la línea y `git diff` del handler
  queda vacío. GREEN: las dos en verde. Cambio del mismo paso: los comentarios de CA1 en `ISiigoUnitOfWork.LockOrderAsync`,
  `StampSiigoInvoiceHandler` (doc de la clase), `IssueSiigoInvoiceHandler.EnsureCustomerAsync` y `ConfirmSiigoAnnulmentHandler`.
  Commit: `test(siigo): pin the order lock around the Siigo calls of stamping and customer creation`.

- **Paso 3 (CA1).** Documentación en `.claude/rules/siigo.md`, en un commit `docs:`:
  - Una regla nueva: el HTTP de la emisión (cliente), del sellado y de la anulación va dentro del candado del pedido. El motivo
    (`POST /v1/customers` sin idempotencia; sellado sin reclamo persistido; la anulación decide y guarda con el candado), el costo
    aceptado (conexión ocupada hasta el plazo de cada llamada; otra operación del mismo pedido espera, con el plazo de comando de
    Npgsql) y las dos pruebas que lo fijan. Sacarlo es cambio de arquitectura y pide su propio spec.
  - En la regla existente de `CancellationToken.None` (l. 228-230), agregar `StampSiigoInvoiceHandler` (guardado y commit del
    sellado) junto a `IssueSiigoInvoiceHandler`.

  Commit: `docs(siigo): explain why the Siigo calls stay inside the order lock`.

Revisión del bloque. Al cerrar la rama (la sesión que cierra, no el implementador): `.\scripts\test-feature.ps1`.

**Cobertura:** CA1 → 2, 3 · CA2 → 1 · CA3 → 1 · CA4 → 2 · CA5 → todos (ningún paso toca endpoints, migraciones ni
`tests/ArchitectureTests/`; lo confirma el diff de la rama).

## 7. Atajos prohibidos

- `CancellationToken.None` en todo `StampSiigoInvoiceHandler`, o en `StampInvoiceAsync` / `GetStampErrorsAsync`. `None` va sólo en
  el guardado y el commit que registran la respuesta.
- Un `catch (OperationCanceledException)` alrededor del guardado que lo trague y devuelva la fila como si nada.
- Sacar el HTTP del candado «porque la tarjeta lo menciona», o cambiar `LockOrderAsync` por un candado en memoria
  (`SemaphoreSlim`, `ConcurrentDictionary`): con dos réplicas no protege nada.
- Tocar `SiigoApiClient`, sus plazos o el `CommandTimeout` de la base: no son de esta tarjeta.
- Pruebas que afirmen qué token recibió un método, o el orden de las llamadas internas. Se afirma lo que se ve: qué quedó guardado
  y confirmado, qué respondió la API y cuántas veces se llamó a Siigo (eso es un borde: se cuenta en `FakeSiigoApi`).
- Simular el repositorio o el dominio de Siigo en la integración: la carrera se prueba contra Postgres, con el harness del módulo.
- Un `Thread.Sleep` en la prueba, o `[Fact(Skip=…)]`, para provocar la carrera. La pausa va dentro de la respuesta del doble, como
  en `TwoConcurrentIssuesCreateOneInvoice`.
- Commitear la línea `LockOrderAsync` comentada que se usa para la evidencia RED del paso 2.
- Prender `send_to_dian` en una prueba o un seed.

## 8. Lo que queda al criterio del implementador

- La redacción de los comentarios y de la regla de `siigo.md`, siempre que digan el motivo, el costo y las pruebas que lo fijan.
- Si los dobles de `StampSiigoInvoiceHandlerTests` se copian de `SiigoSavedInvoiceQueueReadTests` o se escriben más chicos, en el
  mismo estilo (clases privadas por archivo y `DispatchProxy` para `ISiigoApi`).
- Cómo se arma la factura ya creada en `TwoConcurrentStampsSendToTheDianOnce` (con `IssueRowsThroughBatchAsync`, como
  `StampRetryMovesCreatedToStamped`, u otro helper del harness que ya exista).
- El valor exacto de la pausa del doble, mientras la carrera se dé y quede muy por debajo del plazo de comando de Npgsql (30 s).
