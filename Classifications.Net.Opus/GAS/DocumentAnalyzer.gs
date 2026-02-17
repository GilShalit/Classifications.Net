/**
 * Classifications.Net Document Analyzer
 * Google Apps Script for analyzing PDF documents using Gemini API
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
 * 
 * DEPLOYMENT INSTRUCTIONS:
 * 1. Go to https://script.google.com and create a new project
 * 2. Copy this entire script into the Code.gs file
 * 3. Click Deploy > New deployment
 * 4. Select type: Web app
 * 5. Set "Execute as": Me (your account)
 * 6. Set "Who has access": Anyone
 * 7. Click Deploy and authorize when prompted
 * 8. Copy the Web app URL to use in the Blazor application
 * 
 * REQUIRED SCOPES (will be requested during authorization):
 * - https://www.googleapis.com/auth/drive.readonly
 * - https://www.googleapis.com/auth/script.external_request
 */

// Gemini API endpoint defaults to gemini-3-flash-preview but can be overridden via the geminiModel request parameter
const DEFAULT_GEMINI_MODEL = 'gemini-3-flash-preview';
const GEMINI_API_BASE = 'https://generativelanguage.googleapis.com/v1beta/models';

/**
 * Handles POST requests from the Blazor application
 * @param {Object} e - The event object containing POST data
 * @returns {TextOutput} JSON response
 */
function doPost(e) {
  try {
    // Parse the incoming request
    const requestData = JSON.parse(e.postData.contents);
    const { fileId, accessToken, geminiApiKey, prompt, geminiModel } = requestData;
    const modelName = geminiModel || DEFAULT_GEMINI_MODEL;
    
    // Validate required parameters
    if (!fileId || !geminiApiKey || !prompt) {
      return createJsonResponse({
        success: false,
        error: 'Missing required parameters: fileId, geminiApiKey, and prompt are required'
      });
    }
    
    // Get the file from Google Drive (with fallback for expired tokens)
    let fileBlob;
    try {
      if (accessToken) {
        // Use the provided access token to fetch the file
        fileBlob = getFileWithToken(fileId, accessToken);
      } else {
        // No token provided, use script's own authorization
        const file = DriveApp.getFileById(fileId);
        fileBlob = file.getBlob();
      }
    } catch (driveError) {
      // If token failed (e.g., expired), try falling back to script's authorization
      if (accessToken) {
        try {
          console.log(`Access token failed (${driveError.message}), falling back to script authorization`);
          const file = DriveApp.getFileById(fileId);
          fileBlob = file.getBlob();
        } catch (fallbackError) {
          return createJsonResponse({
            success: false,
            error: `Failed to access file: Token error: ${driveError.message}. Fallback error: ${fallbackError.message}`
          });
        }
      } else {
        return createJsonResponse({
          success: false,
          error: `Failed to access file from Drive: ${driveError.message}`
        });
      }
    }
    
    // Convert to base64
    const base64Content = Utilities.base64Encode(fileBlob.getBytes());
    const mimeType = fileBlob.getContentType() || 'application/pdf';
    
    // Call Gemini API and get raw text response
    const rawText = callGeminiApi(base64Content, mimeType, geminiApiKey, prompt, modelName);
    
    // Return raw text - client will parse it (better error handling)
    return createJsonResponse({
      success: true,
      rawText: rawText
    });
    
  } catch (error) {
    return createJsonResponse({
      success: false,
      error: `Analysis failed: ${error.message}`
    });
  }
}

/**
 * Handles GET requests (for testing)
 * @param {Object} e - The event object
 * @returns {TextOutput} JSON response
 */
function doGet(e) {
  return createJsonResponse({
    success: true,
    message: 'Document Analyzer API is running. Use POST to analyze documents.',
    version: '1.3.0'
  });
}

/**
 * Fetches a file from Google Drive using an access token
 * @param {string} fileId - The Drive file ID
 * @param {string} accessToken - OAuth access token
 * @returns {Blob} The file blob
 */
function getFileWithToken(fileId, accessToken) {
  const url = `https://www.googleapis.com/drive/v3/files/${fileId}?alt=media`;
  
  const response = UrlFetchApp.fetch(url, {
    headers: {
      'Authorization': `Bearer ${accessToken}`
    },
    muteHttpExceptions: true
  });
  
  if (response.getResponseCode() !== 200) {
    throw new Error(`Drive API error: ${response.getContentText()}`);
  }
  
  return response.getBlob();
}

// Retry configuration
const MAX_RETRIES = 3;
const RETRY_DELAY_MS = 1000; // Initial delay, will be multiplied for exponential backoff

/**
 * Calls the Gemini API with the document and returns raw text response.
 * Includes automatic retry logic for transient failures.
 * @param {string} base64Content - Base64 encoded file content
 * @param {string} mimeType - The file's MIME type
 * @param {string} apiKey - Gemini API key
 * @param {string} prompt - The analysis prompt to send to Gemini
 * @param {string} modelName - The Gemini model to use (e.g., gemini-3-flash-preview)
 * @returns {string} Raw text response from Gemini (JSON parsing done on client)
 */
