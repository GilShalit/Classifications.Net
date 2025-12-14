/**

 * BatchDocumentAnalyzer.gs
 * Google Apps Script for batch document analysis using Gemini Batch API
 * 
 * This script provides endpoints for:
 * - Creating context caches for prompts
 * - Submitting batch jobs to Gemini
 * - Checking batch job status
 * - Retrieving batch results
 * 
 * Deploy as a web app with "Execute as: Me" and "Who has access: Anyone"
 * 
 * IMPORTANT: This is a reference implementation. You may need to adapt it
 * based on the actual Gemini Batch API when it becomes available.
 * Currently, this implements a simulated batch processing using parallel
 * requests since the Gemini Batch API may have different specifics.
 * 
 * IMPORTANT NOTE ON FILE ACCESS:
 * This script uses a two-tier authorization strategy for accessing Drive files:
 * 1. Primary: Uses the OAuth access token provided by the client application
 * 2. Fallback: If the token fails (e.g., expired), falls back to the script's own authorization
 * 
 * For the fallback to work, the Google account that deploys this script must have
 * read access to the files being analyzed. If users are analyzing files from their
 * own private Drive that the deployer doesn't have access to, the fallback won't help
 * and the client must re-authenticate before continuing.
 */

// Configuration
const API_VERSION = "2.1.0-batch";
const GEMINI_API_BASE = "https://generativelanguage.googleapis.com/v1beta";
const MAX_CONCURRENT_REQUESTS = 10;
const CACHE_PROPERTY_PREFIX = "batch_";
const STALE_BATCH_MAX_AGE_MS = 24 * 60 * 60 * 1000; // 24 hours

/**
 * Handle GET requests - return API version
 */
function doGet(e) {
  return ContentService.createTextOutput(JSON.stringify({
    success: true,
    version: API_VERSION,
    capabilities: ["batch", "contextCache", "singleFile"]
  })).setMimeType(ContentService.MimeType.JSON);
}

/**
 * Handle POST requests - route to appropriate handler
 */
function doPost(e) {
  try {
    const payload = JSON.parse(e.postData.contents);
    const action = payload.action;
    
    let result;
    switch (action) {
      case "createCache":
        result = handleCreateCache(payload);
        break;
      case "submitBatch":
        result = handleSubmitBatch(payload);
        break;
      case "checkStatus":
        result = handleCheckStatus(payload);
        break;
      case "getResults":
        result = handleGetResults(payload);
        break;
      case "cleanupBatch":
        result = handleCleanupBatch(payload);
        break;
      default:
        // Legacy single-file processing (backward compatibility)
        result = handleSingleFile(payload);
    }
    
    return ContentService.createTextOutput(JSON.stringify(result))
      .setMimeType(ContentService.MimeType.JSON);
      
  } catch (error) {
    return ContentService.createTextOutput(JSON.stringify({
      success: false,
      error: `Server error: ${error.message}`
    })).setMimeType(ContentService.MimeType.JSON);
  }
}

/**
 * Create a context cache for the prompt using Gemini's cachedContents API
 * This significantly reduces token costs by caching the system instruction server-side
 * See: https://ai.google.dev/gemini-api/docs/caching
 */
