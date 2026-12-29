using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.HttpResults;
using NotificationDispatcher.Application;
using NotificationDispatcher.Domain;
using NotificationDispatcher.Domain.Exceptions;

namespace NotificationDispatcher.Endpoints;

public static class NotificationEndpoints
{
    private const string GetByIdRouteName = "GetNotificationById";

    public static IServiceCollection AddNotificationEndpoints(this IServiceCollection services)
    {
        services.AddScoped<NotificationService>();
        // Los estados viajan como texto, igual que se guardan en la base de datos.
        services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

        return services;
    }

    public static IEndpointRouteBuilder MapNotificationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/notifications").WithTags("Notifications");

        // El código de éxito lo declara el tipo de retorno de cada método; aquí van los errores.
        group.MapPost("", CreateAsync)
            .WithName("CreateNotification")
            .WithSummary("Registra una notificación para enviarla en segundo plano.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType);

        group.MapGet("/{id:guid}", GetByIdAsync)
            .WithName(GetByIdRouteName)
            .WithSummary("Consulta el estado de una notificación.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("", ListAsync)
            .WithName("ListNotifications")
            .WithSummary("Lista las notificaciones, las más recientes primero.")
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapPost("/{id:guid}/cancel", CancelAsync)
            .WithName("CancelNotification")
            .WithSummary("Cancela una notificación pendiente.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return app;
    }

    // 202: la solicitud queda guardada, pero el correo lo envía después el worker.
    private static async Task<AcceptedAtRoute<CreateNotificationResponse>> CreateAsync(
        CreateNotificationRequest request, NotificationService service, CancellationToken cancellationToken)
    {
        var id = await service.CreateNotificationAsync(request, cancellationToken);

        return TypedResults.AcceptedAtRoute(new CreateNotificationResponse(id), GetByIdRouteName, new { id });
    }

    private static async Task<Ok<NotificationResultResponse>> GetByIdAsync(
        Guid id, NotificationService service, CancellationToken cancellationToken) =>
        TypedResults.Ok(await service.GetNotificationByIdAsync(id, cancellationToken));

    private static async Task<Ok<NotificationListResponse>> ListAsync(
        NotificationService service,
        CancellationToken cancellationToken,
        string? status = null,
        int page = 1,
        int pageSize = NotificationService.DefaultPageSize) =>
        TypedResults.Ok(await service.ListNotificationsAsync(
            ParseStatus(status), page, pageSize, cancellationToken));

    private static async Task<NoContent> CancelAsync(
        Guid id, NotificationService service, CancellationToken cancellationToken)
    {
        await service.CancelNotificationAsync(id, cancellationToken);

        return TypedResults.NoContent();
    }

    // Se compara por nombre: Enum.TryParse también aceptaría números y listas como "Pending,Sent".
    private static NotificationStatus? ParseStatus(string? status)
    {
        if (status is null)
            return null;

        foreach (var value in Enum.GetValues<NotificationStatus>())
        {
            if (string.Equals(value.ToString(), status, StringComparison.OrdinalIgnoreCase))
                return value;
        }

        throw new DomainException("Status is not valid.");
    }
}
