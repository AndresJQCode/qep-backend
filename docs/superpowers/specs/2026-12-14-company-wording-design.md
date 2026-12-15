# «Empresa» en vez de «compañía» en los textos del backend

Tarjeta 485 de Lulo CRM (`[backend]`). Rama `fix/company-wording`.

## 1. Qué y por qué

El owner decidió (2026-12-14) que la persona jurídica que factura (`Company`) se llama «empresa» en todos los módulos;
`Company` queda sólo en el código en inglés. Quedan 7 mensajes del backend que dicen «compañía» y llegan al usuario, y
el glosario define las dos palabras al revés (**Compañía** = `Company`, **Empresa** = `Tenant`).

Pedido literal del owner (2026-12-14): «entoncesa revisar deberiamos usar empresa para todo los módulos no compañia a no
ser  de que esté en ingles»

Contrato: no cambia. Sólo cambia el texto en español; rutas, campos, status, códigos y claves de `errors` quedan iguales.

Criterios de aceptación:

- Ninguna cadena visible al usuario dentro de `src/` dice «compañía».
- Las pruebas que comparan esos textos quedan al día.
- El glosario trae **Empresa** (`Company`) y **Espacio de trabajo** (`Tenant`) y ya no trae **Compañía**.

Fuera: comentarios del código, README, `.claude/rules/`, specs viejos, nombres propios (aseguradoras, bancos,
municipios: `BankCatalog` «NU COLOMBIA COMPAÑÍA DE FINANCIAMIENTO S.A.» y su prueba, la vereda «LA COMPAÑIA» de
`localities.json`) y todo identificador `Company`. «Colores de la empresa» y «Eliminar empresa» se quedan.

Prototipo: no aplica.
Necesidad: ninguna.
Evidencia: ninguna

## 2. Diseño

Verificado con búsqueda en `src/` y `tests/` (`compañía`, `compañías`, `compania`, mayúsculas, `.cs`, `.json`, `.resx`,
plantillas): las únicas cadenas literales con la palabra, fuera de nombres propios, son estas 7. Ninguna prueba compara
hoy esos textos (las que tocan esos caminos afirman código y clave de `errors`, no el mensaje). Las evidencias
(`ApiEvidence`) no están versionadas con estos textos.

| Archivo | Texto nuevo |
| --- | --- |
| `src/Modules/Hr/Modules.Hr.Application/EmployeeImportAnalyzer.cs:151` | «El contrato alcanza una nómina aprobada o cerrada de la empresa en la que esta persona no está; reabre el período o cambia las fechas.» |
| `src/Modules/Payroll/Modules.Payroll.Application/GenerateBankFile.cs:53` | «Revisa el número de identificación y el nombre de la empresa antes de descargar el archivo.» |
| `src/Modules/Payroll/Modules.Payroll.Application/GenerateBankFile.cs:60` | «Elige una cuenta pagadora de Bancolombia de la empresa, de máximo 11 dígitos.» |
| `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestRules.cs:138` | «Tienes contrato con más de una empresa: elige una.» |
| `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestRules.cs:141` | «No tienes contrato con esa empresa.» |
| `src/Modules/Payroll/Modules.Payroll.Application/UpdateVacationBalance.cs:86` | «El empleado no tiene contrato con esa empresa.» |
| `src/Modules/Payroll/Modules.Payroll.Application/VacationBalanceValidators.cs:14` | «Elige la empresa.» |

Cada texto se cambia donde está; no se mueve a constantes ni a recursos.

Glosario (`docs/glosario.md`, orden alfabético). Términos vigentes:

- **Empresa** (`Company`): Persona jurídica que factura y paga dentro de un **Espacio de trabajo**. _Evitar:_ compañía.
  — cambia: reemplaza a **Compañía**, y deja de nombrar al `Tenant`.
- **Espacio de trabajo** (`Tenant`): Cuenta de QEP con sus propios datos y usuarios. — nuevo.

Además, en el glosario:

- Las entradas que citan **Compañía** pasan a **Empresa**: **Cuenta pagadora** y **Excepción de complemento**.
- Las que citan **Empresa** como tenant pasan a **Espacio de trabajo**: **Colores de la empresa**, **Colores
  personalizados** y **Eliminación de empresa**. El nombre del término (la etiqueta de pantalla) se queda; sólo cambia
  la definición.
- Se borra la entrada **Compañía** y la vieja **Empresa** (`Tenant`); la nueva **Empresa** (`Company`) queda en su
  lugar alfabético y **Espacio de trabajo** entra entre **Envío a domicilio** y **Excepción de complemento**.

Descartado:

- Constantes compartidas o un `.resx` para los mensajes: el repo escribe el texto en el sitio que lanza (patrón de todo
  `Application`); sería un patrón nuevo para 7 cadenas.
- Una prueba de arquitectura que barra `src/` buscando «compañía»: tendría que distinguir comentarios y nombres propios,
  y tocar `tests/ArchitectureTests/` por una regla de redacción no compensa. Cada mensaje queda protegido por la prueba
  de su caso.
- Camino corto (cambiar los textos sin prueba): rompe el TDD obligatorio.

## 3. Código a imitar

- `tests/Modules/Payroll/Modules.Payroll.UnitTests/VacationBalanceRequestValidatorTests.cs`: validar el request con
  `new VacationBalanceRequestValidator().Validate(...)` y leer `Errors`.
