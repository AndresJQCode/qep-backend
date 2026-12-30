---
paths:
  - "src/Modules/Customers/**"
  - "tests/Modules/Customers/**"
  - "src/Bootstrapper/**/Customer*.cs"
---

# Clientes

Reglas de `qep-backend` que no se deducen leyendo el código. Se cargan solas al leer o editar un
archivo que coincide con `paths` (arriba). Las reglas generales están en [`CLAUDE.md`](../../CLAUDE.md).

- **Un filtro nuevo del listado entra en `CustomerListFilter`, `CustomerListCriteria` y `CustomerRepository.FilteredQuery`**
  (tarjeta 844), nunca sólo en `SearchAsync` o en `ListForExportAsync`: la lista y la exportación comparten esos tres puntos para
  que el Excel traiga lo que la grilla muestra. Cuando la exportación declaraba sus filtros aparte ignoraba Departamento, Ciudad y
  Ficha. Si el filtro es un arreglo, el endpoint `POST …/export` lo marca con `[FromQuery]`: sin eso las minimal APIs no lo
  infieren y la ruta falla al atender cualquier petición, con todo compilando.
- **Un cliente puede ser `Incomplete`** (sin CUC, dirección ni clasificación): lo crean la ingesta
  de Messaging, la importación de pedidos de Shopify (`Customer.CreateIncompleteFromExternalSale`, sin BSUID ni IGSID)
  y `POST /pos/customers` (incompleto **con** documento y teléfono, sin CUC; spec 2026-10-14, POSC-05). Los de
  Messaging y Shopify no traen documento, los del POS sí: el pre-chequeo de identificación de Pos (el 422 con `existing`)
  depende de que `FindExistingIdentificationsAsync` devuelva también a los incompletos dueños de un documento; no lo
  "optimices" con `Completeness == Complete`. Todo código nuevo que lea `Cuc`, `IdentificationType`, `Address`,
  `Country` o `ClassificationId` de un `Customer` tiene que tratar el `null`; Quotations lo rechaza con
  `client_incomplete` **antes** que `client_cuc_missing`, y un reporte que agrupe por clasificación o ciudad
  filtra `Completeness == Complete`.
- **La expresión normalizada del documento vive en dos lugares y tienen que ser iguales carácter por carácter** (spec 2026-10-24).
  `CustomerIdentificationSql.NormalizedNumber` (las consultas de coincidencias y anomalías) y el literal de la migración
  `AddCustomerIdentificationNormalizedIndex` (`upper(regexp_replace(identification_number, '[^0-9A-Za-z]', '', 'g'))`): una migración
  no lee constantes. Si difieren, la consulta sigue dando el resultado correcto pero Postgres deja de usar
  `IX_customers_tenant_identification_normalized` y recorre la tabla, sin error ni prueba de resultado que se ponga roja. Sólo lo
  dice `TheMatchQueryUsesTheNormalizedIndex`; cambia las dos juntas, con una migración nueva para el índice.
- **El `Version++` del fusionado es lo que impide fusionar al mismo cliente en dos que quedan.** `ApplyMergedInto` pasa por
  `Touch` y sube la versión del fusionado, así que dos fusiones simultáneas del mismo cliente hacia distintos que quedan
  chocan por concurrencia optimista, y `merged_into_id` lo saca de toda fusión posterior (`customers.merge.already_merged`).
  No quites el `Touch` ni marques fusionados con un `ExecuteUpdate` que se salte el agregado.
- **El evento de datos tributarios sale de `CustomersUnitOfWork`, no de cada handler** (spec 901): mira el `ChangeTracker` y deja
  `customers.customer.tax-data-changed.v1` cuando cambia `VatSurplus`, entran o salen filas de `customer_tax_rates` o
  `customer_withholding_agent_cities`, o se fusiona un cliente. Un `ExecuteUpdate` o SQL crudo sobre `vat_surplus`,
  `customer_tax_rates` o `customer_withholding_agent_cities` se lo salta: los borradores quedan viejos sin ningún error, y ese camino
  tiene que publicar el evento.
- **La tabla de tipos de documento por país vive una sola vez, en `DocumentTypesByCountry` (`BuildingBlocks.Domain`, carpeta `Identification`).** Companies conserva su tabla tipada
  propia, atada por `DocumentTypesByCountryTests`; Customers (`IdentificationTypeParser`) y Quotations (`PartyFiscalTypesParser`) las atan sus pruebas de paridad. Customers y las
  partes de facturación comparan el tipo con **su propio** país en cada escritura (una fila guardada que no cumple se lee, pero no se puede volver a guardar igual); un país vacío
  en una parte es `CO`.
