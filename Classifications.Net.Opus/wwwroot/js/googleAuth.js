/**
 * Google Identity Services (GIS) interop for Blazor
 * Handles OAuth 2.0 token-based authentication for Google Drive access
 */

window.googleAuth = {
    tokenClient: null,
    dotNetRef: null,
    clientId: null,
    accessToken: null,

    /**
     * Initialize Google Identity Services
     * @param {string} clientId - Google OAuth Client ID
     * @param {object} dotNetRef - Reference to Blazor component for callbacks
     */
    initialize: function (clientId, dotNetRef) {
        this.clientId = clientId;
        this.dotNetRef = dotNetRef;

        // Wait for GIS library to load
        if (typeof google === 'undefined' || !google.accounts) {
            console.log('Waiting for Google Identity Services to load...');
            setTimeout(() => this.initialize(clientId, dotNetRef), 100);
            return;
        }

        // Initialize the token client for OAuth 2.0
        this.tokenClient = google.accounts.oauth2.initTokenClient({
            client_id: clientId,
            scope: 'https://www.googleapis.com/auth/drive.readonly https://www.googleapis.com/auth/userinfo.email',
            callback: (response) => this.handleTokenResponse(response),
            error_callback: (error) => this.handleError(error),
            ux_mode: 'popup'  // Use popup mode for better compatibility with custom domains
        });

        console.log('Google Auth initialized successfully');
    },

    /**
     * Trigger sign-in flow
     * @returns {Promise<object>} Token response
     */
    signIn: function () {
        return new Promise((resolve, reject) => {
            if (!this.tokenClient) {
                reject({ error: 'Token client not initialized' });
                return;
            }

            // Store resolve/reject for callback
            this.pendingResolve = resolve;
            this.pendingReject = reject;

            // Request access token - this will show Google's consent popup
            // Remove prompt parameter or use 'consent' to force account selection
            this.tokenClient.requestAccessToken({ prompt: 'consent' });
        });
    },

    /**
     * Handle token response from Google
     * @param {object} response - Token response from GIS
     */
    handleTokenResponse: async function (response) {
        if (response.error) {
            console.error('Token error:', response.error);
            if (this.pendingReject) {
                this.pendingReject(response);
                this.pendingResolve = null;
                this.pendingReject = null;
            }
            return;
        }

        this.accessToken = response.access_token;

        // Fetch user email
        let email = null;
        try {
            const userInfoResponse = await fetch('https://www.googleapis.com/oauth2/v3/userinfo', {
                headers: {
                    'Authorization': `Bearer ${response.access_token}`
                }
            });
            if (userInfoResponse.ok) {
                const userInfo = await userInfoResponse.json();
                email = userInfo.email;
            }
        } catch (e) {
            console.warn('Could not fetch user email:', e);
        }

        const tokenData = {
            accessToken: response.access_token,
            expiresIn: response.expires_in || 3600,
            email: email
        };

        // Notify Blazor component
        if (this.dotNetRef) {
            this.dotNetRef.invokeMethodAsync('OnTokenReceived', tokenData);
        }

        // Resolve promise if waiting
        if (this.pendingResolve) {
            this.pendingResolve(tokenData);
            this.pendingResolve = null;
            this.pendingReject = null;
        }
    },

    /**
     * Handle authentication errors
     * @param {object} error - Error from GIS
     */
    handleError: function (error) {
        console.error('Auth error:', error);
        if (this.pendingReject) {
            this.pendingReject({ error: error.type || 'unknown_error' });
            this.pendingResolve = null;
            this.pendingReject = null;
        }
    },

    /**
     * Sign out - revoke token
     */
    signOut: function () {
        if (this.accessToken) {
            google.accounts.oauth2.revoke(this.accessToken, () => {
                console.log('Token revoked');
            });
        }
        this.accessToken = null;
    },

    /**
     * Check if user is signed in
     * @returns {boolean} True if signed in
     */
    isSignedIn: function () {
        return this.accessToken !== null;
    }
};

/**
 * Download a file with given content
 * @param {string} fileName - Name of the file
 * @param {string} content - File content
 * @param {string} contentType - MIME type
 */
window.downloadFile = function (fileName, content, contentType) {
    const blob = new Blob([content], { type: contentType });
    const url = URL.createObjectURL(blob);
    const link = document.createElement('a');
    link.href = url;
    link.download = fileName;
    document.body.appendChild(link);
    link.click();
    document.body.removeChild(link);
    URL.revokeObjectURL(url);
};

/**
 * Call Google Apps Script endpoint with automatic retry
 * Google Apps Script requires special handling due to redirects
 * @param {string} scriptUrl - The deployed Apps Script URL
 * @param {object} payload - The request payload
 * @param {number} maxRetries - Maximum number of retry attempts (default: 3)
 * @returns {Promise<object>} The response data
 */
