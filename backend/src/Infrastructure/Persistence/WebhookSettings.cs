namespace Infrastructure.Persistence;

internal sealed class WebhookSettings
{
    public const int SingletonId = 1;
    public int Id { get; init; } = SingletonId;
    public bool HasOverride { get; set; }
    public string? TargetUrl { get; set; }
}
