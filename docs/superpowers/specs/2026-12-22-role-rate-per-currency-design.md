# Proyectos: una tarifa por moneda en cada rol

- Tarjeta: <https://trello.com/c/fHg5fNVv> (713).
- Rama: `feature/role-rate-per-currency`, desde `develop` `11f1c008b`.
- Sale de la 647 (<https://trello.com/c/nfHTIrKF>). Necesidad: <https://trello.com/c/fU1UAO7s>.

En las rutas de este documento, `P` es `src/Modules/Projects` y `Q` es `src/Modules/Quotations`.

## 1. Qué y por qué

Pedido del owner, literal (2026-12-22): a «¿Las tarifas de rol de la configuración deben llevar moneda?», «Sí, con moneda». A «¿Cómo guardamos la
moneda en la tarifa del rol?», «Una tarifa por moneda»: un mismo rol puede tener, por ejemplo, 120.000 COP y 35 USD, y cada proyecto y cada cotización
usa la de su moneda.

Hoy `roles.hourly_rate` no lleva moneda y se entiende en la de la empresa. Consecuencias verificadas en el código:

- `ProjectMemberRates` no valora la hora de un rol no cotizado si el proyecto está en otra moneda.
- `ProjectTeamComposer` muestra esa tarifa sin comparar la moneda: pesos en un proyecto en dólares.
- `ProjectQuotationComposer.CatalogRateOf` sugiere la cifra en pesos para una cotización en dólares.
- Si la empresa cambia su moneda por defecto, todas las tarifas cambian de significado.

Criterios de aceptación:

- (A-1) La hora de un rol no cotizado en un proyecto en dólares se valora con su tarifa en dólares.
- (A-2) Sin tarifa en esa moneda no se valora, y ni el equipo ni la cotización muestran la de otra moneda.
- (A-3) Cambiar la moneda de la empresa no convierte en dólares una tarifa escrita en pesos.
- (A-4) Un `PUT /roles` sin `rates` (la pantalla actual) no borra las tarifas en otras monedas.
- (A-5) Lo ya cotizado conserva su tarifa congelada.
- (A-6) La migración no borra ni pisa datos.

Fuera: convertir entre monedas, la pantalla, y cambiar lo que una cotización ya congeló.

Evidencia: ninguna

## 2. Diseño

### 2.1 Datos

`projects.roles` gana dos columnas; `hourly_rate` se queda y es la **tarifa base** del rol:

- `currency varchar(3) NULL`: la moneda de `hourly_rate`. `NULL` es un rol escrito por el binario viejo: se lee en la moneda de la empresa.
- `other_rates jsonb NOT NULL DEFAULT '{}'`: el resto, `{"USD": 35}`. Nunca repite la moneda base.

Por qué base más mapa y no una tabla aparte: durante el despliegue el pod viejo sigue escribiendo `hourly_rate`, y así no queda una copia vieja en otro
lado. Una sola cifra por moneda, en un solo sitio.

Migración `AddRoleRateCurrency`, aditiva. El `Up` agrega las columnas y llena `currency` con `tenancy.tenants.default_currency` **sólo donde es
`NULL`**, con la guarda `to_regclass('tenancy.tenants')` (precedente: `AddBasePriceListsForWholesaleTenants`). No toca `hourly_rate`. CHECK
`CK_roles_currency`: `currency IS NULL OR currency ~ '^[A-Z]{3}$'`. `sql-entre-modulos.md` nombra la lectura de `tenancy.tenants`.

### 2.2 Dominio

`RoleRates` (Domain): el conjunto de tarifas de un rol, un valor por moneda, entre 1 y las del catálogo, cada una de 0 a `ProjectRole.MaxHourlyRate`.
Domain sólo valida la forma del código (tres letras); que esté en el catálogo lo valida Application (`Currencies`).

`ProjectRole`:

- `RateIn(currency, tenantCurrency)`: la tarifa en esa moneda, o `null`. `tenantCurrency` sólo resuelve el `NULL` de `currency`.
- `RatesOf(tenantCurrency)`: todas.
- `Place(...)` recibe las tarifas y la moneda de la empresa. La base es la de la moneda de la empresa si está; si no, la que ya era la base si sigue; si
  no, la primera en el orden recibido. `currency` queda siempre escrita.

`ProjectRateCard` recibe además la moneda del proyecto y la de la empresa. `ProjectRoleRateView.HourlyRate` pasa a anulable: un rol no cotizado sin
tarifa en la moneda del proyecto da `null` con `Source = Settings`. `ProjectMemberRates` ya no compara monedas: esa regla queda sólo en `ProjectRateCard`.

### 2.3 Contrato

- `GET /roles`: `{id, name, hourlyRate, rates, archived, quotationCount}`. `rates` es `[{currency, hourlyRate}]` en el orden del catálogo, `null` sin
  `projects.manage`. `hourlyRate` es la de la moneda de la empresa, `null` si no hay o sin permiso.
- `PUT /roles`: cada rol acepta `rates`.
  - Con `rates`, manda y reemplaza todas; `hourlyRate` se ignora. Vacía: 422 `validation.failed` en `Roles[i].Rates`. Moneda fuera del catálogo o
    repetida: en `Roles[i].Rates[j].Currency`. Tarifa ausente, negativa, muy alta o con más de dos decimales: en `Roles[i].Rates[j].HourlyRate`, con los
    mismos textos de hoy.
  - Sin `rates`, `hourlyRate` es obligatorio como hoy, cambia sólo la tarifa en la moneda de la empresa y conserva las demás.
  - Topes (antes de revisar fila por fila, un solo error): hasta `ProjectRoleCatalog.MaxRoles` roles (en `Roles`) y hasta las monedas del catálogo en
    `rates` (en `Roles[i].Rates`). Una moneda repetida se busca en una sola pasada y marca la segunda fila.
- `GET`/`PUT /{id}/team`: `hourlyRate` en la moneda del proyecto o `null`; `rateSource` sigue diciendo `Settings`. Misma forma.
- Horas y horas sin cobrar: misma forma. `value` y `unpricedMinutes` cambian de resultado cuando el rol tiene tarifa en la moneda del proyecto.
- Precio de la cotización de proyecto (`rates[]` de `ProjectRoleRateDto`): la tarifa sugerida es la de `quotation.Currency`. `hourlyRate` no se vuelve
  anulable (la pantalla actual exige un número): sin tarifa vale `0` y el campo nuevo `rateMissing` es `true`. Una tarifa congelada nunca es faltante.
- Guardar el precio y su vista previa (`ProjectPricingApplication`): una tarifa faltante no se congela como `0`. Si el cuerpo trae `0` para un rol con horas que
  está en la configuración sin tarifa en la moneda en que queda el documento (la de la cuenta), y no hay una congelada de ese rol en esa misma moneda, es `422
  validation.failed` en `Rates[i].HourlyRate`: «Escribe la tarifa de este rol en {moneda}: la configuración no tiene una en esa moneda.» Un `0` configurado o ya
  congelado en esa moneda sigue valiendo.
- Lista de cotizaciones de proyecto: `pricing` gana `rateMissing`, `true` si algún rol con horas no tiene tarifa en la moneda de la cotización y
  `suggestedTotal` es parcial.

`ProjectRoleFacts` cambia `HourlyRate` por las tarifas por moneda; `ProjectRoleDirectory` resuelve ahí la moneda de la empresa.

## 3. Código a imitar

- Validar un monto por moneda: `Currencies` y `CurrencyAmountRules` (`src/Modules/Tenancy/Modules.Tenancy.Application`).
- Relleno entre esquemas: `20261221232006_AddBasePriceListsForWholesaleTenants.cs`.
- Mapa en `jsonb`: busca en los `DbContext` un `HasConversion` con `ValueComparer` sobre `jsonb` y copia ese patrón.

## 4. Atajos prohibidos

- Convertir entre monedas o usar la tarifa de otra moneda como respaldo.
- Borrar o convertir `hourly_rate`.
- Dejar la regla de la moneda en dos sitios (`ProjectRateCard` y `ProjectMemberRates`).
- Un valor por defecto silencioso para la moneda de la empresa en un constructor o un parámetro.

## 5. Archivos

`P` Domain: `RoleRates.cs` (nuevo), `ProjectRole.cs`, `ProjectRoleCatalog.cs`, `ProjectRateCard.cs`, `TimeEntryBilling.cs`. `P` Application:
`ProjectRoles.cs`, `ProjectsDtos.cs`, `ProjectTeam.cs`, `ProjectTeamDtos.cs`, `ProjectTimeBilling.cs`, y los comentarios que dejen de ser ciertos. `P`
Infrastructure: `ProjectsDbContext.cs` y la migración. `Q` Application: `IProjectRoleDirectory.cs`, `ProjectQuotationComposer.cs`,
`ProjectQuotationDtos.cs`, `ProjectPricingApplication.cs`. Bootstrapper: `ProjectRoleDirectory.cs`. Docs: `README.md`, `.claude/rules/projects.md`, `.claude/rules/sql-entre-modulos.md`,
`docs/glosario.md` (**Tarifa**). `ValidationErrorKeys.snapshot.txt`: sólo las claves nuevas.

## 6. Pasos

**Bloque 1 (Proyectos)**

1. `RoleRates` y `ProjectRole`: unitarias de `RateIn` con `currency` nula y escrita, elección de la base, repetida y vacía.
2. `ProjectRateCard` y `ProjectMemberRates`: A-1, A-2 y A-5 en unitarias.
3. Contrato de `/roles`: validador y handler, con y sin `rates` (A-4), y permiso.
4. Persistencia y migración. Integración: ida y vuelta de `other_rates`; el relleno escribe la moneda de cada empresa y deja `hourly_rate` igual (A-6);
   cambiar la moneda de la empresa no cambia la tarifa (A-3); equipo y horas de un proyecto en dólares por HTTP (A-1, A-2).

**Bloque 2 (Cotizaciones y docs)**

5. Puerto, adaptador y composer: la cotización en dólares sugiere la tarifa en dólares; sin ella, `0` y `rateMissing`; lo congelado no cambia.
6. README, reglas y glosario.

## 7. Riesgos

- **Despliegue:** aditiva. Un pod viejo que guarda roles escribe `hourly_rate` y no toca las otras columnas; uno que crea un rol deja `currency` nula y
  se lee en la moneda de la empresa.
- **Pod viejo sobre un rol en USD:** editar un rol cuya base es USD escribe la cifra de la empresa sobre `hourly_rate` y queda marcada como USD. La pantalla que
  manda `rates` se publica cuando no queden pods viejos.
- **Rol creado por un pod viejo después de la migración:** queda con `currency` nula hasta el próximo guardado, y cambia de significado si la empresa cambia
  de moneda antes.
- **Orden:** backend antes que el frontend. La pantalla actual sigue funcionando sin cambios.
- Risk: medio. Cambia el valor de horas que hoy salen sin valor y toca la sugerencia de precio.