function callGeminiApi(base64Content, mimeType, apiKey, prompt, modelName) {
  const url = `${GEMINI_API_BASE}/${modelName}:generateContent?key=${apiKey}`;
  
  const requestBody = {
    contents: [
      {
        parts: [
          {
            text: prompt
          },
          {
            inline_data: {
              mime_type: mimeType,
              data: base64Content
            }
          }
        ]
      }
    ],
    generationConfig: {
      temperature: 0.1,
      topK: 32,
      topP: 1,
      maxOutputTokens: 49152,
      responseMimeType: "application/json"
    }
  };
  
  let lastError = null;
  let errorRetryCounts = {}; // Track retries per error type
  
  for (let attempt = 1; attempt <= MAX_RETRIES; attempt++) {
    try {
      const result = executeGeminiRequest(url, requestBody, attempt);
      return result;
    } catch (error) {
      lastError = error;
      
      // Check if this is a retryable error
      if (isRetryableError(error) && attempt < MAX_RETRIES) {
        // Check per-error retry limit (e.g., MAX_TOKENS only gets 1 retry)
        const errorKey = error.message.substring(0, 50); // Use message prefix as key
        errorRetryCounts[errorKey] = (errorRetryCounts[errorKey] || 0) + 1;
        
        const maxRetriesForError = error.maxRetries || MAX_RETRIES;
        if (errorRetryCounts[errorKey] >= maxRetriesForError) {
          console.log(`Max retries (${maxRetriesForError}) reached for error type: ${errorKey}`);
          throw error;
        }
        
        const delayMs = RETRY_DELAY_MS * Math.pow(2, attempt - 1); // Exponential backoff
        console.log(`Attempt ${attempt} failed: ${error.message}. Retrying in ${delayMs}ms...`);
        Utilities.sleep(delayMs);
        continue;
      }
      
      // Non-retryable error or max retries reached
      throw error;
    }
  }
  
  throw lastError;
}

/**
 * Executes a single Gemini API request and processes the response
 * @param {string} url - The API URL
 * @param {Object} requestBody - The request payload
 * @param {number} attempt - Current attempt number (for logging)
 * @returns {string} Raw text response from Gemini
 */
function executeGeminiRequest(url, requestBody, attempt) {
  const response = UrlFetchApp.fetch(url, {
    method: 'POST',
    contentType: 'application/json',
    payload: JSON.stringify(requestBody),
    muteHttpExceptions: true
  });
  
  const responseCode = response.getResponseCode();
  const responseText = response.getContentText();
  
  // Handle HTTP errors
  if (responseCode !== 200) {
    const error = new Error(`Gemini API error (${responseCode}): ${responseText}`);
    error.httpCode = responseCode;
    throw error;
  }
  
  const geminiResponse = JSON.parse(responseText);
  
  // Check for response candidates
  if (!geminiResponse.candidates || !geminiResponse.candidates[0]) {
    const error = new Error('No response candidates from Gemini');
    error.isRetryable = true;
    throw error;
  }
  
  const candidate = geminiResponse.candidates[0];
  
  // Check finishReason for diagnosis
  const finishReason = candidate.finishReason;
  
  if (finishReason === 'MAX_TOKENS') {
    const error = new Error('Response truncated: output exceeded maxOutputTokens (49152 - 48k). Consider simplifying the schema or reducing maxItems limits.');
    error.isRetryable = true;
    error.maxRetries = 1; // Only retry once for token limit errors
    throw error;
  }
  
  if (finishReason === 'SAFETY') {
    const safetyRatings = candidate.safetyRatings 
      ? JSON.stringify(candidate.safetyRatings) 
      : 'unknown';
    throw new Error(`Response blocked by safety filters. Safety ratings: ${safetyRatings}`);
  }
  
  if (finishReason === 'RECITATION') {
    throw new Error('Response blocked due to recitation/copyright concerns.');
  }
  
  if (finishReason && finishReason !== 'STOP') {
    // Log unexpected finish reasons but don't fail if we have content
    console.log(`Unexpected finishReason: ${finishReason}`);
  }
  
  // Extract the text content
  const textContent = candidate.content?.parts?.[0]?.text;
  
  if (!textContent) {
    const error = new Error(`No text content in Gemini response (finishReason: ${finishReason || 'unknown'})`);
    error.isRetryable = true;
    throw error;
  }
  
  // Return raw text - let the client handle JSON parsing with error recovery
  return textContent;
}

/**
 * Determines if an error is retryable
 * @param {Error} error - The error to check
 * @returns {boolean} True if the error is retryable
 */
function isRetryableError(error) {
  // Explicitly marked as retryable
  if (error.isRetryable) {
    return true;
  }
  
  // HTTP 5xx errors are retryable (server errors)
  if (error.httpCode && error.httpCode >= 500 && error.httpCode < 600) {
    return true;
  }
  
  // HTTP 429 (rate limiting) is retryable
  if (error.httpCode === 429) {
    return true;
  }
  
  // Certain error messages indicate transient issues
  const retryableMessages = [
    'no response candidates',
    'no text content',
    'timeout',
    'temporarily unavailable',
    'internal error'
  ];
  
  const errorMessage = error.message.toLowerCase();
  return retryableMessages.some(msg => errorMessage.includes(msg));
}

/**
 * Creates a JSON response
 * @param {Object} data - The data to return
 * @returns {TextOutput} JSON response
 */
function createJsonResponse(data) {
  return ContentService
    .createTextOutput(JSON.stringify(data))
    .setMimeType(ContentService.MimeType.JSON);
}

/**
 * Test function - run this in the Apps Script editor to test locally
 */
function testAnalysis() {
  // Replace with your actual values for testing
  const testFileId = 'YOUR_TEST_FILE_ID';
  const testApiKey = 'YOUR_GEMINI_API_KEY';
  const testPrompt = 'Your test prompt here';
  
  const mockEvent = {
    postData: {
      contents: JSON.stringify({
        fileId: testFileId,
        geminiApiKey: testApiKey,
        prompt: testPrompt
      })
    }
  };
  
  const result = doPost(mockEvent);
  console.log(result.getContent());
}

