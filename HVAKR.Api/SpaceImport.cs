using HVAKR.Api.Models;

namespace HVAKR.Api;

/// <summary>The MEP space design parameters the import writes.</summary>
public enum SpaceParameter
{
    CoolingLoad,
    HeatingLoad,
    SupplyAirflow,
    ReturnAirflow,
    ExhaustAirflow,
}

/// <summary>Why HVAKR has no value to import for one parameter of a Revit space.</summary>
public enum ValueSkip
{
    /// <summary>HVAKR flags the load, or the load an airflow depends on, as incomplete.</summary>
    IncompleteLoad,

    /// <summary>The Revit space is split in HVAKR and only some of its parts have a result.</summary>
    PartialSplit,
}

/// <summary>Calculated results for one Revit space. A null value leaves the Revit parameter as it is.</summary>
public sealed record SpaceResults(
    double? CoolingLoadBtuh, double? HeatingLoadBtuh, double? SupplyCfm, double? ReturnCfm, double? ExhaustCfm)
{
    public static readonly SpaceResults None = new(null, null, null, null, null);

    public double? Get(SpaceParameter parameter) => parameter switch
    {
        SpaceParameter.CoolingLoad => CoolingLoadBtuh,
        SpaceParameter.HeatingLoad => HeatingLoadBtuh,
        SpaceParameter.SupplyAirflow => SupplyCfm,
        SpaceParameter.ReturnAirflow => ReturnCfm,
        SpaceParameter.ExhaustAirflow => ExhaustCfm,
        _ => throw new ArgumentOutOfRangeException(nameof(parameter), parameter, null),
    };
}

/// <summary>What HVAKR has for one Revit space.</summary>
/// <param name="HvakrSpaceIds">The HVAKR spaces linked to the Revit space. More than one means it is split in HVAKR.</param>
/// <param name="Results">The values to import, added together over the parts of a split space.</param>
/// <param name="Skipped">The parameters with no value to import, and why.</param>
public sealed record LinkedRevitSpace(
    IReadOnlyList<string> HvakrSpaceIds, SpaceResults Results, IReadOnlyDictionary<SpaceParameter, ValueSkip> Skipped);

