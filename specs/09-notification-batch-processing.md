# SPEC 09 — Procesamiento por lotes de notificaciones

> **Status:** implementado
> **Depends on:** SPEC 03, SPEC 04, SPEC 05, SPEC 07, SPEC 08
> **Date:** 2026-12-27
> **Objective:** Sustituir el `NotificationProcessor` provisional por uno que envíe las notificaciones pendientes en lotes secuenciales y guarde el resultado de cada una antes de pasar a la siguiente.

## Alcance

**Dentro:**

- Selección de un lote de hasta `BatchSize` notificaciones y envío una a una.
- Asignación del remitente e inicio del intento, guardados antes de llamar al proveedor.
- Límite de tiempo por envío.
- Política de reintentos de envío.
- Reintentos al guardar el resultado de un envío.
- Apagado ordenado, con un tiempo máximo.
- `ProcessingResult` y `ProcessingStatus`, que sustituyen al `bool` de `INotificationProcessor`.
- Concurrencia optimista con `xmin`, también en la cancelación.
- Opciones nuevas en `NotificationProcessing`, validadas al arrancar.
- Logging estructurado del lote.
- Tests xUnit y actualización de `CLAUDE.md`.

**Fuera de alcance (para futuras specs):**

- Recuperación de notificaciones atascadas en `Processing` (SPEC 10).
- Envío en paralelo dentro del lote.
- Reparto del trabajo entre varias instancias.
- Proveedor de correo real e idempotencia del envío.
- Guardar `ProviderMessageId`.
- Endpoints HTTP, métricas y health checks.

## Modelo de datos

```csharp
namespace NotificationDispatcher.Processing;

public enum ProcessingStatus { Completed, NoWork, InfrastructureFailure }

public record ProcessingResult(
    int ProcessedCount,
    int SentCount,
    int FailedCount,
    int RetryScheduledCount,
    ProcessingStatus Status);

public interface INotificationProcessor
{
    Task<ProcessingResult> ProcessPendingAsync(CancellationToken cancellationToken);
}
```

`NotificationProcessor` recibe además `IEmailSender` en el constructor.

```csharp
// Notification — pasa de privado a público, para validar también la configuración
public static bool IsValidEmail(string value);

// Notification — añadidos; NotificationConfiguration los usa en lugar de 320 y 2000
public const int SenderMaxLength = 320;
public const int LastErrorMaxLength = 2000;
```

### Configuración

Sección `NotificationProcessing` de `appsettings.json`:

| Opción | Valor | Rango válido | Estado |
| --- | --- | --- | --- |
| `BatchSize` | 50 | 1 a 500 | Nueva |
| `MaxAttempts` | 2 | 1 a 10 | Existente |
| `RetryDelayMinutes` | 5 | 1 a 1440 | Nueva |
| `ProcessingTimeoutMinutes` | 10 | 1 a 1440 | Existente |
| `SendTimeoutSeconds` | 30 | 1 a 300 | Nueva |
| `PersistenceMaxRetries` | 3 | 0 a 10 | Nueva |
| `PersistenceRetryDelaySeconds` | 5 | 1 a 60 | Nueva |
| `ShutdownTimeoutSeconds` | 60 | 1 a 600 | Nueva |
| `Sender` | `no-reply@example.com` | Email válido de hasta 320 caracteres | Existente, era `null` |
| `PollingIntervalSeconds` | 30 | 1 a 3600 | Sin cambios |

Reglas cruzadas, donde el presupuesto de un envío es `SendTimeoutSeconds + PersistenceMaxRetries × PersistenceRetryDelaySeconds` (45 s con los valores iniciales):

- `ShutdownTimeoutSeconds` debe ser mayor que el presupuesto.
- `ProcessingTimeoutMinutes`, en segundos, debe ser mayor que el presupuesto.

Si algo no se cumple, la API no arranca y lanza `OptionsValidationException`. `no-reply@example.com` es un ejemplo: cada entorno debe sustituirlo por el correo corporativo.

`AddNotificationProcessing` asigna `ShutdownTimeoutSeconds` a `HostOptions.ShutdownTimeout`. Lo lee de `IConfiguration`, para que una configuración inválida siga fallando en `StartAsync`.

### Concurrencia

- `NotificationConfiguration` añade una propiedad sombra `uint` con `IsRowVersion()`, asociada a la columna de sistema `xmin` de PostgreSQL.
- La entidad no cambia y la tabla no recibe ninguna columna nueva.
- La migración `AddNotificationConcurrencyToken` solo actualiza el modelo de EF Core.

### Flujo del lote

