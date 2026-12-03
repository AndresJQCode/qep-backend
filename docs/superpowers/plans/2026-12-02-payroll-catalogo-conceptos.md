# Nómina: catálogo de conceptos listo de fábrica — plan (backend)

Spec: [`2026-12-02-payroll-catalogo-conceptos-design.md`](../specs/2026-12-02-payroll-catalogo-conceptos-design.md), aprobado por el
owner el 2026-12-02 («Aprobado»; D-1 a D-5 como se recomiendan). Tarjeta: <https://trello.com/c/912zFsvs>. Rama
`feature/payroll-catalogo-conceptos`. Un implementador, un commit por tarea. Sin migración, sin permisos nuevos, sin cambios en
`tests/ArchitectureTests/`, sin tocar `PayrollEngine.Version` ni las huellas.

## Bloque 1 — Los 44 conceptos y las reglas de homónimos (Domain y Application)

- **T1 (RED, compilación):** `SystemConceptsTests` con los 44 literales (clave, UUID, nombre, tipo, constitutivo, ocasional, orden,
  `YieldsToOwn`), nombres normalizados únicos y sólo 4 ocasionales. `ConceptCatalogTests` con homónimo activo (otras tildes y
  mayúsculas), archivado, reactivado, de otro tipo y de otra empresa. `InputsImportRowParserTests` con el homónimo y «Viáticos
  ocasionales». Una huella literal de un empleado con un propio homónimo, calculada antes del cambio.
- **T2 (GREEN):** `SystemConceptKey` (claves nuevas al final), `SystemConcept.YieldsToOwn`, los 32 en `SystemConcepts.All` y las dos
  reglas en `ConceptCatalogSnapshot` (`ToDtos` omite el que cede; `FindActiveByName`: los 12 de hoy, los propios activos, los 32).
- **T3:** pruebas de hoy que cuentan 12 o ubican por posición, y las que crean un nombre que ahora choca (spec, «Pruebas de hoy que
  cambian»). No se toca ninguna aserción de montos.

## Bloque 2 — Plantilla de Excel e integración

- **T4 (RED/GREEN):** la plantilla lista sólo los conceptos del DTO que `FindActiveByName` resuelve a sí mismos
  (`InputsImportHandlers`).
- **T5:** integración: empresa nueva con 44 en orden; homónimo sembrado por el repositorio (editar, archivar, reactivar, importar,
  liquidar igual, plantilla una sola vez); 409 al crear «prestamo»; 422 al editar o archivar un id nuevo; 422 de recurrente ocasional;
  capturar y liquidar no constitutivo, ocasional y «Retención en la Fuente» sin cambiar el IBC.
- **T6:** corrida final, una vez, de las clases de integración de Payroll que tocan conceptos, capturas, importación, recurrentes,
  liquidación y configuración.

## Decisiones pendientes (V-n)

Ninguna: el spec cubrió todo lo construido. Dos precisiones de ejecución: T1 y T2 van en un solo commit (una prueba que no compila
no se commitea sola), y la plantilla de Excel (T4) se resolvió con `ConceptCatalogSnapshot.ImportableNames()`, que se prueba sin
levantar contenedores.
