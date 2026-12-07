# Documento del cliente en la conversación — diseño (backend)

Tarjeta: <https://trello.com/c/gLyQTQjo> · Rama: `feature/customer-document-in-conversation` · Verificado en el código de
`develop` `aa7cb2f38`.

## Qué y por qué

El rediseño de la app Android dibuja en «Datos del contacto» el documento del cliente («CC 1.020.334.118»). Hoy la
conversación no lo trae, y la única ruta que lo da (`GET /api/v1/tenants/{t}/customers/{id}`) exige
`customers.customer.read`, que un asesor de mensajería puede no tener. Se agregan dos campos al `customer` de la
conversación, resueltos en la misma consulta que ya trae su nombre.

Prototipo: ninguno; viene de https://trello.com/c/fVVoetdQ

Necesidad: https://trello.com/c/fVVoetdQ

**Criterios de aceptación**

1. `GET .../messaging/conversations` y `GET .../messaging/conversations/{cid}` devuelven en `customer` los campos
   `identificationType` (el mismo valor que `CustomerDto.identificationType`: `NIT`, `CC`, `CE`, `PASAPORTE`, `NIF`, `NIE`,
   `TAX_ID`, `CED_FIS`, `DIMEX`, `CED_JUR`) e `identificationNumber` (el mismo texto que `CustomerDto.identificationNumber`).
2. Con un cliente sin documento (p. ej. el incompleto que crea la ingesta) los dos campos viajan como `null` explícito: la
   clave está y vale `null`. Los dos son `null` o los dos tienen valor (`CK_customers_identification_pair`).
3. Basta `messaging.conversation.read`: un cliente HTTP **sin** `customers.customer.read` recibe el documento.
4. Los campos actuales de `customer` (`id`, `name`, `isComplete`, `company`, `tags`) no cambian, y el permiso de la ruta de
   clientes tampoco.
5. Todo `CustomerRefDto` que arma el adaptador `MessagingCustomerDirectory` trae el documento real, no un `null` de «no se
   cargó»: por id (`FindRefsAsync`), por teléfono en filas viejas (`MatchAsync`), los otros clientes del número
   (`ListByPhoneAsync` → `sharedPhoneCustomers`) y la tarjeta de contacto compartido (`ResolveSharedPhonesAsync`). Así
   `null` significa siempre «el cliente no tiene documento».
6. No se agrega ninguna consulta por página: el documento sale de las proyecciones que ya leen nombre y completitud.
7. Tiempo real: los eventos (`MessagingEvent`, `conversationChanged`, `inboundMessage`) y el push de
   `messaging.message.received.v1` llevan sólo ids, nunca `customer` (verificado en
   `Modules.Messaging.Application/IMessagingNotifier.cs` y `.claude/rules/messaging.md`). No cambian: la pantalla vuelve a
   pedir por HTTP y ahí recibe el documento.
8. Sin migraciones ni errores nuevos.

**Copia literal del pedido (descripción de la tarjeta)**

> **Qué y por qué.** El rediseño de la app Android muestra en «Datos del contacto» el documento del cliente («CC 1.020.334.118»). La conversación no lo trae; sólo `GET /api/v1/tenants/{t}/customers/{id}`, que exige `customers.customer.read`, permiso que un asesor de mensajería puede no tener. Viene de https://trello.com/c/fVVoetdQ.
> **Contrato propuesto** (verificado en el código):
> - Hoy: `CustomerRefDto(Guid Id, string Name, bool IsComplete, CustomerCompanyRefDto? Company = null)` en `Modules.Messaging.Application/MessagingDtos.cs` L20, usado en `ConversationSummary.customer`.
> - Rutas: `GET /api/v1/tenants/{t}/messaging/conversations` y `GET .../conversations/{cid}` (permiso `messaging.conversation.read`, sin cambio).
> - Campos nuevos en `customer`: `identificationType: string | null` (el mismo valor que `CustomerDto.identificationType`) e `identificationNumber: string | null`. Nulo = el cliente no tiene documento.
> - Errores: ninguno nuevo.
> - Lo que no cambia: los campos actuales de `customer` y el permiso de la ruta de clientes.
> **Requisitos:** que viaje también en los eventos de tiempo real de la conversación, si incluyen `customer`.
> **Decisiones pendientes del owner:** ninguna (si el owner prefiere no exponer el documento a quien sólo tiene permiso de mensajería, que lo diga aquí).

## Diseño

