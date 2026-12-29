using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Globalization;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Collections.Generic;

[assembly:AssemblyTitle("Codex Context Toggle Setup")]
[assembly:AssemblyVersion("2.2.0.0")]
namespace LocalContextSetup
{
internal static class Store
{
    const string Family = "OpenAI.Codex_2p2nqsd0c76g0";
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GetPackagesByPackageFamily(string family, ref uint count, IntPtr names, ref uint size,
                                                 IntPtr buffer);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GetPackagePathByFullName(string name, ref uint chars, StringBuilder path);
    static byte[] Digest(string file)
    {
        using (var hash = System.Security.Cryptography.SHA256.Create()) using (
            var stream = File.OpenRead(file)) return hash.ComputeHash(stream);
    }
    // WindowsApps may allow reading the package but disallow direct launch.
    // Only use a local copy that matches the registered package byte for byte.
    public static string Runtime()
    {
        string packaged = PackageBinary();
        string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                    "OpenAI", "Codex", "bin");
        if (packaged == null || !Directory.Exists(cache))
            return null;
        var size = new FileInfo(packaged).Length;
        var digest = Digest(packaged);
        foreach (string dir in Directory.EnumerateDirectories(cache))
        {
            var file = Path.Combine(dir, "codex.exe");
            if (!File.Exists(file))
                continue;
            try
            {
                if (new FileInfo(file).Length == size && Digest(file).SequenceEqual(digest))
                    return file;
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }
        }
        return null;
    }
    public static string PackageBinary()
    {
        uint count = 0, size = 0;
        GetPackagesByPackageFamily(Family, ref count, IntPtr.Zero, ref size, IntPtr.Zero);
        if (count == 0 || size == 0)
            return null;
        IntPtr names = Marshal.AllocHGlobal(checked((int)count * IntPtr.Size));
        IntPtr buffer = Marshal.AllocHGlobal(checked((int)size * 2));
        try
        {
            if (GetPackagesByPackageFamily(Family, ref count, names, ref size, buffer) != 0)
                return null;
            var candidates = new SortedList<Version, string>();
            for (int i = 0; i < count; i++)
            {
                var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(names, i * IntPtr.Size));
                var parts = name.Split('_');
                Version v;
                if (parts.Length < 3 || parts[2] != "x64" || !Version.TryParse(parts[1], out v))
                    continue;
                uint len = 0;
                GetPackagePathByFullName(name, ref len, null);
                if (len == 0)
                    continue;
                var dir = new StringBuilder((int)len);
                if (GetPackagePathByFullName(name, ref len, dir) != 0)
                    continue;
                var exe = Path.Combine(dir.ToString(), "app", "resources", "codex.exe");
                if (File.Exists(exe))
                    candidates[v] = exe;
            }
            return candidates.Count == 0 ? null : candidates.Values.Last();
        }
        finally
        {
            Marshal.FreeHGlobal(names);
            Marshal.FreeHGlobal(buffer);
        }
    }
}

