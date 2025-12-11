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
 */

// Configuration
const API_VERSION = "2.0.0-batch";
const GEMINI_API_BASE = "https://generativelanguage.googleapis.com/v1beta";
const MAX_CONCURRENT_REQUESTS = 10;
const CACHE_PROPERTY_PREFIX = "batch_";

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
 * Create a context cache for the prompt
 * Note: Gemini context caching requires specific API setup
 */
function handleCreateCache(payload) {
  const { prompt, geminiApiKey, geminiModel, ttlSeconds } = payload;
  
  try {
    // For now, we store the prompt in script properties as a simple cache
    // Real Gemini context caching would use the caching API endpoint
    const cacheId = `cache_${Date.now()}_${Math.random().toString(36).substr(2, 9)}`;
    const cacheData = {
      prompt: prompt,
      model: geminiModel,
      createdAt: new Date().toISOString(),
      expiresAt: new Date(Date.now() + ttlSeconds * 1000).toISOString()
    };
    
    // Store in script properties (limited to 9KB per property)
    // For larger prompts, consider using Cache Service or external storage
    const scriptProperties = PropertiesService.getScriptProperties();
    scriptProperties.setProperty(CACHE_PROPERTY_PREFIX + cacheId, JSON.stringify(cacheData));
    
    // TODO: When Gemini Batch API is available, use actual context caching:
    // const cacheResponse = createGeminiContextCache(prompt, geminiApiKey, geminiModel, ttlSeconds);
    
    return {
      success: true,
      cacheId: cacheId,
      expiresAt: cacheData.expiresAt
    };
    
  } catch (error) {
    return {
      success: false,
      error: `Failed to create cache: ${error.message}`
    };
  }
}

/**
 * Submit a batch of files for processing
 */
function handleSubmitBatch(payload) {
  const { files, accessToken, geminiApiKey, geminiModel, prompt, contextCacheId } = payload;
  
  try {
    // Generate a unique batch ID
    const batchId = `batch_${Date.now()}_${Math.random().toString(36).substr(2, 9)}`;
    
    // Get prompt from cache if cacheId provided
    let effectivePrompt = prompt;
    if (contextCacheId) {
      const scriptProperties = PropertiesService.getScriptProperties();
      const cachedData = scriptProperties.getProperty(CACHE_PROPERTY_PREFIX + contextCacheId);
      if (cachedData) {
        const cache = JSON.parse(cachedData);
        if (new Date(cache.expiresAt) > new Date()) {
          effectivePrompt = cache.prompt;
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
      prompt: effectivePrompt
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
      submittedAt: batchState.startedAt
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
  
  // Process files in parallel chunks
  const files = batch.files;
  const chunkSize = MAX_CONCURRENT_REQUESTS;
  
  for (let i = 0; i < files.length; i += chunkSize) {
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
    
    // Update batch state after each chunk
    scriptProperties.setProperty(CACHE_PROPERTY_PREFIX + batchId, JSON.stringify(batch));
  }
  
  // Mark batch as complete
  batch.state = batch.failedFiles > 0 
    ? (batch.completedFiles > 0 ? "PartiallyCompleted" : "Failed")
    : "Completed";
  batch.completedAt = new Date().toISOString();
  scriptProperties.setProperty(CACHE_PROPERTY_PREFIX + batchId, JSON.stringify(batch));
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
 */
function createGeminiRequest(file, batch) {
  // Fetch file content from Google Drive
  const fileContent = fetchFileFromDrive(file.fileId, batch.accessToken);
  
  const url = `${GEMINI_API_BASE}/models/${batch.geminiModel}:generateContent?key=${batch.geminiApiKey}`;
  
  const requestBody = {
    contents: [{
      parts: [
        { text: batch.prompt },
        {
          inline_data: {
            mime_type: "application/pdf",
            data: fileContent // Base64 encoded
          }
        }
      ]
    }],
    generationConfig: {
      responseMimeType: "application/json"
    }
  };
  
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
 */
function fetchFileFromDrive(fileId, accessToken) {
  const url = `https://www.googleapis.com/drive/v3/files/${fileId}?alt=media`;
  
  const response = UrlFetchApp.fetch(url, {
    headers: {
      'Authorization': `Bearer ${accessToken}`
    },
    muteHttpExceptions: true
  });
  
  if (response.getResponseCode() !== 200) {
    throw new Error(`Failed to fetch file: ${response.getResponseCode()}`);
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
      completedAt: batch.completedAt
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