**Cómo llega hoy el cliente a la conversación (verificado).** Messaging no referencia Customers
(`.claude/rules/messaging.md`). `ConversationSummaryBuilder.BuildAsync` (`Modules.Messaging.Application/MessagingSupport.cs`
L78) pide los clientes de la página a `IMessagingCustomerDirectory`: `FindRefsAsync` por `customer_id` y `MatchAsync` por
teléfono para las filas viejas. El adaptador `src/Bootstrapper/MessagingCustomerDirectory.cs` traduce a los puertos de
Customers —`ICustomerWhatsAppDirectory.FindRefsAsync` (→ `CustomerRepository.FindWhatsAppRefsAsync`, EF) e
`ICustomerPhoneDirectory.MatchAsync` / `MatchActiveAsync` / `ListByPhoneAsync` (→ `CustomerPhoneDirectory`, EF)— y les pega la
empresa con `WithCompanyAsync`. No hay SQL crudo entre módulos en este camino: todo va por puertos de Customers.
`CustomerDto.identificationType` sale de `customer.IdentificationType?.ToWireValue()` (`CustomerMapping.cs` L50,
`IdentificationTypeParser.ToWireValue` en `Modules.Customers.Domain/IdentificationType.cs`); `identificationNumber` es
`customer.IdentificationNumber` tal cual.

**Piezas, por capa:**

1. **Customers.Application (contrato de los puertos).** `CustomerWhatsAppRef` (`ICustomerWhatsAppDirectory.cs`) y
   `CustomerPhoneMatch` (`ICustomerPhoneDirectory.cs`) ganan dos parámetros opcionales al final:
   `string? IdentificationType = null, string? IdentificationNumber = null`. Viajan como texto ya traducido (el valor del
   cable), para que Bootstrapper no tenga que conocer el enum del dominio. Mismo patrón con el que `CustomerWhatsAppRef`
   ganó `IsActive = true`.
