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

> Actualizado tras la revisión de la rama (punta `c7a43e473`). Esta sección describe el diseño final; donde un paso de los bloques 1 a 3 diga otra cosa,
> mandan esta sección y el bloque 4.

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

`Customer` expone la regla que ya aplica, con su motivo:

```csharp
/// El código con que Create, Update y Complete rechazarían este documento para ese tipo de persona y ese país, o null.
public static string? IdentificationRejectionCode(IdentificationType type, PersonType? personType, string country) =>
    IdentificationErrorFor(type, personType, country)?.Code;
```

Reemplaza a `AcceptsIdentification`, que decía sí o no y obligaba a la importación a adivinar el motivo. `IdentificationErrorFor` es el único método
con la regla: `EnsureIdentificationAllowed` lanza lo que devuelve. Códigos, mensajes y mapas `errors` del dominio no cambian.

El handler lo consulta **para toda fila que escribe** sobre un cliente, con el documento y el país que quedarían, y traduce el código. Campo
`IdentificationType` en todos:

| Código del dominio (`CustomersErrorCodes`) | Código de fila | Mensaje |
| --- | --- | --- |
| `PersonTypeRequiresNit`, o `DocumentTypeNotAllowed` en una jurídica que queda en `CO` | `person_type_requires_nit`, el de `develop` | Se identifica con su NIT |
| `DocumentTypeNotAllowed` | `identification_type_invalid`, existente | El país del cliente no admite ese tipo |
| `PersonTypeRequiresCedJur` | `person_type_requires_ced_jur`, **nuevo** | Se identifica con su `CED_JUR` |
| `CedJurRequiresJuridica` | `ced_jur_requires_juridica`, **nuevo** | La `CED_JUR` es de personas jurídicas |

Un código del dominio que la traducción no conozca lanza `InvalidOperationException`: es un defecto, no un error de la fila.

### 2.3 Orden del handler (P5, P6)

1. Archivo, `MatchPhonesAsync`, `ValidateRowsAsync`, `ResolveCucTargetsAsync`, `ResolvePhoneTargets`: como en `develop`.
2. `RemoveExistingIdentificationsAsync`: como en `develop`; deja de devolver los dueños.
3. Transacción, dueños de los números de «Empresa» y `LockForCompanyLinkAsync`: como en `develop`.
4. `LoadFactsAsync`: con los bloqueos tomados, lee una sola vez lo que el plan necesita.
5. `PlanRows`: decide en memoria qué filas se escriben. No consulta la base.
6. `CreateOrUpdateCustomersAsync`, `ApplyCompanyLinks`, `ApplyTags`, auditoría y guardado: sin cambios de lógica.

**Qué se lee antes y qué después de los bloqueos.** Antes: los dueños de cada teléfono, de cada CUC, de cada documento y de cada número de «Empresa».
Hace falta para saber a quién bloquear, y por eso no se decide a ciegas con ello:

- **Teléfono:** `SweepRows` lo vuelve a mirar con el cliente cargado, como en `develop`.
- **Documento de una fila por teléfono que resulta ser otra persona:** `LoadFactsAsync` lo consulta de nuevo, como hacía `develop` después de los
  bloqueos: una sola `FindExistingIdentificationsAsync` con los documentos de las filas con `PhoneMatch`; si no hay ninguno, no consulta. Ésos son los
  `DocumentOwners`. En las demás filas la red sigue siendo el índice único.
- **Número de «Empresa»:** `Companies` se lee con los bloqueos tomados, y `CompanyOwners` queda sólo con los dueños que **todavía tienen ese número
  exacto**. Si cambió en medio, la fila sale `company_not_found`; antes se vinculaba a la empresa equivocada.

`ImportFacts` conserva su forma. `FindAsync` se llama una vez por cliente distinto; `FindManyAsync` no sirve para `Loaded`, porque lee sin
seguimiento. Etiquetas y contactos se consultan sólo si alguna fila trae esa celda.

### 2.4 `SweepRows`: una pasada en el orden del archivo

```csharp
/// Lo que un cliente va a tener con las filas aceptadas hasta aquí.
private sealed record PlannedCustomer(CustomerIdentification? Document, string Country, string? PhoneE164, bool IsComplete);

/// Una fila apartada que pasó el recorrido en su posición, y el número con que quedaría su cliente si se escribiera.
private sealed record Probe(CandidateRow Row, string? Number);

private sealed record RowSweep(
    List<CandidateRow> Accepted, List<ImportRowError> Errors, List<TagPlanRow> Tags,
    IReadOnlyDictionary<CustomerId, PlannedCustomer> Planned, List<Probe> Probes);

private RowSweep SweepRows(
    List<CandidateRow> candidates, IReadOnlySet<int> aside, ImportFacts facts, PhoneCache phones, CancellationToken cancellationToken);
```

Recorre **todas** las filas. `Planned` nace de lo guardado (`Country ?? CO`). Cada una se decide completa antes de pasar a la siguiente:

1. Sin `TargetId`: paso 7.
2. Cliente inactivo: `customer_inactive`.
3. Por teléfono, y el `PhoneE164` planeado ya no es el de la coincidencia (P6) o la fila trae otro documento que el planeado: es otra persona.
   Sin los datos del alta, salen `CreationErrors`. Con ellos, si `DocumentOwners` tiene su documento, `identification_taken`; si no,
   `AsNewCustomer()` y paso 7.
