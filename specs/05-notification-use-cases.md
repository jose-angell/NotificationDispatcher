# SPEC 05 — Casos de uso de notificaciones

> **Status:** implementado
> **Depends on:** SPEC 02, SPEC 03, SPEC 04
> **Date:** 2026-12-23
> **Objective:** Añadir en `NotificationDispatcher/Application` un `NotificationService` que registre, consulte y cancele solicitudes de notificación usando `AppDbContext` directamente.

## Alcance

**Dentro:**

- `NotificationDispatcher/Application/NotificationService.cs` con los casos de uso `CreateNotification`, `GetNotificationById` y `CancelNotification`.
- Records `CreateNotificationRequest` y `NotificationResultResponse` en `NotificationDispatcher/Application`.
- Estado `Cancelled` en `NotificationStatus` y método `Notification.Cancel(DateTime utcNow)`.
- Validación de la longitud de `Recipient` (320) y `Subject` (200) en el constructor de `Notification`.
- Registro de `NotificationService` en `Program.cs`.
- Tests xUnit del dominio y del servicio, estos últimos con EF Core InMemory.

**Fuera de alcance (para futuras specs):**

- Endpoints HTTP y sus códigos de respuesta.
- Excepciones personalizadas y manejador global de excepciones.
- Worker, envío real y asignación del `Sender`.
- Token de concurrencia (`xmin`).
- Listado, filtros o paginación de notificaciones.
- Motivo de cancelación o columna `cancelled_at`.
- Tests de integración contra PostgreSQL.

## Modelo de datos

```csharp
// NotificationDispatcher.Domain — solo lo que cambia
public enum NotificationStatus { Pending, Processing, Sent, Failed, Cancelled }

public const int RecipientMaxLength = 320; // en Notification
public const int SubjectMaxLength = 200;   // en Notification

public void Cancel(DateTime utcNow);       // en Notification
```

```csharp
namespace NotificationDispatcher.Application;

public record CreateNotificationRequest(string Recipient, string Subject, string Message);

public record NotificationResultResponse(
    Guid Id,
    NotificationStatus Status,
    int AttemptCount,
    DateTime? LastAttemptAt,
    DateTime? NextAttemptAt,
    string? LastError,
    DateTime? SentAt);

public class NotificationService(AppDbContext dbContext)
{
    public Task<Guid> CreateNotificationAsync(CreateNotificationRequest request, CancellationToken cancellationToken = default);
    public Task<NotificationResultResponse> GetNotificationByIdAsync(Guid id, CancellationToken cancellationToken = default);
    public Task CancelNotificationAsync(Guid id, CancellationToken cancellationToken = default);
}
```

La tabla `notifications` no cambia y no hay migración. `status` ya es `varchar(20)` y guarda el texto `Cancelled`.

### Reglas de comportamiento

| Operación | Efecto | Si no se cumple |
| --- | --- | --- |
| Constructor de `Notification` | A las validaciones actuales suma las longitudes máximas. | `ArgumentException` si `recipient` supera 320 caracteres o `subject` supera 200. |
| `Notification.Cancel` | Desde `Pending`: `Status = Cancelled`, `NextAttemptAt = null`, `UpdatedAt = utcNow`. Conserva `AttemptCount`, `LastAttemptAt` y `LastError`. | `InvalidOperationException` en cualquier otro estado, sin modificar la entidad. |
| `CreateNotificationAsync` | Crea la entidad con `sender` `null`, la guarda y devuelve su `Id`. | Propaga la `ArgumentException` del dominio. No guarda nada. |
| `GetNotificationByIdAsync` | Devuelve `NotificationResultResponse` con una consulta sin seguimiento. | `KeyNotFoundException` si el `Id` no existe. |
| `CancelNotificationAsync` | Carga la entidad, llama a `Cancel` y guarda. | `KeyNotFoundException` si no existe. Propaga la `InvalidOperationException` del dominio. |

Convenciones:

- `Cancelled` es un estado final. Cancelar dos veces lanza `InvalidOperationException`.
- Una notificación `Pending` que espera un reintento también se puede cancelar.
- `NotificationService` no captura excepciones ni repite las validaciones del dominio.
- La hora se obtiene con `DateTime.UtcNow` en el servicio y se pasa al dominio.
- `CancellationToken` cancela la operación asíncrona. No tiene relación con cancelar la notificación.

## Plan de implementación

1. En `NotificationDispatcher/Domain/Notification.cs`, añadir las constantes y la validación de longitudes. Usar las constantes en `NotificationConfiguration.cs`. Cubrir los límites en `NotificationConstructorTests.cs`. Prueba: `dotnet test NotificationDispatcher.slnx`.
2. Añadir `Cancelled` a `NotificationStatus` e implementar `Notification.Cancel`, con tests en `NotificationDispatcher.Tests/Domain/NotificationCancelTests.cs`. Prueba: `dotnet test NotificationDispatcher.slnx`.
3. Añadir `Microsoft.EntityFrameworkCore.InMemory` (10.x) a `NotificationDispatcher.Tests.csproj`. Crear `CreateNotificationRequest.cs` y `NotificationService.cs` con `CreateNotificationAsync`, y registrarlo en `Program.cs` con `AddScoped<NotificationService>()`. Probarlo en `NotificationDispatcher.Tests/Application/NotificationServiceTests.cs`. Prueba: `dotnet test NotificationDispatcher.slnx`.
4. Crear `NotificationResultResponse.cs` e implementar `GetNotificationByIdAsync` con sus tests. Prueba: `dotnet test NotificationDispatcher.slnx`.
5. Implementar `CancelNotificationAsync` con sus tests. Prueba: `dotnet test NotificationDispatcher.slnx` y `dotnet run --project NotificationDispatcher` arranca.