2. **Customers.Infrastructure (proyección).** `CustomerRepository.FindWhatsAppRefsAsync` y las tres consultas de
   `CustomerPhoneDirectory` (`MatchAsync`, incluida la segunda lectura de sobrevivientes; `MatchActiveAsync`;
   `ListByPhoneAsync`) agregan `customer.IdentificationType` y `customer.IdentificationNumber` al `Select` anónimo y arman el
   record en memoria con `IdentificationType?.ToWireValue()`, como ya hacen con el id ("se arma el ref en memoria y no en
   la proyección SQL"). Ninguna consulta nueva.
3. **Messaging.Application (DTO).** `CustomerRefDto` gana dos parámetros opcionales después de `Company`:
   `string? IdentificationType = null, string? IdentificationNumber = null`, con su nota BFF en el `<summary>` (la ficha del
   contacto en el hilo dibuja el documento sin otra llamada ni permiso de Customers). Se serializan como `null` explícito
   (igual que `company`).
4. **Bootstrapper (adaptador).** Los cuatro `new CustomerRefDto(match.Id, match.Name, match.IsComplete)` de
   `MessagingCustomerDirectory` pasan también `match.IdentificationType` y `match.IdentificationNumber`. `WithCompanyAsync`
   usa `with { Company = … }` y conserva los demás campos sin cambios.
5. **Tiempo real:** no aplica: los eventos sólo llevan ids (ver criterio 7).

**Dónde aparece además (efecto del mismo DTO, todo bajo permisos de Messaging):** `sharedPhoneCustomers` y el
`customer` de las respuestas de una sola conversación (`PUT .../customer`, tomar, transferir, resolver… —
`messaging.conversation.manage`), los resultados de `GET .../messages/search` (`MessageHitDto.Customer`,
`messaging.conversation.read`) y la tarjeta de contacto compartido (`SharedContactPhoneDto.Customer`). Las campañas mapean a
`CampaignAudienceCustomerDto(id, name)` y `MessagingConversationLabels` sólo usa el nombre: ahí no viaja.

**Privacidad y permiso (para que el owner lo vea).** Con este cambio, quien tiene sólo `messaging.conversation.read` ve el
documento de identidad de los clientes con conversación, cosa que hoy exige `customers.customer.read`. Es un dato personal
(Ley 1581). La tarjeta lo deja como contrato aprobado («Decisiones pendientes del owner: ninguna») y el repo ya tiene el
precedente de exponer el documento fuera del permiso de clientes: `PosCustomerResponse(Name, IdentificationType,
IdentificationNumber)` en `Modules.Pos.Application/PosDtos.cs` L188, bajo los permisos del POS. Si el owner prefiere
restringirlo, lo dice en la tarjeta y el cambio es acotado (ver «Alternativas»).

**Alternativas descartadas:**

- *Camino corto: un `GET` aparte del documento desde Messaging, o que la app llame a `/customers/{id}` y se le dé
  `customers.customer.read` al rol de asesor.* No: el BFF del repo pide que la pantalla reciba lo que dibuja en la misma
  respuesta, y ampliar el permiso expone la ficha entera (dirección, correo, retenciones), no sólo el documento.
- *Una consulta nueva `FindIdentificationsAsync` en un puerto de Customers, aplicada como `WithCompanyAsync`.* No: agrega
  una ida a la base por página cuando las proyecciones de nombre ya leen la misma fila.
- *SQL crudo en Bootstrapper sobre `customers.customers`.* No: este camino ya va por puertos de Customers, y el SQL por
  nombre de columna rompe en ejecución al renombrar (`.claude/rules/sql-entre-modulos.md`).
- *Llenar el documento sólo en `FindRefsAsync` y `MatchAsync`.* No: `sharedPhoneCustomers` y la tarjeta de contacto
  saldrían con `null` sin que el cliente esté sin documento, y el contrato dice que `null` significa eso.
- *Exponerlo sólo con un permiso adicional (p. ej. leer el permiso del llamador y vaciar los campos).* No por ahora: sería
  una regla nueva de autorización por campo que el contrato aprobado no pide; queda como respuesta si el owner la quiere.
- *Mandar el tipo como enum de Messaging.* No: el diccionario de etiquetas lo tiene el cliente y el valor ya es contrato en
  `CustomerDto`; se reutiliza la misma cadena.

## Código a imitar

| Pieza nueva | Archivo que ya lo hace |
| --- | --- |
| Parámetro opcional en un record de puerto de Customers | `src/Modules/Customers/Modules.Customers.Application/ICustomerWhatsAppDirectory.cs` (`CustomerWhatsAppRef(..., bool IsActive = true)`) |
| Proyección con el documento y traducción a cable en memoria | `src/Modules/Customers/Modules.Customers.Infrastructure/Persistence/CustomerCompanyDirectory.cs` (`FindCompaniesAsync`, proyecta `IdentificationNumber`) y `src/Modules/Customers/Modules.Customers.Application/CustomerMapping.cs` L50 (`IdentificationType?.ToWireValue()`) |
| Campo opcional nuevo en `CustomerRefDto` | `src/Modules/Messaging/Modules.Messaging.Application/MessagingDtos.cs` (`CustomerCompanyRefDto? Company = null`) |
| Adaptador que enriquece el ref | `src/Bootstrapper/MessagingCustomerDirectory.cs` (`WithCompanyAsync`) |
| Pruebas unitarias del adaptador con fakes | `tests/Bootstrapper/Bootstrapper.UnitTests/MessagingCustomerDirectoryCompanyTests.cs` y `MessagingCustomerDirectoryAudienceTests.cs` |
| Prueba de integración del JSON de la conversación | `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/ConversationsApiTests.cs` (`TheConversationOfAContactCarriesItsCompany`, `TheConversationOfAPersonWithoutCompanyCarriesCompanyNull`) |
| Prueba de integración de los puertos de Customers | `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerPhoneDirectoryTests.cs` y `CustomerWhatsAppDirectoryTests.cs` |

## Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend — APIs como BFF: el motivo del campo se escribe en el DTO; los enums viajan por
  nombre (aquí, la cadena de cable de `IdentificationTypeParser`).
- `CLAUDE.md` § Reglas duras — TDD con RED y GREEN literales; no inventar campos (los dos existen en `Customer` y en
  `CustomerDto`); sin migraciones (no hace falta ninguna).
- `CLAUDE.md` § Gotchas generales — editar los `.cs` con la herramienta de edición, nunca con `Set-Content`; revisar
  mojibake en `git diff --cached`; `dotnet build | tail` no sirve como verde.
- `CLAUDE.md` § Verificación y § Ejecución de planes — integración filtrada por nombre de prueba; el implementador no corre
  el gate.
- `CLAUDE.md` § Cada agente trabaja en su repo — al cerrar, la tarjeta del consumidor la crea `qcode-dev-ai:entregar-al-otro-repo`.
- `.claude/rules/messaging.md` — Messaging no referencia Customers: lo que necesita entra por `IMessagingCustomerDirectory`
  con adaptador en Bootstrapper; el push de entrante lleva ids, nunca contenido.
- `.claude/rules/customers.md` — todo código nuevo que lea `IdentificationType` de un `Customer` trata el `null` (los
  incompletos de Messaging y Shopify no traen documento).
- `.claude/rules/sql-entre-modulos.md` — no aplica a este cambio (no hay SQL por nombre), y es la razón para no tomar ese
  camino.
- `.claude/rules/infra-valkey-sesiones.md` — el canal de tiempo real avisa por ids; no se toca.

## Archivos

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Customers/Modules.Customers.Application/ICustomerWhatsAppDirectory.cs` | `CustomerWhatsAppRef` gana `IdentificationType` e `IdentificationNumber` opcionales. |
| `src/Modules/Customers/Modules.Customers.Application/ICustomerPhoneDirectory.cs` | `CustomerPhoneMatch` gana los mismos dos opcionales. |
| `src/Modules/Customers/Modules.Customers.Infrastructure/Persistence/CustomerRepository.cs` | `FindWhatsAppRefsAsync` proyecta el documento y lo traduce a cable. |
| `src/Modules/Customers/Modules.Customers.Infrastructure/Persistence/CustomerPhoneDirectory.cs` | `MatchAsync` (y su lectura de sobrevivientes), `MatchActiveAsync` y `ListByPhoneAsync` proyectan el documento. |
| `src/Modules/Messaging/Modules.Messaging.Application/MessagingDtos.cs` | `CustomerRefDto` gana los dos campos con su nota BFF. |
| `src/Bootstrapper/MessagingCustomerDirectory.cs` | Los cuatro `new CustomerRefDto(...)` pasan el documento. |
| `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerPhoneDirectoryTests.cs` | Pruebas nuevas del documento y ajuste de los `Assert.Equal(new CustomerPhoneMatch(...))` existentes, que comparan el record entero. |
| `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerWhatsAppDirectoryTests.cs` | Prueba nueva de `FindRefsAsync` con y sin documento; ajuste de `RefsAndIdsByNameReadOnlyThisTenant` si hace falta. |
| `tests/Bootstrapper/Bootstrapper.UnitTests/MessagingCustomerDirectoryCompanyTests.cs` | El adaptador pasa el documento en `FindRefsAsync` y `MatchAsync`, y conserva la empresa. |
| `tests/Bootstrapper/Bootstrapper.UnitTests/MessagingCustomerDirectoryAudienceTests.cs` | El adaptador pasa el documento en `ListByPhoneAsync` y `ResolveSharedPhonesAsync`. |
| `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/ConversationsApiTests.cs` | El JSON de lista y detalle trae el documento con sólo permiso de lectura de mensajería, y `null` sin documento. |

## Pasos

1. **Puertos y consultas de Customers** (criterios 5, 6, 2).
   - Primero las pruebas, en `CustomerPhoneDirectoryTests`:
     - `MatchCarriesTheIdentificationOfTheChosenCustomer`: el cliente que gana el número trae `IdentificationType == "NIT"` y
       `IdentificationNumber == "900.111.111-1"` (el `NewCustomerBody` del harness usa `NIT`); y cuando el número sólo lo
       tiene un fusionado, el sobreviviente trae **su** documento, no el del fusionado.
     - `MatchActiveAndListByPhoneCarryTheIdentification`: los dos métodos devuelven el documento de cada cliente.
   - En `CustomerWhatsAppDirectoryTests`: `FindRefsCarriesTheIdentificationAndNullWithoutIt`: un cliente completo creado
     con documento trae los dos valores; el incompleto que crea `EnsureAsync` trae los dos `null`.
   - RED: el build de `Modules.Customers.IntegrationTests` falla porque los records no tienen esas propiedades (salida del
     build como evidencia; sin contenedores).
   - Cambio: los dos records ganan los opcionales; `FindWhatsAppRefsAsync` y las tres consultas de `CustomerPhoneDirectory`
     proyectan y traducen con `ToWireValue()`. Actualiza los `Assert.Equal(new CustomerPhoneMatch(...))` /
     `new CustomerWhatsAppRef(...)` existentes para incluir el documento esperado (no los debilites a comparar sólo el id).
   - GREEN: `dotnet test` de `Modules.Customers.IntegrationTests` con
     `--filter "FullyQualifiedName~CustomerPhoneDirectoryTests|FullyQualifiedName~CustomerWhatsAppDirectoryTests.FindRefsCarriesTheIdentificationAndNullWithoutIt|FullyQualifiedName~CustomerWhatsAppDirectoryTests.RefsAndIdsByNameReadOnlyThisTenant"`.
     Commit `feat(customers): ...`.

2. **DTO y adaptador** (criterios 1, 4, 5).
   - Primero las pruebas unitarias:
     - En `MessagingCustomerDirectoryCompanyTests`: `FindRefsCarriesTheIdentificationAndKeepsTheCompany` (un ref con
       `"CC"`/`"1.020.334.118"` y empresa sale con los dos valores **y** con su `Company`) y
       `MatchCarriesTheIdentification`; ajusta `ACustomerWithoutCompanyHasCompanyNull` para afirmar también los dos `null`.
     - En `MessagingCustomerDirectoryAudienceTests`: `ListByPhoneCarriesTheIdentification` y
       `SharedPhonesCarryTheIdentificationOfTheActiveCustomer`.
   - RED: el build de `Bootstrapper.UnitTests` falla (`CustomerRefDto` no tiene `IdentificationType`).
   - Cambio: `CustomerRefDto` gana los dos opcionales con su `<summary>` BFF; los cuatro constructores del adaptador pasan
     el documento.
   - GREEN: `dotnet test tests/Bootstrapper/Bootstrapper.UnitTests` (unitarias, sin filtro) y `Modules.Messaging.UnitTests`
     (las que construyen `CustomerRefDto` siguen compilando y en verde). Commit `feat(messaging): ...`.

3. **El JSON de la conversación** (criterios 1, 2, 3, 4, 7).
   - Las pruebas, en `ConversationsApiTests`:
     - `TheConversationCarriesTheCustomerDocumentWithOnlyReadPermission`: cliente creado con `CreateCustomerAsync` (NIT
       `900.123.456-1`), entrante, y un `HttpClient` con **sólo** `ReadPermissions` (`messaging.conversation.read`, sin
       `customers.customer.read`). En la lista y en el detalle, `customer.identificationType == "NIT"` y
       `customer.identificationNumber == "900.123.456-1"`; `name`, `isComplete` y `company` siguen ahí.
     - `AConversationOfACustomerWithoutDocumentCarriesBothNull`: un número sin cliente previo (la ingesta crea el
       incompleto); las dos claves existen y su `ValueKind` es `Null`.
   - Escríbelas antes de cerrar el paso 2 y córrelas filtradas para el RED (fallan porque la clave no existe); después del
     paso 2, GREEN con `--filter "FullyQualifiedName~ConversationsApiTests.TheConversationCarriesTheCustomerDocumentWithOnlyReadPermission|FullyQualifiedName~ConversationsApiTests.AConversationOfACustomerWithoutDocumentCarriesBothNull|FullyQualifiedName~ConversationsApiTests.TheConversationOfAContactCarriesItsCompany"`.
   - Tiempo real: no hay cambio ni prueba nueva; el criterio 7 queda cubierto porque los eventos sólo llevan ids y el
     detalle (`GET .../conversations/{cid}`, el que la pantalla vuelve a pedir tras un `conversationChanged`) trae el
     documento en esta misma prueba. Commit `test(messaging): ...` (o junto al del paso 2).

4. **Cierre.** Build de `src/Api`, `git status --short` en el worktree y en el checkout principal. El gate y el merge los
   hace la sesión que cierra la rama. En la tarjeta https://trello.com/c/fVVoetdQ se comenta el contrato final (rutas,
   campos, sin errores nuevos), y la tarjeta del consumidor se crea con `qcode-dev-ai:entregar-al-otro-repo`.

## Atajos prohibidos

- Pedir el documento con una consulta aparte por página (o, peor, por conversación) en vez de sumarlo a las proyecciones
  existentes.
- Leer `customers.customers` con SQL crudo desde Bootstrapper o desde Messaging.
- Llenar el documento sólo en `FindRefsAsync`/`MatchAsync` y dejar `null` en `sharedPhoneCustomers` o en la tarjeta de
  contacto: rompe «`null` = sin documento».
- Traducir el tipo en Messaging con un `switch` propio o mandar el nombre del enum (`Cc`): el valor de cable vive en
  `IdentificationTypeParser.ToWireValue`.
- Debilitar las pruebas existentes de `CustomerPhoneMatch`/`CustomerWhatsAppRef` a comparar sólo el id para que pasen.
- Dar `customers.customer.read` al rol de asesor o tocar el permiso de la ruta de clientes.
- Agregar `customer` a `MessagingEvent` para cumplir el requisito de tiempo real: el canal avisa, no transporta.

## Lo que queda al criterio del implementador

- El nombre exacto de las pruebas nuevas, si conserva lo que afirman.
- Si las pruebas del documento en Customers van como `[Fact]` nuevos o extienden uno existente del mismo método.
- El texto del `<summary>` de los campos nuevos, en español colombiano y con el motivo BFF.
- Si el paso 3 va en su propio commit o junto al del paso 2.

Cambia contrato HTTP: sí (campos nuevos identificationType e identificationNumber en customer)
