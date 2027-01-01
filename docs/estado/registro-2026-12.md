# Registro de `qep-backend` — 2026-12

Entradas del registro de [`docs/estado.md`](../estado.md) de este mes, la más reciente arriba. Lo que vale hoy está en
`estado.md`; esto es historia y no se corrige. Las del 1 y el 2 de diciembre anteriores a ésta quedaron en `registro-2026-11.md`.

- 2026-12-31 — **WMS: en una tarea «Contar» de un producto por lote sin lote, el operario puede contar con el código de la etiqueta (`lotCode`),** sin ver existencias; antes sólo podía cerrarla en 0.
  Sin migración; rama `feature/wms-count-lot-code-997`, tarjeta https://trello.com/c/nhpsOwZX.
- 2026-12-31 — **WMS: quien cuenta sin permiso de ver existencias ya no puede deducir lo esperado en novedades ni ajustes, y quien participó en un conteo no aprueba el ajuste de su recuento.**
  Migración `AddIncidentRecountTask` (sólo añade); rama `fix/wms-blind-count-debt-988`, tarjeta https://trello.com/c/e0LFPYL3.
- 2026-12-31 — **Avisos push: el celular de una sesión cerrada o revocada deja de recibir avisos de Bodega, Mensajería y Restaurante;** los demás celulares de la persona siguen igual.
  Migración `AddPushDeviceSession` (sólo añade); rama `fix/push-revoked-session-989`, tarjeta https://trello.com/c/0cmlylS3.
- 2026-12-31 — **WMS: el conteo por RFID termina pidiendo todos los saldos que no cuadran, y la mercancía no esperada no entra dos veces si otro movimiento se cruza,** con tope de candados y sin agotar conexiones.
  Sin migración; rama `fix/wms-rfid-count-limits-991`, tarjeta https://trello.com/c/GtOf3cDl.
- 2026-12-31 — **WMS: el conteo por RFID crea una tarea «Contar» por saldo cuando la diferencia está repartida, y ubica lo que no se esperaba (`placements`, `taskNumbers`),** sin dejar entrar dos veces la misma mercancía.
  Migración `AddRfidCountTasks` (sólo crea); rama `feature/wms-rfid-count-slots-976`, tarjeta https://trello.com/c/e9i9e8GO.
- 2026-12-31 — **Restaurante: el mesero recibe un aviso en el celular cuando cocina marca listos sus platos (push `RestaurantItemsReady`),** uno por cuenta y agrupado cada 15 s.
  Migración `AddRestaurantPushDeliveries` (sólo añade); rama `feature/restaurant-items-ready-push-982`, tarjeta https://trello.com/c/V3C7IvXf.
- 2026-12-31 — **WMS: la bodega cuenta una estantería con RFID (`/rfid-counts` y `/preview`) y propone el ajuste de lo que no cuadra,** sin decir la cantidad esperada; quien contó no puede aprobarlo.
  Migración `AddRfidCounts` (sólo crea); rama `feature/wms-rfid-count-974`, tarjeta https://trello.com/c/7ePJTLfK.
- 2026-12-31 — **Restaurante: la IA arma el borrador de la comanda con lo que dicta el mesero (`/restaurant/checks/{id}/round-draft`),** sin enviar nada a cocina ni guardar el texto.
  Migración `AddRoundDraftRequests` (sólo crea); rama `feature/restaurant-round-draft-980`, tarjeta https://trello.com/c/mgg3f8S2.
- 2026-12-31 — **WMS: el tope de cuerpo y la carga de las etiquetas RFID quedan probados contra Kestrel y con un pool pequeño,** sin cambiar el código; 500 EPC se asocian en 0,1 a 0,2 s en local.
  Rama `feature/wms-rfid-load-971`, tarjeta https://trello.com/c/YoVEjJao.
- 2026-12-31 — **WMS: la bodega registra a qué producto pertenece cada etiqueta RFID (`/wms/rfid-tags` y `/lookup`),** para que la app lea por radio sin tocar el stock.
  Migración `AddRfidTags` (sólo crea); rama `feature/wms-rfid-tags-967`, tarjeta https://trello.com/c/Obn2qhsI.
- 2026-12-31 — **RRHH: un examen médico ya no acepta el PDF de otro registro, y todos los PDF admiten nombres de 260 caracteres,** con `hr.file.invalid` si el nombre no sirve.
  Migración `WidenHrDocumentFileNames` (sólo ensancha, aprobada por el owner); rama `fix/hr-pdf-debt-957`, tarjeta https://trello.com/c/ZDyjI6Sv.
- 2026-12-30 — **RRHH: cada cargo guarda a quién reporta y el organigrama se lee de una vez (`GET /hr/org-chart`),** sin nombres para quien no lee contratos.
  Migración `AddPositionReportsTo` (sólo añade); rama `feature/hr-org-chart-963`, tarjeta https://trello.com/c/VV741RY9.
- 2026-12-30 — **RRHH: el 422 «archivo no encontrado» se construye en un solo método,** así un archivo ya usado no se distingue de uno inexistente por el texto.
  Deuda de la 952, sin cambio de contrato ni migración; rama `refactor/hr-file-not-found-959`, tarjeta https://trello.com/c/qimrmkdc.
- 2026-12-30 — **RRHH: la hoja de vida se puede adjuntar al crear el empleado (`resumeFileId`),** y su error sale en su propio campo, distinto del PDF del contrato.
  Sin migración; rama `feature/employee-create-resume-952`, tarjeta https://trello.com/c/wHWmF4WG.
- 2026-12-30 — **RRHH: la ficha del empleado guarda su hoja de vida en PDF,** y la adjunta o quita quien gestiona empleados, sin permisos de contrato.
  Migración `AddEmployeeResume` (sólo añade; el rollback tiene un límite, ver `estado.md`); rama `feature/employee-resume-950`, tarjeta https://trello.com/c/cacNxfNR.
- 2026-12-30 — **Orden de compra vinculada: una línea cuyo precio cambió un centavo ya sale como cambiada,** y el aviso de orden aprobada lo dice.
  Deuda de la 943, sin migración ni datos reescritos; rama `feature/approved-notice-debt-954`, tarjeta https://trello.com/c/Teb0s6Pl.
- 2026-12-30 — **Pedidos: un elemento nulo en sus listas o un carácter NUL en la nota responde 422 en su campo y no 500,** y editar un pedido tiene topes que respetan lo ya guardado.
  500 elementos por lista y 4.000 caracteres de nota, sin migración; rama `feature/order-save-debt-947`, tarjeta https://trello.com/c/EuzraohU.
- 2026-12-30 — **Pedido mayorista aprobado: quien creó la orden de compra recibe un aviso en la campana (`WholesaleOrderApproved`),** que dice si hubo cambios.
  Evento nuevo `purchases.order.wholesale-confirmed.v1`, sin migración ni permisos; rama `feature/wholesale-approved-notice-943`, tarjeta https://trello.com/c/9kM8uNqZ.
- 2026-12-30 — **Bodega: un pedido abierto de un producto con lote o serie ya resta del disponible,** y el resumen de existencias deja de leer los saldos de todas las empresas (400.000 filas a 80 en la medición).
  Migración `ReadStockSummaryInOnePass`: sólo reemplaza la vista, sin tocar datos; rama `feature/stock-availability-debt-945`, tarjeta https://trello.com/c/pymTl3JO.
- 2026-12-30 — **Pedido mayorista por aprobar: el mayorista puede escribir el motivo de cada línea que cambió o quitó,** y el distribuidor lo lee en su orden de compra.
  Dos migraciones que sólo añaden (`AddOrderRequestedLines`, `AddPurchaseOrderLineChangeReason`); rama `feature/wholesale-adjustment-reason-941`, tarjeta https://trello.com/c/wrXiakh9.
- 2026-12-30 — **Pedido mayorista por aprobar: cada línea dice cuánto hay disponible (`availableQuantity`),** para ver antes de aprobar qué no se puede despachar.
  Sin migración ni permisos nuevos; un pedido de un producto con lote o serie no se descuenta hasta asignarse; rama `feature/wholesale-available-quantity-939`, tarjeta https://trello.com/c/REGn3YSs.
- 2026-12-30 — **Pedidos: buscar por CUC o por número con un carácter NUL ya no responde 500;** la lista sale vacía y exportar da `order.export.empty`.
  Deuda de la 934, sin migración ni códigos nuevos; rama `fix/orders-nul-filters-936`, tarjeta https://trello.com/c/vFnhxDW6.
- 2026-12-30 — **Pedidos: la lista y el Excel se filtran por nombre o razón social del cliente, sin distinguir tildes;** con el nombre, exportar no exige fechas.
  Migración aditiva `AddCustomerNameSearchIndexes` (dos índices, no borra datos); rama `feature/orders-client-name-934`, tarjeta https://trello.com/c/wXj00x0V.
- 2026-12-30 — **Restaurante 5: la cuenta de mesa se divide por platos o en partes iguales,** los tiquetes suman exacto el total y la mesa se libera con el último pago.
  Migración aditiva `AddTableCheckSplit`; anular una venta con la cuenta abierta devuelve sus platos a «por pagar»; rama `feature/restaurant-split-913`, tarjeta https://trello.com/c/zkDrpz9K.
- 2026-12-30 — **Restaurante 4: el cajero cobra la mesa como una venta del POS, con propina voluntaria aparte, y la mesa queda libre;** la propina no suma a ventas ni a impuestos.
  Migración aditiva `AddRestaurantCharge`; la venta de mostrador no cambia; rama `feature/restaurant-charge-911`, tarjeta https://trello.com/c/uWym6xsk.
- 2026-12-30 — **Restaurante 3: la cocina ve las comandas y marca lo listo, y el salón se entera sin recargar;** se eligen las categorías que no pasan por cocina.
  Migración aditiva `AddKitchenBoard`; capacidad apagada; rama `feature/restaurant-kitchen-909`, tarjeta https://trello.com/c/39b6Vm2e.
- 2026-12-30 — **Cotizaciones: un espacio de trabajo con miles de borradores ya no demora la actualización de precios de los demás,** y una falla en una fila no corta el lote.
  Deuda de la 903; migración con un índice, no borra datos; rama `chore/draft-catalog-debt-917`, tarjeta https://trello.com/c/si4oI9Uu.
- 2026-12-30 — **Restaurante 2: el mesero envía comandas con el precio fijo y un encargado cancela platos con motivo;** permiso nuevo `restaurant.item.cancel`, sólo en `admin`.
  Migración aditiva `AddKitchenRounds`; capacidad apagada; rama `feature/restaurant-rounds-907`, tarjeta https://trello.com/c/BSttIP2Z.
- 2026-12-30 — **Restaurante: la auditoría de abrir, mover y liberar una cuenta dice qué mesa,** y un salón con más piezas que el tope sólo reporta el tope.
  Deuda de la 905, sin migración; las carreras de mover y liberar quedan probadas; rama `chore/restaurant-debt-927`, tarjeta https://trello.com/c/5oKmg5NS.
- 2026-12-30 — **Proyectos: el cronograma dice cuántos criterios lleva cada historia (`criteriaDone`, `criteriaTotal`) y cuándo terminan las historias (`storiesEndOn`),** para el gráfico nuevo.
  Sin migración ni errores nuevos; rama `feature/schedule-criteria-924`, tarjeta https://trello.com/c/ew25CQmn.
- 2026-12-30 — **Proyectos: el correo de la prefactura lleva el enlace público en producción** (`Projects__PreInvoices__PublicLinks: "true"`); rige desde el próximo despliegue.
  Falta que el owner confirme `NOTIFICATIONS_APP_BASE_URL` y pruebe un envío; rama `chore/pre-invoice-links-923`, tarjeta https://trello.com/c/pbmgcoH1.
- 2026-12-30 — **Restaurante 1: salón, mesas y cuentas de mesa en `/restaurant`,** capacidad `restaurant` apagada y roles Mesero y Cocina; dos migraciones que no borran datos.
  Pruebas escritas y sin correr por decisión del owner; rama `feature/restaurant-floor-905`, tarjeta https://trello.com/c/FOLkOZ6l.
- 2026-12-29 — **Un borrador creado, guardado o cambiado de cliente mientras se edita la ficha ya no queda con los datos tributarios viejos;** guardar mientras se fusiona al cliente responde `412`.
  Deuda de la 901, sin migración; sus pruebas nuevas quedan sin correr por decisión del owner; rama `fix/draft-customer-tax-debt-902`, tarjeta https://trello.com/c/KuyzCtvm.
- 2026-12-29 — **Pruebas: si el motor de contenedores no responde, el script detiene también lo que ese proceso haya lanzado** (en el Mac quedaba vivo un hijo).
  Falta correr `TestSelection.Tests.ps1` con la última corrección, en el Mac y en PowerShell 5.1; rama `fix/engine-check-kills-children-921`, tarjeta https://trello.com/c/BezSm2v0.
- 2026-12-29 — **Pruebas: las 5 de Quotations y Messaging que fallaban con carga quedan corregidas:** máximo 4 hosts propios a la vez, y la purga ya no compite con el worker.
  Quotations baja de 34 a 24 min y Messaging de 62 a 47; sólo pruebas, rama `fix/own-host-slots-quotations-messaging`, tarjeta https://trello.com/c/41AR4yTw.
- 2026-12-29 — **Pruebas: Wms pasa a hosts y bases reutilizables; el proyecto baja de 2 h 41 min a 24 min en el Mac** (1.829 en verde, de 4 a 16 a la vez).
  Sólo pruebas, sin migración; rama `chore/wms-test-host-pool`, tarjeta https://trello.com/c/ODo1mzRY.
- 2026-12-29 — **El Excel de pedidos dice «Dirección por confirmar» en un pedido de Shopify sin dirección resuelta** (antes ponía la del cliente); ciudad y departamento de envío salen vacíos.
  Sin migración; rama `claude/pensive-bose-77743d`, sin tarjeta.
- 2026-12-29 — **El PDF del pedido imprime la ciudad de una dirección propia en Colombia** (antes salía sólo la calle, también en las copiadas de la libreta).
  Sin migración; la cotización no cambia; rama `claude/pensive-bose-77743d`, sin tarjeta.
- 2026-12-29 — **El PDF del pedido siempre muestra «Facturar a» y «Entregar en», con los datos del cliente escritos** (antes se ocultaban o decían «Los mismos datos del cliente»); un pedido de Shopify sin dirección resuelta dice «Dirección por confirmar».
  Sin migración; rama `claude/pensive-bose-77743d`, sin tarjeta.
- 2026-12-28 — **La suite y el gate restauran los paquetes antes de compilar:** en un worktree nuevo, como el del gate nocturno, fallaban con `NETSDK1004`.
  Rama `fix/night-scripts-restore`, sin tarjeta. **Falta** activar la tarea de noche.
- 2026-12-28 — **El gate pasa a ser nocturno:** cada rama se mergea con build, pruebas de la tarjeta y revisión; la suite y el gate corren a las 22:00 sobre `develop`.
  Decisión del owner; permisos del plugin 0.43.2 al día, rama `chore/perfil-2026-12-28`. **Falta** que los scripts restauren en un worktree nuevo y activar la tarea de noche.
- 2026-12-28 — **Las cotizaciones en borrador siguen el precio y el IVA vigentes del catálogo** (antes cada línea guardaba la foto del momento en que se agregó).
  Migración aditiva (tabla nueva); rama `feature/draft-quotation-live-prices-903`, tarjeta https://trello.com/c/NppoAcye.
- 2026-12-28 — **Las cotizaciones en borrador siguen el excedente de IVA y las retenciones de la ficha del cliente** (antes guardaban la foto de la creación y cobraban IVA a un cliente con excedente).
  Sin migración; rama `feature/draft-quotation-live-tax-901`, tarjeta https://trello.com/c/Md9eP6CQ.
- 2026-12-28 — **Pruebas: un solo contador de comandos en Wms (había cinco copias) y `AdvisoryLockQueue` espera también detrás del candado que tiene una conexión.**
  Sólo pruebas, sin migración; rama `chore/test-helpers-900`, tarjeta https://trello.com/c/drPNrA49.
- 2026-12-28 — **Pruebas: tres de integración (Identity y Wms) ya no fallan por la carga de la suite completa; en Identity el límite era igual al ciclo del worker.**
  Sin migración; rama `fix/timing-tests-899`, tarjeta https://trello.com/c/ut4GuWKQ.
- 2026-12-27 — **Proyectos: el envío de prefactura en curso tiene su propio 409, «Proponer fechas» respeta las dependencias y la vista previa trae los ítems sueltos.**
  Sin migración; rama `feature/projects-screen-gaps-872`, tarjeta https://trello.com/c/qsjzuS5n.
- 2026-12-27 — **Proyectos: el borrador de un cobro dice qué horas sin precio están desmarcadas (`unpriceable[].excluded`), para que guardar no borre esa exclusión.**
  Sin migración; rama `feature/project-charge-unpriceable-excluded-881`, tarjeta https://trello.com/c/h0wi1bbO.
- 2026-12-27 — **Cotización de proyecto: quien gestiona proyectos elige la empresa facturadora y su cuenta sin permiso para leer empresas (`GET …/billing-options`).**
  Sin migración; rama `feature/project-quotation-billing-options-880`, tarjeta https://trello.com/c/eOcT0img.
- 2026-12-27 — **Pruebas: `test-feature.ps1` corre con 4 hilos la integración que no declara su tope; la prueba de los scripts ya no detiene procesos ajenos.**
  Sin migración; rama `chore/test-feature-thread-cap-861`, tarjeta https://trello.com/c/yra3gSCS.
- 2026-12-27 — **Proyectos: el tablero nombra los hitos que quedarán cobrables al entregar cada fase (`deliveryMilestones`), también para quien no tiene permiso de cobros.**
  Sin migración; rama `feature/phase-delivery-milestone-859`, tarjeta https://trello.com/c/SoqXL4Bb.
- 2026-12-27 — **Clientes: la respuesta de la importación dice qué filas sólo recibieron etiquetas (`imported[].tagsOnly`), sin que la pantalla lo deduzca de un `cuc` vacío.**
  Sin migración; rama `feature/customer-import-tags-only-858`, tarjeta https://trello.com/c/4bLb4iW9.
- 2026-12-27 — **Proyectos: una fase cotizada no se entrega ni se cobra mientras quede sin hacer una historia que nació en ella, aunque esté en otra épica; una hecha puede volver a su fase entregada.**
  Sin migración; rama `fix/phase-delivery-moved-stories-832`, tarjeta https://trello.com/c/df5ufpvM.
- 2026-12-27 — **Proyectos: la integración de las tarjetas 782 a 806 ya corrió: verde, con 110 de 632 rojas por exceso de hilos repetidas aparte en verde; se quitó la excepción que la aplazaba.**
  Sin migración; las 33 de Proyectos aplican en base vacía y con datos; rama `test/projects-integration-809`, tarjeta https://trello.com/c/lAJvDrRN.
- 2026-12-27 — **Proyectos: el barrido del aviso de soporte sólo relee los cierres cuya ventana de aviso está abierta, no todos los proyectos cerrados en cada pasada.**
  Migración aditiva `AddProjectSupportNoticeWindows`; rama `fix/support-sweep-reread-848`, tarjeta https://trello.com/c/oCIVJbMz.
- 2026-12-26 — **Proyectos: el tablero y la lista dicen hasta cuándo va el soporte cotizado tras el cierre, y el responsable recibe un aviso siete días antes.**
  Migración aditiva `AddProjectSupportNotices`, integración sin correr (809); rama `feat/project-support-term-806`, tarjeta https://trello.com/c/J2FsiHp1.
- 2026-12-26 — **Clientes: un dato inválido en el Excel (razón social, correo, documento, etiquetas) sale como error de su fila y ya no tumba el archivo; quedan dos límites aceptados por el owner.**
  Sin migración; rama `fix/customer-import-row-errors-854`, tarjeta https://trello.com/c/yWbd9H40.
- 2026-12-26 — **Clientes: importar por Excel una fila sin CUC ya no duplica al cliente que tiene ese teléfono: lo actualiza y le suma las etiquetas.**
  Sin migración; rama `feat/customer-import-phone-match-846`, tarjeta https://trello.com/c/aQjCnPdB.
