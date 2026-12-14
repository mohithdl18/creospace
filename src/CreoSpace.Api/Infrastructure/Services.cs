using Path = System.IO.Path;
using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using CreoSpace.Application.Common;
using CreoSpace.Data;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Operations;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CreoSpace.Api.Infrastructure;

public sealed class SignalRPublisher(IHubContext<RealtimeHub> hub) : IRealtimePublisher
{
    public Task ToOrganisationAsync(Guid organisationId, string eventName, object payload) => hub.Clients.Group(RealtimeHub.Org(organisationId)).SendAsync(eventName, payload);
    public Task ToProjectAsync(Guid projectId, string eventName, object payload) => hub.Clients.Group(RealtimeHub.Project(projectId)).SendAsync(eventName, payload);
    public Task ToMemberAsync(Guid memberId, string eventName, object payload) => hub.Clients.Group(RealtimeHub.Member(memberId)).SendAsync(eventName, payload);
}

/// <summary>
/// Single SignalR hub. Connections join their organisation and member groups on connect; project groups only after
/// the server confirms the caller can see that project (§18).
/// </summary>
[Microsoft.AspNetCore.Authorization.Authorize]
public sealed class RealtimeHub(ActorContext actor, AppDbContext db, AccessGuard guard, PresenceTracker presence) : Hub
{
    public static string Org(Guid id) => $"o:{id}";
    public static string Project(Guid id) => $"p:{id}";
    public static string Member(Guid id) => $"m:{id}";

    public override async Task OnConnectedAsync()
    {
        ActorFromClaims.Populate(actor, Context.User);
        if (!actor.IsAuthenticated) { Context.Abort(); return; }
        var active = await db.Members.AnyAsync(m => m.Id == actor.MemberId && m.IsActive);
        if (!active) { Context.Abort(); return; }
        await Groups.AddToGroupAsync(Context.ConnectionId, Org(actor.OrganisationId!.Value));
        await Groups.AddToGroupAsync(Context.ConnectionId, Member(actor.MemberId!.Value));
        Context.Items["org"] = actor.OrganisationId;
        Context.Items["member"] = actor.MemberId;
        if (presence.Connected(actor.MemberId.Value))
            await Clients.Group(Org(actor.OrganisationId.Value)).SendAsync("presence", new { MemberId = actor.MemberId, Online = true });
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (Context.Items.TryGetValue("member", out var m) && m is Guid memberId && Context.Items["org"] is Guid orgId && presence.Disconnected(memberId))
            await Clients.Group(Org(orgId)).SendAsync("presence", new { MemberId = memberId, Online = false });
        await base.OnDisconnectedAsync(exception);
    }

    public async Task<bool> JoinProject(Guid projectId)
    {
        ActorFromClaims.Populate(actor, Context.User);
        if (!await guard.Projects().AnyAsync(p => p.Id == projectId)) return false;
        await Groups.AddToGroupAsync(Context.ConnectionId, Project(projectId));
        return true;
    }

    public Task LeaveProject(Guid projectId) => Groups.RemoveFromGroupAsync(Context.ConnectionId, Project(projectId));
}

public sealed class SmtpOptions
{
    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    public string? User { get; set; }
    public string? Password { get; set; }
    public string From { get; set; } = "CREO SPACE <no-reply@example.com>";
    public bool EnableSsl { get; set; } = true;
}

/// <summary>Sends via SMTP when configured; otherwise logs the message (development).</summary>
public sealed class SmtpEmailSender(IOptions<SmtpOptions> options, ILogger<SmtpEmailSender> log) : IEmailSender
{
    public async Task SendAsync(string to, string subject, string htmlBody, CancellationToken ct)
    {
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.Host))
        {
            log.LogWarning("SMTP not configured. Email to {To}: {Subject}\n{Body}", to, subject, htmlBody);
            return;
        }
        using var client = new SmtpClient(o.Host, o.Port) { EnableSsl = o.EnableSsl };
        if (!string.IsNullOrEmpty(o.User)) client.Credentials = new NetworkCredential(o.User, o.Password);
        using var message = new MailMessage { From = new MailAddress(o.From), Subject = subject, Body = htmlBody, IsBodyHtml = true };
        message.To.Add(to);
        await client.SendMailAsync(message, ct);
    }
}

/// <summary>Placeholder until Firebase credentials are configured (see HANDOVER.md §Push notifications).</summary>
public sealed class LoggingPushSender(ILogger<LoggingPushSender> log) : IPushSender
{
    public Task SendAsync(IReadOnlyList<string> deviceTokens, string title, string? body, string? deepLink, CancellationToken ct)
    {
        log.LogInformation("Push (not configured) to {Count} device(s): {Title}", deviceTokens.Count, title);
        return Task.CompletedTask;
    }
}

public sealed class StorageOptions
{
    public string RootPath { get; set; } = "/data/files";
    public long MaxUploadBytes { get; set; } = 200 * 1024 * 1024;
    public string[] AllowedExtensions { get; set; } =
        [".jpg", ".jpeg", ".png", ".webp", ".gif", ".heic", ".heif", ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".csv", ".zip", ".mp4", ".mov", ".m4v", ".webm", ".mp3", ".m4a", ".wav", ".psd", ".ai", ".svg"];
}

/// <summary>Storage abstraction so S3/R2/Azure Blob can be added later without touching callers (§22).</summary>
public interface IFileStorage
{
    Task<(string Key, long Size, string Sha256)> SaveAsync(Guid organisationId, string extension, Stream content, long maxBytes, CancellationToken ct);
    Stream OpenRead(string key);
    /// <summary>Removes stored bytes. Missing files are not an error (the purge job may run twice).</summary>
    Task DeleteAsync(string key, CancellationToken ct);
}

public sealed class LocalFileStorage(IOptions<StorageOptions> options) : IFileStorage
{
    private readonly string _root = Path.GetFullPath(options.Value.RootPath);

    public async Task<(string Key, long Size, string Sha256)> SaveAsync(Guid organisationId, string extension, Stream content, long maxBytes, CancellationToken ct)
    {
        var key = Path.Combine(organisationId.ToString("N"), DateTime.UtcNow.ToString("yyyy-MM"), $"{Guid.CreateVersion7():N}{extension}");
        var path = Resolve(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        using var sha = SHA256.Create();
        long total = 0;
        var buffer = new byte[81920];
        await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length, useAsync: true))
        {
            int read;
            while ((read = await content.ReadAsync(buffer, ct)) > 0)
            {
                total += read;
                if (total > maxBytes)
                {
                    file.Close();
                    File.Delete(path);
                    throw new ValidationException($"File exceeds the {maxBytes / 1024 / 1024} MB upload limit. Use an external link for large footage.");
                }
                sha.TransformBlock(buffer, 0, read, null, 0);
                await file.WriteAsync(buffer.AsMemory(0, read), ct);
            }
        }
        sha.TransformFinalBlock([], 0, 0);
        return (key.Replace('\\', '/'), total, Convert.ToHexString(sha.Hash!));
    }

    public Stream OpenRead(string key) => new FileStream(Resolve(key), FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);

    public Task DeleteAsync(string key, CancellationToken ct)
    {
        var path = Resolve(key);
        if (File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }

    private string Resolve(string key)
    {
        var full = Path.GetFullPath(Path.Combine(_root, key));
        if (!full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new ForbiddenException("Invalid file path.");
        return full;
    }
}