function handleCreateCache(payload) {
  const { prompt, geminiApiKey, geminiModel, ttlSeconds } = payload;
  
  try {
    // Create cache using Gemini's cachedContents API
    const url = `${GEMINI_API_BASE}/cachedContents?key=${geminiApiKey}`;
    
    // The model name must include the full path for caching
    const fullModelName = `models/${geminiModel}`;
    
    const requestBody = {
      model: fullModelName,
      contents: [{
        role: "user",
        parts: [{
          text: prompt
        }]
      }],
      ttl: `${ttlSeconds}s`,
      displayName: `batch_cache_${Date.now()}`
    };
    
    const response = UrlFetchApp.fetch(url, {
      method: "post",
      contentType: "application/json",
      payload: JSON.stringify(requestBody),
      muteHttpExceptions: true
    });
    
    const responseCode = response.getResponseCode();
    const responseText = response.getContentText();
    
    if (responseCode !== 200) {
      console.log(`Gemini cache creation failed (${responseCode}): ${responseText}`);
      
      // Parse error details if possible
      let errorDetail = responseText;
      try {
        const errorJson = JSON.parse(responseText);
        if (errorJson.error && errorJson.error.message) {
          errorDetail = errorJson.error.message;
        }
      } catch (e) {
        // Keep raw responseText if not JSON
      }
      
      // Fall back to local cache, but include why Gemini caching failed
      const fallbackResult = createLocalCache(prompt, geminiModel, ttlSeconds);
      fallbackResult.fallbackReason = `Gemini cache API error (${responseCode}): ${errorDetail}`;
      return fallbackResult;
    }
    
    const cacheResponse = JSON.parse(responseText);
    
    // The response contains the cache name in format: cachedContents/{id}
    const geminiCacheName = cacheResponse.name;
    const expiresAt = cacheResponse.expireTime;
    
    // Generate a local ID for tracking
    const localCacheId = `cache_${Date.now()}_${Math.random().toString(36).substr(2, 9)}`;
    
    // Store mapping in script properties for reference
    const cacheData = {
      geminiCacheName: geminiCacheName,
      model: geminiModel,
      createdAt: new Date().toISOString(),
      expiresAt: expiresAt,
      usesGeminiCache: true
    };
    
    const scriptProperties = PropertiesService.getScriptProperties();
    scriptProperties.setProperty(CACHE_PROPERTY_PREFIX + localCacheId, JSON.stringify(cacheData));
    
    console.log(`Created Gemini cache: ${geminiCacheName}, local ID: ${localCacheId}`);
    
    return {
      success: true,
      cacheId: localCacheId,
      geminiCacheName: geminiCacheName,
      expiresAt: expiresAt,
      usesGeminiCache: true
    };
    
  } catch (error) {
    console.log(`Cache creation error: ${error.message}, falling back to local cache`);
    const fallbackResult = createLocalCache(prompt, geminiModel, ttlSeconds);
    fallbackResult.fallbackReason = `Exception: ${error.message}`;
    return fallbackResult;
  }
}

/**
 * Fallback: Create a local cache in script properties
 * Used when Gemini caching is not available (e.g., unsupported model)
 */
function createLocalCache(prompt, geminiModel, ttlSeconds) {
  const cacheId = `cache_${Date.now()}_${Math.random().toString(36).substr(2, 9)}`;
  const cacheData = {
    prompt: prompt,
    model: geminiModel,
    createdAt: new Date().toISOString(),
    expiresAt: new Date(Date.now() + ttlSeconds * 1000).toISOString(),
    usesGeminiCache: false
  };
  
  const scriptProperties = PropertiesService.getScriptProperties();
  scriptProperties.setProperty(CACHE_PROPERTY_PREFIX + cacheId, JSON.stringify(cacheData));
  
  console.log(`Created local cache (fallback): ${cacheId}`);
  
  return {
    success: true,
    cacheId: cacheId,
    geminiCacheName: null,
    expiresAt: cacheData.expiresAt,
    usesGeminiCache: false
    // fallbackReason will be added by caller if needed
  };
}

/**
 * Cleanup old/stale batches to prevent storage quota issues
 * Called proactively before submitting new batches
 * @returns {number} Number of cleaned entries
 */
function cleanupStaleBatches() {
  const scriptProperties = PropertiesService.getScriptProperties();
  const allKeys = scriptProperties.getKeys();
  const now = new Date();
  
  let cleanedCount = 0;
  
  allKeys.forEach(key => {
    if (key.startsWith(CACHE_PROPERTY_PREFIX)) {
      try {
        const data = JSON.parse(scriptProperties.getProperty(key));
        const createdAt = new Date(data.createdAt || data.startedAt);
        
        // Delete if older than max age, completed, or failed
        if ((now - createdAt > STALE_BATCH_MAX_AGE_MS) || 
            data.state === "Completed" || 
            data.state === "Failed" ||
            data.state === "PartiallyCompleted") {
          scriptProperties.deleteProperty(key);
          cleanedCount++;
        }
      } catch (e) {
        // Corrupted entry - delete it
        scriptProperties.deleteProperty(key);
        cleanedCount++;
      }
    }
  });
  
  if (cleanedCount > 0) {
    console.log(`Cleaned up ${cleanedCount} stale entries`);
  }
  return cleanedCount;
}

