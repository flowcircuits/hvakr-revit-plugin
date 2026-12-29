using System.Windows;
using HVAKR.Api;
using HVAKR.Api.Models;

namespace HVAKR.Revit.UI.Harness;

public partial class MainWindow : System.Windows.Window
{
    private readonly MainPane _pane = MainPane.CreateForHarness();

    public MainWindow()
    {
        InitializeComponent();
        RootGrid.Children.Add(_pane);
    }

    private void DarkThemeToggle_Changed(object sender, RoutedEventArgs e) =>
        _pane.ApplyTheme(DarkThemeToggle.IsChecked == true);

    private static readonly string[] ParameterNames =
        ["Design Cooling Load", "Design Heating Load", "Specified Supply Airflow", "Specified Return Airflow", "Specified Exhaust Airflow"];

    private void SampleImportButton_Click(object sender, RoutedEventArgs e)
    {
        var incomplete = new Dictionary<SpaceParameter, ValueSkip>
        {
            [SpaceParameter.CoolingLoad] = ValueSkip.IncompleteLoad,
            [SpaceParameter.SupplyAirflow] = ValueSkip.IncompleteLoad,
            [SpaceParameter.ReturnAirflow] = ValueSkip.IncompleteLoad,
        };
        var data = new SpaceImportData(
            new Dictionary<string, LinkedRevitSpace>
            {
                ["office"] = new(["office"], new(13450, 6200, 450, 405, 0), new Dictionary<SpaceParameter, ValueSkip>()),
                ["conference"] = new(["conference-north", "conference-south"], new(18200, 7400, 610, 550, 0), new Dictionary<SpaceParameter, ValueSkip>()),
                ["restroom"] = new(["restroom"], new(null, 1200, null, null, 150), incomplete),
                ["storage"] = new(["storage"], new(900, 1500, 40, 40, 0), new Dictionary<SpaceParameter, ValueSkip>()),
                ["lab"] = new(["lab"], new(5000, 2000, 300, 250, 50), new Dictionary<SpaceParameter, ValueSkip>()),
            },
            UnlinkedSpaceCount: 2, UncalculatedSpaceCount: 1, CalculationErrorCount: 0, IncompleteLoadSpaceCount: 1);
        var model = new Dictionary<string, ModelSpace>
        {
            ["office"] = SampleSpace("101 — Open office · Level 1", null, 12000, 5800, 400, 360, 0),
            ["conference"] = SampleSpace("204 — Conference room · Level 2", null, 0, 0, 0, 0, 0),
            ["restroom"] = SampleSpace("112 — Restroom · Level 1", null, 800, 1000, 60, 0, 120),
            ["storage"] = SampleSpace("108 — Storage · Level 1", "Borrowed by Jordan in the central model.", 700, 1500, 40, 40, 0),
        };
        var plan = SpaceImportPlan.Create(data, model, FormatSample);

        _pane.ShowSampleProjects();
        _pane.ShowImportPreview("linden", "Linden Office", plan);
    }

    private static string FormatSample(SpaceParameter parameter, double value, bool precise) =>
        $"{value.ToString(precise ? "N3" : "N0")} {(parameter is SpaceParameter.CoolingLoad or SpaceParameter.HeatingLoad ? "Btu/h" : "CFM")}";

    private static ModelSpace SampleSpace(string label, string? lockedReason, params double[] values) =>
        new(label, "0", lockedReason, SpaceImportData.Parameters.ToDictionary(
            parameter => parameter, parameter => new ModelParameter(ParameterNames[(int)parameter], values[(int)parameter], false)));

    private void SampleLinksButton_Click(object sender, RoutedEventArgs e)
    {
        _pane.SetDocumentLink("oak", hasActiveDocument: true);
        _pane.ShowSampleProjects();
    }

    private void MissingLinkButton_Click(object sender, RoutedEventArgs e)
    {
        _pane.SetDocumentLink("unavailable-project", hasActiveDocument: true);
        _pane.ShowSampleProjects();
    }

    private void ReadOnlyButton_Click(object sender, RoutedEventArgs e)
    {
        _pane.SetDocumentLink("oak", hasActiveDocument: true);
        _pane.ShowSampleProjects(readOnly: true);
    }

    private void SamplePreviewButton_Click(object sender, RoutedEventArgs e)
    {
        _pane.ShowSampleProjects();
        var preview = new RevitSyncResponse
        {
            Id = "sample-project",
            Changes = new RevitSyncChanges
            {
                Spaces = new RevitSpaceChanges
                {
                    Created = [new() { After = new() { Number = "204", Name = "Conference room" } }],
                    Updated = [new() { Id = "office", Before = new() { Area = 120 }, After = new() { Area = 140 } }],
                    Deleted =
                    [
                        new() { Id = "storage", Before = new() { Number = "108", Name = "Storage" } },
                        new() { Id = "break", Before = new() { Number = "109", Name = "Break room" } },
                    ],
                },
                Levels = new RevitLevelChanges
                {
                    Updated = [new() { Level = 1, Before = new() { Name = "Level 1" }, After = new() { Name = "Ground Floor" } }],
                },
            },
            SkippedRevitSpaces = [new() { UniqueId = "janitor", Number = "110", Name = "Janitor", Reason = "TOO_FEW_BOUNDARY_SEGMENTS" }],
        };
        _pane.ShowUpdatePreview(new PendingUpdate(
            preview.Id, "Sample project · Linden Office", "{}", 24, "Found 24 MEP spaces in the Revit model.", preview));
    }
}
