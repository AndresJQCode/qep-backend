# Runbook: despliegue con corte de `develop` a `main` (módulo Invoicing)

Lo ejecuta el owner. Los comandos de `kubectl` van en WSL (bash) y los de `git` en PowerShell. Se corren uno por uno, comparando
el resultado con lo esperado.

**Por qué con corte.** Las migraciones agregan el módulo `invoicing` a los tenants con Siigo y mueven las facturas de `siigo` a
`invoicing`. La versión vieja no lee ninguna de las dos cosas. Por eso no puede quedar ningún pod viejo atendiendo mientras el
nuevo migra. Las demás migraciones nuevas (28 en total entre `d8fe6aed6` y `214e5bf74`) son aditivas y ninguna borra datos.

**Archivos:**

- [`2026-12-21-corte-invoicing-conteos.sql`](2026-12-21-corte-invoicing-conteos.sql): sólo lectura, para antes y después.
- [`2026-12-21-corte-invoicing-rollback.sql`](2026-12-21-corte-invoicing-rollback.sql): **sin ensayar** (ver paso 0).

## 0. Requisitos (días u horas antes)

No sigas si falta alguno:

- [ ] Suite completa en verde y árbol limpio sobre el commit exacto que vas a subir (`TestResults\report.md`).
- [ ] Ensayo con una copia de los datos reales: arrancar la versión nueva, comparar conteos, correr el rollback, arrancar la
      versión vieja y volver a arrancar la nueva. Anota cuánto tardó la migración (log 4109): la sonda de arranque da 180 s.
- [ ] Si `develop` avanzó después de `214e5bf74`, revisar los `Up` nuevos.
- [ ] Frontend de `develop` listo para salir después del backend.

## 1. Preparar la terminal (WSL)

El contexto tiene que ser el del clúster de QEP:

```bash
kubectl config current-context
```

Entra a la carpeta donde están los dos `.sql` (los comandos les quitan los saltos de línea de Windows con `tr`):

```bash
cd /mnt/c/Users/andre/OneDrive/Documentos2/repositories/QCode/templates/qep/qep-backend/docs/runbooks
```

Busca el pod primario de Postgres y el nombre de la base de QEP:

```bash
PG=$(kubectl -n database get cluster pg-platform -o jsonpath='{.status.currentPrimary}'); echo "$PG"
```

```bash
kubectl -n database exec "$PG" -c postgres -- psql -U postgres -l
```

Pon aquí el nombre que viste en la lista:

```bash
DB=<base_de_qep>
```

Guarda la imagen que corre hoy. **Es la que usa el rollback:**

```bash
kubectl -n prod-qep-backend get deployment/qep-backend -o jsonpath='{.spec.template.spec.containers[0].image}' | tee ~/qep-imagen-anterior.txt
```

## 2. Primera comprobación, con la versión vieja arriba

Avisa que no se facture y corre los conteos:

```bash
tr -d '\r' < 2026-12-21-corte-invoicing-conteos.sql | kubectl -n database exec -i "$PG" -c postgres -- psql -U postgres -d "$DB"
```

**Esperado:** «Facturas en el esquema siigo» y las dos líneas `guarda` en 0.

- Si hay **ítems de tanda abiertos**, espera a que el worker los termine y repite.
- Si hay **facturas con envío sin registrar**, detente: no se arregla esperando.

## 3. Bajar el backend

Se baja **antes del push**. La etapa Deploy arranca sola cuando termina Build, y así no hay que ganarle la carrera. El costo es
que el servicio queda abajo también mientras se construye la imagen.

```bash
kubectl -n prod-qep-backend scale deployment/qep-backend --replicas=0
```

```bash
kubectl -n prod-qep-backend wait --for=delete pod -l app=qep-backend --timeout=120s
```

```bash
kubectl -n prod-qep-backend get pods -l app=qep-backend
```

**Esperado:** `No resources found`. Anota la hora del corte en UTC, que la pide el rollback:

```bash
date -u +%Y-%m-%dT%H:%M:%SZ | tee ~/qep-corte.txt
```

## 4. Segunda comprobación y respaldo, con el backend abajo

Repite los conteos y guárdalos:

```bash
tr -d '\r' < 2026-12-21-corte-invoicing-conteos.sql | kubectl -n database exec -i "$PG" -c postgres -- psql -U postgres -d "$DB" | tee ~/qep-conteos-antes.txt
```

**Si alguna `guarda` no da 0, no hagas push.** Vuelve a subir la versión vieja para que termine y empieza de nuevo en el paso 2:

```bash
kubectl -n prod-qep-backend scale deployment/qep-backend --replicas=1
```

Con las guardas en 0, saca el respaldo. Contiene datos de clientes: guárdalo fuera del repo y de OneDrive, y bórralo cuando ya no
haga falta.

```bash
(umask 077; kubectl -n database exec "$PG" -c postgres -- pg_dump -U postgres -Fc "$DB" > ~/qep-antes-del-corte.dump); echo "salida: $?"
```

```bash
ls -lh ~/qep-antes-del-corte.dump && kubectl -n database exec -i "$PG" -c postgres -- pg_restore -l < ~/qep-antes-del-corte.dump | grep -c 'TABLE DATA'
```

