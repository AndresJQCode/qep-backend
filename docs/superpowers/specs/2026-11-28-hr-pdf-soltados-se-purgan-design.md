# RR. HH.: todo PDF que se suelta se purga de R2

Fecha: 2026-11-28. Estado: **aprobado por el owner en conversación (2026-11-28): ningún documento se conserva por ley, la purga es
inmediata y el trabajo de huérfanos corre también en producción.** Tarjeta: <https://trello.com/c/HguYDih9>.

## Por qué

Al quitar o reemplazar un PDF de RR. HH., el archivo anterior se queda en R2 para siempre. El frontend ya deja quitar el
PDF en contrato, salario, cargo y lugar, prórrogas y contratos anteriores (<https://trello.com/c/gvItqxaT>).

## Lo verificado en el código (develop `42f29f599`)

**La tarjeta quedó vieja:** el mecanismo de purga ya existe. Se construyó al eliminar registros de cargo y lugar (spec
`2026-11-26-hr-editar-eliminar-cargo-lugar-design.md`, «Referencias»; regla en `.claude/rules/rrhh.md`).

- **Cómo funciona hoy:**
  1. Hr publica `hr.employee.documents-released.v1` con `{ tenantId, fileIds }` en la misma transacción
     (`IHrDocumentReleases`, `HrDocumentReleasePublisher`).
  2. Storage lo consume (`storage.hr-document-release`) y borra el objeto de R2 sólo si `IHrDocumentReferences` dice que
     ninguna tabla de Hr lo nombra. `HrDocumentUsage` mira cinco tablas: `employment_contracts`, `salary_records`,
     `assignment_records`, `contract_renewals` y `medical_exams`.
  3. El archivo pasa por `Deleted` (marca de `HrDocumentPurge`) y queda `Purged`.
- **Por qué un fallo de R2 no rompe nada:** el evento va al outbox y se reintenta solo.
- **Quién lo publica:** sólo `RemoveAssignment`. Estos caminos sueltan un PDF y no publican nada:
  - `SetHrDocumentHandler` (`SetHrDocument.cs:25`), para quitar o reemplazar el PDF de contrato, salario, cargo y lugar,
    y prórroga;
  - `SetMedicalExamDocumentHandler` (`SetMedicalExamDocument.cs:18`);
  - `DeleteMedicalExamHandler` (`DeleteMedicalExam.cs:13`);
  - `DeleteEmployeeHandler` (`DeleteEmployee.cs:13`).
- **La purga es inmediata y sin gracia.** Lo decidió el owner para cargo y lugar.

## Diseño propuesto

1. **Los cuatro caminos de arriba publican `hr.employee.documents-released.v1`** con el `fileId` que sueltan (el anterior
   al reemplazar o quitar, todos los del examen o del empleado al borrar), con `IHrDocumentReleases` y en la misma
   transacción.
   - No borran nada por su cuenta: Storage decide con `IHrDocumentReferences`.
   - Si el mismo `fileId` sigue en otro registro (por ejemplo, un contrato convertido que hereda el PDF), no se purga.
2. **Purga inmediata,** como en cargo y lugar.
3. **Los PDF que ya quedaron huérfanos** se recogen con un trabajo de una sola vez.
   - Busca los `FileResource` de dueño `HrDocument`, en estado `Available`, que ninguna tabla de Hr nombra y que tienen
     más de 24 horas.
   - Por cada tenant publica el mismo evento con esos ids, en lotes de 100.
   - Las 24 horas evitan llevarse un PDF recién subido que todavía no se guardó en su registro.
   - Corre al arrancar si nunca corrió, como los demás backfills, y deja un `Information` con cuántos encontró.
4. **Sin cambios de contrato:** `PUT …/document` con `fileId: null` o con un `fileId` nuevo responde igual que hoy.

## Decisiones pendientes del owner

1. **¿Algún documento laboral o médico debe conservarse por obligación legal?** Por ejemplo, el examen de retiro o el
   contrato firmado. Si alguno sí, propongo que esos tipos no se puedan quitar ni reemplazar, sólo agregar una versión
   nueva. Eso es otro trabajo y no entra en este spec.
2. **¿Purga inmediata o con período de gracia?** Propongo inmediata, como en cargo y lugar. Lo que se purga no se recupera.
3. **¿El trabajo de huérfanos corre sobre lo que ya hay en producción?** Propongo que sí, con las 24 horas de margen.

## Fuera de alcance

- Historial de versiones de un PDF.
- Cambiar cómo Storage decide si un archivo se usa.

## Pruebas (TDD)

- **Unitarias:** cada uno de los cuatro handlers publica el `fileId` que suelta, y uno que no suelta nada no publica.
- **Integración, filtrada por nombre:**
  - reemplazar el PDF de un salario deja el anterior `Purged` y el nuevo `Available`;
  - quitar un PDF que otro registro todavía nombra no lo purga;
  - el trabajo de huérfanos purga uno viejo y deja uno de hace una hora.
