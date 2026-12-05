// BITS Wi-Fi Autologin: one-file tray app that keeps you logged in to the BITS Hyderabad Sophos captive portal.
// Build: build.cmd   (csc from .NET Framework 4.x, built into Windows; C# 5)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using System.Xml;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyVersion("1.2.1.0")]
[assembly: System.Reflection.AssemblyTitle("BITS Autologin")]
[assembly: System.Reflection.AssemblyProduct("BITS Autologin")]

static class Program
{
    public const string AppName = "BITS Autologin";
    public const string Repo = "sam4rth/bits-wifi-autologin";
    public static readonly Version Version = typeof(Program).Assembly.GetName().Version;
    // Test mode (env BITS_AUTOLOGIN_TEST=1): no install, separate data, portal/probe URLs from env, so it can run against a fake portal.
    public static readonly bool TestMode = Environment.GetEnvironmentVariable("BITS_AUTOLOGIN_TEST") != null;
    public static readonly string InstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName);
    public static readonly string InstallExe = Path.Combine(InstallDir, AppName + ".exe");
    public static readonly string DataDir = TestMode ? Path.Combine(Path.GetTempPath(), "bits-autologin-test")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName);
    public static readonly string ConfigFile = Path.Combine(DataDir, "config.txt");
    public static readonly string LogFile = Path.Combine(DataDir, "log.txt");
    public static readonly string QuitFile = Path.Combine(DataDir, "quit.txt");   // set by Quit: the startup entry and watchdog stay out until reboot
    public static readonly string Shortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk");
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    [STAThread]
    static void Main(string[] args)
    {
        bool tray = args.Contains("--tray");
        string me = Application.ExecutablePath;
        string id = TestMode ? @"Local\BITSAutologinTest." : @"Local\BITSAutologin.";
        var showEvt = new EventWaitHandle(false, EventResetMode.AutoReset, id + "Show");
        var quitEvt = new EventWaitHandle(false, EventResetMode.AutoReset, id + "Quit");
        bool fresh;
        var mutex = new Mutex(true, id + "Running", out fresh);

        if (!TestMode && !string.Equals(me, InstallExe, StringComparison.OrdinalIgnoreCase))
        {
            // Opened from Downloads (or run by the updater): (re)install a copy that survives the download being deleted.
            bool owned = fresh;
            if (!fresh) { quitEvt.Set(); try { owned = mutex.WaitOne(8000); } catch (AbandonedMutexException) { owned = true; } }
            if (owned) mutex.ReleaseMutex();
            Directory.CreateDirectory(InstallDir);
            // The old copy releases its file a moment after its mutex, so retry for up to 10 s.
            for (int i = 0; ; i++)
            {
                try { File.Copy(me, InstallExe, true); break; }
                catch (Exception e)
                {
                    if (i >= 40) { MessageBox.Show("Could not install: " + e.Message, AppName); return; }
                    Thread.Sleep(250);
                }
            }
            Process.Start(InstallExe, tray ? "--tray" : "");
            return;
        }
        if (!fresh) { if (!tray) showEvt.Set(); return; }   // already running: show its window (the watchdog passes --tray and just leaves)
        // shortcut: TickCount wraps after 49 days of uptime, then a Quit is forgotten early; fine for laptops.
        if (tray && File.Exists(QuitFile) && File.GetLastWriteTime(QuitFile) > DateTime.Now.AddMilliseconds(-(double)(uint)Environment.TickCount)) return;
        try { File.Delete(QuitFile); } catch { }   // opened by hand, or a Quit from before the last restart

        AppDomain.CurrentDomain.UnhandledException += (s, e) => { Log("CRASH: " + e.ExceptionObject); RestartSoon(); };
        Application.ThreadException += (s, e) => Log("UI error: " + e.Exception);
        if (!TestMode) Install();
        Updater.NoteStartup();
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var form = new MainForm(!tray || Config.LoadAll().Count == 0);
        new Thread(() => { while (true) { showEvt.WaitOne(); form.BeginInvoke((Action)form.ShowWindow); } }) { IsBackground = true }.Start();
        new Thread(() => { quitEvt.WaitOne(); form.BeginInvoke((Action)form.Quit); }) { IsBackground = true }.Start();
        Application.Run(form);
        GC.KeepAlive(mutex);
    }

    public static void RestartSoon(int seconds = 5, string args = "--tray")
    {
        // Start a fresh copy once this process (and its single-instance lock) is gone.
        try { Hidden("cmd.exe", "/c timeout /t " + seconds + " /nobreak >nul & start \"\" \"" + Application.ExecutablePath + "\" " + args); } catch { }
    }

    static void Hidden(string exe, string args)
    {
        using (Process.Start(new ProcessStartInfo(exe, args) { CreateNoWindow = true, UseShellExecute = false })) { }
    }

    static void Install()
    {
        using (var k = Registry.CurrentUser.CreateSubKey(RunKey)) k.SetValue(AppName, "\"" + InstallExe + "\" --tray");
        try
        {
            // Start-menu shortcut so non-technical users can find the window again.
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(shellType);
            object lnk = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { Shortcut });
            lnk.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, lnk, new object[] { InstallExe });
            // Explicit icon so Start menu doesn't keep a cached blank icon from an older exe.
            lnk.GetType().InvokeMember("IconLocation", System.Reflection.BindingFlags.SetProperty, null, lnk, new object[] { InstallExe + ",0" });
            lnk.GetType().InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, lnk, null);
        }
        catch { }
        try
        {
            // Watchdog: every 15 min Task Scheduler starts us with --tray; if we're already running that copy exits at once.
            var xml = Path.Combine(Path.GetTempPath(), "bits-autologin-task.xml");
            File.WriteAllText(xml,
@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <Triggers>
    <TimeTrigger><StartBoundary>2020-01-01T00:00:00</StartBoundary><Enabled>true</Enabled>
      <Repetition><Interval>PT15M</Interval><StopAtDurationEnd>false</StopAtDurationEnd></Repetition></TimeTrigger>
  </Triggers>
  <Principals><Principal id=""Author""><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <StartWhenAvailable>true</StartWhenAvailable>
    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
  </Settings>
  <Actions Context=""Author""><Exec><Command>" + SecurityElementEscape(InstallExe) + @"</Command><Arguments>--tray</Arguments></Exec></Actions>
</Task>", Encoding.Unicode);
            Hidden("schtasks.exe", "/Create /F /TN \"" + AppName + "\" /XML \"" + xml + "\"");
        }
        catch (Exception e) { Log("Watchdog task not created: " + e.Message); }
    }

    static string SecurityElementEscape(string s) { return System.Security.SecurityElement.Escape(s); }

    public static void Uninstall()
    {
        using (var k = Registry.CurrentUser.CreateSubKey(RunKey)) k.DeleteValue(AppName, false);
        try { Hidden("schtasks.exe", "/Delete /F /TN \"" + AppName + "\""); } catch { }
        try { File.Delete(Shortcut); } catch { }
        try { Directory.Delete(DataDir, true); } catch { }
        // The running exe can't delete itself; a hidden cmd does it a moment after we exit.
        Hidden("cmd.exe", "/c timeout /t 3 /nobreak >nul & rmdir /s /q \"" + InstallDir + "\"");
    }

    public static void Log(string msg)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            if (File.Exists(LogFile) && new FileInfo(LogFile).Length > 200000) File.Delete(LogFile);
            File.AppendAllText(LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine);
        }
        catch { }
    }
}