- 2026-12-26 — **Clientes: la lista se puede filtrar por etiquetas, y el Excel exportado trae los mismos clientes que se ven, también con Departamento, Ciudad y Ficha.**
  Sin migración; desplegar antes que el frontend de la 845; rama `feat/customer-tag-filter-844`, tarjeta https://trello.com/c/lPvbbtMs.
- 2026-12-26 — **Cotizaciones de proyecto: el detalle también dice si la vigencia ya pasó (`expired`), como la lista, aunque el barrido no haya corrido.**
  Sin migración; rama `feat/project-quotation-detail-expired-847`, tarjeta https://trello.com/c/M8cR70FV.
- 2026-12-26 — **Proyectos: un proyecto cerrado o cancelado deja de salir como «espera el anticipo»; al reabrirlo, el aviso vuelve. El anticipo sin pagar sigue en Cobros.**
  Sin migración ni cambios de contrato; rama `fix/finished-project-advance-hold-835`, tarjeta https://trello.com/c/TPFO3JjM.
- 2026-12-26 — **Integración completa corrida sobre `6659b774f` y llevada al `main` local (`67a7b8ac7`, sin push), por pedido del owner; 802 y 804 quedan fuera.**
  Se corrigieron dos pruebas desactualizadas de Projects y Tenancy (`d7d767b12`); rama `fix/projects-integration-tests-809`, tarjeta https://trello.com/c/lAJvDrRN.
- 2026-12-26 — **Proyectos: un proyecto ya se puede cerrar, cancelar y reabrir; cerrar cobra solo el hito de cierre y cancelar frena los cobros automáticos.**
  Migración aditiva `AddProjectClosing`, integración sin correr (809); rama `feat/project-close-cancel-804`, tarjeta https://trello.com/c/7Oi31XCG.
- 2026-12-26 — **Proyectos: se registra la entrega de una fase que el cliente aceptó, y su hito de pago queda cobrado solo, con aviso a quien cobra.**
  Migración aditiva `AddEpicDelivery`, integración sin correr (809); rama `feat/project-phase-delivery-802`, tarjeta https://trello.com/c/WhKbWaQE.
- 2026-12-25 — **Cotizaciones de proyecto: cada fase guarda cuántos días hábiles tarda, y el líder decide si el cliente lo ve en la página y el PDF, con el total.**
  Sin migración, integración sin correr (809); rama `feat/project-quotation-phase-duration-798`, tarjeta https://trello.com/c/wf9mlyM7.
- 2026-12-25 — **Facturación electrónica: consultar un pedido que aún no se puede facturar responde 200 con el motivo, no 422; la vista previa y la emisión siguen rechazándolo.**
  Sin migración; desplegar el frontend de la 820 antes o junto; rama `fix/invoice-availability-reason-819`, tarjeta https://trello.com/c/PJM1kWbj.
- 2026-12-25 — **Proyectos: corregir la factura de un cobro audita sólo el número o la fecha que cambió; ya no parece que la venta cambió de vendedor.**
  Sin migración ni cambios de contrato; rama `fix/charge-invoice-audit-fields-818`, tarjeta https://trello.com/c/nY7FUGnZ.
- 2026-12-25 — **Proyectos: cambiar al responsable ya no mueve las ventas facturadas; cada una se cuenta a quien lo era al facturar. La 800 ya puede ir a `main` con ésta.**
  Migración aditiva `AddProjectChargeInvoicedResponsible`; rama `feat/project-charge-advisor-817`, tarjeta https://trello.com/c/HjQzNxDI.
- 2026-12-25 — **Proyectos: el cronograma guarda las fechas acordadas como línea base y dice cuántos días hábiles de atraso lleva cada historia y el proyecto.**
  Migración aditiva `AddScheduleBaseline`, integración sin correr (809); rama `feat/project-schedule-baseline-788`, tarjeta https://trello.com/c/QIibDwGo.
- 2026-12-25 — **Proyectos: una historia puede depender de otras, y una vista previa muestra qué fechas se corren en cadena antes de guardar.**
  Migración aditiva `AddStoryDependencies`, integración sin correr (809); rama `feat/project-story-dependencies-786`, tarjeta https://trello.com/c/c8Xrtrlf.
- 2026-12-25 — **Proyectos: ya se pueden cambiar el nombre y el responsable; no va a `main` antes de congelar a quién se le cuentan las ventas facturadas (817).**
  Sin migración, integración sin correr (809); rama `feat/project-update-800`, tarjeta https://trello.com/c/u5u1lpRf.
- 2026-12-25 — **Cotizaciones de proyecto: se ve si el cliente la abrió, y el líder recibe un aviso si no responde en 5 días hábiles o si está por vencer.**
  Migración aditiva `AddApprovalLinkFollowUp`, integración sin correr (809); rama `feat/project-quotation-followup-796`, tarjeta https://trello.com/c/QSl7KTWN.
- 2026-12-25 — **Proyectos: el cronograma guarda varias fechas de una vez, todo o nada, y propone fechas en días hábiles para lo que no tiene.**
  Sin migración, integración sin correr (809); rama `feat/project-schedule-changes-784`, tarjeta https://trello.com/c/pVS9pxIU.
- 2026-12-25 — **Facturación electrónica: se retiraron las rutas, los permisos y el módulo viejos de Siigo; queda un solo camino, el de `invoicing`.**
  Dos migraciones que sólo agregan; correr las consultas del README antes de desplegar; rama `refactor/retire-siigo-legacy-511`, tarjeta https://trello.com/c/S4DrND1u.
- 2026-12-25 — **Avisos de Proyectos: el líder de una cotización sólo los recibe si puede leerla, y con el módulo apagado ya no salen los de horas, cobros ni líder.**
  Sin migración; el puerto pasa a llamarse `IProjectNoticeRecipients`; rama `fix/project-notices-recipients-815`, tarjeta https://trello.com/c/ZfUF66LO.
- 2026-12-25 — **Cotizaciones de proyecto: crear y duplicar tienen tope, 30 por persona en una hora, para que nadie llene la empresa de copias ni gaste consecutivos.**
  Suma un límite de 120 peticiones por minuto por IP; sin migración; rama `fix/project-quotation-create-rate-limit-814`, tarjeta https://trello.com/c/H32TIMfP.
- 2026-12-25 — **Cotizaciones de proyecto: se puede duplicar una existente, con su alcance y sus horas pero sin precio, y un doble clic no crea dos.**
  Sin migración, integración sin correr (809); rama `feat/project-quotation-duplicate-794`, tarjeta https://trello.com/c/FrbGkjHs.
- 2026-12-25 — **Proyectos: un proyecto o una cotización con datos ilegibles ya no tumba la lista de la empresa, y el aviso de horas sólo le llega al responsable que puede ver proyectos.**
  Sin migración; rama `fix/project-hours-debt-812`, tarjeta https://trello.com/c/nf3MT5jN.
- 2026-12-25 — **El OpenAPI ya dice el tipo de los campos que distinguen «ausente» de `null`, y un municipio de operación o un teléfono con un escape inválido da 422 en vez de 500.**
  Sin migración; suma la prueba del orden del cronograma; rama `refactor/projects-schedule-debt-811`, tarjeta https://trello.com/c/9NWHc5Qs.
- 2026-12-25 — **Cotizaciones de proyecto: un mismo enlace admite 20 pedidos de cambios; con el tope lleno responde 409 y el cliente todavía puede aprobar o rechazar.**
  Migración aditiva `AddApprovalLinkChangeRequestCount`; rama `fix/project-client-response-cap-813`, tarjeta https://trello.com/c/OoizN6Bf.
- 2026-12-25 — **Proyectos: una historia ya tiene fecha de inicio, y una lectura nueva arma el cronograma con hitos y días no laborables.**
  Migración aditiva `AddStoryStartDate`, integración sin correr (809); rama `feat/project-schedule-782`, tarjeta https://trello.com/c/oQmYNIFs.
- 2026-12-25 — **Listas paginadas: pedir una página enorme ya no da 500 ni filas de otra página; diez módulos la recortan (200 vacío) y otras 16 listas responden 422 en `page`.**
  Sin migración; rama `fix/page-overflow-808`, tarjeta https://trello.com/c/rznKGGXW.
- 2026-12-25 — **Cotizaciones de proyecto: el cliente puede pedir cambios o rechazar desde el enlace, el líder recibe un aviso y la respuesta queda en el historial.**
  Migración aditiva `AddProjectClientResponse`, integración sin correr (809); rama `feat/project-quotation-client-response-792`, tarjeta https://trello.com/c/mEPm3NxV.
- 2026-12-25 — **Proyectos: la lista y el tablero dicen cuántas horas van contra las estimadas, y la campana avisa al responsable al llegar al 75 % y al pasar del 100 %.**
  Migración aditiva `AddProjectHoursNotices`, integración sin correr (809); rama `feat/project-hours-consumption-790`, tarjeta https://trello.com/c/OdUdpyHx.
- 2026-12-25 — **Decisión del owner: las tarjetas de Proyectos 782 a 806 se cierran sin correr integración; se corre una sola vez al final, en la 809.**
  Excepción temporal en `CLAUDE.md` § Verificación y `.claude/flujo.md`, se quita al cerrar la 809; tarjeta https://trello.com/c/lAJvDrRN.
- 2026-12-25 — **Cotizaciones de proyecto: la lista dice cuánto vale cada una, cuándo se envió, hasta cuándo vale y si está atrasada o vencida; se busca por cliente y se ordena por fecha.**
  Migración aditiva `AddQuotationPromisedOn` (bloquea la tabla mientras corre); rama `feat/project-quotation-list-777`, tarjeta https://trello.com/c/3d79rhsH.
- 2026-12-25 — **Proyectos: cada historia del tablero dice su fecha objetivo, sus horas estimadas, sus criterios y si va tarde o pasada de horas, sin abrirla.**
  Campos nuevos en el tablero, sin migración; rama `feat/project-story-board-779`, tarjeta https://trello.com/c/8IzREyjz.
- 2026-12-24 — **Cotizaciones: la guarda de `/quotations/{id}` se llama `ProjectQuotationGuard.EnsureNotProject`, por lo que comprueba; antes decía «sin plan» y rechazaba también las de proyecto sin plan.**
  Sólo nombres, sin cambio de contrato ni migración; rama `refactor/rename-project-quotation-guard-766`, tarjeta https://trello.com/c/cQtNWnOZ.
- 2026-12-24 — **Cotizaciones y pedidos: se retiró el modelo de proyecto de noviembre; una cotización de proyecto sólo nace con plan, y `kind = Project` en `/quotations` es 422.**
  Sin migración (las cuatro columnas quedan en la base); el frontend 754 y 755 va antes; rama `refactor/retire-november-project-model-756`, tarjeta https://trello.com/c/4yza6aBV.
- 2026-12-24 — **Nómina: abrir quincenas ya no tiene la transacción abierta mientras arma toda la historia de la empresa (15,3 s proyectados con 120 quincenas; ahora 0,2 s), así que otra petición no espera hasta el tiempo límite.**
  Sin migración ni contrato nuevo, la petición completa no se acortó; rama `refactor/payroll-period-opener-763`, tarjeta https://trello.com/c/JCOzVxFb.
- 2026-12-24 — **Nómina: abrir una quincena de un año sin valores legales sigue en 422, pero ya no deja la quincena guardada ni abre la siguiente al repetir.**
  Sin migración ni contrato nuevo; rama `fix/payroll-open-period-atomic-761`, tarjeta https://trello.com/c/fSv8pMzw.
- 2026-12-24 — **Facturación electrónica: al cambiar de proveedor con facturas abiertas, el 409 dice de qué proyecto y cobro es cada una, para que la pantalla lleve a resolverla.**
  Sin migración, campos aditivos `projectId`, `projectChargeId` y `projectName`; rama `feature/open-invoice-project-charge-757`, tarjeta https://trello.com/c/aykIFAgC.
- 2026-12-24 — **Cotizaciones, pedidos y tienda: un importe que no cabe en la columna es 422 y no 500, igual en la vista previa y al guardar; pagar un cobro espera a la anulación de su factura.**
  Sin migración, códigos nuevos `quotation.quotation.total_too_large` y `order.order.total_too_large`; rama `fix/document-total-overflow-753`, tarjeta https://trello.com/c/45gukbXt.
- 2026-12-24 — **Notificaciones: se retiraron los dos correos «cambió el correo del distribuidor»; desde la 598 nadie publica su evento.**
  Sin migración y sin tocar el outbox (el owner confirmó «Outbox en 0»); rama `chore/retire-wholesale-email-changed-709`, tarjeta https://trello.com/c/B7uptcCU.
- 2026-12-24 — **Cotizaciones: el valor del envío escrito junto con un cambio de moneda se guarda si el cuerpo trae `shipping.freightCurrency`; un envío que no cabe en la columna es 422 y no 500.**
  Sin migración, campo opcional; falta que el frontend lo mande; rama `fix/quotation-freight-currency-741`, tarjeta https://trello.com/c/DsI78BmF.
- 2026-12-24 — **Cotizaciones: al editar y cambiar la moneda, «Lo paga al recibir» se conserva con valor 0; antes se perdía al guardar.**
  Sin migración ni contrato nuevo; rama `fix/quotation-on-delivery-currency-735`, tarjeta https://trello.com/c/ioI4Jwao.
- 2026-12-24 — **Proyectos: la rentabilidad dice qué cobros suman, el porcentaje y los minutos de más de cada fase, los totales por persona y el estado del cobro fuera del alcance.**
  Sin migración, campos aditivos; rama `feat/project-profitability-details-745`, tarjeta https://trello.com/c/rGuC5kTJ.
- 2026-12-24 — **Proyectos: con la factura electrónica de un cobro por confirmar ya no se anula su prefactura aceptada (422 `projects.charge.invoice_electronic`).**
  Sin migración; decisión del owner; rama `fix/void-pre-invoice-pending-invoice-740`, tarjeta https://trello.com/c/O6tW6n92.
- 2026-12-24 — **Proyectos: emitir, marcar y soltar la factura electrónica leen sólo ese cobro; un cambio durante el envío ya no deja la marca con datos viejos.**
  Sin migración ni cambio de contrato; rama `refactor/project-charge-reference-739`, tarjeta https://trello.com/c/4OsgrGe3.
- 2026-12-24 — **Proyectos: se emite desde QEP la factura electrónica de un cobro; dos clics dejan una sola y, si Siigo no contesta, queda por confirmar.**
  Sin migración; rama `feature/project-charge-invoice-lot-731`, tarjeta https://trello.com/c/s2ITrPtA. Deuda: https://trello.com/c/4OsgrGe3.
- 2026-12-24 — **Proyectos: la factura de un cobro con tres tasas de IVA cuadra, y los totales del plan ya no mezclan monedas.**
  Migración aditiva `AddProjectChargeTaxedBases`; rama `feature/project-charge-invoice-lot-731`, tarjeta https://trello.com/c/zFIvmA5f.
- 2026-12-24 — **Pruebas: los datos de la imagen migrada de Postgres van en un volumen; sobre overlayfs daban un «Interrupted system call» esporádico en Kiri.**
  Sólo pruebas; rama `fix/kiri-postgres-eintr-729`, tarjeta https://trello.com/c/peuClLXM.
- 2026-12-24 — **Pruebas: `WithOnlyReadNoRatePerCurrencyTravelsEither` ya no falla cuando un GUID trae `35`; Proyectos pasó tres corridas completas seguidas en Kiri.**
  Sólo pruebas; commit `e34de433b`, tarjeta https://trello.com/c/kytZYrNL.
- 2026-12-23 — **Proyectos: antes de facturar un cobro se ve todo lo que le falta y cómo quedaría la factura, sin escribir nada en Siigo ni en QEP.**
  Sin migración; rama `feature/project-billing-lot-662`, tarjeta https://trello.com/c/BLJE9Uzg. Deuda: https://trello.com/c/zFIvmA5f.
- 2026-12-23 — **Proyectos: rentabilidad de un proyecto, con lo cobrable contra el costo de sus horas, por fase y por persona.**
  Sin migración; rama `feature/project-billing-lot-662`, tarjeta https://trello.com/c/6MPo48LP.
- 2026-12-23 — **Proyectos: costo por hora de cada rol, por moneda y con historial por fecha; sólo lo ve `projects.billing.manage`.**
  Migración aditiva `AddProjectRoleCosts`; rama `feature/project-billing-lot-662`, tarjeta https://trello.com/c/Rh9DENAP.
- 2026-12-23 — **Proyectos: agregar una fase opcional suma su hito al plan de pagos; las agregadas antes de este cambio quedan sin hito.**
  Migración aditiva `AddProjectAddedMilestones`; rama `feature/project-billing-lot-662`, tarjeta https://trello.com/c/nVkbGluM.
- 2026-12-23 — **Proyectos: lo hecho fuera del alcance se cobra aparte por sus horas, siempre con la aceptación del cliente.**
  Migración aditiva `AddProjectChargeClientNote`; rama `feature/project-billing-lot-662`, tarjeta https://trello.com/c/W9xR6rSw.
- 2026-12-23 — **Proyectos: órdenes de compra del cliente, con su archivo, los cobros que cubren y la opción de exigirlas para facturar.**
  Migración aditiva `AddClientPurchaseOrders`; rama `feature/project-billing-lot-662`, tarjeta https://trello.com/c/Hz8xDONs.
- 2026-12-23 — **Proyectos: el cliente acepta la prefactura o pide cambios desde el enlace, sin cuenta; el enlace sigue apagado (`Projects:PreInvoices:PublicLinks`).**
  Sin migración; rama `feature/project-billing-lot-662`, tarjeta https://trello.com/c/RPmMSQ0H.
- 2026-12-23 — **Proyectos: el detalle de un cobro trae el corte vigente del proyecto (`cutDay`, `nextCutOn`).**
  Sin migración; rama `feature/project-billing-lot-662`, tarjeta https://trello.com/c/Cqxq9cFb.
- 2026-12-23 — **Pruebas: todo Postgres de pruebas arranca con el pool de su cadena vacío; un puerto repetido por Kiri ya no tumba el arranque.**
  Sólo pruebas; rama `fix/projects-integration-connection-727`, tarjeta https://trello.com/c/kytZYrNL. Otra intermitencia de Kiri: https://trello.com/c/peuClLXM.
- 2026-12-23 — **Proyectos: la prefactura se descarga en PDF, con los montos del cobro y el aviso de que no tiene valor fiscal.**
  Sin migración; rama `feature/project-pre-invoice-pdf-660`, tarjeta https://trello.com/c/EOVhto95.
- 2026-12-23 — **Proyectos: la prefactura se envía por correo al cliente; el enlace a la página pública queda apagado (`Projects:PreInvoices:PublicLinks`) hasta que exista.**
  Migración aditiva `AddProjectPreInvoiceSending`; rama `feature/project-pre-invoice-email-659`, tarjeta https://trello.com/c/9wRwHkJ6.
- 2026-12-23 — **Proyectos: prefactura opcional por proyecto; con la opción activa se genera sola al dejar listo un cobro y sin aceptación no se factura.**
  Migración aditiva `AddProjectPreInvoices`; rama `feature/project-pre-invoice-658`, tarjeta https://trello.com/c/SzJ3fjaV.
- 2026-12-23 — **Proyectos: el anticipo descontado de un cobro viene separado en gravado y exento (`appliedHereTaxable`, `appliedHereExempt`).**
  Sin migración; rama `feature/project-advance-split-724`, tarjeta https://trello.com/c/CxSvZiLi.
- 2026-12-23 — **Eliminar una empresa borra también sus eventos del outbox, y un proyecto con el plan ilegible ya no frena el corte ni los cobros de los demás.**
  Migración aditiva `AddTenantDeletionOutboxPurge`; rama `fix/billing-cut-debt-720`, tarjeta https://trello.com/c/iPZNRNxc.
- 2026-12-23 — **Proyectos: el anticipo pagado se descuenta de los cobros por horas hasta agotarlo, y anular un cobro devuelve el saldo.**
  Migración aditiva `AddProjectChargeAdvance`, 422 nuevo `projects.charge.advance_applied`; rama `feature/project-advance-discount-655`, tarjeta https://trello.com/c/T4jxZctS.
