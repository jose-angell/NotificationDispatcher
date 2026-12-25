# SPEC 07 — Proveedor de correo simulado

> **Status:** implementado
> **Depends on:** SPEC 02, SPEC 04, SPEC 06
> **Date:** 2026-12-25
> **Objective:** Añadir un proveedor de correo simulado que, según el destinatario, reproduzca las respuestas de un servicio externo sin realizar envíos reales.

## Alcance

**Dentro:**

- Contrato `IEmailSender` con `EmailSendRequest`, `EmailSendResult` y `EmailErrorType` en `NotificationDispatcher/Email`.
- `FakeEmailSender` con cinco comportamientos: envío exitoso, error temporal, destinatario inválido, timeout, y primer intento fallido con segundo exitoso.
- Registro del proveedor en `Program.cs` para todos los entornos.
- Tests xUnit del resultado y del proveedor.
- Actualización de `CLAUDE.md`.

**Fuera de alcance (para futuras specs):**

- Caso de uso de envío que llame al proveedor y actualice la `Notification`.
- Límite de tiempo de la llamada y su traducción a `EmailErrorType.Timeout`.
- Política de reintentos y espera entre ellos.
- Worker.
- Proveedor real (SMTP o API externa).
- Guardar `ProviderMessageId` en la base de datos.
- Endpoints HTTP.

## Modelo de datos

```csharp
namespace NotificationDispatcher.Email;

public interface IEmailSender
{
    Task<EmailSendResult> SendAsync(EmailSendRequest request, CancellationToken cancellationToken);
}

public record EmailSendRequest(
    Guid NotificationId,
    string Sender,
    string Recipient,
    string Subject,
    string Message);

public enum EmailErrorType { TemporaryFailure, InvalidRecipient, Timeout }

public record EmailSendResult
{
    public bool IsSuccess { get; }
    public EmailErrorType? ErrorType { get; }
    public string? ErrorMessage { get; }
    public string? ProviderMessageId { get; }

    public static EmailSendResult Success(string providerMessageId);
    public static EmailSendResult Failure(EmailErrorType errorType, string errorMessage);
}
```

No hay cambios en la entidad, en la base de datos ni en `appsettings.json`.

### Comportamientos

| Destinatario | Llamada con el mismo `NotificationId` | Respuesta |
| --- | --- | --- |
| Cualquier otro | Cualquiera | Éxito |
| `temporary-error@simulated.test` | Cualquiera | `TemporaryFailure`, `The email provider is temporarily unavailable.` |
| `invalid-recipient@simulated.test` | Cualquiera | `InvalidRecipient`, `The email provider rejected the recipient.` |
| `timeout@simulated.test` | Cualquiera | No responde. Al cancelarse el token lanza `OperationCanceledException`. |
| `fail-then-succeed@simulated.test` | Primera | `TemporaryFailure`, con el mismo mensaje que el error temporal |
| `fail-then-succeed@simulated.test` | Segunda y siguientes | Éxito |

Convenciones:

- En un éxito, `ProviderMessageId` tiene valor y `ErrorType` y `ErrorMessage` son `null`. En un fallo es al revés.
- `EmailSendResult` tiene constructor privado. Solo se crea con `Success` y `Failure`, así que no admite combinaciones incoherentes.
- `ProviderMessageId` es `simulated-` seguido de un `Guid` nuevo en cada éxito.
- Las cuatro direcciones reservadas son constantes públicas de `FakeEmailSender`. Se comparan completas y sin distinguir mayúsculas.
- Otra dirección de `@simulated.test` no activa ningún escenario: se envía con éxito.
- Para `fail-then-succeed`, `FakeEmailSender` recuerda en memoria qué `NotificationId` ya fallaron, con una estructura segura ante llamadas concurrentes. Una llamada con el token ya cancelado no cuenta.
- Si el token ya está cancelado, cualquier escenario lanza `OperationCanceledException`.
- El simulador nunca devuelve `EmailErrorType.Timeout`. Lo usará quien llama al agotarse su límite de tiempo.
- El simulador no guarda más estado que ese, no accede a la red y no espera, salvo en el escenario de timeout.

## Plan de implementación

1. Crear en `NotificationDispatcher/Email` los archivos `EmailErrorType.cs`, `EmailSendRequest.cs`, `EmailSendResult.cs` e `IEmailSender.cs`. Cubrir `Success` y `Failure` en `NotificationDispatcher.Tests/Email/EmailSendResultTests.cs`. Prueba: `dotnet test NotificationDispatcher.slnx`.
2. Crear `FakeEmailSender.cs` con el envío exitoso y la comprobación del token. Probarlo en `NotificationDispatcher.Tests/Email/FakeEmailSenderTests.cs`. Prueba: `dotnet test NotificationDispatcher.slnx`.
3. Añadir el error temporal, el destinatario inválido y el fallo seguido de éxito, con sus tests. Prueba: `dotnet test NotificationDispatcher.slnx`.
4. Añadir el escenario de timeout. Su test comprueba que la tarea sigue pendiente, cancela el token y espera la excepción con un límite de seguridad. Prueba: `dotnet test NotificationDispatcher.slnx`.
5. Registrar `AddSingleton<IEmailSender, FakeEmailSender>()` en `Program.cs`. Prueba: `dotnet run --project NotificationDispatcher` arranca sin errores.
6. Actualizar `CLAUDE.md`: estado del proyecto, carpeta `Email/` y direcciones reservadas.

