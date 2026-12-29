using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;

namespace LocalContext
{
// A native menu owns its mouse/keyboard loop on Windows. A second click,
// outside click, Alt+Tab and Escape all go through the same dismissal path.
internal sealed class Popup : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct Placement
    {
        public int Size, Left, Top, Right, Bottom;
    }
    [DllImport("user32.dll")]
    static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")]
    static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string text);
    [DllImport("user32.dll")]
    static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr owner,
                                       ref Placement placement);
    [DllImport("user32.dll")]
    static extern bool EndMenu();
    [DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);

    readonly IntPtr handle = CreatePopupMenu();
    readonly List<Action> commands = new List<Action>();
    bool tracking;
    public void Add(string text, Action command = null, bool check = false)
    {
        commands.Add(command);
        uint flags = (command == null ? 1u : 0u) | (check ? 8u : 0u);
        if (!AppendMenu(handle, flags, (UIntPtr)commands.Count, text.Replace("&", "&&")))
            throw new InvalidOperationException("Cannot add a Windows menu item.");
    }
    public void Separator()
    {
        AppendMenu(handle, 0x800, UIntPtr.Zero, null);
    }
    public Action Show(IntPtr owner, Point point, Rectangle exclude)
    {
        var place = new Placement {
            Size = Marshal.SizeOf(typeof(Placement)), Left = exclude.Left, Top = exclude.Top,
            Right = exclude.Right, Bottom = exclude.Bottom
        };
        tracking = true;
        try
        {
            // RETURNCOMMAND | RIGHTBUTTON | VERTICAL
            int id = TrackPopupMenuEx(handle, 0x142, point.X, point.Y, owner, ref place);
            return id > 0 && id <= commands.Count ? commands[id - 1] : null;
        }
        finally
        {
            tracking = false;
            // Finish the notification-area interaction before a subsequent click.
            PostMessage(owner, 0, IntPtr.Zero, IntPtr.Zero);
        }
    }
    public void Cancel()
    {
        if (tracking)
            EndMenu();
    }
    public void Dispose()
    {
        if (handle != IntPtr.Zero)
            DestroyMenu(handle);
    }
}
}
