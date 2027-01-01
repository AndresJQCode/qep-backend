# Glosario

**Alcance** (`ProjectPlanScope`):
Fases, ítems, supuestos y exclusiones de una cotización de proyecto.

**Alcance cotizado** (`QuotedScope`):
Copia inmutable, sin precios, del alcance aprobado al crear el proyecto.

**Anticipo** (`Advance`):
**Hito** que se cobra al aprobar la cotización; en **Por lo ejecutado** se descuenta de los cobros siguientes.
_Evitar:_ abono, cuota inicial.

**Archivo plano** (`PayrollBankFile`):
Archivo de texto con el que el banco dispersa los pagos de una quincena.

**Borrador de comanda** (`RoundDraft`, `round-draft`):
Lo que la IA propone a partir de la **Comanda dictada**; no está enviado ni guardado.
_Evitar:_ prepedido.

**Cancelado** (`Cancelled`):
Estado final de un **Proyecto** que no se va a terminar; conserva sus cobros y su tiempo.

**Cargo** (`Position`):
Puesto de trabajo de la empresa, que ocupan cero, una o varias personas.
_Evitar:_ puesto, rol.

**Catálogo de bancos** (`BankCatalog`):
Lista de bancos con su código de compensación.

**Cerrado** (`Closed`):
Estado final de un **Proyecto** cuyo trabajo se terminó; deja cobrable su **Hito** de cierre.

**Cobro** (`ProjectCharge`):
Lo que se le cobra al cliente de un **Proyecto** en un momento dado, antes y después de facturarlo.
_Evitar:_ cuenta de cobro.

**Color de acción** (`actionColor`):
Color de los botones principales, los enlaces y los elementos activos del backoffice.
_Evitar:_ color primario.

**Color de marca** (`brandColor`):
Color del sidebar del backoffice.

**Colores de la empresa** (`CompanyColors`):
Color de marca y Color de acción que un **Espacio de trabajo** define para su backoffice y que heredan sus usuarios.

**Colores personalizados** (`customColors`):
Color de marca y Color de acción que un usuario elige para sí en un **Espacio de trabajo**, en lugar de los Colores de la empresa.

**Columna** (`StoryColumn`):
Por hacer, En progreso, En revisión o Hecho: el estado de una historia en el tablero.

**Comanda** (`KitchenRound`):
**Platos** de una **Cuenta de mesa** enviados juntos.
_Evitar:_ orden, ronda.

**Comanda dictada** (`text`):
Lo que dice el cliente, en texto, antes de armar la **Comanda**.
_Evitar:_ pedido por voz, audio.

**Comensales** (`guestCount`):
Personas sentadas en una **Mesa**.
_Evitar:_ cubiertos.

**Complemento de incapacidad**:
Lo que la empresa paga por encima del auxilio legal de incapacidad.
_Evitar:_ bono de incapacidad.

**Consumo de horas** (`HoursStatus`):
Horas registradas dentro del alcance contra las estimadas en la cotización.

**Conteo por RFID** (`RfidCount`):
Lectura de las etiquetas de una **Estantería** para comparar lo que hay con las existencias.

**Contra entrega** (`CashOnDelivery`):
Método de pago en que se paga al recibir; sólo con envío a domicilio. Es un método de pago, no de envío.

**Corte** (`BillingCut`):
Día del mes en que las horas sin cobrar pasan a un **Cobro** en borrador.

**Costo por hora** (`HourlyCost`):
Lo que le cuesta a la empresa una hora de un **Rol** desde una fecha.
_Evitar:_ tarifa.

**Cotización de proyecto** (`Quotation` con `ProjectPlan`):
Propuesta por fases e ítems estimada en horas.
_Evitar:_ ticket de cotización.

**Criterio de aceptación** (`AcceptanceCriterion`):
Condición con casilla que una **Historia** debe cumplir.

**Cronograma** (`ProjectSchedule`):
Fechas de las **Historias** de un **Proyecto** en el tiempo.
_Evitar:_ Gantt en la interfaz

**Cronómetro** (`Timer`; en código `StoryTimer`):
Medición en curso del tiempo de una persona en una historia; uno por persona.

**Cuenta de mesa** (`TableCheck`):
Consumo abierto de una **Mesa** hasta que se cobra.
_Evitar:_ pedido, factura.

**Cuenta pagadora** (`PayingAccount`):
Cuenta de la **Empresa** de la que sale el dinero.

**Dependencia** (`StoryDependency`):
Una **Historia** que no empieza hasta que otra termina.

**Disponible** (`availableQuantity`):
Existencias propias de un producto que no están reservadas por otros pedidos.
_Evitar:_ stock, saldo.

**Elemento del salón** (`FloorElement`):
Pared, puerta, ventana, barra, columna o planta del **Salón**; no se le abre cuenta.

