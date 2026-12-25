# 511 — Facturación electrónica: retirar las rutas, los permisos y el módulo viejos de Siigo

- Tarjeta: <https://trello.com/c/S4DrND1u>. Rebanada 7 de 7.
- Rama: `refactor/retire-siigo-legacy-511`, desde `develop` fcd4191b9.
- Migraciones: dos, sólo de datos y sólo agregan (Tenancy y Authorization). Ninguna borra ni pisa. La limpieza que sí borra está en
  «Decisión pendiente del owner» y no es parte de esta rama.

Abreviaturas: `S` es `src/Modules/Siigo/Modules.Siigo`, `I` es `src/Modules/Invoicing/Modules.Invoicing`, `T` es
`src/Modules/Tenancy/Modules.Tenancy`, `A` es `src/Modules/Authorization/Modules.Authorization`, `B` es `src/Bootstrapper`; `TS`, `TI` y
`TT` son los proyectos de pruebas de Siigo, Invoicing y Tenancy (`tests/Modules/Siigo/Modules.Siigo`…), y `TB`,
`tests/Bootstrapper/Bootstrapper.UnitTests`. `S.Application/X.cs` es `src/Modules/Siigo/Modules.Siigo.Application/X.cs`.

## 1. Qué y por qué

Quitar lo que se mantuvo vivo sólo para el frontend viejo. El frontend nuevo ya está en `main` y no llama a lo viejo (comprobado en
`qep-frontend`, `main` y `develop`: fuera de pruebas y comentarios no queda ninguna llamada a `/siigo-invoice`, `/siigo/invoice-batches`,
`/siigo/call-failures` ni `PUT …/company`). `qep-android` y `qep-storefront` tampoco las nombran.

Prototipo: no aplica (backend).
Necesidad: https://trello.com/c/5uc6XOmg
Evidencia: ninguna

Términos: ninguno nuevo. Se usan **Facturación electrónica** (`Invoicing`), **Proveedor de facturación** (`InvoicingProvider`, nunca
«proveedor» a secas) y **Tanda de facturación** (`InvoiceBatch`).

Pedido del owner, literal:

> Tomar la 511

Contrato aprobado por el owner (2026-12-15), bajo `/api/v1/tenants/{tenantId}`:

- Se retiran: `/orders/{orderId}/siigo-invoice…`, `/siigo/invoice-batches…`, `/siigo/call-failures…` y
  `PUT /siigo/connections/{connectionId}/company`.
- Se retiran el módulo `siigo` y los permisos `siigo.settings.manage`, `siigo.invoice.issue` y `siigo.calls.read`, también de los roles
  guardados.
- No cambia: las demás rutas `/siigo/connections/{connectionId}/…`, ahora sólo con `invoicing.settings.manage`, y todas las de `/invoicing`
  y `/electronic-invoices`.

Criterios de aceptación:

- (CA-1) Las rutas retiradas responden 404 y `siigo` no aparece en el catálogo de módulos ni en el de permisos.
- (CA-2) Ningún rol ni tenant pierde acceso: antes de quitar los viejos se comprueba que cada uno tiene su equivalente nuevo.
- (CA-3) La migración no borra facturas, tandas ni fallas. Si quedan tablas viejas de la rebanada 2, se retiran sólo tras comprobar por
  conteo que todas sus filas están en el módulo común; si no cuadra, la migración falla.
- (CA-4) La conexión de Siigo sigue visible en Integraciones con el módulo `invoicing`.
- (CA-5, heredado de la tarjeta 503) Con las rutas viejas retiradas no queda el doble paso de autorización; la lista de lo que se retira
  junto está en `.claude/rules/invoicing.md`.

Fuera: cambiar la configuración propia de Siigo.

Atajos aprobados por el owner: ninguno.

## 2. Diseño

### 2.1 Lo verificado en el código

**Dónde viven los permisos y el módulo viejos.**

| Dato | Dónde | Qué pasa si queda después de retirar el código |
| --- | --- | --- |
| Permisos en roles | `"authorization".roles.permissions` (`text[]`), una fila por rol de cada tenant, también los sembrados | Leer: nada. `ModuleEntitlementMask` descarta un permiso no registrado, así que no concede. **Guardar: rompe** (abajo) |
| Permisos en plantillas | `RoleDefinition` de `admin` y `RoleTemplate` de `billing`, en `AuthorizationRegistration` | Es código: se quitan |
| Módulo del tenant | `tenancy.tenant_modules`, con el estado y `hidden_in_menu`; `CHECK CK_tenant_modules_module_key` | **Rompe:** `TenantModuleKey.Parse` lanza al materializar, y con eso cae todo request de ese tenant |
| Historial del módulo | `tenancy.tenant_changes.module_key` | **Rompe igual**, y es historial: no se borra en ningún caso |
| Claves de API | `ApiAccess`, `scopes` | No hay ningún alcance de Siigo ni de facturación |
| Caché de permisos | `MemoryPermissionCache` y Valkey, hasta 60 s | Un `siigo.*` cacheado no abre nada; un permiso agregado por SQL tarda hasta 60 s en verse |

No hay otro lugar: `billing` es otro módulo (contratos de servicio), el copiloto no nombra estas claves, y el menú sólo usa `hidden_in_menu` de
la misma fila.

**La trampa de los roles.** La pantalla de roles manda de vuelta los permisos guardados que no puede mostrar (`permission-matrix.ts`,
`toggleScope`: «the role keeps what this screen cannot show»), y `UpdateRoleHandler` rechaza cualquiera fuera del catálogo con 422
`authorization.role.permission_unknown`. Con sólo quitar los permisos del catálogo, **nadie podría volver a guardar un rol que los tenga**,
empezando por «Facturación», que los trae de fábrica. Crear un rol copiando otro no tiene el problema: la pantalla copia sólo lo que el
catálogo ofrece.

**Quién quedó sin equivalente.** `GrantInvoicingPermissions` y `AddInvoicingModuleKey` (2026-12-15, ya en `main`) dieron los equivalentes una
sola vez. Desde entonces **sí pudo** aparecer:

- un rol con `siigo.*` y sin `invoicing.*`: el editor ofrece las dos familias por separado;
- un tenant con `siigo` y sin fila `invoicing`: la consola los prende por separado (lo dice el comentario de `TenantModuleKeys.Invoicing`);
- un tenant con `siigo` activo y la fila `invoicing` apagada. Hoy factura por la equivalencia y la perdería.

Cuántos hay en producción no se sabe desde el código: lo dicen las consultas de §2.5.

**Tablas viejas.** No queda ninguna. `MoveInvoicesFromSiigo` y `MoveCallFailuresFromSiigo` las movieron con `ALTER TABLE … SET SCHEMA`: son la
misma tabla en otro esquema, no una copia. En `siigo` sólo queda la configuración. No hay nada que retirar ni que contar, y esta rama no toca
`invoicing.invoices`, `invoice_batches`, `invoice_batch_items` ni `call_failures`.

