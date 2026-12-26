using Newtonsoft.Json.Linq;

namespace HVAKR.Api.Models;

public class ProjectListResponse
{
    public List<ProjectSummary> Projects { get; set; } = [];
    public bool HasMore { get; set; }
    public string? NextCursor { get; set; }
}

public class ProjectSummary
{
    public string Id { get; set; } = string.Empty;
    public string? Name { get; set; }
    public string? Number { get; set; }
    public string? Address { get; set; }
    public string? Status { get; set; }
    public string? ProjectType { get; set; }
    public double? Timestamp { get; set; }
    public double? LastOpenTime { get; set; }
    public string? OrganizationName { get; set; }
    public JToken? Organization { get; set; }
    public string? FolderName { get; set; }
    public string? FolderPath { get; set; }
    public JToken? Folder { get; set; }

    public string? ContextLabel
    {
        get
        {
            var org = FirstLabel(OrganizationName, ReadLabel(Organization, "name"));
            var folder = FirstLabel(FolderPath, ReadLabel(Folder, "path"), FolderName, ReadLabel(Folder, "name"));
            return org is not null && folder is not null ? $"{org} / {folder}" : org ?? folder;
        }
    }

    private static string? FirstLabel(params string?[] labels) =>
        labels.FirstOrDefault(label => !string.IsNullOrWhiteSpace(label))?.Trim();

    private static string? ReadLabel(JToken? token, string property)
    {
        var label = token is JObject obj ? obj.GetValue(property, StringComparison.OrdinalIgnoreCase) : token;
        return label?.Type == JTokenType.String ? label.Value<string>() : null;
    }

    // Matches ProjectStatuses.ARCHIVED in @hvakr/common.
    public bool IsArchived => Status == "archived";
}
