/**
 * Classifications.Net Document Analyzer
 * Google Apps Script for analyzing PDF documents using Gemini API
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

// Gemini API endpoint - using gemini-2.5-flash (latest, fast and capable)
const GEMINI_API_URL = 'https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent';

/**
 * The analysis prompt sent to Gemini
 */
const ANALYSIS_PROMPT = `You are a document analysis assistant. Analyze the provided PDF document and extract the following information. IMPORTANT: Ignore the first page of the document completely when performing your analysis.

Please provide your response in the following JSON format exactly:

{
  "subjectHeadings": ["string array of up to 3 Library of Congress Subject Headings, ordered by prominence (most prominent first)"],
  "languages": ["string array of languages from: English, French, Hebrew, Yiddish, German, Other, Unspecified - ordered by prominence"],
  "titleHebrew": "A concise title in Hebrew containing only essential information",
  "summaryHebrew": "A summary in Hebrew, 300 words or less",
  "titleEnglish": "A concise title in English containing only essential information",
  "summaryEnglish": "A summary in English, 300 words or less",
  "creationDates": ["Array of dates in YYYY-MM-DD, YYYY-MM, or YYYY format only. Do not fill in missing parts with default values. Order ascending. Empty array if unknown."],
  "creationPlace": {
    "hebrew": {
      "streetAddress": "Street address in Hebrew if known, or null",
      "city": "City in Hebrew if known, or null",
      "stateOrRegion": "State/Region in Hebrew if known, or null",
      "country": "Country in Hebrew if known, or null"
    },
    "english": {
      "streetAddress": "Street address in English if known, or null",
      "city": "City in English if known, or null",
      "stateOrRegion": "State/Region in English if known, or null",
      "country": "Country in English if known, or null"
    }
  },
  "authors": [
    {
      "hebrew": {
        "surname": "Author surname in Hebrew",
        "givenNames": "Author given names in Hebrew"
      },
      "english": {
        "surname": "Author surname in English",
        "givenNames": "Author given names in English"
      }
    }
  ]
}

IMPORTANT RULES:
1. Skip the first page entirely when analyzing the document.
2. For subject headings, use official Library of Congress Subject Headings terminology.
3. For languages, only use values from this list: English, French, Hebrew, Yiddish, German, Other, Unspecified.
4. For dates, use ONLY these formats: YYYY-MM-DD, YYYY-MM, or YYYY. Do not guess or fill in unknown parts.
5. If creation place cannot be determined, set creationPlace to null.
6. If authors cannot be identified, set authors to an empty array.
7. Order multiple items by prominence (most prominent/important first) unless otherwise specified.
8. Ensure the JSON is valid and properly escaped.

Analyze the document now:`;

/**
 * Handles POST requests from the Blazor application
 * @param {Object} e - The event object containing POST data
 * @returns {TextOutput} JSON response
 */
function doPost(e) {
  try {
    // Parse the incoming request
    const requestData = JSON.parse(e.postData.contents);
    const { fileId, accessToken, geminiApiKey } = requestData;
    
    // Validate required parameters
    if (!fileId || !geminiApiKey) {
      return createJsonResponse({
        success: false,
        error: 'Missing required parameters: fileId and geminiApiKey are required'
      });
    }
    
    // Get the file from Google Drive
    let fileBlob;
    try {
      if (accessToken) {
        // Use the provided access token to fetch the file
        fileBlob = getFileWithToken(fileId, accessToken);
      } else {
        // Try using the script's own authorization
        const file = DriveApp.getFileById(fileId);
        fileBlob = file.getBlob();
      }
    } catch (driveError) {
      return createJsonResponse({
        success: false,
        error: `Failed to access file from Drive: ${driveError.message}`
      });
    }
    
    // Convert to base64
    const base64Content = Utilities.base64Encode(fileBlob.getBytes());
    const mimeType = fileBlob.getContentType() || 'application/pdf';
    
    // Call Gemini API and get raw text response
    const rawText = callGeminiApi(base64Content, mimeType, geminiApiKey);
    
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
    version: '1.0.0'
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

/**
 * Calls the Gemini API with the document and returns raw text response
 * @param {string} base64Content - Base64 encoded file content
 * @param {string} mimeType - The file's MIME type
 * @param {string} apiKey - Gemini API key
 * @returns {string} Raw text response from Gemini (JSON parsing done on client)
 */
function callGeminiApi(base64Content, mimeType, apiKey) {
  const url = `${GEMINI_API_URL}?key=${apiKey}`;
  
  const requestBody = {
    contents: [
      {
        parts: [
          {
            text: ANALYSIS_PROMPT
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
      maxOutputTokens: 8192,
      responseMimeType: "application/json"
    }
  };
  
  const response = UrlFetchApp.fetch(url, {
    method: 'POST',
    contentType: 'application/json',
    payload: JSON.stringify(requestBody),
    muteHttpExceptions: true
  });
  
  const responseCode = response.getResponseCode();
  const responseText = response.getContentText();
  
  if (responseCode !== 200) {
    throw new Error(`Gemini API error (${responseCode}): ${responseText}`);
  }
  
  const geminiResponse = JSON.parse(responseText);
  
  // Extract the text content from Gemini's response
  if (!geminiResponse.candidates || !geminiResponse.candidates[0]) {
    throw new Error('No response candidates from Gemini');
  }
  
  const textContent = geminiResponse.candidates[0].content?.parts?.[0]?.text;
  
  if (!textContent) {
    throw new Error('No text content in Gemini response');
  }
  
  // Return raw text - let the client handle JSON parsing with error recovery
  return textContent;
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
  
  const mockEvent = {
    postData: {
      contents: JSON.stringify({
        fileId: testFileId,
        geminiApiKey: testApiKey
      })
    }
  };
  
  const result = doPost(mockEvent);
  console.log(result.getContent());
}

