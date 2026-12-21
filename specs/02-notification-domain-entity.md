# SPEC 02 — Entidad de dominio Notification

> **Status:** implementado
> **Depends on:** —
> **Date:** 2026-12-20
> **Objective:** Crear en `NotificationDispatcher/Domain` la entidad `Notification` y el enum `NotificationStatus`, con la máquina de estados de envío, los reintentos y el timeout de procesamiento leídos desde configuración, cubiertos por tests xUnit.

## Alcance

**Dentro:**

- Enum `NotificationStatus` en `NotificationDispatcher/Domain/NotificationStatus.cs`.
- Entidad `Notification` en `NotificationDispatcher/Domain/Notification.cs` con sus propiedades y los métodos: constructor, `CanProcess`, `StartProcessing`, `MarkAsSent`, `MarkAsFailed`, `ScheduleRetry`, `IsProcessingExpired` y `RecoverFromTimeout`.
- Validación en el constructor: textos no vacíos y `Sender`/`Recipient` con formato de email.
- Clase `NotificationProcessingOptions` en `NotificationDispatcher/Options/NotificationProcessingOptions.cs`.
- Sección `NotificationProcessing` en `appsettings.json` con `ProcessingTimeoutMinutes: 10` y `MaxAttempts: 2`.
- Registro de las opciones en `Program.cs`.
- Proyecto de tests `NotificationDispatcher.Tests` (xUnit) añadido a `NotificationDispatcher.slnx`.

**Fuera de alcance (para futuras specs):**

- Persistencia (EF Core, Npgsql, `DbContext`, mapeos, migraciones).
- Endpoints HTTP para crear o consultar notificaciones.
- Worker o `BackgroundService` que despache notificaciones.
- Envío real por email u otros canales.
- Cálculo del backoff (cuándo es `NextAttemptAt`); lo decide quien llama a `ScheduleRetry`.
- Eliminar el endpoint de ejemplo `/weatherforecast`.

## Modelo de datos

```csharp
namespace NotificationDispatcher.Domain;

public enum NotificationStatus { Pending, Processing, Sent, Failed }

public class Notification
{
    public Guid Id { get; private set; }
    public string Sender { get; private set; }
    public string Recipient { get; private set; }
    public string Subject { get; private set; }
    public string Message { get; private set; }
    public NotificationStatus Status { get; private set; }
    public int AttemptCount { get; private set; }
    public DateTime? LastAttemptAt { get; private set; }
    public DateTime? NextAttemptAt { get; private set; }
    public string? LastError { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }
    public DateTime? SentAt { get; private set; }

    public Notification(string sender, string recipient, string subject, string message, DateTime utcNow);

    public bool CanProcess(DateTime utcNow, int maxAttempts);
    public void StartProcessing(DateTime utcNow, int maxAttempts);
    public void MarkAsSent(DateTime utcNow);
    public void MarkAsFailed(string error, DateTime utcNow);
    public void ScheduleRetry(string error, DateTime nextAttemptAt, DateTime utcNow, int maxAttempts);
    public bool IsProcessingExpired(DateTime utcNow, TimeSpan timeout);
    public void RecoverFromTimeout(DateTime utcNow, TimeSpan timeout, int maxAttempts);
}
```

```csharp
namespace NotificationDispatcher.Options;

public class NotificationProcessingOptions
{
    public const string SectionName = "NotificationProcessing";
    public int ProcessingTimeoutMinutes { get; set; } = 10;
    public int MaxAttempts { get; set; } = 2;
    public TimeSpan ProcessingTimeout => TimeSpan.FromMinutes(ProcessingTimeoutMinutes);
}
```

`appsettings.json`:

```json
"NotificationProcessing": {
  "ProcessingTimeoutMinutes": 10,
  "MaxAttempts": 2
}
```

### Reglas de comportamiento

