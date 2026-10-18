using System.Text.Json.Serialization;

namespace Classifications.Net.Client.Models;

/// <summary>
/// Represents a batch job submission request
/// </summary>
public class BatchJobRequest
{
    /// <summary>
    /// List of files to process in the batch
    /// </summary>
    public List<BatchFileItem> Files { get; set; } = new();
    
    /// <summary>
    /// The context cache ID to use for the prompt (created separately)
    /// </summary>
    public string? ContextCacheId { get; set; }
    
    /// <summary>
    /// The prompt to use if no context cache is available
    /// </summary>
    public string? Prompt { get; set; }
    
    /// <summary>
    /// Google Drive access token
    /// </summary>
    public string AccessToken { get; set; } = string.Empty;
    
    /// <summary>
    /// Gemini API key
    /// </summary>
    public string GeminiApiKey { get; set; } = string.Empty;
    
    /// <summary>
    /// Gemini model to use
    /// </summary>
    public string GeminiModel { get; set; } = "gemini-3-flash-preview";
}

/// <summary>
/// Represents a single file in a batch request
/// </summary>
public class BatchFileItem
{
    /// <summary>
    /// Google Drive file ID
    /// </summary>
    public string FileId { get; set; } = string.Empty;
    
    /// <summary>
    /// File name for display and result mapping
    /// </summary>
    public string FileName { get; set; } = string.Empty;
    
    /// <summary>
    /// File size in bytes (as string from Drive API)
    /// </summary>
    public string? FileSize { get; set; }
}

/// <summary>
/// Response from batch job submission
/// </summary>
public class BatchJobSubmissionResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }
    
    [JsonPropertyName("batchId")]
    public string? BatchId { get; set; }
    
    [JsonPropertyName("contextCacheId")]
    public string? ContextCacheId { get; set; }
    
    [JsonPropertyName("totalFiles")]
    public int TotalFiles { get; set; }
    
    [JsonPropertyName("error")]
    public string? Error { get; set; }
    
    [JsonPropertyName("submittedAt")]
    public DateTime SubmittedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Batch job status from polling
/// </summary>
public class BatchJobStatus
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }
    
    [JsonPropertyName("batchId")]
    public string BatchId { get; set; } = string.Empty;
    
    [JsonPropertyName("state")]
    public BatchJobState State { get; set; }
    
    [JsonPropertyName("totalFiles")]
    public int TotalFiles { get; set; }
    
    [JsonPropertyName("completedFiles")]
    public int CompletedFiles { get; set; }
    
    [JsonPropertyName("failedFiles")]
    public int FailedFiles { get; set; }
    
    [JsonPropertyName("error")]
    public string? Error { get; set; }
    
    [JsonPropertyName("startedAt")]
    public DateTime? StartedAt { get; set; }
    
    [JsonPropertyName("completedAt")]
    public DateTime? CompletedAt { get; set; }
    
    /// <summary>
    /// Indicates if a storage quota error occurred during processing
    /// </summary>
    [JsonPropertyName("storageQuotaError")]
    public bool StorageQuotaError { get; set; }
    
    /// <summary>
    /// Details about the storage error if one occurred
    /// </summary>
    [JsonPropertyName("storageErrorDetails")]
    public string? StorageErrorDetails { get; set; }
    
    /// <summary>
    /// Number of items cleaned up during incremental cleanup operations
    /// </summary>
    [JsonPropertyName("cleanupCount")]
    public int CleanupCount { get; set; }
    
    /// <summary>
    /// Progress percentage (0-100)
    /// </summary>
    public int ProgressPercent => TotalFiles > 0 
        ? (int)Math.Round((CompletedFiles + FailedFiles) * 100.0 / TotalFiles) 
        : 0;
}

