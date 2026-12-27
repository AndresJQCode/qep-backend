# 854 - Importar clientes por Excel: filas que se rechazan de más o tumban el archivo

- Tarjeta: 854 `[backend]` (<https://trello.com/c/yWbd9H40>), deuda de la 846 (<https://trello.com/c/aQjCnPdB>). Rama:
  `fix/customer-import-row-errors-854`, desde `develop` `200db8bd1`. Clase compleja.
- Risk: medio. Cambia el orden en que la importación decide las filas. Sin migración, ruta, permiso ni columna nuevos.

Rutas cortas: `C.` = `src/Modules/Customers/Modules.Customers.`, `TU` = `tests/Modules/Customers/Modules.Customers.UnitTests`,
`TI` = `tests/Modules/Customers/Modules.Customers.IntegrationTests`.

## 1. Qué y por qué

Pendientes de la tarjeta (salen de leer el código; ninguno está reproducido):

- **P1.** `company_ambiguous` falso: si dos filas apuntan al mismo cliente sin traer documento y otra lo nombra como «Empresa» por su NIT,
  `PlanCompanyLinksAsync` cuenta filas y no clientes.
- **P2.** `person_type_requires_nit` en una jurídica extranjera: `LoadUpdateTargetsAsync` exige NIT sin mirar el país.
- **P3.** Una fila con CUC y un documento que el país del cliente no permite tumba el archivo con 422.
- **P4.** `ExcelCustomerRowRules` no limita «Razon Social» y acepta un correo como `a@b`: el dominio los rechaza y tumba el archivo.
- **P5.** Una fila que se rechaza después, por tope de etiquetas o por «Empresa», ya contó como que asignó su documento al cliente.
- **P6.** Si una fila con CUC le cambia el teléfono a un cliente, una posterior con el teléfono anterior todavía lo actualiza.

Criterios de aceptación:

- **CA1** Cada punto empieza con una prueba que lo reproduce; si no se reproduce, queda comentado con esa prueba.
- **CA2** Dos filas del mismo cliente no hacen ambigua a su empresa.
- **CA3** Una jurídica extranjera con su documento válido se puede etiquetar por Excel.
- **CA4** Ningún valor de «Razon Social», correo o tipo de documento tumba el archivo: sale como error de su fila y las demás se importan.
- **CA5** Una fila rechazada no cambia a quién apunta una fila posterior.
- **CA6** Lo demás de una fila con CUC sigue igual.

Prototipo: ninguno
Necesidad: ninguna
Evidencia: ninguna

## 2. Diseño

Todo queda en Application (`C.Application/ImportCustomers.cs`), salvo dos reglas que el dominio ya tiene y ahora deja consultar. No hay
término nuevo de glosario; «Etiqueta» y «Empresa» se usan como allí.

### 2.1 Reglas de campo (P4)

En `ExcelCustomerRowRules`, que comparten el alta, la fila con CUC y la fila por teléfono:

- **«Razon Social»:** regla nueva, `customers.import.row.business_name_too_long`, campo `BusinessName`. Se mide como el dominio, recortada:
  `.Must(value => value!.Trim().Length <= Customer.NameMaxLength)` con `When` no vacía. `NormalizeBusinessName` usa esa misma constante; con
  `MaximumLength` se rechazarían espacios sobrantes que hoy entran.
- **Correo:** `.EmailAddress()` se reemplaza por `.Must(value => CustomerContactInfo.IsPlausibleEmail(value!.Trim()))`, con el mismo código
  `email_invalid`. `IsPlausibleEmail` pasa de `internal` a `public`; su cuerpo no cambia. Es más estricta que `EmailAddress()`: además de `a@b`
  rechaza `a b@c.co`, que hoy también tumba el archivo.

### 2.2 El documento, el país y el tipo de persona (P2, P3)

`Customer` expone la regla que ya aplica, sin copiarla:

```csharp
/// Si Create, Update y Complete aceptarían este documento para ese tipo de persona y ese país.
public static bool AcceptsIdentification(IdentificationType type, PersonType? personType, string country);
```

Por dentro, `EnsureDocumentAllowedForCountry` y `EnsurePersonTypeMatches` se vuelven un solo método privado que **devuelve** la excepción o
`null`, en el orden de hoy (primero el país, luego la persona): `private static CustomersDomainException? IdentificationErrorFor(...)`.
`EnsureIdentificationAllowed` la lanza y `AcceptsIdentification` mira si es `null`. Códigos, mensajes y mapas `errors` no cambian.

El handler reemplaza sus dos chequeos (jurídica sin NIT y país sólo por teléfono) por uno, **para toda fila que escribe** sobre un cliente:
si hay documento resultante (`fila ?? el que el cliente va a tener`) y `AcceptsIdentification` dice que no con el país resultante:

| Caso | Código de fila | Campo |
| --- | --- | --- |
| Jurídica y país resultante `CO` | `person_type_requires_nit`, el de hoy | `IdentificationType` |
| Cualquier otro | `identification_type_invalid`, el que ya usa la fila por teléfono | `IdentificationType` |

En `CO` el NIT siempre vale para una jurídica, así que el primer caso es exactamente «no es NIT». El segundo cubre también una jurídica de
Costa Rica con `PASAPORTE` y una persona natural con `CED_JUR` guardada: las otras excepciones de tipo de documento que hoy tumban el archivo.

### 2.3 Orden nuevo del handler (P5, P6)

Lo nuevo va en negrita:

1. Archivo, `MatchPhonesAsync`, `ValidateRowsAsync`, `ResolveCucTargetsAsync`, `ResolvePhoneTargets`: sin cambios.
2. `RemoveExistingIdentificationsAsync`: igual, y **devuelve además los dueños de documento que consultó**.
3. Transacción, dueños de los números de «Empresa» y `LockForCompanyLinkAsync`: sin cambios.
4. **`LoadFactsAsync`: todo lo que se lee de la base para decidir, una sola vez y después de los bloqueos.**
5. **`PlanRows`: decide en memoria qué filas se escriben. Repite `SweepRows` y `PlanCompanyLinks` hasta que la empresa no rechaza ninguna.**
6. `CreateOrUpdateCustomersAsync`, `ApplyCompanyLinks`, `ApplyTags`, auditoría y guardado: sin cambios de lógica.

`LoadUpdateTargetsAsync`, `PlanTagsAsync` y `PlanCompanyLinksAsync` desaparecen: su lectura va a `LoadFactsAsync` y su decisión a los otros.

```csharp
private sealed record ImportFacts(
    IReadOnlyDictionary<CustomerId, Customer> Loaded,          // los que el archivo actualiza (FindAsync, con seguimiento de EF)
    IReadOnlyDictionary<(IdentificationType Type, string Number), CustomerId> DocumentOwners,
    IReadOnlySet<CustomerId> ReachedByPhone,                   // los que alguna fila reconoció por teléfono
    IReadOnlyDictionary<string, IReadOnlyList<CustomerId>> CompanyOwners,
    IReadOnlyDictionary<CustomerId, Customer> Companies,       // todos los de CompanyOwners (FindManyAsync)
    IReadOnlyDictionary<Guid, int> ContactCounts,
    IReadOnlyDictionary<string, Tag> TagsByName,
    IReadOnlyDictionary<CustomerId, IReadOnlySet<TagId>> StoredTags,
    int TenantTagCount);
```

`FindAsync` se llama una vez por cliente **distinto** (hoy, una por fila); `FindManyAsync` no sirve para `Loaded`, porque lee sin seguimiento.
Etiquetas y contactos se consultan sólo si alguna fila trae esa celda, como hoy. Dentro de `PlanRows` no hay ninguna consulta.

### 2.4 `SweepRows`: una pasada en el orden del archivo

```csharp
/// Lo que un cliente va a tener con las filas aceptadas hasta aquí.
private sealed record PlannedCustomer(CustomerIdentification? Document, string Country, string? PhoneE164);

/// Una fila aceptada que le cambia al cliente el documento, el país o el teléfono.
private sealed record RowChange(int RowNumber, CustomerId Customer, string? NumberBefore, string? NumberAfter);

private sealed record RowSweep(
    List<CandidateRow> Accepted, List<ImportRowError> Errors, List<TagPlanRow> Tags,
    IReadOnlyDictionary<CustomerId, PlannedCustomer> Planned, List<RowChange> Changes);

private RowSweep SweepRows(List<CandidateRow> candidates, IReadOnlyCollection<int> withdrawn, ImportFacts facts);
```

`Planned` nace de lo guardado (`Country ?? CO`). Cada fila que no está en `withdrawn` se decide **completa** antes de pasar a la siguiente:

1. Sin `TargetId`: pasa a las etiquetas (paso 7).
2. Cliente inactivo: `customer_inactive`, como hoy.
3. Por teléfono, y el `PhoneE164` planeado ya no es el de la coincidencia (P6) o la fila trae otro documento que el planeado: es otra persona.
   Sin los datos del alta, salen `CreationErrors`. Con ellos, si `DocumentOwners` tiene su documento, `identification_taken`; si no,
   `AsNewCustomer()` y paso 7. Ya no hace falta la segunda consulta: los dueños se pidieron para todas las filas.
4. Incompleto y sin los datos del alta: `AsTagsOnly()` y paso 7; no cambia nada de `Planned`.
5. Sin documento en la fila y con uno planeado que no cumple `DocumentNumberFormat`: `identification_number_not_numeric`, como hoy.
6. El chequeo de §2.2, con el documento y el país planeados.
7. **Etiquetas, ahí mismo:** el tope por cliente y luego el del tenant, contando sólo las filas aceptadas antes. Los códigos, los mensajes y el
   campo son los de `PlanTagsAsync`. Una fila rechazada no suma sus etiquetas a ningún conteo. Los conjuntos se copian en cada pasada; `StoredTags` no se muta.
8. Aceptada. Si escribe sobre un cliente, se actualiza `Planned` y, si algo cambió, se agrega su `RowChange`.

El teléfono planeado de una fila con CUC es `phoneNormalizer.ToE164(fila.Phone, país planeado)`, lo mismo que hará `Update`; se calcula sólo si
el cliente está en `ReachedByPhone`, porque para los demás nadie lo mira. Una fila por teléfono no cambia el teléfono.

`MergedIdentification` y `MergedCountry` pasan a recibir lo vigente en vez del `Customer`, para usarse con `Planned` al decidir y con el cliente
al escribir: `MergedIdentification(CandidateRow row, CustomerIdentification? current)` y `MergedCountry(CandidateRow row, string? current)`.
Importa que §2.2 mire lo planeado: con una fila que muda a un extranjero a Colombia y otra después sin ciudad, mirar lo guardado rechazaría de
más o dejaría pasar una jurídica con `PASAPORTE` que tumba el archivo.

### 2.5 `PlanCompanyLinks`: clientes, no filas (P1)

```csharp
private readonly record struct FileCustomer(CustomerId? Id, int NewRow)
{
    public static FileCustomer Of(CandidateRow row) => row.TargetId is { } id ? new(id, 0) : new(null, row.RowNumber);
}

private static (List<CompanyLink> Links, List<ImportRowError> Rejections) PlanCompanyLinks(RowSweep sweep, ImportFacts facts);
```

Mismas reglas, códigos, mensajes, campo y orden que hoy. Cambia la unidad:

- **Número de un cliente del archivo:** el planeado si existe, o el de la fila si es nuevo. `rowsByNumber` agrupa `FileCustomer` distintos.
  Hay ambigüedad con más de un **cliente** entre los del archivo y los de fuera. Es «sí misma» si ese número es el del propio cliente de la fila.
- **Contactos en potencia** se guarda por `FileCustomer`. Sin esto, arreglar P1 abre un 422: una fila de X trae «Empresa», otra de X no, y una
  tercera nombra a X; hoy la frena el falso ambiguo y después `LinkToCompany` lanzaría `company_is_contact` al aplicar.
- **Empresa rechazada en el archivo:** sólo si se rechazaron **todas** las filas de ese cliente que llegaron a este plan.
- Si la empresa es un cliente que ya existe, el vínculo lleva `CompanyEntity = facts.Loaded[id]`; si es nuevo, `CompanyRow`. `ApplyCompanyLinks`
  no cambia.

### 2.6 `PlanRows`: el algoritmo de P5

El tope de etiquetas depende sólo de filas anteriores, y por eso cabe en la pasada. La empresa no: puede estar más abajo. Así que se repite:

```csharp
private WritePlan PlanRows(List<CandidateRow> candidates, ImportFacts facts, CancellationToken cancellationToken)
{
    var byRow = candidates.ToDictionary(row => row.RowNumber);            // la fila original: conserva TargetId y PhoneMatch
    var withdrawn = new SortedDictionary<int, ImportRowError>();
    for (var pass = 1; ; pass++)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sweep = SweepRows(candidates, withdrawn.Keys, facts);
        var (links, rejections) = PlanCompanyLinks(sweep, facts);
        if (rejections.Count == 0)
        {
            return new WritePlan(sweep.Accepted, sweep.Tags, links, [.. sweep.Errors, .. withdrawn.Values]);
        }

        // MaxPlanPasses = 100: error de archivo, no se escribe nada.
        if (pass == MaxPlanPasses) throw new CustomersDomainException("customers.import.too_many_dependent_rows", ...);

        foreach (var rejection in rejections) withdrawn.Add(rejection.RowNumber, rejection);
        // PassesThatJudgeAgain = 20: desde la pasada 21 no vuelve ninguna.
        if (pass > PassesThatJudgeAgain) continue;

        var rejectedRows = rejections.Select(rejection => rejection.RowNumber).ToHashSet();
        var undone = sweep.Changes.Where(change => rejectedRows.Contains(change.RowNumber)).ToArray();
        // Vuelven a juzgarse las retiradas posteriores que se decidieron con un cambio que ya no va a ocurrir.
        foreach (var row in withdrawn.Keys.Where(row => undone.Any(change => LeansOn(byRow[row], change))).ToArray())
            withdrawn.Remove(row);
    }
}
```

`LeansOn(row, change)` exige `row.RowNumber > change.RowNumber` y una de dos:

- la fila llegó por teléfono y su `TargetId` original es `change.Customer`: con el cambio pudo parecer otra persona;
- `change.NumberBefore != change.NumberAfter` y su «Empresa» es uno de esos dos números: el cambio le escondió o le inventó la empresa.

`undone` se indexa por cliente y por número antes del recorrido; no se recorre fila por cambio.

**Errores.** Los de `SweepRows` valen sólo en la última pasada: los de las anteriores se botan, porque pudieron salir de una fila que después se
rechazó. Los de «Empresa» se guardan con la fila retirada. Cada fila sale una vez: escrita o con su error.

**Por qué cumple CA5.** La última pasada no tiene rechazos de empresa y no ve las retiradas: toda fila aceptada, o rechazada en ella, se decidió
sólo con filas que sí se escriben. Una retirada que dependía de un cambio deshecho no conserva ese juicio: vuelve a la pasada siguiente. Una
fila con CUC rechazada tampoco cambia el teléfono de nadie: `Planned` se arma de nuevo desde lo guardado en cada pasada.

**Por qué termina.** Son a lo sumo `MaxPlanPasses` (100) pasadas. Desde la pasada 21 (`PassesThatJudgeAgain` es 20) `withdrawn` sólo crece.
No hay azar ni reloj: el mismo archivo contra la misma base da el mismo resultado. La cota de las primeras pasadas, sin estas dos constantes,
sería sólo lexicográfica (la menor fila recién rechazada no vuelve), y una por fila en el caso malo.

**Costo.** Cero consultas dentro del ciclo, y a lo sumo 100 pasadas sobre el archivo, con los bloqueos tomados. Un archivo sin rechazos de
empresa hace una pasada; con ellos, normalmente dos o tres. El caso de muchas filas con el mismo teléfono de un cliente sin documento,
documentos distintos y todas con empresa mala hace una pasada por fila sólo mientras vuelven a juzgarse: desde la 21 salen todas juntas.
Si cada rechazo sigue produciendo uno nuevo sin que vuelva ninguna (un cliente con contactos y muchas filas con su teléfono y «Empresa»),
el archivo se rechaza en la pasada 100 y no se escribe nada. Lo que se pierde con el tope es que una fila de una cadena tan larga puede
conservar un error que una nueva importación resolvería.

**Ejemplo sin salida perfecta.** Fila 2: CUC de X, sin documento guardado, con CC `1010` y «Empresa» `900`, que es de Y. Fila 3, completa: el teléfono de X,
NIT `900` y una etiqueta más, con X ya en 20. Pasada 1: la 3 es otra persona, hay dos clientes con `900` y la 2 sale `company_ambiguous`. Pasada 2:
la 3 apunta a X y pasa el tope. Quedan las dos con error, X intacto, y el ciclo acabó: la 2 no vuelve, porque no es posterior a la 3.

### 2.7 Contrato

- Código de fila **nuevo**: `customers.import.row.business_name_too_long`, campo `BusinessName`. El frontend lo traduce en
  `IMPORT_ROW_ERROR_MESSAGES` (`qep-frontend`, `src/features/customers/services/customers.api.ts`): al cerrar se crea su tarjeta `[frontend]`.
- `identification_type_invalid` ahora también sale en una fila con CUC por el país del cliente. El texto del frontend («debe ser uno de: CC, CE,
  NIT, PASAPORTE») no explica ese caso; va en la misma tarjeta, igual que `person_type_requires_nit`, que ese diccionario no tiene.
- El 422 de archivo entero de P3 y P4 pasa a `200` con la fila en `errors`. Ruta, permiso, columnas y forma de la respuesta no cambian.
- Código de **archivo** nuevo: `customers.import.too_many_dependent_rows`, un 422 como `customers.import.too_many_rows`, sin escribir nada.
  El frontend lo traduce; va en la misma tarjeta `[frontend]`.

### 2.8 Decisiones

Decisión tomada: «Razon Social» larga usa un código nuevo, `customers.import.row.business_name_too_long`; alternativa: reutilizar `name_too_long` con campo `BusinessName`, cuyo texto habla del nombre; se deshace con: cambiar el código en la regla.
Decisión tomada: el documento que el país no admite reutiliza `identification_type_invalid`, también para una jurídica de Costa Rica sin `CED_JUR`; alternativa: un código `person_type_requires_ced_jur` de fila; se deshace con: otra rama en el chequeo de §2.2.
Decisión tomada: una jurídica cuyo país resultante es Colombia conserva `person_type_requires_nit`, aunque el dominio diría primero el del país; alternativa: el orden del dominio; se deshace con: quitar esa rama.
Decisión tomada: la regla del documento se consulta con `Customer.AcceptsIdentification`; alternativa: repetir la tabla de países y NIT en el handler; se deshace con: volver privada la función.
Decisión tomada: `CustomerContactInfo.IsPlausibleEmail` pasa a ser pública; alternativa: `InternalsVisibleTo` de Domain hacia Application, que el módulo no usa; se deshace con: devolverla a `internal`.
Decisión tomada: el formulario y el perfil de facturación siguen con `EmailAddress()`; alternativa: cambiarlos también, aunque ahí el 422 es de una sola ficha y no tumba nada ajeno; se deshace con: usar la misma función en `CustomerWriteRules`.
Decisión tomada: el documento de una fila que pasa a crear se comprueba contra los dueños ya consultados; alternativa: repetir la consulta después de los bloqueos, como hoy; se deshace con: una consulta en `LoadFactsAsync`. El índice único sigue siendo la red, como en cualquier alta.
Decisión tomada: una fila rechazada por su empresa tampoco gasta el tope de etiquetas ni se queda con las que otra fila del mismo cliente también traía; alternativa: dejarlo como hoy, que pierde esas etiquetas sin avisar; se deshace con: contar en `SweepRows` también las retiradas.
Decisión tomada: el número con que un cliente del archivo se busca como empresa es el que queda al final, aunque dos filas con CUC le escriban documentos distintos; alternativa: aceptar también el intermedio, como hoy; se deshace con: agrupar por fila en `PlanCompanyLinks`.
Decisión tomada: una fila posterior con el teléfono **nuevo** que escribió una fila con CUC sigue creando, y un teléfono que era de varios sigue siendo `phone_ambiguous` aunque una fila anterior se lo quite a uno; alternativa: recalcular los dueños dentro del archivo; se deshace con: buscar por el teléfono planeado en `SweepRows`.
Decisión tomada: `duplicate_in_file` se decide antes que todo, aunque la primera fila con ese documento se rechace después; alternativa: moverlo a la pasada; se deshace con: llevar `Partition` a `SweepRows`.
Decisión tomada: el plan tiene dos topes, 20 pasadas en que las retiradas vuelven a juzgarse y 100 en total, con el error de archivo `customers.import.too_many_dependent_rows` (revisión de seguridad, CWE-407: hasta 10.000 pasadas con los bloqueos tomados); alternativa: sin tope, como decía el plan; se deshace con: quitar las dos constantes de `PlanRows`.
Decisión tomada: todo sigue en `ImportCustomers.cs`; alternativa: sacar el plan a una clase propia, que obliga a volver públicos `CandidateRow` y sus reglas; se deshace con: mover los métodos privados.

### 2.9 Alternativas descartadas

- **Camino corto: un `try/catch` por fila alrededor de `Update`, `Complete` y `Create`.** Esconde la causa, el agregado lo comparten varias filas
  y no arregla P1, P5 ni P6. Las filas siguientes ya se decidieron contando con la que falló.
- **Camino corto de P5: planear etiquetas y empresas antes de mirar a quién apunta cada fila.** Las dos necesitan saberlo: el tope es por cliente
  y la empresa se busca entre los clientes que resultan.
- **Quitar todas las rechazadas y repetir, sin devolver ninguna.** Más corto, pero una fila juzgada como «otra persona» por culpa de una rechazada
  se queda con un error que no le toca (paso 7, `ARowRejectedAsAnotherPersonIsJudgedAgain`).
- **Retirar una sola fila por pasada.** Correcto, pero mil contactos con la misma empresa mala son mil pasadas en el caso común.
- **Grafo de dependencias entre filas.** Más código para lo mismo: la empresa, el teléfono y el tope dependen del resultado, no sólo del archivo.
- **Exigir NIT sólo si `customer.Country == "CO"` en el chequeo actual.** Arregla P2 y deja pasar a una jurídica de Costa Rica con `PASAPORTE`,
  que tumba el archivo.
- **Copiar 160 o una expresión de correo en la regla.** Dos reglas que se separan son el origen de P4.

### 2.10 Fuera de alcance

Un nombre de 121 a 160 caracteres con dirección y ciudad, al crear o completar, también tumba el archivo: `Customer.NameMaxLength` es 160 y el de
la primera dirección (`CustomerAddress.NameMaxLength`) es 120, y lanza `customers.address.name_too_long`. No es razón social, correo ni tipo de
documento, y pide decidir si se rechaza la fila o se recorta el destinatario. Va en otra tarjeta; se nombra en el comentario de cierre.

## 3. Código a imitar

| Pieza | Ejemplo |
| --- | --- |
| Regla de «Razon Social» | La regla de `Cuc` (`Must` sobre el valor recortado) en `C.Application/ImportCustomers.cs` |
| Regla que consulta al dominio | `DocumentNumberFormat.IsValidFor` en la misma clase |
| `AcceptsIdentification` | `IdentificationTypeParser.IsAllowedFor` en `C.Domain/IdentificationType.cs` |
| `LoadFactsAsync` | Las lecturas por lote de `PlanTagsAsync` y `PlanCompanyLinksAsync` en `C.Application/ImportCustomers.cs` |
| `SweepRows` | El recorrido de `LoadUpdateTargetsAsync` y el de `PlanTagsAsync` en el mismo archivo |
| `PlanCompanyLinks` | `PlanCompanyLinksAsync`, con sus dos pasadas, en el mismo archivo |
| Pruebas del handler | `TU/ImportCustomersPhoneMatchTests.cs` y `TU/ImportCustomersCompanyTests.cs`, con `ImportCustomersTestBed` |
| Pruebas de reglas y del dominio | `TU/ExcelCustomerRowRulesTests.cs`; `TU/CustomerPersonTypeTests.cs` |
| Integración por HTTP | `ImportingAJuridicaCustomerWithACcIsARowErrorAndTheRestImports` en `TI/CustomerStatusAndImportApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Reglas duras»: TDD con evidencia literal de RED y GREEN; no inventar; la rama no toca `docs/estado.md`.
- `CLAUDE.md`, «Convenciones del backend»: capas, `tenantId` en toda consulta, auditoría en la misma transacción.
- `CLAUDE.md`, «Verificación» y «Ejecución de planes: por bloques»: integración filtrada por nombre; el implementador no corre el gate.
- `CLAUDE.md`, «Gotchas generales»: los `.cs` se editan con la herramienta de edición; rutas absolutas del worktree.
- `.claude/rules/customers.md`: un `Incomplete` nunca pasa por `Update`; en una fila con CUC la celda vacía sigue borrando; la importación nunca
  quita etiquetas; la tabla de documentos por país vive sólo en `DocumentTypesByCountry`; `CustomerIdentificationNumbers.Normalize` no se toca.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica va en unitarias; integración sólo para el HTTP y la base.
- `docs/atajos.md` del plugin `qcode-dev-ai`: un camino corto sólo con aprobación del owner; aquí no hay ninguna.

## 5. Archivos

Crear:

- `TU/ImportCustomersRowErrorsTests.cs`: P2, P3 y P4 en el handler, por CUC, por teléfono y al crear.

Modificar en `src/`:

- `C.Application/ImportCustomers.cs`: reglas de campo, `LoadFactsAsync`, `SweepRows`, `PlanCompanyLinks`, `PlanRows` y sus comentarios.
- `C.Domain/Customer.cs`: `AcceptsIdentification` e `IdentificationErrorFor`.
- `C.Domain/CustomerContactInfo.cs`: `IsPlausibleEmail` pública, y el comentario que dice quién valida por campo.

Modificar en `tests/`:

- `TU/ImportCustomersTestBed.cs`: recibe, como estáticos, `Stored` (con `PersonType? personType = null`), `Row`, `FullRow`, `SeedTag`, `TagsOf` y
  `ErrorOf`, que hoy son privados de `ImportCustomersPhoneMatchTests`.
- `TU/ImportCustomersPhoneMatchTests.cs`: usa esos ayudantes y suma P5 y P6. No cambia lo que afirma.
- `TU/ImportCustomersCompanyTests.cs`: P1 y P5 por empresa.
- `TU/ExcelCustomerRowRulesTests.cs`: P4.
- `TU/CustomerPersonTypeTests.cs`: `AcceptsIdentification`.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: la línea `ExcelCustomerRowRules | . | businessName`. El gate avisará
  «Requiere autorización del owner»; no frena, y se nombra en el cierre.
- `TI/CustomerStatusAndImportApiTests.cs`: la prueba de punta a punta.

Documentos:

- `README.md`, «Clientes: importación por Excel y etiquetas»: el código nuevo, `identification_type_invalid` también con CUC, y que una fila
  rechazada no cuenta para las demás.
- `.claude/rules/customers.md`: la regla de la 846 que nombra `LoadUpdateTargetsAsync` pasa a `SweepRows` y `PlanRows`, y suma tres advertencias: lo
  que una fila le deja a la siguiente vive en `PlannedCustomer`; dentro de `PlanRows` no se consulta la base; una comprobación nueva que pueda
  hacer lanzar al dominio se adelanta ahí, nunca con un `try/catch`.

No se tocan migraciones, `C.Api`, `C.Infrastructure`, `ICustomerRepository`, `ExcelCustomerPhoneMatcher`, `ExcelCustomerRowDeduplicator`,
`CustomerWriteRules`, `docs/estado.md` ni `docs/glosario.md`.

## 6. Pasos

Un commit por paso. Cada prueba RED se corre contra el código como está al empezar su paso y se pega su salida (CA1). Si una nace en verde, no se fuerza: se deja, se
declara, y el cierre dice que ese punto no se reprodujo, con el nombre de la prueba. Todas son unitarias salvo la del paso 8. `X` es un cliente
guardado con teléfono `3001234567`; «completa» es una fila con documento, departamento y ciudad.

### Bloque 1: lo que el dominio rechaza sale como error de fila

1. **Razón social y correo** (P4, CA4). RED:
   - `ExcelCustomerRowRulesTests.ABusinessNameLongerThanTheLimitFails`: 161 caracteres da `business_name_too_long` en `BusinessName`; 160 con espacios
     a los lados pasa.
   - `ExcelCustomerRowRulesTests.AnEmailTheDomainRejectsFails`, teoría: `a@b`, `a b@c.co`, `a@b.` dan `email_invalid`; `" ana@verde.co "` pasa.
   - `ImportCustomersRowErrorsTests.AValueTheDomainRejectsIsARowErrorAndTheRestIsImported`, teoría de (razón social de 161, `a@b`) por (crea, con
     CUC, por teléfono): un error en esa fila con su código, X con el mismo nombre y versión, y la otra fila `created`. Hoy lanza
     `CustomersDomainException`.

   GREEN: §2.1 y la línea del snapshot.
2. **La regla del documento, consultable** (P2, P3). RED (no compila) en `CustomerPersonTypeTests.AcceptsIdentificationFollowsTheCountryAndThePerson`,
   teoría con el resultado escrito a mano: (`CedJur`, `Juridica`, `CR`) sí; (`Pasaporte`, `Juridica`, `CR`) no; (`CedJur`, `Natural`, `CR`) no;
   (`Nif`, `Juridica`, `ES`) sí; (`Cc`, sin tipo, `ES`) no; (`Nit`, `Juridica`, `CO`) sí; (`Cc`, `Juridica`, `CO`) no; (`Cc`, sin tipo, `CO`) sí. GREEN:
   `IdentificationErrorFor` y `AcceptsIdentification`, con las pruebas de dominio existentes en verde sin tocarlas.
3. **Documento, país y persona en la importación** (CA3, CA4). RED en `ImportCustomersRowErrorsTests`:
   - `AForeignLegalEntityKeepsItsDocumentAndGetsTheTag`, teoría (por CUC, por teléfono): jurídica de `CR` con `CED_JUR`, fila con nombre, teléfono y
     etiqueta: sin errores, `updated`, conserva documento, país y tipo de persona, y tiene la etiqueta.
   - `ADocumentTheCountryOfTheCustomerDoesNotAllowIsARowError`: cliente de `ES`, fila con CUC, CC y sin ciudad: `identification_type_invalid`, campo
     `IdentificationType`; la otra fila entra. Hoy lanza.
   - `ACostaRicanLegalEntityWithAPassportIsARowError`: con CUC, `PASAPORTE` y sin ciudad: `identification_type_invalid`.
   - `AForeignLegalEntityMovedToColombiaWithoutANitStillNeedsIt`: con CUC, ciudad y sin documento: `person_type_requires_nit`. Guarda de hoy.

   GREEN: el chequeo único de §2.2 en `LoadUpdateTargetsAsync`, todavía con lo guardado.

### Bloque 2: cada fila se decide completa, en orden

4. **Mover sin cambiar.** Sin RED: refactor con toda la suite unitaria de Customers en verde. `LoadFactsAsync` lee e `ImportFacts` lleva lo leído;
   `SweepRows` reemplaza a `LoadUpdateTargetsAsync`, y `PlanTagsAsync` y `PlanCompanyLinksAsync` quedan sin consultas. En este commit las etiquetas
   se siguen decidiendo después del recorrido y sólo se sigue el documento, como hoy.
5. **El tope de etiquetas y el estado planeado** (P5, CA5). RED en `ImportCustomersPhoneMatchTests`:
   - `ARowOverTheTagLimitDoesNotLendItsDocument`, teoría (la fila 2 con CUC, por teléfono): X sin documento y con 20 etiquetas; fila 2 con CC `1010` y
     una etiqueta más, fila 3 completa con CC `2020` y el mismo teléfono. Fila 2: `tag_limit_per_customer`. Fila 3: `updated`, X queda con `2020` y
     nadie se crea. Hoy crea otro cliente.
   - `ARowIsJudgedWithTheCountryThePreviousOneWrites`: cliente de `ES` sin documento; fila 2 con CUC, CC `1010` y ciudad; fila 3 con CUC, CC `2020` y
     sin ciudad: las dos `updated`, queda `CO` y `2020`. Es la regresión que dejaría el paso 3 solo.
   - `ALegalEntityMovedToColombiaByAPreviousRowNeedsItsNit`: jurídica de `ES` con NIF; fila 2 con CUC, NIT y ciudad; fila 3 con CUC, `PASAPORTE` y sin
     ciudad: la 3 sale `person_type_requires_nit` y no tumba el archivo.

   GREEN: etiquetas dentro de `SweepRows`, `PlannedCustomer` con país, y `MergedIdentification` y `MergedCountry` sobre lo vigente.
6. **El teléfono que cambia una fila con CUC** (P6). RED en la misma clase, con X sin documento:
   - `ARowWithThePhoneACucRowReplacedIsANewCustomer`: fila 2 con CUC y teléfono `3009999999`; fila 3 completa con el anterior: `updated` y `created`, y X
     conserva lo de la fila 2.
   - `ARowWithTheReplacedPhoneAndWithoutCreationDataGetsTheErrorsOfANewCustomer`: la fila 3 sólo con nombre y teléfono da los cuatro códigos del alta.
   - `ACucRowOverTheTagLimitDoesNotReplaceThePhone`: la fila 2 se rechaza por etiquetas y la 3 actualiza a X. Nace en verde (hoy pasa por el propio
     defecto) y se declara como guarda.
   - `ACucRowThatWritesTheSamePhoneInAnotherFormatDoesNotReplaceIt`: `+57 300 123 4567`; la fila 3 sigue apuntando a X. Guarda.

   GREEN: `PhoneE164` en `PlannedCustomer` y `ReachedByPhone`.

### Bloque 3: la empresa y el ciclo

7. **La empresa por cliente y las filas que rechaza** (P1, P5, CA2, CA5). RED:
   - En `ImportCustomersCompanyTests`:
     - `TwoRowsOfTheSameCustomerAreOneCompany`, teoría (ninguna con documento; la primera con el suyo): dos filas con el CUC de la empresa y una de Ana que la
       nombra: sin errores y Ana vinculada. Hoy da `company_ambiguous`.
     - `ACompanyThatAnotherOfItsRowsMakesAContactIsNotACompany`: X en dos filas, sólo una con «Empresa»; Ana nombra a X: `company_is_contact` y las dos
       de X entran, sin lanzar.
     - `ANumberMovedByARejectedRowStillFindsItsCompany`: la fila 2 cambia por CUC el NIT `800` de X a `801`, con una empresa que no existe; Ana, en la 3,
       nombra `800`: queda vinculada a X. Hoy da `company_not_found`.
     - `ATagSharedWithARejectedRowIsStillAssigned`: dos filas de X con la misma etiqueta nueva y la primera con una empresa que no existe: la segunda se la
       asigna. Hoy se pierde sin error.
   - En `ImportCustomersPhoneMatchTests`, con X sin documento:
     - `ARowWhoseCompanyFailsDoesNotLendItsDocumentNorItsPhone`, teoría (fila 2 con CUC y CC `1010`; con CUC y teléfono nuevo; por teléfono y CC `1010`),
       siempre con una empresa que no existe: la fila 3 completa, con CC `2020` y el teléfono de X, sale `updated` y nadie se crea.
     - `ARowRejectedAsAnotherPersonIsJudgedAgain`: X ya es contacto de una empresa inactiva. Fila 2 con CUC, CC `1010` y empresa que no existe; fila 3
       completa, CC `2020`, con el teléfono de X y esa empresa inactiva: la 3 sale `updated`. Como «otra persona» daba `company_inactive`.
     - `ARejectionPassesTheTurnToTheNextRowWithTheSamePhone`: fila 2 con CC `1010` y empresa que no existe, fila 3 completa con `2020`, fila 4 completa con
       `3030`: error, `updated` y `created`.
     - `RowsThatDependOnEachOtherEndWithOneErrorEach`: el ejemplo de §2.6: `company_ambiguous` en la 2, `tag_limit_per_customer` en la 3, y X con el mismo
       nombre, documento y versión.

   GREEN: `FileCustomer`, `PlanCompanyLinks` sobre `Planned`, `RowChange`, `LeansOn` y `PlanRows`. Las pruebas de empresa de hoy quedan en verde sin
   tocarlas; en especial `TwoRowsNamingEachOtherAreBothRejected` y `ARowNamingAFileCompanyThatTheCompanyRulesRejectedIsRejectedToo`.
8. **De punta a punta** (CA4). `CustomerStatusAndImportApiTests.RowsTheDomainWouldRejectAreRowErrorsAndTheRestImports`, integración: un archivo con una razón
   social de 161, un correo `a@b`, una fila con el CUC de un cliente de `ES` y una CC sin ciudad, y una fila buena: `200`, `completed_with_errors`, los tres
   códigos en su fila, y en el listado sólo el cliente bueno de más. Confirma el JSON y la base; nace en verde y se declara así.
9. **Cierre.** README y `customers.md`. Una corrida de las unitarias de Customers, `ArchitectureTests`, las clases `CustomerStatusAndImportApiTests` y
   `CustomerImportPhoneMatchApiTests`, y `dotnet build src/Api/Api.csproj`.

Cobertura: CA1 pasos 1, 3, 5, 6 y 7; CA2 paso 7; CA3 pasos 2 y 3; CA4 pasos 1, 3, 5 y 8; CA5 pasos 5, 6 y 7; CA6 las guardas de los pasos 3 y 6 y las pruebas de
hoy, `BlankCellsOfARowWithACucStillClear` entre ellas, sin tocarlas.

## 7. Atajos prohibidos

- Un `try/catch` por fila, o por archivo, alrededor de `Create`, `Update`, `Complete` o `LinkToCompany`.
- Copiar el 160, la regla del correo o la de NIT y `CED_JUR` en Application.
- Arreglar P1 con un `Distinct` por número en vez de por cliente: escondería dos clientes distintos con el mismo número.
- Un caso especial para `CR` o `ES` en el handler.
- Consultar la base dentro de `PlanRows` o `SweepRows`, o llamar al dominio con efectos para probar si acepta.
- Un tope fijo de pasadas que corte el ciclo y escriba lo que haya. El tope de §2.6 no lo hace: el plan sale sólo de una pasada sin rechazos,
  y al llegar a 100 se rechaza el archivo entero.
- Conservar los errores de `SweepRows` de una pasada que no es la última.
- Mutar `StoredTags`, `Loaded` o un `Customer` mientras se decide.
- Contar en las pruebas pasadas, llamadas a `FindAsync` u otros pasos internos: se afirma quién se escribió, con qué y el error de cada fila.
- Reproducir P6 con `PlusNormalizer`, que no distingue formatos ni países.
- Cambiar lo que afirma una prueba existente.

## 8. Lo que queda al criterio del implementador

- Los nombres privados, y si los tipos del plan van arriba o abajo de `CandidateRow`.
- Los datos de las pruebas, y si una teoría se parte en dos pruebas.
- La estructura con que se indexa `undone`, mientras no recorra todos los cambios por cada fila.
- El texto en inglés de los mensajes nuevos y la redacción de comentarios, README y regla (español, tuteo).
