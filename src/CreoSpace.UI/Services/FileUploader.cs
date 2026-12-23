using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Components.Forms;

namespace CreoSpace.UI.Services;

public sealed record UploadResult(Guid Id, string FileName, long SizeBytes);

/// <summary>Streams a picked file (desktop picker, phone camera or gallery) to POST /api/files as a client asset.</summary>
public sealed class FileUploader(IHttpClientFactory factory, ApiOptions api)
{
    public const string ClientName = "creo-api";
    /// <summary>The server (and the tunnel in front of it) accepts about 95 MB per file.</summary>
    public const long MaxBytes = 95L * 1024 * 1024;

    public async Task<(UploadResult? Result, string? Error)> UploadAsync(IBrowserFile file, Guid clientId, string? category = null, CancellationToken ct = default)
    {
        if (file.Size > MaxBytes) return (null, $"{file.Name} is larger than 95 MB. Add it as a link (Google Drive, Dropbox…) instead.");
        using var form = new MultipartFormDataContent();
        var content = new StreamContent(file.OpenReadStream(MaxBytes, ct));
        content.Headers.ContentType = new MediaTypeHeaderValue(string.IsNullOrWhiteSpace(file.ContentType) ? "application/octet-stream" : file.ContentType);
        form.Add(content, "file", file.Name);
        form.Add(new StringContent(clientId.ToString()), "clientId");
        if (!string.IsNullOrWhiteSpace(category)) form.Add(new StringContent(category), "category");

        try
        {
            var res = await factory.CreateClient(ClientName).PostAsync("/api/files", form, ct);
            if (res.IsSuccessStatusCode)
                return (await res.Content.ReadFromJsonAsync<UploadResult>(new JsonSerializerOptions(JsonSerializerDefaults.Web), ct), null);
            var problem = await res.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            return (null, problem.TryGetProperty("title", out var title) ? title.GetString() : $"Upload failed ({(int)res.StatusCode}).");
        }
        catch (HttpRequestException)
        {
            return (null, "Upload failed: can't reach the server. Nothing was saved; try again when you're online.");
        }
    }

    /// <summary>Turns the API's relative signed link into an absolute URL the webview can open or stream.</summary>
    public string Absolute(string url) => url.StartsWith('/') ? api.BaseUrl + url : url;

    public static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024:0.#} MB",
        _ => $"{bytes / 1024.0 / 1024 / 1024:0.##} GB",
    };
}