| Método | Estado requerido | Efecto | Si no se cumple |
| --- | --- | --- | --- |
| Constructor | — | `Id = Guid.NewGuid()`, `Status = Pending`, `AttemptCount = 0`, `CreatedAt = utcNow`, resto `null`. | `ArgumentException` si un texto es null, vacío o espacios, o si `Sender`/`Recipient` no es un email válido. |
| `CanProcess` | — | Devuelve `true` si `Status == Pending`, `AttemptCount < maxAttempts` y `NextAttemptAt` es `null` o `<= utcNow`. No modifica el estado. | — |
| `StartProcessing` | `CanProcess == true` | `Status = Processing`, `AttemptCount++`, `LastAttemptAt = utcNow`, `NextAttemptAt = null`. | `InvalidOperationException`. |
| `MarkAsSent` | `Processing` | `Status = Sent`, `SentAt = utcNow`, `LastError = null`. | `InvalidOperationException`. |
| `MarkAsFailed` | `Processing` | Fallo definitivo: `Status = Failed`, `LastError = error`. | `InvalidOperationException`; `ArgumentException` si `error` está vacío. |
| `ScheduleRetry` | `Processing` y `AttemptCount < maxAttempts` | `Status = Pending`, `LastError = error`, `NextAttemptAt = nextAttemptAt`. | `InvalidOperationException`; `ArgumentException` si `error` está vacío o `nextAttemptAt < utcNow`. |
| `IsProcessingExpired` | — | Devuelve `true` si `Status == Processing` y `LastAttemptAt + timeout <= utcNow`. No modifica el estado. | — |
| `RecoverFromTimeout` | `IsProcessingExpired == true` | `LastError = "Processing timeout"`. Si `AttemptCount < maxAttempts`: `Status = Pending`, `NextAttemptAt = utcNow`. Si no: `Status = Failed`. | `InvalidOperationException`. |

Convenciones:

- Todas las fechas son UTC y las pasa quien llama (`utcNow`). La entidad nunca llama a `DateTime.UtcNow`.
- Toda transición de estado fija `UpdatedAt = utcNow`.
- `MaxAttempts = 2` significa 2 intentos en total: el original y 1 reintento.
- El timeout y `maxAttempts` los pasa quien llama, leídos de `NotificationProcessingOptions`. El dominio no depende de `IConfiguration` ni de `IOptions`.
- El email se valida con `System.Net.Mail.MailAddress.TryCreate`. La dirección resultante debe coincidir con el texto recibido.

## Plan de implementación

1. Crear `NotificationDispatcher/Domain/NotificationStatus.cs` con el enum. Prueba: `dotnet build NotificationDispatcher.slnx`.
2. Crear el proyecto `NotificationDispatcher.Tests` (xUnit, net10.0) con referencia a `NotificationDispatcher` y añadirlo a `NotificationDispatcher.slnx`. Prueba: `dotnet test NotificationDispatcher.slnx` pasa con el test de ejemplo eliminado o vacío.
3. Crear `NotificationDispatcher/Domain/Notification.cs` con las propiedades y el constructor validado. Añadir tests del constructor (valores iniciales, textos vacíos, emails inválidos).
4. Implementar `CanProcess`, `StartProcessing` y `MarkAsSent`, con sus tests.
5. Implementar `MarkAsFailed` y `ScheduleRetry`, con sus tests (incluido el rechazo cuando ya no quedan intentos).
6. Implementar `IsProcessingExpired` y `RecoverFromTimeout`, con sus tests (justo antes y justo después de 10 minutos; recuperación a `Pending` y a `Failed`).
7. Crear `NotificationDispatcher/Options/NotificationProcessingOptions.cs`, añadir la sección a `appsettings.json` y registrarla en `Program.cs` con `builder.Services.Configure<NotificationProcessingOptions>(builder.Configuration.GetSection(NotificationProcessingOptions.SectionName))`. Prueba: `dotnet run` arranca sin errores.

## Criterios de aceptación