class Config
{
    public string User, Pass, Raw;   // Raw = encrypted password as saved; kept even if it can't be decrypted, so it's never lost
    static string lastProblem;
    static string Backup { get { return Program.ConfigFile + ".bak"; } }

    /// <summary>Saved logins in the order they are tried. One "username TAB encrypted-password" per line.</summary>
    public static List<Config> LoadAll()
    {
        string problem = null;
        var lines = Read(Program.ConfigFile, ref problem);
        if (lines == null && File.Exists(Backup))
        {
            // Missing or unreadable: use the copy the last save kept.
            lines = Read(Backup, ref problem);
            if (lines != null) problem = (problem ?? "Saved logins missing") + "; using backup";
        }
        var list = new List<Config>();
        foreach (var line in lines ?? new string[0])
        {
            var p = line.Split('\t');
            if (p.Length != 2) continue;
            var c = new Config { User = p[0], Raw = p[1] };
            // Password is encrypted with Windows DPAPI: only this Windows account on this PC can read it.
            try { c.Pass = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(p[1]), null, DataProtectionScope.CurrentUser)); }
            catch (Exception e) { problem = "Can't decrypt the password of " + p[0] + ": " + e.Message; }
            list.Add(c);
        }
        if (problem != lastProblem) { lastProblem = problem; if (problem != null) Program.Log(problem); }
        return list;
    }

    /// <summary>File lines, or null if the file is missing or still unreadable after a few retries.</summary>
    static string[] Read(string file, ref string problem)
    {
        for (int i = 0; ; i++)
        {
            try { return File.Exists(file) ? File.ReadAllLines(file) : null; }
            catch (Exception e)
            {
                if (i >= 4) { problem = "Can't read " + Path.GetFileName(file) + ": " + e.Message; return null; }
                Thread.Sleep(200);
            }
        }
    }

    public static void SaveAll(List<Config> list)
    {
        Directory.CreateDirectory(Program.DataDir);
        var tmp = Program.ConfigFile + ".tmp";
        File.WriteAllLines(tmp, list.Select(c => c.User + "\t" + (c.Raw ??
            Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(c.Pass), null, DataProtectionScope.CurrentUser)))));
        // Swap in whole and keep the previous file as .bak, so a crash or update mid-save can't wipe the logins.
        if (File.Exists(Program.ConfigFile)) File.Replace(tmp, Program.ConfigFile, Backup);
        else File.Move(tmp, Program.ConfigFile);
    }
}

enum Status { Idle, Ok, Working, Error }

class Portal
{
    static readonly string DefaultBase = Environment.GetEnvironmentVariable("BITS_AUTOLOGIN_PORTAL") ?? "http://172.16.0.30:8090";
    static readonly string[] Probes = Environment.GetEnvironmentVariable("BITS_AUTOLOGIN_PROBE") != null
        ? new[] { Environment.GetEnvironmentVariable("BITS_AUTOLOGIN_PROBE") }
        : new[] { "http://www.gstatic.com/generate_204", "http://cp.cloudflare.com/generate_204" };

    /// <summary>Hard deadline: HttpWebRequest.Timeout doesn't cover DNS, and one hung request must never stall the loop.</summary>
    static T Within<T>(int ms, T fallback, Func<T> f)
    {
        var t = System.Threading.Tasks.Task.Run(f);
        return t.Wait(ms) ? t.Result : fallback;
    }
    static readonly string BaseFile = Path.Combine(Program.DataDir, "portal.txt");
    static string baseUrl;

