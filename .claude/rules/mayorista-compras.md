---
paths:
  - "src/Modules/Wholesale/**"
  - "tests/Modules/Wholesale/**"
  - "src/Modules/Purchases/**"
  - "tests/Modules/Purchases/**"
  - "src/Modules/Suppliers/**"
  - "tests/Modules/Suppliers/**"
  - "src/Modules/Notifications/Modules.Notifications.Infrastructure/InApp/PurchasesInAppConsumer.cs"
  - "src/Bootstrapper/PurchaseNoticeRecipients.cs"
  - "src/Bootstrapper/ModuleNoticeRecipients.cs"
---

# Mayorista, Compras y Proveedores

Reglas de `qep-backend` que no se deducen leyendo el código. Se cargan solas al leer o editar un
archivo que coincide con `paths` (arriba). Las reglas generales están en [`CLAUDE.md`](../../CLAUDE.md).

- **La aceptación de una invitación de mayorista no es atómica entre módulos** (plan mayorista fase 2, D-3). Es idempotente por
  el tenant reservado (`wholesale.distributor_invitations.reserved_tenant_id`), el proveedor (`LinkedTenantId` o documento) y el
  cliente (documento); la invitación se consume en el último commit, el de `wholesale`. No la cambies a «consumir primero»: un
  fallo a mitad dejaría la invitación gastada y la relación a medias, sin link para reintentar. Si otra pestaña crea el tenant
  reservado mientras ésta valida el slug, el `slug.taken` es el propio y la aceptación termina sobre él
  (`DistributorInvitationService`, Review Focus 1).
- **El aviso de «te aprobaron la orden» sale de `purchases.order.wholesale-confirmed.v1`** (tarjeta 943), publicado sólo cuando
  `ApplyWholesalerApproval` devolvió `true` y en la transacción de la orden; nunca de `quotations.order.wholesale-approved.v1`, que
  puede ignorarse o reintentarse. El destinatario pasa por `IPurchaseNoticeRecipients` (módulo, membresía activa y
  `purchases.order.read`; el adaptador compone por `ModuleNoticeRecipients`, el mismo de Proyectos, y el consumidor
  pregunta con `InAppOutboxConsumer.AskAsync`) y el nombre del proveedor se lee al servir la campana: la entrada guarda sólo `supplierId`.
- **«Sin cambios» compara el costo sin IVA y el precio con IVA** (tarjeta 954, `PurchaseOrderLine.Status`). El costo va redondeado:
  con 19 %, 100,00 y 99,99 dan 84,03, así que comparar sólo el costo esconde un centavo que el pedido del mayorista sí marca. La
  condición del precio se suma a la del costo y sólo aplica donde se conocen los dos (`ListUnitPrice` y `ConfirmedListUnitPrice`).
  `confirmed_with_changes` es lo que se dijo al confirmar: no se recalcula al leer ni se rellena en órdenes viejas.
- **El motivo del ajuste vive con lo pedido, no en la línea** (tarjeta 941). `quotations.order_requested_lines` guarda, una fila por
  variante pedida, la línea de la orden de compra, el nombre, la cantidad y el precio con IVA con que nació, y el motivo; la fila
  sobrevive aunque la línea se quite. **«Ajustada» no se guarda**: `Order.WholesaleAdjustments` compara lo pedido con las líneas de
  hoy, y todo lector del motivo (respuesta y evento) pasa por ahí, para que nunca se vea el de una línea que volvió a lo pedido. Un
  pedido creado antes del cambio (o por un pod viejo) se captura en su primera edición o al agregarle productos, sólo si su
  historial no tiene un `ItemsChanged`; si ya fue editado, se queda sin ajustes ni motivos. La limpieza de motivos
  (`DropSettledChangeReasons`) va al final del guardado y no dentro de los mutadores de líneas: entre cambiar la cantidad y el precio
  la línea puede coincidir con lo pedido sin haber vuelto. Compras empareja el motivo de una línea quitada por **id de línea de la
  orden** (`removedLines` del evento), nunca por variante ni por código.
- **`Supplier.LinkedTenantId` lo escribe sólo `ISupplierLinking`** (D-8). El formulario de proveedores no lo acepta (un
  `linkedTenantId` en el cuerpo se ignora) y un proveedor vinculado no cambia de documento: 422
  `suppliers.supplier.linked_identity_locked`.
- **Quitar el vínculo también es de `ISupplierLinking` y va en la transacción del borrado del distribuidor** (spec 2026-12-07).
  `DELETE` de un distribuidor aceptado sólo pasa sin pedidos `Wholesale` (`409 wholesale.distributor.has_orders`): se cuentan antes
  de abrir la transacción y otra vez, en sentencia aparte, bajo `CustomerReferenceLock.Exclusive` del cliente (el que cada pedido
  toma compartido). `WholesaleSupplierLinker.UnlinkSupplierAsync` enrola el `SuppliersDbContext` en la transacción de Wholesale; no
  lo saques de ella ni escribas `linked_tenant_id` a mano. **Riesgo residual:** un envío que validó la relación antes del commit del
  borrado y guarda el pedido después lo crea igual, porque Quotations no revalida la relación bajo el candado.
- **El correo que le falta a la empresa facturadora se llena en la transacción de Wholesale** (spec 2026-12-08). Invitar, y editar
  cambiando de empresa, exigen correo (`422 wholesale.distributor.company_email_required`; `403 company_email_forbidden` sin
  `companies.company.manage`). `WholesaleBillingCompanyEmail` enrola el `CompaniesDbContext` en esa transacción y escribe con
  `ICompanyEmailCompletion`; después del commit ese contexto queda inservible, por eso el detalle se compone **antes** de
  `CommitAsync`. No escribas `companies.companies.email` con SQL ni lo saques de la transacción, o una invitación que falla
  deja la empresa cambiada.
- **Borrar un proveedor se serializa contra las órdenes de compra con `SupplierReferenceLock`** (spec 2026-12-08), porque
  `purchases.purchase_orders.supplier_id` no tiene FK entre esquemas. El `DELETE` cuenta las órdenes antes de la transacción y,
  ya con el `Exclusive`, otra vez en sentencia aparte; `PurchasesUnitOfWork` (con `ReferenceLock.SaveHoldingAsync`) toma el `Shared` por cada orden nueva o que cambia
  de proveedor y después comprueba que el proveedor siga (READ COMMITTED). Una ruta nueva que escriba `supplier_id` guarda por
  ese unit of work; una tabla nueva que guarde un id de proveedor entra en `SupplierPurchaseOrders`, o el borrado la deja
  huérfana. Un proveedor vinculado no se borra ni se desvincula para borrarlo (409 `suppliers.supplier.linked`).
- **El link de la invitación de mayorista sale de `Notifications:AppBaseUrl`** (`AccountLinks.WholesaleInvitation`, ruling W1),
  no de una variable propia: no hay `WholesaleInvitationUrl` que dar de alta en el pipeline. El token viaja sólo en el payload
  del outbox; `SensitivePaths.Mask` lo tapa en `platform.request_failures` y en su línea de log, también el de la invitación de
  miembros, y `SensitivePathTelemetry` (registrado en `Program.cs` después de `AddQepLogging`) con la misma regla en el
  `url.path` de los spans de OpenTelemetry y en el scope `RequestPath` de cada log del request. Una ruta nueva con un secreto en
  un segmento se suma ahí.