4. Incompleto y sin los datos del alta: `AsTagsOnly()` y paso 8; no cambia nada de `Planned`.
5. Sin documento en la fila y con uno planeado que no cumple `DocumentNumberFormat`: `identification_number_not_numeric`.
6. El chequeo de §2.2, con el documento y el país planeados.
7. El nombre de la primera dirección (§2.10).
8. Etiquetas: el tope por cliente y luego el del tenant, contando sólo las filas aceptadas antes.
9. Aceptada: suma sus etiquetas, actualiza `Planned` y entra en `Accepted`.

**Una fila apartada (`aside`) es una sonda:** pasa por los mismos pasos 1 a 8 y ve lo que dejaron las aceptadas anteriores, pero no hace el 9. Si falla,
su error va a `Errors`, como el de cualquiera; si no, va a `Probes` con la fila ya resuelta. Las sondas no se ven entre sí. `TagTally` separa por
eso «¿cabe?» de «súmala».

El número de una sonda que crea es el suyo. El de una sobre un cliente que ya existe es el que tendría si ella se escribiera:

- el planeado al final, si una aceptada **posterior con CUC** le escribe documento (el recorrido guarda la última de cada cliente);
- si no, el que ella deja, cuando deja alguno o le cambia el teléfono: con eso, una posterior por teléfono con otro documento sería otra persona;
- si no, el planeado al final.

El teléfono planeado de una fila con CUC es `ToE164(fila.Phone, país planeado)`, sólo si el cliente está en `ReachedByPhone`. `PhoneCache` lo guarda por
(texto, país) durante todo el plan: normalizar cuesta, y se repetiría en cada pasada con los bloqueos tomados. La cancelación se mira en cada fila.

`MergedIdentification` y `MergedCountry` reciben lo vigente: lo planeado al decidir y el cliente al escribir. Con lo guardado, una fila que muda a un
extranjero a Colombia haría rechazar de más a la siguiente, o dejaría pasar una jurídica con `PASAPORTE` que tumba el archivo.

### 2.5 Las reglas de «Empresa»: clientes, no filas (P1)

Una sola función juzga a una fila, aceptada o sonda. Vive en `CompanyView`, el índice de una pasada (número → clientes del archivo, clientes que
están en el archivo, dueños de fuera), que se arma una vez por pasada:

```csharp
private readonly record struct FileCustomer(CustomerId? Id, int NewRow);   // el que ya existe, o el que crea la propia fila
private CompanyVerdict Judge(CandidateRow row, string? ownNumber);         // un vínculo posible o el error de la fila
private static (List<CompanyLink> Links, List<ImportRowError> Rejections) PlanCompanyLinks(RowSweep sweep, CompanyView view);
```

Mismas reglas, códigos, mensajes, campo y orden que `develop`. Cambia la unidad:

- **Número de un cliente del archivo:** el planeado, o el de la fila si es nuevo. Hay ambigüedad con más de un **cliente**. Es «sí misma» si es
  el número del propio cliente. Al buscar, el cliente de la fila se excluye de los del archivo y de los de fuera: para una aceptada no cambia nada, y una
  sonda puede ser de un cliente que no está en el plan.
- **Contactos en potencia** va por `FileCustomer`: si una fila de X trae «Empresa» y otra no, quien nombre a X recibe `company_is_contact`. Contarlos por
  fila dejaría que `LinkToCompany` lance al aplicar.
- **Empresa rechazada en el archivo:** sólo si se rechazaron todas las filas de ese cliente.
- Un número de «Empresa» más largo que `CustomerIdentification.NumberMaxLength` es `company_not_found` sin buscarlo ni consultarlo: nadie puede tenerlo, y
  la celda no tiene tope de largo.

### 2.6 `PlanRows`: el algoritmo de P5

El tope de etiquetas depende sólo de filas anteriores y cabe en la pasada. La empresa puede estar más abajo. **El cliente de una fila con «Empresa» que se
escribe es un contacto y nunca puede ser empresa de otro**, y sólo esas filas se rechazan por esa regla. Por eso el plan se arma sobre las que no la traen
y luego suma las que caben.

1. **Todas a la vez.** Se recorre el archivo entero. Si la empresa no rechaza ninguna, ése es el plan. Un archivo sin problemas termina aquí.
2. **Apartar.** Si no, se apartan **todas** las filas con «Empresa» y se recorre de nuevo.
3. **Si la empresa rechaza alguna aceptada,** ésas se apartan, se recuerda su error y se vuelve a recorrer.
4. **Si no rechaza ninguna, la pasada es un plan válido.** Se guarda, y contra él se juzga cada sonda (`JudgeProbes`). Las que cabrían vuelven y se
   recorre otra vez. Si no vuelve ninguna, ése es el plan.

```csharp
private WritePlan PlanRows(List<CandidateRow> candidates, ImportFacts facts, CancellationToken cancellationToken)
{
    var phones = new PhoneCache(phoneNormalizer);
    var whole = Pass(aside: []);                                     // SweepRows + CompanyView + PlanCompanyLinks
    if (whole.Rejections.Count == 0) return whole sin sondas;

    var aside = candidates.Where(row => row.CompanyNumber is not null).Select(row => row.RowNumber).ToHashSet();
    var lastRejection = new Dictionary<int, ImportRowError>();
    var returns = new Dictionary<int, int>();
    WritePlan? valid = null;                                         // la pasada 2 siempre lo llena: no hay aceptadas con «Empresa»
    for (var pass = 2; pass <= limits.MaxPlanPasses; pass++)
    {
        var current = Pass(aside);
        if (current.Rejections.Count > 0)
        {
            foreach (var rejection in current.Rejections) { aside.Add(rejection.RowNumber); lastRejection[rejection.RowNumber] = rejection; }
            continue;
        }

        var probes = JudgeProbes(current, mayReturn: row => returns.GetValueOrDefault(row) < MaxReturnsPerRow);
        // Fitting: las que cabrían, vuelvan o ya no puedan. Si el plan se queda aquí, su error es el último rechazo o el genérico.
        valid = new WritePlan(..., [.. current.Errors, .. probes.Errors, .. probes.Fitting.Select(row => lastRejection o TooManyDependentRows(row))]);
        if (probes.Returning.Count == 0) return valid;
        foreach (var row in probes.Returning) { aside.Remove(row); returns[row] = returns.GetValueOrDefault(row) + 1; }
    }

    return valid!;
}
```