/**
 * Safely update batch state with fallback if storage is full
 * @param {string} batchId - The batch ID
 * @param {Object} batch - The batch state object
 * @returns {Object} Result with success flag and error details if failed
 */
function safeBatchUpdate(batchId, batch) {
  const scriptProperties = PropertiesService.getScriptProperties();
  const key = CACHE_PROPERTY_PREFIX + batchId;
  
  try {
    scriptProperties.setProperty(key, JSON.stringify(batch));
    return { success: true };
  } catch (e) {
    const errorMsg = e.message.toLowerCase();
    if (errorMsg.includes("quota") || errorMsg.includes("storage") || errorMsg.includes("exceeded")) {
      console.log("Storage full - attempting emergency cleanup");
      const cleanedCount = cleanupStaleBatches();
      
      try {
        scriptProperties.setProperty(key, JSON.stringify(batch));
        return { success: true, cleanedCount: cleanedCount };
      } catch (e2) {
        console.log("Still cannot save after cleanup - storage quota exceeded");
        
        // Mark batch state as failed with storage error
        batch.state = "Failed";
        batch.storageQuotaError = true;
        batch.storageErrorDetails = `Storage quota exceeded after cleaning ${cleanedCount} items. Cannot save batch state.`;
        batch.completedAt = new Date().toISOString();
        
        // Try one more time with minimal state (just the error info)
        const minimalBatch = {
          batchId: batch.batchId,
          state: "Failed",
          storageQuotaError: true,
          storageErrorDetails: batch.storageErrorDetails,
          totalFiles: batch.totalFiles,
          completedFiles: batch.completedFiles,
          failedFiles: batch.failedFiles,
          startedAt: batch.startedAt,
          completedAt: batch.completedAt,
          cleanupCount: cleanedCount
        };
        
        try {
          scriptProperties.setProperty(key, JSON.stringify(minimalBatch));
          return { 
            success: false, 
            storageError: true, 
            errorDetails: batch.storageErrorDetails,
            cleanedCount: cleanedCount
          };
        } catch (e3) {
          console.log("Cannot save even minimal batch state: " + e3.message);
          return { 
            success: false, 
            storageError: true, 
            errorDetails: "Critical: Cannot save any batch state due to storage quota",
            cleanedCount: cleanedCount
          };
        }
      }
    }
    // Non-storage error - rethrow
    throw e;
  }
}

/**
 * Submit a batch of files for processing
 */