- **La invitación sólo la acepta la cuenta del correo invitado** (spec 598, decisión del owner 2026-12-21; reemplaza la regla de
  2026-11-19 de «el correo no tiene que coincidir»). `accept`, `linkable-tenants`, `session` y `session-with-password` responden
  `403 wholesale.invitation.email_mismatch` si el correo de la cuenta no es el invitado (`Distributor.InvitedEmailMatches`:
  recortado y en minúsculas, carácter a carácter como Identity; una cuenta sin correo cuenta como distinta). La regla vive una
  vez, en `DistributorInvitedEmail.Ensure`; no la repitas a mano en un endpoint. En `accept` va después de 404, 409
  `already_accepted` y 410 y **antes de cualquier escritura** (por eso el endpoint usa `FindForAcceptanceAsync` antes de
  registrar los términos, que se guardan en su propia conexión); repetir una aceptación del mismo usuario sigue devolviendo el
  resultado. En `session` manda el correo de la cuenta del `sub` (el del token sólo si no hay usuario) y se compara antes de
  vincular o aprovisionar; en `session-with-password`, antes de la prueba de buzón y de Identity, así que con cuenta o sin ella
  otro correo da el mismo 403. `email-code` sigue en `202` pero sólo emite para el correo invitado. El `detail` es fijo y sin
  correos. Ya no se reemplaza el correo del distribuidor al aceptar (se retiraron `ReplaceEmail` y el evento
  `wholesale.distributor-email-changed.v1`). El link por sí solo no prueba el buzón; el del correo sí puede (abajo). **Con la aceptación a medias el correo del
  distribuidor queda cerrado** (D-7): si ya existe el tenant reservado o está la marca, `UpdateDistributorHandler` responde 409
  `acceptance_in_progress` a cualquier cambio de correo, salvo hacia la cuenta dueña del tenant reservado (la salida de una
  aceptación vieja; «dueña» es lo que exige `AcceptAsync`: `ITenantOwnership.ListOwnedActiveTenantsAsync`, con el usuario de
  `IWholesaleMemberDirectory.FindUserIdByEmailAsync`). Con la marca y sin tenant reservado (vinculaba uno existente) no hay
  salida por el correo: hay que eliminar la invitación e invitar de nuevo. Sin esto, quien empezó recibe `email_mismatch` y la
  cuenta nueva `not_tenant_owner`. El documento sigue cerrado siempre. `ChangedFields` compara el correo con `InvitedEmailMatches`, no con `OrdinalIgnoreCase`.
- **Sin contraseña hace falta el código o la prueba del link del correo** (foco 1 del spec 2026-11-19; spec 2026-11-24). En
  `session-with-password`, una cuenta que no existe o existe sin contraseña necesita un código válido de `email-code`
  (`IEmailChallenges`) **o** el `emailProof` del link del correo con el correo invitado, y siempre la versión de los términos
  antes de escribir nada; sólo quien ya tiene contraseña entra con ella, y a esa cuenta la prueba no la toca. La prueba es un
  secreto aparte del token que viaja sólo en `?ev=` del correo (campo `emailProof` de `wholesale.distributor-invited.v1`); en
  base queda su hash (`distributor_invitations.email_proof_hash`). La decide Wholesale (`DistributorEmailProofs.Proves`) y
  `WholesaleInvitationPasswordSession` sólo recibe el resultado. **Tres anulaciones:** «Copiar» (rota el token y la deja nula),
  «Reenviar» (pone una nueva) y **cambiar el correo** del distribuidor (la deja nula: sin esto, quien tiene el correo viejo
  crearía la cuenta del nuevo). No la pongas en el link de «Copiar», en el de WhatsApp, en una respuesta de la API, en un log
  ni en la auditoría. **Riesgo aceptado por el spec:** quien reenvía el correo de invitación entrega ese paso (el destinatario
  puede crear la cuenta del correo invitado mientras la invitación siga pendiente y la cuenta no tenga contraseña); lo acotan
  las 72 h, el uso único y la rotación con «Copiar» o «Reenviar». Para todo lo demás el código es la única llave, así que
  `IEmailChallenges` sostiene tres invariantes que no se aflojan (revisión final de la rama, hallazgo 1): **a lo sumo un
  desafío vivo por correo** (la emisión corre bajo
  `pg_advisory_xact_lock(EmailChallengeIssuanceLock.Namespace, hashtext(email_hash))` e invalida el anterior en la misma
  transacción), **sólo cuenta el más reciente** (`TryConsumeAsync` actualiza ese y ningún otro; el código de uno anterior es
  un código errado) y **5 desafíos por correo en 24 h móviles** (`MaxIssuesPerDay`; el sexto no se emite y no falla, igual que
  dentro de los 60 s, para no revelar si el correo tiene cuenta). Con varios desafíos vivos, cada intento probaba todos sus
  códigos a la vez. Sin esto, el link más el correo de otra persona bastarían para fijarle una contraseña a su cuenta. Y
  `ITermsAcceptances.RecordAsync` se confirma en su propia conexión con FK a `identity.users`: se llama **después** de que el
  usuario quedó guardado, nunca con un usuario de una unidad de trabajo sin guardar (`WholesaleInvitationPasswordSession`).
- **«Copiar» rota el token** (spec 2026-11-19 §1). La base guarda el hash, así que el link sólo existe en la respuesta de invitar
  y en la de `POST .../invitation-link`, que rota (vigencia nueva, el link anterior pasa a 404). `DistributorDetailDto` no imprime
  `InvitationUrl` en su `ToString` (`PrintMembers`): no lo pongas en un log.
- **El token viaja en el evento del WhatsApp con link** (`wholesale.distributor-invitation-link.v1`), sólo en el payload del
  outbox. **Pero el mensaje de WhatsApp todavía sale sin el link**: falta un ítem aparte de Mensajería (enmascarar el token en
  el mensaje guardado, una clase de plantilla con `{{link}}` y su aprobación en Meta). Hasta entonces el texto no lleva el link;
  no lo metas en el cuerpo de un mensaje guardado.
- **El cliente del mayorista nace en el paso 7 con el correo del distribuidor**, que es el de la cuenta que acepta
  (`DistributorInvitationService`). Es idempotente por documento: en un reintento, un cliente que ya existe con ese
  documento se reutiliza y **no** se actualiza (tampoco su correo).
- **`NewTenant` sí lee nombre, slug y `ownerName` del cuerpo** (`WholesaleInvitationEndpoints.AcceptAsync`; la regla anterior decía
  lo contrario y el código manda). `ownerName` sólo se usa con `NewTenant` y lo valida `EnsureRegistrableAsync` antes de la marca;
  no le pongas regla en `AcceptWholesaleInvitationValidator`, que corre antes de reconocer la repetición y la rompería. El nombre es el `displayName` del cuerpo y, si no viene, la razón social del distribuidor; el slug
  es el del cuerpo y, si no viene, el que sugiere `ITenantSlugSuggestions` (spec 2026-11-19 §3b). El país **no** sale del cuerpo:
  es el del distribuidor. Si una carrera se lo gana (`tenancy.slug.taken`), el endpoint reintenta hasta 3 veces,
  cada vez en un scope nuevo: el DbContext de Tenancy del intento fallido se queda con el tenant reservado sin guardar.
- **La empresa del distribuidor nace en el accept** (spec 2026-11-23; owner, 2026-11-24). Si `created`, siempre: también en un
  reintento D-17 con cuerpo `LinkTenant`, porque el tenant reservado ya existe y es el destino aunque el cuerpo pida otro. Vincular
  un tenant que ya existía (`created = false`) la crea **sólo si ese tenant no tiene ninguna empresa**, activa o inactiva
  (`ICompanyProvisioning.EnsureFirstCompanyAsync`, que mira bajo el mismo candado: dos aceptaciones a la vez no crean dos). Es idempotente por tipo y número de documento **exactos** (no `ILIKE`; reutiliza
  también una inactiva) bajo `CompanyProvisioningLock`, y va entre el tenant y el proveedor: un fallo deja la invitación
  pendiente y el reintento termina sobre el tenant reservado. Una invitación sin la ciudad que su país exige (`CityId` en `CO`,
  `CityName` afuera: las filas de antes de la migración) acepta **sin empresa** y sin error, y deja un `Information` con el id del
  distribuidor. Lo que Companies rechaza (`ValidationException`, `CompaniesDomainException`) sale tal cual; no se traga.
  Al invitar, la ciudad colombiana se valida contra Geography (`wholesale.distributor.city_not_found`) justamente para que esto
  no pase.