public sealed record SpaceImportData(
    IReadOnlyDictionary<string, LinkedRevitSpace> SpacesByRevitId,
    int UnlinkedSpaceCount,
    int UncalculatedSpaceCount,
    int CalculationErrorCount,
    int PartialSpaceCount = 0,
    int IncompleteLoadSpaceCount = 0,
    bool HasLoadInputErrors = false)
{
    public static readonly SpaceParameter[] Parameters = Enum.GetValues<SpaceParameter>();

    // While one of these fails, HVAKR can't check any load for completeness.
    private static readonly string[] LoadInputChecks =
    [
        "weatherStationSelected", "buildingTypeSelected", "spacesDefined", "wallTypesComplete",
        "roofTypesComplete", "slabTypesComplete", "doorTypesComplete", "windowTypesComplete",
        "spaceTypeAssigned", "spaceTypeSetpoints", "spaceTypeHumidity",
    ];

    /// <summary>
    /// Matches HVAKR spaces to Revit elements by <c>revitId</c>. Several HVAKR spaces can share one
    /// (a Revit space split in HVAKR), so their results are added together. A value that only some
    /// of them have is left out, because their subtotal would replace the whole Revit space's value.
    /// A load HVAKR flags as incomplete (a component failed and counts as zero) is left out too, along
    /// with the supply and return airflows that depend on it. Errors in inputs that can't be traced to
    /// a space, such as an incomplete wall type, only add a warning.
    /// </summary>
    public static SpaceImportData Create(ProjectSpacesResponse project, CalculationsResponse calculations)
    {
        var loads = calculations.Loads ?? new();
        var airflows = calculations.Airflows ?? new();
        var linked = project.Spaces.Where(space => !string.IsNullOrWhiteSpace(space.Value.RevitId)).ToList();
        var incompleteCooling = new HashSet<string>();
        var incompleteHeating = new HashSet<string>();
        foreach (var finding in calculations.Findings)
        {
            if (finding.EntityId is not { } entityId) continue;
            var spacesOfType = project.Spaces.Where(s => s.Value.SpaceTypeId == entityId).Select(s => s.Key);
            switch (finding.Check)
            {
                case "coolingLoadComplete":
                    incompleteCooling.Add(entityId);
                    break;
                case "heatingLoadComplete":
                    incompleteHeating.Add(entityId);
                    break;
                case "spaceTypeAssigned":
                    incompleteCooling.Add(entityId);
                    incompleteHeating.Add(entityId);
                    break;
                case "spaceTypeSetpoints" when finding.Field == "heatingTemp":
                    incompleteHeating.UnionWith(spacesOfType);
                    break;
                case "spaceTypeSetpoints" or "spaceTypeHumidity":
                    incompleteCooling.UnionWith(spacesOfType);
                    break;
            }
        }

        bool IsIncomplete(string id, SpaceParameter parameter) => parameter switch
        {
            SpaceParameter.CoolingLoad => incompleteCooling.Contains(id),
            SpaceParameter.HeatingLoad => incompleteHeating.Contains(id),
            SpaceParameter.SupplyAirflow or SpaceParameter.ReturnAirflow => incompleteCooling.Contains(id) || incompleteHeating.Contains(id),
            _ => false,
        };

        var spaces = new Dictionary<string, LinkedRevitSpace>();
        var uncalculated = 0;
        var partial = 0;
        var incomplete = 0;

        foreach (var group in linked.GroupBy(space => space.Value.RevitId!, space => space.Key))
        {
            var ids = group.ToList();
            var parts = ids.Select(id =>
            {
                var cooling = loads.Spaces.GetValueOrDefault(id)?.Cooling?.Peak.WithPlenum.Loads.Total;
                var heating = loads.SpaceHeatingLoads.GetValueOrDefault(id)?.Total;
                var design = airflows.Spaces.GetValueOrDefault(id)?.Max.Design;
                // HVAKR reports all-zero airflows for a space it has nothing to calculate from.
                if (cooling is null && heating is null && design is { Supply: 0, Return: 0, Exhaust: 0 })
                    design = null;
                var results = new SpaceResults(cooling, heating, design?.Supply, design?.Return, design?.Exhaust);
                return (Id: id, Results: results);
            }).ToList();

            var isPartial = false;
            var skipped = new Dictionary<SpaceParameter, ValueSkip>();
            double? Total(SpaceParameter parameter)
            {
                var present = parts.Where(part => !IsIncomplete(part.Id, parameter))
                    .Select(part => part.Results.Get(parameter)).OfType<double>().ToList();
                if (present.Count == parts.Count) return present.Sum();
                isPartial |= present.Count > 0;
                if (parts.Any(part => IsIncomplete(part.Id, parameter)))
                    skipped[parameter] = ValueSkip.IncompleteLoad;
                else if (present.Count > 0)
                    skipped[parameter] = ValueSkip.PartialSplit;
                return null;
            }

            var result = new SpaceResults(Total(SpaceParameter.CoolingLoad), Total(SpaceParameter.HeatingLoad),
                Total(SpaceParameter.SupplyAirflow), Total(SpaceParameter.ReturnAirflow), Total(SpaceParameter.ExhaustAirflow));
            var isIncomplete = ids.Any(id => incompleteCooling.Contains(id) || incompleteHeating.Contains(id));
            if (isIncomplete) incomplete++;
            else if (isPartial) partial++;

            // Writing only zero airflows would erase values already in the model.
            var hasValues = result is not { CoolingLoadBtuh: null, HeatingLoadBtuh: null, SupplyCfm: null or 0, ReturnCfm: null or 0, ExhaustCfm: null or 0 };
            if (hasValues || skipped.Count > 0)
                spaces.Add(group.Key, new(ids, hasValues ? result : SpaceResults.None, skipped));
            else if (!isPartial && !isIncomplete)
                uncalculated++;
        }

        return new(spaces, project.Spaces.Count - linked.Count, uncalculated, calculations.Errors.Count, partial, incomplete,
            calculations.Findings.Any(f => LoadInputChecks.Contains(f.Check)));
    }

    /// <summary>What the import leaves out for the project as a whole, one line each.</summary>
    /// <param name="notInModelCount">Linked spaces whose revitId is not an MEP space of the open model.</param>
    public IReadOnlyList<string> Notes(int notInModelCount)
    {
        var lines = new List<string>();
        if (SpacesByRevitId.Count == 0 && UncalculatedSpaceCount == 0)
            lines.Add("No spaces in this HVAKR project are linked to Revit. Send this model to HVAKR first.");
        else if (UnlinkedSpaceCount > 0)
            lines.Add($"Not linked to Revit: {Count(UnlinkedSpaceCount, "HVAKR space")}.");
        if (notInModelCount > 0)
            lines.Add($"No MEP space in this model for {Count(notInModelCount, "linked space")}. Rooms and linked-model spaces can't be written.");
        if (UncalculatedSpaceCount > 0)
            lines.Add($"No calculated results yet for {Count(UncalculatedSpaceCount, "space")}.");
        if (PartialSpaceCount > 0)
            lines.Add($"Kept existing values on {Count(PartialSpaceCount, "space")} split in HVAKR, where not every part has results.");
        if (IncompleteLoadSpaceCount > 0)
            lines.Add($"Skipped incomplete HVAKR loads and their airflows on {Count(IncompleteLoadSpaceCount, "space")}.");
        if (HasLoadInputErrors)
            lines.Add("HVAKR has errors in its load inputs, so some loads may be incomplete. Check Diagnostics in HVAKR.");
        if (CalculationErrorCount > 0)
            lines.Add($"HVAKR reported {Count(CalculationErrorCount, "calculation error")}. Check the project before using these values.");
        return lines;
    }

    internal static string Count(int count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";
}
