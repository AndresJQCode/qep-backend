# 846 - Importar clientes por Excel: sin CUC, reconocer al cliente por su teléfono

- Tarjeta: 846 `[backend]`. Rama: `feat/customer-import-phone-match-846`, desde `develop` `1996111f4`. Clase compleja.
- Risk: medio. Una fila que hoy crea pasa a editar un cliente existente. Sin migración, ruta, permiso ni columna nuevos.

Rutas cortas: `C.` = `src/Modules/Customers/Modules.Customers.`, `TU` = `tests/Modules/Customers/Modules.Customers.UnitTests`,
`TI` = `tests/Modules/Customers/Modules.Customers.IntegrationTests`.

## 1. Qué y por qué

Hoy una fila sin CUC siempre se trata como cliente nuevo. Si el teléfono ya es de un cliente, la importación crea un duplicado y la etiqueta
queda en el nuevo.

**Pedido literal (tarjeta):** «El owner aprobó que una fila sin CUC cuyo teléfono coincida con **un solo** cliente activo lo actualice y le sume
las etiquetas, y que si coincide con varios salga como error de fila.»

Comportamiento pedido (fila sin CUC):

- Se compara el teléfono normalizado a E.164 con los clientes activos y no fusionados del tenant, en una sola consulta por archivo.
- Un solo cliente: la fila lo actualiza con las mismas reglas de una fila con CUC (celdas vacías de documento, dirección y ciudad conservan lo
  guardado) y le suma las etiquetas, salvo D1 y D2.
- Varios clientes: error de fila, sin escribir nada de esa fila.
- Ninguno, o teléfono que no se puede normalizar: crea, como hoy.

Contrato:

- Ruta, permiso y columnas: no cambian.
- Error de fila nuevo: `customers.import.row.phone_ambiguous`, campo `Phone`.
- La fila que coincide sale en los importados con acción `updated`. Si el cliente sigue incompleto (D1), sale sin CUC.
- Una fila con CUC no cambia en nada.

Decisiones del owner (2026-12-26, «apruebo ambas»):

- **D1.** Teléfono de un cliente incompleto (p. ej. llegó por WhatsApp): se completa si la fila trae los datos que exige un alta; si no, sólo se
  le suman las etiquetas y queda incompleto; sin CUC que devolver en los importados.
- **D2.** El teléfono coincide pero la fila trae un documento distinto al guardado: otra persona, se crea como hoy.

Criterios de aceptación:

- **CA1** Sin CUC y con el teléfono de un cliente activo completo: no se crea otro, queda `updated` y tiene la etiqueta nueva además de las que
  tenía.
- **CA2** El mismo teléfono escrito con otro formato (con o sin indicativo) también coincide.
- **CA3** Teléfono de dos clientes activos: `phone_ambiguous`, y las demás filas se importan.
- **CA4** El teléfono de un cliente inactivo, fusionado o de otro tenant no coincide.
- **CA5** Una fila con nombre, teléfono y etiqueta, sin documento, funciona contra un cliente existente aunque el tenant exija documento al crear.
- **CA6** Una fila que coincide con un cliente incompleto no tumba el archivo.
- **CA7** Cliente incompleto y fila con los datos que exige un alta: el cliente queda completo y con las etiquetas.
- **CA8** Cliente incompleto y fila sin esos datos: sólo se le suman las etiquetas y sigue incompleto.
- **CA9** Teléfono que coincide, pero con un documento distinto al guardado: se crea otro cliente y el existente no cambia.

Prototipo: no hay
Necesidad: ninguna
Evidencia: ninguna

Al cerrar se crea una tarjeta `[frontend]` para traducir `phone_ambiguous` y aceptar un importado sin CUC.

## 2. Diseño

El dominio no cambia: se reutilizan `Customer.Update`, `Customer.Complete` y `Customer.Create`. Todo entra en Application, más una consulta en
Infrastructure.

### 2.1 Orden en `ImportCustomersHandler`

Lo nuevo va en negrita; el resto conserva su orden.

1. Archivo, columnas, tope de filas y archivo vacío.
2. **`MatchPhonesAsync`**: a quién apunta cada fila sin CUC, con una consulta. Va antes de validar porque decide qué reglas se le aplican.
3. `ValidateRowsAsync`: campos, duplicado en el archivo, ciudad, clasificación y Retefuente. **Una fila con coincidencia no exige los datos de
   alta.**