1. Seleccionar hasta `BatchSize` notificaciones `Pending`, con `AttemptCount < MaxAttempts` y `NextAttemptAt` en `null` o vencido. Orden: `CreatedAt` ascendente y, en empate, `Id`.
2. Si no hay ninguna, devolver `NoWork`.
3. Por cada notificación, si no se ha pedido el apagado:
   1. Llamar a `AssignSender` con el remitente configurado y a `StartProcessing`.
   2. Guardar.
   3. Llamar a `IEmailSender.SendAsync` con el límite de tiempo.
   4. Aplicar el resultado a la entidad.
   5. Guardar, con los reintentos de persistencia.
4. Devolver `Completed` con los contadores.

### Resultado del envío

| Respuesta | Quedan intentos | Acción | `LastError` |
| --- | --- | --- | --- |
| Éxito | — | `MarkAsSent` | `null` |
| `TemporaryFailure` | Sí | `ScheduleRetry` | Mensaje del proveedor |
| `TemporaryFailure` | No | `MarkAsFailed` | Mensaje del proveedor |
| `InvalidRecipient` | — | `MarkAsFailed` | Mensaje del proveedor |
| Límite de tiempo agotado (`EmailErrorType.Timeout`) | Sí / No | Como `TemporaryFailure` | `The email provider did not respond in time.` |
| Excepción inesperada | Sí / No | Como `TemporaryFailure` | `Unexpected email provider error.` |

- `NextAttemptAt` es la hora en que terminó el envío más `RetryDelayMinutes`. El lote no espera.
- El mensaje del proveedor se recorta a `LastErrorMaxLength`. Si está vacío, se usa `Unexpected email provider error.`
- El detalle de una excepción va solo al log, porque `LastError` se devuelve al consultar la notificación.

### Fallos de infraestructura

Es un fallo de infraestructura cualquier excepción al consultar o guardar, salvo `DbUpdateConcurrencyException` y la cancelación por apagado.

| Momento | Acción |
| --- | --- |
| Al leer el lote | Un `Error`. Devolver `InfrastructureFailure`. |
| Al guardar el inicio del intento | Un `Error`. No enviar. Devolver `InfrastructureFailure`. |
| Al guardar el resultado | Un `Error` por fallo. Hasta `PersistenceMaxRetries` reintentos, con `PersistenceRetryDelaySeconds` entre ellos. No repetir el envío. |
| Reintentos agotados | Suspender el lote y devolver `InfrastructureFailure`. La notificación queda en `Processing`. |

- Los contadores de `InfrastructureFailure` incluyen lo ya guardado antes del fallo.
- Los reintentos de persistencia no modifican `AttemptCount`.

### Conflictos de concurrencia

| Momento | Acción |
| --- | --- |
| Al guardar el inicio del intento | `Warning`. No enviar y seguir con la siguiente. |
| Al guardar el resultado | `Warning`. No reintentar ni sobrescribir, y seguir con la siguiente. |
| Al cancelar desde `NotificationService` | `ConflictException` (409). |

La entidad en conflicto se separa del `DbContext`, para que no afecte a los guardados siguientes. No suma en ningún contador.

### Apagado

- El token de apagado se comprueba antes de cada notificación y se pasa solo a la lectura del lote.
- El envío en curso usa únicamente su límite de tiempo. Los guardados y sus esperas no se cancelan con el apagado.
- Las notificaciones no iniciadas siguen en `Pending`, sin cambios.
- Si el apagado interrumpe el lote, se devuelve `Completed` con los contadores parciales.

### Resultado y ciclo del worker

| `Status` | Siguiente ciclo |
| --- | --- |
| `Completed` | Inmediato |
| `NoWork` | Tras `PollingInterval` |
| `InfrastructureFailure` | Tras `PollingInterval`, sin otro log del worker |

`ProcessedCount` cuenta las notificaciones con resultado guardado. Siempre es `SentCount + FailedCount + RetryScheduledCount`.

### Logging

| Nivel | Cuándo | Propiedades |
| --- | --- | --- |
| `Information` | Una vez por lote `Completed` | Los cuatro contadores |
| `Warning` | Reintento de envío programado | `NotificationId`, `AttemptCount`, `NextAttemptAt` |
| `Warning` | Conflicto de concurrencia | `NotificationId` |
| `Error` | Fallo de infraestructura | Excepción y, si existe, `NotificationId` |
| `Error` | Excepción inesperada del proveedor | Excepción y `NotificationId` |
| `Debug` | Sin trabajo | — |

Los mensajes van en inglés y con plantillas. Nunca incluyen `Recipient`, `Subject` ni `Message`.

## Plan de implementación