- 2026-12-23 — **Proyectos: al terminar el día de corte nace solo el borrador del cobro por horas y la campana avisa a quien administra los cobros (`ProjectCutReady`).**
  Migraciones aditivas `AddProjectBillingCuts` y `AddPreviousCutBeforeChange`; rama `feature/project-monthly-cut-653`, tarjeta https://trello.com/c/1WpNezDr.
- 2026-12-23 — **Pedidos eliminados: un `created` o `converted` tardío ya no crea salida ni vuelve a enlazar el negocio, y el historial de tandas conserva número y cliente.**
  Sin contrato ni migración; rama `fix/order-delete-edges-719`, tarjeta https://trello.com/c/IEisX4TZ.
- 2026-12-23 — **Arranque: perder la conexión mientras se espera el candado da siempre `NpgsqlException`. Pruebas de Bootstrapper: un Postgres por clase, con reintento y log, para que no fallen bajo carga.**
  Sin contrato ni migración; rama `fix/bootstrapper-flaky-tests-695-712`, tarjetas https://trello.com/c/B3jSmbkN y https://trello.com/c/kXvg2Vbk.
- 2026-12-23 — **Pedidos: se puede eliminar uno que no tiene consecuencias, y Pipeline y el WMS lo sueltan. Descuento por volumen: 0 unidades mínimas apaga ese criterio.**
  Migraciones `AddOrderDeletedAt` (aditiva) y `AllowZeroMinimumUnits` (relaja un CHECK); rama `feature/order-delete-606`, tarjetas https://trello.com/c/g65tza02 y https://trello.com/c/MxkJI0TW.
- 2026-12-23 — **Proyectos: el borrador de cobro por horas se desmarca, se confirma y se borra; lo confirmado queda congelado y se factura y paga como un hito.**
  Migración aditiva; rama `feature/project-charge-confirm-651`, tarjeta https://trello.com/c/YqL2nmbG.
- 2026-12-23 — **Deuda de la 623: un solo lector por lotes (`TenantBatchReader`, BuildingBlocks) y el retiro de un comprobante sin fila ya borra su copia pública.**
  Sin contrato ni migración; rama `refactor/worker-guard-debt-716`, tarjeta https://trello.com/c/d4DeyV0q.
- 2026-12-23 — **Informe de ventas: la fila de un cobro trae `projectId`, así la pantalla puede abrir los cobros del proyecto.**
  Sin permiso ni migración; rama `feature/orders-report-project-id-714`, tarjeta https://trello.com/c/A53uxRcY.
- 2026-12-23 — **Workers: una empresa en eliminación ya no recibe refrescos, publicaciones ni purgas, y con Soporte apagado no se cierran tickets ni salen o entran encuestas ni se sigue el hilo; el inventario de guardas quedó sin brechas.**
  Sin contrato ni migración; rama `feature/worker-guards-623`, tarjeta https://trello.com/c/CGTXq0f5.
- 2026-12-23 — **Proyectos: se arma el borrador de cobro por horas (configuración de cobro, crear y leer el borrador) sin que una hora quede en dos cobros; sin la tarjeta 651 no se puede confirmar ni borrar.**
  Migración aditiva `AddProjectChargeDrafts`; rama `feature/project-charge-drafts-650`, tarjeta https://trello.com/c/36HtGWpC.
- 2026-12-23 — **Proyectos: cada rol tiene una tarifa por moneda (`rates` en `GET`/`PUT …/projects/roles`); el equipo, las horas y el precio de la cotización usan la de su moneda y nunca convierten, así que una cotización en dólares deja de sugerir la cifra en pesos.**
  Migración aditiva `AddRoleRateCurrency`; rama `feature/role-rate-per-currency`, tarjeta https://trello.com/c/fHg5fNVv.
- 2026-12-22 — **Proyectos: se ven las horas de cada proyecto con su estado de cobro, se apartan las no facturables y hay una vista de horas sin cobrar de todos los proyectos por lo ejecutado; un registro cobrado ya no se edita ni se borra. De paso: auditoría de facturas de cobro con `projectChargeId` (683), textos del informe de ventas (696) y una prueba duplicada menos (706).**
  Migración aditiva `AddTimeEntryBilling` (dos columnas, índice, CHECK y FK); rama `feature/project-time-billing-647`, tarjetas https://trello.com/c/nfHTIrKF y https://trello.com/c/0JTc2gwG.
- 2026-12-22 — **Mayorista: una invitación sólo la acepta la cuenta del correo invitado (403 `wholesale.invitation.email_mismatch`; antes cualquiera con el link), y con una aceptación a medias el mayorista no puede cambiar el correo (409 `wholesale.distributor.acceptance_in_progress`), salvo al de la cuenta dueña del tenant reservado.**
  Sin ruta, permiso ni migración nuevos; rama `fix/wholesale-invitation-email-598`, tarjeta https://trello.com/c/e3QEWqgx.
- 2026-12-22 — **Proyectos: el spec y el plan base de la cotización de proyecto (entrega 1) entran a `develop` como históricos; varios specs los citaban y sólo estaban en su rama.**
  Sólo documentos; rama `feature/proyectos-cotizacion`, tarjeta https://trello.com/c/UvP1xZpE.
- 2026-12-22 — **Proyectos: `advanceHold` del tablero trae la moneda (`currency`, `null` sin `projects.billing.manage`), para que la franja del anticipo no la suponga (702); y se paga deuda: una sola lectura del anticipo (694), un solo sitio para el candado de los cobros (697) y para el bucle de miembros con permiso (699), y `WriteRaces` compartido con el 412 en todas las escrituras de Proyectos (692).**
  Sin ruta, permiso ni migración nuevos; rama `chore/projects-debt-692-702`, tarjetas https://trello.com/c/2U2dzpGf, https://trello.com/c/1X7nlktN, https://trello.com/c/FVFyKke7, https://trello.com/c/KZvHAcOb y https://trello.com/c/RrleC4cz.
- 2026-12-22 — **Proyectos: cada proyecto tiene su equipo con rol y tarifa (`GET`/`PUT …/projects/{id}/team`): la cotizada si el rol se cotizó, la de la configuración si no; sin `projects.billing.manage` no viaja ninguna tarifa. Es la base para valorar las horas.**
  Migración aditiva `AddProjectBillingSettings` (dos tablas nuevas); rama `feature/project-team-645`, tarjeta https://trello.com/c/BfKUUEmv.
- 2026-12-22 — **Proyectos en blanco: cada historia nueva guarda su tipo de servicio (el enviado o el de por defecto; sin ninguno, 422 `projects.story.service_type_required`) y el `PUT` de la historia completa el de las viejas, para poder cobrar sus horas con su IVA.**
  Sin ruta, permiso ni migración nuevos; rama `feature/blank-story-service-type-643`, tarjeta https://trello.com/c/ZL60PV3B.
- 2026-12-22 — **Campana: cuando un hito por fecha queda listo para cobrar, cada miembro activo con `projects.billing.manage` recibe un aviso `ProjectMilestoneDue` (proyecto, hito, cobro y fecha, sin montos); un evento repetido no lo duplica.**
  Sin ruta, permiso ni migración nuevos; rama `feature/milestone-due-notice-641`, tarjeta https://trello.com/c/0v6YPCLC.
- 2026-12-22 — **La suite completa pasa el motor de contenedores a todos los proyectos (688): `-e DOCKER_HOST` quedaba después de `--`, `dotnet test` lo ignoraba y con Kiri caían 23 proyectos; la prueba del timbre del bot ya no depende de cuándo se suscribe el worker.**
  Sin cambios en `src/`; rama `fix/suite-engine-and-doorbell-688`, tarjeta https://trello.com/c/qy8acJ9I.
- 2026-12-22 — **Proyectos: un proceso programado cobra solo los hitos por fecha cuyo día llegó en la zona de la empresa, con auditoría de sistema y el evento `projects.milestone.due.v1` para el aviso (641); nunca vuelve a marcar un hito con cualquier cobro, tampoco anulado.**
  Sin ruta, permiso ni migración nuevos; rama `feature/milestone-auto-640`, tarjeta https://trello.com/c/W0I7ZaLB.
- 2026-12-22 — **Compras y Proveedores: eliminar un proveedor toma el candado de las variantes antes que el del proveedor, y vincular y resolver una revisión toman variante → fila (un solo orden, sin `40P01` entre ellos); `SupplierCost` sólo se construye por `From`.**
  Sin ruta, permiso ni migración nuevos; rama `chore/supplier-debt-690`, tarjeta https://trello.com/c/Cj1vE7Bb.
- 2026-12-22 — **Cobros de proyecto: el número de factura, la nota del pago y el motivo rechazan el carácter NUL con 422 `validation.failed` (antes 500), `ProjectCharge` expone qué permite (`CanVoid`, `CanInvoice`…) y el composer sólo lo nombra, y el writer agrupa los datos comunes en `ProjectChargeReference`.**
  Sin ruta, clave ni migración nuevas; rama `chore/project-charge-debt-687`, tarjeta https://trello.com/c/YiAPTDdx.
- 2026-12-22 — **Informe de ventas: los cobros de proyecto facturados o pagados entran a `GET /reports/orders` y `/summary` como tercera fuente (`source=Project`), en la fecha de su factura y al responsable del proyecto; `bySource` pasa de 6 a 7 entradas y margen sigue respondiendo 422 a `Project`.**
  Sin ruta, permiso ni migración nuevos; rama `feature/project-sales-report-666`, merge `48cd6e9ef`, tarjeta https://trello.com/c/KqAoXU8M.
- 2026-12-22 — **Compras, revisión de productos: `split` rechaza más de 200 `moves` con 422 `validation.failed` sin recorrer la lista, la consulta de orígenes sin vincular evalúa la línea comprada una sola vez (CTE) y un solo `OwnProductCreation` traduce `OwnCodeTaken`.**
  Sin ruta, permiso ni migración nuevos; rama `chore/review-debt-686`, tarjeta https://trello.com/c/6jpVY1QZ.
- 2026-12-22 — **Cobros de proyecto: pruebas de dos anulaciones simultáneas (200 y 412) y de otro tenant con datos reales (403 en las cuatro rutas, 404 en la propia), y `ProjectChargeTarget` pasa a `internal`.** Sólo pruebas y visibilidad, sin contrato ni migración; rama `chore/charges-test-debt-685`, tarjeta https://trello.com/c/oMzculFP.
- 2026-12-22 — **Proyectos bloquea «En progreso» mientras no se pague el anticipo (638): 422 `projects.project.advance_unpaid` al mover, `advanceHold` en el tablero, `waitingAdvance` en la lista y `POST …/advance-requirement/waive` para quitar la exigencia con motivo.**
  El estado se calcula al leer; migración aditiva `AddProjectAdvanceWaivers`; rama `feature/project-advance-block-638`, tarjeta https://trello.com/c/3CKOJYZ7.
- 2026-12-22 — **Projects traduce el interbloqueo (`40P01`) y el fallo de serialización (`40001`) al guardar: 412 `concurrency.conflict`, o 409 `quotation_has_project` con el `projectId` si ya hay ganador, en vez de 500.** Causa del 500 intermitente original sin confirmar; sin migración; rama `fix/two-creations-409-682`, tarjeta https://trello.com/c/47bOcMKv.
- 2026-12-22 — **Soporte deja de repetir el código del token de las encuestas (684): `SupportSurveySender` y `SupportPublicSurveys` llaman a `PublicLinkTokens`, y el par literal token/hash de las pruebas vive en `tests/Shared/IssuedPublicLinkToken.cs`.**
  Sin cambio de contrato, migración ni ruta; los enlaces ya enviados siguen abriendo (prueba con token y hash literales); rama `chore/survey-tokens-684`, tarjeta https://trello.com/c/8L5h54OG.
- 2026-12-22 — **Proyectos cierra la deuda del plan de cobro (631): hito y soporte comparten `ProjectBillingAmountsDto` y el disparador cruza el puerto como el enum `ProjectMilestoneTrigger`, traducido por nombre en `ProjectsBillingPlanSource.TriggerOf`.**
  Sin cambio de JSON, migración ni ruta; dos pruebas HTTP nuevas; rama `chore/project-billing-plan-debt-681`, tarjeta https://trello.com/c/7CA6aWNo.
- 2026-12-22 — **Compras cierra la deuda de la 615: el costo externo mira el vínculo vigente del proveedor, el alta de mayorista responde `cost_from_wholesaler` antes de la forma del cuerpo, el `DELETE` de un vínculo toma el candado de la variante y `SupplierCost` agrupa costo y moneda.**
  Sin migración ni ruta nueva; rama `chore/supplier-debt-680`, tarjeta https://trello.com/c/LoMsluYd.
- 2026-12-22 — **Una factura electrónica ya puede tener como origen un cobro de proyecto en vez de un pedido (la base exige exactamente uno); se despliega antes que la rebanada que emite, porque un servidor viejo no la sabe leer.**
  Migración aditiva, sin rutas; rama `feature/invoicing-project-charge-source-675`, tarjeta https://trello.com/c/W6oTry22, deuda `mHYhGySV`.
- 2026-12-22 — **Compras lista los productos emparejados sólo por código y deja confirmarlos o separarlos (`GET /product-reviews`, `POST …/confirm`, `POST …/split`) sin mover stock, corrigiendo las órdenes confirmadas sin recepción iniciada.**
  Sin migración; rama `feature/purchases-review-matched-products-619`, tarjeta https://trello.com/c/0b5jLtLJ.
- 2026-12-22 — **Proyectos registra la factura hecha por fuera y el pago de un cobro: `PUT` y `DELETE …/charges/{id}/invoice` y `…/payment` con `If-Match`; el pago sólo con el cobro facturado, y `totals` y la auditoría los reflejan.**
  Migración `AddProjectChargeInvoiceAndPayment` (sólo agrega 7 columnas); merge `392a9824d`, rama `feature/projects-invoice-payment-635`, tarjeta https://trello.com/c/sLAKhgi9.
- 2026-12-22 — **Proyectos marca un hito o el soporte como cobro y anula hitos pendientes o cobros con motivo: `POST …/milestones/{id}/charge`, `…/support/charge`, `…/milestones/{id}/void` y `…/charges/{id}/void`, con tablas propias de cobros y un consecutivo por empresa; dos clics dejan un solo cobro.**
  Migración `AddProjectCharges` (sólo agrega); rama `feature/projects-charge-milestone-633`, tarjeta https://trello.com/c/5pW028SW.
- 2026-12-22 — **El código del token del enlace público pasa de Cotizaciones a `BuildingBlocks.Application.PublicLinkTokens`, con el mismo formato y hash: los enlaces ya enviados siguen abriendo y la prefactura podrá usarlo sin referenciar Cotizaciones.**
  Sin migración ni contrato nuevo; merge `f5965acc4`, rama `refactor/shared-public-link-code-657`, tarjeta https://trello.com/c/K7XDc8VE.
- 2026-12-22 — **Compras compara proveedores de un producto y lo lleva al borrador de otro: `GET /purchases/variants/{variantId}/offers`, `otherSupplierCount` en el catálogo del proveedor y `POST /purchases/orders/draft-lines` con candado por persona y proveedor.**
  Sin migración ni permiso nuevo; rama `feature/purchases-compare-suppliers-617`, tarjeta https://trello.com/c/Agz1aGtA.
- 2026-12-22 — **El precio de una cotización de proyecto guarda el día de corte del cobro por horas (`cutDay`) y si el trabajo espera el anticipo (`advanceRequired`) en `PUT …/pricing`, su vista previa y el detalle.**
  Sin migración (jsonb `project_plan_pricing`); rama `feature/project-quotation-cut-advance-637`, tarjeta https://trello.com/c/cYJqbQol.
- 2026-12-22 — **Proyectos muestra el plan de cobro: `GET /projects/{id}/billing` con el permiso nuevo `projects.billing.manage` (de fábrica sólo `admin`), con los hitos y el soporte congelados al aprobar la cotización; sin tabla ni migración.**
  Rama `feature/projects-billing-plan-631`, tarjeta https://trello.com/c/zWdaZkuD (rebanada 1 de 21).
- 2026-12-22 — **Compras guarda por producto a quién se le compra: `GET /purchases/products/{productId}/suppliers` y `PUT`/`DELETE`/`preferred` sobre `/supplier-products/{id}`, proveedores externos con costo, un solo preferido por variante, costo confirmado al confirmar una orden externa y total recibido del ledger del WMS.**
  Migración `AddProductSuppliers` (el `Up` no borra); rama `feature/purchases-product-suppliers-615`, tarjeta https://trello.com/c/GcHx3wUp.
- 2026-12-22 — **Cierra la deuda de la 613: `link` con versión vieja responde siempre 412 (salvo que otro gane el vínculo), la foto del mayorista no se copia si el comprador ya no la ve, y se unifican las reglas del destino y las lecturas de códigos.**
  Sin contrato HTTP nuevo ni migración; rama `chore/purchases-link-debt-628`, tarjeta https://trello.com/c/mcBxfcBQ.
- 2026-12-22 — **Compras sólo recibe una orden con todas sus líneas vinculadas: la confirmación del mayorista deja de emparejar por código, el detalle dice cuáles faltan y `POST /orders/{orderId}/lines/{lineId}/link` vincula una línea y resuelve sus hermanas; recibir con líneas por vincular responde 422 `lines_unlinked`.**
  Sin migración; rama `feature/purchases-receive-linked-613`, tarjeta https://trello.com/c/uOE6cKxa (deuda en https://trello.com/c/mcBxfcBQ).
- 2026-12-22 — **Limpieza sin cambio de comportamiento del vínculo de productos del proveedor: `AddOrRelink` en el handler, `PurchasesCatalogDraft` como un solo valor y ayudantes de pruebas compartidos; los vínculos automáticos al confirmar siguen sin auditarse, ahora escrito en la regla.**
  Rama `refactor/supplier-product-link-cleanup-627`, tarjeta https://trello.com/c/rkQ7mUlk (deuda de https://trello.com/c/hjOWWB4h).
- 2026-12-22 — **Compras guarda a qué producto propio corresponde cada producto del proveedor (`purchases.supplier_products`); la confirmación del mayorista usa ese vínculo antes que el código, para que dos productos con el mismo código no compartan stock.**
  Migración sólo aditiva con siembra de vínculos seguros; rutas `link-candidates` y `POST /supplier-products`; rama `feature/purchases-supplier-product-link-611`, tarjeta https://trello.com/c/hjOWWB4h.
- 2026-12-22 — **El consumidor de Pipeline de `quotations.quotation.deleted.v1` queda documentado como red de seguridad: hoy ningún camino real lo recorre (`CanBeDeleted` excluye lo que genera foto).**
  Sólo comentario y regla `quotations-pos-catalog.md`, sin cambio de código; rama `chore/quotation-deleted-consumer-626`, tarjeta https://trello.com/c/DY3aEnOj.
- 2026-12-22 — **Se puede eliminar una cotización en borrador (borrado lógico `deleted_at`); Pipeline recibe `quotations.quotation.deleted.v1` y quita su vínculo y su foto.**
  Migración sólo aditiva; referencia nueva Quotations → Audit; rama `feature/quotation-delete-604`, tarjeta https://trello.com/c/vq9JopIA.
- 2026-12-22 — **`ValkeyStartupHostReadyTests.APortWithNobodyListeningIsNotReady` vuelve a pasar en Windows: el último error de la sonda ahí es `TimeoutException`, no `SocketException`.**
  Sólo prueba, sin código de producción; rama `chore/valkey-startup-test-625`, tarjeta https://trello.com/c/bVhqDwkT.
- 2026-12-22 — **Los 45 workers periódicos corren en un ciclo común (`PeriodicLoop`) y 5 recorren los tenants con `TenantSweep`, que siempre pregunta eliminación pedida y módulo apagado; una prueba de arquitectura rompe si alguien escribe su propio ciclo.**
  Sin migración ni contrato; desviaciones de comportamiento en el spec §2.4; rama `chore/periodic-workers-common-594`, tarjeta https://trello.com/c/KHQFD2qE, deuda `CGTXq0f5`.
