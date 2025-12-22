using Classifications.Net.Api.Services;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = FunctionsApplication.CreateBuilder(args);

builder.ConfigureFunctionsWebApplication();

// Register HTTP clients for services that make direct HTTP calls
builder.Services.AddHttpClient<IGoogleDriveService, GoogleDriveService>();
builder.Services.AddHttpClient<IGeminiService, GeminiService>()
.ConfigureHttpClient(client =>
    {
        // Extended timeout for large file uploads (e.g., 10 minutes)
        client.Timeout = TimeSpan.FromMinutes(10);
    });

// GeminiBatchService needs both HttpClient and IGeminiService
builder.Services.AddHttpClient<IGeminiBatchService, GeminiBatchService>()
    .ConfigureHttpClient(client => { /* default config */ });

// GeminiSequentialService orchestrates using IGeminiService (no direct HTTP)
builder.Services.AddScoped<IGeminiSequentialService, GeminiSequentialService>();

builder.Services
    .AddApplicationInsightsTelemetryWorkerService()
    .ConfigureFunctionsApplicationInsights();

builder.Build().Run();
