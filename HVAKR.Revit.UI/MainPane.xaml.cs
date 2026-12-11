using System.Net;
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
    private readonly IExportBridge? _exportBridge;

    private HttpClient? _httpClient;
    private Client? _apiClient;
    private Dictionary<string, ProjectSummary> _projectsById = new();
    private ProjectSummary? _selectedProject;
    private bool _isLoggedIn;

    public MainPane() : this(new RevitExportBridge())
    {
    }

    private MainPane(IExportBridge? exportBridge)
    {
        InitializeComponent();
        VersionText.Text = $"v{typeof(MainPane).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion}";
        _exportBridge = exportBridge;
        UpdateLoggedInState();
    }

    public static MainPane CreateForHarness() => new(exportBridge: null);

    public void ApplyTheme(bool dark) =>
        Resources.MergedDictionaries[0] = new ResourceDictionary
        {
            Source = new Uri($"/HVAKR.Revit.UI;component/Themes/{(dark ? "Dark" : "Light")}.xaml", UriKind.Relative),
        };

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

        LoginError.Visibility = Visibility.Collapsed;
        LoginButton.IsEnabled = false;
        LoginButton.Content = "Logging in…";
        try
        {
            await LoginAsync(apiKey);
        }
        catch (Exception ex)
        {
            Logger.LogError("Login failed", ex);
            Logout();
            ShowLoginError(ex is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }
                ? "That access token isn't valid."
                : "Couldn't log in. Check your connection and try again.");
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
        if (projects.Count == 0)
        {
            Logout();
            ShowLoginError("No projects found for this account.");
            return;
        }

        var name = $"{me.FirstName} {me.LastName}".Trim();
        AccountName.Text = name.Length > 0 ? name : me.Email ?? string.Empty;
        AccountEmail.Text = me.Email ?? string.Empty;
        AvatarInitials.Text = GetInitials(me);
        AccountButton.ToolTip = AccountName.Text;

        _projectsById = projects.ToDictionary(project => project.Id);
        ProjectPicker.ItemsSource = projects
            .Select(p => new ProjectListItem(p.Id, p.Name ?? p.Number ?? p.Id))
            .ToList();
        ProjectPicker.SelectedIndex = 0;

        _isLoggedIn = true;
        UpdateLoggedInState();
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
        Logout();
        ApiKeyBox.Focus();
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
        if (ProjectPicker.SelectedItem is not ProjectListItem item) return;
        _selectedProject = null;
        AddressLabel.Text = string.Empty;
        ExportButton.IsEnabled = false;

        if (!_projectsById.TryGetValue(item.Id, out var project)) return;

        _selectedProject = project;
        AddressLabel.Text = project.Address ?? string.Empty;
        ExportButton.IsEnabled = true;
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

    private interface IExportBridge
    {
        Client? ApiClient { get; set; }
        string? SelectedProjectId { get; set; }
        SyncDirection Direction { get; set; }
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

        public void Raise() => _event.Raise();
    }
}