4. `ResolveCucTargetsAsync`, sin cambios.
5. **`ResolvePhoneTargets`**: pone el `TargetId` o reporta `phone_ambiguous`.
6. `RemoveExistingIdentificationsAsync`, sin cambios: ya compara al dueño del documento con el `TargetId`.
7. Bloqueos de empresa. `LockIdsFor` ya incluye todo `TargetId`, también los que vienen del teléfono.
8. `LoadUpdateTargetsAsync`: **decide aquí, con el cliente ya cargado, si la fila sólo suma etiquetas**.
9. `PlanTagsAsync` y `PlanCompanyLinksAsync`, sin cambios de lógica.
10. `CreateOrUpdateCustomersAsync`: **actualiza, completa, sólo etiqueta o crea**.
11. `ApplyCompanyLinks`, `ApplyTags`, auditoría y guardado.

### 2.2 La consulta

En `ICustomerRepository`, junto a las otras consultas por lote de la importación, y en `CustomerRepository`:

```csharp
/// Todos los clientes activos y sin fusionar de cada teléfono E.164. Un número sin coincidencia no aparece.
Task<IReadOnlyDictionary<string, IReadOnlyList<CustomerPhoneOwner>>> FindActiveOwnersByPhoneE164Async(
    Guid tenantId, IReadOnlyCollection<string> phonesE164, CancellationToken cancellationToken);

public sealed record CustomerPhoneOwner(CustomerId Id, IdentificationType? IdentificationType, string? IdentificationNumber);
```

`AsNoTracking`, proyección sin cargar entidades, `TenantId == tenantId && PhoneE164 != null && phones.Contains(PhoneE164) && IsActive &&
MergedIntoId == null`. Con la colección vacía no consulta. Usa `IX_customers_tenant_phone_e164`: **sin migración**. Un cliente con `phone_e164`
nulo (teléfono guardado que no normaliza) no coincide.

### 2.3 La decisión por fila: `ExcelCustomerPhoneMatcher`

Pieza pura y pública, como `ExcelCustomerRowDeduplicator`, en `C.Application/ExcelCustomerPhoneMatcher.cs`:

```csharp
public sealed record ExcelRowPhoneMatch(string PhoneE164, CustomerId? TargetId)
{
    public bool IsAmbiguous => TargetId is null;
}

public static class ExcelCustomerPhoneMatcher
{
    public static IReadOnlyDictionary<int, string> PhonesByRow(
        IReadOnlyList<ExcelCustomerRow> rows, IPhoneNumberNormalizer phoneNormalizer);

    public static IReadOnlyDictionary<int, ExcelRowPhoneMatch> Match(
        IReadOnlyList<ExcelCustomerRow> rows,
        IReadOnlyDictionary<int, string> phonesByRow,
        IReadOnlyDictionary<string, IReadOnlyList<CustomerPhoneOwner>> ownersByPhone);
}
```

La llave es `RowNumber`. Una fila sin entrada en `Match` sigue el camino de hoy, con las mismas reglas, códigos y `Field`.

- **Teléfono.** `phoneNormalizer.ToE164(row.Phone, Customer.ColombiaCountryCode)`: el mismo normalizador y el mismo país con que el alta por Excel
  llena `phone_e164` (`Customer.Create` con `Country = CO`). `null` no participa.
- **Con CUC** (la celda no está en blanco, aunque sea inválido) no participa.
- **Cero dueños:** sin entrada. **Dos o más:** ambigua, traiga o no documento.
- **Un dueño:** apunta a él, salvo que la fila traiga un **documento distinto** (D2), y entonces no tiene entrada.

**Documento distinto.** Hace falta que la fila traiga tipo y número y que el cliente tenga documento. Es distinto si cambia el tipo (texto
recortado, sin mayúsculas, contra `ToWireValue()`) o si cambia `CustomerIdentificationNumbers.Normalize(número)`. Así `900.111.111-1` y
`900111111-1` son el mismo. Se compara el texto del tipo, sin `IdentificationTypeParser.Parse`, porque la fila todavía no está validada. Medio
par no es un documento: la fila coincide y sale con el error de siempre (`identification_number_required` o `identification_incomplete`).

| Cliente guardado | Fila | Resultado |
| --- | --- | --- |
| Con documento | Sin documento, o el mismo | Actualiza; en blanco conserva el guardado |
| Con documento | Otro documento | D2: crea. Si ese documento es de un tercero, `identification_taken` como hoy |
| Sin documento | Con documento | Actualiza o completa, y le pone el documento. Si es de un tercero, `identification_taken` |
| Varios con ese teléfono | Cualquiera | `phone_ambiguous` |

