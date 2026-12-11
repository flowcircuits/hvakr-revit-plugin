using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.UI;
using HVAKR.Api;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

namespace HVAKR.Revit.UI;

/// <summary>
/// Extracts MEP spaces from the active Revit document and pushes them to HVAKR
/// (either creating a new project or updating the selected one).
///
/// Runs inside Revit's API context via IExternalEventHandler — never call this
/// directly from a WPF event handler; always raise an ExternalEvent.
/// </summary>
public class ExportHandler : IExternalEventHandler
{
    public Client? ApiClient { get; set; }
    public string? SelectedProjectId { get; set; }
    public SyncDirection Direction { get; set; } = SyncDirection.Update;

    /// <summary>Raised after a create succeeds, with the new project's ID, so the pane can list it.</summary>
    public event Action<string?>? ProjectCreated;

    public void Execute(UIApplication app)
    {
        var uiDocument = app.ActiveUIDocument;
        if (uiDocument is null) return;

        if (ApiClient is null)
        {
            TaskDialog.Show("HVAKR", "API client is not initialized. Log in first.");
            return;
        }

        var payloadJson = BuildPayloadJson(uiDocument.Document);

        try
        {
            // We're already on Revit's API thread here. Execute is synchronous, so sync-over-async
            // is unavoidable — but it's contained to this one call site. Don't propagate the pattern.
            switch (Direction)
            {
                case SyncDirection.Create:
                    var created = ApiClient.CreateProjectFromRevitAsync(payloadJson).GetAwaiter().GetResult();
                    TaskDialog.Show("HVAKR", "Created a new HVAKR project from the Revit model.");
                    ProjectCreated?.Invoke(ReadProjectId(created));
                    break;

                case SyncDirection.Update when !string.IsNullOrWhiteSpace(SelectedProjectId):
                    ApiClient.UpdateProjectFromRevitAsync(SelectedProjectId!, payloadJson).GetAwaiter().GetResult();
                    TaskDialog.Show("HVAKR", "Updated the selected HVAKR project from the Revit model.");
                    break;

                case SyncDirection.Update:
                    TaskDialog.Show("HVAKR", "No selected project to update.");
                    break;

                default:
                    throw new InvalidOperationException($"Unhandled SyncDirection: {Direction}");
            }
        }
        catch (Exception ex)
        {
            Logger.LogError("Revit → HVAKR sync failed", ex);
            TaskDialog.Show("HVAKR", $"Sync failed: {ex.Message}");
        }
    }

    public string GetName() => "HVAKR Export Handler";

    // The API answers { id, changes }. The project already exists, so an unreadable answer only means
    // the pane refreshes its list without selecting the new project.
    private static string? ReadProjectId(string responseJson)
    {
        try
        {
            return JObject.Parse(responseJson).Value<string>("id");
        }
        catch (JsonReaderException)
        {
            return null;
        }
    }

    private static string BuildPayloadJson(Document document)
    {
        var projectAddress = document.ProjectInformation.Address;
        var projectName = document.ProjectInformation.Name;
        var projectRotationDegrees = UnitUtils.ConvertFromInternalUnits(
            document.ActiveProjectLocation.GetProjectPosition(XYZ.Zero).Angle,
            UnitTypeId.Degrees);

        var revitSpaces = new FilteredElementCollector(document)
            .OfCategory(BuiltInCategory.OST_MEPSpaces)
            .WhereElementIsNotElementType()
            .OfType<Space>()
            .Where(space => space.Level is not null) // skip unplaced spaces
            .Select(ToPayload)
            .ToList();

        var payload = new
        {
            projectAddress,
            projectName,
            projectRotationDegrees,
            revitSpaces,
        };

        return JsonConvert.SerializeObject(
            payload,
            new JsonSerializerSettings { ContractResolver = new CamelCasePropertyNamesContractResolver() });
    }

    private static object ToPayload(Space space)
    {
        // HVAKR only consumes straight segments. Tessellate keeps a line as its two end points and
        // splits an arc or spline into chords, so a room bounded by two arcs still exports a polygon.
        var boundaries = space.GetBoundarySegments(new SpatialElementBoundaryOptions())
            ?.Select(segmentList => segmentList
                .SelectMany(seg =>
                {
                    var points = seg.GetCurve().Tessellate();
                    return points.Zip(points.Skip(1));
                })
                .Where(pair => !pair.First.IsAlmostEqualTo(pair.Second))
                .Select(pair => new { x1 = pair.First.X, y1 = pair.First.Y, x2 = pair.Second.X, y2 = pair.Second.Y })
                .ToList())
            .ToList()
            ?? [];

        return new
        {
            area = space.Area,
            boundaries,
            levelElevation = space.Level!.Elevation,
            // Stable across syncs, so HVAKR keeps each Revit level on one HVAKR level.
            levelId = space.Level.UniqueId,
            name = space.Name,
            number = space.Number,
            unboundedHeight = space.UnboundedHeight,
            uniqueId = space.UniqueId,
            volume = space.Volume,
        };
    }
}
