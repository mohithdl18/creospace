using System.Net;
using System.Text.Json.Nodes;
using CreoSpace.Application.Automation;
using CreoSpace.Application.Reports;
using CreoSpace.Data;
using Microsoft.Extensions.DependencyInjection;

namespace CreoSpace.Tests.Integration;

/// <summary>Phase 5: reports and CSV export, automation editor and new rules, saved views, workspace settings.</summary>
public sealed class ReportsAndAdminTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private const string MoveTask = "mutation($i: MoveTaskInput!) { moveTask(input: $i) { id } }";
    private const string Submit = "mutation($i: SubmitVersionInput!) { submitDeliverableVersion(input: $i) { id } }";
    private const string Decide = "mutation($i: ReviewDecisionInput!) { decideDeliverable(input: $i) { id } }";
    private const string Report = "query($n: String!, $f: ReportFilterInput!) { report(name: $n, filter: $f) { name figures { key value definition } tables { title columns rows } dataNotes flow { date category count } } }";

    private static object Range => new { from = DateTime.UtcNow.AddDays(-30).ToString("yyyy-MM-dd"), to = DateTime.UtcNow.AddDays(1).ToString("yyyy-MM-dd") };

    private async Task<(Guid ProjectId, Dictionary<string, Guid> Stages)> ProjectAsync(Session s, string key, Guid[] members)
    {
        var p = await s.Gql("mutation($i: ProjectInput!) { createProject(input: $i) { id workflowId } }",
            new { i = new { name = key + " project", key, memberIds = members } });
        var id = p["createProject"]!["id"]!.GetValue<Guid>();
        var wf = p["createProject"]!["workflowId"]!.GetValue<Guid>();
        var data = await s.Gql("query { workflows { id stages { id name } } }");
        var stages = data["workflows"]!.AsArray().First(w => w!["id"]!.GetValue<Guid>() == wf)!["stages"]!.AsArray()
            .ToDictionary(x => x!["name"]!.GetValue<string>(), x => x!["id"]!.GetValue<Guid>());
        return (id, stages);
    }

    private static async Task<(Guid Id, string Key)> TaskAsync(Session s, Guid projectId, string title, Guid? assignee = null)
    {
        var t = await s.Gql("mutation($p: UUID!, $t: String!, $a: UUID) { createTask(input: { projectId: $p, title: $t, assigneeId: $a }) { id key } }",
            new { p = projectId, t = title, a = assignee });
        return (t["createTask"]!["id"]!.GetValue<Guid>(), t["createTask"]!["key"]!.GetValue<string>());
    }

    private async Task AsSystemAsync(Guid orgId, Func<IServiceProvider, Task> work)
    {
        using var scope = api.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ActorContext>().SetSystem(orgId);
        await work(scope.ServiceProvider);
    }

    [Fact]
    public async Task Reports_are_permissioned_tenant_scoped_and_export_to_csv()
    {
        var owner = await api.RegisterAsync("Report Co", "Owner", "owner@report.test");
        var manager = await api.InviteAndAcceptAsync(owner, "Mgr", "mgr@report.test", "Manager");
        var creative = await api.InviteAndAcceptAsync(owner, "Cre", "cre@report.test", "Creative");
        var (projectId, stages) = await ProjectAsync(owner, "REP", [creative.MemberId]);
        var done = await TaskAsync(owner, projectId, "Done task", creative.MemberId);
        await TaskAsync(owner, projectId, "Open task", creative.MemberId);
        await owner.Gql(MoveTask, new { i = new { taskId = done.Id, toStageId = stages["Approved"] } });

        // Another workspace's data never shows up.
        var other = await api.RegisterAsync("Other Co", "Other", "owner@other-report.test");
        var (otherProject, _) = await ProjectAsync(other, "OTH", []);
        for (var i = 0; i < 3; i++) await TaskAsync(other, otherProject, "Other " + i);

        await AsSystemAsync(owner.OrganisationId, sp => sp.GetRequiredService<ReportService>().SnapshotStagesAsync(default));

        var r = (await manager.Gql(Report, new { n = "projects", f = Range }))["report"]!;
        var figures = r["figures"]!.AsArray().ToDictionary(f => f!["key"]!.GetValue<string>(), f => f!["value"]!.GetValue<double>());
        Assert.Equal(1, figures["active"]);
        Assert.All(r["figures"]!.AsArray(), f => Assert.False(string.IsNullOrWhiteSpace(f!["definition"]!.GetValue<string>())));
        var projectRow = r["tables"]![0]!["rows"]!.AsArray().Single()!.AsArray();
        Assert.Equal("2", projectRow[3]!.GetValue<string>());
        Assert.Equal("1", projectRow[4]!.GetValue<string>());
        Assert.Equal(2, r["flow"]!.AsArray().Sum(p => p!["count"]!.GetValue<int>()));

        foreach (var name in ReportService.Names)
        {
            var each = (await owner.Gql(Report, new { n = name, f = Range }))["report"]!;
            Assert.NotEmpty(each["figures"]!.AsArray());
            Assert.NotEmpty(each["dataNotes"]!.AsArray());
        }

        // Creatives can't see reports, and bad ranges are rejected.
        Assert.Equal("FORBIDDEN", await creative.GqlError(Report, new { n = "people", f = Range }));
        Assert.Equal("VALIDATION", await owner.GqlError(Report, new { n = "people", f = new { from = "2026-02-01", to = "2026-01-01" } }));
        Assert.Equal("VALIDATION", await owner.GqlError(Report, new { n = "nope", f = Range }));

        // CSV: signed link works without a header, is tamper-proof, and is refused once the person loses access.
        const string Link = "query($n: String!, $f: ReportFilterInput!) { reportExportUrl(name: $n, filter: $f) }";
        Assert.Equal("FORBIDDEN", await creative.GqlError(Link, new { n = "projects", f = Range }));
        var url = (await manager.Gql(Link, new { n = "projects", f = Range }))["reportExportUrl"]!.GetValue<string>();
        var anon = api.CreateClient();
        var res = await anon.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("text/csv", res.Content.Headers.ContentType!.MediaType);
        var csv = await res.Content.ReadAsStringAsync();
        Assert.Contains("REP · REP project", csv);
        Assert.DoesNotContain("OTH", csv);
        Assert.Equal(HttpStatusCode.Forbidden, (await anon.GetAsync(url.Replace("/projects/", "/people/"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await anon.GetAsync(url[..^4] + "AAAA")).StatusCode);

        await owner.Gql("mutation($id: UUID!) { setMemberTier(memberId: $id, tier: CREATIVE) { tier } }", new { id = manager.MemberId });
        Assert.Equal(HttpStatusCode.Forbidden, (await anon.GetAsync(url)).StatusCode);

        // Bearer endpoint for API clients follows the same permission.
        var q = $"/api/reports/people.csv?from={DateTime.UtcNow.AddDays(-7):yyyy-MM-dd}&to={DateTime.UtcNow:yyyy-MM-dd}";
        Assert.Equal(HttpStatusCode.OK, (await owner.Http.GetAsync(q)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await creative.Http.GetAsync(q)).StatusCode);
    }

    [Fact]
    public async Task Owners_configure_automations_within_the_supported_catalog()
    {
        var owner = await api.RegisterAsync("Auto Co", "Owner", "owner@auto.test");
        var manager = await api.InviteAndAcceptAsync(owner, "Mgr", "mgr@auto.test", "Manager");
        var editor = await api.InviteAndAcceptAsync(owner, "Ed", "ed@auto.test", "Creative");
        const string Save = "mutation($id: UUID, $i: AutomationRuleInput!) { saveAutomationRule(id: $id, input: $i) { id name isEnabled } }";

        var catalog = await owner.Gql("query { automationCatalog { trigger actions { action params { key } } } }");
        Assert.Contains(catalog["automationCatalog"]!.AsArray(), t => t!["trigger"]!.GetValue<string>() == "DELIVERABLE_APPROVED");
        Assert.Equal("FORBIDDEN", await manager.GqlError("query { automationCatalog { trigger } }"));
        Assert.Equal("FORBIDDEN", await manager.GqlError(Save, new { id = (Guid?)null, i = Rule("x", "TASK_BLOCKED_FOR", "ESCALATE", "{}", "{}") }));

        // Unsupported pairings and malformed settings are rejected by the server.
        Assert.Equal("VALIDATION", await owner.GqlError(Save, new { id = (Guid?)null, i = Rule("Bad", "SHOOT_COMPLETED", "ESCALATE", "{}", "{}") }));
        Assert.Equal("VALIDATION", await owner.GqlError(Save, new { id = (Guid?)null, i = Rule("Bad", "DELIVERABLE_APPROVED", "MOVE_TO_STAGE", "{}", "not json") }));
        Assert.Equal("VALIDATION", await owner.GqlError(Save, new { id = (Guid?)null, i = Rule("Bad", "SCHEDULE", "SEND_SUMMARY", """{"hour":30}""", "{}") }));

        // DeliverableApproved → MoveToStage
        await owner.Gql(Save, new { id = (Guid?)null, i = Rule("Approved goes to delivery", "DELIVERABLE_APPROVED", "MOVE_TO_STAGE", "{}", """{"stageName":"Scheduled for Delivery"}""") });
        var (projectId, stages) = await ProjectAsync(owner, "AUT", [editor.MemberId]);
        var task = await TaskAsync(owner, projectId, "Reel edit", editor.MemberId);
        await editor.Gql(MoveTask, new { i = new { taskId = task.Id, toStageId = stages["Editing In Progress"] } });
        var v = await editor.Gql(Submit, new { i = new { taskId = task.Id, assetUrl = "https://drive.example.com/cut" } });
        await owner.Gql(Decide, new { i = new { versionId = v["submitDeliverableVersion"]!["id"]!.GetValue<Guid>(), decision = "APPROVED" } });
        var stage = await owner.Gql("query($k: String!) { task(key: $k) { stage { name } } }", new { k = task.Key });
        Assert.Equal("Scheduled for Delivery", stage["task"]!["stage"]!["name"]!.GetValue<string>());

        // TaskBlockedFor → Escalate, once per blocking.
        await owner.Gql(Save, new { id = (Guid?)null, i = Rule("Blocked escalation", "TASK_BLOCKED_FOR", "ESCALATE", """{"hours":0}""", "{}") });
        var blocked = await TaskAsync(owner, projectId, "Waiting on client", editor.MemberId);
        await owner.Gql("mutation($id: UUID!) { updateTask(id: $id, input: { isBlocked: true, blockedReason: \"No logo files\" }) { id } }", new { id = blocked.Id });
        for (var i = 0; i < 2; i++) await AsSystemAsync(owner.OrganisationId, sp => sp.GetRequiredService<AutomationEngine>().RunRuleSweepAsync(owner.OrganisationId, default));
        var notes = await owner.Gql("query { notifications(first: 50) { nodes { title } } }");
        Assert.Single(notes["notifications"]!["nodes"]!.AsArray(), n => n!["title"]!.GetValue<string>().StartsWith($"Escalation: {blocked.Key}"));

        // Scheduled summary email, once per hour slot, in the workspace's time zone.
        var hour = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata")).Hour;
        var summary = await owner.Gql(Save, new { id = (Guid?)null, i = Rule("Weekly summary", "SCHEDULE", "SEND_SUMMARY", $$"""{"dayOfWeek":"Every day","hour":{{hour}}}""", "{}") });
        var before = api.Email.Sent.Count(e => e.Subject.Contains("Auto Co: weekly production summary"));
        for (var i = 0; i < 2; i++) await AsSystemAsync(owner.OrganisationId, sp => sp.GetRequiredService<AutomationEngine>().RunRuleSweepAsync(owner.OrganisationId, default));
        var sent = api.Email.Sent.Where(e => e.Subject.Contains("Auto Co: weekly production summary")).Skip(before).ToList();
        Assert.Equal(2, sent.Count); // owner + manager, not the creative
        Assert.DoesNotContain(sent, e => e.To == "ed@auto.test");

        // Edit and delete.
        var id = summary["saveAutomationRule"]!["id"]!.GetValue<Guid>();
        var edited = await owner.Gql(Save, new { id, i = Rule("Monday summary", "SCHEDULE", "SEND_SUMMARY", """{"dayOfWeek":"Monday","hour":9}""", "{}", enabled: false) });
        Assert.False(edited["saveAutomationRule"]!["isEnabled"]!.GetValue<bool>());
        await owner.Gql("mutation($id: UUID!) { deleteAutomationRule(id: $id) }", new { id });
        Assert.DoesNotContain((await owner.Gql("query { automationRules { id } }"))["automationRules"]!.AsArray(), r => r!["id"]!.GetValue<Guid>() == id);
    }

    private static object Rule(string name, string trigger, string action, string conditions, string parameters, bool enabled = true) =>
        new { name, trigger, action, conditionsJson = conditions, actionParamsJson = parameters, isEnabled = enabled, maxRetries = 2 };

    [Fact]
    public async Task Saved_views_are_personal_unless_shared_and_owners_manage_workspace_settings()
    {
        var owner = await api.RegisterAsync("Views Co", "Owner", "owner@views.test");
        var manager = await api.InviteAndAcceptAsync(owner, "Mgr", "mgr@views.test", "Manager");
        var a = await api.InviteAndAcceptAsync(owner, "A", "a@views.test", "Creative");
        var b = await api.InviteAndAcceptAsync(owner, "B", "b@views.test", "Creative");
        const string Save = "mutation($id: UUID, $i: SavedViewInput!) { saveView(id: $id, input: $i) { id name isShared } }";
        const string List = "query { savedViews(page: \"board\") { id name } }";

        var mine = await a.Gql(Save, new { id = (Guid?)null, i = new { page = "board", name = "My urgent", stateJson = """{"priority":"URGENT"}""", isShared = false } });
        var mineId = mine["saveView"]!["id"]!.GetValue<Guid>();
        Assert.Single((await a.Gql(List))["savedViews"]!.AsArray());
        Assert.Empty((await b.Gql(List))["savedViews"]!.AsArray());
        Assert.Equal("FORBIDDEN", await a.GqlError(Save, new { id = (Guid?)null, i = new { page = "board", name = "Team", stateJson = "{}", isShared = true } }));
        await manager.Gql(Save, new { id = (Guid?)null, i = new { page = "board", name = "Team overdue", stateJson = "{}", isShared = true } });
        Assert.Single((await b.Gql(List))["savedViews"]!.AsArray());
        Assert.Equal("FORBIDDEN", await b.GqlError("mutation($id: UUID!) { deleteView(id: $id) }", new { id = mineId }));
        Assert.Equal("FORBIDDEN", await b.GqlError(Save, new { id = mineId, i = new { page = "board", name = "Hijack", stateJson = "{}", isShared = false } }));
        await a.Gql("mutation($id: UUID!) { deleteView(id: $id) }", new { id = mineId });

        // Workspace profile and departments: owner only.
        const string Profile = "mutation($n: String!, $tz: String!) { updateOrganisationProfile(name: $n, timeZoneId: $tz) { name timeZoneId } }";
        Assert.Equal("FORBIDDEN", await manager.GqlError(Profile, new { n = "Hacked", tz = "UTC" }));
        Assert.Equal("VALIDATION", await owner.GqlError(Profile, new { n = "Views Co", tz = "Mars/Olympus" }));
        var p = await owner.Gql(Profile, new { n = "Views Collective", tz = "Asia/Dubai" });
        Assert.Equal("Asia/Dubai", p["updateOrganisationProfile"]!["timeZoneId"]!.GetValue<string>());
        Assert.Equal("Views Collective", (await a.Gql("query { organisationProfile { name } }"))["organisationProfile"]!["name"]!.GetValue<string>());

        const string Dept = "mutation($id: UUID, $n: String!) { saveDepartment(id: $id, name: $n) { id name } }";
        Assert.Equal("FORBIDDEN", await manager.GqlError(Dept, new { id = (Guid?)null, n = "Drone" }));
        var d = await owner.Gql(Dept, new { id = (Guid?)null, n = "Drone" });
        Assert.Equal("CONFLICT", await owner.GqlError(Dept, new { id = (Guid?)null, n = "drone" }));
        var deptId = d["saveDepartment"]!["id"]!.GetValue<Guid>();
        await owner.Gql(Dept, new { id = deptId, n = "Aerial" });
        await owner.Gql("mutation($id: UUID!) { deleteDepartment(id: $id) }", new { id = deptId });

        // Audit log is owner-only and records the rename.
        var audit = await owner.Gql("query { auditLogs(first: 50) { nodes { entityType action } } }");
        Assert.Contains(audit["auditLogs"]!["nodes"]!.AsArray(), n => n!["entityType"]!.GetValue<string>() == "Organisation");
        Assert.Equal("FORBIDDEN", await manager.GqlError("query { auditLogs(first: 5) { nodes { id } } }"));
    }
}
