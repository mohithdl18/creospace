using ErrorCodes = CreoSpace.Domain.Common.ErrorCodes;
using CreoSpace.Application.Common;
using CreoSpace.Data;
using CreoSpace.Domain.Clients;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Organisations;
using CreoSpace.Domain.Production;
using CreoSpace.Domain.Tasks;
using HotChocolate.Resolvers;

namespace CreoSpace.Api.GraphQL;

/// <summary>Maps domain errors to structured GraphQL errors with a stable `code` extension (§30).</summary>
public sealed class DomainErrorFilter(IHostEnvironment env, ILogger<DomainErrorFilter> log) : IErrorFilter
{
    public IError OnError(IError error)
    {
        switch (error.Exception)
        {
            case DomainException d:
                return error.WithMessage(d.Message).WithCode(d.Code).WithException(null);
            case Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException:
                return error.WithMessage("This record was changed by someone else. Reload and try again.").WithCode(ErrorCodes.Conflict).WithException(null);
            case null:
                return error;
            default:
                log.LogError(error.Exception, "Unhandled GraphQL error at {Path}", error.Path);
                return env.IsDevelopment() || env.IsEnvironment("Testing") ? error : error.WithMessage("Something went wrong. Please try again.").WithCode("INTERNAL").WithException(null);
        }
    }
}

internal static class SensitiveField
{
    /// <summary>Nulls a field's value unless the caller holds the permission (or it is their own record).</summary>
    public static IObjectFieldDescriptor RequirePermission(this IObjectFieldDescriptor field, Permission permission, Func<object, Guid?>? ownerOf = null) =>
        field.Use(next => async ctx =>
        {
            await next(ctx);
            var guard = ctx.Service<AccessGuard>();
            if (guard.Has(permission)) return;
            if (ownerOf is not null && ownerOf(ctx.Parent<object>()) is { } owner && owner == ctx.Service<ActorContext>().MemberId) return;
            ctx.Result = null;
        });
}

public sealed class TaskObjectType : ObjectType<WorkTask>
{
    protected override void Configure(IObjectTypeDescriptor<WorkTask> d)
    {
        d.Name("Task");
        d.Ignore(t => t.IsDeleted);
        d.Ignore(t => t.DeletedAtUtc);
    }
}

public sealed class MemberObjectType : ObjectType<Member>
{
    protected override void Configure(IObjectTypeDescriptor<Member> d)
    {
        d.Ignore(m => m.IsDeleted);
        d.Ignore(m => m.DeletedAtUtc);
        d.Ignore(m => m.UserId);
        d.Field(m => m.Phone).RequirePermission(Permission.ManageMembers, p => ((Member)p).Id);
        d.Field(m => m.Email).RequirePermission(Permission.ManageMembers, p => ((Member)p).Id);
    }
}

public sealed class ClientObjectType : ObjectType<Client>
{
    protected override void Configure(IObjectTypeDescriptor<Client> d)
    {
        d.Ignore(c => c.IsDeleted);
        d.Ignore(c => c.DeletedAtUtc);
        // Tier 3 sees client names only.
        d.Field(c => c.InternalNotes).RequirePermission(Permission.ViewAllClients);
        d.Field(c => c.Phone).RequirePermission(Permission.ViewAllClients);
        d.Field(c => c.Email).RequirePermission(Permission.ViewAllClients);
        d.Field(c => c.Address).RequirePermission(Permission.ViewAllClients);
        d.Field(c => c.LogoFileId).IsProjected(true);
        d.Field(c => c.Id).IsProjected(true);
        // A signed, short-lived path to the logo image (prefix with the server address).
        d.Field("logoUrl").Type<StringType>().Resolve(ctx =>
        {
            var c = ctx.Parent<Client>();
            if (c.LogoFileId is not { } f) return null;
            var signer = ctx.Service<Infrastructure.FileLinkSigner>();
            return $"/api/files/{f}/download?t={Uri.EscapeDataString(signer.Sign(f, c.OrganisationId == Guid.Empty ? ctx.Service<AccessGuard>().OrganisationId : c.OrganisationId))}";
        });
    }
}

public sealed class ShootObjectType : ObjectType<Shoot>
{
    protected override void Configure(IObjectTypeDescriptor<Shoot> d)
    {
        d.Ignore(s => s.IsDeleted);
        d.Ignore(s => s.DeletedAtUtc);
        d.Field(s => s.HasData).IsProjected(false).Resolve(ctx => ctx.Parent<Shoot>().DataReceivedAtUtc is not null);
        d.Field(s => s.DataReceivedAtUtc).IsProjected(true);
    }
}

public sealed class OrganisationObjectType : ObjectType<Organisation>
{
    protected override void Configure(IObjectTypeDescriptor<Organisation> d)
    {
        d.Ignore(o => o.IsDeleted);
        d.Ignore(o => o.DeletedAtUtc);
    }
}
