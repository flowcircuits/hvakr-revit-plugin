using HVAKR.Api.Models;

namespace HVAKR.Api;

/// <summary>Calculated results for one Revit space. A null value leaves the Revit parameter as it is.</summary>
public sealed record SpaceResults(
    double? CoolingLoadBtuh, double? HeatingLoadBtuh, double? SupplyCfm, double? ReturnCfm, double? ExhaustCfm);

public sealed record SpaceImportData(
    IReadOnlyDictionary<string, SpaceResults> ResultsByRevitId,
    int UnlinkedSpaceCount,
    int UncalculatedSpaceCount,
    int CalculationErrorCount,
    int PartialSpaceCount = 0,
    int IncompleteLoadSpaceCount = 0,
    bool HasLoadInputErrors = false)
{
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
        var results = new Dictionary<string, SpaceResults>();
        var uncalculated = 0;
        var partial = 0;
        var incomplete = 0;

        foreach (var group in linked.GroupBy(space => space.Value.RevitId!, space => space.Key))
        {
            var parts = group.Select(id =>
            {
                var cooling = loads.Spaces.GetValueOrDefault(id)?.Cooling?.Peak.WithPlenum.Loads.Total;
                var heating = loads.SpaceHeatingLoads.GetValueOrDefault(id)?.Total;
                var design = airflows.Spaces.GetValueOrDefault(id)?.Max.Design;
                // HVAKR reports all-zero airflows for a space it has nothing to calculate from.
                if (cooling is null && heating is null && design is { Supply: 0, Return: 0, Exhaust: 0 })
                    design = null;
                var exhaust = design?.Exhaust;
                if (incompleteCooling.Contains(id)) cooling = null;
                if (incompleteHeating.Contains(id)) heating = null;
                if (incompleteCooling.Contains(id) || incompleteHeating.Contains(id)) design = null;
                return new SpaceResults(cooling, heating, design?.Supply, design?.Return, exhaust);
            }).ToList();
            var isPartial = false;
            double? Total(Func<SpaceResults, double?> value)
            {
                var present = parts.Select(value).OfType<double>().ToList();
                if (present.Count == parts.Count) return present.Sum();
                isPartial |= present.Count > 0;
                return null;
            }

            var result = new SpaceResults(Total(p => p.CoolingLoadBtuh), Total(p => p.HeatingLoadBtuh),
                Total(p => p.SupplyCfm), Total(p => p.ReturnCfm), Total(p => p.ExhaustCfm));
            var isIncomplete = group.Any(id => incompleteCooling.Contains(id) || incompleteHeating.Contains(id));
            if (isIncomplete) incomplete++;
            else if (isPartial) partial++;

            // Writing only zero airflows would erase values already in the model.
            if (result is not { CoolingLoadBtuh: null, HeatingLoadBtuh: null, SupplyCfm: null or 0, ReturnCfm: null or 0, ExhaustCfm: null or 0 })
                results.Add(group.Key, result);
            else if (!isPartial && !isIncomplete)
                uncalculated++;
        }

        return new(results, project.Spaces.Count - linked.Count, uncalculated, calculations.Errors.Count, partial, incomplete,
            calculations.Findings.Any(f => LoadInputChecks.Contains(f.Check)));
    }

    /// <summary>The pane message for an import that wrote <paramref name="updatedCount"/> Revit spaces.</summary>
    /// <param name="updatedCount">Revit spaces that received at least one value.</param>
    /// <param name="notInModelCount">Results whose revitId is not an MEP space of the open model.</param>
    /// <param name="rejected">Parameter name and the number of spaces where Revit did not accept a value.</param>
    public (bool IsComplete, string Message) Describe(
        int updatedCount, int notInModelCount, IReadOnlyDictionary<string, int> rejected)
    {
        var lines = new List<string>
        {
            updatedCount > 0
                ? $"Imported loads and airflows into {Spaces(updatedCount, "MEP space")}. Use Undo in Revit to revert."
                : "Nothing was imported.",
        };

        if (ResultsByRevitId.Count == 0 && UncalculatedSpaceCount == 0 && PartialSpaceCount == 0 && IncompleteLoadSpaceCount == 0)
            lines.Add("No spaces in this HVAKR project are linked to Revit. Send this model to HVAKR first.");
        else if (UnlinkedSpaceCount > 0)
            lines.Add($"Not linked to Revit: {Spaces(UnlinkedSpaceCount, "HVAKR space")}.");
        if (notInModelCount > 0)
            lines.Add($"No MEP space in this model for {Spaces(notInModelCount, "linked space")}. Rooms and linked-model spaces can't be written.");
        if (UncalculatedSpaceCount > 0)
            lines.Add($"No calculated results yet for {Spaces(UncalculatedSpaceCount, "space")}.");
        if (PartialSpaceCount > 0)
            lines.Add($"Kept existing values on {Spaces(PartialSpaceCount, "space")} split in HVAKR, where not every part has results.");
        if (IncompleteLoadSpaceCount > 0)
            lines.Add($"Skipped incomplete HVAKR loads and their airflows on {Spaces(IncompleteLoadSpaceCount, "space")}.");
        if (HasLoadInputErrors)
            lines.Add("HVAKR has errors in its load inputs, so some loads may be incomplete. Check Diagnostics in HVAKR.");
        lines.AddRange(rejected.Select(parameter =>
            $"Revit didn't accept {parameter.Key} on {Spaces(parameter.Value, "space")}."));
        if (CalculationErrorCount > 0)
            lines.Add($"HVAKR reported {CalculationErrorCount} calculation error{(CalculationErrorCount == 1 ? "" : "s")}. Check the project before using these values.");

        var isComplete = updatedCount > 0 && notInModelCount == 0 && UncalculatedSpaceCount == 0
            && PartialSpaceCount == 0 && IncompleteLoadSpaceCount == 0 && !HasLoadInputErrors && rejected.Count == 0 && CalculationErrorCount == 0;
        return (isComplete, string.Join("\n", lines));
    }

    private static string Spaces(int count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";
}
