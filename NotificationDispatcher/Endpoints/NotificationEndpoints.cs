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
        var group = app.MapGroup("/notifications");

        group.MapPost("", CreateAsync);
        group.MapGet("/{id:guid}", GetByIdAsync).WithName(GetByIdRouteName);
        group.MapGet("", ListAsync);
        group.MapPost("/{id:guid}/cancel", CancelAsync);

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
