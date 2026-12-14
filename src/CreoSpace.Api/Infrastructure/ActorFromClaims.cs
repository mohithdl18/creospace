using System.Security.Claims;
using CreoSpace.Application.Identity;
using CreoSpace.Data;
using CreoSpace.Domain.Identity;
using Microsoft.IdentityModel.JsonWebTokens;

namespace CreoSpace.Api.Infrastructure;

/// <summary>
/// Builds the per-scope ActorContext from the signed-in user's JWT claims. Because it is created lazily per DI scope,
/// it works for HTTP requests, GraphQL resolver scopes and SignalR invocations alike.
/// </summary>
public static class ActorFromClaims
{
    public static ActorContext Create(IServiceProvider sp)
    {
        var actor = new ActorContext();
        var http = sp.GetService<IHttpContextAccessor>()?.HttpContext;
        if (http is not null)
        {
            Populate(actor, http.User);
            actor.IpAddress = http.Connection.RemoteIpAddress?.ToString();
        }
        return actor;
    }

    public static void Populate(ActorContext actor, ClaimsPrincipal? user)
    {
        if (user?.Identity?.IsAuthenticated != true) return;
        if (Guid.TryParse(user.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? user.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
            && Guid.TryParse(user.FindFirstValue(CreoClaims.Organisation), out var orgId)
            && Guid.TryParse(user.FindFirstValue(CreoClaims.Member), out var memberId)
            && int.TryParse(user.FindFirstValue(CreoClaims.Tier), out var tier)
            && Enum.IsDefined(typeof(AccountTier), tier))
        {
            actor.SetUser(userId, orgId, memberId, (AccountTier)tier);
        }
    }
}