- **El cliente del mayorista nace con el celular, la ciudad, la dirección y el contacto del distribuidor** (decisión del owner,
  2026-11-24): el puerto `EnsureCustomerAsync` lleva `phone`, `cityId`/`cityName`, `address` y `contactName`. Con teléfono (Customers
  lo exige, `CustomerWriteRules`) y ciudad, el adaptador crea la **ficha completa** por `ICustomerProvisioning.CreateCompleteAsync`
  (CUC, domicilio, ciudad, origen `wholesale`, actor = quien invitó). `Customer` no tiene persona de contacto: el nombre del contacto
  va como `CompleteCustomerData.AddressLabel`, la etiqueta (`Name`) de la dirección principal de la libreta. Esa fila sólo existe con
  ciudad colombiana y calle (`ToFirstAddress`): un distribuidor de afuera o sin dirección no guarda el contacto, y está bien. **Sin
  teléfono, o si Customers rechaza la completa** (`ValidationException`, ciudad inexistente, política del tenant), el adaptador cae a
  `CreateFromRegisterAsync` (ficha incompleta: nombre, documento, teléfono, correo, país) y la aceptación no se rompe; antes de
  caer limpia el `ChangeTracker` para no dejar entidades `Added`. Un cliente que ya existía por documento se reutiliza y no se
  actualiza.
- **Los datos del distribuidor se editan sólo mientras está invitado** (decisión del owner, 2026-11-24): razón social, país,
  tipo y número de documento, contacto, correo, ciudad y dirección, por el mismo `PUT` (`Distributor.ChangeProfile`). En el
  cuerpo son opcionales y **ausente = conserva** (un formulario que no los conoce sigue funcionando; `phone` sigue al revés:
  ausente borra). Las reglas son las de invitar (`DistributorProfileValidator`, compartido: una regla nueva de un dato va ahí),
  más ciudad existente y documento libre entre los demás distribuidores. La ciudad sólo se exige a una invitación vieja sin ella
  cuando se manda la ciudad o cambia el país. Afuera de `Invited`, un valor distinto es
  `wholesale.distributor.invalid_transition`. **Cambiar el correo no reenvía la invitación ni rota el token**: lo hace
  «Reenviar»; no lo automatices. La auditoría nombra los campos cambiados, nunca los valores.
- **Con una aceptación a medias no se cambia el documento** (`UpdateDistributorHandler`): la empresa del distribuidor y el
  cliente del mayorista son idempotentes **por documento**. Si el distribuidor está `Invited`, el `PUT` cambia el tipo o el número
  (normalizados) y hay marca `acceptance_started_at` **o** el tenant reservado ya existe (`ITenantDirectory.GetStatusAsync`, como
  D-17; cubre las aceptaciones a medias anteriores a la columna), responde 409 `wholesale.distributor.acceptance_in_progress` y
  no escribe. Los demás campos se siguen editando; sin cambio de documento ni de correo no se consulta Tenancy, y un cambio
  de correo sí la consulta (y puede dar 409, ver la viñeta de la invitación sólo para el correo invitado).
- **La aceptación confirma su marca antes de la primera escritura en otro módulo** (`Distributor.StartAcceptance`,
  `DistributorInvitationService`). Reglas que no se aflojan: va **después** de todo lo que rechaza sin escribir (un accept
  rechazado no bloquea el documento) y **antes** del tenant, los módulos, la empresa, el proveedor y el cliente: una validación
  nueva va en `PlanTargetAsync` o antes, y una escritura nueva en el `WriteAsync` del plan o después de la marca. La marca **sube
  `Version`**: un `PUT` que cargó antes pierde con 412, y si el que confirmó primero fue el `PUT`, el guardado de la marca pierde,
  la aceptación suelta lo rastreado y **vuelve a empezar desde la lectura** (hasta 3 veces, después 412). No la cambies a un
  `UPDATE` suelto que no mire la versión: la aceptación seguiría con datos viejos. No consume la invitación, no cambia el estado,
  no se repite en un reintento y **no se borra**.
  **Límites conocidos:** una aceptación que falla después de la marca deja el documento y el correo bloqueados aunque no haya
  creado nada con ellos (Companies rechaza los datos, una carrera por el slug que escribió el distribuidor), y para corregirlo
  hay que borrar la invitación e invitar de nuevo (con la marca y sin tenant reservado, también es la única salida del correo);
  la marca no se quita al soltar el tenant reservado; borrar e invitar con otro documento después de una aceptación a
  medias sí puede duplicar; y no se detectan las vinculaciones de un tenant existente que quedaron a medias antes de la
  migración y no se han reintentado.
- **El aviso de WhatsApp de la invitación es un evento aparte, y desde el spec 2026-11-19 lleva el token**: invitar y
  «Reenviar» escriben `wholesale.distributor-invitation-link.v1` (token sólo en el payload del outbox). El viejo
  `wholesale.distributor-invitation-notice.v1`, sin token, ya no se escribe: el procesador sólo lo drena. El mensaje de WhatsApp
  sigue saliendo sin el link (ver arriba). Su consumidor vive en Mayorista con inbox propio (`InvitationNoticeProcessor`, consumidor `wholesale.invitation-whatsapp-notice`)
  y manda por `WholesaleInvitationNoticeSender` de Bootstrapper. El resultado se aplica sólo a la `generation` vigente y no sube
  `version` (D-3, D-4); la `generation` es token de concurrencia, así que un resultado leído antes de un `PUT` o un «Reenviar» no
  se escribe.
- **El `clientId` del aviso es el id del mensaje del outbox**: no lo cambies por uno nuevo, o un reintento manda dos avisos
  (D-5). Por lo mismo, una fila `Failed` con `RetryDisabled` es terminal en `PlainTemplateOutbound` (`not_retriable`): repetir el
  `clientId` no la reenvía.
- **«Por aprobar» de un pedido `Wholesale` es `WholesaleApprovedAt`, no un estado** (mayorista fase 3, D-1). `OrderStatus` sigue
  `Open/Archived/Cancelled`; pendiente es `Open` sin `wholesale_approved_at`. Aprobado deja de ser editable (`IsEditable`, D-3):
  la aprobación ya le llevó las líneas al distribuidor y una edición posterior nunca le llegaría. «Lo anuló el comprador» tampoco
  se guarda: se deriva de `cancelled_by` nulo (`Order.CancelledByBuyer`).
- **La orden vinculada guarda costo sin IVA y congela la lista** (D-9). `UnitCost` es el precio de lista del mayorista sin IVA
  (`PurchaseOrderMath.NetOfVat`); `list_base_price`, `list_discount_percent` y `list_unit_price` (con IVA) quedan como foto para
  pintar «base y descuento». La moneda del pedido tiene que ser la de la orden: si el mayorista cambió la suya, el envío es
  409 `wholesaler_rejected` y una aprobación en otra moneda se registra y no se aplica.
