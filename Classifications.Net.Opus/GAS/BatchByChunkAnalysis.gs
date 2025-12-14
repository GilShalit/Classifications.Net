/**
 * BatchByChunkAnalysis.gs
 * Google Apps Script for chunk-based batch document analysis
 * 
 * This script processes documents in stateless chunks to avoid the 6-minute
 * GAS execution time limit. Each chunk (up to 10 files) is processed in a
 * separate HTTP request, and results are returned immediately.
 * 
 * The Blazor client orchestrates the chunks:
 * 1. First chunk: Creates a Gemini context cache for the prompt
 * 2. Subsequent chunks: Reference the existing context cache
 * 3. All chunks: Return results immediately, no GAS storage needed
 * 
 * Deploy as a web app with "Execute as: Me" and "Who has access: Anyone"
 * 
 * IMPORTANT NOTE ON FILE ACCESS:
 * This script uses a two-tier authorization strategy for accessing Drive files:
 * 1. Primary: Uses the OAuth access token provided by the client application
 * 2. Fallback: If the token fails (e.g., expired), falls back to the script's own authorization
 */

// Configuration
const API_VERSION = "3.0.0-chunked";
const GEMINI_API_BASE = "https://generativelanguage.googleapis.com/v1beta";
const MAX_CHUNK_SIZE = 10;

/**
 * Handle GET requests - return API version and capabilities
 */
