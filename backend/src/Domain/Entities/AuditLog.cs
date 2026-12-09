using Domain.Enums;

namespace Domain.Entities;

public sealed class AuditLog(
    Guid? actorUserId, UserRole? actorRole, string action, string entityType, Guid entityId,
    string? beforeState, string? afterState, DateTimeOffset occurredAt)
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid? ActorUserId { get; private set; } = actorUserId;
    public UserRole? ActorRole { get; private set; } = actorRole;
    public string Action { get; private set; } = action;
    public string EntityType { get; private set; } = entityType;
    public Guid EntityId { get; private set; } = entityId;
    public string? BeforeState { get; private set; } = beforeState;
    public string? AfterState { get; private set; } = afterState;
    public DateTimeOffset OccurredAt { get; private set; } = occurredAt;
}
