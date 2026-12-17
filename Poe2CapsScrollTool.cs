// Poe2 Caps+scroll tool: remaps Caps Lock, scroll up and scroll down while it is running.
// Nothing is installed and no registry keys are touched; closing the app undoes everything.
// One physical press or scroll notch never produces more than one key press.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Media;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle(Program.Name)]
[assembly: AssemblyProduct(Program.Name)]
[assembly: AssemblyVersion("1.2.0.0")]

static class Program
{
    public const string Name = "Poe2 Caps+scroll tool";

    [STAThread]
    static void Main()
    {
        bool first;
        using (new Mutex(true, "Poe2CapsScrollTool.Running", out first))
        using (var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "Poe2CapsScrollTool.Show"))
        {
            if (!first)
            {
                // Already running: ask that copy to open its window instead.
                Native.AllowSetForegroundWindow(-1);
                showSignal.Set();
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var form = new MainForm();
            form.Start();
            ThreadPool.RegisterWaitForSingleObject(showSignal,
                delegate { form.BeginInvoke((Action)form.ShowSettings); }, null, Timeout.Infinite, false);
            Application.Run();
            form.Stop();
        }
    }
}

// ---------------------------------------------------------------- keys

sealed class Key
{
    public readonly int Vk;      // Windows virtual-key code; 0 = leave the input alone
    public readonly string Name;
    public Key(int vk, string name) { Vk = vk; Name = name; }
    public override string ToString() { return Name; }
    public bool IsMouse { get { return Vk >= 1 && Vk <= 6; } }

    public static readonly Key None = new Key(0, "(no change)");
    public static readonly List<Key> All = Build();
    // The toggle key is hidden from the game, so left and right click must never be offered for it.
    public static readonly List<Key> ForToggle =
        new[] { new Key(0, "(none)") }.Concat(All.Where(k => k.Vk > 2)).ToList();

    static List<Key> Build()
    {
        var l = new List<Key> { None };
        for (int c = 'A'; c <= 'Z'; c++) l.Add(new Key(c, ((char)c).ToString()));
        for (int c = '0'; c <= '9'; c++) l.Add(new Key(c, ((char)c).ToString()));

        // Punctuation differs between keyboard layouts, so ask Windows what each key prints.
        var names = new Dictionary<char, string> {
            {'[', "left bracket"}, {']', "right bracket"}, {'\\', "backslash"}, {';', "semicolon"},
            {'\'', "apostrophe"}, {',', "comma"}, {'.', "period"}, {'/', "slash"},
            {'-', "minus"}, {'=', "equals"}, {'`', "backtick"} };
        foreach (int vk in new[] { 0xDB, 0xDD, 0xDC, 0xBA, 0xDE, 0xBC, 0xBE, 0xBF, 0xBD, 0xBB, 0xC0 })
        {
            char c = (char)(Native.MapVirtualKey((uint)vk, 2) & 0x7FFF);
            if (c == 0) continue;
            string n;
            l.Add(new Key(vk, names.TryGetValue(c, out n) ? c + "  (" + n + ")" : c.ToString()));
        }

        for (int i = 1; i <= 24; i++) l.Add(new Key(0x6F + i, "F" + i));
        for (int i = 0; i <= 9; i++) l.Add(new Key(0x60 + i, "Numpad " + i));
        l.Add(new Key(0x6A, "Numpad *")); l.Add(new Key(0x6B, "Numpad +"));
        l.Add(new Key(0x6D, "Numpad -")); l.Add(new Key(0x6E, "Numpad ."));
        l.Add(new Key(0x6F, "Numpad /"));
        l.Add(new Key(0x20, "Space")); l.Add(new Key(0x09, "Tab")); l.Add(new Key(0x0D, "Enter"));
        l.Add(new Key(0x08, "Backspace")); l.Add(new Key(0x1B, "Esc"));
        l.Add(new Key(0xA0, "Left Shift")); l.Add(new Key(0xA1, "Right Shift"));
        l.Add(new Key(0xA2, "Left Ctrl")); l.Add(new Key(0xA3, "Right Ctrl"));
        l.Add(new Key(0xA4, "Left Alt")); l.Add(new Key(0xA5, "Right Alt"));
        l.Add(new Key(0x2D, "Insert")); l.Add(new Key(0x2E, "Delete"));
        l.Add(new Key(0x24, "Home")); l.Add(new Key(0x23, "End"));
        l.Add(new Key(0x21, "Page Up")); l.Add(new Key(0x22, "Page Down"));
        l.Add(new Key(0x26, "Up arrow")); l.Add(new Key(0x28, "Down arrow"));
        l.Add(new Key(0x25, "Left arrow")); l.Add(new Key(0x27, "Right arrow"));
        l.Add(new Key(0x91, "Scroll Lock"));
        l.Add(new Key(0x04, "Middle mouse")); l.Add(new Key(0x05, "Mouse 4")); l.Add(new Key(0x06, "Mouse 5"));
        l.Add(new Key(0x01, "Left mouse")); l.Add(new Key(0x02, "Right mouse"));
        return l;
    }


}

