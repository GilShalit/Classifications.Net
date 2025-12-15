/**
 * TrueBatchProcessing.gs
 * Google Apps Script for true batch document analysis using Gemini Batch API
 * 
 * This script provides endpoints for:
 * - Creating context caches for prompts
 * - Uploading files from Google Drive to Gemini File API
 * - Creating JSONL files with file references and cachedContent
 * - Submitting batch jobs to Gemini Batch API
 * - Retrieving batch results from output file
 * - Cleaning up uploaded files from Gemini File API
 * 
 * Note: Batch status polling is done directly from C# to avoid GAS timeouts
 * 
 * Deploy as a web app with:
 * - "Execute as: Me" 
 * - "Who has access: Anyone" (NOT "Anyone with Google account" - critical for CORS)
 * 
 * IMPORTANT: Use the /exec endpoint URL (not /dev)
 */

// Configuration
const API_VERSION = "2.0.11-true-batch";
const GEMINI_API_BASE = "https://generativelanguage.googleapis.com/v1beta";
const CACHE_PROPERTY_PREFIX = "true_batch_";

/**
 * Handle GET requests - return API version and capabilities
 */
function doGet(e) {
  return ContentService.createTextOutput(JSON.stringify({
    success: true,
    version: API_VERSION,
    capabilities: ["trueBatch", "contextCache", "fileUpload", "jsonlCreation", "batchSubmit", "batchResults"]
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
      case "uploadFilesToGemini":
        result = handleUploadFilesToGemini(payload);
        break;
      case "createBatchJsonl":
        result = handleCreateBatchJsonl(payload);
        break;
      case "submitBatchJob":
        result = handleSubmitBatchJob(payload);
        break;
      case "getBatchResults":
        result = handleGetBatchResults(payload);
        break;
      case "cleanupBatchFiles":
        result = handleCleanupBatchFiles(payload);
        break;
      case "deleteContextCache":
        result = handleDeleteContextCache(payload);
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
      error: `Server error: ${error.message || String(error) || 'Unknown error'}`
    })).setMimeType(ContentService.MimeType.JSON);
  }
}

/**
 * Create a context cache for the prompt using Gemini's cachedContents API
 */
function handleCreateContextCache(payload) {
  const { prompt, geminiApiKey, geminiModel, ttlSeconds } = payload;
  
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
      displayName: `true_batch_cache_${Date.now()}`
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
      } catch (e) {}
      
      return {
        success: false,
        error: `Gemini cache API error (${responseCode}): ${errorDetail}`
      };
    }
    
    const cacheResponse = JSON.parse(responseText);
    const geminiCacheName = cacheResponse.name;
    const expiresAt = cacheResponse.expireTime;
    
    console.log(`Created Gemini cache: ${geminiCacheName}`);
    
    return {
      success: true,
      geminiCacheName: geminiCacheName,
      expiresAt: expiresAt,
      usesGeminiCache: true
    };
    
  } catch (error) {
    console.log(`Cache creation error: ${error.message}`);
    return {
      success: false,
      error: `Exception creating context cache: ${error.message}`
    };
  }
}

/**
 * Delete a context cache from Gemini servers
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
 * Upload files from Google Drive to Gemini File API
 */
