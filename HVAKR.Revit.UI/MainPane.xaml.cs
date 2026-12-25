using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HVAKR.Api;
using HVAKR.Api.Models;
using ExternalEvent = Autodesk.Revit.UI.ExternalEvent;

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
            exportBridge.ProjectCreated += projectId => Dispatcher.InvokeAsync(() => RefreshProjectsAsync(projectId));
            exportBridge.UpdatePreviewReady += pending =>
            {
                var client = exportBridge.ApiClient;
                Dispatcher.InvokeAsync(() =>
                {
                    if (_isLoggedIn && client == _apiClient && pending.ProjectId == _selectedProject?.Id && !_applyingUpdate)
                        ShowUpdatePreview(pending);
                });
            };
        }
        UpdateLoggedInState();
        Loaded += MainPane_Loaded;
    }

    public static MainPane CreateForHarness() => new(exportBridge: null);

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
        var me = meTask.Result;
        var projects = projectsTask.Result;

        var name = $"{me.FirstName} {me.LastName}".Trim();
        AccountName.Text = name.Length > 0 ? name : me.Email ?? string.Empty;
        AccountEmail.Text = me.Email ?? string.Empty;
        AvatarInitials.Text = GetInitials(me);
        AccountButton.ToolTip = AccountName.Text;

        ShowProjects(projects, selectedId: null);

        _isLoggedIn = true;
        UpdateLoggedInState();
    }

    // Shows the project list after login and after Create new HVAKR project, selecting selectedId when it is listed.
    private void ShowProjects(List<ProjectSummary> projects, string? selectedId)
    {
        _projectsById = projects.Where(project => !project.IsArchived).ToDictionary(project => project.Id);
        var items = _projectsById.Values
            .Select(p => new ProjectListItem(p.Id, p.Name ?? p.Number ?? p.Id))
            .ToList();
        ProjectPicker.ItemsSource = items;

        // An account with no projects still logs in, so it can create its first project from the model.
        var hasProjects = items.Count > 0;
        ProjectPicker.IsEnabled = hasProjects;
        NoProjectsText.Visibility = hasProjects ? Visibility.Collapsed : Visibility.Visible;
        AddressField.Visibility = hasProjects ? Visibility.Visible : Visibility.Collapsed;
        ProjectPicker.SelectedIndex = hasProjects ? Math.Max(0, items.FindIndex(item => item.Id == selectedId)) : -1;
        // A new list can keep an equal ProjectListItem selected without raising SelectionChanged, so sync here too.
        ShowSelectedProject();
    }

    // Runs on the pane's dispatcher after ExportHandler creates a project, so the new project is listed and selected.
    private async Task RefreshProjectsAsync(string? createdProjectId)
    {
        if (_apiClient is not { } client) return;
        try
        {
            var projects = await client.GetProjectsAsync();
            if (client != _apiClient) return; // logged out, or logged in again, while the list loaded
            ShowProjects(projects, createdProjectId ?? _selectedProject?.Id);
        }
        catch (Exception ex)
        {
            // The project was created and the user was told so; only the list is stale until the next login.
            Logger.LogError("Project list refresh after create failed", ex);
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

    private static string GetInitials(MeUser me)
    {
        var initials = string.Concat(new[] { me.FirstName, me.LastName }
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .Select(part => char.ToUpperInvariant(part!.Trim()[0])));
        if (initials.Length > 0) return initials;
        return string.IsNullOrEmpty(me.Email) ? "?" : char.ToUpperInvariant(me.Email[0]).ToString();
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
        _isLoggedIn = false;
        _apiClient = null;
        if (_exportBridge is not null) _exportBridge.ApiClient = null;
        _selectedProject = null;
        _projectsById = new Dictionary<string, ProjectSummary>();
        _httpClient?.Dispose();
        _httpClient = null;
        UpdateLoggedInState();
    }

    private void ProjectPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ClearUpdatePreview();
        ShowSelectedProject();
    }

    private void ShowSelectedProject()
    {
        _selectedProject = ProjectPicker.SelectedItem is ProjectListItem item && _projectsById.TryGetValue(item.Id, out var project)
            ? project
            : null;
        AddressLabel.Text = _selectedProject?.Address ?? string.Empty;
        ExportButton.IsEnabled = _selectedProject is not null;
    }

    private void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedProject is not { } project || ProjectPicker.SelectedItem is not ProjectListItem item)
        {
            MessageBox.Show("Please select a project first.", "HVAKR", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_exportBridge is null)
        {
            ShowExportRequiresRevitMessage();
            return;
        }

        ClearUpdatePreview();
        _exportBridge.ApiClient = _apiClient;
        _exportBridge.SelectedProjectId = project.Id;
        _exportBridge.SelectedProjectName = item.Name;
        _exportBridge.Direction = SyncDirection.Update;
        _exportBridge.Raise();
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
        UpdatePreviewPanel.BringIntoView();
    }

    private static string DisplayDeletedSpace(RevitDeletedSpace space) =>
        $"• {RevitSyncFormatting.FormatSpaceLabel(space.Before.Number, space.Before.Name)}";

    private async void ApplyUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate is not { } pending || _applyingUpdate) return;

        if (_exportBridge is null)
        {
            ClearUpdatePreview();
            MessageBox.Show("Sample update confirmed. No data was sent to HVAKR.", "HVAKR",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_apiClient is not { } client || _selectedProject?.Id != pending.ProjectId) return;

        _applyingUpdate = true;
        MainView.IsEnabled = false;
        AccountButton.IsEnabled = false;
        try
        {
            var updated = await client.UpdateProjectFromRevitAsync(pending.ProjectId, pending.PayloadJson);
            ClearUpdatePreview();
            var skippedCount = updated.SkippedRevitSpaces.Count;
            var skippedSummary = skippedCount > 0 ? $" Skipped Revit spaces: {skippedCount}." : string.Empty;
            MessageBox.Show($"Updated {pending.ProjectName} from the Revit model.{skippedSummary}", "HVAKR",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ClearUpdatePreview();
            Logger.LogError("Revit → HVAKR update failed", ex);
            MessageBox.Show($"Could not confirm the update: {ex.Message}\nPreview the update again before retrying.", "HVAKR",
                MessageBoxButton.OK, MessageBoxImage.Warning);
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
        if (!_isLoggedIn)
        {
            MessageBox.Show("Please log in first.", "HVAKR", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_exportBridge is null)
        {
            ShowExportRequiresRevitMessage();
            return;
        }

        ClearUpdatePreview();
        _exportBridge.ApiClient = _apiClient;
        _exportBridge.SelectedProjectId = null;
        _exportBridge.SelectedProjectName = null;
        _exportBridge.Direction = SyncDirection.Create;
        _exportBridge.Raise();
    }

    private static void ShowExportRequiresRevitMessage()
    {
        MessageBox.Show(
            "Export requires the HVAKR pane to be running inside Revit.",
            "HVAKR",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private interface IExportBridge
    {
        Client? ApiClient { get; set; }
        string? SelectedProjectId { get; set; }
        string? SelectedProjectName { get; set; }
        SyncDirection Direction { get; set; }
        event Action<string?>? ProjectCreated;
        event Action<PendingUpdate>? UpdatePreviewReady;
        void Raise();
    }

    private sealed class RevitExportBridge : IExportBridge
    {
        private readonly ExportHandler _handler = new();
        private readonly ExternalEvent _event;

        public RevitExportBridge()
        {
            _event = ExternalEvent.Create(_handler);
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

        public event Action<string?>? ProjectCreated
        {
            add => _handler.ProjectCreated += value;
            remove => _handler.ProjectCreated -= value;
        }

        public event Action<PendingUpdate>? UpdatePreviewReady
        {
            add => _handler.UpdatePreviewReady += value;
            remove => _handler.UpdatePreviewReady -= value;
        }

        public void Raise() => _event.Raise();
    }
}
