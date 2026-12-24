# SPEC 06 — Manejo global de errores

> **Status:** implementado
> **Depends on:** SPEC 02, SPEC 04, SPEC 05
> **Date:** 2026-12-23
> **Objective:** Traducir en un único `IExceptionHandler` las excepciones personalizadas del dominio y cualquier error inesperado a respuestas HTTP `ProblemDetails`.

## Alcance

**Dentro:**

- Excepciones `DomainException`, `NotFoundException` y `ConflictException` en `NotificationDispatcher/Domain/Exceptions`.
- Sustitución de las excepciones estándar en todos los métodos de `Notification` y en `NotificationService`.
- `GlobalExceptionHandler` y sus métodos de registro en `NotificationDispatcher/ErrorHandling`.
- `ProblemDetails` también para los errores sin cuerpo, como una ruta inexistente, con `UseStatusCodePages`.
- Tests del manejador sobre un pipeline real con `Microsoft.AspNetCore.TestHost`, y adaptación de los tests actuales.
- Actualización del estado del proyecto y de las convenciones en `CLAUDE.md`.

**Fuera de alcance (para futuras specs):**

- Endpoints HTTP de notificaciones.
- Campo `code` estable en las respuestas de error.
- Lista de errores por campo (`ValidationProblemDetails`).
- Traducción de errores de base de datos, como `DbUpdateException` o concurrencia.
- Manejo de errores del worker.
- Traducción de los mensajes de error a otros idiomas.

## Modelo de datos

```csharp
namespace NotificationDispatcher.Domain.Exceptions;

public class DomainException(string message) : Exception(message);
public class NotFoundException(string message) : Exception(message);
public class ConflictException(string message) : Exception(message);
```

```csharp
namespace NotificationDispatcher.ErrorHandling;

public class GlobalExceptionHandler(
    IProblemDetailsService problemDetailsService,
    ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken);
}

public static class ErrorHandlingExtensions
{
    public static IServiceCollection AddErrorHandling(this IServiceCollection services);
    public static IApplicationBuilder UseErrorHandling(this IApplicationBuilder app);
}
```

No hay cambios en la base de datos ni migración.

### Quién lanza cada excepción

| Origen | Caso | Antes | Después |
| --- | --- | --- | --- |
| `Notification`, todos los métodos | Dato inválido | `ArgumentException` y derivadas | `DomainException` |
| `Notification`, todos los métodos | El estado, los intentos o el tiempo no permiten la operación | `InvalidOperationException` | `ConflictException` |
| `NotificationService` | El `Id` no existe | `KeyNotFoundException` | `NotFoundException` |

### Traducción a HTTP

| Excepción | Código | `detail` | Log |
| --- | --- | --- | --- |
| `DomainException` | 400 | Mensaje de la excepción | `Warning`, solo el mensaje |
| `NotFoundException` | 404 | Mensaje de la excepción | `Warning`, solo el mensaje |
| `ConflictException` | 409 | Mensaje de la excepción | `Warning`, solo el mensaje |
| `BadHttpRequestException` | Su `StatusCode` | `The request could not be read.` | `Warning`, solo el mensaje |
| Cualquier otra | 500 | `An unexpected error occurred.` | `Error`, con la excepción completa |