// ---------------------------------------------------------------- input hooks

static class Engine
{
    // Every event we send carries this tag so our own hooks never remap our own output.
    static readonly UIntPtr Tag = (UIntPtr)0x4B52424EU;
    const int MaxQueuedTaps = 3;   // stops a fast spin from still firing after the wheel stops
    const int TapGapMs = 20;
    const string PoeTitle = "Path of Exile 2", PoeClass = "POEWindowClass";   // PoE1 shares the class, not the title

    // Set by the UI, read by the hook threads.
    public static volatile Key Caps = Key.None, Up = Key.None, Down = Key.None, Toggle = Key.None;
    public static volatile bool Active;
    public static volatile bool PoeOnly = true;
    public static volatile int TapMs = 30;
    public static volatile int CooldownMs = 150;
    public static IntPtr Window;             // our own window
    public static volatile bool MenuOpen;    // a dropdown is open, so let the wheel scroll it
    public static Action<string> Detected;   // an input was used while our own window is focused
    public static Action Toggled;            // the toggle key was pressed; the UI flips Active

    static Native.HookProc kbProc, msProc;   // kept in fields so the GC can't collect them
    static Thread hookThread, tapThread;
    static uint hookThreadId;
    static string hookError;
    static bool capsDown, capsSwallowed;     // the real Caps Lock key, and whether we took over this press
    static bool toggleDown, toggleSwallowed; // the same for the toggle key
    static Key held;                         // key currently held down by Caps Lock
    static int wheelAcc;
    static readonly Stopwatch clock = Stopwatch.StartNew();
    static readonly long[] lastScroll = { -1000000, -1000000 };   // up, down
    static readonly LinkedList<Key> taps = new LinkedList<Key>();
    static bool stopping;

    public static string Start()
    {
        var ready = new ManualResetEvent(false);
        hookThread = new Thread(() => HookLoop(ready)) { IsBackground = true, Priority = ThreadPriority.Highest };
        hookThread.Start();
        ready.WaitOne();
        tapThread = new Thread(TapLoop) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
        tapThread.Start();
        return hookError;
    }

    public static void Stop()
    {
        Native.PostThreadMessage(hookThreadId, 0x0012 /*WM_QUIT*/, IntPtr.Zero, IntPtr.Zero);
        hookThread.Join(1000);
        lock (taps) { stopping = true; taps.Clear(); Monitor.Pulse(taps); }
        tapThread.Join(1000);
    }

    // The hooks get their own thread so a busy window can never make the mouse feel laggy.
    static void HookLoop(ManualResetEvent ready)
    {
        kbProc = KeyboardHook; msProc = MouseHook;
        IntPtr mod = Native.GetModuleHandle(null);
        IntPtr kb = Native.SetWindowsHookEx(13 /*WH_KEYBOARD_LL*/, kbProc, mod, 0);
        IntPtr ms = Native.SetWindowsHookEx(14 /*WH_MOUSE_LL*/, msProc, mod, 0);
        if (kb == IntPtr.Zero || ms == IntPtr.Zero)
            hookError = "Windows refused the input hook (error " + Marshal.GetLastWin32Error() + ").";
        hookThreadId = Native.GetCurrentThreadId();
        Native.MSG m;
        Native.PeekMessage(out m, IntPtr.Zero, 0, 0, 0);   // creates the message queue before Stop() can post to it
        ready.Set();
        while (Native.GetMessage(out m, IntPtr.Zero, 0, 0) > 0) { }
        Native.UnhookWindowsHookEx(kb);
        Native.UnhookWindowsHookEx(ms);
        if (held != null) { Send(held, false); held = null; }
    }

