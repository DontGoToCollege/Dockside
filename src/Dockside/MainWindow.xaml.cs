using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Dockside.Core;
using Microsoft.Win32;

namespace Dockside;

public partial class MainWindow : Window
{
    readonly ObservableCollection<AppCard> cards = [];
    readonly ObservableCollection<CatalogCard> shown = [];
    readonly ObservableCollection<HubCard> hub = [];
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly Settings settings = Settings.Load();
    List<CatalogCard> catalog = [];
    Func<Task>? overlayAction;
    bool ready, refreshing, closing;

    static string Version => Assembly.GetExecutingAssembly().GetName().Version!.ToString(3);

    public MainWindow()
    {
        InitializeComponent();
        Theme.TitleBar(this);
        AppsList.ItemsSource = cards;
        CatalogList.ItemsSource = shown;
        HubList.ItemsSource = hub;
        VersionText.Text = Version;
        Title = "Dockside " + Version;
        KeepRunning.IsChecked = settings.KeepRunning;
        StartWithWindows.IsChecked = Settings.StartWithWindows;
        Nav.SelectedIndex = 0;

        // shortcut: asks the engine every 3 seconds while My apps is in front, upgrade to following "docker events" if that ever feels slow.
        timer.Tick += async (_, _) => { if (IsActive && Nav.SelectedIndex == 0) await RefreshApps(); };
        Activated += async (_, _) => await RefreshApps();
        Loaded += async (_, _) => await Prepare();
        Closing += OnClosing;
    }

    // ---- Getting the engine ready ----

    async Task Prepare()
    {
        ready = false;
        timer.Stop();
        ShowOverlay("Getting things ready…", "Checking the engine", working: true);
        try
        {
            var state = await Engine.GetState();
            if (state == EngineState.NoWsl)
            {
                ShowOverlay("One Windows feature needs turning on",
                    "Dockside runs apps using a part of Windows called WSL, and it's off on this PC. Turning it on is a one-time step. Windows will ask for permission and may ask you to restart.",
                    action: "Turn it on", onAction: TurnOnWsl);
                return;
            }
            if (state == EngineState.NotInstalled)
            {
                await Engine.Install(s => OverlayText.Text = s);
                state = EngineState.Stopped;
            }
            if (state == EngineState.Stopped)
            {
                OverlayText.Text = "Starting the engine…";
                await Engine.Start();
            }
            ready = true;
            HideOverlay();
            LoadCatalog();
            await RefreshApps();
            timer.Start();
        }
        catch (Exception ex)
        {
            ShowOverlay("Dockside couldn't get ready", ex.Message, action: "Try again", onAction: Prepare);
        }
    }

    async Task TurnOnWsl()
    {
        ShowOverlay("Turning on the Windows feature…", "Say Yes when Windows asks for permission.", working: true);
        try { await Engine.InstallWsl(); }
        catch (Win32Exception) { /* they said No */ }

        if (await Engine.GetState() == EngineState.NoWsl)
            ShowOverlay("Almost there", "If Windows finished installing, restart your PC and open Dockside again. If you said No by mistake, try once more.",
                action: "Try again", onAction: TurnOnWsl);
        else
            await Prepare();
    }

    async Task TurnOff()
    {
        ready = false;
        timer.Stop();
        ShowOverlay("Turning off the engine…", "Stopping your apps safely", working: true);
        await Engine.Stop();
        ShowOverlay("The engine is off", "Your apps are stopped and Dockside isn't using your PC's memory. Turn it back on and they start again.",
            action: "Turn on", onAction: Prepare);
    }

