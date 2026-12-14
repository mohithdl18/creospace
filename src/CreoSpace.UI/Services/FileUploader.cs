using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Components.Forms;

namespace CreoSpace.UI.Services;

public sealed record UploadResult(Guid Id, string FileName, long SizeBytes, int VersionNumber);

/// <summary>Streams picked files (desktop picker, phone camera or gallery) to POST /api/files with the signed-in token.</summary>
public sealed class FileUploader(IHttpClientFactory factory, ApiOptions api)
{
    public const string ClientName = "creo-api";
    public const long MaxBytes = 200L * 1024 * 1024;

    public async Task<(UploadResult? Result, string? Error)> UploadAsync(IBrowserFile file, Guid? taskId = null, Guid? projectId = null,
        Guid? clientId = null, string? category = null, Guid? previousVersionId = null, CancellationToken ct = default)
    {
        if (file.Size > MaxBytes) return (null, $"{file.Name} is larger than 200 MB. Add it as a link (Drive, Frame.io…) instead.");
        using var form = new MultipartFormDataContent();
        var content = new StreamContent(file.OpenReadStream(MaxBytes, ct));
        content.Headers.ContentType = new MediaTypeHeaderValue(string.IsNullOrWhiteSpace(file.ContentType) ? "application/octet-stream" : file.ContentType);
        form.Add(content, "file", file.Name);
        if (taskId is { } t) form.Add(new StringContent(t.ToString()), "taskId");
        if (projectId is { } p) form.Add(new StringContent(p.ToString()), "projectId");
        if (clientId is { } c) form.Add(new StringContent(c.ToString()), "clientId");
        if (!string.IsNullOrWhiteSpace(category)) form.Add(new StringContent(category), "category");
        if (previousVersionId is { } v) form.Add(new StringContent(v.ToString()), "previousVersionId");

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
