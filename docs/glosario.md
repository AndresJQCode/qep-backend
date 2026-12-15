# Glosario

**Archivo plano** (`PayrollBankFile`):
Archivo de texto con el que el banco dispersa los pagos de una quincena.

**Catálogo de bancos** (`BankCatalog`):
Lista de bancos con su código de compensación.

**Color de acción** (`actionColor`):
Color de los botones principales, los enlaces y los elementos activos del backoffice.
_Evitar:_ color primario.

**Color de marca** (`brandColor`):
Color del sidebar del backoffice.

**Colores de la empresa** (`CompanyColors`):
Color de marca y Color de acción que un **Espacio de trabajo** define para su backoffice y que heredan sus usuarios.

**Colores personalizados** (`customColors`):
Color de marca y Color de acción que un usuario elige para sí en un **Espacio de trabajo**, en lugar de los Colores de la empresa.

**Complemento de incapacidad**:
Lo que la empresa paga por encima del auxilio legal de incapacidad.
_Evitar:_ bono de incapacidad.

**Contra entrega** (`CashOnDelivery`):
Método de pago en que se paga al recibir; sólo con envío a domicilio. Es un método de pago, no de envío.

**Cuenta pagadora** (`PayingAccount`):
Cuenta de la **Empresa** de la que sale el dinero.

**Eliminación de empresa** (`TenantDeletion`):
Borrado irreversible de un **Espacio de trabajo**, distinto de inactivarlo.

**Empleado** (`Employee`):
Persona con ficha en RRHH.

**Empresa** (`Company`):
Persona jurídica que factura y paga dentro de un **Espacio de trabajo**.
_Evitar:_ compañía.

**Envío a domicilio** (`HomeDelivery`):
Método de envío en que el pedido va a la dirección del comprador y cobra el **Precio fijo del envío**.

**Espacio de trabajo** (`Tenant`):
Cuenta de QEP con sus propios datos y usuarios.

**Excepción de complemento** (`topUpChoice`):
Decisión propia de una incapacidad común que reemplaza, en sus días 1 y 2, el **Complemento de incapacidad** configurado en la **Empresa**.
_Evitar:_ excepción por empleado.

**Método de envío**:
Cómo recibe el comprador un pedido de la tienda: **Envío a domicilio** o **Recoger en tienda**.

**Método de pago**:
Cómo paga el comprador un pedido de la tienda: **Contra entrega**, **Transferencia** o **Pago en tienda**.

**Pago en tienda** (`PayInStore`):
Método de pago en que se paga al recoger; sólo con recoger en tienda.

**Precio fijo del envío** (`shippingPrice`):
Valor por moneda de la tienda que suma el envío a domicilio, IVA incluido con la tasa de IVA del flete del **Espacio de trabajo**; 0 es envío gratis.

**Punto de recogida** (`pickupPoint`):
Lugar de la tienda donde se recoge un pedido (nombre, dirección, ciudad, horario, activo). El pedido guarda una copia. No es una sede de Agenda, un centro de trabajo de RR. HH. ni una bodega de WMS.

**Recoger en tienda** (`StorePickup`, `IsStorePickup`):
Método de envío en que el comprador recoge en un **Punto de recogida**, sin flete.

**Saldo de vacaciones** (`VacationBalance`):
Días hábiles que un **Empleado** tiene disponibles.

**Secuencia de lote** (`BatchSequence`):
Carácter que distingue los envíos de un mismo día.

**Solicitud** (`LeaveRequest`):
Petición de un **Empleado** de vacaciones, licencia o reporte de incapacidad, que se aprueba o rechaza.

**Soporte de la incapacidad** (`attachment`):
Archivo que respalda una **Solicitud**.

**Transferencia** (`Transfer`):
Método de pago en que el comprador paga a la cuenta de la moneda del pedido (`StoreCurrency.BillingAccount`).