window.callAppsScript = async function (scriptUrl, payload, maxRetries = 3) {
    let lastError = null;
    
    for (let attempt = 1; attempt <= maxRetries; attempt++) {
        try {
            const response = await fetch(scriptUrl, {
                method: 'POST',
                headers: {
                    'Content-Type': 'text/plain;charset=utf-8',
                },
                body: JSON.stringify(payload),
                redirect: 'follow'
            });

            if (!response.ok) {
                const errorText = await response.text();
                // HTTP errors are not retried (server responded, just with an error)
                return {
                    success: false,
                    error: `HTTP ${response.status}: ${errorText}`
                };
            }

            const text = await response.text();
            try {
                return JSON.parse(text);
            } catch {
                return {
                    success: false,
                    error: `Invalid JSON response: ${text.substring(0, 200)}`
                };
            }
        } catch (error) {
            lastError = error;
            
            // Retry on network/fetch errors with exponential backoff
            if (attempt < maxRetries) {
                const delayMs = 1000 * Math.pow(2, attempt - 1);
                console.log(`Fetch attempt ${attempt} failed: ${error.message}. Retrying in ${delayMs}ms...`);
                await new Promise(resolve => setTimeout(resolve, delayMs));
                continue;
            }
        }
    }
    
    return {
        success: false,
        error: `Fetch error: ${lastError?.message || 'Unknown error'} (after ${maxRetries} attempts)`
    };
};

/**
 * Fetch API version from Google Apps Script endpoint (GET request)
 * @param {string} scriptUrl - The deployed Apps Script URL
 * @returns {Promise<object>} The response data with version info
 */
window.fetchApiVersion = async function (scriptUrl) {
    try {
        const response = await fetch(scriptUrl, {
            method: 'GET',
            redirect: 'follow'
        });

        if (!response.ok) {
            return {
                success: false,
                error: `HTTP ${response.status}`
            };
        }

        const text = await response.text();
        try {
            return JSON.parse(text);
        } catch {
            return {
                success: false,
                error: 'Invalid JSON response'
            };
        }
    } catch (error) {
        return {
            success: false,
            error: `Fetch error: ${error.message}`
        };
    }
};

/**
 * Call Google Apps Script batch endpoint with automatic retry
 * Handles batch operations: createCache, submitBatch, checkStatus, getResults
 * @param {string} scriptUrl - The deployed Apps Script URL
 * @param {object} payload - The request payload with 'action' field
 * @param {number} maxRetries - Maximum number of retry attempts (default: 3)
 * @returns {Promise<object>} The response data
 */