function handleUploadFilesToGemini(payload) {
  const { files, accessToken, geminiApiKey, batchId, chunkIndex } = payload;
  
  try {
    const scriptProperties = PropertiesService.getScriptProperties();
    const batchKey = CACHE_PROPERTY_PREFIX + batchId;
    let batchState = null;
    
    if (batchId) {
      const batchData = scriptProperties.getProperty(batchKey);
      if (batchData) {
        batchState = JSON.parse(batchData);
      }
    }
    
    if (!batchState) {
      batchState = {
        batchId: batchId || `batch_${Date.now()}_${Math.random().toString(36).substr(2, 9)}`,
        state: "Uploading",
        totalFiles: files.length,
        uploadedFiles: 0,
        fileMappings: {},
        uploadedFileNames: [], // Track Gemini file names for cleanup
        startedAt: new Date().toISOString(),
        chunkIndex: chunkIndex || 0
      };
    }
    
    const fileMappings = {};
    const uploadedFileNames = [];
    let uploadedCount = 0;
    let failedCount = 0;
    const errors = [];
    
    for (let i = 0; i < files.length; i++) {
      const file = files[i];
      
      try {
        // Read file from Google Drive
        const fileContent = fetchFileFromDrive(file.fileId, accessToken);
        
        // Upload to Gemini File API using resumable upload
        const uploadResult = uploadFileToGeminiResumable(fileContent, file.fileName, geminiApiKey);
        
        if (uploadResult.success && uploadResult.fileName) {
          // Use the full URI for file references in requests, fall back to name if URI not available
          const fileUriForRequest = uploadResult.fileUri || uploadResult.fileName;
          console.log(`File ${file.fileName}: Using URI "${fileUriForRequest}" (raw fileUri: ${uploadResult.fileUri}, fileName: ${uploadResult.fileName})`);
          fileMappings[file.fileId] = {
            fileId: file.fileId,
            fileName: file.fileName,
            geminiFileUri: fileUriForRequest,
            geminiFileName: uploadResult.fileName // Keep the name for cleanup operations
          };
          uploadedFileNames.push(uploadResult.fileName); // Use name for cleanup
          uploadedCount++;
        } else {
          errors.push({
            fileId: file.fileId,
            fileName: file.fileName,
            error: uploadResult.error || "Failed to upload to Gemini File API"
          });
          failedCount++;
        }
      } catch (error) {
        errors.push({
          fileId: file.fileId,
          fileName: file.fileName,
          error: error.message
        });
        failedCount++;
      }
    }
    
    // Update batch state
    Object.assign(batchState.fileMappings, fileMappings);
    batchState.uploadedFileNames = (batchState.uploadedFileNames || []).concat(uploadedFileNames);
    batchState.uploadedFiles += uploadedCount;
    batchState.chunkIndex = chunkIndex || batchState.chunkIndex;
    
    scriptProperties.setProperty(batchKey, JSON.stringify(batchState));
    
    return {
      success: true,
      batchId: batchState.batchId,
      uploadedFiles: uploadedCount,
      failedFiles: failedCount,
      totalFiles: files.length,
      fileMappings: fileMappings,
      errors: errors,
      isComplete: batchState.uploadedFiles >= batchState.totalFiles
    };
    
  } catch (error) {
    return {
      success: false,
      error: `Failed to upload files: ${error.message}`
    };
  }
}

/**
 * Upload a single file to Gemini File API using resumable upload
 * @param {string} base64Content - Base64 encoded file content
 * @param {string} fileName - The file name
 * @param {string} geminiApiKey - Gemini API key
 * @returns {object} {success: boolean, fileName: string|null, fileUri: string|null, error: string|null}
 */
