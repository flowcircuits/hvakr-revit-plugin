using System.Globalization;
using System.Text;

namespace HVAKR.Api;

/// <summary>One MEP space of the open Revit model, read before anything is written.</summary>
/// <param name="ElementId">The Revit element ID, shown only to tell apart spaces with the same label.</param>
/// <param name="LockedReason">Why none of the space's parameters can be written now, such as another user borrowing it.</param>
public sealed record ModelSpace(
    string Label, string ElementId, string? LockedReason, IReadOnlyDictionary<SpaceParameter, ModelParameter> Parameters);

/// <summary>One design parameter of a Revit MEP space.</summary>
/// <param name="Value">The current value in data units (BTU/h, cfm), or null when the parameter has no value.</param>
public sealed record ModelParameter(string Name, double? Value, bool IsReadOnly);

/// <summary>Formats a data-unit value in the model's display units, with its unit symbol.</summary>
/// <param name="precise">Show more decimals than the model's display accuracy, so a change smaller than it stays visible.</param>
public delegate string ValueFormatter(SpaceParameter parameter, double value, bool precise);

/// <summary>A parameter the import would change, or a value it keeps and why.</summary>
public sealed record PlannedValue(string Name, string ExistingText, string? ProposedText, string? SkipReason)
{
    public bool IsWrite => SkipReason is null;

    public string Change => IsWrite ? $"{ExistingText} → {ProposedText}"
        : ProposedText is null ? $"Keeps {ExistingText}"
        : $"Keeps {ExistingText} (HVAKR: {ProposedText})";
}

/// <summary>A Revit space with at least one value to change or to keep.</summary>
/// <param name="PartCount">The number of HVAKR spaces the Revit space is split into; their values are totals.</param>
public sealed record PlannedSpace(string Label, int PartCount, IReadOnlyList<PlannedValue> Values)
{
    public string? SplitNote => PartCount > 1 ? $"Totals of the {PartCount} HVAKR spaces it is split into" : null;
}

/// <summary>One parameter value to write, in data units (BTU/h, cfm).</summary>
public sealed record PlannedWrite(string RevitId, string SpaceLabel, string ParameterName, SpaceParameter Parameter, double Value);

/// <summary>
/// The parameter changes an import would make to the open Revit model, built without changing it.
/// The engineer reviews the plan; at commit the plan is built again from fresh HVAKR results and
/// the model as it is then, and only an identical plan is written.
/// </summary>
public sealed class SpaceImportPlan
{
    private readonly string _signature;

    private SpaceImportPlan(
        IReadOnlyList<PlannedSpace> spaces, IReadOnlyList<PlannedWrite> writes, IReadOnlyList<string> notes, int unchangedCount, string signature)
    {
        Spaces = spaces;
        Writes = writes;
        Notes = notes;
        UnchangedCount = unchangedCount;
        _signature = signature;
    }

    public IReadOnlyList<PlannedSpace> Spaces { get; }
    public IReadOnlyList<PlannedWrite> Writes { get; }

    /// <summary>What the import leaves out for the project as a whole.</summary>
    public IReadOnlyList<string> Notes { get; }

    /// <summary>Values HVAKR has that already match the model.</summary>
    public int UnchangedCount { get; }

    public int SkippedCount => Spaces.Sum(space => space.Values.Count(value => !value.IsWrite));

    public string Summary
    {
        get
        {
            var spaceCount = Writes.Select(write => write.RevitId).Distinct().Count();
            var summary = Writes.Count > 0
                ? $"{SpaceImportData.Count(Writes.Count, "value")} will change on {SpaceImportData.Count(spaceCount, "MEP space")}."
                : "No values will change.";
            if (SkippedCount > 0) summary += $" {SpaceImportData.Count(SkippedCount, "value")} will be kept.";
            if (UnchangedCount > 0) summary += $" {SpaceImportData.Count(UnchangedCount, "value")} already {(UnchangedCount == 1 ? "matches" : "match")}.";
            return summary;
        }
    }

    public string AppliedMessage =>
        $"Updated {SpaceImportData.Count(Writes.Count, "value")} on {SpaceImportData.Count(Writes.Select(write => write.RevitId).Distinct().Count(), "MEP space")}. Use Undo in Revit to revert.";

