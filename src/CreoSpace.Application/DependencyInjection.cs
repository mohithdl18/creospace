using CreoSpace.Application.Automation;
using CreoSpace.Application.Clients;
using CreoSpace.Application.Common;
using CreoSpace.Application.Dashboard;
using CreoSpace.Application.Identity;
using CreoSpace.Application.Members;
using CreoSpace.Application.Notifications;
using CreoSpace.Application.Organisations;
using CreoSpace.Application.Projects;
using CreoSpace.Application.Reviews;
using CreoSpace.Application.Scheduling;
using CreoSpace.Application.Search;
using CreoSpace.Application.Tasks;
using CreoSpace.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CreoSpace.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddCreoSpaceCore(this IServiceCollection services, string connectionString)
    {
        services.TryAddScoped<ActorContext>();
        services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connectionString, npg => npg.EnableRetryOnFailure(3)));

        services.AddIdentityCore<AppUser>(o =>
            {
                o.User.RequireUniqueEmail = true;
                o.Password.RequiredLength = 10;
                o.Password.RequireNonAlphanumeric = false;
                o.Password.RequireUppercase = true;
                o.Password.RequireDigit = true;
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                o.Lockout.AllowedForNewUsers = true;
            })
            .AddEntityFrameworkStores<AppDbContext>()
            .AddDefaultTokenProviders();

        services.AddSingleton(TimeProvider.System);
        services.AddScoped<AccessGuard>();
        services.AddMemoryCache();
        services.AddSingleton<MemberAccessCache>();
        services.AddScoped<OrganisationSeeder>();
        services.AddScoped<AuthService>();
        services.AddScoped<NotificationService>();
        services.AddScoped<AutomationEngine>();
        services.AddScoped<ClientService>();
        services.AddScoped<ProjectService>();
        services.AddScoped<TaskService>();
        services.AddScoped<MemberService>();
        services.AddScoped<ShootService>();
        services.AddScoped<EditingService>();
        services.AddScoped<WorkloadService>();
        services.AddScoped<CalendarService>();
        services.AddScoped<ReviewService>();
        services.AddScoped<DashboardService>();
        services.AddScoped<SearchService>();
        services.AddScoped<SprintService>();
        services.AddScoped<ResourceService>();
        services.AddScoped<Files.FileService>();
        services.AddScoped<Reports.ReportService>();
        services.AddScoped<AutomationAdminService>();
        services.AddScoped<SavedViewService>();
        services.AddScoped<OrganisationService>();
        services.AddScoped<Workflows.WorkflowService>();
        return services;
    }
}
