using System.Net.Http;

namespace Dockside.Core;

/// <summary>
/// "Dockside.exe --selftest" checks the logic; "--selftest full" also sets up the engine, installs a small
/// catalog app, loads its page and removes it again. Results go to selftest.log; the exit code is the number of failures.
/// </summary>
public static class SelfTest
{
    public static async Task<int> Run(bool full)
    {
        var log = new List<string>();
        var fails = 0;
        void Check(string name, bool ok)
        {
            log.Add((ok ? "ok    " : "FAIL  ") + name);
            if (!ok) fails++;
        }

        Check("PC path to engine path", Engine.LinuxPath(@"C:\Users\A B\Site\") == "/mnt/c/Users/A B/Site");
        Check("drive root", Engine.LinuxPath(@"D:\") == "/mnt/d");
        Check("quoting survives an apostrophe", Engine.ShQuote("it's") == @"'it'\''s'");
        Check("id from a name", Apps.SafeId("My Cool_App!") == "my-cool-app" && Apps.SafeId("***") == "app");
        Check("compose beats Dockerfile", Recipes.Detect(["Dockerfile", "docker-compose.yml", "index.html"]) == ("compose", "docker-compose.yml"));
        Check("Dockerfile beats web page", Recipes.Detect(["index.html", "dockerfile"]) == ("dockerfile", "dockerfile"));
        Check("web page", Recipes.Detect(["style.css", "INDEX.HTML"]) == ("website", "INDEX.HTML"));
        Check("nothing runnable", Recipes.Detect(["notes.txt", null, ""]).Kind == "unknown");
        Check("EXPOSE lines", Recipes.ExposedPorts("FROM x\nEXPOSE 80 443/tcp\nexpose 53/udp $PORT\r\n").SequenceEqual(["80", "443/tcp", "53/udp"]));
        Check("GitHub page link", Recipes.GitUrl("https://github.com/louislam/uptime-kuma/tree/master/src") == ("https://github.com/louislam/uptime-kuma.git", "uptime-kuma"));
        Check("GitHub link without https", Recipes.GitUrl("github.com/a/b.git") == ("https://github.com/a/b.git", "b"));
        Check("other git host", Recipes.GitUrl("https://gitlab.com/group/proj.git")?.Name == "proj");
        Check("not a link", Recipes.GitUrl("jellyfin") == null && Recipes.GitUrl("--upload-pack=x") == null && Recipes.GitUrl("ssh://x/y") == null);

        var (compose, web) = Recipes.ForImage("x", ["443/tcp", "80/tcp", "53/udp"], ["/data"], new HashSet<int>());
        var text = compose.ToJsonString();
        Check("image recipe opens the http port", web is >= 8080 && text.Contains($"\"{web}:80\"") && text.Contains(":53/udp") && text.Contains("data1:/data"));
        Check("built-in catalog loads", Catalog.Load().Count > 0);

        if (full)
        {
            try { await RoundTrip(Check); }
            catch (Exception ex) { Check("engine round trip: " + ex.Message, false); }
        }

        Directory.CreateDirectory(Engine.DataDir);
        File.WriteAllLines(Path.Combine(Engine.DataDir, "selftest.log"), log);
        return fails;
    }

    static async Task RoundTrip(Action<string, bool> check)
    {
        var state = await Engine.GetState();
        check("WSL is present", state != EngineState.NoWsl);
        if (state == EngineState.NoWsl) return;
        if (state == EngineState.NotInstalled) await Engine.Install(_ => { });
        if (state != EngineState.Running) await Engine.Start();
        check("engine is running", await Engine.GetState() == EngineState.Running);

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        async Task<string?> Page(string? url)
        {
            for (var i = 0; i < 60; i++)
            {
                try
                {
                    var r = await http.GetAsync(url);
                    if (r.IsSuccessStatusCode) return await r.Content.ReadAsStringAsync();
                }
                catch { /* not up yet */ }
                await Task.Delay(1000);
            }
            return null;
        }

        // Each way of getting an app: install it, load its page, remove it and its data.
        async Task Try(string what, Func<Task<AppInfo>> install, string? mustContain = null)
        {
            AppInfo? app = null;
            try
            {
                app = await install();
                var page = await Page(app.OpenUrl);
                check($"{what}: answers at {app.OpenUrl}", page != null && (mustContain == null || page.Contains(mustContain)));
                if (mustContain != null) return;

                check($"{what}: shows as running", (await Apps.Status()).TryGetValue(app.Id, out var s) && s.State == "running");
                await Apps.Stop(app, _ => { });
                check($"{what}: stops", (await Apps.Status())[app.Id].State != "running");
            }
            catch (Exception ex) { check($"{what}: {ex.Message}", false); }
            finally
            {
                if (app != null)
                {
                    await Apps.Remove(app, true, _ => { });
                    check($"{what}: gone after removing", !(await Apps.Status()).ContainsKey(app.Id) && !Directory.Exists(Apps.Dir(app.Id)));
                }
            }
        }

        await Try("catalog app", () => Apps.InstallCatalog(Catalog.Load().First(c => c.Id == "it-tools"), [], _ => { }));
        await Try("Docker Hub image", () => Apps.InstallImage("nginx:alpine", _ => { }));

        var site = Directory.CreateTempSubdirectory("dockside-selftest-").FullName;
        File.WriteAllText(Path.Combine(site, "index.html"), "<h1>dockside-selftest-page</h1>");
        await Try("folder of web pages", () => Apps.InstallFolder(site, _ => { }), "dockside-selftest-page");
        Directory.Delete(site, true);

        // Docker's own sample project: a Dockerfile that has to be downloaded and built.
        await Try("GitHub project", () => Apps.InstallGitHub("https://github.com/docker/welcome-to-docker", _ => { }));
    }
}