**Esperado:** `salida: 0`, un tamaño razonable y un número de tablas mayor que cero. Si no, no sigas.

## 5. Publicar

Lleva `develop` a `main` como lo haces siempre y sube `main`. El push dispara Build y luego Deploy.

- **Si Build falla,** no se tocó la base: sube la versión vieja con `--replicas=1` y termina ahí.
- Deploy aplica el manifiesto con `replicas: 1` y levanta el pod nuevo. **La pipeline en verde no prueba que arrancó:** no espera
  al pod.

## 6. Vigilar el arranque

```bash
kubectl -n prod-qep-backend rollout status deployment/qep-backend --timeout=10m
```

```bash
kubectl -n prod-qep-backend logs deployment/qep-backend --tail=200
```

Si el pod se reinicia, el error está en el contenedor anterior:

```bash
kubectl -n prod-qep-backend logs deployment/qep-backend --previous --tail=200
```

| Qué ves | Qué hacer |
| --- | --- |
| `successfully rolled out` y `Now listening on` | Sigue al paso 7 |
| `Hay … pedidos de tandas de facturación sin terminar` o `Hay … facturas Pending de un envío sin registrar` | Rollback (paso 9). Tenancy ya agregó `invoicing`, así que no basta con volver a la imagen vieja |
| Reinicios sin error de migración | Puede ser la sonda de 180 s. Mira `kubectl -n prod-qep-backend describe pod -l app=qep-backend` antes de decidir |

## 7. Comprobar

```bash
tr -d '\r' < 2026-12-21-corte-invoicing-conteos.sql | kubectl -n database exec -i "$PG" -c postgres -- psql -U postgres -d "$DB" | tee ~/qep-conteos-despues.txt
```

```bash
diff ~/qep-conteos-antes.txt ~/qep-conteos-despues.txt
```

**Esperado:** sólo cambian el esquema (`siigo` → `invoicing`) y `tenants con invoicing`, que queda igual a `tenants con siigo`.
Facturas, tandas, ítems y llamadas fallidas no cambian.

En la aplicación, con un tenant que use Siigo:

- [ ] Entra y ve sus módulos.
- [ ] Abre un pedido facturado, con su número y estado.
- [ ] Descarga el PDF de una factura vieja.
- [ ] Ve el historial de tandas.
- [ ] La configuración de Siigo muestra su empresa y su conexión.

**Todavía no emitas una factura nueva:** es el punto sin retorno del rollback. Emite la primera, una sola y real, cuando todo lo
anterior esté bien, y confirma en Siigo que quedó una vez.

## 8. Frontend y cierre

1. Despliega el frontend después del backend. El de `main` funciona con el backend nuevo; el de `develop` no funciona con el viejo.
2. Avisa que ya se puede facturar.
3. Revisa los logs y las llamadas fallidas a la mañana siguiente, con los primeros usuarios.

Cambios que pueden notar los clientes: los servicios quedan como «no manejan inventario», y los tenants con Mayorista activo y sin
listas de precios reciben una «Lista base» de 0 %.

## 9. Rollback

**Sólo si no se ha facturado con la versión nueva.** El script aborta si encuentra facturas o tandas posteriores al corte. En ese
caso se corrige hacia adelante, porque el código viejo no lee esas tandas.

1. Baja el backend y espera a que no queden pods, como en el paso 3 (sin cambiar la hora guardada en `~/qep-corte.txt`).
2. Corre el script. Es una sola transacción: si falla, no cambia nada.

   ```bash
   tr -d '\r' < 2026-12-21-corte-invoicing-rollback.sql | kubectl -n database exec -i "$PG" -c postgres -- psql -U postgres -d "$DB" -v corte="$(cat ~/qep-corte.txt)"
   ```

   **Esperado:** `COMMIT` y `Rollback aplicado`. Si no aparecen, no sigas.
3. Vuelve a la imagen anterior y súbela:

   ```bash
   kubectl -n prod-qep-backend set image deployment/qep-backend qep-backend="$(cat ~/qep-imagen-anterior.txt)"
   ```

   ```bash
   kubectl -n prod-qep-backend scale deployment/qep-backend --replicas=1
   ```
4. Repite los conteos y compáralos con `~/qep-conteos-antes.txt`: tienen que ser iguales.
5. Si ya habías desplegado el frontend nuevo, vuelve también al anterior.
6. `main` sigue con el código nuevo: **no hagas otro push a `main`** hasta resolver la causa, porque volvería a desplegarlo.

Qué deja el rollback: las tablas y columnas aditivas, los permisos `invoicing.*` en los roles y `invoicing.company_providers`. La
versión vieja no los usa. Si entre el rollback y el siguiente intento alguien cambia la empresa o la conexión de Siigo, hay que
revisar `company_providers`, porque esa siembra no se repite.

**Último recurso, el respaldo.** Restaurarlo pierde todo lo escrito después del corte. Se restaura en una base **nueva**, nunca
encima de la actual, y se decide con calma. El respaldo diario de CNPG cubre el clúster entero, con las bases de otras
aplicaciones: tampoco se restaura encima de `pg-platform`.
