using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("VaultClip Setup")]
[assembly: AssemblyDescription("VaultClip Self-Contained Installer")]
[assembly: AssemblyCompany("VaultClip")]
[assembly: AssemblyProduct("VaultClip")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

namespace VaultClipSetup
{
    static class Program
    {
        public const string AppVersion = "1.1.0";
        public const string PayloadResource = "VaultClip.Payload.zip";
        public const string IconPngResource = "VaultClip.Icon.png";
        public const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\VaultClip";
        public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string ClipboardKeyPath = @"Software\Microsoft\Clipboard";

        public static string InstallDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "VaultClip"); }
        }

        public static string VaultDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VaultClip"); }
        }

        public static string AppExe
        {
            get { return Path.Combine(InstallDir, "VaultClip.exe"); }
        }

        [STAThread]
        static int Main(string[] args)
        {
            bool silent = false;
            bool uninstallMode = false;
            bool createDesktop = true;
            bool autoStart = true;
            bool launchAfter = true;
            bool deleteVault = false;
            string previewPath = null;

            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string a = (args[i] ?? string.Empty).ToLowerInvariant();
                    if (a == "/s" || a == "-s" || a == "--silent" || a == "/quiet") silent = true;
                    else if (a == "/u" || a == "-u" || a == "--uninstall") uninstallMode = true;
                    else if (a == "--nodesktop") createDesktop = false;
                    else if (a == "--noautostart") autoStart = false;
                    else if (a == "--nolaunch") launchAfter = false;
                    else if (a == "--deletevault") deleteVault = true;
                    else if (a == "--preview" && i + 1 < args.Length) { previewPath = args[++i]; }
                }
            }

            if (previewPath != null)
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (SetupForm f = new SetupForm())
                {
                    f.Show();
                    Application.DoEvents();
                    using (Bitmap bmp = new Bitmap(f.Width, f.Height))
                    {
                        f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                        bmp.Save(previewPath, System.Drawing.Imaging.ImageFormat.Png);
                    }
                    f.Close();
                }
                return 0;
            }

            if (!HasResource(PayloadResource)) uninstallMode = true;
            if (uninstallMode) return RunUninstall(silent, deleteVault);

            if (silent)
            {
                try { InstallEngine.Execute(createDesktop, autoStart, launchAfter, null); return 0; }
                catch { return 1; }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SetupForm());
            return 0;
        }

        public static bool HasResource(string name)
        {
            string[] names = Assembly.GetExecutingAssembly().GetManifestResourceNames();
            for (int i = 0; i < names.Length; i++)
                if (string.Equals(names[i], name, StringComparison.Ordinal)) return true;
            return false;
        }

        public static int RunUninstall(bool silent, bool deleteVault)
        {
            if (!silent)
            {
                DialogResult confirm = MessageBox.Show(
                    "Uninstall VaultClip?\n\n" + InstallDir,
                    "VaultClip",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);
                if (confirm != DialogResult.Yes) return 0;
            }

            InstallEngine.StopRunningApp();
            InstallEngine.RestoreWindowsClipboardHistory();

            try { using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(RunKeyPath, true)) { if (rk != null) rk.DeleteValue("VaultClip", false); } } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKeyPath, false); } catch { }

            TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "VaultClip.lnk"));
            TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "VaultClip.lnk"));

            bool removeData = deleteVault;
            if (!silent && !deleteVault && Directory.Exists(VaultDir))
            {
                DialogResult dataAns = MessageBox.Show(
                    "Also delete encrypted clipboard history?\n\n" + VaultDir + "\n\nChoose 'No' to keep it safe.",
                    "VaultClip",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);
                removeData = (dataAns == DialogResult.Yes);
            }
            if (removeData && Directory.Exists(VaultDir))
            {
                try { Directory.Delete(VaultDir, true); } catch { }
            }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "cmd.exe";
                psi.Arguments = "/c timeout /t 1 /nobreak >nul & rmdir /s /q \"" + InstallDir + "\"";
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                psi.CreateNoWindow = true;
                Process.Start(psi);
            }
            catch { }

            if (!silent)
                MessageBox.Show("VaultClip has been uninstalled.", "VaultClip", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }

        private static void TryDeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    static class InstallEngine
    {
        public static void Execute(bool createDesktop, bool autoStart, bool launchAfter, Action<int, string> progress)
        {
            Report(progress, 6, "Closing running instance…");
            StopRunningApp();

            string installDir = Program.InstallDir;
            string vaultDir = Program.VaultDir;

            Report(progress, 14, "Preparing folders…");
            Directory.CreateDirectory(installDir);
            Directory.CreateDirectory(vaultDir);
            Directory.CreateDirectory(Path.Combine(vaultDir, "data"));
            Directory.CreateDirectory(Path.Combine(vaultDir, "blobs"));
            Directory.CreateDirectory(Path.Combine(vaultDir, "thumbs"));
            Directory.CreateDirectory(Path.Combine(vaultDir, "logs"));

            Report(progress, 22, "Extracting files…");
            ExtractPayload(installDir, progress);

            long totalBytes = 0;
            string[] files = Directory.GetFiles(installDir, "*", SearchOption.AllDirectories);
            for (int i = 0; i < files.Length; i++) { try { totalBytes += new FileInfo(files[i]).Length; } catch { } }
            int sizeKb = (int)Math.Ceiling(totalBytes / 1024.0);

            Report(progress, 90, "Creating shortcuts…");
            string iconPath = Path.Combine(installDir, "icon.ico");
            if (!File.Exists(iconPath)) iconPath = Program.AppExe;

            CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "VaultClip.lnk"),
                Program.AppExe, "--full", installDir, iconPath, "VaultClip");

            if (createDesktop)
            {
                CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "VaultClip.lnk"),
                    Program.AppExe, "--full", installDir, iconPath, "VaultClip");
            }

            Report(progress, 95, "Finishing setup…");
            string uninstallExe = Path.Combine(installDir, "Uninstall.exe");
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Program.UninstallKeyPath))
            {
                if (key != null)
                {
                    key.SetValue("DisplayName", "VaultClip");
                    key.SetValue("DisplayVersion", Program.AppVersion);
                    key.SetValue("Publisher", "VaultClip");
                    key.SetValue("DisplayIcon", iconPath);
                    key.SetValue("InstallLocation", installDir);
                    key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                    key.SetValue("EstimatedSize", sizeKb, RegistryValueKind.DWord);
                    key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    key.SetValue("UninstallString", "\"" + uninstallExe + "\"");
                    key.SetValue("QuietUninstallString", "\"" + uninstallExe + "\" /S");
                }
            }

            using (RegistryKey run = Registry.CurrentUser.CreateSubKey(Program.RunKeyPath))
            {
                if (run != null)
                {
                    if (autoStart) run.SetValue("VaultClip", "\"" + Program.AppExe + "\" --minimized");
                    else run.DeleteValue("VaultClip", false);
                }
            }

            if (launchAfter && File.Exists(Program.AppExe))
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = Program.AppExe;
                psi.WorkingDirectory = installDir;
                psi.UseShellExecute = true;
                Process.Start(psi);
            }

            Report(progress, 100, "Installed. Press Win + V anytime.");
        }

        public static void StopRunningApp()
        {
            try
            {
                if (File.Exists(Program.AppExe))
                {
                    ProcessStartInfo q = new ProcessStartInfo();
                    q.FileName = Program.AppExe;
                    q.Arguments = "--quit";
                    q.UseShellExecute = false;
                    q.CreateNoWindow = true;
                    Process.Start(q);
                    Thread.Sleep(550);
                }
            }
            catch { }

            try
            {
                Process[] procs = Process.GetProcessesByName("VaultClip");
                for (int i = 0; i < procs.Length; i++)
                {
                    try { procs[i].Kill(); procs[i].WaitForExit(1500); } catch { }
                }
            }
            catch { }
        }

        public static void RestoreWindowsClipboardHistory()
        {
            try
            {
                string cfgPath = Path.Combine(Program.VaultDir, "config.json");
                if (!File.Exists(cfgPath)) return;
                string txt = File.ReadAllText(cfgPath);
                if (txt.Contains("\"WasWindowsHistoryOriginallyEnabled\": true"))
                {
                    using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Program.ClipboardKeyPath))
                    {
                        if (key != null) key.SetValue("EnableClipboardHistory", 1, RegistryValueKind.DWord);
                    }
                }
                else if (txt.Contains("\"WasWindowsHistoryOriginallyEnabled\": false"))
                {
                    using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Program.ClipboardKeyPath))
                    {
                        if (key != null) key.SetValue("EnableClipboardHistory", 0, RegistryValueKind.DWord);
                    }
                }
            }
            catch { }
        }

        private static void ExtractPayload(string installDir, Action<int, string> progress)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream stream = asm.GetManifestResourceStream(Program.PayloadResource))
            {
                if (stream == null) throw new InvalidOperationException("Payload missing.");
                using (ZipArchive archive = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    int total = Math.Max(1, archive.Entries.Count);
                    int done = 0;
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        string destPath = Path.GetFullPath(Path.Combine(installDir, entry.FullName));
                        if (!destPath.StartsWith(Path.GetFullPath(installDir), StringComparison.OrdinalIgnoreCase)) continue;
                        if (string.IsNullOrEmpty(entry.Name)) Directory.CreateDirectory(destPath);
                        else
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(destPath));
                            using (Stream inS = entry.Open())
                            using (FileStream outS = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
                                inS.CopyTo(outS, 65536);
                        }
                        done++;
                        Report(progress, 22 + (int)(done * 66.0 / total), "Extracting " + done + " of " + total + "…");
                    }
                }
            }
        }

        private static void CreateShortcut(string linkPath, string target, string args, string workDir, string iconPath, string desc)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(shellType);
            object sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { linkPath });
            Type t = sc.GetType();
            t.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
            t.InvokeMember("Arguments", BindingFlags.SetProperty, null, sc, new object[] { args });
            t.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { workDir });
            t.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { iconPath + ",0" });
            t.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { desc });
            t.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
        }

        private static void Report(Action<int, string> p, int pct, string msg) { if (p != null) p(pct, msg); }
    }

    // Custom anti-aliased Quiet Graphite rounded button
    sealed class PillButton : Control
    {
        public bool IsPrimary { get; set; }
        private bool _hover;
        private bool _press;

        public PillButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            Cursor = Cursors.Hand;
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _press = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _press = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _press = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Color bg;
            Color fg;
            if (IsPrimary)
            {
                bg = !Enabled ? Color.FromArgb(46, 50, 56)
                   : _press ? Color.FromArgb(142, 178, 235)
                   : _hover ? Color.FromArgb(191, 215, 252)
                   : Color.FromArgb(168, 199, 250);
                fg = !Enabled ? Color.FromArgb(127, 132, 137) : Color.FromArgb(11, 25, 44);
            }
            else
            {
                bg = _press ? Color.FromArgb(46, 48, 52)
                   : _hover ? Color.FromArgb(38, 40, 44)
                   : Color.FromArgb(26, 27, 29);
                fg = !Enabled ? Color.FromArgb(90, 94, 99) : Color.FromArgb(200, 204, 208);
            }

            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = DrawUtil.RoundRect(rect, (Height - 1) / 2f))
            using (SolidBrush br = new SolidBrush(bg))
            {
                g.FillPath(br, path);
            }

            using (Font f = new Font(Font.FontFamily, Font.Size, IsPrimary ? FontStyle.Bold : FontStyle.Regular))
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (SolidBrush tb = new SolidBrush(fg))
            {
                g.DrawString(Text, f, tb, new RectangleF(0, 0, Width, Height), sf);
            }
        }
    }

    // Custom anti-aliased Quiet Graphite toggle row (zero ugly WinForms white checkboxes!)
    sealed class ToggleRow : Control
    {
        public bool Checked { get; set; }
        private bool _hover;

        public ToggleRow(string label, bool isChecked)
        {
            Text = label;
            Checked = isChecked;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            Cursor = Cursors.Hand;
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);
            Height = 40;
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnClick(EventArgs e) { if (Enabled) { Checked = !Checked; Invalidate(); } base.OnClick(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Color rowBg = _hover && Enabled ? Color.FromArgb(34, 36, 39) : Color.FromArgb(26, 27, 29);
            using (SolidBrush rb = new SolidBrush(rowBg)) { g.FillRectangle(rb, ClientRectangle); }

            Color textCol = Enabled ? Color.FromArgb(232, 233, 235) : Color.FromArgb(110, 114, 119);
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
            using (SolidBrush tb = new SolidBrush(textCol))
            {
                g.DrawString(Text, Font, tb, new RectangleF(16, 0, Width - 74, Height), sf);
            }

            // 36x20 smooth pill track
            float tw = 36f, th = 20f;
            float tx = Width - 16f - tw;
            float ty = (Height - th) / 2f;
            Color trackCol = Checked ? Color.FromArgb(168, 199, 250) : Color.FromArgb(52, 55, 60);
            if (!Enabled) trackCol = Color.FromArgb(40, 42, 46);

            using (GraphicsPath tp = DrawUtil.RoundRect(new RectangleF(tx, ty, tw, th), th / 2f))
            using (SolidBrush tb = new SolidBrush(trackCol))
            {
                g.FillPath(tb, tp);
            }

            float kd = 14f;
            float kx = Checked ? (tx + tw - kd - 3f) : (tx + 3f);
            float ky = ty + 3f;
            Color knobCol = Checked ? Color.FromArgb(11, 25, 44) : Color.FromArgb(232, 233, 235);
            using (SolidBrush kb = new SolidBrush(knobCol))
            {
                g.FillEllipse(kb, kx, ky, kd, kd);
            }
        }
    }

    static class DrawUtil
    {
        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = radius * 2f;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    // Quiet Graphite Installer Form (zero navy, zero neon, zero jagged GDI regions!)
    sealed class SetupForm : Form
    {
        private static readonly Color BgBase = Color.FromArgb(19, 19, 20);
        private static readonly Color BgSurface = Color.FromArgb(26, 27, 29);
        private static readonly Color Hairline = Color.FromArgb(38, 40, 44);
        private static readonly Color OuterBorder = Color.FromArgb(46, 48, 52);
        private static readonly Color InkPrimary = Color.FromArgb(232, 233, 235);
        private static readonly Color InkMuted = Color.FromArgb(127, 132, 137);
        private static readonly Color Accent = Color.FromArgb(168, 199, 250);
        private static readonly Color OkDot = Color.FromArgb(129, 201, 149);

        private ToggleRow togDesktop;
        private ToggleRow togAutoStart;
        private ToggleRow togLaunch;
        private PillButton btnInstall;
        private PillButton btnCancel;
        private Image brandIcon;
        private string statusText = "Ready · Self-contained";
        private int progressPct;
        private bool installed;
        private bool failed;
        private Point dragStart;
        private bool dragging;
        private bool closeHover;

        public SetupForm()
        {
            Text = "VaultClip Setup";
            ClientSize = new Size(440, 354);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = BgBase;
            ForeColor = InkPrimary;
            DoubleBuffered = true;

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(Program.IconPngResource))
                {
                    if (s != null) brandIcon = Image.FromStream(s);
                }
            }
            catch { }

            BuildControls();
            MouseDown += OnDragStart;
            MouseMove += OnDragMove;
            MouseUp += OnDragEnd;
        }

        private void BuildControls()
        {
            // Clean grouped tonal options panel (no harsh outer border!)
            int panelX = 24;
            int panelY = 148;
            int panelW = ClientSize.Width - 48;

            togDesktop = new ToggleRow("Desktop shortcut", true) { Location = new Point(panelX, panelY), Width = panelW };
            togAutoStart = new ToggleRow("Start with Windows", true) { Location = new Point(panelX, panelY + 41), Width = panelW };
            togLaunch = new ToggleRow("Launch after install", true) { Location = new Point(panelX, panelY + 82), Width = panelW };

            Controls.Add(togDesktop);
            Controls.Add(togAutoStart);
            Controls.Add(togLaunch);

            btnCancel = new PillButton { Text = "Cancel", Size = new Size(88, 34), Location = new Point(ClientSize.Width - 208, 298), IsPrimary = false };
            btnCancel.Click += delegate { Close(); };
            Controls.Add(btnCancel);

            btnInstall = new PillButton { Text = "Install", Size = new Size(88, 34), Location = new Point(ClientSize.Width - 112, 298), IsPrimary = true };
            btnInstall.Click += OnInstallClick;
            Controls.Add(btnInstall);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            // Crisp 1px flat outer seam
            using (Pen outer = new Pen(OuterBorder, 1))
                g.DrawRectangle(outer, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);

            // Subtle close glyph (top right)
            Rectangle closeRect = new Rectangle(ClientSize.Width - 40, 12, 28, 28);
            if (closeHover)
            {
                using (GraphicsPath cp = DrawUtil.RoundRect(closeRect, 14))
                using (SolidBrush cb = new SolidBrush(Color.FromArgb(40, 42, 46)))
                    g.FillPath(cb, cp);
            }
            using (Pen xPen = new Pen(closeHover ? InkPrimary : InkMuted, 1.4f))
            {
                int cx = closeRect.X + 14, cy = closeRect.Y + 14;
                g.DrawLine(xPen, cx - 4, cy - 4, cx + 4, cy + 4);
                g.DrawLine(xPen, cx + 4, cy - 4, cx - 4, cy + 4);
            }

            // Brand icon + wordmark
            if (brandIcon != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(brandIcon, new Rectangle(24, 24, 42, 42));
            }
            using (Font fTitle = new Font("Segoe UI", 16f, FontStyle.Bold))
            using (SolidBrush bTitle = new SolidBrush(InkPrimary))
                g.DrawString("VaultClip", fTitle, bTitle, 78, 22);

            using (Font fSub = new Font("Consolas", 8.5f, FontStyle.Regular))
            using (SolidBrush bSub = new SolidBrush(InkMuted))
                g.DrawString("v" + Program.AppVersion + "  ·  .NET 10 LTS", fSub, bSub, 79, 50);

            // Tonal install path card (no nested heavy border)
            using (GraphicsPath lp = DrawUtil.RoundRect(new RectangleF(24, 84, ClientSize.Width - 48, 52), 10))
            using (SolidBrush lb = new SolidBrush(BgSurface))
                g.FillPath(lb, lp);

            using (Font fLbl = new Font("Consolas", 7.5f, FontStyle.Regular))
            using (SolidBrush bLbl = new SolidBrush(InkMuted))
                g.DrawString("INSTALL TO", fLbl, bLbl, 40, 94);

            using (Font fPath = new Font("Consolas", 9f, FontStyle.Regular))
            using (SolidBrush bPath = new SolidBrush(InkPrimary))
                g.DrawString(Program.InstallDir, fPath, bPath, 40, 110);

            // Subtle hairline dividers between toggle rows
            using (Pen div = new Pen(Hairline, 1))
            {
                g.DrawLine(div, 24, 188, ClientSize.Width - 24, 188);
                g.DrawLine(div, 24, 229, ClientSize.Width - 24, 229);
            }

            // Ultra-thin 3px progress bar
            RectangleF track = new RectangleF(24, 282, ClientSize.Width - 48, 3);
            using (GraphicsPath trp = DrawUtil.RoundRect(track, 1.5f))
            using (SolidBrush trb = new SolidBrush(Hairline))
                g.FillPath(trb, trp);

            if (progressPct > 0)
            {
                float fw = Math.Max(4f, track.Width * (Math.Min(100, progressPct) / 100f));
                Color fillCol = installed ? OkDot : (failed ? Color.FromArgb(242, 139, 130) : Accent);
                using (GraphicsPath ffp = DrawUtil.RoundRect(new RectangleF(track.X, track.Y, fw, track.Height), 1.5f))
                using (SolidBrush ffb = new SolidBrush(fillCol))
                    g.FillPath(ffb, ffp);
            }

            // Quiet status line bottom-left
            int statusX = 24;
            if (installed)
            {
                using (SolidBrush db = new SolidBrush(OkDot))
                    g.FillEllipse(db, 24, 312, 6, 6);
                statusX = 36;
            }
            Color stColor = failed ? Color.FromArgb(242, 139, 130) : (installed ? InkPrimary : InkMuted);
            using (Font fst = new Font("Segoe UI", 8.8f, FontStyle.Regular))
            using (SolidBrush bst = new SolidBrush(stColor))
                g.DrawString(statusText, fst, bst, statusX, 307);
        }

        private void OnInstallClick(object sender, EventArgs e)
        {
            if (installed) { Close(); return; }

            btnInstall.Enabled = false;
            btnCancel.Enabled = false;
            togDesktop.Enabled = false;
            togAutoStart.Enabled = false;
            togLaunch.Enabled = false;
            failed = false;

            bool desktop = togDesktop.Checked;
            bool autostart = togAutoStart.Checked;
            bool launch = togLaunch.Checked;

            Thread worker = new Thread(delegate()
            {
                try
                {
                    InstallEngine.Execute(desktop, autostart, launch, delegate(int pct, string msg)
                    {
                        if (IsDisposed) return;
                        BeginInvoke(new Action(delegate()
                        {
                            progressPct = pct;
                            statusText = msg;
                            Invalidate();
                        }));
                    });

                    if (IsDisposed) return;
                    BeginInvoke(new Action(delegate()
                    {
                        installed = true;
                        progressPct = 100;
                        statusText = "Installed · Press Win + V";
                        btnInstall.Text = "Done";
                        btnInstall.Enabled = true;
                        btnCancel.Visible = false;
                        Invalidate();
                    }));
                }
                catch (Exception ex)
                {
                    if (IsDisposed) return;
                    BeginInvoke(new Action(delegate()
                    {
                        failed = true;
                        statusText = "Failed: " + ex.Message;
                        btnInstall.Enabled = true;
                        btnCancel.Enabled = true;
                        Invalidate();
                    }));
                }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        private void OnDragStart(object sender, MouseEventArgs e)
        {
            Rectangle closeRect = new Rectangle(ClientSize.Width - 40, 12, 28, 28);
            if (e.Button == MouseButtons.Left && closeRect.Contains(e.Location)) { Close(); return; }
            if (e.Button == MouseButtons.Left) { dragging = true; dragStart = e.Location; }
        }

        private void OnDragMove(object sender, MouseEventArgs e)
        {
            Rectangle closeRect = new Rectangle(ClientSize.Width - 40, 12, 28, 28);
            bool over = closeRect.Contains(e.Location);
            if (over != closeHover) { closeHover = over; Cursor = over ? Cursors.Hand : Cursors.Default; Invalidate(closeRect); }
            if (dragging) Location = new Point(Left + e.X - dragStart.X, Top + e.Y - dragStart.Y);
        }

        private void OnDragEnd(object sender, MouseEventArgs e) { dragging = false; }
    }
}
