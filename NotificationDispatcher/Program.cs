using Microsoft.EntityFrameworkCore;
using NotificationDispatcher.Email;
using NotificationDispatcher.Endpoints;
using NotificationDispatcher.ErrorHandling;
using NotificationDispatcher.Persistence;
using NotificationDispatcher.Processing;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("NotificationDispatcher")));

builder.Services.AddSingleton<IEmailSender, FakeEmailSender>();
builder.Services.AddErrorHandling();
builder.Services.AddNotificationEndpoints();
builder.Services.AddNotificationProcessing(builder.Configuration);

var app = builder.Build();

// Configure the HTTP request pipeline.

app.UseErrorHandling();

app.UseHttpsRedirection();

app.MapNotificationEndpoints();

app.Run();