**Quién pregunta por el módulo `siigo`.** La tarjeta nombraba tres archivos; hoy son éstos: `IntegrationProviders.Siigo`
(`ConsumingModules`), `InvoicingAccess` (por su alias: `InvoicingOpenInvoiceCheck`, `ProjectChargeElectronicInvoices` y los casos de uso),
`SiigoAuthorization`, los tres `PermissionDefinition` de `SiigoRegistration` y `ServiceTypeComposer` (el que decide si se llama a
`ProjectsSiigoCodes`, que no pregunta).

### 2.2 Lo que muere y lo que sigue

| Muere | Dónde |
| --- | --- |
| 14 rutas: 8 de `siigo-invoice`, 3 de `invoice-batches`, 2 de `call-failures` y `PUT …/company`, con sus requests | `S.Api/SiigoEndpoints.cs` |
| Las doce fachadas, `PreviewSiigoInvoiceHandler`, sus consultas, comandos, DTO, excepciones y validadores, y `SiigoPaymentChoiceRules` | `S.Application/Invoicing`, `S.Application/CallFailures` |
| `AssignSiigoCompany*` | `S.Application/Settings` |
| `ISiigoInvoicing`, `ISiigoCompanyAssignments`, `SiigoCompanyAssignmentOutcome`, `ISiigoSettingsRepository.ReloadAsync` | `S.Application/SiigoPorts.cs` |
| `SiigoInvoicingGateway`, `SiigoCompanyAssignments` y `SiigoLegacyCodes` (su tabla pasa a `SiigoStoredCodes`, §2.3) | `B` |
| `InvoicingAssignments`, `InvoicingMoveOutcome`, `AssignmentStep.CheckOpenInvoices` y `ExpectedConnectionVersion` en toda su cadena | `I.Application`, `SiigoInvoicingProvider`, `SiigoCompanyMirror` |
| `InvoicingAccess`, `InvoicingAccessAlias`, `InvoicingModuleAlias` y la sobrecarga de `InvoicingAuthorization` que los usa | `I.Application` |
| `GetInvoicePdfQuery.FallbackName` y `GetInvoicingCallFailureQuery.Provider`: sólo los pasaba el gateway | `I.Application` |
| `SiigoInvoiceSupport.AuthorizeAsync`, `ResolveTargetAsync`, `Refuse`, `ParseKind`, `IsKind`, y `SiigoInvoiceTarget` | `S.Application/Invoicing/SiigoInvoiceSupport.cs` |
| Los tres permisos, sus definiciones, sus políticas y la categoría «Siigo» del vocabulario | `SiigoRegistration`, `PermissionVocabulary` |
| `SiigoErrorCodes` que quedan sin quien los lance, y `SiigoResolveTooEarlyException` | `S.Domain` |

**Sigue vivo, porque lo usan las rutas neutras:** `SiigoInvoicingProvider` con su `Translate`, `SiigoInvoicingOperations`,
`SiigoInvoicingFacts`, `SiigoInvoiceBuilder`, `SiigoCustomerMapper`, `SiigoPaymentRounding`, `SiigoForeignCityAnnotation`, `SiigoMissing`,
`SiigoInvoiceKind`, `SiigoOrderSource`, `ISiigoCallFailureLog`, `SiigoCallFailureMasks`, `SiigoCompanyMirror`, `FindByCompanyAsync` (la usa el
espejo), `ISiigoCompanyDirectory` y, de `SiigoInvoiceSupport`, las dos credenciales, `LeftQep` y `ErrorDetailOf`. De `SiigoErrorCodes`, los de
configuración, productos y conexión, más `Unavailable`, `UnexpectedResponse`, `InvoiceSiigoService`, `InvoicePaymentsMismatch` e
`InvoicePaymentsExceedTotal`, que lanza Siigo y traduce `Translate`. `SettingsCompanyTaken` y `SettingsCompanyInvalid` también: los lanza
`SiigoUnitOfWork` cuando el espejo guarda. Del parámetro `Provider`, el de la **lista** de fallas sigue: es el filtro de la ruta neutra.

`siigo.settings.company_id` se queda. El README decía que se retiraba en esta rebanada, pero es configuración propia de Siigo (fuera de la
tarjeta), todavía la leen los pasos de impuestos y pagos, y quitar la columna borraría datos.
Decisión tomada: conservar `company_id` como espejo y corregir el README; alternativa: retirarla con otra tarjeta; se deshace con: esa tarjeta.

### 2.3 Piezas

**Códigos guardados.** `B/SiigoStoredCodes.cs` conserva **las 38 parejas** de `SiigoLegacyCodes.Twins`, sólo en el sentido guardado → neutro,
con el código viejo escrito como literal. Es una tabla cerrada: describe filas que ya existen, así que un código `invoicing.*` nuevo ya no
necesita gemelo, y borrar una constante de `SiigoErrorCodes` no puede quitarle una entrada.

```csharp
internal static class SiigoStoredCodes
{
    public static IReadOnlyList<InvoicingStoredCodeAlias> Aliases { get; } =
        [new("siigo.connection_unavailable", InvoicingErrorCodes.ConnectionUnavailable), /* … las 38 */];
}
```

**Permiso de Siigo.** Siigo no referencia Invoicing (`SiigoLayerTests`), así que `SiigoPermissions` queda con una constante,
`SettingsManage = "invoicing.settings.manage"`, igual que Mayorista nombra `catalog.price_list.manage`. La definición y la política son las de
`InvoicingPermissions`; una prueba amarra los dos literales. Desaparecen `AddSiigoModulePermissions` y `AddSiigoModulePolicies`.
`SiigoAuthorization` conserva la doble capa (tenant, permiso y módulo `invoicing`), sin equivalencias.

**Descripción de `invoicing.settings.manage`.** El comentario de `InvoicingRegistration` esperaba que en esta rebanada volviera a hablar sólo de
la asignación. El contrato dice otra cosa: ese permiso es ahora el **único** de `/siigo/connections/…`, así que la descripción sigue nombrando la
configuración de Siigo, sin el «mientras Siigo se configure por su lado».

**Módulo retirado.** `TenantModuleKeys` separa las claves del catálogo de las que sólo se saben leer:

```csharp
/// <summary>Claves que salieron del catálogo pero siguen escritas en filas viejas. Sólo se leen: no se ofrecen, no se prenden y
/// nadie pregunta por ellas.</summary>
public static readonly IReadOnlyList<TenantModuleKey> Retired = [TenantModuleKey.Define("siigo")];
```

`TenantModuleKeys.Siigo` deja de existir (nadie puede volver a preguntar por él: no compila) y sale de `All` y de `Dependencies`.
`TenantModuleKey.Parse` busca en `All` y en `Retired`; cualquier otro texto sigue lanzando. Lo que recorre `All` (el catálogo, `/modules`, la
consola, los efectivos, la copia entre tenants, los lotes, la semilla) lo deja por fuera sin tocarlo. Hay dos excepciones que se corrigen:

- `OperatorTenantReader.ListAsync` cuenta filas activas y podría decir «29 de 28»: las dos cuentas filtran
  `TenantModuleKeys.All.Contains(module.ModuleKey)`.
- El filtro del historial de la consola usa `OperatorInput.IsModuleKey`, que también valida el alta. Se agrega `IsHistoryModuleKey`
  (`All` y `Retired`) y sólo lo usa `ListTenantHistoryValidator`: el historial de `siigo` se sigue viendo y filtrando. Prender o apagar `siigo`
  es el 422 de una clave desconocida.

El `CHECK` no cambia: mientras haya filas, tiene que aceptar `siigo`.

**Roles.** `UpdateRoleHandler` comprueba el catálogo sólo contra lo que el rol **gana**
(`EnsureKnownPermissions(systemCatalog, RoleWriteRules.Gained(role, command.Permissions))`, después de cargar el rol y de comparar la versión), la
misma medida del techo de privilegios. Un permiso retirado que ya estaba se conserva sin conceder; agregarlo a otro rol sigue siendo 422, y crear
un rol no cambia. `EnsureNoOperatorPermissions` sigue mirando todo y antes de cargar.
Decisión tomada: tolerar lo ya guardado con la regla general; alternativa: una lista de permisos retirados que se esconda en
`/authorization/roles`; se deshace con: devolver la línea a su lugar. Consecuencia: en un `PUT` con un permiso desconocido, el 404 y el 412
salen antes que el 422.

**Módulo `invoicing` en lugar del alias.** `InvoicingOpenInvoiceCheck` y `ProjectChargeElectronicInvoices` preguntan por
`TenantModuleKeys.Invoicing`; los casos de uso usan `InvoicingAuthorization.EnsureAsync` sin alias; el worker de tandas exige
`invoicing.invoice.issue`; `ServiceTypeComposer` pregunta sólo por `invoicing`. A `IntegrationProviders.Siigo` lo consume `[Invoicing]`: un tenant
con `invoicing` y sin `siigo` empieza a ver Siigo en Integraciones, que es lo que pide CA-4.

### 2.4 Migraciones

Las dos corren en el orden de siempre (Tenancy y después Authorization, dentro del candado de arranque). No cambian el modelo.

**Tenancy, `CompleteInvoicingForSiigoTenants`.** Un solo `Up`, en este orden:

1. Guarda, sólo lee: cuenta los tenants con `siigo` activo y la fila `invoicing` **apagada**. Si hay alguno, `RAISE EXCEPTION` con el conteo y no
   cambia nada.
2. `INSERT INTO tenancy.tenant_modules … SELECT … WHERE module_key = 'siigo' ON CONFLICT DO NOTHING`, el mismo de `AddInvoicingModuleKey`.

**Authorization, `CompleteInvoicingPermissionsForSiigoRoles`.** Los tres `UPDATE … array_append` de `GrantInvoicingPermissions`, con sus mismos
`WHERE`.

| Escritura del `Up` | Tabla y filas | Qué se pierde |
| --- | --- | --- |
| `INSERT` de `invoicing` con el estado y el `hidden_in_menu` de `siigo` | `tenancy.tenant_modules`: una por tenant con `siigo` y sin fila `invoicing` | Nada |
| `array_append` del equivalente | `"authorization".roles`: sólo los roles con un `siigo.*` y sin su gemelo | Nada: agrega al final |

El `Down` de las dos queda vacío, con el motivo escrito: no se sabe qué agregó ésta y qué ya estaba, y quitarlo todo dejaría sin facturar a
quien lo tenía.

Por qué la guarda y no un `UPDATE` del estado: pisaría una decisión guardada del operador, y eso lo revisa el owner. Con la guarda, él decide
en la consola por tenant (prender `invoicing` o apagar `siigo`) y se vuelve a desplegar. Es la comprobación previa de CA-2.
Decisión tomada: la migración aborta en ese caso; alternativa: prenderlo por SQL; se deshace con: otra migración.

### 2.5 Despliegue

- **Es compatible con el `RollingUpdate` de hoy, sin corte.** La versión anterior ya conoce `invoicing` y sus permisos, y las filas `siigo`
  siguen ahí: un pod viejo atiende igual con los datos nuevos, y volver a la imagen anterior no exige `Down`.
- **Las consultas vigentes son las de README § «Despliegue del retiro»:** la revisión final les sumó la exclusión de empresas en eliminación
  y la de roles que ganan acceso.
- **Antes de desplegar** se corren estas consultas de sólo lectura. La primera tiene que dar 0; las otras dicen cuántas filas va a tocar el `Up`:

```sql
SELECT count(*) FROM tenancy.tenant_modules s JOIN tenancy.tenant_modules i USING (tenant_id)
WHERE s.module_key = 'siigo' AND s.status = 'active' AND i.module_key = 'invoicing' AND i.status <> 'active';

SELECT count(*) FROM tenancy.tenant_modules s WHERE s.module_key = 'siigo'
  AND NOT EXISTS (SELECT 1 FROM tenancy.tenant_modules i WHERE i.tenant_id = s.tenant_id AND i.module_key = 'invoicing');

SELECT count(*) FROM "authorization".roles
WHERE ('siigo.invoice.issue' = ANY(permissions) AND NOT ('invoicing.invoice.issue' = ANY(permissions)))
   OR ('siigo.settings.manage' = ANY(permissions) AND NOT ('invoicing.settings.manage' = ANY(permissions)))
   OR ('siigo.calls.read' = ANY(permissions) AND NOT ('invoicing.calls.read' = ANY(permissions)));
```

- **Si la guarda aborta,** el pod nuevo no arranca y el viejo sigue atendiendo (`maxUnavailable: 0`).
- **Ventana chica:** mientras convivan los pods, alguien puede prender `siigo` o guardar un rol sólo con `siigo.*` contra el pod viejo, después de
  la migración. Se repiten las tres consultas al terminar el rollout; lo que salga se corrige en la consola o en el editor de roles.
- **Una pestaña vieja:** quien tenga abierta una versión anterior del frontend recibe 404 en esas rutas hasta recargar.
- **Frontend:** no bloquea. `parseTenantModules` acepta que falte una clave. Queda para una tarjeta `[frontend]`: sacar `siigo` del catálogo de
  módulos (conservando su etiqueta para el historial) y las entradas de `siigo-invoice` en `e2e/smoke/routes.spec.ts`.

### 2.6 Alternativas descartadas

- **Borrar en esta rama las filas y los permisos viejos.** Rompe la regla «el `Up` no borra datos» sin que el owner lo revise, y la de
  expand/contract: quitar va en otra versión.
