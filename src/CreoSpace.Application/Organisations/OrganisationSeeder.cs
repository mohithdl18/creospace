using CreoSpace.Data;
using CreoSpace.Domain.Operations;
using CreoSpace.Domain.Organisations;
using CreoSpace.Domain.Tasks;
using CreoSpace.Domain.Workflows;

namespace CreoSpace.Application.Organisations;

/// <summary>Gives every new workspace sensible defaults: departments, task types, workflows and starter automations.</summary>
public sealed class OrganisationSeeder(AppDbContext db)
{
    public async Task SeedAsync(Guid organisationId, CancellationToken ct)
    {
        using var _ = db.Actor.RunAsSystem(organisationId);

        foreach (var d in Department.Defaults) db.Departments.Add(new Department { Name = d });
        foreach (var t in TaskType.Defaults) db.TaskTypes.Add(new TaskType { Name = t, IsSystem = true });

        db.Workflows.Add(WorkflowTemplates.Build("Video production", "Production", WorkflowTemplates.Production, isDefault: true));
        db.Workflows.Add(WorkflowTemplates.Build("Post-production", "Post-Production", WorkflowTemplates.PostProduction, isDefault: false));
        db.Workflows.Add(WorkflowTemplates.Build("Graphic design", "Graphic Design", WorkflowTemplates.Design, isDefault: false));

        db.AutomationRules.AddRange(
            new AutomationRule
            {
                Name = "Create editing task when a shoot is completed",
                Trigger = AutomationTrigger.ShootCompleted,
                Action = AutomationAction.CreateEditingTask,
                ActionParamsJson = """{"stageName":"Ready for Editing","taskType":"Video editing","deadlineDays":3}""",
            },
            new AutomationRule
            {
                Name = "Notify project manager when work enters review",
                Trigger = AutomationTrigger.TaskEnteredStage,
                ConditionsJson = """{"stageCategory":"Review"}""",
                Action = AutomationAction.NotifyProjectManager,
            },
            new AutomationRule
            {
                Name = "Notify assignee when a revision is requested",
                Trigger = AutomationTrigger.RevisionRequested,
                Action = AutomationAction.NotifyAssignee,
            },
            new AutomationRule
            {
                Name = "Complete parent when all subtasks are done",
                Trigger = AutomationTrigger.AllSubtasksCompleted,
                Action = AutomationAction.CompleteParentTask,
            });

        await db.SaveChangesAsync(ct);
    }
}
