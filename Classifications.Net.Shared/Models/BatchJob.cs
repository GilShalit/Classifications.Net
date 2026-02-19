using System.Text.Json.Serialization;

namespace Classifications.Net.Shared.Models;

/// <summary>
/// Batch job processing states
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BatchJobState
{
    Pending,
    Processing,
    Completed,
    PartiallyCompleted,
    Failed,
    Cancelled
}

/// <summary>
/// Phases of True Batch API processing
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TrueBatchPhase
{
    Initializing,
    CreatingCache,
    UploadingFiles,
    CreatingJsonl,
    SubmittingBatch,
    WaitingForCompletion,
    RetrievingResults,
    CleaningUp,
    Completed,
    Failed
}

/// <summary>
/// Individual file result from batch processing
/// </summary>
public class BatchFileResult
{
    [JsonPropertyName("fileId")]
    public string FileId { get; set; } = string.Empty;
    
    [JsonPropertyName("fileName")]
    public string FileName { get; set; } = string.Empty;
    
    [JsonPropertyName("rawText")]
    public string? RawText { get; set; }
    
    [JsonPropertyName("processedAt")]
    public DateTime ProcessedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Individual file error from batch processing
/// </summary>
public class BatchFileError
{
    [JsonPropertyName("fileId")]
    public string FileId { get; set; } = string.Empty;
    
    [JsonPropertyName("fileName")]
    public string FileName { get; set; } = string.Empty;
    
    [JsonPropertyName("error")]
    public string Error { get; set; } = string.Empty;
}

/// <summary>
/// File mapping from Drive file ID to Gemini file URI
/// </summary>
public class TrueBatchFileMapping
{
    [JsonPropertyName("fileId")]
    public string FileId { get; set; } = string.Empty;
    
    [JsonPropertyName("fileName")]
    public string FileName { get; set; } = string.Empty;
    
    [JsonPropertyName("geminiFileUri")]
    public string GeminiFileUri { get; set; } = string.Empty;
    
    [JsonPropertyName("geminiFileName")]
    public string? GeminiFileName { get; set; }
}

/// <summary>
/// Entry mapping a JSONL line index to a file
/// </summary>
public class LineMappingEntry
{
    [JsonPropertyName("lineIndex")]
    public int LineIndex { get; set; }

    /// <summary>
    /// The key used in the JSONL request line, for reliable correlation with output lines.
    /// </summary>
    [JsonPropertyName("key")]
    public string? Key { get; set; }

    [JsonPropertyName("fileId")]
    public string FileId { get; set; } = string.Empty;

    [JsonPropertyName("fileName")]
    public string FileName { get; set; } = string.Empty;

    [JsonPropertyName("geminiFileUri")]
    public string? GeminiFileUri { get; set; }
}

/// <summary>
/// Stats about the batch job from Gemini API
/// </summary>
public class GeminiBatchStats
{
    [JsonPropertyName("requestCount")]
    public string? RequestCount { get; set; }
    
    [JsonPropertyName("pendingRequestCount")]
    public string? PendingRequestCount { get; set; }
    
    [JsonPropertyName("successfulRequestCount")]
    public string? SuccessfulRequestCount { get; set; }
    
    [JsonPropertyName("failedRequestCount")]
    public string? FailedRequestCount { get; set; }
    
    [JsonIgnore]
    public int TotalRequests => int.TryParse(RequestCount, out var v) ? v : 0;
    
    [JsonIgnore]
    public int CompletedRequests => int.TryParse(SuccessfulRequestCount, out var v) ? v : 0;
    
    [JsonIgnore]
    public int PendingRequests => int.TryParse(PendingRequestCount, out var v) ? v : 0;
    
    [JsonIgnore]
    public int FailedRequests => int.TryParse(FailedRequestCount, out var v) ? v : 0;
}

