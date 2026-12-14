using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace CreoSpace.Tests.Integration;

/// <summary>Phase 4: file permissions, signed download links, versioning, notification preferences, review comment resolution.</summary>
public sealed class FilesAndReviewsTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static async Task<JsonObject> UploadAsync(Session s, string name, byte[] bytes, Guid? taskId = null, Guid? previousVersionId = null, HttpStatusCode expect = HttpStatusCode.OK)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", name);
        if (taskId is { } t) form.Add(new StringContent(t.ToString()), "taskId");
        if (previousVersionId is { } p) form.Add(new StringContent(p.ToString()), "previousVersionId");
        var res = await s.Http.PostAsync("/api/files", form);
        Assert.Equal(expect, res.StatusCode);
        return res.IsSuccessStatusCode ? (await res.Content.ReadFromJsonAsync<JsonObject>())! : new JsonObject();
    }

    [Fact]
    public async Task Files_follow_record_permissions_and_signed_links_are_tamper_proof()
    {
        var owner = await api.RegisterAsync("Files Co", "Owner", "owner@files.test");
        var member = await api.InviteAndAcceptAsync(owner, "In", "in@files.test", "Creative");
        var outsider = await api.InviteAndAcceptAsync(owner, "Out", "out@files.test", "Creative");

        var p = await owner.Gql("""mutation($m: [UUID!]) { createProject(input: { name: "Shoot", key: "SHT", memberIds: $m, visibility: MEMBERS_ONLY }) { id } }""", new { m = new[] { member.MemberId } });
        var t = await owner.Gql("""mutation($p: UUID!, $a: UUID!) { createTask(input: { projectId: $p, title: "Moodboard", assigneeId: $a }) { id } }""",
            new { p = p["createProject"]!["id"]!.GetValue<Guid>(), a = member.MemberId });
        var taskId = t["createTask"]!["id"]!.GetValue<Guid>();

        var bytes = "PNGDATA-v1"u8.ToArray();
        var v1 = await UploadAsync(member, "board.png", bytes, taskId);
        var fileId = v1["id"]!.GetValue<Guid>();

        // New version of the same file.
        var v2 = await UploadAsync(member, "board-v2.png", "PNGDATA-v2"u8.ToArray(), taskId, fileId);
        Assert.Equal(2, v2["versionNumber"]!.GetValue<int>());

        // Blocked types and workspace-level uploads by creatives are refused.
        await UploadAsync(member, "virus.exe", bytes, taskId, expect: HttpStatusCode.BadRequest);
        await UploadAsync(member, "loose.png", bytes, expect: HttpStatusCode.Forbidden);

        // Visibility follows the task / project.
        var seen = await member.Gql("""query($t: UUID!) { taskFiles(taskId: $t) { id versionNumber } }""", new { t = taskId });
        Assert.Equal(2, seen["taskFiles"]!.AsArray().Count);
        var outsiderList = await outsider.Gql("query { files { totalCount } }");
        Assert.Equal(0, outsiderList["files"]!["totalCount"]!.GetValue<int>());
        Assert.Equal("NOT_FOUND", await outsider.GqlError("query($id: UUID!) { fileDownloadUrl(id: $id) }", new { id = fileId }));

        // Signed link works without a bearer token, and only for the right file with an untampered signature.
        var url = (await member.Gql("query($id: UUID!) { fileDownloadUrl(id: $id) }", new { id = fileId }))["fileDownloadUrl"]!.GetValue<string>();
        var anon = api.CreateClient();
        Assert.Equal(bytes, await anon.GetByteArrayAsync(url));
        Assert.Equal(HttpStatusCode.Forbidden, (await anon.GetAsync(url[..^3] + "abc")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await anon.GetAsync(url.Replace(fileId.ToString(), v2["id"]!.GetValue<Guid>().ToString())) ).StatusCode);

        // External links are first-class assets.
        await member.Gql("""mutation($t: UUID!) { addFileLink(name: "Raw footage (Drive)", url: "https://drive.example.com/folder/abc", category: "Raw footage", taskId: $t) { id } }""", new { t = taskId });
        Assert.Equal("VALIDATION", await member.GqlError("""mutation($t: UUID!) { addFileLink(name: "Bad", url: "javascript:alert(1)", taskId: $t) { id } }""", new { t = taskId }));

        // Only the uploader or a manager can delete; another creative on the project can't.
        var colleague = await api.InviteAndAcceptAsync(owner, "Also in", "also@files.test", "Creative");
        await owner.Gql("""mutation($id: UUID!, $m: [UUID!]) { updateProject(id: $id, input: { name: "Shoot", key: "SHT", memberIds: $m, visibility: MEMBERS_ONLY }) { id } }""",
            new { id = p["createProject"]!["id"]!.GetValue<Guid>(), m = new[] { member.MemberId, colleague.MemberId } });
        Assert.Equal("FORBIDDEN", await colleague.GqlError("mutation($id: UUID!) { deleteFile(id: $id) }", new { id = fileId }));
        await owner.Gql("mutation($id: UUID!) { deleteFile(id: $id) }", new { id = fileId });
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Muted_categories_are_not_delivered_and_feedback_can_be_resolved()
    {
        var owner = await api.RegisterAsync("Prefs Co", "Owner", "owner@prefs.test");
        var editor = await api.InviteAndAcceptAsync(owner, "Ed", "ed@prefs.test", "Creative");

        var prefs = (await editor.Gql("query { notificationPreferences { category inApp push } }"))["notificationPreferences"]!.AsArray();
        Assert.All(prefs, p => Assert.True(p!["inApp"]!.GetValue<bool>()));
        await editor.Gql("mutation { setNotificationPreference(category: ASSIGNMENT, inApp: false, push: false) { category } }");

        var p = await owner.Gql("""mutation($m: [UUID!]) { createProject(input: { name: "Reel", key: "REL", memberIds: $m }) { id } }""", new { m = new[] { editor.MemberId } });
        var t = await owner.Gql("""mutation($p: UUID!, $a: UUID!) { createTask(input: { projectId: $p, title: "Cut the reel", assigneeId: $a }) { id } }""",
            new { p = p["createProject"]!["id"]!.GetValue<Guid>(), a = editor.MemberId });
        Assert.Equal(0, (await editor.Gql("query { unreadNotificationCount }"))["unreadNotificationCount"]!.GetValue<int>());

        // Editor submits; owner leaves time-coded feedback; the editor marks it resolved.
        var v = await editor.Gql("""mutation($t: UUID!) { submitDeliverableVersion(input: { taskId: $t, assetUrl: "https://vimeo.com/123" }) { id } }""", new { t = t["createTask"]!["id"]!.GetValue<Guid>() });
        var versionId = v["submitDeliverableVersion"]!["id"]!.GetValue<Guid>();
        var c = await owner.Gql("""mutation($v: UUID!) { addReviewComment(versionId: $v, body: "Cut 2s earlier", timestampSeconds: 7.5) { id } }""", new { v = versionId });
        await editor.Gql("""mutation($c: UUID!) { resolveReviewComment(commentId: $c, resolved: true) { isResolved } }""", new { c = c["addReviewComment"]!["id"]!.GetValue<Guid>() });
        var comments = await owner.Gql("""query($v: UUID!) { reviewComments(versionId: $v) { isResolved timestampSeconds } }""", new { v = versionId });
        Assert.True(comments["reviewComments"]![0]!["isResolved"]!.GetValue<bool>());
        Assert.Equal(7.5m, comments["reviewComments"]![0]!["timestampSeconds"]!.GetValue<decimal>());
    }
}