/// <summary>
/// Batch job processing states
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BatchJobState
{
    /// <summary>Job is queued but not yet started</summary>
    Pending,
    
    /// <summary>Job is currently being processed</summary>
    Processing,
    
    /// <summary>Job completed successfully (all files processed)</summary>
    Completed,
    
    /// <summary>Job completed with some failures</summary>
    PartiallyCompleted,
    
    /// <summary>Job failed completely</summary>
    Failed,
    
    /// <summary>Job was cancelled</summary>
    Cancelled
}

/// <summary>
/// Complete batch job results
/// </summary>
public class BatchJobResults
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }
    
    [JsonPropertyName("batchId")]
    public string BatchId { get; set; } = string.Empty;
    
    [JsonPropertyName("results")]
    public List<BatchFileResult> Results { get; set; } = new();
    
    [JsonPropertyName("errors")]
    public List<BatchFileError> Errors { get; set; } = new();
    
    [JsonPropertyName("error")]
    public string? Error { get; set; }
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
/// Request to create a context cache
/// </summary>
public class ContextCacheRequest
{
    /// <summary>
    /// The prompt/instructions to cache
    /// </summary>
    public string Prompt { get; set; } = string.Empty;
    
    /// <summary>
    /// Gemini API key
    /// </summary>
    public string GeminiApiKey { get; set; } = string.Empty;
    
    /// <summary>
    /// Gemini model to use
    /// </summary>
    public string GeminiModel { get; set; } = "gemini-3-flash-preview";
    
    /// <summary>
    /// Time-to-live in seconds (default 2 hours)
    /// </summary>
    public int TtlSeconds { get; set; } = 7200;
}

/// <summary>
/// Response from context cache creation
/// </summary>
public class ContextCacheResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }
    
    [JsonPropertyName("cacheId")]
    public string? CacheId { get; set; }
    
    /// <summary>
    /// The Gemini server-side cache name (e.g., "cachedContents/abc123")
    /// Only populated when using Gemini's context caching API
    /// </summary>
    [JsonPropertyName("geminiCacheName")]
    public string? GeminiCacheName { get; set; }
    
    [JsonPropertyName("expiresAt")]
    public DateTime? ExpiresAt { get; set; }
    
    /// <summary>
    /// Whether this cache uses Gemini's server-side caching (true) or local fallback (false)
    /// </summary>
    [JsonPropertyName("usesGeminiCache")]
    public bool UsesGeminiCache { get; set; }
    
    /// <summary>
    /// If Gemini caching failed and we fell back to local cache, this contains the reason/error
    /// </summary>
    [JsonPropertyName("fallbackReason")]
    public string? FallbackReason { get; set; }
    
    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

/// <summary>
/// Response from batch cleanup operation
/// </summary>
public class BatchCleanupResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }
    
    [JsonPropertyName("cleanedItems")]
    public List<string> CleanedItems { get; set; } = new();
    
    /// <summary>
    /// Non-fatal warnings during cleanup (e.g., Gemini cache already expired)
    /// </summary>
    [JsonPropertyName("warnings")]
    public List<string>? Warnings { get; set; }
    
    [JsonPropertyName("message")]
    public string? Message { get; set; }
    
    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

/// <summary>
/// Tracks the current state of batch processing in the UI
/// </summary>
public class BatchProcessingState
{
    /// <summary>
    /// Whether batch processing is active
    /// </summary>
    public bool IsActive { get; set; }
    
    /// <summary>
    /// Whether this is True Batch API processing (vs chunk-based)
    /// </summary>
    public bool IsTrueBatch { get; set; }
    
    /// <summary>
    /// Current batch ID being processed
    /// </summary>
    public string? BatchId { get; set; }
    
    /// <summary>
    /// Context cache ID for the current batch
    /// </summary>
    public string? ContextCacheId { get; set; }
    
    /// <summary>
    /// Whether Gemini's server-side caching is being used (reduces token costs)
    /// </summary>
    public bool UsesGeminiCache { get; set; }
    