    /// <summary>Login page address: last one seen in a captive-portal redirect, else the known BITS address.</summary>
    public static string Base
    {
        get
        {
            if (baseUrl == null)
            {
                try { baseUrl = File.ReadAllText(BaseFile).Trim(); } catch { }
                if (string.IsNullOrEmpty(baseUrl)) baseUrl = DefaultBase;
            }
            return baseUrl;
        }
    }

    static string Get(string url, int timeoutMs, string postBody)
    {
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.Proxy = null;                  // portal and connectivity check must go direct
        req.AllowAutoRedirect = false;     // a captive-portal redirect means "not online"
        req.KeepAlive = false;             // a reused connection survives logout for minutes and hides it
        req.Timeout = req.ReadWriteTimeout = timeoutMs;
        req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";
        if (postBody != null)
        {
            req.Method = "POST";
            req.ContentType = "application/x-www-form-urlencoded";
            var b = Encoding.UTF8.GetBytes(postBody);
            using (var s = req.GetRequestStream()) s.Write(b, 0, b.Length);
        }
        using (var resp = (HttpWebResponse)req.GetResponse())
        {
            if ((int)resp.StatusCode != 200) return null;
            using (var r = new StreamReader(resp.GetResponseStream())) return r.ReadToEnd();
        }
    }

    static string Ms() { return ((long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds).ToString(); }

    static string Tag(string xml, string tag)
    {
        var d = new XmlDocument();
        d.LoadXml(xml);
        var n = d.SelectSingleNode("//" + tag);
        return n == null ? "" : n.InnerText.Trim();
    }

    // BITS blocks msftconnecttest.com (that's why Windows always says "Action needed, no internet" there),
    // so use the generate_204 probes Android/Chrome use; the captive portal answers them with its redirect page instead.
    public static bool InternetOk()
    {
        return Probes.Any(u => Within(8000, false, () => Probe(u)));
    }

    static bool Probe(string url)
    {
        try
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Proxy = null;
            req.AllowAutoRedirect = false;
            req.KeepAlive = false;
            req.Timeout = req.ReadWriteTimeout = 5000;
            using (var resp = (HttpWebResponse)req.GetResponse())
            {
                if ((int)resp.StatusCode == 204) return true;
                string page;
                using (var r = new StreamReader(resp.GetResponseStream())) page = r.ReadToEnd();
                Discover(resp.Headers["Location"] + " " + page);
                return false;
            }
        }
        catch { return false; }
    }

    /// <summary>Learns the login page address from the redirect, so a portal IP change doesn't break the app.</summary>
    static void Discover(string text)
    {
        var m = Regex.Match(text ?? "", @"(https?://[\d.]+(?::\d+)?)/httpclient\.html", RegexOptions.IgnoreCase);
        if (!m.Success || m.Groups[1].Value == Base) return;
        // Only campus-style private addresses: a hostile public Wi-Fi must not be able to redirect your password elsewhere.
        IPAddress ip;
        if (!IPAddress.TryParse(new Uri(m.Groups[1].Value).Host, out ip) || !IsPrivate(ip)) return;
        baseUrl = m.Groups[1].Value;
        try { Directory.CreateDirectory(Program.DataDir); File.WriteAllText(BaseFile, baseUrl); } catch { }
        Program.Log("Login page found at " + baseUrl);
    }

    static bool IsPrivate(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
    }

    public static bool PortalReachable()
    {
        // The Sophos page loads httpclient.js; checking for it avoids posting passwords to some other server at that address.
        return Within(8000, false, () =>
        {
            try { var s = Get(Base + "/httpclient.html", 4000, null); return s != null && s.Contains("httpclient.js"); }
            catch { return false; }
        });
    }

    /// <summary>false only when the portal says the session is gone (nack / login_again).</summary>
    public static bool KeepAlive(string user) { return Within(8000, true, () => KeepAliveRaw(user)); }

    static bool KeepAliveRaw(string user)
    {
        try
        {
            var ack = Tag(Get(Base + "/live?mode=192&username=" + Uri.EscapeDataString(user.ToLowerInvariant()) + "&a=" + Ms() + "&producttype=0", 5000, null), "ack");
            return ack != "nack" && ack != "login_again";
        }
        catch { return true; }   // unreachable is handled by the internet check, not here
    }

    /// <summary>Returns null on success, else the portal's message.</summary>
    public static string Login(Config c)
    {
        var body = "mode=191&username=" + Uri.EscapeDataString(c.User) + "&password=" + Uri.EscapeDataString(c.Pass) + "&a=" + Ms() + "&producttype=0";
        var xml = Get(Base + "/login.xml", 8000, body);
        var msg = Tag(xml, "message").Replace("{username}", c.User);
        return Tag(xml, "status") == "LIVE" ? null : (msg.Length > 0 ? msg : "Login rejected");
    }
}

static class Updater
{
    public static string State = "", UpdatedFrom;   // UpdatedFrom = previous version if this start followed an update
    public static event Action Changed;
    static int busy;

    static void Set(string s) { State = s; var c = Changed; if (c != null) c(); }

