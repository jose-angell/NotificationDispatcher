# SPEC 11 — Endpoints HTTP de notificaciones

> **Status:** implementado
> **Depends on:** SPEC 03, SPEC 05, SPEC 06, SPEC 09
> **Date:** 2026-12-29
> **Objective:** Exponer por HTTP la creación, la consulta, el listado paginado y la cancelación de notificaciones, con documentación OpenAPI en `Development`.

## Alcance

**Dentro:**

- Cuatro endpoints de minimal API bajo `/notifications`.
- Caso de uso nuevo `NotificationService.ListNotificationsAsync`, con filtro por estado y paginación.
- Índice `(created_at, id)` y su migración.
- Estados como texto en el JSON.
- Documento OpenAPI e interfaz Scalar, solo en `Development`.
- Eliminación de `/weatherforecast` y de su petición de ejemplo.
- Tests xUnit con `TestServer` y EF Core InMemory.
- Actualización de `NotificationDispatcher.http`, `README.md` y `CLAUDE.md`.

**Fuera de alcance (para futuras specs):**

- Autenticación, autorización, CORS y límite de peticiones.
- Filtro por fechas, orden configurable y paginación por cursor.
- Destinatario, asunto o mensaje en las respuestas.
- Clave de idempotencia al crear.
- Reenvío manual de notificaciones `Failed`.
- Versionado de la API.
- Proveedor de correo real.

## Modelo de datos

```csharp
namespace NotificationDispatcher.Application;

public record NotificationListItemResponse(
    Guid Id,
    NotificationStatus Status,
    int AttemptCount,
    DateTime? LastAttemptAt,
    DateTime? NextAttemptAt,
    string? LastError,
    DateTime? SentAt,
    DateTime CreatedAt);

public record NotificationListResponse(
    IReadOnlyList<NotificationListItemResponse> Items,
    int Page,
    int PageSize,
    int TotalCount);

// NotificationService — añadidos
public const int DefaultPageSize = 20;
public const int MaxPageSize = 100;
public const int MaxPage = 1_000_000;

public Task<NotificationListResponse> ListNotificationsAsync(
    NotificationStatus? status, int page, int pageSize, CancellationToken cancellationToken = default);
```

```csharp
namespace NotificationDispatcher.Endpoints;

public record CreateNotificationResponse(Guid Id);

public static class NotificationEndpoints
{
    // Registra NotificationService y el formato JSON de los enums
    public static IServiceCollection AddNotificationEndpoints(this IServiceCollection services);
    public static IEndpointRouteBuilder MapNotificationEndpoints(this IEndpointRouteBuilder app);
}
```

`CreateNotificationRequest`, `NotificationResultResponse` y los tres métodos actuales del servicio no cambian.

`NotificationConfiguration` añade el índice `ix_notifications_created_at_id` sobre `(CreatedAt, Id)`. La migración `AddNotificationCreatedAtIndex` solo crea ese índice.

### Contrato HTTP

| Petición | Éxito | Errores |
| --- | --- | --- |
| `POST /notifications` | 202, `Location` y `{ "id": "…" }` | 400, 415 |
| `GET /notifications/{id}` | 200, `NotificationResultResponse` | 404 |
| `GET /notifications?status=&page=&pageSize=` | 200, `NotificationListResponse` | 400 |
| `POST /notifications/{id}/cancel` | 204, sin cuerpo | 404, 409 |

Ejemplo de listado:

```json
{
  "items": [
    {
      "id": "6f1c…",
      "status": "Pending",
      "attemptCount": 0,
      "lastAttemptAt": null,
      "nextAttemptAt": null,
      "lastError": null,
      "sentAt": null,
      "createdAt": "2026-12-29T10:00:00Z"
    }
  ],
  "page": 1,
  "pageSize": 20,
  "totalCount": 1
}
```

Convenciones:

- Todos los errores salen como `ProblemDetails` a través de `GlobalExceptionHandler` y `UseStatusCodePages`. Los endpoints no capturan excepciones.
- La ruta usa `{id:guid}`. Un `id` que no es un GUID devuelve 404.
- `Location` apunta a `GET /notifications/{id}` y se genera a partir del nombre de la ruta.
- Los nombres JSON van en camelCase y los estados como texto, por ejemplo `"Pending"`.
- Cada endpoint pasa el `CancellationToken` de la petición al servicio.

### Reglas del listado

| Parámetro | Por defecto | Válido | Si no se cumple |
| --- | --- | --- | --- |
| `status` | Todos | Un nombre de `NotificationStatus`, sin distinguir mayúsculas | 400, `Status is not valid.` |
| `page` | 1 | 1 a 1.000.000 | 400, `Page must be between 1 and 1000000.` |
| `pageSize` | 20 | 1 a 100 | 400, `PageSize must be between 1 and 100.` |

