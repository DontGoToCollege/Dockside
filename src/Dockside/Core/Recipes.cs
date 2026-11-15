using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Dockside.Core;

public class Question
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>"folder", "text", or "generated" (a random secret nobody has to type).</summary>
    public string Kind { get; set; } = "text";
}

/// <summary>One entry in the Get apps list. Its recipe is a compose file written as JSON (which compose reads as-is).</summary>
public class CatalogApp
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Tagline { get; set; } = "";
    public string Category { get; set; } = "";
    /// <summary>The port the app would like on this PC; the next free one is used if it's taken. The recipe sees it as ${PORT}.</summary>
    public int Port { get; set; }
    /// <summary>False for apps you don't open in a browser (a game server).</summary>
    public bool Web { get; set; } = true;
    public string Path { get; set; } = "";
    public string? Note { get; set; }
    public string? Notice { get; set; }
    public List<Question> Questions { get; set; } = [];
    public JsonObject Compose { get; set; } = [];
}

public static class Catalog
{
    const string Url = "https://raw.githubusercontent.com/DontGoToCollege/Dockside/main/catalog.json";
    static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    static string Cache => System.IO.Path.Combine(Engine.DataDir, "catalog.json");

    record CatalogFile(int Format, List<CatalogApp> Apps);

    /// <summary>The list saved from the last online check, or the one built into the exe.</summary>
    public static List<CatalogApp> Load()
    {
        try
        {
            if (File.Exists(Cache) && Parse(File.ReadAllText(Cache)) is { Count: > 0 } cached) return cached;
        }
        catch { /* a broken cache falls back to the built-in list */ }

        using var s = typeof(Catalog).Assembly.GetManifestResourceStream("catalog.json")!;
        using var reader = new StreamReader(s);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>Fetches the newest list from Dockside's GitHub page, so new apps show up without a new Dockside.</summary>
    public static async Task<List<CatalogApp>?> Refresh()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            var text = await http.GetStringAsync(Url);
            var apps = Parse(text);
            if (apps.Count == 0) return null;
            File.WriteAllText(Cache, text);
            return apps;
        }
        catch { return null; } // offline, or the list isn't reachable: keep what we have
    }

    // Format 1 is the only one this version understands; a future format is ignored rather than half-read.
    static List<CatalogApp> Parse(string json) =>
        JsonSerializer.Deserialize<CatalogFile>(json, Json) is { Format: 1 } f ? f.Apps : [];
}

public static class Ports
{
    /// <summary>The first port from <paramref name="wanted"/> upward that nothing on this PC is using.</summary>
    public static int Free(int wanted, ISet<int> taken)
    {
        for (var p = Math.Clamp(wanted, 1024, 60000); ; p++)
            if (!taken.Contains(p) && CanBind(p)) return p;
    }

    static bool CanBind(int port)
    {
        try
        {
            var l = new TcpListener(IPAddress.Loopback, port);
            l.Start();
            l.Stop();
            return true;
        }
        catch (SocketException) { return false; }
    }
}

/// <summary>Works out how to run something that didn't come with a Dockside recipe.</summary>
public static class Recipes
{
    static readonly string[] ComposeNames = ["compose.yaml", "compose.yml", "docker-compose.yaml", "docker-compose.yml"];

    /// <summary>Looks at a folder's file names and says what kind of project it is: "compose", "dockerfile", "website" or "unknown".</summary>
    public static (string Kind, string? File) Detect(IEnumerable<string?> names)
    {
        var list = names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!.Trim()).ToList();
        string? Find(string wanted) => list.FirstOrDefault(n => n.Equals(wanted, StringComparison.OrdinalIgnoreCase));

