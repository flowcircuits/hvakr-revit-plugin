using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using HVAKR.Api;

namespace HVAKR.Revit.UI;

internal sealed record ProjectLinkResult(bool Succeeded, string? LinkedProjectId, string? ErrorMessage);

internal sealed class ProjectLinkHandler : IExternalEventHandler
{
    public Document? ExpectedDocument { get; set; }
    public string? ProjectId { get; set; }
    public event Action<object?, ProjectLinkResult>? Completed;

    public void Execute(UIApplication app)
    {
        var expectedDocument = ExpectedDocument;
        ExpectedDocument = null;
        var projectId = ProjectLinkSelection.Normalize(ProjectId);
        ProjectLinkResult result;
        try
        {
            var document = app.ActiveUIDocument?.Document;
            if (document is null || !Equals(document, expectedDocument))
                result = new(false, null, "The active Revit model changed. Try again in the intended model.");
            else if (DocumentProjectLink.Write(document, projectId))
                result = new(true, projectId, null);
            else
                result = new(false, null, "Couldn't save the project link in this Revit model. Check that the model is editable.");
        }
        catch (Exception ex)
        {
            Logger.LogError("Failed to change the Revit model's HVAKR project link", ex);
            result = new(false, null, "Couldn't save the project link in this Revit model. Check that the model is editable.");
        }

        Completed?.Invoke(expectedDocument, result);
    }

    public string GetName() => "HVAKR Project Link Handler";
}
