using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using HVAKR.Api;
using HVAKR.Api.Models;
using ExternalEvent = Autodesk.Revit.UI.ExternalEvent;
using ExternalEventRequest = Autodesk.Revit.UI.ExternalEventRequest;

namespace HVAKR.Revit.UI;

public partial class MainPane : UserControl
{
    private const string PrivacyPolicyUrl = "https://www.hvakr.com/privacy";

    private readonly IExportBridge? _exportBridge;
    private readonly CredentialStore _credentialStore = new();

    private HttpClient? _httpClient;
    private Client? _apiClient;
    private Dictionary<string, ProjectSummary> _projectsById = new();
    private ProjectSummary? _selectedProject;
    private PendingUpdate? _pendingUpdate;
    private bool _applyingUpdate;
    private bool _isLoggedIn;
    private bool _canWriteProjects;
    private bool _refreshingProjects;
    private bool _updatingProjectItems;
    private (Client Client, SyncDirection Direction, object? Document)? _pendingExport;
    private object? _activeDocument;
    private string? _linkedProjectId;
    private bool _hasActiveDocument;
    private bool _changingProjectLink;
    private (Client Client, string ProjectId, string ProjectName, object? Document, bool IsApply)? _pendingImport;
    private ImportPreview? _importPreview;

    public MainPane() : this(new RevitExportBridge())
    {
    }

    private MainPane(IExportBridge? exportBridge)
    {
        InitializeComponent();
        VersionText.Text = $"v{typeof(MainPane).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion}";
        _exportBridge = exportBridge;
        if (exportBridge is not null)
        {
            exportBridge.Completed += result => Dispatcher.InvokeAsync(() => CompleteExportAsync(result));
            exportBridge.ImportCompleted += result => Dispatcher.InvokeAsync(() => CompleteImport(result));
            exportBridge.ProjectLinkCompleted += (document, result) =>
                Dispatcher.InvokeAsync(() => CompleteProjectLink(document, result));
        }
        UpdateLoggedInState();
        Loaded += MainPane_Loaded;
    }

    public static MainPane CreateForHarness() => new(exportBridge: null);

