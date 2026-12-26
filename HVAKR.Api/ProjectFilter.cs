using HVAKR.Api.Models;

namespace HVAKR.Api;

public static class ProjectFilter
{
    public static IEnumerable<ProjectSummary> Filter(IEnumerable<ProjectSummary> projects, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return projects;

        var term = query.Trim();
        return projects.Where(project =>
            Matches(project.Name) || Matches(project.Number) || Matches(project.Address) ||
            Matches(project.Id) || Matches(project.ContextLabel));

        bool Matches(string? value) => value?.Contains(term, StringComparison.OrdinalIgnoreCase) == true;
    }
}