- **El formato del número de documento vive una sola vez, en `DocumentNumberFormat` (`BuildingBlocks.Domain`, carpeta `Identification`).** `NIT`, `CC` y `CE` solo admiten
  dígitos, punto, guion y espacio (con al menos un dígito); los demás tipos son alfanuméricos y no se tocan. Hr tiene su propia versión, `HrDocumentNumberRules` (CC, CE, PEP y PPT, sin
  espacios), porque sus tipos son otros. Un camino nuevo que escriba un número usa las dos capas: el validador (error de campo `IdentificationNumber`) y el dominio (código
  `<módulo>.…_not_numeric`). La regla bloquea **siempre al escribir**, también un número viejo reenviado sin cambios; al leer no se comprueba (una fila vieja con letras se lee
  igual). No toques `CustomerIdentificationNumbers.Normalize` ni su gemela en SQL: la clave de duplicados sigue igual.
- **La importación por Excel crea etiquetas en tipo oración y nunca las quita** (spec 2026-11-17). La celda «Etiquetas» se lee
  una sola vez con `ExcelTagCell.Parse` (validador y handler), la etiqueta nueva se bautiza con `TagNameFormat.SentenceCase` y la
  que ya existe conserva su nombre aunque el archivo la traiga con otras mayúsculas. Un camino nuevo que escriba etiquetas desde
  un archivo pasa por esas dos funciones; y no «simplifiques» la celda a «reemplaza la lista»: la exportación escribe las
  actuales, pero un archivo armado a mano borraría las que puso el asesor. Y `Direccion` dejó de ser obligatoria en el Excel
  (`ca9ee15c`): es opcional en el formulario y en el dominio, y la regla vieja del importador sólo impedía cargar listas de
  nombre y celular.
- **La importación por Excel resuelve el teléfono antes de validar las filas** (tarjeta 846): de ahí sale si a una fila sin CUC se le
  exigen los datos de un alta. `ExcelCustomerPhoneMatcher` decide a quién apunta (varios dueños es error de fila; documento distinto es
  otra persona). `Match` compara sólo contra la base: lo que las filas anteriores le escriben a un cliente, y si sigue teniendo ese
  teléfono, se mira en `SweepRows`, que corre dentro de `PlanRows` sólo con las filas que se escriben (tarjeta 854). Un incompleto
  reconocido así se completa (`Complete`) o sólo se etiqueta: **nunca pasa por `Update`**, que lanza y
  tumbaría el archivo entero. En esas filas una celda vacía conserva lo guardado; en una fila con CUC sigue borrando.
- **La importación por Excel decide todo el archivo en memoria antes de escribir** (tarjeta 854). Lo que una fila le deja a la
  siguiente (documento, país, teléfono) vive en `PlannedCustomer`: un dato nuevo que condicione a las filas posteriores va ahí,
  no en el `Customer` cargado, que no se muta al decidir. Dentro de `PlanRows` no se consulta la base: lo que haga falta se lee
  en `LoadFactsAsync`, una vez. Una comprobación nueva que pueda hacer lanzar al dominio se adelanta en `SweepRows` como error
  de fila, **nunca con un `try/catch`** por fila ni por archivo.
  - **Antes de los bloqueos sólo se consulta a quién bloquear** (dueños de teléfono, CUC, documento y número de «Empresa»). Lo que
    decide se vuelve a mirar después: el teléfono con el cliente cargado, el documento de las filas por teléfono (una que
    resulta ser otra persona crea) y quién sigue teniendo cada número de «Empresa».
  - **Cuando la empresa rechaza filas, se apartan y se juzgan como sondas** contra el plan válido de las demás (`JudgeProbes`,
    con `CompanyView.Judge`, la misma regla de las aceptadas), y vuelven las que caben. Una sonda no toca `Planned`, las
    etiquetas ni el índice de empresas. **No rastrees qué fila dependía de cuál** para decidir quién vuelve: esa lista siempre
    deja un caso por fuera.
  - Los topes son `MaxReturnsPerRow` (por fila) y `CustomerImportLimits.MaxPlanPasses`: acotan el tiempo con los bloqueos
    tomados. Al llegar se escribe el último plan válido; el archivo no se cae y ninguna fila queda sin escribir ni error.
- **`PosCustomerLookupTests.TheIdentificationTypesMatchTheCustomersModule` compara Pos con `AllowedFor("CO")`, igual que la importación de clientes por Excel y la de contratos de
  servicio.** Ensanchar Customers no ensancha a ninguno de ellos; si el owner lo quiere, es una decisión aparte.
- **`MergeForStore` toma el país de la solicitud junto con su documento cuando el cliente no tiene documento** (la dirección sale de la solicitud y el teléfono conserva su E.164
  anterior cuando se reemplaza el país); `CustomerMergePlan` rellena documento y país como un par.