- **Dejar las rutas viejas respondiendo 410.** El contrato dice 404.
- **Un filtro global de EF sobre `tenant_modules`.** El repo no usa ninguno, y el historial necesita leer la clave igual.
- **Que `Parse` ignore cualquier clave desconocida.** Escondería una base corrupta; la lista `Retired` es explícita.
- **Que las rutas de Siigo usen la constante de `InvoicingPermissions`.** Siigo no referencia Invoicing.

## 3. Código a imitar

- Un módulo que nombra el permiso de otro con el mismo literal: `src/Modules/Wholesale/Modules.Wholesale.Application/WholesalePermissions.cs` y
  `CompositionRootTests.ThePriceListPermissionIsCatalogsAndGoesToAdminOnly`.
- Agregar permisos a roles: `A.Infrastructure/Persistence/Migrations/20261215171821_GrantInvoicingPermissions.cs` y
  `TT.IntegrationTests/AuthorizationPermissionsMigrationTests.cs`.
- Fila de módulo y guarda que aborta: `T.Infrastructure/Persistence/Migrations/20261215165749_AddInvoicingModuleKey.cs` y
  `TT.IntegrationTests/InvoicingModuleKeyMigrationTests.cs`.
- Medir sólo lo que se agrega: `RoleWriteRules.Gained` en `A.Application/RoleCommands.cs`.
- Rutas neutras y sus pruebas: `I.Api/ElectronicInvoiceEndpoints.cs`, `TI.IntegrationTests/ElectronicInvoicesApiTests.cs` e
  `InvoicingCallFailuresApiTests.cs`.
- Una lista de valores convertidos dentro de una consulta de EF: `pageIds.Contains(value.TenantId)` en
  `T.Infrastructure/Persistence/OperatorTenantReader.cs`.

## 4. Reglas del repo que aplican

- `CLAUDE.md`: el `Up` nunca borra ni pisa datos; permiso = constante + definición + política; 403 y nunca 404 por tenant ajeno; se revisan los
  `Up` nuevos y se le informa al owner antes del merge.
- `.claude/rules/build-y-despliegue.md`: expand/contract con pods viejos; migraciones con el factory de diseño, sin `--startup-project`.
- `.claude/rules/tenancy-y-servicios.md`: partir o renombrar un permiso exige migración sobre `"authorization".roles`; el techo de privilegios
  mide sólo lo que se agrega; toda plantilla es subconjunto de `admin`.
- `.claude/rules/invoicing.md`: Invoicing no nombra a Siigo; una ruta no autoriza dos veces; los `error_code` guardados no se reescriben; el
  orden de las precondiciones y los candados no cambian.
- `.claude/rules/siigo.md`: `CredentialsAsync` para emitir y `CredentialsForIssuedAsync` para lo emitido; nada de datos del cliente en logs.
- `.claude/rules/sql-entre-modulos.md`: `InvoicingOpenInvoiceCheck` y `ProjectsSiigoCodes` leen por nombre; las pruebas que los amarran cambian
  de módulo y la regla se actualiza en la misma rama.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada por nombre, una corrida a la vez, `Invoicing:Batches:PollSeconds` en 3600.

## 5. Archivos

### Producción

| Archivo | Acción | Responsabilidad |
| --- | --- | --- |
| `T.Infrastructure/Persistence/Migrations/<fecha>_CompleteInvoicingForSiigoTenants.cs` (y Designer) | crear | Guarda y fila `invoicing` que falte |
| `A.Infrastructure/Persistence/Migrations/<fecha>_CompleteInvoicingPermissionsForSiigoRoles.cs` (y Designer) | crear | Equivalente que falte en cada rol |
| `A.Application/RoleCommands.cs` | modificar | El catálogo se comprueba contra lo que el rol gana |
| `A.Application/PermissionVocabulary.cs` | modificar | Quitar la categoría «Siigo» |
| `T.Domain/TenantModuleKey.cs` | modificar | Quitar `Siigo`, agregar `Retired`, `Parse` lee las dos listas; comentario de `Invoicing` |
| `T.Application/OperatorInput.cs`, `T.Application/ListTenantHistory.cs` | modificar | `IsHistoryModuleKey` para el filtro del historial |
| `T.Infrastructure/Persistence/OperatorTenantReader.cs` | modificar | Las dos cuentas ignoran las claves retiradas |
| `S.Api/SiigoEndpoints.cs` | modificar | Quitar 14 rutas, sus handlers y requests; comentario con el permiso nuevo |
| `S.Application/SiigoPermissions.cs`, `S.Application/SiigoAuthorization.cs` | modificar | Un permiso, un módulo, sin equivalencias |
| `S.Application/SiigoPorts.cs` | modificar | Quitar `ISiigoInvoicing`, `ISiigoCompanyAssignments`, su enum y `ReloadAsync` |
| `S.Application/CallFailures/{GetSiigoCallFailure,ListSiigoCallFailures,SiigoCallFailureDtos,SiigoCallFailureFilter}.cs` | borrar | Fachadas de fallas |
| `S.Application/Invoicing/{ConfirmSiigoAnnulment,GetSiigoInvoicePdf,GetSiigoInvoices,PreviewSiigoInvoice,ResolveSiigoInvoice,SendSiigoInvoiceWhatsApp,SiigoInvoiceAvailability,SiigoInvoiceBatches,SiigoInvoiceDto,StampSiigoInvoice}.cs` | borrar | Fachadas, DTO, excepciones y validadores |
| `S.Application/Invoicing/SiigoInvoiceSupport.cs` | modificar | Quedan credenciales, `LeftQep` y `ErrorDetailOf` |
| `S.Application/Invoicing/SiigoInvoicingOperations.cs` | modificar | La sobrecarga con el pedido ya leído pasa a privada; comentarios |
| `S.Application/Settings/AssignSiigoCompany.cs` | borrar | La ruta de la empresa |
| `S.Application/Settings/SiigoCompanyMirror.cs` | modificar | Quitar `expectedConnectionVersion` y sus dos comparaciones |
| `S.Application/Settings/SiigoSettingsSupport.cs` | modificar | Comentario del permiso |
| `S.Infrastructure/Persistence/SiigoSettingsRepository.cs` | modificar | Quitar `ReloadAsync` |
| `S.Domain/SiigoErrorCodes.cs` | modificar | Quitar las constantes sin quien las lance |
| `S.Domain/SiigoResolveTooEarlyException.cs` | borrar | Sólo la usaba el gateway |
| `I.Application/InvoicingAccess.cs` | borrar | Alias de permiso y de módulo |
| `I.Application/InvoicingAuthorization.cs` | modificar | Quitar la sobrecarga con alias |
| `I.Application/InvoicingAssignments.cs` | modificar | Queda `AssignmentWriter` con `AssignmentStep(CompanyId, Current, ProviderKey, ConnectionId)` |
| `I.Application/InvoicingPorts.cs` | modificar | `InvoicingAssignmentChange` sin `ExpectedConnectionVersion` |
| `I.Application/Invoices/{InvoiceSupport,ConfirmInvoiceAnnulment,GetInvoiceAvailability,GetInvoicePdf,GetInvoices,IssueInvoice,PreviewInvoice,ResolveInvoice,SendInvoiceWhatsApp,StampInvoice}.cs` | modificar | Sin `InvoicingAccess`; `GetInvoicePdfQuery` sin `FallbackName` |
| `I.Application/Batches/InvoiceBatches.cs`, `I.Application/CallFailures/{GetInvoicingCallFailure,ListInvoicingCallFailures}.cs` | modificar | Sin `InvoicingAccess`; el detalle de una falla, sin `Provider` |
| `I.Application/ProjectCharges/{ConfirmProjectChargeInvoiceAnnulment,GetProjectChargeInvoice,GetProjectChargeInvoiceAvailability,GetProjectChargeInvoicePdf,IssueProjectChargeInvoice,PreviewProjectChargeInvoice,ResolveProjectChargeInvoice,StampProjectChargeInvoice}.cs` | modificar | Sin `InvoicingAccess` |
| `src/Modules/Integrations/Modules.Integrations.Domain/IntegrationProviders.cs` | modificar | A Siigo lo consume `invoicing` |
| `src/Modules/Projects/Modules.Projects.Application/{ServiceTypes,ProjectsDtos}.cs` | modificar | Sólo pregunta por `invoicing`; comentarios |
| `B/SiigoLegacyCodes.cs` → `B/SiigoStoredCodes.cs` | renombrar | La tabla cerrada de códigos guardados |
| `B/SiigoInvoicingGateway.cs`, `B/SiigoCompanyAssignments.cs` | borrar | Adaptadores de las rutas viejas |
| `B/InvoicingOpenInvoiceCheck.cs`, `B/ProjectChargeElectronicInvoices.cs`, `B/InvoicingBatchItemInvoker.cs` | modificar | Módulo y permiso de Facturación electrónica, sin alias |
| `B/SiigoInvoicingProvider.cs`, `B/ProjectsSiigoCodes.cs` | modificar | Sin versión esperada; comentarios |
| `B/Registration/SiigoRegistration.cs` | modificar | Quitar registros, permisos y políticas |
| `B/Registration/InvoicingRegistration.cs` | modificar | Quitar alias, `InvoicingAccess` e `InvoicingAssignments`; `SiigoStoredCodes`; descripción del permiso |
| `B/Registration/AuthorizationRegistration.cs` | modificar | `admin` y `billing` sin `siigo.*`; sin las llamadas a los métodos retirados |
| `.claude/rules/{invoicing,siigo,sql-entre-modulos,companies}.md` | modificar | Quitar lo transitorio, los `paths` de archivos borrados y los nombres de prueba viejos |
| `README.md` | modificar | «Módulos por tenant», «Integración con Siigo» y «Facturación electrónica»: rutas, permisos, módulo, `company_id` y despliegue |

