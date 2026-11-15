using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Dockside.Core;

/// <summary>One installed app. Saved as apps\&lt;id&gt;\app.json; the engine knows it as the compose project &lt;id&gt;.</summary>
public class AppInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>"catalog", "hub", "github" or "folder".</summary>
    public string Source { get; set; } = "";
    /// <summary>The catalog id, image name, GitHub address or folder it came from.</summary>
    public string? Origin { get; set; }
    /// <summary>Where the recipe is, as the engine sees it.</summary>
    public string ComposeFile { get; set; } = "";
    public string? OpenUrl { get; set; }
    public bool NoWeb { get; set; }
    public string? Note { get; set; }
    public int? Port { get; set; }
    /// <summary>A GitHub download inside the engine, deleted with the app.</summary>
    public string? SourceDir { get; set; }
}

public static class Apps
{
    const string SourceRoot = "/opt/dockside/src/";
    public static readonly string Root = Path.Combine(Engine.DataDir, "apps");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static string Dir(string id) => Path.Combine(Root, id);

    public static List<AppInfo> All() =>
        Directory.Exists(Root)
            ? Directory.GetDirectories(Root).Select(Read).OfType<AppInfo>().OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList()
            : [];

    static AppInfo? Read(string dir)
    {
        try { return JsonSerializer.Deserialize<AppInfo>(File.ReadAllText(Path.Combine(dir, "app.json")), Json); }
        catch { return null; } // a half-written folder isn't an app
    }

    /// <summary>What each app is doing right now, and the port it answers on, in one engine call.</summary>
    public static async Task<Dictionary<string, (string State, int? Port)>> Status()
    {
        var result = new Dictionary<string, (string State, int? Port)>();
        var r = await Engine.Docker("ps", "-a", "--format", "json");
        if (!r.Ok) return result;

        foreach (var line in r.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            using var doc = JsonDocument.Parse(line);
            var labels = doc.RootElement.GetProperty("Labels").GetString() ?? "";
            var project = Regex.Match(labels, @"(?:^|,)com\.docker\.compose\.project=([a-z0-9_-]+)");
            if (!project.Success) continue;

            var id = project.Groups[1].Value;
            var state = doc.RootElement.GetProperty("State").GetString() ?? "";
            var ports = Regex.Matches(doc.RootElement.GetProperty("Ports").GetString() ?? "", @":(\d+)->\d+/tcp")
                .Select(m => int.Parse(m.Groups[1].Value)).OrderBy(p => p).Cast<int?>().FirstOrDefault();

            result.TryGetValue(id, out var seen);
            // An app with several parts counts as running if any part is.
            var best = seen.State == "running" || state == "running" ? "running"
                     : seen.State == "restarting" || state == "restarting" ? "restarting" : state;
            result[id] = (best, seen.Port ?? ports);
        }
        return result;
    }

    static string[] Compose(AppInfo a, params string[] rest) =>
        ["docker", "compose", "--progress", "plain", "-p", a.Id, "-f", a.ComposeFile, .. rest];

    static async Task Must(string[] command, Action<string> log)
    {
        var r = await Engine.In(command, log);
        if (!r.Ok) throw new InvalidOperationException(r.Tail());
    }

    public static Task Start(AppInfo a, Action<string> log) => Must(Compose(a, "up", "-d", "--remove-orphans"), log);

    public static Task Stop(AppInfo a, Action<string> log) => Must(Compose(a, "stop"), log);

    public static async Task Remove(AppInfo a, bool deleteData, Action<string> log)
    {
        // By project name, not recipe file, so an app whose recipe got broken or lost can still be removed.
        // --rmi all also deletes the app's download, so removing an app really gives the disk space back.
        string[] down = deleteData ? ["down", "-v", "--rmi", "all", "--remove-orphans"] : ["down", "--rmi", "all", "--remove-orphans"];
        await Engine.In(["docker", "compose", "-p", a.Id, .. down], log);
        await DeleteSource(a);
        if (Directory.Exists(Dir(a.Id))) Directory.Delete(Dir(a.Id), true);
    }

    // Only ever deletes inside Dockside's own download folder, whatever app.json says.
    static async Task DeleteSource(AppInfo a)
    {
        if (a.SourceDir is { } dir && dir.StartsWith(SourceRoot) && dir.Length > SourceRoot.Length && !dir.Contains(".."))
            await Engine.In(["rm", "-rf", "--", dir]);
    }

