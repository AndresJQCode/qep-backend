# Nómina: piso del mínimo diario en accidente de trabajo y cierre de las consultas al contador — diseño

Fecha: 2026-12-13. Rama: `fix/payroll-work-accident-floor` (base `develop` b14ca1e8e). Repo: `qep-backend`.
Tarjeta: <https://trello.com/c/4nHtSCxZ>.

## 1. Qué y por qué

Copia literal del owner, por chat, al revisar los pendientes de nómina:

> no creo que deba revisar el contador si las leyes contables y reglas ya están en internet

Y a la propuesta de implementar el piso de A-4, verificar D-1 con fuentes y cerrar A-2, D-1 y D-5: «Si».

Cuatro puntos esperaban al contador. Con las fuentes públicas se cierran así:

| Punto | Origen | Cierre |
|---|---|---|
| **A-4** · piso del mínimo en `WorkAccident` | `2026-12-03-payroll-ausencias-design.md` (R-4, A-4) | **Cambia el código:** el valor de un día no baja de SMMLV ÷ 30 |
| **A-2** · aporte negativo de `PaidLeave` en la segunda quincena | mismo spec («Revisión de R2», A-2) | Se queda como está (owner, 2026-12-03): el mes cierra |
| **D-1** · lo ocasional fuera del total del 40 % | `2026-12-02-payroll-ocasionales-design.md` | Se queda como está, con dos fuentes (ver § 3) |
| **D-5** · revisión del catálogo por el contador | `2026-12-02-payroll-catalogo-conceptos-design.md` | Se acepta el catálogo como está |

## 2. A-4: el piso

**Fuentes.** Ley 776/2002 art. 3: el subsidio por incapacidad temporal de origen laboral es el 100 % del salario base de
cotización ([texto](https://www.cancilleria.gov.co/sites/default/files/Normograma/docs/pdf/ley_0776_2002.pdf)). Material de la
Corte Suprema de Justicia (conversatorio 2021), sobre la Sentencia C-543 de 2007: en origen laboral, el valor de un día de
incapacidad no puede ser inferior a un salario mínimo diario, por el mínimo vital
([documento](https://cortesuprema.gov.co/corte/wp-content/uploads/relatorias/la/Conversatorio/2021/FR%20conferencia.pdf)).

**Hoy.** `AbsencePayRule.Value` paga `WorkAccident` como `PreviousMonthIbc × días ÷ PreviousMonthDays`, sin piso. `GeneralIllness`
ya topa por abajo cada tramo con `SMMLV × días ÷ 30`.

**Regla.** `WorkAccident` paga `max(PreviousMonthIbc × días ÷ PreviousMonthDays, SMMLV × días ÷ 30)`, con el mismo cálculo sin
redondear y una sola división que usa `GeneralIllness`. El rastro de la línea lleva el SMMLV y la nota del piso, como hace la
incapacidad general (los dos los muestran siempre, se aplique o no).

Criterios de aceptación:

- **CA-1.** Un accidente de trabajo cuya base por día queda bajo SMMLV ÷ 30 paga SMMLV × días ÷ 30. Ejemplo: IBC del mes anterior
  1.200.000 en 30 días (por ejemplo, un tiempo parcial), SMMLV 1.750.905, 10 días → 583.635 (hoy 400.000).
- **CA-2.** Uno cuya base por día queda por encima del piso no cambia (por ejemplo, IBC 3.000.000, 10 días → 1.000.000).
- **CA-3.** La previsualización de la ausencia y la liquidación dan el mismo valor: las dos salen de `AbsencePayRule`.
- **CA-4.** Sube `PayrollEngine.Version` (R-26). Las pruebas de oro que no tienen un accidente bajo el piso siguen iguales.
- **CA-5.** Sin migración, sin rutas, campos, permisos ni códigos de error nuevos.

**Consecuencia en el IBC.** El IBC de los días de ausencia es el valor pagado (D. 780/2016 art. 3.2.1.10, ya implementado):
el piso también lo sube. Es la norma, no una regla nueva.

**Riesgo.** Un Liquidado con el motor anterior no se desactualiza solo (la versión no entra en la huella). Antes de aprobar,
reliquidar las quincenas con un accidente de trabajo cuyo valor por día quedó bajo SMMLV ÷ 30.

## 3. D-1: verificación

La decisión ya se apoyaba en la UGPP, radicado 2024112000153911 (2024-01-24), que deja fuera del total los pagos que no son
salario por ley. Se suma la Sentencia de Unificación del Consejo de Estado de 2021 (05001233300020160249601): el límite del 40 %
aplica a los pagos que las partes excluyen del salario por acuerdo, no a los que la ley ya excluye
([texto](https://www.alcaldiabogota.gov.co/sisjur/normas/Norma1.jsp?i=188560&dt=S)). La bonificación ocasional por mera
liberalidad no es salario por ley (CST art. 128). Las dos fuentes van en el mismo sentido que la decisión. El riesgo que ya anota el
spec de ocasionales sigue: si el pago es habitual, deja de ser ocasional, y QEP no lo valida.

## 4. Lo que no entra

Los tipos de ausencia que siguen bloqueados (`Maternity`, `Paternity`, `UnpaidLeave`, `GeneralIllness` desde el día 181 y el
complemento al 100 %) quedan como están, por decisión del owner (2026-12-13: «1 dejémoslo así»).
