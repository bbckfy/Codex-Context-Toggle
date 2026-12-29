using System;
using System.Windows.Forms;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Drawing.Imaging;
namespace LocalContext
{
class UITest : Toggle
{
    [STAThread]
    static void Main(string[] args)
    {
        Dpi();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var root = AppDomain.CurrentDomain.BaseDirectory;
        bool demo = args.Length == 1 && args[0] == "demo";
        if (demo)
        {
            Data.Home = Path.Combine(root, "demo-data");
            Data.Root = Data.Home;
            Data.Live = Data.Home;
            Data.Prefs = Path.Combine(Data.Home, "unused.json");
        }
        else if (args.Length != 1 || !Synthetic(root))
        {
            throw new Exception("Only synthetic test directories are supported.");
        }
        using (var ui = new UITest())
        {
            if (demo)
            {
                ui.Demo(root);
                return;
            }
            var c = Data.All().Single(a => a.Id == args[0]);
            ui.current = c;
            if (!c.Enabled)
                throw new Exception(c.Detail);
            ui.OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, 185, 23, 0));
        }
    }
    static bool Synthetic(string root)
    {
        var home = new DirectoryInfo(Data.Home);
        if (home.Name != "home" || home.Parent == null || !home.Parent.Name.StartsWith("case-") ||
            home.Parent.Parent == null || home.Parent.Parent.Name != "dist")
            return false;
        string actual = Path.GetFullPath(root).TrimEnd('\\');
        return String.Equals(actual, home.Parent.Parent.FullName, StringComparison.OrdinalIgnoreCase) ||
               String.Equals(actual, Path.Combine(home.FullName, "context-switch", "bin"),
                             StringComparison.OrdinalIgnoreCase);
    }
    // Render the same control the app uses. Every title, reading and pointer
    // position in the demonstration is synthetic.
    void Demo(string root)
    {
        Language.Chinese = false;
        SetSize(2);
        string folder = Path.Combine(root, "frames");
        Directory.CreateDirectory(folder);
        string id = Guid.NewGuid().ToString();
        string[] steps = { "Default window", "Applying change", "Window confirmed", "Back to default" };
        for (int i = 0; i < 112; i++)
        {
            int stage = i < 27 ? 0 : (i < 48 ? 1 : (i < 88 ? 2 : 3));
            int prior = stage <= 1 ? 258400 : 828400;
            var d = new Dictionary<string, object> {
                { "observed", prior },
                { "loaded", stage == 0 || stage == 3 ? 258400 : 828400 },
                { "adapterVersion", "2.2.1" },
                { "normal", 258400 },
                { "extended", 828400 },
                { "expected", stage == 3 ? 258400 : 828400 },
                { "phase", stage == 0 || stage == 2 ? "verified" : "awaiting_readback" },
                { "used", 10000 },
                { "idleSwitch", true }
            };
            current = new Chat(id, d);
            current.Name = "Release checklist";
            using (var frame = new Bitmap(1040, 316)) using (var g = Graphics.FromImage(frame)) using (var card = new Bitmap(Width, Height)) using (
                var label = new Font(
                    "Segoe UI", 19, FontStyle.Bold,
                    GraphicsUnit
                        .Pixel)) using (var title =
                                            new Font(
                                                "Segoe UI", 34, FontStyle.Bold,
                                                GraphicsUnit
                                                    .Pixel)) using (var small =
                                                                        new Font(
                                                                            "Segoe UI", 20,
                                                                            GraphicsUnit
                                                                                .Pixel)) using (var mint =
                                                                                                    new SolidBrush(
                                                                                                        Color.FromArgb(
                                                                                                            99,
                                                                                                            229,
                                                                                                            191))) using (var muted =
                                                                                                                              new SolidBrush(
                                                                                                                                  Color
                                                                                                                                      .FromArgb(
                                                                                                                                          183,
                                                                                                                                          204,
                                                                                                                                          211)))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.FromArgb(16, 35, 44));
                g.DrawString("CODEX CONTEXT TOGGLE", label, mint, 50, 64);
                g.DrawString(steps[stage], title, Brushes.White, 48, 110);
                string[] captions = { "Click to request a longer window.", "Wait for the next normal reply.",
                                      "Same chat. More room.", "Confirm on your next reply." };
                g.DrawString(captions[stage], small, muted, 50, 166);
                for (int j = 0; j < 4; j++)
                    g.FillRectangle(j == stage ? mint : muted, 52 + j * 46, 228, 34, 4);
                card.SetResolution(frame.HorizontalResolution, frame.VerticalResolution);
                DrawToBitmap(card, ClientRectangle);
                const int x = 534, y = 102;
                using (var path = new GraphicsPath())
                {
                    path.AddArc(x, y, 56, 56, 180, 90);
                    path.AddArc(x + Width - 56, y, 56, 56, 270, 90);
                    path.AddArc(x + Width - 56, y + Height - 56, 56, 56, 0, 90);
                    path.AddArc(x, y + Height - 56, 56, 56, 90, 90);
                    path.CloseFigure();
                    g.SetClip(path);
                    g.DrawImageUnscaled(card, x, y);
                    g.ResetClip();
                }
                int delta = Math.Min(Math.Abs(i - 27), Math.Abs(i - 88));
                float k = (float)Math.Min(1, delta / 14.0);
                k = k * k * (3 - 2 * k);
                int px = x + 375 + (int)(35 * k), py = y + 55 + (int)(80 * k);
                if (delta < 6)
                {
                    int r = 42 - delta * 5;
                    using (var pen = new Pen(mint, 4)) g.DrawEllipse(pen, px - r, py - r, 2 * r, 2 * r);
                }
                g.TranslateTransform(px, py);
                Point[] pointer = { new Point(0, 0),   new Point(3, 32),  new Point(11, 24),
                                    new Point(18, 38), new Point(24, 35), new Point(18, 21),
                                    new Point(29, 20) };
                g.FillPolygon(Brushes.White, pointer);
                using (var pen = new Pen(Color.FromArgb(14, 45, 55), 2)) g.DrawPolygon(pen, pointer);
                frame.Save(Path.Combine(folder, i.ToString("D3") + ".png"), ImageFormat.Png);
            }
        }
    }
}
}
