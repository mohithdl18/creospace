using System.Text.Json;
using CreoSpace.UI.Services;

namespace CreoSpace.App.Services;

/// <summary>Tokens are kept in the OS secure store: Keychain (iOS/macOS), Keystore-backed prefs (Android), DPAPI (Windows).</summary>
public sealed class SecureStorageTokenStore : ITokenStore
{
    private const string Key = "creospace.session";

    public async Task<StoredTokens?> LoadAsync()
    {
        try
        {
            var json = await SecureStorage.Default.GetAsync(Key);
            return json is null ? null : JsonSerializer.Deserialize<StoredTokens>(json);
        }
        catch (Exception)
        {
            // Corrupt or inaccessible store (e.g. restored backup on another device): start signed out.
            SecureStorage.Default.Remove(Key);
            return null;
        }
    }

    public Task SaveAsync(StoredTokens tokens) => SecureStorage.Default.SetAsync(Key, JsonSerializer.Serialize(tokens));

    public Task ClearAsync()
    {
        SecureStorage.Default.Remove(Key);
        return Task.CompletedTask;
    }
}
