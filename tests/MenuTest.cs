using System;
using System.Windows.Forms;
using System.Drawing;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Row = System.Collections.Generic.Dictionary<string, object>;

namespace LocalContext
{
class MenuTest : Toggle
{
    [DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")]
    static extern bool EndMenu();
    int entered, exited;
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x211)
            entered++;
        if (m.Msg == 0x212)
            exited++;
        base.WndProc(ref m);
    }
    static void Check(bool ok, string message)
    {
        if (!ok)
            throw new InvalidOperationException(message);
    }
    void Press(int x, int y, MouseButtons button = MouseButtons.Left)
    {
        OnMouseDown(new MouseEventArgs(button, 1, x, y, 0));
    }
    // Only send window messages to this test window. No system input injection.
    void Exercise(float scale, string mode)
    {
        SetSize(scale);
        int x = (int)(149 * scale), y = (int)(38 * scale);
        int old = entered;
        bool dismissed = false, timeout = false;
        using (var timer = new Timer { Interval = 45 })
        {
            int stage = 0;
            timer.Tick += (sender, args) =>
            {
                stage++;
                if (stage == 1)
                {
                    Press(x, y, mode == "right" ? MouseButtons.Right : MouseButtons.Left);
                    dismissed = !MenuOpen;
                    timer.Stop();
                }
                else if (stage == 2)
                {
                    if (mode == "escape")
                        PostMessage(Handle, 0x100, (IntPtr)Keys.Escape, IntPtr.Zero);
                    else if (mode == "replay")
                        PostMessage(Handle, 0x201, (IntPtr)1, (IntPtr)((y << 16) | x));
                    else if (mode == "outside")
                        PostMessage(Handle, 0x201, (IntPtr)1, (IntPtr)(0x7fff7fff));
                    else if (mode == "cancel")
                        PostMessage(Handle, 0x1f, IntPtr.Zero, IntPtr.Zero);
                    else
                        Press(x, y);
                }
                else if (stage > 18)
                {
                    timeout = true;
                    EndMenu();
                }
            };
            timer.Start();
            var elapsed = Stopwatch.StartNew();
            while (timer.Enabled && elapsed.ElapsedMilliseconds < 3000)
            {
                Application.DoEvents();
                System.Threading.Thread.Sleep(2);
            }
            Application.DoEvents();
        }
        Check(!timeout && dismissed && entered == old+1 && exited == entered && !MenuOpen,
              "Menu failure " + mode + " @" + scale + " entered=" + entered + " exited=" + exited +
              " timeout=" + timeout);
    }
    void StateChecks()
    {
        var legacyRoot = Path.Combine(Data.Home, "context-switch");
        Check(Data.StateRoot(Data.Home, Path.Combine(legacyRoot, "bin")) == legacyRoot,
              "Legacy installation root");
        Check(Data.StateRoot(Data.Home, Path.Combine(Data.Home, "dist")) == Path.Combine(Data.Home, "context-toggle"),
              "Release installation root");
        var id = Guid.NewGuid().ToString();
        var row = new Row { { "instance", Guid.NewGuid().ToString("N") }, { "model", "test" },
            { "normal", 258400 }, { "extended", 828400 }, { "used", 12000 }, { "observed", 258400 },
            { "loaded", 258400 }, { "phase", "verified" }, { "request", "" }, { "idleSwitch", true } };
        Language.Chinese = true;
        var legacy = new Chat(id, row);
        Check(!legacy.Enabled && legacy.Brief == "请重启", "Unpatched adapter");
        row["adapterVersion"] = "2.2.1";
        row["running"] = true;
        Data.Write(Path.Combine(Data.Live, id + ".json"), row);
        current = new Chat(id, row);
        Press(120, 18);
        Check(!new Chat(id, row).Pending, "Status label changed the budget");
        Press(185, 25);
        var pending = new Chat(id, row);
        Check(pending.Pending && !pending.On && pending.Brief == "待开启", "Premature activation");
        pending.Switch();
        Check(!new Chat(id, row).Pending, "Cancel pending");
        row["loaded"] = 828400;
        row["observed"] = 828400;
        row["running"] = false;
        row["queueBusy"] = true;
        Data.Write(Path.Combine(Data.Live, id + ".json"), row);
        new Chat(id, row).Switch();
        pending = new Chat(id, row);
        Check(pending.Pending && pending.On && pending.Brief == "待关闭", "Premature disable");
        var path = Path.Combine(Data.Live, id + ".request");
        var req = Data.Load(path);
        req["at"] = Data.Now - 15;
        Data.Write(path, req);
        row["queueBusy"] = false;
        Check(new Chat(id, row).Brief == "未响应", "No acknowledgement");
        row["phase"] = "applying";
        Check(!new Chat(id, row).Enabled, "Double submit");
        row["phase"] = "ready";
        row["instance"] = Guid.NewGuid().ToString("N");
        Check(!new Chat(id, row).Pending, "Stale request");
    }
    [STAThread]
    static int Main()
    {
        Dpi();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Data.Home = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "case-ui-" + Guid.NewGuid().ToString("N"));
        Data.Root = Data.Live = Data.Home;
        Data.Prefs = Path.Combine(Data.Home, "toggle.json");
        Directory.CreateDirectory(Data.Home);
        try
        {
            using (var ui = new MenuTest())
            {
                ui.StateChecks();
                ui.Location = new Point(80,80);
                ui.TopMost = false;
                ui.Show();
                foreach (float scale in new[] { 1f, 1.25f, 1.5f, 2f })
                    foreach (string mode in new[] { "arrow", "escape", "outside", "cancel", "right", "replay" })
                        ui.Exercise(scale, mode);
                Console.WriteLine("PASS 24 popup open/close cycles, four DPIs, status, cancel, stale and legacy checks");
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}
}