1. Añadir las opciones a `NotificationProcessingOptions.cs` y a `appsettings.json`. Hacer público `IsValidEmail` y añadir `SenderMaxLength` y `LastErrorMaxLength`. Prueba: `dotnet test NotificationDispatcher.slnx`.
2. Añadir a `NotificationProcessingExtensions.cs` los rangos, las reglas cruzadas y `HostOptions.ShutdownTimeout`. Ampliar `NotificationProcessingExtensionsTests.cs`, cuya configuración base necesita ahora un `Sender`. Prueba: `dotnet test NotificationDispatcher.slnx`.
3. Configurar `xmin` en `NotificationConfiguration.cs` y generar la migración `AddNotificationConcurrencyToken`. Revisar con `dotnet ef migrations script` que no altere la tabla. Prueba: `dotnet ef database update --project NotificationDispatcher`.
4. Traducir `DbUpdateConcurrencyException` a `ConflictException` en `NotificationService.CancelNotificationAsync`, con su test. Prueba: `dotnet test NotificationDispatcher.slnx`.
5. Crear `ProcessingStatus.cs` y `ProcessingResult.cs`. Cambiar `INotificationProcessor`, `NotificationWorker` y sus tests. El processor provisional devuelve `NoWork`. Prueba: `dotnet test NotificationDispatcher.slnx`.
6. Implementar en `NotificationProcessor.cs` la selección, el inicio del intento, el envío con límite de tiempo, la política de resultados y el resumen del lote. Sustituir los tests provisionales. Prueba: `dotnet test NotificationDispatcher.slnx`.
7. Añadir los fallos de infraestructura y los conflictos de concurrencia. Los tests los provocan con un `SaveChangesInterceptor`. Prueba: `dotnet test NotificationDispatcher.slnx`.
8. Añadir el apagado ordenado, con sus tests. Prueba: `dotnet test NotificationDispatcher.slnx` y `dotnet run --project NotificationDispatcher`.
9. Actualizar `CLAUDE.md`: estado del proyecto, `Processing/`, opciones, concurrencia y remitente obligatorio.

## Criterios de aceptación

Tests automáticos del lote:

- [x] Con 3 pendientes y `BatchSize = 2`, se envían las 2 más antiguas y la tercera no cambia.
- [x] Cuando se llama al proveedor, la base ya contiene `Processing`, `AttemptCount = 1`, `LastAttemptAt` y el remitente configurado.
- [x] Cuando se llama al proveedor con la segunda notificación, el resultado de la primera ya está guardado.
- [x] No se envían las que tienen `NextAttemptAt` futuro, no tienen intentos o no están en `Pending`.
- [x] Sin notificaciones, devuelve `NoWork`, con todos los contadores a 0 y sin logs por encima de `Debug`.
- [x] Un lote con un éxito, un error temporal y un destinatario inválido devuelve `Completed` y contadores 3, 1, 1 y 1.

Tests automáticos de la política de envío:

- [x] Un éxito deja `Sent`, `SentAt` con valor y `LastError` en `null`.
- [x] Un error temporal en el primer intento deja `Pending`, `LastError` con el mensaje y `NextAttemptAt` 5 minutos después.
- [x] Un error temporal en el segundo intento deja `Failed`, con `AttemptCount = 2`.
- [x] `invalid-recipient@simulated.test` deja `Failed` en el primer intento.
- [x] `fail-then-succeed@simulated.test` termina en `Sent` tras avanzar el reloj 5 minutos y ejecutar otro ciclo.
- [x] `timeout@simulated.test` se corta a los 30 s, programa un reintento y permite enviar la siguiente.
- [x] Una excepción del proveedor escribe un `Error`, programa un reintento y no aparece en `LastError`.
- [x] Un mensaje de error de 3000 caracteres se guarda recortado a 2000.

Tests automáticos de persistencia y concurrencia:

- [x] Si falla la lectura del lote o el guardado del inicio, no se llama al proveedor y se devuelve `InfrastructureFailure`.
- [x] Si el guardado del resultado falla 3 veces y funciona a la cuarta, hay un solo envío, `AttemptCount = 1` y `Completed`.
- [x] Si falla 4 veces, hay un solo envío, 4 entradas `Error`, `InfrastructureFailure` y la siguiente notificación sigue en `Pending`.
- [x] Entre dos reintentos de persistencia pasan 5 s.
- [x] Un conflicto al guardar el inicio no envía esa notificación y sí la siguiente.
- [x] Un conflicto al guardar el resultado no se reintenta y el lote continúa.
- [x] Un conflicto al cancelar lanza `ConflictException`.

Tests automáticos del apagado, el worker y la configuración:

- [x] Si se pide el apagado durante un envío, ese resultado se guarda y la siguiente sigue en `Pending` con `AttemptCount = 0`.
- [x] El worker repite de inmediato con `Completed` y espera 30 s con `NoWork` e `InfrastructureFailure`.
- [x] Cada opción fuera de rango impide el arranque con `OptionsValidationException`.
- [x] Un `Sender` en `null`, vacío o inválido impide el arranque.
- [x] `ShutdownTimeoutSeconds = 45` impide el arranque con los demás valores iniciales, y `46` arranca.
- [x] `HostOptions.ShutdownTimeout` es de 60 s con los valores iniciales.
- [x] `dotnet build NotificationDispatcher.slnx` termina sin errores ni warnings de nulabilidad.
- [x] `dotnet test NotificationDispatcher.slnx` pasa todos los tests sin base de datos y sin esperas reales de 5 s o más.

Comprobación manual, con PostgreSQL en Docker y las migraciones aplicadas:

- [x] La migración `AddNotificationConcurrencyToken` no añade columnas a `notifications`.
- [x] Una fila `Pending` insertada a mano termina en `sent_at` con valor y `status = 'Sent'`.
- [x] Dos `AppDbContext` que modifican la misma fila producen `DbUpdateConcurrencyException` en el segundo guardado.
- [x] Ctrl+C durante un envío a `timeout@simulated.test` espera a guardar el resultado antes de terminar.

Revisión:

- [x] Ningún log del processor incluye `Recipient`, `Subject` ni `Message`.
- [x] `CLAUDE.md` describe el processor real y las opciones nuevas.

## Decisiones

- **Sí:** separar la recuperación en la SPEC 10. Mantiene cada cambio revisable.
- **Sí:** procesar en secuencia. Es más simple y no satura al proveedor.
- **Sí:** guardar el inicio antes de enviar. Si la aplicación cae, queda constancia del intento.
- **Sí:** guardar cada resultado por separado. Un fallo afecta como mucho a una notificación.
- **Sí:** las más antiguas primero. Ninguna queda relegada.
- **No:** nuevas antes que reintentos. Con mucha carga, los reintentos esperarían sin límite.
- **Sí:** concurrencia optimista con `xmin`. Protege frente a la cancelación y a otra instancia sin añadir columnas.
- **No:** `FOR UPDATE SKIP LOCKED`. Exige SQL propio y no se puede probar con EF Core InMemory.
- **No:** asumir una sola instancia sin protección. Una notificación cancelada podría enviarse.
- **Sí:** límite de 30 s por envío, tratado como error temporal. Un proveedor colgado no detiene el lote.
- **Sí:** tratar una excepción inesperada como temporal. Un fallo de red pasajero no pierde la notificación.
- **Sí:** suspender sin reintentar si PostgreSQL falla antes del envío. El correo no ha salido y no hay nada que perder.
- **Sí:** reintentar el guardado del resultado. Perderlo puede causar un envío duplicado.
- **Sí:** no arrancar sin un `Sender` válido. Sustituye a la decisión de la SPEC 04 de admitir su ausencia en la configuración.
- **Sí:** apagado de hasta 60 s. Cubre los 45 s del presupuesto de un envío.
- **Sí:** validar rangos y reglas cruzadas. Evita combinaciones que cortan el apagado o duplican envíos.
- **Sí:** `ProcessingResult` en lugar de `bool`. El worker distingue la falta de trabajo de un fallo.

## Riesgos

| Riesgo | Mitigación |
| --- | --- |
| Al agotarse los reintentos, la notificación queda en `Processing` sin que nadie la rescate | La SPEC 10 la recupera. Conviene implementarla a continuación. |
| Un envío cortado por tiempo pudo llegar a su destino, y el reintento lo duplica | Limitación aceptada: el proveedor simulado no garantiza idempotencia. |
| PostgreSQL confirma un guardado pero la respuesta se pierde, y el reintento ve un conflicto | El resultado ya está guardado. Se registra un `Warning` y no suma en los contadores. |
| Con PostgreSQL inaccesible, cada guardado puede tardar varios segundos más y superar los 60 s de apagado | Aceptado: la notificación queda en `Processing` y la rescata la SPEC 10. |
| Un contenedor con un periodo de gracia menor de 60 s corta el apagado | Configurar en el despliegue un periodo mayor que `ShutdownTimeoutSeconds`. |
| Un proveedor real que ignore el token no respetaría el límite de tiempo | Su spec debe comprobar la cancelación. |
| `no-reply@example.com` llega a producción | Sustituirlo por entorno. El proveedor actual no envía correos reales. |
| EF Core InMemory no reproduce `xmin` | Los tests simulan el conflicto y la comprobación manual usa PostgreSQL. |

## Lo que **no** entra en esta spec

- Recuperación de notificaciones atascadas en `Processing` (SPEC 10).
- Envío en paralelo y reparto entre instancias.
- Proveedor real, idempotencia y persistencia de `ProviderMessageId`.
- Endpoints HTTP, métricas y health checks.

Cada uno de estos puntos, si se hace, irá en su propia spec.