- **Los importes de la línea vinculada salen del precio con IVA, con la cuenta del pedido del mayorista** (spec 2026-12-17; reemplaza
  el «pueden diferir en centavos»). Total = `Round(cantidad × precio con IVA)`, IVA extraído = `Round(total × tasa / (100 + tasa))`,
  subtotal = total − IVA (`PurchaseOrderMath.VatIncluded`, calca `VatIncludedLine.Compute` con descuento 0). El precio es
  `list_unit_price` en lo pedido y `confirmed_list_unit_price` (el `UnitPrice` del evento de aprobación) en lo confirmado; una
  línea confirmada antes del spec, sin ese campo, usa `list_unit_price` si el costo no cambió y la cuenta del neto si cambió.
  `UnitCost` sin IVA sigue guardándose (estado de la línea, junto con el precio con IVA, y costo del producto que crea la confirmación), pero **no** se usa
  para los importes: no vuelvas a calcular la línea vinculada con `NetOfVat` × cantidad + IVA encima, que da 69.999,99 donde el
  pedido dice 70.000. La orden externa sí sigue con el costo sin IVA y el IVA encima (D-19). La vista previa usa la misma
  `PurchaseOrderMath.Line`. **El envío, el excedente de IVA y las retenciones llegan hechos con la aprobación** (spec 2026-12-17,
  rama 1): `wholesale-approved.v1` suma, como campos opcionales, `freightSubtotal`, `freightTaxAmount`, `vatSurplus`,
  `taxAmount`, `total`, `retentionAmount`, `netTotal` y `withholdings[]` (`name`, `ratePercent`, `base`, `amount`), tomados del
  `Order` ya aprobado (`AppliedWithholdings`, la misma foto de `RetentionAmount`). Compras los guarda en `PurchaseOrder`
  (`freight_subtotal`, `freight_tax_amount`, `vat_surplus`, `retention_amount` y la tabla `purchase_order_withholdings`) y **no
  recalcula** retenciones ni excedente: `Totals()` suma las líneas, el envío y resta las retenciones en `NetTotal`. Con excedente
  el IVA del encabezado y el del envío son 0 y las líneas conservan el suyo. `Total` es lo facturado y `NetTotal` lo que se paga;
  una orden aprobada antes del cambio queda con todo en 0 y sin desglose (sin backfill). El detalle, el PDF y el correo imprimen
  el envío (si es mayor que 0), la nota de excedente, el desglose por tasa y el neto sólo si la orden los trae. **La foto es
  final porque ningún mutador recalcula un pedido mayorista aprobado sin `EnsureEditable`** (`Order.cs`; verificado en R9): si un
  cambio futuro recalcula un pedido aprobado, la orden de compra queda con la foto vieja. Las pruebas de totales
  (`PurchaseOrderTotalsTests`) comparan contra `DocumentTotals`; la referencia de ese proyecto de pruebas a `Modules.Quotations.Domain`
  es sólo de pruebas. La orden **externa** los escribe a mano (spec 2026-12-18, rama 2): `freight` `{ subtotal, tax }` y
  `withholdings[]` en `POST`/`PUT`/`preview`, guardados en las mismas columnas y tabla; **el sistema sólo suma** (no calcula IVA del
  envío ni retención, y nunca hay excedente). Una vinculada con esos campos es 422 con `errors` (`PurchaseOrderLineBuilder`, antes de
  tocar el catálogo del mayorista): sus datos vienen sólo de la aprobación, no los pisa el formulario. `PUT` sin ellos los borra. El
  total pedido (`RequestedTotals`) incluye el envío escrito de una externa y no el de una vinculada, que llega con la aprobación.
- **Los eventos de vuelta del mayorista los consume Purchases con inbox propio, y la creación de productos va en su
  transacción** (`WholesaleOrderEventsProcessor`, consumidor `purchases.wholesale-order-events`). `PurchasesCatalogWriter` enrola
  el `CatalogDbContext` en la conexión y la transacción de `PurchasesDbContext` (calca `ShopifyCatalogWriter`) y abre un punto de
  guardado por producto: en Postgres una sentencia fallida aborta la transacción entera, así que sin el punto de guardado un
  alta fallida dejaría la confirmación sin guardar y el evento reintentando para siempre (ruling X2). Un evento que encuentra la
  orden todavía en borrador (`RetryLater`) no se marca: se reprograma con la curva (`ScheduleRetryAsync`) en vez de esperar a que
  venza el reclamo largo.
- **Un producto creado por Compras no tiene precio de venta (`AllowsNoPrice`) ni origen externo** (D-16, D-17). Nace sin
  `ExternalSource` para que el distribuidor lo edite como cualquier otro, sin precio, y con costo sólo si es mayor que 0. No sale
  en tienda, POS ni cotizaciones hasta que alguien le ponga precio; guardar el producto desde el formulario exige precio.
- **El vínculo del producto del proveedor (`purchases.supplier_products`) va antes que el código al confirmar** (tarjeta 611, spec
  `2026-12-22-purchases-supplier-product-link-611-design.md`). `WholesaleOrderEventApplier.LinkCatalogAsync` carga los vínculos de las
  líneas con `FindManyForUpdateAsync` (ordenados por `id` para tomar los candados igual; dos órdenes confirmadas a la vez no crean dos
  veces el mismo producto pendiente), descarta los **huérfanos** (variante propia que ya no existe: un `PUT` de producto o Shopify
  borraron la variante sin pasar por la limpieza; se leen como «sin vincular» y la próxima alta o `link` reutiliza la fila; la confirmación no toca los huérfanos) y
  crea el producto de los pendientes; las líneas sin vínculo vigente (sin vínculo, huérfano o agregadas por el mayorista) **no se
  emparejan por código: quedan por vincular** (tarjeta 613, regla de abajo). **No vuelvas a buscar por código, ni cambies
  `CreateVariantAsync` para que reutilice un producto por código**: ese cruce (dos mayoristas con `001` en una sola variante y
  un solo stock) es lo que la tarjeta evita; un código en uso es `catalog.product.code_taken` y se reintenta una vez con el siguiente
  libre de `OwnCodeSuggester`, dejado en el log. Un `POST /supplier-products` que inserta el mismo vínculo mientras se confirma hace fallar el
  guardado por el índice único (`purchases.supplier_product.already_linked` en `PurchasesUnitOfWork`, por nombre de índice): la
  transacción se deshace y el procesador reintenta con su curva; **no atrapes ese choque** en el aplicador. Mientras quede un pod viejo
  consumiendo eventos, confirma por código e ignora los vínculos: el frontend (612) sale cuando no quede ninguno. Lo amarran
  `WholesaleOrderEventApplierTests` y `SupplierProductConfirmationTests` (dos mayoristas con `001`, stocks separados).
- **El costo de un vínculo es de lista o guardado, y nunca se mezclan** (tarjeta 615, spec
  `2026-12-22-purchases-product-suppliers-615-design.md`). *Costo de lista*: el vínculo tiene `SupplierVariantId` **y** su proveedor está
  hoy vinculado (`LinkedTenantId` con valor); se lee de la lista vigente del mayorista, sin IVA (`SupplierProductCostReader`, **una llamada
  por mayorista** a `IWholesaleCatalog.FindVisiblePricesAsync`, que **no lanza**), y **nunca de la fila**: si la lista lo oculta, la
  relación no está activa o el producto ya no es visible, el costo llega `null` y la lectura sigue. *Costo guardado*: cualquier otro (un
  externo, o un mayorista que se desvinculó); es `Cost` (un `SupplierCost`: costo y moneda juntos, `null` si no hay) de la fila, y uno recién desvinculado llega `null` hasta que
  alguien lo edite o confirme una orden. **No sustituyas la lectura por `PriceAsync` atrapando su 403 y su 422** (un solo producto oculto
  dejaría sin costo a los demás de ese mayorista y el `catch` taparía errores reales), **ni guardes en la fila el costo del mayorista**
  (quedaría viejo al cambiar la lista), **ni devuelvas el guardado cuando la lista está oculta**. Escribir `unitCost` o `currency` en un
  costo de lista es 422 `purchases.supplier_product.cost_from_wholesaler` aunque el valor sea igual; con costo guardado los dos son
  obligatorios y vienen juntos (`CK_supplier_products_cost`). **La condición «costo de lista» se escribe una vez:**
  `SupplierProductCostReader.IsListCost(link, supplier)`; el lector, `UpdateSupplierProductHandler` y `SupplierCostRecorder` la usan, no la
  copies; la misma condición decide cuál vínculo de un proveedor se puede pedir (`SupplierOffersReader.Choose`, tarjeta 690: la usa, no la
  repite). **El costo es un `SupplierCost`** (Domain; `SupplierCost.From` normaliza la moneda y la ausencia es `null`; su constructor es
  privado y sus propiedades de sólo lectura, así que el compilador impide uno con la moneda sin normalizar, tarjeta 690): la entidad no admite
  medio costo, se mapea como `ComplexProperty` sobre las mismas columnas `unit_cost` y `currency` (sin migración;
  `PurchasesDbContextMappingTests` lo vigila: si se pone roja, no se genera una migración, se revisa el mapeo). Los comandos y los DTO HTTP
  se quedan planos a propósito (`errors` dice `unitCost` y `currency`, y el JSON está aprobado). En el alta de un mayorista `unitCost` o
  `currency` presentes son `cost_from_wholesaler` **antes** que cualquier error de forma, igual que en el `PUT`.