    async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (settings.KeepRunning || closing || !ready) return;
        e.Cancel = true;
        closing = true;
        Hide();
        await Engine.Stop();
        Close();
    }

    // ---- The overlay: setup, progress and messages ----

    void ShowOverlay(string title, string text, bool working = false, string? action = null, Func<Task>? onAction = null, bool details = false)
    {
        OverlayTitle.Text = title;
        OverlayText.Text = text;
        OverlayBar.IsIndeterminate = working;
        OverlayBar.Visibility = working ? Visibility.Visible : Visibility.Collapsed;
        overlayAction = onAction;
        OverlayAction.Content = action;
        OverlayAction.Visibility = action != null ? Visibility.Visible : Visibility.Collapsed;
        OverlayDetailsButton.Visibility = details ? Visibility.Visible : Visibility.Collapsed;
        OverlayDetails.Visibility = Visibility.Collapsed;
        Overlay.Visibility = Visibility.Visible;
    }

    void HideOverlay()
    {
        OverlayBar.IsIndeterminate = false;
        Overlay.Visibility = Visibility.Collapsed;
    }

    async void OverlayAction_Click(object sender, RoutedEventArgs e)
    {
        if (overlayAction is { } action) await action();
        else HideOverlay();
    }

    void OverlayDetailsButton_Click(object sender, RoutedEventArgs e)
    {
        OverlayDetailsButton.Visibility = Visibility.Collapsed;
        OverlayDetails.Visibility = Visibility.Visible;
        OverlayDetails.ScrollToEnd();
    }

    /// <summary>Runs something slow behind the overlay, turning the engine's output into a plain "what's happening" line.</summary>
    async Task<bool> Work(string title, Func<Action<string>, Task> job)
    {
        OverlayDetails.Clear();
        ShowOverlay(title, "Starting…", working: true, details: true);
        void Log(string line) => Dispatcher.BeginInvoke(() =>
        {
            OverlayDetails.AppendText(line + "\n");
            if (OverlayDetails.Visibility == Visibility.Visible) OverlayDetails.ScrollToEnd();
            if (Phase(line) is { } phase) OverlayText.Text = phase;
        });

        try
        {
            await job(Log);
            HideOverlay();
            return true;
        }
        catch (Exception ex)
        {
            ShowOverlay("That didn't work", ex.Message, action: "OK", details: OverlayDetails.Text.Length > 0);
            return false;
        }
        finally
        {
            await RefreshApps();
        }
    }

    static string? Phase(string line) =>
        line.Contains("Stopp") || line.Contains("Remov") ? "Tidying up…"
        : line.Contains("Cloning") ? "Downloading the project…"
        : line.Contains("Pull") || line.Contains("Download") || line.Contains("Extract") ? "Downloading…"
        : line.StartsWith('#') || line.Contains("Build") || line.Contains("Built") ? "Building…"
        : line.Contains("Creat") || line.Contains("Start") ? "Starting it up…"
        : null;

    // ---- Navigation ----

    void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var pages = new FrameworkElement[] { PageApps, PageGet, PageMake, PageSettings };
        for (var i = 0; i < pages.Length; i++)
            pages[i].Visibility = i == Nav.SelectedIndex ? Visibility.Visible : Visibility.Collapsed;
        if (Nav.SelectedIndex == 0) _ = RefreshApps();
        if (Nav.SelectedIndex == 3) _ = ShowSpace();
    }

    void GoGet_Click(object sender, RoutedEventArgs e) => Nav.SelectedIndex = 1;

    // ---- My apps ----

    async Task RefreshApps()
    {
        if (!ready || refreshing) return;
        refreshing = true;
        try
        {
            var apps = Apps.All();
            var status = await Apps.Status();
            for (var i = cards.Count - 1; i >= 0; i--)
                if (apps.All(a => a.Id != cards[i].App.Id)) cards.RemoveAt(i);
            foreach (var app in apps)
            {
                var card = cards.FirstOrDefault(c => c.App.Id == app.Id);
                if (card == null) cards.Add(card = new AppCard(app));
                status.TryGetValue(app.Id, out var s);
                card.Update(app, s);
            }
            AppsEmpty.Visibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var c in catalog) c.Installed = apps.Any(a => a.Source == "catalog" && a.Origin == c.App.Id);
        }
        catch { /* the engine is busy or was just turned off; the next tick tries again */ }
        finally { refreshing = false; }
    }

    static AppCard CardOf(object sender) => (AppCard)((FrameworkElement)sender).DataContext;

    void Open_Click(object sender, RoutedEventArgs e)
    {
        if (CardOf(sender).Url is { } url) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    async void Toggle_Click(object sender, RoutedEventArgs e)
    {
        var card = CardOf(sender);
        var stop = card.IsRunning;
        card.SetBusy(stop ? "Stopping…" : "Starting…");
        try
        {
            if (stop) await Apps.Stop(card.App, _ => { });
            else await Apps.Start(card.App, _ => { });
        }
        catch (Exception ex)
        {
            ShowOverlay($"{card.Name} couldn't {(stop ? "stop" : "start")}", ex.Message, action: "OK");
        }
        finally
        {
            card.SetBusy(null);
            await RefreshApps();
        }
    }

    void More_Click(object sender, RoutedEventArgs e)
    {
        var card = CardOf(sender);
        var menu = new ContextMenu { PlacementTarget = (Button)sender, Placement = PlacementMode.Bottom };
        void Add(string header, Action act)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => act();
            menu.Items.Add(item);
        }

        Add("See what it's doing", () => Dialogs.ShowActivity(this, card.App));
        var recipe = Path.Combine(Apps.Dir(card.App.Id), "compose.yaml");
        if (File.Exists(recipe)) Add("Edit its recipe (advanced; Stop then Start to apply)", () => Process.Start("notepad.exe", $"\"{recipe}\""));
        Add("Remove…", async () =>
        {
            if (Dialogs.ConfirmRemove(this, card.Name) is { } deleteData)
                await Work($"Removing {card.Name}…", log => Apps.Remove(card.App, deleteData, log));
        });
        menu.IsOpen = true;
    }

    // ---- Get apps ----

    void LoadCatalog()
    {
        SetCatalog(Catalog.Load());
        _ = Update();

        async Task Update()
        {
            if (await Catalog.Refresh() is { } fresh) SetCatalog(fresh);
        }
    }

    void SetCatalog(List<CatalogApp> apps)
    {
        catalog = apps.Select(a => new CatalogCard(a)).ToList();
        Filter();
        _ = RefreshApps();
    }

    // One box does everything: it filters the built-in list, offers Docker Hub, or recognises a project link.
    void Filter()
    {
        var text = Search.Text.Trim();
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        var git = Recipes.GitUrl(text);
        GitBox.Visibility = git != null ? Visibility.Visible : Visibility.Collapsed;
        if (git != null) GitTitle.Text = $"Install “{git.Value.Name}” from its project page";

        shown.Clear();
        if (git == null)
            foreach (var c in catalog.Where(c => text.Length == 0 || $"{c.Name} {c.Category} {c.Tagline}".Contains(text, StringComparison.OrdinalIgnoreCase)))
                shown.Add(c);

        hub.Clear();
        HubNote.Visibility = Visibility.Collapsed;
        HubButton.Visibility = git == null && text.Length >= 2 ? Visibility.Visible : Visibility.Collapsed;
        HubButton.Content = $"Search Docker Hub for “{text}”";
    }

    void Search_TextChanged(object sender, TextChangedEventArgs e) => Filter();

    async void Search_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (GitBox.Visibility == Visibility.Visible) await InstallFromLink();
        else await HubSearch();
    }

    async void HubSearch_Click(object sender, RoutedEventArgs e) => await HubSearch();

    async Task HubSearch()
    {
        var text = Search.Text.Trim();
        if (text.Length < 2 || !HubButton.IsEnabled) return;
        HubButton.IsEnabled = false;
        HubButton.Content = "Searching…";
        var r = await Engine.Docker("search", "--limit", "25", "--format", "json", text);
        HubButton.IsEnabled = true;
        HubButton.Content = $"Search Docker Hub for “{text}”";

        static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.ToString() : "";
        hub.Clear();
        if (r.Ok)
            foreach (var line in r.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var e = doc.RootElement;
                    var official = Str(e, "IsOfficial").Equals("true", StringComparison.OrdinalIgnoreCase);
                    hub.Add(new HubCard(Str(e, "Name"), Str(e, "Description"), "★ " + Str(e, "StarCount"), official ? Visibility.Visible : Visibility.Collapsed));
                }
                catch (JsonException) { /* a line that isn't a result */ }
            }

        HubNote.Text = !r.Ok ? "Docker Hub couldn't be reached. Check your internet connection."
            : hub.Count == 0 ? "Nothing on Docker Hub matches that."
            : "These come from Docker Hub, a public library anyone can add to. Ones marked Official are in Docker's own reviewed collection; be sure you trust the others before installing.";
        HubNote.Visibility = Visibility.Visible;
    }

    async void CatalogInstall_Click(object sender, RoutedEventArgs e)
    {
        var app = ((CatalogCard)((FrameworkElement)sender).DataContext).App;
        if (Dialogs.Ask(this, app) is not { } answers) return;
        if (await Work($"Getting {app.Name}…", log => Apps.InstallCatalog(app, answers, log))) Nav.SelectedIndex = 0;
    }

    async void HubInstall_Click(object sender, RoutedEventArgs e)
    {
        var image = ((HubCard)((FrameworkElement)sender).DataContext).Name;
        if (await Work($"Getting {image}…", log => Apps.InstallImage(image, log))) Nav.SelectedIndex = 0;
    }

    async void GitInstall_Click(object sender, RoutedEventArgs e) => await InstallFromLink();

    async Task InstallFromLink()
    {
        var link = Search.Text;
        if (!await Work("Getting the project…", log => Apps.InstallGitHub(link, log))) return;
        Search.Clear();
        Nav.SelectedIndex = 0;
    }

    // ---- Make your own ----

    async void PickFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Pick the folder to turn into an app" };
        if (dialog.ShowDialog(this) != true) return;
        var folder = dialog.FolderName;
        if (await Work($"Setting up {new DirectoryInfo(folder).Name}…", log => Apps.InstallFolder(folder, log))) Nav.SelectedIndex = 0;
    }

    // ---- Settings ----

    void KeepRunning_Click(object sender, RoutedEventArgs e)
    {
        settings.KeepRunning = KeepRunning.IsChecked == true;
        settings.Save();
    }

    void StartWithWindows_Click(object sender, RoutedEventArgs e) => Settings.StartWithWindows = StartWithWindows.IsChecked == true;

    async void EngineOff_Click(object sender, RoutedEventArgs e) => await TurnOff();

    async void Cleanup_Click(object sender, RoutedEventArgs e)
    {
        // Only things no app refers to. Stopped apps keep their downloads and their data.
        await Work("Freeing up space…", async log =>
        {
            await Engine.In(["docker", "image", "prune", "-af"], log);
            await Engine.In(["docker", "builder", "prune", "-af"], log);
        });
        await ShowSpace();
    }

    async Task ShowSpace()
    {
        if (!ready) return;
        var sizes = new Dictionary<string, string>();
        var df = await Engine.Docker("system", "df", "--format", "json");
        foreach (var line in df.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                sizes[doc.RootElement.GetProperty("Type").GetString() ?? ""] = doc.RootElement.GetProperty("Size").GetString() ?? "";
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException) { /* skip a line we can't read */ }
        }
        string Size(string type) => sizes.GetValueOrDefault(type, "0B");
        SpaceText.Text = $"Downloaded apps: {Size("Images")}     Saved data: {Size("Local Volumes")}     Build leftovers: {Size("Build Cache")}";

        var engine = await Engine.Docker("version", "--format", "{{.Server.Version}}");
        AboutText.Text = $"Dockside {Version}\nEngine: Docker {engine.Out}\ngithub.com/DontGoToCollege/Dockside";
    }
}