- 2026-12-22 — **Las dos ingestas de Mensajería comparten un solo ayudante para sostener al cliente de un hilo (`HoldForThreadAsync`), `HoldSurvivorAsync` corta un ciclo de fusiones y hay carreras en vivo de coexistencia, UTILITY y reintento de campaña.**
  Sin migración ni contrato; rama `chore/messaging-merge-race-leftovers-624`, tarjeta https://trello.com/c/128vEvla.
- 2026-12-22 — **El envío de push, el escalamiento de avisos de tareas y las felicitaciones de cumpleaños ya no tocan una empresa con la eliminación pedida ni la dejan retrasar a las demás en el reclamo (`LeasedClaimLoop`, lease nuevo por vuelta); la prueba de delegaciones huérfanas afirma `ReleaseRun` y las citas de `MultiReplicaInventory` apuntan a las líneas reales.**
  Sin contrato ni migración; rama `chore/push-delivery-deletion-guard-621`, tarjeta https://trello.com/c/bXP8IkUK (deuda de `R02BLmdN`).
- 2026-12-22 — **Mensajería ya no deja una conversación ni un mensaje en un cliente que se fusiona a mitad de escritura: bajo el candado (`CustomerReferenceLock.NotMerged`, `HoldSurvivorAsync`) sigue `merged_into_id` y escribe con el cliente que queda; además, pruebas de carrera de Soporte, Tienda y Loans, y comentarios del candado corregidos.**
  Sin migración ni contrato; rama `fix/messaging-merge-race-602` (merge `98b63c852`), tarjeta https://trello.com/c/UMV7gTgs.
- 2026-12-22 — **El reparador de «Lista base» omite al tenant cuya eliminación se pidió después de leer la lista, y el puerto `IRoleSeedTenantSource` pasa a `IStartupSeedTenantSource`; el fallo transitorio de activación queda como riesgo aceptado en la regla de Mayorista.**
  Sin migración ni contrato; rama `chore/base-price-list-repair-leftovers-622`, tarjeta https://trello.com/c/9WfIJSdo.
- 2026-12-22 — **Los tenants de semilla con `wholesale` y los prendidos por un pod viejo reciben «Lista base» en el arranque, sin revivir la que el tenant borró (marca por tenant).**
  Migración sólo aditiva (`AddBasePriceListSeeds`), sin contrato; rama `fix/wholesale-base-price-list-seed-596`, tarjeta https://trello.com/c/Mc7gSXTi, deuda `9WfIJSdo`.
- 2026-12-22 — **Editar sólo la nota de un registro del cronómetro de más de 1440 min ya responde 200 (los minutos sin cambio pasan; cambiarlos a más de 1440 sigue en 422, ahora desde el dominio y después de `not_owner`, 404, `paused` y `future_date`); `date`, `minutes` y `note` se agrupan en `TimeEntryValues`.**
  Sin migración ni ruta nueva; rama `chore/timer-entry-edit-589`, tarjeta https://trello.com/c/2mA6CmsL. La regla va a la tarjeta `[frontend]` https://trello.com/c/ZMimDWrk.
- 2026-12-22 — **Escalamiento de avisos de tareas, felicitaciones de cumpleaños y barrido de sesiones de IA (con delegaciones huérfanas) ya no envían ni cambian nada de una empresa con la eliminación pedida.**
  Sin contrato ni migración; rama `fix/workers-tenant-deletion-600`, tarjeta https://trello.com/c/R02BLmdN, deuda `bXP8IkUK`.
- 2026-12-22 — **El aviso de tickets sin asignar ya no sana marcas, reclama ni publica en un tenant con Soporte apagado; al prenderlo, el aviso pendiente sale en la pasada siguiente.**
  Sin migración ni contrato; rama `fix/support-unassigned-alert-module-599`, tarjeta https://trello.com/c/gFbLFBR3. Siguen sin guarda de módulo, sin verificar, `SupportAutoCloseWorker`, `SupportSurveyWorker` y `SupportThreadFollowWorker`.
- 2026-12-21 — **El corte de `Invoicing` se detiene en la primera migración, sin cambiar nada, si quedó una factura o una tanda a medias; el runbook ya no usa SQL a mano.**
  Sin contrato nuevo; falta el ensayo con datos reales y la suite completa; rama `feature/invoicing-early-guard`.
- 2026-12-21 — **Runbook del despliegue con corte de `develop` a `main` (módulo `Invoicing`): `docs/runbooks/2026-12-21-corte-invoicing.md`.**
  Falta ensayar el rollback con una copia de los datos y la suite completa; rama `docs/runbook-corte-invoicing`.
- 2026-12-21 — **El candado del cliente exige cliente activo (salvo Mensajería), así que nada nuevo queda apuntando a un fusionado; desde cotización el 422 va en `quotationId` y el perfil de cobro nuevo de un inactivo se rechaza.**
  Sin migración; rama `fix/projects-customer-reference-587`, tarjeta https://trello.com/c/wcFh0j9H, deuda `UMV7gTgs`.
- 2026-12-21 — **Coordinadora: `/cancel` anula la guía con `Guias.anularGuia` y el texto de Coordinadora ya no llega a logs ni a `request_failures`.** Rastreo y V-4 siguen abiertos.
  Sin migración; rama `feature/coordinadora-cancel-guide-595`, tarjeta https://trello.com/c/uXtk2WI3.
- 2026-12-21 — **Prender mayorista crea la «Lista base» (0 %) en tenants sin ninguna lista, y la migración la agrega a los que ya lo tenían: el alta de un distribuidor ya no falla por `no-price-lists`.**
  Migración sólo aditiva; rama `feature/default-company-and-base-price-list`, tarjeta https://trello.com/c/0LPFl7hX.
- 2026-12-21 — **Deuda 593: las pruebas de integración de diez módulos usan `TenantDeletionTestSupport`; queda una sola copia de los ayudantes de eliminación de empresas (una excepción comentada en Support).**
  Sólo `tests/`, sin migración ni contrato; rama `chore/tenant-deletion-support-593`, tarjeta https://trello.com/c/HBYWuq7d.
- 2026-12-21 — **Deuda 592: el README documenta `pausedActions` y la decisión por estado de las acciones de proyecto quedó en un solo lugar (`ProjectBoardActions`).** Sin cambio de contrato; rama `chore/projects-paused-actions-debt-592`, tarjeta `EV1ciKF9`.
- 2026-12-20 — `origin/develop` (591 y 579) unido a `develop` local, sin push: **`pausedActions` incluye `LogTime`; se adaptaron las pruebas de la 591 al tiempo real.** Sin migraciones; gate en verde.
- 2026-12-20 — **`estado.md` resume las cuatro entregas de Proyectos (la 3, cobros, y la 4, entrega y cierre, sin necesidad ni spec); pedido del owner.**
- 2026-12-20 — Decisión del owner: **la validación de Coordinadora se cierra porque ya genera guías en local (V-1 a V-3); cotizar (V-4) y rastrear y anular (V-5) siguen sin verificar.**
  Tarjeta https://trello.com/c/PKyLfM2O; pendientes en https://trello.com/c/uXtk2WI3.
- 2026-12-20 — Mergeado a `develop`, sin push: **el aviso del cronómetro de 8 horas respeta el módulo Proyectos: un tenant con Proyectos apagado no recibe el aviso y sus cronómetros quedan sin marca (salen al prenderlo); decisión del owner D-1.** Sigue pendiente la base común de workers.
  Rama `chore/timer-debt-590-modules`, tarjeta https://trello.com/c/iO8f9mKp; sin migración.
- 2026-12-20 — Mergeado a `develop`, sin push: **deuda del aviso del cronómetro: `RunningLongTimer` lleva su tenant y el store deriva el corte de `StoryTimer.RunningLongCutoff`, las dos pruebas repetidas del worker quedan en una, comentarios en español y `TenantDeletionTestSupport` compartido en `tests/Shared` (sólo Projects lo usa).** Quedan para el owner: que el job respete `ITenantModules` y una base común de workers.
  Rama `chore/timer-debt-590`, tarjeta https://trello.com/c/iO8f9mKp (parcial: sin migración).
- 2026-12-20 — Mergeado a `develop`, sin push: **el README documenta el aviso del cronómetro de 8 horas (job, marca única con réplicas, evento, campana y migración), que se había mergeado sin sección.**
  Rama `docs/readme-timer-running-long`, sin tarjeta (hallado al revisar pendientes del módulo); sólo `README.md`, sin gate.
- 2026-12-20 — Mergeado a `develop`, sin push: **un cronómetro con 8 horas o más avisa una sola vez en la campana a su dueño (`ProjectTimerRunningLong`) sin detenerse; job de Projects por outbox y migración aditiva `AddTimerRunningLongNotice`.**
  Rama `feature/timer-running-long-alert`, tarjeta https://trello.com/c/XGqkBI2u.
- 2026-12-20 — Mergeado a `develop`, sin push: **la lectura del `If-Match` (428) vive una sola vez en `BuildingBlocks.Application.IfMatchPrecondition`: 29 copias de 24 módulos migradas con su mensaje y su regla del cero idénticos, `IfMatchConsolidationTests` falla si aparece una copia nueva (sólo Wms y R2 listados); sin cambio de contrato HTTP ni migración.**
  Rama `chore/if-match-buildingblocks-585`, merge `e0ede481d`, tarjeta https://trello.com/c/HyiJomkS.
- 2026-12-20 — Mergeado a `develop`, sin push: **cada persona registra tiempo por historia con un cronómetro (uno por persona) o a mano; `loggedMinutes` y `myRunningTimer` en el tablero, y `has_time` ya frena el borrado; migración aditiva `AddTimeTracking`.**
  Rama `feature/projects-time-tracking`, merge `955e4ebef`, tarjeta https://trello.com/c/44jhFnso.
- 2026-12-20 — Mergeado a `develop`, sin push: **el Valkey de prueba sólo se da por listo cuando responde un `PING` desde el host (se reintenta con contenedor nuevo si no) y, si una prueba no conecta, la falla trae el diagnóstico (contenedor, ping interno y del host, cliente, log); causa de la intermitencia del 2026-12-19 sin confirmar; sólo `tests/` y la regla `pruebas-y-entorno-local`.**
  Rama `fix/valkey-buyer-login-throttle-581`, tarjeta https://trello.com/c/7O10YfGy.
- 2026-12-20 — Mergeado a `develop`, sin push: **`ListByIdsReturnsOnlyTheRequestedEmployeesOfTheTenant` ya no es intermitente: ordena los dos lados porque el orden de `Guid` de dos ids v7 del mismo milisegundo es aleatorio y `ListByIdsAsync` no promete orden; sólo `tests/`, sin producción.**
  Rama `fix/hr-listbyids-order-580`, tarjeta https://trello.com/c/D9H6nRne.
- 2026-12-20 — Mergeado a `develop`, sin push: **el detalle de cotización y de pedido lee el cliente y la empresa una sola vez por petición (`QuotationRequestMemo`, 24→22 y 28→26 sentencias); `OrderDetailBudget` sube a 30 por decisión del owner (`AsSplitQuery`); Store y Shopify siembran la empresa por `tests/Shared/CompanySeed.cs`; sin migración.**
  Rama `chore/pre-main-test-closure-578`, tarjeta https://trello.com/c/kLvog6Y2.
- 2026-12-20 — Mergeado a `develop`, sin push: **el tablero y el detalle de historia traen `pausedActions` (`[]` en `Active`; en `Paused`, lo que quien llama podría hacer al reanudar), para que la pantalla muestre los controles apagados sin copiar la regla de permisos; sin migración.**
  Rama `feature/projects-paused-actions-591`, tarjeta https://trello.com/c/1yJbojp1.
- 2026-12-20 — Mergeado a `develop`, sin push: **cuatro pruebas de integración intermitentes (Messaging dos hosts, Quotations curva de reintento, Wms puerto de Postgres) aisladas de su causa; sólo `tests/`.**
  Rama `fix/flaky-integration-tests-579`, tarjeta https://trello.com/c/c0miBxVY.
- 2026-12-20 — Mergeado a `develop`, sin push: **`POST /projects/{id}/pause` y `/resume` pausan y reanudan un proyecto; pausado, toda escritura del tablero responde 422 `projects.project.paused`; migración aditiva `AddProjectPause`.**
  Rama `feature/projects-pause-resume`, tarjeta https://trello.com/c/hjA5ZhVN.
- 2026-12-19 — Mergeado a `develop`, sin push: **`POST /projects/{id}/optional-phases/{phaseId}` agrega una fase opcional no aceptada como épica con sus historias y la suma al alcance cotizado; `GET /projects/{id}` trae `availableOptionalPhases`; sin migración.**
  Rama `feature/projects-optional-phase`, tarjeta https://trello.com/c/fZPrau1p.
- 2026-12-19 — Mergeado a `develop`, sin push: **`POST /projects` crea un proyecto en blanco (sin cotización, cliente obligatorio); Projects toma el candado del cliente, el borrado de clientes lo bloquea con el motivo `projects` y la fusión mueve sus proyectos; sin migración.**
  Rama `feature/projects-blank-project`, tarjeta https://trello.com/c/oSyxTCzl (deuda https://trello.com/c/wcFh0j9H).
- 2026-12-19 — Mergeado a `develop`, sin push: **limpieza de Proyectos sin cambio de contrato: un solo lugar para el From/To de la actividad, cargador de historia compartido, enum de campos editados en el dominio y `ProjectsUserReferenceProbe` sobre sus cinco columnas de membresía; sin migración.**
  Rama `feature/projects-story-debt-cleanup`, tarjeta https://trello.com/c/TUA16f3d (`If-Match` común: https://trello.com/c/HyiJomkS).
- 2026-12-19 — Mergeado a `develop`, sin push: **la prueba de Payroll de la quincena aprobada se reescribe al comportamiento actual: Hr rechaza con 422 `hr.contract.used_by_payroll` terminar un contrato dentro de una quincena congelada y los 9 días liquidados no cambian; sólo `tests/`.**
  Rama `fix/payroll-approved-quincena-test`, deuda https://trello.com/c/kLvog6Y2.
- 2026-12-19 — Mergeado a `develop`, sin push: **se agregan historias fuera del alcance cotizado, se borran historias sin tiempo y se crean y renombran épicas con `If-Match`; las claves `HU-n` no se reutilizan (contador `last_story_number`, migración `AddStoryNumberCounter` que sólo agrega).**
  Rama `feature/projects-story-out-of-scope-delete-epics`, tarjeta https://trello.com/c/bYGQeGot.
- 2026-12-19 — Mergeado a `develop`, sin push: **54 pruebas de integración desactualizadas corregidas (ids de tenant de Hr, claves camelCase del 422, cajero de Pos, candado de compañías en Store/Quotations/Shopify, lista de endpoints anónimos y reloj de Tenancy); sólo `tests/`, sin código de producción ni migración. Quedan sin decidir la prueba de Payroll y el tope de consultas de Quotations.**
  Rama `fix/stale-integration-tests`, deudas https://trello.com/c/kLvog6Y2, https://trello.com/c/c0miBxVY y https://trello.com/c/D9H6nRne.
- 2026-12-19 — Mergeado a `develop`, sin push: **las historias de un proyecto se leen, se editan y se mueven entre columnas con `If-Match`, criterios y actividad con actor; la cotización de proyecto exige líder y estimador elegibles; migración `AddStoryDetail` que sólo agrega.**
  Rama `feature/projects-story-detail-edit-move`, merge `c657f5546`, tarjeta https://trello.com/c/H7I9oJnW.
- 2026-12-19 — Mergeado a `develop`, sin push: **el tablero de Proyectos trae `storiesDone` y `storiesTotal`, el 409 `projects.project.quotation_has_project` lleva el `projectId` del proyecto existente en `extensions` y el detalle de la cotización de proyecto trae `projectId` (puerto `IQuotationProjectLookup` con adaptador en Bootstrapper); campos aditivos, sin migración.**
  Rama `feature/projects-board-three-fields`, tarjeta https://trello.com/c/60C2LV1A.
- 2026-12-19 — Mergeado a `develop`, sin push: **endurecimiento de subidas de archivos: las rutas de importación sin tope HTTP (Clientes, empleados y exámenes médicos de Hr, parámetros legales, facturación de ServiceContracts y saldos iniciales de WMS) llevan `RequestSizeLimitAttribute` a límite del handler + 1 MB, WMS rechaza todo lo que no sea `.xlsx` antes de leerlo, y el `Content-Disposition` prefirmado escapa el nombre del archivo (RFC 6266); contrato HTTP y códigos de error iguales, sin migración.**
  Rama `feature/file-upload-hardening`, sin tarjeta de Trello (pedido directo del owner).
- 2026-12-19 — Mergeado a `develop`, sin push: **limpieza de Proyectos tras crear desde la cotización: una sola constante «Sin nombre», `CanSeeRates` reutiliza `CanManage`, `LoggedMinutes` y `AllowedActions` se quedan por contrato (motivo en el DTO) y el 422 de `q` largo queda cubierto por HTTP; contrato igual, sin migración.**
  Rama `feature/projects-quotation-cleanup`, tarjeta https://trello.com/c/UcL308ft.
- 2026-12-19 — Mergeado a `develop`, sin push: **un proyecto nace de una cotización aprobada: `Project` con épicas, historias `HU-n` y alcance cotizado sin precios, seis rutas (vista previa, crear, lista, tablero, alcance, miembros), permiso `projects.work`, migración `AddProjects` que sólo crea.**
  Rama `feature/projects-from-quotation`, tarjeta https://trello.com/c/L5NbbD9d.
- 2026-12-19 — Mergeado a `develop`, sin push: **la regla «el PDF oculta las líneas» vive entera en `Quotation.PdfHidesItems` (calculada, sin persistir) y el proveedor del PDF sólo la lee; comportamiento, contrato y huella iguales, sin migración.**
  Rama `feature/quotation-pdf-hides-items-rule`, tarjeta https://trello.com/c/0Bat4hZn.
- 2026-12-18 — Mergeado a `develop`, sin push: **el PDF de una cotización de proyecto con precio por fase y `ShowPhasePrices=false` ya no imprime ni envía las líneas por variante; los PDF guardados de esas cotizaciones se regeneran por la huella (sin migración).**
  Rama `feature/project-pdf-hide-lines-without-phase-prices`, tarjeta https://trello.com/c/gKG1tuqj.
- 2026-12-18 — Mergeado a `develop`, sin push: **el mensaje del nivel de servicio de Coordinadora que no está en la lista cerrada vive en `CoordinadoraSettings.ServiceLevelNotAllowedMessage` y lo usan el dominio y el validador; contrato igual, sin migración.**
  Merge `6b63b8ca7`, rama `feature/coordinadora-service-level-type`, tarjeta https://trello.com/c/274d2nq4.
- 2026-12-18 — Mergeado a `develop`, sin push (`3bb298d42`): **la importación de productos comparte un solo comparador de precios, los topes del .xlsx y un tipo de archivo subido; el worker de auditoría aparta el mensaje que no se proyecta; sin migración.**
  Rama `feature/catalog-import-debt`, tarjeta https://trello.com/c/qOh37B7G.
- 2026-12-18 — Mergeado a `develop`, sin push: **el catálogo importa productos desde Excel (plantilla, vista previa y confirmación todo o nada, upsert por código de variante); sin migración.**
  Rama `feature/catalog-products-excel-import`, tarjeta https://trello.com/c/qVvsSHT6.
- 2026-12-18 — Mergeado a `develop`, sin push: **la orden de compra externa registra envío y retenciones escritos a mano (`freight`, `withholdings[]` en alta, edición y vista previa; el sistema sólo suma); snapshot de claves de validación de `ArchitectureTests` con 24 claves nuevas.**
  Merge `776c7f230`, rama `feature/orden-compra-externa-envio-retenciones`, tarjeta https://trello.com/c/5xPVhvaT.
- 2026-12-18 — Mergeado a `develop`, sin push: **la orden de compra vinculada recibe del pedido del mayorista el envío, el excedente de IVA y las retenciones (desglose por tasa) y muestra total facturado y neto a pagar; decisión del owner 2026-12-17; migración aditiva.**
  Merge `2ac4fcef6`, rama `feature/orden-compra-envio-retenciones-mayorista`, tarjeta https://trello.com/c/5xPVhvaT.
