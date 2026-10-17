using Microsoft.JSInterop;
using Classifications.Net.Client.Models;

namespace Classifications.Net.Client.Services;

/// <summary>
/// Service for handling Google OAuth authentication via GIS
/// </summary>
public interface IGoogleAuthService
{
    event Action<GoogleAuthToken?>? OnAuthStateChanged;
    GoogleAuthToken? CurrentToken { get; }
    bool IsAuthenticated { get; }
    Task InitializeAsync(string clientId);
    Task<GoogleAuthToken?> SignInAsync();
    Task SignOutAsync();
    Task<GoogleAuthToken?> TryRestoreSessionAsync();

    /// <summary>
    /// Ensures the token is valid for at least <paramref name="minRemaining"/>; refreshes silently if not.
    /// Returns false if the token could not be refreshed.
    /// </summary>
    Task<bool> EnsureValidTokenAsync(TimeSpan minRemaining);
}

public class GoogleAuthService : IGoogleAuthService, IAsyncDisposable
{
    private readonly IJSRuntime _jsRuntime;
    private readonly ILocalStorageService _localStorage;
    private DotNetObjectReference<GoogleAuthService>? _dotNetRef;
    private const string TokenStorageKey = "google_auth_token";
    
    public event Action<GoogleAuthToken?>? OnAuthStateChanged;
    public GoogleAuthToken? CurrentToken { get; private set; }
    public bool IsAuthenticated => CurrentToken?.IsValid == true;

    public GoogleAuthService(IJSRuntime jsRuntime, ILocalStorageService localStorage)
    {
        _jsRuntime = jsRuntime;
        _localStorage = localStorage;
    }

    public async Task InitializeAsync(string clientId)
    {
        if (string.IsNullOrEmpty(clientId))
            return;

        _dotNetRef = DotNetObjectReference.Create(this);
        await _jsRuntime.InvokeVoidAsync("googleAuth.initialize", clientId, _dotNetRef);
    }

    public async Task<GoogleAuthToken?> TryRestoreSessionAsync()
    {
        try
        {
            var storedToken = await _localStorage.GetItemAsync<GoogleAuthToken>(TokenStorageKey);
            if (storedToken?.IsValid == true)
            {
                CurrentToken = storedToken;
                OnAuthStateChanged?.Invoke(CurrentToken);
                return CurrentToken;
            }
            
            // Token expired or missing, clear it
            if (storedToken != null)
            {
                await _localStorage.RemoveItemAsync(TokenStorageKey);
            }
        }
        catch
        {
            // Ignore errors, will require fresh login
        }
        
        return null;
    }

    public async Task<GoogleAuthToken?> SignInAsync()
    {
        try
        {
            var result = await _jsRuntime.InvokeAsync<GoogleTokenResponse>("googleAuth.signIn");
            
            if (result != null && !string.IsNullOrEmpty(result.AccessToken))
            {
                CurrentToken = new GoogleAuthToken
                {
                    AccessToken = result.AccessToken,
                    ExpiresAt = DateTime.UtcNow.AddSeconds(result.ExpiresIn),
                    Email = result.Email
                };
                
                // Persist to localStorage
                await _localStorage.SetItemAsync(TokenStorageKey, CurrentToken);
                OnAuthStateChanged?.Invoke(CurrentToken);
                return CurrentToken;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Sign in error: {ex.Message}");
        }
        
        return null;
    }

    /// <inheritdoc />
    public async Task<bool> EnsureValidTokenAsync(TimeSpan minRemaining)
    {
        if (CurrentToken != null && CurrentToken.ExpiresAt > DateTime.UtcNow.Add(minRemaining))
            return true;

        try
        {
            var result = await _jsRuntime.InvokeAsync<GoogleTokenResponse>("googleAuth.refreshSilently", CurrentToken?.Email);
            if (result != null && !string.IsNullOrEmpty(result.AccessToken))
            {
                CurrentToken = new GoogleAuthToken
                {
                    AccessToken = result.AccessToken,
                    ExpiresAt = DateTime.UtcNow.AddSeconds(result.ExpiresIn),
                    Email = result.Email ?? CurrentToken?.Email
                };
                await _localStorage.SetItemAsync(TokenStorageKey, CurrentToken);
                OnAuthStateChanged?.Invoke(CurrentToken);
                return true;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Silent token refresh failed: {ex.Message}");
        }

        return false;
    }

    public async Task SignOutAsync()
    {
        CurrentToken = null;
        await _localStorage.RemoveItemAsync(TokenStorageKey);
        await _jsRuntime.InvokeVoidAsync("googleAuth.signOut");
        OnAuthStateChanged?.Invoke(null);
    }

    [JSInvokable]
    public async Task OnTokenReceived(GoogleTokenResponse response)
    {
        if (!string.IsNullOrEmpty(response.AccessToken))
        {
            CurrentToken = new GoogleAuthToken
            {
                AccessToken = response.AccessToken,
                ExpiresAt = DateTime.UtcNow.AddSeconds(response.ExpiresIn),
                Email = response.Email
            };
            
            await _localStorage.SetItemAsync(TokenStorageKey, CurrentToken);
            OnAuthStateChanged?.Invoke(CurrentToken);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _dotNetRef?.Dispose();
        await Task.CompletedTask;
    }
}

/// <summary>
/// Response from Google Identity Services token callback
/// </summary>
public class GoogleTokenResponse
{
    public string AccessToken { get; set; } = string.Empty;
    public int ExpiresIn { get; set; }
    public string? Email { get; set; }
    public string? Error { get; set; }
}

