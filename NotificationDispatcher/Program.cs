using Microsoft.EntityFrameworkCore;
using NotificationDispatcher.Email;
using NotificationDispatcher.Endpoints;
using NotificationDispatcher.ErrorHandling;
using NotificationDispatcher.Persistence;
using NotificationDispatcher.Processing;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("NotificationDispatcher")));

builder.Services.AddSingleton<IEmailSender, FakeEmailSender>();
builder.Services.AddErrorHandling();
builder.Services.AddNotificationEndpoints();
builder.Services.AddNotificationProcessing(builder.Configuration);
builder.Services.AddOpenApi();

var app = builder.Build();

// Configure the HTTP request pipeline.

app.UseErrorHandling();

app.UseHttpsRedirection();

app.MapNotificationEndpoints();

// La API no tiene autenticación: su descripción solo se publica en desarrollo.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference();
}

app.Run();