function uploadFileToGeminiResumable(base64Content, fileName, geminiApiKey) {
  try {
    // Step 1: Initiate resumable upload
    const initUrl = `https://generativelanguage.googleapis.com/upload/v1beta/files?key=${geminiApiKey}`;
    
    const fileBytes = Utilities.base64Decode(base64Content);
    const numBytes = fileBytes.length;
    
    console.log(`Initiating upload for ${fileName}, size: ${numBytes} bytes`);
    
    const initResponse = UrlFetchApp.fetch(initUrl, {
      method: "post",
      headers: {
        "X-Goog-Upload-Protocol": "resumable",
        "X-Goog-Upload-Command": "start",
        "X-Goog-Upload-Header-Content-Length": numBytes.toString(),
        "X-Goog-Upload-Header-Content-Type": "application/pdf",
        "Content-Type": "application/json"
      },
      payload: JSON.stringify({
        file: {
          displayName: fileName
        }
      }),
      muteHttpExceptions: true
    });
    
    const initCode = initResponse.getResponseCode();
    const responseHeaders = initResponse.getHeaders();
    const responseBody = initResponse.getContentText();
    
    console.log(`Init response code: ${initCode}`);
    console.log(`Response headers: ${JSON.stringify(responseHeaders)}`);
    console.log(`Response body: ${responseBody.substring(0, 500)}`);
    
    if (initCode !== 200) {
      const errorText = responseBody;
      console.log(`File upload init failed (${initCode}): ${errorText}`);
      let errorMsg = `Init failed (${initCode})`;
      try {
        const errorJson = JSON.parse(errorText);
        if (errorJson.error && errorJson.error.message) {
          errorMsg = errorJson.error.message;
        } else {
          errorMsg = errorText.substring(0, 200);
        }
      } catch (e) {
        errorMsg = errorText.substring(0, 200);
      }
      return {success: false, fileName: null, fileUri: null, error: errorMsg};
    }
    
    // Get the upload URL from response headers - check both cases
    const uploadUrl = responseHeaders["X-Goog-Upload-URL"] || responseHeaders["x-goog-upload-url"];
    
    if (!uploadUrl) {
      // Check if response body contains error even though status is 200
      let errorMsg = "No upload URL in response headers";
      try {
        const responseJson = JSON.parse(responseBody);
        if (responseJson.error) {
          errorMsg = `API error: ${responseJson.error.message || JSON.stringify(responseJson.error)}`;
        }
      } catch (e) {
        // Not JSON, use default message
      }
      console.log(`${errorMsg}. Available headers: ${Object.keys(responseHeaders).join(', ')}`);
      return {success: false, fileName: null, fileUri: null, error: errorMsg};
    }
    
    // Step 2: Upload the file content
    const uploadResponse = UrlFetchApp.fetch(uploadUrl, {
      method: "post",
      headers: {
        "X-Goog-Upload-Command": "upload, finalize",
        "X-Goog-Upload-Offset": "0",
        "Content-Type": "application/pdf"
      },
      payload: fileBytes,
      muteHttpExceptions: true
    });
    
    const uploadCode = uploadResponse.getResponseCode();
    if (uploadCode !== 200) {
      const errorText = uploadResponse.getContentText();
      console.log(`File upload failed (${uploadCode}): ${errorText}`);
      let errorMsg = `Upload failed (${uploadCode})`;
      try {
        const errorJson = JSON.parse(errorText);
        if (errorJson.error && errorJson.error.message) {
          errorMsg = errorJson.error.message;
        } else {
          errorMsg = errorText.substring(0, 200);
        }
      } catch (e) {
        errorMsg = errorText.substring(0, 200);
      }
      return {success: false, fileName: null, fileUri: null, error: errorMsg};
    }
    
    const uploadResponseText = uploadResponse.getContentText();
    console.log(`FULL UPLOAD RESPONSE: ${uploadResponseText}`);
    
    const fileData = JSON.parse(uploadResponseText);
    const geminiFileName = fileData.file?.name;
    // The uri field from upload response - may or may not be present
    let geminiFileUri = fileData.file?.uri;
    
    // If no URI in response, construct it from the file name
    // The fileUri format for batch requests should be the full path
    if (!geminiFileUri && geminiFileName) {
      geminiFileUri = `https://generativelanguage.googleapis.com/v1beta/${geminiFileName}`;
      console.log(`Constructed URI from name: ${geminiFileUri}`);
    }
    
    console.log(`Upload response - name: ${geminiFileName}, uri: ${geminiFileUri}`);
    
    if (!geminiFileName) {
      const errorMsg = "No file name in upload response";
      console.log(errorMsg);
      return {success: false, fileName: null, fileUri: null, error: errorMsg};
    }
    
    // Step 3: Wait for file to become ACTIVE
    let attempts = 0;
    const maxAttempts = 30;
    let activeFileUri = geminiFileUri; // May get updated from status check
    
    while (attempts < maxAttempts) {
      const statusUrl = `${GEMINI_API_BASE}/${geminiFileName}?key=${geminiApiKey}`;
      const statusResponse = UrlFetchApp.fetch(statusUrl, {
        muteHttpExceptions: true
      });
      
      if (statusResponse.getResponseCode() === 200) {
        const statusData = JSON.parse(statusResponse.getContentText());
        const state = statusData.state;
        
        // Update URI from status response if available
        if (statusData.uri) {
          activeFileUri = statusData.uri;
        }
        
        if (state === "ACTIVE") {
          return {success: true, fileName: geminiFileName, fileUri: activeFileUri, error: null};
        } else if (state === "FAILED") {
          const errorMsg = `File processing failed: ${geminiFileName}`;
          console.log(errorMsg);
          return {success: false, fileName: null, fileUri: null, error: errorMsg};
        }
      }
      
      Utilities.sleep(1000);
      attempts++;
    }
    
    // Return the file name even if still processing - batch API should handle it
    return {success: true, fileName: geminiFileName, fileUri: activeFileUri, error: null};
    
  } catch (error) {
    const errorMsg = `Exception: ${error.message}`;
    console.log(`Error uploading file to Gemini: ${errorMsg}`);
    return {success: false, fileName: null, fileUri: null, error: errorMsg};
  }
}

