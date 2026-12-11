using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HVAKR.Api;
using HVAKR.Api.Models;
using HVAKR.Api.Updates;
using ExternalEvent = Autodesk.Revit.UI.ExternalEvent;

namespace HVAKR.Revit.UI;

public partial class MainPane : UserControl
{
    private const string PrivacyPolicyUrl = "https://www.hvakr.com/privacy";

    private readonly IExportBridge? _exportBridge;
    private readonly UpdateService _updateService = new();
    private readonly CredentialStore _credentialStore = new();
    private readonly bool _canInstallUpdates;

    private HttpClient? _httpClient;
    private Client? _apiClient;
    private Dictionary<string, ProjectSummary> _projectsById = new();
    private ProjectSummary? _selectedProject;
    private bool _isLoggedIn;
    private bool _retryingFailedUpdate;

    public MainPane() : this(new RevitExportBridge())
    {
    }

    private MainPane(IExportBridge? exportBridge)
    {
        InitializeComponent();
        VersionText.Text = $"v{_updateService.CurrentVersion}";
        _exportBridge = exportBridge;
        _canInstallUpdates = exportBridge is not null;
        if (exportBridge is not null)
            exportBridge.ProjectCreated += projectId => Dispatcher.InvokeAsync(() => RefreshProjectsAsync(projectId));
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

        if (ShowSavedUpdateStatus()) return;

        CheckForUpdatesButton.IsEnabled = false;
        try
        {
            var result = await _updateService.CheckAsync(force: false);
            if (result.Outcome == UpdateCheckOutcome.Ready || result.Outcome == UpdateCheckOutcome.Throttled)
                ShowReadyUpdate(result.State);
        }
        finally
        {
            CheckForUpdatesButton.IsEnabled = true;
        }
    }

    private void UpdateLoggedInState()
    {
        LoginView.Visibility = _isLoggedIn ? Visibility.Collapsed : Visibility.Visible;
        MainView.Visibility = _isLoggedIn ? Visibility.Visible : Visibility.Collapsed;
        HeaderLogo.Visibility = _isLoggedIn ? Visibility.Visible : Visibility.Collapsed;
        AccountButton.Visibility = _isLoggedIn ? Visibility.Visible : Visibility.Collapsed;
        UpdateBanner.Margin = _isLoggedIn ? new Thickness(12, 0, 12, 12) : new Thickness(12);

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
        _isLoggedIn = false;
        _apiClient = null;
        _selectedProject = null;
        _projectsById = new Dictionary<string, ProjectSummary>();
        _httpClient?.Dispose();
        _httpClient = null;
        UpdateLoggedInState();
    }

    private void ProjectPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProjectPicker.SelectedItem is not ProjectListItem) return;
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
        if (_selectedProject is null)
        {
            MessageBox.Show("Please select a project first.", "HVAKR", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_exportBridge is null)
        {
            ShowExportRequiresRevitMessage();
            return;
        }

        _exportBridge.ApiClient = _apiClient;
        _exportBridge.SelectedProjectId = _selectedProject.Id;
        _exportBridge.Direction = SyncDirection.Update;
        _exportBridge.Raise();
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

        _exportBridge.ApiClient = _apiClient;
        _exportBridge.SelectedProjectId = null;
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

    private bool ShowSavedUpdateStatus()
    {
        var status = _updateService.LoadStatus();
        if (status is null) return false;

        if (status.Succeeded)
        {
            MessageBox.Show(
                $"HVAKR Revit Plugin {status.Version} was installed successfully.",
                "HVAKR",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            _updateService.AcknowledgeSuccessfulUpdate(status);
            return false;
        }

        _retryingFailedUpdate = true;
        UpdateMessage.Text = $"Update {status.Version} failed: {status.Error}";
        UpdatePrimaryButton.Content = "Retry";
        UpdatePrimaryButton.IsEnabled = _canInstallUpdates;
        ReleaseNotesButton.Visibility = Visibility.Collapsed;
        UpdateLaterButton.Visibility = Visibility.Visible;
        UpdateBanner.Visibility = Visibility.Visible;
        return true;
    }

    private void ShowReadyUpdate(UpdateState state)
    {
        if (state.ReadyVersion is null || state.ReadyVersion == state.DismissedVersion) return;

        _retryingFailedUpdate = false;
        UpdateMessage.Text = $"HVAKR Revit Plugin {state.ReadyVersion} is ready to install.";
        UpdatePrimaryButton.Content = "Install after Revit closes";
        UpdatePrimaryButton.IsEnabled = _canInstallUpdates;
        ReleaseNotesButton.Visibility = string.IsNullOrWhiteSpace(state.ReleaseNotesUrl)
            ? Visibility.Collapsed
            : Visibility.Visible;
        UpdateLaterButton.Visibility = Visibility.Visible;
        UpdateBanner.Visibility = Visibility.Visible;
    }

    private async void CheckForUpdatesButton_Click(object sender, RoutedEventArgs e)
    {
        CheckForUpdatesButton.IsEnabled = false;
        CheckForUpdatesButton.ToolTip = "Checking for updates…";
        try
        {
            var result = await _updateService.CheckAsync(force: true);
            if (result.Outcome == UpdateCheckOutcome.Ready)
            {
                ShowReadyUpdate(result.State);
            }
            else if (result.Outcome == UpdateCheckOutcome.Current)
            {
                MessageBox.Show("HVAKR Revit Plugin is up to date.", "HVAKR", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else if (result.Outcome == UpdateCheckOutcome.Failed)
            {
                MessageBox.Show($"The update check failed: {result.Error}", "HVAKR", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally
        {
            CheckForUpdatesButton.ToolTip = "Check for updates";
            CheckForUpdatesButton.IsEnabled = true;
        }
    }

    private void UpdatePrimaryButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _updateService.LaunchUpdater(Environment.ProcessId);
            _updateService.ClearStatus();
            UpdateMessage.Text = _retryingFailedUpdate
                ? "The update will retry after every Revit process closes."
                : "The update will install after every Revit process closes.";
            UpdatePrimaryButton.IsEnabled = false;
            ReleaseNotesButton.Visibility = Visibility.Collapsed;
            UpdateLaterButton.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            Logger.LogError("Failed to launch updater", ex);
            MessageBox.Show($"The updater could not start: {ex.Message}", "HVAKR", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ReleaseNotesButton_Click(object sender, RoutedEventArgs e)
    {
        var url = _updateService.LoadState().ReleaseNotesUrl;
        if (string.IsNullOrWhiteSpace(url)) return;
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private void UpdateLaterButton_Click(object sender, RoutedEventArgs e)
    {
        _updateService.DismissReadyUpdate();
        UpdateBanner.Visibility = Visibility.Collapsed;
    }

    private interface IExportBridge
    {
        Client? ApiClient { get; set; }
        string? SelectedProjectId { get; set; }
        SyncDirection Direction { get; set; }
        event Action<string?>? ProjectCreated;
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

        public void Raise() => _event.Raise();
    }
}
