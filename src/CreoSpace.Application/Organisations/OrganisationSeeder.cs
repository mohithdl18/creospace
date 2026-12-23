using CreoSpace.Data;
using CreoSpace.Domain.Organisations;

namespace CreoSpace.Application.Organisations;

/// <summary>Gives every new workspace its default departments (used as roles on the Team screen).</summary>
public sealed class OrganisationSeeder(AppDbContext db)
{
    public async Task SeedAsync(Guid organisationId, CancellationToken ct)
    {
        using var _ = db.Actor.RunAsSystem(organisationId);
        foreach (var d in Department.Defaults) db.Departments.Add(new Department { Name = d });
        await db.SaveChangesAsync(ct);
    }
}
