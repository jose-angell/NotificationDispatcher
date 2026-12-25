using Microsoft.EntityFrameworkCore;
using NotificationDispatcher.Application;
using NotificationDispatcher.Email;
using NotificationDispatcher.ErrorHandling;
using NotificationDispatcher.Options;
using NotificationDispatcher.Persistence;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.Configure<NotificationProcessingOptions>(
    builder.Configuration.GetSection(NotificationProcessingOptions.SectionName));

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("NotificationDispatcher")));

builder.Services.AddScoped<NotificationService>();
builder.Services.AddSingleton<IEmailSender, FakeEmailSender>();
builder.Services.AddErrorHandling();

var app = builder.Build();

// Configure the HTTP request pipeline.

app.UseErrorHandling();

app.UseHttpsRedirection();

var summaries = new[]
{
    "Freezing", "Bracing", "Chilly", "Cool", "Mild", "Warm", "Balmy", "Hot", "Sweltering", "Scorching"
};

app.MapGet("/weatherforecast", () =>
{
    var forecast = Enumerable.Range(1, 5).Select(index =>
        new WeatherForecast
        (
            DateOnly.FromDateTime(DateTime.Now.AddDays(index)),
            Random.Shared.Next(-20, 55),
            summaries[Random.Shared.Next(summaries.Length)]
        ))
        .ToArray();
    return forecast;
});

app.Run();

internal record WeatherForecast(DateOnly Date, int TemperatureC, string? Summary)
{
    public int TemperatureF => 32 + (int)(TemperatureC / 0.5556);
}