- **El proveedor preferido de una variante lo decide un solo lugar: `SupplierProductPreference`** (tarjeta 615, CA-2). A lo sumo uno por
  variante propia (`IX_supplier_products_tenant_preferred`, único parcial) y el primer vínculo lo es solo. `MarkIfFirstAsync` toma
  `LockVariantsAsync` (`pg_advisory_xact_lock(20261136, hashtext(tenant:variante))`, en orden de id) **antes** de contar los demás
  vínculos y de bloquear sus filas, y lo llaman todos los que dejan un vínculo con variante: el alta (las dos formas),
  `LinkPurchaseOrderLineHandler`, `WholesaleOrderEventApplier` (al completar un pendiente) y `SupplierCostRecorder`. **No decidas el
  preferido en otro sitio ni sin el candado**, ni atrapes el choque del índice para reintentar a ciegas: `PurchasesUnitOfWork` lo
  traduce a 412 y es la última red, no el camino. Cambiarlo (`SetPreferredSupplierProductHandler`) desmarca el anterior y guarda, marca el
  nuevo y guarda: **son dos `SaveChangesAsync` dentro de una transacción** porque el índice parcial se comprueba fila a fila y EF no sabe
  ordenar esos dos `UPDATE` (un índice diferible no existe en PostgreSQL para uno parcial). `LinkTo` y `LinkToNewProduct` apagan la
  preferencia (era de la otra variante). Quitar el preferido **no** promueve a otro. **`DeleteSupplierProductHandler` toma el candado de la
  variante antes que la fila** (tarjeta 680: lee el vínculo sin rastreo para saber la variante, abre la transacción, `LockVariantsAsync`,
  `FindForUpdateAsync` y compara la versión; al revés se abrazaría con el preferido y con `SupplierCostRecorder`). Un pendiente no tiene
  variante y no toma nada. **Orden único de candados de Compras (tarjeta 690): variante (`V`) → filas de los vínculos (`F`) → órdenes →
  `inbound-source` del WMS → proveedor (`P`, `SupplierReferenceLock` compartido, al guardar).** Lo siguen `SetPreferredSupplierProductHandler`,
  `DeleteSupplierProductHandler`, `SupplierCostRecorder`, el alta (las dos formas), `LinkPurchaseOrderLineHandler` y `ProductReviewResolver`;
  los tres últimos toman la variante **antes** de `FindManyForUpdateAsync` (con `NewProduct` no hay variante todavía y no la toman), y los tres
  tienen que cambiar juntos: con sólo uno, resolver una revisión y vincular esa línea al mismo producto se abrazarían. **Eliminar un proveedor
  toma `V` → `P` → `F`:** `DeleteSupplierHandler` llama `ISupplierDeletionCleanup.LockLinkedVariantsAsync` (las variantes de sus vínculos,
  con `SupplierProductVariantLock.TakeAsync`, la única fuente de la clave) **antes** de `LockSupplierReferencesAsync`, y `RemoveLinksAsync` vuelve
  a tomarlas antes del `DELETE` por el vínculo que entró mientras se esperaba el proveedor (esa segunda toma puede abrazarse sólo si entra un
  vínculo justo ahí y otra petición tiene esa variante: Postgres aborta una con `40P01`, no queda nada a medias). **No tomes `V` sólo dentro
  de `RemoveLinksAsync`** (con `P` exclusivo ya tomado se abraza con un alta, que tiene `V` y pide `P` compartido al guardar), **ni escribas la
  clave del candado en Bootstrapper.** Única excepción a `V` → `F`: `WholesaleOrderEventApplier` pide `V` para el vínculo pendiente cuyo producto
  acaba de crear, y ese id nació en su transacción sin confirmar: nadie más puede tener su candado, así que nunca espera con filas tomadas.
  No traduzcas `40P01` a 412 ni lo reintentes para tapar un orden nuevo que se cruce.
- **Confirmar una orden externa deja el costo en el vínculo por los dos caminos** (tarjeta 615, CA-3). `SupplierCostRecorder` corre dentro
  de la transacción de `ConfirmPurchaseOrderHandler` **y** de `TransitionPurchaseOrderHandler` cuando enviar la confirma al enviar
  (`AutoConfirmOnSend`, sólo si `SendAutoConfirmed` devolvió `true`): llamarlo desde uno solo deja sin costo a los tenants del otro.
  Toma el candado de las variantes, carga con `FOR UPDATE` los vínculos de `(supplierId, variantIds)` y registra el costo de cada línea
  con cantidad confirmada > 0 (una rechazada no cuenta; una variante que ya no existe no deja un huérfano); sin vínculo lo crea sin
  código (la línea guarda el propio, no el del proveedor) y lo marca preferido si es el primero. **No toca Catalog** (ni
  `product_variant_costs` ni el margen) y no emite una auditoría propia del vínculo (decisión de la 627: esa acción registra sólo lo que
  hace una persona; la cubre `purchases.order.confirmed`). Una orden vinculada no lo usa: su costo sale de la lista. **Manda el vínculo
  vigente del proveedor, no la foto de la orden** (tarjeta 680): un proveedor puede vincularse con un mayorista después de enviar una orden
  externa, y entonces el vínculo de lista no recibe costo (`IsListCost`), un externo suyo sí, y no se crea un externo para un mayorista
  vinculado (el `POST` lo rechaza con 422). **No hagas fallar la confirmación por eso**: el proveedor ya confirmó. Carrera que queda: si el
  proveedor se vincula entre la lectura y el commit, el costo se escribe como antes (inocuo: la lectura nunca usa la fila de un costo de
  lista; un externo creado así se quita con el `DELETE`).
- **Las lecturas `FromSql … FOR UPDATE` de `supplier_products` llevan los alias del costo** (tarjeta 680): `FromSql` lee las columnas del mapeo por
  defecto de EF, y el costo (tipo complejo) se llama ahí `Cost_UnitCost` y `Cost_Currency`, no `unit_cost` ni `currency`. Las cuatro sentencias de
  `SupplierProductRepository` hacen `SELECT *, unit_cost AS "Cost_UnitCost", currency AS "Cost_Currency"`; sin los alias fallan con «required column
  'Cost_Currency' was not present» y se caen editar, quitar, preferir, vincular y confirmar. Un `FromSql` nuevo sobre esa tabla los copia; la red es
  `EveryReadForUpdateBringsTheCost`.
- **`receivedQuantity` es del proveedor y de la variante, no del vínculo** (tarjeta 615, CA-4). Sale de las entradas reales del ledger
  (`PurchasesReceiptsReader`, ver `sql-entre-modulos.md`) si el módulo `wms` está prendido **y** la variante maneja inventario; si no, de
  lo confirmado en las órdenes `Received` (`IPurchaseOrderRepository.SummarizePurchasesAsync`). No lo calcules siempre desde las órdenes
  con el inventario activo (el WMS recibe con faltantes y sobrantes) ni sumes `inbound_document_lines.received_qty` (pierde el
  inventario básico y lo aceptado que no venía en la orden). Si dos productos del mismo mayorista apuntan a la misma variante propia, las
  dos filas repiten el número; con `wms` prendido lo recibido antes de prenderlo no cuenta (no hay entrada en el ledger); y no exige
  `wms.stock.read` (es lo comprado, no la existencia). `lastPurchasedAt` es la fecha de confirmación más reciente, no la de recepción.