Ejemplo de respuesta (`application/problem+json`):

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.10",
  "title": "Conflict",
  "status": 409,
  "detail": "Notification 6f1c… cannot be cancelled from status Sent.",
  "instance": "/notifications/6f1c…",
  "traceId": "00-…"
}
```

Convenciones:

- Los mensajes de las excepciones siguen en inglés. Se conservan los actuales.
- Los datos obligatorios vacíos usan el mensaje `<Campo> is required.`, por ejemplo `Recipient is required.`.
- Las excepciones personalizadas no llevan `ParamName`. El campo se identifica en el mensaje.
- Las validaciones conservan su orden y siguen sin modificar la entidad cuando fallan.
- `type`, `title` y `traceId` los rellena ASP.NET Core. `instance` es la ruta de la petición, sin query string, y se fija en `AddProblemDetails` para todas las respuestas de error.
- `AddErrorHandling` registra `AddProblemDetails` y `AddExceptionHandler<GlobalExceptionHandler>`.
- `UseErrorHandling` llama a `UseExceptionHandler` y después a `UseStatusCodePages`. Es lo primero del pipeline en `Program.cs`.
- El manejador siempre devuelve `true`. Si el cliente no acepta JSON, responde con el código correcto y sin cuerpo.

## Plan de implementación

1. Crear las tres excepciones en `NotificationDispatcher/Domain/Exceptions`, un archivo por clase. Prueba: `dotnet build NotificationDispatcher.slnx`.
2. En `Notification.cs`, sustituir las excepciones de dato inválido por `DomainException`. Adaptar las aserciones de `ArgumentException` en los tests de dominio y en `NotificationServiceTests.cs`. En `NotificationConstructorTests.cs`, cambiar las dos comprobaciones de `ParamName` por comprobaciones del mensaje. Prueba: `dotnet test NotificationDispatcher.slnx`.
3. En `Notification.cs`, sustituir `InvalidOperationException` por `ConflictException` y adaptar sus tests. Prueba: `dotnet test NotificationDispatcher.slnx`.
4. En `NotificationService.cs`, sustituir `KeyNotFoundException` por `NotFoundException` y adaptar sus tests. Prueba: `dotnet test NotificationDispatcher.slnx`.
5. Crear `GlobalExceptionHandler.cs` y `ErrorHandlingExtensions.cs` en `NotificationDispatcher/ErrorHandling`, y usarlos en `Program.cs`. Prueba: con `dotnet run --project NotificationDispatcher --launch-profile http`, `curl -i http://localhost:5104/no-existe` devuelve 404 con `application/problem+json`.
6. Añadir `Microsoft.AspNetCore.TestHost` (10.x) a `NotificationDispatcher.Tests.csproj`. Crear `NotificationDispatcher.Tests/ErrorHandling/GlobalExceptionHandlerTests.cs` con un host mínimo que use `AddErrorHandling`, `UseErrorHandling` y endpoints de prueba que lancen cada excepción. Prueba: `dotnet test NotificationDispatcher.slnx`.
7. Actualizar `CLAUDE.md`: estado del proyecto, carpetas nuevas y la convención de qué excepción se lanza en cada caso.

Los tests del paso 6 no usan `AppDbContext` ni necesitan PostgreSQL. El caso de JSON mal formado se prueba en los entornos `Development` y `Production`.

## Criterios de aceptación

- [x] `DomainException`, `NotFoundException` y `ConflictException` heredan directamente de `Exception` y están en `NotificationDispatcher/Domain/Exceptions`.
- [x] En `NotificationDispatcher/Domain` y `NotificationDispatcher/Application` no queda ningún lanzamiento de `ArgumentException`, `InvalidOperationException` ni `KeyNotFoundException`.
- [x] `Notification` lanza `DomainException` con datos inválidos y `ConflictException` cuando la operación no está permitida, sin modificar la entidad.
- [x] `GetNotificationByIdAsync` y `CancelNotificationAsync` lanzan `NotFoundException` con un `Id` inexistente.
- [x] Un endpoint que lanza `DomainException`, `NotFoundException` o `ConflictException` responde 400, 404 o 409, con el mensaje en `detail`.
- [x] Un endpoint que lanza cualquier otra excepción, incluida `ArgumentException`, responde 500 con `detail` igual a `An unexpected error occurred.`.
- [x] La respuesta 500 no contiene el mensaje, el tipo ni el stack trace de la excepción, tampoco en `Development`.
- [x] Un JSON mal formado responde 400 con `ProblemDetails` en `Development` y en `Production`.
- [x] Una ruta inexistente responde 404 y un método no permitido responde 405, ambos con `ProblemDetails`.
- [x] Todas esas respuestas tienen `Content-Type: application/problem+json` e incluyen `type`, `title`, `status`, `instance` y `traceId`.
- [x] Una `ConflictException` en una petición con `Accept: text/html` responde 409, no 500.
- [x] Una excepción inesperada genera una sola entrada `Error` del manejador, con la excepción adjunta.
- [x] Una excepción personalizada genera una entrada `Warning` sin excepción adjunta y ninguna entrada `Error`.
- [x] `Program.cs` llama a `UseErrorHandling` antes que a cualquier otro middleware.
- [x] `CLAUDE.md` ya no lista las excepciones personalizadas ni el manejador global como pendientes.
- [x] `dotnet build NotificationDispatcher.slnx` termina sin errores ni warnings de nulabilidad.
- [x] `dotnet test NotificationDispatcher.slnx` pasa todos los tests sin base de datos.