    public void SetDocumentLink(string? projectId, bool hasActiveDocument, object? document = null)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.InvokeAsync(() => SetDocumentLink(projectId, hasActiveDocument, document));
            return;
        }

        var documentChanged = !ReferenceEquals(_activeDocument, document) || _hasActiveDocument != hasActiveDocument;
        var linkedProjectId = ProjectLinkSelection.Normalize(projectId);
        if (!documentChanged && _linkedProjectId == linkedProjectId) return;

        _activeDocument = document;
        _hasActiveDocument = hasActiveDocument;
        _linkedProjectId = linkedProjectId;
        ProjectLinkError.Visibility = Visibility.Collapsed;
        if (documentChanged)
        {
            ClearUpdatePreview();
            ClearImportPreview();
            ClearExportCallout();
        }
        SelectDocumentProject(_selectedProject?.Id);
    }

    public void ShowSampleProjects(bool readOnly = false)
    {
        if (_exportBridge is not null) return;
        ClearUpdatePreview();
        ClearImportPreview();
        ClearExportCallout();
        ProjectSearchBox.Clear();
        _isLoggedIn = true;
        ShowAccount(new()
        {
            User = new() { FirstName = "Sample", LastName = "Account", Email = "sample@example.com" },
            Organizations = [new() { Name = "Linden Engineering" }],
            Plan = new() { License = readOnly ? null : "team", ApiAccess = true },
        });
        ShowProjects(
            [
                new() { Id = "linden", Name = "Linden Office", Address = "410 Linden Avenue", FolderPath = "Commercial / Offices" },
                new() { Id = "oak", Name = "Oak Street Library", Address = "125 Oak Street", OrganizationName = "Linden Engineering", FolderName = "Civic" },
                new() { Id = "maple", Name = "Maple Medical Center", Address = "86 Maple Avenue", FolderName = "Healthcare" },
            ],
            selectedId: null);
        UpdateLoggedInState();
    }

    public void ApplyTheme(bool dark) =>
        Resources.MergedDictionaries[0] = new ResourceDictionary
        {
            Source = new Uri($"/HVAKR.Revit.UI;component/Themes/{(dark ? "Dark" : "Light")}.xaml", UriKind.Relative),
        };

    private async void MainPane_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= MainPane_Loaded;

        var savedApiKey = _credentialStore.Load();
        if (savedApiKey is not null) await TryLoginAsync(savedApiKey, isSavedKey: true);
    }

    private void UpdateLoggedInState()
    {
        LoginView.Visibility = _isLoggedIn ? Visibility.Collapsed : Visibility.Visible;
        MainView.Visibility = _isLoggedIn ? Visibility.Visible : Visibility.Collapsed;
        HeaderLogo.Visibility = _isLoggedIn ? Visibility.Visible : Visibility.Collapsed;
        AccountButton.Visibility = _isLoggedIn ? Visibility.Visible : Visibility.Collapsed;

        if (!_isLoggedIn)
        {
            ProjectPicker.ItemsSource = null;
            AddressLabel.Text = string.Empty;
            AccountMenu.IsOpen = false;
            ApiKeyBox.Password = string.Empty;
        }
    }

    private async void LoginButton_Click(object sender, RoutedEventArgs e)
    {
        var apiKey = ApiKeyBox.Password.Trim();
        if (apiKey.Length == 0)
        {
            ShowLoginError("Enter your HVAKR access token.");
            return;
        }

        await TryLoginAsync(apiKey, isSavedKey: false);
    }

    private async Task TryLoginAsync(string apiKey, bool isSavedKey)
    {
        LoginError.Visibility = Visibility.Collapsed;
        LoginButton.IsEnabled = false;
        LoginButton.Content = "Logging in…";
        try
        {
            await LoginAsync(apiKey);
            _credentialStore.Save(apiKey);
        }
        catch (Exception ex)
        {
            Logger.LogError("Login failed", ex);
            Logout();
            var failure = LoginFailures.Classify(ex);
            if (isSavedKey && failure == LoginFailure.InvalidKey)
                _credentialStore.Clear();
            else if (isSavedKey)
                ApiKeyBox.Password = apiKey;

            var message = failure switch
            {
                LoginFailure.InvalidKey when isSavedKey => "Your saved access token is no longer valid. Enter a current token.",
                LoginFailure.InvalidKey => "That access token isn't valid.",
                LoginFailure.NoApiAccess => "Your access token was accepted. Check that your account has an active HVAKR license and that your plan includes API access.",
                _ when isSavedKey => null,
                _ => "Couldn't log in. Check your connection and try again.",
            };
            if (message is not null) ShowLoginError(message);
        }
        finally
        {
            LoginButton.IsEnabled = true;
            LoginButton.Content = "Log in";
        }
    }

    private async Task LoginAsync(string apiKey)
    {
        _httpClient = new HttpClient();
        _apiClient = new Client(_httpClient, apiKey);

        var meTask = _apiClient.GetMeAsync();
        var projectsTask = _apiClient.GetProjectsAsync();
        await Task.WhenAll(meTask, projectsTask);
        ShowAccount(meTask.Result);
        ShowProjects(projectsTask.Result, selectedId: null);

        _isLoggedIn = true;
        UpdateLoggedInState();
    }

    private void ShowAccount(MeResponse me)
    {
        var name = $"{me.User?.FirstName} {me.User?.LastName}".Trim();
        AccountName.Text = name.Length > 0 ? name : me.User?.Email ?? string.Empty;
        AccountEmail.Text = me.User?.Email ?? string.Empty;
        AvatarInitials.Text = GetInitials(me.User);
        AccountButton.ToolTip = AccountName.Text;
        var organization = me.OrganizationSummary;
        AccountOrganization.Text = organization ?? string.Empty;
        AccountOrganization.Visibility = organization is null ? Visibility.Collapsed : Visibility.Visible;

        _canWriteProjects = me.CanWriteProjects;
        WriteAccessMessage.Text = me.WriteAccessNotice ?? string.Empty;
        WriteAccessCallout.Visibility = _canWriteProjects ? Visibility.Collapsed : Visibility.Visible;
        if (!_canWriteProjects) ClearUpdatePreview();
    }

    private void ShowProjects(List<ProjectSummary> projects, string? selectedId, bool preferSelectedId = false, bool preserveSearch = false)
    {
        _projectsById = projects.Where(project => !project.IsArchived).ToDictionary(project => project.Id);
        UpdateProjectPicker(selectedId, preferSelectedId, preserveSearch);
    }

    private void SelectDocumentProject(string? selectedId, bool preferSelectedId = false)
    {
        var items = (IEnumerable<ProjectListItem>?)ProjectPicker.ItemsSource ?? [];
        var selection = ProjectLinkSelection.Resolve(_linkedProjectId, items.Select(item => item.Id), selectedId, preferSelectedId);
        ProjectPicker.SelectedValue = selection.SelectedProjectId;
        ShowSelectedProject();
    }

    private void UpdateProjectPicker(string? selectedId, bool preferSelectedId = false, bool preserveSearch = false)
    {
        _updatingProjectItems = true;
        if (preferSelectedId && !preserveSearch && selectedId is not null &&
            _projectsById.TryGetValue(selectedId, out var preferredProject) &&
            !ProjectFilter.Filter([preferredProject], ProjectSearchBox.Text).Any())
            ProjectSearchBox.Clear();

        var items = ProjectFilter.Filter(_projectsById.Values, ProjectSearchBox.Text)
            .Select(project => new ProjectListItem(project.Id, project.Name ?? project.Number ?? project.Id))
            .ToList();

        var hasProjects = _projectsById.Count > 0;
        ProjectSearch.Visibility = hasProjects ? Visibility.Visible : Visibility.Collapsed;
        ProjectPicker.IsEnabled = items.Count > 0;
        NoProjectsText.Text = hasProjects
            ? "No matching projects."
            : _canWriteProjects ? "You have no HVAKR projects yet. Create one from this model." : "You have no HVAKR projects yet.";
        NoProjectsText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        ProjectPicker.ItemsSource = items;
        SelectDocumentProject(selectedId, preferSelectedId);
        _updatingProjectItems = false;
    }

    private void ProjectSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ProjectSearchPlaceholder.Visibility = ProjectSearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearProjectSearchButton.Visibility = ProjectSearchBox.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (_isLoggedIn && !_updatingProjectItems)
            UpdateProjectPicker(_selectedProject?.Id, preferSelectedId: _selectedProject is not null, preserveSearch: true);
    }

    private void ClearProjectSearchButton_Click(object sender, RoutedEventArgs e)
    {
        ProjectSearchBox.Clear();
        ProjectSearchBox.Focus();
    }

    private async void RefreshProjectsButton_Click(object sender, RoutedEventArgs e)
    {
        ClearExportCallout();
        await RefreshProjectsAsync(updateAccount: true);
    }

    private async Task RefreshProjectsAsync(bool updateAccount, string? createdProjectId = null, object? document = null)
    {
        if (_apiClient is not { } client || _refreshingProjects) return;

        _refreshingProjects = true;
        UpdateExportButtons();
        try
        {
            var projectsTask = client.GetProjectsAsync();
            var meTask = updateAccount ? client.GetMeAsync() : null;
            if (meTask is not null) await Task.WhenAll(projectsTask, meTask);
            var projects = await projectsTask;
            if (client != _apiClient) return; // logged out, or logged in again, while the list loaded

            if (meTask is not null) ShowAccount(await meTask);
            var selectedId = ReferenceEquals(document, _activeDocument) ? createdProjectId : null;
            ShowProjects(projects, selectedId ?? _selectedProject?.Id,
                preferSelectedId: updateAccount || selectedId is not null, preserveSearch: updateAccount);
        }
        catch (Exception ex)
        {
            Logger.LogError("Project list refresh failed", ex);
            if (updateAccount && client == _apiClient)
                ShowExportCallout("Danger", "Couldn't refresh projects. Check your connection and try again.");
        }
        finally
        {
            if (client == _apiClient)
            {
                _refreshingProjects = false;
                UpdateExportButtons();
            }
        }
    }

    private void ShowLoginError(string message)
    {
        LoginError.Text = message;
        LoginError.Visibility = Visibility.Visible;
    }

    private void ApiKeyBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        ApiKeyPlaceholder.Visibility = ApiKeyBox.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        LoginError.Visibility = Visibility.Collapsed;
    }

    private void ApiKeyBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !LoginButton.IsEnabled) return;
        e.Handled = true;
        LoginButton_Click(LoginButton, e);
    }

    private static string GetInitials(MeUser? me)
    {
        var initials = string.Concat(new[] { me?.FirstName, me?.LastName }
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .Select(part => char.ToUpperInvariant(part!.Trim()[0])));
        if (initials.Length > 0) return initials;
        return string.IsNullOrEmpty(me?.Email) ? "?" : char.ToUpperInvariant(me.Email[0]).ToString();
    }

    private void AccountButton_Click(object sender, RoutedEventArgs e) => AccountMenu.IsOpen = !AccountMenu.IsOpen;

    // A StaysOpen="False" popup closes on the mouse-down outside it, then the avatar's Click would reopen it.
    // Taking the avatar out of hit testing while the menu is open lets that click only close the menu.
    // Focus moves into the menu so a keyboard user can reach Log out; Tab cycles inside it and Escape returns to the avatar.
    private void AccountMenu_OpenedOrClosed(object? sender, EventArgs e)
    {
        AccountButton.IsHitTestVisible = !AccountMenu.IsOpen;
        if (AccountMenu.IsOpen) LogoutButton.Focus();
    }

    private void AccountMenu_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        AccountMenu.IsOpen = false;
        AccountButton.Focus();
    }

    private void LogoutButton_Click(object sender, RoutedEventArgs e)
    {
        _credentialStore.Clear();
        Logout();
        ApiKeyBox.Focus();
    }

    // Shown on the login view and in the account menu, so anyone can read the policy before or after logging in.
    private void PrivacyPolicyButton_Click(object sender, RoutedEventArgs e)
    {
        AccountMenu.IsOpen = false;
        try
        {
            Process.Start(new ProcessStartInfo(PrivacyPolicyUrl) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Logger.LogError("Failed to open the privacy policy", ex);
            MessageBox.Show(
                $"Couldn't open your browser. Read the HVAKR privacy policy at {PrivacyPolicyUrl}",
                "HVAKR",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void Logout()
    {
        ClearUpdatePreview();
        ClearImportPreview();
        _isLoggedIn = false;
        _canWriteProjects = false;
        _refreshingProjects = false;
        _apiClient = null;
        if (_exportBridge is not null) _exportBridge.ApiClient = null;
        _selectedProject = null;
        _projectsById = new Dictionary<string, ProjectSummary>();
        ProjectSearchBox.Clear();
        _httpClient?.Dispose();
        _httpClient = null;
        ClearExportCallout();
        UpdateLoggedInState();
    }

    private void ProjectPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updatingProjectItems) ShowSelectedProject();
    }

    private void ShowSelectedProject()
    {
        var selectedProject = ProjectPicker.SelectedItem is ProjectListItem item && _projectsById.TryGetValue(item.Id, out var project)
            ? project
            : null;
        if (_selectedProject?.Id != selectedProject?.Id)
        {
            ClearUpdatePreview();
            ClearImportPreview();
        }
        _selectedProject = selectedProject;
        var context = _selectedProject?.ContextLabel;
        ProjectContext.Text = context ?? string.Empty;
        ProjectContext.Visibility = context is null ? Visibility.Collapsed : Visibility.Visible;
        AddressField.Visibility = _selectedProject is null ? Visibility.Collapsed : Visibility.Visible;
        AddressLabel.Text = _selectedProject?.Address ?? string.Empty;
        UpdateExportButtons();
    }

    private void UpdateProjectLinkControls()
    {
        var hasLink = _hasActiveDocument && _linkedProjectId is not null;
        var isSelectedProjectLinked = hasLink && _linkedProjectId == _selectedProject?.Id;
        var canLink = _hasActiveDocument && _selectedProject is not null && !isSelectedProjectLinked;
        var isMissing = hasLink && ProjectLinkSelection.Resolve(_linkedProjectId, _projectsById.Keys, null).State == ProjectLinkState.Missing;
        LinkedTag.Visibility = isSelectedProjectLinked ? Visibility.Visible : Visibility.Collapsed;
        MissingProjectLinkText.Visibility = isMissing ? Visibility.Visible : Visibility.Collapsed;
        ProjectLinkActions.Visibility = canLink || hasLink ? Visibility.Visible : Visibility.Collapsed;
        ProjectLinkActions.IsEnabled = !_changingProjectLink && _pendingExport is null && _pendingImport is null;
        LinkProjectButton.Visibility = canLink ? Visibility.Visible : Visibility.Collapsed;
        LinkProjectButton.Content = hasLink ? "Change link" : "Link to model";
        UnlinkProjectButton.Visibility = hasLink ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LinkProjectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedProject is { } project) ChangeProjectLink(project.Id);
    }

    private void UnlinkProjectButton_Click(object sender, RoutedEventArgs e) => ChangeProjectLink(null);

    private void ChangeProjectLink(string? projectId)
    {
        if (!_hasActiveDocument || _changingProjectLink || _pendingExport is not null || _pendingImport is not null) return;

        if (_exportBridge is null)
        {
            SetDocumentLink(projectId, _hasActiveDocument, _activeDocument);
            return;
        }

        ProjectLinkError.Visibility = Visibility.Collapsed;
        _changingProjectLink = true;
        UpdateExportButtons();
        try
        {
            if (_exportBridge.RaiseProjectLink(_activeDocument, projectId)) return;
        }
        catch (Exception ex)
        {
            Logger.LogError("Failed to raise the Revit project link event", ex);
        }

        CompleteProjectLink(_activeDocument, new(false, null, "Revit couldn't start the link change. Try again."));
    }

    private void CompleteProjectLink(object? document, ProjectLinkResult result)
    {
        _changingProjectLink = false;
        UpdateExportButtons();
        if (!ReferenceEquals(document, _activeDocument)) return;
        if (result.Succeeded)
        {
            SetDocumentLink(result.LinkedProjectId, _hasActiveDocument, document);
        }
        else
        {
            ProjectLinkError.Text = result.ErrorMessage;
            ProjectLinkError.Visibility = Visibility.Visible;
            UIElementAutomationPeer.CreatePeerForElement(ProjectLinkError)
                ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private void UpdateExportButtons()
    {
        var idle = _pendingExport is null && _pendingImport is null && !_changingProjectLink;
        var canWrite = idle && _canWriteProjects && !_refreshingProjects;
        ExportButton.IsEnabled = canWrite && _selectedProject is not null;
        CreateProjectButton.IsEnabled = canWrite;
        ApplyUpdateButton.IsEnabled = canWrite;
        RefreshProjectsButton.IsEnabled = idle && !_refreshingProjects && _apiClient is not null;
        ImportButton.IsEnabled = idle && _selectedProject is not null;
        ImportButton.Content = _pendingImport is { IsApply: false } ? "Preparing preview…" : "Import loads and airflows";
        ApplyImportButton.IsEnabled = idle;
        ApplyImportButton.Content = _pendingImport is { IsApply: true } ? "Applying…" : "Apply to Revit";
        CancelImportButton.IsEnabled = idle;
        ExportButton.Content = _pendingExport?.Direction == SyncDirection.Update ? "Preparing preview…" : "Preview update";
        CreateProjectButton.Content = _pendingExport?.Direction == SyncDirection.Create ? "Creating…" : "Create new HVAKR project";
        UpdateProjectLinkControls();
    }

    private void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedProject is not { } project || ProjectPicker.SelectedItem is not ProjectListItem item)
        {
            ShowExportCallout("Warning", "Please select a project first.");
            return;
        }

        StartExport(SyncDirection.Update, project.Id, item.Name);
    }

    public void ShowUpdatePreview(PendingUpdate pending)
    {
        _pendingUpdate = pending;
        var preview = pending.Preview;
        var spaces = preview.Changes.Spaces;
        var levels = preview.Changes.Levels;
        PreviewProjectName.Text = pending.ProjectName;
        var spaceSummary = $"Spaces: {spaces.Created.Count} added, {spaces.Updated.Count} updated, {spaces.Deleted.Count} deleted.";
        var levelSummary = levels.Created.Count + levels.Updated.Count + levels.Deleted.Count > 0
            ? $"\nLevels: {levels.Created.Count} added, {levels.Updated.Count} updated, {levels.Deleted.Count} deleted."
            : string.Empty;
        PreviewSummaryText.Text = $"{pending.ExportedSummary}\n" +
            (preview.HasChanges ? spaceSummary + levelSummary : "No space or level changes.") +
            "\nProject information can also be updated.";

        PreviewDeleteCallout.Visibility = preview.DeletesSpaces ? Visibility.Visible : Visibility.Collapsed;
        PreviewDeleteTitle.Text = pending.ExportedSpaceCount == 0
            ? "Empty export: these spaces will be deleted from HVAKR"
            : "These spaces will be deleted from HVAKR";
        PreviewDeleteList.Text = string.Join("\n", spaces.Deleted.Select(DisplayDeletedSpace));

        var skippedCount = preview.SkippedRevitSpaces.Count;
        PreviewSkippedText.Visibility = skippedCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        PreviewSkippedText.Text = $"Skipped Revit spaces: {skippedCount}. They will not be synced or deleted.";
        ApplyUpdateButton.Content = preview.DeletesSpaces ? "Apply update and delete spaces" : "Apply update";

        if (_exportBridge is null)
        {
            LoginView.Visibility = Visibility.Collapsed;
            MainView.Visibility = Visibility.Visible;
            DetailsPanel.Visibility = Visibility.Collapsed;
        }

        UpdatePreviewPanel.Visibility = Visibility.Visible;
        Dispatcher.InvokeAsync(() => UpdatePreviewPanel.BringIntoView(), DispatcherPriority.Loaded);
    }

    private static string DisplayDeletedSpace(RevitDeletedSpace space) =>
        $"• {RevitSyncFormatting.FormatSpaceLabel(space.Before.Number, space.Before.Name)}";

    private async void ApplyUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_canWriteProjects || _refreshingProjects || _pendingUpdate is not { } pending ||
            _applyingUpdate || _changingProjectLink || _pendingExport is not null || _pendingImport is not null) return;

        if (_exportBridge is null)
        {
            ClearUpdatePreview();
            MessageBox.Show("Sample update confirmed. No data was sent to HVAKR.", "HVAKR",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_apiClient is not { } client || _selectedProject?.Id != pending.ProjectId) return;

        var document = _activeDocument;
        var wasLinked = _linkedProjectId == pending.ProjectId;
        _applyingUpdate = true;
        MainView.IsEnabled = false;
        AccountButton.IsEnabled = false;
        try
        {
            var updated = await client.UpdateProjectFromRevitAsync(pending.ProjectId, pending.PayloadJson);
            ClearUpdatePreview();
            var skippedCount = updated.SkippedRevitSpaces.Count;
            var skippedSummary = skippedCount > 0 ? $" Skipped Revit spaces: {skippedCount}." : string.Empty;
            var sameModel = ReferenceEquals(document, _activeDocument);
            var linkSummary = !sameModel && !wasLinked
                ? " The link was not changed because the active Revit model changed."
                : string.Empty;
            ShowExportCallout("Success", $"Updated {pending.ProjectName} from the Revit model.{skippedSummary}{linkSummary}");
            if (sameModel && _linkedProjectId != pending.ProjectId)
                ChangeProjectLink(pending.ProjectId);
        }
        catch (Exception ex)
        {
            ClearUpdatePreview();
            Logger.LogError("Revit → HVAKR update failed", ex);
            ShowExportCallout("Danger", $"Could not confirm the update: {ex.Message}\nPreview the update again before retrying.");
        }
        finally
        {
            AccountButton.IsEnabled = true;
            MainView.IsEnabled = true;
            _applyingUpdate = false;
        }
    }

    private void CancelPreviewButton_Click(object sender, RoutedEventArgs e) => ClearUpdatePreview();

    private void ClearUpdatePreview()
    {
        if (_pendingUpdate is null) return;
        _pendingUpdate = null;
        UpdatePreviewPanel.Visibility = Visibility.Collapsed;
        if (_exportBridge is null)
        {
            DetailsPanel.Visibility = Visibility.Visible;
            UpdateLoggedInState();
        }
    }

    private void CreateProjectButton_Click(object sender, RoutedEventArgs e)
    {
        StartExport(SyncDirection.Create, selectedProjectId: null);
    }

    private void StartExport(SyncDirection direction, string? selectedProjectId, string? selectedProjectName = null)
    {
        if (!_canWriteProjects || _refreshingProjects || _pendingExport is not null || _pendingImport is not null || _changingProjectLink) return;

        ClearExportCallout();
        if (_apiClient is not { } client || !_isLoggedIn)
        {
            ShowExportCallout("Warning", "Please log in first.");
            return;
        }

        if (_exportBridge is null)
        {
            ShowExportRequiresRevitMessage();
            return;
        }

        ClearUpdatePreview();
        ClearImportPreview();
        _pendingExport = (client, direction, _activeDocument);
        UpdateExportButtons();
        _exportBridge.ApiClient = client;
        _exportBridge.SelectedProjectId = selectedProjectId;
        _exportBridge.SelectedProjectName = selectedProjectName;
        _exportBridge.Direction = direction;
        try
        {
            if (_exportBridge.Raise(_activeDocument)) return;
        }
        catch (Exception ex)
        {
            Logger.LogError("Failed to raise the Revit export event", ex);
        }

        _pendingExport = null;
        UpdateExportButtons();
        ShowExportCallout("Danger", "Revit couldn't start the export. Try again.");
    }

    private async Task CompleteExportAsync(ExportResult result)
    {
        var pending = _pendingExport;
        _pendingExport = null;
        UpdateExportButtons();
        if (pending is not { } export || export.Client != _apiClient) return;

        if (result.Preview is { } preview)
        {
            if (ReferenceEquals(export.Document, _activeDocument) && preview.ProjectId == _selectedProject?.Id && !_applyingUpdate)
                ShowUpdatePreview(preview);
            return;
        }

        ShowExportCallout(CalloutIntent(result.Status), result.Message);
        if (export.Direction == SyncDirection.Create && result.Status == ExportStatus.Success)
        {
            if (result.LinkSaved && ReferenceEquals(export.Document, _activeDocument))
                SetDocumentLink(result.CreatedProjectId, _hasActiveDocument, export.Document);
            await RefreshProjectsAsync(updateAccount: false, result.CreatedProjectId, export.Document);
        }
    }

    private async void ImportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingExport is not null || _pendingImport is not null || _changingProjectLink) return;

        ClearExportCallout();
        if (_selectedProject is not { } project || ProjectPicker.SelectedItem is not ProjectListItem item)
        {
            ShowExportCallout("Warning", "Please select a project first.");
            return;
        }

        if (_apiClient is not { } client || !_isLoggedIn)
        {
            ShowExportCallout("Warning", "Please log in first.");
            return;
        }

        if (_exportBridge is not { } bridge)
        {
            ShowExportCallout("Info", "Import requires the HVAKR pane to be running inside Revit.");
            return;
        }

        ClearUpdatePreview();
        ClearImportPreview();
        await RunImportAsync(bridge, client, project.Id, item.Name, reviewedPlan: null);
    }

    private async void ApplyImportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_importPreview is not { } preview || _pendingExport is not null || _pendingImport is not null || _changingProjectLink) return;

        if (_exportBridge is not { } bridge)
        {
            ClearImportPreview();
            MessageBox.Show("Sample import confirmed. The Revit model was not changed.", "HVAKR",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_apiClient is not { } client || _selectedProject?.Id != preview.ProjectId || !ReferenceEquals(preview.Document, _activeDocument))
        {
            ClearImportPreview();
            return;
        }

        ClearExportCallout();
        await RunImportAsync(bridge, client, preview.ProjectId, preview.ProjectName, preview.Plan);
    }

    private void CancelImportButton_Click(object sender, RoutedEventArgs e) => ClearImportPreview();

    /// <summary>
    /// Fetches HVAKR's results and asks Revit to preview them, or, with <paramref name="reviewedPlan"/>, to write them
    /// if they and the model still match what the engineer reviewed. Fetching again at apply rechecks access and split membership.
    /// </summary>
    private async Task RunImportAsync(IExportBridge bridge, Client client, string projectId, string projectName, SpaceImportPlan? reviewedPlan)
    {
        var document = _activeDocument;
        _pendingImport = (client, projectId, projectName, document, reviewedPlan is not null);
        UpdateExportButtons();
        try
        {
            var data = await client.GetSpaceImportDataAsync(projectId);
            // Logged out, or another project was selected, while the results loaded.
            if (client == _apiClient && _selectedProject?.Id == projectId)
            {
                if (!ReferenceEquals(document, _activeDocument))
                    ShowExportCallout("Warning", "The active Revit model changed. Nothing was imported. Try again in the intended model.");
                else if (bridge.RaiseImport(document, data, reviewedPlan))
                    return; // CompleteImport ends the pending state.
                else
                    ShowExportCallout("Danger", "Revit couldn't start the import. Try again.");
            }
        }
        catch (Exception ex)
        {
            Logger.LogError("HVAKR → Revit import failed", ex);
            if (client == _apiClient) ShowExportCallout("Danger", $"Import failed: {ex.Message}\nNothing was imported.");
        }

        _pendingImport = null;
        if (reviewedPlan is not null) ClearImportPreview();
        UpdateExportButtons();
    }

    private void CompleteImport(ImportResult result)
    {
        var pending = _pendingImport;
        _pendingImport = null;
        UpdateExportButtons();
        if (pending is not { } import || import.Client != _apiClient) return;

        if (import.IsApply) ClearImportPreview();
        if (result.Preview is { } plan)
        {
            if (ReferenceEquals(import.Document, _activeDocument) && _selectedProject?.Id == import.ProjectId)
                ShowImportPreview(import.ProjectId, import.ProjectName, plan);
            return;
        }

        ShowExportCallout(CalloutIntent(result.Status), result.Message);
    }

    public void ShowImportPreview(string projectId, string projectName, SpaceImportPlan plan)
    {
        _importPreview = new(projectId, projectName, _activeDocument, plan);
        ImportPreviewProjectName.Text = projectName;
        ImportPreviewSummary.Text = plan.Summary;
        ImportPreviewSpaces.ItemsSource = plan.Spaces;
        ImportPreviewSpacesScroller.Visibility = plan.Spaces.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ImportPreviewNotes.Text = string.Join("\n", plan.Notes);
        ImportPreviewNotes.Visibility = plan.Notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ApplyImportButton.Visibility = plan.Writes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        CancelImportButton.Content = plan.Writes.Count > 0 ? "Cancel" : "Close";

        if (_exportBridge is null)
        {
            LoginView.Visibility = Visibility.Collapsed;
            MainView.Visibility = Visibility.Visible;
            DetailsPanel.Visibility = Visibility.Collapsed;
        }

        ImportPreviewPanel.Visibility = Visibility.Visible;
        Dispatcher.InvokeAsync(() => ImportPreviewPanel.BringIntoView(), DispatcherPriority.Loaded);
    }

    private void ClearImportPreview()
    {
        if (_importPreview is null) return;
        _importPreview = null;
        ImportPreviewPanel.Visibility = Visibility.Collapsed;
        ImportPreviewSpaces.ItemsSource = null;
        if (_exportBridge is null)
        {
            DetailsPanel.Visibility = Visibility.Visible;
            UpdateLoggedInState();
        }
    }

    private static string CalloutIntent(ExportStatus status) => status switch
    {
        ExportStatus.Success => "Success",
        ExportStatus.Warning => "Warning",
        ExportStatus.Error => "Danger",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    private void ShowExportRequiresRevitMessage() =>
        ShowExportCallout("Info", "Export requires the HVAKR pane to be running inside Revit.");

    private void ShowExportCallout(string intent, string message)
    {
        ExportCallout.SetResourceReference(Border.BackgroundProperty, $"Callout{intent}Background");
        ExportCalloutMessage.SetResourceReference(TextBlock.ForegroundProperty, $"Callout{intent}Text");
        ExportCalloutIcon.SetResourceReference(System.Windows.Shapes.Path.FillProperty, $"Callout{intent}Text");
        ExportCalloutIcon.Data = (Geometry)FindResource($"IconCallout{intent}");
        ExportCalloutMessage.Text = message;
        ExportCallout.Visibility = Visibility.Visible;
        Dispatcher.InvokeAsync(() =>
        {
            if (!ExportCallout.IsVisible) return;

            ExportCallout.BringIntoView();
            UIElementAutomationPeer.CreatePeerForElement(ExportCalloutMessage)
                ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }, DispatcherPriority.Loaded);
    }

    private void ClearExportCallout() => ExportCallout.Visibility = Visibility.Collapsed;

    private void DismissExportCalloutButton_Click(object sender, RoutedEventArgs e) => ClearExportCallout();

    private sealed record ImportPreview(string ProjectId, string ProjectName, object? Document, SpaceImportPlan Plan);

    private interface IExportBridge
    {
        Client? ApiClient { get; set; }
        string? SelectedProjectId { get; set; }
        string? SelectedProjectName { get; set; }
        SyncDirection Direction { get; set; }
        event Action<ExportResult>? Completed;
        event Action<object?, ProjectLinkResult>? ProjectLinkCompleted;
        bool Raise(object? document);
        bool RaiseProjectLink(object? document, string? projectId);
        event Action<ImportResult>? ImportCompleted;
        bool RaiseImport(object? document, SpaceImportData data, SpaceImportPlan? reviewedPlan);
    }

    private sealed class RevitExportBridge : IExportBridge
    {
        private readonly ExportHandler _handler = new();
        private readonly ProjectLinkHandler _projectLinkHandler = new();
        private readonly ExternalEvent _event;
        private readonly ImportHandler _importHandler = new();
        private readonly ExternalEvent _projectLinkEvent;
        private readonly ExternalEvent _importEvent;

        public RevitExportBridge()
        {
            _event = ExternalEvent.Create(_handler);
            _projectLinkEvent = ExternalEvent.Create(_projectLinkHandler);
            _importEvent = ExternalEvent.Create(_importHandler);
        }

        public Client? ApiClient
        {
            get => _handler.ApiClient;
            set => _handler.ApiClient = value;
        }

        public string? SelectedProjectId
        {
            get => _handler.SelectedProjectId;
            set => _handler.SelectedProjectId = value;
        }

        public string? SelectedProjectName
        {
            get => _handler.SelectedProjectName;
            set => _handler.SelectedProjectName = value;
        }

        public SyncDirection Direction
        {
            get => _handler.Direction;
            set => _handler.Direction = value;
        }

        public event Action<ExportResult>? Completed
        {
            add => _handler.Completed += value;
            remove => _handler.Completed -= value;
        }

        public event Action<object?, ProjectLinkResult>? ProjectLinkCompleted
        {
            add => _projectLinkHandler.Completed += value;
            remove => _projectLinkHandler.Completed -= value;
        }

        public bool Raise(object? document)
        {
            _handler.ExpectedDocument = (Autodesk.Revit.DB.Document?)document;
            return _event.Raise() == ExternalEventRequest.Accepted;
        }

        public bool RaiseProjectLink(object? document, string? projectId)
        {
            _projectLinkHandler.ExpectedDocument = (Autodesk.Revit.DB.Document?)document;
            _projectLinkHandler.ProjectId = projectId;
            return _projectLinkEvent.Raise() == ExternalEventRequest.Accepted;
        }

        public event Action<ImportResult>? ImportCompleted
        {
            add => _importHandler.Completed += value;
            remove => _importHandler.Completed -= value;
        }

        public bool RaiseImport(object? document, SpaceImportData data, SpaceImportPlan? reviewedPlan)
        {
            _importHandler.ExpectedDocument = (Autodesk.Revit.DB.Document?)document;
            _importHandler.Data = data;
            _importHandler.ReviewedPlan = reviewedPlan;
            return _importEvent.Raise() == ExternalEventRequest.Accepted;
        }
    }
}