**`JudgeProbes`.** Cada sonda de `Probes` pasa por `Judge` y por «contactos en potencia» del plan. Las que pasan, más las que sólo fallan porque su empresa
es el cliente de otra sonda, forman un grafo: cada una apunta a la primera sonda del cliente que nombra. No entran las que ya no pueden volver. Se camina
**sin recursión** (una cadena puede tener 10.000 filas), una vez por nodo:

- **Ciclo** (A nombra a B y B a A, o más largo): `company_is_contact` para todas las del ciclo.
- Si la fila a la que apunta **vuelve**, va a ser contacto: `company_is_contact`.
- Si no vuelve y la fila crea la empresa: `company_not_found`, con el mensaje de «la fila de esa empresa se rechazó».
- Si no, cabe: vuelve.

El error de cada sonda es el de **ese** plan, no el que tuvo antes.

**Por qué cumple CA5.** Si el ciclo acaba porque no volvió ninguna, todas las filas se juzgaron contra el plan que se escribe: las que no son sondas y
las sondas ven sólo lo que dejan las aceptadas. Una rechazada no aparece en `Planned`, en las etiquetas, entre los clientes del archivo ni entre los
contactos, así que no cambia a quién apunta ninguna otra, ni posterior ni anterior, ni qué empresa encuentra. Cada error es verdad sobre el resultado.
No hace falta rastrear qué cambió cada fila: por eso desaparecen `RowChange`, `IndexUndone` y `LeansOn`, que siempre dejaban un caso por fuera.

La excepción es el ciclo de nombres: si se escribiera una de las dos, la otra dejaría de estorbarle. Se rechazan las dos porque ésa es la regla del
spec 2026-11-10 (A→B y B→A), y el resultado no depende del orden.

**Comprobación con los casos de la revisión** (los rechazos de la pasada 1 llevan a apartar; «vuelve» es en la 2 y el plan sale de la 3):

| Caso | Pasada 2, sin filas con «Empresa» |
| --- | --- |
| A1 | La 2 no encuentra empresa. La 3 encuentra a X en la base: vuelve |
| A2 | El otro cliente no se crea: sólo X tiene el número. La 3 vuelve |
| A3 | La 3 actualiza a X y llega a 20 etiquetas; la 4 pasa el tope y sale por etiquetas; X conserva su NIT y la 5 vuelve |
| A4 | X→Grupo vuelve; C→X es `company_is_contact`; Ana→C vuelve |
| A5 | Ene encuentra a X con su NIT original y vuelve; Ana→Ene es `company_is_contact` |
| A6 | Ana encuentra a X con su NIT guardado y vuelve; la 3 no encuentra su empresa |

**Por qué termina.** El `for` tiene un tope. Sin él también: una fila vuelve a lo sumo `MaxReturnsPerRow` (3) veces, y entre dos regresos cada pasada con
rechazos aparta al menos una fila aceptada. No hay azar ni reloj.

**El límite de regresos es por fila, no global.** Los ciclos de nombres ya no oscilan: `JudgeProbes` los resuelve en una pasada. Quedan las paradojas, como
la del ejemplo de abajo. Con un límite global de 20 pasadas, una sola gastaría el turno de todas las demás; por fila, se agota ella y el resto sigue.

**Qué se pierde.** Todo del lado de no escribir:

- Una fila que agotó sus 3 regresos queda con su **último rechazo**, y una que dependía de ella y se agotó a la vez también, aunque ahora cabría.
- Al tope de 100 pasadas (`CustomerImportLimits.MaxPlanPasses`) se escribe el **último plan válido**. Quedan por fuera las que iban a volver: con su último
  rechazo o, si nunca las rechazó nadie, con `customers.import.row.too_many_dependent_rows`, campo `companyIdentificationNumber`.
- Una fila que sólo cabría por lo que ella misma cambia (su documento convierte a otra posterior en la empresa que nombra) sale con el error que tiene
  contra el plan, que es cierto. Sólo pasa si el archivo entero no valía de una vez.

Volver a importar las dos primeras las resuelve o les da su error definitivo.

El archivo nunca se cae por esto y ninguna fila sana ya aceptada se sacrifica: retirar todas las que traen «Empresa» al llegar al tope, como se propuso en la
revisión, botaría las que no tenían problema. Con las reglas de hoy no se conoce un archivo que llegue a 100; el tope es la garantía mientras están los
bloqueos.

**Comprobado con un modelo** en Python del recorrido, las reglas y las sondas (fuera del repo): los casos A1 a A6, las pruebas de ciclos y cadenas, y
150.000 archivos al azar de 2 a 6 filas hechos para chocar. Ninguna fila quedó sin escribir ni error, ningún plan fue inválido al importarlo solo, y el que
más tardó hizo 18 pasadas. No reemplaza las pruebas del paso 12.

**Costo.** Una pasada es lineal. Un archivo sin rechazos hace una; con ellos, lo común son dos o tres; una paradoja, ocho. Los dos archivos que preocupaban:
2.000 filas con el teléfono de X y una empresa que no existe, dos pasadas; 150 con el teléfono de un X que ya tiene contactos, dos o tres.