    static bool OwnWindowFocused { get { return Window != IntPtr.Zero && Native.GetForegroundWindow() == Window; } }
    static bool TargetFocused { get { return !PoeOnly || IsPoe(Native.GetForegroundWindow()); } }
    public static bool PoeOpen { get { return Native.FindWindow(PoeClass, PoeTitle) != IntPtr.Zero; } }

    static bool IsPoe(IntPtr window)
    {
        var s = new StringBuilder(64);
        // Unlike GetWindowText, this never sends a message, so it can't stall the hook.
        Native.InternalGetWindowText(window, s, s.Capacity);
        if (s.ToString() != PoeTitle) return false;
        Native.GetClassName(window, s, s.Capacity);
        return s.ToString() == PoeClass;
    }

    static void Notify(string input, Key k)
    {
        var d = Detected;
        if (d != null) d(input + "  →  " + k.Name);
    }

    static IntPtr KeyboardHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var e = (Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.KBDLLHOOKSTRUCT));
            bool released = (e.flags & 0x80) != 0;
            if (e.dwExtraInfo != Tag &&
                (e.vkCode == 0x14 /*VK_CAPITAL*/ ? HandleCaps(released) : HandleToggle((int)e.vkCode, released)))
                return (IntPtr)1;
        }
        return Native.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    // Returns true when the real Caps Lock event should be swallowed. The first press decides, and its
    // repeats and release follow it, so switching windows mid-press can't leave a key stuck.
    static bool HandleCaps(bool released)
    {
        if (released)
        {
            capsDown = false;
            if (held != null) { Send(held, false); held = null; }
            return capsSwallowed;
        }
        if (capsDown)   // keyboard auto-repeat
        {
            if (held != null && !held.IsMouse && TargetFocused) Send(held, true);
            return capsSwallowed;
        }
        capsDown = true;
        Key k = Caps;
        bool own = OwnWindowFocused;
        capsSwallowed = Active && k.Vk != 0 && (own || TargetFocused);
        if (!capsSwallowed) return false;
        if (own) Notify("Caps Lock", k);
        else { held = k; Send(k, true); }
        return true;
    }

    // Works whether rebinds are on or off, but only where they apply; elsewhere the key is left alone.
    static bool HandleToggle(int vk, bool released)
    {
        if (vk == 0 || vk != Toggle.Vk) return false;
        if (released) { toggleDown = false; return toggleSwallowed; }
        if (!toggleDown)   // ignore auto-repeat
        {
            toggleDown = true;
            toggleSwallowed = !MenuOpen && (OwnWindowFocused || TargetFocused);
            var t = Toggled;
            if (toggleSwallowed && t != null) t();
        }
        return toggleSwallowed;
    }

    static IntPtr MouseHook(int code, IntPtr wParam, IntPtr lParam)
    {
        int msg = (int)wParam;
        bool wheel = msg == 0x020A, down = msg == 0x0207 || msg == 0x020B, up = msg == 0x0208 || msg == 0x020C;
        if (code >= 0 && (wheel || down || up))   // skip movement and left/right clicks at once
        {
            var e = (Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
            int data = (short)(e.mouseData >> 16);
            if (e.dwExtraInfo != Tag &&
                (wheel ? HandleWheel(data) : HandleToggle(msg <= 0x0208 ? 4 /*middle*/ : 4 + data /*Mouse 4 or 5*/, up)))
                return (IntPtr)1;
        }
        return Native.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    static bool HandleWheel(int delta)
    {
        Key k = delta > 0 ? Up : Down;
        bool own = OwnWindowFocused;
        if (!Active || MenuOpen || k.Vk == 0 || !(own || TargetFocused)) return false;
        // 120 = one notch. Smooth wheels send smaller steps, so add them up.
        if ((wheelAcc ^ delta) < 0) wheelAcc = 0;
        wheelAcc += delta;
        for (; Math.Abs(wheelAcc) >= 120; wheelAcc -= 120 * Math.Sign(wheelAcc))
        {
            if (!CooldownOver(delta > 0 ? 0 : 1)) continue;
            if (own) Notify(delta > 0 ? "Scroll up" : "Scroll down", k);
            else QueueTap(k);
        }
        return true;
    }

    // Each direction has its own cooldown, so reversing the wheel always responds at once.
    static bool CooldownOver(int direction)
    {
        long now = clock.ElapsedMilliseconds;
        if (now - lastScroll[direction] < CooldownMs) return false;
        lastScroll[direction] = now;
        return true;
    }

    static void QueueTap(Key k)
    {
        lock (taps)
        {
            if (taps.Count > 0 && taps.Last.Value != k) taps.Clear();   // changed direction
            if (taps.Count < MaxQueuedTaps) { taps.AddLast(k); Monitor.Pulse(taps); }
        }
    }

    // A wheel notch has no "held" state, so press the key long enough for the game to see it.
    static void TapLoop()
    {
        Native.timeBeginPeriod(1);
        while (true)
        {
            Key k;
            lock (taps)
            {
                while (taps.Count == 0 && !stopping) Monitor.Wait(taps);
                if (stopping) break;
                k = taps.First.Value;
                taps.RemoveFirst();
            }
            Send(k, true);
            Thread.Sleep(TapMs);
            Send(k, false);
            Thread.Sleep(TapGapMs);
        }
        Native.timeEndPeriod(1);
    }

    // When remapped everywhere, Caps Lock could no longer be turned off if it was already on.
    // Not needed in PoE2-only mode: it still works normally in every other window.
    public static void TurnCapsLockOff()
    {
        if (PoeOnly || !Active || Caps.Vk == 0 || !Control.IsKeyLocked(Keys.CapsLock)) return;
        var caps = new Key(0x14, "Caps Lock");
        Send(caps, true);
        Send(caps, false);
    }

    static void Send(Key k, bool down)
    {
        var i = new Native.INPUT();
        if (k.IsMouse)
        {
            i.type = 0;
            i.u.mi.dwExtraInfo = Tag;
            switch (k.Vk)
            {
                case 1: i.u.mi.dwFlags = down ? 0x0002u : 0x0004u; break;
                case 2: i.u.mi.dwFlags = down ? 0x0008u : 0x0010u; break;
                case 4: i.u.mi.dwFlags = down ? 0x0020u : 0x0040u; break;
                default: i.u.mi.dwFlags = down ? 0x0080u : 0x0100u; i.u.mi.mouseData = (uint)(k.Vk - 4); break;
            }
        }
        else
        {
            // Many games read the hardware scan code rather than the virtual key, so send both.
            i.type = 1;
            i.u.ki.wVk = (ushort)k.Vk;
            i.u.ki.wScan = (ushort)Native.MapVirtualKey((uint)k.Vk, 0);
            i.u.ki.dwFlags = (down ? 0u : 2u) | (IsExtended(k.Vk) ? 1u : 0u);
            i.u.ki.dwExtraInfo = Tag;
        }
        Native.SendInput(1, new[] { i }, Marshal.SizeOf(typeof(Native.INPUT)));
    }

    static bool IsExtended(int vk)
    {
        return (vk >= 0x21 && vk <= 0x28) || vk == 0x2D || vk == 0x2E   // navigation keys
            || vk == 0x6F || vk == 0xA3 || vk == 0xA5;                  // numpad /, right Ctrl, right Alt
    }
}

// ---------------------------------------------------------------- window and taskbar icon

sealed class MainForm : Form
{
    static readonly string IniPath = Path.ChangeExtension(Application.ExecutablePath, ".ini");

    readonly ComboBox caps = KeyBox(Key.All), up = KeyBox(Key.All), down = KeyBox(Key.All), toggle = KeyBox(Key.ForToggle);
    readonly NumericUpDown cooldown = NumberBox(0, 2000, 10), tap = NumberBox(10, 200, 5);
    readonly CheckBox poeOnly = Check("Only when Path of Exile 2 is focused"), active = Check("Rebinds on"), beep = Check("Beep when the toggle key is used");
    readonly Label status = Note();
    readonly NotifyIcon tray = new NotifyIcon();
    readonly MenuItem trayActive = new MenuItem("Rebinds on");
    bool loading = true, firstRun = true;

    static ComboBox KeyBox(List<Key> keys)
    {
        var b = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190, MaxDropDownItems = 16, Anchor = AnchorStyles.Left };
        b.Items.AddRange(keys.ToArray());
        b.DropDown += delegate { Engine.MenuOpen = true; };
        b.DropDownClosed += delegate { Engine.MenuOpen = false; };
        // Scrolling over a closed box would otherwise silently change the key.
        b.MouseWheel += (s, e) => { if (!b.DroppedDown) ((HandledMouseEventArgs)e).Handled = true; };
        return b;
    }

    static NumericUpDown NumberBox(int min, int max, int step)
    {
        return new NumericUpDown { Minimum = min, Maximum = max, Increment = step, Width = 70, Anchor = AnchorStyles.Left };
    }

    static CheckBox Check(string text)
    {
        return new CheckBox { Text = text, Checked = true, AutoSize = true, Anchor = AnchorStyles.Left };
    }

    static Label Note()
    {
        return new Label { AutoSize = true, ForeColor = SystemColors.GrayText, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 3, 3) };
    }

    public MainForm()
    {
        Text = Program.Name;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font = new Font("Segoe UI", 9.75f);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = MinimizeBox = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var t = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Padding = new Padding(14) };
        AddRow(t, "Caps Lock", caps);
        AddRow(t, "Scroll up", up);
        AddRow(t, "Scroll down", down);
        AddRow(t, "Toggle rebinds on/off", toggle);
        AddRow(t, "Scroll cooldown (ms)", cooldown);
        AddRow(t, "Scroll press length (ms)", tap);
        var note = Note();
        note.Text = "Closing this window keeps the tool running.\nTo quit, right-click its icon by the clock and choose Close.";
        foreach (Control c in new Control[] { poeOnly, active, beep, status, note })
        {
            t.Controls.Add(c);
            t.SetColumnSpan(c, 2);
        }
        Controls.Add(t);

        LoadSettings();
        foreach (var b in new[] { caps, up, down, toggle }) b.SelectedIndexChanged += delegate { Apply(); };
        foreach (var n in new[] { cooldown, tap }) n.ValueChanged += delegate { Apply(); };
        foreach (var c in new[] { poeOnly, active, beep }) c.CheckedChanged += delegate { Apply(); };

        trayActive.Click += delegate { active.Checked = !active.Checked; };
        var settings = new MenuItem("Settings", delegate { ShowSettings(); }) { DefaultItem = true };
        tray.ContextMenu = new ContextMenu(new[] { settings, trayActive, new MenuItem("-"), new MenuItem("Close", delegate { Application.Exit(); }) });
        tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowSettings(); };
        tray.Icon = Icon;
    }

    static void AddRow(TableLayoutPanel t, string text, Control c)
    {
        t.Controls.Add(new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 16, 7) });
        t.Controls.Add(c);
    }

    // Runs from the taskbar icon; the window only opens by itself the first time.
    public void Start()
    {
        Engine.Window = Handle;
        Engine.Detected = s => { try { BeginInvoke((Action)(() => status.Text = "Detected: " + s)); } catch (InvalidOperationException) { } };
        Engine.Toggled = () => { try { BeginInvoke((Action)ToggleByKey); } catch (InvalidOperationException) { } };
        bool showWindow = firstRun;
        loading = false;
        Apply();
        string error = Engine.Start();
        tray.Visible = true;
        if (error != null) MessageBox.Show(error, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        if (showWindow) ShowSettings();
        else tray.ShowBalloonTip(3000, Text, "Running. Right-click this icon to close it.", ToolTipIcon.None);
    }

    public void Stop()
    {
        tray.Dispose();
        Engine.Detected = null;
        Engine.Toggled = null;
        Engine.Stop();
    }

    void ToggleByKey()
    {
        active.Checked = !active.Checked;
        if (beep.Checked) new SoundPlayer(Tone(active.Checked ? 880 : 440)).Play();   // high = on, low = off
    }

    // The game hides our window, so a short quiet tone says which way the toggle went.
    static MemoryStream Tone(int hz)
    {
        const int rate = 22050, count = rate / 10;
        var wav = new MemoryStream();
        var w = new BinaryWriter(wav);
        w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + count * 2);
        w.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); w.Write(16);
        w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write(Encoding.ASCII.GetBytes("data")); w.Write(count * 2);
        for (int i = 0; i < count; i++)   // fades in and out so it doesn't click
            w.Write((short)(5000 * Math.Sin(Math.PI * i / count) * Math.Sin(2 * Math.PI * hz * i / rate)));
        wav.Position = 0;
        return wav;
    }

    public void ShowSettings()
    {
        Show();
        Activate();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        CenterToScreen();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        UpdateStatus();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        base.OnFormClosing(e);
    }

    // Reached when something other than the X closes the window, such as Task Manager: quit completely.
    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        Application.Exit();
    }

    void Apply()
    {
        if (loading) return;
        Engine.Caps = (Key)caps.SelectedItem;
        Engine.Up = (Key)up.SelectedItem;
        Engine.Down = (Key)down.SelectedItem;
        Engine.Toggle = (Key)toggle.SelectedItem;
        Engine.CooldownMs = (int)cooldown.Value;
        Engine.TapMs = (int)tap.Value;
        Engine.PoeOnly = poeOnly.Checked;
        Engine.Active = active.Checked;
        Engine.TurnCapsLockOff();

        trayActive.Checked = active.Checked;
        tray.Text = Program.Name + (active.Checked ? ": on" : ": off");
        UpdateStatus();
        SaveSettings();
    }

    void UpdateStatus()
    {
        status.Text = !active.Checked ? "Rebinds are off."
            : (!poeOnly.Checked ? "" : Engine.PoeOpen ? "PoE2 found. " : "PoE2 isn't open. ") + "Press Caps Lock or scroll here to test.";
    }

    void LoadSettings()
    {
        // Defaults: keys nearly every game accepts and few use.
        int c = 0xDC, u = 0xDD, d = 0xDB, t = 0x71 /*F2*/, ms = 30, cool = 150;
        try
        {
            foreach (string line in File.ReadAllLines(IniPath))
            {
                string[] p = line.Split('=');
                int v;
                if (p.Length != 2 || !int.TryParse(p[1].Trim(), out v)) continue;
                switch (p[0].Trim())
                {
                    case "caps": c = v; break;
                    case "up": u = v; break;
                    case "down": d = v; break;
                    case "toggle": t = v; break;
                    case "beep": beep.Checked = v != 0; break;
                    case "tapms": ms = v; break;
                    case "cooldownms": cool = v; firstRun = false; break;
                    case "poeonly": poeOnly.Checked = v != 0; break;
                }
            }
        }
        catch (IOException) { }                   // first run
        catch (UnauthorizedAccessException) { }
        Select(caps, c);
        Select(up, u);
        Select(down, d);
        Select(toggle, t);
        tap.Value = Math.Max(tap.Minimum, Math.Min(tap.Maximum, ms));
        cooldown.Value = Math.Max(cooldown.Minimum, Math.Min(cooldown.Maximum, cool));
    }

    static void Select(ComboBox box, int vk)
    {
        box.SelectedIndex = Math.Max(0, box.Items.Cast<Key>().ToList().FindIndex(k => k.Vk == vk));
    }

    void SaveSettings()
    {
        try
        {
            File.WriteAllLines(IniPath, new[] {
                "caps=" + Engine.Caps.Vk, "up=" + Engine.Up.Vk, "down=" + Engine.Down.Vk, "tapms=" + Engine.TapMs,
                "cooldownms=" + Engine.CooldownMs, "poeonly=" + (Engine.PoeOnly ? 1 : 0),
                "toggle=" + Engine.Toggle.Vk, "beep=" + (beep.Checked ? 1 : 0) });
        }
        catch (IOException) { }                   // read-only folder: settings just won't be remembered
        catch (UnauthorizedAccessException) { }
    }
}

// ---------------------------------------------------------------- Win32

static class Native
{
    public delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public UIntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)]
    public struct MSLLHOOKSTRUCT { public int x, y; public uint mouseData, flags, time; public UIntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)]
    public struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT { public uint type; public InputUnion u; }
    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public UIntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public UIntPtr dwExtraInfo; }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
    [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [DllImport("user32.dll")] public static extern uint MapVirtualKey(uint code, uint type);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int InternalGetWindowText(IntPtr hwnd, StringBuilder s, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hwnd, StringBuilder s, int max);
    [DllImport("user32.dll")] public static extern int GetMessage(out MSG m, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] public static extern bool PeekMessage(out MSG m, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] public static extern bool PostThreadMessage(uint thread, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string name);
    [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] public static extern uint timeEndPeriod(uint ms);
}