/**
 * Create JSONL content with file references for batch processing
 */
function handleCreateBatchJsonl(payload) {
  const { fileMappings, prompt, geminiCacheName, geminiModel, batchId } = payload;
  
  try {
    const jsonlLines = [];
    const lineMapping = []; // Track line index -> file mapping for result correlation
    
    for (const fileId in fileMappings) {
      const mapping = fileMappings[fileId];
      const geminiFileUri = mapping.geminiFileUri;
      
      if (!geminiFileUri) {
        continue;
      }
      
      // Store mapping for this line (before pushing to jsonlLines)
      lineMapping.push({
        lineIndex: jsonlLines.length,
        fileId: fileId,
        fileName: mapping.fileName,
        geminiFileUri: geminiFileUri
      });
      
      // Build parts array for the request
      const parts = [];
      
      // Add prompt as first part if no cached content
      if (!geminiCacheName && prompt) {
        parts.push({ text: prompt });
      }
      
      // Add file data
      parts.push({
        fileData: {
          fileUri: geminiFileUri,
          mimeType: "application/pdf"
        }
      });
      
      // Build GenerateContentRequest object for Gemini Batch API
      // Each JSONL line must be wrapped in a "request" field
      // NOTE: Do NOT include 'model' field - it's specified in the batch endpoint URL
      const jsonlLine = {
        request: {
          contents: [{
            role: "user",
            parts: parts
          }],
          generationConfig: {
            responseMimeType: "application/json"
          }
        }
      };
      
      // Add cachedContent if available (inside the request object)
      if (geminiCacheName) {
        jsonlLine.request.cachedContent = geminiCacheName;
      }
      
      jsonlLines.push(JSON.stringify(jsonlLine));
    }
    
    const jsonlContent = jsonlLines.join('\n');
    
    // Store in batch state including line mapping for result correlation
    const scriptProperties = PropertiesService.getScriptProperties();
    const batchKey = CACHE_PROPERTY_PREFIX + batchId;
    const batchData = scriptProperties.getProperty(batchKey);
    
    if (batchData) {
      const batchState = JSON.parse(batchData);
      batchState.jsonlLineCount = jsonlLines.length;
      batchState.lineMapping = lineMapping; // Store for result parsing
      scriptProperties.setProperty(batchKey, JSON.stringify(batchState));
    }
    
    // Enhanced debug logging to verify JSONL format
    console.log(`Created JSONL with ${jsonlLines.length} lines`);
    if (jsonlLines.length > 0) {
      console.log(`FULL FIRST LINE: ${jsonlLines[0]}`);
    }
    
    return {
      success: true,
      batchId: batchId,
      jsonlLineCount: jsonlLines.length,
      jsonlContent: jsonlContent,
      lineMapping: lineMapping // Return for debugging/verification
    };
    
  } catch (error) {
    return {
      success: false,
      error: `Failed to create JSONL: ${error.message}`
    };
  }
}

/**
 * Submit batch job to Gemini Batch API
 */