- 2026-12-17 — Mergeado a `develop`, sin push: **las pruebas de la orden de compra generan el PDF: `PurchaseOrderTemplateTests` compila `purchase-order.typ` con `typst` (vinculada, externa, sin precios, confirmada y texto con sintaxis Typst); sin cambios en `src/`.**
  Merge `cda7e4e26`, rama `test/purchase-order-pdf-render`, sin tarjeta de Trello.
- 2026-12-17 — Mergeado a `develop`, sin push: **la orden de compra vinculada calcula como el pedido del mayorista (total = cantidad × precio con IVA, IVA extraído del total): 7 × $10.000 al 19 % da 70.000,00 y no 69.999,99; columna aditiva `confirmed_list_unit_price`; PDF y correo con «Vr. unitario / Vr. total».**
  Merge `30dcfa720`, rama `feature/calculos-orden-compra-igual-mayorista`, sin tarjeta de Trello.
- 2026-12-17 — Mergeado a `develop`, sin push: **el IVA que se siembra al crear una empresa ya no lleva el porcentaje en el nombre («IVA general», «IVA reducido», «IVA superreducido», «Exento»; CO y ES); sin migración, las tasas ya sembradas conservan su nombre.**
  Rama `feature/seed-tasas-iva-sin-porcentaje`, tarjeta https://trello.com/c/YmZrolnM.
- 2026-12-17 — Mergeado a `develop`, sin push: **deuda de la regla ubl 0 de Coordinadora: una prueba muestra que, sin el validador, el dominio responde 422 `coordinadora.settings.product_code_must_be_zero` por el mapeo central, y la evidencia manda `productCode "0"` exacto; sólo pruebas, sin cambios en `src/`.**
  Rama `feature/coordinadora-deuda-ubl-producto`, tarjeta https://trello.com/c/if3TFEAR.
- 2026-12-17 — Mergeado a `develop`, sin push: **la guía de Coordinadora envía `atributo1_nombre` y `atributo1_valor` con `-` (con ambos vacíos `generarGuia` falla); sin migración.**
  Rama `feature/coordinadora-atributo1-guion`.
- 2026-12-17 — Mergeado a `develop`, sin push: **el nivel de servicio de Coordinadora es una lista cerrada, `1`, `22` y `26` (422 `validation.failed`, `errors.serviceLevel`; antes aceptaba de 0 a 99); sin migración.**
  Rama `feature/coordinadora-nivel-servicio`, tarjeta https://trello.com/c/VGOzibcR.
- 2026-12-17 — Mergeado a `develop`, sin push: **la configuración de Coordinadora rechaza `packagingType 0` con `productCode` distinto de `0` (422 `validation.failed`, `errors.productCode`; Coordinadora lo rechazaba con «el codigo de producto para la ubl cero debe de ser cero»); sin migración.**
  Rama `feature/coordinadora-ubl-producto`, tarjeta https://trello.com/c/PziCHQzN, deuda https://trello.com/c/if3TFEAR.
- 2026-12-17 — Mergeado a `develop`, sin push: **deuda de Coordinadora JSON-RPC: todo 5xx del servidor de guías deja la guía `Unknown` (nunca libera ni reenvía), `error.code` y el PDF (`%PDF`) se validan, el enmascarado de credenciales y el número de guía se endurecen, un solo clasificador, `Today` fuera, `LabelFormat` es `LabelId` en C# (JSON y columna iguales); sin migración.**
  Rama `feature/coordinadora-deuda-json-rpc`, tarjeta https://trello.com/c/5VDAQu5n.
- 2026-12-17 — Mergeado a `develop`, sin push: **el cliente de guías de Coordinadora pasa de SOAP a JSON-RPC 2.0 (el servidor nunca hablaba SOAP: `fault_0`); el mensaje de rechazo llega a `errorDetail` y el log no lleva datos del destinatario; sin migración.**
  Rama `feature/coordinadora-json-rpc`, tarjeta https://trello.com/c/OW8ROKHy, deuda https://trello.com/c/5VDAQu5n.
- 2026-12-17 — Mergeado a `develop`, sin push: **`regional` de `lookup` y `approve` públicos pasa a no nulo: la rama `regional is null` no se alcanzaba (la fila del tenant se exige antes) y se quitó en vez de probarla con un doble; el JSON no cambia; sin migración.**
  Rama `feature/projects-regional-non-null`, tarjeta https://trello.com/c/njvN6QpF (decisión del owner «A»).
- 2026-12-17 — Mergeado a `develop`, sin push: **`POST …/public/projects/{slug}/quotation/preview` da el total con las fases opcionales marcadas sin escribir; `lookup` y `approve` públicos traen `regional` y el detalle `customerEmail`; sin migración.**
  Rama `feature/projects-quotation-public-total`, tarjeta https://trello.com/c/nrUIgDcH.
- 2026-12-17 — Mergeado a `develop`, sin push: **aprobar y previsualizar la aprobación de una cotización de proyecto recorren un solo `ProjectApprovalApplication`; las respuestas no cambian; sin migración.** Rama `feature/projects-approval-shared-step`, tarjeta 528.
- 2026-12-17 — Mergeado a `develop`, sin push: **la fachada de llamadas fallidas de Siigo recibe un solo `SiigoCallFailureFilter` en vez de seis textos sueltos; `/siigo/call-failures` responde igual; sin migración.**
  Rama `feature/siigo-call-failure-filters`, tarjeta https://trello.com/c/dwgcP3Zp.
- 2026-12-16 — Mergeado a `develop`, sin push: **cambiar de cuenta una conexión de Siigo con facturas se decide por las facturas emitidas, y borrar una conexión sin empresa se serializa contra su asignación; sin migración.**
  Rama `feature/invoicing-connection-guard`, tarjeta https://trello.com/c/LPNaabZj.
- 2026-12-16 — Mergeado a `develop`, sin push: **`POST …/quotations/{id}/approve/preview` muestra el total que se congelaría al aprobar y el detalle dice quién registró la aprobación (`approval.recordedByName`); sin migración.**
  Rama `feature/projects-quotation-approve-preview`, tarjeta https://trello.com/c/lRXFakrL.
- 2026-12-16 — Mergeado a `develop`, sin push: **las llamadas fallidas de cualquier proveedor de facturación salen en `/invoicing/call-failures`; las de Siigo se conservan al migrar; se despliega con corte.**
  Rama `feature/invoicing-call-failures`, tarjeta https://trello.com/c/F05jHfjR.
- 2026-12-16 — Mergeado a `develop`, sin push: **cambiar de proveedor de facturación conserva las facturas del anterior: se consultan con la conexión pausada y una conexión con facturas no se borra ni cambia de cuenta (409 `integrations.connection.has_invoices`).**
  Rama `feature/electronic-invoices-provider-switch`, tarjeta https://trello.com/c/ytjdkgXF.
- 2026-12-15 — Mergeado a `develop`, sin push: **historial de tandas neutro (`GET /invoicing/batches`) con `providers` por tanda; una tanda puede mezclar proveedores de facturación; la ruta vieja de Siigo no cambia; sin migración.**
  Rama `feature/electronic-invoices-multi-provider-batches`, tarjeta https://trello.com/c/9tPFWRtD.
- 2026-12-15 — Mergeado a `develop`, sin push: **una sola búsqueda del proveedor de facturación por clave en `Modules.Invoicing.Application` (refactor sin cambio de comportamiento soportado ni de contrato).**
  Rama `feature/invoicing-provider-lookup`, tarjeta https://trello.com/c/6LlXWGHD.
- 2026-12-15 — Mergeado a `develop`, sin push: **rutas neutras de la factura del pedido (`…/electronic-invoices`, `/invoicing/batches`) con el proveedor en la respuesta y códigos `invoicing.*`; las rutas de Siigo no cambian; sin migración.**
  Rama `feature/electronic-invoices-routes`, tarjeta Trello `ifitCGuX`.
- 2026-12-15 — Mergeado a `develop`, sin push: **un servicio creado por un pod viejo durante el despliegue ya no responde `tracksInventory: true`; la regla se aplica al leer, sin migración ni cambio de datos.**
  Rama `feature/service-tracks-inventory-rollout`, tarjeta Trello `Ngkbpz8m`.
- 2026-12-15 — Mergeado a `develop`, sin push: **cada producto dice si maneja inventario (`tracksInventory`); el WMS omite las líneas de los que no, así no quedan saldos negativos para siempre; migración aditiva.**
  Rama `feature/product-tracks-inventory`, tarjeta Trello `sh96N4rl`.
- 2026-12-15 — Mergeado a `develop`, sin push: **disponibilidad, vista previa y emisión de la factura responden el mismo código; el rollback de la migración de facturas no pierde el proveedor; sin cambio en el `Up`.**
  Rama `feature/invoicing-port-debt`, tarjeta Trello `j8UHq8op`.
- 2026-12-15 — Mergeado a `develop`, sin push: **facturas, tandas y worker pasan de Siigo a `Invoicing` detrás de `IInvoicingProvider`; migración sin borrar datos, despliegue con corte.**
  Rama `feature/invoicing-port-and-batches`, tarjeta Trello `AvQZhxwp`.
- 2026-12-15 — Mergeado a `develop`, sin push: **el enlace de aprobación de proyecto lleva el token en el fragmento (`#token=`), así no queda en logs del servidor de la SPA; páginas públicas y límites del slug con una sola fuente; sin migración.**
  Rama `feature/project-approval-link-debt`, tarjeta Trello `JbrkTSqR`.
- 2026-12-15 — Mergeado a `develop`, sin push: **el informe de cotizaciones (y el copiloto) deja fuera las cotizaciones de proyecto a quien no tenga `projects.manage`: ya no ve sus precios.**
  Rama `feature/report-hides-project-prices`, tarjeta Trello `TicIpCjq`.
- 2026-12-15 — Mergeado a `develop`, sin push: **la cotización de proyecto se envía por correo con un enlace secreto y el cliente la aprueba sin sesión; migración aditiva `AddProjectApprovalLinks`.**
  Rama `feature/projects-quotation-send`, tarjeta Trello `5IKp5tWO`.

- 2026-12-15 — Mergeado a `develop`, sin push: **la emisión y la reasignación de proveedor se serializan con un candado por empresa (no queda factura abierta en la conexión soltada), el `PUT` viejo vuelve a dar 412 y `siigo` o `invoicing` activan la guarda; sin migración.**
  Rama `feature/invoicing-assignment-debt`, tarjeta Trello `jdmQk0yy`.

- 2026-12-15 — Mergeado a `develop`, sin push: **un `approved.v1` repetido ya no gana un negocio reabierto a mano, un solo helper `Jsonb<T>` mapea las columnas jsonb de proyecto y `ApproveProject` pasa por `Touch`; sin migración.**
  Rama `feature/projects-approve-debt`, tarjeta Trello `kjnA49EB`. Pendiente de prueba manual del owner: PDF real de una aprobada con fase aceptada contra qcode-pdf.
- 2026-12-15 — Mergeado a `develop`, sin push: **la cotización de proyecto se aprueba a mano: congela montos e IVA por hito, no crea pedido y gana el negocio del embudo; migraciones aditivas `AddProjectQuotationApproval` y `AllowApprovedDealQuotations`.**
  Rama `feature/projects-quotation-approve`, tarjeta Trello `u3desxde`.
- 2026-12-15 — Mergeado a `develop`, sin push: **módulo `Invoicing` con proveedor de facturación por empresa, rutas `/invoicing/companies`, permisos `invoicing.*` aceptados en Siigo y tres migraciones aditivas; despliegue con corte.**
  Rama `feature/invoicing-provider-per-company`, tarjeta Trello `6NJXVrOw`.
- 2026-12-15 — Mergeado a `develop`, sin push: **«lista» revalida el plan de pagos (`MilestonesInvalid` en `missing[]`), el IVA de los hitos se reparte por mayor residuo sin negativos y hitos/IVA del documento se calculan en un solo lugar.**
  Rama `feature/projects-quotation-debt`, tarjeta Trello `UcgviCx7`.
- 2026-12-15 — Mergeado a `develop`, sin push: **la cotización de proyecto tiene precio, plan de pagos con IVA por hito, vista del cliente y PDF; migración aditiva `AddProjectPlanPricing`.**
  Rama `feature/projects-quotation-pricing`, tarjeta Trello `WqTDchNn`.
- 2026-12-15 — Mergeado a `develop`, sin push: **reenviar el POST de la tarea de estimación con el `clientRequestId` original tras el desenlace la vuelve a enlazar (D-2); decisión fijada con una prueba de integración y la regla del módulo, sin cambio de código.**
  Rama `fix/estimation-task-idempotent-replay`, tarjeta Trello `l6qRZdlQ`.
- 2026-12-15 — Mergeado a `develop`, sin push: **con `support` apagado el líder puede cambiar el estimador de una cotización de proyecto con tarea de estimación (se desenlaza) y el detalle trae `estimationTaskId: null`; sin migraciones.**
  Rama `fix/project-quotation-estimator-support-off`, tarjeta Trello `kDc36hl4`.
- 2026-12-15 — Mergeado a `develop`, sin push: **la cotización de proyecto genera tareas de Soporte (`origin` en el ticket) y una tarea de estimación que fija al estimador; los eventos de Soporte mueven la etapa; dos migraciones aditivas.**
  Rama `feature/projects-quotation-tasks`, tarjeta Trello `QZDBkVfU`.
- 2026-12-15 — Mergeado a `develop`, sin push: **una solicitud que el binder o Kestrel no pueden leer responde su 4xx con `request.failed` y un texto fijo, no un 500; corrige la prueba de copia de módulos que fallaba en `develop`.**
  Rama `fix/binder-bad-request-500`, sin tarjeta.
- 2026-12-15 — Mergeado a `develop`, sin push: **los 7 mensajes de nómina e importación que decían «compañía» dicen «empresa»; el glosario define Empresa (`Company`) y Espacio de trabajo (`Tenant`); sin cambio de contrato.**
  Rama `fix/company-wording`, tarjeta Trello `bdrPR1iM`.
- 2026-12-15 — Mergeado a `develop`, sin push: **la tienda puede dejar el documento del checkout opcional (`checkoutFields.documentRequired`, por defecto obligatorio); «Mi cuenta» lo admite vacío; marcar pagado y facturar lo exige también en los pedidos de la tienda; migración aditiva.**
  Rama `feature/store-optional-document`, tarjeta Trello `3kLoaDWq`.
- 2026-12-15 — Mergeado a `develop`, sin push: **la cotización de proyecto con plan (alcance, horas, comentarios con adjuntos y etapas): el líder la crea, el estimador arma el alcance sin ver precios; `QuotationStatus.Approved`; las rutas de noviembre rechazan una cotización con plan; migración aditiva.**
  Rama `feature/projects-quotation`, tarjeta Trello `a9wkiyKw`.
- 2026-12-15 — Mergeado a `develop`, sin push: **nace `Modules.Projects` con la configuración de proyectos (roles con tarifa, tipos de servicio y plantillas de alcance) y los permisos `projects.read` y `projects.manage`; migración aditiva.**
  Rama `feature/projects-config`, tarjeta Trello `INMa7nCC`.
- 2026-12-14 — Mergeado a `develop`, sin push: **la tienda puede dejar el correo del checkout opcional (`checkoutFields.emailRequired`, por defecto obligatorio); los pedidos de la tienda admiten correo nulo; migración aditiva.**
  Rama `feature/store-optional-email`, tarjeta Trello `APadSg6N`.
- 2026-12-14 — Mergeado a `develop`, sin push: **la campana tiene «eliminar leídas» (`POST …/notifications/delete-read`); las ocultas quedan para que un aviso republicado no reaparezca; migración aditiva.**
  Rama `feature/notifications-delete-read`, tarjeta Trello `0IyDwS9Q`.
- 2026-12-14 — Mergeado a `develop`, sin push: **las sondas `/health/live` y `/health/ready` cortan el pipeline (`ShortCircuit`) y un request sin `X-Api-Key` ya no escribe «API key rejected: Missing» en Information; la consola del pod deja de llenarse con cada sonda.**
  Merge `c7cd81348`, rama `fix/health-probes-sin-auth`, tarjeta Trello `CitSMLz7`.
- 2026-12-14 — Mergeado a `develop`, sin push: **una incapacidad común puede apartarse del complemento de la compañía en sus días 1 y 2, con motivo que nunca va a auditoría; migración aditiva.**
  Rama `feature/payroll-sick-leave-top-up-exception`, tarjeta Trello `RiYwbSSD`.
- 2026-12-14 — Mergeado a `develop`, sin push: **quien aprueba recibe correo y campana al llegar una solicitud, y el empleado al aprobarla, rechazarla o anularla; ningún aviso dice el tipo de incapacidad.**
  Rama `feature/payroll-leave-request-notices`, tarjeta Trello `k72stsIc`.
- 2026-12-14 — Mergeado a `develop`, sin push: **aprobar una compensada vuelve a mirar la mitad del disponible (decisión del owner): no se pagan en dinero días anticipados.**
  Rama `feature/payroll-compensation-approval-cap`, tarjeta Trello `WeBX8ljn`.
- 2026-12-14 — Mergeado a `develop`, sin push: **el máximo compensable también resta las vacaciones disfrutadas pendientes (decisión del owner), para que una compensada no deje el saldo negativo.**
  Rama `feature/payroll-compensable-minus-pending`, tarjeta Trello `WeBX8ljn`.
- 2026-12-14 — Mergeado a `develop`, sin push: **el empleado pide vacaciones compensadas en dinero hasta la mitad del disponible; al aprobar quedan en nómina; migración aditiva.**
  Rama `feature/payroll-compensated-vacation`, tarjeta Trello `WeBX8ljn`.
- 2026-12-14 — Mergeado a `develop`, sin push: **el empleado reporta incapacidades y pide licencias con soporte; al aprobar quedan como ausencias; migración aditiva.**
  Rama `feature/payroll-leave-attachments`, tarjeta Trello `eUVl5CM4`.
- 2026-12-14 — Mergeado a `develop`, sin push: **quien tiene el permiso aprueba (registra las vacaciones), rechaza y anula solicitudes; migración aditiva.**
  Rama `feature/payroll-leave-review`, tarjeta Trello `GSVr05ME`.
- 2026-12-14 — Mergeado a `develop`, sin push: **el empleado pide, previsualiza y cancela sus vacaciones (queda pendiente, sin tocar la nómina); migración aditiva.**
  Rama `feature/payroll-leave-requests`, tarjeta Trello `IdPotLyT`.
- 2026-12-14 — Mergeado a `develop`, sin push: **saldo de vacaciones por empleado y compañía, con saldo inicial cargado por RRHH y consulta propia del empleado; migración aditiva.**
  Rama `feature/payroll-vacation-balance`, tarjeta Trello `kbF9Rfl1`.
- 2026-12-13 — Mergeado a `develop`, sin push: **RRHH da acceso a la consola desde la ficha con el rol «Empleado» (permiso `payroll.request.own`), base de las solicitudes que hará el empleado.**
  Rama `feature/hr-employee-access`, tarjeta Trello `HHg3Rgan`.
- 2026-12-13 — Mergeado a `develop`, sin push: **la nómina aprobada o cerrada descarga el archivo plano de Bancolombia para pagar la quincena, con vista previa de quién queda por fuera y auditoría.**
  Rama `feature/payroll-bank-file`, tarjeta Trello `HOO55Edx`.
- 2026-12-13 — Mergeado a `develop`, sin push: **la tienda ofrece recoger en tienda con puntos de recogida y pago en tienda, y el pedido guarda la copia del punto; migraciones aditivas.**
  Rama `feature/store-pickup-points`, tarjeta Trello `yKlXtBZp`.
- 2026-12-13 — Mergeado a `develop`, sin push: **el pago del empleado y su importación usan el catálogo de bancos (`bankCode`), requisito del archivo plano; el Excel rechaza bancos fuera del catálogo; migración aditiva.**
  Rama `feature/employee-bank-code`, tarjeta Trello `ZX0PQADv`.