    /// <summary>
    /// If Gemini caching wasn't available, the reason why (for diagnostics)
    /// </summary>
    public string? CacheFallbackReason { get; set; }

    /// <summary>
    /// Gemini model captured when the batch started; used for all batch calls and result tagging
    /// </summary>
    public string GeminiModel { get; set; } = string.Empty;

    /// <summary>
    /// Current status of the batch job
    /// </summary>
    public BatchJobStatus? Status { get; set; }
    
    /// <summary>
    /// When the batch was submitted
    /// </summary>
    public DateTime? SubmittedAt { get; set; }
    
    /// <summary>
    /// Last time we polled for status
    /// </summary>
    public DateTime? LastPolledAt { get; set; }
    
    /// <summary>
    /// Number of poll attempts
    /// </summary>
    public int PollCount { get; set; }
    
    /// <summary>
    /// Any error message from the batch process
    /// </summary>
    public string? ErrorMessage { get; set; }
    
    /// <summary>
    /// Current status message to display to the user (e.g., "Creating context cache...", "Uploading files...")
    /// </summary>
    public string? CurrentStatusMessage { get; set; }
    
    /// <summary>
    /// Elapsed time since submission
    /// </summary>
    public TimeSpan Elapsed => SubmittedAt.HasValue 
        ? DateTime.UtcNow - SubmittedAt.Value 
        : TimeSpan.Zero;

    // Chunk-based processing properties
    
    /// <summary>
    /// Gemini cache name for processing (e.g., "cachedContents/abc123")
    /// </summary>
    public string? GeminiCacheName { get; set; }
    
    /// <summary>
    /// Current chunk index being processed (0-based)
    /// </summary>
    public int CurrentChunkIndex { get; set; }
    
    /// <summary>
    /// Total number of chunks in the batch
    /// </summary>
    public int TotalChunks { get; set; }
    
    /// <summary>
    /// Total files across all chunks
    /// </summary>
    public int TotalFiles { get; set; }
    
    /// <summary>
    /// Files successfully processed across all chunks
    /// </summary>
    public int CompletedFiles { get; set; }
    
    /// <summary>
    /// Files that failed processing across all chunks
    /// </summary>
    public int FailedFiles { get; set; }
    
    /// <summary>
    /// Whether using chunk-based processing (vs legacy batch)
    /// </summary>
    public bool IsChunkBased { get; set; }
    
    /// <summary>
    /// Start time of current chunk
    /// </summary>
    public DateTime? CurrentChunkStartedAt { get; set; }
    
    /// <summary>
    /// Processing time for last completed chunk in milliseconds
    /// </summary>
    public int? LastChunkProcessingTimeMs { get; set; }
    
    // True Batch API specific properties
    
    /// <summary>
    /// Current phase of True Batch processing
    /// </summary>
    public TrueBatchPhase CurrentPhase { get; set; }
    
    /// <summary>
    /// Gemini batch job name (e.g., "batches/abc123") for True Batch API
    /// </summary>
    public string? GeminiBatchName { get; set; }
    
    /// <summary>
    /// Number of files uploaded to Gemini File API (for progress tracking during upload phase)
    /// </summary>
    public int UploadedFilesCount { get; set; }
    
    /// <summary>
    /// Line mapping for correlating JSONL output lines to files (for C#-based result parsing)
    /// </summary>
    public List<LineMappingEntry>? LineMapping { get; set; }
}

#region Chunk-Based Processing Models

/// <summary>
/// Request to create a context cache for chunk-based processing
/// </summary>
public class ChunkContextCacheRequest
{
    /// <summary>
    /// The prompt/instructions to cache
    /// </summary>
    public string Prompt { get; set; } = string.Empty;
    
    /// <summary>
    /// Gemini API key
    /// </summary>
    public string GeminiApiKey { get; set; } = string.Empty;
    
    /// <summary>
    /// Gemini model to use
    /// </summary>
    public string GeminiModel { get; set; } = "gemini-3-flash-preview";
    
