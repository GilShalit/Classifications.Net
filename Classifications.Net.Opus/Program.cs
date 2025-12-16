using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Classifications.Net.Opus;
using Classifications.Net.Opus.Services;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// Register HttpClient for API calls
builder.Services.AddScoped(sp => new HttpClient 
{ 
    BaseAddress = new Uri(builder.HostEnvironment.BaseAddress),
    Timeout = TimeSpan.FromMinutes(5) // Longer timeout for document analysis
});

// Register application services
builder.Services.AddScoped<ILocalStorageService, LocalStorageService>();
builder.Services.AddScoped<IGoogleAuthService, GoogleAuthService>();
builder.Services.AddScoped<IGoogleDriveService, GoogleDriveService>();
builder.Services.AddScoped<IGeminiResponseParserService, GeminiResponseParserService>();
builder.Services.AddScoped<IDocumentAnalyzerService, DocumentAnalyzerService>();
builder.Services.AddScoped<IBatchAnalyzerService, BatchAnalyzerService>();
builder.Services.AddScoped<ISchemaStorageService, SchemaStorageService>();
builder.Services.AddScoped<IPromptGeneratorService, PromptGeneratorService>();
builder.Services.AddScoped<ICsvExportService, CsvExportService>();

// Azure Functions API services
builder.Services.AddScoped<IAzureDocumentAnalyzerService, AzureDocumentAnalyzerService>();
builder.Services.AddScoped<IAzureBatchAnalyzerService, AzureBatchAnalyzerService>();

await builder.Build().RunAsync();
