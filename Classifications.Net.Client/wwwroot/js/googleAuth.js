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
     * Request a new token without the consent screen (works after initial consent).
     * Opens a short-lived popup, so popups must be allowed for the site when called from a timer.
     * @param {string} email - login_hint so Google picks the same account
     * @returns {Promise<object>} Token response
     */
    refreshSilently: function (email) {
        return new Promise((resolve, reject) => {
            if (!this.tokenClient) {
                reject({ error: 'Token client not initialized' });
                return;
            }

            this.pendingResolve = resolve;
            this.pendingReject = reject;

            this.tokenClient.requestAccessToken({ prompt: '', login_hint: email || undefined });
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

// ==================== File System Access API (local save) ====================

/**
 * Stored directory handle for auto-saving results
 */
let _saveDirectoryHandle = null;

/**
 * Opens a directory picker and stores the handle for later use.
 * @returns {string|null} The directory name, or null if cancelled
 */
window.pickSaveDirectory = async function () {
    if (!window.showDirectoryPicker) {
        throw new Error('Your browser does not support the File System Access API. Please use Chrome or Edge.');
    }
    try {
        _saveDirectoryHandle = await window.showDirectoryPicker({ mode: 'readwrite' });
        return _saveDirectoryHandle.name;
    } catch (e) {
        if (e.name === 'AbortError') {
            return null; // user cancelled
        }
        throw e;
    }
};

/**
 * Checks whether a local save directory has been selected.
 * @returns {boolean}
 */
window.hasLocalSaveDirectory = function () {
    return _saveDirectoryHandle !== null;
};

/**
 * Checks whether we have a valid directory handle with write permission.
 * Uses queryPermission (no prompt) to verify the handle is still usable.
 * @returns {boolean} true if we have a handle with granted readwrite permission
 */
window.checkSaveDirectoryPermission = async function () {
    if (!_saveDirectoryHandle) {
        return false;
    }
    try {
        const perm = await _saveDirectoryHandle.queryPermission({ mode: 'readwrite' });
        return perm === 'granted';
    } catch {
        return false;
    }
};

/**
 * Saves a file to the previously selected directory.
 * @param {string} fileName
 * @param {string} content
 * @returns {boolean} true if saved successfully
 */
window.saveFileToLocalDirectory = async function (fileName, content) {
    if (!_saveDirectoryHandle) {
        return false;
    }
    try {
        // Re-verify permission (the handle may have been revoked)
        const perm = await _saveDirectoryHandle.requestPermission({ mode: 'readwrite' });
        if (perm !== 'granted') {
            return false;
        }
        const fileHandle = await _saveDirectoryHandle.getFileHandle(fileName, { create: true });
        const writable = await fileHandle.createWritable();
        await writable.write(content);
        await writable.close();
        return true;
    } catch (e) {
        console.error('Failed to save file to local directory:', e);
        return false;
    }
};