**Varias filas hacia el mismo cliente.** Hoy dos filas con el mismo CUC y sin documento se aplican en orden, gana la última y las etiquetas se
suman una vez; con el mismo documento, la segunda es `duplicate_in_file`. Por teléfono es igual, y también si una llega por CUC y otra por
teléfono. `Match` compara sólo contra lo guardado en la base. Lo que las filas anteriores del archivo le escriben a un cliente lo mira
`LoadUpdateTargetsAsync` (§2.6), que sabe cuáles se van a escribir: una fila rechazada o que sólo suma etiquetas no asigna documento, y una
fila con CUC sí. Dos filas nuevas con el mismo teléfono y sin cliente previo siguen creando dos.

### 2.4 Las reglas de campo

`ExcelCustomerRowRules` ya sabe no exigir documento ni ciudad con una política que no los pide. Se le agrega:

```csharp
/// La fila que apunta a un cliente que ya existe: vacío es «no se envía»; medio par sigue siendo un error.
public static ExcelCustomerRowRules ForExistingCustomer { get; } =
    new(new CustomerFieldPolicy(new FieldRequirement(false, false), new FieldRequirement(false, false)));
```

`ValidateRowsAsync` recibe el resultado de `Match`: con entrada usa `ForExistingCustomer`; sin entrada, las reglas con la política del tenant.
La fila con entrada pasa también por estas últimas y guarda sus errores en `CandidateRow.CreationErrors`; sin errores, cumple. Ésa es la definición de «los datos
que exige un alta»: la política del tenant más las reglas de fila, evaluadas **sobre la fila sola**. El tipo de persona no cuenta: la
importación no lo exige (`ImportIgnoresOnCustomerSave`).

`Partition` corre igual y antes: `duplicate_in_file` no cambia. Una fila ambigua con un campo malo reporta primero el campo, como pasa con
`cuc_not_found`.

### 2.5 `CandidateRow`

Se suman `IReadOnlyList<ImportRowError> CreationErrors` y, al final, `ExcelRowPhoneMatch? PhoneMatch = null` y `bool TagsOnly = false`.
`AsNewCustomer()` quita `TargetId` y `PhoneMatch`. Con `TagsOnly`:

- `AsTagsOnly()` deja `Type` y `Number` en `null`: la fila no va a escribir su documento, y el plan de empresas no puede tomarlo como el número
  que ese cliente tendrá.
- `CompanyNumber` devuelve `null`: «Empresa» no se aplica (D1 dice «sólo se le suman las etiquetas»).

Se hace en `LoadUpdateTargetsAsync`, después de `RemoveExistingIdentificationsAsync`: una fila cuyo documento es de otro cliente sigue saliendo
como `identification_taken` y no etiqueta al del teléfono.

`ResolvePhoneTargets(List<CandidateRow>, List<ImportRowError>)` pone el `TargetId`, o agrega
`new ImportRowError(fila, "customers.import.row.phone_ambiguous", "More than one active customer has that phone. Add the Cuc of the one to update.",
nameof(ExcelCustomerRow.Phone), ToRowData(...))`.

### 2.6 Carga y rechazos por fila

`LoadUpdateTargetsAsync`, para una fila con `TargetId`:

1. **Inactivo o fusionado entre la consulta y la carga:** `customer_inactive`, el código que ya existe, con `Field = Phone` cuando la fila llegó
   por teléfono (`Cuc` cuando llegó por CUC). Un fusionado siempre está inactivo.
2. **La coincidencia se vuelve a mirar** (sólo filas por teléfono). Si el `PhoneE164` del cliente cargado ya no es el de la fila, o la fila trae
   un documento distinto del que el cliente va a tener (el último que le escribe una fila anterior del archivo o, si ninguna, el guardado), la
   fila deja de apuntar a él: con `CreationErrors`, salen esos errores; sin ellos sigue como alta, y su documento se vuelve a comprobar contra
   la base (`identification_taken`).
3. **Incompleto y sin los datos del alta:** `AsTagsOnly()` y sigue, sin los chequeos de abajo.
4. Documento guardado con letras y jurídica sin NIT: los dos chequeos de hoy, también para los que se van a completar.
5. **Documento no permitido en el país** (sólo filas por teléfono): si el documento que quedaría (`fila ?? guardado`) no vale en el país que
   quedaría (`IdentificationType.IsAllowedFor`), sale `customers.import.row.identification_type_invalid`, campo `IdentificationType`. Sin esto,
   `Update` o `Complete` lanzan `DocumentTypeNotAllowed` y tumban el archivo; pasa con un cliente extranjero y una fila con CC sin ciudad.