**Ejemplo sin salida perfecta.** Fila 2: CUC de X, sin documento guardado, con CC `1010` y «Empresa» `900`, que es de Y. Fila 3, completa: el teléfono de X,
NIT `900` y una etiqueta más, con X ya en 20. Con la 2 escrita, la 3 es otra persona y hay dos clientes con `900`: la 2 sale. Sin la 2, la 3 apunta a X y pasa
el tope, y entonces la 2 cabría. La 2 vuelve tres veces y se agota: queda `company_ambiguous` en la 2, `tag_limit_per_customer` en la 3 y X intacto.

### 2.7 Contrato

Códigos de fila **nuevos**, para traducir en `IMPORT_ROW_ERROR_MESSAGES` (`qep-frontend`, `src/features/customers/services/customers.api.ts`):

| Código (`customers.import.row.…`) | Campo |
| --- | --- |
| `business_name_too_long` | `BusinessName` |
| `person_type_requires_ced_jur` | `IdentificationType` |
| `ced_jur_requires_juridica` | `IdentificationType` |
| `too_many_dependent_rows` | `companyIdentificationNumber` |

Códigos existentes que ahora salen en más casos, y cuyo texto en el frontend hay que revisar en la misma tarjeta `[frontend]`:

- `identification_type_invalid`: también con CUC, por el país del cliente. Hoy dice «debe ser uno de: CC, CE, NIT, PASAPORTE».
- `name_too_long`: también con más de 120 caracteres cuando la fila crea la primera dirección. Hoy dice 160.
- `person_type_requires_nit` y los tres de etiquetas (`tag_name_too_long`, `tag_limit_per_customer`, `tag_limit_reached`): ese diccionario no los tiene.

Lo que tumbaba el archivo con 422 responde ahora `202`, como toda importación, con la fila en `errors`. `customers.import.too_many_dependent_rows`, de archivo,
**desaparece**: existió sólo en esta rama. Ruta, permiso, columnas y forma de la respuesta no cambian.

### 2.8 Decisiones

Vigentes, sin cambio:

Decisión tomada: «Razon Social» larga usa un código nuevo, `customers.import.row.business_name_too_long`; alternativa: reutilizar `name_too_long` con campo `BusinessName`, cuyo texto habla del nombre; se deshace con: cambiar el código en la regla.
Decisión tomada: una jurídica cuyo país resultante es Colombia conserva `person_type_requires_nit`, aunque el dominio diría primero el del país; alternativa: el orden del dominio; se deshace con: quitar esa rama.
Decisión tomada: `CustomerContactInfo.IsPlausibleEmail` pasa a ser pública; alternativa: `InternalsVisibleTo` de Domain hacia Application, que el módulo no usa; se deshace con: devolverla a `internal`.
Decisión tomada: el formulario y el perfil de facturación siguen con `EmailAddress()`; alternativa: cambiarlos también, aunque ahí el 422 es de una sola ficha y no tumba nada ajeno; se deshace con: usar la misma función en `CustomerWriteRules`.
Decisión tomada: una fila rechazada por su empresa tampoco gasta el tope de etiquetas ni se queda con las que otra fila del mismo cliente también traía; alternativa: dejarlo como en `develop`, que pierde esas etiquetas sin avisar; se deshace con: sumar en `SweepRows` también las sondas.
Decisión tomada: el número con que un cliente del archivo se busca como empresa es el que queda al final, aunque dos filas con CUC le escriban documentos distintos; alternativa: aceptar también el intermedio, como en `develop`; se deshace con: agrupar por fila en `CompanyView`.
Decisión tomada: una fila posterior con el teléfono **nuevo** que escribió una fila con CUC sigue creando, y un teléfono que era de varios sigue siendo `phone_ambiguous` aunque una fila anterior se lo quite a uno; alternativa: recalcular los dueños dentro del archivo; se deshace con: buscar por el teléfono planeado en `SweepRows`.
Decisión tomada: `duplicate_in_file` se decide antes que todo, aunque la primera fila con ese documento se rechace después; alternativa: moverlo a la pasada; se deshace con: llevar `Partition` a `SweepRows`.
Decisión tomada: todo sigue en `ImportCustomers.cs`; alternativa: sacar el plan a una clase propia, que obliga a volver públicos `CandidateRow` y sus reglas; se deshace con: mover los métodos privados.

Cambiadas o nuevas en la revisión:

Decisión tomada (cambiada): la regla del documento se consulta con `Customer.IdentificationRejectionCode`, que da el motivo; alternativa: `AcceptsIdentification`, que lo reducía a sí o no y dejaba un mensaje falso; se deshace con: volver a un bool.
Decisión tomada (cambiada): `identification_type_invalid` queda sólo para el país, y la jurídica de Costa Rica sin `CED_JUR` y la natural con `CED_JUR` tienen código de fila propio; alternativa: el mismo código con otro mensaje, que la pantalla no muestra porque traduce por código; se deshace con: cambiar dos filas de la traducción de §2.2.
Decisión tomada (cambiada): el documento de una fila por teléfono que pasa a crear se consulta de nuevo con los bloqueos tomados, como en `develop`; alternativa: usar los dueños leídos antes; se deshace con: devolverlos desde `RemoveExistingIdentificationsAsync`.
Decisión tomada (cambiada): el plan nunca tumba el archivo; tiene 3 regresos por fila y 100 pasadas (revisión de seguridad, CWE-407), y al tope escribe el último plan válido, con el error de fila `customers.import.row.too_many_dependent_rows` para las que quedaron sin decidir; alternativa: el 422 de archivo, o retirar todas las filas con «Empresa»; se deshace con: cambiar el final de `PlanRows`.
Decisión tomada (nueva): cuando la empresa rechaza alguna fila, el plan se rehace desde las que no traen «Empresa»; alternativa: quitar sólo las rechazadas y devolver las que cabrían, que necesita más pasadas y hace oscilar los ciclos; se deshace con: empezar `aside` con los rechazos de la primera pasada.
Decisión tomada (nueva): las filas que se nombran en ciclo se rechazan todas, también si sus clientes ya existen; alternativa: escribir la primera del archivo; se deshace con: resolver el ciclo por orden en `JudgeProbes`.
Decisión tomada (nueva): `MaxPlanPasses` vive en `CustomerImportLimits` con valor por defecto 100 y sin clave de configuración, para poder probar el tope; alternativa: una constante privada que ninguna prueba alcanza; se deshace con: volverla constante.
Decisión tomada (nueva): una empresa que cambió de número mientras se esperaban los bloqueos es `company_not_found`; alternativa: vincular a quien tenía el número antes; se deshace con: quitar ese filtro de `LoadFactsAsync`.
Decisión tomada (nueva): una celda «Etiquetas» de más de `ExcelTagCell.MaxLength` (840) caracteres es `tag_limit_per_customer`, aunque la llene un solo nombre o repetidos; alternativa: un código propio; se deshace con: cambiar el código en la regla.
Decisión tomada (nueva): un nombre de más de 120 caracteres se rechaza con `name_too_long` sólo si la fila crea la primera dirección; alternativa: recortar el destinatario; se deshace con: quitar el paso 7 de `SweepRows`.

### 2.9 Alternativas descartadas

- **Un `try/catch` por fila alrededor de `Update`, `Complete` y `Create`** (camino corto). Esconde la causa, el agregado lo comparten varias filas, y las
  filas siguientes ya se decidieron contando con la que falló.
- **Planear etiquetas y empresas antes de mirar a quién apunta cada fila.** Las dos necesitan saberlo.
- **Quitar las rechazadas y repetir, sin que vuelva ninguna.** Una fila juzgada por culpa de una rechazada se queda con un error que no le toca.
- **Rastrear qué cambió cada fila (`RowChange`, `LeansOn`)** para devolver sólo las que dependían de ella. Es lo que se construyó: la dependencia pasa
  también por presencia en el archivo, contactos en potencia, etiquetas y filas anteriores (A1 a A6), y cada vía olvidada es un rechazo falso.
- **Apartar sólo las rechazadas y dejar oscilar los ciclos hasta agotarse** (propuesta de la revisión). `TwoRowsNamingEachOtherAreBothRejected` no se
  cumple: son dos clientes nuevos, y al apartarlos cada uno sale `company_not_found`, no `company_is_contact`. Con clientes que ya existen, quien nombre
  a uno de los dos oscila con ellos y se agota con un error falso.
- **Límite de 20 pasadas para todas las filas.** Ver §2.6.
- **Copiar 160, 120, la regla del correo o la de documentos en Application.** Dos reglas que se separan son el origen de P4.

### 2.10 El nombre de la primera dirección

`Customer.NameMaxLength` es 160 y el de la primera dirección, `CustomerAddress.NameMaxLength`, es 120: un nombre entre los dos lanzaba
`customers.address.name_too_long` y tumbaba el archivo. Sale `customers.import.row.name_too_long`, campo `Name`, si se cumplen las dos:

- la fila crea al cliente, o completa a un incompleto que **ninguna aceptada anterior completa** (por eso `PlannedCustomer.IsComplete`): la segunda pasa por
  `Update`, que no toca la libreta;
- `CustomerMapping.ToFirstAddress(...)` devuelve una dirección, con los mismos argumentos que la escritura. No se repite su condición.

El mensaje nombra el 120. En cualquier otra fila el tope sigue siendo 160.

### 2.11 La celda «Etiquetas»

- `CandidateRow.TagNames` se lee **una vez**, al construir la candidata; `with` la copia. Hoy parte la celda en cada acceso y en cada pasada.
- `ExcelTagCell.MaxLength = CustomerTagAssignment.MaxPerCustomer * (Tag.NameMaxLength + 2)`: veinte nombres llenos con el `"; "` que escribe la
  exportación. `ExcelCustomerRowRules` lo mira en una regla aparte, y las dos que parten la celda corren sólo si cabe.

## 3. Código a imitar

| Pieza | Ejemplo |
| --- | --- |
| Regla de «Razon Social» | La regla de `Cuc` (`Must` sobre el valor recortado) en `C.Application/ImportCustomers.cs` |
| Regla que consulta al dominio | `DocumentNumberFormat.IsValidFor` en la misma clase |
| `IdentificationRejectionCode` | `IdentificationTypeParser.IsAllowedFor` en `C.Domain/IdentificationType.cs` |
| `LoadFactsAsync` | Las lecturas por lote de `PlanTagsAsync` y `PlanCompanyLinksAsync` en `C.Application/ImportCustomers.cs` |
| `SweepRows` | El recorrido de `LoadUpdateTargetsAsync` y el de `PlanTagsAsync` en el mismo archivo |
| `PlanCompanyLinks` y `CompanyView.Judge` | `PlanCompanyLinksAsync` de `develop`, con sus dos pasadas, en el mismo archivo |
| `CompanyView` y `PhoneCache` | `TagTally`, clase privada con el estado de una pasada, en el mismo archivo |
| `MaxPlanPasses` | `MaxRows` en `C.Application/CustomerImportLimits.cs` |
| `AfterNumberLookup` | `AfterPhoneLookup` en `TU/CustomerWriteDoubles.cs` |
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

