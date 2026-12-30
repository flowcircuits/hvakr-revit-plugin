using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.UI;
using HVAKR.Api;
using HVAKR.Api.Models;

namespace HVAKR.Revit.UI;

public sealed record ImportResult(ExportStatus Status, string Message, SpaceImportPlan? Preview = null);

/// <summary>
/// Previews and writes HVAKR's calculated loads and airflows into the design parameters of the host model's MEP spaces.
/// Without <see cref="ReviewedPlan"/> it only reads the model and returns the plan. With it, it builds the plan again,
/// writes it in one transaction only if it still matches, and writes nothing if any value fails.
/// The values are fetched before the event is raised, so Revit is not blocked on the network.
/// </summary>
public class ImportHandler : IExternalEventHandler
{
    private static readonly Dictionary<SpaceParameter, (BuiltInParameter BuiltIn, ForgeTypeId Spec, ForgeTypeId DataUnit)> Parameters = new()
    {
        [SpaceParameter.CoolingLoad] = (BuiltInParameter.ROOM_DESIGN_COOLING_LOAD_PARAM, SpecTypeId.CoolingLoad, UnitTypeId.BritishThermalUnitsPerHour),
        [SpaceParameter.HeatingLoad] = (BuiltInParameter.ROOM_DESIGN_HEATING_LOAD_PARAM, SpecTypeId.HeatingLoad, UnitTypeId.BritishThermalUnitsPerHour),
        [SpaceParameter.SupplyAirflow] = (BuiltInParameter.ROOM_DESIGN_SUPPLY_AIRFLOW_PARAM, SpecTypeId.AirFlow, UnitTypeId.CubicFeetPerMinute),
        [SpaceParameter.ReturnAirflow] = (BuiltInParameter.ROOM_DESIGN_RETURN_AIRFLOW_PARAM, SpecTypeId.AirFlow, UnitTypeId.CubicFeetPerMinute),
        [SpaceParameter.ExhaustAirflow] = (BuiltInParameter.ROOM_DESIGN_EXHAUST_AIRFLOW_PARAM, SpecTypeId.AirFlow, UnitTypeId.CubicFeetPerMinute),
    };

    public SpaceImportData? Data { get; set; }
    public SpaceImportPlan? ReviewedPlan { get; set; }
    public Document? ExpectedDocument { get; set; }

    public event Action<ImportResult>? Completed;

    public void Execute(UIApplication app)
    {
        var result = Run(app);
        Data = null;
        ReviewedPlan = null;
        ExpectedDocument = null;
        Completed?.Invoke(result);
    }

    public string GetName() => "HVAKR Import Handler";

    private ImportResult Run(UIApplication app)
    {
        try
        {
            if (app.ActiveUIDocument?.Document is not { } document)
                return new(ExportStatus.Warning, "Open a Revit model before importing.");
            if (Data is not { } data)
                return new(ExportStatus.Warning, "Nothing to import.");
            if (!Equals(document, ExpectedDocument))
                return new(ExportStatus.Warning, "The active Revit model changed. Nothing was imported. Try again in the intended model.");

            var spaces = new FilteredElementCollector(document)
                .OfCategory(BuiltInCategory.OST_MEPSpaces)
                .WhereElementIsNotElementType()
                .OfType<Space>()
                .Where(space => data.SpacesByRevitId.ContainsKey(space.UniqueId))
                .ToDictionary(space => space.UniqueId);
            var plan = SpaceImportPlan.Create(
                data, spaces.ToDictionary(space => space.Key, space => Read(document, space.Value)), Formatter(document));

            if (ReviewedPlan is not { } reviewed)
                return new(ExportStatus.Success, plan.Summary, plan);
            if (!plan.Matches(reviewed))
                return new(ExportStatus.Warning,
                    "The Revit model or the HVAKR results changed after the preview. Nothing was imported. Preview the import again.");
            if (plan.Writes.Count == 0)
                return new(ExportStatus.Warning, "Nothing was imported.");

            using var transaction = new Transaction(document, "Import HVAKR loads and airflows");
            transaction.Start();
            foreach (var write in plan.Writes)
            {
                var (builtIn, _, dataUnit) = Parameters[write.Parameter];
                if (spaces[write.RevitId].get_Parameter(builtIn).Set(UnitUtils.ConvertToInternalUnits(write.Value, dataUnit))) continue;

                transaction.RollBack();
                return new(ExportStatus.Error, $"Revit didn't accept {write.ParameterName} on {write.SpaceLabel}. Nothing was imported.");
            }

            if (transaction.Commit() != TransactionStatus.Committed)
                return new(ExportStatus.Error, "Revit didn't save the imported values. Nothing was imported.");
            return new(ExportStatus.Success, plan.AppliedMessage);
        }
        catch (Exception ex)
        {
            Logger.LogError("HVAKR → Revit import failed", ex);
            return new(ExportStatus.Error, $"Import failed: {ex.Message}\nNothing was imported.");
        }
    }

    private static ModelSpace Read(Document document, Space space) => new(
        space.Level is { } level
            ? $"{RevitSyncFormatting.FormatSpaceLabel(space.Number, space.Name)} · {level.Name}"
            : RevitSyncFormatting.FormatSpaceLabel(space.Number, space.Name),
        space.Id.ToString(),
        LockedReason(document, space),
        Parameters.ToDictionary(entry => entry.Key, entry =>
        {
            var parameter = space.get_Parameter(entry.Value.BuiltIn);
            return new ModelParameter(
                parameter?.Definition.Name ?? entry.Value.BuiltIn.ToString(),
                parameter is { HasValue: true, StorageType: StorageType.Double }
                    ? UnitUtils.ConvertFromInternalUnits(parameter.AsDouble(), entry.Value.DataUnit)
                    : null,
                parameter is not { IsReadOnly: false, StorageType: StorageType.Double });
        }));

    private static string? LockedReason(Document document, Space space)
    {
        if (document.IsReadOnly) return "The Revit model is read-only.";
        if (document.IsWorkshared &&
            WorksharingUtils.GetCheckoutStatus(document, space.Id, out var owner) == CheckoutStatus.OwnedByOtherUser)
            return $"Borrowed by {owner} in the central model.";
        return null;
    }

    private static ValueFormatter Formatter(Document document)
    {
        var units = document.GetUnits();
        return (parameter, value, precise) =>
        {
            var (_, spec, dataUnit) = Parameters[parameter];
            var options = new FormatValueOptions { AppendUnitSymbol = true };
            if (precise)
            {
                var fine = new FormatOptions(units.GetFormatOptions(spec));
                var accuracy = fine.Accuracy / 1000;
                if (fine.IsValidAccuracy(accuracy)) fine.Accuracy = accuracy;
                options.SetFormatOptions(fine);
            }
            return UnitFormatUtils.Format(units, spec, UnitUtils.ConvertToInternalUnits(value, dataUnit), false, options);
        };
    }
}
