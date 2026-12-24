# 664 — Proyectos: órdenes de compra del cliente

- Tarjeta: 664, <https://trello.com/c/Hz8xDONs>. Rebanada 14 de 21.
- Rama: `feature/project-billing-lot-662`, desde `develop` `b97d86ca9`. Lote apilado: 725, 662, **664**, 668, 670, 672, 673, 676.

En las rutas de este documento, `P` es `src/Modules/Projects/Modules.Projects`, `S` es `src/Modules/Storage/Modules.Storage` y `T` es
`tests/Modules/Projects/Modules.Projects` (`P.Domain/X.cs` es `src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

Algunos clientes sólo pagan contra una orden de compra. Guardarla en el proyecto, decir qué cobros cubre y, si el proyecto lo pide, no dejar facturar
sin ella.

Pedido del owner, literal: «agrupa todas las tarjetas que puedas trabajar en esta sesion y así correr un solo gate»
Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesas 14 (Prefactura), 15 (Cobros) y 16 (CobroMes)
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

Criterios de aceptación (copiados de la tarjeta; el número es para citarlos):

- (CA-1) Una orden cubre varios cobros y cada cobro lleva una como máximo.
- (CA-2) Sólo se exige la orden con `purchaseOrderRequired` activo, y sólo para facturar.
- (CA-3) Con la exigencia activa, registrar la factura de un cobro sin orden vigente responde 422 `projects.charge.purchase_order_required`; una orden anulada no cuenta.
- (CA-4) Activar la exigencia no cambia los cobros ya facturados.
- (CA-5) El archivo (PDF o imagen) va al almacenamiento privado y se descarga con permiso.
- (CA-6) Una orden anulada sigue visible con su motivo y deja libres sus cobros sin facturar.
- (CA-7) `balance` puede quedar negativo: avisa y no frena.
- (CA-8) Si el hito ya tiene orden, el cobro que nace de él la toma.

Contrato aprobado por el owner (2026-12-22): bajo `/api/v1/tenants/{tenantId}/projects/{id}`, con `projects.billing.manage`.

- `GET …/purchase-orders` y `POST …/purchase-orders` {`number`, `issuedOn`, `amount`, `milestoneIds[]`, `chargeIds[]`, `note`, `fileId`}.
- `POST …/purchase-orders/{poId}/void` {`reason`} y `GET …/purchase-orders/{poId}/download`.
- `PUT …/charges/{chargeId}/purchase-order` {`purchaseOrderId`}.
- La respuesta suma `invoiced` y `balance`. `amount` `null` = sin valor, y entonces `balance` también es `null`.
- `PUT …/billing/settings` suma `purchaseOrderRequired`, apagado por defecto. `GET …/billing` lo devuelve. Un campo ausente conserva su valor.
- `PUT …/charges/{chargeId}/invoice`: 422 `projects.charge.purchase_order_required` si el proyecto la exige y el cobro no tiene orden vigente.
- Errores: 422 `validation.failed` en `number`; 422 `projects.purchase_order.file_invalid` y `projects.purchase_order.already_covered`.
- Lo que no cambia: las órdenes de compra del módulo Compras, que son otra cosa.

Fuera de esta rebanada: el número en las observaciones de la factura (676 y 677) y la exigencia al emitir la electrónica. Atajos aprobados: ninguno.

## 2. Diseño

### 2.1 Términos

- **Orden de compra del cliente** (`ClientPurchaseOrder`): documento con que el cliente autoriza uno o varios **Cobros**. _Evitar:_ orden de compra, a secas (es de Compras). nuevo

En este documento, una orden está **vigente** si no se ha anulado. Un cobro está **vivo** si no es `Voided`.

**No es la de Compras.** `Modules.Purchases` tiene `PurchaseOrder`: lo que la empresa le compra a un proveedor. Aquí todo se llama
`ClientPurchaseOrder` (clase, tabla, tipo de archivo, recurso de auditoría); sólo las rutas y los códigos dicen `purchase-orders` y
`projects.purchase_order.*`, porque así se aprobó el contrato. No hay referencia entre los dos módulos.

### 2.2 Depende de

- 662 (enlace público): nada. Su cuerpo se arma campo por campo, así que la orden no sale a la página.
- Lo que ya está en `develop`: el consecutivo como candado (633), los ajustes (650 y 658) y `ProjectCharge.CanInvoice` (658).

Lo que esta tarjeta les deja a las siguientes:

- **`CanInvoice` recibe un `ProjectInvoiceGate`** (§2.5), no un `bool`. La 668 y la 676 lo usan.
- **`milestoneIds` se valida contra `ProjectBillingPlanReader.ReadAsync(...).Milestones`**, nunca contra `IProjectsBillingPlanSource`: ahí es donde la 670 une los
  hitos agregados, y así su id sirve sin tocar esto.

### 2.3 Lo verificado en el código

- Se factura por un solo camino, `ProjectCharge.SetInvoice`, desde `ProjectChargeWriter.SetInvoiceAsync`. `CanInvoice(bool)` lo leen ese método y
  `ProjectChargeComposer.ActionsOf`.
- Un cobro nace de un hito por dos caminos: marcar a mano (`MarkAsync`) y el proceso por fecha (`ChargeDueMilestoneAsync`, sin petición). Los dos
  pasan por `CreateUnderNumberLockAsync`, que tiene el gancho `alongside`, ya con el candado del consecutivo.
- Las bases de un cobro ya van sin IVA y con el anticipo descontado. En la mesa 15 la orden de $ 47.600.000 cubre anticipo (27.200.000) e hito 2
  (20.400.000), con $ 27.200.000 facturados y $ 20.400.000 de saldo: **todo es antes de IVA**.
- La consola de Storage (`storage.file.delete`) borra cualquier archivo que no sea de dueño de sistema ni un comprobante referenciado. Los PDF y las
  imágenes privados de otros módulos (`LeaveAttachment`, `HrDocument`, `ProjectQuotation`) son de **dueño de sistema** y suben por una ruta del módulo.
- El contrato aprobado pide `fileId` y no dice con qué ruta se sube.

### 2.4 Piezas

| Pieza | Capa | Qué hace |
| --- | --- | --- |
| `ClientPurchaseOrder` | `P.Domain` | Raíz propia: los datos de la orden, los hitos que cubre y su anulación. |
| `ProjectInvoiceGate` | `P.Domain` | Lo que un proyecto exige para facturar, leído en vivo. |
| `ProjectCharge.PurchaseOrderId` | `P.Domain` | La orden del cobro: una como máximo, por construcción. |
| `ProjectBillingSettings.PurchaseOrderRequired` | `P.Domain` | La opción, con la `Version` de los ajustes. |
| `ClientPurchaseOrderWriter` | `P.Application` | Crear, anular y asignar, siempre bajo el candado; y darle al cobro que nace la orden de su hito. |
| `ProjectInvoiceGateReader` | `P.Application` | El único sitio que lee las opciones y las órdenes para armar el `ProjectInvoiceGate`. |
| `IClientPurchaseOrderRepository` | `P.Application`, adaptador en `P.Infrastructure` | Lecturas y alta. |
| `IClientPurchaseOrderFiles` | `P.Application`, adaptador `ClientPurchaseOrderFiles` en Bootstrapper | El archivo sobre Storage. |
| `FileOwnerType.ClientPurchaseOrder` y `ClientPurchaseOrderFileSweep` | `S.Domain` y `S.Infrastructure` | Dueño de sistema y barrido de los que nadie nombra. |
| `IClientPurchaseOrderFileReferences` | `S.Application`, adaptador en Bootstrapper | Qué archivos siguen en uso. |

### 2.5 El dominio

```csharp
// P.Domain/ClientPurchaseOrder.cs
public sealed class ClientPurchaseOrder
{
    public const int NumberMaxLength = 60;
    public const int NoteMaxLength = 500;
    // Id, TenantId, ProjectId, Number, IssuedOn, Amount (decimal?), Currency, Note, FileId, FileName,
    // MilestoneIds, VoidReason, VoidedAt, VoidedChargeIds, Version, CreatedAt, UpdatedAt
    public bool IsInForce { get; }                                    // VoidedAt es null

    public static ClientPurchaseOrder Create(Guid tenantId, Guid projectId, ClientPurchaseOrderData data, DateTimeOffset now);
    public bool CoversMilestone(Guid milestoneId);                    // vigente y lo tiene en MilestoneIds
    public void CoverMilestone(Guid milestoneId, DateTimeOffset now);
    public void ReleaseMilestone(Guid milestoneId, DateTimeOffset now);
    public void Void(string reason, IReadOnlyCollection<Guid> liveChargeIds, DateTimeOffset now);  // ya anulada: already_voided
}

// P.Domain/ProjectInvoiceGate.cs
public sealed record ProjectInvoiceGate(
    bool PreInvoiceRequired, bool PurchaseOrderRequired, IReadOnlySet<Guid> PurchaseOrdersInForce);

// P.Domain/ProjectCharge.cs
public Guid? PurchaseOrderId { get; private set; }
public bool CanInvoice(ProjectInvoiceGate gate);          // reemplaza CanInvoice(bool)
public bool CanSetPurchaseOrder(bool currentInForce);
public bool SetPurchaseOrder(Guid? purchaseOrderId, bool currentInForce, DateTimeOffset now);  // false si es la misma
public bool SetInvoice(string number, DateOnly issuedOn, ProjectInvoiceGate gate, DateTimeOffset now);
```

**Facturar.** `CanInvoice` es `Confirmed`, prefactura aceptada si se pide y, si se pide orden, `PurchaseOrderId` dentro de `PurchaseOrdersInForce`.
Es la única regla. Cuando no se puede, los errores de hoy conservan su orden y el de la orden va **de último**: primero
`projects.charge.pre_invoice_not_accepted`, después `projects.charge.purchase_order_required`. Corregir una factura (`CanEditInvoice`) no mira la
orden (CA-4). `CanGeneratePreInvoice(bool)` no cambia.

La vigencia se compara con las órdenes leídas en ese momento y no se deduce de que el cobro tenga un id. Así un cobro que quedó apuntando a una orden
anulada nunca se puede facturar por eso, venga de donde venga: quitar la factura de un cobro cuya orden se anuló después, o un pod viejo.

**Poner, cambiar o quitar la orden de un cobro** (`CanSetPurchaseOrder`):

| Estado del cobro | Se permite | Si no |
| --- | --- | --- |
| `Draft`, `Confirmed` | Siempre | — |
| `Invoiced`, `Paid` | Sólo si no tiene una vigente (la orden llegó después, o se anuló y la reemplaza otra) | `projects.charge.invoiced` o `projects.charge.paid` |
| `Voided` | Nunca | `projects.charge.already_voided` |

**Hito y cobro dicen lo mismo.** Cubrir un hito que tiene un cobro vivo cubre también ese cobro, y cubrir el cobro de un hito cubre también el hito.
Cambiar la orden del cobro de un hito mueve el hito de una orden a la otra; quitarla lo suelta. Sin esto, la orden diría «cubre Anticipo» mientras el
anticipo lleva otra, y el siguiente cobro del hito tomaría la equivocada.

**Anular la orden (CA-6).** Guarda el motivo y, en `VoidedChargeIds`, los cobros vivos que tenía. Suelta los `Draft` y `Confirmed`
(`PurchaseOrderId` queda en `null` y sube su `Version`); los `Invoiced` y `Paid` conservan el vínculo y no cambian de versión. La orden conserva
`MilestoneIds` y `VoidedChargeIds` como historial, para que la pantalla siga diciendo qué cubría; como ya no está vigente, el hito queda libre.

**El cobro que nace de un hito (CA-8)** toma la orden vigente que cubre el hito, por los dos caminos. Volver a marcar un hito anulado también la toma. Un
hito anulado sin haberse cobrado (`BornVoided`) no toma nada, y el soporte tampoco: no tiene hito, se cubre su cobro.

### 2.6 `invoiced` y `balance`

Se calculan al leer, en un solo sitio (`ClientPurchaseOrderDto.Of`), y no se guardan:

- `invoiced`: suma de `Base` (antes de IVA, ya sin el anticipo) de los cobros `Invoiced` y `Paid` con esa orden **y su misma moneda**.
- `balance`: `amount − invoiced`; `null` si `amount` es `null`. Puede ser negativo y nada lo frena (CA-7).

`Currency` es la del plan al crear la orden. Se guarda porque un proyecto en blanco puede cambiar de moneda, igual que en `ProjectCharge`.

### 2.7 El archivo (CA-5)

Se copia el patrón de `LeaveAttachment`, el último de Storage con barrido:

1. `POST …/purchase-orders/files` abre la subida: dueño de sistema `FileOwnerType.ClientPurchaseOrder` (19 letras, cabe en `varchar(20)`), con el
   **proyecto** como `ownerId`. Responde el PUT firmado y sus cabeceras. PDF, JPG, PNG o WebP de hasta 10 MB.
2. El navegador sube a `staging/`.
3. `POST …/purchase-orders` completa la subida (`IStorageSystemUploads.CompleteAsync`: tamaño, magic bytes, antivirus y promoción) antes de abrir la
   transacción, y sólo acepta el archivo si es de esa empresa **y de ese proyecto**, quedó disponible y se subió hace 12 horas o menos. Todo lo demás
   (falta, no existe, de otro proyecto, de otra empresa, sin subir, rechazado o viejo) es el mismo 422 `projects.purchase_order.file_invalid` en
   `fileId`: el código no dice de quién es un id ajeno.
4. `GET …/{poId}/download` responde `{ url }`, firmada por 5 minutos, tomada de `Uri.AbsoluteUri`. También en una orden anulada.

El archivo no aparece en la consola de Storage, que es lo que evita que alguien con `storage.file.delete` borre el soporte de una orden.

**Uso declarado.** `ClientPurchaseOrderFileSweep` (un `UnreferencedFileSweep` más, dentro del worker que ya existe) suelta los de más de 24 horas que
ninguna orden nombra. Pregunta por `IClientPurchaseOrderFileReferences`, cuyo adaptador usa
`IClientPurchaseOrderRepository.FindNamedFilesAsync(tenantId, fileIds)`; una orden **anulada también lo nombra**. El tope de 12 horas del paso 3 y las
24 del barrido evitan que se suelte un archivo que se está adjuntando. Borra lógico, como los barridos de plantillas y chatbots: la purga directa es de
los datos de salud. La eliminación de la empresa se lleva los archivos por `StorageTenantDataPurger`, que no distingue dueños.

`P.Application` no referencia Storage: el dueño y la traducción de sus errores viven en el adaptador de Bootstrapper.

### 2.8 Concurrencia y candados

Crear, anular y asignar toman **el candado del consecutivo de cobros** antes de leer, el mismo de marcar un hito. No gastan número:

```csharp
// IProjectChargeNumberGenerator, con ProjectNumberCounter.LockAsync en P.Infrastructure
Task LockAsync(Guid tenantId, CancellationToken cancellationToken);   // exige transacción; crea la fila si falta y SELECT … FOR UPDATE
```

Orden dentro de `ClientPurchaseOrderWriter`: transacción → `LockAsync` → lee **todas** las órdenes y los cobros del proyecto, con seguimiento →
decide → guarda con su auditoría → commit. El orden global sigue siendo contador de cobros → contador de prefacturas → filas.

| Carrera | Qué pasa |
| --- | --- |
| Dos órdenes que cubren el mismo cobro o hito | La segunda espera, ve la primera y recibe 422 `already_covered`. |
| Cubrir un hito mientras se marca (a mano o por fecha) | Van en fila. Si la orden va primero, el cobro nace con ella; si va después, encuentra el cobro y lo cubre. |
| Dos anulaciones de la misma orden | La segunda la ve anulada: 422 `already_voided`. |
| Asignar una orden mientras se anula | En fila: la asignación la ve anulada, o la anulación ve el cobro y lo suelta. |
| Facturar mientras se anula la orden, o se quita | Las dos suben la `Version` del cobro: gana una y la otra recibe 412. |
| Quitar la factura mientras se anula la orden | Puede quedar apuntando a la anulada. No importa: no está en `PurchaseOrdersInForce`. |
| Activar la exigencia mientras se factura | Vale como si una hubiera ido antes. |
| El mismo número dos veces a la vez (doble clic) | La segunda ve el número y responde 422 en `number`. Red: `IX_client_purchase_orders_live_number`, traducido por nombre al mismo 422. |

`SetInvoiceAsync` lee el `ProjectInvoiceGate` **antes** que el cobro. Si la orden se anula en medio, el cobro llega con otra versión y es 412.

### 2.9 Contrato

`ClientPurchaseOrderDto`:

| Campo | Tipo | Qué es |
| --- | --- | --- |
| `id`, `number`, `issuedOn` | `Guid`, `string`, `DateOnly` | El número es el del cliente, recortado |
| `amount` | `decimal?` | Antes de IVA; `null` = sin valor |
| `currency` | `string` | La de la orden |
| `milestoneIds`, `chargeIds` | listas completas, también vacías | Los hitos que cubre; los cobros vivos que la llevan o, en una anulada, los que llevaba al anularla |
| `invoiced`, `balance` | `decimal`, `decimal?` | §2.6 |
| `note` | `string?` | |
| `fileName` | `string` | El que Storage verificó |
| `voidReason`, `voidedAt` | `string?`, `DateTimeOffset?` | `null` = vigente |
| `createdAt` | `DateTimeOffset` | |

| Ruta | Cuerpo | Responde |
| --- | --- | --- |
| `GET …/purchase-orders` | — | 200 con la lista, de la más nueva a la más vieja, con las anuladas |
| `POST …/purchase-orders/files` | `{ name, mimeType, sizeBytes }` | 201 `{ fileId, uploadUrl, headers }` |
| `POST …/purchase-orders` | el del contrato | 201 con la orden |
| `POST …/purchase-orders/{poId}/void` | `{ reason }` | 200 con la orden |
| `GET …/purchase-orders/{poId}/download` | — | 200 `{ url }` |
| `PUT …/charges/{chargeId}/purchase-order` | `{ purchaseOrderId }`; `null` la quita | 200 con el cobro |

- **Orden de errores al crear:** 403; 422 `validation.failed`; 404 del proyecto; 404 `projects.milestone.not_found` (no está en
  `ProjectBillingPlanReader.ReadAsync(...).Milestones`); 422 `file_invalid`; y bajo el candado 404 `projects.charge.not_found`, 422
  `projects.charge.already_voided`, 422 `already_covered` (en `milestoneIds` o `chargeIds`) y 422 `validation.failed` en `number` repetido.
- **Validador:** `number` obligatorio, hasta 60, recortado; `issuedOn` obligatorio, sin rechazar fechas futuras; `amount` nulo o mayor que 0, con
  hasta 2 decimales y 16 enteros; `note` hasta 500; `milestoneIds` y `chargeIds` nulos valen como vacíos, sin `Guid.Empty` y hasta 500. Ningún texto
  lleva el carácter nulo. Una orden sin nada que cubrir se acepta: se asigna después.
- **Anular:** 403, 422 en `reason`, 404 del proyecto, 404 de la orden, 422 `already_voided`. Sin `If-Match`, como anular un hito.
- **Asignar:** 428, 403, 404 del proyecto, 404 del cobro, 412, 404 de la orden, 422 `already_voided` si está anulada y la regla del cobro. Aquí no
  hay `already_covered`: el `PUT` reemplaza la del cobro. La misma orden responde 200 sin versión nueva ni auditoría.
- Todo funciona con el proyecto pausado, en los dos modos de cobro y en un proyecto en blanco.
- `ProjectChargeDto` suma `purchaseOrder` `{ id, number, voided }` o `null`. `voided` es `true` en un cobro facturado cuya orden se anuló.
- `allowedActions` del cobro suma `SetPurchaseOrder`, de última, si `CanSetPurchaseOrder` y hay algo que hacer: el proyecto tiene una orden vigente
  o el cobro lleva una. Sin órdenes, la lista es la de hoy. `Invoice` deja de salir si falta la orden exigida.
- `GET …/billing` suma `purchaseOrderRequired`. `UpdateProjectBillingSettingsRequest` suma `bool? PurchaseOrderRequired = null`: ausente o `null`
  conserva. `ProjectBillingChange` suma el `bool`, sin valor por defecto. Vale también en `Fixed`.

#### Desviaciones del contrato

- **D-1. Ruta nueva `POST …/purchase-orders/files`.** El contrato pide `fileId` y no dice cómo se sube. `POST /files` no sirve: pide
  `storage.file.upload` y dejaría el archivo a la vista y al borrado de la consola de Storage.
- **D-2. 422 `validation.failed` también en `issuedOn`, `amount`, `note`, `milestoneIds`, `chargeIds`, `reason` y, al abrir la subida, `name`, `mimeType` y `sizeBytes`.**
- **D-3. Dos códigos nuevos:** 404 `projects.purchase_order.not_found` (también si el archivo ya no está disponible al descargar) y 422
  `projects.purchase_order.already_voided`. Se reutilizan `projects.milestone.not_found` y `projects.charge.not_found`, `.already_voided`, `.invoiced` y `.paid`.
- **D-4. `PUT …/charges/{chargeId}/purchase-order` pide `If-Match`** con la `version` del cobro (428 y 412), como toda escritura de un cobro, y
  `purchaseOrderId: null` la quita.
- **D-5. La orden suma `currency`, `fileName`, `voidReason`, `voidedAt` y `createdAt`; el cobro, `purchaseOrder` y la acción `SetPurchaseOrder`.** Las mesas 14 y 15 los dibujan.
- **D-6. Un número repetido entre las órdenes vigentes del proyecto es 422 en `number`.** El código está en el contrato; el caso no.

### 2.10 Auditoría, permisos, purga y sondas

- Permiso único, `projects.billing.manage`, en la política de la ruta y otra vez en el handler (`ProjectsAuthorization`). Otra empresa es 403; una orden
  de otro proyecto de la misma empresa, 404. Todo método del repositorio recibe `tenantId`.
- Recurso nuevo `client_purchase_order` (su id), en el mismo `SaveChanges` y sólo con nombres de campos: `projects.client_purchase_order.created` y
  `.voided`. Asignar o quitar audita el cobro: `projects.charge.purchase_order_set`, con `["purchaseOrderId"]`. Los ajustes suman
  `purchaseOrderRequired`. Un cobro que nace con la orden audita `projects.charge.created` como hoy.
- `ProjectsTenantDataPurger` suma `client_purchase_orders`, después de los cobros y antes de los proyectos.
- `ProjectsUserReferenceProbe` no cambia: la orden no guarda membresías; quién la adjuntó queda en la auditoría.
- No hay SQL entre módulos nuevo. `OrdersReportSource` lee `project_charges` por columnas que no cambian.
- El tablero no cambia y sigue sin dinero.

### 2.11 Migración `AddClientPurchaseOrders`

El `Up` no borra, no altera ni corre SQL:

- `projects.client_purchase_orders`: `id uuid` PK, `tenant_id`, `project_id` (FK a `projects`, `ON DELETE CASCADE`), `number varchar(60)`,
  `issued_on date`, `amount numeric(18,2)` nulo, `currency varchar(3)`, `note varchar(500)` nulo, `file_id uuid`, `file_name varchar(260)`,
  `milestone_ids uuid[]`, `void_reason varchar(500)` nulo, `voided_at` nulo, `voided_charge_ids uuid[]`, `version bigint`, `created_at`, `updated_at`.
  Índices: `IX_client_purchase_orders_tenant_project`; `IX_client_purchase_orders_live_number`, único (`project_id`, `number`) con filtro
  `voided_at IS NULL`; `IX_client_purchase_orders_file` (`file_id`), para el barrido.
- `projects.project_charges.purchase_order_id uuid NULL`, referencia blanda sin FK, como `advance_charge_id`: una orden no se borra.
- `projects.project_billing_settings.purchase_order_required boolean NOT NULL DEFAULT false`.

El `CASCADE` es por el purgador de un pod viejo, que no conoce la tabla y borra los proyectos.

**Convivencia.** Un pod viejo lee y escribe sin nombrar las columnas nuevas. Durante el despliegue puede marcar un hito sin tomar su orden (se asigna
con el `PUT`) o facturar sin mirar la exigencia; nadie puede activarla hasta que haya pods nuevos. Un pod viejo tampoco conoce el `owner_type` nuevo, así que
una lectura suya de Storage que materialice esa fila puede fallar: es la ventana de cada dueño nuevo, y se cierra porque el frontend sale después del
backend y nadie sube antes. El frontend viejo recibe campos de más y una acción que no conoce, que no dibuja.

### 2.12 Decisiones tomadas

Decisión tomada: el archivo sube por una ruta propia y es de dueño de sistema; alternativa: `POST /files` con un tipo visible en la consola; se deshace con: sacar el tipo de `SystemOwnedFiles` y quitar la ruta.
Decisión tomada: el archivo es obligatorio y su ausencia es `file_invalid`; alternativa: aceptar una orden sin archivo; se deshace con: quitar la comprobación y una migración aditiva que admita nulo en `file_id` y `file_name`.
Decisión tomada: `amount`, `invoiced` y `balance` son antes de IVA; alternativa: con IVA; se deshace con: sumar `Total` en `ClientPurchaseOrderDto.Of`.
Decisión tomada: `invoiced` sólo suma los cobros en la moneda de la orden; alternativa: rechazar cubrir un cobro en otra moneda; se deshace con: una regla más al cubrir.
Decisión tomada: un cobro facturado o pagado admite orden si no tiene una vigente, y no la cambia ni la quita; alternativa: no admitirla nunca, o cambiarla siempre; se deshace con: editar `CanSetPurchaseOrder`.
Decisión tomada: cubrir el cobro de un hito cubre el hito, y al revés; alternativa: que sean independientes; se deshace con: no llamar a `CoverMilestone` ni `ReleaseMilestone` al asignar.
Decisión tomada: sin prefactura aceptada y sin orden, el error es el de la prefactura; alternativa: el de la orden primero; se deshace con: invertir las dos comprobaciones.
Decisión tomada: el número no se repite entre las órdenes vigentes del proyecto; alternativa: permitirlo; se deshace con: quitar la comprobación y el índice.
Decisión tomada: una orden se puede adjuntar sin cubrir nada; alternativa: exigir al menos un hito o un cobro; se deshace con: una regla en el validador.
Decisión tomada: `SetPurchaseOrder` sólo se ofrece si hay una orden vigente en el proyecto o el cobro lleva una; alternativa: ofrecerla siempre; se deshace con: quitar esa condición en el composer.
Decisión tomada: el archivo que nadie nombra se borra lógico; alternativa: purgarlo de R2; se deshace con: `PurgesObjects` y su método en `FileResource`.

No son reversibles con un solo commit: el contrato de D-1 a D-6, la tabla y el nombre `ClientPurchaseOrder` en `owner_type`. Se deciden aquí por la
regla del 2026-12-06 de `CLAUDE.md` y se nombran para «Code Review».

### 2.13 Alternativas descartadas

- **Camino corto: comprobar la exigencia en el handler de facturar.** La factura electrónica entraría sin mirarla, y el composer ofrecería `Invoice`.
- **Camino corto: `CanInvoice(bool, bool)` con «tiene orden» ya resuelto afuera.** Pone la mitad de la regla en cada llamador.
- **Camino corto: guardar el `fileId` de un archivo de `POST /files`.** La consola lo borraría con la orden viva.
- **Una tabla de coberturas orden–hito–cobro.** «Una como máximo» pasaría a ser un índice; en el cobro lo es por construcción.
- **No guardar la orden del cobro y deducirla del hito.** No cubre el soporte ni los cobros por horas.
- **Que la vigencia sea «el cobro tiene id».** Una carrera o un pod viejo dejarían facturar con una anulada.
- **Comprobar la cobertura sin candado y confiar en la versión.** Dos órdenes nuevas no comparten ninguna fila si el hito aún no tiene cobro.
- **Un candado propio por proyecto.** Marcar un hito tendría que tomar dos, y ya existe uno que los ordena.
- **Reutilizar `Modules.Purchases`.** Es otra cosa y sería una referencia entre módulos.

## 3. Código a imitar

| Pieza | Archivo del repo que hace lo mismo |
| --- | --- |
| Raíz fuera de `Project`, con su versión | `P.Domain/ProjectCharge.cs` y `ConfigureCharge` en `P.Infrastructure/Persistence/ProjectsDbContext.cs` |
| Columnas `uuid[]` con campo privado | `_excludedEntryIds` en los dos archivos anteriores |
| Reglas `Can…` y error según el estado | `CanVoid`, `VoidNotAllowed` y `SetInvoice` en `P.Domain/ProjectCharge.cs` |
| Opción de los ajustes que conserva si falta | `PreInvoiceEnabled` en `P.Domain/ProjectBillingSettings.cs` y `P.Application/ProjectBillingSettingsUpdate.cs` |
| Transacción, candado, lectura y decisión | `CreateUnderNumberLockAsync` en `P.Application/ProjectCharges.cs` |
| Lo que un cobro arrastra al nacer | El `alongside` de la prefactura en `MarkAsync` y `ChargeDueMilestoneAsync`, mismo archivo |
| Comandos, validadores y handlers | `P.Application/ProjectChargeInvoicePayment.cs` y `ProjectPreInvoices.cs` |
| Puerto del archivo, su política y las 12 horas | `src/Modules/Payroll/Modules.Payroll.Application/ILeaveAttachmentStore.cs` y `LeaveAttachments.cs` |
| Abrir la subida | `src/Modules/Payroll/Modules.Payroll.Application/OpenLeaveAttachmentUpload.cs` |
| Adaptador sobre Storage | `src/Bootstrapper/LeaveAttachmentStore.cs`; errores por campo, `src/Bootstrapper/ProjectCommentAttachmentStorage.cs` |
| Uso declarado y barrido | `S.Application/ILeaveAttachmentReferences.cs` y `src/Bootstrapper/LeaveAttachmentReferences.cs`; barrido que borra lógico, `S.Infrastructure/UnreferencedFiles/ChatbotMediaSweep.cs` |
| Índice único traducido a un campo | La rama de `ServiceTypeNameIndex` en `P.Infrastructure/Persistence/ProjectsUnitOfWork.cs` |
| Rutas con y sin `If-Match` | `VoidChargeAsync` y `VoidMilestoneAsync` en `P.Api/ProjectsEndpoints.cs` |
| Pruebas de subida con R2 en memoria | `UploadAsync` en `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationCommentsApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: el `Up` no borra; TDD con evidencia; BFF con el motivo en el DTO; texto libre con validador; errores de base en Infrastructure y por nombre de índice; auditoría en la misma transacción; 403 y nunca 404 para otra empresa.
- `.claude/rules/projects.md`: el candado del consecutivo va antes de leer; `CanInvoice` es la única regla para facturar; las `Can…` deciden y el composer nombra; el proceso por fecha no usa `IExecutionContext`; quien cambia un cobro lo carga con sus prefacturas; el dinero no llega al tablero.
- `.claude/rules/storage-r2.md`: `AbsoluteUri`, nunca `ToString()`; un barrido salta la empresa que se está eliminando (lo hace la clase base).
- `.claude/rules/build-y-despliegue.md`: migración aditiva, generada con el factory de diseño.
- `.claude/rules/pruebas-y-entorno-local.md`: unitarias primero; integración filtrada por nombre.
- `tests/ArchitectureTests/ArchitectureTests/ProjectsLayerTests.cs`: no se modifica.

## 5. Archivos

**`P.Domain`**

- `ClientPurchaseOrder.cs` (nuevo): la raíz y `ClientPurchaseOrderData`.
- `ProjectInvoiceGate.cs` (nuevo): lo que el proyecto exige para facturar.
- `ProjectCharge.cs`: `PurchaseOrderId`, `CanSetPurchaseOrder`, `SetPurchaseOrder`, `CanInvoice` y `SetInvoice` con el gate.
- `ProjectBillingSettings.cs`: `PurchaseOrderRequired` y el campo de `ProjectBillingChange`.
- `ProjectsErrorCodes.cs`: `projects.charge.purchase_order_required` y `projects.purchase_order.file_invalid`, `.already_covered`, `.already_voided`, `.not_found`.

**`P.Application`**

- `ClientPurchaseOrders.cs` (nuevo): comandos, consultas, cuerpos, validadores y handlers.
- `ClientPurchaseOrderWriter.cs` (nuevo): crear, anular, asignar y tomar la orden del hito.
- `ClientPurchaseOrderDtos.cs` (nuevo): los DTO, con `Of` y su motivo.
- `IClientPurchaseOrderFiles.cs` (nuevo): el puerto y `ClientPurchaseOrderFilePolicy` (tipos, 10 MB y 12 horas).
- `ProjectInvoiceGateReader.cs` (nuevo): ajustes y órdenes en una lectura, para facturar y para el composer.
- `ProjectCharges.cs`: el gate al facturar y la orden en los dos `alongside`.
- `ProjectChargeComposer.cs`: `purchaseOrder`, la acción nueva y el gate, leído una vez por lista.
- `ProjectPreInvoices.cs`: sale `IsRequiredAsync`, que queda en el lector del gate.
- `ProjectBillingDtos.cs`, `ProjectBilling.cs`, `ProjectBillingSettingsUpdate.cs`: la opción y `purchaseOrder` en el cobro.
- `ProjectChargeInvoicePayment.cs`: el comentario del orden de errores.
- `ProjectsPorts.cs`: `IClientPurchaseOrderRepository`, `LockAsync` y `IProjectChargeRepository.ListByProjectForUpdateAsync`, con seguimiento y con sus prefacturas.
- `ProjectsAuditActions.cs` y `ProjectsNotFound.cs`: las acciones, el recurso y el 404.

**`P.Infrastructure` y `P.Api`**

- `Persistence/ClientPurchaseOrderRepository.cs` (nuevo).
- `Persistence/ProjectNumberCounter.cs` y `ProjectChargeNumberGenerator.cs`: `LockAsync`.
- `Persistence/ProjectChargeRepository.cs`: la lectura nueva.
- `Persistence/ProjectsDbContext.cs`: el mapeo, las columnas y la constante del índice.
- `Persistence/ProjectsUnitOfWork.cs`: el índice del número a 422.
- `Persistence/ProjectsTenantDataPurger.cs`: la tabla, y su comentario sobre R2 (los archivos se los lleva Storage).
- `ProjectsInfrastructureExtensions.cs`: el repositorio.
- `Persistence/Migrations/<fecha>_AddClientPurchaseOrders.cs` (nuevo, con Designer) y `ProjectsDbContextModelSnapshot.cs`.
- `P.Api/ProjectsEndpoints.cs`: las seis rutas.

**Storage y Bootstrapper**

- `S.Domain/FileResourceEnums.cs`: `ClientPurchaseOrder = 23` y su entrada en `SystemOwnedFiles`.
- `S.Application/FileOwnerModules.cs`: el módulo `projects`.
- `S.Application/IClientPurchaseOrderFileReferences.cs` (nuevo).
- `S.Infrastructure/UnreferencedFiles/ClientPurchaseOrderFileSweep.cs` (nuevo) y su registro en `StorageInfrastructureExtensions.cs`.
- `src/Bootstrapper/ClientPurchaseOrderFiles.cs` y `ClientPurchaseOrderFileReferences.cs` (nuevos).
- `src/Bootstrapper/Registration/ProjectsRegistration.cs` y `StorageRegistration.cs`: los registros.

**Pruebas**

- `T.UnitTests/ClientPurchaseOrderTests.cs`, `ProjectChargePurchaseOrderTests.cs`, `ClientPurchaseOrderHandlerTests.cs`, `CreateClientPurchaseOrderValidatorTests.cs`, `ClientPurchaseOrderDtoTests.cs` (nuevos).
- `T.UnitTests/ProjectBillingSettingsTests.cs`, `UpdateProjectBillingSettingsHandlerTests.cs`: casos nuevos.
- `T.UnitTests/ProjectsTestDoubles.cs`: dobles del repositorio, del archivo y de `LockAsync`, y un ayudante que arma el `ProjectInvoiceGate`.
- `T.IntegrationTests/ClientPurchaseOrdersApiTests.cs` y `ClientPurchaseOrderPersistenceTests.cs` (nuevos).
- `T.IntegrationTests/ProjectsMilestoneDueWorkerTests.cs`, `ProjectsMigrationTests.cs`, `ProjectsTenantDataPurgerTests.cs`: casos nuevos.
- `tests/Bootstrapper/Bootstrapper.UnitTests/ClientPurchaseOrderFilesTests.cs` (nuevo).
- `tests/Modules/Storage/Modules.Storage.UnitTests/ClientPurchaseOrderFileSweepTests.cs` (nuevo); `FileOwnerModulesTests.cs`, `FileOwnerModuleHandlersTests.cs` y `Modules.Storage.IntegrationTests/SystemOwnedFilesApiTests.cs`: el dueño nuevo en sus listas.
- Los archivos que llaman `CanInvoice`, `SetInvoice` o `new ProjectBillingChange(` cambian sólo la firma.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`; `MultiReplicaInventory.cs`, sólo las líneas citadas de `ProjectCharges.cs` que se corran.

**Documentos**

- `README.md`: sección «Órdenes de compra del cliente (tarjeta 664)» en Proyectos, y lo que cambia en facturar y en los ajustes.
- `.claude/rules/projects.md`: una regla nueva (la vigencia se lee en vivo por `ProjectInvoiceGate`; toda escritura de órdenes toma el candado del
  consecutivo; hito y cobro van juntos; una anulada sigue nombrando su archivo), y en la regla de la prefactura `CanInvoice(preInvoiceRequired)` pasa a
  `CanInvoice(ProjectInvoiceGate)`, también para la 676 y la 677.

## 6. Pasos

Cada paso es un commit y empieza por la prueba en rojo. Si el rojo es de compilación, basta la salida del build.

### Bloque 1 — Dominio y base

**Paso 1. La orden (CA-1, CA-6).** `ClientPurchaseOrderTests`:

- `ANewOrderIsInForceWithItsMilestones`: `"  OC-2026-311 "` queda `"OC-2026-311"`, vigente, versión 1; repetir un hito en la entrada lo deja una vez.
- `VoidingKeepsTheReasonAndWhatItCovered`: motivo `"  La reemplazó la OC-2026-311  "` recortado, `VoidedChargeIds` los dos dados, `MilestoneIds` intactos y `CoversMilestone` pasa a `false`.
- `AVoidedOrderIsNotVoidedAgain`: `projects.purchase_order.already_voided` y nada cambia.

**Paso 2. La orden en el cobro y la factura (CA-1, CA-2, CA-3, CA-4).** `ProjectChargePurchaseOrderTests`, sobre un cobro `Confirmed`:

- `WithTheRequirementOnOnlyAnOrderInForceIsInvoiced`: sin orden y con una que no está en `PurchaseOrdersInForce`, `projects.charge.purchase_order_required` y el cobro intacto; con una vigente, `Invoiced`.
- `WithTheRequirementOffNoOrderIsNeeded`: factura sin orden y con una anulada.
- `ThePreInvoiceErrorComesFirst`: con las dos exigencias y sin ninguna, `pre_invoice_not_accepted`; aceptada, `purchase_order_required`.
- `AnAlreadyInvoicedChargeIsCorrectedWithTheRequirementOn`: corregir `FV-1024` a `FV-1025` devuelve `true`.
- `TheOrderOfACharge`, `[Theory]` por estado con la tabla de §2.5: `Draft` y `Confirmed` la cambian; `Invoiced` y `Paid` sin una vigente la toman y con una dan `invoiced` y `paid`; `Voided`, `already_voided`. La misma orden devuelve `false` sin subir la versión.

**Paso 3. Los ajustes.** `ProjectBillingSettingsTests.RequiringThePurchaseOrderRaisesTheVersionOnce` (nace en `false`; activar, `true` y versión 1; repetir, `false`).

**Paso 4. Migración, repositorio y candado (CA-1).**

- `ProjectsMigrationTests.TheClientPurchaseOrdersUpOnlyAdds`: una tabla, dos `AddColumnOperation` (una nula, la otra con `false` por defecto) y sólo índices además.
- `ClientPurchaseOrderPersistenceTests.TheOrderSurvivesTheRoundTrip`: datos, hitos y `amount` nulo; una segunda, anulada, con sus cobros.
- `….TwoOrdersOfTheSameMilestoneAtOnceLeaveOne`: dos escritores en dos scopes; uno guarda y el otro recibe `projects.purchase_order.already_covered`. El siguiente cobro lleva el número que seguía: el candado no gasta.
- `….ALiveNumberIsNotRepeated`: dos vigentes `OC-1` insertadas detrás del escritor dan `validation.failed` en `Number`; anulada la primera, la segunda entra.
- `ProjectsTenantDataPurgerTests`: la siembra suma una orden y la lista de tablas, la nueva.

### Bloque 2 — El archivo

**Paso 5. Storage (CA-5).**

- `FileOwnerModulesTests.AClientPurchaseOrderFileBelongsToProjectsAndIsSystemOwned`, y el tipo nuevo en las listas del archivo. `SystemOwnedFilesApiTests` lo suma a `SystemOwners`.
- `ClientPurchaseOrderFileSweepTests.OnlyAnUnnamedFileOlderThanADayIsReleased`: sin nombrar de dos días, `Deleted`; nombrado, intacto; de 23 horas, intacto.
- `ClientPurchaseOrderFilesTests` (Bootstrapper): `TheUploadIsOwnedByTheProject` (dueño, `ownerId` y tope de 10 MB); `AFileOfAnotherProjectOrTenantIsNotFound`; `TheDownloadUrlKeepsItsEscaping` (compara `AbsoluteUri`).
- `ClientPurchaseOrderPersistenceTests.TheFileOfAVoidedOrderIsStillNamed`: `FindNamedFilesAsync` devuelve el de la vigente y el de la anulada, no el de otra empresa.

### Bloque 3 — Rutas

**Paso 6. Crear y listar (CA-1, CA-5, CA-7).**

- `CreateClientPurchaseOrderValidatorTests`: `number` nulo, en blanco, de 61 o con carácter nulo, `number`; `issuedOn` nulo; `amount` 0, −1 y 10,005; `note` de 501; `Guid.Empty` en cada lista. `amount` nulo y listas nulas pasan.
- `ClientPurchaseOrderDtoTests.TheBalanceIsWhatIsLeftBeforeVat`: orden de 47.600.000 con un cobro pagado de base 27.200.000 e IVA 532.000 y uno confirmado de 20.400.000 → `invoiced` 27.200.000 y `balance` 20.400.000. `….TheBalanceCanBeNegative`: orden de 20.000.000 → −7.200.000. `….WithoutAnAmountThereIsNoBalance`. `….AChargeInAnotherCurrencyIsNotAdded`.
- `ClientPurchaseOrderHandlerTests.TheErrorsComeInTheOrderOfTheContract`, `….WhateverIsWrongWithTheFileIsTheSameError` (`[Theory]`: nulo, no encontrado, sin subir, rechazado y de hace 13 horas) y `….CoveringAMilestoneCoversItsLiveChargeAndTheOtherWayRound`.
- `ClientPurchaseOrdersApiTests.AnOrderCoversSeveralChargesAndItsFileIsDownloaded`: proyecto `Fixed` de `SetUpApprovedWithBillingAsync`; abre la subida, sube el PDF al R2 en memoria, crea la orden con el anticipo marcado y «Entrega de Descubrimiento» sin marcar y `amount` 9.000.000; 201 con los dos hitos, un cobro, `invoiced` 0 y `balance` 9.000.000; descarga `{ url }`. Un segundo `POST` que incluye el anticipo es 422 `already_covered`.

**Paso 7. El cobro que nace (CA-8).**

- `ClientPurchaseOrdersApiTests.TheChargeOfACoveredMilestoneTakesItsOrder`: marcar «Entrega de Descubrimiento» responde 201 con `purchaseOrder.number` `OC-2026-311`; anular ese cobro y volver a marcar también.
- `ProjectsMilestoneDueWorkerTests.TheMilestoneOfTheDayTakesItsOrder`: «Cierre» cubierto; el cobro del proceso la lleva.

**Paso 8. Asignar, anular y facturar (CA-2, CA-3, CA-4, CA-6).** `ClientPurchaseOrdersApiTests`:

- `TheRequirementStopsOnlyTheInvoice`: el anticipo ya facturado antes de activar conserva acciones y se paga; con la opción activa, el soporte se marca igual, no ofrece `Invoice` y facturarlo es 422 `projects.charge.purchase_order_required`; asignada la orden, 200.
- `VoidingAnOrderFreesWhatIsNotInvoiced`: una orden con un cobro facturado y otro confirmado; al anularla, el confirmado queda con `purchaseOrder` `null` y versión nueva, y el facturado conserva la suya con `voided` `true`. La lista la trae con su motivo, los dos `chargeIds` y su descarga. Con la exigencia activa, facturar el confirmado es 422, y quitar la factura del otro tampoco lo deja facturar; cubiertos con otra orden, los dos se facturan.
- `MovingTheOrderOfAMilestoneChargeMovesTheMilestone`: el hito pasa de una orden a la otra; con `null` sale de las dos.
- `WithoutThePermissionOrFromAnotherCompanyItIs403`: en las seis rutas. `….TheVersionOfTheChargeIsRequired`: 428 y 412 en el `PUT`. Una orden de otro proyecto, 404 `projects.purchase_order.not_found`.
- `UpdateProjectBillingSettingsHandlerTests.AnAbsentPurchaseOrderFieldKeepsItsValue`, con auditoría `["purchaseOrderRequired"]`.
- `ClientPurchaseOrderHandlerTests.EveryWriteLeavesItsAudit` y `ARejectedWriteIsNotAudited`.

**Paso 9. Documentos.** `README.md` y la regla. Se comprueba con `ProjectsLayerTests`, `MultiReplicaInventoryTests`, `ValidationErrorKeyTests` y
`TenantDeletionCoverageTests`; el gate lo corre la sesión que cierra la rama.

| Criterio | Prueba principal | Pasos |
| --- | --- | --- |
| CA-1 | `AnOrderCoversSeveralChargesAndItsFileIsDownloaded`, `TwoOrdersOfTheSameMilestoneAtOnceLeaveOne` | 1, 2, 4, 6 |
| CA-2 | `WithTheRequirementOffNoOrderIsNeeded`, `TheRequirementStopsOnlyTheInvoice` | 2, 3, 8 |
| CA-3 | `WithTheRequirementOnOnlyAnOrderInForceIsInvoiced`, `VoidingAnOrderFreesWhatIsNotInvoiced` | 2, 8 |
| CA-4 | `AnAlreadyInvoicedChargeIsCorrectedWithTheRequirementOn`, `TheRequirementStopsOnlyTheInvoice` | 2, 8 |
| CA-5 | `AnOrderCoversSeveralChargesAndItsFileIsDownloaded`, `OnlyAnUnnamedFileOlderThanADayIsReleased` | 5, 6 |
| CA-6 | `VoidingKeepsTheReasonAndWhatItCovered`, `VoidingAnOrderFreesWhatIsNotInvoiced` | 1, 8 |
| CA-7 | `TheBalanceCanBeNegative` | 6 |
| CA-8 | `TheChargeOfACoveredMilestoneTakesItsOrder`, `TheMilestoneOfTheDayTakesItsOrder` | 7 |

## 7. Atajos prohibidos

- Comprobar la exigencia en el handler, el endpoint o el composer en vez de en `ProjectCharge.CanInvoice`.
- Dar por vigente una orden porque el cobro tiene su id, o pasar un `ProjectInvoiceGate` armado a mano fuera de las pruebas.
- Darle la orden al cobro en `MarkAsync` y olvidar el proceso por fecha, o hacerlo después del commit.
- Leer las órdenes o los cobros antes de tomar el candado, o tomarlo con `NextAsync` y dejar un hueco en los números.
- Soltar los cobros con `ExecuteUpdate` o SQL, sin subir su `Version`; o cargarlos sin sus prefacturas.
- Validar `milestoneIds` contra `IProjectsBillingPlanSource` en vez del plan de `ProjectBillingPlanReader`.
- Aceptar un `fileId` sin comprobar empresa **y** proyecto, o decir en el error cuál de las dos falló.
- Subir por `POST /files`, o dejar el tipo nuevo fuera de `SystemOwnedFiles` o del barrido.
- Que el barrido ignore las órdenes anuladas.
- Referenciar Storage desde `P.Application`, o Compras desde cualquier parte de esto.
- Guardar `invoiced` o `balance`, o frenar algo por un saldo negativo.
- Tratar `purchaseOrderRequired` ausente como `false`.
- Llamar `PurchaseOrder`, a secas, a una clase o tabla.
- Probar las carreras con dobles: van contra Postgres.

Ningún atajo está aprobado en la tarjeta.

## 8. Lo que queda al criterio del implementador

- Los nombres de ayudantes privados y cómo se reparten los handlers en archivos.
- Cómo se comparten «quién cubre este hito» y «quién cubre este cobro» dentro de `ClientPurchaseOrderWriter`, mientras haya un solo sitio.
- El SQL de `LockAsync`, mientras cree la fila si falta, no mueva `next_value`, exija transacción y el nombre de la tabla sea una constante.
- Los textos en inglés de los errores y en español de las validaciones, tuteando.
- El orden de las propiedades nuevas en los DTO y los ayudantes de siembra.

Risk: medio. Cambia la firma de la regla para facturar y suma una lectura al nacer un cobro de hito. Lo mitiga que la exigencia nace apagada: sin
órdenes, las respuestas sólo ganan campos y las acciones de un cobro son las de hoy.