function handleSubmitBatchJob(payload) {
  const { jsonlContent, geminiApiKey, geminiModel, batchId } = payload;
  
  if (!jsonlContent) {
    return {
      success: false,
      error: "Missing required parameter: jsonlContent"
    };
  }
  
  if (!geminiApiKey) {
    return {
      success: false,
      error: "Missing required parameter: geminiApiKey"
    };
  }
  
  if (!geminiModel) {
    return {
      success: false,
      error: "Missing required parameter: geminiModel"
    };
  }
  
  if (!batchId) {
    return {
      success: false,
      error: "Missing required parameter: batchId"
    };
  }
  
  try {
    // Step 1: Upload JSONL file to Gemini File API
    const jsonlBytes = Utilities.newBlob(jsonlContent, 'application/jsonl').getBytes();
    const jsonlFileName = `batch-${batchId}.jsonl`;
    
    // Initiate resumable upload for JSONL
    const initUrl = `https://generativelanguage.googleapis.com/upload/v1beta/files?key=${geminiApiKey}`;
    
    const initResponse = UrlFetchApp.fetch(initUrl, {
      method: "post",
      headers: {
        "X-Goog-Upload-Protocol": "resumable",
        "X-Goog-Upload-Command": "start",
        "X-Goog-Upload-Header-Content-Length": jsonlBytes.length.toString(),
        "X-Goog-Upload-Header-Content-Type": "application/jsonl",
        "Content-Type": "application/json"
      },
      payload: JSON.stringify({
        file: {
          displayName: jsonlFileName
        }
      }),
      muteHttpExceptions: true
    });
    
    const initCode = initResponse.getResponseCode();
    const responseHeaders = initResponse.getHeaders();
    const responseBody = initResponse.getContentText();
    
    if (initCode !== 200) {
      let errorMsg = `Failed to initiate JSONL upload (${initCode})`;
      try {
        const errorJson = JSON.parse(responseBody);
        if (errorJson.error && errorJson.error.message) {
          errorMsg = errorJson.error.message;
        }
      } catch (e) {
        errorMsg = responseBody.substring(0, 200);
      }
      return {
        success: false,
        error: errorMsg
      };
    }
    
    // Get the upload URL from response headers
    let uploadUrl = responseHeaders["X-Goog-Upload-URL"] || responseHeaders["x-goog-upload-url"];
    
    if (!uploadUrl) {
      for (const key in responseHeaders) {
        if (key.toLowerCase() === "x-goog-upload-url") {
          uploadUrl = responseHeaders[key];
          break;
        }
      }
    }
    
    if (!uploadUrl) {
      let errorMsg = "No upload URL for JSONL file";
      try {
        const responseJson = JSON.parse(responseBody);
        if (responseJson.error) {
          errorMsg = `API error: ${responseJson.error.message || JSON.stringify(responseJson.error)}`;
        }
      } catch (e) {
        // Not JSON, use default message
      }
      return {
        success: false,
        error: errorMsg
      };
    }
    
    // Upload JSONL content
    const uploadResponse = UrlFetchApp.fetch(uploadUrl, {
      method: "post",
      headers: {
        "X-Goog-Upload-Command": "upload, finalize",
        "X-Goog-Upload-Offset": "0",
        "Content-Type": "application/jsonl"
      },
      payload: jsonlBytes,
      muteHttpExceptions: true
    });
    
    if (uploadResponse.getResponseCode() !== 200) {
      return {
        success: false,
        error: `Failed to upload JSONL: ${uploadResponse.getContentText()}`
      };
    }
    
    const jsonlFileData = JSON.parse(uploadResponse.getContentText());
    const jsonlFileUri = jsonlFileData.file?.name;
    
    if (!jsonlFileUri) {
      return {
        success: false,
        error: "No file name returned for JSONL upload"
      };
    }
    
    // Wait for JSONL file to be ACTIVE
    let attempts = 0;
    while (attempts < 30) {
      const statusUrl = `${GEMINI_API_BASE}/${jsonlFileUri}?key=${geminiApiKey}`;
      const statusResponse = UrlFetchApp.fetch(statusUrl, { muteHttpExceptions: true });
      
      if (statusResponse.getResponseCode() === 200) {
        const statusData = JSON.parse(statusResponse.getContentText());
        if (statusData.state === "ACTIVE") {
          break;
        }
      }
      Utilities.sleep(1000);
      attempts++;
    }
    
    // Step 2: Create batch job
    const modelPath = `models/${geminiModel}`;
    const batchUrl = `${GEMINI_API_BASE}/${modelPath}:batchGenerateContent?key=${geminiApiKey}`;
    
    const batchRequest = {
      batch: {
        displayName: `batch-${batchId}`,
        inputConfig: {
          fileName: jsonlFileUri
        }
      }
    };
    
    // Debug: Log the request being sent
    console.log(`Batch request: ${JSON.stringify(batchRequest)}`);
    console.log(`JSONL file URI: ${jsonlFileUri}`);
    
    const batchResponse = UrlFetchApp.fetch(batchUrl, {
      method: "post",
      contentType: "application/json",
      payload: JSON.stringify(batchRequest),
      muteHttpExceptions: true
    });
    
    const batchResponseCode = batchResponse.getResponseCode();
    const batchResponseText = batchResponse.getContentText();
    
    if (batchResponseCode !== 200 && batchResponseCode !== 201) {
      let errorMsg = `Batch API error (${batchResponseCode})`;
      try {
        if (batchResponseText && batchResponseText.trim()) {
          const errorJson = JSON.parse(batchResponseText);
          if (errorJson.error) {
            // Extract just the message, don't duplicate it
            errorMsg = errorJson.error.message || JSON.stringify(errorJson.error);
            // If message contains newlines, it might have multiple errors - keep as is
            // but ensure we don't add extra prefixes
          } else {
            errorMsg = batchResponseText.substring(0, 500);
          }
        } else {
          errorMsg = `Batch API returned ${batchResponseCode} with empty response body`;
        }
      } catch (e) {
        errorMsg = batchResponseText ? batchResponseText.substring(0, 500) : `Empty response (${batchResponseCode})`;
      }
      return {
        success: false,
        error: errorMsg  // Return API error message as-is, no prefix
      };
    }
    
    // Parse response and validate
    let batchData;
    try {
      batchData = JSON.parse(batchResponseText);
    } catch (parseError) {
      return {
        success: false,
        error: `Invalid JSON response from batch API: ${parseError.message || 'Unknown parse error'}`
      };
    }
    
    // Log the full response for debugging
    console.log(`Batch API response (${batchResponseCode}): ${batchResponseText.substring(0, 1000)}`);
    
    const geminiBatchName = batchData.name;
    
    if (!geminiBatchName) {
      return {
        success: false,
        error: `Batch API response missing 'name' field. Response: ${batchResponseText.substring(0, 200)}`
      };
    }
    
    // Update batch state
    const scriptProperties = PropertiesService.getScriptProperties();
    const batchKey = CACHE_PROPERTY_PREFIX + batchId;
    const existingData = scriptProperties.getProperty(batchKey);
    
    if (existingData) {
      const batchState = JSON.parse(existingData);
      batchState.geminiBatchName = geminiBatchName;
      batchState.jsonlFileUri = jsonlFileUri;
      batchState.state = "Submitted";
      batchState.submittedAt = new Date().toISOString();
      scriptProperties.setProperty(batchKey, JSON.stringify(batchState));
    }
    
    return {
      success: true,
      batchId: batchId,
      geminiBatchName: geminiBatchName,
      jsonlFileUri: jsonlFileUri,
      submittedAt: new Date().toISOString(),
      // Debug info - remove after fixing
      debugResponse: batchResponseText.substring(0, 500),
      debugResponseKeys: Object.keys(batchData).join(', ')
    };
    
  } catch (error) {
    return {
      success: false,
      error: `Failed to submit batch job: ${error.message || String(error)}`
    };
  }
}

