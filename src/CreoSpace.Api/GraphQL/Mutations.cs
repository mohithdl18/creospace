using CreoSpace.Application.Clients;
using CreoSpace.Application.Members;
using CreoSpace.Application.Notifications;
using CreoSpace.Application.Planning;
using CreoSpace.Application.Production;
using CreoSpace.Application.Tasks;
using CreoSpace.Application.Team;
using CreoSpace.Domain.Clients;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Operations;
using CreoSpace.Domain.Organisations;
using CreoSpace.Domain.Planning;
using CreoSpace.Domain.Production;
using CreoSpace.Domain.Tasks;

namespace CreoSpace.Api.GraphQL;

/// <summary>Root mutations. Thin: call the service (which checks the tier), return the entity.</summary>
[ExtendObjectType(OperationTypeNames.Mutation)]
public sealed class Mutations
{
    // ---- Clients
    public Task<Client> CreateClient(ClientInput input, ClientService s, CancellationToken ct) => s.CreateAsync(input, ct);
    public Task<Client> UpdateClient(Guid id, ClientInput input, long? expectedVersion, ClientService s, CancellationToken ct) => s.UpdateAsync(id, input, expectedVersion, ct);
    public Task<Client> ArchiveClient(Guid id, bool archived, ClientService s, CancellationToken ct) => s.ArchiveAsync(id, archived, ct);
    public Task<Client> SetClientLogo(Guid clientId, Guid? fileId, ClientService s, CancellationToken ct) => s.SetLogoAsync(clientId, fileId, ct);
    public async Task<bool> DeleteClient(Guid id, ClientService s, CancellationToken ct) { await s.DeleteAsync(id, ct); return true; }

    public Task<FileAsset> AddClientLink(Guid clientId, string name, string url, string? category, Application.Files.FileService s, CancellationToken ct) =>
        s.AddLinkAsync(clientId, name, url, category, ct);
    public async Task<bool> DeleteFile(Guid id, Application.Files.FileService s, CancellationToken ct) { await s.DeleteAsync(id, ct); return true; }

    // ---- Tasks
    public Task<WorkTask> CreateTask(CreateTaskInput input, TaskService s, CancellationToken ct) => s.CreateAsync(input, ct);
    public Task<WorkTask> UpdateTask(Guid id, UpdateTaskInput input, long? expectedVersion, TaskService s, CancellationToken ct) => s.UpdateAsync(id, input, expectedVersion, ct);
    public Task<WorkTask> MoveTask(MoveTaskInput input, TaskService s, CancellationToken ct) => s.MoveAsync(input, ct);
    public async Task<bool> DeleteTask(Guid id, TaskService s, CancellationToken ct) { await s.DeleteAsync(id, ct); return true; }

    // ---- Production
    public Task<Shoot> CreateShoot(ShootInput input, ShootService s, CancellationToken ct) => s.CreateAsync(input, ct);
    public Task<Shoot> UpdateShoot(Guid id, ShootInput input, long? expectedVersion, ShootService s, CancellationToken ct) => s.UpdateAsync(id, input, expectedVersion, ct);
    public Task<Shoot> SetShootStatus(Guid id, ShootStatus status, ShootService s, CancellationToken ct) => s.SetStatusAsync(id, status, ct);
    public Task<Shoot> RecordShootData(Guid id, ShootDataInput input, ShootService s, CancellationToken ct) => s.RecordDataAsync(id, input, ct);
    public async Task<bool> DeleteShoot(Guid id, ShootService s, CancellationToken ct) { await s.DeleteAsync(id, ct); return true; }

    // ---- Reminders
    public Task<Reminder> CreateReminder(ReminderInput input, ReminderService s, CancellationToken ct) => s.CreateAsync(input, ct);
    public Task<Reminder> UpdateReminder(Guid id, ReminderInput input, ReminderService s, CancellationToken ct) => s.UpdateAsync(id, input, ct);
    public Task<Reminder> SetReminderDone(Guid id, bool done, ReminderService s, CancellationToken ct) => s.SetDoneAsync(id, done, ct);
    public async Task<bool> DeleteReminder(Guid id, ReminderService s, CancellationToken ct) { await s.DeleteAsync(id, ct); return true; }

    // ---- Team
    public Task<Member> UpdateMemberProfile(Guid memberId, MemberProfileInput input, MemberService s, CancellationToken ct) => s.UpdateProfileAsync(memberId, input, ct);
    /// <summary>Production, Post-production or Both (tier 3), Manager (tier 2) or Owner (tier 1).</summary>
    public Task<Member> SetMemberRole(Guid memberId, TeamRole role, MemberService s, CancellationToken ct) => s.SetRoleAsync(memberId, role, ct);
    public Task<Member> SetMemberTier(Guid memberId, AccountTier tier, MemberService s, CancellationToken ct) => s.SetTierAsync(memberId, tier, ct);
    public Task<Member> SetMemberActive(Guid memberId, bool active, MemberService s, CancellationToken ct) => s.SetActiveAsync(memberId, active, ct);

    /// <summary>Invites a teammate; the link opens the accept-invite page (App:PublicUrl).</summary>
    public Task<Application.Identity.InviteResult> InviteMember(Application.Identity.InviteRequest input, Application.Identity.AuthService auth, IConfiguration config, CancellationToken ct) =>
        auth.InviteAsync(input, config["App:PublicUrl"] ?? "creospace://", ct);

    /// <summary>Fresh shareable link for a pending invitation; the previous link stops working.</summary>
    public Task<Application.Identity.InviteResult> RenewInviteLink(Guid invitationId, bool sendEmail, Application.Identity.AuthService auth, IConfiguration config, CancellationToken ct) =>
        auth.RenewInviteLinkAsync(invitationId, sendEmail, config["App:PublicUrl"] ?? "creospace://", ct);

    public async Task<bool> RevokeInvitation(Guid id, TeamService s, CancellationToken ct) { await s.RevokeInvitationAsync(id, ct); return true; }

    public async Task<OrganisationProfile> UpdateWorkspace(string name, string timeZoneId, TeamService s, CancellationToken ct)
    {
        var org = await s.UpdateWorkspaceAsync(name, timeZoneId, ct);
        return new OrganisationProfile(org.Name, org.Slug, org.TimeZoneId);
    }

    // ---- Notifications
    public async Task<bool> MarkNotificationsRead(IReadOnlyList<Guid>? ids, NotificationService s, CancellationToken ct) { await s.MarkReadAsync(ids, ct); return true; }

    public async Task<bool> RegisterDevice(DevicePlatform platform, string pushToken, NotificationService s, CancellationToken ct)
    {
        await s.RegisterDeviceAsync(platform, pushToken, ct);
        return true;
    }
}
