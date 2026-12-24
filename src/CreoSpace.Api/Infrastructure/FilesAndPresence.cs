using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using CreoSpace.Application.Common;
using CreoSpace.Application.Files;
using CreoSpace.Application.Identity;
using CreoSpace.Data;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Operations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Path = System.IO.Path;

namespace CreoSpace.Api.Infrastructure;

/// <summary>
/// Short-lived signed download links. Browsers and video players can't send a bearer header on a plain
/// &lt;a&gt; or &lt;video src&gt;, so the API issues a 10-minute HMAC-signed URL after checking access.
/// </summary>
public sealed class FileLinkSigner(IOptions<JwtOptions> jwt, TimeProvider clock)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    private byte[] Key => SHA256.HashData(Encoding.UTF8.GetBytes("file-links:" + jwt.Value.SigningKey));

    public string Sign(Guid fileId, Guid organisationId)
    {
        var expires = clock.GetUtcNow().Add(Lifetime).ToUnixTimeSeconds();
        var payload = $"{fileId:N}.{organisationId:N}.{expires}";
        return $"{payload}.{Base64UrlEncoder.Encode(HMACSHA256.HashData(Key, Encoding.UTF8.GetBytes(payload)))}";
    }

    public bool TryValidate(Guid fileId, string? token, out Guid organisationId)
    {
        organisationId = Guid.Empty;
        var parts = token?.Split('.');
        if (parts is not { Length: 4 }) return false;
        var payload = $"{parts[0]}.{parts[1]}.{parts[2]}";
        var expected = HMACSHA256.HashData(Key, Encoding.UTF8.GetBytes(payload));
        byte[] given;
        try { given = Base64UrlEncoder.DecodeBytes(parts[3]); } catch (FormatException) { return false; }
        if (!CryptographicOperations.FixedTimeEquals(expected, given)) return false;
        if (!Guid.TryParseExact(parts[0], "N", out var fid) || fid != fileId) return false;
        if (!long.TryParse(parts[2], out var exp) || clock.GetUtcNow().ToUnixTimeSeconds() > exp) return false;
        return Guid.TryParseExact(parts[1], "N", out organisationId);
    }
}

public static class FileEndpoints
{
    public static void MapFileEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/files").RequireAuthorization();

        // Multipart upload of a client asset: file + clientId + optional category ("Logo", "Brand guidelines" …).
        group.MapPost("/", async (HttpRequest request, AppDbContext db, FileService files, AccessGuard guard, IFileStorage storage, IOptions<StorageOptions> opts, CancellationToken ct) =>
        {
            if (!request.HasFormContentType) throw new ValidationException("Expected multipart/form-data.");
            var form = await request.ReadFormAsync(ct);
            var upload = form.Files.FirstOrDefault() ?? throw new ValidationException("No file was uploaded.");
            var ext = Path.GetExtension(upload.FileName).ToLowerInvariant();
            if (!opts.Value.AllowedExtensions.Contains(ext)) throw new ValidationException($"Files of type '{ext}' are not allowed.");
            if (!Guid.TryParse(form["clientId"], out var clientId)) throw new ValidationException("Choose the client this file belongs to.");
            await files.EnsureCanAddAsync(clientId, ct);

            await using var stream = upload.OpenReadStream();
            var (key, size, hash) = await storage.SaveAsync(guard.OrganisationId, ext, stream, opts.Value.MaxUploadBytes, ct);
            var asset = new FileAsset
            {
                FileName = Path.GetFileName(upload.FileName),
                ContentType = string.IsNullOrWhiteSpace(upload.ContentType) ? "application/octet-stream" : upload.ContentType,
                SizeBytes = size,
                Storage = StorageKind.Local,
                Location = key,
                Category = form["category"].FirstOrDefault() is { Length: > 0 } cat ? cat.Trim() : null,
                ClientId = clientId,
                Sha256 = hash,
            };
            db.Files.Add(asset);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { asset.Id, asset.FileName, asset.SizeBytes });
        }).DisableAntiforgery();

        // Direct download for API clients that can send the bearer header.
        group.MapGet("/{id:guid}", async (Guid id, FileService files, IFileStorage storage, CancellationToken ct) =>
            Serve(await files.GetAsync(id, ct), storage));

        // Signed link for browsers / players (no header). Access was checked when the link was issued.
        app.MapGet("/api/files/{id:guid}/download", async (Guid id, string t, AppDbContext db, FileLinkSigner signer, IFileStorage storage, CancellationToken ct) =>
        {
            if (!signer.TryValidate(id, t, out var orgId)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var asset = await db.Files.IgnoreQueryFilters().FirstOrDefaultAsync(f => f.Id == id && f.OrganisationId == orgId && !f.IsDeleted, ct);
            return asset is null ? Results.NotFound() : Serve(asset, storage);
        }).AllowAnonymous().RequireRateLimiting(AuthEndpointsRateLimit.Downloads);
    }

    private static IResult Serve(FileAsset asset, IFileStorage storage) =>
        asset.Storage == StorageKind.ExternalLink
            ? Results.Redirect(asset.Location)
            : Results.File(storage.OpenRead(asset.Location), asset.ContentType ?? "application/octet-stream", asset.FileName, enableRangeProcessing: true);
}

