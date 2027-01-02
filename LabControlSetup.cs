// Lab Control PC Setup - single-file installer.
// Embeds LabControlAgent.cs as a resource, compiles it on the PC with
// the built-in .NET Framework compiler, and installs it as the
// LabControl Windows service. Run it, enter the Master password and this PC's
// sign-in PIN/password, and press Install. Nothing else to unzip.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Lab Control PC Setup")]
[assembly: AssemblyProduct("Lab Control")]
[assembly: AssemblyVersion("7.4.2.0")]
[assembly: AssemblyFileVersion("7.4.2.0")]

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

    // Custom anti-aliased rounded button so borders/strokes follow the exact
    // rounded corners with no square clipping, and hover/press text colors
    // always remain crisp and readable.
    internal class RoundedButton : Button
    {
        public int CornerRadius = 8;
        public Color NormalBackColor = Color.FromArgb(74, 111, 165);
        public Color HoverBackColor = Color.FromArgb(58, 92, 142);
        public Color PressedBackColor = Color.FromArgb(44, 72, 114);
        public Color DisabledBackColor = Color.FromArgb(203, 213, 225);
        public Color NormalBorderColor = Color.FromArgb(74, 111, 165);
        public Color HoverBorderColor = Color.FromArgb(58, 92, 142);
        public Color DisabledBorderColor = Color.FromArgb(203, 213, 225);
        public Color DisabledForeColor = Color.FromArgb(148, 163, 184);
        public bool DrawBorder = true;
        public bool UseCustomParentFill;
        public Color CustomParentFill = Color.FromArgb(42, 69, 108);

        private bool isHovered;
        private bool isPressed;

        public RoundedButton()
        {
            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.SupportsTransparentBackColor,
                true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            isHovered = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            isHovered = false;
            isPressed = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs mevent)
        {
            if (mevent.Button == MouseButtons.Left)
            {
                isPressed = true;
                Invalidate();
            }
            base.OnMouseDown(mevent);
        }

        protected override void OnMouseUp(MouseEventArgs mevent)
        {
            if (isPressed)
            {
                isPressed = false;
                Invalidate();
            }
            base.OnMouseUp(mevent);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            if (!Enabled)
            {
                isHovered = false;
                isPressed = false;
            }
            Invalidate();
            base.OnEnabledChanged(e);
        }

        // Nearest parent with a solid colour (transparent panels are skipped).
        private static Color OpaqueParentColor(Control c)
        {
            Control p = c.Parent;
            while (p != null && p.BackColor.A < 255) p = p.Parent;
            return p != null ? p.BackColor : SystemColors.Control;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(UseCustomParentFill ? CustomParentFill : OpaqueParentColor(this));

            Color fill = !Enabled ? DisabledBackColor
                : isPressed ? PressedBackColor
                : isHovered ? HoverBackColor
                : NormalBackColor;

            Color border = !Enabled ? DisabledBorderColor
                : isHovered ? HoverBorderColor
                : NormalBorderColor;

            Color textCol = Enabled ? ForeColor : DisabledForeColor;

            // Fill parent gradient edge cleanly for header buttons by painting a 1px inset path
            RectangleF rect = new RectangleF(0.75f, 0.75f, Width - 1.5f, Height - 1.5f);
            if (rect.Width <= 1f || rect.Height <= 1f) return;

            float rad = CornerRadius;
            float maxRad = Math.Min(rect.Width, rect.Height) / 2f;
            if (rad > maxRad) rad = maxRad;
            if (rad < 1f) rad = 1f;
            float d = rad * 2f;

            using (System.Drawing.Drawing2D.GraphicsPath path =
                new System.Drawing.Drawing2D.GraphicsPath())
            {
                path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
                path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
                path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
                path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
                path.CloseFigure();

                using (SolidBrush br = new SolidBrush(fill))
                    g.FillPath(br, path);

                if (DrawBorder)
                {
                    using (Pen pen = new Pen(border, 1.25f))
                        g.DrawPath(pen, path);
                }
            }

            Rectangle textRect = new Rectangle(4, 0, Math.Max(1, Width - 8), Height);
            TextRenderer.DrawText(
                g, Text, Font, textRect, textCol,
                TextFormatFlags.HorizontalCenter |
                TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine |
                TextFormatFlags.EndEllipsis);
        }

    }

    // Rounded shapes are painted with anti-aliasing. GDI Region clipping is
    // not smooth (jagged edges) and cut the tops of the pills, so no control
    // in this installer uses a Region any more. A transparent BackColor lets
    // the parent paint behind the corners, so the corners are never squared.
    internal static class RoundedShape
    {
        internal static void Paint(Graphics g, Rectangle bounds, int radius,
            Color fill, Color border, float borderWidth)
        {
            if (bounds.Width < 2 || bounds.Height < 2) return;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            RectangleF r = new RectangleF(
                bounds.X + borderWidth / 2f, bounds.Y + borderWidth / 2f,
                bounds.Width - borderWidth, bounds.Height - borderWidth);
            float rad = Math.Min(radius, Math.Min(r.Width, r.Height) / 2f);
            if (rad < 1f) rad = 1f;
            using (System.Drawing.Drawing2D.GraphicsPath path = Outline(r, rad))
            {
                if (fill.A > 0)
                    using (SolidBrush brush = new SolidBrush(fill))
                        g.FillPath(brush, path);
                if (border.A > 0)
                    using (Pen pen = new Pen(border, borderWidth))
                        g.DrawPath(pen, path);
            }
        }

        internal static System.Drawing.Drawing2D.GraphicsPath Outline(RectangleF r, float rad)
        {
            float d = rad * 2f;
            System.Drawing.Drawing2D.GraphicsPath p = new System.Drawing.Drawing2D.GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180f, 90f);
            p.AddArc(r.Right - d, r.Y, d, d, 270f, 90f);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0f, 90f);
            p.AddArc(r.X, r.Bottom - d, d, d, 90f, 90f);
            p.CloseFigure();
            return p;
        }
    }

    // Anti-aliased rounded panel. Used for cards, the status pill and input
    // frames. Children with a transparent BackColor sit on top of it.
    internal class RoundedPanel : Panel
    {
        public int CornerRadius = 10;
        public Color FillColor = Color.White;
        public Color BorderColor = Color.Transparent;
        public float BorderWidth = 1f;
        public bool DrawBorder;

        public RoundedPanel()
        {
            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.SupportsTransparentBackColor,
                true);
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            RoundedShape.Paint(e.Graphics, ClientRectangle, CornerRadius,
                FillColor, DrawBorder ? BorderColor : Color.Transparent,
                BorderWidth);
            base.OnPaint(e);
        }
    }

    // Anti-aliased rounded label (version pill, update badge). The text is
    // drawn by the normal Label painting on top of the rounded fill.
    internal class RoundedLabel : Label
    {
        public int CornerRadius = 10;
        public Color FillColor = Color.Transparent;

        public RoundedLabel()
        {
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            RoundedShape.Paint(e.Graphics, ClientRectangle, CornerRadius,
                FillColor, Color.Transparent, 1f);
            base.OnPaint(e);
        }
    }

    internal class SetupForm : Form
    {
        internal const string AgentVersion = "7.4.2";
        private const string Dir = @"C:\ProgramData\LabControl";
        private static readonly string ExePath =
            Path.Combine(Dir, "LabControlAgent.exe");
        private static readonly string ConfigPath =
            Path.Combine(Dir, "config.txt");

        // Brand palette (#4A6FA5 steel blue)
        private static readonly Color BrandBlue = Color.FromArgb(74, 111, 165);
        private static readonly Color BrandBlueDark = Color.FromArgb(37, 62, 99);
        private static readonly Color PageBg = Color.FromArgb(241, 245, 249);
        private static readonly Color CardBg = Color.White;
        private static readonly Color CardBorder = Color.FromArgb(226, 232, 240);
        private static readonly Color InputBorder = Color.FromArgb(203, 213, 225);
        private static readonly Color TextPrimary = Color.FromArgb(15, 23, 42);
        private static readonly Color TextSecondary = Color.FromArgb(71, 85, 105);
        private static readonly Color TextMuted = Color.FromArgb(100, 116, 139);
        private static readonly Color DangerBg = Color.FromArgb(254, 242, 242);
        private static readonly Color DangerText = Color.FromArgb(185, 28, 28);
        private static readonly Color DangerBorder = Color.FromArgb(252, 165, 165);

        private Panel header;
        private PictureBox logoBox;
        private Label titleLabel;
        private Label subLabel;
        private RoundedLabel versionPill;
        private RoundedPanel statusPill;
        private Label statusDotLabel;
        private Label statusLabel;
        private RoundedLabel updateBadge;
        private RoundedButton headerUpdateButton;

        private Panel infoCard;
        private Label pcNameLabel;
        private Button copyPcButton;
        private Label ipLabel;
        private Button copyIpButton;
        private Label macLabel;
        private Button copyMacButton;

        private Panel securityCard;
        private PictureBox lockIconBox;
        private Label secTitleLabel;
        private Label masterLabel;
        private Panel passphraseWrap;
        private TextBox passphraseBox;
        private Label masterHelperLabel;
        private Label pinLabel;
        private Panel passwordWrap;
        private TextBox passwordBox;
        private Label confirmLabel;
        private Panel confirmWrap;
        private TextBox confirmBox;

        private Panel buttonRow;
        private RoundedButton installButton;
        private RoundedButton saveButton;
        private RoundedButton uninstallButton;
        private bool installedNow;

        private LinkLabel detailsLink;
        private ProgressBar progress;
        private TextBox logBox;

        private string latestOnlineVersion = "";
        private string latestInstallerVersion = "";
        private bool bangla;
        private LinkLabel langLink;
        private string ipValue = "";
        private string macValue = "";
        private ToolTip toolTip;
        private readonly List<Button> eyeButtons = new List<Button>();
        private readonly List<Panel> roundedControls = new List<Panel>();
        private bool busy;
        private bool detailsExpanded;

        public SetupForm()
        {
            Text = "Lab Control PC Setup";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            Font = new Font("Segoe UI", 9.5f);
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = PageBg;
            DoubleBuffered = true;
            ClientSize = new Size(640, 520);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { }
            toolTip = new ToolTip();

            // ---------- Header (#4A6FA5 gradient) ----------
            header = new Panel();
            header.Location = new Point(0, 0);
            header.Size = new Size(640, 102);
            header.Paint += delegate(object sender, PaintEventArgs e)
            {
                if (header.ClientRectangle.Width <= 0 || header.ClientRectangle.Height <= 0)
                    return;
                using (System.Drawing.Drawing2D.LinearGradientBrush b =
                    new System.Drawing.Drawing2D.LinearGradientBrush(
                        header.ClientRectangle,
                        BrandBlue,
                        BrandBlueDark,
                        System.Drawing.Drawing2D.LinearGradientMode.Horizontal))
                {
                    e.Graphics.FillRectangle(b, header.ClientRectangle);
                }
                using (Pen bottomLine = new Pen(Color.FromArgb(30, 51, 84), 1f))
                {
                    e.Graphics.DrawLine(bottomLine, 0, header.Height - 1, header.Width, header.Height - 1);
                }
            };
            Controls.Add(header);

            logoBox = new PictureBox();
            logoBox.Image = MonitorIcon(); // Exact embedded Lab Control icon-512.png
            logoBox.SizeMode = PictureBoxSizeMode.Zoom;
            logoBox.Size = new Size(48, 48);
            logoBox.BackColor = Color.Transparent;
            header.Controls.Add(logoBox);

            titleLabel = new Label();
            titleLabel.Text = "Lab Control";
            titleLabel.Font = new Font("Segoe UI", 20f, FontStyle.Bold);
            titleLabel.ForeColor = Color.White;
            titleLabel.BackColor = Color.Transparent;
            titleLabel.AutoSize = true;
            header.Controls.Add(titleLabel);

            subLabel = new Label();
            subLabel.Text = "PC Setup";
            subLabel.Font = new Font("Segoe UI", 10.5f, FontStyle.Regular);
            subLabel.ForeColor = Color.FromArgb(219, 232, 248);
            subLabel.BackColor = Color.Transparent;
            subLabel.AutoSize = true;
            header.Controls.Add(subLabel);

            versionPill = new RoundedLabel();
            versionPill.Text = "Agent " + AgentVersion;
            versionPill.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            versionPill.ForeColor = Color.White;
            versionPill.FillColor = Color.FromArgb(95, 130, 178);
            versionPill.CornerRadius = 10;
            versionPill.AutoSize = true;
            versionPill.Padding = new Padding(8, 3, 8, 3);
            header.Controls.Add(versionPill);

            // Agent Running / Stopped status pill right inside the header
            statusPill = new RoundedPanel();
            statusPill.FillColor = Color.FromArgb(32, 54, 86);
            statusPill.BorderColor = Color.FromArgb(115, 146, 189);
            statusPill.DrawBorder = true;
            statusPill.CornerRadius = 14;
            statusPill.Height = 28;
            statusPill.Width = 156;
            statusPill.Resize += delegate { RoundControl(statusPill, 14); };
            header.Controls.Add(statusPill);

            statusDotLabel = new Label();
            statusDotLabel.Text = "\u25CF";
            statusDotLabel.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            statusDotLabel.ForeColor = Color.FromArgb(251, 191, 36);
            statusDotLabel.BackColor = Color.Transparent;
            statusDotLabel.AutoSize = true;
            statusPill.Controls.Add(statusDotLabel);

            statusLabel = new Label();
            statusLabel.Text = "Checking...";
            statusLabel.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            statusLabel.ForeColor = Color.White;
            statusLabel.BackColor = Color.Transparent;
            statusLabel.AutoSize = true;
            statusPill.Controls.Add(statusLabel);

            updateBadge = new RoundedLabel();
            updateBadge.Font = new Font("Segoe UI", 8f, FontStyle.Bold);
            updateBadge.ForeColor = Color.White;
            updateBadge.FillColor = Color.FromArgb(220, 38, 38);
            updateBadge.CornerRadius = 9;
            updateBadge.AutoSize = true;
            updateBadge.Padding = new Padding(7, 2, 7, 2);
            updateBadge.Visible = false;
            header.Controls.Add(updateBadge);

            headerUpdateButton = new RoundedButton();
            headerUpdateButton.Text = "Update";
            headerUpdateButton.CornerRadius = 6;
            headerUpdateButton.NormalBackColor = Color.FromArgb(220, 38, 38);
            headerUpdateButton.HoverBackColor = Color.FromArgb(185, 28, 28);
            headerUpdateButton.PressedBackColor = Color.FromArgb(153, 27, 27);
            headerUpdateButton.NormalBorderColor = Color.FromArgb(248, 113, 113);
            headerUpdateButton.HoverBorderColor = Color.FromArgb(252, 165, 165);
            headerUpdateButton.UseCustomParentFill = true;
            headerUpdateButton.CustomParentFill = Color.FromArgb(41, 68, 107);
            headerUpdateButton.ForeColor = Color.White;
            headerUpdateButton.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            headerUpdateButton.Size = new Size(74, 26);
            headerUpdateButton.Visible = false;
            headerUpdateButton.Click += delegate { RunAsync(DoHeaderUpdate); };
            header.Controls.Add(headerUpdateButton);

            // ---------- PC Info Card (single clean row) ----------
            infoCard = Card();
            Controls.Add(infoCard);

            pcNameLabel = InfoLabel(infoCard, "PC: " + Environment.MachineName, true);
            copyPcButton = IconButton(CopyIcon(), "Copy PC name");
            copyPcButton.Size = new Size(22, 22);
            copyPcButton.Click += delegate { CopyText(Environment.MachineName); };
            infoCard.Controls.Add(copyPcButton);

            ipLabel = InfoLabel(infoCard, "IP: -", false);
            copyIpButton = IconButton(CopyIcon(), "Copy IP address");
            copyIpButton.Size = new Size(22, 22);
            copyIpButton.Click += delegate { CopyText(ipValue); };
            infoCard.Controls.Add(copyIpButton);

            macLabel = InfoLabel(infoCard, "MAC: -", false);
            copyMacButton = IconButton(CopyIcon(), "Copy MAC address");
            copyMacButton.Size = new Size(22, 22);
            copyMacButton.Click += delegate { CopyText(macValue); };
            infoCard.Controls.Add(copyMacButton);

            // ---------- Security & Sign-in Card ----------
            securityCard = Card();
            Controls.Add(securityCard);

            lockIconBox = new PictureBox();
            lockIconBox.Image = LockIcon();
            lockIconBox.SizeMode = PictureBoxSizeMode.Zoom;
            lockIconBox.Size = new Size(18, 18);
            lockIconBox.BackColor = Color.Transparent;
            securityCard.Controls.Add(lockIconBox);

            secTitleLabel = new Label();
            secTitleLabel.Text = "Security & Sign-in";
            secTitleLabel.Font = new Font("Segoe UI", 11.5f, FontStyle.Bold);
            secTitleLabel.ForeColor = TextPrimary;
            secTitleLabel.BackColor = Color.Transparent;
            secTitleLabel.AutoSize = true;
            securityCard.Controls.Add(secTitleLabel);

            masterLabel = CardLabel(securityCard, "Master password");
            passphraseWrap = CreatePasswordField(securityCard, out passphraseBox);

            masterHelperLabel = new Label();
            masterHelperLabel.Text = "Same on every PC and the phone app (min. 10 characters)";
            masterHelperLabel.Font = new Font("Segoe UI", 8.5f);
            masterHelperLabel.ForeColor = TextMuted;
            masterHelperLabel.BackColor = Color.Transparent;
            masterHelperLabel.AutoSize = true;
            securityCard.Controls.Add(masterHelperLabel);

            pinLabel = CardLabel(securityCard, "This PC's sign-in PIN / password");
            passwordWrap = CreatePasswordField(securityCard, out passwordBox);

            confirmLabel = CardLabel(securityCard, "Confirm PIN / password");
            confirmWrap = CreatePasswordField(securityCard, out confirmBox);

            // ---------- Action Buttons Row ----------
            buttonRow = new Panel();
            buttonRow.BackColor = Color.Transparent;
            Controls.Add(buttonRow);

            // The three action buttons share one size and one style.
            installButton = CreateStyledButton(
                "Install",
                Color.White,
                Color.FromArgb(241, 245, 249),
                Color.FromArgb(226, 232, 240),
                TextPrimary,
                InputBorder,
                Color.FromArgb(148, 163, 184),
                false);
            installButton.Click += delegate
            {
                // Setup again on an installed PC needs the sign-in PIN/password.
                if (installedNow && !VerifySignInSecret()) return;
                RunAsync(DoInstall);
            };
            buttonRow.Controls.Add(installButton);

            saveButton = CreateStyledButton(
                "Save changes",
                Color.White,
                Color.FromArgb(241, 245, 249),
                Color.FromArgb(226, 232, 240),
                TextPrimary,
                InputBorder,
                Color.FromArgb(148, 163, 184),
                false);
            saveButton.Click += delegate { if (VerifySignInSecret()) RunAsync(DoSaveChanges); };
            buttonRow.Controls.Add(saveButton);

            uninstallButton = CreateStyledButton(
                "Uninstall",
                Color.White,
                Color.FromArgb(241, 245, 249),
                Color.FromArgb(226, 232, 240),
                TextPrimary,
                InputBorder,
                Color.FromArgb(148, 163, 184),
                false);
            uninstallButton.Click += delegate
            {
                if (!VerifySignInSecret()) return;
                DialogResult r = MessageBox.Show(
                    L("Remove the Lab Control agent from this PC?\nSaved settings are kept, so installing again later is easy.",
                        "এই PC থেকে Lab Control agent সরাবেন?\nসংরক্ষিত সেটিং থাকবে, তাই পরে আবার ইনস্টল সহজ।"),
                    "Lab Control PC Setup",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r == DialogResult.Yes) RunAsync(DoUninstall);
            };
            buttonRow.Controls.Add(uninstallButton);

            // ---------- Collapsible Footer (details & logs) ----------
            detailsLink = new LinkLabel();
            detailsLink.Text = "\u25B8  Show details & logs";
            detailsLink.AutoSize = true;
            detailsLink.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            detailsLink.LinkColor = TextSecondary;
            detailsLink.ActiveLinkColor = BrandBlue;
            detailsLink.VisitedLinkColor = TextSecondary;
            detailsLink.LinkBehavior = LinkBehavior.HoverUnderline;
            detailsLink.BackColor = Color.Transparent;
            detailsLink.Click += delegate { ShowLog(!detailsExpanded); };

            langLink = new LinkLabel();
            langLink.AutoSize = true;
            langLink.Font = new Font("Segoe UI", 9f, FontStyle.Regular);
            langLink.LinkColor = TextSecondary;
            langLink.ActiveLinkColor = BrandBlue;
            langLink.VisitedLinkColor = TextSecondary;
            langLink.LinkBehavior = LinkBehavior.HoverUnderline;
            langLink.BackColor = Color.Transparent;
            langLink.Click += delegate
            {
                bangla = !bangla;
                SaveLanguage();
                ApplyLanguage();
            };
            Controls.Add(langLink);
            Controls.Add(detailsLink);

            progress = new ProgressBar();
            progress.Height = 10;
            progress.Style = ProgressBarStyle.Continuous;
            progress.Visible = false;
            Controls.Add(progress);

            logBox = new TextBox();
            logBox.Multiline = true;
            logBox.ReadOnly = true;
            logBox.ScrollBars = ScrollBars.Vertical;
            logBox.Font = new Font("Consolas", 8.5f);
            logBox.BackColor = Color.White;
            logBox.ForeColor = TextPrimary;
            logBox.BorderStyle = BorderStyle.FixedSingle;
            logBox.Visible = false;
            Controls.Add(logBox);

            Load += delegate { LayoutAll(); };

            LoadLanguage();
            ApplyLanguage();
            RefreshStatus();
            LayoutAll();
            CheckOnlineUpdate();
        }

        // Dynamic DPI-safe layout engine so nothing clips or overlaps at 100%, 125%, 150%
        // ---------- language: English (default) and বাংলা ----------
        // Every visible text goes through L(). The footer link switches the
        // whole window at once and the choice is remembered for next time.
        private string L(string en, string bn)
        {
            return bangla ? bn : en;
        }

        private void LoadLanguage()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k =
                    Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\LabControl"))
                    bangla = k != null && "bn".Equals(k.GetValue("Language") as string);
            }
            catch { bangla = false; }
        }

        private void SaveLanguage()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k =
                    Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\LabControl"))
                {
                    if (k != null) k.SetValue("Language", bangla ? "bn" : "en");
                }
            }
            catch { }
        }

        private void ApplyLanguage()
        {
            subLabel.Text = L("PC Setup", "পিসি সেটআপ");
            versionPill.Text = L("Agent ", "এজেন্ট ") + AgentVersion;
            headerUpdateButton.Text = L("Update", "আপডেট");
            secTitleLabel.Text = L("Security & Sign-in", "নিরাপত্তা ও সাইন-ইন");
            masterLabel.Text = L("Master password", "মাস্টার পাসওয়ার্ড");
            masterHelperLabel.Text = L("Same on every PC and the phone app (min. 10 characters)",
                "সব পিসি ও ফোন অ্যাপে একই (কমপক্ষে ১০ অক্ষর)");
            pinLabel.Text = L("This PC's sign-in PIN / password",
                "এই পিসির সাইন-ইন PIN / পাসওয়ার্ড");
            confirmLabel.Text = L("Confirm PIN / password", "PIN / পাসওয়ার্ড আবার লিখুন");
            saveButton.Text = L("Save changes", "পরিবর্তন সংরক্ষণ");
            uninstallButton.Text = L("Uninstall", "আনইনস্টল");
            toolTip.SetToolTip(copyPcButton, L("Copy PC name", "পিসির নাম কপি"));
            toolTip.SetToolTip(copyIpButton, L("Copy IP address", "IP ঠিকানা কপি"));
            toolTip.SetToolTip(copyMacButton, L("Copy MAC address", "MAC ঠিকানা কপি"));
            if (pcNameLabel != null)
                pcNameLabel.Text = L("PC: ", "পিসি: ") + Environment.MachineName;
            langLink.Text = "English  |  বাংলা";
            detailsLink.Text = detailsExpanded
                ? L("\u25BE  Hide details & logs", "\u25BE  বিবরণ ও লগ লুকান")
                : L("\u25B8  Show details & logs", "\u25B8  বিবরণ ও লগ দেখুন");
            RefreshBadge();
            RefreshStatus();
            LayoutAll();
        }

        // Badge in the header: a newer installer first, then a newer agent.
        private void RefreshBadge()
        {
            if (updateBadge == null || headerUpdateButton == null) return;
            if (latestInstallerVersion.Length > 0)
            {
                updateBadge.Text = L("Installer ", "ইনস্টলার ") + latestInstallerVersion;
            }
            else if (latestOnlineVersion.Length > 0)
            {
                updateBadge.Text = L("Update ", "আপডেট ") + latestOnlineVersion;
            }
            else
            {
                updateBadge.Visible = false;
                headerUpdateButton.Visible = false;
                LayoutAll();
                return;
            }
            updateBadge.Visible = true;
            headerUpdateButton.Visible = true;
            headerUpdateButton.Enabled = !busy;
            LayoutAll();
        }

        private void LayoutAll()
        {
            if (header == null || infoCard == null || securityCard == null) return;

            float scale = 1f;
            using (Graphics g = CreateGraphics())
            {
                scale = g.DpiX / 96f;
            }
            if (scale < 1f) scale = 1f;

            int pad = (int)Math.Round(22 * scale);
            int gap = (int)Math.Round(14 * scale);
            int cardW = (int)Math.Round(604 * scale);
            int formW = cardW + pad * 2;

            // Header
            int headerH = (int)Math.Round(102 * scale);
            header.SetBounds(0, 0, formW, headerH);

            int logoSize = (int)Math.Round(46 * scale);
            logoBox.SetBounds(pad, (headerH - logoSize) / 2, logoSize, logoSize);

            int textX = logoBox.Right + (int)Math.Round(16 * scale);
            titleLabel.Location = new Point(textX, (int)Math.Round(18 * scale));
            subLabel.Location = new Point(textX + 1, titleLabel.Bottom - (int)Math.Round(2 * scale));
            versionPill.Location = new Point(subLabel.Right + (int)Math.Round(10 * scale),
                Math.Max(0, subLabel.Top + (subLabel.Height - versionPill.Height) / 2));
            RoundControl(versionPill, (int)Math.Round(10 * scale));

            LayoutHeaderRight(formW, pad, scale);

            // PC Info card (single row, evenly spaced, copy icon beside each)
            int infoH = (int)Math.Round(50 * scale);
            infoCard.SetBounds(pad, header.Bottom + gap, cardW, infoH);
            LayoutInfoRow(scale);
            infoCard.Invalidate();

            // Security & Sign-in card
            int cardPadX = (int)Math.Round(20 * scale);
            int innerW = cardW - cardPadX * 2;
            int cy = (int)Math.Round(18 * scale);

            int lockSz = (int)Math.Round(18 * scale);
            lockIconBox.SetBounds(cardPadX, cy + (int)Math.Round(2 * scale), lockSz, lockSz);
            secTitleLabel.Location = new Point(lockIconBox.Right + (int)Math.Round(8 * scale), cy);
            cy = Math.Max(lockIconBox.Bottom, secTitleLabel.Bottom) + (int)Math.Round(16 * scale);

            int inputH = (int)Math.Round(36 * scale);
            int lblGap = (int)Math.Round(5 * scale);
            int fieldGap = (int)Math.Round(14 * scale);

            masterLabel.Location = new Point(cardPadX, cy);
            cy = masterLabel.Bottom + lblGap;
            passphraseWrap.SetBounds(cardPadX, cy, innerW, inputH);
            LayoutPasswordField(passphraseWrap, passphraseBox, scale);
            cy = passphraseWrap.Bottom + (int)Math.Round(4 * scale);

            masterHelperLabel.Location = new Point(cardPadX, cy);
            cy = masterHelperLabel.Bottom + fieldGap;

            pinLabel.Location = new Point(cardPadX, cy);
            cy = pinLabel.Bottom + lblGap;
            passwordWrap.SetBounds(cardPadX, cy, innerW, inputH);
            LayoutPasswordField(passwordWrap, passwordBox, scale);
            cy = passwordWrap.Bottom + fieldGap;

            confirmLabel.Location = new Point(cardPadX, cy);
            cy = confirmLabel.Bottom + lblGap;
            confirmWrap.SetBounds(cardPadX, cy, innerW, inputH);
            LayoutPasswordField(confirmWrap, confirmBox, scale);
            cy = confirmWrap.Bottom + (int)Math.Round(20 * scale);

            securityCard.SetBounds(pad, infoCard.Bottom + gap, cardW, cy);
            securityCard.Invalidate();

            // Action Buttons Row
            int btnH = (int)Math.Round(40 * scale);
            int btnGap = (int)Math.Round(12 * scale);
            int btnW = (cardW - btnGap * 2) / 3;
            int btnRadius = (int)Math.Round(10 * scale);

            buttonRow.SetBounds(pad, securityCard.Bottom + gap + (int)Math.Round(2 * scale), cardW, btnH);
            installButton.SetBounds(0, 0, btnW, btnH);
            saveButton.SetBounds(btnW + btnGap, 0, btnW, btnH);
            uninstallButton.SetBounds(2 * (btnW + btnGap), 0, cardW - 2 * (btnW + btnGap), btnH);
            foreach (RoundedButton rb in new RoundedButton[] { installButton, saveButton, uninstallButton })
            {
                rb.CornerRadius = btnRadius;
                rb.Invalidate();
            }

            // Collapsible Footer (stacked cleanly, zero overlap)
            int fy = buttonRow.Bottom + (int)Math.Round(16 * scale);
            detailsLink.Location = new Point(pad, fy);
            langLink.Location = new Point(formW - pad - langLink.Width,
                fy + (detailsLink.Height - langLink.Height) / 2);

            int progH = (int)Math.Round(10 * scale);
            progress.SetBounds(pad, detailsLink.Bottom + (int)Math.Round(10 * scale), cardW, progH);

            int logH = (int)Math.Round(108 * scale);
            logBox.SetBounds(pad, progress.Bottom + (int)Math.Round(8 * scale), cardW, logH);

            int bottomPad = (int)Math.Round(18 * scale);
            int targetH = (detailsExpanded ? logBox.Bottom : detailsLink.Bottom) + bottomPad;
            ClientSize = new Size(formW, targetH);
        }

        private void LayoutHeaderRight(int formW, int pad, float scale)
        {
            if (statusPill == null) return;
            int dotPadL = (int)Math.Round(12 * scale);
            int dotGap = (int)Math.Round(6 * scale);
            int dotPadR = (int)Math.Round(13 * scale);
            int pillH = (int)Math.Round(28 * scale);

            Size dotSz = TextRenderer.MeasureText(statusDotLabel.Text, statusDotLabel.Font);
            Size txtSz = TextRenderer.MeasureText(statusLabel.Text, statusLabel.Font);
            int pillW = dotPadL + dotSz.Width + dotGap + txtSz.Width + dotPadR;
            int pillX = formW - pad - pillW;
            int pillY = updateBadge.Visible
                ? (int)Math.Round(18 * scale)
                : (header.Height - pillH) / 2;

            statusPill.SetBounds(pillX, pillY, pillW, pillH);
            statusDotLabel.Location = new Point(dotPadL, (pillH - statusDotLabel.Height) / 2 - 1);
            statusLabel.Location = new Point(statusDotLabel.Right + (int)Math.Round(4 * scale),
                (pillH - statusLabel.Height) / 2);
            RoundControl(statusPill, pillH / 2);
            statusPill.Invalidate();

            // Update badge + Update button sit cleanly below the status pill when an update exists
            if (updateBadge.Visible && headerUpdateButton.Visible)
            {
                int rowY = statusPill.Bottom + (int)Math.Round(8 * scale);
                int btnW = (int)Math.Round(72 * scale);
                int btnH = (int)Math.Round(26 * scale);
                headerUpdateButton.SetBounds(formW - pad - btnW, rowY, btnW, btnH);
                headerUpdateButton.CornerRadius = (int)Math.Round(6 * scale); headerUpdateButton.Invalidate();

                updateBadge.Location = new Point(
                    headerUpdateButton.Left - updateBadge.Width - (int)Math.Round(8 * scale),
                    rowY + (btnH - updateBadge.Height) / 2);
                RoundControl(updateBadge, (int)Math.Round(9 * scale));
            }
        }

        private void LayoutInfoRow(float scale)
        {
            if (infoCard == null || pcNameLabel == null) return;
            int cardW = infoCard.Width;
            int cardH = infoCard.Height;
            int sidePad = (int)Math.Round(16 * scale);
            int iconSz = (int)Math.Round(22 * scale);
            int iconGap = (int)Math.Round(3 * scale);

            int pcW = pcNameLabel.PreferredWidth + iconGap + iconSz;
            int ipW = ipLabel.PreferredWidth + iconGap + iconSz;
            int macW = macLabel.PreferredWidth + iconGap + iconSz;
            int avail = cardW - sidePad * 2 - (pcW + ipW + macW);
            int spaceBetween = avail / 2;
            if (spaceBetween < (int)Math.Round(8 * scale))
                spaceBetween = (int)Math.Round(8 * scale);

            int x = sidePad;
            pcNameLabel.Location = new Point(x, (cardH - pcNameLabel.Height) / 2);
            copyPcButton.SetBounds(pcNameLabel.Right + iconGap, (cardH - iconSz) / 2, iconSz, iconSz);

            x = copyPcButton.Right + spaceBetween;
            ipLabel.Location = new Point(x, (cardH - ipLabel.Height) / 2);
            copyIpButton.SetBounds(ipLabel.Right + iconGap, (cardH - iconSz) / 2, iconSz, iconSz);

            x = copyIpButton.Right + spaceBetween;
            // Align MAC group neatly to the right edge when room permits
            int rightAlignedX = cardW - sidePad - macW;
            if (rightAlignedX > copyIpButton.Right + (int)Math.Round(8 * scale))
                x = rightAlignedX;
            macLabel.Location = new Point(x, (cardH - macLabel.Height) / 2);
            copyMacButton.SetBounds(macLabel.Right + iconGap, (cardH - iconSz) / 2, iconSz, iconSz);
        }

        private Panel Card()
        {
            return new RoundedPanel
            {
                FillColor = CardBg,
                BorderColor = CardBorder,
                DrawBorder = true,
                CornerRadius = 10,
            };
        }

        private static System.Drawing.Drawing2D.GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            System.Drawing.Drawing2D.GraphicsPath path = new System.Drawing.Drawing2D.GraphicsPath();
            if (radius < 1) radius = 1;
            int d = radius * 2;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            if (d <= 0) return path;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        // Rounded look comes from RoundedPanel / RoundedLabel. Nothing here
        // sets a Region (not anti-aliased, and it clipped the pills).
        private static void RoundControl(Control c, int radius)
        {
            RoundedPanel rp = c as RoundedPanel;
            if (rp != null) { rp.CornerRadius = radius; rp.Invalidate(); return; }
            RoundedLabel rl = c as RoundedLabel;
            if (rl != null) { rl.CornerRadius = radius; rl.Invalidate(); }
        }

        private static void RoundButton(Button b, int radius)
        {
            // RoundedButton paints its own anti-aliased shape.
        }

        private Label InfoLabel(Panel parent, string text, bool bold)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = new Font("Segoe UI", 9.25f, bold ? FontStyle.Bold : FontStyle.Regular);
            l.ForeColor = TextPrimary;
            l.BackColor = Color.Transparent;
            l.AutoSize = true;
            parent.Controls.Add(l);
            return l;
        }

        private Label CardLabel(Panel parent, string text)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            l.ForeColor = TextPrimary;
            l.BackColor = Color.Transparent;
            l.AutoSize = true;
            parent.Controls.Add(l);
            return l;
        }

        // Exact embedded Lab Control app logo (from icon-512.png, resized to 96x96 PNG)
        private static Image MonitorIcon()
        {
            string b64 =
                "iVBORw0KGgoAAAANSUhEUgAAAGAAAABgCAYAAADimHc4AAABCGlDQ1BJQ0MgUHJvZmlsZQAA" +
                "eJxjYGA8wQAELAYMDLl5JUVB7k4KEZFRCuwPGBiBEAwSk4sLGHADoKpv1yBqL+viUYcLcKak" +
                "FicD6Q9ArFIEtBxopAiQLZIOYWuA2EkQtg2IXV5SUAJkB4DYRSFBzkB2CpCtkY7ETkJiJxcU" +
                "gdT3ANk2uTmlyQh3M/Ck5oUGA2kOIJZhKGYIYnBncAL5H6IkfxEDg8VXBgbmCQixpJkMDNtb" +
                "GRgkbiHEVBYwMPC3MDBsO48QQ4RJQWJRIliIBYiZ0tIYGD4tZ2DgjWRgEL7AwMAVDQsIHG5T" +
                "ALvNnSEfCNMZchhSgSKeDHkMyQx6QJYRgwGDIYMZAKbWPz9HbOBQAAAoyElEQVR42uV9a7Rl" +
                "VXXmN9fe595b91bVrTdFVQFFpRB8kuEATHioQTIwGoNYMSS2oTVRjE+CIRpUND6G4lsMyoid" +
                "R2OrSFq7k5FGI2g0BpIYEYmlUAJVIK8CCupx3+ecvebsH+s119r73LJ79L+uMRhUnXPvOXuv" +
                "Pdec3/zmN+eiF//R9QIAQoLwx8DEv7MIDBFE0vv6T/kqdf4EgZnb7xSfGf4tEEDcv+Nr6mfD" +
                "6wTAqG9shIvPdH83IiAwIARDAgFDBBDm1ueW3xE+h9m2r1PyFRARCAuQ/a5fF7WG+j2TLyMB" +
                "ki82ofsPEbXe7/pZEXQu/sjPFAFxuobwPeEqRcQ9IAAEcq8RYFuLH+7H/bwAYPdUAQBWRhmD" +
                "FGYl8frjZ2TrbgCQe6Dhu0YYa/Y95P5eiwiI3AfSCOvs+sDyIUn+GDusCG0L1osrzupJAMsC" +
                "ISC8HR+G/xLx30EiECJY5u6bFoERt7uJ3ecxCGylsOR0Pe41cQsrAvb/FhEw+actbSNLv9f9" +
                "pzTC8J01OaOH2lPOtpZxO13bikq7WWbxy99NtiawwvEJlt6E/AuV/zbBKMt3P2sEEDCMsPsN" +
                "IdjgFFlaW1aEQUJujYXBwgj7hyAgoeI+BRK+329FEm49hpZrMwBYOXv3sfq/4peOtp2U5Ztl" +
                "Fr/jCcbFggDMIx6YCIwIjJB62ASLYKFlbHA/7+5SYkRjYe/ixDuvjt1NgDDAHHabRFdD3t2E" +
                "FZOO71/ObUeL4hTj6vAGdYRSaYXSVsRobzURCHPyHyPcTnbjAhe8aNTie1/ugQIry++6JmIX" +
                "aINxsV8oFoLxr7tf5GKnkf85Z/lMwfU5H0+Urpthwdm6uYgknaAifUnYLeEn63LR9QLRUVCP" +
                "qMCpgySI8gem0UzhW8T7WSZpW0p0Iy5OsXe/3OHzKYVDtfjO0q0w0vOVEJtbpiQifhdyDNwG" +
                "uc93rpPjewJxFzYiziW4QwC3PUMt8UP91l4ugo9wQ9S1yF0XEnaFf2iigpx+Dd5KgquMMYoA" +
                "ttwZO0gvKHlrFL/bo+WP2tPuOl3w5xjoDcjtJiGE5+Cu2a1n/AJ/DRrKC+f3LMwdwVtQR59G" +
                "YTHTVpKjQFHtdiBtaCBl0NUPjNn9nn9dW71AIr6Piw8B267YIi7gKosPls7iHgKJQmrZ7kux" +
                "wblAZ/0MwIh3PWoBmFWAZWVc5FCb/4J20IUEb9dyTzUFuOe2QjdyGRVDge6kI1wLk7+pPEBl" +
                "LiQ8EHeHIAlbW+9s5xq6kqwQEl3gTS6mYVaxrdhhBfTlsEji7N5I2lnoyA6C8Ts4Y9MbLHEd" +
                "PRoJWzBbGx2462QKLrKHh0AFtCxxO6kgeTTMq8JE8oNELX9P3ghFQ2OgY/H9fUpCOCIMIQ8a" +
                "WTyyoriQznrzJCokTR7pO6sP+1/lGyw+KoQHmgVScq4nZMCkXKxa/Oimk60DAtR0FCqBdLAt" +
                "Fp9ZSrCTJTREwQ2pLdy1w1gUAC7cjl/8PDOWiPPhMTsROVci7j3yCyQjdik4BVrJHqQP0ggZ" +
                "swKiYYfFxIuTvy9Ai3bLevHzrJ41CkqBabkkLH4YoxM2hgegqYrwern9SflI8hbHRgrLVyCP" +
                "gtuLng0iBCLj+B2kZI3RkcdICtjpfXEryykLJn9vrBaNVFxzF8tt1EYBUnPmGbjguMJD80FY" +
                "o4GjZ78BuUQPggI9UZFDBLTTcksUybCQ4cd9KdrtUMZaESM+rBgN1Q0tBxjCAlgNMmKATtfv" +
                "8oZwb8oIKD00UYsdXbf/2SzFEcl9sQGk4bjT6lHZb1fwFZVkyXKsZrH4XfAUyh1FpGHcziqZ" +
                "yBxqplfC38JOIQkYnlpcT7gelnx3hEQrZsHpkYKIHZAIn6MvQPnWGLOsjFz86Fatd1d+2WtB" +
                "nkgh2w+5T0f4+4hETQoYqllEh83V4nbtNBa04Lq/cZPBSUUNM0PI8weetQkcjdvRKdjbECTV" +
                "zqLCv3IIpmC325Jv8L9GgX3zCSJBiEAi4ICKkD+IyG1ZzvMhEdQogkPX0wvBMwvExUMpkVHC" +
                "yNSiFqj8Tu/YxUqB1X02ypJh+ehrA6rw72ckXmIYIz0iGSRN8SIP+GG3kb9O5b9RQDQfrMV6" +
                "Gh0JdJRcGvlrFNLuWvIgnPEqCjePKop0MZwlZo4PTlm+s1PSJQhEmlLhPwrII3M9zudav7vI" +
                "IygQZwUdKtwma3cjUibCaCQFFsPJHaXo7TLiAALcMyDvMtnTgwyRsOsU9mf/IDW4IYW+KMW4" +
                "ItnI/begy8LaKKhFPRQsoSHj3vN+UCwDFiAxAeB7qFkCreTz4zURO189At6CBawjR4FYdEIW" +
                "mVltpeD0wHyxSvxrft1BCHS38Q9CIcEYfyizfAiDNAwt4RYHtFM+FAiEKcYCImfNAekEtxCQ" +
                "QUA7WdWL1GJaBpiib9eJTEwQPQHW4pb8+/q9DK0hFFFShNXxzZJKJlWSJcvFNs8VQfL7cr9H" +
                "/vrdGocYmFBeIgHJWZyriI2kjlsPxn0AGQbIxDDWTpRyFNS+EW+NNmWUbGLe6YouftHEJH5H" +
                "J3KatBPqhsol90MhCOusVHSGq2B1thb+To31/9aVaMlr2QocxN/PjIp9XOJERWjfLyrgtnjs" +
                "4FWIAONqt+m9PEhHroYUzI1IwsFQEEBkYmBkAMb6socJtACnZI1SnRfkfg7GFdsDIrHB31Oo" +
                "GIdyk6MwU5kmBG5SNLZ3jypTDVdB/voCZJW4+ySDmQIAAe0EijkCFoaIzdxhXdIHmRXrre5v" +
                "OrgQVjyHABgMAUbjA6CJ2TLp1FX868Lx2jJcLwIjrMgSpUgQidvXuUFu17CFs+w13I/RtERZ" +
                "NPKoTIVp98jC56gSI/uYQiCMj1UxVkR+RwCwTcsWHp+/Zx+xs51Si2IouxCO4eSEOKvPur/2" +
                "Bw0IjK0bJlGRREpbioQs5ZXIFjN4xPgbpcvw1alUDLcRdcQUOWTbUJR2oNfjQiYHF/2wSAGI" +
                "Uh6RaAcFeZlBIFgWPLj/EFiAsV7tvpcTSZflFcJeEmNz+iI8gBLtZHITdZ9s0Moq+wOLTWt6" +
                "ePurzsHTTtyccDWVZXrSZAw6GDyMVB3J6JJoqiK1qVcRyjigFH05JUpionE4BJOMQ9DBWwXa" +
                "u6rwwz334d2f/p84cHgRE3XtS6TtZJRgvXFzp+qk5g6fH+qqEMCSk35kv+y3r22GeOsrnodn" +
                "n3w8/n/6s7jQ4LmnPw1XvHaAt3zoS5C6jrYiIMcCswBkW3IVKVxkrVFFxDUq6YNafE0hNJax" +
                "dlUPp2zfBGbB4wcP4Tvfuwu9ulKBybsWb1HGlz4zz19s2RA4RVJ2G9GWihVASuiS9CrhdZDe" +
                "RaTSEhVEPUReXFpKYUqg6GhPcUjaXXbY4NxzTsPWzRvxzKccjw2rJ3FkwaKuKAYCEfb/l+wB" +
                "xPikPE4dFtwoejNAJCHKaIconjJOPMVoYNnCGMKevY/gLR+4DlNTK0Yq4UJxw9OImcqg/DlS" +
                "uRypa3MBvAGxbVXbAoQlUsV/SrkPQdHk/v+HDh3E4tISjBi3aKXf9w+AQDDGYH5uDn//3z6G" +
                "HduPhbUNgMYhG+olzkjrhSDdSWrYAVoNJOIqorrIn4ovrOAWRe4mWFevrrF2eiWmpiY69T2a" +
                "4w/eNCoYOpKlqKugpNyLPpobJImVfgCeDAukCylUL2knEQHGGBw6eAgTYz1MTUxGcQAZvWBI" +
                "OxGAqQhj4zV6vbq4n1KoxRlQ6NJJxR0Qy3DsskZRrKWzGsmqQqRgaRlUrGVYq7n/tvIg9ztB" +
                "EeFzAa8cMEjJIRFazKkwg8SiHbo5cUJCfjEVgeh/vKoqHHzyMObnF2GMwbBpoLZ/WlghgDjR" +
                "4FTBWpth/5hfhbKncIZe5Ch8Wh2SBPa6GyrkfZwxgnkBJttiyEjCjAkV5Py5XnxScSE8cDIU" +
                "S4/SIeWQliKVlAUq/Y8QyFCsjwsExhjMzs5gfn4eRJVSY3ZQHZTiUKKoNMUNzwuxT77Y6/Xy" +
                "2nhJv0tZlGfkSEe8fM9GiVNZfcvpYu23SbOprTwgE5OokiT5DFNgKoPGMhYXF1FXBismxopa" +
                "agrA8DlHChpSCAyAxaU+7LDB1OQK9Ho1ZufmMTczD0OVun7J8s0uNJzXMsqivm0JzsLis0oY" +
                "pWMHGGZN3ibXw77KWrqZYAVQtdpSptIlylqu0hmUzrUh9AcNDBgfefsr8CeveykWFvqoKpM+" +
                "K2TgrNJ9tf1Cpm4qg4X5RbzrDRfhY+98LSpDmJmZx/zsHMhUgHEqChCDjNL2B0NSyWZ+rZSn" +
                "NZySxajyC6TkCL+fZelM0vKlUcAhedLjbJRjbXSUhkjnEyWxF98nTm6CGVVFWBo2mBqvcN1H" +
                "3oRdLzwbP933EBYWh1haGuQJooKyHIRVOoMmQn8wwMLSAD/d+yAufOFz8RcfvgzDxTks9Ycw" +
                "hrIarys7mqOooPQdcrYjFS840t9zYYzh50xeDkwBQ5B/4KjaQOcFF1ZPyxbJGca4AstYbfCX" +
                "V70eJ//CVvzWmz+Mz93wbZxzxk6ceNxGDIbDGGSDf3G+mF0GzgJYh62GwwY7jt+Ms894Ov78" +
                "+q/j5X/wHjx15wm4/tr3oFcTLFuVEwQXIkeXAEJTylrnmnoIysUv1y4yuuTuxWgRVrAkWa76" +
                "pT9UKwbQTt8RCxW5jDugjbCWBMLc/CLe99aLcOrTduLiy6/GTd/9Ed5+yYtx/dVvw3lnPR0L" +
                "i4uoDKUiTZS+GAAVQpcKEWFxqY/zzjwVN1xzJd76+xfgK1/9Bi549Z/gl097Fj71p2/CzOyc" +
                "k7IwQdi4XUj8c1h/sHRS+YZveQr/ZQabm2iZrwBAXfkQX2pgMr7Fd6K09EGcy1Ako1sV1KRC" +
                "6hY0+kSojMHhuQWcf/bTccELnoP3ffp63HzLnbjyjS/D5Zfswueu/xqu+fxNqMlg0B+irqtM" +
                "+GqEkqyQgEG/ARHhs1+8EdPTq/CON/9nzM3M40Mf/Tz++P2fwUevfCO++vXv4Ov/eBumV69C" +
                "0zgBGUm7K6RTH6XqScLJ/TCHGEJKai9KZScRacWHwl5cZjWTWCx8KVkPls8ixUJz3i0SqkNB" +
                "NGvcVgdbKOYXlgWT4zXe+fqX4/bdd+Oa676BXS88HZdfsgv/5Utfwx994PN41lOOwxc/dRme" +
                "unMbFpcGqGtHBTfDBsPGggBUtcFSf4CTd2zFFz75x3jmSSfg9y79EK7966/gg+98A379gufh" +
                "k5+9Ad+/4ye46orXY3ys5xAK5VWyUUGTdC5RqEiSEIFSYunLpYn55Q4CUmBCM8Jy0VrKJCqI" +
                "oEgyCEcRgRNaohVmkAXIlx+JCIYIs/OLeMGZz8TxWzfhI5/7O0yMG7zvsovwoz17ceXVN+Ds" +
                "Z5+EL3zqMmw7dgOeOHQYdWVw8NAMhv0+1k9PYu2qCSz1+zgyu4Ber8aTB2dw/JZj8F8/8Xac" +
                "9vSduOzdn8GP9+zF1e97M3q9Cu/9+HX4he3b8MLnn4GZmQXUxsCnft20SCE0E6XBTX6fi8SS" +
                "Y+nSoWI7sm5uWkr7DvmghopJSlhuTS3ldhx41GdyWniYRFRBANs02HX+L+HBRw/g2//2E7z8" +
                "xWdh2+ZNeO/VN2BirIfPfOD1ePLgEbz41e/Bw48fhgjjd15yFr58zRX45pc+jJuv/xC+dM3b" +
                "8Zu/diaaZojHD87hvIveiicPHsHnP/tuVHUPl7//Wuw4YRsu2nUebv72v+Oh/Y/jP+16Aazt" +
                "J6UFdeoMMlW3EcQmpcRNqXIkcUt53WJCC3hqluvsiIDL7wIu0I3OhKlQsQVcTCwwvpxISkNP" +
                "BAwbi3XTkzj9WTtx83d/iMFwiIt3PQ8/vvt+fPOWH+FVF/4KdpywBZd/8K9wcGYRFQFXve2V" +
                "uOqK1+AXn74TTxw6giOz8zjtWSfjo+96HT5w+cUYDBbxs4cexx9c8XE89aTtePUrfg033Xwr" +
                "7rpnHy555QUYLC3hxptvxTln/CLWr51G0wzddTFiD1pXv2OpL9VJ2yjSzbkj6USSKETBedQW" +
                "yXyZ7gRpY+G8LhytghMDGeXjmU8lDIYNTti2EVOTK3DLD+7ClmPW4BlP2Y5v/NMPALG46DfO" +
                "xm2778Ztu/ehrir87oXPxwXnn437H3oUF196Fc5/5Ttw/ivfgd99ywfxwCOP4rdeci4u/NXn" +
                "oKoM/uW2O/H9O+7Ea17xIogV/P03bsXpp56MdZvX41u33oZVK6dw4vYtGAwazWGq7T4KhmpF" +
                "XY5Jf179VO6COp5O6hsWkHASFmkOJxS1BRkPAxFUkvoJl8sIm8Zi6zFrAQD3PfAYtm1ej8rU" +
                "2L3nfhx/7HqcvGMbbvqn27DYH2Dd9CRe89vnY6k/wB++5zO46ZY7HD9vBTf983/g0nd/Fov9" +
                "Jbzp93dh/bo1WOo3+F/f/Bc845Qd2Lh1M27bfQ96dQ8nbN2Ee+97BABw3JZNGNpGdU7RyEzd" +
                "SDvZ1A9NaNSCy8g1ENf92ZFohazOQytuCdhD+07eN1KJGwsAkZGi3TIpmVoxAQCYXVjE2lWT" +
                "EBE8cWgOG9avgQjhgUcOoD9gbN24FsdsWIfde+7F7bv3YtP6NbGvYNP6afzjd3+An9y1Dyce" +
                "twXbt23AcNjgwYcPgFDhmHVr8diBIxARrJtehfm5RQDAyhUTvschrxNowzIlJREbSUTVkXMh" +
                "sozIeruoadPll7QgjJG6Q8RnnUYlI616b0zP253hKLSkgKA/6INFUNc9p1QhQq8mLPYHqCqD" +
                "qRXjsE0fk5MTEAEOHp4DyKAZNjHBO3JkBiIWd959P/Y//gR6VQ0wY2pqAlVlsNRfwljPeNkK" +
                "UPXGwSzo9/ugEQjQgFyRZmSxKLG1wtzZxcMdsyg6H0CZSju+XVq8vZGwFaM4Xlm3cS1CoreQ" +
                "dCjZ3P8NMwyAmZkFGCJs2bgWjzx2EMKMdWtW49HHD+PTf/232LNvP1ZOTABiE2YXBhnnqBcX" +
                "FmCbIaanV+NPP/l5nPPSN+Ke+/djw/o1uP1Hd+O9H/tL7D9wEBvXr4Ew4+H9B7Fty0YYQzh8" +
                "eA7GGCX0JZBvyKYO7B7YCw6dP7F1sh21S5WJdOVU7OsBmnfXJFFGNWvGt/NbU31AMg6X2lIT" +
                "rysaH+vh/ocP4oGHH8PkZA8P7n8CL7vkfXhg/0FMTIzhw9d+FZNTU1gaWhw5MufjRuOoBEOY" +
                "nZ3BYDBAZRyOZ9v4ipcBGYOf7n0Qd/x4H1aumsL3bt+D8y76Qzzy2BM45aTjsPf+h3DfQ49i" +
                "fHws0SRe86NLDLlGSjJVdB58RxGUopwDp1qfV0vXowZ0sFpgEmpLycVmFQGCGtNCyIr7UEUS" +
                "30iEBoKqZ/Dok4dxwWs/gKXBEJOT47hjz4MY69UwhrBuzWrMzs3j4pedjYte8nxYyzjt1FPw" +
                "3//8XSCqMBwMfMmSiq1O+Lt/+C6+cuMtWL9hDZphg9mFRfxg916sWjmJf//hHpz78suw1B+i" +
                "V9cuDii5IZmOiTEeR5O2epaklx3JhPrBH4VamjgW5ROpZrROEmUTQ5YLOljphUr6x8mXYokl" +
                "k5sHWX2Eu2rUwMLiEMY4qLpiogdrnU+d6w+wdfNafOLK14FMDRbBpg3r8KvPPeOopNkLz30O" +
                "vr/7Xtz/4GOYGOuhqgwmJ51gQAhY7DeojPHOs1RN5FJLKWsBkiSOjKJppeSPBCBRjRmcID0B" +
                "qIMcw2SlPnb11NiMwJ1bTNR0hNBIYTgvZDPpFF51MaKJ/ImTH4biPyLNMRwMML1yEkIGwgxj" +
                "TJw/VFUG/f4SAGB8fALW2gy8GwOsmpwAWwuinhvAEVV28A88tKbqwupR+uSKHgYU5VY9zyjW" +
                "l0P9z0oO6YlgwLr3ih1vQU6C7mKQLaThiI2FRsoCe7q+YB0MwILBYgFuPBnXgK2NyIGZwWwh" +
                "bMHsZB7idZSNbfyCmpjQVZXBj+7ai+e97FI8f9eluPPu+1BVFYiAqjKuggaAA+8vujvH0wkM" +
                "VKHhjyjvgoGMzMV0YSjlqR0URIndLStBcoK9BmAIMRgWBoHr8JOzoOXgjmr2Nah2720UYDIs" +
                "LKw0sOLYT+LGLb61Ts8TRLTCYG7co2L3H1iP/WLkCXmqK3zxq/+A791xN/7th/fgur/5eqw6" +
                "6Uyb/A424mYMuf+KRJdQuNzQtULd49hUV6VEYrLw/75MGUTAhvPcKOeCKOl0XGZNHl3mupuA" +
                "ad3wI8lTd4WCnDX7B8cM4QbCNnZFuqEYnD6TvVK5gME8YgpVEJD9xvln47gtm3DclvV46fln" +
                "Ze+pm0MlUe+c2hVbzY4+GYvUAnXifyV+yTtB9TVayUtmIyv9zmDqbEoM50QcZUSTFFWh/NLc" +
                "LnOLTcIZLI3zgHQyolRxjrnNEQTpBodgtaHjRoCzTj8VJ51wDFiAXz79VAcijCnUE6nLUqQQ" +
                "/FKJdoq2qhGL32pO18WZomOmkqKuXtQDTJoZR62tQdHtMIzqd8rbU8syYwPmIUJfkIBjFM7m" +
                "LOTchNIekarNutajwWDQylSJCDOzs7hr74MgIszOzWHVypV5J2d6aiprTTg+UQ9ti+9iQoPa" +
                "IrYXKnitk1ZGaqltdUpq+MKuUlh3LX5AQmlYXtecA6gJIzpAk9fEtycwRkTE3pd7LK2lXzEc" +
                "EqM/6Mc4FCQycdhd3cPV73+z67WtatW4p/l5k60tERWCLtHCzELhTugeyqncr4Q5c8heK3Xq" +
                "uu0pKs+9AdRdmZt4P28gI4rK0m5GiKMbg6C4nYrHJmnp8J3Bgsg98GYwgLDAWovKVC0UMrli" +
                "Ai//9XOXUS9UXknRsVM7svgYuslEdTN1taJTW5bmBFbK3Ui3AoRCzUZ9bF1en8PpnPULtMcS" +
                "hFZNKprZmpghoyszFGAU+SdBOi2MxrqmhhUT47j3Z/tx7XX/Ay96wZmpqOPvgK31olmjjEBA" +
                "ZHDjzbdg3/2PYGJ8LDKeesIJlLA9hmxqy9i7okHsNdY0w1EGFabFl6wppc4VAE0aViTt4Re6" +
                "+11iOw+pzhKPYHhEbXmkUiyNKLBsM3EvkcEVH/oLXPVnX3YEnG88S1CQIrZPtIQj+cYnxopJ" +
                "WRJ7wERSP0LsY0De/krU4YSiRB4xo6cOKkf7s6Bb0nHApsGtfoOEIUfUyq1SiqLrnEWxXqK2" +
                "i5RMG8tWiNCqD9hWb4EBMDU5if6waWlmNO9UhaYMf32TKyZSP0OWZBmF6b38veXlO8FQboyQ" +
                "fMzaCOs3lv3kxvQBYRoLAahNWEwq03CJM3Mon2jTpR5SSCBffCxjHfls5qbdV6DobDKUaXLK" +
                "JTNR7OteY2Gv9qbEwcThewIyTjpguhBQRxIWKQZdkqRlYX4kI1nnWj7RE19xrKPPltQXGyGb" +
                "qNxFpJRbAQV+MaaCMVXultQYYCko2jQW2H0JVSaTt+sSqaiBqYHW1ZIYUwiFhRJbBRiIMU4c" +
                "IAQhN2Glji45Jx47BWoAKuNoDpBmpyUbbxD7jENfcN5dkqCsX986Z/DYwy9SMSaOeHLjKCQ1" +
                "TehEtT9s8OTBI+gPGu9KpE1aIR9c6hbZunEFre2t+rSiRZk4mEOTsJARCZOaAx0noJDEXmaj" +
                "+fkOTGSKB2CMwdzCAgaNzdugPKNJxqviskkselRzSFBTcPGN2rboZMmnUoVZmSCN1ePoDbAF" +
                "nrrjeHz8yteiruo4Hl6vPqNIC9VUc707KJtYSCOk1z67VeXBUjisDY/CHAdJimgO0UCUkptQ" +
                "zGVHbggE2Mbi5BO3YXGpr0qrlOoDBcINl2G99YdhguG+a0D5aykQTVYP1oVoxOmxRG4a+dbN" +
                "G/GGV12I/2d/pN3smNEgkmtURc+BQGwvU5l2oevMhu/B63cSOA1BmlVCakCAIczNLaAZNmmA" +
                "oJMY+rYmFSAQpv2mUTYxOdWJWCxJ6AuSVL9KPjH43OBx0yCYQdNgccmWZXo1oaq04HxlRdqk" +
                "STbkLgzFKhuoBa15DXoXp7tQWany34J8CFS5SzkDGh5WGsJYr6eaY736T1T8pCINZqPGcqbI" +
                "XYuesyZ5aOWsJhx8l7juEuHijoG6qvIFJGSTSKA1lXqCiDJtoY6OHLhh3aiQwcjgb12nS1FG" +
                "VANZqw5EQ13fpXeaFyBXBbua3GlgjsUVWowHFSYX64fCPUl7dCUA1KROf0gjenMtUDBiG5IO" +
                "1Q5EISPVTXlUpuqI83QSnaDmMRQTrLIpLQTFMlJG5SY2jFoHMPByo9ikuEY9DoG6+hkK1+Zj" +
                "jjGkTvGQbAILNMIKiE83QCN0SUpiIEUNaopZXAYZ0+JUlcGR2UU8OTOPjeumsTQzBFXUjfMD" +
                "QWVotIwvjQpS4yo9L2WoRZdkZFrA22yVzFDP7EHn2OP8u4C8K1NavE6gKJgZK9eswr0/24/D" +
                "swuoemNxDnb5UMMUcpLEj4VZ0sJAzcoH21aVKxfl6qTLGMJc3+ITf3UjPvq2V2B6zdT/VaDV" +
                "hi2CbHCSiJOh9IcDn0toOiRHK26RjWIkgYnJCVR1FYN0kdcnXU/WceZzko7kkQxFV3Tg4CFc" +
                "dc0XsDQYYPX4hBvWkSlEAu0tiklAUR8R0NkXf1JC4LDL0AQhSJlMZGpx+PARnLh1Dc54xnYY" +
                "Q3GYXk5y5gRUxMKtjt8wZdyppwcDi43rV+PcM5+JbFZOq4yeuxeG22zf/Ocf4rEnj6BXm6yw" +
                "E6w+0siRUqZc5axAaRjfZghorOBfv/9j7Hv4cayeXg1I5SFs6FcjRHo0ZNaiNM1i43k0dfCX" +
                "jAT+2xxOKGjn8guAsGZ6NR5+fBFfuPF2iG3Aapq4lGxh8e8sk445vfX+1WB+cQm/dOpOPPuZ" +
                "O9DvD1NhKJ/gmh32E9zN5IpxfOtfd+PWH+zB1OR4e36Fjj9AR12DY4Yby6VRTmIwObUC09Or" +
                "0yhj3/ogZV4tiQaJgVht81rYqkk2SUpucoVMxNSi23TIVQ0mJycwuWLc33wqJbJq5BDVnJfb" +
                "PfsJBYGWcOo2Y4AVcws4Zed2bDlmA2ZnF2MHPXVodXSjhLBg9coV2LnjONy1bz9Wr5qKmbkU" +
                "A7gl8/2S0cwJenpPYLNyVbxmFtdwmC1u2OWs8hHVyxbEzXU8JUhZt1YYEHK/nGWprPxbOGkC" +
                "6YiPXDcUtSreMNyJRdmca0I2OGnYWBy7YS3WrlwFWES5CWXzrUzWpOfqBILVU1M4Zv0aDNmR" +
                "co2erCjdlp8p/PRusRKbX+Lc7DhclKLKTaizpTJqolTLfVzTujMaapXJiINpojyRQqNz3jPV" +
                "HlcQWEhKyUtUjNncCh31BSJg+5Z1WD01Ads06gGURfGcUm4sY3pqEiedeKxrys4K8uKFxBxj" +
                "WsERFoCDFJfvR/LrjFoIXYA3GqT4UcvUIdUPOyAUlllLNELfjjpUoSSV0tA6UQ9Az+xJLkcK" +
                "/B/E1Xl/rmoQgWBychw7T9iMyhAmxnqp8jWq7udfrZnRqwmn7Njq6gIqd3AlAE7jCKBHkpUk" +
                "TtrlWrFiPKPppuSGtaA41sypOsIsO9sx8yB9U83+KVnpyAq5hImSK36ZVGlYsuQpZqreBbgH" +
                "F2SInPgXZfkBSlvb4ODsDE464VisX7MK+w8c8klgmqLSslhtJSKYX1rCujWrsGndatyz72FM" +
                "r14J4w95IMX8ZQwIqdlc7Ed4Qo3qj1NTKAnH4oyh8nSOYPmlV/K/47O6WgpCKg6pEAUN1eiu" +
                "MrtNMyE4UgwRjahDb+JUkdDi6k+qc0HMxp03GAwx3hOccuKx+O0XnYMnDs2gH4gvVUbUx21k" +
                "1+QLHwzGWK+H3/vNc/Hlv/0OHth/AIuLQ4yN9dLULlLKb9HKbyiwUBy3QroCJtDVqnTfPmAb" +
                "dPaHkeLB6PTfuSqNCBGTKluCVnHDHftBsUqWZ7NpPEuoFTCxsm4vP4yzNW1kGsXjsJmZeVxw" +
                "3mn4+BWvxqqpSVgrmF/so1dX7hQ7dQpWHENJlPRFSAPCGxawbbByahK9mnB4Zh5vuvLP8LVv" +
                "3YbVq1f6WaQmrR+1Zw6FUzsSeyn54RHk21u9u3EUB4MbxJ3RYl3BnlMSPz1dVenDJPLc04hq" +
                "LkB2XKsUhWzOJqQHiUoTtaCIo10YVpoowCV2n9sjg7vveQAfvfZvsDRswE0Dy+xVcuIVbmmw" +
                "N/QpF0UNQdg5a2OcUY2PjWHvfQ+hrty0x1whYeJO0NPRs5qEP/5QCsGXMMW+aRGnPabsWhEn" +
                "eLn6s2R11ShLIVbTYtVhZqJKlOITivzilz91z53vIoki98HNhGEZvpNcCBhfMYZ7HjyA//jp" +
                "A97A/IGabOMOglg1Nlj3YJHSuPpWI69jCfB65dQUVqxwPQLGmDjuGAr6xglZ5WyMVALT5ZrU" +
                "L+EL7c5jdKilpb34CP0BacQ4t/TuLlClcwRHHduaAVmv0ayEIVL5UyZsKvL78qKQQEwYmuri" +
                "xeRYjZWrV7rgLaKYVPYcjeRjjDUuZY5BsoSGROQOiGBGVfnxZRrtSH4SniGKcz/Fj1yOzGuc" +
                "MxR478TtlJZIklfoqUVHc5LVUdakoR+wbrbjlk7TxWj/vqF4wA35oXfOZiqHFrhCOK2CSPzA" +
                "jArwOyUtaqWCnBpunJ1aTVFgq3eb+OknrVPzDIFMlckISclWyMM3dySWS/IQzyPTExU5JYx+" +
                "8YWkzdiKHiJM6QQitb61dMx/y9AMa8VEN7/OxcBtEvVAYlCxWeNy+H9qA6JEW4S5+1ToONUW" +
                "Jw8PY/bpzx+MoiuRduN1MVqBQhabom66bwr0AmIhv6UQEnGCAmrzTCR5uZiiQiO/prqrghyJ" +
                "yhAXlNywS04YihBxa1q/IiHt7piXIB1nT0JltVJUQTSaap0ZwOr8sHDAW/m5yERvjjgLp+uV" +
                "z8kbq1gJipqYM/h5zohT3WPQkFYVL4ZxGaWz0MfZBmmbDzbt46TQqhUk/Qblr4kWsbYbMLDM" +
                "Z+a8fTGPgnW1XTVEhN0kaHWvd8lNKPZqKWOmpFxOrKVk3xcyXFHnFevmlNEFj7wOQZkLik0S" +
                "uuVezbzv6n9V5wmknlmJJ4zq3CD7/zKLXx7OHCtVIq1BH7piw+GQBe1zgdY4HS21z3Saesiu" +
                "qtblXJZEjyAemWVG0Bl/OQ/CksqZWUmS4tRHD60YvkluhN5OSVZIAyZW6Tyx6qK3KWtuLTCy" +
                "WkALX5UD8DKBbHvM5NEmvpHkh3RKOP8mHsapfFR2HInH9qwheH5YXMaQhGpddqAzdw4DqaEK" +
                "0a5Brmv4Xts6pNSfZPEp1RWYKUdOnUVyaS18NBytlA5kF6tpJUXMGJWTkKIXwjqw3wJGiuNq" +
                "KVm4WIN4Thw4u7+umxLqpgg7xb5E3gWx5AdOorvBQC9yHC3MWp6nXY9qb9UIZhnJupSVqlZ/" +
                "GnX2rI2azpK8QUJpBMlEXKTOkyfKT1IV9j8fRFeVpGGFZcANyZuEIpSSyJhR/Qb+CJOuWZdd" +
                "FuQOnVDqOdXUR0YRcmLzIJ3JydsHxJWWH0ejCaNsDsSIGTxty1dFI8kOJ3GngegjvYhz6Znn" +
                "+TMRQCVtNUeHyCxjnolHziCKnikgi1HWowe5aktLFTN1dmN5jGFXxWm5M+u7fl8RZOUMnsTd" +
                "dJ1BQH42qcpASUHsUNSKRSHOgm10WSHglnOQisWnNN9NtcQcfRJsrZvxOtFO9rgozm42hVhJ" +
                "wlmK3D1Xl0oVHNDZnYkO/Y5DZd19BnG2v66lcTGxXEH12KsVKI7I8Zg8/sXjB5N8Xps36SQr" +
                "U2enLpyfZxCsKeYAZltGOstsCi5SmFfA6eBLte2yo9FFsgPWOhezG3RlQV38uQHhq8tjE3UX" +
                "u9PCSofCNxyBXqJGnwPEBE3UtsnrBnmwLafujpj83RkDRh0+rA+dDNXJ7PxfzYs4RpMEnfM3" +
                "O5FOF7ztcCSCAqJ6DT61vX18IBIObZP85CI3tiDvdBnxxLstULk3oW56Rk8D+3n+GIywxjil" +
                "Pi4+t/a9DpRUDP+So1yGdGH8LtpAfW5QplFxw91nQEoxusC7E3C7QC66kpejPekcGIHOZnUi" +
                "/B8tPgD8b3+2ehfC8oW2AAAAAElFTkSuQmCC";
            byte[] bytes = Convert.FromBase64String(b64);
            using (MemoryStream ms = new MemoryStream(bytes))
            using (Image raw = Image.FromStream(ms))
            {
                return new Bitmap(raw);
            }
        }

        private static Image LockIcon()
        {
            Bitmap bmp = new Bitmap(20, 20);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (Pen pen = new Pen(Color.FromArgb(74, 111, 165), 1.8f))
                {
                    g.DrawArc(pen, 5, 2, 10, 10, 180, 180);
                    g.DrawRectangle(pen, 3, 8, 14, 10);
                }
            }
            return bmp;
        }

        private Panel CreatePasswordField(Panel parent, out TextBox box)
        {
            RoundedPanel wrap = new RoundedPanel();
            wrap.FillColor = Color.White;
            wrap.BorderColor = InputBorder;
            wrap.DrawBorder = true;
            wrap.CornerRadius = 7;
            TextBox inner = new TextBox();
            inner.UseSystemPasswordChar = true;
            inner.BorderStyle = BorderStyle.None;
            inner.Font = new Font("Segoe UI", 10f);
            inner.BackColor = Color.White;
            inner.ForeColor = TextPrimary;

            wrap.Tag = inner;
            inner.Enter += delegate { SetFieldFocus(wrap, true); };
            inner.Leave += delegate { SetFieldFocus(wrap, false); };
            wrap.Click += delegate { inner.Focus(); };
            wrap.Controls.Add(inner);

            Button eye = IconButton(EyeIcon(false), "Show");
            eye.BackColor = Color.White;
            eye.Click += delegate
            {
                inner.UseSystemPasswordChar = !inner.UseSystemPasswordChar;
                bool shown = !inner.UseSystemPasswordChar;
                eye.Image = EyeIcon(shown);
                toolTip.SetToolTip(eye, shown ? "Hide" : "Show");
                inner.Focus();
            };
            eyeButtons.Add(eye);
            wrap.Controls.Add(eye);
            wrap.Controls.SetChildIndex(eye, 0);

            parent.Controls.Add(wrap);
            roundedControls.Add(wrap);
            box = inner;
            return wrap;
        }

        private void LayoutPasswordField(Panel wrap, TextBox box, float scale)
        {
            int padL = (int)Math.Round(12 * scale);
            int padR = (int)Math.Round(6 * scale);
            int eyeSz = (int)Math.Round(26 * scale);

            Button eye = null;
            foreach (Control c in wrap.Controls)
            {
                if (c is Button) { eye = (Button)c; break; }
            }
            int rightReserve = padR + eyeSz + (int)Math.Round(6 * scale);
            int boxH = box.PreferredHeight;
            box.SetBounds(padL, (wrap.Height - boxH) / 2,
                Math.Max(60, wrap.Width - padL - rightReserve), boxH);
            if (eye != null)
            {
                eye.SetBounds(wrap.Width - padR - eyeSz,
                    (wrap.Height - eyeSz) / 2, eyeSz, eyeSz);
            }
            wrap.Invalidate();
        }

        private RoundedButton CreateStyledButton(
            string text,
            Color normalBg,
            Color hoverBg,
            Color pressedBg,
            Color fg,
            Color normalBorder,
            Color hoverBorder,
            bool bold)
        {
            RoundedButton b = new RoundedButton();
            b.Text = text;
            b.CornerRadius = 8;
            b.NormalBackColor = normalBg;
            b.HoverBackColor = hoverBg;
            b.PressedBackColor = pressedBg;
            b.ForeColor = fg;
            b.NormalBorderColor = normalBorder;
            b.HoverBorderColor = hoverBorder;
            b.Font = new Font("Segoe UI", 9.5f, bold ? FontStyle.Bold : FontStyle.Regular);
            return b;
        }

        // Icon-only flat button (no text), soft minimal style.
        private Button IconButton(Image image, string tip)
        {
            Button b = new Button();
            b.Image = image;
            b.Width = 24;
            b.Height = 24;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(241, 245, 249);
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

        private static void SetFieldFocus(RoundedPanel wrap, bool focused)
        {
            wrap.BorderColor = focused ? BrandBlue : InputBorder;
            wrap.BorderWidth = focused ? 1.5f : 1f;
            wrap.Invalidate();
        }

        private static Image EyeIcon(bool open)
        {
            Bitmap bmp = new Bitmap(22, 22);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                Color ink = open ? BrandBlue : TextMuted;
                using (System.Drawing.Drawing2D.GraphicsPath path =
                    new System.Drawing.Drawing2D.GraphicsPath())
                {
                    path.AddBezier(2f, 11f, 5.5f, 5f, 16.5f, 5f, 20f, 11f);
                    path.AddBezier(20f, 11f, 16.5f, 17f, 5.5f, 17f, 2f, 11f);
                    path.CloseFigure();
                    using (Pen pen = new Pen(ink, 1.6f))
                        g.DrawPath(pen, path);
                }
                if (open)
                {
                    using (Brush iris = new SolidBrush(BrandBlue))
                        g.FillEllipse(iris, 7.5f, 7.5f, 7f, 7f);
                    using (Brush pupil = new SolidBrush(BrandBlueDark))
                        g.FillEllipse(pupil, 9.5f, 9.5f, 3f, 3f);
                    using (Brush shine = new SolidBrush(Color.White))
                        g.FillEllipse(shine, 8.8f, 8.6f, 1.8f, 1.8f);
                }
                else
                {
                    using (Pen halo = new Pen(Color.White, 3.0f))
                        g.DrawLine(halo, 4f, 18f, 18f, 4f);
                    using (Pen slash = new Pen(ink, 1.7f))
                        g.DrawLine(slash, 4f, 18f, 18f, 4f);
                }
            }
            return bmp;
        }

        private static Image CopyIcon()
        {
            Bitmap bmp = new Bitmap(16, 16);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (Pen pen = new Pen(BrandBlue, 1.4f))
                {
                    g.DrawRectangle(pen, 5, 5, 8, 8);
                    g.DrawLine(pen, 10, 5, 10, 2);
                    g.DrawLine(pen, 10, 2, 2, 2);
                    g.DrawLine(pen, 2, 2, 2, 10);
                    g.DrawLine(pen, 2, 10, 5, 10);
                }
            }
            return bmp;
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
        // in the header plus an Update button.
        // No internet or no newer version: nothing appears.
        // On open, quietly check GitHub latest.json: a newer signed installer
        // or a newer signed agent shows the badge and the Update button.
        // No internet or nothing newer: nothing appears.
        private void CheckOnlineUpdate()
        {
            Thread t = new Thread(new ThreadStart(delegate()
            {
                try
                {
                    string json = Encoding.UTF8.GetString(
                        DownloadBytes(UpdateBaseUrl + "updates/latest.json", 65536));
                    string installerVer = JsonString(json, "installerVersion");
                    string latest = JsonString(json, "version");
                    string source = JsonString(json, "source");
                    string installerNew = installerVer.Length > 0 &&
                        CompareVersions(installerVer, AgentVersion) > 0
                        ? installerVer : "";
                    string agentNew = "";
                    if (latest.Length > 0 &&
                        source == "updates/" + latest + "/LabControlAgent.cs" &&
                        CompareVersions(latest, InstalledAgentVersion()) > 0)
                        agentNew = latest;
                    if (installerNew.Length == 0 && agentNew.Length == 0) return;
                    latestInstallerVersion = installerNew;
                    latestOnlineVersion = agentNew;
                    BeginInvoke(new Action(delegate { RefreshBadge(); }));
                }
                catch { }
            }));
            t.IsBackground = true;
            t.Start();
        }

        private void RefreshStatus()
        {
            bool installed = File.Exists(ExePath);
            installedNow = installed;
            bool config = File.Exists(ConfigPath);
            string state = ServiceState();
            bool running = installed && state == "RUNNING";
            if (running)
            {
                statusLabel.Text = L("Running", "চালু আছে");
                statusDotLabel.ForeColor = Color.FromArgb(74, 222, 128);
                statusPill.FillColor = Color.FromArgb(20, 63, 52);
                toolTip.SetToolTip(statusPill, L("Installed - This PC is ready.", "ইনস্টল করা আছে। এই PC প্রস্তুত।"));
            }
            else if (installed)
            {
                statusLabel.Text = L("Stopped", "বন্ধ");
                statusDotLabel.ForeColor = Color.FromArgb(251, 191, 36);
                statusPill.FillColor = Color.FromArgb(78, 52, 18);
                toolTip.SetToolTip(statusPill, L("Installed - Press Setup again to repair.", "ইনস্টল করা আছে। মেরামতের জন্য আবার সেটআপ চাপুন।"));
            }
            else
            {
                statusLabel.Text = L("Not installed", "ইনস্টল নেই");
                statusDotLabel.ForeColor = Color.FromArgb(147, 197, 253);
                statusPill.FillColor = Color.FromArgb(30, 54, 88);
                toolTip.SetToolTip(statusPill, L("Press Install to set up this PC.", "এই PC সেটআপ করতে ইনস্টল চাপুন।"));
            }
            installButton.Text = installed ? L("Setup again", "আবার সেটআপ") : L("Install", "ইনস্টল");
            saveButton.Enabled = config && !busy;
            uninstallButton.Enabled = installed && !busy;
            SetButtonsEnabled(!busy);

            NetworkInfo(out ipValue, out macValue);
            if (ipLabel != null)
            {
                ipLabel.Text = "IP: " + (ipValue.Length > 0 ? ipValue : L("not connected", "সংযোগ নেই"));
                macLabel.Text = "MAC: " + (macValue.Length > 0 ? macValue : "-");
            }
            if (config)
            {
                passphraseBox.Text = "";
                passwordBox.Text = "";
                confirmBox.Text = "";
                SetCue(passphraseBox, L("Leave empty to keep current", "খালি রাখলে আগেরটাই থাকবে"));
                SetCue(passwordBox, L("Leave empty to keep current", "খালি রাখলে আগেরটাই থাকবে"));
                SetCue(confirmBox, L("Leave empty to keep current", "খালি রাখলে আগেরটাই থাকবে"));
            }
            else
            {
                SetCue(passphraseBox, L("Choose a Master password", "একটি Master password দিন"));
                SetCue(passwordBox, L("This PC's sign-in PIN / password", "এই পিসির সাইন-ইন PIN / পাসওয়ার্ড"));
                SetCue(confirmBox, L("Type it again", "আবার লিখুন"));
            }
            LayoutAll();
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
            if (copyPcButton != null)
                copyPcButton.Enabled = enabled;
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
        // details & logs" link until the user asks for it, work
        // starts, or something goes wrong.
        private void ShowLog(bool show)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action<bool>(ShowLog), show);
                return;
            }
            if (logBox == null || detailsLink == null) return;
            detailsExpanded = show;
            logBox.Visible = show;
            progress.Visible = show;
            detailsLink.Text = show ? "\u25BE  Hide details & logs"
                : "\u25B8  Show details & logs";
            LayoutAll();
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
                    ShowMessage(L("Something went wrong:\n", "কিছু একটা ভুল হয়েছে:\n") + ex.Message +
                        L("\n\nThe previous agent, if any, was left as it was.", "\n\nআগের এজেন্ট (থাকলে) আগের মতোই আছে."),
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


        // ---------- PC sign-in gate ----------
        // Setup again, Save changes and Uninstall ask for this PC's sign-in
        // PIN/password. It is compared with the stored value (DPAPI,
        // LocalMachine, the same scheme the agent uses). It is never shown
        // or written anywhere; the boxes stay empty, and empty means
        // "keep current".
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

        private string StoredPasswordEnc()
        {
            try
            {
                if (!File.Exists(ConfigPath)) return null;
                foreach (string raw in File.ReadAllLines(ConfigPath))
                {
                    string line = raw.Trim();
                    if (line.StartsWith("passwordenc="))
                        return line.Substring(12).Trim();
                }
            }
            catch { }
            return null;
        }

        private static string DecryptPassword(string encBase64)
        {
            byte[] entropy = Encoding.UTF8.GetBytes("LabControl-v1");
            byte[] plain = ProtectedData.Unprotect(
                Convert.FromBase64String(encBase64), entropy,
                DataProtectionScope.LocalMachine);
            return Encoding.UTF8.GetString(plain);
        }

        private static bool SameSecret(string typed, string stored)
        {
            byte[] a = Encoding.UTF8.GetBytes(typed);
            byte[] b = Encoding.UTF8.GetBytes(stored);
            if (a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        private bool VerifySignInSecret()
        {
            // Repair a broken ACL BEFORE reading config, so an unreadable
            // config can never look like a first setup.
            if (Directory.Exists(Dir)) ResetAclTree();
            string enc = StoredPasswordEnc();
            if (enc == null)
            {
                if (File.Exists(ConfigPath))
                {
                    MessageBox.Show(
                        L("The existing config in " + Dir + " could not be read. Nothing was changed. Run this installer as administrator and try again.",
                            "আগের সেটিং (" + Dir + ") পড়া যায়নি। কিছু বদলানো হয়নি। অ্যাডমিন হিসেবে আবার চালান।"),
                        "Lab Control PC Setup",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                return true; // first setup: nothing to verify yet
            }
            if (enc.Length == 0) return true; // no sign-in secret stored

            string stored;
            try { stored = DecryptPassword(enc); }
            catch
            {
                MessageBox.Show(
                    L("The stored sign-in PIN/password could not be read. Nothing was changed. Run this installer as administrator and try again.",
                        "সংরক্ষিত PIN/পাসওয়ার্ড পড়া যায়নি। কিছু বদলানো হয়নি। অ্যাডমিন হিসেবে আবার চালান।"),
                    "Lab Control PC Setup",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            using (Form dlg = new Form())
            {
                dlg.Text = "Lab Control PC Setup";
                dlg.ClientSize = new Size(440, 212);
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.BackColor = PageBg;
                dlg.Font = new Font("Segoe UI", 9.5f);

                Label label = new Label();
                label.Text = L("Type this PC's sign-in PIN or password (the one the lock screen asks for).",
                    "এই PC-র সাইন-ইন PIN বা পাসওয়ার্ড দিন (লক স্ক্রিনে যেটা চায়)।");
                label.ForeColor = TextSecondary;
                label.BackColor = Color.Transparent;
                label.Location = new Point(20, 16);
                label.Size = new Size(400, 54);
                dlg.Controls.Add(label);

                RoundedPanel frame = new RoundedPanel();
                frame.FillColor = Color.White;
                frame.BorderColor = InputBorder;
                frame.DrawBorder = true;
                frame.CornerRadius = 8;
                frame.Location = new Point(20, 82);
                frame.Size = new Size(350, 40);
                dlg.Controls.Add(frame);

                TextBox box = new TextBox();
                box.BorderStyle = BorderStyle.None;
                box.Font = new Font("Segoe UI", 10f);
                box.BackColor = Color.White;
                box.ForeColor = TextPrimary;
                box.UseSystemPasswordChar = true;
                box.Location = new Point(12, 11);
                box.Width = 326;
                frame.Controls.Add(box);

                Button eye = IconButton(EyeIcon(false), "Show");
                eye.Location = new Point(380, 90);
                eye.Click += delegate
                {
                    box.UseSystemPasswordChar = !box.UseSystemPasswordChar;
                    bool shown = !box.UseSystemPasswordChar;
                    eye.Image = EyeIcon(shown);
                    toolTip.SetToolTip(eye, shown ? "Hide" : "Show");
                };
                dlg.Controls.Add(eye);

                RoundedButton cancel = CreateStyledButton(
                    L("Cancel", "বাতিল"), Color.White, Color.FromArgb(241, 245, 249),
                    Color.FromArgb(226, 232, 240), TextPrimary, InputBorder,
                    Color.FromArgb(148, 163, 184), false);
                cancel.DialogResult = DialogResult.Cancel;
                cancel.CornerRadius = 10;
                cancel.Size = new Size(120, 40);
                cancel.Location = new Point(440 - 20 - 120, 156);
                dlg.Controls.Add(cancel);

                RoundedButton ok = CreateStyledButton(
                    L("Continue", "চালিয়ে যান"), BrandBlue, Color.FromArgb(58, 92, 142),
                    Color.FromArgb(44, 72, 114), Color.White, BrandBlue,
                    Color.FromArgb(58, 92, 142), false);
                ok.DialogResult = DialogResult.OK;
                ok.CornerRadius = 10;
                ok.Size = new Size(120, 40);
                ok.Location = new Point(cancel.Left - 12 - 120, 156);
                dlg.Controls.Add(ok);

                dlg.AcceptButton = ok;
                dlg.CancelButton = cancel;
                if (dlg.ShowDialog(this) != DialogResult.OK)
                    return false;
                string typed = box.Text;
                box.Text = "";
                if (typed.Length == 0 || !SameSecret(typed, stored))
                {
                    MessageBox.Show(
                        L("The sign-in PIN/password is not correct. Nothing was changed.",
                            "সাইন-ইন PIN / পাসওয়ার্ড ভুল। কিছু বদলানো হয়নি।"),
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
        // (no inheritance), exactly two allow ACEs (SYSTEM +
        // Administrators, Full Control), no deny ACEs and no
        // Users/Everyone/Authenticated Users. Owner is written
        // separately (see ResetOne, 7.2.4).
        private static readonly SecurityIdentifier SidSystem =
            new SecurityIdentifier("S-1-5-18");
        private static readonly SecurityIdentifier SidAdmins =
            new SecurityIdentifier("S-1-5-32-544");

        // 7.2.4: a broken DACL can deny even an elevated
        // administrator the right to rewrite it. The token
        // privileges that override that (take ownership,
        // restore, backup) exist in an administrator/SYSTEM
        // token but are DISABLED by default; nothing enabled
        // them before, so the owner change failed silently,
        // the old broken ACL was restored, and verification
        // then reported the old ACL's missing SYSTEM ACE.
        [ThreadStatic]
        private static string lastAclError;

        internal static string LastAclError
        {
            get { return lastAclError ?? ""; }
        }

        private static readonly object AclPrivilegeGate =
            new object();
        private static bool aclPrivilegesTried;
        private static string aclPrivilegeError = "";

        [StructLayout(LayoutKind.Sequential)]
        private struct Luid
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TokenPrivileges
        {
            public uint PrivilegeCount;
            public Luid Luid;
            public uint Attributes;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool OpenProcessToken(
            IntPtr processHandle, uint desiredAccess,
            out IntPtr tokenHandle);

        [DllImport("advapi32.dll", SetLastError = true,
            CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool LookupPrivilegeValue(
            string systemName, string name, out Luid luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AdjustTokenPrivileges(
            IntPtr tokenHandle, bool disableAllPrivileges,
            ref TokenPrivileges newState, uint bufferLength,
            IntPtr previousState, IntPtr returnLength);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern uint SetNamedSecurityInfo(
            string objectName, int objectType,
            uint securityInformation, IntPtr ownerSid,
            IntPtr groupSid, IntPtr dacl, IntPtr sacl);

        // Enable the three privileges once per process.
        // Returns "" on success, otherwise why not (kept for
        // the log; the reset is still attempted, because a
        // healthy ACL needs no privilege at all).
        private static string EnableAclPrivileges()
        {
            lock (AclPrivilegeGate)
            {
                if (aclPrivilegesTried)
                    return aclPrivilegeError;
                aclPrivilegesTried = true;
                if (Environment.OSVersion.Platform !=
                        PlatformID.Win32NT)
                    return aclPrivilegeError =
                        "not Windows, privileges skipped";
                IntPtr token = IntPtr.Zero;
                try
                {
                    // TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY
                    if (!OpenProcessToken(GetCurrentProcess(),
                            0x0020 | 0x0008, out token))
                        return aclPrivilegeError =
                            "OpenProcessToken failed: " +
                            new Win32Exception(
                                Marshal.GetLastWin32Error())
                                .Message;
                    string[] names = {
                        "SeTakeOwnershipPrivilege",
                        "SeRestorePrivilege",
                        "SeBackupPrivilege"
                    };
                    List<string> failed = new List<string>();
                    foreach (string name in names)
                    {
                        Luid luid;
                        if (!LookupPrivilegeValue(null, name,
                                out luid))
                        {
                            failed.Add(name + " lookup: " +
                                new Win32Exception(
                                    Marshal.GetLastWin32Error())
                                    .Message);
                            continue;
                        }
                        TokenPrivileges tp =
                            new TokenPrivileges();
                        tp.PrivilegeCount = 1;
                        tp.Luid = luid;
                        tp.Attributes = 0x00000002;
                        bool ok = AdjustTokenPrivileges(token,
                            false, ref tp, 0, IntPtr.Zero,
                            IntPtr.Zero);
                        int err = Marshal.GetLastWin32Error();
                        // ERROR_NOT_ALL_ASSIGNED (1300): the
                        // call "succeeds" but the privilege is
                        // not in this token at all.
                        if (!ok || err == 1300)
                            failed.Add(name + ": " +
                                new Win32Exception(
                                    err == 0 ? 1300 : err)
                                    .Message);
                    }
                    aclPrivilegeError = failed.Count == 0 ? "" :
                        "could not enable " +
                        string.Join(", ", failed.ToArray());
                    return aclPrivilegeError;
                }
                catch (Exception ex)
                {
                    return aclPrivilegeError =
                        "EnableAclPrivileges: " +
                        ex.GetType().Name + ": " + ex.Message;
                }
                finally
                {
                    if (token != IntPtr.Zero)
                        CloseHandle(token);
                }
            }
        }

        // Owner-only write (OWNER_SECURITY_INFORMATION):
        // .NET SetAccessControl applies only the DACL
        // section, so the owner baked into Build*Security
        // was never actually written. With the privileges
        // above enabled this succeeds even when the current
        // DACL denies Administrators everything.
        private static void SetOwnerAdministrators(string path)
        {
            byte[] sidBytes =
                new byte[SidAdmins.BinaryLength];
            SidAdmins.GetBinaryForm(sidBytes, 0);
            IntPtr sidPtr = Marshal.AllocHGlobal(
                sidBytes.Length);
            try
            {
                Marshal.Copy(sidBytes, 0, sidPtr,
                    sidBytes.Length);
                // SE_FILE_OBJECT = 1,
                // OWNER_SECURITY_INFORMATION = 1.
                uint err = SetNamedSecurityInfo(path, 1, 1,
                    sidPtr, IntPtr.Zero, IntPtr.Zero,
                    IntPtr.Zero);
                if (err != 0)
                    throw new Win32Exception((int)err,
                        "setting owner to Administrators " +
                        "failed for " + path);
            }
            finally { Marshal.FreeHGlobal(sidPtr); }
        }

        private static string OwnerProblem(string path,
            bool isDir)
        {
            try
            {
                FileSystemSecurity sec = isDir
                    ? (FileSystemSecurity)Directory
                        .GetAccessControl(path,
                            AccessControlSections.Owner)
                    : File.GetAccessControl(path,
                        AccessControlSections.Owner);
                SecurityIdentifier owner = sec.GetOwner(
                    typeof(SecurityIdentifier))
                    as SecurityIdentifier;
                if (owner == null)
                    return "owner could not be read";
                if (owner.Value != "S-1-5-32-544")
                    return "owner is " + owner.Value +
                        ", expected Administrators " +
                        "S-1-5-32-544";
                return "";
            }
            catch (Exception ex)
            {
                return "could not read owner: " + ex.Message;
            }
        }

        private static DirectorySecurity BuildDirSecurity()
        {
            DirectorySecurity sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(true, false);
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
                    bool isSystem = sid == "S-1-5-18";
                    bool isAdmins = sid == "S-1-5-32-544";
                    // Creator Owner / TrustedInstaller ACEs are
                    // added by Windows itself and grant no
                    // ordinary user anything; accept them.
                    if (sid == "S-1-3-0" ||
                        sid == "S-1-5-80-956008885-3418522649-" +
                        "1831038044-1853292631-2271478464")
                        continue;
                    if (rule.AccessControlType !=
                            AccessControlType.Allow)
                    {
                        // A deny for SYSTEM/Administrators (or
                        // Everyone/Authenticated Users, which
                        // includes them) locks us out: unsafe.
                        // A deny for anyone else is harmless.
                        if (isSystem || isAdmins ||
                            sid == "S-1-1-0" ||
                            sid == "S-1-5-11")
                            return "deny ACE present for " + sid;
                        continue;
                    }
                    if (!isSystem && !isAdmins)
                        return "unexpected ACE for " + sid +
                            " (only SYSTEM S-1-5-18 and " +
                            "Administrators S-1-5-32-544 allowed)";
                    if ((rule.FileSystemRights &
                            FileSystemRights.FullControl) !=
                        FileSystemRights.FullControl)
                        return "rights for " + sid + " are " +
                            rule.FileSystemRights +
                            ", expected FullControl";
                    if (isSystem) system = true;
                    else admins = true;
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

        // Reset one file or folder (7.2.4): enable the ACL
        // privileges, write the owner (Administrators) on
        // its own, then write the exact DACL (SYSTEM +
        // Administrators Full Control, protected), then
        // verify owner + DACL read back and (for files)
        // actual readability. Any failure leaves the real
        // exception in LastAclError for the log and returns
        // false: an incomplete ACL is never reported as
        // success, and the previous broken ACL is never
        // restored over a partial repair.
        private static bool ResetOne(string path, bool isDir)
        {
            lastAclError = "";
            string privilegeError = EnableAclPrivileges();
            try
            {
                if (isDir)
                {
                    if (!Directory.Exists(path))
                    {
                        lastAclError =
                            "folder does not exist: " + path;
                        return false;
                    }
                    SetOwnerAdministrators(path);
                    Directory.SetAccessControl(path,
                        BuildDirSecurity());
                    string problem = OwnerProblem(path, true);
                    if (problem.Length == 0)
                        problem = SecurityLockdownProblem(
                            Directory.GetAccessControl(path));
                    if (problem.Length > 0)
                        throw new IOException(
                            "ACL verify failed for " + path +
                            ": " + problem);
                    // Actually enumerable by this process.
                    Directory.GetFiles(path);
                    return true;
                }
                if (!File.Exists(path))
                {
                    lastAclError =
                        "file does not exist: " + path;
                    return false;
                }
                SetOwnerAdministrators(path);
                File.SetAccessControl(path,
                    BuildFileSecurity());
                ClearReadOnly(path);
                string fileProblem = OwnerProblem(path, false);
                if (fileProblem.Length == 0)
                    fileProblem = SecurityLockdownProblem(
                        File.GetAccessControl(path));
                if (fileProblem.Length > 0)
                    throw new IOException(
                        "ACL verify failed for " + path +
                        ": " + fileProblem);
                if ((File.GetAttributes(path) &
                        FileAttributes.ReadOnly) != 0)
                    throw new IOException(
                        "read-only attribute could not be " +
                        "cleared on " + path);
                if (!CanReadFile(path))
                    throw new IOException(
                        "file still not readable after ACL " +
                        "reset: " + path);
                return true;
            }
            catch (Exception ex)
            {
                lastAclError = ex.GetType().Name + ": " +
                    ex.Message;
                if (ex.InnerException != null)
                    lastAclError += " (" +
                        ex.InnerException.GetType().Name +
                        ": " + ex.InnerException.Message + ")";
                if (privilegeError.Length > 0)
                    lastAclError += " [" + privilegeError + "]";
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
                if (!ok)
                    Log("WARNING: ACL reset of folder " + Dir +
                        " failed: " + LastAclError);
                string[] files;
                try { files = Directory.GetFiles(Dir); }
                catch { files = new string[0]; }
                foreach (string f in files)
                {
                    // Only the folder, config and agent exe are
                    // critical. A locked log or leftover file
                    // must never block setup/uninstall (7.2.2).
                    bool critical =
                        string.Equals(f, ConfigPath,
                            StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(f, ExePath,
                            StringComparison.OrdinalIgnoreCase);
                    if (!ResetOne(f, false))
                    {
                        // The real exception from ResetOne,
                        // not a re-read of the (possibly old)
                        // ACL (7.2.4).
                        Log("WARNING: ACL reset of " + f +
                            " failed: " + LastAclError +
                            (critical ? "." :
                                " (not critical, continuing)."));
                        if (critical) ok = false;
                    }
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

        // Returns true only when the whole tree is verified
        // locked to SYSTEM + Administrators (see ResetOne).
        private bool ProtectFolder()
        {
            return ResetAclTree();
        }

        private bool ProtectFile(string path)
        {
            if (!File.Exists(path)) return false;
            bool ok = ResetOne(path, false);
            if (!ok)
                Log("WARNING: could not lock down " + path +
                    ": " + LastAclError);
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
                if (passphrase.Length < 10)
                {
                    ShowMessage(L("The Master password must be at least 10 characters. Use a phrase, for example: amar lab pc 2027.",
                        "Master password কমপক্ষে ১০ অক্ষর হতে হবে। যেমন: amar lab pc 2027"),
                        MessageBoxIcon.Warning);
                    return false;
                }
                Cursor = Cursors.WaitCursor;
                try { token = DeriveToken(passphrase); }
                finally { Cursor = Cursors.Default; }
            }
            else if (!hasConfig || requireNew)
            {
                ShowMessage(L("Please type your Master password (the same on every PC and in the phone app).",
                    "অনুগ্রহ করে Master password লিখুন (সব পিসি ও ফোন অ্যাপে একই)।"),
                    MessageBoxIcon.Warning);
                return false;
            }
            if (password.Length == 0 && (!hasConfig || requireNew))
            {
                ShowMessage(L("Please enter this PC's sign-in PIN or password - whatever the lock screen asks for.",
                    "এই PC-র সাইন-ইন PIN বা পাসওয়ার্ড দিন - লক স্ক্রিনে যেটা চায়।"),
                    MessageBoxIcon.Warning);
                return false;
            }
            if (password.Length > 0 && password != confirm)
            {
                ShowMessage(L("The PIN/password does not match the second box. Please type it again.",
                    "PIN / পাসওয়ার্ড মিলছে না। আবার লিখুন।"),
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

        // The header Update button: a newer installer replaces this program
        // first; otherwise the newest signed agent is installed.
        private void DoHeaderUpdate()
        {
            if (latestInstallerVersion.Length > 0) DoSelfUpdate();
            else DoInstall();
        }

        // The installer replaces itself with the newer signed installer from
        // GitHub. The running exe is renamed (Windows allows that), the new one
        // takes its name and starts. Any failure puts the old exe back.
        private void DoSelfUpdate()
        {
            string self = Application.ExecutablePath;
            string next = self + ".new";
            string old = self + ".old";
            Log("Downloading the newer installer...");
            string json = Encoding.UTF8.GetString(
                DownloadBytes(UpdateBaseUrl + "updates/latest.json", 65536));
            string ver = JsonString(json, "installerVersion");
            string file = JsonString(json, "installer");
            string sigFile = JsonString(json, "installerSignature");
            if (ver.Length == 0 || file.Length == 0 || sigFile.Length == 0 ||
                CompareVersions(ver, AgentVersion) <= 0)
            {
                Log("This installer is already the latest version.");
                return;
            }
            byte[] data = DownloadBytes(UpdateBaseUrl + file, 8 * 1024 * 1024);
            string sig = Encoding.UTF8.GetString(
                DownloadBytes(UpdateBaseUrl + sigFile, 8192));
            if (!VerifySignature(data, sig))
                throw new Exception("the new installer's signature did not verify; nothing was changed");
            if (data.Length < 2 || data[0] != (byte)'M' || data[1] != (byte)'Z')
                throw new Exception("the download is not a Windows program; nothing was changed");
            // The published file must really be the version it claims.
            if (IndexOfBytes(data, Encoding.Unicode.GetBytes(ver)) < 0)
                throw new Exception("the published file is not version " + ver +
                    "; nothing was changed");
            File.WriteAllBytes(next, data);
            DeleteDirFile(old);
            File.Move(self, old);
            try { File.Move(next, self); }
            catch
            {
                try { File.Move(old, self); } catch { }
                throw;
            }
            Log("Installer updated to " + ver + ". Starting it...");
            BeginInvoke(new Action(delegate
            {
                try { Process.Start(self); } catch { }
                Application.Exit();
            }));
        }

        private static int IndexOfBytes(byte[] hay, byte[] needle)
        {
            for (int i = 0; i + needle.Length <= hay.Length; i++)
            {
                bool same = true;
                for (int j = 0; j < needle.Length; j++)
                {
                    if (hay[i + j] != needle[j]) { same = false; break; }
                }
                if (same) return i;
            }
            return -1;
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
            ShowMessage(L("Done. This PC is ready.\n\nYou never need to run this installer again: every later update arrives from the phone app; a red badge on the menu shows when one is available.\n\nOn the phone (same Wi-Fi) open the Lab Control app, enter the same Master password, then tap Discover to add this PC.",
                "সম্পন্ন। এই PC প্রস্তুত।\n\nএই installer আর চালাতে হবে না: পরের সব আপডেট ফোন অ্যাপ থেকেই যাবে। আপডেট থাকলে মেনুতে লাল চিহ্ন দেখাবে।\n\nফোনে (একই Wi-Fi) Lab Control অ্যাপ খুলে একই Master password দিন, তারপর Discover চাপুন।")
                + (ips.Length > 0 ? L("\n\nThis PC: ", "\n\nএই PC: ") + ips : ""),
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
                ShowMessage(L("Nothing to save. Type a new Master password or a new PIN/password first.",
                    "সংরক্ষণ করার কিছু নেই। আগে নতুন Master password বা নতুন PIN / পাসওয়ার্ড দিন।"),
                    MessageBoxIcon.Information);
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
                ? L("Saved. Remember to use the same Master password in the phone app.",
                    "সংরক্ষিত। ফোন অ্যাপে একই Master password ব্যবহার করুন।")
                : L("Saved, but the service did not restart. Press Setup again.",
                    "সংরক্ষিত, কিন্তু সার্ভিস চালু হয়নি। আবার সেটআপ চাপুন।"),
                running ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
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
            ShowMessage(L("Lab Control has been removed from this PC.\nYour Master password and PIN/password settings were kept, so installing again later is easy.",
                "Lab Control এই PC থেকে সরানো হয়েছে।\nMaster password ও PIN / পাসওয়ার্ড সেটিং রাখা হয়েছে, তাই পরে আবার ইনস্টল সহজ।"),
                MessageBoxIcon.Information);
        }
    }
}