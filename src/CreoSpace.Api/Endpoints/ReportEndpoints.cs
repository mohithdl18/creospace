using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CreoSpace.Application.Common;
using CreoSpace.Application.Identity;
using CreoSpace.Application.Reports;
using CreoSpace.Data;
using CreoSpace.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace CreoSpace.Api.Endpoints;

/// <summary>Signed, 10-minute CSV export links. The link carries who asked; the endpoint re-checks that person's current access.</summary>
public sealed class ReportLinkSigner(IOptions<JwtOptions> jwt, TimeProvider clock)
{
    private sealed record Payload(string N, Guid M, Guid O, DateOnly F, DateOnly T, Guid? C, Guid? P, Guid? Me, Guid? D, long X);
    private byte[] Key => SHA256.HashData(Encoding.UTF8.GetBytes("report-links:" + jwt.Value.SigningKey));

    public string Sign(string name, Guid memberId, Guid orgId, ReportFilter f)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(new Payload(name, memberId, orgId, f.From, f.To, f.ClientId, f.ProjectId, f.MemberId, f.DepartmentId,
            clock.GetUtcNow().AddMinutes(10).ToUnixTimeSeconds()));
        var body = Base64UrlEncoder.Encode(json);
        return body + "." + Base64UrlEncoder.Encode(HMACSHA256.HashData(Key, Encoding.ASCII.GetBytes(body)));
    }

    public bool TryValidate(string name, string? token, out Guid memberId, out Guid orgId, out ReportFilter filter)
    {
        memberId = orgId = Guid.Empty; filter = null!;
        var parts = token?.Split('.');
        if (parts is not { Length: 2 }) return false;
        byte[] sig;
        try { sig = Base64UrlEncoder.DecodeBytes(parts[1]); } catch (FormatException) { return false; }
        if (!CryptographicOperations.FixedTimeEquals(sig, HMACSHA256.HashData(Key, Encoding.ASCII.GetBytes(parts[0])))) return false;
        var p = JsonSerializer.Deserialize<Payload>(Base64UrlEncoder.DecodeBytes(parts[0]));
        if (p is null || p.N != name || clock.GetUtcNow().ToUnixTimeSeconds() > p.X) return false;
        memberId = p.M; orgId = p.O; filter = new ReportFilter(p.F, p.T, p.C, p.P, p.Me, p.D);
        return true;
    }
}

public static class ReportEndpoints
{
    public static void MapReportEndpoints(this IEndpointRouteBuilder app)
    {
        // Bearer-authenticated export for API clients.
        app.MapGet("/api/reports/{name}.csv", async (string name, DateOnly from, DateOnly to, Guid? clientId, Guid? projectId, Guid? memberId, Guid? departmentId,
            AccessGuard guard, ReportService reports, CancellationToken ct) =>
        {
            guard.Require(Permission.ExportReports);
            return await Csv(name, new ReportFilter(from, to, clientId, projectId, memberId, departmentId), reports, ct);
        }).RequireAuthorization();

        // Signed link for the app (opens in the system browser / downloads, no header).
        app.MapGet("/api/reports/{name}/export", async (string name, string t, ReportLinkSigner signer, AppDbContext db, ActorContext actor,
            IServiceProvider sp, CancellationToken ct) =>
        {
            if (!signer.TryValidate(name, t, out var memberId, out var orgId, out var filter)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var member = await db.Members.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(m => m.Id == memberId && m.OrganisationId == orgId && m.IsActive && !m.IsDeleted, ct);
            if (member is null || !PermissionMatrix.Has(member.Tier, Permission.ExportReports)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            actor.SetUser(member.UserId, orgId, member.Id, member.Tier);
            return await Csv(name, filter, sp.GetRequiredService<ReportService>(), ct);
        }).AllowAnonymous().RequireRateLimiting(Infrastructure.AuthEndpointsRateLimit.Downloads);
    }

    private static async Task<IResult> Csv(string name, ReportFilter f, ReportService reports, CancellationToken ct)
    {
        var report = await reports.RunAsync(name, f, ct);
        var bytes = Encoding.UTF8.GetBytes(ReportService.ToCsv(report));
        return Results.File(bytes, "text/csv; charset=utf-8", $"creo-{name}-{f.From:yyyyMMdd}-{f.To:yyyyMMdd}.csv");
    }
}