    public static string SafeId(string wanted)
    {
        var id = Regex.Replace(wanted.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        return id.Length == 0 ? "app" : id;
    }

    static string NewId(string wanted)
    {
        var id = SafeId(wanted);
        for (var n = 2; Directory.Exists(Dir(id)); n++) id = $"{SafeId(wanted)}-{n}";
        return id;
    }

    static HashSet<int> UsedPorts() => All().Where(a => a.Port != null).Select(a => a.Port!.Value).ToHashSet();

    public static Task<AppInfo> InstallCatalog(CatalogApp c, Dictionary<string, string> answers, Action<string> log)
    {
        var port = Ports.Free(c.Port, UsedPorts());
        var env = new Dictionary<string, string> { ["PORT"] = port.ToString() };
        foreach (var q in c.Questions)
            env[q.Key] = q.Kind switch
            {
                "generated" => Convert.ToHexString(RandomNumberGenerator.GetBytes(12)),
                "folder" => Engine.LinuxPath(answers[q.Key]),
                _ => answers[q.Key],
            };

        var app = new AppInfo
        {
            Id = NewId(c.Id), Name = c.Name, Source = "catalog", Origin = c.Id, Port = port, NoWeb = !c.Web,
            OpenUrl = c.Web ? $"http://localhost:{port}{c.Path}" : null,
            Note = c.Note?.Replace("{PORT}", port.ToString()),
        };
        return Finish(app, (JsonObject)c.Compose.DeepClone(), env, log);
    }

    /// <summary>Any image from Docker Hub: downloaded, then asked which ports and data folders it uses.</summary>
    public static async Task<AppInfo> InstallImage(string image, Action<string> log)
    {
        await Must(["docker", "pull", image], log);
        var inspect = await Engine.Docker("image", "inspect", image);
        if (!inspect.Ok) throw new InvalidOperationException(inspect.Tail());

        using var doc = JsonDocument.Parse(inspect.Out);
        var config = doc.RootElement[0].GetProperty("Config");
        static List<string> Keys(JsonElement parent, string name) =>
            parent.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Object ? e.EnumerateObject().Select(p => p.Name).ToList() : [];

        var (compose, port) = Recipes.ForImage(image, Keys(config, "ExposedPorts"), Keys(config, "Volumes"), UsedPorts());
        var name = image.Split('/').Last().Split(':')[0];
        return await Finish(NewApp(name, "hub", image, port), compose, null, log);
    }

    public static async Task<AppInfo> InstallGitHub(string link, Action<string> log)
    {
        var (clone, name) = Recipes.GitUrl(link) ?? throw new InvalidOperationException("That doesn't look like a link to a project.");
        var app = NewApp(name, "github", clone, null);
        app.SourceDir = SourceRoot + app.Id;
        await DeleteSource(app); // leftovers from an attempt that was cut short

        try
        {
            // GIT_TERMINAL_PROMPT=0: a private or mistyped project fails straight away instead of waiting for a password.
            await Must(["env", "GIT_TERMINAL_PROMPT=0", "git", "clone", "--depth", "1", "--", clone, app.SourceDir], log);
            var files = (await Engine.In(["ls", "-1A", app.SourceDir])).Out.Split('\n');
            var (kind, file) = Recipes.Detect(files);
            switch (kind)
            {
                case "compose":
                    // Many projects ship their settings as .env.example and expect you to copy it.
                    await Engine.In(["sh", "-c", "cd \"$1\" && [ ! -e .env ] && [ -e .env.example ] && cp .env.example .env", "sh", app.SourceDir]);
                    app.ComposeFile = $"{app.SourceDir}/{file}";
                    return await Finish(app, null, null, log);
                case "dockerfile":
                    var text = (await Engine.In(["cat", $"{app.SourceDir}/{file}"])).Out;
                    var (built, port) = Recipes.ForDockerfile(app.SourceDir, text, UsedPorts());
                    return await Finish(WithPort(app, port), built, null, log);
                case "website":
                    var (site, sitePort) = Recipes.ForWebsite(app.SourceDir, UsedPorts());
                    return await Finish(WithPort(app, sitePort), site, null, log);
                default:
                    throw new InvalidOperationException("This project isn't set up to run as an app. Dockside looks for a compose file, a Dockerfile, or a web page (index.html), and it has none of them.");
            }
        }
        catch
        {
            await DeleteSource(app);
            throw;
        }
    }

    /// <summary>A folder on this PC: a compose project, a Dockerfile project, or plain web pages.</summary>
    public static Task<AppInfo> InstallFolder(string folder, Action<string> log)
    {
        var (kind, file) = Recipes.Detect(Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName));
        var dir = Engine.LinuxPath(folder);
        var app = NewApp(new DirectoryInfo(folder).Name, "folder", folder, null);
        switch (kind)
        {
            case "compose":
                app.ComposeFile = $"{dir}/{file}";
                return Finish(app, null, null, log);
            case "dockerfile":
                var (built, port) = Recipes.ForDockerfile(dir, File.ReadAllText(Path.Combine(folder, file!)), UsedPorts());
                return Finish(WithPort(app, port), built, null, log);
            case "website":
                var (site, sitePort) = Recipes.ForWebsite(dir, UsedPorts());
                return Finish(WithPort(app, sitePort), site, null, log);
            default:
                throw new InvalidOperationException("Dockside didn't find anything it knows how to run in that folder. It looks for a web page (index.html), a Dockerfile, or a compose file.");
        }
    }

    static AppInfo NewApp(string name, string source, string origin, int? port) =>
        WithPort(new AppInfo { Id = NewId(name), Name = name, Source = source, Origin = origin }, port);

    static AppInfo WithPort(AppInfo app, int? port)
    {
        app.Port = port;
        app.OpenUrl = port == null ? null : $"http://localhost:{port}";
        return app;
    }

    // Saves the app, starts it, and takes everything back out again if it won't start.
    static async Task<AppInfo> Finish(AppInfo app, JsonObject? compose, Dictionary<string, string>? env, Action<string> log)
    {
        var dir = Dir(app.Id);
        Directory.CreateDirectory(dir);
        try
        {
            if (compose != null)
            {
                File.WriteAllText(Path.Combine(dir, "compose.yaml"), compose.ToJsonString(Json));
                app.ComposeFile = Engine.LinuxPath(Path.Combine(dir, "compose.yaml"));
            }
            if (env != null)
                File.WriteAllText(Path.Combine(dir, ".env"), string.Join("\n", env.Select(kv => $"{kv.Key}='{kv.Value.Replace("'", "\\'")}'")) + "\n");
            File.WriteAllText(Path.Combine(dir, "app.json"), JsonSerializer.Serialize(app, Json));

            await Must(Compose(app, "up", "-d", "--build", "--remove-orphans"), log);
            return app;
        }
        catch
        {
            await Engine.In(["docker", "compose", "-p", app.Id, "down", "--remove-orphans"]);
            await DeleteSource(app);
            try { Directory.Delete(dir, true); } catch { /* nothing to clean */ }
            throw;
        }
    }
}