## Decisiones

- **Sí:** `IExceptionHandler`, ejecutado por el middleware `UseExceptionHandler`. ASP.NET Core ya resuelve la respuesta iniciada y la petición abortada.
- **No:** un middleware propio con `try/catch`. Habría que repetir a mano lo anterior.
- **Sí:** tres excepciones que heredan directamente de `Exception`.
- **No:** una clase base común. Con tres tipos, el manejador puede enumerarlos.
- **Sí:** excepciones propias en lugar de las estándar. Un `ArgumentException` de una librería o de un bug debe ser 500, no 400.
- **Sí:** `Notification` lanza `ConflictException`. Las reglas de estado viven en la entidad.
- **No:** comprobar el estado en `NotificationService`. Duplicaría la regla.
- **Sí:** sustituirlas en todos los métodos de la entidad, también en los del worker. Un solo criterio.
- **Sí:** las tres en `Domain/Exceptions`, aunque `NotFoundException` la lance el servicio. Un solo sitio donde buscarlas.
- **Sí:** `ProblemDetails` (RFC 9457). Es estándar y viene en ASP.NET Core.
- **No:** JSON propio, ni campo `code` por ahora. Todavía no hay clientes que lo necesiten.
- **Sí:** 400 para datos inválidos y 409 para conflictos de estado. El cliente los distingue por el código.
- **No:** 422. El 400 coincide con el que ASP.NET Core devuelve para JSON mal formado.
- **Sí:** `detail` genérico en los 500 en todos los entornos. El `traceId` permite buscar el error en el log.
- **Sí:** traducir `BadHttpRequestException`. En `Development` ASP.NET Core la lanza y acabaría en un 500.
- **Sí:** `UseStatusCodePages`. En `Production` esos errores no lanzan excepción y saldrían sin cuerpo.
- **Sí:** `Warning` para errores del cliente y `Error` para los inesperados.
- **Sí:** registro en métodos de extensión. Los tests usan la misma configuración que `Program.cs`.
- **Sí:** tests con TestServer y endpoints de prueba. Comprueban el pipeline sin adelantar los endpoints reales.

## Riesgos

| Riesgo | Mitigación |
| --- | --- |
| Desde .NET 10, el middleware no registra las excepciones que un `IExceptionHandler` da por tratadas | El manejador escribe siempre su propio log. Hay criterios que lo comprueban. |
| Los mensajes de las tres excepciones llegan al cliente en `detail` | No incluir en ellos datos sensibles. Los actuales solo exponen `Id`, estado, intentos y fechas. |
| Código futuro lanza excepciones estándar para errores del cliente y acaban en 500 | La convención queda escrita en `CLAUDE.md`. |
| Si la respuesta ya ha comenzado, no se puede cambiar el código ni el cuerpo | ASP.NET Core relanza la excepción. Los casos de uso actuales no envían respuestas en streaming. |

## Lo que **no** entra en esta spec

- Endpoints HTTP de notificaciones.
- Campo `code` y errores por campo.
- Traducción de errores de base de datos o de concurrencia.
- Manejo de errores del worker.
- Mensajes de error en otros idiomas.

Cada uno de estos puntos, si se hace, irá en su propia spec.