- 2026-12-13 — Mergeado a `develop`, sin push: **todos los consumidores del outbox reclaman con lease fijo de 2 min y `CurveLease`/`ClaimMode` ya no existen; si el proceso muere a mitad, el reintento tarda 2 min.**
  Rama `feature/fixed-lease-convergence`, tarjeta Trello `rBWESCcE`.
- 2026-12-13 — Mergeado a `develop`, sin push: **catálogo fijo de bancos (`GET /banks`) y `bankCode`/`accountType` en las cuentas de la compañía, base del archivo plano de Bancolombia; migración aditiva.**
  Rama `feature/bank-catalog`, tarjeta Trello `JXBqljVd`.
- 2026-12-13 — Mergeado a `develop`, sin push: **la empresa puede completar al 100 % los días 1 y 2 de la incapacidad común (`generalIllnessTopUp`, línea `absence_complement`); motor `2026.12.6`, migración aditiva.**
  Rama `feature/sick-leave-top-up`, tarjeta Trello `yLNT6Kmz`.
- 2026-12-13 — Mergeado a `develop`, sin push: **el preview de ausencias devuelve `base` (IBC, días y fuente `Qep`/`Typed`/`Salary`), ya topada a 25 SMMLV, para que el diálogo muestre sobre qué se calcula; sin migración.**
  Rama `feature/absence-preview-base`, tarjeta Trello `zQIiaSOf`.
- 2026-12-13 — Mergeado a `develop`, sin push: **dos reglas para el nombre de un miembro: en la consola, nombre → correo; hacia el cliente, sólo nombre (el ticket POS y los PDF de cotización y pedido ya no muestran el correo).**
  Rama `feature/member-name-rules`, tarjeta Trello `Pe33Ln1e`.
- 2026-12-13 — Mergeado a `develop`, sin push: **nadie crea una clave de API con scopes cuyos permisos de consola no tiene (403 `authorization.role.exceeds_own_permissions`); `GET /api-keys/scopes` suma `grantable`.**
  Rama `feature/api-key-scope-ceiling`, tarjeta Trello `oa9z2qEN`.
- 2026-12-13 — Mergeado a `develop`, sin push: **Notifications y Buyers reclaman el inbox con `InboxClaims` de BuildingBlocks; se borran sus dos copias; inbox/outbox 9/11, sin cambio de comportamiento ni migración.**
  Rama `feature/inbox-claims-notifications-buyers`, tarjeta Trello `6GpnutDj`.
- 2026-12-13 — Mergeado a `develop`, sin push: **la tienda cobra un precio fijo del envío por moneda, en `cart/quote` y como flete del pedido; migración aditiva `AddStoreShippingPrice`.**
  Rama `feature/store-shipping-price`, tarjeta Trello `bWtp1KYN`.
- 2026-12-13 — Mergeado a `develop`, sin push: **reactivar un miembro aplica el techo de privilegios (403 `authorization.role.exceeds_own_permissions`), así nadie devuelve permisos que no tiene.**
  Rama `feature/reactivate-member-ceiling`, tarjeta Trello `FErGZzoG`.
- 2026-12-13 — Mergeado a `develop`, sin push: **Identity (revocación de sesiones y purga de huérfanos) usa el `ClaimedOutboxConsumer` genérico (`CurveLease`); inbox/outbox 4/11, sin cambio de comportamiento ni migración.**
  Rama `feature/identity-claimed-consumer`, tarjeta Trello `g1cPhGLo`.
- 2026-12-13 — Mergeado a `develop`, sin push: **el login del comprador bloquea por correo + IP (5 en 15 min) con tope de 50/hora por correo, así un tercero ya no bloquea al dueño con 5 intentos; mismo contrato `429`.**
  Rama `feature/buyer-login-lockout-ip`, tarjeta Trello `GU6Gp5AW`.- 2026-12-13 — Mergeado a `develop`, sin push: **Quotations (`QuotationsWmsEventsProcessor`) usa el `ClaimedOutboxConsumer` genérico (`FixedLease`); inbox/outbox 7/11, sin cambio de comportamiento ni migración.**
  Rama `feature/quotations-claimed-consumer`, tarjeta Trello `hrHmricd`.
- 2026-12-13 — Mergeado a `develop`, sin push: **el inbox simple (Storage ×5, Audit, Tenancy) usa `SimpleInbox` común; inbox/outbox 10/11, sin cambio de comportamiento ni migración.**
  Rama `feature/inbox-simple-helper`, tarjeta `n8xENJBP`.
- 2026-12-13 — Mergeado a `develop`, sin push: **el 422 `payroll.legal_parameter.missing` de nómina dice en español qué valores legales faltan y quién los carga; código y contrato iguales.**
  Rama `feature/payroll-missing-legal-message`, commit `16e323bc4`, sin tarjeta.
- 2026-12-13 — Mergeado a `develop`, sin push: **Wms conserva su consumidor por documento y usa `InboxClaims` para el inbox; inbox/outbox 8/11, sin cambio de comportamiento ni migración.**
  Rama `feature/wms-inbox-claims`, tarjeta Trello `uQXH0ogN`.
- 2026-12-13 — Mergeado a `develop`, sin push: **la tienda tiene métodos de pago (contra entrega y transferencia); el checkout exige `paymentMethod` y el recibo de transferencia trae la cuenta; migración aditiva.**
  Rama `feature/store-payment-methods`, tarjeta Trello `qTZ99K0I`.
- 2026-12-13 — Mergeado a `develop`, sin push: **Purchases usa el `ClaimedOutboxConsumer` genérico (`FixedLease`) y la marca exige la transacción de quien llama; inbox/outbox 6/11, sin migración.**
  Rama `feature/purchases-claimed-consumer`, tarjeta Trello `bQIXq9oy`.
- 2026-12-13 — Mergeado a `develop`, sin push: **Wholesale (aviso de WhatsApp de invitaciones) usa el `ClaimedOutboxConsumer` genérico (`CurveLease`); inbox/outbox 5/11, sin cambio de comportamiento ni migración.**
  Rama `feature/wholesale-claimed-consumer`, tarjeta Trello `9xgueKR8`.
- 2026-12-13 — Mergeado a `develop`, sin push: **Shopify (sinónimos de ciudad y pedidos de cotización) usa el `ClaimedOutboxConsumer` genérico (`CurveLease`); inbox/outbox 3/11, sin cambio de comportamiento ni migración.**
  Rama `feature/shopify-claimed-consumer`, tarjeta Trello `6ITjT60w`.
- 2026-12-13 — Mergeado a `develop`, sin push: **Messaging (coexistencia y purga de archivos de clientes) usa el `ClaimedOutboxConsumer` genérico (`CurveLease`); inbox/outbox 2/11, sin cambio de comportamiento ni migración.**
  Rama `feature/messaging-claimed-consumer`, tarjeta Trello `rrrzxtMl`.
- 2026-12-13 — Mergeado a `develop`, sin push: **Pipeline consume los eventos de cotización con el `ClaimedOutboxConsumer` genérico (`CurveLease`); inbox/outbox 1/11, sin cambio de comportamiento ni migración.**
  Rama `feature/pipeline-claimed-consumer`, tarjeta Trello `fqCIvTLf`.
- 2026-12-13 — Mergeado a `develop`, sin push: **cada persona guarda sus Colores personalizados (`colorScheme: custom` + `customColors` en `/auth/preferences`), que se conservan al cambiar de paleta.**
  Rama `feature/custom-colors-preferences`, tarjeta Trello `edw872Qx`.
- 2026-12-13 — Mergeado a `develop`, sin push: **la incapacidad por accidente de trabajo paga al menos el mínimo diario (motor `2026.12.5`); A-2, D-1 y D-5 se cerraron sin el contador.**
  Rama `fix/payroll-work-accident-floor`, tarjeta Trello `4nHtSCxZ`.
- 2026-12-13 — Mergeado a `develop`, sin push: **todo miembro hereda los Colores de la empresa: `colorScheme` por defecto `company` y `companyColors` en `/auth/preferences`; las filas `botanical` pasan a `company`.**
  Rama `feature/company-colors-preferences`, tarjeta Trello `yiAF7KBx`.
- 2026-12-13 — Mergeado a `develop`, sin push: **nadie concede un permiso que no tiene (403 nuevo y `grantable` en el catálogo de roles); antes un rol custom podía escalarse solo.**
  Rama `fix/fine-grained-permissions`, tarjeta Trello `gVKFHBu7`.
- 2026-12-13 — Mergeado a `develop`, sin push: **las fechas de RR. HH. (alta, importación, renovar, convertir, reincorporar) que caen en una quincena aprobada de la compañía dan 422 aunque el empleado no esté en ella.**
  Se pagó sin la persona y nadie se enteraba. Rama `fix/frozen-period-hr-dates`, tarjeta Trello `JtFLhn63`.
- 2026-12-12 — Mergeado a `develop`, sin push: **salen 274 `OverridePropertyName` redundantes; las claves HTTP de `errors` no cambian y una guarda impide reintroducirlos.**
  Rama `refactor/redundant-override-property-name`, tarjeta Trello `sKEMSdb7`. Snapshot de claves en `ArchitectureTests`.
- 2026-12-12 — Mergeado a `develop`, sin push: **las dos pruebas rojas de `develop` esperan el 401 de la política de respaldo; el producto no cambia.**
  Rama `fix/anon-401-integration-tests`, tarjeta Trello `CjVdx6ac`. Sólo pruebas y la regla `pruebas-y-entorno-local`.
- 2026-12-12 — Mergeado a `develop`, sin push: **la columna «Novedades» de nómina suma el valor de las horas extra; antes mostraba $0 aunque hubiera horas.**
  Rama `feature/payroll-pending`, tarjeta Trello `i2oX4rPM`. Sin migración ni cambio de campos.
- 2026-12-12 — Mergeado a `develop`, sin push: **las claves del mapa `errors` de todo 422 salen en camelCase, así el formulario marca el campo en cualquier módulo.**
  Rama `fix/errors-map-camelcase`, tarjeta Trello `yuwe8OiS`. Sin migración; desplegar primero el frontend (`PhT00ODD`).
- 2026-12-12 — Mergeado a `develop`, sin push: **`QepServiceCollectionExtensions` (6 368 líneas) se parte en un `Registration/<Modulo>Registration.cs` por módulo con sus permisos y políticas, y `AddQepPlatform` queda como orquestador de unas 215 líneas que conserva el orden de registro; los namespaces de candados de Postgres de dos claves viven en `AdvisoryLockNamespaces` y `CompanyDefaultTaxRates` pasa de 20261117 (chocaba con `CopilotAskLock`) a 20261133.**
  Rama `refactor/split-service-collection-extensions`, tarjeta Trello `90kCT8jL`. Refactor puro sin contrato ni migración; la prueba `PermissionPolicyCoverageTests` exige política a cada permiso (excepción `support.task.use`). El criterio de `*MemberDirectory` (decisión de producto) queda en tarjeta aparte.
- 2026-12-12 — Mergeado a `develop`, sin push: **cada empresa puede guardar su color de marca y de acción con `PUT /settings/appearance`, y `GET /settings` devuelve `appearance` con su etag.**
  Rama `feature/company-appearance-settings`, tarjeta Trello `VJRqM9jc`. Migración aditiva `AddTenantCompanyColors`; el frontend sigue en `jdT6uB0z`.
- 2026-12-12 — Mergeado a `develop`, sin push: **la IA procesa trabajos del modelo en carriles acotados, la poda y la purga de WMS corren por lotes sin deadlock, Shopify avanza la ventana de conciliación y aparta los pedidos que siguen fallando, la importación de clientes topa filas y tamaño descomprimido, y `PUT /customers/{id}` y `PUT /companies/{id}` exigen `If-Match` (428/412) y devuelven `version`.**
  Rama `fix/workers-robustness-rest`, tarjeta Trello `gXTzsqKn`. Migración `AddReconcileOrderFailures` (sólo crea tabla); desplegar junto con el frontend que manda `If-Match` (tarjeta `[frontend]` pendiente).
- 2026-12-12 — Mergeado a `develop`, sin push: **las exportaciones de cotizaciones y pedidos también dejan de entregar una URL prefirmada de 24 h: se guardan como archivos de Storage (`QuotationExport` y `OrderExport`, con `quotations.quotation.read` y `quotations.order.read`), el evento `quotations.export-ready.v1` lleva `fileId` en vez de `downloadUrl` y el correo y la campana enlazan a `/exports/{fileId}`; se retira `Storage:ExportUrlHours`.**
  Rama `fix/export-file-storage-permissions`, tarjeta Trello `bderHqpC`. Sin migración; desplegar junto con la ruta `/exports/:fileId` del frontend (`iocvTa5Z`); el `202` no suma `fileId`.
- 2026-12-12 — Mergeado a `develop`, sin push: **renovar, convertir a indefinido y reincorporar un contrato dan 422 `hr.contract.used_by_payroll` si alcanzan una nómina congelada, y borrar una compañía espera a los escritores de referencias con un candado de carrera (`CompanyReferenceLock`).**
  Rama `fix/orphan-references-followups`, tarjeta Trello `3LgjlTOf`. Sin migraciones; se arregló además la compilación de pruebas unitarias de Support, Quotations y Purchases que `develop` traía rota (`IHttpClientFactory` en `QCodePdfStub`).
- 2026-12-12 — Mergeado a `develop`, sin push: **el tope de la factura simplificada (400 EUR) también frena agregar, cambiar, tandas y quitar líneas de una cotización y la facturación externa de Siigo; sin cambio de códigos.**
  Rama `fix/simplified-invoice-limit-gaps`, tarjeta Trello `AzqIwsbN`. Un pedido ES en EUR sobre el tope ahora da 422 en Siigo antes del chequeo de moneda.
- 2026-12-12 — Mergeado a `develop`, sin push: **el sellado de Siigo guarda la respuesta de la DIAN con `CancellationToken.None` (como la emisión) y queda documentado y fijado con pruebas que el HTTP a Siigo se queda dentro del candado del pedido.**
  Rama `fix/siigo-stamp-token-and-lock`, tarjeta Trello `eH2910Lp`. Sin migración ni cambio de contrato; costo aceptado: una conexión ocupada hasta 30 s por llamada.
- 2026-12-12 — Mergeado a `develop`, sin push: **las exportaciones a Excel de clientes, productos, proveedores y saldos de WMS dejan de entregar una URL prefirmada de 24 h: se registran como archivos de Storage con permiso (`fileId`), y el correo y la campana enlazan a `/exports/{fileId}` del SPA; almacenamiento, plantilla y worker de correo quedan compartidos.**
  Rama `fix/export-storage-permissions`, tarjeta Trello `T8vJLaml`. Falta la ruta `/exports/:fileId` del frontend (desplegar juntos) y el mismo hueco en `ExportFileStorage` de cotizaciones y pedidos.
- 2026-12-12 — Mergeado a `develop`, sin push: **el consumidor final se resuelve por país de la empresa facturadora (`FinalConsumers.For`): CO conserva el NIT genérico, ES sale sin documento con «Factura simplificada» y tope de 400 EUR (422 `quotation|order.billing.final_consumer_over_limit` y `pos.sale.final_consumer_over_limit`), y el campo `finalConsumer` viaja en cotización, pedido y vistas previas.**
  Rama `feature/final-consumer-by-country`, tarjeta Trello `OwHfWYpY`. Migración aditiva `AddCashSessionCompanyCountry` (Pos); pendientes la tarjeta `[frontend]` `y1clFWqs` y el seguimiento `AzqIwsbN`.
- 2026-12-11 — Mergeado a `develop`, sin push: **un solo cliente de qcode-pdf en BuildingBlocks; toda falla de qcode-pdf responde 502 (cotización, soporte y etiquetas de WMS pasan de 422 a 502; sin reintentos ni cuerpo de Typst en la respuesta).**
  Rama `fix/shared-qcode-pdf-client`, tarjeta Trello `FTLRQiWL`. Sin migración; pendiente tarjeta `[frontend]` por el cambio 422→502.
- 2026-12-12 — Mergeado a `develop`, sin push: **base genérica de inbox y consumidor reclamado del outbox en `BuildingBlocks.Infrastructure.Messaging`; Storage es el primer módulo migrado, sin cambio de comportamiento ni de esquema, y una prueba de arquitectura impide nuevas copias.**
  Rama `feature/generic-inbox-outbox`, tarjeta Trello `CmzpFA0e`. Sin `SKIP LOCKED` (el ganador lo da la clave primaria); faltan las demás rebanadas, una tarjeta por módulo.
- 2026-12-12 — Mergeado a `develop`, sin push: **festivos de Colombia (`HolidayCalendar`), lectura de celdas de Excel (`ExcelCell.ReadText`, con tope de 20 en el relleno de ceros) y normalización de zona IANA (`IanaTimeZone.TryNormalize`) pasan a BuildingBlocks; el importador de ServiceContracts conserva los ceros a la izquierda de una cédula y Quotations responde 422 `order.time_zone_invalid` (antes 500) con datos de zona corruptos.**
  Rama `fix/shared-holidays-excel-iana`, tarjeta Trello `3RYiFgyy`. ClosedXML entra a `BuildingBlocks.Infrastructure` (lock files de varios módulos); `Tenant.ValidateTimeZone` cambia su mensaje con datos de zona dañados, mismo código.
- 2026-12-11 — Mergeado a `develop`, sin push: **enviar una cotización o un pedido toma un lease por documento (`quotations.document_send_leases`): un doble clic manda un solo WhatsApp (409 `quotation.send.in_progress` / `order.send.in_progress`), un fallo al guardar tras enviar responde 422 `*.send.unrecorded` en vez de `*.send.failed`, y Siigo y Compras guardan con `CancellationToken.None` lo que sigue a un efecto externo ya cumplido.**
  Rama `fix/external-effects-after-commit`, tarjeta Trello `FkqFi9Tl`. Migración aditiva `AddDocumentSendLeases`; queda para otra tarjeta el HTTP de Siigo dentro del candado del pedido y `StampSiigoInvoice`.
- 2026-12-11 — Mergeado a `develop`, sin push: **verificar el correo del comprador exige la contraseña del registro (`POST /buyer/email/verify` con `{ token, password }`; 422 `store.buyer.password_incorrect`), el consentimiento legal se graba al verificar y no al registrar, y el login se bloquea por cuenta tras 5 intentos en 15 min (429 `store.buyer.login_locked`, Valkey con respaldo en memoria).** Desplegar primero el storefront; migración aditiva `AddBuyerAccountPendingConsent`. Rama `fix/buyer-signup-hardening`, tarjeta Trello `vUEqJyLS`.
- 2026-12-11 — Mergeado a `develop`, sin push: **borrar una compañía que otros módulos nombran sin FK (quotations, store, wholesale, shopify, siigo, payroll, ai) o un empleado con registros de nómina responde 422 `companies.company.in_use` / `hr.employee.not_deletable`; terminar, convertir o desactivar un contrato dentro de un período aprobado o cerrado responde 422 `hr.contract.used_by_payroll`.**
  Rama `fix/orphan-references-on-delete`, tarjeta Trello `UGbMXQWz`. Sin migración; la carrera entre la consulta previa y el commit queda abierta en las tablas sin FK.
- 2026-12-11 — Mergeado a `develop`, sin push: **los workers de Quotations (exportaciones, vencimiento y eventos WMS) saltan al tenant en borrado, y `OrderRepository.WithAggregate` carga el pedido con `AsSplitQuery` (5 comandos en vez del producto cartesiano).**
  Rama `fix/quotations-worker-robustness`, tarjeta Trello `mMMCm4MN`; el resto de la tarjeta original vive en `gXTzsqKn`.
- 2026-12-11 — Mergeado a `develop`, sin push: **Messaging: la FK del horario de atención se traduce (borrar un horario asignado responde 422 `messaging.business_hours.in_use`, asignar a uno borrado en paralelo 412), un fallo de `pg_notify` tras el commit ya no devuelve 500 con el cambio guardado, el listener reinicia el backoff al lograr `LISTEN`, y el limitador de webhooks se parte por ruta (techo por pod de 64 a hasta 3×64).**
  Rama `fix/messaging-fk-notify-listener`, tarjeta Trello `uRx3IXEd`.