function handleSubmitBatch(payload) {
  const { files, accessToken, geminiApiKey, geminiModel, prompt, contextCacheId } = payload;
  
  try {
    // Proactively cleanup stale data before starting new batch
    cleanupStaleBatches();
    
    // Generate a unique batch ID
    const batchId = `batch_${Date.now()}_${Math.random().toString(36).substr(2, 9)}`;
    
    // Get cache info if cacheId provided
    let effectivePrompt = prompt;
    let geminiCacheName = null;
    let usesGeminiCache = false;
    
    if (contextCacheId) {
      const scriptProperties = PropertiesService.getScriptProperties();
      const cachedData = scriptProperties.getProperty(CACHE_PROPERTY_PREFIX + contextCacheId);
      if (cachedData) {
        const cache = JSON.parse(cachedData);
        if (new Date(cache.expiresAt) > new Date()) {
          if (cache.usesGeminiCache && cache.geminiCacheName) {
            // Use Gemini's cached content - no need to send prompt
            geminiCacheName = cache.geminiCacheName;
            usesGeminiCache = true;
            effectivePrompt = null; // Don't need prompt when using cache
            console.log(`Using Gemini cache: ${geminiCacheName}`);
          } else if (cache.prompt) {
            // Fall back to local cache (prompt stored locally)
            effectivePrompt = cache.prompt;
            console.log(`Using local cache: ${contextCacheId}`);
          }
        } else {
          console.log(`Cache expired: ${contextCacheId}`);
        }
      }
    }
    
    // Initialize batch state
    const batchState = {
      batchId: batchId,
      state: "Processing",
      totalFiles: files.length,
      completedFiles: 0,
      failedFiles: 0,
      startedAt: new Date().toISOString(),
      completedAt: null,
      files: files,
      results: [],
      errors: [],
      accessToken: accessToken,
      geminiApiKey: geminiApiKey,
      geminiModel: geminiModel,
      prompt: effectivePrompt,
      geminiCacheName: geminiCacheName,
      usesGeminiCache: usesGeminiCache
    };
    
    // Store initial batch state
    const scriptProperties = PropertiesService.getScriptProperties();
    scriptProperties.setProperty(CACHE_PROPERTY_PREFIX + batchId, JSON.stringify(batchState));
    
    // Start async processing (using time-driven trigger for long operations)
    // For immediate processing of smaller batches, process synchronously
    if (files.length <= MAX_CONCURRENT_REQUESTS) {
      processBatchSync(batchId);
    } else {
      // For larger batches, create a trigger to process in background
      // Note: This requires script authorization for triggers
      processBatchAsync(batchId);
    }
    
    return {
      success: true,
      batchId: batchId,
      contextCacheId: contextCacheId,
      totalFiles: files.length,
      submittedAt: batchState.startedAt,
      usesGeminiCache: usesGeminiCache
    };
    
  } catch (error) {
    return {
      success: false,
      error: `Failed to submit batch: ${error.message}`
    };
  }
}

/**
 * Process batch synchronously (for smaller batches)
 */
function processBatchSync(batchId) {
  const scriptProperties = PropertiesService.getScriptProperties();
  const batchData = scriptProperties.getProperty(CACHE_PROPERTY_PREFIX + batchId);
  
  if (!batchData) {
    return;
  }
  
  const batch = JSON.parse(batchData);
  
  // Initialize cleanup counter
  batch.cleanupCount = batch.cleanupCount || 0;
  
  // Process files in parallel chunks
  const files = batch.files;
  const chunkSize = MAX_CONCURRENT_REQUESTS;
  
  for (let i = 0; i < files.length; i += chunkSize) {
    // Incremental cleanup before each chunk to prevent storage issues
    console.log(`Processing chunk ${Math.floor(i / chunkSize) + 1}/${Math.ceil(files.length / chunkSize)}`);
    const cleanedInChunk = cleanupStaleBatches();
    batch.cleanupCount += cleanedInChunk;
    
    if (cleanedInChunk > 0) {
      console.log(`Cleaned up ${cleanedInChunk} stale entries before chunk, total cleanup: ${batch.cleanupCount}`);
    }
    
    const chunk = files.slice(i, i + chunkSize);
    const requests = chunk.map(file => createGeminiRequest(file, batch));
    
    // Execute requests in parallel
    const responses = UrlFetchApp.fetchAll(requests);
    
    // Process responses
    responses.forEach((response, index) => {
      const file = chunk[index];
      try {
        if (response.getResponseCode() === 200) {
          const result = JSON.parse(response.getContentText());
          const text = extractTextFromGeminiResponse(result);
          
          if (text) {
            batch.results.push({
              fileId: file.fileId,
              fileName: file.fileName,
              rawText: text,
              processedAt: new Date().toISOString()
            });
            batch.completedFiles++;
          } else {
            batch.errors.push({
              fileId: file.fileId,
              fileName: file.fileName,
              error: "No text in response"
            });
            batch.failedFiles++;
          }
        } else {
          batch.errors.push({
            fileId: file.fileId,
            fileName: file.fileName,
            error: `HTTP ${response.getResponseCode()}: ${response.getContentText().substring(0, 200)}`
          });
          batch.failedFiles++;
        }
      } catch (err) {
        batch.errors.push({
          fileId: file.fileId,
          fileName: file.fileName,
          error: err.message
        });
        batch.failedFiles++;
      }
    });
    
    // Update batch state after each chunk using safe update
    const updateResult = safeBatchUpdate(batchId, batch);
    
    // Check if storage error occurred
    if (!updateResult.success && updateResult.storageError) {
      console.log(`Storage quota error during chunk processing: ${updateResult.errorDetails}`);
      
      // Batch state has been marked as Failed with storage error details
      // Stop processing remaining chunks
      return;
    }
    
    if (updateResult.cleanedCount) {
      batch.cleanupCount += updateResult.cleanedCount;
    }
  }
  
  // Mark batch as complete (if we didn't hit storage error above)
  batch.state = batch.failedFiles > 0 
    ? (batch.completedFiles > 0 ? "PartiallyCompleted" : "Failed")
    : "Completed";
  batch.completedAt = new Date().toISOString();
  safeBatchUpdate(batchId, batch);
}

