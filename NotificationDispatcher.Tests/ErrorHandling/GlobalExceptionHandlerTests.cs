using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NotificationDispatcher.Domain.Exceptions;
using NotificationDispatcher.ErrorHandling;

namespace NotificationDispatcher.Tests.ErrorHandling;

public class GlobalExceptionHandlerTests
{
    private const string SecretMessage = "secret-detail";

    [Theory]
    [InlineData("/domain", HttpStatusCode.BadRequest)]
    [InlineData("/not-found", HttpStatusCode.NotFound)]
    [InlineData("/conflict", HttpStatusCode.Conflict)]
    public async Task CustomException_ReturnsItsStatusAndMessage(string path, HttpStatusCode status)
    {
        await using var host = await TestApp.StartAsync();

        var response = await host.Client.GetAsync($"{path}?x=1");

        var problem = await AssertProblemAsync(response, status, path);
        Assert.Equal(SecretMessage, problem.GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData("/argument", "Development")]
    [InlineData("/argument", "Production")]
    [InlineData("/unexpected", "Development")]
    [InlineData("/unexpected", "Production")]
    public async Task UnexpectedException_Returns500WithoutExceptionData(string path, string environment)
    {
        await using var host = await TestApp.StartAsync(environment);

        var response = await host.Client.GetAsync(path);

        var problem = await AssertProblemAsync(response, HttpStatusCode.InternalServerError, path);
        Assert.Equal("An unexpected error occurred.", problem.GetProperty("detail").GetString());

        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(SecretMessage, body);
        // Cubre tanto el nombre del tipo como el stack trace.
        Assert.DoesNotContain("Exception", body);
        Assert.DoesNotContain(nameof(GlobalExceptionHandlerTests), body);
    }

    [Fact]
    public async Task BadHttpRequestException_KeepsItsStatusCode()
    {
        await using var host = await TestApp.StartAsync();

        var response = await host.Client.GetAsync("/bad-request");

        var problem = await AssertProblemAsync(response, HttpStatusCode.RequestEntityTooLarge, "/bad-request");
        Assert.Equal("The request could not be read.", problem.GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task MalformedJson_Returns400(string environment)
    {
        await using var host = await TestApp.StartAsync(environment);
        using var content = new StringContent("{ not json", Encoding.UTF8, "application/json");

        var response = await host.Client.PostAsync("/payload", content);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "/payload");
    }

    [Fact]
    public async Task UnknownRoute_Returns404()
    {
        await using var host = await TestApp.StartAsync();

        var response = await host.Client.GetAsync("/missing");

        await AssertProblemAsync(response, HttpStatusCode.NotFound, "/missing");
    }

    [Fact]
    public async Task WrongMethod_Returns405()
    {
        await using var host = await TestApp.StartAsync();

        var response = await host.Client.DeleteAsync("/conflict");

        await AssertProblemAsync(response, HttpStatusCode.MethodNotAllowed, "/conflict");
    }

    [Fact]
    public async Task ClientWithoutJsonSupport_GetsStatusWithoutBody()
    {
        await using var host = await TestApp.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/conflict");
        request.Headers.Add("Accept", "text/html");

        var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task UnexpectedException_LogsOneErrorWithTheException()
    {
        await using var host = await TestApp.StartAsync();

        await host.Client.GetAsync("/unexpected");

        var error = Assert.Single(host.Logs, log => log.Level >= LogLevel.Error);
        Assert.Equal(typeof(GlobalExceptionHandler).FullName, error.Category);
        Assert.Equal(SecretMessage, error.Exception?.Message);
    }

    [Theory]
    [InlineData("/domain")]
    [InlineData("/not-found")]
    [InlineData("/conflict")]
    public async Task CustomException_LogsOnlyAWarning(string path)
    {
        await using var host = await TestApp.StartAsync();

        await host.Client.GetAsync(path);

        var warning = Assert.Single(host.Logs, log => log.Category == typeof(GlobalExceptionHandler).FullName);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Equal(SecretMessage, warning.Message);
        Assert.Null(warning.Exception);
        Assert.DoesNotContain(host.Logs, log => log.Level >= LogLevel.Error);
    }

    private static async Task<JsonElement> AssertProblemAsync(
        HttpResponseMessage response, HttpStatusCode status, string path)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var problem = document.RootElement.Clone();

        Assert.False(string.IsNullOrEmpty(problem.GetProperty("type").GetString()));
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("title").GetString()));
        Assert.Equal((int)status, problem.GetProperty("status").GetInt32());
        Assert.Equal(path, problem.GetProperty("instance").GetString());
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("traceId").GetString()));

        return problem;
    }

    private sealed record Payload(string Value);

    private sealed record LogEntry(string Category, LogLevel Level, string Message, Exception? Exception);

    // Host mínimo con la misma configuración de errores que Program.cs, sin base de datos.
    private sealed class TestApp(WebApplication app, ConcurrentQueue<LogEntry> logs) : IAsyncDisposable
    {
        public HttpClient Client { get; } = app.GetTestClient();

        public IEnumerable<LogEntry> Logs => logs;

        public static async Task<TestApp> StartAsync(string? environment = null)
        {
            var logs = new ConcurrentQueue<LogEntry>();
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = environment ?? Environments.Production
            });
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders().AddProvider(new CapturingLoggerProvider(logs));
            builder.Services.AddErrorHandling();

            var app = builder.Build();
            app.UseErrorHandling();

            app.MapGet("/domain", IResult () => throw new DomainException(SecretMessage));
            app.MapGet("/not-found", IResult () => throw new NotFoundException(SecretMessage));
            app.MapGet("/conflict", IResult () => throw new ConflictException(SecretMessage));
            app.MapGet("/argument", IResult () => throw new ArgumentException(SecretMessage));
            app.MapGet("/unexpected", IResult () => throw new Exception(SecretMessage));
            app.MapGet("/bad-request", IResult () =>
                throw new BadHttpRequestException(SecretMessage, StatusCodes.Status413PayloadTooLarge));
            app.MapPost("/payload", (Payload payload) => payload);

            await app.StartAsync();
            return new TestApp(app, logs);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.DisposeAsync();
        }
    }

    private sealed class CapturingLoggerProvider(ConcurrentQueue<LogEntry> logs) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, logs);

        public void Dispose()
        {
        }
    }

    private sealed class CapturingLogger(string category, ConcurrentQueue<LogEntry> logs) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            logs.Enqueue(new LogEntry(category, logLevel, formatter(state, exception), exception));
    }
}
