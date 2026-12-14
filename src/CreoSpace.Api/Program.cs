using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.DataProtection;
using System.Text;
using System.Threading.RateLimiting;
using CreoSpace.Api.Endpoints;
using CreoSpace.Api.GraphQL;
using CreoSpace.Api.Infrastructure;
using CreoSpace.Api.Jobs;
using CreoSpace.Application;
using CreoSpace.Application.Common;
using CreoSpace.Application.Identity;
using CreoSpace.Data;
using HotChocolate.AspNetCore;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Quartz;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// ---- Logging: structured JSON in production, readable console in development.
builder.Logging.ClearProviders();
if (builder.Environment.IsDevelopment()) builder.Logging.AddSimpleConsole(o => o.SingleLine = true);
else builder.Logging.AddJsonConsole(o => o.IncludeScopes = true);

// ---- Core services
var connectionString = config.GetConnectionString("Default")
                       ?? throw new InvalidOperationException("ConnectionStrings:Default is not configured.");
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped(ActorFromClaims.Create);
builder.Services.AddCreoSpaceCore(connectionString);

builder.Services.Configure<JwtOptions>(config.GetSection(JwtOptions.Section));
builder.Services.Configure<SmtpOptions>(config.GetSection("Smtp"));
builder.Services.Configure<StorageOptions>(config.GetSection("Storage"));
builder.Services.AddSingleton<IRealtimePublisher, SignalRPublisher>();
builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
builder.Services.Configure<FirebaseOptions>(config.GetSection("Push:Firebase"));
var firebaseCredentials = config["Push:Firebase:CredentialsFile"];
if (!string.IsNullOrWhiteSpace(firebaseCredentials) && File.Exists(firebaseCredentials))
{
    FirebaseAdmin.FirebaseApp.Create(new FirebaseAdmin.AppOptions
    {
        Credential = Google.Apis.Auth.OAuth2.CredentialFactory.FromFile<Google.Apis.Auth.OAuth2.ServiceAccountCredential>(firebaseCredentials).ToGoogleCredential(),
    });
    builder.Services.AddSingleton<IPushSender, FcmPushSender>();
}
else
{
    builder.Services.AddSingleton<IPushSender, LoggingPushSender>();
}
builder.Services.AddSingleton<FileLinkSigner>();
builder.Services.AddSingleton<CreoSpace.Api.Endpoints.ReportLinkSigner>();
builder.Services.AddSingleton<PresenceTracker>();
builder.Services.AddSingleton<IFileStorage, LocalFileStorage>();
builder.Services.AddExceptionHandler<DomainExceptionHandler>();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
builder.Services.AddProblemDetails();

// ---- Authentication (JWT bearer; SignalR passes the token as ?access_token=)
var jwt = config.GetSection(JwtOptions.Section).Get<JwtOptions>() ?? new JwtOptions();
if (Encoding.UTF8.GetByteCount(jwt.SigningKey) < 32)
    throw new InvalidOperationException("Jwt:SigningKey must be set to at least 32 bytes (use the Jwt__SigningKey environment variable).");

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false;
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)),
            ValidateIssuerSigningKey = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = "name",
        };
        o.Events = new JwtBearerEvents
        {
            OnMessageReceived = ctx =>
            {
                var token = ctx.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(token) && ctx.HttpContext.Request.Path.StartsWithSegments("/hubs")) ctx.Token = token;
                return Task.CompletedTask;
            },
            // Deactivation and tier changes apply immediately, not when the access token expires.
            OnTokenValidated = async ctx =>
            {
                var p = ctx.Principal!;
                if (!Guid.TryParse(p.FindFirst(CreoSpace.Application.Identity.CreoClaims.Member)?.Value, out var memberId) ||
                    !Guid.TryParse(p.FindFirst(CreoSpace.Application.Identity.CreoClaims.Organisation)?.Value, out var orgId))
                    return; // tokens without a workspace (none are issued today) fall through to normal checks
                // Separate scope: the request's own ActorContext must not be resolved before the user is set.
                await using var scope = ctx.HttpContext.RequestServices.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
                var access = await scope.ServiceProvider.GetRequiredService<CreoSpace.Application.Common.MemberAccessCache>()
                    .GetAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), memberId, orgId, ctx.HttpContext.RequestAborted);
                if (access is null || !access.IsActive || ((int)access.Tier).ToString() != p.FindFirst(CreoSpace.Application.Identity.CreoClaims.Tier)?.Value)
                    ctx.Fail("Access to this workspace has changed. Sign in again.");
            },
        };
    });