    /// <summary>
    /// Time-to-live in seconds (default 2 hours)
    /// </summary>
    public int TtlSeconds { get; set; } = 7200;
}

/// <summary>
/// Response from chunk context cache creation
/// </summary>
public class ChunkContextCacheResponse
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
    
    /// <summary>
    /// Whether this cache uses Gemini's server-side caching
    /// </summary>
    [JsonPropertyName("usesGeminiCache")]
    public bool UsesGeminiCache { get; set; }
    
    [JsonPropertyName("model")]
    public string? Model { get; set; }
    
    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

/// <summary>
/// Request to process a single chunk of files
/// </summary>
public class ChunkProcessingRequest
{
    /// <summary>
    /// List of files in this chunk (max 10)
    /// </summary>
    public List<BatchFileItem> Files { get; set; } = new();
    
    /// <summary>
    /// Google Drive access token
    /// </summary>
    public string AccessToken { get; set; } = string.Empty;
    
    /// <summary>
    /// Gemini API key
    /// </summary>
    public string GeminiApiKey { get; set; } = string.Empty;
    
    /// <summary>
    /// Gemini model to use
    /// </summary>
    public string GeminiModel { get; set; } = "gemini-3-flash-preview";
    
    /// <summary>
    /// Gemini cache name for reusing prompt context (preferred)
    /// </summary>
    public string? GeminiCacheName { get; set; }
    
    /// <summary>
    /// Fallback prompt if no cache is available
    /// </summary>
    public string? Prompt { get; set; }
    
    /// <summary>
    /// Index of this chunk (0-based)
    /// </summary>
    public int ChunkIndex { get; set; }
    
    /// <summary>
    /// Total number of chunks in the batch
    /// </summary>
    public int TotalChunks { get; set; }
}

/// <summary>
/// Response from processing a single chunk
/// </summary>
public class ChunkProcessingResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }
    
    [JsonPropertyName("chunkIndex")]
    public int ChunkIndex { get; set; }
    
    [JsonPropertyName("totalChunks")]
    public int TotalChunks { get; set; }
    
    [JsonPropertyName("filesInChunk")]
    public int FilesInChunk { get; set; }
    
    [JsonPropertyName("completedFiles")]
    public int CompletedFiles { get; set; }
    
    [JsonPropertyName("failedFiles")]
    public int FailedFiles { get; set; }
    
    [JsonPropertyName("results")]
    public List<BatchFileResult> Results { get; set; } = new();
    
    [JsonPropertyName("errors")]
    public List<BatchFileError> Errors { get; set; } = new();
    
    [JsonPropertyName("processingTimeMs")]
    public int ProcessingTimeMs { get; set; }
    
    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

/// <summary>
/// Request to delete a context cache
/// </summary>
public class DeleteContextCacheRequest
{
    /// <summary>
    /// The Gemini cache name to delete (e.g., "cachedContents/abc123")
    /// </summary>
    public string GeminiCacheName { get; set; } = string.Empty;
    
    /// <summary>
    /// Gemini API key for authentication
    /// </summary>
    public string GeminiApiKey { get; set; } = string.Empty;
}

/// <summary>
/// Response from deleting a context cache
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

#region True Batch Processing Models

/// <summary>
/// Response from true batch file upload to Gemini File API
/// </summary>
public class TrueBatchFileUploadResponse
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
}

