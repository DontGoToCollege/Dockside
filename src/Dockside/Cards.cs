using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using Dockside.Core;

namespace Dockside;

public abstract class Card : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>Refreshes every binding on the card; cards are small enough that this is simpler than per-property events.</summary>
    protected void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}

/// <summary>One tile on My apps.</summary>
public class AppCard(AppInfo app) : Card
{
    static readonly Brush[] Colours = new[] { "#D9534F", "#E8833A", "#2E9E6B", "#2A8FBD", "#5B6CD9", "#9B59B6", "#C2518E", "#3C7A89" }.Select(Theme.Brush).ToArray();
    static readonly Brush Green = Theme.Brush("#2E9E6B"), Grey = Theme.Brush("#8A929C"), Amber = Theme.Brush("#D99A1C");

    string state = "";
    int? livePort;
    string? busy;

    public AppInfo App { get; private set; } = app;
    public string Name => App.Name;
    public string Letter => App.Name.Length > 0 ? App.Name[..1].ToUpperInvariant() : "?";
    public Brush Colour => Colours[App.Name.Sum(c => c) % Colours.Length];

    public bool IsRunning => state == "running";
    public string StatusText => busy ?? state switch { "running" => "Running", "restarting" => "Having trouble starting", _ => "Stopped" };
    public Brush StatusBrush => busy != null || state == "restarting" ? Amber : IsRunning ? Green : Grey;
    public string ToggleText => IsRunning ? "Stop" : "Start";
    public bool NotBusy => busy == null;

    /// <summary>Where the app opens in a browser, when it has a page and is running.</summary>
    public string? Url => App.NoWeb ? null : App.OpenUrl ?? (livePort is { } p ? $"http://localhost:{p}" : null);
    public Visibility OpenVisibility => IsRunning && Url != null ? Visibility.Visible : Visibility.Collapsed;

    public string Detail => App.Note ?? (Url != null ? Url.Replace("http://", "") : App.Source switch
    {
        "github" => "From GitHub",
        "folder" => "From a folder on this PC",
        _ => "No page to open",
    });

    public void Update(AppInfo latest, (string State, int? Port) status)
    {
        App = latest;
        state = status.State ?? "";
        livePort = status.Port;
        Changed();
    }

    public void SetBusy(string? text)
    {
        busy = text;
        Changed();
    }
}

/// <summary>One tile on Get apps.</summary>
public class CatalogCard(CatalogApp app) : Card
{
    bool installed;

    public CatalogApp App => app;
    public string Name => app.Name;
    public string Category => app.Category;
    public string Tagline => app.Tagline;
    public string ButtonText => installed ? "Installed" : "Install";
    public bool CanInstall => !installed;

    public bool Installed
    {
        set
        {
            if (installed == value) return;
            installed = value;
            Changed();
        }
    }
}

/// <summary>One Docker Hub search result.</summary>
public record HubCard(string Name, string Description, string Stars, Visibility OfficialVisibility);
