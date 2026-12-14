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
Color de marca y Color de acción que una **Empresa** define para su backoffice y que heredan sus usuarios.

**Colores personalizados** (`customColors`):
Color de marca y Color de acción que un usuario elige para sí en una **Empresa**, en lugar de los Colores de la empresa.

**Compañía** (`Company`):
Persona jurídica que factura y paga dentro de una **Empresa**.

**Complemento de incapacidad**:
Lo que la empresa paga por encima del auxilio legal de incapacidad.
_Evitar:_ bono de incapacidad.

**Contra entrega** (`CashOnDelivery`):
Método de pago en que se paga al recibir; sólo con envío a domicilio. Es un método de pago, no de envío.

**Cuenta pagadora** (`PayingAccount`):
Cuenta de la **Compañía** de la que sale el dinero.

**Eliminación de empresa** (`TenantDeletion`):
Borrado irreversible de una **Empresa**, distinto de inactivarla.

**Empresa** (`Tenant`):
Espacio de trabajo con sus propios datos y usuarios.

**Envío a domicilio** (`HomeDelivery`):
Método de envío en que el pedido va a la dirección del comprador y cobra el **Precio fijo del envío**.

**Método de pago**:
Cómo paga el comprador un pedido de la tienda: **Contra entrega**, **Transferencia** o **Pago en tienda**.

**Precio fijo del envío** (`shippingPrice`):
Valor por moneda de la tienda que suma el envío a domicilio, IVA incluido con la tasa de IVA del flete del tenant; 0 es envío gratis.

**Secuencia de lote** (`BatchSequence`):
Carácter que distingue los envíos de un mismo día.

**Transferencia** (`Transfer`):
Método de pago en que el comprador paga a la cuenta de la moneda del pedido (`StoreCurrency.BillingAccount`).
