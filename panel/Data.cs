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
[assembly:AssemblyVersion("2.2.1.0")]
namespace LocalContext
{
static class Data
{
    public static string Home =
        Environment.GetEnvironmentVariable("CODEX_HOME") ??
        Path.Combine(Environment.GetEnvironmentVariable("USERPROFILE") ??
                         Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                     ".codex");
    public static string StateRoot(string home, string binaryFolder)
    {
        var legacy = Path.Combine(home, "context-switch");
        return String.Equals(Path.GetFullPath(binaryFolder).TrimEnd('\\'),
                             Path.GetFullPath(Path.Combine(legacy, "bin")), StringComparison.OrdinalIgnoreCase)
                   ? legacy : Path.Combine(home, "context-toggle");
    }
    public static string Root = StateRoot(Home, AppDomain.CurrentDomain.BaseDirectory);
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
    public bool Running, Modern, QueueBusy, Delayed;
    public string PendingId = "";
    public bool Pending { get { return PendingId != ""; } }
    public bool Changing { get { return Pending || Phase == "applying"; } }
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
        Modern = d.B("idleSwitch") && d.S("adapterVersion") != "";
        Running = d.B("running");
        QueueBusy = d.B("queueBusy");
        Request = d.S("request");
        Phase = d.S("phase");
        Normal = d.N("normal");
        Extended = d.N("extended");
        if (Normal <= 0)
            Normal = Data.Limit(Model, false);
        if (Extended <= 0)
            Extended = Data.Limit(Model, true);
        var req = Data.Load(Path.Combine(Data.Live, Id + ".request"));
        long age = Data.Now - req.N("at");
        Guid token;
        if (req.S("instance") == Instance && req.S("model") == Model &&
            Guid.TryParseExact(req.S("request"), "D", out token) && req.S("request") != Request &&
            (req.S("action") == "on" || req.S("action") == "off") && age >= -60 && age <= 3600 &&
            Phase != "applying")
        {
            Phase = "queued";
            Action = req.S("action");
            PendingId = req.S("request");
            Delayed = !Running && !QueueBusy && age >= 8;
        }
    }
    public bool Enabled
    {
        get {
            return Modern && Normal > 0 && Extended > Normal && Used > 0 && Phase != "applying";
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
            // A pending click is an intention. Keep the knob at the last
            // loaded setting until the adapter reports a completed reload.
            return Normal > 0 && (Loaded > 0 ? Loaded : Last) > Normal;
        }
    }
    public static string K(long val)
    {
        return val <= 0 ? "—" : (val / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + "K";
    }
    public bool Warn
    {
        get {
            return !Modern || Delayed || (Phase != "ready" && Phase != "verified" && Phase != "applying" &&
                   Phase != "queued" && Phase != "awaiting_readback");
        }
    }
    public string Brief
    {
        get {
            if (!Modern)
                return Language.Pick("请重启", "Restart");
            if (Delayed)
                return Language.Pick("未响应", "Delayed");
            if (Pending && (Running || QueueBusy))
                return Action == "on" ? Language.Pick("待开启", "ON next") : Language.Pick("待关闭", "OFF next");
            if (Pending)
                return Language.Pick("切换中", "Applying");
            if (Phase == "applying")
                return Language.Pick("切换中", "Applying");
            if (Phase == "insufficient_space")
                return Language.Pick("空间不足", "Too full");
            if (Phase == "window_mismatch")
                return Language.Pick("未生效", "Mismatch");
            if (Phase == "cancelled")
                return Language.Pick("已取消", "Canceled");
            if (Phase == "expired")
                return Language.Pick("已过期", "Expired");
            if (Phase == "queue_unconfirmed" || Phase == "not_idle")
                return Language.Pick("请重试", "Retry");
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
            if (!Modern)
                return tip + Language.Pick("旧版转接程序仍在运行。请完全退出 Codex 后重新打开。",
                                           "The old adapter is still running. Fully quit and reopen Codex.");
            if (Pending)
            {
                string status = Delayed ? Language.Pick("转接程序尚未响应。", "No acknowledgement yet. ") :
                    QueueBusy ? Language.Pick("等待 Codex 处理队列里的消息。", "Waiting for Codex to process its queue. ") :
                    Running ? Language.Pick("等待当前回复结束。", "Waiting for this reply to finish. ") :
                    Language.Pick("正在检查空闲状态。", "Checking whether the chat is idle. ");
                return tip + Language.Pick("目标 ", "Target ") + K(Target) + " · " + status +
                    Language.Pick("\n再点一次取消等待。开关不会代发消息。",
                                  "\nClick again to cancel. The switch sends no messages.");
            }
            if (Phase == "cancelled")
                return tip + Language.Pick("上轮未正常完成，已取消切换。", "The last turn did not finish. Change canceled.");
            if (Phase == "queue_unconfirmed" || Phase == "not_idle")
                return tip + Language.Pick("无法确认对话空闲，保留原窗口。可稍后重试。",
                                           "Idle state unconfirmed. Window unchanged. Try again later.");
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
                return tip + Language.Pick("已加载目标设置 ", "Loaded target ") + K(Expected) +
                       Language.Pick("，下次正常聊天时核验实际容量。", ". Verify on your next normal turn.");
            if (Used <= 0)
                return tip + Language.Pick("还没有用量记录，正常聊天后即可切换。",
                                           "Send a normal message first so Codex can report usage.");
            return tip + Language.Pick("点击切至 ", "Click to switch to ") + K(On ? Normal : Extended) +
                   Language.Pick("，对话空闲时应用。", ". Applies when idle.");
        }
    }
    public void Switch()
    {
        var src = Path.Combine(Data.Live, Id + ".json");
        var row = Data.Load(src);
        if (row.S("instance") != Instance || row.S("model") != Model || row.S("phase") == "detached")
            throw new IOException(Language.Pick("对话已变更", "Chat has changed"));
        var current = new Chat(Id, row);
        if (!current.Enabled || current.On != On || !Enabled || current.Request != Request ||
            current.PendingId != PendingId)
            throw new IOException(Language.Pick("状态已更新", "Status changed"));
        string action = Pending ? "cancel" : (On ? "off" : "on");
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