builder.Services.AddAuthorization();

// ---- Rate limiting: strict on auth endpoints, generous elsewhere.
// Data-protection keys sign password-reset / email-confirmation tokens and anti-forgery cookies. Keep them on a
// volume so links and forms stay valid across container restarts and redeploys.
var dpKeys = config["DataProtection:KeysPath"];
var dp = builder.Services.AddDataProtection().SetApplicationName("CreoSpace");
if (!string.IsNullOrWhiteSpace(dpKeys)) dp.PersistKeysToFileSystem(new DirectoryInfo(dpKeys));

// App updates: served from a folder that UpdateSyncService keeps in step with the latest GitHub release.
builder.Services.Configure<UpdateOptions>(config.GetSection("Updates"));
builder.Services.AddHttpClient(UpdateSyncService.HttpClientName, c => c.Timeout = TimeSpan.FromMinutes(15));
builder.Services.AddSingleton<UpdateSyncService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<UpdateSyncService>());

builder.Services.AddAntiforgery(o => { o.Cookie.Name = "creo.af"; o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest; o.Cookie.SameSite = SameSiteMode.Strict; });

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(AuthEndpoints.RateLimitPolicy, http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = config.GetValue("RateLimits:AuthPerMinute", 20), Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy(AuthEndpointsRateLimit.Downloads, http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 600, Window = TimeSpan.FromMinutes(1) }));
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http => RateLimitPartition.GetTokenBucketLimiter(
        http.User.FindFirst("sub")?.Value ?? http.Connection.RemoteIpAddress?.ToString() ?? "anon",
        _ => new TokenBucketRateLimiterOptions { TokenLimit = 300, TokensPerPeriod = 150, ReplenishmentPeriod = TimeSpan.FromSeconds(10), QueueLimit = 0 }));
});

// ---- GraphQL (Hot Chocolate)
builder.Services
    .AddGraphQLServer()
    .AddAuthorization()
    .AddQueryType(d => d.Name(OperationTypeNames.Query).Authorize())
    .AddMutationType(d => d.Name(OperationTypeNames.Mutation).Authorize())
    .AddTypeExtension<Queries>()
    .AddTypeExtension<Mutations>()
    .AddType<TaskObjectType>()
    .AddType<MemberObjectType>()
    .AddType<ClientObjectType>()
    .AddType<ShootObjectType>()
    .AddType<OrganisationObjectType>()
    .AddProjections()
    .AddFiltering()
    .AddSorting()
    .AddErrorFilter<DomainErrorFilter>()
    .AddMaxExecutionDepthRule(12)
    .ModifyCostOptions(o =>
    {
        o.MaxFieldCost = 20_000;
        o.MaxTypeCost = 20_000;
        o.EnforceCostLimits = true;
    })
    .ModifyPagingOptions(o =>
    {
        o.DefaultPageSize = 30;
        o.MaxPageSize = 500;
        o.IncludeTotalCount = true;
    })
    .ModifyRequestOptions(o => o.IncludeExceptionDetails = builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing"))
    .DisableIntrospection(!builder.Environment.IsDevelopment() && !config.GetValue("GraphQL:AllowIntrospection", false));

// ---- Real-time
builder.Services.AddSignalR(o => o.MaximumReceiveMessageSize = 64 * 1024);

// ---- Background jobs (Quartz.NET, in-memory store; jobs are idempotent so a restart is safe)
builder.Services.AddQuartz(q =>
{
    q.ScheduleJob<DeadlineSweepJob>(t => t.WithIdentity("deadline-sweep").StartNow().WithSimpleSchedule(s => s.WithIntervalInHours(1).RepeatForever()));
    q.ScheduleJob<RecurringTaskJob>(t => t.WithIdentity("recurring-tasks").WithCronSchedule("0 30 0 * * ?"));
    q.ScheduleJob<SprintSnapshotJob>(t => t.WithIdentity("sprint-snapshots").WithCronSchedule("0 45 23 * * ?"));
    q.ScheduleJob<StageSnapshotJob>(t => t.WithIdentity("stage-snapshots").WithCronSchedule("0 50 23 * * ?"));
    q.ScheduleJob<PurgeDeletedFilesJob>(t => t.WithIdentity("purge-deleted-files").WithCronSchedule("0 15 3 * * ?"));
});
if (config.GetValue("Jobs:Enabled", true)) builder.Services.AddQuartzHostedService(o => o.WaitForJobsToComplete = true);

builder.Services.AddHealthChecks().AddDbContextCheck<AppDbContext>("database");

var app = builder.Build();

if (config.GetValue("Database:MigrateOnStartup", false))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
}

