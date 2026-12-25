using System.Reflection;
using System.Windows.Media.Imaging;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using HVAKR.Api;
using HVAKR.Revit.UI;

namespace HVAKR.Revit;

public class App : IExternalApplication
{
    // Stable identifier — Revit persists dock position under this GUID.
    // Do not change; changing it orphans every user's existing layout.
    public static readonly Guid DockablePaneGuid = new("3c649293-cdeb-4415-bbf1-d037ed56ba4e");

    // Autodesk's publisher guidelines put a single-panel plug-in on the Add-Ins tab, not on its own tab.
    private const string PanelName = "HVAKR";

    // F1 on the ribbon button opens this page. PackageContents.xml OnlineDocumentation uses the same URL.
    private const string HelpUrl = "https://docs.hvakr.com/api/revit-plugin/";

    private MainPane? _pane;
    private Document? _activeDocument;

    public Result OnStartup(UIControlledApplication application)
    {
        var panel = application.CreateRibbonPanel(PanelName);
        var button = panel.AddItem(new PushButtonData(
            name: "HVAKR_Toggle",
            text: "HVAKR",
            assemblyName: Assembly.GetExecutingAssembly().Location,
            className: typeof(ToggleDockablePaneCommand).FullName)
        {
            ToolTip = "Show or hide the HVAKR dockable pane",
            Image = new BitmapImage(new Uri("pack://application:,,,/HVAKR.Revit;component/Resources/HVAKR-16.png")),
            LargeImage = new BitmapImage(new Uri("pack://application:,,,/HVAKR.Revit;component/Resources/HVAKR-32.png")),
        });
        button.SetContextualHelp(new ContextualHelp(ContextualHelpType.Url, HelpUrl));

        var pane = new MainPane();
        _pane = pane;
        pane.ApplyTheme(UIThemeManager.CurrentTheme == UITheme.Dark);
        application.ThemeChanged += (_, _) => pane.ApplyTheme(UIThemeManager.CurrentTheme == UITheme.Dark);

        application.RegisterDockablePane(
            new DockablePaneId(DockablePaneGuid),
            "HVAKR",
            new PaneProvider(pane));

        application.ViewActivated += OnViewActivated;
        application.ControlledApplication.DocumentOpened += OnDocumentOpened;
        application.ControlledApplication.DocumentClosed += OnDocumentClosed;
        application.ControlledApplication.DocumentChanged += OnDocumentChanged;

        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication application)
    {
        application.ViewActivated -= OnViewActivated;
        application.ControlledApplication.DocumentOpened -= OnDocumentOpened;
        application.ControlledApplication.DocumentClosed -= OnDocumentClosed;
        application.ControlledApplication.DocumentChanged -= OnDocumentChanged;
        _activeDocument = null;
        _pane = null;
        return Result.Succeeded;
    }

    private void OnViewActivated(object? sender, ViewActivatedEventArgs e)
    {
        var document = e.CurrentActiveView?.Document;
        // Retain the same wrapper as a pane token while views change within this document.
        if (!Equals(_activeDocument, document)) _activeDocument = document;
        RefreshDocumentLink();
    }

    private void OnDocumentOpened(object? sender, DocumentOpenedEventArgs e)
    {
        if (Equals(e.Document, _activeDocument)) RefreshDocumentLink();
    }

    private void OnDocumentClosed(object? sender, DocumentClosedEventArgs e)
    {
        if (_activeDocument is not { IsValidObject: false }) return;
        _activeDocument = null;
        RefreshDocumentLink();
    }

    private void OnDocumentChanged(object? sender, DocumentChangedEventArgs e)
    {
        if (Equals(e.GetDocument(), _activeDocument)) RefreshDocumentLink();
    }

    private void RefreshDocumentLink()
    {
        var document = _activeDocument;
        var hasModel = document is { IsValidObject: true, IsFamilyDocument: false };
        string? projectId = null;
        if (hasModel)
        {
            try
            {
                projectId = DocumentProjectLink.Read(document);
            }
            catch (Exception ex)
            {
                Logger.LogError("Couldn't read the Revit model's HVAKR project link", ex);
            }
        }

        _pane?.SetDocumentLink(projectId, hasModel, document);
    }

    private sealed class PaneProvider(MainPane pane) : IDockablePaneProvider
    {
        public void SetupDockablePane(DockablePaneProviderData data)
        {
            data.FrameworkElement = pane;
            data.InitialState = new DockablePaneState { DockPosition = DockPosition.Right };
        }
    }
}
