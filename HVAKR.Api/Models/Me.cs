namespace HVAKR.Api.Models;

public class MeResponse
{
    public MeUser? User { get; set; }
    public List<MeOrganization> Organizations { get; set; } = [];
    public MePlan? Plan { get; set; }

    public bool CanWriteProjects =>
        (Plan?.ApiAccess ?? true) &&
        (!string.IsNullOrWhiteSpace(Plan?.License) || !string.IsNullOrWhiteSpace(User?.License));

    public string? WriteAccessNotice => CanWriteProjects ? null : Plan?.ApiAccess == false
        ? "Your plan does not include API access, so you can't create or update HVAKR projects from Revit."
        : "You need an active HVAKR seat to create or update projects, but you can still import loads and airflows.";

    public string? OrganizationSummary
    {
        get
        {
            var names = Organizations
                .Select(org => string.IsNullOrWhiteSpace(org.Name) ? org.Domain : org.Name)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name?.Trim());
            var summary = string.Join(", ", names);
            return summary.Length > 0 ? summary : null;
        }
    }
}

public class MeUser
{
    public string Id { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? License { get; set; }
}

public class MeOrganization
{
    public string Id { get; set; } = string.Empty;
    public string? Name { get; set; }
    public string? Domain { get; set; }
    public int Role { get; set; }
}

public class MePlan
{
    public string? License { get; set; }
    public bool ApiAccess { get; set; }
}
