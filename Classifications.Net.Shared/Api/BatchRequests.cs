using System.Text.Json.Serialization;
using Classifications.Net.Shared.Models;

namespace Classifications.Net.Shared.Api;

#region Context Cache

/// <summary>
/// Request to create a context cache for batch processing
/// </summary>
public class CreateContextCacheRequest
{
    [JsonPropertyName("prompt")]
    public string Prompt { get; set; } = string.Empty;
    
    [JsonPropertyName("geminiApiKey")]
    public string GeminiApiKey { get; set; } = string.Empty;
    
    [JsonPropertyName("geminiModel")]
    public string GeminiModel { get; set; } = "gemini-3-flash-preview";
    
    /// <summary>
    /// Time-to-live in seconds (default 2 hours)
    /// </summary>
    [JsonPropertyName("ttlSeconds")]
    public int TtlSeconds { get; set; } = 7200;
}

/// <summary>
/// Response from context cache creation
/// </summary>
public class CreateContextCacheResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }
    
    /// <summary>
    /// The Gemini server-side cache name (e.g., "cachedContents/abc123")
    /// </summary>
    [JsonPropertyName("geminiCacheName")]
    public string? GeminiCacheName { get; set; }
    
    [JsonPropertyName("expiresAt")]
    public DateTime? ExpiresAt { get; set; }
    
    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

/// <summary>
/// Request to delete a context cache
/// </summary>
public class DeleteContextCacheRequest
{
    [JsonPropertyName("geminiCacheName")]
    public string GeminiCacheName { get; set; } = string.Empty;
    
    [JsonPropertyName("geminiApiKey")]
    public string GeminiApiKey { get; set; } = string.Empty;
}

/// <summary>
/// Response from context cache deletion
/// </summary>
public class DeleteContextCacheResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }
    
    [JsonPropertyName("alreadyDeleted")]
    public bool AlreadyDeleted { get; set; }
    
    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

#endregion

#region File Upload

/// <summary>
/// Single file item for batch upload
/// </summary>
public class BatchFileItem
{
    [JsonPropertyName("fileId")]
    public string FileId { get; set; } = string.Empty;
    
    [JsonPropertyName("fileName")]
    public string FileName { get; set; } = string.Empty;
    
    [JsonPropertyName("fileSize")]
    public string? FileSize { get; set; }
}

/// <summary>
/// Request to upload files to Gemini File API
/// </summary>
public class UploadFilesToGeminiRequest
{
    [JsonPropertyName("files")]
    public List<BatchFileItem> Files { get; set; } = new();
    
    [JsonPropertyName("accessToken")]
    public string AccessToken { get; set; } = string.Empty;
    
    [JsonPropertyName("geminiApiKey")]
    public string GeminiApiKey { get; set; } = string.Empty;
    
    [JsonPropertyName("batchId")]
    public string? BatchId { get; set; }
    
    [JsonPropertyName("chunkIndex")]
    public int ChunkIndex { get; set; }
}

/// <summary>
/// Response from file upload
/// </summary>
public class UploadFilesToGeminiResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }
    
    [JsonPropertyName("batchId")]
    public string? BatchId { get; set; }
    
    [JsonPropertyName("uploadedFiles")]
    public int UploadedFiles { get; set; }
    
    [JsonPropertyName("failedFiles")]
    public int FailedFiles { get; set; }
    
    [JsonPropertyName("totalFiles")]
    public int TotalFiles { get; set; }
    
    [JsonPropertyName("fileMappings")]
    public Dictionary<string, TrueBatchFileMapping>? FileMappings { get; set; }
    
    [JsonPropertyName("errors")]
    public List<BatchFileError> Errors { get; set; } = new();
    
    [JsonPropertyName("isComplete")]
    public bool IsComplete { get; set; }
    
    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

#endregion

#region JSONL Creation

/// <summary>
/// Request to create batch JSONL file
/// </summary>
public class CreateBatchJsonlRequest
{
    [JsonPropertyName("fileMappings")]
    public Dictionary<string, TrueBatchFileMapping> FileMappings { get; set; } = new();
    
    [JsonPropertyName("prompt")]
    public string? Prompt { get; set; }
    
    [JsonPropertyName("geminiCacheName")]
    public string? GeminiCacheName { get; set; }
    
    [JsonPropertyName("geminiModel")]
    public string GeminiModel { get; set; } = "gemini-3-flash-preview";
    
    [JsonPropertyName("batchId")]
    public string BatchId { get; set; } = string.Empty;
}

/// <summary>
/// Response from JSONL creation
/// </summary>
public class CreateBatchJsonlResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }
    
    [JsonPropertyName("batchId")]
    public string? BatchId { get; set; }
    
    [JsonPropertyName("jsonlLineCount")]
    public int JsonlLineCount { get; set; }
    
    [JsonPropertyName("jsonlContent")]
    public string? JsonlContent { get; set; }
    
    [JsonPropertyName("lineMapping")]
    public List<LineMappingEntry>? LineMapping { get; set; }
    
    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

#endregion

#region Batch Submission

/// <summary>
/// Request to submit batch job to Gemini
/// </summary>
public class SubmitBatchJobRequest
{
    [JsonPropertyName("jsonlContent")]
    public string JsonlContent { get; set; } = string.Empty;
    
    [JsonPropertyName("geminiApiKey")]
    public string GeminiApiKey { get; set; } = string.Empty;
    
    [JsonPropertyName("geminiModel")]
    public string GeminiModel { get; set; } = "gemini-3-flash-preview";
    