    /// <summary>True when <paramref name="reviewed"/> was built from the same results, split membership, model values and edit access.</summary>
    public bool Matches(SpaceImportPlan reviewed) => _signature == reviewed._signature;

    /// <param name="model">The open model's MEP spaces by <c>UniqueId</c>. Spaces HVAKR has nothing for can be left out.</param>
    public static SpaceImportPlan Create(SpaceImportData data, IReadOnlyDictionary<string, ModelSpace> model, ValueFormatter format)
    {
        var repeatedLabels = data.SpacesByRevitId.Keys
            .Select(revitId => model.GetValueOrDefault(revitId)?.Label)
            .OfType<string>()
            .GroupBy(label => label)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet();
        var spaces = new List<PlannedSpace>();
        var writes = new List<PlannedWrite>();
        var signature = new StringBuilder();
        var unchanged = 0;
        var notInModel = 0;

        foreach (var (revitId, linked) in data.SpacesByRevitId.OrderBy(space => space.Key, StringComparer.Ordinal))
        {
            signature.AppendLine(CultureInfo.InvariantCulture, $"{revitId}|{string.Join(",", linked.HvakrSpaceIds.Order(StringComparer.Ordinal))}");
            if (!model.TryGetValue(revitId, out var space))
            {
                notInModel++;
                continue;
            }

            var label = repeatedLabels.Contains(space.Label) ? $"{space.Label} · ID {space.ElementId}" : space.Label;
            signature.AppendLine(CultureInfo.InvariantCulture, $"{label}|{space.LockedReason}");
            var values = new List<PlannedValue>();
            foreach (var parameter in SpaceImportData.Parameters)
            {
                var current = space.Parameters[parameter];
                var proposed = linked.Results.Get(parameter);
                var isSkipped = linked.Skipped.TryGetValue(parameter, out var skip);
                signature.AppendLine(CultureInfo.InvariantCulture,
                    $"{parameter}|{current.Name}|{current.Value:R}|{current.IsReadOnly}|{proposed:R}|{(isSkipped ? skip.ToString() : "")}");

                string? skipReason;
                if (isSkipped)
                    skipReason = Describe(skip, parameter);
                else if (proposed is not { } value)
                    continue;
                else if (IsSame(current.Value, value))
                {
                    unchanged++;
                    continue;
                }
                else
                    skipReason = space.LockedReason ?? (current.IsReadOnly ? "Read-only in Revit." : null);

                var precise = current.Value is { } shown && proposed is { } shownProposed &&
                    format(parameter, shown, false) == format(parameter, shownProposed, false);
                var existingText = current.Value is { } existing ? format(parameter, existing, precise) : "Not set";
                var proposedText = proposed is { } proposedValue ? format(parameter, proposedValue, precise) : null;
                values.Add(new(current.Name, existingText, proposedText, skipReason));
                if (skipReason is null && proposed is { } written)
                    writes.Add(new(revitId, label, current.Name, parameter, written));
            }

            if (values.Count > 0) spaces.Add(new(label, linked.HvakrSpaceIds.Count, values));
        }

        var notes = data.Notes(notInModel);
        signature.AppendJoin("\n", notes);
        return new(spaces.OrderBy(space => space.Label, StringComparer.CurrentCultureIgnoreCase).ToList(), writes, notes, unchanged, signature.ToString());
    }

    private static string Describe(ValueSkip skip, SpaceParameter parameter) => skip switch
    {
        ValueSkip.IncompleteLoad when parameter is SpaceParameter.SupplyAirflow or SpaceParameter.ReturnAirflow =>
            "Its load is incomplete in HVAKR.",
        ValueSkip.IncompleteLoad => "Incomplete in HVAKR.",
        ValueSkip.PartialSplit => "Not every HVAKR part of this split space has a result.",
        _ => throw new ArgumentOutOfRangeException(nameof(skip), skip, null),
    };

    // Values read back from Revit differ from what was written by unit-conversion rounding.
    private static bool IsSame(double? existing, double proposed) =>
        existing is { } value && Math.Abs(value - proposed) <= 1e-6 * Math.Max(1, Math.Abs(proposed));
}
