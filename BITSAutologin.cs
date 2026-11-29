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

[assembly: System.Reflection.AssemblyVersion("1.1.1.0")]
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

        AppDomain.CurrentDomain.UnhandledException += (s, e) => { Log("CRASH: " + e.ExceptionObject); RestartSoon(); };
        Application.ThreadException += (s, e) => Log("UI error: " + e.Exception);
        if (!TestMode) Install();
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var form = new MainForm(!tray || Config.LoadAll().Count == 0);
        new Thread(() => { while (true) { showEvt.WaitOne(); form.BeginInvoke((Action)form.ShowWindow); } }) { IsBackground = true }.Start();
        new Thread(() => { quitEvt.WaitOne(); form.BeginInvoke((Action)form.Quit); }) { IsBackground = true }.Start();
        Application.Run(form);
        GC.KeepAlive(mutex);
    }

    static void RestartSoon()
    {
        // Start a fresh copy once this process (and its single-instance lock) is gone.
        try { Hidden("cmd.exe", "/c timeout /t 5 /nobreak >nul & start \"\" \"" + InstallExe + "\" --tray"); } catch { }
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
    public string User, Pass;

    /// <summary>Saved logins in the order they are tried. One "username TAB encrypted-password" per line.</summary>
    public static List<Config> LoadAll()
    {
        var list = new List<Config>();
        try
        {
            foreach (var line in File.ReadAllLines(Program.ConfigFile))
            {
                var p = line.Split('\t');
                if (p.Length != 2) continue;
                // Password is encrypted with Windows DPAPI: only this Windows account on this PC can read it.
                var pass = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(p[1]), null, DataProtectionScope.CurrentUser));
                list.Add(new Config { User = p[0], Pass = pass });
            }
        }
        catch { }
        return list;
    }

    public static void SaveAll(List<Config> list)
    {
        Directory.CreateDirectory(Program.DataDir);
        File.WriteAllLines(Program.ConfigFile, list.Select(c => c.User + "\t" +
            Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(c.Pass), null, DataProtectionScope.CurrentUser))));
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
    /// <summary>Checks GitHub Releases; if there's a newer version, downloads and runs it (it replaces this copy and restarts).</summary>
    public static void Run()
    {
        if (Program.TestMode) return;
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
            if (!tag.Success || !url.Success) return;
            var latest = new Version(tag.Groups[1].Value);
            if (latest <= new Version(Program.Version.Major, Program.Version.Minor, Program.Version.Build)) return;

            var tmp = Path.Combine(Path.GetTempPath(), "BITS-Autologin-update.exe");
            using (var wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.UserAgent] = "BITS-Autologin";
                wc.DownloadFile(url.Groups[1].Value, tmp);
            }
            var head = new byte[2];
            using (var f = File.OpenRead(tmp)) f.Read(head, 0, 2);
            if (head[0] != 'M' || head[1] != 'Z') { Program.Log("Update download wasn't a program, ignored"); return; }
            Program.Log("Updating " + Program.Version.ToString(3) + " -> " + latest);
            Process.Start(tmp, "--tray");
        }
        catch (Exception e) { Program.Log("Update check failed: " + e.Message); }
    }
}

class MainForm : Form
{
    readonly NotifyIcon tray = new NotifyIcon();
    readonly TextBox userBox = new TextBox(), passBox = new TextBox();
    readonly Label statusLbl = new Label();
    readonly ListBox list = new ListBox();
    readonly System.Threading.Timer timer;
    readonly object gate = new object();
    readonly Dictionary<string, DateTime> badUntil = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
    bool showOnStart, loggedIn, quitting, hintShown;
    bool? wasOnline;
    DateTime lastLive = DateTime.MinValue, retryAfter = DateTime.MinValue, nextUpdate = DateTime.Now.AddMinutes(2);
    string lastError, current;   // current = account the active session belongs to
    const int TickMs = 10000;