- `C.Application/ImportCustomers.cs`: reglas de campo, `LoadFactsAsync`, `SweepRows`, `CompanyView`, `PlanCompanyLinks`, `JudgeProbes`,
  `PlanRows` y sus comentarios.
- `C.Application/ExcelTagCell.cs`: `MaxLength`.
- `C.Application/CustomerImportLimits.cs`: `MaxPlanPasses = 100`, y su comentario.
- `C.Domain/Customer.cs`: `IdentificationRejectionCode` e `IdentificationErrorFor`.
- `C.Domain/CustomerContactInfo.cs`: `IsPlausibleEmail` pública, y el comentario que dice quién valida por campo.

Modificar en `tests/`:

- `TU/ImportCustomersTestBed.cs`: recibe, como estáticos, `Stored` (con `PersonType? personType = null`), `Row`, `FullRow`, `SeedTag`, `TagsOf` y
  `ErrorOf`, que eran privados de `ImportCustomersPhoneMatchTests`; y `Limits`, como propiedad `init`.
- `TU/CustomerWriteDoubles.cs`: `AfterNumberLookup` en `FakeCustomerRepository`.
- `TU/ImportCustomersPhoneMatchTests.cs`: usa esos ayudantes y suma P5, P6 y lo del bloque 4. No cambia lo que afirmaba en `develop`.
- `TU/ImportCustomersCompanyTests.cs`: P1, P5 por empresa y el plan del bloque 4.
- `TU/ExcelCustomerRowRulesTests.cs`: P4 y el largo de la celda «Etiquetas».
- `TU/CustomerPersonTypeTests.cs`: `IdentificationRejectionCode`.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: la línea `ExcelCustomerRowRules | . | businessName` y otra de `tags`. El gate avisará
  «Requiere autorización del owner»; no frena, y se nombra en el cierre.
- `TI/CustomerStatusAndImportApiTests.cs`: la prueba de punta a punta.

Documentos:

- `README.md`, «Clientes: importación por Excel y etiquetas»: los códigos nuevos y los que salen en más casos (§2.7). La viñeta «Una fila rechazada no
  cuenta para las demás» deja de prometer «por lo que sea»: vale para lo que se decide en el plan. Se nombran las excepciones: `duplicate_in_file` se
  decide antes y cuenta también filas que luego se rechazan; las que se nombran en ciclo se rechazan todas; y una fila que no se alcanzó a resolver sale
  con su último error o con `too_many_dependent_rows`. Se quita el 422 de la pasada 100.
- `.claude/rules/customers.md`: la regla del plan. Lo que una fila le deja a la siguiente vive en `PlannedCustomer`; dentro de `PlanRows` no se consulta la
  base; una comprobación que pueda hacer lanzar al dominio se adelanta en `SweepRows`, nunca con un `try/catch`; una fila apartada se juzga como sonda
  contra el plan válido, y no se rastrea quién dependía de quién; los topes son `MaxReturnsPerRow` y `MaxPlanPasses`. Y corrige qué se lee antes y qué
  después de los bloqueos (§2.3).

No se tocan migraciones, `C.Api`, `C.Infrastructure`, `ICustomerRepository`, `ExcelCustomerPhoneMatcher`, `ExcelCustomerRowDeduplicator`,
`CustomerWriteRules`, `docs/estado.md` ni `docs/glosario.md`.

## 6. Pasos

Un commit por paso. Cada prueba RED se corre contra el código como está al empezar su paso y se pega su salida (CA1). Si una nace en verde, no se fuerza: se deja, se
declara, y el cierre dice que ese punto no se reprodujo, con el nombre de la prueba. Todas son unitarias salvo la del paso 8. Los pasos 1 a 9 ya están hechos y
quedan como historia: «hoy» es `develop`, y lo que el bloque 4 cambió está señalado. `X` es un cliente
guardado con teléfono `3001234567`; «completa» es una fila con documento, departamento y ciudad.

### Bloque 1 (hecho): lo que el dominio rechaza sale como error de fila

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
   `IdentificationErrorFor` y `AcceptsIdentification`, con las pruebas de dominio existentes en verde sin tocarlas. El paso 10 cambia la función y su prueba.
3. **Documento, país y persona en la importación** (CA3, CA4). RED en `ImportCustomersRowErrorsTests`:
   - `AForeignLegalEntityKeepsItsDocumentAndGetsTheTag`, teoría (por CUC, por teléfono): jurídica de `CR` con `CED_JUR`, fila con nombre, teléfono y
     etiqueta: sin errores, `updated`, conserva documento, país y tipo de persona, y tiene la etiqueta.
   - `ADocumentTheCountryOfTheCustomerDoesNotAllowIsARowError`: cliente de `ES`, fila con CUC, CC y sin ciudad: `identification_type_invalid`, campo
     `IdentificationType`; la otra fila entra. Hoy lanza.
   - `ACostaRicanLegalEntityWithAPassportIsARowError`: con CUC, `PASAPORTE` y sin ciudad: error de fila. Salió `identification_type_invalid`; el
     paso 10 le da su código.
   - `AForeignLegalEntityMovedToColombiaWithoutANitStillNeedsIt`: con CUC, ciudad y sin documento: `person_type_requires_nit`. Guarda de hoy.

   GREEN: el chequeo único de §2.2 en `LoadUpdateTargetsAsync`, todavía con lo guardado.