`docs/estado.md` no va en la rama: se actualiza en `develop`, al mergear.

### Pruebas

Mapa para pasar una prueba a la ruta neutra, sin cambiar lo que afirma: `/siigo-invoice` → `/electronic-invoices`, `/siigo/invoice-batches` →
`/invoicing/batches`, `/siigo/call-failures` → `/invoicing/call-failures`, `PUT /siigo/connections/{id}/company` →
`PUT /invoicing/companies/{companyId}/provider`; `siigoTotal` → `providerTotal`, `siigoErrors` → `providerErrors`, `siigoPaymentTypeId` →
`providerPaymentTypeId`, `siigoInvoiceId` → `providerInvoiceId`; y los códigos, por la tabla del README.

| Archivo | Acción | Qué pasa con sus pruebas |
| --- | --- | --- |
| `TS.IntegrationTests/RetiredSiigoRoutesApiTests.cs` | crear | Las 14 rutas dan 404; las de configuración, con un solo permiso |
| `TT.IntegrationTests/RetiredSiigoModuleApiTests.cs` | crear | Un tenant con la fila y el historial `siigo` sigue funcionando y no lo ve |
| `TT.IntegrationTests/CompleteInvoicingForSiigoTenantsMigrationTests.cs` | crear | Fila que falta, guarda y repetición |
| `TT.IntegrationTests/AuthorizationPermissionsMigrationTests.cs` | modificar | Suma la migración nueva |
| `TB/SiigoLegacyCodesTests.cs` → `TB/SiigoStoredCodesTests.cs` | renombrar | Queda `EveryStoredSiigoCodeReadsAsItsInvoicingTwin`, con las 38 parejas escritas; las de la ida se borran |
| `TB/SiigoInvoicingGatewayTranslationTests.cs`, `TB/SiigoInvoicingGatewayCallFailuresTests.cs` | borrar | Prueban el gateway. El filtro por Proveedor de facturación ya lo cubre `TheProviderFilterKeepsOnlyThatProvider` |
| `TB/InvoicingAccessRegistrationTests.cs`, `TI.UnitTests/InvoicingAccessTests.cs` | borrar | Prueban los alias. Los dos rechazos pasan a `InvoicingAuthorizationTests` |
| `TI.UnitTests/InvoicingAuthorizationTests.cs` | crear | Permiso, módulo y tenant, sin alias |
| `TB/InvoicingBatchItemInvokerTests.cs` | modificar | El permiso concedido es `invoicing.invoice.issue`; una nueva prueba que `siigo.invoice.issue` no alcanza |
| `TS.UnitTests/SiigoAuthorizationTests.cs` | modificar | Quedan las del permiso y el módulo nuevos; se van las del viejo |
| `TS.UnitTests/SiigoInvoiceTargetTests.cs`, `TS.UnitTests/SiigoPaymentChoiceValidatorTests.cs` | borrar | El orden de precondiciones lo cubren `PreviewInvoiceHandlerTests` y `GetInvoiceAvailabilityHandlerTests`; el pago nulo, `InvoicePaymentInputValidatorTests` |
| `TS.UnitTests/{SiigoAccountChange,SiigoInvoicingFacts,SiigoInvoicingOperations,SiigoProductPaging}Tests.cs` | modificar | Dobles sin `ReloadAsync` |
| `TI.UnitTests/InvoicingAssignmentsTests.cs` → `TI.UnitTests/AssignmentWriterTests.cs` | renombrar | Siguen, llamando a `AssignmentWriter.ApplyAsync`: soltar la empresa anterior, conexión sin empresa, Proveedor de facturación no registrado al soltar, facturas abiertas, mapa de estados, las dos de un cobro y `AnInvoiceOpenedAfterTheFirstCheckStillStopsTheChange`. Se borran las de `CompanyTaken`, conexión borrada, «la que ya tiene», versión esperada y `FindConnection`: eran de `InvoicingAssignments`, y lo vivo de ellas está en `AssignInvoicingProviderHandlerTests` |
| `TI.UnitTests/{InvoicingUseCaseDoubles,ProjectChargeInvoiceHarness,InvoicingCallFailureQueriesTests,GetInvoiceAvailabilityHandlerTests,InvoiceBatchReadTests,InvoiceDtoProviderTests,InvoiceSavedQueueReadTests,IssueInvoiceHandlerTests,IssueInvoiceProviderPinningTests,PreviewInvoiceHandlerTests,ProjectChargeInvoiceReaderTests,SendInvoiceWhatsAppHandlerTests,StampInvoiceHandlerTests}.cs` | modificar | Sin `InvoicingAccess`: sólo compila distinto |
| `TS.IntegrationTests/{SiigoInvoicingHarness,SiigoApiHarness,InvoiceWhatsAppHarness}.cs` | modificar | Rutas neutras, permisos `invoicing.*`, módulo `invoicing`; la asignación, por `AssignmentWriter` |
| `TS.IntegrationTests/SiigoInvoiceApiTests.cs` | modificar | Se migran todas con el mapa. `TheRealStatusAdapterSeesOpenInvoices` conserva su nombre. `WithTheModuleOff…` apaga `invoicing`, y `WithOnlyTheInvoicingModule…` se queda como el caso normal |
| `TS.IntegrationTests/{SiigoInvoiceBatchApiTests,SiigoInvoiceAnnulmentApiTests,SiigoInvoiceWhatsAppApiTests,SiigoForeignCityInvoiceTests,SiigoNoLeakTests}.cs` | modificar | Se migran todas con el mapa |
| `TS.IntegrationTests/SiigoCallFailuresApiTests.cs` | borrar | Pasan a `TI.IntegrationTests/InvoicingCallFailuresApiTests.cs`: `ADateWithoutTimeIsReadAsUtcMidnight` y los casos del filtro que allá faltan (`operation=3`, `operation=Auth,ListRead`, `status=99`, `to=ayer`). Lo demás ya está allá con otro nombre |
| `TS.IntegrationTests/SiigoInvoicingCompatibilityApiTests.cs` → `TS.IntegrationTests/SiigoAssignmentApiTests.cs` | renombrar | Se migran `InvoicingFollowsTheCurrentAssignment`, `TheEmissionReadsTheAssignmentOfInvoicingNotTheMirror`, `AvailabilityPreviewAndIssueAnswerTheSameCodeForTheSameOrder`, `APreviewPreparationThroughTheProviderPortNeverWritesInSiigo`, `ThePreviewNeverWritesInSiigo`, `ChangingTheConnectionOfACompanyReleasesTheOldOneOnce`, `AReassignmentDuringAnIssue…` y `AnIssueThatStartsDuringAReassignment…`. Se borran las de equivalencia de permisos y módulos, las `TheOld…` y `BothRoutes…` |
| `TS.IntegrationTests/SiigoSettingsApiTests.cs` | modificar | Las que usan `PUT …/company` para preparar asignan por la ruta neutra. `TwoConnectionsCannotShareACompany` y `ACompanyThatDoesNotExistIs422` se borran (`InvoicingCompaniesApiTests` y `AssignInvoicingProviderHandlerTests` cubren la ruta viva); `ACompanyHeldByADeletedConnectionCanBeTakenAgain` pasa a la neutra; `AStaleIfMatchIs412AndNoneIs428` usa `PUT …/document`; `WithoutTheModule…`, con `invoicing` |
| `TS.IntegrationTests/CompanyReferenceLockApiTests.cs` | modificar | Las dos, por la ruta neutra: 422 `invoicing.assignment.company_invalid` |
| `TS.IntegrationTests/{SiigoAccountChangeApiTests,SiigoProductLinksApiTests,SiigoTenantDataPurgerTests}.cs` | modificar | Permiso y módulo |
| `TI.IntegrationTests/ElectronicInvoicesParityApiTests.cs` → `TI.IntegrationTests/ElectronicInvoicesSiigoApiTests.cs` | renombrar | Deja de comparar rutas: cada escenario afirma literales de la neutra. Siguen `AStoredSiigoCodeReadsNeutral…`, `ASiigoOutageIsNeutral…`, `TheErrorsKeepTheirStatusWithANeutralCode` y las dos de disponibilidad |
| `TI.IntegrationTests/InvoicingConcurrencyApiTests.cs` | modificar | Se borra `TheOldAndTheNewRoute…`: la carrera la cubre `TwoCompaniesCannotTakeTheSameConnectionAtOnce`, que suma la afirmación de que el espejo dice lo mismo |
| `TI.IntegrationTests/ProjectChargeInvoicesApiTests.cs` | modificar | Se borra `TheOldRouteNamesTheProjectToo`; la neutra ya lo prueba |
| `TI.IntegrationTests/{InvoicingApiHarness,ProjectChargeElectronicInvoiceApiTests,ProjectChargeInvoicePreviewApiTests}.cs` | modificar | Sólo el módulo `invoicing` |
| `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` | modificar | 152 permisos; ver bloque 3, paso 2 |
| `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeyTests.cs` y `ValidationErrorKeys.snapshot.txt` | modificar | El ancla pasa a `ListInvoicingCallFailuresValidator`; salen las líneas de los seis validadores borrados |
| `tests/ArchitectureTests/ArchitectureTests/SiigoLayerTests.cs` | modificar | Comentario que nombra `SiigoCompanyAssignments` |
| `TT.UnitTests/{TenantModuleKeysTests,TenantModuleSetTests,TenantModuleGuardTests,OperatorReadHandlerTests}.cs`, `TT.IntegrationTests/{SeedStartupTests,TenantModulesApiTests,OperatorConsoleApiTests}.cs` | modificar | El catálogo sin `siigo` y una clave menos |
| `tests/Modules/Authorization/Modules.Authorization.UnitTests/RoleCommandsTests.cs` | modificar | Guardar un rol con un permiso retirado |
| `tests/Modules/Integrations/Modules.Integrations.UnitTests/IntegrationCatalogTests.cs`, `tests/Modules/Projects/Modules.Projects.UnitTests/ServiceTypeHandlerTests.cs`, `tests/Modules/Projects/Modules.Projects.IntegrationTests/ServiceTypesApiTests.cs` | modificar | Módulo `invoicing` |