    /// <summary>Remembers the running version, so the first start after an update can say so.</summary>
    public static void NoteStartup()
    {
        var f = Path.Combine(Program.DataDir, "version.txt");
        var now = Program.Version.ToString(3);
        string prev = null;
        try { prev = File.ReadAllText(f).Trim(); } catch { }
        if (prev != null && prev != now) { UpdatedFrom = prev; Program.Log("Now running v" + now + " (was v" + prev + ")"); }
        try { Directory.CreateDirectory(Program.DataDir); File.WriteAllText(f, now); } catch { }
    }

    /// <summary>Checks GitHub Releases; if there's a newer version, downloads and runs it (it replaces this copy and restarts).</summary>
    public static void Run()
    {
        if (Interlocked.Exchange(ref busy, 1) == 1) return;
        try { RunOnce(); } finally { busy = 0; }
    }

    static void RunOnce()
    {
        if (Program.TestMode) { Set("Update checks are off in test mode."); return; }
        Set("Checking for updates…");
        try
        {
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072 | (SecurityProtocolType)12288;   // TLS 1.2 / 1.3
            string json;
            using (var wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.UserAgent] = "BITS-Autologin";
                json = wc.DownloadString("https://api.github.com/repos/" + Program.Repo + "/releases/latest");
            }
            var tag = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"v?([0-9.]+)\"");
            var url = Regex.Match(json, "\"browser_download_url\"\\s*:\\s*\"(https://github\\.com/" + Regex.Escape(Program.Repo) + "/releases/download/[^\"]+\\.exe)\"");
            if (!tag.Success || !url.Success) { Set("Couldn't read the latest release. Will try again later."); return; }
            var latest = new Version(tag.Groups[1].Value);
            if (latest <= new Version(Program.Version.Major, Program.Version.Minor, Program.Version.Build))
            { Set("Up to date (checked " + DateTime.Now.ToString("t") + ")."); return; }

            Set("New version v" + latest + " found. Downloading…");
            var tmp = Path.Combine(Path.GetTempPath(), "BITS-Autologin-update.exe");
            using (var wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.UserAgent] = "BITS-Autologin";
                wc.DownloadFile(url.Groups[1].Value, tmp);
            }
            var head = new byte[2];
            using (var f = File.OpenRead(tmp)) f.Read(head, 0, 2);
            if (head[0] != 'M' || head[1] != 'Z') { Program.Log("Update download wasn't a program, ignored"); Set("Update download failed. Will try again later."); return; }
            Program.Log("Updating " + Program.Version.ToString(3) + " -> " + latest);
            Set("Installing v" + latest + "… the app restarts by itself.");
            Process.Start(tmp, "--tray");
        }
        catch (Exception e) { Program.Log("Update check failed: " + e.Message); Set("Couldn't check for updates (no internet?). Will try again later."); }
    }
}

/// <summary>Colours and sizes from the BITS-inspired web UI (indigo, red, amber, sky).</summary>
static class Ui
{
    public static readonly Color Indigo = C(0x1a165a), Indigo2 = C(0x3a35a8), Red = C(0xed1c24), Amber = C(0xf0a413), Sky = C(0x76c2e5),
        Bg = C(0xf5f6fb), Fg = C(0x1b1a33), Muted = C(0x5d607a), Line = C(0xe2e3ee), OnHero = C(0xc3c6e6),
        Ok = C(0x1f7a46), OkTint = C(0xe7f4ec), RedTint = C(0xfdecec), RedText = C(0xb3141b), AmberTint = C(0xfdf4e1), SkyTint = C(0xe8f5fb);
    static Color C(int rgb) { return Color.FromArgb(rgb >> 16, (rgb >> 8) & 255, rgb & 255); }

    static readonly float dpi = GetDpi();
    static float GetDpi() { using (var g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f; }
    public static int S(float px) { return (int)Math.Round(px * dpi); }

    public static Font Font(float pt, bool bold) { return new Font("Segoe UI", pt, bold ? FontStyle.Bold : FontStyle.Regular); }

    public static Label Text(string text, float pt, bool bold, Color color, int maxWidth)
    {
        return new Label { Text = text, Font = Font(pt, bold), ForeColor = color, AutoSize = true, MaximumSize = new Size(maxWidth, 0), Margin = new Padding(0, 0, 0, S(4)) };
    }

    public static Button Button(string text, bool primary)
    {
        var b = new Button
        {
            Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Font = Font(9.75f, true),
            BackColor = primary ? Indigo2 : Color.White, ForeColor = primary ? Color.White : Indigo2,
            Padding = new Padding(S(10), S(3), S(10), S(3)), Margin = new Padding(0, S(8), S(8), 0)
        };
        b.FlatAppearance.BorderColor = primary ? Indigo2 : Line;
        b.FlatAppearance.MouseOverBackColor = primary ? Indigo : SkyTint;
        return b;
    }

    public static LinkLabel Link(string text)
    {
        return new LinkLabel { Text = text, AutoSize = true, LinkColor = Indigo2, ActiveLinkColor = Indigo, LinkBehavior = LinkBehavior.HoverUnderline, Font = Font(9f, true), Margin = new Padding(0, 0, S(16), 0) };
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] icons, int[] ids, uint n, uint flags);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

    /// <summary>The logo embedded in the exe, at the given pixel size.</summary>
    public static Bitmap Logo(int px)
    {
        var h = new IntPtr[1];
        if (PrivateExtractIcons(Application.ExecutablePath, 0, px, px, h, new int[1], 1, 0) == 0 || h[0] == IntPtr.Zero) return null;
        using (var ic = Icon.FromHandle(h[0])) { var b = ic.ToBitmap(); DestroyIcon(h[0]); return b; }
    }
}

