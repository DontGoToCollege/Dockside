using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Dockside.Core;

public record RunResult(int Code, string Out, string Err)
{
    public bool Ok => Code == 0;

    /// <summary>The last few lines a failed command printed: what's shown to the person.</summary>
    public string Tail()
    {
        var lines = (Out + "\n" + Err).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length == 0 ? "It stopped without saying why." : string.Join("\n", lines.TakeLast(6));
    }
}

public enum EngineState { NoWsl, NotInstalled, Stopped, Running }

/// <summary>
/// Dockside's built-in engine: the open-source Docker Engine inside its own small Linux (a WSL distro).
/// Everything Dockside does goes through here as commands run inside that Linux.
/// </summary>
public static class Engine
{
    public const string Distro = "dockside-engine";

    public static readonly string DataDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dockside");

    public static async Task<EngineState> GetState()
    {
        try { if (!(await Wsl("--version")).Ok) return EngineState.NoWsl; }
        catch (Win32Exception) { return EngineState.NoWsl; }

        var list = await Wsl("-l", "-q");
        if (!list.Out.Split('\n').Any(l => l.Trim() == Distro)) return EngineState.NotInstalled;
        return (await Docker("version", "--format", "{{.Server.Version}}")).Ok ? EngineState.Running : EngineState.Stopped;
    }

    /// <summary>Turns on Windows' WSL feature. Windows asks for permission and may need a restart.</summary>
    public static async Task InstallWsl()
    {
        using var p = Process.Start(new ProcessStartInfo("wsl.exe", "--install --no-distribution") { UseShellExecute = true, Verb = "runas" })!;
        await p.WaitForExitAsync();
    }

    /// <summary>Unpacks the engine that ships inside Dockside.exe and registers it with WSL.</summary>
    public static async Task Install(Action<string> status)
    {
        Directory.CreateDirectory(DataDir);
        var tar = Path.Combine(DataDir, "engine.tar.gz");
        status("Unpacking the engine…");
        await Task.Run(() =>
        {
            using var src = typeof(Engine).Assembly.GetManifestResourceStream("engine.tar.gz")
                            ?? throw new InvalidOperationException("This copy of Dockside was built without its engine.");
            using var dst = File.Create(tar);
            src.CopyTo(dst);
        });

        status("Setting up the engine…");
        var r = await Wsl("--import", Distro, Path.Combine(DataDir, "engine"), tar, "--version", "2");
        File.Delete(tar);
        if (!r.Ok) throw new InvalidOperationException("Windows couldn't set up the engine:\n" + r.Tail());
    }

    public static async Task Start()
    {
        // Not tied to this window on purpose: it has to outlive Dockside so apps keep running.
        var psi = new ProcessStartInfo("wsl.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-d", Distro, "-u", "root", "-e", "/usr/local/bin/dockside-engine" }) psi.ArgumentList.Add(a);
        Process.Start(psi)?.Dispose();

        for (var i = 0; i < 80; i++)
        {
            if ((await Docker("version", "--format", "{{.Server.Version}}")).Ok) return;
            await Task.Delay(500);
        }
        var log = await In(["tail", "-n", "8", "/var/log/dockerd.log"]);
        throw new InvalidOperationException("The engine didn't start.\n" + log.Out);
    }

    /// <summary>Stops every app cleanly (the engine does that itself when asked to quit), then frees the memory.</summary>
    public static async Task Stop()
    {
        await In(["sh", "-c", "kill $(cat /var/run/docker.pid) 2>/dev/null; i=0; while [ -e /var/run/docker.pid ] && [ $i -lt 150 ]; do sleep 0.2; i=$((i+1)); done"]);
        await Wsl("--terminate", Distro);
    }

    public static Task<RunResult> Docker(params string[] args) => In(["docker", .. args]);

    /// <summary>
    /// Runs a program inside the engine. The command travels as a tiny shell script on stdin with every
    /// argument single-quoted, because wsl.exe's own handling of quotes and spaces can't be relied on.
    /// </summary>
    public static Task<RunResult> In(string[] args, Action<string>? onLine = null, CancellationToken ct = default) =>
        Run(["-d", Distro, "-u", "root", "-e", "sh", "-s"], "exec " + string.Join(' ', args.Select(ShQuote)) + "\n", onLine, ct);

    public static string ShQuote(string s) => "'" + s.Replace("'", "'\\''") + "'";

    static Task<RunResult> Wsl(params string[] args) => Run(args, null, null, default);

    static async Task<RunResult> Run(string[] wslArgs, string? script, Action<string>? onLine, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("wsl.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = script != null,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.Environment["WSL_UTF8"] = "1"; // wsl.exe's own messages are UTF-16 otherwise
        foreach (var a in wslArgs) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi)!;
        if (script != null)
        {
            await p.StandardInput.BaseStream.WriteAsync(Encoding.UTF8.GetBytes(script), ct).ConfigureAwait(false);
            p.StandardInput.Close();
        }

        var so = new StringBuilder();
        var se = new StringBuilder();
        async Task Pump(StreamReader reader, StringBuilder sb)
        {
            while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                sb.AppendLine(line);
                onLine?.Invoke(line);
            }
        }

        try
        {
            await Task.WhenAll(Pump(p.StandardOutput, so), Pump(p.StandardError, se)).ConfigureAwait(false);
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { /* already gone */ }
            throw;
        }
        return new RunResult(p.ExitCode, so.ToString().Trim(), se.ToString().Trim());
    }

    /// <summary>C:\Users\Me\Site becomes /mnt/c/Users/Me/Site, which is where the engine sees the PC's drives.</summary>
    public static string LinuxPath(string windowsPath)
    {
        var full = Path.GetFullPath(windowsPath);
        if (full.Length < 3 || full[1] != ':')
            throw new InvalidOperationException("That folder is on a network location. Pick one on this PC's own drives.");
        return "/mnt/" + char.ToLowerInvariant(full[0]) + full[2..].Replace('\\', '/').TrimEnd('/');
    }
}
