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

    private void SampleImportButton_Click(object sender, RoutedEventArgs e)
    {
        var data = new SpaceImportData(new Dictionary<string, SpaceResults>(), UnlinkedSpaceCount: 2, UncalculatedSpaceCount: 1, CalculationErrorCount: 0);
        var (_, message) = data.Describe(updatedCount: 21, notInModelCount: 3, new Dictionary<string, int>());
        _pane.ShowImportResult(new ExportResult(ExportStatus.Warning, message));
    }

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