/**
 * Get batch results - downloads and parses output file
 */
function handleGetBatchResults(payload) {
  const { geminiBatchName, geminiApiKey, batchId } = payload;
  
  try {
    // Get batch status first to get output file URI
    const statusUrl = `${GEMINI_API_BASE}/${geminiBatchName}?key=${geminiApiKey}`;
    const statusResponse = UrlFetchApp.fetch(statusUrl, { muteHttpExceptions: true });
    
    if (statusResponse.getResponseCode() !== 200) {
      return {
        success: false,
        error: `Failed to get batch status: ${statusResponse.getContentText()}`
      };
    }
    
    const operationResponse = JSON.parse(statusResponse.getContentText());
    
    // The response is an Operation object - state is in metadata, done indicates completion
    const batchState = operationResponse.metadata?.state;
    const isDone = operationResponse.done === true;
    
    console.log(`Batch status: done=${isDone}, state=${batchState}`);
    
    // Check if batch is complete - use done flag first, then fall back to state
    const isSucceeded = isDone || 
                        batchState === "JOB_STATE_SUCCEEDED" || 
                        batchState === "SUCCEEDED" || 
                        batchState === "BATCH_STATE_SUCCEEDED";
    
    if (!isSucceeded) {
      return {
        success: true,
        batchId: batchId,
        geminiBatchName: geminiBatchName,
        state: batchState || "unknown",
        results: [],
        errors: [],
        message: `Batch job is ${batchState || "in progress"}`
      };
    }
    
    // Get output file URI from response (when done=true)
    // Try multiple possible locations based on API structure
    const outputFileUri = operationResponse.response?.outputConfig?.fileName ||
                          operationResponse.response?.fileUri ||
                          operationResponse.metadata?.output?.fileName;
    
    console.log(`Output file URI: ${outputFileUri}`);
    
    if (!outputFileUri) {
      // Try to get results from response directly
      return {
        success: true,
        batchId: batchId,
        geminiBatchName: geminiBatchName,
        state: batchState || "SUCCEEDED",
        results: [],
        errors: [],
        message: "Batch completed but no output file URI found",
        debugResponse: JSON.stringify(operationResponse).substring(0, 500)
      };
    }
    
    // Download and parse output file
    const outputUrl = `${GEMINI_API_BASE}/${outputFileUri}?key=${geminiApiKey}&alt=media`;
    const outputResponse = UrlFetchApp.fetch(outputUrl, { muteHttpExceptions: true });
    
    if (outputResponse.getResponseCode() !== 200) {
      return {
        success: false,
        error: `Failed to download output file: ${outputResponse.getContentText()}`
      };
    }
    
    const outputContent = outputResponse.getContentText();
    const results = [];
    const errors = [];
    
    // Parse JSONL output
    const lines = outputContent.split('\n').filter(line => line.trim());
    
    // Get line mapping from batch state (used to correlate results by line order)
    const scriptProperties = PropertiesService.getScriptProperties();
    const batchKey = CACHE_PROPERTY_PREFIX + batchId;
    const batchData = scriptProperties.getProperty(batchKey);
    const batchStateData = batchData ? JSON.parse(batchData) : {};
    const lineMapping = batchStateData.lineMapping || [];
    
    console.log(`Parsing ${lines.length} result lines with ${lineMapping.length} line mappings`);
    
    for (let i = 0; i < lines.length; i++) {
      const line = lines[i];
      try {
        const resultObj = JSON.parse(line);
        
        // Use line index to get the corresponding file info from lineMapping
        const mapping = lineMapping[i] || {};
        const fileId = mapping.fileId || `line-${i}`;
        const fileName = mapping.fileName || 'unknown';
        
        // Gemini batch response structure: each line is a GenerateContentResponse
        // Check for error in the response
        if (resultObj.error) {
          errors.push({
            fileId: fileId,
            fileName: fileName,
            error: resultObj.error.message || JSON.stringify(resultObj.error)
          });
        } else {
          // Extract text from GenerateContentResponse (candidates[0].content.parts[0].text)
          const responseText = extractTextFromBatchResponse(resultObj);
          
          results.push({
            fileId: fileId,
            fileName: fileName,
            rawText: responseText,
            processedAt: new Date().toISOString()
          });
        }
      } catch (parseError) {
        console.log(`Error parsing result line ${i}: ${parseError.message}`);
        // Still try to record the error with file info if available
        const mapping = lineMapping[i] || {};
        errors.push({
          fileId: mapping.fileId || `line-${i}`,
          fileName: mapping.fileName || 'unknown',
          error: `Parse error: ${parseError.message}`
        });
      }
    }
    
    return {
      success: true,
      batchId: batchId,
      geminiBatchName: geminiBatchName,
      state: batchState || "SUCCEEDED",
      results: results,
      errors: errors
    };
    
  } catch (error) {
    return {
      success: false,
      error: `Exception getting batch results: ${error.message}`
    };
  }
}