window.callBatchAppsScript = async function (scriptUrl, payload, maxRetries = 3) {
    let lastError = null;
    
    // Timeout based on action type:
    // - processChunk: 600s (10 min) - processes up to 10 files with Gemini, can be slow for large PDFs
    // - uploadFilesToGemini: 900s (15 min) - uploads up to 50 files to Gemini File API, each file needs to be fetched from Drive, uploaded, and polled for ACTIVE state
    // - createContextCache: 120s - creates Gemini cache, usually fast but can vary
    // - submitBatch: 120s - submits batch job
    // - default (checkStatus, getResults, etc.): 60s
    let timeoutMs;
    switch (payload.action) {
        case 'processChunk':
            timeoutMs = 600000; // 10 minutes for chunk processing (10 files)
            break;
        case 'uploadFilesToGemini':
            timeoutMs = 900000; // 15 minutes for uploading up to 50 files (each file: fetch from Drive + upload to Gemini + poll for ACTIVE state)
            break;
        case 'createContextCache':
        case 'submitBatch':
            timeoutMs = 120000; // 2 minutes
            break;
        default:
            timeoutMs = 60000; // 1 minute
    }
    
    for (let attempt = 1; attempt <= maxRetries; attempt++) {
        const controller = new AbortController();
        const timeoutId = setTimeout(() => controller.abort(), timeoutMs);
        
        try {
            const response = await fetch(scriptUrl, {
                method: 'POST',
                headers: {
                    'Content-Type': 'text/plain;charset=utf-8',
                },
                body: JSON.stringify(payload),
                redirect: 'follow',
                signal: controller.signal
            });
            
            clearTimeout(timeoutId);

            if (!response.ok) {
                const errorText = await response.text();
                return {
                    success: false,
                    error: `HTTP ${response.status}: ${errorText}`
                };
            }

            const text = await response.text();
            try {
                return JSON.parse(text);
            } catch {
                return {
                    success: false,
                    error: `Invalid JSON response: ${text.substring(0, 200)}`
                };
            }
        } catch (error) {
            clearTimeout(timeoutId);
            lastError = error;
            
            // Check if it was an abort/timeout
            if (error.name === 'AbortError') {
                lastError = new Error(`Request timed out after ${timeoutMs / 1000}s`);
            }
            // Check for definitive CORS configuration errors (not transient failures)
            // Note: "Failed to fetch" can be transient (GAS timeout, rate limit, etc.)
            // not just CORS config issues, so we should retry those.
            else if (error.message && (
                error.message.includes('blocked by CORS policy') ||
                error.message.includes('Access-Control-Allow-Origin')
            )) {
                // True CORS config error - don't retry, these won't resolve
                return {
                    success: false,
                    error: `CORS Error: The Google Apps Script web app is not configured correctly. Please redeploy the web app with "Who has access: Anyone" (not "Anyone with Google account"). The web app URL must end with /exec. Original error: ${error.message}`
                };
            }
            
            // Retry on network/fetch errors (including "Failed to fetch") with exponential backoff
            // These can be transient GAS failures that resolve on retry
            if (attempt < maxRetries) {
                const delayMs = 2000 * Math.pow(2, attempt - 1);
                console.log(`Batch fetch attempt ${attempt} failed: ${lastError.message}. Retrying in ${delayMs}ms...`);
                await new Promise(resolve => setTimeout(resolve, delayMs));
                continue;
            }
        }
    }
    
    // Build error message based on error type
    let errorMessage;
    
    if (lastError?.message && (
        lastError.message.includes('blocked by CORS policy') ||
        lastError.message.includes('Access-Control-Allow-Origin')
    )) {
        // Definitive CORS configuration error
        errorMessage = `CORS Error: The Google Apps Script web app is not configured correctly. Please redeploy the web app with "Who has access: Anyone" (not "Anyone with Google account"). The web app URL must end with /exec. Original error: ${lastError.message}`;
    } else if (lastError?.message && (
        lastError.message.includes('Failed to fetch') ||
        lastError.message.includes('network error')
    )) {
        // Transient network/GAS failure after all retries exhausted
        errorMessage = `Network error after ${maxRetries} attempts: ${lastError.message}. This may be due to Google Apps Script rate limits or temporary service issues. Please wait a moment and try again.`;
    } else {
        errorMessage = `Fetch error: ${lastError?.message || 'Unknown error'} (after ${maxRetries} attempts)`;
    }
    
    return {
        success: false,
        error: errorMessage
    };
};

/**
 * Start a polling timer for batch status
 * @param {string} batchId - The batch ID to poll
 * @param {string} scriptUrl - The Apps Script URL
 * @param {number} intervalMs - Polling interval in milliseconds
 * @param {object} dotNetRef - Reference to Blazor component for callbacks
 * @returns {number} Timer ID for cancellation
 */
window.startBatchPolling = function (batchId, scriptUrl, intervalMs, dotNetRef) {
    console.log(`Starting batch polling for ${batchId} every ${intervalMs}ms`);
    
    const timerId = setInterval(async () => {
        try {
            const payload = {
                action: 'checkStatus',
                batchId: batchId
            };
            
            const response = await window.callBatchAppsScript(scriptUrl, payload, 1);
            
            // Notify Blazor of status update
            if (dotNetRef) {
                await dotNetRef.invokeMethodAsync('OnBatchStatusUpdate', response);
            }
            
            // Auto-stop polling if batch is complete or failed
            if (response.state === 'Completed' || 
                response.state === 'PartiallyCompleted' || 
                response.state === 'Failed' || 
                response.state === 'Cancelled') {
                console.log(`Batch ${batchId} reached terminal state: ${response.state}. Stopping polling.`);
                clearInterval(timerId);
                window.activeBatchPollers?.delete(batchId);
            }
        } catch (error) {
            console.error('Polling error:', error);
        }
    }, intervalMs);
    
    // Track active pollers for cleanup
    if (!window.activeBatchPollers) {
        window.activeBatchPollers = new Map();
    }
    window.activeBatchPollers.set(batchId, timerId);
    
    return timerId;
};

/**
 * Stop batch polling
 * @param {string} batchId - The batch ID to stop polling for
 */
window.stopBatchPolling = function (batchId) {
    if (window.activeBatchPollers?.has(batchId)) {
        const timerId = window.activeBatchPollers.get(batchId);
        clearInterval(timerId);
        window.activeBatchPollers.delete(batchId);
        console.log(`Stopped polling for batch ${batchId}`);
    }
};

/**
 * Stop all active batch polling
 */
window.stopAllBatchPolling = function () {
    if (window.activeBatchPollers) {
        for (const [batchId, timerId] of window.activeBatchPollers) {
            clearInterval(timerId);
            console.log(`Stopped polling for batch ${batchId}`);
        }
        window.activeBatchPollers.clear();
    }
};

