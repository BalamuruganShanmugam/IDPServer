namespace BoldIdp.Application.Reviews;

/// <summary>Marks a registered review dependency as a Phase 1 placeholder, so startup and health checks can report it.</summary>
public interface IPlaceholderReviewDependency
{
    string Name { get; }

    string Description { get; }
}