- **`CustomerReferenceLock` serializa el borrado contra quien referencia al cliente** (advisory lock por cliente, `Exclusive` para el
  borrado, `Shared` para escritores). Lo toman las unidades de trabajo de Quotations, Loans, ServiceContracts, Support, Scheduling y Projects (`ProjectsUnitOfWork`: toda alta de proyecto, no sólo el proyecto en blanco); en Messaging, el ingreso
  (entrante y coexistencia), el opener, el cambio de cliente y el despacho de campañas, con **un solo candado compartido antes de
  cualquier candado de fila de conversación**. El borrado además toma el candado por conversación del runner de Automations
  (`AutomationsConversationLock.Namespace`) antes del `FOR UPDATE` de `conversations`: sin ese orden hay un ciclo de espera que la base
  no detecta. Todo esto exige `READ COMMITTED`; en `REPEATABLE READ` el chequeo de bloqueadores vería una foto vieja. El POS y los
  escritores del pipeline **no** lo toman: una venta creada en plena corrida puede conservar el id borrado (su foto sigue mostrándose).
  El protocolo (claves del candado, transacción READ COMMITTED, orden, recolección y guardado) vive una sola vez en `ReferenceLock`
  (BuildingBlocks.Infrastructure); `CustomerReferenceLock` y `CustomerReferenceWrites` son fachadas y `SupplierReferenceLock` y
  `CompanyReferenceLock` (ver `companies.md`) son otras instancias. Otra referencia sin FK declara su `ReferenceLock`, no copia el
  protocolo; no cambies un prefijo de clave: en un rollout las réplicas viejas dejarían de excluirse. `ReferenceLock` también recoge
  referencias que viven en una dependiente (`OwnedReferenceSource`) y guarda con los candados de varios protocolos a la vez
  (`ReferenceLock.SaveHoldingAsync` con `ReferenceGroup`): lo usa `QuotationsUnitOfWork`, que sostiene cliente y compañía.
- **Bajo el candado compartido se exige que el cliente esté activo; Mensajería, en cambio, sigue al fusionado hasta el que queda** (tarjetas
  587 y 602). La fusión no borra al fusionado: lo deja con `is_active = false` y `merged_into_id`, así que comprobar sólo que la fila
  exista deja escribir una referencia al fusionado. `CustomerReferenceLock` tiene instancias con el **mismo** prefijo (el mismo candado):
  `Protocol` suma `AND is_active` (lo usan `SaveHoldingAsync` y `HoldAsync` de `CustomerReferenceWrites`, y `QuotationsUnitOfWork`), y
  `NotMerged` suma `AND merged_into_id IS NULL` y no `is_active`: `CustomerReferenceWrites.HoldSurvivorAsync`, sólo en
  `MessagingCustomerReferenceLock`, devuelve el cliente que quedó sostenido (el mismo, o el que queda si lo fusionaron, con un savepoint
  que suelta el candado del fusionado antes de pedir el del que queda: un solo candado de cliente a la vez) y `null` si no existe. Sigue los
  saltos que haya (el que queda también pudo fusionarse mientras se esperaba) y corta un ciclo de `merged_into_id` con
  `InvalidOperationException`: volver a un id ya visto es siempre un ciclo, porque un fusionado no vuelve a quedar libre; no lo atrapes ni lo
  conviertas en `null` o en `CustomerVanishedException`, que taparían datos dañados.
  Mensajería no exige `is_active` porque un cliente desactivado a mano conserva su conversación: con la regla estricta, su entrante se
  reintentaría y se perdería; y tampoco rechaza al fusionado, porque perdería su entrante: lo escribe con el que queda. No pases otro
  escritor a `NotMerged`. En la carrera cada módulo responde su `…_not_found`, no su código de inactivo (el candado sólo dice sí o no); por eso
  un caso de uso que escribe una referencia **nueva** comprueba antes `IsActive` para dar el código correcto. Editar, pagar o mover un registro
  de un cliente inactivo sigue funcionando: `Collect` sólo junta entidades nuevas o con la referencia cambiada. Un destinatario de campaña
  fusionado conserva el id del fusionado a propósito. Con una plantilla MARKETING el despacho lo descarta como `inactive` antes de abrirle
  una conversación; con una UTILITY no se descarta (sólo se salta por inactivo en MARKETING) y llega al abridor, que abre la conversación del
  que queda gracias a `HoldOrNotFoundAsync`.
  **Cuando la persona no eligió al cliente, la carrera no se le devuelve:** el formulario público de Soporte y el alta de ticket desde
  conversación siguen sin cliente (`SupportTicketRules.TryHoldCustomerAsync`), y la Tienda vuelve a resolverlo y reintenta una vez
  (`StoreDomainException.CustomerUnavailable`).
- **La búsqueda de clientes por nombre o razón social sin tildes** (tarjeta 934, filtro de pedidos) tiene la expresión en dos
  lugares, `CustomerNameSearchSql` y la migración `AddCustomerNameSearchIndexes`: deben ser iguales carácter por carácter, y sólo
  `TheSearchUsesBothFoldedIndexes` (con `EXPLAIN`) lo detecta. El escape de `%`, `_` y `\` va en SQL **después** de quitar las tildes,
  nunca en C#: `unaccent` convierte los de ancho completo en comodines. `customers.fold_accents` es `IMMUTABLE` porque sirve un índice:
  si cambian las reglas de `unaccent` (otra versión de Postgres), hay que reconstruir los dos índices con `REINDEX`. Las demás
  búsquedas por nombre (clientes, Mensajería, cotizaciones de proyecto) siguen distinguiendo tildes.