/**
 * Process batch asynchronously (for larger batches)
 * Uses time-driven triggers to avoid execution time limits
 */
function processBatchAsync(batchId) {
  // Create a trigger to process the batch
  ScriptApp.newTrigger('continueBatchProcessing')
    .timeBased()
    .after(1000) // Start after 1 second
    .create();
  
  // Store the batch ID for the trigger
  const scriptProperties = PropertiesService.getScriptProperties();
  scriptProperties.setProperty('pendingBatchId', batchId);
}

/**
 * Continue processing a batch (called by trigger)
 */
function continueBatchProcessing() {
  const scriptProperties = PropertiesService.getScriptProperties();
  const batchId = scriptProperties.getProperty('pendingBatchId');
  
  if (batchId) {
    processBatchSync(batchId);
    scriptProperties.deleteProperty('pendingBatchId');
  }
  
  // Delete the trigger
  const triggers = ScriptApp.getProjectTriggers();
  triggers.forEach(trigger => {
    if (trigger.getHandlerFunction() === 'continueBatchProcessing') {
      ScriptApp.deleteTrigger(trigger);
    }
  });
}

/**
 * Create a Gemini API request for a file
 * Uses cachedContent if available, otherwise sends inline prompt
 */
function createGeminiRequest(file, batch) {
  // Fetch file content from Google Drive
  const fileContent = fetchFileFromDrive(file.fileId, batch.accessToken);
  
  const url = `${GEMINI_API_BASE}/models/${batch.geminiModel}:generateContent?key=${batch.geminiApiKey}`;
  
  let requestBody;
  
  if (batch.usesGeminiCache && batch.geminiCacheName) {
    // Use cached content - significantly reduces token usage
    // The cache contains the system instruction/prompt
    requestBody = {
      cachedContent: batch.geminiCacheName,
      contents: [{
        role: "user",
        parts: [{
          inline_data: {
            mime_type: "application/pdf",
            data: fileContent
          }
        }]
      }],
      generationConfig: {
        responseMimeType: "application/json"
      }
    };
  } else {
    // Fall back to inline prompt (full tokens charged)
    requestBody = {
      contents: [{
        parts: [
          { text: batch.prompt },
          {
            inline_data: {
              mime_type: "application/pdf",
              data: fileContent
            }
          }
        ]
      }],
      generationConfig: {
        responseMimeType: "application/json"
      }
    };
  }
  
  return {
    url: url,
    method: "post",
    contentType: "application/json",
    payload: JSON.stringify(requestBody),
    muteHttpExceptions: true
  };
}

/**
 * Fetch file from Google Drive and return base64 encoded content
 * Uses two-tier authorization: user token first, then script authorization as fallback
 */
function fetchFileFromDrive(fileId, accessToken) {
  // Try with user's access token first
  try {
    if (accessToken) {
      return fetchFileWithToken(fileId, accessToken);
    } else {
      // No token provided, use script's own authorization
      const file = DriveApp.getFileById(fileId);
      return Utilities.base64Encode(file.getBlob().getBytes());
    }
  } catch (driveError) {
    // If token failed (e.g., expired), try falling back to script's authorization
    if (accessToken) {
      try {
        console.log(`Access token failed for file ${fileId} (${driveError.message}), falling back to script authorization`);
        const file = DriveApp.getFileById(fileId);
        return Utilities.base64Encode(file.getBlob().getBytes());
      } catch (fallbackError) {
        throw new Error(`Failed to access file: Token error: ${driveError.message}. Fallback error: ${fallbackError.message}`);
      }
    } else {
      throw new Error(`Failed to access file from Drive: ${driveError.message}`);
    }
  }
}