## Criterios de aceptación

- [x] Un destinatario normal devuelve `IsSuccess = true`, `ProviderMessageId` con prefijo `simulated-`, y `ErrorType` y `ErrorMessage` en `null`.
- [x] Dos envíos con éxito devuelven `ProviderMessageId` distintos.
- [x] `temporary-error@simulated.test` devuelve `TemporaryFailure` en dos llamadas seguidas.
- [x] `invalid-recipient@simulated.test` devuelve `InvalidRecipient`.
- [x] Todo fallo devuelve `IsSuccess = false`, `ErrorMessage` con texto y `ProviderMessageId` en `null`.
- [x] `timeout@simulated.test` no completa la tarea mientras el token no se cancela, y lanza `OperationCanceledException` al cancelarlo.
- [x] `fail-then-succeed@simulated.test` devuelve `TemporaryFailure` en la primera llamada con un `NotificationId` y éxito en la segunda.
- [x] Con otro `NotificationId`, la primera llamada vuelve a fallar.
- [x] `TIMEOUT@Simulated.Test` activa el escenario de timeout.
- [x] `timeout@example.com` y `otro@simulated.test` se envían con éxito.
- [x] Un token ya cancelado lanza `OperationCanceledException` también con un destinatario normal.
- [x] Las cuatro direcciones reservadas se aceptan como `recipient` en el constructor de `Notification`.
- [x] `Program.cs` registra `FakeEmailSender` como `IEmailSender` sin condicionarlo al entorno.
- [x] `CLAUDE.md` describe la carpeta `Email/` y las direcciones reservadas.
- [x] `dotnet build NotificationDispatcher.slnx` termina sin errores ni warnings de nulabilidad.
- [x] `dotnet test NotificationDispatcher.slnx` pasa todos los tests sin base de datos ni red.
- [x] La API arranca con `dotnet run --project NotificationDispatcher`.

## Decisiones

- **Sí:** elegir el escenario por destinatario. Permite mezclar escenarios sin reiniciar ni cambiar la configuración.
- **No:** un escenario global en `appsettings.json`. Solo permitiría uno a la vez.
- **Sí:** direcciones completas en `simulated.test`. El dominio `.test` está reservado y ninguna dirección real puede coincidir.
- **No:** mirar solo la parte local. `timeout@empresa.com` podría ser una dirección real.
- **Sí:** devolver `EmailSendResult`. Los fallos del proveedor son respuestas esperadas y quien llama decide si reintenta.
- **No:** excepciones para esos fallos. `DomainException` y `ConflictException` son errores del cliente de la API, no del proveedor.
- **Sí:** el timeout deja la llamada sin respuesta. Reproduce un servicio colgado y obliga a quien llama a poner un límite.
- **No:** devolver `Timeout` al instante o tras una espera. No probaría una llamada realmente colgada.
- **Sí:** `Timeout` en `EmailErrorType`, aunque el simulador no lo devuelva. Quien llama clasificará todos los fallos con un solo tipo.
- **Sí:** `NotificationId` en la petición y memoria en el fake para saber si ya falló. El contrato lleva solo datos propios de un envío.
- **No:** `AttemptNumber` en la petición. Solo lo necesitaría el fake.
- **Sí:** interfaz `IEmailSender`, aplicando el principio de inversión de dependencias (DIP). Quien envíe dependerá de la abstracción, y el proveedor real sustituirá al fake sin cambiarlo.
- **Sí:** `CancellationToken` obligatorio, sin valor por defecto. Olvidarlo dejaría colgado el escenario de timeout.
- **Sí:** registro en todos los entornos. Es la única implementación y la API arranca igual en cualquiera.
- **Sí:** singleton. La memoria de fallos debe conservarse entre llamadas.
- **No:** caso de uso de envío en esta spec. Exige decidir la política de reintentos.

## Riesgos

| Riesgo | Mitigación |
| --- | --- |
| Desplegado en producción, el sistema daría por enviados correos que nunca salen | Aceptado por ahora: nada llama todavía al proveedor. La spec del proveedor real debe cambiar el registro antes de producción. |
| Quien llama pasa `CancellationToken.None` y el escenario de timeout no termina nunca | El token es obligatorio en la firma. La spec del envío debe definir el límite de tiempo. |
| `OperationCanceledException` llega igual por límite de tiempo que por apagado de la aplicación | La spec del envío debe distinguirlos comprobando qué token se canceló. |
| Con `MaxAttempts = 1`, `fail-then-succeed` nunca llega al éxito | El valor actual es 2. Queda documentado aquí. |
| Al reiniciar la aplicación se olvida qué notificaciones ya fallaron, y la siguiente llamada vuelve a fallar | Aceptado: solo afecta a pruebas con `fail-then-succeed`. |

## Lo que **no** entra en esta spec

- Caso de uso de envío y cambios de estado de la `Notification`.
- Límite de tiempo y política de reintentos.
- Worker.
- Proveedor real.
- Persistencia de `ProviderMessageId`.
- Endpoints HTTP.

Cada uno de estos puntos, si se hace, irá en su propia spec.
