# SPEC 10 — Recuperación de notificaciones atascadas

> **Status:** implementado
> **Depends on:** SPEC 02, SPEC 08, SPEC 09
> **Date:** 2026-12-27
> **Objective:** Recuperar al inicio de cada ciclo las notificaciones que superaron el tiempo máximo en `Processing`, devolviéndolas a `Pending` o pasándolas a `Failed` según los intentos restantes.

## Alcance

**Dentro:**

- Búsqueda de notificaciones expiradas al inicio de `NotificationProcessor.ProcessPendingAsync`.
- Uso de `Notification.RecoverFromTimeout`, que ya existe.
- Nuevo texto de `LastError`, que indica que el resultado del envío anterior es desconocido.
- Un `Warning` por cada notificación recuperada.
- Tests xUnit y actualización de `CLAUDE.md`.

**Fuera de alcance (para futuras specs):**

- Averiguar en el proveedor si el envío anterior llegó a salir.
- Idempotencia del envío.
- Recuperación manual o por endpoint.
- Contador de recuperadas en `ProcessingResult`.

## Modelo de datos

Esta spec no introduce estructuras, opciones ni migraciones. Usa `ProcessingTimeoutMinutes` (10), `MaxAttempts` y `BatchSize`.

Solo cambia el valor de una constante:

```csharp
// Notification
public const string ProcessingTimeoutError =
    "Processing timeout: the result of the previous send is unknown.";
```

Sustituye al texto definido en la SPEC 02.

### Reglas

| Condición | Acción | `LastError` |
| --- | --- | --- |
| Expirada y quedan intentos | `Pending`, con `NextAttemptAt` en la hora actual | `ProcessingTimeoutError` |
| Expirada y sin intentos | `Failed` | `ProcessingTimeoutError` |
| No ha expirado | No se modifica | Sin cambios |

Una notificación expira cuando está en `Processing` y `LastAttemptAt + ProcessingTimeout` es igual o anterior a la hora actual.

### Flujo

1. Seleccionar hasta `BatchSize` notificaciones expiradas, por `LastAttemptAt` ascendente y, en empate, `Id`.
2. Por cada una, si no se ha pedido el apagado: llamar a `RecoverFromTimeout`, guardar y escribir un `Warning`.
3. Continuar con la selección del lote de la SPEC 09.

Convenciones:

- La recuperación no llama al proveedor ni modifica `AttemptCount`.
- Las devueltas a `Pending` pueden entrar en el lote del mismo ciclo.
- Las recuperadas no suman en `ProcessingResult`. Si no hay nada más que enviar, el resultado es `NoWork`.
- El `Warning` incluye `NotificationId`, `AttemptCount` y el nuevo `Status`. Se escribe después de guardar.
- Un conflicto de concurrencia escribe un `Warning`, no sobrescribe la fila y sigue con la siguiente.
- Un fallo de PostgreSQL escribe un `Error` y devuelve `InfrastructureFailure`, sin reintentos y sin procesar el lote.
- Si se pide el apagado, no se recupera ninguna más.

## Plan de implementación

1. Cambiar `ProcessingTimeoutError` en `Notification.cs` y adaptar `NotificationTimeoutTests.cs`. Prueba: `dotnet test NotificationDispatcher.slnx`.
2. Añadir la recuperación al inicio de `ProcessPendingAsync`, con el log por notificación y los tests de las tres reglas. Prueba: `dotnet test NotificationDispatcher.slnx`.
3. Añadir el tratamiento de conflictos, fallos de PostgreSQL y apagado, con sus tests. Prueba: `dotnet test NotificationDispatcher.slnx`.
4. Actualizar `CLAUDE.md`: estado del proyecto y descripción de `Processing/`. Prueba: `dotnet run --project NotificationDispatcher` arranca sin errores.

## Criterios de aceptación

Tests automáticos:

- [x] Una notificación en `Processing` desde hace 9 min 59 s no se modifica.
- [x] A los 10 minutos y con un intento disponible, se recupera y se envía en el mismo ciclo, con `AttemptCount = 2`.
- [x] Si el reintento posterior termina en error temporal, queda en `Failed` con el mensaje del proveedor.
- [x] A los 10 minutos y sin intentos, queda en `Failed` y no se llama al proveedor.
- [x] En ese caso, `LastError` es `Processing timeout: the result of the previous send is unknown.`
- [x] Cada recuperación escribe un solo `Warning` con el identificador y el nuevo estado.
- [x] Si solo hay una expirada sin intentos, el resultado es `NoWork` con todos los contadores a 0.
- [x] Una expirada recuperada y enviada cuenta una sola vez, en `ProcessedCount` y en `SentCount`.
- [x] Con 3 expiradas y `BatchSize = 2`, se recuperan las 2 más antiguas.
- [x] Un conflicto al guardar una recuperación no impide recuperar la siguiente.
- [x] Un fallo al leer o guardar en la recuperación devuelve `InfrastructureFailure` y no llama al proveedor.
- [x] Si se pide el apagado durante la recuperación, las expiradas restantes no cambian.
- [x] `dotnet build NotificationDispatcher.slnx` termina sin errores ni warnings de nulabilidad.
- [x] `dotnet test NotificationDispatcher.slnx` pasa todos los tests sin base de datos.

Comprobación manual, con PostgreSQL en Docker:

- [x] Una fila en `Processing` con `attempt_count = 1` y `last_attempt_at` de hace 11 minutos termina en `Sent` con `attempt_count = 2`.
- [x] La misma fila con `attempt_count = 2` termina en `Failed`.

Revisión:

- [x] `CLAUDE.md` describe la recuperación al inicio de cada ciclo.

## Decisiones

- **Sí:** recuperar dentro del processor, al inicio del ciclo. El worker no cambia y las recuperadas se procesan enseguida.
- **No:** un componente aparte. Añadiría otra interfaz y otro resultado sin una necesidad demostrada.
- **No:** recuperar solo al arrancar. No rescataría las que se atascan con la API en marcha.
- **Sí:** reintentar de inmediato. Ya pasaron al menos 10 minutos, más que los 5 de un reintento normal.
- **No:** aplicar `RetryDelayMinutes`. Cambiaría `RecoverFromTimeout` sin una ventaja clara.
- **Sí:** reflejar las recuperadas solo en el log. `ProcessingResult` cuenta envíos, y así ninguna suma dos veces.
- **Sí:** indicar en `LastError` que el resultado es desconocido. Quien consulte la notificación sabrá que el correo pudo salir.
- **Sí:** limitar la recuperación a `BatchSize` por ciclo. Evita cargar una cantidad ilimitada de filas.
- **Sí:** aceptar envíos duplicados. Es preferible a perder notificaciones.

## Riesgos

| Riesgo | Mitigación |
| --- | --- |
| El envío anterior sí salió y el destinatario recibe el correo dos veces | Limitación aceptada: el proveedor simulado no garantiza idempotencia. |
| Una notificación `Failed` por agotar intentos pudo haberse enviado | `LastError` indica que el resultado es desconocido. |
| Se recupera una notificación cuyo envío sigue en curso en otra instancia | La SPEC 09 exige que `ProcessingTimeout` supere el presupuesto de un envío, y `xmin` evita sobrescribir. |
| Relojes desajustados entre instancias adelantan la recuperación | Los 10 minutos dejan un margen amplio frente a los 45 s de un envío. |

## Lo que **no** entra en esta spec

- Consulta al proveedor sobre envíos anteriores.
- Idempotencia del envío.
- Recuperación manual o por endpoint.
- Contador de recuperadas.

Cada uno de estos puntos, si se hace, irá en su propia spec.