/**
 * Fetches a file from Google Drive using an access token
 * @param {string} fileId - The Drive file ID
 * @param {string} accessToken - OAuth access token
 * @returns {string} Base64 encoded file content
 */
function fetchFileWithToken(fileId, accessToken) {
  const url = `https://www.googleapis.com/drive/v3/files/${fileId}?alt=media`;
  
  const response = UrlFetchApp.fetch(url, {
    headers: {
      'Authorization': `Bearer ${accessToken}`
    },
    muteHttpExceptions: true
  });
  
  if (response.getResponseCode() !== 200) {
    throw new Error(`Drive API error (${response.getResponseCode()}): ${response.getContentText()}`);
  }
  
  return Utilities.base64Encode(response.getBlob().getBytes());
}

/**
 * Extract text content from Gemini response
 */
function extractTextFromGeminiResponse(response) {
  if (response.candidates && response.candidates.length > 0) {
    const candidate = response.candidates[0];
    if (candidate.content && candidate.content.parts && candidate.content.parts.length > 0) {
      return candidate.content.parts[0].text;
    }
  }
  return null;
}

/**
 * Check batch job status
 */
function handleCheckStatus(payload) {
  const { batchId } = payload;
  
  try {
    const scriptProperties = PropertiesService.getScriptProperties();
    const batchData = scriptProperties.getProperty(CACHE_PROPERTY_PREFIX + batchId);
    
    if (!batchData) {
      return {
        success: false,
        batchId: batchId,
        state: "Failed",
        error: "Batch not found"
      };
    }
    
    const batch = JSON.parse(batchData);
    
    return {
      success: true,
      batchId: batch.batchId,
      state: batch.state,
      totalFiles: batch.totalFiles,
      completedFiles: batch.completedFiles,
      failedFiles: batch.failedFiles,
      startedAt: batch.startedAt,
      completedAt: batch.completedAt,
      storageQuotaError: batch.storageQuotaError || false,
      storageErrorDetails: batch.storageErrorDetails || null,
      cleanupCount: batch.cleanupCount || 0
    };
    
  } catch (error) {
    return {
      success: false,
      batchId: batchId,
      state: "Failed",
      error: `Failed to check status: ${error.message}`
    };
  }
}

/**
 * Get batch results
 */
function handleGetResults(payload) {
  const { batchId } = payload;
  
  try {
    const scriptProperties = PropertiesService.getScriptProperties();
    const batchData = scriptProperties.getProperty(CACHE_PROPERTY_PREFIX + batchId);
    
    if (!batchData) {
      return {
        success: false,
        batchId: batchId,
        error: "Batch not found"
      };
    }
    
    const batch = JSON.parse(batchData);
    
    return {
      success: true,
      batchId: batch.batchId,
      results: batch.results,
      errors: batch.errors
    };
    
  } catch (error) {
    return {
      success: false,
      batchId: batchId,
      error: `Failed to get results: ${error.message}`
    };
  }
}

/**
 * Cleanup batch data from storage after processing is complete
 * Removes batch state, local cache, and Gemini server-side cache
 */