/**
 * Extract text content from batch response
 */
function extractTextFromBatchResponse(response) {
  try {
    if (response.candidates && response.candidates.length > 0) {
      const candidate = response.candidates[0];
      if (candidate.content && candidate.content.parts && candidate.content.parts.length > 0) {
        return candidate.content.parts[0].text;
      }
    }
    // Try alternative response structure
    if (response.text) {
      return response.text;
    }
    if (response.content) {
      return typeof response.content === 'string' ? response.content : JSON.stringify(response.content);
    }
  } catch (e) {
    console.log(`Error extracting text: ${e.message}`);
  }
  return null;
}

/**
 * Cleanup uploaded files from Gemini File API
 */
function handleCleanupBatchFiles(payload) {
  const { batchId, geminiApiKey } = payload;
  
  try {
    const scriptProperties = PropertiesService.getScriptProperties();
    const batchKey = CACHE_PROPERTY_PREFIX + batchId;
    const batchData = scriptProperties.getProperty(batchKey);
    
    if (!batchData) {
      return {
        success: true,
        message: "Batch not found (may already be cleaned up)",
        cleanedItems: []
      };
    }
    
    const batchState = JSON.parse(batchData);
    const fileNames = batchState.uploadedFileNames || [];
    const jsonlFileUri = batchState.jsonlFileUri;
    const geminiCacheName = batchState.geminiCacheName;
    
    const cleanedItems = [];
    const errors = [];
    
    // Delete uploaded PDF files
    for (const fileName of fileNames) {
      try {
        const deleteUrl = `${GEMINI_API_BASE}/${fileName}?key=${geminiApiKey}`;
        const response = UrlFetchApp.fetch(deleteUrl, {
          method: "delete",
          muteHttpExceptions: true
        });
        
        const code = response.getResponseCode();
        if (code === 200 || code === 204 || code === 404) {
          cleanedItems.push(`file:${fileName}`);
        } else {
          errors.push(`Failed to delete ${fileName}: ${code}`);
        }
      } catch (error) {
        errors.push(`Error deleting ${fileName}: ${error.message}`);
      }
    }
    
    // Delete JSONL file
    if (jsonlFileUri) {
      try {
        const deleteUrl = `${GEMINI_API_BASE}/${jsonlFileUri}?key=${geminiApiKey}`;
        const response = UrlFetchApp.fetch(deleteUrl, {
          method: "delete",
          muteHttpExceptions: true
        });
        
        const code = response.getResponseCode();
        if (code === 200 || code === 204 || code === 404) {
          cleanedItems.push(`jsonl:${jsonlFileUri}`);
        } else {
          errors.push(`Failed to delete JSONL ${jsonlFileUri}: ${code}`);
        }
      } catch (error) {
        errors.push(`Error deleting JSONL: ${error.message}`);
      }
    }
    
    // Delete context cache if present
    if (geminiCacheName) {
      try {
        const deleteUrl = `${GEMINI_API_BASE}/${geminiCacheName}?key=${geminiApiKey}`;
        const response = UrlFetchApp.fetch(deleteUrl, {
          method: "delete",
          muteHttpExceptions: true
        });
        
        const code = response.getResponseCode();
        if (code === 200 || code === 204 || code === 404) {
          cleanedItems.push(`cache:${geminiCacheName}`);
        }
      } catch (error) {
        // Cache cleanup is non-critical
        console.log(`Cache cleanup warning: ${error.message}`);
      }
    }
    
    // Delete batch state
    scriptProperties.deleteProperty(batchKey);
    cleanedItems.push(`state:${batchId}`);
    
    return {
      success: true,
      cleanedItems: cleanedItems,
      errors: errors.length > 0 ? errors : undefined,
      message: `Cleaned up ${cleanedItems.length} item(s)`
    };
    
  } catch (error) {
    return {
      success: false,
      error: `Exception cleaning up batch files: ${error.message}`
    };
  }
}

/**
 * Fetch file from Google Drive and return base64 encoded content
 */
function fetchFileFromDrive(fileId, accessToken) {
  try {
    if (accessToken) {
      return fetchFileWithToken(fileId, accessToken);
    } else {
      const file = DriveApp.getFileById(fileId);
      return Utilities.base64Encode(file.getBlob().getBytes());
    }
  } catch (driveError) {
    if (accessToken) {
      try {
        console.log(`Access token failed for file ${fileId}, falling back to script authorization`);
        const file = DriveApp.getFileById(fileId);
        return Utilities.base64Encode(file.getBlob().getBytes());
      } catch (fallbackError) {
        throw new Error(`Failed to access file: ${driveError.message}. Fallback: ${fallbackError.message}`);
      }
    } else {
      throw new Error(`Failed to access file from Drive: ${driveError.message}`);
    }
  }
}

/**
 * Fetches a file from Google Drive using an access token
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