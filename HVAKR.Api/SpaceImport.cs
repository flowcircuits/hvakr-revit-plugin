using HVAKR.Api.Models;

namespace HVAKR.Api;

/// <summary>Calculated results for one Revit space. A null value leaves the Revit parameter as it is.</summary>
public sealed record SpaceResults(
    double? CoolingLoadBtuh, double? HeatingLoadBtuh, double? SupplyCfm, double? ReturnCfm, double? ExhaustCfm);

public sealed record SpaceImportData(
    IReadOnlyDictionary<string, SpaceResults> ResultsByRevitId,
    int UnlinkedSpaceCount,
    int UncalculatedSpaceCount,
    int CalculationErrorCount)
{
    /// <summary>
    /// Matches HVAKR spaces to Revit elements by <c>revitId</c>. Several HVAKR spaces can share one
    /// (a Revit space split in HVAKR), so their results are added together.
    /// </summary>
    public static SpaceImportData Create(ProjectSpacesResponse project, CalculationsResponse calculations)
    {
        var loads = calculations.Loads ?? new();
        var airflows = calculations.Airflows ?? new();
        var linked = project.Spaces.Where(space => !string.IsNullOrWhiteSpace(space.Value.RevitId)).ToList();
        var results = new Dictionary<string, SpaceResults>();
        var uncalculated = 0;

        foreach (var group in linked.GroupBy(space => space.Value.RevitId!, space => space.Key))
        {
            var cooling = Sum(group.Select(id => loads.Spaces.GetValueOrDefault(id)?.Cooling?.Peak.WithPlenum.Loads.Total));
            var heating = Sum(group.Select(id => loads.SpaceHeatingLoads.GetValueOrDefault(id)?.Total));
            var design = group.Select(id => airflows.Spaces.GetValueOrDefault(id)?.Max.Design).ToList();
            var result = new SpaceResults(cooling, heating,
                Sum(design.Select(d => d?.Supply)), Sum(design.Select(d => d?.Return)), Sum(design.Select(d => d?.Exhaust)));

            // HVAKR reports all-zero airflows for a space it has nothing to calculate from.
            // Writing those would erase values already in the model.
            if (cooling is null && heating is null && result is { SupplyCfm: null or 0, ReturnCfm: null or 0, ExhaustCfm: null or 0 })
                uncalculated++;
            else
                results.Add(group.Key, result);
        }

        return new(results, project.Spaces.Count - linked.Count, uncalculated, calculations.Errors.Count);
    }

    private static double? Sum(IEnumerable<double?> values)
    {
        var present = values.OfType<double>().ToList();
        return present.Count > 0 ? present.Sum() : null;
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

        if (ResultsByRevitId.Count == 0 && UncalculatedSpaceCount == 0)
            lines.Add("No spaces in this HVAKR project are linked to Revit. Send this model to HVAKR first.");
        else if (UnlinkedSpaceCount > 0)
            lines.Add($"Not linked to Revit: {Spaces(UnlinkedSpaceCount, "HVAKR space")}.");
        if (notInModelCount > 0)
            lines.Add($"No MEP space in this model for {Spaces(notInModelCount, "linked space")}. Rooms and linked-model spaces can't be written.");
        if (UncalculatedSpaceCount > 0)
            lines.Add($"No calculated results yet for {Spaces(UncalculatedSpaceCount, "space")}.");
        lines.AddRange(rejected.Select(parameter =>
            $"Revit didn't accept {parameter.Key} on {Spaces(parameter.Value, "space")}."));
        if (CalculationErrorCount > 0)
            lines.Add($"HVAKR reported {CalculationErrorCount} calculation error{(CalculationErrorCount == 1 ? "" : "s")}. Check the project before using these values.");

        var isComplete = updatedCount > 0 && notInModelCount == 0 && UncalculatedSpaceCount == 0
            && rejected.Count == 0 && CalculationErrorCount == 0;
        return (isComplete, string.Join("\n", lines));
    }

    private static string Spaces(int count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";
}
