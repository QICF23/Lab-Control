// Lab Control PC Setup - single-file installer.
// Embeds LabControlAgent.cs as a resource, compiles it on the PC with
// the built-in .NET Framework compiler, and installs it as the
// LabControl Windows service. Run it, enter the Master password and this PC's
// sign-in PIN/password, and press Install. Nothing else to unzip.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Lab Control PC Setup")]
[assembly: AssemblyProduct("Lab Control")]
[assembly: AssemblyVersion("7.2.0.0")]
[assembly: AssemblyFileVersion("7.2.0.0")]

namespace LabControlSetup
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            if (!IsAdministrator())
            {
                // Ask Windows for administrator rights (UAC prompt).
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo(
                        Application.ExecutablePath);
                    psi.Verb = "runas";
                    psi.UseShellExecute = true;
                    Process.Start(psi);
                }
                catch
                {
                    MessageBox.Show(
                        "Lab Control Setup needs administrator permission.\n" +
                        "Please run it again and choose Yes on the Windows prompt.",
                        "Lab Control PC Setup",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SetupForm());
        }

        internal static bool IsAdministrator()
        {
            try
            {
                using (WindowsIdentity identity =
                        WindowsIdentity.GetCurrent())
                {
                    WindowsPrincipal p =
                        new WindowsPrincipal(identity);
                    return p.IsInRole(
                        WindowsBuiltInRole.Administrator);
                }
            }
            catch { return false; }
        }
    }

    internal class SetupForm : Form
    {
        internal const string AgentVersion = "7.2.0";
        private const string Dir = @"C:\ProgramData\LabControl";
        private static readonly string ExePath =
            Path.Combine(Dir, "LabControlAgent.exe");
        private static readonly string ConfigPath =
            Path.Combine(Dir, "config.txt");

        private Label statusLabel;
        private Label statusRightLabel;
        private Label statusDotLabel;
        private Panel statusBanner;
        private Label versionPill;
        private Label pcNameLabel;
        private Label subLabel;
        private Label ipLabel;
        private Label macLabel;
        private Label updateBadge;
        private Button headerUpdateButton;
        private Button copyIpButton;
        private Button copyMacButton;
        private string latestOnlineVersion = "";
        private string ipValue = "";
        private string macValue = "";
        private ToolTip toolTip;
        private TextBox passphraseBox;
        private TextBox passwordBox;
        private TextBox confirmBox;
        private Button installButton;
        private Button saveButton;
        private Button uninstallButton;
        private ProgressBar progress;
        private TextBox logBox;
        private LinkLabel detailsLink;
        private readonly List<Button> eyeButtons =
            new List<Button>();
        private bool busy;

        public SetupForm()
        {
            Text = "Lab Control PC Setup";
            Width = 640;
            Height = 660;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            Font = new Font("Segoe UI", 10f);
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Color.FromArgb(238, 242, 247);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { }
            toolTip = new ToolTip();

            // Header: dark blue gradient, icon, title, PC Setup
            // and Agent version pill.
            Panel header = new Panel();
            header.Dock = DockStyle.Top;
            header.Height = 98;
            header.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (System.Drawing.Drawing2D.LinearGradientBrush b =
                    new System.Drawing.Drawing2D.LinearGradientBrush(
                        header.ClientRectangle,
                        Color.FromArgb(47, 78, 121),
                        Color.FromArgb(74, 111, 165),
                        System.Drawing.Drawing2D.LinearGradientMode.Horizontal))
                    e.Graphics.FillRectangle(b, header.ClientRectangle);
            };
            Controls.Add(header);

            PictureBox logo = new PictureBox();
            logo.Image = MonitorIcon();
            logo.Size = new Size(46, 46);
            logo.Location = new Point(26, 26);
            logo.BackColor = Color.Transparent;
            header.Controls.Add(logo);

            Label title = new Label();
            title.Text = "Lab Control";
            title.Font = new Font("Segoe UI", 21f, FontStyle.Bold);
            title.ForeColor = Color.White;
            title.BackColor = Color.Transparent;
            title.AutoSize = true;
            title.Location = new Point(86, 18);
            header.Controls.Add(title);

            subLabel = new Label();
            subLabel.Text = "PC Setup";
            subLabel.Font = new Font("Segoe UI", 11f);
            subLabel.ForeColor = Color.FromArgb(220, 230, 242);
            subLabel.BackColor = Color.Transparent;
            subLabel.AutoSize = true;
            subLabel.Location = new Point(88, 56);
            header.Controls.Add(subLabel);

            versionPill = new Label();
            versionPill.Text = "Agent " + AgentVersion;
            versionPill.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            versionPill.ForeColor = Color.White;
            versionPill.BackColor = Color.FromArgb(91, 127, 174);
            versionPill.AutoSize = true;
            versionPill.Padding = new Padding(8, 2, 8, 2);
            versionPill.Location = new Point(168, 56);
            header.Controls.Add(versionPill);

            updateBadge = new Label();
            updateBadge.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            updateBadge.ForeColor = Color.White;
            updateBadge.BackColor = Color.FromArgb(198, 40, 40);
            updateBadge.AutoSize = true;
            updateBadge.Padding = new Padding(7, 2, 7, 2);
            updateBadge.Visible = false;
            header.Controls.Add(updateBadge);

            headerUpdateButton = AddButton("Update", 516, 30, 84);
            Controls.Remove(headerUpdateButton);
            headerUpdateButton.BackColor = Color.FromArgb(198, 40, 40);
            headerUpdateButton.ForeColor = Color.White;
            headerUpdateButton.FlatAppearance.BorderColor = Color.FromArgb(160, 30, 30);
            headerUpdateButton.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            headerUpdateButton.Visible = false;
            headerUpdateButton.Click += delegate { RunAsync(DoInstall); };
            header.Controls.Add(headerUpdateButton);

            // PC info card: PC, IP, MAC in one row, copy icons.
            Panel info = Card(22, 114, 580, 48);
            Controls.Add(info);
            pcNameLabel = InfoLabel(info, "PC:  " + Environment.MachineName, 16, true);
            Button copyPc = IconButton(CopyIcon(), "Copy PC name");
            copyPc.Size = new Size(24, 24);
            copyPc.Location = new Point(16 + TextRenderer.MeasureText(pcNameLabel.Text, pcNameLabel.Font).Width + 2, 12);
            copyPc.Click += delegate { CopyText(Environment.MachineName); };
            info.Controls.Add(copyPc);
            ipLabel = InfoLabel(info, "IP:", 205, false);
            copyIpButton = IconButton(CopyIcon(), "Copy IP address");
            copyIpButton.Size = new Size(24, 24);
            copyIpButton.Click += delegate { CopyText(ipValue); };
            info.Controls.Add(copyIpButton);
            macLabel = InfoLabel(info, "MAC:", 395, false);
            copyMacButton = IconButton(CopyIcon(), "Copy MAC address");
            copyMacButton.Size = new Size(24, 24);
            copyMacButton.Click += delegate { CopyText(macValue); };
            info.Controls.Add(copyMacButton);

            // Status banner: amber stopped, green running.
            statusBanner = Card(22, 174, 580, 42);
            Controls.Add(statusBanner);
            statusDotLabel = new Label();
            statusDotLabel.Text = "\u25CF";
            statusDotLabel.Font = new Font("Segoe UI", 10f);
            statusDotLabel.AutoSize = true;
            statusDotLabel.Location = new Point(14, 11);
            statusBanner.Controls.Add(statusDotLabel);
            statusLabel = new Label();
            statusLabel.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
            statusLabel.AutoSize = true;
            statusLabel.Location = new Point(36, 11);
            statusBanner.Controls.Add(statusLabel);
            statusRightLabel = new Label();
            statusRightLabel.Font = new Font("Segoe UI", 9.5f);
            statusRightLabel.AutoSize = true;
            statusBanner.Controls.Add(statusRightLabel);

            // Security & Sign-in card.
            Panel card = Card(22, 228, 580, 252);
            Controls.Add(card);
            PictureBox lockIcon = new PictureBox();
            lockIcon.Image = LockIcon();
            lockIcon.Size = new Size(20, 20);
            lockIcon.Location = new Point(18, 16);
            card.Controls.Add(lockIcon);
            Label secTitle = new Label();
            secTitle.Text = "Security & Sign-in";
            secTitle.Font = new Font("Segoe UI", 12f, FontStyle.Bold);
            secTitle.ForeColor = Color.FromArgb(30, 41, 59);
            secTitle.AutoSize = true;
            secTitle.Location = new Point(44, 15);
            card.Controls.Add(secTitle);

            int y = 52;
            CardLabel(card, "Master password", y); y += 24;
            passphraseBox = AddPasswordBox(card, 18, y, 544); y += 38;
            Label helper = new Label();
            helper.Text = "Same on every PC and the phone app (min. 6 characters)";
            helper.Font = new Font("Segoe UI", 9f);
            helper.ForeColor = Color.FromArgb(100, 116, 139);
            helper.AutoSize = true;
            helper.Location = new Point(18, y);
            card.Controls.Add(helper);
            y += 28;
            CardLabel(card, "This PC's sign-in PIN / password", y); y += 24;
            passwordBox = AddPasswordBox(card, 18, y, 544); y += 44;
            CardLabel(card, "Confirm PIN / password", y); y += 24;
            confirmBox = AddPasswordBox(card, 18, y, 544);

            int by = 496;
            installButton = AddButton("Install", 22, by, 128);
            installButton.Height = 38;
            installButton.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
            installButton.BackColor = Color.FromArgb(74, 111, 165);
            installButton.ForeColor = Color.White;
            installButton.FlatAppearance.BorderColor = Color.FromArgb(74, 111, 165);
            installButton.Click += delegate { RunAsync(DoInstall); };
            RoundButton(installButton);

            saveButton = AddButton("Save changes", 162, by, 128);
            saveButton.Height = 38;
            saveButton.BackColor = Color.White;
            saveButton.ForeColor = Color.FromArgb(51, 65, 85);
            saveButton.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            saveButton.Click += delegate { if (VerifyCurrentMasterPassword()) RunAsync(DoSaveChanges); };
            RoundButton(saveButton);

            uninstallButton = AddButton("Uninstall", 302, by, 112);
            uninstallButton.Height = 38;
            uninstallButton.BackColor = Color.FromArgb(254, 242, 242);
            uninstallButton.ForeColor = Color.FromArgb(185, 28, 28);
            uninstallButton.FlatAppearance.BorderColor = Color.FromArgb(254, 202, 202);
            uninstallButton.Click += delegate
            {
                DialogResult r = MessageBox.Show(
                    "Remove the Lab Control agent from this PC?\n" +
                    "Your Master password and PIN/password settings will be kept, " +
                    "so installing again later is easy.",
                    "Lab Control PC Setup",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r == DialogResult.Yes) RunAsync(DoUninstall);
            };
            RoundButton(uninstallButton);

            progress = new ProgressBar();
            progress.Location = new Point(22, by + 50);
            progress.Width = 580;
            progress.Height = 14;
            progress.Style = ProgressBarStyle.Continuous;
            progress.Visible = false;
            Controls.Add(progress);

            detailsLink = new LinkLabel();
            detailsLink.Text = "\u25B8  Show details & logs";
            detailsLink.AutoSize = true;
            detailsLink.Location = new Point(22, by + 52);
            detailsLink.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            detailsLink.LinkColor = Color.FromArgb(51, 65, 85);
            detailsLink.Click += delegate { ShowLog(!logBox.Visible); };
            Controls.Add(detailsLink);

            logBox = new TextBox();
            logBox.Multiline = true;
            logBox.ReadOnly = true;
            logBox.ScrollBars = ScrollBars.Vertical;
            logBox.Location = new Point(22, by + 82);
            logBox.Width = 580;
            logBox.Height = 96;
            logBox.Font = new Font("Consolas", 8.5f);
            logBox.Visible = false;
            Controls.Add(logBox);
            ClientSize = new Size(624, detailsLink.Bottom + 16);

            RefreshStatus();
            CheckOnlineUpdate();
        }

        private Panel Card(int x, int y, int w, int h)
        {
            Panel p = new Panel();
            p.Location = new Point(x, y);
            p.Size = new Size(w, h);
            p.BackColor = Color.White;
            p.Paint += delegate(object sender, PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (System.Drawing.Drawing2D.GraphicsPath path = RoundedRect(new Rectangle(0, 0, p.Width - 1, p.Height - 1), 10))
                using (Pen pen = new Pen(Color.FromArgb(226, 232, 240)))
                    e.Graphics.DrawPath(pen, path);
            };
            return p;
        }

        private static System.Drawing.Drawing2D.GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            System.Drawing.Drawing2D.GraphicsPath path = new System.Drawing.Drawing2D.GraphicsPath();
            int d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static void RoundButton(Button b)
        {
            b.Region = new Region(RoundedRect(new Rectangle(0, 0, b.Width, b.Height), 8));
        }

        private Label InfoLabel(Panel parent, string text, int x, bool bold)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = new Font("Segoe UI", 10f, bold ? FontStyle.Bold : FontStyle.Regular);
            l.ForeColor = Color.FromArgb(30, 41, 59);
            l.AutoSize = true;
            l.Location = new Point(x, 14);
            parent.Controls.Add(l);
            return l;
        }

        private void CardLabel(Panel parent, string text, int y)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            l.ForeColor = Color.FromArgb(30, 41, 59);
            l.AutoSize = true;
            l.Location = new Point(18, y);
            parent.Controls.Add(l);
        }

        private static Image MonitorIcon()
        {
            Bitmap bmp = new Bitmap(46, 46);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (Pen pen = new Pen(Color.White, 2.4f))
                {
                    g.DrawRectangle(pen, 4, 6, 38, 28);
                    g.DrawLine(pen, 23, 34, 23, 41);
                    g.DrawLine(pen, 13, 42, 33, 42);
                    g.DrawArc(pen, 17, 13, 12, 12, 180, 180);
                }
                using (Brush b = new SolidBrush(Color.White))
                    g.FillRectangle(b, 19, 20, 8, 8);
            }
            return bmp;
        }

        private static Image LockIcon()
        {
            Bitmap bmp = new Bitmap(20, 20);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (Pen pen = new Pen(Color.FromArgb(51, 65, 85), 1.8f))
                {
                    g.DrawArc(pen, 5, 2, 10, 10, 180, 180);
                    g.DrawRectangle(pen, 3, 8, 14, 10);
                }
            }
            return bmp;
        }

        private Label AddLabel(string text, int x, int y, int w, bool bold)
        {
            Label l = new Label();
            l.Text = text;
            l.Location = new Point(x, y);
            l.Width = w;
            l.AutoSize = false;
            l.Height = bold ? 22 : 36;
            if (bold) l.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            Controls.Add(l);
            return l;
        }

        private Label AddHint(string text, int x, int y, int w)
        {
            Label l = new Label();
            l.Text = text;
            l.Location = new Point(x, y);
            l.Width = w;
            l.AutoSize = false;
            l.Height = 28;
            l.Font = new Font("Segoe UI", 9f);
            l.ForeColor = Color.FromArgb(96, 110, 108);
            Controls.Add(l);
            return l;
        }

        private TextBox AddPasswordBox(Panel parent, int x, int y, int w)
        {
            TextBox box = new TextBox();
            box.Location = new Point(x, y);
            box.Width = w;
            box.Height = 28;
            box.UseSystemPasswordChar = true;
            box.BorderStyle = BorderStyle.FixedSingle;
            box.Font = new Font("Segoe UI", 10.5f);
            parent.Controls.Add(box);
            Button eye = IconButton(EyeIcon(false), "Show");
            eye.Size = new Size(30, 26);
            eye.BackColor = Color.White;
            eye.Location = new Point(x + w - 34, y + 1);
            eye.Click += delegate
            {
                box.UseSystemPasswordChar = !box.UseSystemPasswordChar;
                bool shown = !box.UseSystemPasswordChar;
                eye.Image = EyeIcon(shown);
                toolTip.SetToolTip(eye, shown ? "Hide" : "Show");
            };
            eyeButtons.Add(eye);
            parent.Controls.Add(eye);
            eye.BringToFront();
            return box;
        }

        // Icon-only flat button (no text), soft minimal style.
        private Button IconButton(Image image, string tip)
        {
            Button b = new Button();
            b.Image = image;
            b.Width = 34;
            b.Height = 30;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.BackColor = Color.Transparent;
            b.Cursor = Cursors.Hand;
            toolTip.SetToolTip(b, tip);
            return b;
        }

        private void CopyText(string text)
        {
            try
            {
                if (!string.IsNullOrEmpty(text) && text != "-")
                    Clipboard.SetText(text);
            }
            catch { }
        }

        private static Image EyeIcon(bool open)
        {
            // Almond outline with iris, pupil and highlight when
            // shown; muted outline with a clean slash when hidden.
            Bitmap bmp = new Bitmap(24, 24);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode =
                    System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                Color ink = open
                    ? Color.FromArgb(74, 111, 165)
                    : Color.FromArgb(100, 116, 139);
                using (System.Drawing.Drawing2D.GraphicsPath path =
                    new System.Drawing.Drawing2D.GraphicsPath())
                {
                    path.AddBezier(2f, 12f, 6f, 5.5f, 18f, 5.5f,
                        22f, 12f);
                    path.AddBezier(22f, 12f, 18f, 18.5f, 6f, 18.5f,
                        2f, 12f);
                    path.CloseFigure();
                    using (Brush fill = new SolidBrush(
                        Color.FromArgb(239, 246, 255)))
                        g.FillPath(fill, path);
                    using (Pen pen = new Pen(ink, 1.7f))
                        g.DrawPath(pen, path);
                }
                if (open)
                {
                    using (Brush iris = new SolidBrush(
                        Color.FromArgb(74, 111, 165)))
                        g.FillEllipse(iris, 8f, 8f, 8f, 8f);
                    using (Brush pupil = new SolidBrush(
                        Color.FromArgb(30, 58, 95)))
                        g.FillEllipse(pupil, 10.2f, 10.2f, 3.6f, 3.6f);
                    using (Brush shine = new SolidBrush(Color.White))
                        g.FillEllipse(shine, 9.4f, 9.2f, 2f, 2f);
                }
                else
                {
                    using (Pen halo = new Pen(Color.White, 3.4f))
                        g.DrawLine(halo, 4.5f, 19.5f, 19.5f, 4.5f);
                    using (Pen slash = new Pen(ink, 1.9f))
                        g.DrawLine(slash, 4.5f, 19.5f, 19.5f, 4.5f);
                }
            }
            return bmp;
        }

        private static Image CopyIcon()
        {
            Bitmap bmp = new Bitmap(20, 20);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode =
                    System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (Pen pen = new Pen(
                    Color.FromArgb(74, 111, 165), 1.6f))
                {
                    g.DrawRectangle(pen, 7, 7, 10, 10);
                    g.DrawLine(pen, 13, 7, 13, 3);
                    g.DrawLine(pen, 13, 3, 3, 3);
                    g.DrawLine(pen, 3, 3, 3, 13);
                    g.DrawLine(pen, 3, 13, 7, 13);
                }
            }
            return bmp;
        }

        private Button AddButton(string text, int x, int y, int w)
        {
            Button b = new Button();
            b.Text = text;
            b.Location = new Point(x, y);
            b.Width = w;
            b.Height = 30;
            b.FlatStyle = FlatStyle.Flat;
            b.BackColor = Color.FromArgb(240, 247, 245);
            b.ForeColor = Color.FromArgb(38, 60, 56);
            b.FlatAppearance.BorderColor =
                Color.FromArgb(190, 214, 208);
            Controls.Add(b);
            return b;
        }

        private string InstalledAgentVersion()
        {
            try
            {
                string path = Path.Combine(Dir, "agent-version.txt");
                if (File.Exists(path))
                {
                    string v = File.ReadAllText(path).Trim();
                    if (v.Length > 0) return v;
                }
            }
            catch { }
            return AgentVersion;
        }

        // On open, quietly check GitHub latest.json. A newer
        // version than the installed agent shows the red badge
        // beside the header version plus an Update button.
        // No internet or no newer version: nothing appears.
        private void CheckOnlineUpdate()
        {
            Thread t = new Thread(new ThreadStart(delegate()
            {
                try
                {
                    string json = Encoding.UTF8.GetString(
                        DownloadBytes(UpdateBaseUrl +
                            "updates/latest.json", 65536));
                    string latest = JsonString(json, "version");
                    string source = JsonString(json, "source");
                    if (latest.Length == 0 ||
                        source != "updates/" + latest +
                            "/LabControlAgent.cs")
                        return;
                    if (CompareVersions(latest,
                            InstalledAgentVersion()) <= 0)
                        return;
                    latestOnlineVersion = latest;
                    BeginInvoke(new Action(delegate
                    {
                        updateBadge.Text = "Update " + latest;
                        updateBadge.Location = new Point(
                            versionPill.Right + 8, 56);
                        updateBadge.Visible = true;
                        headerUpdateButton.Visible = true;
                        headerUpdateButton.Enabled = !busy;
                    }));
                }
                catch { }
            }));
            t.IsBackground = true;
            t.Start();
        }

        private void RefreshStatus()
        {
            bool installed = File.Exists(ExePath);
            bool config = File.Exists(ConfigPath);
            string state = ServiceState();
            bool running = installed && state == "RUNNING";
            if (running)
            {
                statusLabel.Text = "Service running";
                statusRightLabel.Text = "Installed - This PC is ready.";
                statusBanner.BackColor = Color.FromArgb(220, 252, 231);
                statusDotLabel.ForeColor = Color.FromArgb(22, 163, 74);
                statusLabel.ForeColor = Color.FromArgb(22, 101, 52);
                statusRightLabel.ForeColor = Color.FromArgb(22, 101, 52);
            }
            else if (installed)
            {
                statusLabel.Text = "Service stopped";
                statusRightLabel.Text = "Installed - Press Setup again to repair.";
                statusBanner.BackColor = Color.FromArgb(254, 243, 199);
                statusDotLabel.ForeColor = Color.FromArgb(217, 119, 6);
                statusLabel.ForeColor = Color.FromArgb(146, 64, 14);
                statusRightLabel.ForeColor = Color.FromArgb(146, 64, 14);
            }
            else
            {
                statusLabel.Text = "Not installed";
                statusRightLabel.Text = "Press Install to set up this PC.";
                statusBanner.BackColor = Color.FromArgb(219, 234, 254);
                statusDotLabel.ForeColor = Color.FromArgb(74, 111, 165);
                statusLabel.ForeColor = Color.FromArgb(30, 58, 95);
                statusRightLabel.ForeColor = Color.FromArgb(30, 58, 95);
            }
            statusDotLabel.BackColor = statusBanner.BackColor;
            statusLabel.BackColor = statusBanner.BackColor;
            statusRightLabel.BackColor = statusBanner.BackColor;
            statusRightLabel.Location = new Point(
                statusBanner.Width - statusRightLabel.Width - 16, 12);
            installButton.Text = installed ? "Setup again" : "Install";
            saveButton.Enabled = config && !busy;
            uninstallButton.Enabled = installed && !busy;
            SetButtonsEnabled(!busy);
            NetworkInfo(out ipValue, out macValue);
            if (ipLabel != null)
            {
                ipLabel.Text = "IP: " + (ipValue.Length > 0 ? ipValue : "not connected");
                copyIpButton.Location = new Point(
                    ipLabel.Left + TextRenderer.MeasureText(ipLabel.Text, ipLabel.Font).Width + 2, 12);
                macLabel.Text = "MAC: " + (macValue.Length > 0 ? macValue : "-");
                copyMacButton.Location = new Point(
                    macLabel.Left + TextRenderer.MeasureText(macLabel.Text, macLabel.Font).Width + 2, 12);
            }
            if (config)
            {
                passphraseBox.Text = "";
                passwordBox.Text = "";
                confirmBox.Text = "";
                SetCue(passphraseBox, "Leave empty to keep current");
                SetCue(passwordBox, "Leave empty to keep current");
                SetCue(confirmBox, "Leave empty to keep current");
            }
            else
            {
                SetCue(passphraseBox, "Choose a Master password");
                SetCue(passwordBox, "This PC's sign-in PIN / password");
                SetCue(confirmBox, "Type it again");
            }
        }

        private static void SetCue(TextBox box, string cue)
        {
            // EM_SETCUEBANNER
            SendMessage(box.Handle, 0x1501, (IntPtr)1, cue);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll",
            CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg,
            IntPtr wParam, string lParam);

        private void Log(string message)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action<string>(Log), message);
                return;
            }
            if (message.StartsWith("ERROR")) ShowLog(true);
            logBox.AppendText(message + Environment.NewLine);
        }

        private void SetProgress(int percent)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action<int>(SetProgress), percent);
                return;
            }
            progress.Value = Math.Max(0, Math.Min(100, percent));
        }

        // While work runs, every button is disabled: Setup
        // again, Save changes, Uninstall, the header Update,
        // the copy icons and the eye icons. Re-enabling leaves
        // Save/Uninstall to RefreshStatus, which knows whether
        // this PC is set up at all.
        private void SetButtonsEnabled(bool enabled)
        {
            if (installButton != null)
                installButton.Enabled = enabled;
            if (headerUpdateButton != null)
                headerUpdateButton.Enabled = enabled;
            if (copyIpButton != null)
                copyIpButton.Enabled = enabled;
            if (copyMacButton != null)
                copyMacButton.Enabled = enabled;
            foreach (Button eye in eyeButtons)
                eye.Enabled = enabled;
            if (!enabled)
            {
                if (saveButton != null) saveButton.Enabled = false;
                if (uninstallButton != null)
                    uninstallButton.Enabled = false;
            }
        }

        // The log box stays collapsed behind the "Show
        // details" link until the user asks for it, work
        // starts, or something goes wrong.
        private void ShowLog(bool show)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action<bool>(ShowLog), show);
                return;
            }
            if (logBox == null || detailsLink == null) return;
            logBox.Visible = show;
            progress.Visible = show;
            detailsLink.Text = show ? "\u25BE  Hide details & logs"
                : "\u25B8  Show details & logs";
            // Heights come from the controls' current bounds,
            // so they stay right after DPI auto-scaling.
            ClientSize = new Size(ClientSize.Width,
                (show ? logBox.Bottom : detailsLink.Bottom) + 12);
        }

        private void RunAsync(Action work)
        {
            if (busy) return;
            busy = true;
            SetButtonsEnabled(false);
            ShowLog(true);
            progress.Value = 0;
            Thread t = new Thread(new ThreadStart(delegate()
            {
                try { work(); }
                catch (Exception ex)
                {
                    Log("ERROR: " + ex.Message);
                    ShowMessage("Something went wrong:\n" + ex.Message +
                        "\n\nThe previous agent, if any, was left as it was.",
                        MessageBoxIcon.Error);
                }
                BeginInvoke(new Action(delegate
                {
                    busy = false;
                    SetButtonsEnabled(true);
                    RefreshStatus();
                }));
            }));
            t.IsBackground = true;
            t.Start();
        }

        private void ShowMessage(string text, MessageBoxIcon icon)
        {
            BeginInvoke(new Action(delegate
            {
                if (icon == MessageBoxIcon.Error) ShowLog(true);
                MessageBox.Show(text, "Lab Control PC Setup",
                    MessageBoxButtons.OK, icon);
            }));
        }


        // ---------- current Master password gate ----------
        // Once this PC is set up, the stored Master password and
        // PIN/password are never shown anywhere in this installer:
        // the boxes stay empty and empty means "keep current".
        // Only Save changes asks for the CURRENT Master password
        // first, so the stored secrets cannot be replaced without
        // knowing it. Setup again, the header Update and
        // Uninstall do not ask: administrator rights (UAC) are
        // the gate there. Only the Master password's derived
        // hash is stored, so the check compares hashes; the
        // secret itself is never read back.
        private string StoredTokenHash()
        {
            try
            {
                if (!File.Exists(ConfigPath)) return null;
                foreach (string raw in File.ReadAllLines(ConfigPath))
                {
                    string line = raw.Trim();
                    if (line.StartsWith("tokenhash="))
                        return line.Substring(10).Trim();
                }
            }
            catch { }
            return null;
        }

        private bool VerifyCurrentMasterPassword()
        {
            // Repair a broken ACL BEFORE reading config: an
            // unreadable config must never look like first setup
            // (that bypassed the token gate and then failed with
            // Access denied, reported 2027-01-01).
            if (Directory.Exists(Dir)) ResetAclTree();
            string hash = StoredTokenHash();
            if (string.IsNullOrEmpty(hash))
            {
                if (File.Exists(ConfigPath))
                {
                    MessageBox.Show(
                        "The existing config in " + Dir +
                        " could not be read even after repairing " +
                        "its permissions. Nothing was changed. " +
                        "Run this installer as administrator " +
                        "and try again.",
                        "Lab Control PC Setup",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return false;
                }
                return true; // first setup
            }
            using (Form dlg = new Form())
            {
                dlg.Text = "Lab Control PC Setup";
                dlg.Width = 420;
                dlg.Height = 196;
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.Font = new Font("Segoe UI", 10f);
                Label label = new Label();
                label.Text = "This PC is already set up. Type the " +
                    "current Master password to continue. " +
                    "The stored Master password and PIN/password are never shown.";
                label.Location = new Point(18, 14);
                label.Width = 370;
                label.Height = 52;
                dlg.Controls.Add(label);
                TextBox box = new TextBox();
                box.Location = new Point(18, 72);
                box.Width = 300;
                box.UseSystemPasswordChar = true;
                dlg.Controls.Add(box);
                Button eye = IconButton(EyeIcon(false), "Show");
                eye.Location = new Point(326, 70);
                eye.Click += delegate
                {
                    box.UseSystemPasswordChar =
                        !box.UseSystemPasswordChar;
                    bool shown = !box.UseSystemPasswordChar;
                    eye.Image = EyeIcon(shown);
                    toolTip.SetToolTip(eye, shown ? "Hide" : "Show");
                };
                dlg.Controls.Add(eye);
                Button ok = new Button();
                ok.Text = "Continue";
                ok.Location = new Point(196, 116);
                ok.Width = 92;
                ok.DialogResult = DialogResult.OK;
                dlg.Controls.Add(ok);
                Button cancel = new Button();
                cancel.Text = "Cancel";
                cancel.Location = new Point(296, 116);
                cancel.Width = 92;
                cancel.DialogResult = DialogResult.Cancel;
                dlg.Controls.Add(cancel);
                dlg.AcceptButton = ok;
                dlg.CancelButton = cancel;
                if (dlg.ShowDialog(this) != DialogResult.OK)
                    return false;
                string typed = box.Text.Trim();
                box.Text = "";
                // Accept the easy passphrase as well as the token
                // itself: both derive/check against the same hash.
                bool verified = typed.Length > 0 &&
                    (Sha256Hex(typed) == hash.ToLowerInvariant() ||
                     (NormalizePassphrase(typed).Length >= 6 &&
                      Sha256Hex(DeriveToken(typed)) ==
                          hash.ToLowerInvariant()));
                if (!verified)
                {
                    MessageBox.Show(
                        "The current Master password is not correct. " +
                        "Nothing was changed.",
                        "Lab Control PC Setup",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                return true;
            }
        }

        // ---------- folder ACL ----------
        // Dir holds config.txt (token hash + DPAPI-encrypted
        // sign-in password), logs and exes. DPAPI LocalMachine
        // can be decrypted by any local process, so this ACL is
        // the real protection: SYSTEM + Administrators only,
        // inheritance removed, applied to the whole tree (/T).
        // It must run as soon as the folder is created - files
        // written before the ACL was set keep the readable
        // ProgramData ACL they inherited, and changing only the
        // folder afterwards does not rewrite existing children
        // (the pre-5.40 bug). Well-known SIDs instead of account
        // names, so localised Windows works too:
        // S-1-5-18 SYSTEM, S-1-5-32-544 Administrators,
        // S-1-5-32-545 Users, S-1-1-0 Everyone,
        // S-1-5-11 Authenticated Users.
        // Files this installer/agent own in Dir. A read-only
        // attribute on any of them makes later writes fail
        // with "Access denied" even for an elevated
        // administrator (reported 2027-01-01: the installer
        // could not rewrite LabControlAgent.cs), so folder
        // repairs clear it on these known names.
        private static readonly string[] KnownFiles = {
            "config.txt", "agent.log", "update.log",
            "LabControlAgent.exe", "LabControlAgent.bak.exe",
            "LabControlAgent.new.exe", "LabControlAgent.cs",
            "LabControlAgent.update.cs", "LabControlSetup.exe",
            "LabControlSetup.exe.new", "LabControlSetup.exe.bak",
            "agent-version.txt", "update-pending.txt",
            "update.lock", "watchdog.cmd", "restore-agent.cmd",
            "apply-update.cmd"
        };

        private static void ClearReadOnly(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                FileAttributes attr = File.GetAttributes(path);
                if ((attr & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(path,
                        attr & ~FileAttributes.ReadOnly);
            }
            catch { }
        }


        // 5.43 ACL reset. The old single icacls command combined
        // /inheritance:r with grants and removals and never verified
        // the result; on a real PC it left config.txt and the
        // service exe unreadable even for SYSTEM/Administrators
        // (Error 5 on service start, installer Access denied).
        // Now the DACL is built from scratch with .NET: protected
        // (no inheritance), owner Administrators, exactly two
        // allow ACEs (SYSTEM + Administrators, Full Control), no
        // deny ACEs and no Users/Everyone/Authenticated Users.
        // The previous SDDL is snapshotted first and restored if
        // verification (rules read back + file actually readable)
        // fails, so a repair can never lock SYSTEM out.
        private static readonly SecurityIdentifier SidSystem =
            new SecurityIdentifier("S-1-5-18");
        private static readonly SecurityIdentifier SidAdmins =
            new SecurityIdentifier("S-1-5-32-544");

        private static DirectorySecurity BuildDirSecurity()
        {
            DirectorySecurity sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(true, false);
            sec.SetOwner(SidAdmins);
            sec.AddAccessRule(new FileSystemAccessRule(SidSystem,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit |
                InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(SidAdmins,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit |
                InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            return sec;
        }

        private static FileSecurity BuildFileSecurity()
        {
            FileSecurity sec = new FileSecurity();
            sec.SetAccessRuleProtection(true, false);
            sec.SetOwner(SidAdmins);
            sec.AddAccessRule(new FileSystemAccessRule(SidSystem,
                FileSystemRights.FullControl,
                AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(SidAdmins,
                FileSystemRights.FullControl,
                AccessControlType.Allow));
            return sec;
        }

        // Pure check used by --selftest and after every reset:
        // exactly SYSTEM + Administrators allow Full Control,
        // no deny ACE, nobody else mentioned.
        // Returns "" when locked down, otherwise exactly
        // what is wrong (expected vs found), so a self-test
        // or ACL-reset failure is diagnosable from the log
        // alone instead of a generic "failed".
        private static string SecurityLockdownProblem(
            FileSystemSecurity sec)
        {
            try
            {
                if (!sec.AreAccessRulesProtected)
                    return "access rules are not protected " +
                        "(inheritance still on)";
                bool system = false, admins = false;
                foreach (FileSystemAccessRule rule in
                    sec.GetAccessRules(true, false,
                        typeof(SecurityIdentifier)))
                {
                    string sid = rule.IdentityReference.Value;
                    if (rule.AccessControlType !=
                            AccessControlType.Allow)
                        return "deny ACE present for " + sid;
                    if ((rule.FileSystemRights &
                            FileSystemRights.FullControl) !=
                        FileSystemRights.FullControl)
                        return "rights for " + sid + " are " +
                            rule.FileSystemRights +
                            ", expected FullControl";
                    if (sid == "S-1-5-18") system = true;
                    else if (sid == "S-1-5-32-544") admins = true;
                    else return "unexpected ACE for " + sid +
                        " (only SYSTEM S-1-5-18 and " +
                        "Administrators S-1-5-32-544 allowed)";
                }
                if (!system)
                    return "SYSTEM (S-1-5-18) ACE missing";
                if (!admins)
                    return "Administrators (S-1-5-32-544) " +
                        "ACE missing";
                return "";
            }
            catch (Exception ex)
            {
                return "could not read access rules: " +
                    ex.Message;
            }
        }

        private static bool SecurityIsLockedDown(
            FileSystemSecurity sec)
        {
            return SecurityLockdownProblem(sec).Length == 0;
        }

        private static bool CanReadFile(string path)
        {
            try
            {
                using (FileStream fs = new FileStream(path,
                    FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                {
                    return fs.Length >= 0;
                }
            }
            catch { return false; }
        }

        // Reset one file or folder. Returns true only when the
        // new DACL is verified and (for files) the file is
        // actually readable by this process. On failure the
        // previous SDDL is restored best-effort.
        private static bool ResetOne(string path, bool isDir)
        {
            string oldSddl = null;
            try
            {
                if (isDir)
                {
                    if (!Directory.Exists(path)) return false;
                    try { oldSddl = Directory
                        .GetAccessControl(path)
                        .GetSecurityDescriptorSddlForm(
                            AccessControlSections.Access |
                            AccessControlSections.Owner); }
                    catch { }
                    RunIcaclsSetup("\"" + path + "\" /setowner " +
                        "\"*S-1-5-32-544\" /C /Q");
                    Directory.SetAccessControl(path,
                        BuildDirSecurity());
                    if (!SecurityIsLockedDown(
                            Directory.GetAccessControl(path)))
                        throw new IOException("verify failed");
                    return true;
                }
                if (!File.Exists(path)) return false;
                try { oldSddl = File.GetAccessControl(path)
                    .GetSecurityDescriptorSddlForm(
                        AccessControlSections.Access |
                        AccessControlSections.Owner); }
                catch { }
                RunIcaclsSetup("\"" + path + "\" /setowner " +
                    "\"*S-1-5-32-544\" /C /Q");
                ClearReadOnly(path);
                File.SetAccessControl(path, BuildFileSecurity());
                ClearReadOnly(path);
                if (!SecurityIsLockedDown(
                        File.GetAccessControl(path)) ||
                    !CanReadFile(path))
                    throw new IOException("verify failed");
                return true;
            }
            catch
            {
                // Restore the previous DACL so a failed repair
                // never leaves SYSTEM worse off than before.
                try
                {
                    if (oldSddl != null)
                    {
                        if (isDir)
                        {
                            DirectorySecurity sec =
                                new DirectorySecurity();
                            sec.SetSecurityDescriptorSddlForm(
                                oldSddl);
                            Directory.SetAccessControl(path, sec);
                        }
                        else
                        {
                            FileSecurity sec = new FileSecurity();
                            sec.SetSecurityDescriptorSddlForm(
                                oldSddl);
                            File.SetAccessControl(path, sec);
                        }
                    }
                }
                catch { }
                return false;
            }
        }

        private static bool RunIcaclsSetup(string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(
                    "icacls.exe", args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process proc = Process.Start(psi))
                {
                    Thread tOut = new Thread(new ThreadStart(
                        delegate
                        {
                            try { proc.StandardOutput
                                .ReadToEnd(); } catch { }
                        }));
                    Thread tErr = new Thread(new ThreadStart(
                        delegate
                        {
                            try { proc.StandardError
                                .ReadToEnd(); } catch { }
                        }));
                    tOut.IsBackground = true;
                    tErr.IsBackground = true;
                    tOut.Start();
                    tErr.Start();
                    if (!proc.WaitForExit(30000))
                    {
                        try { proc.Kill(); } catch { }
                        return false;
                    }
                    return proc.ExitCode == 0;
                }
            }
            catch { return false; }
        }

        // Reset folder + every file in it, verified. Called
        // before config is read anywhere, so a broken ACL from
        // an older version is repaired first (5.43).
        private bool ResetAclTree()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                bool ok = ResetOne(Dir, true);
                string[] files;
                try { files = Directory.GetFiles(Dir); }
                catch { files = new string[0]; }
                foreach (string f in files)
                {
                    if (!ResetOne(f, false)) ok = false;
                    ClearReadOnly(f);
                }
                if (File.Exists(ConfigPath) &&
                    !CanReadFile(ConfigPath)) ok = false;
                if (File.Exists(ExePath) &&
                    !CanReadFile(ExePath)) ok = false;
                if (!ok)
                    Log("WARNING: ACL reset of " + Dir +
                        " could not be fully verified " +
                        "(SYSTEM + Administrators Full Control).");
                return ok;
            }
            catch (Exception ex)
            {
                Log("WARNING: ACL reset of " + Dir +
                    " failed: " + ex.Message);
                return false;
            }
        }

        // Returns true only when icacls locked the whole tree
        // to SYSTEM + Administrators. Grant AND deny ACEs for
        // ordinary users are removed: a leftover deny ACE for
        // Authenticated Users blocks even an elevated
        // administrator, which is how the ACL repair itself
        // could lock the installer out of its own files.
        private bool ProtectFolder()
        {
            return ResetAclTree();
        }

        private bool ProtectFile(string path)
        {
            if (!File.Exists(path)) return false;
            bool ok = ResetOne(path, false);
            if (!ok)
                Log("WARNING: could not lock down " + path + ".");
            return ok;
        }

        // Make one existing file in Dir writable by
        // Administrators again before writing/deleting it:
        // ownership, explicit full grant, deny ACEs removed,
        // read-only cleared. Best effort, never throws.
        private void PrepareWritable(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                ResetOne(path, false);
                ClearReadOnly(path);
            }
            catch { }
        }

        private bool DeleteDirFile(string path)
        {
            if (!File.Exists(path)) return true;
            try
            {
                ClearReadOnly(path);
                File.Delete(path);
                return !File.Exists(path);
            }
            catch { }
            PrepareWritable(path);
            try
            {
                File.Delete(path);
                return !File.Exists(path);
            }
            catch { return false; }
        }

        // Write a file in Dir even when an older copy refuses
        // the write (read-only, SYSTEM owner, deny ACE):
        // prepare it, write directly, and if that is still
        // refused write a fresh temp file (it inherits the
        // locked-down folder ACL) and replace the old one.
        // Returns the path actually written - normally path
        // itself; callers that must have the exact name
        // (config, lock) check the return value.
        private string WriteDirFile(string path, byte[] data)
        {
            Directory.CreateDirectory(Dir);
            PrepareWritable(path);
            try
            {
                File.WriteAllBytes(path, data);
                return path;
            }
            catch (Exception ex)
            {
                Log("Could not write " + Path.GetFileName(path) +
                    " directly (" + ex.Message +
                    "); writing a fresh copy instead...");
            }
            string tmp = path + ".new-" +
                Guid.NewGuid().ToString("N").Substring(0, 8);
            File.WriteAllBytes(tmp, data);
            ProtectFile(tmp);
            if (DeleteDirFile(path))
            {
                try
                {
                    File.Move(tmp, path);
                    return path;
                }
                catch { }
            }
            try
            {
                string bak = path + ".bak-" +
                    Guid.NewGuid().ToString("N").Substring(0, 8);
                PrepareWritable(path);
                File.Replace(tmp, path, bak);
                DeleteDirFile(bak);
                return path;
            }
            catch { }
            Log("WARNING: could not replace " + path +
                "; using " + tmp + " instead.");
            return tmp;
        }

        private string WriteDirText(string path, string text)
        {
            return WriteDirFile(path,
                new UTF8Encoding(false).GetBytes(text));
        }

        // Keep a copy of this installer inside the protected agent
        // folder, so repair or token changes never need a fresh
        // download. The agent keeps that copy at the latest version
        // after every app-sent update (signature-verified), and the
        // folder ACL (SYSTEM + Administrators only) keeps it away
        // from ordinary users. A failure here never fails install.
        private void StoreSelfCopy()
        {
            try
            {
                string dest = Path.Combine(Dir, "LabControlSetup.exe");
                string self = Application.ExecutablePath;
                if (string.Equals(Path.GetFullPath(self),
                        Path.GetFullPath(dest),
                        StringComparison.OrdinalIgnoreCase))
                    return;
                ProtectFolder();
                string tmp = dest + ".new";
                DeleteDirFile(tmp);
                File.Copy(self, tmp, true);
                ProtectFile(tmp);
                if (File.Exists(dest))
                {
                    string bak = dest + ".bak";
                    DeleteDirFile(bak);
                    PrepareWritable(dest);
                    try
                    {
                        File.Replace(tmp, dest, bak);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        if (!DeleteDirFile(dest)) throw;
                        File.Move(tmp, dest);
                    }
                    DeleteDirFile(bak);
                }
                else File.Move(tmp, dest);
                ProtectFile(dest);
                Log("Installer copy kept in " + Dir + ".");
            }
            catch (Exception ex)
            {
                Log("WARNING: could not keep an installer copy: " +
                    ex.Message);
            }
        }

        // ---------- validation / config ----------

        private bool ReadInputs(bool requireNew, out string token,
            out string password)
        {
            // Only the Master password is asked for. The derived
            // value is what the agent checks; leaving the box empty
            // keeps whatever this PC already has, so a PC set up
            // with an older secret keeps working untouched until
            // the owner sets a Master password here.
            string passphrase = NormalizePassphrase(passphraseBox.Text);
            token = "";
            password = passwordBox.Text;
            string confirm = confirmBox.Text;
            bool hasConfig = File.Exists(ConfigPath);
            if (passphrase.Length > 0)
            {
                if (passphrase.Length < 6)
                {
                    ShowMessage("The Master password must be at " +
                        "least 6 characters. A few easy words are " +
                        "good, for example: amar lab pc 2027.",
                        MessageBoxIcon.Warning);
                    return false;
                }
                Cursor = Cursors.WaitCursor;
                try { token = DeriveToken(passphrase); }
                finally { Cursor = Cursors.Default; }
            }
            else if (!hasConfig || requireNew)
            {
                ShowMessage("Please type your Master password " +
                    "(the same on every PC and in the phone app).",
                    MessageBoxIcon.Warning);
                return false;
            }
            if (password.Length == 0 && (!hasConfig || requireNew))
            {
                ShowMessage("Please enter this PC's sign-in PIN or " +
                    "password - whatever the lock screen asks for.",
                    MessageBoxIcon.Warning);
                return false;
            }
            if (password.Length > 0 && password != confirm)
            {
                ShowMessage("The PIN/password does not match the " +
                    "second box. Please type it again.",
                    MessageBoxIcon.Warning);
                return false;
            }
            return true;
        }

        // ---- easy passphrase -> strong token ----
        // Identical derivation in the phone app: PBKDF2-HMAC-SHA256,
        // 600,000 iterations, fixed salt, first 16 bytes as lowercase
        // base32 with an lc1- prefix. The phrase itself is never
        // stored or sent; only the derived token's hash is stored,
        // exactly like a hand-typed token, so old tokens keep working.
        private static string NormalizePassphrase(string phrase)
        {
            if (phrase == null) return "";
            StringBuilder sb = new StringBuilder();
            bool lastWasSpace = true; // also trims the start
            foreach (char ch in phrase)
            {
                if (char.IsWhiteSpace(ch))
                {
                    if (!lastWasSpace) sb.Append(' ');
                    lastWasSpace = true;
                }
                else
                {
                    sb.Append(ch);
                    lastWasSpace = false;
                }
            }
            return sb.ToString().TrimEnd();
        }

        private static string DeriveToken(string passphrase)
        {
            byte[] password = Encoding.UTF8.GetBytes(
                NormalizePassphrase(passphrase));
            byte[] salt = Encoding.UTF8.GetBytes("LabControl token v1");
            byte[] dk;
            using (HMACSHA256 hmac = new HMACSHA256(password))
            {
                byte[] block = new byte[salt.Length + 4];
                Array.Copy(salt, block, salt.Length);
                block[block.Length - 1] = 1; // block index 1
                byte[] u = hmac.ComputeHash(block);
                dk = (byte[])u.Clone();
                for (int i = 1; i < 600000; i++)
                {
                    u = hmac.ComputeHash(u);
                    for (int j = 0; j < dk.Length; j++) dk[j] ^= u[j];
                }
            }
            const string alphabet = "abcdefghijklmnopqrstuvwxyz234567";
            StringBuilder sb = new StringBuilder("lc1-");
            int buffer = 0, bits = 0;
            for (int i = 0; i < 16; i++)
            {
                buffer = (buffer << 8) | dk[i];
                bits += 8;
                while (bits >= 5)
                {
                    bits -= 5;
                    sb.Append(alphabet[(buffer >> bits) & 31]);
                }
            }
            if (bits > 0) sb.Append(alphabet[(buffer << (5 - bits)) & 31]);
            return sb.ToString();
        }

        private void WriteConfig(string token, string password)
        {
            string tokenHash = null;
            string passwordEnc = null;
            if (File.Exists(ConfigPath))
            {
                foreach (string raw in File.ReadAllLines(ConfigPath))
                {
                    string line = raw.Trim();
                    if (line.StartsWith("tokenhash="))
                        tokenHash = line.Substring(10).Trim();
                    if (line.StartsWith("passwordenc="))
                        passwordEnc = line.Substring(12).Trim();
                }
            }
            if (token.Length > 0) tokenHash = Sha256Hex(token);
            if (password.Length > 0) passwordEnc = EncryptPassword(password);
            byte[] oldBytes = null;
            if (File.Exists(ConfigPath))
            {
                try { oldBytes = File.ReadAllBytes(ConfigPath); }
                catch { }
            }
            // Lock the folder down BEFORE the config is written,
            // so the file never exists with the readable default
            // ACL. If the ACL cannot be set, refuse to save:
            // the old config stays untouched instead of a new
            // secret landing in a readable file.
            if (!ProtectFolder())
                throw new Exception(
                    "Could not lock down " + Dir +
                    " (SYSTEM + Administrators only), so the " +
                    "settings were not saved. Nothing was changed.");
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# Lab Control config - do not share this file");
            sb.AppendLine("port=8765");
            sb.AppendLine("tokenhash=" + tokenHash);
            sb.AppendLine("passwordenc=" + passwordEnc);
            string written = WriteDirFile(ConfigPath,
                Encoding.UTF8.GetBytes(sb.ToString()));
            if (!string.Equals(written, ConfigPath,
                    StringComparison.OrdinalIgnoreCase))
            {
                DeleteDirFile(written);
                throw new Exception(
                    "Could not write " + ConfigPath +
                    ". The previous settings were kept.");
            }
            if (!ProtectFile(ConfigPath))
            {
                // Post-write ACL failed: restore the previous
                // config instead of leaving the new secret in
                // a file whose ACL is not proven.
                try
                {
                    if (oldBytes != null)
                        WriteDirFile(ConfigPath, oldBytes);
                    else
                        DeleteDirFile(ConfigPath);
                    ProtectFile(ConfigPath);
                }
                catch { }
                throw new Exception(
                    "Could not lock down " + ConfigPath +
                    ", so the previous settings were restored " +
                    "and nothing was changed.");
            }
        }

        private static string Sha256Hex(string text)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
                StringBuilder sb = new StringBuilder();
                foreach (byte b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        private static string EncryptPassword(string password)
        {
            byte[] entropy = Encoding.UTF8.GetBytes("LabControl-v1");
            byte[] enc = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(password), entropy,
                DataProtectionScope.LocalMachine);
            return Convert.ToBase64String(enc);
        }

        // ---------- process helpers ----------

        private int Run(string file, string args, bool logOutput)
        {
            return Run(file, args, logOutput, 180000);
        }

        // Async reads on both streams plus a real timeout:
        // sequential ReadToEnd can deadlock when the child fills
        // one pipe while we drain the other, and without a
        // timeout a hung icacls/PowerShell hung the installer
        // (and, via the service, the whole PC agent) forever.
        private int Run(string file, string args, bool logOutput,
            int timeoutMs)
        {
            ProcessStartInfo psi = new ProcessStartInfo(file, args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                string output = "";
                string error = "";
                Thread tOut = new Thread(new ThreadStart(delegate
                {
                    try { output = p.StandardOutput.ReadToEnd(); }
                    catch { }
                }));
                Thread tErr = new Thread(new ThreadStart(delegate
                {
                    try { error = p.StandardError.ReadToEnd(); }
                    catch { }
                }));
                tOut.IsBackground = true;
                tErr.IsBackground = true;
                tOut.Start();
                tErr.Start();
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(); } catch { }
                    tOut.Join(2000);
                    tErr.Join(2000);
                    Log("WARNING: " + file + " timed out after " +
                        (timeoutMs / 1000) + " s and was stopped.");
                    return -1;
                }
                tOut.Join(5000);
                tErr.Join(5000);
                if (logOutput)
                {
                    foreach (string line in (output + error)
                        .Replace("\r\n", "\n").Split('\n'))
                        if (line.Trim().Length > 0) Log(line.Trim());
                }
                return p.ExitCode;
            }
        }

        // An app-sent update swaps the agent through a detached
        // script that stops/starts the service for a minute or
        // more. Running this installer during that window made
        // the two fight over the service and the exe, and could
        // leave the service stopped with the PC not answering
        // the app (reported 2027-01-01). Wait for any such
        // script (and a fresh update lock) to finish first.
        private bool UpdateScriptRunning()
        {
            try
            {
                string lockPath = Path.Combine(Dir, "update.lock");
                if (File.Exists(lockPath))
                {
                    double age = (DateTime.UtcNow -
                        File.GetLastWriteTimeUtc(lockPath))
                        .TotalMinutes;
                    if (age < 10 && age > -10) return true;
                }
            }
            catch { }
            string output = RunCapture("powershell.exe",
                "-NoProfile -Command \"Get-CimInstance " +
                "Win32_Process -Filter \"Name='cmd.exe'\" | " +
                "Where-Object { $_.CommandLine -match " +
                "'apply-update|restore-agent|watchdog' } | " +
                "Select-Object -ExpandProperty ProcessId\"");
            return output.Trim().Length > 0;
        }

        private void WaitForUpdateScript()
        {
            if (!UpdateScriptRunning()) return;
            Log("An update sent from the phone app is still " +
                "running on this PC. Waiting for it to finish " +
                "before setup continues - please do not close " +
                "this window or turn the PC off...");
            for (int waited = 0; waited < 180; waited += 5)
            {
                Thread.Sleep(5000);
                if (!UpdateScriptRunning())
                {
                    Log("The app-sent update has finished. " +
                        "Continuing setup.");
                    Thread.Sleep(2000);
                    return;
                }
                if (waited % 30 == 25)
                    Log("Still waiting for the app-sent update (" +
                        (waited + 5) + " s)...");
            }
            throw new Exception(
                "An update sent from the phone app is still " +
                "running on this PC, so setup did not change " +
                "anything. Wait a few minutes, check the PC in " +
                "the app, then run setup again if needed.");
        }

        // ---------- installer guard (watchdog race) ----------
        // While this installer stops/replaces/starts the
        // service, the watchdog task must not act: with a
        // pending-update marker present it could copy the old
        // backup exe over the freshly installed one. So,
        // BEFORE the service is stopped: disable the watchdog
        // tasks, delete the pending marker (this install puts
        // a known version in place), and create our own
        // update.lock so the agent/watchdog treat the exe as
        // owned. EndInstallGuard always runs (finally): it
        // removes only our lock, re-enables the watchdog, and
        // if setup did not finish it restarts the existing
        // agent and verifies the port - a failed installer
        // must never leave the PC with the service stopped
        // (reported 2027-01-01).
        private static readonly string[] WatchdogTasks = {
            "LabControlAgentWatchdog",
            "LabControlAgentWatchdogBoot"
        };

        private bool WatchdogTaskExists(string name)
        {
            return Run("schtasks.exe",
                "/query /tn " + name, false, 30000) == 0;
        }

        private void SetWatchdogTasks(bool enabled)
        {
            foreach (string name in WatchdogTasks)
            {
                try
                {
                    if (!WatchdogTaskExists(name)) continue;
                    int code = Run("schtasks.exe",
                        "/change /tn " + name +
                        (enabled ? " /enable" : " /disable"),
                        false, 30000);
                    if (code != 0)
                        Log("WARNING: could not " +
                            (enabled ? "enable" : "disable") +
                            " watchdog task " + name + ".");
                }
                catch { }
            }
        }

        private void DeleteWatchdogTasks()
        {
            foreach (string name in WatchdogTasks)
            {
                try
                {
                    if (!WatchdogTaskExists(name)) continue;
                    Run("schtasks.exe",
                        "/delete /tn " + name + " /f",
                        false, 30000);
                }
                catch { }
            }
        }

        private string UpdateLockPath()
        {
            return Path.Combine(Dir, "update.lock");
        }

        private void BeginInstallGuard(bool deleteMarker)
        {
            Directory.CreateDirectory(Dir);
            if (!ProtectFolder())
                throw new Exception(
                    "Could not lock down " + Dir +
                    " (SYSTEM + Administrators only), so setup " +
                    "did not change anything.");
            SetWatchdogTasks(false);
            if (deleteMarker)
                DeleteDirFile(Path.Combine(Dir,
                    "update-pending.txt"));
            string written = WriteDirText(UpdateLockPath(),
                DateTime.UtcNow.ToString(
                    "yyyy-MM-dd HH:mm:ss") +
                " UTC installer" + Environment.NewLine);
            if (!string.Equals(written, UpdateLockPath(),
                    StringComparison.OrdinalIgnoreCase))
            {
                DeleteDirFile(written);
                SetWatchdogTasks(true);
                throw new Exception(
                    "Could not create the update lock in " + Dir +
                    ", so setup did not change anything.");
            }
            ProtectFile(UpdateLockPath());
        }

        // Keep our lock fresh during a long install so the
        // watchdog/agent never treat it as abandoned.
        private void TouchUpdateLock()
        {
            try
            {
                string lockPath = UpdateLockPath();
                if (File.Exists(lockPath) &&
                    File.ReadAllText(lockPath)
                        .IndexOf("installer") >= 0)
                    File.SetLastWriteTimeUtc(lockPath,
                        DateTime.UtcNow);
            }
            catch { }
        }

        private void RemoveOwnUpdateLock()
        {
            try
            {
                string lockPath = UpdateLockPath();
                if (File.Exists(lockPath) &&
                    File.ReadAllText(lockPath)
                        .IndexOf("installer") >= 0)
                    DeleteDirFile(lockPath);
            }
            catch { }
        }

        private void EndInstallGuard(bool completed,
            bool reenableWatchdog, bool restartOnFailure)
        {
            try
            {
                if (!completed && restartOnFailure)
                    TryRestartExistingService();
            }
            catch { }
            RemoveOwnUpdateLock();
            if (reenableWatchdog) SetWatchdogTasks(true);
        }

        // After a failed install/save, put the PC back the way
        // it was: service running and port answering. Recreates
        // the service if setup died between delete and create.
        private void TryRestartExistingService()
        {
            if (!File.Exists(ExePath)) return;
            string state = ServiceState();
            if (state == "RUNNING" && PortListening()) return;
            Log("Setup did not finish - restarting the existing " +
                "Lab Control agent so this PC keeps answering...");
            if (state.Length == 0 && File.Exists(ConfigPath))
            {
                Run("sc.exe",
                    "create LabControl binPath= \"\"" + ExePath +
                    "\"\" start= auto obj= LocalSystem " +
                    "DisplayName= \"Lab Control Agent\"", false);
                Run("sc.exe", "failure LabControl reset= 86400 " +
                    "actions= restart/5000/restart/5000/restart/5000",
                    false);
                Run("sc.exe", "failureflag LabControl 1", false);
            }
            FreePort();
            Run("sc.exe", "start LabControl", false);
            bool running = WaitService("RUNNING", 20);
            bool listening = false;
            for (int i = 0; i < 20 && running; i++)
            {
                if (PortListening()) { listening = true; break; }
                Thread.Sleep(1000);
            }
            if (running && listening)
                Log("The previous agent is running again and " +
                    "port 8765 is listening. This PC should " +
                    "answer the app.");
            else
                Log("ERROR: the Lab Control agent could not be " +
                    "restarted automatically. Restart the PC, " +
                    "then check the LabControl service in " +
                    "services.msc (it should be Running), or run " +
                    "this installer again.");
        }

        private string RunCapture(string file, string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(file, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    string output = "";
                    Thread tOut = new Thread(new ThreadStart(delegate
                    {
                        try { output = p.StandardOutput.ReadToEnd(); }
                        catch { }
                    }));
                    Thread tErr = new Thread(new ThreadStart(delegate
                    {
                        try { p.StandardError.ReadToEnd(); }
                        catch { }
                    }));
                    tOut.IsBackground = true;
                    tErr.IsBackground = true;
                    tOut.Start();
                    tErr.Start();
                    if (!p.WaitForExit(30000))
                    {
                        try { p.Kill(); } catch { }
                    }
                    tOut.Join(2000);
                    tErr.Join(2000);
                    return output;
                }
            }
            catch { return ""; }
        }

        private int PowerShell(string script, bool logOutput)
        {
            string tmp = Path.Combine(Path.GetTempPath(),
                "labcontrol-setup-" + Guid.NewGuid().ToString("N") + ".ps1");
            File.WriteAllText(tmp, script, Encoding.UTF8);
            try
            {
                return Run("powershell.exe",
                    "-NoProfile -ExecutionPolicy Bypass -File \"" + tmp + "\"",
                    logOutput);
            }
            finally { try { File.Delete(tmp); } catch { } }
        }

        private string ServiceState()
        {
            string output = RunCapture("sc.exe", "query LabControl");
            if (output.IndexOf("RUNNING") >= 0) return "RUNNING";
            if (output.IndexOf("STOPPED") >= 0) return "STOPPED";
            if (output.IndexOf("START_PENDING") >= 0) return "STARTING";
            return "";
        }

        private bool WaitService(string wanted, int seconds)
        {
            for (int i = 0; i < seconds; i++)
            {
                if (ServiceState() == wanted) return true;
                Thread.Sleep(1000);
            }
            return ServiceState() == wanted;
        }

        private bool PortListening()
        {
            try
            {
                using (TcpClient client = new TcpClient())
                {
                    IAsyncResult r = client.BeginConnect(
                        IPAddress.Loopback, 8765, null, null);
                    bool ok = r.AsyncWaitHandle.WaitOne(1500);
                    if (ok) client.EndConnect(r);
                    return ok && client.Connected;
                }
            }
            catch { return false; }
        }

        // ---------- install steps (same work install.bat used to do) ----------

        private void RemoveOldService(string name)
        {
            string qc = RunCapture("sc.exe", "qc " + name);
            if (qc.Length == 0) return;
            if (qc.IndexOf(name, StringComparison.OrdinalIgnoreCase) < 0)
            {
                Log("Found a service named " + name +
                    " but its path is not ours - leaving it alone.");
                return;
            }
            Log("Removing old " + name + " service...");
            Run("sc.exe", "config " + name + " start= disabled", false);
            Run("sc.exe", "failure " + name + " reset= 0 actions= \"\"", false);
            Run("sc.exe", "failureflag " + name + " 0", false);
            Run("sc.exe", "stop " + name, false);
            WaitServiceGone(name, 10);
            Run("taskkill.exe", "/F /IM " + name + "Agent.exe", false);
            Run("sc.exe", "delete " + name, false);
            WaitServiceGone(name, 10);
        }

        private void WaitServiceGone(string name, int seconds)
        {
            for (int i = 0; i < seconds; i++)
            {
                string output = RunCapture("sc.exe", "query " + name);
                // STOPPED is not "gone": a service marked for
                // deletion still queries as STOPPED, and creating
                // it again then fails. Only a missing service
                // counts.
                if (output.IndexOf("1060") >= 0 ||
                    output.IndexOf("does not exist") >= 0) return;
                Thread.Sleep(1000);
            }
        }

        private void CleanupOld()
        {
            Run("taskkill.exe", "/F /IM LabUnlockAgent.exe", false);
            Run("taskkill.exe", "/F /IM LabManagerAgent.exe", false);
            PowerShell(
                "Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object {" +
                " $t = $_; $hit = $t.TaskName -match 'LabUnlock|LabManager|Lab Unlock|Lab Manager';" +
                " if (-not $hit) { foreach ($a in $t.Actions) {" +
                "  if (($a.Execute + ' ' + $a.Arguments) -match 'LabUnlock|LabManager') { $hit = $true } } }" +
                " $hit } | ForEach-Object {" +
                " Write-Host ('Removing old scheduled task: ' + $_.TaskPath + $_.TaskName);" +
                " Unregister-ScheduledTask -TaskName $_.TaskName -TaskPath $_.TaskPath -Confirm:$false -ErrorAction SilentlyContinue }",
                true);
            PowerShell(
                "Get-NetFirewallRule -ErrorAction SilentlyContinue | Where-Object {" +
                " $_.DisplayName -match 'LabUnlock|LabManager|Lab Unlock|Lab Manager' } |" +
                " ForEach-Object { Write-Host ('Removing old firewall rule: ' + $_.DisplayName);" +
                " Remove-NetFirewallRule -Name $_.Name -ErrorAction SilentlyContinue };" +
                "Get-NetFirewallApplicationFilter -ErrorAction SilentlyContinue | Where-Object {" +
                " $_.Program -match 'LabUnlockAgent|LabManagerAgent' } | ForEach-Object {" +
                " $rule = $_ | Get-NetFirewallRule -ErrorAction SilentlyContinue;" +
                " if ($rule) { Write-Host ('Removing old firewall rule for ' + $_.Program);" +
                " Remove-NetFirewallRule -Name $rule.Name -ErrorAction SilentlyContinue } }",
                true);
            PowerShell(
                "foreach ($key in @('HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Run'," +
                " 'HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\RunOnce'," +
                " 'HKCU:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Run'," +
                " 'HKCU:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\RunOnce')) {" +
                " $props = Get-ItemProperty -Path $key -ErrorAction SilentlyContinue;" +
                " if (-not $props) { continue }" +
                " foreach ($prop in $props.PSObject.Properties) {" +
                "  if ($prop.Name -like 'PS*') { continue }" +
                "  if ([string]$prop.Value -match 'LabUnlock|LabManager') {" +
                "   Write-Host ('Removing old auto-run entry: ' + $key + ' ' + $prop.Name);" +
                "   Remove-ItemProperty -Path $key -Name $prop.Name -ErrorAction SilentlyContinue } } }",
                true);
        }

        private void FreePort()
        {
            PowerShell(
                "$conns = Get-NetTCPConnection -LocalPort 8765 -State Listen -ErrorAction SilentlyContinue;" +
                "foreach ($ownerPid in ($conns | Select-Object -ExpandProperty OwningProcess -Unique)) {" +
                " if ($ownerPid -le 4) { continue }" +
                " $proc = Get-Process -Id $ownerPid -ErrorAction SilentlyContinue;" +
                " if (-not $proc) { continue }" +
                " $path = ''; try { $path = $proc.Path } catch {}" +
                " Write-Host ('Port 8765 is held by ' + $proc.ProcessName + ' (PID ' + $ownerPid + ') ' + $path + ' - closing it so the service can start...');" +
                " Stop-Process -Id $ownerPid -Force -ErrorAction SilentlyContinue }",
                true);
        }

        private string FindCompiler()
        {
            string windir = Environment.GetEnvironmentVariable("WINDIR");
            string[] candidates = new string[]
            {
                Path.Combine(windir,
                    @"Microsoft.NET\Framework64\v4.0.30319\csc.exe"),
                Path.Combine(windir,
                    @"Microsoft.NET\Framework\v4.0.30319\csc.exe")
            };
            foreach (string c in candidates)
                if (File.Exists(c)) return c;
            return null;
        }


        // ---------- latest signed agent from online ----------
        // Install once, never again: setup first checks the project
        // repository for the newest signed agent and installs that, so
        // even an old copy of this installer puts the current agent on
        // the PC. The RSA signature is verified against the same
        // public key the agent itself uses; anything that does not
        // verify is ignored. With no internet, the agent embedded in
        // this installer is used instead. After this one install,
        // every later update arrives from the phone app (red badge
        // on the menu), so this exe never needs to run again.
        private const string UpdateBaseUrl =
            "https://raw.githubusercontent.com/QICF23/Lab-Control/main/";
        private const string UpdatePublicModulus =
            "2sNWGOlRJyR28pUrcwBYcNQEVLtvdhgwKFZ53plGfIZYMNh9fg3/gkM5lK+yZ95rP+IaIhm9ED1X458bfOM9b8myd3FzuG4avvkBNywN87/lG+ekiget4ojqxxdE8oZubiaH7AJO/gXBtnJpXn4h2VSz/N/ZPGa9YT4fa+tcQJtsJAv9bgIyeJhKsnP2Gj1JWOXjFKAeBSXfBLM3uIEJCz/XCqXMA7tK+xo8b+m4uWId6eB8FrGnEdBXYcqqXmMO3rLN2cMNFeDAFnYWOAtNSUYzL0FeEc3Pn/yEAgfkK6GHCCZw4Z3UrhB5rvsMS/ZZpAWsKITEmUmOHsgPf+hDlQ==";
        private const string UpdatePublicExponent = "AQAB";

        private static byte[] DownloadBytes(string url, int maxBytes)
        {
            ServicePointManager.SecurityProtocol =
                (SecurityProtocolType)3072; // TLS 1.2
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = 15000;
            req.ReadWriteTimeout = 15000;
            req.UserAgent = "LabControlSetup";
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream s = resp.GetResponseStream())
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] buf = new byte[16384];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    ms.Write(buf, 0, n);
                    if (ms.Length > maxBytes)
                        throw new Exception("Download too large.");
                }
                return ms.ToArray();
            }
        }

        private static string JsonString(string json, string key)
        {
            string needle = "\"" + key + "\"";
            int i = json.IndexOf(needle);
            if (i < 0) return "";
            i = json.IndexOf(':', i + needle.Length);
            if (i < 0) return "";
            i = json.IndexOf('"', i);
            if (i < 0) return "";
            int j = json.IndexOf('"', i + 1);
            if (j < 0) return "";
            return json.Substring(i + 1, j - i - 1);
        }

        private static int CompareVersions(string a, string b)
        {
            string[] pa = (a ?? "").Split('.');
            string[] pb = (b ?? "").Split('.');
            int n = Math.Max(pa.Length, pb.Length);
            for (int i = 0; i < n; i++)
            {
                int va = 0, vb = 0;
                if (i < pa.Length) int.TryParse(pa[i], out va);
                if (i < pb.Length) int.TryParse(pb[i], out vb);
                if (va != vb) return va < vb ? -1 : 1;
            }
            return 0;
        }

        private static bool VerifySignature(byte[] data, string sigB64)
        {
            try
            {
                byte[] sig = Convert.FromBase64String(
                    sigB64.Replace(" ", "").Replace("\r", "")
                        .Replace("\n", "").Replace("\t", ""));
                using (RSACryptoServiceProvider rsa =
                    new RSACryptoServiceProvider())
                {
                    RSAParameters par = new RSAParameters();
                    par.Modulus = Convert.FromBase64String(
                        UpdatePublicModulus);
                    par.Exponent = Convert.FromBase64String(
                        UpdatePublicExponent);
                    rsa.ImportParameters(par);
                    return rsa.VerifyData(data,
                        CryptoConfig.MapNameToOID("SHA256"), sig);
                }
            }
            catch { return false; }
        }

        // Returns the newest signed agent source, or null to fall back
        // to the embedded one. Sets version to what will be installed.
        private byte[] FetchLatestAgent(out string version)
        {
            version = AgentVersion;
            try
            {
                Log("Checking online for the latest agent...");
                string json = Encoding.UTF8.GetString(DownloadBytes(
                    UpdateBaseUrl + "updates/latest.json", 65536));
                string latest = JsonString(json, "version");
                string source = JsonString(json, "source");
                string signature = JsonString(json, "signature");
                if (latest.Length == 0 ||
                    source != "updates/" + latest +
                        "/LabControlAgent.cs" ||
                    signature != "updates/" + latest +
                        "/LabControlAgent.cs.sig")
                {
                    Log("Online version information was not usable; " +
                        "using the agent built into this installer.");
                    return null;
                }
                if (CompareVersions(latest, AgentVersion) < 0)
                {
                    Log("Online agent " + latest +
                        " is older than this installer; " +
                        "using the built-in agent " + AgentVersion + ".");
                    return null;
                }
                byte[] data = DownloadBytes(UpdateBaseUrl + source,
                    2 * 1024 * 1024);
                string sig = Encoding.UTF8.GetString(DownloadBytes(
                    UpdateBaseUrl + signature, 65536));
                if (!VerifySignature(data, sig))
                {
                    Log("Online agent signature did not verify; " +
                        "using the built-in agent instead.");
                    return null;
                }
                string text = Encoding.UTF8.GetString(data);
                if (text.IndexOf("AgentVersion = \"" + latest +
                        "\"") < 0)
                {
                    Log("Online agent version did not match; " +
                        "using the built-in agent instead.");
                    return null;
                }
                version = latest;
                Log("Latest signed agent " + latest +
                    " downloaded and verified.");
                return data;
            }
            catch
            {
                Log("No internet or download failed; using the agent " +
                    "built into this installer (" + AgentVersion + ").");
                return null;
            }
        }

        private void DoInstall()
        {
            string token, password;
            if (!ReadInputs(false, out token, out password)) return;
            string csc = FindCompiler();
            if (csc == null)
                throw new Exception(".NET Framework compiler not found. " +
                    "Enable .NET Framework 4.x in Windows Features.");

            WaitForUpdateScript();
            // Before anything is stopped: watchdog tasks off,
            // pending marker deleted, our update.lock created.
            // The finally always removes the lock, re-enables
            // the watchdog and, on failure, restarts the
            // existing agent.
            BeginInstallGuard(true);
            bool completed = false;
            try
            {
                DoInstallGuarded(token, password, csc);
                completed = true;
            }
            finally
            {
                EndInstallGuard(completed, true, true);
            }
        }

        private void DoInstallGuarded(string token, string password,
            string csc)
        {
            SetProgress(5);
            Log("Preparing...");
            RemoveOldService("LabUnlock");
            RemoveOldService("LabManager");
            CleanupOld();

            if (ServiceState().Length > 0)
            {
                Log("Stopping existing Lab Control service...");
                Run("sc.exe", "stop LabControl", false);
                WaitService("STOPPED", 10);
            }
            Run("taskkill.exe", "/F /IM LabControlAgent.exe", false);
            FreePort();
            Thread.Sleep(1000);
            SetProgress(20);

            // Extract the embedded agent source and compile it to a
            // temporary exe first, so a failure leaves the old agent
            // untouched.
            string sourcePath = Path.Combine(Dir, "LabControlAgent.cs");
            string installedVersion;
            byte[] onlineAgent = FetchLatestAgent(out installedVersion);
            byte[] sourceBytes = onlineAgent;
            if (sourceBytes == null)
            {
                using (Stream stream = Assembly.GetExecutingAssembly()
                    .GetManifestResourceStream("LabControlAgent.cs"))
                {
                    if (stream == null)
                        throw new Exception(
                            "Embedded agent source is missing.");
                    using (MemoryStream ms = new MemoryStream())
                    {
                        stream.CopyTo(ms);
                        sourceBytes = ms.ToArray();
                    }
                }
            }
            // An older LabControlAgent.cs can refuse a direct
            // write (read-only, SYSTEM owner, deny ACE) even
            // for an elevated administrator - that stopped the
            // service and then failed the whole install
            // (reported 2027-01-01). WriteDirFile prepares the
            // file and falls back to a fresh copy; compile
            // from whichever path was actually written.
            sourcePath = WriteDirFile(sourcePath, sourceBytes);
            ProtectFile(sourcePath);
            TouchUpdateLock();
            string newExe = Path.Combine(Dir, "LabControlAgent.new.exe");
            if (!DeleteDirFile(newExe))
                newExe = Path.Combine(Dir,
                    "LabControlAgent.new-" +
                    Guid.NewGuid().ToString("N").Substring(0, 8) +
                    ".exe");
            Log("Compiling the agent...");
            int code = Run(csc,
                "/nologo /target:exe /out:\"" + newExe + "\"" +
                " /r:System.ServiceProcess.dll /r:System.Security.dll \"" +
                sourcePath + "\"", true);
            if (code != 0)
            {
                Log("Compile failed once - retrying...");
                Run("taskkill.exe", "/F /IM LabControlAgent.exe", false);
                DeleteDirFile(newExe);
                Thread.Sleep(2000);
                code = Run(csc,
                    "/nologo /target:exe /out:\"" + newExe + "\"" +
                    " /r:System.ServiceProcess.dll /r:System.Security.dll \"" +
                    sourcePath + "\"", true);
            }
            if (code != 0)
                throw new Exception("Compile failed. " +
                    "The old agent was left untouched.");
            SetProgress(40);

            Log("Running the agent self-test...");
            string selfTestOutput = RunCapture(newExe,
                "--selftest");
            foreach (string line in selfTestOutput
                    .Replace("\r\n", "\n").Split('\n'))
                if (line.Trim().Length > 0)
                    Log("Self-test: " + line.Trim());
            if (selfTestOutput.IndexOf("SELFTEST OK") < 0)
            {
                DeleteDirFile(newExe);
                string detail = selfTestOutput.Trim();
                if (detail.Length == 0)
                    detail = "no output from the self-test";
                throw new Exception("Self-test failed: " +
                    detail + " The old agent was left " +
                    "untouched and keeps running.");
            }
            SetProgress(50);

            string oldAside = null;
            if (File.Exists(ExePath) && !DeleteDirFile(ExePath))
            {
                // The old exe refuses deletion (read-only / ACL):
                // rename it aside instead so the new exe can
                // still take its place.
                oldAside = Path.Combine(Dir,
                    "LabControlAgent.old-" +
                    Guid.NewGuid().ToString("N").Substring(0, 8) +
                    ".exe");
                PrepareWritable(ExePath);
                File.Move(ExePath, oldAside);
            }
            try
            {
                File.Move(newExe, ExePath);
            }
            catch
            {
                if (oldAside != null && !File.Exists(ExePath))
                {
                    try { File.Move(oldAside, ExePath); }
                    catch { }
                }
                throw;
            }
            if (oldAside != null) DeleteDirFile(oldAside);
            ProtectFile(ExePath);
            Log("Agent " + installedVersion + " installed.");

            WriteConfig(token, password);
            Log("Master password and PIN/password saved (encrypted).");
            SetProgress(60);

            // Allow the service/helper to show the sign-in screen (SAS).
            using (RegistryKey key = Registry.LocalMachine.CreateSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System"))
                key.SetValue("SoftwareSASGeneration", 3,
                    RegistryValueKind.DWord);

            // Firewall: TCP 8765 from the local subnet only.
            string[] oldRules = new string[] { "LabControl", "Lab Control",
                "LabUnlock", "Lab Unlock", "LabManager", "Lab Manager" };
            foreach (string rule in oldRules)
                Run("netsh.exe",
                    "advfirewall firewall delete rule name=\"" + rule + "\"",
                    false);
            code = Run("netsh.exe",
                "advfirewall firewall add rule name=\"Lab Control\" dir=in " +
                "action=allow protocol=TCP localport=8765 " +
                "remoteip=localsubnet profile=any", false);
            Log(code == 0
                ? "Firewall rule OK: TCP 8765 from the local network only."
                : "WARNING: firewall rule could not be added. " +
                  "The phone may not reach this PC.");
            SetProgress(70);

            StoreSelfCopy();
            ProtectFolder();

            // (Re)create the service: auto start, crash recovery.
            if (ServiceState().Length > 0)
            {
                Run("sc.exe", "stop LabControl", false);
                Thread.Sleep(2000);
                Run("sc.exe", "delete LabControl", false);
                WaitServiceGone("LabControl", 10);
            }
            code = Run("sc.exe",
                "create LabControl binPath= \"\\\"" + ExePath +
                "\\\"\" start= auto obj= LocalSystem " +
                "DisplayName= \"Lab Control Agent\"", false);
            if (code != 0)
                throw new Exception("Service creation failed. " +
                    "Restart the PC and run setup again.");
            Run("sc.exe", "description LabControl " +
                "\"Local-network control agent for the training lab " +
                "(Lab Control)\"", false);
            Run("sc.exe", "failure LabControl reset= 86400 " +
                "actions= restart/5000/restart/5000/restart/5000", false);
            Run("sc.exe", "failureflag LabControl 1", false);
            PowerShell(
                "if (-not [System.Diagnostics.EventLog]::SourceExists('LabControlAgent'))" +
                " { New-EventLog -LogName Application -Source LabControlAgent }",
                false);
            SetProgress(80);

            // The pending marker was already deleted and the
            // watchdog disabled before the service was stopped
            // (BeginInstallGuard), so nothing can restore the
            // old backup exe over this install.
            TouchUpdateLock();
            Log("Starting the Lab Control service...");
            FreePort();
            Run("sc.exe", "start LabControl", false);
            bool running = WaitService("RUNNING", 20);
            if (!running)
            {
                Log("Service did not start on the first try - retrying...");
                FreePort();
                Thread.Sleep(2000);
                Run("sc.exe", "start LabControl", false);
                running = WaitService("RUNNING", 20);
            }
            // RUNNING alone is not proof: the phone needs the
            // port answering. Wait for it, restart once if the
            // service is up but silent, and only then succeed.
            bool listening = false;
            for (int i = 0; i < 30 && running; i++)
            {
                if (PortListening()) { listening = true; break; }
                Thread.Sleep(1000);
            }
            if (running && !listening)
            {
                Log("Service is running but port 8765 is not " +
                    "answering yet - restarting the service once...");
                Run("sc.exe", "stop LabControl", false);
                WaitService("STOPPED", 15);
                Run("taskkill.exe", "/F /IM LabControlAgent.exe",
                    false);
                Thread.Sleep(1000);
                FreePort();
                Run("sc.exe", "start LabControl", false);
                running = WaitService("RUNNING", 20);
                for (int i = 0; i < 30 && running; i++)
                {
                    if (PortListening()) { listening = true; break; }
                    Thread.Sleep(1000);
                }
            }
            if (!running || !listening)
            {
                ShowFailureDiagnostics();
                throw new Exception("The Lab Control service did not start. " +
                    "See the details in the log box, then restart the PC " +
                    "and run setup again.");
            }
            Thread.Sleep(1000);
            // Final pass over the whole tree: agent.log and
            // anything else created while starting are covered.
            ProtectFolder();
            Log("Service is RUNNING and port 8765 is listening. " +
                "This PC is ready.");
            SetProgress(90);

            EnableWakeOnLan();
            SetProgress(100);

            string ips = LocalIPv4Addresses();
            Log("This PC's IP address(es): " + ips);
            ShowMessage("Done. This PC is ready.\n\n" +
                "You never need to run this installer again: every " +
                "later update arrives from the phone app; a red badge " +
                "on the menu shows when one is available.\n\n" +
                "On the phone (same Wi-Fi) open the Lab Control app, " +
                "enter the same Master password, then tap Discover to add this PC." +
                (ips.Length > 0 ? "\n\nThis PC: " + ips : ""),
                MessageBoxIcon.Information);
        }

        private void ShowFailureDiagnostics()
        {
            Log("--- Who is holding port 8765 now? ---");
            PowerShell(
                "$conns = Get-NetTCPConnection -LocalPort 8765 -State Listen -ErrorAction SilentlyContinue;" +
                "if (-not $conns) { Write-Host 'Nobody is listening on port 8765.' }" +
                "foreach ($c in $conns) { $ownerPid = $c.OwningProcess;" +
                " $proc = Get-Process -Id $ownerPid -ErrorAction SilentlyContinue;" +
                " $path = ''; try { $path = $proc.Path } catch {}" +
                " Write-Host ('Port 8765 held by ' + $proc.ProcessName + ' (PID ' + $ownerPid + ') ' + $path) }",
                true);
            string logPath = Path.Combine(Dir, "agent.log");
            if (File.Exists(logPath))
            {
                Log("--- Last lines of the agent log ---");
                string[] lines = File.ReadAllLines(logPath);
                for (int i = Math.Max(0, lines.Length - 15);
                     i < lines.Length; i++)
                    Log(lines[i]);
            }
        }

        private void EnableWakeOnLan()
        {
            Log("Enabling Wake-on-LAN settings...");
            try
            {
                using (RegistryKey key = Registry.LocalMachine.CreateSubKey(
                    @"SYSTEM\CurrentControlSet\Control\Session Manager\Power"))
                    key.SetValue("HiberbootEnabled", 0,
                        RegistryValueKind.DWord);
            }
            catch { Log("WARNING: could not turn off Fast Startup."); }
            Run("powercfg.exe", "/hibernate off", false);
            PowerShell(
                "Get-NetAdapter -Physical | ForEach-Object { $n = $_.Name;" +
                " foreach ($p in @('Wake on Magic Packet','Wake on pattern match','Wake on Magic Packet from power off state')) {" +
                "  try { Set-NetAdapterAdvancedProperty -Name $n -DisplayName $p -DisplayValue 'Enabled' -ErrorAction Stop } catch {} }" +
                " try { Disable-NetAdapterPowerManagement -Name $n -ErrorAction Stop } catch {} }",
                false);
            PowerShell(
                "Get-CimInstance Win32_NetworkAdapter -Filter 'PhysicalAdapter=True' | ForEach-Object {" +
                " $id = $_.PNPDeviceID;" +
                " Get-CimInstance -Namespace root\\wmi -ClassName MSPower_DeviceWakeEnable -ErrorAction SilentlyContinue |" +
                "  Where-Object { $_.InstanceName -like ('*' + $id + '*') } |" +
                "  ForEach-Object { $_ | Set-CimInstance -Property @{Enable=$true} -ErrorAction SilentlyContinue } }",
                false);
            Log("Wake-on-LAN settings done. If the PC still does not " +
                "wake, enable Wake on LAN in the BIOS setup and keep " +
                "the LAN cable plugged in.");
        }

        // This PC's own IP and MAC, shown separately in the
        // header, each with its own copy icon. The active
        // LAN/Wi-Fi adapter wins (gateway first, Ethernet
        // before Wi-Fi).
        private static void NetworkInfo(out string ip, out string mac)
        {
            ip = "";
            mac = "";
            int bestScore = -1;
            try
            {
                foreach (NetworkInterface nic in
                    NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus !=
                        OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType ==
                        NetworkInterfaceType.Loopback ||
                        nic.NetworkInterfaceType ==
                        NetworkInterfaceType.Tunnel) continue;
                    IPInterfaceProperties props =
                        nic.GetIPProperties();
                    string addr = null;
                    foreach (UnicastIPAddressInformation a in
                        props.UnicastAddresses)
                    {
                        if (a.Address.AddressFamily ==
                            AddressFamily.InterNetwork)
                        {
                            addr = a.Address.ToString();
                            break;
                        }
                    }
                    if (addr == null) continue;
                    int score = 0;
                    if (props.GatewayAddresses.Count > 0) score += 4;
                    if (nic.NetworkInterfaceType ==
                        NetworkInterfaceType.Ethernet) score += 2;
                    else if (nic.NetworkInterfaceType ==
                        NetworkInterfaceType.Wireless80211) score += 1;
                    if (score <= bestScore) continue;
                    byte[] bytes = nic.GetPhysicalAddress()
                        .GetAddressBytes();
                    StringBuilder sb = new StringBuilder();
                    for (int i = 0; i < bytes.Length; i++)
                    {
                        if (i > 0) sb.Append(':');
                        sb.Append(bytes[i].ToString("X2"));
                    }
                    bestScore = score;
                    ip = addr;
                    mac = sb.ToString();
                }
            }
            catch { }
        }

        private string LocalIPv4Addresses()
        {
            StringBuilder sb = new StringBuilder();
            try
            {
                foreach (IPAddress ip in Dns.GetHostAddresses(
                    Dns.GetHostName()))
                {
                    if (ip.AddressFamily == AddressFamily.InterNetwork)
                    {
                        if (sb.Length > 0) sb.Append(", ");
                        sb.Append(ip.ToString());
                    }
                }
            }
            catch { }
            return sb.ToString();
        }

        private void DoSaveChanges()
        {
            WaitForUpdateScript();
            string token, password;
            if (!ReadInputs(false, out token, out password)) return;
            if (token.Length == 0 && password.Length == 0)
            {
                ShowMessage("Nothing to save. Type a new Master password or a new " +
                    "PIN/password first.", MessageBoxIcon.Information);
                return;
            }
            // Same watchdog guard as install, but the pending
            // marker stays: the exe is not changing, so a
            // pending update still has to prove itself.
            BeginInstallGuard(false);
            bool completed = false;
            try
            {
                DoSaveChangesGuarded(token, password);
                completed = true;
            }
            finally
            {
                EndInstallGuard(completed, true, true);
            }
        }

        private void DoSaveChangesGuarded(string token,
            string password)
        {
            WriteConfig(token, password);
            StoreSelfCopy();
            ProtectFolder();
            Log("Saved. Restarting the service...");
            SetProgress(50);
            Run("sc.exe", "stop LabControl", false);
            WaitService("STOPPED", 10);
            FreePort();
            TouchUpdateLock();
            Run("sc.exe", "start LabControl", false);
            bool running = WaitService("RUNNING", 15);
            if (!running || !PortListening())
            {
                // Never leave the PC with the service stopped
                // after a save: retry the restart and verify
                // the port before reporting.
                TryRestartExistingService();
                running = ServiceState() == "RUNNING" &&
                    PortListening();
            }
            SetProgress(100);
            Log(running
                ? "Service restarted with the new settings."
                : "WARNING: service did not restart. Press Setup again.");
            ShowMessage(running
                ? "Saved. Remember to use the same Master password in the phone app."
                : "Saved, but the service did not restart. " +
                  "Press Setup again.",
                running ? MessageBoxIcon.Information
                        : MessageBoxIcon.Warning);
        }

        private void DoUninstall()
        {
            WaitForUpdateScript();
            // Watchdog off + marker deleted first, or it could
            // restore/start the agent again after uninstall.
            BeginInstallGuard(true);
            bool completed = false;
            try
            {
                DoUninstallGuarded();
                completed = true;
            }
            finally
            {
                EndInstallGuard(completed, false, false);
                DeleteWatchdogTasks();
            }
        }

        private void DoUninstallGuarded()
        {
            Log("Removing the Lab Control agent...");
            SetProgress(20);
            Run("sc.exe", "stop LabControl", false);
            WaitService("STOPPED", 10);
            Run("taskkill.exe", "/F /IM LabControlAgent.exe", false);
            Run("sc.exe", "delete LabControl", false);
            WaitServiceGone("LabControl", 10);
            SetProgress(50);
            Run("netsh.exe",
                "advfirewall firewall delete rule name=\"Lab Control\"",
                false);
            Run("netsh.exe",
                "advfirewall firewall delete rule name=\"LabControl\"",
                false);
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System",
                    true))
                    if (key != null)
                        key.DeleteValue("SoftwareSASGeneration", false);
            }
            catch { }
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Policies\Microsoft\Windows\CredUI", true))
                    if (key != null)
                        key.DeleteValue("DisablePasswordReveal", false);
            }
            catch { }
            SetProgress(100);
            Log("Service, firewall rule and SAS setting removed. " +
                "Settings in " + Dir + " were kept.");
            ShowMessage("Lab Control has been removed from this PC.\n" +
                "Your Master password and PIN/password settings were kept, so " +
                "installing again later is easy.",
                MessageBoxIcon.Information);
        }
    }
}