/// <summary>White card with a thin border and a coloured accent bar (top, or left for the status card).</summary>
class Card : TableLayoutPanel
{
    public Color Accent;
    readonly bool side;

    public Card(int width, Color accent, bool side)
    {
        Accent = accent; this.side = side;
        BackColor = Color.White; ColumnCount = 1; AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        MinimumSize = MaximumSize = new Size(width, 0);
        int bar = Ui.S(4);
        Padding = side ? new Padding(Ui.S(16) + bar, Ui.S(12), Ui.S(16), Ui.S(10)) : new Padding(Ui.S(16), Ui.S(14) + bar, Ui.S(16), Ui.S(14));
        DoubleBuffered = true; ResizeRedraw = true;
    }

    public int InnerWidth { get { return MinimumSize.Width - Padding.Horizontal; } }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using (var p = new Pen(Ui.Line)) e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        using (var b = new SolidBrush(Accent)) e.Graphics.FillRectangle(b, 0, 0, side ? Ui.S(4) : Width, side ? Height : Ui.S(4));
    }
}

/// <summary>Indigo banner: four-colour stripe, logo, eyebrow, two-tone title.</summary>
class Header : Control
{
    readonly Bitmap logo = Ui.Logo(Ui.S(56));
    readonly Font eyebrow = Ui.Font(7.5f, true), title = Ui.Font(17f, true), sub = Ui.Font(9.5f, false);

    public Header() { DoubleBuffered = true; }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Ui.Indigo);
        var glow = new Rectangle(Width - Ui.S(190), -Ui.S(130), Ui.S(330), Ui.S(270));
        using (var path = new GraphicsPath())
        {
            path.AddEllipse(glow);
            using (var pb = new PathGradientBrush(path) { CenterColor = Color.FromArgb(60, Ui.Sky), SurroundColors = new[] { Color.FromArgb(0, Ui.Sky) } })
                g.FillEllipse(pb, glow);
        }
        var stripe = new[] { Ui.Red, Ui.Amber, Ui.Sky, Ui.Indigo2 };
        for (int i = 0; i < 4; i++)
            using (var b = new SolidBrush(stripe[i])) g.FillRectangle(b, i * Width / 4, 0, (i + 1) * Width / 4 - i * Width / 4, Ui.S(5));

        int x = Ui.S(20);
        if (logo != null) g.DrawImage(logo, x, (Height - logo.Height) / 2 + Ui.S(2));
        x += Ui.S(56 + 16);
        var flags = TextFormatFlags.NoPadding;
        TextRenderer.DrawText(g, "BITS HYDERABAD  ·  CAMPUS WI-FI", eyebrow, new Point(x, Ui.S(24)), Ui.Amber, flags);
        TextRenderer.DrawText(g, "Wi-Fi", title, new Point(x, Ui.S(40)), Color.White, flags);
        int w = TextRenderer.MeasureText(g, "Wi-Fi", title, Size.Empty, flags).Width + Ui.S(7);
        TextRenderer.DrawText(g, "Autologin", title, new Point(x + w, Ui.S(40)), Ui.Sky, flags);
        TextRenderer.DrawText(g, "Set it up once. You stay logged in.", sub, new Point(x, Ui.S(80)), Ui.OnHero, flags);
    }
}

class MainForm : Form
{
    class Row { public string User, Badge; public Color BadgeColor; public override string ToString() { return User; } }

    readonly NotifyIcon tray = new NotifyIcon();
    readonly TextBox userBox = new TextBox(), passBox = new TextBox();
    readonly Label statusLbl, listHint, updateLbl;
    readonly Card statusCard;
    readonly ListBox list = new ListBox();
    readonly Font badgeFont = Ui.Font(7.5f, true), numFont = Ui.Font(8f, true);
    readonly System.Threading.Timer timer;
    readonly object gate = new object();
    readonly Dictionary<string, DateTime> badUntil = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
    bool showOnStart, loggedIn, quitting, hintShown, noneLogged;
    bool? wasOnline;
    DateTime lastLive = DateTime.MinValue, retryAfter = DateTime.MinValue, nextUpdate = DateTime.Now.AddMinutes(2);
    string lastError, current;   // current = account the active session belongs to
    const int TickMs = 10000;

    public MainForm(bool showOnStart)
    {
        this.showOnStart = showOnStart;
        Text = Program.AppName + " v" + Program.Version.ToString(3);
        Font = Ui.Font(9.75f, false);
        AutoScaleMode = AutoScaleMode.None;   // sizes are scaled by hand with Ui.S
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = Ui.Bg;
        ForeColor = Ui.Fg;

        int W = Ui.S(480), pad = Ui.S(18), inner = W - 2 * pad;
        var col = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty, Padding = new Padding(0, 0, 0, Ui.S(16)) };
        Controls.Add(col);
        col.Controls.Add(new Header { Size = new Size(W, Ui.S(112)), Margin = Padding.Empty });
        var cardMargin = new Padding(pad, Ui.S(14), pad, 0);

        // Status
        statusCard = new Card(inner, Ui.Sky, true) { Margin = cardMargin };
        statusLbl = Ui.Text("", 10f, true, Ui.Fg, statusCard.InnerWidth);
        statusCard.Controls.Add(statusLbl);
        col.Controls.Add(statusCard);