        foreach (var c in ComposeNames)
            if (Find(c) is { } compose) return ("compose", compose);
        if (Find("Dockerfile") is { } dockerfile) return ("dockerfile", dockerfile);
        if (Find("index.html") is { } index) return ("website", index);
        return ("unknown", null);
    }

    /// <summary>Turns what someone pasted into a clone address and a name, or null if it isn't a link to a project.</summary>
    public static (string Clone, string Name)? GitUrl(string text)
    {
        text = text.Trim();
        var gh = Regex.Match(text, @"^(?:https?://)?(?:www\.)?github\.com/([\w.-]+)/([\w.-]+?)(?:\.git)?(?:[/?#].*)?$", RegexOptions.IgnoreCase);
        if (gh.Success) return ($"https://github.com/{gh.Groups[1].Value}/{gh.Groups[2].Value}.git", gh.Groups[2].Value);

        // Any other https git address is passed through untouched; https only, so nothing odd reaches git.
        var other = Regex.Match(text, @"^https://[\w.-]+(?::\d+)?/[\w./~-]*?([\w.-]+?)(?:\.git)?/?$");
        return other.Success ? (text, other.Groups[1].Value) : null;
    }

    /// <summary>The ports a Dockerfile says its app listens on (EXPOSE lines with plain numbers).</summary>
    public static List<string> ExposedPorts(string dockerfile) =>
        Regex.Matches(dockerfile, @"^\s*EXPOSE\s+(.+)$", RegexOptions.Multiline | RegexOptions.IgnoreCase)
            .SelectMany(m => m.Groups[1].Value.Split(' ', '\t', '\r').Where(t => Regex.IsMatch(t, @"^\d+(/(tcp|udp))?$")))
            .Distinct().ToList();

    /// <summary>A recipe for a ready-made image: every port it listens on gets a free port here, every data folder gets kept.</summary>
    public static (JsonObject Compose, int? WebPort) ForImage(string image, IEnumerable<string> exposed, IEnumerable<string> volumes, ISet<int> taken)
    {
        var service = new JsonObject { ["image"] = image, ["restart"] = "unless-stopped" };
        var top = new JsonObject { ["services"] = new JsonObject { ["app"] = service } };
        var webPort = AddPorts(service, exposed, taken);

        var mounts = new JsonArray();
        var named = new JsonObject();
        foreach (var path in volumes)
        {
            var name = "data" + (named.Count + 1);
            mounts.Add($"{name}:{path}");
            named[name] = new JsonObject();
        }
        if (mounts.Count > 0)
        {
            service["volumes"] = mounts;
            top["volumes"] = named;
        }
        return (top, webPort);
    }

    public static (JsonObject Compose, int? WebPort) ForDockerfile(string linuxDir, string dockerfile, ISet<int> taken)
    {
        var service = new JsonObject { ["build"] = linuxDir, ["restart"] = "unless-stopped" };
        var webPort = AddPorts(service, ExposedPorts(dockerfile), taken);
        return (new JsonObject { ["services"] = new JsonObject { ["app"] = service } }, webPort);
    }

    /// <summary>A folder of web pages, served as-is. The folder is shared read-only, so edits show up on refresh.</summary>
    public static (JsonObject Compose, int? WebPort) ForWebsite(string linuxDir, ISet<int> taken)
    {
        var service = new JsonObject
        {
            ["image"] = "nginx:alpine",
            ["restart"] = "unless-stopped",
            ["volumes"] = new JsonArray($"{linuxDir}:/usr/share/nginx/html:ro"),
        };
        var webPort = AddPorts(service, ["80"], taken);
        return (new JsonObject { ["services"] = new JsonObject { ["app"] = service } }, webPort);
    }

    // Returns the port to open in a browser: the lowest one that isn't 443 (plain http works on this PC, https usually doesn't).
    static int? AddPorts(JsonObject service, IEnumerable<string> exposed, ISet<int> taken)
    {
        var ports = new JsonArray();
        int? web = null;
        var parsed = exposed
            .Select(e => e.Split('/'))
            .Where(p => int.TryParse(p[0], out _))
            .Select(p => (Port: int.Parse(p[0]), Udp: p.Length > 1 && p[1].Equals("udp", StringComparison.OrdinalIgnoreCase)))
            .OrderBy(p => p.Port == 443).ThenBy(p => p.Port);

        foreach (var (port, udp) in parsed)
        {
            var here = Ports.Free(port < 1024 ? port + 8000 : port, taken);
            taken.Add(here);
            ports.Add(udp ? $"{here}:{port}/udp" : $"{here}:{port}");
            if (!udp) web ??= here;
        }
        if (ports.Count > 0) service["ports"] = ports;
        return web;
    }
}