public static class AuthEndpointsRateLimit
{
    public const string Downloads = "downloads";
}

/// <summary>Tracks which members have at least one live SignalR connection (single-server; see HANDOVER for scale-out).</summary>
public sealed class PresenceTracker
{
    private readonly ConcurrentDictionary<Guid, int> _connections = new();

    /// <summary>Returns true when the member just came online.</summary>
    public bool Connected(Guid memberId) => _connections.AddOrUpdate(memberId, 1, (_, n) => n + 1) == 1;

    /// <summary>Returns true when the member's last connection closed.</summary>
    public bool Disconnected(Guid memberId)
    {
        while (_connections.TryGetValue(memberId, out var n))
        {
            if (n <= 1) { if (_connections.TryRemove(new KeyValuePair<Guid, int>(memberId, n))) return true; }
            else if (_connections.TryUpdate(memberId, n - 1, n)) return false;
        }
        return false;
    }

    public IReadOnlyCollection<Guid> Online => _connections.Keys.ToList();
}

public sealed class FirebaseOptions
{
    /// <summary>Path to the Firebase service-account JSON (mounted secret). Push is disabled when empty.</summary>
    public string? CredentialsFile { get; set; }
}

/// <summary>Firebase Cloud Messaging sender. FCM also delivers to iOS when the APNs key is uploaded to Firebase.</summary>
public sealed class FcmPushSender(IServiceScopeFactory scopes, ILogger<FcmPushSender> log) : IPushSender
{
    public async Task SendAsync(IReadOnlyList<string> deviceTokens, string title, string? body, string? deepLink, CancellationToken ct)
    {
        if (deviceTokens.Count == 0) return;
        var message = new FirebaseAdmin.Messaging.MulticastMessage
        {
            Tokens = deviceTokens.ToList(),
            Notification = new FirebaseAdmin.Messaging.Notification { Title = title, Body = body },
            Data = deepLink is null ? null : new Dictionary<string, string> { ["deepLink"] = deepLink },
            Apns = new FirebaseAdmin.Messaging.ApnsConfig { Aps = new FirebaseAdmin.Messaging.Aps { Sound = "default" } },
            // Android: deliver straight away (even in Doze) on the app's high-priority channel, with the CREO icon.
            Android = new FirebaseAdmin.Messaging.AndroidConfig
            {
                Priority = FirebaseAdmin.Messaging.Priority.High,
                Notification = new FirebaseAdmin.Messaging.AndroidNotification
                {
                    ChannelId = "creo_alerts",
                    Icon = "ic_stat_creo",
                    Color = "#111111",
                    Sound = "default",
                },
            },
        };
        var result = await FirebaseAdmin.Messaging.FirebaseMessaging.DefaultInstance.SendEachForMulticastAsync(message, ct);
        if (result.FailureCount == 0) return;

        // Remove tokens Firebase says are dead, so we stop sending to uninstalled apps.
        var dead = result.Responses.Select((r, i) => (r, i))
            .Where(x => x.r.Exception?.MessagingErrorCode is FirebaseAdmin.Messaging.MessagingErrorCode.Unregistered or FirebaseAdmin.Messaging.MessagingErrorCode.InvalidArgument)
            .Select(x => deviceTokens[x.i]).ToList();
        log.LogInformation("FCM: {Failed} of {Total} deliveries failed; removing {Dead} dead token(s)", result.FailureCount, deviceTokens.Count, dead.Count);
        if (dead.Count == 0) return;
        using var scope = scopes.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Devices.IgnoreQueryFilters()
            .Where(d => dead.Contains(d.PushToken)).ExecuteDeleteAsync(ct);
    }
}