- 2026-12-11 — Mergeado a `develop`, sin push: **un fallo transitorio del proveedor de correo (timeout, red, 408, 429, 5xx) ya no pierde el correo del outbox: se reintenta con lease creciente 2/5/15 min y hasta 4 intentos; un código de verificación ya vencido no se envía.**
  Rama `fix/outbox-transient-email-retry`, tarjeta Trello `UvD0PiUW`.
- 2026-12-11 — Mergeado a `develop`, sin push: **política de respaldo `RequireAuthenticatedUser` (cookie o clave de API) más prueba que enumera `EndpointDataSource` contra una lista blanca de anónimos, y guarda que impide arrancar con `Authentication:TestSigningKey` fuera de Development e IntegrationTests; un anónimo a una ruta inexistente pasa de 404/405 a 401.**
  Rama `fix/authz-fallback-policy`, tarjeta Trello `OuubTzqa`.
- 2026-12-11 — Mergeado a `develop`, sin push: **los cuatro limitadores del formulario público de Soporte cuentan en Valkey entre pods (antes, por pod: N réplicas admitían N veces la cuota).**
  Rama `fix/support-public-limiters-shared`, tarjeta Trello `r3tzJuI4`.
- 2026-12-11 — Mergeado a `develop`, sin push: **`GET /hr/files/{fileId}` clasifica el PDF por tipo y exige su permiso (certificado médico: `hr.employee.read` + `hr.medical.read`, 403 sin ellos); un archivo que ningún registro nombra responde 404 `hr.file.not_found` en vez de firmarse.**
  Rama `fix/hr-file-permission-by-type`, tarjeta Trello `fjSOQIbR`.
- 2026-12-11 — Mergeado a `develop`, sin push: **el 500 inesperado responde un `detail` fijo en vez de `exception.Message` (filtraba texto de Npgsql, S3/R2 y qcode-pdf al cliente).**
  Rama `fix/server-error-generic-detail`, tarjeta Trello `xu5Te1k7`.
- 2026-12-11 — Mergeado a `develop`, sin push: **un 401/403/404/405 anónimo ya no escribe fila en `platform.request_failures` (cualquiera podía llenar la tabla gratis).**
  Rama `fix/request-failures-anonymous-noise`, tarjeta Trello `kvG5tIz6`.
- 2026-12-11 — Mergeado a `develop`, sin push: **borrar un producto con uso en WMS responde 409 `catalog.product.in_use` en vez de dejar huérfanos el kárdex, los saldos y los lotes.**
  Rama `feature/product-delete-wms-guard`, tarjeta Trello `7BHQIfpl`.
- 2026-12-11 — Mergeado a `develop`, sin push: **HOTFIX: la política CORS de la consola ya permite `Idempotency-Key`; sin él el navegador bloqueaba toda ruta IK desde `qep.qcode.co` (lo destapó generar estanterías).**
  Merge `14cd2328f`, rama `fix/cors-idempotency-key`, tarjeta Trello `1uFEXk6i`.
- 2026-12-11 — Mergeado a `develop`, sin push: **`platform.request_failures` y las entregas procesadas de `shopify.webhook_deliveries` se purgan a los 15 días (Ley 1581; antes crecían sin límite).**
  Rama `feature/log-retention`, tarjeta Trello `fuV7Sk3V`.
- 2026-12-11 — Mergeado a `develop`, sin push: **un `ResourceNotFoundException` (404) ya se registra en Debug y sin stack trace (EventId 4004); el `siigo.invoice.not_found` de cada pedido sin factura llenaba la consola de Warnings.** El resto de 4xx sigue en Warning
  (merge `195ac993a`, rama `fix/not-found-log-level`, sin tarjeta: pedido directo del owner).
- 2026-12-10 — Mergeado a `develop`, sin push: **eliminar una empresa ya da de baja sus WABA e Instagram en Meta y desinstala la app en Shopify antes de borrar las credenciales; un fallo del proveedor queda anotado y no la detiene. Quinta y última rebanada**
  (rama `feature/tenant-deletion-provider-offboarding`, tarjeta `lsZ6CYqK`).
- 2026-12-10 — Mergeado a `develop`, sin push: **los paquetes `Microsoft.*` 10.0.x pasan a 10.0.16, `Microsoft.Bcl.Cryptography` queda fijado y `Microsoft.OpenApi` sube a 2.13.0; NuGetAudit (GHSA-jhxf-6qff-p2jg y GHSA-47j5-f64q-w7xc) había roto el restore de toda la solución.** La imagen `aspnet` del `Dockerfile` sigue en 10.0.13
  (rama `fix/nuget-audit-dotnet-10-0-16`, sin tarjeta: bloqueaba el gate de `lsZ6CYqK`).
- 2026-12-10 — Mergeado a `develop`, sin push: **eliminar una empresa ya borra nómina, RRHH, préstamos, contratos de servicio y bodega, con su ledger, sólo durante la eliminación; ya no queda ningún módulo pendiente. Cuarta de cinco rebanadas**
  (rama `feature/tenant-deletion-payroll-wms`, tarjeta `uOI4ebIB`).
- 2026-12-09 — Mergeado a `develop`, sin push: **eliminar una empresa ya borra conversaciones, bots, IA, Shopify, integraciones, agenda, tickets y ciudades, y los webhooks y colas de una empresa en eliminación no escriben nada; tercera de cinco rebanadas**
  (rama `feature/tenant-deletion-messaging`, tarjeta `DzasN0fE`).
- 2026-12-09 — Mergeado a `develop`, sin push: **eliminar una empresa ya borra catálogo, clientes, cotizaciones, pedidos, POS, embudo, facturas de Siigo, guías de Coordinadora y tienda, y suelta el vínculo de la otra empresa sin tocar sus pedidos; segunda de cinco rebanadas**
  (rama `feature/tenant-deletion-sales`, tarjeta `GaMzg0WW`).
- 2026-12-09 — Mergeado a `develop`, sin push: **el aviso «ubicaciones fuera del plano» del asistente de WMS ya no cuenta `HANDLING` ni `GENERAL`, que el usuario no puede atar al plano**
  (rama `feature/wms-plano-fuera-del-plano-sistema`, tarjeta `jJ9vkX4q`).
- 2026-12-09 — Mergeado a `develop`, sin push: **el operador puede eliminar para siempre una empresa inactiva sin datos de negocio (vista previa, solicitud, proceso en segundo plano y reintento); primera de cinco rebanadas**
  (rama `feature/tenant-deletion-core`, tarjeta `BW5aSZsu`).
- 2026-12-08 — Mergeado a `develop`, sin push: **aceptar una invitación mayorista creando empresa ya recibe `ownerName`; el miembro owner deja de nacer sin nombre**
  (rama `feature/wholesale-owner-name`, tarjeta `EgsbSiuQ`).
- 2026-12-08 — Mergeado a `develop`, sin push: **editar una cotización o un pedido ya no cambia la tasa de impuesto guardada (como Shopify); se retira el refresco al editar**
  (rama `fix/keep-document-tax-on-edit`, tarjeta `yesjYXZx`).
- 2026-12-08 — Mergeado a `develop`, sin push: **la tabla de `/reports/orders` ya no trae ventas POS anuladas ni pedidos cancelados; cuenta lo mismo que las cards (decisión del owner)**
  (rama `fix/reporte-pedidos-sin-anulados`, tarjeta `v7IqYrLN`).
- 2026-12-08 — Mergeado a `develop`, sin push: **las pruebas usan Kiri por defecto en Windows y Docker Desktop en macOS; un motor que no responde en 20 s falla en vez de colgar el turno**
  (rama `chore/kiri-por-defecto-windows`, tarjeta `rqNjkOV8`).
- 2026-12-08 — Mergeado a `develop`, sin push: **la empresa facturadora de un distribuidor debe tener correo; sin él no puede enviar órdenes por correo**
  (rama `feature/correo-empresa-facturadora`, tarjeta `j5QileVL`).
- 2026-12-08 — Mergeado a `develop`, sin push: **una venta POS se puede anular con su caja ya cerrada, sin cambiar el arqueo** (migración aditiva)
  (rama `feature/pos-anular-caja-cerrada`, tarjeta `zQ6QVkEU`).
- 2026-12-08 — Mergeado a `develop`, sin push: **el detalle de la orden de compra devuelve la foto de cada línea (`imageUrl`, `thumbnailUrl`)**
  (rama `fix/foto-lineas-orden-compra`, tarjeta `oYyY9O2s`).
- 2026-12-08 — Mergeado a `develop`, sin push: **el alta de tenant y de workspace ya no exige `slug` y guarda el nombre del owner (`ownerName`)**
  (rama `feature/registro-slug-opcional`, tarjeta `3IVIwqGp`).
- 2026-12-08 — Mergeado a `develop`, sin push: **el catálogo de roles ya no ofrece permisos de capacidades apagadas** (y un rol que sólo tenga esos permisos no se puede asignar)
  (rama `feature/catalogo-roles-modulos`, tarjeta `bjYqBWyZ`).
- 2026-12-08 — Mergeado a `develop`, sin push: **aviso al arrancar sin `Terms:CurrentVersion`, y el token `#{…}#` del pipeline cuenta como sin versión** (antes se aceptaba como versión)
  (crear `TERMS_CURRENT_VERSION` antes de desplegar; rama `feature/terms-version-warning`, tarjeta `KEtRC6ic`).
- 2026-12-08 — Mergeado a `develop`, sin push: **editar una cotización o pedido aplica el impuesto vigente a todas las líneas y al envío** (ya no queda IVA mezclado)
  (rama `feature/current-tax-on-edit`, tarjeta `bIwnUllU`).
- 2026-12-08 — Mergeado a `develop`, sin push: **se puede eliminar un proveedor sin órdenes de compra ni vínculo** (409 `in_use` / `linked`; `canDelete` en el detalle)
  (rama `feature/delete-supplier`, tarjeta `Gj33BBsP`).
- 2026-12-08 — Mergeado a `develop`, sin push: **`itemizesTax` en las respuestas de cotización y pedido** (la pantalla ya no deduce si el documento separa IVA)
  (rama `feature/itemizes-tax-response`, tarjeta `C8XAin1z`).
- 2026-12-08 — Mergeado a `develop`, sin push: **se puede eliminar un distribuidor aceptado que nunca hizo pedidos** (409 `has_orders`; el proveedor vinculado queda sin vínculo)
  (rama `feature/delete-accepted-distributor`, tarjeta `CS10eMHs`).
- 2026-12-07 — Mergeado a `develop`, sin push: **el IVA se separa en la moneda del país de la empresa facturadora** (una empresa ES en EUR ya no sale sin IVA; cambia montos calculados)
  (rama `feature/itemize-tax-by-billing-country`, tarjeta `8Ufz08p0`).
- 2026-12-07 — Mergeado a `develop`, sin push: **España en tasas de impuesto** (`IVA` y `Retencion`, IVA precargado por país de la empresa, `taxUnitValue` en las opciones)
  (rama `feature/spain-tax-rates`, tarjeta `DKqZvgfL`).
- 2026-12-07 — Mergeado a `develop`, sin push: **el mínimo de compra se lee y guarda también con sólo `orders`**, y la fila nueva ya no pierde los montos por defecto
  (rama `feature/shared-minimum-purchase`, tarjeta `NEY2SzWd`).
- 2026-12-07 — Mergeado a `develop`, sin push: **anular un pedido anula su cotización de origen** (`Converted`/`Sent` → `Voided`); cambia datos guardados y el reparto por estado de los reportes
  (rama `feature/cancel-order-voids-quotation`, tarjeta `iKzOnmia`).
- 2026-12-07 — Mergeado a `develop`, sin push: **estrategia elegida, conjuntos y cifras del paso 9 del perfil operativo** (WMS); activar ahora exige una estrategia vigente
  (rama `feature/wms-profile-simulation-contract`, tarjeta `a7jqcrJW`).
- 2026-12-07 — Mergeado a `develop`, sin push: **`elementKinds`, `layout/station-locations` y código `MESA-NN` en el plano del WMS**; Warehouse Studio ya puede poner la mesa de trabajo sin adivinar
  (rama `feature/wms-station-locations`, tarjeta `bLecYY5T`).
- 2026-12-07 — Mergeado a `develop`, sin push: **`layout/products` y filtro por varias variantes en `layout/bins`** (WMS); el filtro «Producto» del studio deja de perder productos con más de 200 filas
  (rama `feature/wms-studio-filtro-productos`, tarjeta `UCJnsFz9`).
- 2026-12-07 — Mergeado a `develop`, sin push: **catálogos del perfil operativo del WMS con las claves y textos de la maqueta**; las restricciones de equipo y operario ahora se aplican siempre
  (rama `feature/wms-catalogos-perfil-operativo`, tarjeta `Y1tbITwQ`).
- 2026-12-07 — Mergeado a `develop`, sin push: **resumen del plano (`layout`) en el perfil operativo del WMS**; el paso 1 del asistente ya no necesita contar el plano en el navegador
  (rama `feature/wms-resumen-plano-perfil`, tarjeta `O3mBBexo`).
- 2026-12-07 — Mergeado a `develop`, sin push: **mesa de trabajo (`Station`) en el plano de la bodega** (el `PUT` crea su ubicación `Packing`; migración aditiva; habilita dibujarla en Warehouse Studio)
  (rama `feature/wms-plano-mesa-trabajo`, tarjeta `j1dovKOd`).
- 2026-12-07 — Mergeado a `develop`, sin push: **reubicación asistida por IA y analista de la bodega (WMS)**; la IA sólo propone parámetros y explica, no toca inventario. Merge `6b2ff02a5`,
  sin gate; sus unitarias, las de arquitectura y 48 de integración pasaron después sobre `f4154a928` (rama `feature/wms-reubicacion-ia`, tarjeta `Db6dkaWs`).
- 2026-12-07 — Mergeado a `develop`, sin push: **copiar los módulos de un tenant a otro desde la consola de la plataforma** (espejo: prende y apaga), merge `f4154a928`, sin gate:
  `CopyTenantModulesApiTests` no ha corrido (rama `feature/copiar-modulos-tenant`, tarjeta `fnch1xCo`).
- 2026-12-07 — Mergeado a `develop`, sin push: **rotación, recorrido y clase ABC por ubicación (WMS)** en `GET …/intelligence/bins`, para colorear
  el plano con las mismas cifras que la propuesta (rama `feature/wms-inteligencia-bins`, tarjeta `b83D2yPk`).
- 2026-12-07 — Mergeado a `develop`, sin push: **`binCount` en la vista previa del bloque de estanterías** (la pantalla dibuja las posiciones sin calcularlas; campo aditivo, sin migración)
  (rama `feature/wms-preview-bincount`, tarjeta `lIMpgNYl`).
- 2026-12-07 — Mergeado a `develop`, sin push: **el generador de estanterías puede crear la zona del bloque** (`newZone` en vez de `zoneId`, misma transacción); además corrige una prueba que dejó `develop` sin compilar
  (rama `feature/wms-zona-del-bloque`, tarjeta `4J63FNB5`).
- 2026-12-07 — Mergeado a `develop`, sin push: **escritura del plano y generador de estanterías** (`PUT /layout`, vista previa, generación idempotente y borrado de elementos; habilita el editor de Warehouse Studio);
  sin migración (rama `feature/wms-plano-bodega`, tarjeta `Lblpbjie`).
- 2026-12-07 — Mergeado a `develop`, sin push: **agregados del visor en `/layout/bins`** (conteo por estado, grupos por zona/pasillo/estantería, atención, filtros multivalor y últimos movimientos en la ficha);
  aditivo, sin migración (rama `feature/wms-visor-agregados`, tarjeta `tMGZi9oU`).
- 2026-12-07 — Mergeado a `develop`, sin push: **evento `wmsStockMoved` por el hub** (un aviso por ruta de movimiento tras el commit, para el visor «En vivo»);
  aditivo, sin migración, sin outbox ni saldos iniciales por diseño (rama `feature/wms-en-vivo-stock-moved`, tarjeta `b6TNlJdA`).
- 2026-12-07 — Mergeado a `develop`, sin push: **`media.sizeBytes` en los mensajes** (hilo, búsqueda y envíos; `null` mientras el entrante no se copia)
  para la burbuja de documento de Android; aditivo, sin migración (rama `feature/media-size-bytes`, tarjeta `daRAkvAw`).
- 2026-12-07 — Mergeado a `develop`, sin push: **`sourceNumber` en `TaskDto` y `TaskSummaryDto`** (número del pedido de salida o del documento
  de entrada de la tarea) para la app de bodega; aditivo, sin migración, a lo sumo dos lecturas por composición (rama `feature/task-source-number`, tarjeta `KlG40grX`).
- 2026-12-07 — Mergeado a `develop`, sin push: **documento del cliente (`identificationType`/`identificationNumber`) en el `customer` de la
  conversación**, para «Datos del contacto» en Android; aditivo, sin migración (rama `feature/customer-document-in-conversation`, tarjeta `gLyQTQjo`).
- 2026-12-07 — Mergeado a `develop`, sin push: **reubicación con motor de reglas (WMS)**: indicadores, propuesta determinista y aprobación que
  crea tareas `Move`; mueve saldo suelto, no placas (rama `feature/wms-reubicacion-reglas`, tarjeta `U1uPkBT2`).
- 2026-12-07 — Mergeado a `develop`, sin push: **diagnóstico y simulación de picking (WMS)**; activar un perfil con hallazgos `Blocking`
  ahora responde 422 (rama `feature/wms-diagnostico-simulacion`, tarjeta `X0SDZwDW`).
- 2026-12-07 — Mergeado a `develop`, sin push: **perfil operativo de la bodega (WMS)**, versionado y activable, con `facts` de 90 días y permisos
  `wms.intelligence.*`; habilita diagnóstico y reubicación (merge `062f2a97c`, tarjeta `B3MxGphC`).
- 2026-12-07 — Mergeado a `develop`, sin push: **el push de mensaje entrante sólo se omite si el miembro tiene una conexión activa** (`ReportVisibility` del hub, presencia activa en Valkey; una pestaña oculta ya no frena el push al celular) (rama `feature/push-presencia-activa`, tarjeta `CV4CxYM4`).
- 2026-12-07 — Mergeado a `develop`, sin push: **equipos de picking del WMS** (tipos de equipo por tenant con seis semillas y equipos por
  bodega; migración aditiva `AddPickingEquipment`; 404 propios fuera del contrato) (rama `feature/wms-equipos-picking`, tarjeta `ofmacSOE`).
- 2026-12-06 — Mergeado a `develop`, sin push: **un `PUT` de equipo que choca con su borrado en paralelo responde 412, no 500**
  (`FK_team_members_team` traducida; hallazgo de la revisión de `16VCWOo0`, rama `fix/messaging-team-fk-conflict`).
- 2026-12-06 — Mergeado a `develop`, sin push: **`activeTenants[].memberDisplayName` en la sesión** (`GET /auth/me`, `POST /auth/session` y
  login), el nombre de la persona en cada tenant para saludar en Android; aditivo, sin migración (rama `feature/auth-me-member-display-name`, tarjeta `l0DDkC50`).
- 2026-12-06 — Mergeado a `develop`, sin push: **equipos de la bandeja** (CRUD en `/messaging/teams`, permiso `messaging.team.manage`) y
  `teams[]` + `openConversations` en `GET messaging/assignees`; migración aditiva `AddTeams` (rama `feature/messaging-teams`, tarjeta `16VCWOo0`).
- 2026-12-06 — Mergeado a `develop`, sin push: **el tenant de un distribuidor nace con `catalog` escondido del menú** al aceptar la
  invitación de un mayorista; alta atómica, sin migración (rama `feature/distribuidor-oculta-productos`, tarjeta `OQjk4nVF`).
- 2026-12-06 — Mergeado a `develop`, sin push: **plano de la bodega para el visor** (`GET …/layout`, `…/layout/bins` y la ficha de una ubicación, con el estado de
  pantalla calculado en el backend; migración aditiva `AddWarehouseLayout`; rama `feature/wms-warehouse-layout`, tarjeta `5TlXk8TD`).