Cada test del servicio usa una base InMemory con nombre único. Las comprobaciones leen con un `AppDbContext` distinto del que escribió, para confirmar que se guardó.

## Criterios de aceptación

- [x] `CreateNotificationAsync` con datos válidos guarda una fila `Pending` con `Sender` en `null` y `AttemptCount = 0`, y devuelve su `Id`.
- [x] `CreateNotificationAsync` con datos inválidos lanza `ArgumentException` y no guarda ninguna fila.
- [x] `CreateNotificationRequest` no tiene propiedad `Sender`.
- [x] El constructor de `Notification` acepta un `subject` de 200 caracteres y lanza `ArgumentException` con 201.
- [x] El constructor de `Notification` lanza `ArgumentException` con un `recipient` de más de 320 caracteres.
- [x] `GetNotificationByIdAsync` devuelve los siete campos de `NotificationResultResponse` con los valores guardados.
- [x] `GetNotificationByIdAsync` y `CancelNotificationAsync` lanzan `KeyNotFoundException` con un `Id` inexistente.
- [x] `CancelNotificationAsync` sobre una notificación `Pending` guarda `Status = Cancelled`, `NextAttemptAt = null` y `UpdatedAt` con valor.
- [x] `Cancel` funciona tras un `ScheduleRetry` y conserva `AttemptCount`, `LastAttemptAt` y `LastError`.
- [x] `Cancel` lanza `InvalidOperationException` en `Processing`, `Sent`, `Failed` y `Cancelled`, sin modificar la entidad.
- [x] `CanProcess` devuelve `false` para una notificación `Cancelled` con remitente válido.
- [x] `NotificationService` recibe `AppDbContext` por constructor, y no existen repositorios, Unit of Work ni interfaz del servicio.
- [x] `dotnet ef migrations has-pending-model-changes --project NotificationDispatcher` indica que no hay cambios pendientes.
- [x] `dotnet build NotificationDispatcher.slnx` termina sin errores ni warnings de nulabilidad.
- [x] `dotnet test NotificationDispatcher.slnx` pasa todos los tests.
- [x] La API arranca con `dotnet run --project NotificationDispatcher`.

## Decisiones

- **Sí:** un solo `NotificationService` con un método por caso de uso. Menos archivos para tres operaciones pequeñas.
- **No:** una clase o carpeta por caso de uso, ni MediatR.
- **Sí:** `AppDbContext` directamente en el servicio, como fijó la SPEC 03.
- **No:** repositorios, Unit of Work ni interfaz `INotificationService`. No hay una segunda implementación que la justifique.
- **Sí:** cancelar solo desde `Pending`. En `Processing` el correo puede estar ya enviándose; `Sent` y `Failed` son finales.
- **Sí:** `Cancel` limpia `NextAttemptAt`. No habrá otro intento.
- **Sí:** el `Sender` no se acepta al crear. Sale de la configuración y se asigna al iniciar el envío con `AssignSender`.
- **Sí:** excepciones estándar de .NET por ahora. La spec de excepciones personalizadas las sustituirá sin cambiar firmas.
- **No:** `Result<T>`, ni devolver `null` o `false`. Las firmas cambiarían al llegar esa spec.
- **Sí:** `CreateNotificationAsync` devuelve solo el `Id`. El estado inicial siempre es `Pending`.
- **Sí:** la consulta devuelve solo el resultado del procesamiento, sin remitente, destinatario, asunto ni mensaje.
- **Sí:** validar longitudes en el dominio. Evita un `DbUpdateException` por datos del cliente y cierra ese riesgo de la SPEC 03 para `Recipient` y `Subject`.
- **Sí:** EF Core InMemory en los tests. Rápido y sin Docker.
- **No:** Testcontainers ni SQLite por ahora.
- **No:** endpoints en esta spec. Irán junto a sus códigos HTTP.

## Riesgos

| Riesgo | Mitigación |
| --- | --- |
| El worker toma una notificación mientras se cancela, y el último en guardar pisa al otro | Todavía no hay worker. Su spec debe añadir un token de concurrencia o una actualización condicionada al estado. |
| InMemory no es relacional: no comprueba longitudes, tipos ni SQL | Las longitudes se validan en el dominio. Los tests contra PostgreSQL quedan para otra spec. |
| La versión de InMemory no coincide con la de EF Core que resuelve Npgsql | Usar la misma versión 10.x que `Microsoft.EntityFrameworkCore.Design` y comprobarlo con `dotnet test`. |
| `LastError` de más de 2000 caracteres sigue fallando al guardar | No afecta a estos casos de uso. Corresponde a la spec del worker. |

## Lo que **no** entra en esta spec

- Endpoints HTTP.
- Excepciones personalizadas y manejador global.
- Worker, envío real y asignación del `Sender`.
- Token de concurrencia.
- Listado, filtros o paginación.
- Motivo o fecha propia de cancelación.
- Tests de integración con PostgreSQL.

Cada uno de estos puntos, si se hace, irá en su propia spec.