function doGet(e) {
  return ContentService.createTextOutput(JSON.stringify({
    success: true,
    version: API_VERSION,
    capabilities: ["chunkProcessing", "contextCache", "singleFile"],
    maxChunkSize: MAX_CHUNK_SIZE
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
      case "createContextCache":
        result = handleCreateContextCache(payload);
        break;
      case "processChunk":
        result = handleProcessChunk(payload);
        break;
      case "deleteContextCache":
        result = handleDeleteContextCache(payload);
        break;
      case "processSingleFile":
        result = handleSingleFile(payload);
        break;
      default:
        result = {
          success: false,
          error: `Unknown action: ${action}`
        };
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
 * This is called once at the start of a batch and reused for all chunks
 * @param {Object} payload - Request payload
 * @returns {Object} Cache creation result
 */
function handleCreateContextCache(payload) {
  const { prompt, geminiApiKey, geminiModel, ttlSeconds } = payload;
  
  if (!prompt || !geminiApiKey || !geminiModel) {
    return {
      success: false,
      error: "Missing required parameters: prompt, geminiApiKey, or geminiModel"
    };
  }
  
  try {
    const url = `${GEMINI_API_BASE}/cachedContents?key=${geminiApiKey}`;
    const fullModelName = `models/${geminiModel}`;
    
    const requestBody = {
      model: fullModelName,
      contents: [{
        role: "user",
        parts: [{
          text: prompt
        }]
      }],
      ttl: `${ttlSeconds || 7200}s`,
      displayName: `chunk_batch_cache_${Date.now()}`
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
      
      let errorDetail = responseText;
      try {
        const errorJson = JSON.parse(responseText);
        if (errorJson.error && errorJson.error.message) {
          errorDetail = errorJson.error.message;
        }
      } catch (e) {
        // Keep raw responseText
      }
      
      return {
        success: false,
        usesGeminiCache: false,
        error: `Gemini cache creation failed (${responseCode}): ${errorDetail}`
      };
    }
    
    const cacheResponse = JSON.parse(responseText);
    const geminiCacheName = cacheResponse.name;
    const expiresAt = cacheResponse.expireTime;
    
    console.log(`Created Gemini context cache: ${geminiCacheName}`);
    
    return {
      success: true,
      geminiCacheName: geminiCacheName,
      expiresAt: expiresAt,
      usesGeminiCache: true,
      model: geminiModel
    };
    
  } catch (error) {
    console.log(`Cache creation error: ${error.message}`);
    return {
      success: false,
      usesGeminiCache: false,
      error: `Exception creating context cache: ${error.message}`
    };
  }
}

/**
 * Process a chunk of files (up to MAX_CHUNK_SIZE files)
 * This is stateless - results are returned immediately
 * @param {Object} payload - Request payload containing files and cache info
 * @returns {Object} Chunk processing results
 */
function handleProcessChunk(payload) {
  const { 
    files, 
    accessToken, 
    geminiApiKey, 
    geminiModel, 
    geminiCacheName,
    prompt,
    chunkIndex,
    totalChunks 
  } = payload;
  
  if (!files || !Array.isArray(files) || files.length === 0) {
    return {
      success: false,
      error: "No files provided in chunk"
    };
  }
  
  if (files.length > MAX_CHUNK_SIZE) {
    return {
      success: false,
      error: `Chunk size ${files.length} exceeds maximum ${MAX_CHUNK_SIZE}`
    };
  }
  
  if (!geminiApiKey || !geminiModel) {
    return {
      success: false,
      error: "Missing required parameters: geminiApiKey or geminiModel"
    };
  }
  
  // Must have either geminiCacheName or prompt
  if (!geminiCacheName && !prompt) {
    return {
      success: false,
      error: "Either geminiCacheName or prompt must be provided"
    };
  }
  
  const startTime = new Date();
  const results = [];
  const errors = [];
  
  console.log(`Processing chunk ${chunkIndex + 1}/${totalChunks} with ${files.length} files`);
  
  // Create requests for all files in the chunk
  const requests = files.map(file => {
    try {
      return createGeminiRequest(file, {
        accessToken,
        geminiApiKey,
        geminiModel,
        geminiCacheName,
        prompt
      });
    } catch (err) {
      // If we can't even create the request (e.g., file fetch failed), record error
      errors.push({
        fileId: file.fileId,
        fileName: file.fileName,
        error: `Request creation failed: ${err.message}`
      });
      return null;
    }
  }).filter(req => req !== null);
  
  if (requests.length === 0) {
    return {
      success: false,
      chunkIndex: chunkIndex,
      totalChunks: totalChunks,
      results: [],
      errors: errors,
      error: "All file requests failed to create"
    };
  }
  
  try {
    // Execute requests in parallel (UrlFetchApp.fetchAll)
    const responses = UrlFetchApp.fetchAll(requests);
    
    // Map responses back to files (account for filtered nulls)
    let responseIndex = 0;
    for (let i = 0; i < files.length; i++) {
      const file = files[i];
      
      // Skip files that had request creation errors
      if (errors.some(e => e.fileId === file.fileId)) {
        continue;
      }
      
      const response = responses[responseIndex++];
      
      try {
        if (response.getResponseCode() === 200) {
          const result = JSON.parse(response.getContentText());
          const text = extractTextFromGeminiResponse(result);
          
          if (text) {
            results.push({
              fileId: file.fileId,
              fileName: file.fileName,
              rawText: text,
              processedAt: new Date().toISOString()
            });
          } else {
            errors.push({
              fileId: file.fileId,
              fileName: file.fileName,
              error: "No text in Gemini response"
            });
          }
        } else {
          const errorText = response.getContentText().substring(0, 300);
          errors.push({
            fileId: file.fileId,
            fileName: file.fileName,
            error: `HTTP ${response.getResponseCode()}: ${errorText}`
          });
        }
      } catch (err) {
        errors.push({
          fileId: file.fileId,
          fileName: file.fileName,
          error: `Response processing error: ${err.message}`
        });
      }
    }
  } catch (error) {
    // Batch request failed entirely
    return {
      success: false,
      chunkIndex: chunkIndex,
      totalChunks: totalChunks,
      results: results,
      errors: errors,
      error: `Batch request failed: ${error.message}`
    };
  }
  
  const processingTimeMs = new Date() - startTime;
  
  console.log(`Chunk ${chunkIndex + 1}/${totalChunks} completed: ${results.length} success, ${errors.length} errors in ${processingTimeMs}ms`);
  
  return {
    success: true,
    chunkIndex: chunkIndex,
    totalChunks: totalChunks,
    filesInChunk: files.length,
    completedFiles: results.length,
    failedFiles: errors.length,
    results: results,
    errors: errors,
    processingTimeMs: processingTimeMs
  };
}

/**
 * Delete a context cache from Gemini servers
 * Called after all chunks are processed
 * @param {Object} payload - Request payload
 * @returns {Object} Deletion result
 */
function handleDeleteContextCache(payload) {
  const { geminiCacheName, geminiApiKey } = payload;
  
  if (!geminiCacheName || !geminiApiKey) {
    return {
      success: false,
      error: "Missing required parameters: geminiCacheName or geminiApiKey"
    };
  }
  
  try {
    const url = `${GEMINI_API_BASE}/${geminiCacheName}?key=${geminiApiKey}`;
    
    const response = UrlFetchApp.fetch(url, {
      method: "delete",
      muteHttpExceptions: true
    });
    
    const responseCode = response.getResponseCode();
    
    if (responseCode === 200 || responseCode === 204) {
      console.log(`Successfully deleted Gemini cache: ${geminiCacheName}`);
      return { success: true };
    } else if (responseCode === 404) {
      // Cache already expired or deleted - not an error
      console.log(`Gemini cache already gone (404): ${geminiCacheName}`);
      return { success: true, alreadyDeleted: true };
    } else {
      const errorText = response.getContentText();
      console.log(`Failed to delete Gemini cache (${responseCode}): ${errorText}`);
      return { 
        success: false, 
        error: `HTTP ${responseCode}: ${errorText.substring(0, 100)}` 
      };
    }
  } catch (error) {
    return { 
      success: false, 
      error: `Exception deleting cache: ${error.message}` 
    };
  }
}

/**
 * Create a Gemini API request for a single file
 * @param {Object} file - File info with fileId and fileName
 * @param {Object} config - Configuration with API keys and cache info
 * @returns {Object} Request configuration for UrlFetchApp.fetchAll
 */
function createGeminiRequest(file, config) {
  const { accessToken, geminiApiKey, geminiModel, geminiCacheName, prompt } = config;
  
  // Fetch file content from Google Drive
  const fileContent = fetchFileFromDrive(file.fileId, accessToken);
  
  const url = `${GEMINI_API_BASE}/models/${geminiModel}:generateContent?key=${geminiApiKey}`;
  
  let requestBody;
  
  if (geminiCacheName) {
    // Use cached content - significantly reduces token usage
    requestBody = {
      cachedContent: geminiCacheName,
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
 * @param {string} fileId - Google Drive file ID
 * @param {string} accessToken - OAuth access token
 * @returns {string} Base64 encoded file content
 */
function fetchFileFromDrive(fileId, accessToken) {
  try {
    if (accessToken) {
      return fetchFileWithToken(fileId, accessToken);
    } else {
      // No token provided, use script's own authorization
      const file = DriveApp.getFileById(fileId);
      return Utilities.base64Encode(file.getBlob().getBytes());
    }
  } catch (driveError) {
    // If token failed, try falling back to script's authorization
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
 * @param {Object} response - Gemini API response
 * @returns {string|null} Extracted text or null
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
 * Handle single file processing (for backward compatibility and small batches)
 * @param {Object} payload - Request payload
 * @returns {Object} Processing result
 */
function handleSingleFile(payload) {
  const { fileId, fileName, accessToken, geminiApiKey, geminiModel, prompt, geminiCacheName } = payload;
  
  if (!fileId || !geminiApiKey || !geminiModel) {
    return {
      success: false,
      error: "Missing required parameters"
    };
  }
  
  if (!geminiCacheName && !prompt) {
    return {
      success: false,
      error: "Either geminiCacheName or prompt must be provided"
    };
  }
  
  try {
    const request = createGeminiRequest(
      { fileId, fileName: fileName || fileId },
      { accessToken, geminiApiKey, geminiModel, geminiCacheName, prompt }
    );
    
    const response = UrlFetchApp.fetch(request.url, {
      method: request.method,
      contentType: request.contentType,
      payload: request.payload,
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
        fileId: fileId,
        fileName: fileName,
        rawText: text,
        processedAt: new Date().toISOString()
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