`ApiExceptionLoggingTests` (Messaging) usa `siigo.invoice.not_found` y su ruta como texto de ejemplo: no se toca. `InvoiceMoveMigrationTests`,
`CallFailureMoveMigrationTests` e `InvoicingModuleKeyMigrationTests` prueban migraciones ya publicadas: tampoco.

## 6. Pasos

Un implementador por bloque, un commit por paso y una revisión por bloque. El orden importa: primero se completa y se tolera, después se
retira. Cada paso deja el build en verde. El RED de una prueba que no compila es la salida del build; no levanta contenedores.

### Bloque 1. Que nadie pierda acceso (CA-2)

1. **Guardar un rol con un permiso que salió del catálogo.** En `RoleCommandsTests`:
   - `UpdateKeepsAPermissionTheCatalogNoLongerHas`: un rol guardado con `["catalog.product.read", "retired.permission"]` se guarda con los
     mismos dos y otro nombre; no lanza y conserva los dos. RED: 422 `authorization.role.permission_unknown`.
   - `UpdateStillRejectsAnUnknownPermissionTheRoleDidNotHave`: agregar `"retired.permission"` a un rol que no lo tiene es
     `authorization.role.permission_unknown` y no guarda. Pasa desde el principio: fija el límite.

   Cambio: `UpdateRoleHandler` comprueba `Gained(role, command.Permissions)` después de la versión.
