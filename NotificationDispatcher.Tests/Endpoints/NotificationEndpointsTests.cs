using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NotificationDispatcher.Domain;
using NotificationDispatcher.Endpoints;
using NotificationDispatcher.ErrorHandling;
using NotificationDispatcher.Persistence;

namespace NotificationDispatcher.Tests.Endpoints;

public class NotificationEndpointsTests
{
    private static readonly object ValidRequest =
        new { recipient = "to@example.com", subject = "Hi", message = "Body" };

    [Fact]
    public async Task Post_WithValidData_Returns202AndSavesPendingNotification()
    {
        await using var host = await TestApp.StartAsync();

        var response = await host.Client.PostAsJsonAsync("/notifications", ValidRequest);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await ReadJsonAsync(response);
        var saved = Assert.Single(await host.GetNotificationsAsync());
        Assert.Equal(saved.Id, body.GetProperty("id").GetGuid());
        Assert.Equal(NotificationStatus.Pending, saved.Status);
        Assert.Equal($"/notifications/{saved.Id}", response.Headers.Location?.AbsolutePath);
    }

    [Fact]
    public async Task Get_OnLocationHeader_ReturnsTheNotification()
    {
        await using var host = await TestApp.StartAsync();
        var created = await host.Client.PostAsJsonAsync("/notifications", ValidRequest);
        var id = (await ReadJsonAsync(created)).GetProperty("id").GetGuid();

        var response = await host.Client.GetAsync(created.Headers.Location);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal(id, body.GetProperty("id").GetGuid());
        Assert.Equal("Pending", body.GetProperty("status").GetString());
        // Solo los siete campos del resultado, sin datos personales.
        Assert.Equal(
            ["id", "status", "attemptCount", "lastAttemptAt", "nextAttemptAt", "lastError", "sentAt"],
            body.EnumerateObject().Select(property => property.Name));
    }

    [Theory]
    [InlineData("""{ "recipient": "not-an-email", "subject": "Hi", "message": "Body" }""",
        "Recipient is not a valid email address.")]
    [InlineData("""{ "subject": "Hi", "message": "Body" }""", "Recipient is required.")]
    public async Task Post_WithInvalidRecipient_Returns400AndSavesNothing(string json, string detail)
    {
        await using var host = await TestApp.StartAsync();
        using var content = new StringContent(json, Encoding.UTF8, "application/json");

        var response = await host.Client.PostAsync("/notifications", content);

        var problem = await AssertProblemAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal(detail, problem.GetProperty("detail").GetString());
        Assert.Empty(await host.GetNotificationsAsync());
    }

    [Theory]
    [InlineData("", "application/json", HttpStatusCode.BadRequest, "Development")]
    [InlineData("", "application/json", HttpStatusCode.BadRequest, "Production")]
    [InlineData("{ not json", "application/json", HttpStatusCode.BadRequest, "Development")]
    [InlineData("{ not json", "application/json", HttpStatusCode.BadRequest, "Production")]
    [InlineData("hello", "text/plain", HttpStatusCode.UnsupportedMediaType, "Development")]
    [InlineData("hello", "text/plain", HttpStatusCode.UnsupportedMediaType, "Production")]
    public async Task Post_WithUnreadableBody_ReturnsProblem(
        string body, string contentType, HttpStatusCode status, string environment)
    {
        await using var host = await TestApp.StartAsync(environment);
        using var content = new StringContent(body, Encoding.UTF8, contentType);

        var response = await host.Client.PostAsync("/notifications", content);

        await AssertProblemAsync(response, status);
        Assert.Empty(await host.GetNotificationsAsync());
    }