// Scope is injected so tests can exercise the same file operations without
// changing the user's environment. Only the interactive entry point uses User.
internal sealed class Install
{
    public const string Key = "CODEX_CLI_PATH";
    public readonly string Folder;
    readonly EnvironmentVariableTarget scope;
    const string Mark = "context-toggle.owner";
    const string Owner = "bbckfy/Codex-Context-Toggle";
    static readonly string[] Payload = { "ContextToggle.exe",       "ContextSwitch.exe", "LICENSE", "NOTICE",
                                         "context-control.LICENSE", "go.LICENSE" };
    public string Launcher
    {
        get {
            return Path.Combine(Folder, "ContextSwitch.exe");
        }
    }
    public Install(string folder, EnvironmentVariableTarget destination)
    {
        Folder = Path.GetFullPath(folder);
        scope = destination;
    }
    string Get()
    {
        return Environment.GetEnvironmentVariable(Key, scope);
    }
    public bool Registered
    {
        get {
            return String.Equals(Get(), Launcher, StringComparison.OrdinalIgnoreCase);
        }
    }
    public bool Owned
    {
        get {
            var marker = Path.Combine(Folder, Mark);
            return Directory.Exists(Folder) &&
                   (File.GetAttributes(Folder) & FileAttributes.ReparsePoint) == 0 && File.Exists(marker) &&
                   File.ReadAllText(marker) == Owner;
        }
    }
    void Guard()
    {
        if (!string.IsNullOrEmpty(Get()) && !Registered)
            throw new InvalidOperationException(
                I18n.Pick("已有其他程序设置了 CODEX_CLI_PATH。为避免冲突，未替换它。",
                          "Another program already sets CODEX_CLI_PATH. Nothing was replaced."));
        if (scope == EnvironmentVariableTarget.User &&
            !String.IsNullOrEmpty(Environment.GetEnvironmentVariable(Key, EnvironmentVariableTarget.Machine)))
            throw new InvalidOperationException("A machine-wide CODEX_CLI_PATH is already configured.");
        if (Directory.Exists(Folder) && !Owned)
            throw new IOException(
                I18n.Pick("目录已被其他程序使用。", "The installation directory is already occupied."));
    }
    public void Extract(string exe)
    {
        Guard();
        if (!File.Exists(exe) ||
            !Path.GetFileName(exe).Equals("codex.exe", StringComparison.OrdinalIgnoreCase))
            throw new FileNotFoundException(
                I18n.Pick("找不到 Microsoft Store 版 Codex。请先安装并运行一次。",
                          "Open the Microsoft Store version of Codex once before installing."));
        if (Owned)
            throw new InvalidOperationException("Uninstall the existing version first.");
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, Mark), Owner);
        try
        {
            foreach (var name in Payload)
            {
                using (var src = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)) using (
                    var dest = File.Open(Path.Combine(Folder, name), FileMode.CreateNew, FileAccess.Write))
                {
                    if (src == null)
                        throw new InvalidDataException(name);
                    src.CopyTo(dest);
                }
            }
            File.WriteAllText(Path.Combine(Folder, "runtime.txt"), Path.GetFullPath(exe),
                              new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(Folder, "package.txt"), Store.PackageBinary(),
                              new UTF8Encoding(false));
            Guard();
            Environment.SetEnvironmentVariable(Key, Launcher, scope);
            if (!Registered)
                throw new IOException("Could not verify CODEX_CLI_PATH.");
        }
        catch
        {
            if (Registered)
                Environment.SetEnvironmentVariable(Key, null, scope);
            Remove();
            throw;
        }
    }
    public void Remove()
    {
        if (!Owned)
            throw new IOException("Installation owner could not be verified.");
        // Leave any later third-party override untouched.
        if (Registered)
        {
            Environment.SetEnvironmentVariable(Key, null, scope);
            if (Registered)
                throw new IOException("Could not restore default Codex startup.");
        }
        foreach (string name in Payload.Concat(new[] { "runtime.txt", "package.txt", Mark }))
        {
            var path = Path.Combine(Folder, name);
            if (File.Exists(path))
                File.Delete(path);
        }
        if (!Directory.EnumerateFileSystemEntries(Folder).Any())
            Directory.Delete(Folder, false);
    }
}
static class I18n
{
    public static string Pick(string zh, string en)
    {
        return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? zh : en;
    }
}
class Setup
{
    const string Title = "Codex Context Toggle   ·   2.2.0";
    [DllImport("user32.dll")]
    static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [STAThread]
    static int Main()
    {
        try
        {
            SetProcessDpiAwarenessContext(new IntPtr(-4));
        }
        catch (EntryPointNotFoundException)
        {
        }
        Application.EnableVisualStyles();
        try
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                    "Programs", "CodexContextToggle");
            var app = new Install(root, EnvironmentVariableTarget.User);
            bool remove = app.Owned;
            var detail = remove
                             ? I18n.Pick("卸载浮动开关？\n\n将清除本工具设置的用户级 CODEX_CLI_PATH " +
                                         "并移除程序文件。保留本地状态、其他插件与聊天记录。",
                                         "Uninstall the floating toggle?\n\nRemoves program files and " +
                                         "clears the user CODEX_CLI_PATH only if it still points here. " +
                                         "Local state, other plugins and chats are kept.")
                             : I18n.Pick("为当前用户安装浮动开关？\n\n这是独立社区工具。它将设置用户级 " +
                                         "CODEX_CLI_PATH，让 Codex " +
                                         "桌面端的消息经过本地程序。该程序不记录聊天正文，不自行联网。\n\n" +
                                         "再次运行此安装程序即可卸载。",
                                         "Install the floating toggle for this user?\n\nThis independent " +
                                         "tool sets the user CODEX_CLI_PATH so desktop messages pass " +
                                         "through a local adapter. The adapter does not log message bodies " +
                                         "or make network requests.\n\nRun Setup again to uninstall.");
            if (MessageBox.Show(detail + "\n\n" + root, Title, MessageBoxButtons.YesNo,
                                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return 0;
            if (remove)
                app.Remove();
            else
                app.Extract(Store.Runtime());
            string result =
                remove ? I18n.Pick("已卸载。", "Uninstalled.") : I18n.Pick("安装完成。", "Installed.");
            MessageBox.Show(result + " " +
                                I18n.Pick("请完整退出并重新打开 Codex。", "Fully quit and reopen Codex."),
                            Title);
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message + "\n\n" +
                                I18n.Pick("请先退出 Codex 和浮窗，再重试。",
                                          "Close Codex and the widget before retrying."),
                            Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
}