- **El costo de un vínculo vive en `SupplierProductCostReader`, y la oferta de un proveedor en `SupplierOffersReader`** (tarjeta 617, spec
  `2026-12-22-purchases-compare-suppliers-617-design.md`). El primero es la regla de costo de lista o guardado de arriba, extraída de
  `ProductSuppliersReader` para que la ficha del producto y la comparación no la calculen distinto: **no la copies**. El segundo es el
  **único** que elige el vínculo de un proveedor para una variante propia (una oferta por proveedor: gana el que se puede pedir, o sea
  el de un mayorista vinculado con `SupplierVariantId`; luego el preferido; luego el de menor costo) y ordena las ofertas (preferido primero
  aunque no tenga precio; luego costo en la moneda por defecto del tenant; luego otras monedas por moneda y costo; al final sin precio):
  `offers` y `draft-lines` lo usan, así que lo que la pantalla compara es lo que se agrega. **No elijas el vínculo en el handler**, ni
  conviertas ni compares montos de monedas distintas, ni uses `PriceAsync` atrapando su 403 o 422 para agregar la línea igual.
  `isPreferred` de una oferta es del **proveedor** (cualquiera de sus vínculos a la variante lo es).
- **`draft-lines` agrega con `AddOrIncreaseLine`, nunca con `Replace`, y busca el borrador con candado** (tarjeta 617, CA-3, CA-4 y CA-6).
  `Replace` rehace todas las líneas con ids nuevos y las vuelve a preciar: un producto que el mayorista ocultó después tumbaría el agregado
  de otro, y se perderían los costos escritos a mano. `AddOrIncreaseLine` suma la cantidad a la línea del mismo producto (por
  `SupplierVariantId` en una orden vinculada, por `VariantId` en una externa; nunca por código), la deja con su costo (**no vuelve a
  preciar**, D-8) y sube `Version` una vez. `FindLatestDraftForUpdateAsync` hace **tres sentencias**: (1) `pg_advisory_xact_lock(20261137,
  hashtext(tenant:persona:proveedor))`, porque sin borrador no hay fila que bloquear y dos llamadas crearían dos; (2) `SELECT id, created_at
  … FOR UPDATE OF o` de **todos** los borradores que sirven, en orden de `id` y **sin `LIMIT`** (con `LIMIT 1`, si la fila cambia de estado
  mientras se espera, PostgreSQL la descarta y devuelve cero filas aunque haya otro borrador), eligiendo el más reciente en memoria; (3)
  `GetAsync` de ese id **aparte** (traer las líneas en la misma sentencia leería las de antes de la espera). Sirve el borrador de **quien
  llama** (nunca el de otra persona), de esa moneda y de ese modo (una externa con una línea sin variante propia, que quedó así al soltarse
  el mayorista, no sirve). Orden de candados: borrador, filas, contador de número, proveedor (`SupplierReferenceLock`, al guardar); el alta
  toma los dos últimos en el mismo orden. **`draft-lines` nunca responde 412:** quien edita el mismo borrador es quien lo recibe (la fila
  bloqueada hace que su `UPDATE` encuentre otra versión). Todo lo que responde 422 va **antes** de abrir la transacción (no se gasta un
  número); sólo «la suma no cabe en `numeric(10,2)`» y «el borrador ya tiene 200 líneas» van dentro, con el borrador bloqueado.
  **No atrapes el 412 para reintentar a ciegas** ni cambies el candado por un índice único (prohibiría tener dos borradores, que hoy se
  puede, y fallaría con los datos existentes). Límite conocido: repetir la llamada suma otra vez (no hay clave de idempotencia).
  Lo amarran `PurchaseOrderDraftPersistenceTests` (el borrador que se envió mientras se esperaba no se elige; lo confirmado mientras se
  esperaba se lee) y `CallsAtTheSameTimeLeaveOneDraftWithTheWholeQuantity`.
- **Recibir una orden vinculada exige todas sus líneas vinculadas** (tarjeta 613, spec
  `2026-12-22-purchases-receive-linked-613-design.md`). *Línea por vincular* se define en **un solo lugar**, `PurchaseOrder.UnlinkedLines
  (ownVariantIds)` (confirmada, con cantidad > 0 y sin variante propia viva); el detalle (`PurchaseOrderComposer`), recibir
  (`TransitionPurchaseOrderHandler`) y vincular (`LinkPurchaseOrderLineHandler`) la usan, con **una** lectura de las variantes propias
  (`PurchaseOrderComposer.OwnVariantsAsync`): no repitas la condición ni leas el catálogo por línea. Recibir a mano responde
  `422 lines_unlinked` después del 409 de estado y del `422 receive_by_wms`; `receive` se quita de `allowedActions` en el composer y no en
  `PurchaseOrder.AllowedActions()`, o recibir respondería 409 en vez del 422 del contrato. `PurchaseOrder.Receive` conserva una última
  red con `LinesNeedingCatalog()`.
- **El cierre del WMS no pasa por esa guarda** (tarjeta 613, CA-5). `WmsInboundClosedApplier` llama `ReceiveFromWarehouse`, no `Receive`:
  la mercancía ya se contó, y si lanzara por una línea por vincular el evento se reintentaría sin fin. El WMS ya no deja contar una línea
  sin variante (`wms.inbound.line_without_variant`) y el inventario básico aparta las de `variantId` nulo: una línea sin vincular no suma
  stock y no hace falta tocar el WMS. Límite conocido: el WMS toma la variante de una línea al **empezar** la recepción; vincular con el
  conteo ya abierto no llega a ese conteo.
- **En `POST /orders/{id}/lines/{lineId}/link` el 409 `already_linked` va antes que el 412** (tarjeta 613). La mesa «ya vinculado» es
  «otra persona la vinculó hace un momento», y esa persona subió la versión de la orden: con el 412 primero nunca se vería el producto ya
  vinculado. El 412 va después del 409 y antes de escribir. Un vínculo **pendiente o huérfano no responde 409** (si lo hiciera y su código
  ya lo usa otro producto, la línea no se podría resolver nunca). La relación activa con el mayorista no se exige (la orden está
  confirmada). Dos personas a la vez: la versión de la orden y el índice único del vínculo deciden; el handler atrapa
  `RequestConcurrencyException`, `SupplierProductLinkConflictException` y `OwnCodeTakenException` **fuera** de la transacción y relee el
  vínculo (409 con su producto si es otro del pedido, 412 si es el mismo). **La línea con producto propio vivo se resuelve antes de la
  transacción** (tarjeta 628): su 409 o su 412 no pasan por esa relectura, y meterla de nuevo en el `try` convierte la versión vieja de
  una línea con X y un vínculo en Y en un 409 con un producto ajeno.
- **Los vínculos que completa la confirmación (sólo los pendientes) no emiten `purchases.supplier_product.linked`** (tarjeta 627, decisión: esa acción
  registra sólo los que hace una persona). La confirmación ya audita `purchases.order.confirmed` y crear el producto audita
  `catalog.product.created`, las dos firmadas por el sistema, así que otra entrada no dice quién decidió; el vínculo pendiente que se
  completa ya se auditó cuando la persona lo eligió, y su rastro queda en `purchases.supplier_products` (`created_at`, `updated_at`) y
  en la línea (`created_in_catalog`). **No la agregues al aplicador:** emitirla cambia el contrato de auditoría y lo decide el owner.
- **`stock` de `link-candidates` es `null` sin `wms.stock.read`, con `wms` apagado o si el producto no maneja inventario** (tarjeta 611):
  `null` ya no distingue «sin inventario» de «sin permiso», así que la pantalla no debe leerlo como «no maneja inventario». Con
  inventario y sin saldo es `0`. El permiso se repite como literal (`VisibleStockReader.StockReadPermission`, el único lugar que decide quién ve el existente: `link-candidates` y `offers` lo usan, no repitas la regla) porque Compras no
  ve el WMS; una prueba de Bootstrapper lo amarra a `WmsPermissions.StockRead`.
