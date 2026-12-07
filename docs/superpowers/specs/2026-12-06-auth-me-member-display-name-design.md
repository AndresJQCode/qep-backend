# Nombre de la persona en la sesión (`memberDisplayName`)

Tarjeta: <https://trello.com/c/l0DDkC50> (viene de <https://trello.com/c/8OafRVVY>, app Android, rediseño «Brote»).

## Pedido (copia literal de la tarjeta)

> El rediseño de la app Android saluda por nombre («¡Hola, Laura!», «Buen día, Laura») y muestra la inicial del nombre. La
> sesión no trae ningún nombre, así que la app sólo puede usar el correo.
>
> Campo nuevo: `activeTenants[].memberDisplayName: string | null`, el `DisplayName` de la membresía de la persona en ese
> tenant. Nulo = la membresía no tiene nombre; la app usa el correo.

## Contrato (cambia un contrato: pide aprobación del owner)

- Rutas que devuelven `SessionResponse`: `GET /api/v1/auth/me`, `POST /api/v1/auth/session`, `POST /api/v1/auth/password/login`
  y las demás que pasan por `SessionEstablisher.DescribeAsync`. Sin permiso nuevo.
- Campo nuevo, **al final** de `ActiveTenantResponse`: `memberDisplayName: string | null`.
- Errores: ninguno nuevo. Lo demás de `SessionResponse` no cambia.

## Diseño

- `ActiveTenantSummary` (Tenancy.Application) gana `MemberDisplayName` (opcional, al final: no rompe a sus consumidores).
- `MembershipRepository.ListActiveTenantSummariesByUserAsync` lo lee de `membership.DisplayName`, en la misma consulta.
- `SessionEstablisher.ToActiveTenantResponsesAsync` lo copia a `ActiveTenantResponse`.
- Es por tenant (no un campo de la sesión): Identity no guarda nombre y la persona puede llamarse distinto en cada membresía.

## Pruebas

`AuthSessionApiTests.SessionCarriesThePersonsMembershipDisplayNameInEachTenant`: invita con nombre «Ana Pérez», inicia sesión y espera
`memberDisplayName == "Ana Pérez"` en el tenant. RED: `Actual: null`. GREEN: la clase completa (13 pruebas).
