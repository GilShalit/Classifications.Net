using Classifications.Net.Client.Models;
using Classifications.Net.Client.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;

namespace Classifications.Net.Client.Components;

public partial class SchemaConfigCard
{
    [Inject] private ISchemaStorageService SchemaStorage { get; set; } = default!;
    [Inject] private IPromptGeneratorService PromptGenerator { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Parameter] public AnalysisSchema? Schema { get; set; }
    [Parameter] public EventCallback<AnalysisSchema?> SchemaChanged { get; set; }
    [Parameter] public bool IsExpanded { get; set; }
    [Parameter] public EventCallback<bool> IsExpandedChanged { get; set; }

    private string? schemaMessage;
    private bool schemaMessageIsError;

    private string GeneratedPrompt => Schema != null 
        ? PromptGenerator.GeneratePrompt(Schema) 
        : "No schema loaded";

    private async Task OnToggle()
    {
        IsExpanded = !IsExpanded;
        await IsExpandedChanged.InvokeAsync(IsExpanded);
    }

    private async Task OnExport()
    {
        if (Schema == null) return;
        
        try
        {
            var json = SchemaStorage.ExportToJson(Schema);
            var fileName = $"schema-{Schema.Name.ToLower().Replace(" ", "-")}-{DateTime.Now:yyyy-MM-dd}.json";
            
            await JS.InvokeVoidAsync("downloadFile", fileName, json, "application/json");
            
            schemaMessage = "Schema exported successfully!";
            schemaMessageIsError = false;
        }
        catch (InvalidOperationException ex)
        {
            schemaMessage = ex.Message;
            schemaMessageIsError = true;
        }
        catch (Exception ex)
        {
            schemaMessage = $"Export failed: {ex.Message}";
            schemaMessageIsError = true;
        }
        ClearSchemaMessageAfterDelay();
    }

    private async Task HandleImport(InputFileChangeEventArgs e)
    {
        try
        {
            var file = e.File;
            if (file == null) return;

            using var stream = file.OpenReadStream();
            using var reader = new System.IO.StreamReader(stream);
            var json = await reader.ReadToEndAsync();

            var importedSchema = SchemaStorage.ImportFromJson(json);
            if (importedSchema == null)
            {
                schemaMessage = "Failed to parse schema file. Please ensure it's valid JSON.";
                schemaMessageIsError = true;
                ClearSchemaMessageAfterDelay();
                return;
            }

            Schema = importedSchema;
            await SchemaStorage.SaveSchemaAsync(Schema);
            await SchemaChanged.InvokeAsync(Schema);
            
            //IsExpanded = false;
            //await IsExpandedChanged.InvokeAsync(IsExpanded);
            
            schemaMessage = $"Schema '{Schema.Name}' imported successfully!";
            schemaMessageIsError = false;
            ClearSchemaMessageAfterDelay();
        }
        catch (Exception ex)
        {
            schemaMessage = $"Error importing schema: {ex.Message}";
            schemaMessageIsError = true;
            ClearSchemaMessageAfterDelay();
        }
    }

    private void ClearSchemaMessageAfterDelay()
    {
        _ = Task.Delay(3000).ContinueWith(_ =>
        {
            schemaMessage = null;
            InvokeAsync(StateHasChanged);
        });
    }

    private async Task OnPostProcessingToggle(ChangeEventArgs e)
    {
        if (Schema == null) return;

        Schema.EnablePostProcessing = e.Value is true;
        await SchemaStorage.SaveSchemaAsync(Schema);
        await SchemaChanged.InvokeAsync(Schema);
    }
}
