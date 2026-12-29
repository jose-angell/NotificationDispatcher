using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.HttpResults;
using NotificationDispatcher.Application;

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
}