        // Saved logins
        var logins = new Card(inner, Ui.Indigo2, false) { Margin = cardMargin };
        logins.Controls.Add(Ui.Text("Saved logins", 11f, true, Ui.Fg, logins.InnerWidth));
        listHint = Ui.Text("", 9f, false, Ui.Muted, logins.InnerWidth);
        logins.Controls.Add(listHint);
        list.DrawMode = DrawMode.OwnerDrawFixed;
        list.ItemHeight = Ui.S(32);
        list.BorderStyle = BorderStyle.None;
        list.IntegralHeight = false;
        list.Size = new Size(logins.InnerWidth, list.ItemHeight * 4);
        list.Margin = new Padding(0, Ui.S(6), 0, 0);
        list.DrawItem += DrawRow;
        logins.Controls.Add(list);
        var listBtns = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        var up = Ui.Button("Move up", false);
        var remove = Ui.Button("Remove", false);
        up.Click += delegate { MoveUpClicked(); };
        remove.Click += delegate { RemoveClicked(); };
        listBtns.Controls.Add(up); listBtns.Controls.Add(remove);
        logins.Controls.Add(listBtns);
        col.Controls.Add(logins);

        // Add a login
        var add = new Card(inner, Ui.Amber, false) { Margin = cardMargin };
        add.Controls.Add(Ui.Text("Add a login", 11f, true, Ui.Fg, add.InnerWidth));
        add.Controls.Add(Ui.Text("Your Wi-Fi username and password, as on the CCIT login page.", 9f, false, Ui.Muted, add.InnerWidth));
        var form = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = new Padding(0, Ui.S(6), 0, 0) };
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.S(90)));
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, add.InnerWidth - Ui.S(90)));
        foreach (var tb in new[] { userBox, passBox }) { tb.Dock = DockStyle.Fill; tb.BorderStyle = BorderStyle.FixedSingle; tb.Margin = new Padding(0, Ui.S(3), 0, Ui.S(3)); }
        form.Controls.Add(new Label { Text = "Username", AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Ui.Muted }, 0, 0);
        form.Controls.Add(userBox, 1, 0);
        form.Controls.Add(new Label { Text = "Password", AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Ui.Muted }, 0, 1);
        passBox.UseSystemPasswordChar = true;
        form.Controls.Add(passBox, 1, 1);
        var showPass = new CheckBox { Text = "Show password", AutoSize = true, ForeColor = Ui.Muted, Margin = new Padding(0, Ui.S(2), 0, 0) };
        showPass.CheckedChanged += delegate { passBox.UseSystemPasswordChar = !showPass.Checked; };
        form.Controls.Add(showPass, 1, 2);
        var save = Ui.Button("Add && log in", true);
        save.Click += delegate { AddClicked(); };
        AcceptButton = save;
        form.Controls.Add(save, 1, 3);
        add.Controls.Add(form);
        col.Controls.Add(add);

        // Footer: version + updates, uninstall
        var foot = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(pad, Ui.S(14), pad, 0) };
        updateLbl = Ui.Text("", 9f, false, Ui.Muted, inner);
        foot.Controls.Add(updateLbl);
        var links = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, Ui.S(2), 0, Ui.S(8)) };
        var check = Ui.Link("Check for updates");
        check.LinkClicked += delegate { ThreadPool.QueueUserWorkItem(delegate { Updater.Run(); }); };
        var uninstall = Ui.Link("Uninstall");
        uninstall.LinkClicked += delegate { UninstallClicked(); };
        var restart = Ui.Link("Restart");
        restart.LinkClicked += delegate { RestartClicked(); };
        var quit = Ui.Link("Quit");
        quit.LinkClicked += delegate { QuitClicked(); };
        links.Controls.Add(check); links.Controls.Add(restart); links.Controls.Add(quit); links.Controls.Add(uninstall);
        foot.Controls.Add(links);
        foot.Controls.Add(Ui.Text("You can close this window. It keeps running in the background (Wi-Fi icon near the clock); open \"BITS Autologin\" from Start to come back.", 8.5f, false, Ui.Muted, inner));
        col.Controls.Add(foot);
        Updater.Changed += delegate { if (IsHandleCreated) BeginInvoke((Action)ShowUpdateState); };
        ShowUpdateState();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Open", null, delegate { ShowWindow(); });
        menu.Items.Add("Log in now", null, delegate { CheckSoon(true); });
        menu.Items.Add("Check for updates", null, delegate { ThreadPool.QueueUserWorkItem(delegate { Updater.Run(); }); });
        menu.Items.Add("Restart", null, delegate { RestartClicked(); });
        menu.Items.Add("Quit", null, delegate { QuitClicked(); });
        menu.Items.Add("Uninstall", null, delegate { UninstallClicked(); });
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += delegate { ShowWindow(); };
        tray.Visible = true;

        bool none = Config.LoadAll().Count == 0;
        RefreshList();
        SetStatus(none ? Status.Idle : Status.Working, none ? "Add at least one username and password below." : "Checking connection…");
        if (Updater.UpdatedFrom != null)
            tray.ShowBalloonTip(5000, Program.AppName, "Updated to v" + Program.Version.ToString(3) + ". Your saved logins are kept.", ToolTipIcon.Info);

        timer = new System.Threading.Timer(delegate { Check(); }, null, 1000, TickMs);
        // React within seconds to Wi-Fi connect / wake from sleep instead of waiting for the next tick.
        NetworkChange.NetworkAddressChanged += delegate { CheckSoon(false); };
        SystemEvents.PowerModeChanged += (s, e) => { if (e.Mode == PowerModes.Resume) CheckSoon(false); };
    }

    void ShowUpdateState()
    {
        var v = "Version " + Program.Version.ToString(3);
        if (Updater.UpdatedFrom != null) v += "  ·  just updated from v" + Updater.UpdatedFrom;
        updateLbl.Text = Updater.State.Length > 0 ? v + "\n" + Updater.State : v;
    }

    void DrawRow(object sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var row = (Row)list.Items[e.Index];
        var g = e.Graphics;
        var r = e.Bounds;
        using (var bg = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? Ui.SkyTint : Color.White)) g.FillRectangle(bg, r);
        using (var p = new Pen(Ui.Line)) g.DrawLine(p, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int d = Ui.S(22);
        var dot = new Rectangle(r.Left + Ui.S(4), r.Top + (r.Height - d) / 2, d, d);
        using (var b = new SolidBrush(Ui.Indigo)) g.FillEllipse(b, dot);
        var center = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
        TextRenderer.DrawText(g, (e.Index + 1).ToString(), numFont, dot, Color.White, center);
        var text = new Rectangle(dot.Right + Ui.S(10), r.Top, r.Right - dot.Right - Ui.S(18), r.Height);
        TextRenderer.DrawText(g, row.User, Font, text, Ui.Fg, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        if (row.Badge != null)
            TextRenderer.DrawText(g, row.Badge, badgeFont, text, row.BadgeColor, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
    }

    protected override void SetVisibleCore(bool value)
    {
        if (!IsHandleCreated) { CreateHandle(); value = showOnStart; }   // --tray start: stay hidden
        base.SetVisibleCore(value);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!quitting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            if (!hintShown) { hintShown = true; tray.ShowBalloonTip(4000, Program.AppName, "Still running in the background. It will log you in automatically.", ToolTipIcon.Info); }
        }
        base.OnFormClosing(e);
    }

    public void ShowWindow() { RefreshList(); showOnStart = true; Show(); WindowState = FormWindowState.Normal; Activate(); }

    public void Quit() { quitting = true; tray.Visible = false; Application.Exit(); }

    void RestartClicked() { Program.Log("Restarting"); Program.RestartSoon(1, ""); Quit(); }

    void QuitClicked()
    {
        if (MessageBox.Show("Quit BITS Autologin?\n\nIt won't log you in until you open it from Start or restart the PC.", Program.AppName, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        try { File.WriteAllText(Program.QuitFile, DateTime.Now.ToString("s")); } catch { }
        Program.Log("Quit by user");
        Quit();
    }

    bool IsBad(string user) { DateTime t; return badUntil.TryGetValue(user, out t) && DateTime.Now < t; }

    void RefreshList()
    {
        if (InvokeRequired) { BeginInvoke((Action)RefreshList); return; }
        int sel = list.SelectedIndex;
        list.Items.Clear();
        foreach (var c in Config.LoadAll())
        {
            var row = new Row { User = c.User };
            if (c.Pass == null) { row.Badge = "CAN'T READ · ADD AGAIN"; row.BadgeColor = Ui.RedText; }
            else if (loggedIn && c.User == current) { row.Badge = "✓ IN USE"; row.BadgeColor = Ui.Ok; }
            else if (IsBad(c.User)) { row.Badge = "✗ WRONG PASSWORD"; row.BadgeColor = Ui.RedText; }
            list.Items.Add(row);
        }
        if (list.Items.Count > 0) list.SelectedIndex = Math.Max(0, Math.Min(sel, list.Items.Count - 1));
        listHint.Text = list.Items.Count == 0 ? "No logins yet. Add one below." : "Tried top to bottom. If one fails, the next one is used.";
    }

    void AddClicked()
    {
        var u = userBox.Text.Trim();
        if (u.Length == 0 || passBox.Text.Length == 0) { SetStatus(Status.Error, "Please enter both username and password."); return; }
        lock (gate)
        {
            var all = Config.LoadAll();
            var existing = all.FindIndex(c => string.Equals(c.User, u, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0) { all[existing].Pass = passBox.Text; all[existing].Raw = null; }   // same username again = update its password
            else all.Add(new Config { User = u, Pass = passBox.Text });
            Config.SaveAll(all);
            badUntil.Remove(u);
        }
        userBox.Clear(); passBox.Clear();
        RefreshList();
        SetStatus(Status.Working, "Saved. Logging in…");
        CheckSoon(true);
    }

    void RemoveClicked()
    {
        int i = list.SelectedIndex;
        if (i < 0) return;
        lock (gate) { var all = Config.LoadAll(); if (i < all.Count) { all.RemoveAt(i); Config.SaveAll(all); } }
        RefreshList();
    }

    void MoveUpClicked()
    {
        int i = list.SelectedIndex;
        if (i < 1) return;
        lock (gate) { var all = Config.LoadAll(); var c = all[i]; all.RemoveAt(i); all.Insert(i - 1, c); Config.SaveAll(all); }
        list.SelectedIndex = -1;
        RefreshList();
        list.SelectedIndex = i - 1;
    }

    void UninstallClicked()
    {
        if (MessageBox.Show("Remove BITS Autologin and your saved logins from this PC?", Program.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        Program.Uninstall();
        Quit();
    }

    void CheckSoon(bool force)
    {
        if (force) lock (gate) { retryAfter = DateTime.MinValue; loggedIn = false; }
        timer.Change(force ? 0 : 2500, TickMs);
    }

    void Check()
    {
        if (!Monitor.TryEnter(gate)) return;
        try { CheckLocked(); }
        catch (Exception e) { Program.Log("Check error: " + e); }   // never let one bad tick kill the app
        finally { Monitor.Exit(gate); }
    }

    void CheckLocked()
    {
        var accounts = Config.LoadAll().Where(c => c.Pass != null).ToList();
        if (accounts.Count == 0)
        {
            if (!noneLogged) { noneLogged = true; Program.Log("No usable saved logins (config.txt exists: " + File.Exists(Program.ConfigFile) + ")"); }
            return;
        }
        noneLogged = false;

        bool online = Portal.InternetOk();
        if (online != wasOnline) { wasOnline = online; Program.Log(online ? "Internet OK" : "Internet down"); }
        if (loggedIn && (!online || DateTime.Now - lastLive > TimeSpan.FromSeconds(30)))
        {
            // Same keepalive the portal web page sends. Asking the portal directly also catches a logout
            // the internet check can miss, e.g. when a VPN carries the check.
            bool alive = Portal.KeepAlive(current);
            if (alive && online) { lastLive = DateTime.Now; SetStatus(Status.Ok, "Logged in as " + current + "."); return; }
            loggedIn = false;
            online = false;
            RefreshList();
            Program.Log("Session dropped, logging in again");
        }
        if (online)
        {
            SetStatus(Status.Ok, loggedIn ? "Logged in as " + current + "." : "Connected to the internet.");
            if (DateTime.Now > nextUpdate) { nextUpdate = DateTime.Now.AddHours(24); ThreadPool.QueueUserWorkItem(delegate { Updater.Run(); }); }
            return;
        }

        if (!Portal.PortalReachable()) { SetStatus(Status.Idle, "Not on BITS Wi-Fi right now. Waiting…"); return; }
        if (DateTime.Now < retryAfter) return;   // don't hammer the portal with bad passwords

        // Skip logins that just failed with a wrong password, unless they're all that's left.
        var toTry = accounts.Where(c => !IsBad(c.User)).ToList();
        if (toTry.Count == 0) toTry = accounts;

        var errors = new List<string>();
        foreach (var c in toTry)
        {
            SetStatus(Status.Working, "Logging in as " + c.User + "…");
            string err;
            try { err = Portal.Login(c); }
            catch (Exception e) { errors.Add("Couldn't reach the login page (" + e.Message + ")"); break; }
            if (err == null)
            {
                loggedIn = true; current = c.User; lastLive = DateTime.Now; lastError = null;
                Program.Log("Logged in as " + c.User);
                SetStatus(Status.Ok, "Logged in as " + c.User + ".");
                RefreshList();
                return;
            }
            Program.Log(c.User + ": " + err);
            errors.Add(c.User + ": " + err);
            if (err.IndexOf("invalid", StringComparison.OrdinalIgnoreCase) >= 0) badUntil[c.User] = DateTime.Now.AddHours(24);
        }
        RefreshList();

        retryAfter = DateTime.Now.AddMinutes(2);
        var msg = string.Join("\n", errors);
        SetStatus(Status.Error, "Login failed.\n" + msg + "\nWill retry in 2 minutes.");
        if (msg != lastError) { lastError = msg; BeginInvoke((Action)(() => tray.ShowBalloonTip(5000, "BITS Wi-Fi login failed", msg, ToolTipIcon.Warning))); }
    }

    void SetStatus(Status s, string text)
    {
        if (InvokeRequired) { BeginInvoke((Action)(() => SetStatus(s, text))); return; }
        if (statusLbl.Text == text && tray.Icon != null) return;   // ticks every 10 s; skip redundant redraws
        statusLbl.Text = text;
        statusLbl.ForeColor = s == Status.Ok ? Ui.Ok : s == Status.Error ? Ui.RedText : Ui.Fg;
        statusCard.Accent = s == Status.Ok ? Ui.Ok : s == Status.Error ? Ui.Red : s == Status.Working ? Ui.Amber : Ui.Sky;
        statusCard.BackColor = s == Status.Ok ? Ui.OkTint : s == Status.Error ? Ui.RedTint : s == Status.Working ? Ui.AmberTint : Ui.SkyTint;
        statusCard.Invalidate();
        var tip = Program.AppName + ": " + text.Split('\n')[0];
        tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        var old = tray.Icon;
        tray.Icon = MakeIcon(s == Status.Ok ? Color.FromArgb(46, 160, 67) : s == Status.Error ? Color.FromArgb(220, 53, 69) : s == Status.Working ? Color.FromArgb(240, 160, 0) : Color.Gray);
        Icon = tray.Icon;
        if (old != null) old.Dispose();
    }

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

    static Icon MakeIcon(Color col)
    {
        // Wi-Fi glyph tinted by status: green = logged in, orange = working, red = error, grey = off campus.
        using (var bmp = new Bitmap(32, 32))
        using (var g = Graphics.FromImage(bmp))
        using (var pen = new Pen(col, 3.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        using (var br = new SolidBrush(col))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.DrawArc(pen, 2, 5, 28, 28, 225, 90);
            g.DrawArc(pen, 8, 11, 16, 16, 225, 90);
            g.FillEllipse(br, 12.5f, 22.5f, 7, 7);
            var h = bmp.GetHicon();
            var ic = (Icon)Icon.FromHandle(h).Clone();
            DestroyIcon(h);
            return ic;
        }
    }
}