Si otra escritura cambia al cliente entre la carga y el guardado, `Customer.Version` responde 412, como hoy.

### 2.7 Escritura

Lo que `Update` y `Complete` reciben se arma una sola vez, en dos ayudantes privados que salen del bloque actual sin cambiar lo que hace una fila
con CUC:

```csharp
private static CustomerIdentification? MergedIdentification(CandidateRow row, Customer customer);
private static CustomerContactInfo MergedContact(CandidateRow row, Customer customer);
```

- **Sólo etiquetas:** no toca al cliente; lo pone en `customersByRow` y agrega el importado con `customer.Cuc` (`null`).
- **Completo:** `customer.Update(...)`, como hoy.
- **Incompleto:** `customer.Complete(...)`, como `UpdateCustomerHandler`: CUC de `CucFormatter.Build` con el departamento de la fila
  (`ForeignDepartmentCode` si no hay ciudad), `CustomerMapping.ToFirstAddress(...)` para la libreta, `customer.PersonType`, y
  `MergedIdentification` para no borrar el documento de un incompleto del POS.
- Después de `Update` o `Complete`, `SetWithholdingTaxRates` con `KeptWithholdingsAsync`, como hoy.
- **Qué rama toca** se mira al escribir (`customer.IsComplete`): si dos filas completan al mismo incompleto, la primera completa y la segunda
  actualiza.
- **CUC:** `NextBatchAsync` recibe las filas que crean más los clientes **distintos** que se van a completar, y se consumen en orden de archivo.
- **El teléfono de un extranjero.** `Update` recalcula `phone_e164` con el país del cliente. Un `3001234567` que coincidió como colombiano
  dejaría sin número a un cliente con país `ES`. En una fila por teléfono, si el país que queda no es `CO`, `MergedContact` escribe
  `PhoneMatch.PhoneE164`; si es `CO`, el texto de la fila, como hoy.
- **Empresa:** un cliente completado se vincula como cualquiera.
- **Auditoría:** el evento único del archivo, sin `customers.customer.completed` por cliente.

### 2.8 Contrato

`ImportedCustomerRow.Cuc` (`C.Application/CustomersDtos.cs`) pasa a `string?`. Lo consume `qep-frontend`:
`src/features/customers/types/customer-import.ts` lo tipa `string` e `import-customers-modal.tsx` escribe `CUC {row.cuc}`. Con `null` no se
rompe, pero muestra «CUC» sin valor hasta la tarjeta `[frontend]`. En el backend sólo lo leen pruebas. `Name` sigue siendo el de la fila.

### 2.9 Decisiones

Decisión tomada: la consulta vive en `ICustomerRepository`; alternativa: `ICustomerPhoneDirectory`, que es el puerto de Mensajería; se deshace con: mover el método.
Decisión tomada: el documento distinto se decide por tipo y número normalizado; alternativa: comparar el texto exacto, como `FindExistingIdentificationsAsync`; se deshace con: cambiar la comparación en `ExcelCustomerPhoneMatcher`.
Decisión tomada: un cliente guardado sin documento coincide y toma el de la fila; alternativa: tratarlo como otra persona; se deshace con: cambiar esa condición en `ExcelCustomerPhoneMatcher`.
Decisión tomada: con varios clientes en el teléfono el documento no desambigua; alternativa: actualizar al que tenga el documento de la fila; se deshace con: una rama en `ExcelCustomerPhoneMatcher`.
Decisión tomada: dentro del archivo, el primer documento que recibe un cliente sin documento cuenta como guardado para las filas siguientes; alternativa: que gane la última fila; se deshace con: quitar ese seguimiento en `ExcelCustomerPhoneMatcher`.
Decisión tomada: los datos que exige un alta se miden sobre la fila sola, aunque el incompleto ya tenga documento; alternativa: contar lo guardado; se deshace con: validar la fila combinada con el cliente.
Decisión tomada: una fila que sólo suma etiquetas ignora sus demás celdas, «Empresa» incluida, y sale `updated` sin CUC aunque no traiga etiquetas; alternativa: rechazarla con los errores del alta si no trae etiquetas; se deshace con: una condición en `LoadUpdateTargetsAsync`.
Decisión tomada: si el cliente se inactiva o se fusiona durante la importación se reutiliza `customer_inactive` con campo `Phone`; alternativa: crear uno nuevo; se deshace con: cambiar esa rama de `LoadUpdateTargetsAsync`.
Decisión tomada: el documento no permitido en el país se reporta por fila sólo cuando la fila llegó por teléfono; alternativa: también con CUC, donde hoy tumba el archivo con 422; se deshace con: quitar la condición `PhoneMatch is not null`.
Decisión tomada: completar desde el Excel no publica `customers.customer.completed` por cliente; alternativa: publicarlo como el `PUT`; se deshace con: un `auditPublisher.Publish` en la rama que completa.

