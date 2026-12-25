# 813 - Tope de pedidos de cambios por enlace de cotización de proyecto

Plan cerrado para implementar. Lo citado del código es de `develop` en `5477f6486`. Rama: `fix/project-client-response-cap-813`.

Rutas cortas: `Q.` = `src/Modules/Quotations/Modules.Quotations.`, `TU` = `tests/Modules/Quotations/Modules.Quotations.UnitTests`,
`TI` = `tests/Modules/Quotations/Modules.Quotations.IntegrationTests`.

## Qué y por qué

Pedido literal de la tarjeta (https://trello.com/c/OoizN6Bf):

> [backend] Deuda: tope de respuestas del cliente por enlace de cotización. Viene de https://trello.com/c/mEPm3NxV (792). Necesidad:
> https://trello.com/c/8WD1W2Sy.
>
> Pendiente: Pedir cambios deja el enlace abierto y el único freno es de 10 respuestas por minuto por IP, compartido con aprobar y rechazar.
> Quien tenga un enlace válido puede alternar textos distintos: cada uno agrega una fila de historial (hasta unos 2 KB), una auditoría, un
> evento y una campana al líder, y sube la versión de la cotización, así que al líder le pueden salir 412 al editarla —
> src/Modules/Quotations/Modules.Quotations.Application/PublicProjectClientResponse.cs (AttemptAsync) y src/Api/Program.cs
> (ProjectPublicApprove). No se hizo porque un tope por enlace agrega una respuesta que el contrato de la 792 no trae. Gravedad baja: exige un
> enlace válido y afecta a una sola cotización.
>
> Decisiones pendientes del owner: ninguna.

Criterios de aceptación:

- **CA-1** Un mismo enlace no puede registrar respuestas sin límite aunque cambie de IP; el tope y su código de respuesta quedan en el spec, en
  el README y en una prueba.
- **CA-2** Un cliente que comenta unas pocas veces no lo nota.
- **CA-3** Al llegar al tope no se escribe historial, evento, auditoría ni campana.
- **CA-4** Se revisa si request-changes de la prefactura pública (PublicProjectPreInvoices.cs) tiene el mismo caso, y se corrige igual o se dice
  por qué no aplica.

Escenarios: ninguno.
Prototipo: ninguno
Necesidad: https://trello.com/c/8WD1W2Sy
Evidencia: ninguna

## Diseño

Términos: ninguno nuevo. Se usan **Enlace de aprobación** y **Respuesta del cliente** del glosario.

### Lo verificado en el código

- Sólo pedir cambios se puede repetir. Rechazar cierra el enlace (`AttemptAsync` no llama `KeepOpenFor`) y aprobar también.
- `ProjectApprovalLink.KeepOpenFor` se llama en un solo sitio de `src`: al registrar un pedido de cambios.
- La cotización y el enlace se guardan en el mismo `SaveChangesAsync`, y `quotations.version` es token de concurrencia. Si dos peticiones chocan,
  la que pierde no guarda nada, tampoco en el enlace. `IsOpenFor` exige además que la versión del enlace sea la de la cotización, así que un
  enlace leído antes que otra respuesta nunca pasa por abierto.
- Una fila de `quotation_history` no dice por qué enlace llegó.
- La campana sale sólo del evento `client-responded.v1`: sin evento no hay campana.
- `ApiExceptionHandler` mapea por el tipo: `ResourceConflictException` es 409 con su `code`. La ruta ya declara 409. No hay prueba de OpenAPI ni
  lista cerrada de códigos que actualizar.
- `project_approval_links` no tiene lectores en SQL crudo ni `FromSql`. En `src` sólo la nombra `QuotationsTenantDataPurger`, que borra por tabla.
- `qep-frontend` (`develop`) todavía no llama `request-changes` de la cotización (793). `describePublicLinkFailure` cierra la página sólo con
  409 y `quotation.approval.closed`; otro 409 es un «intenta de nuevo» que la deja abierta, y un 429 es «espera un momento».

### Piezas

| Pieza | Capa y patrón | Qué hace |
| --- | --- | --- |
| `ProjectApprovalLink.ChangeRequestCount`, `MaxChangeRequests`, `HasRoomForChanges()` | Domain | Contar y decidir el tope |
| `ProjectApprovalLink.KeepOpenFor` (cambia) | Domain | Suma uno al mover el enlace; sin cupo lanza |
| `project_approval_links.change_request_count` | Infrastructure, migración aditiva | El contador durable |
| `ProjectErrors.ApprovalChangesLimitReached` | Domain, código de contrato | `quotation.approval.changes_limit_reached` |
| `PublicProjectClientResponses.AttemptAsync` (cambia) | Application | El 409 antes de escribir |

```csharp
// ProjectApprovalLink
public const int MaxChangeRequests = 20;
public int ChangeRequestCount { get; private set; }
public bool HasRoomForChanges() => ChangeRequestCount < MaxChangeRequests;   // método: EF no lo mapea
public void KeepOpenFor(Quotation quotation);   // sin cupo: InvalidOperationException, sin tocar nada; con cupo: versión nueva y +1

// ProjectErrors
public const string ApprovalChangesLimitReached = "quotation.approval.changes_limit_reached";

// PublicProjectClientResponses
private static ResourceConflictException ChangesLimitReached() =>
    new(ProjectErrors.ApprovalChangesLimitReached, "Este enlace ya recibió el máximo de pedidos de cambios. Escríbele a la empresa.");
```

### Orden de `AttemptAsync`

1. El enlace: 404 `quotation.approval.not_found`.
2. Rechaza otra vez por el enlace que rechazó: 200 con lo guardado.
3. Cerrado o vencido: 409 `quotation.approval.closed`.
4. El validador: 422.
5. Repite el comentario vigente: 200 con lo guardado; no escribe ni cuenta.
6. **Nuevo.** Pide cambios y `!link.HasRoomForChanges()`: 409 `quotation.approval.changes_limit_reached`. Va antes de
   `RecordProjectClientResponse`: no queda nada pendiente en el contexto.
7. Registra, `KeepOpenFor` (que cuenta), historial, evento, auditoría y un solo guardado.

El paso 6 va después del 5 para que un doble clic en el pedido 20 reciba su 200 y no un error sobre algo que sí quedó.

### Contrato final

`POST /api/v1/public/projects/{tenantSlug}/quotation/request-changes`, mismo cuerpo y mismo 200. Se agrega un error:

| Con el tope alcanzado | Respuesta |
| --- | --- |
| `request-changes` con un texto distinto | 409 `quotation.approval.changes_limit_reached`; no escribe nada |
| `request-changes` con el texto vigente | 200 con lo guardado |
| `request-changes` sin texto o demasiado largo | 422 `validation.failed` en `comment` |
| `lookup` y `preview` | Igual que antes: `state: "Open"` y la última respuesta |
| `approve` y `reject` | Igual que antes: el cliente todavía puede decidir |
| Enlace nuevo por reenvío | Empieza en cero; el viejo es 409 `quotation.approval.closed` |

Un enlace escribe entonces, a lo sumo, 20 pedidos de cambios y una respuesta final. Sólo el equipo emite un enlace nuevo. El límite de 10 por
minuto por IP sigue igual. Cada 409 deja su fila en `platform.request_failures`, como hoy el de `closed` y el 422; no es ninguno de los
efectos de CA-3 y no cambia.

### Concurrencia y reintentos

El contador no necesita token propio: se escribe en la transacción que sube `quotations.version`. Dos textos distintos por el lugar 20: uno
guarda; el otro choca, `RetryOnCollisionAsync` descarta lo pendiente y relee, encuentra 20 y responde el 409 del tope sin escribir. Un choque
no gasta cupo. Tres choques seguidos con el enlace abierto siguen siendo 412 `concurrency.conflict`.

### Migración y rollout

`AddApprovalLinkChangeRequestCount`, una sola, en Quotations. **Aditiva: el `Up` no borra ni pisa datos.** Agrega
`change_request_count integer NOT NULL DEFAULT 0`. Es un default constante: Postgres no reescribe la tabla. El `Down` quita la columna.

Con un pod viejo vivo: inserta enlaces sin nombrar la columna, y por eso el default se queda en la base; al actualizar, EF sólo escribe lo que
cambió, así que no pisa el contador. Los comentarios que él reciba no se cuentan. Los enlaces que ya existen empiezan en cero. Las dos cosas
sólo dan unos lugares de más.

### Prefactura pública (CA-4): no aplica

- Un enlace de prefactura acepta **una** respuesta. `ProjectPreInvoice.Respond` pasa a `ChangesRequested`, que no es `IsOpen`;
  `PreInvoiceLinkStateOf` da `Answered` y `FindOpenAsync` responde 409 `projects.pre_invoice.closed` a la segunda, con el mismo texto u otro.
- El reintento ante un choque vuelve a pasar por `FindOpenAsync`: tampoco deja dos.
- No hay bucle de reenvíos: `CanSendPreInvoice` exige una abierta, así que la respondida no se reenvía. Para otro enlace el equipo tiene que
  generar otra prefactura y enviarla; el cliente no puede provocarlo.
- Ya lo cuidan `TheAnswerOfTheCustomerStaysReadable` (`ProjectPreInvoiceLinkStateTests`, con `ChangesRequested`),
  `TheErrorsComeInTheOrderOfTheContract` (`PublicProjectPreInvoiceHandlerTests`) y `AnsweringTwiceIs409` (`PublicProjectPreInvoiceApiTests`).
  No se toca nada de Projects.

### Desviaciones del contrato

1. **409 `quotation.approval.changes_limit_reached`** en `request-changes`: el contrato de la 792 no lo trae. El frontend 793
   (https://trello.com/c/yCDpqie1) necesita su texto; sin él la página dice «intenta de nuevo» y sigue abierta para aprobar o rechazar.

### Decisiones tomadas

Decisión tomada: el tope es de 20 pedidos de cambios por enlace, constante del dominio como `CommentMaxLength`; alternativa: 10, que un cliente que escribe un mensaje por detalle sí puede notar; se deshace con: cambiar `MaxChangeRequests`.

Decisión tomada: se cuenta en una columna del enlace; alternativa: contar filas de `quotation_history`, que no dicen el enlace y harían que reenviar no diera cupo nuevo; se deshace con: el `Down` y quitar `HasRoomForChanges`.

Decisión tomada: responde 409 con código propio; alternativa: 429, que promete que esperar sirve y el frontend ya lo traduce así, o reutilizar `quotation.approval.closed`, que le cerraría la página a quien todavía puede aprobar; se deshace con: cambiar la excepción de `ChangesLimitReached`.

Decisión tomada: aprobar y rechazar no cuentan ni se frenan con el tope; alternativa: un tope para las tres, que dejaría al cliente sin poder decidir; se deshace con: mirar `HasRoomForChanges` también en esos caminos.

Decisión tomada: repetir el comentario vigente sigue siendo 200 en el tope y no gasta cupo; alternativa: 409 también al repetir; se deshace con: subir el paso 6 antes del 5.

Decisión tomada: reenviar da cupo nuevo; alternativa: un tope por cotización, que castiga una negociación larga que lleva el propio equipo; se deshace con: copiar el contador al emitir el enlace.

Decisión tomada: la página no dice cuántos pedidos quedan ni si se agotaron; alternativa: un campo en `PublicProjectQuotationDto` para ocultar el botón; se deshace con: agregar el campo desde `HasRoomForChanges()`.

### Descartadas

- **Camino corto:** bajar el límite por minuto o poner una partición por token en `RateLimiterPolicies`. Una ventana se renueva, así que nunca es
  un tope, y su cuenta no es durable: vive en memoria o en Valkey. Además el token va en el cuerpo, que el limitador no lee.
- Un `ExecuteUpdate` atómico del contador: contaría intentos que después chocan y se deshacen, fuera de la unidad de trabajo.
- Un token de concurrencia en el enlace: la versión de la cotización ya hace competir a las dos escrituras.

Risk: bajo. Agrega un 409 en una ruta pública y una columna con default; aprobar y rechazar no cambian. Lo delicado es contar en la misma
transacción de la versión, y lo cubre una carrera provocada.

## Código a imitar

| Pieza | Archivo |
| --- | --- |
| Tope como constante del dominio | `Q.Domain/ProjectClientResponse.cs` (`CommentMaxLength`) |
| Regla del enlace | `Q.Domain/ProjectApprovalLink.cs` (`IsOpenFor`, `KeepOpenFor`) |
| Columna con default | `Q.Infrastructure/Persistence/QuotationsDbContext.cs` (`ConfigureInbox`, `Attempts`) |
| Excepción de conflicto con su código | `Q.Application/PublicProjectApproval.cs` (`Closed`) |
| Prueba de la migración | `TI/ProjectQuotationsMigrationTests.cs` (`TheClientResponseMigrationOnlyAddsAColumnAndWidensTheHistory`) |
| Prueba del handler y choque en memoria | `TU/PublicProjectClientResponseHandlerTests.cs` (`World`, `Collide`, `CommentFromElsewhere`) |
| Prueba de la ruta y carrera provocada | `TI/PublicProjectClientResponseApiTests.cs` (`Race`, `Collisions.BeforeSave`) |

## Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal; el `Up` nunca borra datos; auditoría y outbox en la misma transacción; los `.cs` se editan con la
  herramienta de edición; el implementador no corre el gate; `docs/estado.md` sólo en `develop`.
- `.claude/rules/quotations-pos-catalog.md`: el enlace se cierra por la versión; el token y el texto del cliente no van a logs ni a errores.
- `.claude/rules/build-y-despliegue.md`: expand/contract; la migración se genera con el factory de diseño, sin `--startup-project`.
- `.claude/rules/pruebas-y-entorno-local.md`: se lee antes de escribir integración; Kiri con `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `.claude/rules/projects.md`: el enlace de la prefactura se decide sólo en `PreInvoiceLinkStateOf`; no se toca.

## Archivos

**Crear**

- `Q.Infrastructure/Persistence/Migrations/<fecha>_AddApprovalLinkChangeRequestCount.cs` y su `.Designer.cs`: la columna; generados.

**Modificar en `src`**

- `Q.Domain/ProjectApprovalLink.cs`: contador, tope, `HasRoomForChanges` y `KeepOpenFor`, con sus `<summary>`.
- `Q.Domain/ProjectErrors.cs`: el código nuevo, y nombrarlo (409) en el `<summary>` de la clase.
- `Q.Application/PublicProjectClientResponse.cs`: el paso 6 y `ChangesLimitReached`; el `<summary>` del servicio dice el orden nuevo.
- `Q.Infrastructure/Persistence/QuotationsDbContext.cs`: el mapeo de la columna.
- `Q.Infrastructure/Persistence/Migrations/QuotationsDbContextModelSnapshot.cs`: regenerado por `dotnet ef`, nunca a mano.

**Modificar en pruebas**

- `TU/ProjectApprovalLinkTests.cs`: el contador y el tope en el dominio.
- `TU/PublicProjectClientResponseHandlerTests.cs`: orden de errores, repetición, aprobar, rechazar y choques en el tope.
- `TI/ProjectQuotationsMigrationTests.cs`: la migración, y la columna nueva en la lista exacta de `TheApprovalLinksMigrationOnlyCreatesItsTable`.
- `TI/PublicProjectClientResponseApiTests.cs`: el tope por HTTP con varias IP, la carrera y el reenvío.

**Documentos**

- `README.md`, § «Cotización de proyecto (envío y aprobación del cliente)»: el tope en la fila de `request-changes`, el 409 en los errores y la
  migración en «Persistencia».
- `.claude/rules/quotations-pos-catalog.md`: en el punto de la 792, dónde se cuenta y qué no se frena.

No se tocan: `docs/estado.md`, `docs/glosario.md` (no hay término nuevo), `src/Api/Program.cs`, `PublicProjectQuotationEndpoints.cs` (ya declara
409) ni `src/Modules/Projects`.

## Pasos

Un solo bloque, un implementador. La prueba va primero. Un RED de compilación se evidencia con la salida del build, sin contenedores. El
implementador corre el build, las unitarias y la integración filtrada por nombre; el gate lo corre la sesión que cierra.

```powershell
dotnet test tests/Modules/Quotations/Modules.Quotations.UnitTests --filter "FullyQualifiedName~<Prueba>"
dotnet test tests/Modules/Quotations/Modules.Quotations.IntegrationTests --filter "FullyQualifiedName~<Prueba>" -e DOCKER_HOST=npipe://./pipe/kiri
```

1. **Contar en el enlace (CA-1).** Unitaria, `TU/ProjectApprovalLinkTests.cs`, `ALinkCountsItsChangeRequestsUpToTwenty`. Un enlace nuevo tiene
   `ChangeRequestCount` 0. Veinte veces, registrar un texto distinto y `KeepOpenFor`: antes de cada una `HasRoomForChanges()` es verdadero; al
   final el contador es 20, `HasRoomForChanges()` es falso e `IsOpenFor` sigue verdadero. Con otra respuesta registrada, `KeepOpenFor` lanza
   `InvalidOperationException` y ni el contador ni `QuotationVersion` cambian. Usa el literal 20, no la constante. RED: no compila. Cambio: las
   tres piezas del dominio.
2. **La columna.** Integración, `TI/ProjectQuotationsMigrationTests.cs`, `TheChangeRequestCountMigrationOnlyAddsACounterToTheLinks`, con
   `LastMigrationBeforeChangeRequestCount = "AddProjectClientResponse"`. Migra hasta ahí, siembra una cotización y un enlace, y migra al final:
   el enlace conserva todas sus columnas, la nueva es `integer`, no anulable y vale 0, y un `INSERT` que no la nombra (el pod viejo) también
   queda en 0. Volver a la migración anterior quita la columna y deja las filas. En `TheApprovalLinksMigrationOnlyCreatesItsTable` agrega
   `"change_request_count|integer|NO"` al final de la lista, porque esa prueba migra hasta la última. Cambio: el mapeo con
   `.HasColumnName("change_request_count").HasDefaultValue(0)` y la migración:

   ```powershell
   dotnet ef migrations add AddApprovalLinkChangeRequestCount --project src/Modules/Quotations/Modules.Quotations.Infrastructure --context QuotationsDbContext -o Persistence/Migrations
   ```

   Lee el `Up` generado: un solo `AddColumn` con `defaultValue: 0`. Si trae otra cosa, para y repórtalo.
   Commit de 1 y 2 juntos, porque la propiedad sin migración deja el modelo con cambios pendientes:
   `feat(quotations): count the change requests of an approval link (813)`.
3. **El tope en el caso de uso (CA-1, CA-2, CA-3).** Unitarias, `TU/PublicProjectClientResponseHandlerTests.cs`. RED: la petición 21 responde
   `InvalidOperationException` y no el conflicto. Cambio: el código en `ProjectErrors`, `ChangesLimitReached` y el paso 6.
   - `TheTwentyFirstChangeRequestIsRefusedAndWritesNothing`: veinte textos distintos responden `Open`; el 21 es `ResourceConflictException` con
     `quotation.approval.changes_limit_reached`. Siguen 20 filas de historial, 20 eventos, la misma versión y, en `lookup`, `Open` con el texto 20.
   - `AtTheLimitTheOtherErrorsKeepTheirOrder`: repetir el texto 20 con espacios de más responde lo guardado sin escribir; `"  "` es
     `ValidationException`; con el enlace revocado es `quotation.approval.closed`.
   - `AtTheLimitTheClientStillDecides`, con `approve` y `reject`: quedan `Approved` y `Rejected`.
   - `RepeatingAndCollidingDoNotSpendTheLimit`: el mismo texto dos veces deja el contador en 1; un pedido que choca dos veces y luego guarda
     suma uno solo.
4. **El último lugar (CA-1).** Unitaria, mismo archivo, `TheLastPlaceIsTakenOnce`: con 19 guardados y `Collide(1, CommentFromElsewhere)`, otro
   texto recibe el conflicto del tope; el contador queda en 20, la versión subió una vez y el historial de esta petición no se escribió. Pasa
   con el cambio del paso 3; si no, el tope se está decidiendo fuera del reintento.
   Commit de 3 y 4: `fix(quotations): cap the change requests of an approval link (813)`.
5. **De punta a punta.** Integración, `TI/PublicProjectClientResponseApiTests.cs`:
   - `ALinkTakesTwentyChangeRequestsWhateverTheIp`: veinte textos con un `PublicClient` nuevo cada cinco (cada uno trae otra IP) son 200; el 21,
     desde otra IP, es 409 `quotation.approval.changes_limit_reached` con `no-store`. La cotización guardada subió 20 versiones; hay 20
     `ClientChangesRequested`, 20 eventos (sin evento no hay campana) y 20 auditorías. Después, `approve` por el mismo enlace es 200.
   - `TwoCommentsForTheLastPlaceLeaveOne`, con `Race`: pone `change_request_count = 19` por SQL en ese enlace y `BeforeSave` deja entrar otro
     comentario. El que choca es 409 del tope, y quedan una versión más, un evento, una fila de historial y el contador en 20.
   - `ResendingGivesTheNewLinkItsOwnLimit`: con 20 puestos por SQL, reenviar; el token nuevo acepta un pedido y el viejo es 409
     `quotation.approval.closed`.

   Corren contra el cambio ya hecho; para el RED, corre la primera con el paso 6 de `AttemptAsync` comentado y guarda la salida (sale 500).
   Restáuralo antes de seguir. Commit: `test(quotations): cover the change request cap of a link over http (813)`.
6. **Documentos (CA-1, CA-4).** `README.md` y la regla, sin prueba: es texto. La regla dice que el tope vive en `ProjectApprovalLink`, que cuenta
   dentro del guardado que sube la versión, que no frena aprobar ni rechazar, y que la prefactura no lo necesita porque su enlace admite una sola
   respuesta. Commit: `docs(quotations): document the change request cap of an approval link (813)`.
7. **Cierre.** Una vez: las clases `PublicProjectClientResponseApiTests` y `ProjectQuotationsMigrationTests`, el proyecto `TU` completo y
   `dotnet build src/Api/Api.csproj` sin avisos nuevos. Reporta el `Up` revisado y la salida de `.\scripts\test-feature.ps1 -DryRun`.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 1, 3, 4, 5, 6 |
| CA-2 | 3, 5 |
| CA-3 | 3, 5 |
| CA-4 | «Prefactura pública» y 6 |

## Atajos prohibidos

- Resolverlo en el limitador, por IP o por token.
- Contar en memoria, o con una sentencia aparte del guardado de la cotización.
- Mirar el tope una sola vez, fuera de `AttemptAsync`: el reintento lo saltaría.
- Escribir el 20 en el handler, o decidir el tope ahí en vez de en `HasRoomForChanges()`.
- Atrapar la `InvalidOperationException` de `KeepOpenFor` para armar el 409.
- Responder 200 sin guardar al llegar al tope: el cliente creería que su mensaje llegó.
- Quitar el default de la columna o editar a mano el snapshot de EF.
- Probar la carrera sólo con `Task.WhenAll`: el orden se provoca.
- Subir el límite por minuto para que pasen las pruebas: se cambia de visitante.

## Lo que queda al criterio del implementador

- La redacción del mensaje del 409 (español, con tuteo, sin el texto del cliente), del README, de la regla y de los comentarios.
- Los ayudantes privados de las pruebas, como el que manda veinte textos distintos.
- Dónde va el paso 6 dentro de `AttemptAsync`, mientras quede entre la repetición y `RecordProjectClientResponse`.