    public MainForm(bool showOnStart)
    {
        this.showOnStart = showOnStart;
        Text = Program.AppName + " v" + Program.Version.ToString(3);
        Font = new Font("Segoe UI", 10f);
        AutoScaleMode = AutoScaleMode.Font;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(18);
        BackColor = Color.White;

        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260));

        var title = new Label { Text = "BITS Wi-Fi Autologin", Font = new Font("Segoe UI Semibold", 14f), AutoSize = true, Margin = new Padding(0, 0, 0, 4) };
        var sub = new Label { Text = "Add your Wi-Fi logins once. They're saved on this PC and you'll be\nlogged in automatically whenever you're on BITS Wi-Fi.", AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(0, 0, 0, 12) };
        grid.Controls.Add(title, 0, 0); grid.SetColumnSpan(title, 2);
        grid.Controls.Add(sub, 0, 1); grid.SetColumnSpan(sub, 2);

        var listHdr = new Label { Text = "Saved logins (tried top to bottom; if one fails, the next is used)", AutoSize = true, Font = new Font("Segoe UI Semibold", 10f) };
        grid.Controls.Add(listHdr, 0, 2); grid.SetColumnSpan(listHdr, 2);
        list.Dock = DockStyle.Fill;
        list.Height = 110;
        list.IntegralHeight = false;
        grid.Controls.Add(list, 0, 3); grid.SetColumnSpan(list, 2);
        var listBtns = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 4, 0, 12) };
        var up = new Button { Text = "Move up", AutoSize = true };
        var remove = new Button { Text = "Remove", AutoSize = true };
        up.Click += delegate { MoveUpClicked(); };
        remove.Click += delegate { RemoveClicked(); };
        listBtns.Controls.Add(up); listBtns.Controls.Add(remove);
        grid.Controls.Add(listBtns, 0, 4); grid.SetColumnSpan(listBtns, 2);

        var addHdr = new Label { Text = "Add a login", AutoSize = true, Font = new Font("Segoe UI Semibold", 10f) };
        grid.Controls.Add(addHdr, 0, 5); grid.SetColumnSpan(addHdr, 2);
        grid.Controls.Add(new Label { Text = "Username", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 6);
        userBox.Dock = DockStyle.Fill;
        grid.Controls.Add(userBox, 1, 6);
        grid.Controls.Add(new Label { Text = "Password", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 7);
        passBox.UseSystemPasswordChar = true;
        passBox.Dock = DockStyle.Fill;
        grid.Controls.Add(passBox, 1, 7);

        var showPass = new CheckBox { Text = "Show password", AutoSize = true };
        showPass.CheckedChanged += delegate { passBox.UseSystemPasswordChar = !showPass.Checked; };
        grid.Controls.Add(showPass, 1, 8);

        var save = new Button { Text = "Add && Log in", AutoSize = true, Padding = new Padding(10, 3, 10, 3), Margin = new Padding(3, 10, 3, 10), BackColor = Color.FromArgb(46, 125, 50), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
        save.FlatAppearance.BorderSize = 0;
        save.Click += delegate { AddClicked(); };
        AcceptButton = save;
        grid.Controls.Add(save, 1, 9);

        statusLbl.AutoSize = true;
        statusLbl.MaximumSize = new Size(380, 0);
        statusLbl.Margin = new Padding(0, 4, 0, 10);
        grid.Controls.Add(statusLbl, 0, 10); grid.SetColumnSpan(statusLbl, 2);

        var foot = new Label { Text = "You can close this window; it keeps running in the background\n(Wi-Fi icon near the clock). Open \"BITS Autologin\" from Start to come back.", AutoSize = true, ForeColor = Color.DimGray };
        grid.Controls.Add(foot, 0, 11); grid.SetColumnSpan(foot, 2);

        var uninstall = new LinkLabel { Text = "Uninstall", AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        uninstall.LinkClicked += delegate { UninstallClicked(); };
        grid.Controls.Add(uninstall, 0, 12);
        Controls.Add(grid);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Open", null, delegate { ShowWindow(); });
        menu.Items.Add("Log in now", null, delegate { CheckSoon(true); });
        menu.Items.Add("Uninstall", null, delegate { UninstallClicked(); });
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += delegate { ShowWindow(); };
        tray.Visible = true;

        bool none = Config.LoadAll().Count == 0;
        RefreshList();
        SetStatus(none ? Status.Idle : Status.Working, none ? "Add at least one username and password." : "Checking connection…");

        timer = new System.Threading.Timer(delegate { Check(); }, null, 1000, TickMs);
        // React within seconds to Wi-Fi connect / wake from sleep instead of waiting for the next tick.
        NetworkChange.NetworkAddressChanged += delegate { CheckSoon(false); };
        SystemEvents.PowerModeChanged += (s, e) => { if (e.Mode == PowerModes.Resume) CheckSoon(false); };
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

    public void ShowWindow() { showOnStart = true; Show(); WindowState = FormWindowState.Normal; Activate(); }

    public void Quit() { quitting = true; tray.Visible = false; Application.Exit(); }

    bool IsBad(string user) { DateTime t; return badUntil.TryGetValue(user, out t) && DateTime.Now < t; }

    void RefreshList()
    {
        if (InvokeRequired) { BeginInvoke((Action)RefreshList); return; }
        int sel = list.SelectedIndex;
        list.Items.Clear();
        foreach (var c in Config.LoadAll())
            list.Items.Add(c.User + (loggedIn && c.User == current ? "   ✓ in use" : IsBad(c.User) ? "   ✗ wrong password, skipped" : ""));
        if (list.Items.Count > 0) list.SelectedIndex = Math.Max(0, Math.Min(sel, list.Items.Count - 1));
    }

    void AddClicked()
    {
        var u = userBox.Text.Trim();
        if (u.Length == 0 || passBox.Text.Length == 0) { SetStatus(Status.Error, "Please enter both username and password."); return; }
        lock (gate)
        {
            var all = Config.LoadAll();
            var existing = all.FindIndex(c => string.Equals(c.User, u, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0) all[existing].Pass = passBox.Text;   // same username again = update its password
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
        var accounts = Config.LoadAll();
        if (accounts.Count == 0) return;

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
        statusLbl.ForeColor = s == Status.Ok ? Color.FromArgb(46, 125, 50) : s == Status.Error ? Color.Firebrick : Color.DimGray;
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
