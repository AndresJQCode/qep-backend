# Reenvío idempotente de la tarea de estimación tras el desenlace

Tarjeta 513 (Deuda de 512). Evidencia: ninguna.

## 1. Qué y por qué

Con `support` apagado, cambiar el estimador desenlaza la tarea de estimación. Si luego `support` se prende y se reenvía
`POST /projects/quotations/{id}/tasks` con el `clientRequestId` original, `CreateProjectQuotationTaskHandler` responde por la
ruta `Repeated` y vuelve a enlazar la tarea vieja. Hay que decidir el comportamiento y fijarlo con una prueba de integración y
con la regla del módulo.
Criterio de aceptación: una prueba de integración fija el comportamiento elegido para el reenvío con el mismo `clientRequestId`
tras el desenlace, y `.claude/rules/quotations-pos-catalog.md` lo dice. Prototipo: no aplica. Necesidad: https://trello.com/c/UvP1xZpE.

## 2. Diseño

**Decisión: el reenvío vuelve a enlazar** (comportamiento de hoy; no cambia código de producción).
- D-2 (rebanada 3) ya exige que una tarea creada por la clave pero sin enlazar (el guardado falló después de crearla en Soporte) se
  enlace al reintentar. Desde la cotización, «sin enlazar por un fallo» y «sin enlazar por 512» son el mismo estado: distinguirlos
  pide una columna nueva (migración) y cambia el contrato de la rebanada 3.
- Alternativa descartada: devolver la tarea sin enlazar. Rompe la recuperación de D-2 y exige estado nuevo. No vale el costo.
- El reenvío es una petición explícita de un gestor con `projects.manage`, con `support` prendido; las guardas de `Repeated`
  (de estimación, no terminada, responsable elegible) siguen aplicando, y el estimador pasa a ser su responsable de ahora.

## 3. Código a imitar

`AfterChangingTheEstimatorWithSupportOffTheOldTaskNoLongerMovesIt` y `WithSupportOffTheLeadChangesTheEstimatorOfAQuotationWithAnEstimationTask`
en `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationTasksApiTests.cs`; `RepeatingTheEstimationTaskRequestAnswersTheSameTask`.

## 4. Reglas del repo que aplican

`.claude/rules/quotations-pos-catalog.md` (párrafo del estimador, líneas ~197-217): se añade lo decidido ahí.

## 5. Archivos

- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationTasksApiTests.cs`: prueba nueva.
- `.claude/rules/quotations-pos-catalog.md`: regla.

## 6. Pasos

1. Prueba `ResendingTheEstimationRequestAfterTheUnlinkRelinksTheTaskWithItsCurrentAssignee`: crea tarea de estimación con
   `clientRequestId` K (support prendido); apaga support, cambia el estimador por la cabecera (desenlaza); prende support;
   reenvía el POST con K. Afirma 200/201 con la misma tarea `id`, `isEstimation` true, y que la cotización vuelve a traer
   `estimationTaskId` igual a esa tarea y el estimador es el responsable actual de la tarea. Debe pasar sin tocar producción
   (si falla, el comportamiento real difiere: repórtalo con `Plan no aplica`). RED: la prueba no existe; GREEN: existe y pasa.
2. Regla: en el párrafo del estimador, tras «la tarea vieja queda suelta…», añade que reenviar el POST con el `clientRequestId`
   original la vuelve a enlazar (D-2) y por qué se eligió así; nombra la prueba nueva en la lista de pruebas que lo amarran.

## 7. Atajos prohibidos

Cambiar el handler; borrar o relajar pruebas existentes; añadir columnas o migraciones.

## 8. Criterio del implementador

Nombres privados de helpers, forma de armar el escenario reutilizando los de las pruebas vecinas.