- El orden es `CreatedAt` descendente y, en empate, `Id` descendente.
- `status` se recibe como texto y el endpoint lo convierte. Un número, como `status=0`, no es válido.
- El servicio valida `page` y `pageSize` con `DomainException`, antes de consultar.
- Un `page` o `pageSize` no numérico devuelve 400 sin mensaje específico.
- `totalCount` cuenta las notificaciones que cumplen el filtro.
- Una página posterior a la última devuelve 200 con `items` vacío.
- La consulta no hace seguimiento y selecciona solo los campos de la respuesta.

### Documentación OpenAPI

- Paquetes: `Microsoft.AspNetCore.OpenApi` (10.0.x) y `Scalar.AspNetCore`.
- `Program.cs` publica `/openapi/v1.json` y `/scalar` solo si el entorno es `Development`.
- Cada endpoint declara su nombre, un resumen en español y los códigos del contrato.

## Plan de implementación

1. Crear `NotificationListItemResponse.cs` y `NotificationListResponse.cs`, e implementar `ListNotificationsAsync` con tests en `NotificationServiceTests.cs`. Prueba: `dotnet test NotificationDispatcher.slnx`.
2. Añadir el índice en `NotificationConfiguration.cs` y generar la migración `AddNotificationCreatedAtIndex`. Prueba: `dotnet ef database update --project NotificationDispatcher`.
3. Crear en `NotificationDispatcher/Endpoints` los archivos `NotificationEndpoints.cs` y `CreateNotificationResponse.cs`, con la creación y la consulta por id. Usarlos en `Program.cs`, donde `AddNotificationEndpoints` sustituye al registro de `NotificationService`, y eliminar `/weatherforecast`. Añadir `NotificationDispatcher.Tests/Endpoints/NotificationEndpointsTests.cs`. Prueba: `dotnet test NotificationDispatcher.slnx`.
4. Añadir el listado y la cancelación, con sus tests. Prueba: `dotnet test NotificationDispatcher.slnx`.
5. Añadir OpenAPI y Scalar en `Program.cs` y los metadatos de cada endpoint. Prueba: con `dotnet run --project NotificationDispatcher --launch-profile http`, abrir `http://localhost:5104/scalar`.
6. Sustituir el contenido de `NotificationDispatcher.http` por una petición de cada endpoint. Documentar la API en `README.md` y actualizar `CLAUDE.md`: estado del proyecto, `Endpoints/`, listado y OpenAPI.

Los tests de los pasos 3 y 4 usan un host mínimo con `AddErrorHandling`, `UseErrorHandling`, `AddNotificationEndpoints` y `MapNotificationEndpoints`, como `GlobalExceptionHandlerTests`. No registran el worker, para que los estados no cambien durante la prueba.

## Criterios de aceptación

Tests automáticos de creación, consulta y cancelación:

- [x] `POST /notifications` con datos válidos responde 202, guarda una fila `Pending` y devuelve su `id`.
- [x] Un `GET` a la URL de `Location` de esa respuesta devuelve 200 con el mismo `id`.
- [x] Un `recipient` inválido o ausente responde 400 con el mensaje del dominio en `detail` y no guarda nada.
- [x] Una creación sin cuerpo o con JSON mal formado responde 400, y con `Content-Type: text/plain`, 415.
- [x] `GET /notifications/{id}` devuelve los siete campos, con `status` como texto.
- [x] La consulta y la cancelación responden 404 con un `id` inexistente y con uno que no es un GUID.
- [x] Cancelar una notificación `Pending` responde 204 sin cuerpo, y la consulta posterior devuelve `"Cancelled"`.
- [x] Cancelarla otra vez responde 409.

Tests automáticos del listado:

- [x] Sin parámetros devuelve la página 1, con `pageSize` 20 y las más recientes primero.
- [x] Con 25 notificaciones, `page=2` devuelve 5 elementos y `totalCount` 25.
- [x] `page=3` en ese caso devuelve 200, `items` vacío y `totalCount` 25.
- [x] `status=failed` devuelve solo las `Failed`, y `totalCount` cuenta solo esas.
- [x] `status=unknown` y `status=0` responden 400 con `Status is not valid.`
- [x] `page=0`, `page=1000001`, `pageSize=0` y `pageSize=101` responden 400 con el mensaje de su regla.
- [x] `page=abc` responde 400 en `Development` y en `Production`.
- [x] Ninguna respuesta contiene `sender`, `recipient`, `subject` ni `message`.
- [x] Todos los errores anteriores tienen `Content-Type: application/problem+json`.