/// <summary>
/// Response from JSONL creation
/// </summary>
public class TrueBatchJsonlResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }
    
    [JsonPropertyName("batchId")]
    public string? BatchId { get; set; }
    
    [JsonPropertyName("jsonlLineCount")]
    public int JsonlLineCount { get; set; }
    
    [JsonPropertyName("jsonlContent")]
    public string? JsonlContent { get; set; }
    
    /// <summary>
    /// Mapping of JSONL line indices to file IDs for result correlation
    /// </summary>
    [JsonPropertyName("lineMapping")]
    public List<LineMappingEntry>? LineMapping { get; set; }
    
    [JsonPropertyName("error")]
    public string? Error { get; set; }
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
/// Response from true batch job submission
/// </summary>
public class TrueBatchSubmissionResponse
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
    
    /// <summary>
    /// JSONL file URI in Gemini File API
    /// </summary>
    [JsonPropertyName("jsonlFileUri")]
    public string? JsonlFileUri { get; set; }
    
    [JsonPropertyName("submittedAt")]
    public DateTime? SubmittedAt { get; set; }
    
    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

/// <summary>
/// Gemini batch job status from API (Operation resource)
/// </summary>
public class GeminiBatchStatus
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }
    
    [JsonPropertyName("geminiBatchName")]
    public string? GeminiBatchName { get; set; }
    
    /// <summary>
    /// Operation name (e.g., "batches/xxx")
    /// </summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }
    
    /// <summary>
    /// Whether the long-running operation is complete
    /// </summary>
    [JsonPropertyName("done")]
    public bool Done { get; set; }
    
    /// <summary>
    /// Metadata containing the batch job details
    /// </summary>
    [JsonPropertyName("metadata")]
    public GeminiBatchMetadata? Metadata { get; set; }
    
    /// <summary>
    /// Error if the operation failed
    /// </summary>
    [JsonPropertyName("error")]
    public object? Error { get; set; }
    
    /// <summary>
    /// Response when operation is complete (contains output file info)
    /// </summary>
    [JsonPropertyName("response")]
    public GeminiBatchResponse? Response { get; set; }
    
    /// <summary>
    /// Gets the state from metadata (for backwards compatibility and convenience)
    /// </summary>
    [JsonIgnore]
    public string? State => Metadata?.State;
    
    [JsonIgnore]
    public DateTime? CreateTime => Metadata?.CreateTime;
    
    [JsonIgnore]
    public DateTime? UpdateTime => Metadata?.UpdateTime;
    
    /// <summary>
    /// Maps Gemini batch state to our BatchJobState enum
    /// </summary>
    public BatchJobState ToBatchJobState()
    {
        // Check Done flag first for definitive completion
        if (Done && Error != null)
            return BatchJobState.Failed;
        if (Done && Response != null)
            return BatchJobState.Completed;
            
        return State?.ToUpper() switch
        {
            "JOB_STATE_PENDING" or "PENDING" or "BATCH_STATE_PENDING" => BatchJobState.Pending,
            "JOB_STATE_RUNNING" or "RUNNING" or "BATCH_STATE_RUNNING" => BatchJobState.Processing,
            "JOB_STATE_SUCCEEDED" or "SUCCEEDED" or "BATCH_STATE_SUCCEEDED" => BatchJobState.Completed,
            "JOB_STATE_FAILED" or "FAILED" or "BATCH_STATE_FAILED" => BatchJobState.Failed,
            "JOB_STATE_CANCELLED" or "CANCELLED" or "BATCH_STATE_CANCELLED" => BatchJobState.Cancelled,
            "JOB_STATE_EXPIRED" or "BATCH_STATE_EXPIRED" => BatchJobState.Failed,
            _ => BatchJobState.Pending
        };
    }
}

/// <summary>
/// Metadata from Gemini Batch API Operation response
/// </summary>
public class GeminiBatchMetadata
{
    [JsonPropertyName("@type")]
    public string? Type { get; set; }
    
    [JsonPropertyName("model")]
    public string? Model { get; set; }
    
    [JsonPropertyName("displayName")]
    public string? DisplayName { get; set; }
    
    [JsonPropertyName("state")]
    public string? State { get; set; }
    
    [JsonPropertyName("createTime")]
    public DateTime? CreateTime { get; set; }
    
    [JsonPropertyName("updateTime")]
    public DateTime? UpdateTime { get; set; }
    
