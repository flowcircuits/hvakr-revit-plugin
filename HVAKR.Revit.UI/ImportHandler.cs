using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.UI;
using HVAKR.Api;

namespace HVAKR.Revit.UI;

/// <summary>
/// Writes HVAKR's calculated loads and airflows into the design parameters of the host model's MEP spaces.
/// The values are fetched before the event is raised, so Revit is not blocked on the network.
/// </summary>
public class ImportHandler : IExternalEventHandler
{
    public SpaceImportData? Data { get; set; }
    public Document? ExpectedDocument { get; set; }

    public event Action<ExportResult>? Completed;

    public void Execute(UIApplication app)
    {
        var result = Import(app);
        Data = null;
        ExpectedDocument = null;
        Completed?.Invoke(result);
    }

    public string GetName() => "HVAKR Import Handler";

    private ExportResult Import(UIApplication app)
    {
        try
        {
            if (app.ActiveUIDocument?.Document is not { } document)
                return new(ExportStatus.Warning, "Open a Revit model before importing.");
            if (Data is not { } data)
                return new(ExportStatus.Warning, "Nothing to import.");
            if (!Equals(document, ExpectedDocument))
                return new(ExportStatus.Warning, "The active Revit model changed. Try again in the intended model.");

            var spaces = new FilteredElementCollector(document)
                .OfCategory(BuiltInCategory.OST_MEPSpaces)
                .WhereElementIsNotElementType()
                .OfType<Space>()
                .ToDictionary(space => space.UniqueId);
            var updated = 0;
            var notInModel = 0;
            var rejected = new Dictionary<string, int>();

            using var transaction = new Transaction(document, "Import HVAKR loads and airflows");
            transaction.Start();
            foreach (var (revitId, results) in data.ResultsByRevitId)
            {
                if (!spaces.TryGetValue(revitId, out var space))
                {
                    notInModel++;
                    continue;
                }

                var written = new[]
                {
                    Write(space, BuiltInParameter.ROOM_DESIGN_COOLING_LOAD_PARAM, results.CoolingLoadBtuh, UnitTypeId.BritishThermalUnitsPerHour, rejected),
                    Write(space, BuiltInParameter.ROOM_DESIGN_HEATING_LOAD_PARAM, results.HeatingLoadBtuh, UnitTypeId.BritishThermalUnitsPerHour, rejected),
                    Write(space, BuiltInParameter.ROOM_DESIGN_SUPPLY_AIRFLOW_PARAM, results.SupplyCfm, UnitTypeId.CubicFeetPerMinute, rejected),
                    Write(space, BuiltInParameter.ROOM_DESIGN_RETURN_AIRFLOW_PARAM, results.ReturnCfm, UnitTypeId.CubicFeetPerMinute, rejected),
                    Write(space, BuiltInParameter.ROOM_DESIGN_EXHAUST_AIRFLOW_PARAM, results.ExhaustCfm, UnitTypeId.CubicFeetPerMinute, rejected),
                };
                if (written.Contains(true)) updated++;
            }

            if (updated == 0)
                transaction.RollBack();
            else if (transaction.Commit() != TransactionStatus.Committed)
                return new(ExportStatus.Error, "Revit didn't save the imported values. The model was not changed.");

            var (isComplete, message) = data.Describe(updated, notInModel, rejected);
            return new(isComplete ? ExportStatus.Success : ExportStatus.Warning, message);
        }
        catch (Exception ex)
        {
            Logger.LogError("HVAKR → Revit import failed", ex);
            return new(ExportStatus.Error, $"Import failed: {ex.Message}");
        }
    }

    private static bool Write(
        Space space, BuiltInParameter builtInParameter, double? value, ForgeTypeId unit, Dictionary<string, int> rejected)
    {
        if (value is not { } dataValue) return false;

        var parameter = space.get_Parameter(builtInParameter);
        if (parameter is { IsReadOnly: false } && parameter.Set(UnitUtils.ConvertToInternalUnits(dataValue, unit)))
            return true;

        var name = parameter?.Definition.Name ?? builtInParameter.ToString();
        rejected[name] = rejected.GetValueOrDefault(name) + 1;
        return false;
    }
}
