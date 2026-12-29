using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Diagnostics;
using LocalContextSetup;
static class InstallerTest
{
    static void Verify(bool test)
    {
        if (!test)
            throw new InvalidOperationException("Installer check failed");
    }
    static int Main(string[] args)
    {
        var official = Store.Runtime();
        if (official == null)
        {
            Console.Error.WriteLine("No registered x64 Codex package found.");
            return 2;
        }
        Console.WriteLine("Found registered Codex Desktop package");
        var scope = EnvironmentVariableTarget.Process;
        var dist = AppDomain.CurrentDomain.BaseDirectory;
        var path = Path.Combine(dist, "sandbox-" + Guid.NewGuid().ToString("N"));
        var app = new Install(path, scope);
        Environment.SetEnvironmentVariable(Install.Key, "other-program", scope);
        try
        {
            app.Extract(official);
            throw new Exception("Existing override replaced");
        }
        catch (InvalidOperationException)
        {
            Verify(!Directory.Exists(path));
        }
        Environment.SetEnvironmentVariable(Install.Key, null, scope);
        app.Extract(official);
        Verify(app.Owned && app.Registered);
        foreach (var name in new[] { "ContextSwitch.exe", "ContextToggle.exe" })
            Verify(File.ReadAllBytes(Path.Combine(path, name))
                       .SequenceEqual(File.ReadAllBytes(Path.Combine(dist, name))));
        var ownHome = Path.Combine(dist, "test-home");
        Directory.CreateDirectory(ownHome);
        var info = new ProcessStartInfo(app.Launcher,
                                        "--version") { UseShellExecute = false, RedirectStandardOutput = true,
                                                       CreateNoWindow = true, WorkingDirectory = path };
        info.EnvironmentVariables["CODEX_HOME"] = ownHome;
        using (var proc = Process.Start(info))
        {
            string result = proc.StandardOutput.ReadToEnd().Trim();
            Verify(proc.WaitForExit(10000) && proc.ExitCode == 0 && result.StartsWith("codex-cli "));
            Console.WriteLine(result);
        }
        app.Remove();
        Verify(!Directory.Exists(path) &&
               String.IsNullOrEmpty(Environment.GetEnvironmentVariable(Install.Key, scope)));
        app.Extract(official);
        Environment.SetEnvironmentVariable(Install.Key, "other-program", scope);
        app.Remove();
        Verify(!Directory.Exists(path) &&
               Environment.GetEnvironmentVariable(Install.Key, scope) == "other-program");
        File.WriteAllText(Path.Combine(dist, "runtime.txt"), official, new UTF8Encoding(false));
        Console.WriteLine("PASS local install, CLI startup, uninstall, preserve other overrides");
        return 0;
    }
}