Compilación:

- [x] `dotnet build NotificationDispatcher.slnx` termina sin errores ni warnings de nulabilidad.
- [x] `dotnet test NotificationDispatcher.slnx` pasa todos los tests sin base de datos.

Comprobación manual, con PostgreSQL en Docker y las migraciones aplicadas:

- [x] La migración `AddNotificationCreatedAtIndex` solo crea `ix_notifications_created_at_id`.
- [x] Una notificación creada por HTTP aparece como `Sent` al consultarla tras el siguiente ciclo del worker.
- [x] El listado funciona contra PostgreSQL con y sin `status`.
- [x] En `Development`, `/scalar` muestra los cuatro endpoints y permite crear una notificación.
- [x] En `Production`, `/scalar` y `/openapi/v1.json` responden 404.
- [x] `/weatherforecast` responde 404.

Revisión:

- [x] `NotificationDispatcher.http` tiene una petición de cada endpoint.
- [x] `README.md` y `CLAUDE.md` describen los endpoints, y `CLAUDE.md` ya no los da por pendientes.

## Decisiones

- **Sí:** 202 al crear. La solicitud queda guardada, pero el correo se envía después.
- **No:** 201. El cliente podría entender que el correo ya salió.
- **Sí:** `POST /notifications/{id}/cancel`. Cancelar es una acción de negocio y la fila se conserva.
- **No:** `DELETE`. Sugiere que la notificación desaparece, pero se sigue pudiendo consultar.
- **Sí:** 204 al cancelar. El servicio no cambia y el estado final ya se conoce.
- **Sí:** incluir el listado en esta spec, aunque requiera un caso de uso nuevo.
- **Sí:** los siete campos de la consulta más `CreatedAt`. La API no tiene autenticación y no debe exponer datos personales.
- **Sí:** `page` y `pageSize` con total. Es simple y permite mostrar cuántas páginas hay.
- **No:** cursor. Añade complejidad sin un volumen que lo justifique.
- **Sí:** 400 con valores fuera de rango. Corregirlos sin avisar oculta errores del cliente.
- **Sí:** `page` máximo de 1.000.000. Sin límite, el cálculo del desplazamiento puede desbordarse y acabar en 500.
- **Sí:** recibir `status` como texto. Permite un mensaje claro y rechaza números.
- **Sí:** estados como texto. Coinciden con la base de datos y no dependen del orden del enum.
- **No:** atributos JSON en `NotificationStatus`. El formato pertenece a la capa HTTP.
- **Sí:** índice `(created_at, id)`. Evita ordenar toda la tabla en cada consulta sin filtro.
- **Sí:** `/notifications` sin prefijo ni versión. Todavía no hay clientes que lo necesiten.
- **Sí:** minimal API con métodos de extensión. Los tests usan la misma configuración que `Program.cs`.
- **No:** controladores.
- **Sí:** OpenAPI y Scalar solo en `Development`. No se publica la descripción de una API sin autenticación.
- **No:** autenticación por ahora. El proveedor de correo es simulado.

## Riesgos

| Riesgo | Mitigación |
| --- | --- |
| Cualquiera con acceso de red puede crear, consultar y cancelar notificaciones | Aceptado con el proveedor simulado. Añadir autenticación antes de usar uno real o publicar la API. |
| Un cliente que repite la creación tras un corte de red genera dos correos | Limitación aceptada. La clave de idempotencia queda para otra spec. |
| El worker toma la notificación mientras se cancela | `xmin` lo detecta y la API responde 409. |
| Entran notificaciones mientras se recorre el listado, y un elemento se repite en la página siguiente | Limitación aceptada de la paginación por número. |
| El total y los elementos salen de dos consultas y pueden no coincidir | Aceptado: la diferencia es momentánea. |
| Las páginas muy altas y el total son lentos con tablas grandes | El índice ayuda en las primeras páginas. Si el volumen crece, valorar el cursor. |
| `Message` no tiene longitud máxima | Kestrel limita el cuerpo a unos 30 MB por defecto. Un límite propio sería una regla de dominio nueva. |
| `Scalar.AspNetCore` es un paquete externo | Solo se usa en `Development`. El documento OpenAPI no depende de él. |

## Lo que **no** entra en esta spec

- Autenticación, CORS y límite de peticiones.
- Filtro por fechas, orden configurable y cursor.
- Datos personales en las respuestas.
- Idempotencia al crear y reenvío manual.
- Versionado de la API.
- Proveedor de correo real.

Cada uno de estos puntos, si se hace, irá en su propia spec.