### 2.10 Celdas vacías que conservan (decisión del owner, 2026-12-26: «aprobado»)

En una fila **reconocida por teléfono** (`PhoneMatch` con `TargetId`), una celda vacía de `Email`, `Razon Social`, `Excedente Iva` o `Retefuente`
conserva lo que el cliente ya tiene, igual que documento, dirección y ciudad. Vale para `Update` y para `Complete`. Una fila con CUC sigue como
hoy: ahí vacío borra el correo y la razón social, pasa «Excedente Iva» a «No» y, si la columna viene, quita la retefuente. Una celda con valor
escribe ese valor en los dos casos, también un «No» explícito.

Cabe en `MergedContact` y en los argumentos de `Update`, `Complete` y `SetWithholdingTaxRates`. «Excedente Iva» necesita distinguir vacío de «No»:
si la fila ya llega con el valor resuelto, se conserva la celda original hasta la escritura; no se deduce «vacío» de un `false`.

### 2.11 Alternativas descartadas

- **Camino corto: `MatchActiveAsync` y copiar el `TargetId`.** Devuelve sólo el primero por número: no detecta varios (CA3).
- **`ListByPhoneE164Async` por fila:** una consulta por fila en un archivo de hasta miles.
- **Resolver el teléfono después de validar:** la fila sin documento ya habría sido rechazada (CA5).
- **Quitar la exigencia de documento y volver a comprobarla en el handler:** duplica las reglas y puede cambiar códigos o `Field`.
- **`try/catch` de dominio por fila:** el agregado es compartido por varias filas y esconde la causa; el repo adelanta el chequeo.
- **Que `Customer.Update` acepte incompletos:** rompe el invariante; `Complete` ya existe.
- **Índice único por teléfono:** varios clientes comparten teléfono legítimamente, y exigiría migración.

## 3. Código a imitar

