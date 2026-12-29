using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using System.Text;
using System.Threading;
using System.Globalization;
using System.Reflection;
using Row = System.Collections.Generic.Dictionary<string, object>;
[assembly:AssemblyTitle("Codex Context Toggle")]
[assembly:AssemblyDescription("Codex 本地对话窗口控制")]
[assembly:AssemblyVersion("2.2.0.0")]
namespace LocalContext
{
static class Data
{
    public static string Home =
        Environment.GetEnvironmentVariable("CODEX_HOME") ??
        Path.Combine(Environment.GetEnvironmentVariable("USERPROFILE") ??
                         Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                     ".codex");
    public static string Root = Path.Combine(Home, "context-toggle");
    public static string Live = Path.Combine(Root, "live");
    public static string Prefs = Path.Combine(Root, "toggle.json");
    public static JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 16777216 };
    public static long Now
    {
        get {
            return DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }
    }
    public static string Read(string f)
    {
        using (var s = new FileStream(
                   f, FileMode.Open, FileAccess.Read,
                   FileShare.ReadWrite |
                       FileShare.Delete)) using (var r =
                                                     new StreamReader(s, Encoding.UTF8)) return r.ReadToEnd();
    }
    public static Row Load(string f)
    {
        try
        {
            if (!File.Exists(f))
                return new Row();
            return Json.Deserialize<Row>(Read(f)) ?? new Row();
        }
        catch
        {
            return new Row();
        }
    }
    public static string S(this Row d, string k)
    {
        object v;
        return d.TryGetValue(k, out v) ? Convert.ToString(v, CultureInfo.InvariantCulture) : "";
    }
    public static long N(this Row d, string k)
    {
        long x;
        return long.TryParse(d.S(k), out x) ? x : 0;
    }
    public static bool B(this Row d, string k)
    {
        return d.S(k) == "True";
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool MoveFileEx(string from, string to, int flags);
    public static void Write(string f, Row data)
    {
        string stage = Path.Combine(Path.GetDirectoryName(f), ".tmp-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(stage, Json.Serialize(data), new UTF8Encoding(false));
            for (int i = 0; i < 4; i++)
            {
                if (MoveFileEx(stage, f, 9))
                    return;
                Thread.Sleep(15);
            }
            throw new IOException(Language.Pick("无法提交更改", "Cannot save change"));
        }
        finally
        {
            if (File.Exists(stage))
                File.Delete(stage);
        }
    }
    static DateTime titleStamp, modelStamp;
    static Dictionary<string, string> names = new Dictionary<string, string>();
    static Dictionary<string, long[]> models = new Dictionary<string, long[]>();
    public static void Update()
    {
        var idx = Path.Combine(Home, "session_index.jsonl");
        var catalog = Path.Combine(Home, "models_cache.json");
        try
        {
            if (File.Exists(idx) && File.GetLastWriteTimeUtc(idx) != titleStamp)
            {
                var items = new Dictionary<string, string>();
                foreach (string l in Read(idx).Split('\n'))
                {
                    try
                    {
                        if (l.Trim().Length > 0)
                        {
                            var r = Json.Deserialize<Row>(l);
                            if (r != null)
                                items[r.S("id")] = r.S("thread_name");
                        }
                    }
                    catch
                    {
                    }
                }
                names = items;
                titleStamp = File.GetLastWriteTimeUtc(idx);
            }
            if (File.Exists(catalog) && modelStamp != File.GetLastWriteTimeUtc(catalog))
            {
                var items = new Dictionary<string, long[]>();
                var raw = Load(catalog);
                foreach (Row m in (System.Collections.IEnumerable)raw["models"])
                {
                    var pct = m.N("effective_context_window_percent");
                    items[m.S("slug")] =
                        new long[] { m.N("context_window") * pct / 100,
                                     Math.Min(1000000, m.N("max_context_window")) * pct / 100 };
                }
                models = items;
                modelStamp = File.GetLastWriteTimeUtc(catalog);
            }
        }
        catch
        {
        }
    }
    public static string Title(string id)
    {
        string name;
        if (!names.TryGetValue(id, out name) || String.IsNullOrWhiteSpace(name))
            return Language.Pick("对话 · ", "Chat · ") + id.Substring(id.Length - 6);
        return name.Trim().Replace("\n", " ").Replace("\r", " ");
    }
    public static long Limit(string key, bool extended)
    {
        long[] limits;
        return models.TryGetValue(key, out limits) ? limits[extended ? 1 : 0] : 0;
    }
    public static List<Chat> All()
    {
        var all = new List<Chat>();
        Update();
        try
        {
            var livePids = new HashSet<int>();
            foreach (var p in Process.GetProcessesByName("ContextSwitch"))
            {
                using (p)
                {
                    livePids.Add(p.Id);
                }
            }
            foreach (string f in Directory.EnumerateFiles(Live, "*.json"))
            {
                string id = Path.GetFileNameWithoutExtension(f);
                Guid check;
                if (!Guid.TryParseExact(id, "D", out check))
                    continue;
                var d = Load(f);
                if (d.S("phase") == "detached" || d.S("instance").Length != 32 ||
                    !livePids.Contains((int)d.N("pid")))
                    continue;
                all.Add(new Chat(id, d));
            }
        }
        catch
        {
        }
        return all.OrderByDescending(c => c.Focus).ToList();
    }
}
class Chat
{
    public string Id, Instance, Model, Name, Phase, Request, Action;
    public long Last, Normal, Extended, Expected, Used, Focus, Loaded;
    public bool Running, Modern;
    public Chat(string id, Row d)
    {
        Id = id;
        Instance = d.S("instance");
        Name = Data.Title(id);
        Model = d.S("model");
        Loaded = d.N("loaded");
        Last = d.N("observed");
        Expected = d.N("expected");
        Used = d.N("used");
        Focus = Math.Max(d.N("focused"), d.B("idleSwitch") ? 0 : d.N("at") * 1000);
        Modern = d.B("idleSwitch");
        Running = d.B("running");
        Request = d.S("request");
        Phase = d.S("phase");
        Normal = d.N("normal");
        Extended = d.N("extended");
        if (Normal <= 0)
            Normal = Data.Limit(Model, false);
        if (Extended <= 0)
            Extended = Data.Limit(Model, true);
        var req = Data.Load(Path.Combine(Data.Live, Id + ".request"));
        if (req.S("instance") == Instance && req.S("request") != Request && Data.Now - req.N("at") < 3600)
        {
            Phase = "queued";
            Action = req.S("action");
        }
    }
    public bool Enabled
    {
        get {
            return Normal > 0 && Extended > Normal && Used > 0 && Phase != "applying";
        }
    }
    public long Target
    {
        get {
            if (Phase == "queued")
                return Action == "on" ? Extended : Normal;
            if ((Phase == "awaiting_readback" || Phase == "applying") && Expected > 0)
                return Expected;
            return Loaded > 0 ? Loaded : (Last > 0 ? Last : Normal);
        }
    }
    public bool On
    {
        get {
            return Normal > 0 && Target > Normal;
        }
    }
    public static string K(long val)
    {
        return val <= 0 ? "—" : (val / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + "K";
    }
    public bool Warn
    {
        get {
            return Phase != "ready" && Phase != "verified" && Phase != "applying" && Phase != "queued" &&
                   Phase != "awaiting_readback";
        }
    }
    public string Brief
    {
        get {
            if (Phase == "queued")
                return Modern ? (Running ? Language.Pick("已排队", "Queued")
                                         : Language.Pick("切换中", "Applying"))
                              : Language.Pick("已排队", "Queued");
            if (Phase == "applying")
                return Language.Pick("切换中", "Applying");
            if (Phase == "insufficient_space")
                return Language.Pick("空间不足", "Too full");
            if (Phase == "window_mismatch")
                return Language.Pick("未生效", "Mismatch");
            if (Warn)
                return Language.Pick("需检查", "Check");
            if (Used == 0)
                return Language.Pick("待测量", "No data");
            if (Phase == "awaiting_readback")
                return Language.Pick("待核验", "Pending");
            if (Last == 0)
                return Language.Pick("待核验", "Pending");
            return K(Last);
        }
    }
    public string Detail
    {
        get {
            var tip = Name + " · " + Id.Substring(Id.Length - 6) + "\n" + Model +
                      Language.Pick("    用量 ", "    Used ") + K(Used) +
                      Language.Pick("    上次实测 ", "    Last ") + K(Last) + "\n";
            if (Phase == "insufficient_space")
                return tip + Language.Pick("保留历史后空间不足，已取消缩小。",
                                           "Not enough space for history. Window unchanged.");
            if (Phase == "window_mismatch")
                return tip + Language.Pick("实测与请求不一致，请检查模型限制。",
                                           "Requested and measured windows differ. Check the model limits.");
            if (Warn)
                return tip + Language.Pick("未确认切换，状态为 ", "Switch unconfirmed · ") + Phase;
            if (Phase == "applying")
                return tip + Language.Pick("正在应用，请稍候。", "Applying the request…");
            if (Phase == "awaiting_readback")
                return tip + Language.Pick("已请求 ", "Requested ") + K(Expected) +
                       Language.Pick("，下轮自动核验。", ". Verification follows the next turn.");
            if (Phase == "queued")
                return tip + Language.Pick("已请求 ", "Requested ") + K(Target) +
                       (Modern ? Language.Pick("，等待对话空闲。", ". Waiting for the chat to be idle.")
                               : Language.Pick("，在下一轮回复结束时应用。",
                                               ". Applies at the end of the next turn."));
            if (Used <= 0)
                return tip + Language.Pick("还没有用量记录，正常聊天后即可切换。",
                                           "Send a normal message first so Codex can report usage.");
            return tip + Language.Pick("点击切至 ", "Click to switch to ") + K(On ? Normal : Extended) +
                   (Modern ? (Running ? Language.Pick("，本轮结束时应用。", ". Applies when this turn ends.")
                                      : Language.Pick("，空闲时直接应用。", ". Applies while idle."))
                           : Language.Pick("，下次普通回复结束生效。重启 Codex 后支持空闲切换。",
                                           ". Restart Codex to enable idle changes."));
        }
    }
    public void Switch()
    {
        var src = Path.Combine(Data.Live, Id + ".json");
        var row = Data.Load(src);
        if (row.S("instance") != Instance || row.S("model") != Model || row.S("phase") == "detached")
            throw new IOException(Language.Pick("对话已变更", "Chat has changed"));
        var current = new Chat(Id, row);
        if (!current.Enabled || current.On != On || !Enabled || current.Request != Request)
            throw new IOException(Language.Pick("状态已更新", "Status changed"));
        string action = On ? "off" : "on";
        var msg = new Row { { "request", Guid.NewGuid().ToString("D") },
                            { "instance", Instance },
                            { "model", Model },
                            { "action", action },
                            { "at", Data.Now },
                            { "source", "panel" } };
        Data.Write(Path.ChangeExtension(src, ".request"), msg);
    }
}
}