2. **Fila `invoicing` que falte.** En `CompleteInvoicingForSiigoTenantsMigrationTests`, migrando hasta la anterior y sembrando por SQL:
   - `ATenantWithSiigoAndNoInvoicingRowGetsItWithTheSameStatus`: uno activo y oculto, y uno inactivo, la reciben igual, con
     `source = 'backfill'`; la fila `siigo` de los dos no cambia, y un tenant sin `siigo` no recibe nada.
   - `ATenantWithSiigoOnAndInvoicingOffAbortsWithoutChangingAnything`: `PostgresException` con el conteo, `tenant_modules` idéntica y la
     migración fuera del historial.
   - `ATenantThatAlreadyHasInvoicingKeepsItsRow`: `source`, estado y fecha iguales, también con `siigo` apagado e `invoicing` prendido.

   Cambio: `CompleteInvoicingForSiigoTenants`.
3. **Permiso que falte.** En `AuthorizationPermissionsMigrationTests`,
   `ARoleSavedAfterTheFirstGrantGetsTheMissingEquivalentAndKeepsTheOldOnes`: migrado hasta la anterior, un rol
   `['siigo.invoice.issue', 'siigo.calls.read', 'invoicing.calls.read']` queda con esos tres en su orden más `invoicing.invoice.issue` al final;
   uno sin `siigo.*` no cambia, y uno que ya tenía los dos tampoco. Cambio: `CompleteInvoicingPermissionsForSiigoRoles`.

### Bloque 2. Retirar las rutas y las fachadas (CA-1, CA-3, CA-5)

1. **Mover las pruebas de comportamiento a las rutas neutras**, con las dos rutas todavía vivas. Es un refactor de pruebas: no hay RED, y la
   evidencia es que pasan contra el código sin tocar. Primero los harness, después los archivos de Siigo de la tabla y al final los de Invoicing.
   Una que no pase es una diferencia real entre rutas: se para y se informa, no se ajusta el valor esperado. Las pruebas que se borran salen en
   el paso que borra su código, y las que apagan o prenden el módulo se terminan en el bloque 3.
2. **Las rutas viejas no existen.** `RetiredSiigoRoutesApiTests.ARetiredRouteIs404` (`Theory`, las 14 con su verbo), con un cliente autenticado del
   tenant que tiene todos los permisos, el módulo prendido y un pedido facturado: 404 sin `code` en todas, y la factura, la tanda y la falla sembradas
   siguen en `GET …/electronic-invoices`, `GET …/invoicing/batches/{id}` y `GET …/invoicing/call-failures/{id}`. RED: 2xx o un 4xx con `code`, según
   la ruta. Sin sesión siguen dando 401, por la política por defecto. Cambio: quitar las rutas, las fachadas, sus registros, `ISiigoInvoicing` y
   `SiigoInvoicingGateway`, y actualizar `ValidationErrorKeyTests` con su snapshot.
3. **Los códigos guardados se siguen leyendo.** `SiigoStoredCodesTests.EveryStoredSiigoCodeReadsAsItsInvoicingTwin`: las 38 parejas, escritas a mano
   en la prueba y copiadas de `Twins` antes de borrarlo, pasadas por `InvoicingStoredCodes.Neutral`; y son exactamente 38. RED: `SiigoStoredCodes` no
   existe. De punta a punta, `AStoredSiigoCodeReadsNeutral…`: una fila con `siigo.invoice.siigo_service` responde
   `invoicing.invoice.provider_service`. Cambio: `SiigoStoredCodes`, y borrar `SiigoLegacyCodes` y las constantes que queden sin uso.
4. **Un solo camino para asignar.** `AssignmentWriterTests` con la firma nueva de `AssignmentStep` (RED: no compila) y, en integración,
   `CompanyReferenceLockApiTests` y `ChangingTheConnectionOfACompanyReleasesTheOldOneOnce` por la ruta neutra: el espejo termina con una sola empresa
   por conexión y una sola entrada de auditoría `siigo.settings.updated` por conexión tocada. Cambio: quitar `InvoicingAssignments`,
   `ISiigoCompanyAssignments`, `ExpectedConnectionVersion`, `CheckOpenInvoices` y `ReloadAsync`.

### Bloque 3. Retirar los permisos y el módulo (CA-1, CA-2, CA-4, CA-5)

1. **Sin alias.** `InvoicingAuthorizationTests`: `TheInvoicingPermissionAndModulePass`, `TheOldSiigoPermissionIsDenied` (403 `authorization.denied`),
   `WithTheModuleOffItIsNotEnabled` (403 `tenancy.module_not_enabled`) y `AnotherTenantIsDenied`. En `InvoicingBatchItemInvokerTests`,
   `ARequesterWithOnlyTheOldSiigoPermissionIsForbidden` da `Failed` con `invoicing.batch.forbidden`. RED: la del invocador pasa hoy por el alias; las
   de la autorización fijan la única sobrecarga que queda. Cambio: borrar `InvoicingAccess` y sus usos, y poner `TenantModuleKeys.Invoicing` en los
   dos adaptadores.
2. **Un solo permiso para configurar Siigo.** En `CompositionRootTests`:
   - `NoSiigoPermissionIsRegistered`: ninguna definición, plantilla, rol ni política empieza por `siigo.`, y ninguna categoría es «Siigo».
   - `TheSiigoSettingsPermissionIsTheInvoicingOne`: `SiigoPermissions.SettingsManage`, `InvoicingPermissions.SettingsManage` y el literal
     `invoicing.settings.manage` son el mismo.
   - `TheInvoicingSettingsPermissionNamesTheSiigoSettings`: la descripción contiene «Siigo», ahora sin condición.
   - El total de permisos baja de 155 a **152**. Salen `TheSiigoPermissionsRequire…`, `TheSiigoEquivalentsAre…` y `TheSiigoPoliciesAccept…`.

   En `RetiredSiigoRoutesApiTests`, `TheConnectionSettingsNeedOnlyTheInvoicingPermission`: `GET …/siigo/connections/{id}/settings` da 200 con sólo
   `invoicing.settings.manage` y 403 con sólo `siigo.settings.manage`. `SiigoAuthorizationTests` queda con un permiso y un módulo. Cambio:
   `SiigoPermissions`, `SiigoAuthorization`, `SiigoRegistration`, `AuthorizationRegistration`, `PermissionVocabulary` y la descripción.