- 2026-12-06 — Mergeado a `develop`, sin push: **8 pruebas de integración de Wms otra vez en verde**; 7 rebobinaban migraciones y
  `DeleteExistingWarehouses` les borraba lo sembrado (rama `fix/wms-pruebas-migracion`, pedido directo del owner, sin tarjeta).
- 2026-12-05 — Mergeado a `develop`, sin push: **el chatbot responde a stickers, y a reacciones sólo si ya atendía**
  (WhatsApp; nunca arrancan un flujo): la ingesta no los encolaba (rama `fix/chatbot-emoji`, tarjeta `uFOT8PQV`).
- 2026-12-05 — Mergeado a `develop`, sin push: **el operador puede esconder `catalog` del menú de un tenant** sin apagarlo (Compras
  depende de él); `hiddenInMenu` en los GET de módulos (rama `feature/catalog-menu-visibility`, tarjeta `lWULWlin`).
- 2026-12-05 — Mergeado a `develop`, sin push: **PDF de cotización y pedido con el símbolo de la moneda en cada celda de dinero de la
  tabla**, para que una cuenta en dólares diga su moneda (rama `feature/pdf-currency-symbol-in-table`, tarjeta `LKAzJ7nH`).
- 2026-12-05 — Mergeado a `develop`, sin push: **contraentrega fase 2**, sale `shipping.cashOnDelivery` del contrato y el medio llega sólo por
  `paymentMode`; no desplegar antes del frontend `LQVSACtj` (rama `feature/payment-mode-fase-2`, tarjeta `WgV0XqIX`).
- 2026-12-05 — `paymentMode` tras juntar los dos `develop` (`da0e9cb98`): `estado.md` y el spec de la fase 1 al día, y sale
  `OrderPaymentModes.Of`, que ya nadie usaba (rama `docs/payment-mode-textos`, tarjeta `J9aRScRK`).
- 2026-12-05 — Mergeado a `develop`, sin push: **Banner de celular más liviano**: `MaxWidth` en `ImageProfile` y perfil `banner-mobile`
  (1200 de ancho, WebP 80) para `StoreMobileBanner`; perfiles existentes sin cambio (rama `feature/banner-mobile-profile`, tarjeta `zuW0wSXE`).
- 2026-12-05 — Mergeado a `develop`, sin push: **Tienda: banner de escritorio y de celular** (contrato cambia, aprobado en la necesidad);
  migración que renombra `banner_file_id`; el owner acepta 500 durante el rollout, sin corte (merge `f5db09c75`, rama `feature/banner-escritorio-celular`, tarjeta `A8Ksyx1u`).
- 2026-12-05 — Decisión del owner: **el código lo implementa siempre Sonnet 5.5**, sea cual sea la clase de la tarjeta (`.claude/flujo.md`, merge `47378a90a`).
- 2026-12-05 — Decisión del owner: **la suite completa del Mac corre a mano, sin horario** (ya no de noche; siempre antes de
  llevar `develop` a `main`), con Kiri (`-Engine Kiri`); CLAUDE.md, flujo.md y README al día (merge `6e78dc60c`, tarjeta `Z2ITgmYe`).
- 2026-12-05 — Mergeado a `develop`, sin push: **Contraentrega como medio de pago, fase 1**: `paymentMode` en los requests y en las respuestas
  de cotización y pedido, aditivo junto a `shipping.cashOnDelivery`, sin migración (rama `feature/payment-mode-fase-1`, tarjeta `J9aRScRK`).
- 2026-12-05 — Mergeado a `develop`, sin push: **Fila de pedidos: IP del navegador, tienda, envío y modo de pago**: `GET /orders` suma
  `browserIp`/`browserIpOrderCount`/`storeName`/`externalShippingTitle`/`paymentMode`, purga a 180 días y `customers/redact` borra la IP (merge `02a6e3197`, tarjeta `2rzvUhDq`).
- 2026-12-05 — Mergeado a `develop`, sin push: **Tienda: icono de la app (PWA)**: dueño de archivo `FileOwnerType.StoreIcon`, variantes
  `icon-192`/`icon-512`/`icon-180` y campo `icon`/`iconFileId` en settings y API pública; migración aditiva `AddStoreIconFileId` (merge `8f033ff96`, tarjeta `xHgsufTA`).
- 2026-12-05 — Mergeado a `develop`, sin push: **WMS país/ciudad/región en la bodega**: país ISO-2 (`CO` por defecto), ciudad de texto libre
  fuera de DIVIPOLA y región de Geography en alta/edición; migración aditiva `AddWarehouseCountry` (merge `dc4692ab2`, tarjeta `7sz2S2bq`).
- 2026-12-05 — Mergeado a `develop`, sin push: las pruebas de los scripts (`TestSelection.Tests.ps1`) corren en el Mac sin fijar
  `TEMP`, con `GetTempPath` (merge `cbd7204a3`, sin tarjeta: pedido del owner en el chat).
- 2026-12-04 — Mergeado a `develop`, sin push: **WMS serie de punta a punta**: una variante por serie entra, se mueve, se aparta, se empaca y sale
  serie por serie, con candado en el ledger; `GET /serials`; dos migraciones aditivas (rama `feature/wms-serie-punta-a-punta`, tarjeta `0tXQT3jO`).
- 2026-12-05 — Mergeado a `develop`, sin push: **Push FCM de mensaje entrante**: el celular avisa cada mensaje nuevo del cliente (asignado o lectores, no si
  atiende el bot); migración aditiva `AddConversationPushDeliveries` (merge `97e5994db`, tarjeta `M7vlb20g`).
- 2026-12-04 — Mergeado a `develop`, sin push: **Sin tope de ramas**: el perfil `.claude/flujo.md` pone `0` en ramas esperando el gate
  (`topes.ps1` nunca da lleno), por pedido del owner en el chat (merge `d3a471e78`, sin tarjeta).
- 2026-12-04 — Mergeado a `develop`, sin push: **WMS semilla inicial**: prender `wms` siembra «Principal», códigos en español y migración que borra las bodegas
  existentes de todas las empresas (autorizada por el owner) (merge `ded24a34e`, tarjeta `j1RN7r4S`).
- 2026-12-04 — Mergeado a `develop`, sin push: **`-Engine Kiri` también en el Mac**, por el socket Unix `~/.kiri/run/docker.sock`; verificado con
  el gate y Geography en Kiri (merge `59c4cbf86`, sin tarjeta: pedido del owner en el chat).
- 2026-12-04 — Mergeado a `develop`, sin push: **Pruebas en Kiri, opcional**: `test-feature.ps1` y `run-all-tests.ps1` aceptan `-Engine Kiri` (sólo
  Windows; Docker sigue por defecto, Kiri midió más lento) (rama `feature/kiri-tests`, sin tarjeta: pedido del owner en el chat).
- 2026-12-04 — Mergeado a `develop`, sin push: **Push FCM en producción**: manifiestos k8s con `Push:Provider` `fcm` y las dos variables nuevas de
  `Backend-prod`; un token sin resolver frena el arranque (rama `feature/push-fcm-prod`, tarjeta `1CNrhUgf`).
- 2026-12-04 — Mergeado a `develop`, sin push: **WMS T4b**: la placa lista en el muelle llega al bin con un solo `Putaway` y se desarma ahí, así lo recibido en
  placas deja de quedarse atascado (rama `feature/wms-t4b-putaway-placa`, tarjeta `WIx94cLf`).
- 2026-12-04 — Mergeado a `develop`, sin push: **Nómina, `inputsTotal`**: cada fila del período trae el neto de novedades (ingresos menos deducciones, también
  antes de liquidar; horas extra y recurrentes fuera, pendiente del owner) (rama `feature/payroll-inputs-total`, tarjeta `B3BOggCG`).
- 2026-12-04 — Mergeado a `develop`, sin push: **WMS T8, R-a y R-b**: lo cruzado que sobrevive al ajuste del conteo del muelle vuelve con `Putaway`, y
  `Adjust` y la cancelación esperan el `Count` pendiente (rama `fix/wms-t8-ra-rb`, tarjeta `8XyGb4Hj`).
- 2026-12-04 — Mergeado a `develop`, sin push: **WMS T8, riesgo 3**: el conteo ciego del muelle ve `Available` y `Received` juntos (un `Count` por bin) y
  devuelve lo encontrado una sola vez (rama `fix/wms-t8-riesgo-3-conteo-muelle`, tarjeta `8XyGb4Hj`).
- 2026-12-04 — Mergeado a `develop`, sin push: **WMS T4, menor 4**: un bin `Blocked` o `Counting` reportado lleno se ignora en silencio, sin novedad ni
  `Count` (decisión del owner); misma respuesta (rama `fix/wms-t4-location-full-bin-bloqueado`, tarjeta `y60Pa2Mj`).
- 2026-12-04 — Mergeado a `develop`, sin push: **WMS T3b, placas de recepción**: palet y caja en la recepción, conteo dentro de la placa, etiquetas y
  novedades con placa; migración aditiva; las series van aparte (rama `feature/wms-t3b-recepcion-unidades`, tarjeta `JzxQJud5`).
- 2026-12-04 — Mergeado a `develop`, sin push: **motor de optimización de imágenes compartido**: lo subido se guarda en WebP liviano (Meta en JPEG) y la miniatura
  pasa a WebP con pérdida; 3 pruebas de arquitectura aprobadas por el owner (rama `feature/fotos-producto-optimizadas`, tarjeta `6OsBRGpn`).
- 2026-12-04 — Mergeado a `develop`, sin push: **WMS T8, riesgos 4 y 6** del cross-docking: sin `Putaway` de lo que un faltante no encontró, alerta de espera
  sin cantidades en cero y un solo posteo al cerrar con `Adjust`; el 3 queda para el owner (rama `fix/wms-t8-riesgos-3-4-6`, tarjeta `8XyGb4Hj`).
- 2026-12-04 — Mergeado a `develop`, sin push: **WMS, productividad por día del turno**: una tarea cerrada antes de un turno de medianoche (o abierto
  temprano) cuenta en el día del turno, en el supervisor y en «Mi día»; sin contrato nuevo (rama `fix/wms-productividad-dia-turno`, tarjeta `YH7rd6K2`).
- 2026-12-04 — Mergeado a `develop`, sin push: **WMS, permiso `wms.receipt.manage`**: abrir, iniciar, confirmar y descartar una recepción son del supervisor
  y el operario sólo cuenta; sin migración, el permiso se agrega a mano al desplegar (rama `feature/wms-recepcion-permiso-supervisor`, tarjeta `v9mJTewy`).
- 2026-12-04 — Mergeado a `develop`, sin push: **WMS T6**: `hold` y `unassign` sobre una `NeedsRecovery` responden `stock_in_hand` como dice el spec,
  y no `invalid_transition` (decisión del owner: opción B; rama `fix/wms-t6-needsrecovery-stock-in-hand`, tarjeta `42X2q2Dx`).
- 2026-12-04 — Mergeado a `develop`, sin push: **WMS T8, riesgos 1, 2, 5 y 7** del cross-docking: tope del ledger, 500 de `PackShort`, muelle como estación
  y precisión de la asignación; quedan 3, 4 y 6 (rama `fix/wms-t8-riesgos`, tarjeta `8XyGb4Hj`).
- 2026-12-04 — Mergeado a `develop`, sin push: **WMS R1, menores 2 a 4** quedan como riesgo aceptado (decisión del owner) y `.claude/rules/wms.md`
  anota el `DiscardPendingChanges` de los observadores del hub (rama `docs/wms-r1-riesgos-aceptados`, tarjeta `mY3zIw5J`).
- 2026-12-04 — Mergeado a `develop`, sin push: **WMS R2**: se retira `POST /tasks/{id}/heartbeat` (404), su comando y `WarehouseTask.Heartbeat`; el
  reclamo vive sólo del hub (rama `fix/wms-r2-retirar-heartbeat`, tarjeta `bcnFhR1t`).
- 2026-12-04 — Mergeado a `develop`, sin push: **WMS T4, menores 1 a 3**: el recálculo de putaway excluye los bins reportados llenos, apagar la
  recepción y abrir un documento se serializan con un candado de tenant, y las sugerencias se leen en una consulta; sin contrato nuevo (rama `fix/wms-t4-menores`, tarjeta `y60Pa2Mj`).
- 2026-12-04 — Mergeado a `develop`, sin push: **WMS R1, menores 1 y 5**: el log del latido sólo cuenta los exitosos (lo mide R2) y un observador
  de conexión que falla ya no filtra sus cambios al otro; sin contrato nuevo (rama `fix/wms-reclamo-menores`, tarjeta `mY3zIw5J`).
- 2026-12-03 — Mergeado a `develop`, sin push: **Compras confirma al enviar** (ajuste por tenant `purchases.settings`, permiso `purchases.settings.manage`; sólo proveedores externos, apagado por defecto)
  (rama `feature/compras-confirmar-al-enviar`, tarjeta Trello de la rama).
- 2026-12-03 — Mergeado a `develop`, sin push: **plantilla de carga inicial de WMS con «Instrucciones» y «Ubicaciones»** («Saldos» primera,
  vacía y con nota por columna; ubicaciones activas que almacenan); sin contrato nuevo (rama `feature/wms-plantilla-carga-inicial`, tarjeta `2Kd3mU2M`).
- 2026-12-03 — Mergeado a `develop`, sin push: **integración con Coordinadora** (guías, cotización, rastreo; módulo apagado por defecto), con 12
  pruebas de integración nuevas; migraciones aditivas (rama `feature/integracion-coordinadora`, tarjeta `PvgVP208`).
- 2026-12-03 — Decisión del owner: **la regla de migraciones aplica al `Up`**; el `Down` puede traer `DROP` y `DELETE` porque sólo corre
  en un rollback manual (`CLAUDE.md` § Reglas duras, rama `docs/regla-migraciones-down`).
- 2026-12-03 — Mergeado a `develop`, sin push: **`thumbnailUrl` en el POS y en el catálogo del mayorista** (miniatura de 320 px o `null`);
  sin migración (rama `feature/miniaturas-pos-mayorista`, tarjeta `MnTgetXo`).
- 2026-12-03 — Mergeado a `develop`, sin push: **vacaciones compensadas y pago de cesantías e intereses** (motor `2026.12.4`, 36 columnas en
  «Resumen»); migración aditiva `AddVacationKind` (rama `feature/payroll-vacaciones-cesantias`, tarjeta `2xFukRWp`).
- 2026-12-03 — Mergeado a `develop`, sin push: **el preview de una ausencia recibe `absenceId` al editar** (no cuenta dos veces la guardada;
  404 si no es del empleado); sin migración (rama `feature/payroll-ausencias-preview-edicion`, tarjeta `U2sV6AKF`).
- 2026-12-03 — Mergeado a `develop`, sin push: **ausencias R3** (tope por día de la base, no borrar empleados con ausencias, primera carga de
  una clave legal sin 409); sin migración (rama `feature/payroll-ausencias-r3`, tarjeta `M64rX2hG`).
- 2026-12-03 — Mergeado a `develop`, sin push: **miniatura de producto en listados y líneas** (`thumbnailUrl`, `productThumbnailUrl`); sin
  migración (rama `feature/miniaturas-producto`, tarjeta `5522Naqx`).
- 2026-12-03 — Mergeado a `develop`, sin push: **el agente de IA dice por qué no retomó una conversación** y queda en el historial; campo nuevo
  `agentDeleted`, sin migración (rama `fix/ai-falla-sin-codigo`, tarjeta `Bx8aetg7`).
- 2026-12-03 — Mergeado a `develop`, sin push: **cronología de cotización y pedido agrupada por guardado**; `details` en varias líneas, sin migración
  (rama `feature/cronologia-agrupada`, tarjeta `xhmOloIx`).
- 2026-12-03 — Mergeado a `develop`, sin push: **nómina, ausencias R2** (el motor paga incapacidad común, accidente y licencia remunerada); motor
  `2026.12.3`, dos migraciones aditivas, porcentajes por consola tras el rollout (rama `feature/payroll-ausencias-r2`, tarjeta `zhlQpwV5`).
- 2026-12-03 — Mergeado a `develop`, sin push: **nómina, días de vacaciones sobre lo que cubre el contrato** (antes daba días trabajados negativos o de más);
  motor `2026.12.2`, reliquidar los Liquidados afectados (rama `fix/payroll-dias-vacaciones-contrato`, tarjeta `b7aafozN`).
- 2026-12-03 — Mergeado a `develop`, sin push: **un JPEG dañado ya no lanza `NullReferenceException`** en el compresor de mensajería ni en
  Storage; se trata como imagen inválida (rama `fix/messaging-jpeg-danado`, tarjeta `mcHLyuuh`).
- 2026-12-03 — Mergeado a `develop`, sin push: **nómina, ausencias R1** (registro, días, prórrogas y freno de liquidación); migración aditiva.
  No se despliega sin el primer tipo de R2 (rama `feature/payroll-ausencias`, tarjeta `zhlQpwV5`).
- 2026-12-03 — Mergeado a `develop`, sin push: **reporte de mensajería `summary` más rápido**, con índice nuevo y candado de arranque que
  sondea; la migración no toca datos (rama `fix/reporte-mensajeria-summary-lento`, tarjeta `DXMhoHyY`).
- 2026-12-03 — Mergeado a `develop`, sin push: **nómina, frecuencia de los conceptos recurrentes y nota por empleado y quincena**; migración
  aditiva (rama `feature/payroll-frecuencia-nota`, tarjeta `YwKCLis0`).
- 2026-12-03 — Mergeado a `develop`, sin push: **textos automáticos de Soporte (apertura con PIN y aviso de encuesta) ya no cuentan como
  respuesta humana** en los dos reportes de mensajería; marca en `messages.details` y migración de datos que marca lo ya guardado (rama
  `feature/reportes-textos-automaticos-soporte`, tarjeta `as2US1vM`).
- 2026-12-02 — Mergeado a `develop`, sin push: **pruebas de Valkey intermitentes**: tope de 100 ms con carga y reloj de Docker que salta
  ~18,8 s; sólo pruebas (rama `fix/tests-valkey-intermitentes`, tarjeta `ceR0u6VL`).
- 2026-12-02 — Mergeado a `develop`, sin push: **WMS, productividad de los operarios para el supervisor**, con permiso nuevo y consultas
  auditadas (rama `feature/wms-productividad-supervisor`, tarjeta `RMW035rv`).
- 2026-12-02 — Mergeado a `develop`, sin push: **nómina, sale «Día Familia Aux Transporte» del catálogo de fábrica** (43 conceptos), porque el
  owner dice que el día de la familia ya no aplica (rama `fix/payroll-sin-dia-familia`, tarjeta `912zFsvs`).
- 2026-12-02 — Mergeado a `develop`, sin push: **nómina, catálogo de conceptos de fábrica** (44, con 32 nuevos en código y sin migración)
  (rama `feature/payroll-catalogo-conceptos`, tarjeta `912zFsvs`).
- 2026-12-02 — Mergeado a `develop`, sin push: **nómina, ingresos ocasionales y marca «Ya pagado»**; lo ocasional no entra en el IBC, la ARL ni
  el 40 % (rama `feature/payroll-ocasionales`, tarjeta `aMuVTujS`).
- 2026-12-02 — Mergeado a `develop`, sin push: **crear un workspace desde la sesión**, con interruptor por tenant en la consola de operador y
  quien lo crea como dueño y único miembro (rama `feature/tenancy-crear-workspace`, tarjeta `ilM5iNZr`).
- 2026-12-02 — Mergeado a `develop`, sin push: **regla IMPORTANTE, una migración nunca borra datos** y se alerta al owner (`CLAUDE.md`
  § Reglas duras, rama `docs/regla-migraciones`, sin tarjeta: pedido del owner en el chat).
- 2026-12-02 — Mergeado a `develop`, sin push: **vuelve `RollingUpdate`**, por decisión del owner: no hay WMS en uso en producción
  (rama `docs/migraciones-no-borran-datos`, sin tarjeta: pedido del owner en el chat).
- 2026-12-02 — Mergeado a `develop`, sin push: **manifiestos del próximo despliegue**, `Recreate` por el corte de WMS T6 y T7 y
  `Wms__InventoryEvents__StartAt`, sin el cual la API no arranca (rama `chore/despliegue-con-corte`, sin tarjeta: pedido del owner en el chat).