### Bloque 2 (hecho): cada fila se decide completa, en orden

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

### Bloque 3 (hecho): la empresa y el ciclo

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

   GREEN: `FileCustomer`, `PlanCompanyLinks` sobre `Planned` y un primer `PlanRows`, que rastreaba los cambios de cada fila y el paso 12 reemplaza. Las pruebas de empresa de hoy quedan en verde sin
   tocarlas; en especial `TwoRowsNamingEachOtherAreBothRejected` y `ARowNamingAFileCompanyThatTheCompanyRulesRejectedIsRejectedToo`.
8. **De punta a punta** (CA4). `CustomerStatusAndImportApiTests.RowsTheDomainWouldRejectAreRowErrorsAndTheRestImports`, integración: un archivo con una razón
   social de 161, un correo `a@b`, una fila con el CUC de un cliente de `ES` y una CC sin ciudad, y una fila buena: `202`, `completed_with_errors`, los tres
   códigos en su fila, y en el listado sólo el cliente bueno de más. Confirma el JSON y la base; nace en verde y se declara así.
9. **Cierre.** README y `customers.md`. Una corrida de las unitarias de Customers, `ArchitectureTests`, las clases `CustomerStatusAndImportApiTests` y
   `CustomerImportPhoneMatchApiTests`, y `dotnet build src/Api/Api.csproj`.

### Bloque 4: correcciones de la revisión

Parte de `c7a43e473`. RED contra ese código, salvo donde dice guarda. X, Grupo, C, A y B son clientes guardados.

10. **El dominio y los campos** (D, C, el nombre). RED:
    - `CustomerPersonTypeTests.IdentificationRejectionCodeSaysWhyADocumentIsNotAccepted` (no compila), reemplaza a
      `AcceptsIdentificationFollowsTheCountryAndThePerson` con sus ocho casos y el código como literal: `null` donde decía sí;
      (`Pasaporte`, `Juridica`, `CR`) `customers.customer.person_type_requires_ced_jur`; (`CedJur`, `Natural`, `CR`)
      `customers.customer.ced_jur_requires_juridica`; (`Cc`, sin tipo, `ES`) `customers.customer.document_type_not_allowed`; (`Cc`, `Juridica`, `CO`)
      `customers.customer.person_type_requires_nit`.
    - `ImportCustomersRowErrorsTests.ACostaRicanLegalEntityWithAPassportIsARowError`: cambia a `person_type_requires_ced_jur`.
    - `ImportCustomersRowErrorsTests.ANaturalPersonWithAStoredLegalEntityDocumentIsARowError`: natural de `CR` con `CED_JUR` guardada (por reflexión, como en
      `ImportCustomersLegacyDocumentTests`), con CUC y sin documento: `ced_jur_requires_juridica`; la otra fila entra.
    - `ImportCustomersRowErrorsTests.ANameTooLongForTheFirstAddressIsARowError`, teoría (crea, completa a un incompleto): 121 caracteres, dirección y ciudad:
      `name_too_long`, campo `Name`; la otra fila entra. Hoy lanza.
    - `ImportCustomersRowErrorsTests.ALongNameWithoutAFirstAddressIsImported`, teoría (crea sin dirección; con CUC, dirección y ciudad; segunda fila del
      incompleto que la primera completó, con la política que no exige documento): 160 caracteres, sin errores. Guarda contra pasarse.
    - `ExcelCustomerRowRulesTests.ATagCellLongerThanTwentyFullTagsFails`: 841 caracteres dan un solo error, `tag_limit_per_customer` en `Tags`; veinte
      nombres distintos de 40 unidos por `"; "` pasan.

    GREEN: §2.2, §2.10 y §2.11, y otra línea `tags` en el snapshot de claves.
11. **Lo que cambió mientras se esperaban los bloqueos** (H, I). `FakeCustomerRepository` suma `Action? AfterNumberLookup`, como `AfterPhoneLookup`. RED:
    - `ImportCustomersPhoneMatchTests.ADocumentTakenWhileWaitingForTheLocksIsTaken`: fila 2 con CUC de X y teléfono nuevo; fila 3 completa, CC `2020`, con el
      anterior y una empresa que existe; al buscar los números aparece otro cliente con esa CC: `identification_taken` en la 3 y nadie se crea.
    - `ImportCustomersCompanyTests.ACompanyThatChangedItsNumberMeanwhileIsNotFound`: la empresa cambia de NIT en ese momento: `company_not_found` y nadie
      queda vinculado.

    GREEN: §2.3.