    [JsonPropertyName("batchId")]
    public string BatchId { get; set; } = string.Empty;
}

/// <summary>
/// Response from batch job submission
/// </summary>
public class SubmitBatchJobResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }
    
    [JsonPropertyName("batchId")]
    public string? BatchId { get; set; }
    
    /// <summary>
    /// Gemini batch job name (e.g., "batches/abc123")
    /// </summary>
    [JsonPropertyName("geminiBatchName")]
    public string? GeminiBatchName { get; set; }
    
    [JsonPropertyName("jsonlFileUri")]
    public string? JsonlFileUri { get; set; }
    
    [JsonPropertyName("submittedAt")]
    public DateTime? SubmittedAt { get; set; }
    
    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

#endregion

#region Batch Status

/// <summary>
/// Request to get batch job status
/// </summary>
public class GetBatchStatusRequest
{
    [JsonPropertyName("geminiBatchName")]
    public string GeminiBatchName { get; set; } = string.Empty;
    
    [JsonPropertyName("geminiApiKey")]
    public string GeminiApiKey { get; set; } = string.Empty;
}

/// <summary>
/// Response from batch status query
/// </summary>
public class GetBatchStatusResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }
    
    [JsonPropertyName("geminiBatchName")]
    public string? GeminiBatchName { get; set; }
    
    [JsonPropertyName("state")]
    public string? State { get; set; }
    
    [JsonPropertyName("done")]
    public bool Done { get; set; }
    
    [JsonPropertyName("batchStats")]
    public GeminiBatchStats? BatchStats { get; set; }
    
    /// <summary>
    /// Output file name when batch is complete
    /// </summary>
    [JsonPropertyName("responsesFile")]
    public string? ResponsesFile { get; set; }
    
    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

#endregion

#region Batch Results

/// <summary>
/// Request to get batch results
/// </summary>
public class GetBatchResultsRequest
{
    [JsonPropertyName("responsesFile")]
    public string ResponsesFile { get; set; } = string.Empty;
    
    [JsonPropertyName("geminiApiKey")]
    public string GeminiApiKey { get; set; } = string.Empty;
    
    [JsonPropertyName("batchId")]
    public string BatchId { get; set; } = string.Empty;
    
    [JsonPropertyName("lineMapping")]
    public List<LineMappingEntry>? LineMapping { get; set; }
}

/// <summary>
/// Response with batch results
/// </summary>
public class GetBatchResultsResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }
    
    [JsonPropertyName("batchId")]
    public string? BatchId { get; set; }
    
    [JsonPropertyName("state")]
    public string? State { get; set; }
    
    [JsonPropertyName("results")]
    public List<BatchFileResult> Results { get; set; } = new();
    
    [JsonPropertyName("errors")]
    public List<BatchFileError> Errors { get; set; } = new();
    
    [JsonPropertyName("message")]
    public string? Message { get; set; }
    
    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

#endregion

#region Cleanup

/// <summary>
/// Request to cleanup batch files
/// </summary>
public class CleanupBatchRequest
{
    [JsonPropertyName("batchId")]
    public string BatchId { get; set; } = string.Empty;
    
    [JsonPropertyName("geminiApiKey")]
    public string GeminiApiKey { get; set; } = string.Empty;
    
    [JsonPropertyName("fileNames")]
    public List<string>? FileNames { get; set; }
    
    [JsonPropertyName("jsonlFileUri")]
    public string? JsonlFileUri { get; set; }
    
    [JsonPropertyName("geminiCacheName")]
    public string? GeminiCacheName { get; set; }
}

/// <summary>
/// Response from cleanup operation
/// </summary>
public class CleanupBatchResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }
    
    [JsonPropertyName("cleanedItems")]
    public List<string> CleanedItems { get; set; } = new();

    [JsonPropertyName("errors")]
    public List<string>? Errors { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

#endregion

#region Cancel All Batches

/// <summary>
/// Request to cancel all active (non-terminal) Gemini batch jobs
/// </summary>
public class CancelAllBatchesRequest
{
    [JsonPropertyName("geminiApiKey")]
    public string GeminiApiKey { get; set; } = string.Empty;
}

/// <summary>
/// Response from cancel-all batches operation
/// </summary>
public class CancelAllBatchesResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    /// <summary>
    /// Number of batch jobs that cancel was attempted for
    /// </summary>
    [JsonPropertyName("cancelledCount")]
    public int CancelledCount { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

#endregion

#region Delete All Files

/// <summary>
/// Request to delete files stored in the Gemini File API for an API key.
/// Each call deletes at most one page of files; call again while HasMore is true.
/// </summary>
public class DeleteAllGeminiFilesRequest
{
    [JsonPropertyName("geminiApiKey")]
    public string GeminiApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Maximum number of files to delete in this call (1-100)
    /// </summary>
    [JsonPropertyName("maxFiles")]
    public int MaxFiles { get; set; } = 100;
}

/// <summary>
/// Response from one delete-all-files call
/// </summary>
public class DeleteAllGeminiFilesResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("deletedCount")]
    public int DeletedCount { get; set; }

    [JsonPropertyName("failedCount")]
    public int FailedCount { get; set; }

    /// <summary>
    /// Total size of the deleted files in bytes
    /// </summary>
    [JsonPropertyName("deletedBytes")]
    public long DeletedBytes { get; set; }

    /// <summary>
    /// True when more files were listed beyond this page
    /// </summary>
    [JsonPropertyName("hasMore")]
    public bool HasMore { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

#endregion
