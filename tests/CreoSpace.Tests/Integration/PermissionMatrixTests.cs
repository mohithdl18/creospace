using System.Text.Json.Nodes;
using CreoSpace.Domain.Identity;

namespace CreoSpace.Tests.Integration;

/// <summary>
/// Phase 6: for each guarded permission, call a real API operation as each tier and check the server's answer matches
/// <see cref="PermissionMatrix"/>. Allowed → succeeds; not allowed → FORBIDDEN (enforced at the resolver, not the UI).
/// </summary>
public sealed class PermissionMatrixTests(ApiFixture api) : IClassFixture<ApiFixture>, IAsyncLifetime
{
    private Session _owner = null!, _manager = null!, _creative = null!;
    private Guid _projectId, _creativeTaskId;

    public async Task InitializeAsync()
    {
        _owner = await api.RegisterAsync("Matrix Co", "Owner", "owner@matrix.test");
        _manager = await api.InviteAndAcceptAsync(_owner, "Mgr", "mgr@matrix.test", "Manager");
        _creative = await api.InviteAndAcceptAsync(_owner, "Cre", "cre@matrix.test", "Creative");
        var p = await _owner.Gql("mutation($m: [UUID!]) { createProject(input: { name: \"Matrix\", key: \"MTX\", memberIds: $m }) { id } }",
            new { m = new[] { _manager.MemberId, _creative.MemberId } });
        _projectId = p["createProject"]!["id"]!.GetValue<Guid>();
        _creativeTaskId = await NewTaskAsync(_creative.MemberId);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<Guid> NewTaskAsync(Guid? assignee = null) =>
        (await _owner.Gql("mutation($p: UUID!, $a: UUID) { createTask(input: { projectId: $p, title: \"T\", assigneeId: $a }) { id } }",
            new { p = _projectId, a = assignee }))["createTask"]!["id"]!.GetValue<Guid>();

    private static string U() => Guid.NewGuid().ToString("N")[..6];
    private static string Day(int d) => DateTime.UtcNow.Date.AddDays(d).ToString("yyyy-MM-dd");

    /// <summary>Each case: the permission it exercises and the operation (query, variables), built fresh per call.</summary>
    private IEnumerable<(Permission Perm, Func<Task<(string Q, object? V)>> Op)> Cases()
    {
        yield return (Permission.ManageOrganisationSettings, async () => ("mutation { updateOrganisationProfile(name: \"Matrix Co\", timeZoneId: \"Asia/Kolkata\") { name } }", null));
        yield return (Permission.ManageOrganisationSettings, async () => ("mutation($n: String!) { saveDepartment(name: $n) { id } }", new { n = "Dept " + U() }));
        yield return (Permission.ViewAuditLog, async () => ("query { auditLogs(first: 1) { totalCount } }", null));
        yield return (Permission.ManageMembers, async () => ("mutation($e: String!) { inviteMember(input: { email: $e, displayName: \"N\", tier: CREATIVE, sendEmail: false }) { link } }", new { e = $"n{U()}@matrix.test" }));
        yield return (Permission.AssignAdministrativeTier, async () => ("mutation($id: UUID!) { setMemberTier(memberId: $id, tier: CREATIVE) { tier } }", new { id = _creative.MemberId }));
        yield return (Permission.ManageClients, async () => ("mutation($n: String!) { createClient(input: { businessName: $n }) { id } }", new { n = "Client " + U() }));
        yield return (Permission.CreateProjects, async () => ("mutation($n: String!, $k: String!) { createProject(input: { name: $n, key: $k }) { id } }", new { n = "P " + U(), k = "K" + U()[..4].ToUpperInvariant() }));
        yield return (Permission.DeleteProjects, async () =>
        {
            var id = (await _owner.Gql("mutation($k: String!) { createProject(input: { name: \"Doomed\", key: $k }) { id } }", new { k = "D" + U()[..4].ToUpperInvariant() }))["createProject"]!["id"]!.GetValue<Guid>();
            return ("mutation($id: UUID!) { deleteProject(id: $id) }", new { id });
        });
        yield return (Permission.CreateTasks, async () => ("mutation($p: UUID!) { createTask(input: { projectId: $p, title: \"New\" }) { id } }", new { p = _projectId }));
        yield return (Permission.DeleteTasks, async () => ("mutation($id: UUID!) { deleteTask(taskId: $id) }", new { id = await NewTaskAsync() }));
        yield return (Permission.ChangeDeadlines, async () => ("mutation($id: UUID!, $d: LocalDate!) { updateTask(id: $id, input: { dueDate: $d }) { id } }", new { id = _creativeTaskId, d = Day(10) }));
        yield return (Permission.ManageWorkflows, async () => ("mutation($n: String!) { createWorkflow(name: $n, template: \"blank\") { id } }", new { n = "WF " + U() }));
        yield return (Permission.ManageTaskTypes, async () => ("mutation($n: String!) { saveTaskType(name: $n) { id } }", new { n = "Type " + U() }));
        yield return (Permission.ManageAutomations, async () => ("query { automationCatalog { trigger } }", null));
        yield return (Permission.ManageShoots, async () =>
        {
            var start = DateTime.UtcNow.Date.AddDays(40 + Random.Shared.Next(300)).AddHours(5);
            return ("mutation($s: DateTime!, $e: DateTime!) { createShoot(input: { title: \"S\", type: PHOTOSHOOT, startUtc: $s, endUtc: $e, crew: [] }) { id } }", new { s = start, e = start.AddMinutes(30) });
        });
        yield return (Permission.ManageLeave, async () => ("mutation($m: UUID!, $s: DateTime!, $e: DateTime!) { addLeave(memberId: $m, startUtc: $s, endUtc: $e, type: LEAVE) { id } }",
            new { m = _manager.MemberId, s = DateTime.UtcNow.Date.AddDays(400 + Random.Shared.Next(300)), e = DateTime.UtcNow.Date.AddDays(1000) })); // someone else's leave
        yield return (Permission.ViewReports, async () => ("query($f: ReportFilterInput!) { report(name: \"people\", filter: $f) { name } }", new { f = new { from = Day(-7), to = Day(0) } }));
        yield return (Permission.ExportReports, async () => ("query($f: ReportFilterInput!) { reportExportUrl(name: \"people\", filter: $f) }", new { f = new { from = Day(-7), to = Day(0) } }));
    }

    [Theory]
    [InlineData(AccountTier.Owner)]
    [InlineData(AccountTier.Manager)]
    [InlineData(AccountTier.Creative)]
    public async Task Server_enforces_the_permission_matrix(AccountTier tier)
    {
        var who = tier switch { AccountTier.Owner => _owner, AccountTier.Manager => _manager, _ => _creative };
        var failures = new List<string>();
        foreach (var (perm, op) in Cases())
        {
            var (q, v) = await op();
            var (_, errors) = await who.GqlRaw(q, v);
            var code = errors?.FirstOrDefault()?["extensions"]?["code"]?.GetValue<string>();
            var allowed = PermissionMatrix.Has(tier, perm);
            if (allowed && errors is { Count: > 0 }) failures.Add($"{perm}: expected allowed, got {code}: {errors[0]!["message"]}");
            if (!allowed && code != "FORBIDDEN") failures.Add($"{perm}: expected FORBIDDEN, got {(errors is null ? "success" : code)}");
        }
        Assert.True(failures.Count == 0, $"{tier}:\n" + string.Join("\n", failures));
    }

    [Fact]
    public async Task Workload_is_scoped_to_yourself_without_ViewWorkload()
    {
        const string Q = "query($f: LocalDate!, $t: LocalDate!) { workload(from: $f, to: $t) { memberId } }";
        var v = new { f = Day(0), t = Day(6) };
        var mine = (await _creative.Gql(Q, v))["workload"]!.AsArray().Select(r => r!["memberId"]!.GetValue<Guid>()).ToList();
        Assert.Equal(new[] { _creative.MemberId }, mine);
        Assert.Equal(3, (await _manager.Gql(Q, v))["workload"]!.AsArray().Count);
    }

    [Fact]
    public void Matrix_matches_the_spec_for_creatives()
    {
        // §5: creatives cannot create tasks, change deadlines, approve, or manage anything.
        Assert.Equal(
            new[] { Permission.MoveOwnTask, Permission.UpdateOwnTask, Permission.SubmitWork, Permission.UploadFiles }.OrderBy(p => p),
            PermissionMatrix.For(AccountTier.Creative).OrderBy(p => p));
        Assert.All(Enum.GetValues<Permission>(), p => Assert.True(PermissionMatrix.Has(AccountTier.Owner, p)));
        Assert.False(PermissionMatrix.Has(AccountTier.Manager, Permission.ManageMembers));
        Assert.False(PermissionMatrix.Has(AccountTier.Manager, Permission.OverrideScheduleConflicts));
    }
}