function handleCleanupBatch(payload) {
  const { batchId, contextCacheId, geminiApiKey } = payload;
  
  try {
    const scriptProperties = PropertiesService.getScriptProperties();
    let cleanedItems = [];
    let warnings = [];
    
    // Delete batch data
    if (batchId) {
      const batchKey = CACHE_PROPERTY_PREFIX + batchId;
      if (scriptProperties.getProperty(batchKey)) {
        scriptProperties.deleteProperty(batchKey);
        cleanedItems.push(`batch:${batchId}`);
      }
    }
    
    // Delete context cache (both local and Gemini-side)
    if (contextCacheId) {
      const cacheKey = CACHE_PROPERTY_PREFIX + contextCacheId;
      const cacheData = scriptProperties.getProperty(cacheKey);
      
      if (cacheData) {
        const cache = JSON.parse(cacheData);
        
        // If this was a Gemini cache, delete it from Gemini's servers
        if (cache.usesGeminiCache && cache.geminiCacheName && geminiApiKey) {
          try {
            const deleteResult = deleteGeminiCache(cache.geminiCacheName, geminiApiKey);
            if (deleteResult.success) {
              cleanedItems.push(`gemini-cache:${cache.geminiCacheName}`);
            } else {
              warnings.push(`Failed to delete Gemini cache: ${deleteResult.error}`);
            }
          } catch (err) {
            warnings.push(`Error deleting Gemini cache: ${err.message}`);
          }
        }
        
        // Delete local cache reference
        scriptProperties.deleteProperty(cacheKey);
        cleanedItems.push(`local-cache:${contextCacheId}`);
      }
    }
    
    return {
      success: true,
      cleanedItems: cleanedItems,
      warnings: warnings.length > 0 ? warnings : undefined,
      message: cleanedItems.length > 0 
        ? `Cleaned up ${cleanedItems.length} item(s) from storage`
        : "No items found to clean up"
    };
    
  } catch (error) {
    return {
      success: false,
      error: `Failed to cleanup batch: ${error.message}`
    };
  }
}

/**
 * Delete a cached content from Gemini's servers
 * @param {string} cacheName - The full cache name (e.g., "cachedContents/abc123")
 * @param {string} geminiApiKey - API key for authentication
 * @returns {Object} Result with success/error
 */
function deleteGeminiCache(cacheName, geminiApiKey) {
  try {
    const url = `${GEMINI_API_BASE}/${cacheName}?key=${geminiApiKey}`;
    
    const response = UrlFetchApp.fetch(url, {
      method: "delete",
      muteHttpExceptions: true
    });
    
    const responseCode = response.getResponseCode();
    
    if (responseCode === 200 || responseCode === 204) {
      console.log(`Successfully deleted Gemini cache: ${cacheName}`);
      return { success: true };
    } else if (responseCode === 404) {
      // Cache already expired or deleted - not an error
      console.log(`Gemini cache already gone (404): ${cacheName}`);
      return { success: true, alreadyDeleted: true };
    } else {
      const errorText = response.getContentText();
      console.log(`Failed to delete Gemini cache (${responseCode}): ${errorText}`);
      return { success: false, error: `HTTP ${responseCode}: ${errorText.substring(0, 100)}` };
    }
  } catch (error) {
    return { success: false, error: error.message };
  }
}

/**
 * Handle single file processing (backward compatibility)
 */
function handleSingleFile(payload) {
  const { fileId, accessToken, geminiApiKey, geminiModel, prompt } = payload;
  
  try {
    // Fetch file from Drive
    const fileContent = fetchFileFromDrive(fileId, accessToken);
    
    // Call Gemini API
    const url = `${GEMINI_API_BASE}/models/${geminiModel}:generateContent?key=${geminiApiKey}`;
    
    const requestBody = {
      contents: [{
        parts: [
          { text: prompt },
          {
            inline_data: {
              mime_type: "application/pdf",
              data: fileContent
            }
          }
        ]
      }],
      generationConfig: {
        responseMimeType: "application/json"
      }
    };
    
    const response = UrlFetchApp.fetch(url, {
      method: "post",
      contentType: "application/json",
      payload: JSON.stringify(requestBody),
      muteHttpExceptions: true
    });
    
    if (response.getResponseCode() !== 200) {
      return {
        success: false,
        error: `Gemini API error: ${response.getResponseCode()} - ${response.getContentText().substring(0, 200)}`
      };
    }
    
    const result = JSON.parse(response.getContentText());
    const text = extractTextFromGeminiResponse(result);
    
    if (text) {
      return {
        success: true,
        rawText: text
      };
    } else {
      return {
        success: false,
        error: "No text in Gemini response"
      };
    }
    
  } catch (error) {
    return {
      success: false,
      error: `Processing error: ${error.message}`
    };
  }
}