3. **La conexión, visible con `invoicing`** (CA-4). `IntegrationCatalogTests`: a Siigo lo consume `[Invoicing]`, y con un tenant que sólo tiene sus
   dependencias, `orders` e `invoicing`, se ofrece. `ServiceTypeHandlerTests`: el código de Siigo sale con `invoicing` y no sale sin él. Cambio:
   `IntegrationProviders` y `ServiceTypeComposer`.
4. **El módulo sale del catálogo y su fila no rompe nada.** En `TenantModuleKeysTests`: `siigo` no está en `All`; `Parse("siigo")` devuelve la clave de
   `Retired`, y `Parse("inventada")` sigue lanzando; ninguna clave está en las dos listas; `FromStored` con la clave retirada no la da en `Stored` ni en
   `Effective`. En `RetiredSiigoModuleApiTests`, con un tenant que tiene la fila `siigo` activa y un cambio `siigo` en su historial, escritos por SQL:
   - `TheTenantKeepsWorkingAndSiigoIsNotListed`: `GET …/modules` da 200 sin `siigo` y con `invoicing` prendido; `GET …/authorization/catalog`, 200 sin
     ningún `siigo.*`.
   - `TheOperatorCountsOnlyCatalogModules`: en la lista de la consola, los activos no suman la fila retirada y nunca pasan del total.
   - `TheHistoryStillShowsAndFiltersSiigo`: el historial la trae, y `?module=siigo` da 200 con ese lote.
   - `SwitchingSiigoOnIs422`: el lote que nombra `siigo` responde 422 `validation.failed` y no cambia la fila.
   - `ARoleWithRetiredPermissionsCanStillBeSaved`: un rol sembrado por SQL con `siigo.invoice.issue` e `invoicing.invoice.issue` se guarda con los dos
     y responde 200.

   RED: `Retired` no compila y, con sólo sacar `siigo` de `All`, las lecturas dan 500. Cambio: `TenantModuleKey`, `OperatorInput`, `ListTenantHistory` y
   `OperatorTenantReader`, y los conteos y listas literales de las demás pruebas del catálogo.
5. **Documentos.** `README.md` y las cuatro reglas, en un commit `docs:`. Sin prueba. Cierre: `git grep` de `siigo-invoice`,
   `siigo/invoice-batches`, `siigo/call-failures`, `SiigoLegacyCodes`, `SiigoInvoicingGateway`, `InvoicingAccess` y «rebanada 7» en `src`, `README.md` y
   `.claude` sólo puede devolver migraciones publicadas y el recuento de lo que se retiró. Después, la integración completa de Siigo e Invoicing, una a
   la vez.

## 7. Atajos prohibidos

- Escribir en un `Up` algo que borre o pise datos (borrar filas, quitar elementos de un arreglo, cambiar un estado, quitar tablas o columnas), o
  estrechar el `CHECK`.
- Editar una migración ya publicada para no crear una nueva.
- Que `TenantModuleKey.Parse` devuelva `null` o ignore cualquier clave desconocida, o atrapar su excepción.
- Tolerar en `UpdateRoleHandler` un permiso desconocido que el rol **no** tenía, o quitarlo en silencio de lo que se guarda.
- Dejar una clase, un alias o una política vieja «por si acaso», registrada y sin quien la use.
- Dejar en `SiigoStoredCodes` sólo los códigos que hoy aparecen en la base: van los 38.
- Borrar una prueba de comportamiento vivo sin decir en el commit cuál la cubre, o cambiar su valor esperado para que pase por la ruta neutra.
- Generar lo esperado de la prueba de códigos desde la misma tabla que se prueba.
- Que Siigo referencie a Invoicing, o que Invoicing nombre a Siigo, para ahorrarse el literal amarrado.
- Quitar a Siigo de la descripción de `invoicing.settings.manage`.

## 8. Lo que queda al criterio del implementador

- El texto exacto de los comentarios, de la excepción de la guarda y de la descripción del permiso, en español y tuteando.
- El orden de los commits dentro de cada paso, y partir en dos el paso 1 del bloque 2 si el diff queda muy grande.
- Los nombres de los ayudantes de prueba y de los harness (por ejemplo, si `EnableSiigoAsync` pasa a `EnableInvoicingAsync`).
- El umbral de 2000 reglas de `ValidationErrorKeyTests`, si al irse seis validadores queda por debajo: se baja lo justo y se dice en el commit.
- Qué constantes de `SiigoErrorCodes` quedan sin uso: se comprueba con una búsqueda, no con esta lista.

## Decisión pendiente del owner

No frena la rama: se construye y se mergea sin borrar nada.

**1. ¿Se limpian los datos viejos que esta rama deja sin uso?** El contrato aprobado dice que los permisos se retiran «también de los roles
guardados», y la regla del repo dice que un `Up` no borra datos sin que el owner lo revise. Esta rama deja de reconocerlos, pero no los borra: en ese
punto se desvía del contrato hasta que haya respuesta.

| Escritura posible | Tabla y filas | Qué se perdería |
| --- | --- | --- |
| Quitar los tres `siigo.*` de cada rol | `"authorization".roles`: todo rol que los tenga, incluido «Facturación» | Qué permisos viejos tenía cada rol. Ya no conceden nada |
| Borrar la fila `siigo` y sacar la clave del `CHECK` | `tenancy.tenant_modules`: una fila por tenant que tuvo Siigo | Desde cuándo lo tuvo, quién lo prendió (`source`, `note`), si estaba activo y si estaba oculto |

El historial (`tenancy.tenant_changes`) no se toca en ninguna opción, así que `Retired` se queda siempre.

- **A. Dejarlos ahí.** No se ven en las pantallas ni conceden acceso, y volver a la versión anterior sigue siendo posible sin tocar la base. Queda
  pendiente: las filas siguen en la base, y `GET …/authorization/roles` devuelve los códigos viejos, que la pantalla no muestra.
- **B. Limpiarlos después.** Una tarjeta aparte, cuando esta versión lleve un tiempo estable en producción y las consultas de §2.5 den cero. Completa
  el contrato y respeta «quitar va en otra versión». Necesita la aprobación expresa del owner sobre la tabla de arriba.
- **C. Limpiarlos en este mismo despliegue.** Durante el rollout la versión anterior sigue viva, un rollback la dejaría sin esas filas, y lo borrado
  no vuelve.

Recomendación: **B**. Esta rama sale sin borrar (A) y la limpieza va en su propia tarjeta. Cuesta una tarjeta y un despliegue más.