12. **El plan** (A, B). RED, en `ImportCustomersCompanyTests` salvo donde dice otra clase:
    - `ACompanyWhoseOwnRowIsRejectedIsStillFound` (A1): la 2 `company_not_found`; Ana vinculada a X.
    - `ARejectedNewCustomerDoesNotMakeACompanyAmbiguous` (A2): Ana vinculada a X; el otro no se crea.
    - `ImportCustomersPhoneMatchTests.ARowThatFailsByTagsAfterARejectionDoesNotHideACompany` (A3): `company_not_found` en la 2, `tag_limit_per_customer` en la 4,
      la 3 `updated`, y Ana vinculada a X, que conserva su NIT y queda en 20 etiquetas.
    - `ARejectedContactIsStillACompany` (A4): X queda en Grupo, C sale `company_is_contact` y Ana queda en C.
    - `ACompanyThatBecomesAContactAfterAllIsNotACompany` (A5): Ene vinculado a X; Ana `company_is_contact`.
    - `ARowAboveTheRejectedOneAlsoFindsItsCompany` (A6): Ana, en la 2, vinculada a X.
    - `ExistingCustomersNamingEachOtherAreRejectedWithoutDraggingOthers`: A y B se nombran entre sí, con CUC, y Ana nombra a A: las dos primeras
      `company_is_contact` y Ana vinculada a A. Lo mismo, en teoría, con un ciclo de tres.
    - `AChainOfExistingCustomersKeepsTheOnesThatFit`: C1→C2→C3→X→Grupo, con CUC: entran X, C2; C3 y C1 salen `company_is_contact`.
    - `ImportCustomersPhoneMatchTests.RowsThatTakeTurnsOnACustomerWithContactsAreRowErrors`: las 150 filas de la prueba del 422, más una sin «Empresa» y una
      con la misma empresa y otro teléfono: 150 `has_contacts` y las otras dos `created`, la última vinculada.
    - `ImportCustomersPhoneMatchTests.APlanThatRunsOutOfPassesWritesWhatItHad`: `MaxPlanPasses` en 2; una empresa que no existe, una fila con empresa buena y una
      sin «Empresa»: `company_not_found`, `too_many_dependent_rows` en `companyIdentificationNumber` y `created`. No lanza.

    En verde sin tocar lo que afirman, y son la guarda del cambio: todas las de `ImportCustomersCompanyTests` y las de los pasos 5 a 7, en especial
    `TwoRowsNamingEachOtherAreBothRejected`, `AChainOfThreeLinksTheFirstContactAndRejectsTheOneThatNamesIt`, `RowsThatDependOnEachOtherEndWithOneErrorEach` y
    `ManyRowsWithTheSamePhoneAndAnUnknownCompanyAreAllRejected`.

    GREEN: `Probe`, `CompanyView`, `JudgeProbes`, `PlanRows`, `PhoneCache` y `CustomerImportLimits.MaxPlanPasses`. Se borran `RowChange`, `Changed`,
    `IndexUndone`, `LeansOn`, `PassesThatJudgeAgain` y el código de archivo.
13. **Textos** (E, F, G, K). Sin RED. README, `customers.md`, el comentario de `ImportFacts` y el `<summary>` de `ApplyCompanyLinks`, que hoy está sobre
    `TagsField`. Después, la misma corrida del paso 9.

**Pruebas de la rama que cambian:** `AcceptsIdentificationFollowsTheCountryAndThePerson` se borra (la función desaparece);
`ACostaRicanLegalEntityWithAPassportIsARowError` cambia de código; `AFileWithTooManyRowsThatDependOnRejectedOnesIsRejectedWhole` se borra (el archivo ya no se
rechaza) y la reemplaza `RowsThatTakeTurnsOnACustomerWithContactsAreRowErrors`; a `ManyRowsWithTheSamePhoneAndAnUnknownCompanyAreAllRejected` y
`RowsThatDependOnEachOtherEndWithOneErrorEach` sólo se les corrige el comentario.

Cobertura: CA1 pasos 1, 3, 5, 6 y 7; CA2 paso 7; CA3 pasos 2, 3 y 10; CA4 pasos 1, 3, 5, 8 y 10; CA5 pasos 5, 6, 7 y 12; CA6 las guardas de los pasos 3 y 6 y las pruebas de
hoy, `BlankCellsOfARowWithACucStillClear` entre ellas, sin tocarlas.

## 7. Atajos prohibidos

- Un `try/catch` por fila, o por archivo, alrededor de `Create`, `Update`, `Complete` o `LinkToCompany`.
- Copiar el 160, la regla del correo o la de NIT y `CED_JUR` en Application.
- Arreglar P1 con un `Distinct` por número en vez de por cliente: escondería dos clientes distintos con el mismo número.
- Un caso especial para `CR` o `ES` en el handler.
- Consultar la base dentro de `PlanRows` o `SweepRows`, o llamar al dominio con efectos para probar si acepta.
- Escribir una pasada en la que la empresa rechazó filas. Al tope se escribe el último plan **válido**, y ninguna fila queda sin escribir ni error.
- Tumbar el archivo entero porque el plan no se resolvió.
- Volver a rastrear qué fila dependía de cuál para decidir quién vuelve: se juzga a todas las apartadas contra el plan.
- Copiar las reglas de «Empresa» para las sondas en vez de compartir `Judge`.
- Una sonda que toque `Planned`, las etiquetas o el índice de empresas.
- Recorrer el grafo de sondas con recursión.
- Partir la celda «Etiquetas» o normalizar un teléfono en cada pasada.
- Un mensaje o código de fila elegido por país o tipo de persona en vez de por el código que da el dominio, salvo la rama de `CO` de §2.2.
- Conservar los errores de `SweepRows` de una pasada que no es la última.
- Mutar `StoredTags`, `Loaded` o un `Customer` mientras se decide.
- Contar en las pruebas pasadas, llamadas a `FindAsync` u otros pasos internos: se afirma quién se escribió, con qué y el error de cada fila.
- Reproducir P6 con `PlusNormalizer`, que no distingue formatos ni países.
- Cambiar lo que afirma una prueba de `develop`. Las de esta rama, sólo las que nombra el bloque 4.

## 8. Lo que queda al criterio del implementador

- Los nombres privados, y si los tipos del plan van arriba o abajo de `CandidateRow`.
- Los datos de las pruebas, y si una teoría se parte en dos pruebas.
- Cómo se camina el grafo de `JudgeProbes`, mientras sea lineal y sin recursión.
- Las firmas auxiliares de §2.4 a §2.6, mientras `Judge` sea una sola.
- El texto en inglés de los mensajes nuevos y la redacción de comentarios, README y regla (español, tuteo).