- **Un vínculo no impide borrar el producto ni el proveedor: se borra con ellos** (tarjeta 611). `CatalogProductDeletionCleanup` borra
  los de las variantes del producto en la transacción de Catalog y `DeleteSupplierHandler` llama a `ISupplierDeletionCleanup`: primero
  `LockLinkedVariantsAsync`, antes del candado del proveedor (tarjeta 690), y después `RemoveLinksAsync`, ya con el candado exclusivo y
  antes de `Remove` (un proveedor sin vínculo con mayorista y sin órdenes sí se borra, y dejaría sus vínculos
  colgando). `supplier_products` no entra en `SupplierPurchaseOrders`: eso frenaría el borrado. Sí entra su `supplier_id` en las fuentes
  de `SupplierReferenceLock` de `PurchasesUnitOfWork`, y la tabla en `PurchasesTenantDataPurger` (los vínculos de otros tenants con un
  mayorista eliminado se conservan: son del distribuidor).
- **La foto del producto creado por Compras se copia después del commit, nunca dentro de él** (spec 2026-11-21). El evento de
  aprobación no lleva imagen: `WholesaleOrderEventApplier` anota un `PendingProductImage` por producto **creado** con el
  `SupplierVariantId` de la línea y el `SupplierTenantId` de la orden, y el procesador llama `CopyPendingImagesAsync` ya confirmado
  (`CreatedProductImageCopier`, que nunca lanza; el handler de vincular una línea lo usa igual, tarjeta 613). **La foto se copia sólo
  si `IWholesaleCatalog.FindVisibleImagesAsync` trae la variante** (tarjeta 628), al vincular y al confirmar: con la relación bloqueada,
  el producto oculto por la lista o la lectura fallando, el producto queda sin imagen y ni el vínculo ni la confirmación se frenan; la
  regla de «visible» vive en esa lectura y no se repite en Compras. `PurchasesProductImages` (Bootstrapper) busca la foto en el catálogo del **mayorista**, baja
  los bytes y los sube como archivo propio del distribuidor: no guardes la URL del mayorista. No lo muevas a la transacción del
  inbox: el archivo de Storage no se deshace con ella y un reintento dejaría archivos `Available` sin dueño. Una falla de la foto
  se registra y el producto queda sin imagen; no frena la confirmación ni se reintenta. **El adaptador no tiene prueba automática**
  (necesita Catalog y Storage reales): se verifica a mano aprobando una orden con un producto del mayorista que tenga foto.
- **La lista de un distribuidor es una lista de Catalog** (spec 2026-11-22). `distributors.price_list_id` guarda el id de
  `catalog.price_lists`, sin FK (otro esquema), y Mayorista la lee por `IWholesalePriceLists` (`WholesalePriceLists` en
  Bootstrapper), que precia con el mismo `IPriceListPricing` de los canales. `WholesalePermissions.PriceListManage` es el literal
  `catalog.price_list.manage` repetido porque Mayorista no ve Catalog: la definición y la política son las de Catalog, y
  `ThePriceListPermissionIsCatalogsAndGoesToAdminOnly` los amarra. Las rutas de vista previa, categorías y productos piden además
  `wholesale.distributor.read`, que es lo que las cierra con el módulo apagado. `wholesale.price_lists` queda sin uso hasta su
  migración de contrato.
- **Prender `wholesale` siembra «Lista base» si el tenant no tiene ninguna lista** (spec 2026-12-18, maestros por defecto;
  `WholesaleBasePriceListActivation`), con ajuste 0 % y sólo en ese caso. Los que ya tenían el módulo prendido la recibieron por
  `AddBasePriceListsForWholesaleTenants`.
- **El arranque repara a todo tenant con `wholesale` activo y sin marca** (spec 2026-12-22, tarjeta 596):
  `WholesaleBasePriceListStartupSeeding.SeedBasePriceListsAsync`, bajo el candado de arranque y después de `SeedTenantRolesAsync`
  (`TheBasePriceListSeedRunsUnderTheLockAfterTheQepSeed`). Cubre al tenant de la semilla (`TenancySeeder` inserta los módulos sin
  disparar `ITenantModulesActivated`), al que prendió un pod viejo después de la migración y al que el gancho de activación dejó
  fallar. La **marca** es una fila por tenant en `catalog.base_price_list_seeds` (`IBasePriceListSeedStore`, como `role_seeds`): con
  ella `SeedBaseListOnceAsync` no crea nada, así que **una lista borrada a propósito no revive en cada despliegue**. No quites la
  marca ni el filtro del reparador «para simplificar»: `ABaseListDeletedByTheTenantIsNotRevivedAtTheNextStartup` nace en verde y sólo
  se pone roja si se quitan las dos comprobaciones. **Prender el módulo sí vuelve a crear la lista** si el tenant no tiene ninguna
  (`EnsureBaseListAsync` ignora la marca: es una acción explícita del operador). Las dos entradas toman el mismo candado por tenant y
  marcan al tenant que ya tiene listas sin crear nada. El fallo de un tenant se registra como `Error` con su id y no tumba el arranque
  (el siguiente lo reintenta si el tenant no tiene marca; el caso del tenant con marca está en «Riesgo aceptado (tarjeta 622)»,
  abajo); la tabla entra en `CatalogTenantDataPurger`. **El reparador pregunta `ITenantDeletionState` por tenant, justo antes de
  provisionar** y antes de abrir la transacción (tarjeta 622): la lista de tenants se lee una vez, y una eliminación pedida después de
  esa lectura no la excluye. Con la eliminación pedida salta al tenant sin escribir nada; si la pregunta falla, `Error` con el id y
  sigue con los demás. Lo prueba `ATenantWhoseDeletionIsRequestedDuringTheRepairIsLeftUntouched`, que pide la eliminación por el
  agregado, a mitad del recorrido; pedirla antes de la lectura no sirve, porque ahí ya la excluye la fuente. Queda la carrera de
  milisegundos entre la pregunta y la escritura (R1 del spec 2026-12-09). El puerto de la fuente de tenants es
  `IStartupSeedTenantSource` (lo usan la siembra de roles y esta). La carga de exportación
  (`carga-export`) la recibe en el arranque siguiente a su siembra, no de `ExportLoadSeeder` (escribiría auditoría en el outbox), y
  `ops/export-load-cleanup.sql` borra la lista y la marca.
- **Riesgo aceptado (tarjeta 622): un tenant con marca cuya activación de `wholesale` falló no se repara solo.** Exige cuatro hechos
  seguidos: borrar todas sus listas, apagar el módulo, volver a prenderlo y que justo ahí falle la base al crear la lista. **Qué
  pasa:** el módulo queda prendido y el tenant sin listas; el arranque filtra por marca y no lo ve. No se pierden datos; sólo no hay
  lista que elegir al dar de alta un distribuidor. **Cómo se ve:** el `Error` de `WholesaleBasePriceListActivation`, con el id del
  tenant y la instrucción de crearla a mano. **Cómo se sale:** crear una lista a mano, o apagar y volver a prender `wholesale`, que
  reintenta `EnsureBaseListAsync`. **Por qué no se resuelve:** el diseño que lo cubre cambia qué significa la marca en dos módulos
  para un caso raro; escribir un «pendiente» desde el gancho es otra escritura en la base que acaba de fallar, y comparar
  `status_changed_at` con `seeded_at` revive una vez la lista que el tenant borre después de una activación fallida con listas. **No
  quites la marca ni el filtro del reparador para resolverlo** (revive en cada despliegue la lista borrada a propósito;
  `SeedingOnceDoesNotReviveADeletedList` lo fija). **Cuándo se revisa:** si ese `Error` aparece en producción para un tenant con
  marca; el punto de partida es comparar `status_changed_at` con `seeded_at`.