// Behind a reverse proxy (Caddy / Nginx) every request arrives from the proxy's address. Trust its X-Forwarded-For /
// X-Forwarded-Proto so sign-in rate limits, audit IPs and https links use the real client. Enable only when the API
// port is reachable solely through the proxy (docker-compose binds it to 127.0.0.1).
if (config.GetValue("ReverseProxy:TrustForwardedHeaders", false))
{
    var fwd = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto, ForwardLimit = 1 };
    fwd.KnownIPNetworks.Clear();
    fwd.KnownProxies.Clear();
    app.UseForwardedHeaders(fwd);
}
app.UseExceptionHandler();
if (!app.Environment.IsDevelopment()) app.UseHsts();
// Security headers. The API serves JSON, files and three small HTML pages; none of it should be framed or sniffed.
app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h.XContentTypeOptions = "nosniff";
    h.XFrameOptions = "DENY";
    h["Referrer-Policy"] = "no-referrer";
    h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    var path = ctx.Request.Path;
    if (path.StartsWithSegments("/accept-invite") || path.StartsWithSegments("/reset-password") || path.StartsWithSegments("/confirm-email") || path.StartsWithSegments("/download"))
        h.ContentSecurityPolicy = CreoSpace.Api.Endpoints.ServerPage.Csp;
    else if (!(app.Environment.IsDevelopment() && path.StartsWithSegments("/graphql")))
        h.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'; sandbox"; // includes uploaded files opened in a browser
    await next();
});
app.UseAuthentication();
// A bearer token that was sent but rejected (expired, revoked, member deactivated or tier changed) is a 401 everywhere,
// GraphQL included, so the app refreshes or signs out instead of acting as an anonymous user.
app.Use(async (ctx, next) =>
{
    if (ctx.User.Identity?.IsAuthenticated != true &&
        ctx.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
    {
        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
        ctx.Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
        return;
    }
    await next();
});
// After authentication, so the per-person limit is keyed by the signed-in user rather than one shared proxy IP.
app.UseRateLimiter();
app.UseAuthorization();

app.MapHealthChecks("/health");
app.MapGet("/", () => Results.Ok(new { name = "CREO SPACE API", status = "ok" }));
app.MapAuthEndpoints(config);
app.MapFileEndpoints();
app.MapReportEndpoints();
app.MapInvitePage();
app.MapAccountPages();
app.MapAppUpdates();
app.MapGraphQL("/graphql").WithOptions(new GraphQLServerOptions { Tool = { Enable = app.Environment.IsDevelopment() } });
app.MapHub<RealtimeHub>("/hubs/realtime");

await app.RunWithGraphQLCommandsAsync(args);

public partial class Program;