/// <summary>Phase 6: deleted files' bytes are purged after the retention period, and nothing else is touched.</summary>
public sealed class FilePurgeTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    [Fact]
    public async Task Purge_removes_bytes_of_long_deleted_files_only()
    {
        var owner = await api.RegisterAsync("Purge Co", "Owner", "owner@purge.test");
        async Task<Guid> Upload(string name)
        {
            using var form = new MultipartFormDataContent();
            var c = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(name));
            c.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            form.Add(c, "file", name);
            var res = await owner.Http.PostAsync("/api/files", form);
            res.EnsureSuccessStatusCode();
            return (await res.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();
        }
        var old = await Upload("old.png");
        var recent = await Upload("recent.png");
        var kept = await Upload("kept.png");
        await owner.Gql("mutation($id: UUID!) { deleteFile(id: $id) }", new { id = old });
        await owner.Gql("mutation($id: UUID!) { deleteFile(id: $id) }", new { id = recent });

        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CreoSpace.Data.AppDbContext>();
        await db.Files.IgnoreQueryFilters().Where(f => f.Id == old)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.DeletedAtUtc, DateTime.UtcNow.AddDays(-31)));
        var storage = scope.ServiceProvider.GetRequiredService<CreoSpace.Api.Infrastructure.IFileStorage>();
        string Loc(Guid id) => db.Files.IgnoreQueryFilters().AsNoTracking().Single(f => f.Id == id).Location;
        var oldKey = Loc(old);

        var job = ActivatorUtilities.CreateInstance<CreoSpace.Api.Jobs.PurgeDeletedFilesJob>(scope.ServiceProvider);
        await job.Execute(new FakeJobContext());

        Assert.Equal("", Loc(old));
        Assert.Throws<FileNotFoundException>(() => storage.OpenRead(oldKey).Dispose());
        Assert.NotEqual("", Loc(recent));
        using (storage.OpenRead(Loc(recent))) { }
        using (storage.OpenRead(Loc(kept))) { }
    }

    private sealed class FakeJobContext : Quartz.IJobExecutionContext
    {
        public CancellationToken CancellationToken => CancellationToken.None;
        public Quartz.IScheduler Scheduler => throw new NotSupportedException();
        public Quartz.ITrigger Trigger => throw new NotSupportedException();
        public Quartz.ICalendar? Calendar => null;
        public bool Recovering => false;
        public Quartz.TriggerKey RecoveringTriggerKey => throw new NotSupportedException();
        public int RefireCount => 0;
        public Quartz.JobDataMap MergedJobDataMap { get; } = new();
        public Quartz.IJobDetail JobDetail => throw new NotSupportedException();
        public Quartz.IJob JobInstance => throw new NotSupportedException();
        public DateTimeOffset FireTimeUtc => DateTimeOffset.UtcNow;
        public DateTimeOffset? ScheduledFireTimeUtc => null;
        public DateTimeOffset? PreviousFireTimeUtc => null;
        public DateTimeOffset? NextFireTimeUtc => null;
        public string FireInstanceId => "test";
        public object? Result { get; set; }
        public TimeSpan JobRunTime => TimeSpan.Zero;
        public void Put(object key, object objectValue) { }
        public object? Get(object key) => null;
    }
}