**Eliminación de empresa** (`TenantDeletion`):
Borrado irreversible de un **Espacio de trabajo**, distinto de inactivarlo.

**Empleado** (`Employee`):
Persona con ficha en RRHH.

**Empresa** (`Company`):
Persona jurídica que factura y paga dentro de un **Espacio de trabajo**.
_Evitar:_ compañía.

**Entrega de fase** (`PhaseDelivery`):
Aceptación del cliente de una **Fase** terminada; deja cobrable su **Hito**.

**Envío a domicilio** (`HomeDelivery`):
Método de envío en que el pedido va a la dirección del comprador y cobra el **Precio fijo del envío**.

**Enlace de aprobación** (`ProjectApprovalLink`):
Dirección secreta con que el cliente lee la versión que se le envió y la responde: la aprueba, pide cambios o la rechaza.

**Épica** (`ProjectEpic`):
Grupo de historias del tablero; nace de una fase o se crea en el proyecto.

**Equipo del proyecto** (`ProjectTeam`):
Personas de un **Proyecto** con el **Rol** que cumplen en él.

**Espacio de trabajo** (`Tenant`):
Cuenta de QEP con sus propios datos y usuarios.

**Estantería** (`Rack`):
Mueble de la bodega con niveles, y cada nivel con **Slots**.

**Estimador** (`Estimator`):
Quien arma el alcance y las horas de una cotización de proyecto, sin ver precios.

**Etiqueta** (`Tag`):
Marca con nombre y color del catálogo del espacio de trabajo que se asigna a los clientes para agruparlos.
_Evitar:_ tag.

**Excepción de complemento** (`topUpChoice`):
Decisión propia de una incapacidad común que reemplaza, en sus días 1 y 2, el **Complemento de incapacidad** configurado en la **Empresa**.
_Evitar:_ excepción por empleado.

**Facturación electrónica** (`Invoicing`):
Emisión y seguimiento de las facturas legales de pedidos y de **Cobros** de proyectos.

**Fase** (`ProjectPlanPhase`) e **Ítem** (`ProjectPlanItem`):
Etapa del alcance y cada trabajo que contiene.

**Fase opcional** (`Optional`):
La que el cliente puede aceptar o no; no suma al total.

**Fuera del alcance cotizado** (`OutOfScope`):
Marca de una historia agregada después en un proyecto que nació de una cotización.

**Historia** (`ProjectStory`):
Trabajo concreto del tablero, con clave HU-n por proyecto; nace de un ítem o se agrega.
_Evitar:_ tarea (es de Soporte).

**Hoja de vida** (`Resume`):
Documento PDF con la trayectoria laboral y académica de un **Empleado**.
_Evitar:_ currículum, CV.

**Hora no facturable** (`TimeEntry.Billable` en `false`):
Registro de tiempo que el equipo aparta del cobro; sigue en la historia y en la tabla «Horas», pero ningún cobro **Por lo ejecutado** lo reclama. Se puede volver a poner mientras ningún cobro confirmado lo cobre.
_Evitar:_ hora gratis, hora perdonada.

**Líder** (`Lead`):
Quien responde por una cotización de proyecto y le pone precio.

**Línea base** (`ScheduleBaseline`):
Copia de las fechas acordadas contra la que se mide el atraso.

**Maneja inventario** (`TracksInventory`):
Si las compras, los pedidos y el POS mueven el stock de un producto. Un servicio nunca maneja inventario.

**Mesa** (`DiningTable`):
Lugar del **Salón** donde se sientan los comensales. No es la mesa de trabajo de WMS.

**Mesero** (`Waiter`):
Miembro que atiende mesas y no cobra.
_Evitar:_ camarero.

**Método de envío**:
Cómo recibe el comprador un pedido de la tienda: **Envío a domicilio** o **Recoger en tienda**.

**Método de pago**:
Cómo paga el comprador un pedido de la tienda: **Contra entrega**, **Transferencia** o **Pago en tienda**.

**Motivo del ajuste** (`changeReason`):
Explicación del mayorista sobre una línea que cambió o quitó.
_Evitar:_ nota, observación.

**Orden de compra del cliente** (`ClientPurchaseOrder`):
Documento con que el cliente autoriza uno o varios **Cobros**.
_Evitar:_ orden de compra, a secas (es de Compras).

**Organigrama** (`OrgChart`):
Estructura de los **Cargos** según a cuál reporta cada uno.
_Evitar:_ jerarquía, estructura organizacional.

**Pago en tienda** (`PayInStore`):
Método de pago en que se paga al recoger; sólo con recoger en tienda.

**Pausado** (`Paused`):
Estado del proyecto en que no se mueven historias ni se registra tiempo.

**Plan de pagos** e **Hito** (`ProjectMilestone`):
Cobros acordados de un proyecto y cada uno de ellos.