- [x] Existen `NotificationDispatcher/Domain/Notification.cs` y `NotificationDispatcher/Domain/NotificationStatus.cs` en el namespace `NotificationDispatcher.Domain`.
- [x] `NotificationStatus` tiene exactamente `Pending`, `Processing`, `Sent` y `Failed`.
- [x] Todas las propiedades de `Notification` tienen setter privado.
- [x] `dotnet build NotificationDispatcher.slnx` termina sin errores ni warnings de nulabilidad.
- [x] `dotnet test NotificationDispatcher.slnx` pasa todos los tests.
- [x] Una notificación nueva tiene `Status = Pending`, `AttemptCount = 0`, `CreatedAt = utcNow` e `Id` distinto de `Guid.Empty`.
- [x] El constructor lanza `ArgumentException` con un `Sender` vacío y con un `Recipient` que no es un email.
- [x] `StartProcessing` deja `Status = Processing`, `AttemptCount = 1` y `LastAttemptAt = utcNow`.
- [x] `MarkAsSent` sobre una notificación `Pending` lanza `InvalidOperationException`.
- [x] Con `maxAttempts = 2`, tras un `ScheduleRetry` y un segundo `StartProcessing`, otro `ScheduleRetry` lanza `InvalidOperationException`.
- [x] `CanProcess` devuelve `false` si `NextAttemptAt` es posterior a `utcNow`, y `true` cuando se alcanza.
- [x] `IsProcessingExpired` con timeout de 10 minutos devuelve `false` a los 9:59 y `true` a los 10:00 desde `LastAttemptAt`.
- [x] `RecoverFromTimeout` deja `Pending` si quedan intentos y `Failed` si no, con `LastError = "Processing timeout"` en ambos casos.
- [x] `RecoverFromTimeout` sobre una notificación no expirada lanza `InvalidOperationException`.
- [x] `appsettings.json` contiene `NotificationProcessing:ProcessingTimeoutMinutes = 10` y `NotificationProcessing:MaxAttempts = 2`.
- [x] `Program.cs` registra `NotificationProcessingOptions` y la API arranca con `dotnet run --project NotificationDispatcher`.

## Decisiones

- **Sí:** el timeout y `maxAttempts` llegan como parámetros a los métodos. El dominio queda sin dependencias de infraestructura.
- **No:** inyectar `IOptions` en la entidad ni dejar el timeout como constante. Acopla el dominio o contradice el requisito de configuración.
- **Sí:** `utcNow` como parámetro en todos los métodos. Los tests de timeout son deterministas.
- **No:** `DateTime.UtcNow` dentro de la entidad ni `TimeProvider`. El primero no se puede testear; el segundo es más verboso sin aportar nada aquí.
- **Sí:** `InvalidOperationException` ante transiciones inválidas. Los errores de uso se detectan pronto.
- **No:** devolver `bool` o ignorar en silencio. Ocultaría errores de programación.
- **Sí:** corregir los nombres a `AttemptCount` y `CreatedAt`. Eran erratas y quedan alineados con `UpdatedAt` y `SentAt`.
- **Sí:** `ScheduleRetry` vuelve a `Pending` y programa el reintento. `MarkAsFailed` registra el fallo definitivo. Quien llama decide cuál usar.
- **Sí:** `MaxAttempts = 2` intentos totales, en configuración.
- **Sí:** `AttemptCount` se incrementa en `StartProcessing`, y `LastAttemptAt` marca el inicio para medir el timeout.
- **Sí:** `RecoverFromTimeout` se trata como un fallo: vuelve a `Pending` disponible ya si quedan intentos, o pasa a `Failed` si no.
- **Sí:** validar el formato de email de `Sender` y `Recipient` con `MailAddress.TryCreate`. Sin dependencias externas.
- **Sí:** sección `NotificationProcessing` y clase `NotificationProcessingOptions` en `NotificationDispatcher/Options/`.
- **Sí:** proyecto de tests xUnit `NotificationDispatcher.Tests` en esta spec.
- **No:** calcular el backoff en la entidad. `NextAttemptAt` lo decide quien llama.

## Riesgos

| Riesgo | Mitigación |
| --- | --- |
| Quien llama pasa una hora local en lugar de UTC | La convención está documentada. El código que llame a la entidad usará siempre `DateTime.UtcNow`. |
| Los setters privados y el constructor con parámetros complican el mapeo con EF Core | Se resolverá en la spec de persistencia (constructor privado sin parámetros o mapeo de backing fields). |
| `MailAddress.TryCreate` acepta formatos poco habituales | Se exige que la dirección resultante coincida con el texto recibido. Una validación más estricta irá en otra spec si hace falta. |
| Dos workers procesan la misma notificación a la vez | Fuera del dominio. Se resolverá en la spec del worker con bloqueo en base de datos. |

## Lo que **no** entra en esta spec

- EF Core, `DbContext`, mapeos o migraciones.
- Endpoints HTTP.
- Worker o `BackgroundService`.
- Envío real de emails.
- Cálculo del backoff.
- Eliminar `/weatherforecast`.

Cada uno de estos puntos, si se hace, irá en su propia spec.
