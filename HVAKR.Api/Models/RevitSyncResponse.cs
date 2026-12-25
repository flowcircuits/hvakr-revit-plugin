using Newtonsoft.Json;

namespace HVAKR.Api.Models;

public sealed class RevitCreateResponse
{
    [JsonRequired]
    public string Id { get; init; } = string.Empty;
    public List<RevitSkippedSpace> SkippedRevitSpaces { get; init; } = [];
}

public sealed class RevitSyncResponse
{
    [JsonRequired]
    public string Id { get; init; } = string.Empty;
    [JsonRequired]
    public RevitSyncChanges Changes { get; init; } = new();
    [JsonRequired]
    public List<RevitSkippedSpace> SkippedRevitSpaces { get; init; } = [];

    public bool HasChanges =>
        Changes.Spaces.Created.Count > 0 || Changes.Spaces.Updated.Count > 0 || DeletesSpaces ||
        Changes.Levels.Created.Count > 0 || Changes.Levels.Updated.Count > 0 || Changes.Levels.Deleted.Count > 0;

    public bool DeletesSpaces => Changes.Spaces.Deleted.Count > 0;
}

public sealed class RevitSyncChanges
{
    [JsonRequired]
    public RevitSpaceChanges Spaces { get; init; } = new();
    [JsonRequired]
    public RevitLevelChanges Levels { get; init; } = new();
}

public sealed class RevitSpaceChanges
{
    [JsonRequired]
    public List<RevitCreatedSpace> Created { get; init; } = [];
    [JsonRequired]
    public List<RevitUpdatedSpace> Updated { get; init; } = [];
    [JsonRequired]
    public List<RevitDeletedSpace> Deleted { get; init; } = [];
}

public sealed class RevitCreatedSpace
{
    public RevitSyncSpace After { get; init; } = new();
}

public sealed class RevitUpdatedSpace
{
    public string Id { get; init; } = string.Empty;
    public RevitSyncSpace Before { get; init; } = new();
    public RevitSyncSpace After { get; init; } = new();
}

public sealed class RevitDeletedSpace
{
    [JsonRequired]
    public string Id { get; init; } = string.Empty;
    [JsonRequired]
    public RevitSyncSpace Before { get; init; } = new();
}

public sealed class RevitSyncSpace
{
    public string? RevitId { get; init; }
    public string? Name { get; init; }
    public string? Number { get; init; }
    public int Level { get; init; }
    public double Area { get; init; }
    public double? SlabHeight { get; init; }
    public double? CeilingHeight { get; init; }
}

public sealed class RevitLevelChanges
{
    [JsonRequired]
    public List<RevitCreatedLevel> Created { get; init; } = [];
    [JsonRequired]
    public List<RevitUpdatedLevel> Updated { get; init; } = [];
    [JsonRequired]
    public List<RevitDeletedLevel> Deleted { get; init; } = [];
}

public sealed class RevitCreatedLevel
{
    public int Level { get; init; }
    public RevitSyncLevel After { get; init; } = new();
}

public sealed class RevitUpdatedLevel
{
    public int Level { get; init; }
    public RevitSyncLevel Before { get; init; } = new();
    public RevitSyncLevel After { get; init; } = new();
}

public sealed class RevitDeletedLevel
{
    public int Level { get; init; }
    public RevitSyncLevel Before { get; init; } = new();
}

public sealed class RevitSyncLevel
{
    public string? Name { get; init; }
    public string? RevitId { get; init; }
    public double SiteRelativeElevation { get; init; }
}

public sealed class RevitSkippedSpace
{
    public string UniqueId { get; init; } = string.Empty;
    public string? Name { get; init; }
    public string? Number { get; init; }
    public string Reason { get; init; } = string.Empty;
}

public static class RevitSyncFormatting
{
    public static string FormatSpaceLabel(string? number, string? name)
    {
        if (string.IsNullOrWhiteSpace(number))
        {
            return string.IsNullOrWhiteSpace(name) ? "Unnamed space" : name;
        }

        return string.IsNullOrWhiteSpace(name) ? number : $"{number} — {name}";
    }
}