    [Theory]
    [InlineData("/notifications/6f1c1f5e-0d5b-4a43-9a53-1a3c6f0f9b11")]
    [InlineData("/notifications/not-a-guid")]
    public async Task Get_WithUnknownId_Returns404(string path)
    {
        await using var host = await TestApp.StartAsync();

        var response = await host.Client.GetAsync(path);

        await AssertProblemAsync(response, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Cancel_PendingNotification_Returns204AndThen409()
    {
        await using var host = await TestApp.StartAsync();
        var notification = NewNotification(minutes: 0);
        await host.SeedAsync(notification);
        var path = $"/notifications/{notification.Id}";

        var response = await host.Client.PostAsync($"{path}/cancel", content: null);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        var saved = await ReadJsonAsync(await host.Client.GetAsync(path));
        Assert.Equal("Cancelled", saved.GetProperty("status").GetString());

        var repeated = await host.Client.PostAsync($"{path}/cancel", content: null);
        await AssertProblemAsync(repeated, HttpStatusCode.Conflict);
    }

    [Theory]
    [InlineData("/notifications/6f1c1f5e-0d5b-4a43-9a53-1a3c6f0f9b11/cancel")]
    [InlineData("/notifications/not-a-guid/cancel")]
    public async Task Cancel_WithUnknownId_Returns404(string path)
    {
        await using var host = await TestApp.StartAsync();

        var response = await host.Client.PostAsync(path, content: null);

        await AssertProblemAsync(response, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task List_WithoutParameters_ReturnsFirstPageNewestFirst()
    {
        await using var host = await TestApp.StartAsync();
        var seeded = Enumerable.Range(0, 25).Select(NewNotification).ToArray();
        await host.SeedAsync(seeded);

        var response = await host.Client.GetAsync("/notifications");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal(1, body.GetProperty("page").GetInt32());
        Assert.Equal(20, body.GetProperty("pageSize").GetInt32());
        Assert.Equal(25, body.GetProperty("totalCount").GetInt32());
        var items = body.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(
            seeded.Reverse().Take(20).Select(n => n.Id),
            items.Select(item => item.GetProperty("id").GetGuid()));
        // Ningún dato personal: ni sender, ni recipient, ni subject, ni message.
        Assert.Equal(
            ["id", "status", "attemptCount", "lastAttemptAt", "nextAttemptAt", "lastError", "sentAt", "createdAt"],
            items[0].EnumerateObject().Select(property => property.Name));
    }

    [Theory]
    [InlineData(2, 5)]
    [InlineData(3, 0)]
    public async Task List_WithPage_ReturnsThatPage(int page, int count)
    {
        await using var host = await TestApp.StartAsync();
        await host.SeedAsync(Enumerable.Range(0, 25).Select(NewNotification).ToArray());

        var body = await ReadJsonAsync(await host.Client.GetAsync($"/notifications?page={page}"));

        Assert.Equal(count, body.GetProperty("items").GetArrayLength());
        Assert.Equal(25, body.GetProperty("totalCount").GetInt32());
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("Failed")]
    public async Task List_WithStatus_ReturnsOnlyThatStatus(string status)
    {
        await using var host = await TestApp.StartAsync();
        var failed = NewNotification(minutes: 0);
        failed.AssignSender("from@example.com", failed.CreatedAt);
        failed.StartProcessing(failed.CreatedAt, maxAttempts: 2);
        failed.MarkAsFailed("boom", failed.CreatedAt);
        await host.SeedAsync(failed, NewNotification(minutes: 1));

        var body = await ReadJsonAsync(await host.Client.GetAsync($"/notifications?status={status}"));

        var item = Assert.Single(body.GetProperty("items").EnumerateArray());
        Assert.Equal(failed.Id, item.GetProperty("id").GetGuid());
        Assert.Equal("Failed", item.GetProperty("status").GetString());
        Assert.Equal(1, body.GetProperty("totalCount").GetInt32());
    }

    [Theory]
    [InlineData("status=unknown", "Status is not valid.")]
    [InlineData("status=0", "Status is not valid.")]
    [InlineData("status=Pending,Sent", "Status is not valid.")]
    [InlineData("status=", "Status is not valid.")]
    [InlineData("page=0", "Page must be between 1 and 1000000.")]
    [InlineData("page=1000001", "Page must be between 1 and 1000000.")]
    [InlineData("pageSize=0", "PageSize must be between 1 and 100.")]
    [InlineData("pageSize=101", "PageSize must be between 1 and 100.")]
    public async Task List_WithInvalidParameter_Returns400(string query, string detail)
    {
        await using var host = await TestApp.StartAsync();

        var response = await host.Client.GetAsync($"/notifications?{query}");

        var problem = await AssertProblemAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal(detail, problem.GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData("page=abc", "Development")]
    [InlineData("page=abc", "Production")]
    [InlineData("pageSize=abc", "Development")]
    [InlineData("pageSize=abc", "Production")]
    public async Task List_WithNonNumericParameter_Returns400(string query, string environment)
    {
        await using var host = await TestApp.StartAsync(environment);

        var response = await host.Client.GetAsync($"/notifications?{query}");

        await AssertProblemAsync(response, HttpStatusCode.BadRequest);
    }

    private static Notification NewNotification(int minutes) => new(
        sender: null, "to@example.com", "Hi", "Body",
        new DateTime(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc).AddMinutes(minutes));

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    private static async Task<JsonElement> AssertProblemAsync(
        HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return await ReadJsonAsync(response);
    }

    // Host mínimo con los endpoints y el manejo de errores de Program.cs, sin worker ni PostgreSQL.
    private sealed class TestApp(WebApplication app) : IAsyncDisposable
    {
        public HttpClient Client { get; } = app.GetTestClient();

        public async Task SeedAsync(params Notification[] notifications)
        {
            await using var scope = app.Services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            context.Notifications.AddRange(notifications);
            await context.SaveChangesAsync();
        }

        public async Task<List<Notification>> GetNotificationsAsync()
        {
            await using var scope = app.Services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            return await context.Notifications.AsNoTracking().ToListAsync();
        }

        public static async Task<TestApp> StartAsync(string? environment = null)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = environment ?? Environments.Production
            });
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            // El nombre se fija fuera del lambda para que todas las peticiones compartan la base.
            var databaseName = Guid.NewGuid().ToString();
            builder.Services.AddDbContext<AppDbContext>(options => options.UseInMemoryDatabase(databaseName));
            builder.Services.AddErrorHandling();
            builder.Services.AddNotificationEndpoints();

            var app = builder.Build();
            app.UseErrorHandling();
            app.MapNotificationEndpoints();

            await app.StartAsync();
            return new TestApp(app);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.DisposeAsync();
        }
    }
}
