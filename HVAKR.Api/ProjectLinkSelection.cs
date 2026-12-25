namespace HVAKR.Api;

public enum ProjectLinkState
{
    Unlinked,
    Linked,
    Missing,
}

public static class ProjectLinkSelection
{
    public static string? Normalize(string? projectId) =>
        string.IsNullOrWhiteSpace(projectId) ? null : projectId.Trim();

    public static (ProjectLinkState State, string? SelectedProjectId) Resolve(
        string? linkedProjectId, IEnumerable<string> availableProjectIds, string? currentSelectedProjectId)
    {
        var available = availableProjectIds.ToList();
        var linked = Normalize(linkedProjectId);
        if (linked is null)
            return (ProjectLinkState.Unlinked, Fallback());
        if (available.Contains(linked))
            return (ProjectLinkState.Linked, linked);
        return (ProjectLinkState.Missing, Fallback());

        string? Fallback() => currentSelectedProjectId is not null && available.Contains(currentSelectedProjectId)
            ? currentSelectedProjectId
            : available.FirstOrDefault();
    }
}