**Plantilla de alcance** (`ScopeTemplate`):
Fases, ítems y horas reutilizables, sin precios.

**Plato** (`CheckItem`):
Producto pedido en una **Cuenta de mesa**, también una bebida.

**Plazo de soporte** (`SupportTerm`):
Días cotizados de soporte, contados desde el cierre.

**Por cotización** (`Fixed`):
Forma de cobro que sigue el **Plan de pagos**.

**Por lo ejecutado** (`Executed`):
Forma de cobro por las horas trabajadas.
_Evitar:_ por ejecutado.

**Precio fijo del envío** (`shippingPrice`):
Valor por moneda de la tienda que suma el envío a domicilio, IVA incluido con la tasa de IVA del flete del **Espacio de trabajo**; 0 es envío gratis.

**Prefactura** (`PreInvoice`):
Resumen de un **Cobro** que el cliente acepta antes de facturar; sin valor fiscal.
_Evitar:_ proforma.

**Producto del proveedor** (`SupplierProduct`):
Vínculo entre un producto propio y el que vende un **Proveedor**, con su código y su costo.
_Evitar:_ equivalencia, homologación.

**Propina** (`Tip`):
Valor voluntario que se cobra aparte de la venta: no suma a ventas ni a impuestos.
_Evitar:_ servicio.

**Proveedor** (`Supplier`):
A quien se le compra, sea un mayorista en QEP o externo.
_Evitar:_ vendedor.

**Proveedor de facturación** (`InvoicingProvider`):
Servicio externo con el que una **Empresa** emite sus facturas.
_Evitar:_ proveedor, a secas.

**Proveedor preferido** (`IsPreferred`):
**Proveedor** que se sugiere primero para un producto.
_Evitar:_ principal.

**Proyecto** (`Project`):
Trabajo que ejecuta el alcance cotizado de una cotización de proyecto aprobada, o uno en blanco.

**Proyecto en blanco** (`Project` con `QuotationId` nulo):
Proyecto sin cotización detrás, para trabajos que no pasaron por una cotización de proyecto; su cliente es obligatorio.

**Punto de recogida** (`pickupPoint`):
Lugar de la tienda donde se recoge un pedido (nombre, dirección, ciudad, horario, activo). El pedido guarda una copia. No es una sede de Agenda, un centro de trabajo de RR. HH. ni una bodega de WMS.

**Recoger en tienda** (`StorePickup`, `IsStorePickup`):
Método de envío en que el comprador recoge en un **Punto de recogida**, sin flete.

**Registro de tiempo** (`TimeEntry`):
Minutos trabajados por una persona en una historia en una fecha.

**Rentabilidad** (`Profitability`):
Diferencia entre lo facturado y cobrable de un **Proyecto** y el costo de sus horas.

**Responsable del proyecto** (`ResponsibleMemberId`):
Miembro que responde por el proyecto.

**Respuesta del cliente** (`ClientResponse`):
Lo que contesta el cliente desde el **Enlace de aprobación** sin aprobar: pide cambios o rechaza.

**Rol** (`ProjectRole`):
Perfil que trabaja en un proyecto, con su tarifa por hora.
_Evitar:_ cargo, rol de permisos.

**Saldo de vacaciones** (`VacationBalance`):
Días hábiles que un **Empleado** tiene disponibles.

**Salón** (`Floor`):
Conjunto de zonas y mesas del restaurante.

**Secuencia de lote** (`BatchSequence`):
Carácter que distingue los envíos de un mismo día.

**Slot** (`Bin`):
Puesto de un nivel de la **Estantería** donde se guarda la mercancía.

**Solicitud** (`LeaveRequest`):
Petición de un **Empleado** de vacaciones, licencia o reporte de incapacidad, que se aprueba o rechaza.

**Soporte de la incapacidad** (`attachment`):
Archivo que respalda una **Solicitud**.

**Tanda de facturación** (`InvoiceBatch`):
Grupo de pedidos que se mandan a facturar juntos.

**Tarea de estimación** (`EstimationTaskId`):
Tarea interna cuyo responsable es el estimador de la cotización.

**Tarifa** (`HourlyRate`):
Valor de venta de una hora de un **Rol**, una por moneda (la de la empresa, o la de un proyecto cotizado en otra); no se convierte entre monedas. Se distingue del **Costo por hora**, que es lo que le cuesta a la empresa.

**Tipo de servicio** (`ServiceType`):
Nombre con que se cobra un ítem, apoyado en una variante de servicio del catálogo.

**Transferencia** (`Transfer`):
Método de pago en que el comprador paga a la cuenta de la moneda del pedido (`StoreCurrency.BillingAccount`).

**Zona del salón** (`DiningZone`):
Parte del **Salón**, como terraza. No es una zona de bodega.