- **Límite conocido de la marca:** sólo sabe lo ocurrido desde que existe. Un tenant con `wholesale` activo que quede sin listas
  **antes** de recibirla obtiene «Lista base» una única vez; si la borra, no vuelve. Pasa si borró todas sus listas entre
  `AddBasePriceListsForWholesaleTenants` y esta migración, o si cayó en el hueco del pod viejo, creó una lista a mano y la borró antes
  del siguiente arranque. Si las dos migraciones llegan juntas a producción, el primer caso no se da allá.
- **Eliminar una empresa vinculada no borra lo de la otra: lo desvincula por el agregado** (spec 2026-12-09, rebanada 2). Si la
  eliminada es el distribuidor, `WholesaleBuyerRelease` deja el pedido `Wholesale` del mayorista con `BuyerTenantId` y
  `PurchaseOrderId` en `null` (`Order.ReleaseWholesaleBuyer`) y `DistributorTenantRelease` deja la relación sin tenant
  (`Distributor.ReleaseDistributorTenant`: conserva el estado y el cliente, sube `Version`, y rota el `reserved_tenant_id` de la
  invitación a un `Guid` nuevo porque la columna es `NOT NULL` y apuntaría al id eliminado). Si es el mayorista,
  `PurchaseOrderSupplierRelease` pasa las órdenes de compra de los distribuidores al modo externo
  (`PurchaseOrder.ReleaseSupplierTenant`; `LinkedOrderNumber` y las líneas no cambian) y cada proveedor vinculado se desvincula por
  `ISupplierLinking.UnlinkAsync` (la única escritura de `linked_tenant_id`). Todas auditan en la otra empresa con actor `Guid.Empty`
  (`quotation.order.wholesale_buyer_released`, `wholesale.distributor.tenant_released`,
  `purchases.order.supplier_tenant_released`, `suppliers.supplier.unlinked`), sin entrada de historial. Un pedido `Wholesale` sin
  vínculo se pinta (`wholesale: null`) y se aprueba o se anula **sin** evento mayorista: `Order.HasWholesaleBuyer` es la guarda de
  `ApproveWholesaleOrder` y `CancelOrder`, y `QuotationLifecycleEventPublisher.WholesaleLinkOf` sigue lanzando si alguien lo llama sin
  vínculo (es un error llamarlo). Las lecturas entre tenants que usan los purgadores (`ListByWholesaleBuyerAsync`,
  `ListBySupplierTenantAsync`, `ListByLinkedTenantAsync`, `ListTenantsLinkedToAsync`) no las expone ningún handler. Lo amarran
  `TenantDeletionLinkedApiTests` y las pruebas de cada purgador.
- **Qué producto se revisa y cómo se resuelve lo decide un solo lugar** (tarjeta 619, spec
  `2026-12-22-purchases-product-review-619-design.md`). *Origen pendiente* de un producto propio: alguna línea comprada de ese origen
  (`(supplierId, supplierVariantId)`: cantidad confirmada > 0, orden `Confirmed` o `Received`) llegó a él y no tiene vínculo; uno
  **huérfano** cuenta como sin vínculo y uno pendiente de crear (`IsPending`) como vínculo. *Emparejado por código*: ninguna línea de
  ese origen con ese producto, de una orden de cualquier estado, tiene `created_in_catalog`. El producto entra si existe y alguno de sus
  orígenes pendientes se emparejó por código; `sources` trae todos, el que lo creó de primero. **Esa regla vive sólo en
  `ProductReviewReader`** (la lista, `confirm` y `split` la usan; sobre `IPurchaseOrderRepository.ListUnlinkedSourcesAsync`, una consulta
  agrupada que no crece con las compras nuevas): no la repitas en un handler. Hoy nadie empareja por código (tarjeta 613), así que la
  lista son filas viejas y se siembran en pruebas con `MatchLineByCodeAsync`. **Resolver es `ProductReviewResolver`, una sola
  transacción** (`confirm` es un `split` sin movimientos): candado de las variantes (la revisada y las elegidas, **en una sola llamada**
  de `LockVariantsAsync`, que las ordena) → filas de los vínculos `FOR UPDATE` por proveedor en orden de id (tarjeta 690: variante antes
  que fila, como en el orden único de arriba) → **releer la revisión con
  los candados tomados** (aquí pierde la segunda persona, 409 `purchases.product_review.resolved`; sin la relectura las dos crearían sus
  productos) → recién entonces el 422 de `moves[i].variantId` y el 409 `code_taken` de `moves[i].newProduct.code` (antes, quien pierde la
  carrera recibiría `code_taken` por el producto que acaba de crear quien ganó) → crear productos → vincular → preferido → corregir
  órdenes → auditar y guardar. **No crees el producto en otra transacción ni antes de saber que la revisión sigue pendiente.** El
  preferido de varios vínculos que se guardan juntos lo decide `SupplierProductPreference.MarkFirstAsync` (el primero de cada variante
  sin otro vínculo): llamar `MarkIfFirstAsync` en un ciclo marca varios, porque lee de la base y no ve lo que aún no se guarda. Si otra
  persona vinculó un origen por otra ruta, choca `IX_supplier_products_tenant_supplier_variant`: el resolutor lo atrapa **fuera** de la
  transacción y responde el mismo 409 de «ya resuelto». **`moves` de `split` tiene tope: 200** (`SplitProductReviewCommand.MaxMoves`,
  tarjeta 686): con más, 422 `validation.failed` en `errors["moves"]` y **ninguna otra regla del cuerpo se evalúa** (un `When` en el
  validador; `Cascade(Stop)` sólo detiene las de su propia regla), así que una lista enorme no se recorre. Los repetidos se buscan en una
  sola pasada con un `HashSet`, no con `Take(index).Any`. **`OwnProductCreation.CreateAsync` es el único lugar que traduce el
  `catalog.product.code_taken` del alta (`DomainException`) a `OwnCodeTakenException`** con el campo que marca el formulario
  (`newProduct.code` al vincular una línea, `moves[i].newProduct.code` al separar): no copies el `catch` en un tercer sitio. No
  entran `WholesaleOrderEventApplier` (atrapa el mismo código para **reintentar** con uno libre) ni `PurchasesUnitOfWork` (traduce el
  índice, en Infrastructure).
- **Separar corrige las órdenes confirmadas sin mover stock** (tarjeta 619, CA-4 y CA-5). `IPurchaseOrderRepository
  .ListConfirmedByVariantForUpdateAsync` bloquea `FOR UPDATE OF o`, en orden de id, las órdenes `Confirmed` con una línea de mayorista
  en esa variante **(vinculadas o no: si el mayorista se eliminó, `SupplierTenantId` queda en `null` pero la orden conserva estado y
  líneas con `SupplierVariantId`, y la línea se identifica por ese campo; no pidas `IsLinked` ni `supplier_tenant_id IS NOT NULL`)** y
  las carga **en otra sentencia** (si la recepción ganó, la orden ya no es `Confirmed` y no sale: `split` no responde
  412). `PurchaseOrder.MoveLinesToVariants` cambia sólo `VariantId` de las líneas de ese origen en esa variante, las deja como no creadas
  y sube `Version` una vez; **una orden `Received` no se toca** (su stock ya entró con esa variante) y Compras **nunca escribe en `wms`**
  ni publica un evento de inventario para «repartir» el stock: se hace con un ajuste en Bodega. «La recepción empezó» es que la orden
  tiene un documento de entrada en el WMS, abierto o cerrado, aunque nadie haya contado (ahí quedó copiada la variante;
  `InboundDocument.RefreshVariants` sólo llena las nulas): `IStartedReceptions.LockAndFindAsync` toma antes el candado que toma
  `OpenInboundDocumentHandler` (`InboundSourceLock.KeyFor`, **la única fuente del texto de la clave**: no la escribas a mano en
  Bootstrapper) y después lee. Una orden con documento no se corrige (ver `sql-entre-modulos.md`). Orden de candados (tarjeta 690): variantes,
  filas de vínculos, filas de órdenes, `inbound-source` del WMS y, al guardar, el proveedor (el mismo de vincular una línea y confirmar una
  orden).