| Pieza | Ejemplo |
| --- | --- |
| `ExcelCustomerPhoneMatcher` y sus pruebas | `ExcelCustomerRowDeduplicator` en `C.Application/ImportCustomers.cs`; `TU/ExcelCustomerRowDeduplicatorTests.cs` |
| `FindActiveOwnersByPhoneE164Async` | `FindIdsByIdentificationNumberAsync` (forma) y `FindExistingPhonesE164Async` (filtro) en `C.Infrastructure/Persistence/CustomerRepository.cs` |
| `ResolvePhoneTargets` | `ResolveCucTargetsAsync` en `C.Application/ImportCustomers.cs` |
| Completar | La rama `!customer.IsComplete` de `C.Application/UpdateCustomer.cs` |
| Pruebas del handler | `TU/ImportCustomersCompanyTests.cs` (`Bed`) |
| Integración de la consulta | `TI/CustomerPhoneDirectoryTests.cs` (`MatchActiveFiltersBeforePickingTheOldest`) |
| Integración por HTTP | `TI/CustomerStatusAndImportApiTests.cs`; `SeedIncompleteAsync`, `CreateTagAsync` y `AssignTagsAsync` en `TI/CustomersApiHarness.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Convenciones del backend»: capas, `tenantId` en todo método de repositorio, contrato pensado para la pantalla.
- `CLAUDE.md`, «Reglas duras»: TDD con evidencia; el `Up` no borra datos (aquí no hay migración); la rama no toca `docs/estado.md`.
- `CLAUDE.md`, «Verificación» y «Ejecución de planes: por bloques»: integración filtrada por nombre; el implementador no corre el gate.
- `CLAUDE.md`, «Gotchas generales»: los `.cs` se editan con la herramienta de edición; rutas absolutas del worktree.
- `.claude/rules/customers.md`: un cliente puede ser `Incomplete` (trata el `null` de `Cuc`, documento y país), `FindExistingIdentificationsAsync`
  sigue viendo a los incompletos, `CustomerIdentificationNumbers.Normalize` no se toca y la importación nunca quita etiquetas.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica va en unitarias; integración sólo para la consulta y el HTTP, con `RentAsync()`.

## 5. Archivos

Crear:

- `C.Application/ExcelCustomerPhoneMatcher.cs`: `ExcelRowPhoneMatch` y `ExcelCustomerPhoneMatcher`.
- `TU/ExcelCustomerPhoneMatcherTests.cs`: la decisión por fila.
- `TU/ImportCustomersTestBed.cs`: el `Bed` de `ImportCustomersCompanyTests` y sus dobles, movidos para compartirlos; recibe el normalizador, y el
  doble de `ICucGenerator` guarda los `count` pedidos.
- `TU/ImportCustomersPhoneMatchTests.cs`: el handler.
- `TI/CustomerImportPhoneMatchApiTests.cs`: la consulta contra Postgres y la importación por HTTP.

Modificar en `src/`:

- `C.Application/ICustomerRepository.cs`: el método nuevo y `CustomerPhoneOwner`.
- `C.Infrastructure/Persistence/CustomerRepository.cs`: la consulta.
- `C.Application/ImportCustomers.cs`: `ForExistingCustomer`, el orden del handler, `CandidateRow`, carga y escritura; y los comentarios que dicen
  que sin CUC siempre se crea.
- `C.Application/CustomersDtos.cs`: `ImportedCustomerRow.Cuc` nulo y su comentario.
- `C.Application/IExcelCustomerImporter.cs`: el comentario de `CustomerImportColumns.Cuc`.

Modificar en `tests/`, los cinco dobles de `ICustomerRepository`:

- `TU/CustomerWriteDoubles.cs`: `FakeCustomerRepository` con el filtro real (tenant, activo, sin fusionar) y registro de cada llamada.
- `TU/EngagementTestBed.cs`, `TU/CustomerWhatsAppDirectoryRaceTests.cs`, `tests/Bootstrapper/Bootstrapper.UnitTests/PosCustomerLookupTests.cs` y
  `tests/Bootstrapper/Bootstrapper.UnitTests/ShopifyAdaptersTestDoubles.cs`: `NotSupportedException`.
- `TU/ImportCustomersCompanyTests.cs`: usa el `Bed` compartido, sin cambiar lo que afirma.
- `TU/ExcelCustomerRowRulesTests.cs`: las reglas de `ForExistingCustomer`.
- `TI/CustomerStatusAndImportApiTests.cs`: sólo para compilar: `imported.Cuc.Length` lee ahora un `string?`.

Documentos:

- `README.md`, «Clientes: importación por Excel y etiquetas»: la coincidencia por teléfono, D1, D2 y el código nuevo. Además se corrige «sin ellos
  el cliente nace `Incomplete`»: el código lo crea completo (`Customer.Create`).
- `.claude/rules/customers.md`: una regla: el teléfono se resuelve antes de validar, y un incompleto se completa o sólo se etiqueta, nunca pasa por
  `Update`.

No se tocan migraciones, `C.Domain`, `C.Api`, `ICustomerPhoneDirectory`, el registro de dependencias, `docs/estado.md` ni `docs/glosario.md`.

## 6. Pasos

Un commit por paso. Un RED de compilación se demuestra con el build, sin contenedores. Las pruebas del handler usan `LibPhoneNumberNormalizer`,
visible para `TU`: `PlusNormalizer` antepone `+57` a todo y no distingue formatos ni países.

### Bloque 1: reconocer

1. **La decisión por fila** (CA2, CA3, CA9). RED (no compila) en `ExcelCustomerPhoneMatcherTests`:
   - `TheSamePhoneInAnotherFormatPointsToItsOwner`, teoría: `3001234567`, `300 123 4567`, `573001234567` y `+57 (300) 123-4567` apuntan al dueño de
     `+573001234567`.
   - `ARowWithACucOrAnUnreadablePhoneIsNotMatched`: con CUC, con `123` y sin teléfono, sin entrada.
   - `APhoneWithTwoOwnersIsAmbiguousEvenWithTheDocumentOfOne`.
   - `ADifferentDocumentIsAnotherPerson`, teoría: otro número u otro tipo, sin entrada; el mismo número con otros signos, coincide.
   - `AnOwnerWithoutADocumentIsMatchedAndHalfAPairIsNotADocument`.

   GREEN: `CustomerPhoneOwner` y `ExcelCustomerPhoneMatcher`.
2. **La consulta** (CA4). RED (no compila) en `CustomerImportPhoneMatchApiTests`, integración:
   `OnlyActiveUnmergedCustomersOfTheTenantOwnAPhone`: dos activos con el número salen los dos, con su documento; un inactivo, un fusionado y uno
   de otro tenant con el mismo número, no; sin teléfonos, vacío. GREEN: el método en el puerto, el repositorio y los cinco dobles.
3. **Las reglas de un cliente que ya existe** (CA5). RED en `ExcelCustomerRowRulesTests`:
   `ARowForAnExistingCustomerNeedsNeitherDocumentNorCityButHalfAPairStillFails`: nombre y teléfono pasa; tipo sin número da
   `identification_number_required`; ciudad sin departamento da `department_required`; sin nombre da `name_required`. GREEN:
   `ForExistingCustomer`.

### Bloque 2: actualizar a un cliente completo

4. **Actualizar, crear o rechazar** (CA1, CA3, CA5, CA9). Primero se extrae `ImportCustomersTestBed`, con `ImportCustomersCompanyTests` en verde.
   RED en `ImportCustomersPhoneMatchTests`, con la política por defecto:
   - `ARowWithNamePhoneAndTagUpdatesTheCustomerWithThatPhone`: ninguno creado; importado `updated` con su CUC; conserva documento, dirección y
     ciudad; tiene la etiqueta que tenía y la nueva.
   - `BlankCellsOfARowMatchedByPhoneKeepWhatTheCustomerHas`: correo, razón social, «Excedente Iva» en «Sí» y retefuente siguen igual con las
     cuatro celdas vacías y la columna de retefuente presente; y con valor (también «No») se escriben.
   - `BlankCellsOfARowWithACucStillClear`: guarda de hoy, nace en verde y se declara así.
   - `APhoneOfTwoCustomersIsARowErrorAndTheRestIsImported`: código, `Field` `Phone` y `RowData`; los dos clientes sin cambios; la otra fila
     `created`.
   - `ADifferentDocumentCreatesAnotherCustomer`: uno creado; el existente conserva nombre, documento y versión.
   - `ADifferentDocumentOwnedByAThirdCustomerIsTaken` y `ADocumentOwnedByAnotherCustomerIsTakenEvenIfThePhoneMatches` (dueño del teléfono sin
     documento): `identification_taken`.
   - `ANewRowWithoutRequiredDataKeepsItsErrors`: sin coincidencia y sin documento ni ciudad, los códigos
     `identification_type_required`, `identification_number_required`, `department_required` y `city_required`.
   - `ThePhonesOfTheFileAreLookedUpOnce`: tres filas, una consulta con los tres números; con todas las filas con CUC, ninguna. El número de
     consultas es un requisito de la tarjeta, como en `ANumberIsLookedUpOnceForTheWholeFile`.
   - `ADocumentWrittenByARowWithACucIsNotOverwrittenByAPhoneRow`, `APhoneRowWithAnotherDocumentAndWithoutCreationDataGetsTheErrorsOfANewCustomer`,
     `ASecondDocumentForACustomerWithoutOneIsAnotherPerson` y `ARejectedRowDoesNotLendItsDocumentToTheNextOne`: el documento que asignan las
     filas anteriores.
   - `ARowWhoseCustomerChangedPhoneMeanwhileIsANewCustomer` y `ARowWithTheDocumentOfACustomerThatChangedPhoneMeanwhileIsTaken`: la
     coincidencia vuelta a mirar con el cliente cargado.

   GREEN: `MatchPhonesAsync`, `ValidateRowsAsync` con las coincidencias, `ResolvePhoneTargets` y `CandidateRow.PhoneMatch`.
5. **Varias filas, extranjeros y carreras.** RED en la misma clase:
   - `TwoRowsWithTheSamePhoneUpdateTheSameCustomerInOrder`, teoría (las dos por teléfono; una por CUC y otra por teléfono): dos `updated`, queda el
     nombre de la segunda y la etiqueta repetida se asigna una vez.
   - `TwoNewRowsWithTheSamePhoneCreateTwoCustomers`: guarda de hoy, nace en verde y se declara así.
   - `AForeignCustomerKeepsItsNumber`: país `ES`, teléfono `+573001234567`, fila `3001234567` sin ciudad: `PhoneE164` sigue igual.
   - `ADocumentTheCountryDoesNotAllowIsARowError`: cliente `ES` sin documento y fila con CC sin ciudad: `identification_type_invalid`, y la otra
     fila entra.
   - `ACustomerDeactivatedMeanwhileIsARowErrorOnThePhone`: el doble entrega un dueño que al cargarse está inactivo: `customer_inactive`, campo
     `Phone`.

   GREEN: `MergedContact`, `MergedIdentification` y los rechazos de `LoadUpdateTargetsAsync`.

### Bloque 3: incompletos y cierre

6. **Completar o sólo etiquetar** (CA6, CA7, CA8). RED en la misma clase, con la política por defecto:
   - `ACompleteRowCompletesTheIncompleteCustomer`: incompleto de WhatsApp y fila con documento, dirección, ciudad y etiqueta: queda completo con
     CUC `08000100`, documento, primera dirección y etiqueta, y conserva su `WhatsAppUserId`; importado `updated` con ese CUC.
   - `ARowWithoutTheCreationDataOnlyAddsItsTags`: sigue incompleto, con el mismo nombre, teléfono y versión; tiene la etiqueta; importado
     `updated` con `Cuc` nulo; la otra fila se importa.
   - `ATagsOnlyRowDoesNotLinkItsCompanyNorLendItsDocument`: con «Empresa» no queda vinculado; otra fila que nombra como empresa el documento de
     esa fila recibe `company_not_found`.
   - `TheStoredDocumentOfAnIncompleteSurvivesItsCompletion`: incompleto del POS con CC, política que no exige documento, fila sin documento:
     queda completo con su CC.
   - `CompletingByPhoneKeepsWhatBlankCellsDoNotSend`: un incompleto con correo se completa con una fila sin correo y lo conserva.
   - `CompletingReservesOneCucPerCustomer`: una fila nueva y dos que completan al mismo incompleto: se reservan 2, y los CUC son distintos.

   - `ATagsOnlyRowDoesNotAssignItsDocumentToTheIncompleteCustomer`: la fila siguiente, con otro documento y todos los datos, lo completa.

   GREEN: `CreationErrors`, `TagsOnly`, la rama `Complete`, el conteo de CUC y `ImportedCustomerRow.Cuc` nulo.
7. **De punta a punta** (CA1, CA2, CA6 a CA8). En `CustomerImportPhoneMatchApiTests`, integración; confirma lo que las unitarias no ven (EF,
   restricciones y JSON), así que puede nacer en verde y se declara así:
   - `ImportingByPhoneAddsTheTagToTheExistingCustomer`: cliente con etiqueta y teléfono `310 935 2187`, fila `+57 310 935 2187`: el listado sigue
     con un cliente y sus etiquetas son las dos.
   - `ImportingCompletesOrOnlyTagsAnIncompleteCustomer`, teoría sobre `SeedIncompleteAsync` (teléfono `+573001234567`): con los datos, la ficha
     queda completa, con CUC y una dirección; sin ellos, `imported[0].cuc` es `null` en el JSON y la ficha sigue incompleta con la etiqueta.
8. **Cierre.** README y `customers.md`. Una corrida de las unitarias de Customers y Bootstrapper, `ArchitectureTests`, las clases
   `CustomerImportPhoneMatchApiTests` y `CustomerStatusAndImportApiTests`, y `dotnet build src/Api/Api.csproj`.

Cobertura: CA1 pasos 4 y 7; CA2 pasos 1 y 7; CA3 pasos 1 y 4; CA4 paso 2; CA5 pasos 3 y 4; CA6, CA7 y CA8 pasos 6 y 7; CA9 pasos 1 y 4.

## 7. Atajos prohibidos

- Usar `MatchActiveAsync` o `FindOldestByPhoneE164Async` y quedarse con el primero.
- Consultar por fila, o cargar los clientes del tenant y filtrar en memoria.
- Comparar el teléfono como texto o escribir otro normalizador.
- Meter la decisión de D1 o D2 en el repositorio.
- Un `try/catch` alrededor de `Update` o `Complete` para que el archivo no se caiga.
- Relajar `EnsureComplete`, o asignar campos del cliente sin pasar por `Update` o `Complete`.
- Copiar en la rama que completa el bloque de contacto y documento de `Update`, en vez de extraerlo.
- Copiar `Bed` en la clase nueva.
- Cambiar el comportamiento de una fila con CUC, o lo que afirma una prueba existente.
- `customer.Cuc!` o una cadena vacía para no volver nulo el DTO.
- Probar los formatos de teléfono con `PlusNormalizer`.

## 8. Lo que queda al criterio del implementador

- Los nombres privados del handler y los datos de las pruebas.
- Si las filas inválidas también se mandan a la consulta de teléfonos: no cambia el resultado.
- El texto en inglés del error y la redacción de los comentarios, del README y de la regla (español, tuteo).
- Cómo repartir la extracción de `ImportCustomersTestBed` mientras las pruebas de empresa sigan igual.
