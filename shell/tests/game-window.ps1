<#
A stand in for a game, for e2e-game.ps1: a full screen window of our own that
logs every input it gets and every time it loses the focus. It ends when the
file <Log>.stop appears, and by itself after -Seconds.
  hidden      covers the monitor, pointer hidden and clipped to it
  borderless  covers the monitor, pointer visible and free
  windowed    an ordinary window, pointer hidden and clipped to it
  cover       no game: an ordinary window with a free pointer that comes to the
              front, around the pointer, when F24 is pressed. A window that gets
              its own hotkey may take the foreground, also in the middle of a drag
#>
param([Parameter(Mandatory)] [string]$Log, [ValidateSet('hidden', 'borderless', 'windowed', 'cover')] [string]$Mode = 'hidden', [int]$Seconds = 60)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -ReferencedAssemblies System.Windows.Forms, System.Drawing @'
using System; using System.IO; using System.Drawing; using System.Windows.Forms; using System.Runtime.InteropServices;
public class FakeGame : Form {
  [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
  // The first show follows the hidden start of this process, so a window that must be seen shows itself again.
  [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int how);
  readonly string log; readonly string mode; readonly DateTime end; int moves; bool grabbed;
  public static void Go(string log, string mode, int seconds) { SetProcessDPIAware(); Application.Run(new FakeGame(log, mode, seconds)); }
  void L(string s) { File.AppendAllText(log, DateTime.Now.ToString("HH:mm:ss.fff") + " " + s + "\r\n"); }
  FakeGame(string log, string mode, int seconds) {
    this.log = log; this.mode = mode; end = DateTime.Now.AddSeconds(seconds);
    Text = "PeelFakeGame"; BackColor = Color.DarkSlateGray; StartPosition = FormStartPosition.Manual; KeyPreview = true;
    var screen = Screen.PrimaryScreen.Bounds;
    if (mode == "windowed") { Bounds = new Rectangle(screen.X + 100, screen.Y + 100, 800, 500); }
    else if (mode == "cover") { Bounds = new Rectangle(screen.X + 100, screen.Y + 100, 800, 500); }
    else { FormBorderStyle = FormBorderStyle.None; Bounds = screen; }
    var t = new Timer { Interval = 100 };
    t.Tick += (s, e) => { if (DateTime.Now > end || File.Exists(log + ".stop")) Close(); };
    t.Start();
  }
  protected override void OnShown(EventArgs e) { base.OnShown(e); if (mode == "cover" && !RegisterHotKey(Handle, 1, 0, 0x87)) L("no hotkey"); L("ready " + Handle.ToInt64()); }
  protected override void OnActivated(EventArgs e) { base.OnActivated(e); L("activated"); if (mode == "hidden" || mode == "windowed") { Cursor.Clip = RectangleToScreen(ClientRectangle); if (!grabbed) { Cursor.Hide(); grabbed = true; } } }
  protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); L("focus lost"); Free(); }
  protected override void OnFormClosed(FormClosedEventArgs e) { Free(); L("closed after " + moves + " moves"); base.OnFormClosed(e); }
  protected override void WndProc(ref Message m) {
    if (m.Msg == 0x0312) { var p = Cursor.Position; Location = new Point(p.X - Width / 2, p.Y - Height / 2); ShowWindow(Handle, 5); Activate(); L("in front at " + Bounds + ", pointer " + p); }
    base.WndProc(ref m);
  }
  void Free() { Cursor.Clip = Rectangle.Empty; if (grabbed) { Cursor.Show(); grabbed = false; } }
  protected override void OnMouseDown(MouseEventArgs e) { L("mouse down"); }
  protected override void OnMouseUp(MouseEventArgs e) { L("mouse up"); }
  protected override void OnMouseMove(MouseEventArgs e) { moves++; }
  protected override void OnKeyDown(KeyEventArgs e) { L("key " + e.KeyCode + (e.Control && e.Alt ? " chord" : "")); e.Handled = true; }
}
'@
[FakeGame]::Go($Log, $Mode, $Seconds)
