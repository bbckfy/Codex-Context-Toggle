using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Diagnostics;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using Row = System.Collections.Generic.Dictionary<string, object>;
namespace LocalContext
{
class Toggle : Form
{
    const int W = 224, H = 56;
    [StructLayout(LayoutKind.Sequential)]
    struct Box
    {
        public int L, T, R, B;
    }
    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr h, out Box b);
    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")]
    public static extern bool SetProcessDpiAwarenessContext(IntPtr id);
    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr h, IntPtr insert, int x, int y, int w, int hgt, int flags);
    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")]
    static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr h);
    public static void Dpi()
    {
        try
        {
            SetProcessDpiAwarenessContext(new IntPtr(-4));
        }
        catch
        {
        }
    }
    protected override bool ShowWithoutActivation
    {
        get {
            return true;
        }
    }
    protected override CreateParams CreateParams
    {
        get {
            var p = base.CreateParams;
            p.ExStyle |= 0x08000080;
            return p;
        }
    }
    float scale = 1;
    IntPtr host = IntPtr.Zero;
    int hostPid = -1;
    string pin = "", error = "";
    bool quiet = false, drag = false, hover = false;
    long tickNo = 0;
    DateTime until = DateTime.MinValue;
    DateTime missing = DateTime.UtcNow;
    int? dx = null, dy = null;
    string lastPaint = "";
    Point grab;
    List<Chat> chats = new List<Chat>();
    public Chat current;
    string tooltip = "";
    ToolTip tip = new ToolTip { InitialDelay = 400, AutoPopDelay = 10000, ShowAlways = true };
    NotifyIcon tray;
    Icon mark;
    System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 250 };
    Popup menu;
    bool trayMenu, justClosed;
    int closedAt;
    [DllImport("user32.dll")]
    static extern int GetMessageTime();
    protected bool MenuOpen
    {
        get { return menu != null; }
    }
    EventWaitHandle wake;
    public Toggle()
    {
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        TopMost = true;
        Text = Language.Pick("上下文开关", "Context Toggle");
        Name = "ContextToggle";
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.White;
        AccessibleName = Language.Pick("Codex 长上下文开关", "Codex Context Toggle");
        SetSize(1);
        var pref = Data.Load(Data.Prefs);
        if (pref.ContainsKey("zh"))
            Language.Chinese = pref.B("zh");
        if (pref.ContainsKey("x"))
        {
            dx = (int)pref.N("x");
            dy = (int)pref.N("y");
        }
        quiet = pref.B("hidden");
    }
    static GraphicsPath Rounded(float x, float y, float w, float h, float rad)
    {
        float d = 2 * rad;
        var p = new GraphicsPath();
        p.AddArc(x, y, d, d, 180, 90);
        p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
    int S(float v)
    {
        return (int)Math.Round(v * scale);
    }
    public void SetSize(float v)
    {
        scale = v;
        ClientSize = new Size(S(W), S(H));
        var prior = Region;
        using (var p = Rounded(0, 0, Width, Height, S(14)))
        {
            Region = new Region(p);
        }
        if (prior != null)
            prior.Dispose();
        Invalidate();
    }
    static Color C(int n)
    {
        return Color.FromArgb(255, (n >> 16) & 255, (n >> 8) & 255, n & 255);
    }
    void LabelText(Graphics g, string text, int x, int y, int w, int h, int color, float size, bool bold,
                   bool center)
    {
        using (var f = new Font(
                   Language.Chinese ? "Microsoft YaHei UI" : "Segoe UI", size * scale,
                   bold ? FontStyle.Bold : FontStyle.Regular,
                   GraphicsUnit.Pixel)) using (var brush =
                                                   new SolidBrush(
                                                       C(color))) using (var fmt =
                                                                             new StringFormat(
                                                                                 StringFormatFlags.NoWrap))
        {
            fmt.Alignment = center ? StringAlignment.Center : StringAlignment.Near;
            fmt.LineAlignment = StringAlignment.Center;
            fmt.Trimming = StringTrimming.EllipsisCharacter;
            g.DrawString(text, f, brush, new RectangleF(S(x), S(y), S(w), S(h)), fmt);
        }
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        bool active = current != null && current.On;
        bool available = current != null && current.Enabled;
        bool notice =
            current != null && (current.Warn || current.Phase == "queued" || current.Phase == "applying" ||
                                current.Phase == "awaiting_readback");
        var baseColor = active ? 0x087D66 : 0x39485A;
        g.Clear(C(0xffffff));
        using (var outline = new Pen(C(active ? 0xA3D5C7 : 0xCED5DC), Math.Max(1, scale))) using (
            var r = Rounded(.55f * scale, .55f * scale, Width - 1.1f * scale, Height - 1.1f * scale,
                            13.5f * scale)) g.DrawPath(outline, r);
        using (var brush = new SolidBrush(C(0xA4B0B9)))
        {
            for (int a = 0; a < 2; a++)
                for (int j = 0; j < 3; j++)
                    g.FillEllipse(brush, (10 + a * 4) * scale, (22 + j * 5) * scale, 2.3f * scale,
                                  2.3f * scale);
        }
        LabelText(g, Language.Pick("长上下文", "Extended"), 24, 6, 72, 22, 0x1C2B38, 14, true, false);
        var tag = error != "" ? error : current == null ? Language.Pick("未连接", "Offline") : current.Brief;
        var tc = notice || error != "" ? 0x96510D : baseColor;
        using (var b = new SolidBrush(
                   C(notice || error != "" ? 0xfff1dc
                     : active              ? 0xDDF6EB
                              : 0xEEF2F6))) using (var r = Rounded(94 * scale, 8 * scale, 62 * scale,
                                                                   19 * scale, 8 * scale)) g.FillPath(b, r);
        LabelText(g, tag, 94, 7, 62, 20, tc, tag.Length >= 7 ? 10f : 11.3f, true, true);
        LabelText(g,
                  current == null ? (pin == "" ? Language.Pick("等待本地对话", "Waiting for chat")
                                               : Language.Pick("已固定的对话离线", "Pinned chat offline"))
                                  : current.Name,
                  24, 28, 119, 21, 0x546573, 12, false, false);
        using (var p = new Pen(C(0x637483), 1.4f * scale))
        {
            int end = S(MenuOpen ? 40 : 36), middle = S(MenuOpen ? 36 : 40);
            g.DrawLines(p, new[] { new Point(S(145), end), new Point(S(149), middle), new Point(S(153), end) });
        }
        var track =
            available ? (active ? (hover ? 0x086B57 : 0x078669) : (hover ? 0x6A7988 : 0x8896A4)) : 0xCDD5DE;
        using (var b = new SolidBrush(C(track))) using (
            var r = Rounded(167 * scale, 15 * scale, 45 * scale, 26 * scale, 13 * scale)) g.FillPath(b, r);
        var x = (active ? 189 : 170) * scale;
        using (var b = new SolidBrush(Color.FromArgb(50, 0, 0, 0)))
            g.FillEllipse(b, x, 19 * scale, 20 * scale, 20 * scale);
        g.FillEllipse(Brushes.White, x, 18 * scale, 20 * scale, 20 * scale);
    }
    void Save()
    {
        var settings = new Row { { "hidden", quiet }, { "zh", Language.Chinese } };
        if (dx.HasValue)
        {
            settings["x"] = dx.Value;
            settings["y"] = dy.Value;
        }
        try
        {
            Data.Write(Data.Prefs, settings);
        }
        catch
        {
        }
    }
    bool IsChat(IntPtr h)
    {
        if (h == IntPtr.Zero || !IsWindowVisible(h) || IsIconic(h))
            return false;
        int pid;
        GetWindowThreadProcessId(h, out pid);
        if (pid == hostPid && h == host)
            return true;
        try
        {
            using (var p = Process.GetProcessById(pid))
            {
                if (!p.ProcessName.Equals("ChatGPT", StringComparison.OrdinalIgnoreCase) &&
                    !p.ProcessName.Equals("Codex", StringComparison.OrdinalIgnoreCase))
                    return false;
                string path = p.MainModule.FileName;
                if (path.IndexOf(@"\WindowsApps\OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) < 0)
                    return false;
                Box b;
                if (!GetWindowRect(h, out b) || b.R - b.L < 420 || b.B - b.T < 300)
                    return false;
                hostPid = pid;
                host = h;
                return true;
            }
        }
        catch
        {
            return false;
        }
    }
    void Place()
    {
        Box r;
        if (!GetWindowRect(host, out r))
            return;
        float dpi = 1f;
        try
        {
            dpi = Math.Max(1f, GetDpiForWindow(host) / 96f);
        }
        catch
        {
        }
        if (dpi != scale)
            SetSize(dpi);
        Rectangle area = Screen.FromHandle(host).WorkingArea;
        int right = Math.Min(area.Right, r.R - 8), top = Math.Max(area.Top, r.T + 8);
        int x = Math.Max(Math.Max(area.Left, r.L + 8), Math.Min(right - Width, right - Width - S(dx ?? 18)));
        int y = Math.Max(top, Math.Min(Math.Min(r.B - Height - 8, area.Bottom - Height), top + S(dy ?? 72)));
        if (Location != new Point(x, y) || !Visible)
            SetWindowPos(Handle, new IntPtr(-1), x, y, Width, Height, 0x0010);
    }
    void UpdateChats()
    {
        chats = Data.All();
        var next = chats.FirstOrDefault(c => c.Id == pin);
        if (pin == "")
            next = chats.FirstOrDefault();
        current = next;
        string msg = current == null
                         ? Language.Pick("等待 Codex 打开本地对话。", "Waiting for a local chat in Codex.")
                         : current.Detail;
        msg += Language.Pick("\n点对话名称选择，拖左侧圆点移动。",
                             "\nClick the title to select a chat. Drag the dots to move.");
        if (msg != tooltip)
        {
            tip.SetToolTip(this, msg);
            tooltip = msg;
            Invalidate();
        }
        if (tray != null)
        {
            string label = current == null
                               ? Language.Pick("上下文开关 · 等待对话", "Context Toggle · Waiting for chat")
                               : Language.Pick("上下文开关 · ", "Context Toggle · ") +
                                     (current.On ? Language.Pick("长窗口", "Extended")
                                                 : Language.Pick("默认", "Default")) +
                                     " · " + current.Brief;
            if (tray.Text != label)
                tray.Text = label;
        }
        string visual = (current == null ? "" : current.Instance + current.Brief + current.On) + msg;
        if (visual != lastPaint)
        {
            lastPaint = visual;
            Invalidate();
        }
    }
    void Flash(string txt)
    {
        error = txt;
        until = DateTime.UtcNow.AddSeconds(2);
        Invalidate();
    }
    void Tick()
    {
        if (IsDisposed)
            return;
        if (wake != null && wake.WaitOne(0))
        {
            ShowPanel();
        }
        if (DateTime.UtcNow > until && error != "")
        {
            error = "";
            Invalidate();
        }
        var fg = GetForegroundWindow();
        if (MenuOpen)
        {
            if (!trayMenu && (quiet || !IsWindowVisible(host) || IsIconic(host) ||
                              (fg != IntPtr.Zero && fg != host && fg != Handle)))
                menu.Cancel();
            return;
        }
        if (drag && Capture)
            return;
        drag = false;
        bool front = IsChat(fg);
        if (!front && fg == Handle && IsWindow(host))
            front = true;
        tickNo++;
        if (front)
        {
            missing = DateTime.UtcNow;
        }
        if (!front && tickNo % 8 == 0)
        {
            var live = Process.GetProcessesByName("ContextSwitch");
            if (live.Length > 0)
                missing = DateTime.UtcNow;
            foreach (var p in live)
                p.Dispose();
            if ((DateTime.UtcNow - missing).TotalSeconds > 12)
            {
                Exit();
                return;
            }
        }
        if ((front && !quiet && (!Visible || tickNo % 2 == 0 || (current != null && current.Changing))) ||
            tickNo % 12 == 0)
            UpdateChats();
        if (quiet || !front)
        {
            if (Visible)
                Hide();
            return;
        }
        Place();
        if (!Visible)
            Show();
    }
    void ShowPanel()
    {
        quiet = false;
        Save();
        if (host != IntPtr.Zero && IsWindow(host) && !IsIconic(host))
            SetForegroundWindow(host);
    }
    void HidePanel()
    {
        if (MenuOpen)
            menu.Cancel();
        quiet = true;
        Save();
        Hide();
    }
    void Choose(string key)
    {
        pin = key;
        UpdateChats();
        ShowPanel();
    }
    void BuildMenu(Popup popup)
    {
        var target = current;
        if (target != null)
        {
            string label = target.Pending ? Language.Pick("取消等待中的切换", "Cancel pending switch") :
                (target.On ? Language.Pick("关闭长上下文", "Disable Extended")
                           : Language.Pick("开启长上下文", "Enable Extended"));
            Action change = () =>
            {
                if (current != null && target.Instance == current.Instance &&
                    target.On == current.On && target.PendingId == current.PendingId)
                    Flip();
            };
            popup.Add(label, target.Enabled ? change : null);
            popup.Add(Language.Pick("上次实测  ", "Last reading  ") + Chat.K(target.Last) +
                      Language.Pick("    已用  ", "    Used  ") + Chat.K(target.Used));
            if (!target.Modern)
                popup.Add(Language.Pick("请完全退出并重新打开 Codex", "Fully quit and reopen Codex"));
            else if (target.Pending || target.Phase == "awaiting_readback")
                popup.Add(Language.Pick("目标  ", "Target  ") + Chat.K(target.Target) + "  ·  " + target.Brief);
            popup.Separator();
        }
        popup.Add(Language.Pick("跟随最近使用的对话", "Follow most recent chat"), () => Choose(""), pin == "");
        foreach (var c in chats)
        {
            string id = c.Id;
            string name = c.Name.Length > 26 ? c.Name.Substring(0, 25) + "…" : c.Name;
            popup.Add(name + "    · " + id.Substring(id.Length - 6), () => Choose(id), pin == id);
        }
        popup.Separator();
        popup.Add(Language.Chinese ? "English" : "简体中文", () =>
        {
            Language.Chinese = !Language.Chinese;
            Save();
            UpdateChats();
        });
        popup.Add(Language.Pick("恢复默认位置", "Reset position"), () =>
        {
            dx = null;
            dy = null;
            ShowPanel();
        });
        popup.Add(quiet ? Language.Pick("显示开关", "Show toggle") : Language.Pick("收至托盘", "Hide to tray"),
                  () => { if (quiet) ShowPanel(); else HidePanel(); });
    }
    void MenuAt(Point p, bool fromTray = false)
    {
        if (MenuOpen)
        {
            menu.Cancel();
            return;
        }
        drag = false;
        Capture = false;
        tip.Hide(this);
        UpdateChats();
        var previous = GetForegroundWindow();
        Action selected = null;
        trayMenu = fromTray;
        try
        {
            using (menu = new Popup())
            {
                BuildMenu(menu);
                // The floating switch never activates on hover. Give just the
                // menu focus so Escape cannot interrupt the underlying chat.
                SetForegroundWindow(Handle);
                Refresh();
                selected = menu.Show(Handle, p, fromTray ? Rectangle.Empty : Bounds);
            }
        }
        catch (InvalidOperationException)
        {
            Flash(Language.Pick("请重试", "Retry"));
        }
        finally
        {
            menu = null;
            trayMenu = false;
            closedAt = Environment.TickCount;
            justClosed = true;
            if (GetForegroundWindow() == Handle && previous != Handle &&
                IsWindowVisible(previous) && !IsIconic(previous))
                SetForegroundWindow(previous);
            Invalidate();
        }
        if (selected != null)
            selected();
    }
    public void Flip()
    {
        if (current == null || !current.Enabled)
        {
            if (current != null)
                tip.Show(current.Detail, this, S(8), Height + 3, 3000);
            return;
        }
        try
        {
            current.Switch();
            UpdateChats();
        }
        catch
        {
            Flash(Language.Pick("请重试", "Retry"));
        }
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (MenuOpen)
        {
            menu.Cancel();
            return;
        }
        // Windows can replay the click that dismissed a native popup to
        // its owner. Consume only that press, never a later double-click.
        if (justClosed)
        {
            justClosed = false;
            if (unchecked(GetMessageTime() - closedAt) <= 0)
                return;
        }
        if (e.Button == MouseButtons.Right)
        {
            MenuAt(Cursor.Position);
            return;
        }
        if (e.Button != MouseButtons.Left)
            return;
        if (e.X < S(23))
        {
            drag = true;
            grab = e.Location;
            Capture = true;
            return;
        }
        if (e.X < S(163) && e.Y >= S(26))
        {
            MenuAt(PointToScreen(new Point(S(20), Height)));
            return;
        }
        if (e.X >= S(163) && e.X < S(218) && e.Y >= S(9) && e.Y < S(47))
            Flip();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (drag)
        {
            var p = Cursor.Position;
            Location = new Point(p.X - grab.X, p.Y - grab.Y);
            return;
        }
        bool over = e.X >= S(163) && e.X < S(218) && e.Y >= S(9) && e.Y < S(47);
        if (hover != over)
        {
            hover = over;
            Invalidate();
        }
        Cursor = e.X < S(23) ? Cursors.SizeAll :
            (over || (e.X < S(163) && e.Y >= S(26))) ? Cursors.Hand : Cursors.Default;
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!drag)
            return;
        drag = false;
        Capture = false;
        Box b;
        if (GetWindowRect(host, out b))
        {
            var a = Screen.FromHandle(host).WorkingArea;
            dx = Math.Max(0, (int)((Math.Min(a.Right, b.R - 8) - Right) / scale));
            dy = Math.Max(0, (int)((Top - Math.Max(a.Top, b.T + 8)) / scale));
            Save();
        }
    }
    protected override void OnMouseLeave(EventArgs e)
    {
        hover = false;
        Invalidate();
        base.OnMouseLeave(e);
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if (drag && !Capture && MouseButtons != MouseButtons.None)
            drag = false;
        base.OnMouseCaptureChanged(e);
    }
    static Icon TrayIcon()
    {
        using (var bmp = new Bitmap(32, 32)) using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Rounded(1, 6, 30, 20, 10)) using (var b = new SolidBrush(C(0x00866D)))
                g.FillPath(b, path);
            g.FillEllipse(Brushes.White, 14, 9, 14, 14);
            var handle = bmp.GetHicon();
            using (var original = Icon.FromHandle(handle))
            {
                var icon = (Icon)original.Clone();
                DestroyIcon(handle);
                return icon;
            }
        }
    }
    void Exit()
    {
        timer.Stop();
        if (tray != null)
        {
            tray.Visible = false;
            tray.Dispose();
            mark.Dispose();
        }
        tip.Dispose();
        if (MenuOpen)
            menu.Cancel();
        Dispose();
        Application.ExitThread();
    }
    public void Run(EventWaitHandle signal, bool manual)
    {
        wake = signal;
        mark = TrayIcon();
        tray = new NotifyIcon { Icon = mark, Text = Language.Pick("上下文开关", "Context Toggle"),
                                Visible = true };
        tray.MouseClick += (o, e) =>
        {
            if (e.Button == MouseButtons.Right)
                MenuAt(Cursor.Position, true);
            else
                ShowPanel();
        };
        if (manual)
            ShowPanel();
        timer.Tick += (o, e) => Tick();
        timer.Start();
        Tick();
        Application.Run();
    }
    [STAThread]
    static void Main(string[] args)
    {
        Dpi();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool first;
        using (var mutex = new Mutex(true, @"Local\CodexContextToggleUI22", out first)) using (
            var wake =
                new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\CodexContextToggleShow22"))
        {
            if (!first)
            {
                if (args.Length == 0)
                    wake.Set();
                return;
            }
            try
            {
                new Toggle().Run(wake, args.Length == 0);
            }
            finally
            {
                mutex.ReleaseMutex();
            }
        }
    }
}
}