    [JsonPropertyName("batchStats")]
    public GeminiBatchStats? BatchStats { get; set; }
    
    /// <summary>
    /// Output configuration containing the responses file location
    /// </summary>
    [JsonPropertyName("output")]
    public GeminiBatchOutput? Output { get; set; }
}

/// <summary>
/// Output info from batch metadata (contains responsesFile)
/// </summary>
public class GeminiBatchOutput
{
    [JsonPropertyName("responsesFile")]
    public string? ResponsesFile { get; set; }
}

/// <summary>
/// Stats about the batch job
/// </summary>
public class GeminiBatchStats
{
    // API returns these as strings, not ints
    [JsonPropertyName("requestCount")]
    public string? RequestCount { get; set; }
    
    [JsonPropertyName("pendingRequestCount")]
    public string? PendingRequestCount { get; set; }
    
    // API returns "successfulRequestCount" not "succeededRequestCount"
    [JsonPropertyName("successfulRequestCount")]
    public string? SuccessfulRequestCount { get; set; }
    
    [JsonPropertyName("failedRequestCount")]
    public string? FailedRequestCount { get; set; }
    
    // Convenience properties for int access
    [JsonIgnore]
    public int TotalRequests => int.TryParse(RequestCount, out var v) ? v : 0;
    
    [JsonIgnore]
    public int CompletedRequests => int.TryParse(SuccessfulRequestCount, out var v) ? v : 0;
    
    [JsonIgnore]
    public int PendingRequests => int.TryParse(PendingRequestCount, out var v) ? v : 0;
    
    [JsonIgnore]
    public int FailedRequests => int.TryParse(FailedRequestCount, out var v) ? v : 0;
}

/// <summary>
/// Response from completed batch operation (contains output file info)
/// </summary>
public class GeminiBatchResponse
{
    [JsonPropertyName("@type")]
    public string? Type { get; set; }
    
    [JsonPropertyName("fileUri")]
    public string? FileUri { get; set; }
    
    /// <summary>
    /// The output file containing batch results (e.g., "files/batch-xxx")
    /// This is the actual field name returned by the Gemini API
    /// </summary>
    [JsonPropertyName("responsesFile")]
    public string? ResponsesFile { get; set; }
    
    [JsonPropertyName("outputConfig")]
    public GeminiBatchOutputConfig? OutputConfig { get; set; }
}

/// <summary>
/// Output configuration from batch response
/// </summary>
public class GeminiBatchOutputConfig
{
    [JsonPropertyName("fileName")]
    public string? FileName { get; set; }
}

/// <summary>
/// Response from Gemini batch results retrieval
/// </summary>
public class GeminiBatchResultsResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }
    
    [JsonPropertyName("batchId")]
    public string? BatchId { get; set; }
    
    [JsonPropertyName("geminiBatchName")]
    public string? GeminiBatchName { get; set; }
    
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

/// <summary>
/// Response from cleanup operation
/// </summary>
public class TrueBatchCleanupResponse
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

#region True Batch Phase Tracking

/// <summary>
/// Phases of True Batch API processing
/// </summary>
public enum TrueBatchPhase
{
    /// <summary>Initial setup</summary>
    Initializing,
    
    /// <summary>Creating context cache for prompt</summary>
    CreatingCache,
    
    /// <summary>Uploading files to Gemini File API</summary>
    UploadingFiles,
    
    /// <summary>Creating JSONL batch file</summary>
    CreatingJsonl,
    
    /// <summary>Submitting batch job to Gemini</summary>
    SubmittingBatch,
    
    /// <summary>Waiting for batch job to complete</summary>
    WaitingForCompletion,
    
    /// <summary>Retrieving results from completed batch</summary>
    RetrievingResults,
    
    /// <summary>Cleaning up uploaded files</summary>
    CleaningUp,
    
    /// <summary>Processing complete</summary>
    Completed,
    
    /// <summary>Processing failed</summary>
    Failed
}

#endregion