- `tests/Modules/Payroll/Modules.Payroll.UnitTests/LeaveRequestRulesTests.cs`: `Assert.Throws<ValidationException>` sobre
  `LeaveRequestRules.ResolveCompany` con `InTwoCompanies()` y `With(Employee(CompanyA))`.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollApiSeeds.cs` (`CodeOf`, `HasError`): leer el problema;
  el texto de un campo está en `errors.<campo>[0]` y el de un `PayrollDomainException` sin campo en `detail`
  (`ApiExceptionHandler.DetailFor`).

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD obligatorio (RED antes que GREEN, con evidencia literal); textos en español colombiano, tuteando; no
  se traduce lo que es contrato (códigos y claves de `errors`); editar los `.cs` con la herramienta de edición, nunca con
  `Set-Content` de PowerShell (mojibake en las tildes), y revisar `git diff --cached` sin mojibake antes de commitear.
- `CLAUDE.md` § Verificación: la integración se corre filtrada por nombre de prueba; el implementador no corre el gate.
  Una corrida de integración a la vez en la máquina.
- `.claude/rules/rrhh.md` y `.claude/rules/pruebas-y-entorno-local.md` se cargan por ruta; ninguna regla suya cambia
  este trabajo.

## 5. Archivos

- `src/Modules/Hr/Modules.Hr.Application/EmployeeImportAnalyzer.cs`
- `src/Modules/Payroll/Modules.Payroll.Application/GenerateBankFile.cs`
- `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestRules.cs`
- `src/Modules/Payroll/Modules.Payroll.Application/UpdateVacationBalance.cs`
- `src/Modules/Payroll/Modules.Payroll.Application/VacationBalanceValidators.cs`
- `tests/Modules/Payroll/Modules.Payroll.UnitTests/VacationBalanceRequestValidatorTests.cs`
- `tests/Modules/Payroll/Modules.Payroll.UnitTests/LeaveRequestRulesTests.cs`
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollVacationBalanceApiTests.cs`
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollBankFileApiTests.cs`
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/HireFrozenPayrollGuardApiTests.cs`
- `docs/glosario.md`

## 6. Pasos

1. **Unitarias de Payroll** (un commit `fix(payroll): say empresa in leave and vacation balance messages`).
   - RED: en `VacationBalanceRequestValidatorTests`, `WithoutCompanyTheMessageAsksForTheEmpresa`: con `CompanyId` nulo,
     el error de `CompanyId` dice «Elige la empresa.». En `LeaveRequestRulesTests`,
     `WithContractsInTwoCompaniesTheMessageAsksToChooseAnEmpresa` (`InTwoCompanies()`, sin elegir → «Tienes contrato con
     más de una empresa: elige una.») y `ACompanyWithoutContractSaysEmpresa` (`With(Employee(CompanyA))` con otro id →
     «No tienes contrato con esa empresa.»). Corren y fallan por el texto.
   - GREEN: cambiar las tres cadenas de `VacationBalanceValidators.cs:14` y `LeaveRequestRules.cs:138` y `:141`.
2. **Integración de Payroll y la fila de importación de Hr** (un commit `fix: say empresa in bank file, vacation balance and
   import messages`).
   - RED, filtrado por nombre, contra las pruebas existentes:
     - `PayrollVacationBalanceApiTests.ACompanyWithoutContractIs422OnCompanyId`: además, `errors.companyId[0]` es «El
       empleado no tiene contrato con esa empresa.».
     - `PayrollBankFileApiTests.InvalidCompanyDataIs422`: además, `detail` es «Revisa el número de identificación y el
       nombre de la empresa antes de descargar el archivo.».
     - `PayrollBankFileApiTests.AnAccountThatIsNotPayingIs422OnItsField`: además, en la primera respuesta
       `errors.accountNumber[0]` es «Elige una cuenta pagadora de Bancolombia de la empresa, de máximo 11 dígitos.».
     - `HireFrozenPayrollGuardApiTests.ThePreviewMarksARowThatReachesAnApprovedPeriod`: además, `message` del error es
       «El contrato alcanza una nómina aprobada o cerrada de la empresa en la que esta persona no está; reabre el período o
       cambia las fechas.».
   - GREEN: cambiar `UpdateVacationBalance.cs:86`, `GenerateBankFile.cs:53` y `:60` y `EmployeeImportAnalyzer.cs:151`;
     las cuatro pruebas, filtradas, en verde.
3. **Criterio de `src/` sin «compañía»**: buscar en `src/` (`compañía`, `compañías`, mayúsculas) y comprobar que sólo
   quedan comentarios y los dos nombres propios de «Fuera». La salida va en el reporte.
4. **Glosario** (commit `docs: glossary empresa and espacio de trabajo`): los cambios de § Diseño en `docs/glosario.md`.
   Sin prueba: es documento.

Criterios: 1 → pasos 1 a 3; 2 → pasos 1 y 2; 3 → paso 4.

## 7. Atajos prohibidos

- Cambiar los textos sin la prueba roja antes (código sin prueba).
- Una prueba que compara el mensaje con la misma constante del código o lo lee del código (tautológica): el esperado es
  el literal de la tabla de § Diseño.
- Una prueba nueva que duplica una existente en vez de añadir la afirmación del mensaje a la prueba de ese caso.
- Mover los mensajes a constantes o recursos compartidos (patrón nuevo).
- Tocar comentarios, identificadores `Company`, nombres propios o códigos de error para «aprovechar».
- Correr la clase de integración completa o el gate.

## 8. Lo que queda al criterio del implementador

- Cómo leer `errors.<campo>[0]` y `detail` en las pruebas de integración (helper local o en línea), siguiendo las
  vecinas.
- Si la entrada **Precio fijo del envío** del glosario, que dice «del tenant» en minúscula, pasa a «del **Espacio de
  trabajo**». Si la cambia, lo dice en el reporte.
- Juntar los pasos 1 y 2 en un solo bloque, conservando un commit por paso.
