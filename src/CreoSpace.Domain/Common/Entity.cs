namespace CreoSpace.Domain.Common;

/// <summary>Base for every persisted record. Ids are time-ordered UUIDv7 so inserts stay index-friendly.</summary>
public abstract class Entity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
}

/// <summary>Every tenant-owned record carries its organisation id. The DbContext filters and stamps it.</summary>
public interface IOrganisationScoped
{
    Guid OrganisationId { get; set; }
}

public interface IAuditable
{
    DateTime CreatedAtUtc { get; set; }
    Guid? CreatedByUserId { get; set; }
    DateTime? UpdatedAtUtc { get; set; }
    Guid? UpdatedByUserId { get; set; }
}

public interface ISoftDeletable
{
    bool IsDeleted { get; set; }
    DateTime? DeletedAtUtc { get; set; }
}

/// <summary>Standard tenant entity: organisation-scoped, audited, soft-deletable and optimistically concurrent.</summary>
public abstract class OrgEntity : Entity, IOrganisationScoped, IAuditable, ISoftDeletable
{
    public Guid OrganisationId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public Guid? UpdatedByUserId { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAtUtc { get; set; }

    /// <summary>Optimistic concurrency token; incremented on every update by AppDbContext.</summary>
    public long Version { get; set; }
}

/// <summary>A business-rule violation. The API maps these to structured GraphQL errors.</summary>
public class DomainException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed class ForbiddenException(string message = "You do not have permission to perform this action.")
    : DomainException(ErrorCodes.Forbidden, message);

public sealed class NotFoundException(string entity, object id)
    : DomainException(ErrorCodes.NotFound, $"{entity} '{id}' was not found.");

public sealed class ValidationException(string message) : DomainException(ErrorCodes.Validation, message);

public sealed class ConflictException(string message) : DomainException(ErrorCodes.Conflict, message);

public static class ErrorCodes
{
    public const string Forbidden = "FORBIDDEN";
    public const string NotFound = "NOT_FOUND";
    public const string Validation = "VALIDATION";
    public const string Conflict = "CONFLICT";
    public const string ScheduleConflict = "SCHEDULE_CONFLICT";
    public const string InvalidTransition = "INVALID_TRANSITION";
    public const string WipLimit = "WIP_LIMIT";
}
