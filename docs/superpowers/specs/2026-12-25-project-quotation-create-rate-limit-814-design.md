# 814 - Cotización de proyecto: tope de altas y copias por usuario

Plan cerrado para implementar. Lo citado del código es de `develop` en `22dc7ed42`. Rama: `fix/project-quotation-create-rate-limit-814`.

Rutas cortas: `Q.` = `src/Modules/Quotations/Modules.Quotations.`, `TU` = `tests/Modules/Quotations/Modules.Quotations.UnitTests`,
`TI` = `tests/Modules/Quotations/Modules.Quotations.IntegrationTests`.

Risk: bajo. Dos rutas que hoy no frenan empiezan a responder 429. No hay migración ni dato guardado nuevo.

## 1. Qué y por qué

Pedido literal de la tarjeta (https://trello.com/c/H32TIMfP):

> 814 - [backend] Deuda: tope de altas y copias de cotizaciones de proyecto por usuario
>
> Pendiente: Crear y duplicar una cotización de proyecto no tienen límite de peticiones por usuario —
> `src/Modules/Quotations/Modules.Quotations.Api/ProjectQuotationEndpoints.cs` (`POST /` y `POST /{quotationId:guid}/duplicate`). Con un
> `clientRequestId` nuevo en cada petición, duplicar crea otra copia, gasta un consecutivo y puede copiar un alcance de hasta 300 ítems.
> Exige sesión con `projects.manage`, sólo afecta a la propia empresa y queda auditado. No se hizo porque crear ya estaba así y un 429
> nuevo cambia el contrato de las dos rutas.
>
> Criterios de aceptación:
> - Las dos rutas usan una política de límite de `RateLimiterPolicies`, con un tope que no estorbe el uso normal, y una prueba comprueba
>   el 429.
> - Un reintento con el mismo `clientRequestId` dentro del tope sigue devolviendo la misma copia.
> - El README describe el tope y el 429.
>
> Decisiones pendientes del owner: ninguna.

Para citarlos en los pasos: **CA-1** la política, el tope y la prueba del 429; **CA-2** el reintento; **CA-3** el README; **T** el título:
el tope es por usuario.

Prototipo: ninguno
Necesidad: https://trello.com/c/8WD1W2Sy
Evidencia: ninguna

## 2. Diseño

### 2.1 Lo verificado en el código

- **Una política de `RateLimiterPolicies` no puede contar por usuario.** `app.UseRateLimiter()` corre antes de `UseAuthentication`
  (`src/Api/Program.cs`); todas las políticas de ventana fija parten por la IP. El CA-1 pide la política y el título pide «por usuario»:
  una sola pieza no cumple los dos.
- **El repo ya resolvió esto con dos capas.** La API externa: política `External` por IP y, tras autenticar, el límite por clave. Crear un
  workspace: política `credentials` por IP y, en el caso de uso, `tenancy.workspace_creation.limit_reached` por persona.
- **Los topes por persona del repo cuentan filas en el caso de uso, en ventana móvil:** `TenantRegistrationService`, `CopilotLimits` e
  `IntelligenceAiLimits`.
- **El dato ya existe.** `Quotation` guarda `CreatedBy` (membresía) y `CreatedAt`; las que tienen plan se reconocen por
  `ProjectStage != null` y nunca se eliminan. `IX_quotations_tenant_created_at_number` acota la consulta a la última hora de la empresa.
- **Crear y duplicar comparten el alta** (`ProjectQuotationOpening`), que corre dentro de `KeyedQuotationCommit`. Ahí
  `QuotationNumberGenerator.NextAsync` toma el candado de la fila del consecutivo de la empresa hasta el commit: contar después de esa
  línea es exacto aunque lleguen varias a la vez.
- **Crear no es idempotente:** `CreateProjectQuotationRequest` no tiene `clientRequestId`. El CA-2 es sólo de duplicar.
- **La CORS no expone headers** (`CorsServiceCollectionExtensions`): la consola no puede leer `Retry-After`. Por eso los 429 de
  `CopilotRateLimitedException` e `IntelligenceAiRateLimitedException` llevan también `retryAfterSeconds`.

### 2.2 Las dos capas

| Capa | Cuenta | Tope | Para qué |
| --- | --- | --- | --- |
| Política `RateLimiterPolicies.ProjectQuotationCreate`, antes de autenticar | Peticiones a las dos rutas, por IP | 120 por minuto, ventana fija | Frena la ráfaga antes de tocar la sesión y la base (CA-1) |
| `ProjectQuotationCreationLimit`, en el alta | Cotizaciones de proyecto creadas o copiadas, por membresía | 30 en una hora, ventana móvil | El tope por usuario (T) |

En las dos, **el cupo es uno solo para crear y duplicar**: lo que se gasta es lo mismo, y con cupos separados se duplicaría alternando.

30 por hora es una cada dos minutos sin parar; un líder abre unas pocas al día. 120 por minuto alcanza para una oficina entera detrás de
una IP, como `Public`.

### 2.3 Piezas

| Pieza | Capa y patrón | Qué hace |
| --- | --- | --- |
| `RateLimiterPolicies.ProjectQuotationCreate = "project-quotation-create"` | Api, política por `Shared(httpContext).FixedWindow` | El tope por IP; la partición es sólo la IP, sin la ruta |
| `MapProjectQuotationEndpoints(string createRateLimitPolicy)` (cambia) | Api del módulo, la política como parámetro | `RequireRateLimiting` en las dos rutas |
| `IQuotationRepository.ListProjectPlanCreationsSinceAsync` | Puerto de Application, consulta en Infrastructure | Los instantes de las altas del miembro |
| `ProjectQuotationCreationLimit` y `ProjectQuotationCreationLimitException` | Application, regla pura y error 429 | Decide la espera y arma el 429 |
| `ProjectQuotationOpening` (cambia) | Application, servicio de alta | Aplica el tope a crear y a duplicar |
| `ProjectErrors.CreationLimitReached` | Domain, código de contrato | `quotation.project.creation_limit_reached`, **nuevo** |

```csharp
// Q.Application
/// Los instantes en que el miembro creó o copió cotizaciones de proyecto después de since, del más nuevo al más viejo.
Task<IReadOnlyList<DateTimeOffset>> ListProjectPlanCreationsSinceAsync(
    Guid tenantId, MemberId createdBy, DateTimeOffset since, CancellationToken cancellationToken);

public static class ProjectQuotationCreationLimit
{
    public const int MaxPerWindow = 30;
    public static readonly TimeSpan Window = TimeSpan.FromHours(1);
    // null si cabe una más. creations: del más nuevo al más viejo, todos dentro de la ventana.
    public static TimeSpan? RetryAfter(IReadOnlyList<DateTimeOffset> creations, DateTimeOffset now);
}

public sealed class ProjectQuotationCreationLimitException(TimeSpan retryAfter)
    : RequestRateLimitedException(ProjectErrors.CreationLimitReached, "…", retryAfter), IHasProblemExtensions;   // retryAfterSeconds
```

La espera es `creations[MaxPerWindow - 1] + Window - now`, como `EnsureWithinDailyLimitAsync` de Tenancy: hay sitio cuando sale de la
ventana la trigésima más reciente.

### 2.4 Dónde se cuenta

Al empezar la función `build` que `ProjectQuotationOpening` le pasa a `KeyedQuotationCommit`: ya con el candado del consecutivo y antes de
armar la cotización. Si no cabe, lanza; la transacción se deshace y **el consecutivo vuelve atrás**.

- **Orden:** 403, 422 y 404 van antes que este 429, como hoy. Un intento que falla no gasta el tope por miembro.
- **Reintento de duplicar:** `DuplicateProjectQuotationHandler` devuelve la copia que ya existe antes de llegar al alta. No gasta el tope
  por miembro y responde 201 aunque esté lleno.
- **Doble clic en el último cupo:** la segunda petición espera el candado y encuentra 30. Antes de lanzar, si el alta trae clave externa, se
  busca con `FindByExternalKeyAsync`; si la copia ya existe se deja seguir, el índice rechaza el guardado y el handler devuelve la
  ganadora, como en cualquier carrera. Esa consulta sólo corre con el tope lleno.
- **`ExternalQuotationService` no cambia:** usa `KeyedQuotationCommit` pero no `ProjectQuotationOpening`, y crea cotizaciones estándar.
- Una cotización anulada cuenta: ya gastó su consecutivo.

«Usuario» es la membresía en esa empresa (`CreatedBy`): cambiar de IP, de navegador o de sesión no da más cupo.

### 2.5 Contrato del 429

| Cuál | Cuerpo | `Retry-After` |
| --- | --- | --- |
| Tope por miembro | ProblemDetails con `code: quotation.project.creation_limit_reached` y `retryAfterSeconds` | Sí |
| Tope por IP | Vacío, como las demás políticas fuera de la API externa | No |

Mensaje (`detail`): «Creaste muchas cotizaciones de proyecto seguidas. Intenta de nuevo más tarde.» El código es nuevo porque ninguno de
`ProjectErrors` dice esto y la pantalla necesita distinguirlo. Los 201 y los demás errores no cambian. Las dos rutas declaran
`ProducesProblem(429)`.

`ExternalRateLimitRejection` no se toca: el 429 por IP de estas rutas es el de siempre y una persona no lo alcanza.

### 2.6 Pruebas que ya existen

- **Por miembro:** en Quotations cada prueba registra su empresa y crea unas pocas; en Projects cada prueba levanta su base. Ninguna llega
  a 30 con el mismo miembro.
- **Por IP:** el TestServer no pone IP y todos caen en la partición `unknown`, que el host comparte entre las pruebas de la clase. La clase
  con más pruebas de cotización de proyecto tiene 25, con pocas altas cada una y varias peticiones más por alta: lejos de 120 en un
  minuto. Con un número como 10 o 20 sí se pondrían rojas.
- Ningún snapshot ni prueba de arquitectura cambia: `RateLimiterPolicyTests` ve sola la política nueva, no hay validador nuevo y ningún
  singleton guarda estado.

### 2.7 Decisiones tomadas

Decisión tomada: dos capas, la política por IP que pide el criterio y un tope por miembro en el alta que pide el título; alternativa: sólo la política por IP, que deja sin cumplir «por usuario»; se deshace con: quitar la comprobación de `ProjectQuotationOpening`, el método del repositorio y el código.

Decisión tomada: el tope por miembro cuenta las cotizaciones guardadas; alternativa: un contador en Valkey con `SharedRateLimitPartitions`; se deshace con: cambiar la consulta de `ProjectQuotationOpening` por un puerto con adaptador en Bootstrapper.

Decisión tomada: 30 cotizaciones por miembro en una hora móvil, con un cupo compartido entre crear y duplicar; alternativa: un cupo por ruta; se deshace con: cambiar `MaxPerWindow` y `Window`, o filtrar por `ExternalKey` en la consulta.

Decisión tomada: 120 peticiones por minuto por IP, compartidas entre las dos rutas; alternativa: 30 por minuto, que una oficina detrás de una IP o una clase de pruebas podría alcanzar; se deshace con: cambiar `PermitLimit` en `Program.cs`.

Decisión tomada: los números van como constantes, igual que las demás políticas y el tope de workspaces; alternativa: opciones de configuración como `CopilotLimits`; se deshace con: una clase de opciones registrada en Bootstrapper.

Decisión tomada: el 429 por miembro usa el código nuevo `quotation.project.creation_limit_reached` y lleva `retryAfterSeconds`; alternativa: un 429 sin cuerpo; se deshace con: quitar la excepción y su código antes de que el frontend los use.

Decisión tomada: el reintento idempotente no gasta el tope por miembro, pero sí cuenta en el de la IP; alternativa: contarlo en los dos; se deshace con: mover la comprobación al inicio del handler.

### 2.8 Descartadas

- **Partir la política por la cookie de sesión hasheada.** Antes de autenticar no se sabe si es válida: cada valor inventado abre una
  partición, justo lo que `RateLimiterPolicies.External` prohíbe para el header. Además, cada sesión nueva daría otro cupo, y sin cookie
  (el stub de desarrollo) todo caería a la IP.
- **Mover `UseRateLimiter` después de `UseAuthentication`.** Las rutas de credenciales y las públicas tocarían la sesión y la base antes de
  frenarse; cambia todas las políticas por dos rutas.
- **Un filtro de endpoint como `ApiKeyRateLimitFilter`.** Cobra cada petición antes del handler: un 422 o un reintento gastan cupo. Con una
  constante de `RateLimiterPolicies` obligaría además a relajar `RateLimiterPolicyTests`.
- **Contar antes de la transacción.** Varias peticiones a la vez leerían el mismo número y pasarían todas.
- **`clientRequestId` en crear:** es otro contrato y nadie lo pidió.

Términos: ninguno.

## 3. Código a imitar

| Pieza | Archivo |
| --- | --- |
| Política por IP y su constante | `src/Api/Program.cs` y `src/Api/RateLimiterPolicies.cs` (`ProjectPreInvoicePublicRespond`) |
| Política como parámetro del módulo | `Q.Api/PublicProjectQuotationEndpoints.cs` (`MapPublicProjectQuotationEndpoints`) |
| Tope por persona contando filas | `src/Modules/Tenancy/Modules.Tenancy.Application/TenantRegistrationService.cs` (`EnsureWithinDailyLimitAsync`) |
| Consulta de instantes | `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/TenantWorkspaceCreation.cs` |
| 429 con `retryAfterSeconds` | `src/Modules/Wms/Modules.Wms.Application/Warehousing/Intelligence/IntelligenceAiLimits.cs` |
| Consulta de cotizaciones con plan | `Q.Infrastructure/Persistence/QuotationRepository.cs` (`SearchProjectPlansAsync`) |
| Pruebas de handler | `TU/DuplicateProjectQuotationHandlerTests.cs`, `TU/ProjectQuotationHandlerTests.cs` |
| Prueba HTTP del tope por IP | `TI/PublicProjectQuotationPreviewApiTests.cs` (`ThePreviewLimiterAnswers429PerIp`) y `PublicClient` de `TI/PublicProjectApprovalApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal; ningún status HTTP se arma en un handler; todo método de repositorio recibe `tenantId`; editar
  los `.cs` con la herramienta de edición; mensajes tuteando; `docs/estado.md` sólo en `develop`. Un contrato nuevo no pide aprobación,
  pero se nombra en el comentario de cierre.
- `CLAUDE.md`, § Verificación: integración filtrada por nombre; el gate lo corre la sesión que cierra. La 814 no está en la excepción
  temporal de Proyectos.
- `.claude/rules/infra-valkey-sesiones.md`: una política de ventana fija pasa por `SharedRateLimitPartitions.FixedWindow`.
- `.claude/rules/quotations-pos-catalog.md`: el alta de una cotización de proyecto pasa siempre por `ProjectQuotationOpening`.
- `.claude/rules/pruebas-y-entorno-local.md`: host compartido por clase y `$env:Seed__Enabled = "false"`.

## 5. Archivos

**Crear**

- `Q.Application/ProjectQuotationCreationLimit.cs`: el tope, la espera y la excepción.
- `TU/ProjectQuotationCreationLimitTests.cs`: la regla pura.
- `TI/ProjectQuotationCreationLimitApiTests.cs`: los dos 429 por HTTP contra Postgres.

**Modificar en `src`**

- `Q.Domain/ProjectErrors.cs`: `CreationLimitReached`, y el `<summary>` de la clase menciona el 429.
- `Q.Application/IQuotationRepository.cs`: `ListProjectPlanCreationsSinceAsync`.
- `Q.Infrastructure/Persistence/QuotationRepository.cs`: su consulta, desde `Live` y sin rastreo.
- `Q.Application/ProjectQuotationOpening.cs`: la comprobación al empezar `build`.
- `Q.Api/ProjectQuotationEndpoints.cs`: el parámetro, `RequireRateLimiting` y `ProducesProblem(429)` en las dos rutas.
- `src/Api/RateLimiterPolicies.cs`: `ProjectQuotationCreate`, con su nota de por qué va por IP.
- `src/Api/Program.cs`: la política y el argumento de `MapProjectQuotationEndpoints`.

**Modificar en pruebas**

- `TU/QuotationsTestDoubles.cs`: `StubQuotationRepository` responde los instantes de `Stored` filtrando por empresa, `CreatedBy`, plan y
  fecha; vacío, no hay altas previas.
- `TU/ProjectQuotationHandlerTests.cs`: el tope al crear.
- `TU/DuplicateProjectQuotationHandlerTests.cs`: el tope, el reintento y la carrera al duplicar.

**Documentos**

- `README.md`, «Cotización de proyecto (alcance y horas)»: el tope compartido, los dos 429 y que el reintento no gasta cupo.
- `.claude/rules/quotations-pos-catalog.md`, el punto de `ProjectQuotationOpening`: el tope se cuenta dentro de la transacción, después del
  consecutivo, con el nombre de su prueba.

No se tocan: `docs/estado.md` ni su registro, `docs/glosario.md`, migraciones, `ExternalRateLimitRejection`, `KeyedQuotationCommit` ni las
pruebas de arquitectura.

## 6. Pasos

Un solo bloque, un implementador. La prueba va primero; un RED de compilación se evidencia con la salida del build.

```powershell
$env:Seed__Enabled = "false"
dotnet test tests/Modules/Quotations/Modules.Quotations.UnitTests --filter "FullyQualifiedName~<Prueba>"
dotnet test tests/Modules/Quotations/Modules.Quotations.IntegrationTests --filter "FullyQualifiedName~<Prueba>" -e DOCKER_HOST=npipe://./pipe/kiri
```

1. **La regla (T).** `TU/ProjectQuotationCreationLimitTests.cs`:
   - `TheThirtiethFitsAndTheNextWaitsForTheOldestToLeave`: con 29 altas en la última hora da `null`; con 30, la más vieja hace 45 minutos,
     da 15 minutos.
   - `The429CarriesItsCodeAndTheSecondsToWait`: la excepción con 90,2 segundos lleva `quotation.project.creation_limit_reached` y
     `retryAfterSeconds` 91.

   Cambio: `ProjectQuotationCreationLimit`, la excepción y `ProjectErrors.CreationLimitReached`.
2. **El tope en el alta (T, CA-2).** `Stored` se llena con cotizaciones de proyecto de quien llama, creadas en la última hora.
   - `TU/ProjectQuotationHandlerTests.cs`, `CreatingPastTheHourlyLimitIsRejectedWithoutSaving`: con 30, lanza
     `ProjectQuotationCreationLimitException`; `Added` vacío y ningún guardado. `TheLimitOnlyCountsWhatTheMemberCreatedInTheLastHour`: 30 de
     otro miembro y 30 propias de hace más de una hora dejan crear.
   - `TU/DuplicateProjectQuotationHandlerTests.cs`, `DuplicatingPastTheHourlyLimitIsRejectedWithoutSaving`: lo mismo al duplicar.
     `ARetryPastTheLimitStillReturnsItsCopy`: con 30 y una de ellas con la clave, devuelve esa copia y no guarda.
     `LosingTheRaceOnTheLastSlotReturnsTheWinner`: la copia ganadora aparece en `Stored` después de la primera búsqueda, con el tope ya
     lleno; devuelve la ganadora y no un 429.

   Cambio: el método del puerto, el doble, la consulta de `QuotationRepository` y la comprobación en `ProjectQuotationOpening`:

   ```csharp
   var creations = await repository.ListProjectPlanCreationsSinceAsync(
       input.TenantId, input.CreatedBy, now - ProjectQuotationCreationLimit.Window, cancellationToken);
   // Con la clave ya guardada no es una copia nueva: el índice cierra la carrera y quien llama lee a la ganadora.
   if (ProjectQuotationCreationLimit.RetryAfter(creations, now) is { } wait
       && (opening.ExternalKey is null
           || await repository.FindByExternalKeyAsync(input.TenantId, opening.ExternalKey, cancellationToken) is null))
   {
       throw new ProjectQuotationCreationLimitException(wait);
   }
   ```

3. **El tope por miembro, por HTTP (T, CA-1, CA-2).** `TI/ProjectQuotationCreationLimitApiTests.cs`, con `SharedQuotationsHost`:
   - `CreatingAndDuplicatingShareThirtyPerHourAndMember`: 15 altas y 15 copias responden 201. La siguiente alta y la siguiente copia son
     429 con `code`, `Retry-After` y `retryAfterSeconds` entre 1 y 3600. Repetir el `clientRequestId` de una copia responde 201 con el mismo
     id. Otro miembro de la empresa crea, y su número es el que sigue al último, sin hueco. Con `created_at` corrido una hora atrás por SQL,
     sólo en esa empresa, el primer miembro vuelve a crear.
   - `TwoAtOnceOnTheLastSlotLeaveOne`: con 29, dos altas en paralelo dan un 201 y un 429.

   Pasan con el cambio del paso 2; el RED se toma quitando un momento la comprobación.
   Commit de 1 a 3: `feat(quotations): cap project quotations created per member (814)`.
4. **La política por IP (CA-1).** Mismo archivo, `TheIpLimiterAnswers429AndBothRoutesShareIt`: un cliente con su propia IP y sin sesión
   (`PublicProjectApprovalApiTests.PublicClient`) manda 120 peticiones, alternando las dos rutas, y ninguna es 429 (son 401); la siguiente
   es 429 sin cuerpo en las dos rutas; otra IP sigue recibiendo 401. Cambio: la constante, la política en `Program.cs`, el parámetro y
   `RequireRateLimiting` y `ProducesProblem(429)` en las dos rutas. Correr también `RateLimiterPolicyTests`.
   Commit: `feat(quotations): rate limit the create and duplicate routes of project quotations (814)`.
5. **Documentos (CA-3).** README y la regla del módulo. Se comprueba leyendo que estén los dos números, los dos 429 y el reintento.
   Commit: `docs(quotations): document the project quotation creation limit (814)`.

Al final del bloque: unitarias de Quotations, `ArchitectureTests`, y completas `ProjectQuotationCreationLimitApiTests`,
`DuplicateProjectQuotationApiTests` y `ProjectPricingApiTests` (la clase con más altas).

| Cubre | Pasos |
| --- | --- |
| CA-1 | 3, 4 |
| CA-2 | 2, 3 |
| CA-3 | 5 |
| T | 1, 2, 3 |

## 7. Atajos prohibidos

- Dejar sólo la política por IP y darla por «tope por usuario».
- Relajar `RateLimiterPolicyTests` o usar `RateLimitPartition.GetFixedWindowLimiter`.
- Repetir la comprobación en los dos handlers, o ponerla en el endpoint.
- Contar antes de la transacción, o traer las cotizaciones enteras para contarlas.
- Subir el tope, o apagarlo en las pruebas, para que una prueba pase.
- Tratar el 429 como `DomainException`: saldría 422.
- Calcular en la prueba la espera con la misma fórmula del código: los valores esperados son literales.

## 8. Lo que queda al criterio del implementador

- Nombres de métodos privados y de los ayudantes de las pruebas.
- Si la comprobación queda en línea o en un método privado de `ProjectQuotationOpening`.
- Cómo el doble hace aparecer a la ganadora en la prueba de la carrera.
- La redacción exacta del README, de la regla del módulo y de los comentarios.
