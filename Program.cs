using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text.Json;
using System.Windows.Forms;

// ─── Entry Point ────────────────────────────────────────────────────────────────
static class Program
{
    static readonly string DataPath = Path.GetFullPath(
        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "events.json"));

    static readonly string SettingsPath = Path.GetFullPath(
        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json"));

    static List<ScheduledEvent> events = [];
    static readonly Lock FileLock = new();

    [STAThread]
    static async Task Main(string[] args)
    {
        if (args.Contains("--background"))
        {
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            await RunBackgroundMonitor();
            return;
        }

        LoadEvents();
        HandleStartupRegistration();
        EnsureBackgroundProcessRunning();

        while (true)
        {
            LoadEvents();
            Console.Clear();
            Console.Title = "Event Scheduler";
            Console.WriteLine("╔══════════════════════════════════╗");
            Console.WriteLine("║         Event Scheduler          ║");
            Console.WriteLine("╠══════════════════════════════════╣");
            Console.WriteLine("║  1. Schedule New Event           ║");
            Console.WriteLine("║  2. Remove Scheduled Event       ║");
            Console.WriteLine("║  3. View Past Events             ║");
            Console.WriteLine("║  4. Startup Settings             ║");
            Console.WriteLine("║  5. Exit                         ║");
            Console.WriteLine("╚══════════════════════════════════╝");

            var upcoming = events
                .Where(e => e.TriggerTime > DateTime.Now)
                .OrderBy(e => e.TriggerTime)
                .Take(5)
                .ToList();

            if (upcoming.Count > 0)
            {
                Console.WriteLine("\n  Upcoming Events:");
                foreach (var ev in upcoming)
                    Console.WriteLine($"    • {ev.TriggerTime:MMM dd, yyyy hh:mm tt}  —  {ev.Description}");
            }
            else
            {
                Console.WriteLine("\n  No upcoming events scheduled.");
            }

            Console.Write("\nSelect option: ");
            switch (Console.ReadLine())
            {
                case "1": ScheduleNewEvent(); break;
                case "2": RemoveEvent(); break;
                case "3": ViewPastEvents(); break;
                case "4": ChangeStartupSetting(); break;
                case "5": ExitProgram(); return;
                default:
                    Console.ForegroundColor = ConsoleColor.Red;
                    Console.WriteLine("Invalid option.");
                    Console.ResetColor();
                    Pause();
                    break;
            }
        }
    }

    // ─── Background Monitor ──────────────────────────────────────────────────────
    static async Task RunBackgroundMonitor()
    {
        while (true)
        {
            try
            {
                LoadEvents();
                bool changed = false;

                foreach (var ev in events.Where(e => !e.Fired && e.TriggerTime <= DateTime.Now).ToList())
                {
                    ShowOverlayNotification(ev.Description, ev.TriggerTime);
                    ev.Fired = true;
                    changed = true;
                }

                if (changed) SaveEvents();
            }
            catch { /* keep running silently */ }

            await Task.Delay(30_000); // check every 30 seconds
        }
    }

    // ─── Overlay Notification ────────────────────────────────────────────────────
    static void ShowOverlayNotification(string description, DateTime time)
    {
        var t = new Thread(() =>
        {
            Application.EnableVisualStyles();
            new NotificationPopup("Event Reminder", description, time).ShowAndAnimate();
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
    }

    // ─── Registry Helpers ────────────────────────────────────────────────────────
    const string TaskName = "EventSchedulerStartup";
    const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ApprovedKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    // Writes to both Run and StartupApproved so Windows Settings shows the entry as enabled
    static void RegisterStartup(string exePath)
    {
        using var runKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)!;
        runKey.SetValue(TaskName, $"\"{exePath}\" --background");

        using var approvedKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(ApprovedKeyPath, writable: true)!;
        byte[] enabled = new byte[12];
        enabled[0] = 0x02; // 0x02 = enabled, 0x03 = disabled
        approvedKey.SetValue(TaskName, enabled, Microsoft.Win32.RegistryValueKind.Binary);
    }

    // Removes from both keys so no disabled orphan lingers in Startup Apps
    static void UnregisterStartup()
    {
        using var runKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)!;
        runKey.DeleteValue(TaskName, throwOnMissingValue: false);

        using var approvedKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(ApprovedKeyPath, writable: true)!;
        approvedKey.DeleteValue(TaskName, throwOnMissingValue: false);
    }

    // Checks both keys — if user disabled it via Windows Settings (byte 0x03) treat as not registered
    static bool IsStartupRegistered()
    {
        using var runKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath);
        if (runKey?.GetValue(TaskName) == null) return false;

        using var approvedKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(ApprovedKeyPath);
        var approvedVal = approvedKey?.GetValue(TaskName) as byte[];
        if (approvedVal != null && approvedVal[0] == 0x03) return false;

        return true;
    }

    // ─── Startup Registration (first launch prompt) ──────────────────────────────
    static void HandleStartupRegistration()
    {
        StartupSettings settings;
        try
        {
            settings = File.Exists(SettingsPath)
                ? JsonSerializer.Deserialize<StartupSettings>(File.ReadAllText(SettingsPath)) ?? new()
                : new();
        }
        catch { settings = new(); }

        // Already answered — never ask again
        if (settings.StartupChoiceMade.HasValue) return;

        // First launch — prompt
        Console.WriteLine();
        Console.WriteLine("  ┌─────────────────────────────────────────┐");
        Console.WriteLine("  │         Run on Windows Startup?         │");
        Console.WriteLine("  │                                         │");
        Console.WriteLine("  │  This lets the scheduler check events   │");
        Console.WriteLine("  │  automatically after every reboot.      │");
        Console.WriteLine("  │                                         │");
        Console.WriteLine("  │  You can change this in Startup Apps    │");
        Console.WriteLine("  │  in Windows Settings at any time.       │");
        Console.WriteLine("  └─────────────────────────────────────────┘");
        Console.Write("\n  Register as startup app? (Y/n): ");

        bool accepted = !Console.ReadLine()?.Trim().Equals("n", StringComparison.OrdinalIgnoreCase) ?? true;

        if (accepted)
        {
            string exePath = Process.GetCurrentProcess().MainModule!.FileName;
            RegisterStartup(exePath); // uses both-key write
            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine("  [OK] Registered. You can disable it in Settings > Apps > Startup.");
            Console.ResetColor();
        }
        else
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine("  Skipped. You can always relaunch manually after a reboot.");
            Console.ResetColor();
        }

        settings.StartupChoiceMade = accepted;
        File.WriteAllText(SettingsPath,
            JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));

        Thread.Sleep(1200);
    }

    // ─── Ensure background process is running ───────────────────────────────────
    static void EnsureBackgroundProcessRunning()
    {
        string exePath = Process.GetCurrentProcess().MainModule?.FileName ?? "";
        if (string.IsNullOrEmpty(exePath)) return;

        bool alreadyRunning = Process.GetProcessesByName(
                Path.GetFileNameWithoutExtension(exePath))
            .Any(p => p.Id != Environment.ProcessId &&
                      p.MainModule?.FileName == exePath);

        if (!alreadyRunning)
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = "--background",
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            });
        }
    }

    // ─── Option 1: Schedule New Event ───────────────────────────────────────────
    static void ScheduleNewEvent()
    {
        Console.Clear();
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine("=== Schedule New Event ===\n");
        Console.ResetColor();

        int month = PromptInt("Enter month (1-12): ", 1, 12);
        int maxDay = DateTime.DaysInMonth(DateTime.Now.Year, month);
        int day = PromptInt($"Enter day (1-{maxDay}): ", 1, maxDay);

        int year = DateTime.Now.Year;
        if (new DateTime(year, month, day) < DateTime.Now.Date)
        {
            Console.Write($"That date has passed in {year}. Schedule for {year + 1}? (Y/n): ");
            if (!Console.ReadLine()!.Equals("n", StringComparison.OrdinalIgnoreCase)) year++;
        }

        int hour12 = PromptInt("Enter hour (1-12): ", 1, 12);
        int minute = PromptInt("Enter minute (0-59): ", 0, 59);

        Console.Write("AM or PM? (A/P): ");
        string? ampm = Console.ReadLine()?.Trim().ToUpper();
        while (ampm != "A" && ampm != "P")
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.Write("Please enter A for AM or P for PM: ");
            Console.ResetColor();
            ampm = Console.ReadLine()?.Trim().ToUpper();
        }

        int hour24 = ampm == "P"
            ? (hour12 == 12 ? 12 : hour12 + 12)
            : (hour12 == 12 ? 0 : hour12);

        var triggerTime = new DateTime(year, month, day, hour24, minute, 0);

        if (triggerTime <= DateTime.Now)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("That time has already passed. Event not saved.");
            Console.ResetColor();
            Pause();
            return;
        }

        Console.Write("Enter event description: ");
        var description = Console.ReadLine()?.Trim();
        if (string.IsNullOrWhiteSpace(description))
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("Description cannot be empty.");
            Console.ResetColor();
            Pause();
            return;
        }

        var newEvent = new ScheduledEvent
        {
            Id = Guid.NewGuid().ToString("N")[..8].ToUpper(),
            TriggerTime = triggerTime,
            Description = description
        };

        events.Add(newEvent);
        SaveEvents();

        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine($"\n[OK] Event scheduled: [{newEvent.Id}] {triggerTime:MMM dd, yyyy hh:mm tt}");
        Console.WriteLine($"  \"{description}\"");
        Console.ResetColor();
        Pause();
    }

    // ─── Option 2: Remove Scheduled Event ───────────────────────────────────────
    static void RemoveEvent()
    {
        Console.Clear();
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine("=== Remove Scheduled Event ===\n");
        Console.ResetColor();

        var active = events.Where(e => !e.Fired).OrderBy(e => e.TriggerTime).ToList();

        if (active.Count == 0)
        {
            Console.WriteLine("No scheduled events to remove.");
            Pause();
            return;
        }

        for (int i = 0; i < active.Count; i++)
            Console.WriteLine($"  {i + 1}. [{active[i].Id}] {active[i].TriggerTime:MMM dd, yyyy hh:mm tt}  —  {active[i].Description}");

        Console.Write("\nEnter number to remove (or 0 to cancel): ");

        if (!int.TryParse(Console.ReadLine(), out int choice) || choice < 0 || choice > active.Count)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("Invalid selection.");
            Console.ResetColor();
            Pause();
            return;
        }

        if (choice == 0) { Console.WriteLine("Cancelled."); Pause(); return; }

        var toRemove = active[choice - 1];
        Console.Write($"\nRemove \"{toRemove.Description}\" on {toRemove.TriggerTime:MMM dd hh:mm tt}? (y/N): ");

        if (Console.ReadLine()!.Equals("y", StringComparison.OrdinalIgnoreCase))
        {
            events.Remove(toRemove);
            SaveEvents();
            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine("Event removed.");
            Console.ResetColor();
        }
        else Console.WriteLine("Cancelled.");

        Pause();
    }

    // ─── Option 3: View Past Events ─────────────────────────────────────────────
    static void ViewPastEvents()
    {
        Console.Clear();
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine("=== Past Events ===\n");
        Console.ResetColor();

        var past = events
            .Where(e => e.Fired)
            .OrderByDescending(e => e.TriggerTime)
            .ToList();

        if (past.Count == 0)
        {
            Console.WriteLine("  No past events on record.");
            Pause();
            return;
        }

        Console.WriteLine($"  {past.Count} event(s) in history:\n");
        foreach (var ev in past)
            Console.WriteLine($"  [{ev.Id}] {ev.TriggerTime:MMM dd, yyyy hh:mm tt}  —  {ev.Description}");

        Console.WriteLine();
        Console.Write("  Clear history? (y/N): ");
        if (Console.ReadLine()?.Trim().Equals("y", StringComparison.OrdinalIgnoreCase) == true)
        {
            // Confirm before wiping
            Console.Write("  Are you sure? This cannot be undone. (y/N): ");
            if (Console.ReadLine()?.Trim().Equals("y", StringComparison.OrdinalIgnoreCase) == true)
            {
                events.RemoveAll(e => e.Fired);
                SaveEvents();
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine("  [OK] History cleared.");
                Console.ResetColor();
            }
            else Console.WriteLine("  Cancelled.");
        }

        Pause();
    }

    // ─── Option 4: Startup Settings ─────────────────────────────────────────────
    static void ChangeStartupSetting()
    {
        Console.Clear();
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine("=== Startup Settings ===\n");
        Console.ResetColor();

        bool isRegistered = IsStartupRegistered();

        Console.WriteLine($"  Current status: {(isRegistered ? "[ON]  Runs on startup" : "[OFF] Not registered")}");
        Console.WriteLine();

        if (isRegistered)
        {
            Console.Write("  Remove from startup? (y/N): ");
            if (Console.ReadLine()?.Trim().Equals("y", StringComparison.OrdinalIgnoreCase) == true)
            {
                UnregisterStartup();
                UpdateSettingsChoice(false);
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine("  [OK] Removed from startup.");
                Console.ResetColor();
            }
            else Console.WriteLine("  No changes made.");
        }
        else
        {
            Console.Write("  Register to run on startup? (y/N): ");
            if (Console.ReadLine()?.Trim().Equals("y", StringComparison.OrdinalIgnoreCase) == true)
            {
                string exePath = Process.GetCurrentProcess().MainModule!.FileName;
                RegisterStartup(exePath);
                UpdateSettingsChoice(true);
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine("  [OK] Registered. Visible in Settings > Apps > Startup.");
                Console.ResetColor();
            }
            else Console.WriteLine("  No changes made.");
        }

        Pause();
    }

    static void UpdateSettingsChoice(bool choice)
    {
        try
        {
            StartupSettings settings;
            try
            {
                settings = File.Exists(SettingsPath)
                    ? JsonSerializer.Deserialize<StartupSettings>(File.ReadAllText(SettingsPath)) ?? new()
                    : new();
            }
            catch { settings = new(); }

            settings.StartupChoiceMade = choice;
            File.WriteAllText(SettingsPath,
                JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* non-critical */ }
    }

    // ─── Exit ───────────────────────────────────────────────────────────────────
    static void ExitProgram()
    {
        string exePath = Process.GetCurrentProcess().MainModule?.FileName ?? "";
        string exeName = Path.GetFileNameWithoutExtension(exePath);

        var bgProcesses = Process.GetProcessesByName(exeName)
            .Where(p => p.Id != Environment.ProcessId &&
                        p.MainModule?.FileName == exePath)
            .ToList();

        if (bgProcesses.Count > 0)
        {
            Console.WriteLine();
            Console.Write("  Kill background monitor process too? (y/N): ");
            if (Console.ReadLine()?.Trim().Equals("y", StringComparison.OrdinalIgnoreCase) == true)
            {
                foreach (var p in bgProcesses)
                {
                    try { p.Kill(); } catch { /* already dead */ }
                }
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine("  [OK] Background process stopped.");
                Console.ResetColor();
                Thread.Sleep(600);
            }
        }
    }

    // ─── Helpers ────────────────────────────────────────────────────────────────
    static int PromptInt(string prompt, int min, int max)
    {
        while (true)
        {
            Console.Write(prompt);
            if (int.TryParse(Console.ReadLine(), out int val) && val >= min && val <= max)
                return val;
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"Please enter a number between {min} and {max}.");
            Console.ResetColor();
        }
    }

    static void LoadEvents()
    {
        lock (FileLock)
        {
            try
            {
                if (File.Exists(DataPath))
                    events = JsonSerializer.Deserialize<List<ScheduledEvent>>(
                        File.ReadAllText(DataPath)) ?? [];
            }
            catch { events = []; }
        }
    }

    static void SaveEvents()
    {
        lock (FileLock)
        {
            File.WriteAllText(DataPath,
                JsonSerializer.Serialize(events, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    static void Pause()
    {
        Console.WriteLine("\nPress any key to continue...");
        Console.ReadKey();
    }
}

// ─── Dark / light mode detection ────────────────────────────────────────────────
static class ThemeHelper
{
    public static bool IsDarkMode()
    {
        const string key = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        using var reg = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key);
        var val = reg?.GetValue("AppsUseLightTheme");
        return val is int i && i == 0;
    }
}

// ─── Overlay Notification Popup ─────────────────────────────────────────────────
sealed class NotificationPopup : Form
{
    const int W = 420;
    const int H = 420;
    const int Radius = 16;
    const int FadeMs = 400;
    const int FadeSteps = 20;

    static readonly Color Accent = Color.FromArgb(100, 149, 237);

    static readonly Color DarkBgTop = Color.FromArgb(28, 28, 38);
    static readonly Color DarkBgBot = Color.FromArgb(18, 18, 28);
    static readonly Color DarkTitle = Color.White;
    static readonly Color DarkBody = Color.FromArgb(220, 220, 230);
    static readonly Color DarkMuted = Color.FromArgb(130, 130, 155);
    static readonly Color DarkDiv = Color.FromArgb(50, 255, 255, 255);
    static readonly Color DarkHint = Color.FromArgb(80, 255, 255, 255);
    static readonly Color DarkBorder = Color.FromArgb(55, 255, 255, 255);

    static readonly Color LightBgTop = Color.FromArgb(245, 245, 250);
    static readonly Color LightBgBot = Color.FromArgb(230, 230, 240);
    static readonly Color LightTitle = Color.FromArgb(20, 20, 30);
    static readonly Color LightBody = Color.FromArgb(50, 50, 65);
    static readonly Color LightMuted = Color.FromArgb(110, 110, 135);
    static readonly Color LightDiv = Color.FromArgb(60, 0, 0, 0);
    static readonly Color LightHint = Color.FromArgb(100, 0, 0, 0);
    static readonly Color LightBorder = Color.FromArgb(60, 0, 0, 0);

    readonly string _body;
    readonly string _timeStr;
    readonly bool _dark;

    public NotificationPopup(string title, string body, DateTime time)
    {
        _body = body;
        _timeStr = time.ToString("hh:mm tt  •  MMM dd, yyyy");
        _dark = ThemeHelper.IsDarkMode();

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = _dark ? DarkBgTop : LightBgTop;
        Width = W;
        Height = H;
        Opacity = 0;

        StartPosition = FormStartPosition.Manual;

        Paint += OnPaint;
    }

    void OnPaint(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        var rect = new Rectangle(0, 0, W, H);

        var bgTop = _dark ? DarkBgTop : LightBgTop;
        var bgBot = _dark ? DarkBgBot : LightBgBot;
        var cTitle = _dark ? DarkTitle : LightTitle;
        var cBody = _dark ? DarkBody : LightBody;
        var cMuted = _dark ? DarkMuted : LightMuted;
        var cDiv = _dark ? DarkDiv : LightDiv;
        var cHint = _dark ? DarkHint : LightHint;
        var cBord = _dark ? DarkBorder : LightBorder;

        using var path = RoundedRect(rect, Radius);
        using var grad = new LinearGradientBrush(rect, bgTop, bgBot, 90f);
        g.FillPath(grad, path);

        using var accentBrush = new SolidBrush(Accent);
        g.FillRectangle(accentBrush, Radius, 0, W - Radius * 2, 4);

        using var iconFont = new Font("Segoe UI Emoji", 36f, FontStyle.Regular, GraphicsUnit.Point);
        var iconSize = g.MeasureString("🔔", iconFont);
        g.DrawString("🔔", iconFont, accentBrush,
            new PointF((W - iconSize.Width) / 2f, 28f));

        using var titleFont = new Font("Segoe UI", 16f, FontStyle.Bold, GraphicsUnit.Point);
        using var titleBrush = new SolidBrush(cTitle);
        var titleStr = "Event Scheduler";
        var titleSize = g.MeasureString(titleStr, titleFont);
        g.DrawString(titleStr, titleFont, titleBrush,
            new PointF((W - titleSize.Width) / 2f, 110f));

        using var divPen = new Pen(cDiv, 1f);
        g.DrawLine(divPen, 32, 148, W - 32, 148);

        using var bodyFont = new Font("Segoe UI", 12f, FontStyle.Regular, GraphicsUnit.Point);
        using var bodyBrush = new SolidBrush(cBody);
        var bodyRect = new RectangleF(32, 162, W - 64, 160);
        var bodyFormat = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Near,
            Trimming = StringTrimming.Word
        };
        g.DrawString(_body, bodyFont, bodyBrush, bodyRect, bodyFormat);

        g.DrawLine(divPen, 32, H - 68, W - 32, H - 68);

        using var timeFont = new Font("Segoe UI", 10f, FontStyle.Regular, GraphicsUnit.Point);
        using var timeBrush = new SolidBrush(cMuted);
        var timeSize = g.MeasureString(_timeStr, timeFont);
        g.DrawString(_timeStr, timeFont, timeBrush,
            new PointF((W - timeSize.Width) / 2f, H - 52f));

        using var hintFont = new Font("Segoe UI", 8f, FontStyle.Italic, GraphicsUnit.Point);
        using var hintBrush = new SolidBrush(cHint);
        var hintStr = "Click to dismiss";
        var hintSize = g.MeasureString(hintStr, hintFont);
        g.DrawString(hintStr, hintFont, hintBrush,
            new PointF((W - hintSize.Width) / 2f, H - 24f));

        using var borderPen = new Pen(cBord, 1f);
        g.DrawPath(borderPen, path);
    }

    static GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void ShowAndAnimate()
    {
        var cursorPos = Cursor.Position;
        var screen = Screen.FromPoint(cursorPos).Bounds;

        float dpiScale;
        using (var g = Graphics.FromHwnd(IntPtr.Zero))
            dpiScale = g.DpiX / 96f;

        int scaledW = (int)(W * dpiScale);
        int scaledH = (int)(H * dpiScale);
        int centerLeft = screen.Left + (screen.Width - scaledW) / 2;
        int centerTop = screen.Top + (screen.Height - scaledH) / 2;

        Width = scaledW;
        Height = scaledH;
        Left = centerLeft;

        Show();

        for (int i = 0; i <= 20; i++)
        {
            double t = i / 20.0;
            Top = (int)(screen.Top - scaledH + (centerTop + scaledH) * t);
            Opacity = t;
            Application.DoEvents();
            Thread.Sleep(12);
        }
        Top = centerTop;
        Opacity = 1.0;

        Application.Run(this);
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);

        for (int i = FadeSteps; i >= 0; i--)
        {
            Opacity = i / (double)FadeSteps;
            Application.DoEvents();
            Thread.Sleep(FadeMs / FadeSteps);
        }

        Application.ExitThread();
    }
}

// ─── Data Model ─────────────────────────────────────────────────────────────────
class ScheduledEvent
{
    public string Id { get; set; } = "";
    public DateTime TriggerTime { get; set; }
    public string Description { get; set; } = "";
    public bool Fired { get; set; }
}

class StartupSettings
{
    public bool? StartupChoiceMade { get; set; } = null;
}