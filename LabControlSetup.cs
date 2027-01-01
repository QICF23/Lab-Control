// Lab Control PC Setup - single-file installer.
// Embeds LabControlAgent.cs as a resource, compiles it on the PC with
// the built-in .NET Framework compiler, and installs it as the
// LabControl Windows service. Run it, enter the token and this PC's
// sign-in PIN/password, and press Install. Nothing else to unzip.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Lab Control PC Setup")]
[assembly: AssemblyProduct("Lab Control")]
[assembly: AssemblyVersion("5.41.0.0")]
[assembly: AssemblyFileVersion("5.41.0.0")]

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
                WindowsPrincipal p = new WindowsPrincipal(
                    WindowsIdentity.GetCurrent());
                return p.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }
    }

    internal class SetupForm : Form
    {
        internal const string AgentVersion = "5.41";
        private const string Dir = @"C:\ProgramData\LabControl";
        private static readonly string ExePath =
            Path.Combine(Dir, "LabControlAgent.exe");
        private static readonly string ConfigPath =
            Path.Combine(Dir, "config.txt");

        private Label statusLabel;
        private TextBox tokenBox;
        private TextBox passwordBox;
        private TextBox confirmBox;
        private Button installButton;
        private Button saveButton;
        private Button uninstallButton;
        private ProgressBar progress;
        private TextBox logBox;
        private bool busy;

        public SetupForm()
        {
            Text = "Lab Control PC Setup";
            Width = 560;
            Height = 640;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            Font = new Font("Segoe UI", 10f);
            BackColor = Color.White;
            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch { }

            Panel header = new Panel();
            header.Dock = DockStyle.Top;
            header.Height = 84;
            header.BackColor = Color.FromArgb(0, 105, 92);
            Controls.Add(header);

            Label title = new Label();
            title.Text = "Lab Control";
            title.Font = new Font("Segoe UI", 22f, FontStyle.Bold);
            title.ForeColor = Color.White;
            title.AutoSize = true;
            title.Location = new Point(22, 12);
            header.Controls.Add(title);

            Label sub = new Label();
            sub.Text = "PC Setup  •  Agent " + AgentVersion +
                "  •  " + Environment.MachineName;
            sub.ForeColor = Color.FromArgb(210, 240, 235);
            sub.AutoSize = true;
            sub.Location = new Point(24, 52);
            header.Controls.Add(sub);

            int y = 100;
            statusLabel = AddLabel("", 22, y, 500, true);
            y += 30;
            AddLabel("Use the SAME token on every PC and in the phone app. " +
                "The PIN/password is this PC's own sign-in PIN or password.",
                22, y, 500, false);
            y += 42;

            AddLabel("Secret token", 22, y, 300, true); y += 24;
            tokenBox = AddPasswordBox(22, y, 400);
            Button gen = AddButton("Generate", 432, y - 2, 92);
            gen.Click += delegate { tokenBox.Text = RandomToken(20); };
            y += 40;

            AddLabel("This PC's sign-in PIN / password", 22, y, 360, true);
            y += 24;
            passwordBox = AddPasswordBox(22, y, 400);
            y += 40;

            AddLabel("Type the PIN / password again", 22, y, 360, true);
            y += 24;
            confirmBox = AddPasswordBox(22, y, 400);
            y += 46;

            installButton = AddButton("Install", 22, y, 160);
            installButton.Height = 38;
            installButton.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
            installButton.BackColor = Color.FromArgb(0, 137, 123);
            installButton.ForeColor = Color.White;
            installButton.FlatStyle = FlatStyle.Flat;
            installButton.Click += delegate { if (VerifyCurrentToken()) RunAsync(DoInstall); };

            saveButton = AddButton("Save changes", 192, y, 150);
            saveButton.Height = 38;
            saveButton.Click += delegate { if (VerifyCurrentToken()) RunAsync(DoSaveChanges); };

            uninstallButton = AddButton("Uninstall", 352, y, 130);
            uninstallButton.Height = 38;
            uninstallButton.Click += delegate
            {
                if (!VerifyCurrentToken()) return;
                DialogResult r = MessageBox.Show(
                    "Remove the Lab Control agent from this PC?\n" +
                    "Your token and password settings will be kept, " +
                    "so installing again later is easy.",
                    "Lab Control PC Setup",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r == DialogResult.Yes) RunAsync(DoUninstall);
            };
            y += 50;

            progress = new ProgressBar();
            progress.Location = new Point(22, y);
            progress.Width = 502;
            progress.Height = 16;
            progress.Style = ProgressBarStyle.Continuous;
            Controls.Add(progress);
            y += 26;

            logBox = new TextBox();
            logBox.Multiline = true;
            logBox.ReadOnly = true;
            logBox.ScrollBars = ScrollBars.Vertical;
            logBox.Location = new Point(22, y);
            logBox.Width = 502;
            logBox.Height = 92;
            logBox.Font = new Font("Consolas", 8.5f);
            Controls.Add(logBox);

            RefreshStatus();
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

        private TextBox AddPasswordBox(int x, int y, int w)
        {
            TextBox box = new TextBox();
            box.Location = new Point(x, y);
            box.Width = w;
            box.Height = 28;
            box.UseSystemPasswordChar = true;
            Controls.Add(box);
            Button eye = AddButton("Show", x + w + 8, y - 2, 62);
            eye.Click += delegate
            {
                box.UseSystemPasswordChar = !box.UseSystemPasswordChar;
                eye.Text = box.UseSystemPasswordChar ? "Show" : "Hide";
            };
            return box;
        }

        private Button AddButton(string text, int x, int y, int w)
        {
            Button b = new Button();
            b.Text = text;
            b.Location = new Point(x, y);
            b.Width = w;
            b.Height = 30;
            Controls.Add(b);
            return b;
        }

        private void RefreshStatus()
        {
            bool installed = File.Exists(ExePath);
            bool config = File.Exists(ConfigPath);
            string state = ServiceState();
            string text;
            if (installed && state == "RUNNING")
                text = "Status: installed and running. This PC is ready.";
            else if (installed)
                text = "Status: installed, service is " +
                    (state.Length > 0 ? state.ToLowerInvariant() : "not running") +
                    ". Press Install to repair.";
            else
                text = "Status: not installed on this PC yet.";
            statusLabel.Text = text;
            installButton.Text = installed ? "Update / Repair" : "Install";
            saveButton.Enabled = config && !busy;
            uninstallButton.Enabled = installed && !busy;
            if (config)
            {
                tokenBox.Text = "";
                passwordBox.Text = "";
                confirmBox.Text = "";
                // Placeholders explain that empty means "keep current".
                SetCue(tokenBox, "Leave empty to keep the current token");
                SetCue(passwordBox, "Leave empty to keep current");
                SetCue(confirmBox, "Leave empty to keep current");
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

        private void RunAsync(Action work)
        {
            if (busy) return;
            busy = true;
            installButton.Enabled = false;
            saveButton.Enabled = false;
            uninstallButton.Enabled = false;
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
                    installButton.Enabled = true;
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
                MessageBox.Show(text, "Lab Control PC Setup",
                    MessageBoxButtons.OK, icon);
            }));
        }


        // ---------- current-token gate ----------
        // Once this PC is set up, the stored token and PIN/password
        // are never shown anywhere in this installer: the boxes stay
        // empty and empty means "keep current". Changing the token
        // or PIN/password, repairing, and uninstalling all require
        // typing the CURRENT token first, so someone who merely
        // opens this exe on the PC cannot see, change, or remove
        // anything. Only the token's SHA-256 hash is stored, so the
        // check compares hashes; the token itself is never read
        // back. Administrator rights (UAC) are still required too.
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

        private bool VerifyCurrentToken()
        {
            string hash = StoredTokenHash();
            if (string.IsNullOrEmpty(hash)) return true; // first setup
            using (Form dlg = new Form())
            {
                dlg.Text = "Lab Control PC Setup";
                dlg.Width = 420;
                dlg.Height = 210;
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.Font = new Font("Segoe UI", 10f);
                Label label = new Label();
                label.Text = "This PC is already set up. Type the " +
                    "current secret token to continue. The stored " +
                    "token and PIN/password are never shown.";
                label.Location = new Point(18, 14);
                label.Width = 370;
                label.Height = 52;
                dlg.Controls.Add(label);
                TextBox box = new TextBox();
                box.Location = new Point(18, 72);
                box.Width = 300;
                box.UseSystemPasswordChar = true;
                dlg.Controls.Add(box);
                Button eye = new Button();
                eye.Text = "Show";
                eye.Location = new Point(326, 70);
                eye.Width = 62;
                eye.Click += delegate
                {
                    box.UseSystemPasswordChar =
                        !box.UseSystemPasswordChar;
                    eye.Text = box.UseSystemPasswordChar
                        ? "Show" : "Hide";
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
                if (typed.Length == 0 ||
                    Sha256Hex(typed) != hash.ToLowerInvariant())
                {
                    MessageBox.Show(
                        "The current token is not correct. " +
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
        private void ProtectFolder()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                Run("icacls.exe", "\"" + Dir +
                    "\" /setowner \"*S-1-5-32-544\" /T /C /Q",
                    false);
                int code = Run("icacls.exe", "\"" + Dir +
                    "\" /inheritance:r " +
                    "/grant:r \"*S-1-5-18:(OI)(CI)F\" " +
                    "\"*S-1-5-32-544:(OI)(CI)F\" " +
                    "/remove:g \"*S-1-5-32-545\" \"*S-1-1-0\" " +
                    "\"*S-1-5-11\" /T /C /Q", false);
                if (code != 0)
                    Log("WARNING: could not fully lock down " +
                        Dir + " (icacls exit " + code + ").");
            }
            catch (Exception ex)
            {
                Log("WARNING: could not lock down " + Dir + ": " +
                    ex.Message);
            }
        }

        private void ProtectFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                int code = Run("icacls.exe", "\"" + path +
                    "\" /inheritance:r " +
                    "/grant:r \"*S-1-5-18:F\" " +
                    "\"*S-1-5-32-544:F\" " +
                    "/remove:g \"*S-1-5-32-545\" \"*S-1-1-0\" " +
                    "\"*S-1-5-11\" /C /Q", false);
                if (code != 0)
                    Log("WARNING: could not lock down " + path +
                        " (icacls exit " + code + ").");
            }
            catch (Exception ex)
            {
                Log("WARNING: could not lock down " + path + ": " +
                    ex.Message);
            }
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
                File.Copy(self, tmp, true);
                if (File.Exists(dest))
                {
                    string bak = dest + ".bak";
                    try { File.Delete(bak); } catch { }
                    File.Replace(tmp, dest, bak);
                    try { File.Delete(bak); } catch { }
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
            token = tokenBox.Text.Trim();
            password = passwordBox.Text;
            string confirm = confirmBox.Text;
            bool hasConfig = File.Exists(ConfigPath);
            if (token.Length == 0 && (!hasConfig || requireNew))
            {
                ShowMessage("Please enter a secret token, or press " +
                    "Generate. Use the same token on every PC and in " +
                    "the phone app.", MessageBoxIcon.Warning);
                return false;
            }
            if (token.Length > 0)
            {
                // A NEW token must be at least 16 characters.
                // Re-entering the token already stored on this PC
                // stays allowed at the old 10-character minimum,
                // and leaving the box empty keeps it, so existing
                // PCs are never broken by the stricter rule.
                string storedHash = StoredTokenHash();
                bool sameAsStored = storedHash != null &&
                    Sha256Hex(token) == storedHash;
                bool valid = token.Length >= 16 ||
                    (sameAsStored && token.Length >= 10);
                foreach (char ch in token)
                    if (!char.IsLetterOrDigit(ch) && ch != '-' && ch != '_')
                        valid = false;
                if (!valid)
                {
                    ShowMessage("A new token must be at least 16 " +
                        "characters: letters, digits, - and _ only. " +
                        "Press Generate, or leave the box empty to " +
                        "keep the current token.",
                        MessageBoxIcon.Warning);
                    return false;
                }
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
                ShowMessage("The PIN/password does not match the second " +
                    "box. Please type it again.", MessageBoxIcon.Warning);
                return false;
            }
            return true;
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
            // Lock the folder down BEFORE the config is written,
            // so the file never exists with the readable default
            // ACL, then set the file ACL explicitly as well.
            ProtectFolder();
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# Lab Control config - do not share this file");
            sb.AppendLine("port=8765");
            sb.AppendLine("tokenhash=" + tokenHash);
            sb.AppendLine("passwordenc=" + passwordEnc);
            File.WriteAllText(ConfigPath, sb.ToString(), Encoding.UTF8);
            ProtectFile(ConfigPath);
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

        private static string RandomToken(int length)
        {
            const string chars =
                "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789";
            byte[] bytes = new byte[length];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
                rng.GetBytes(bytes);
            StringBuilder sb = new StringBuilder();
            foreach (byte b in bytes) sb.Append(chars[b % chars.Length]);
            return sb.ToString();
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
            Directory.CreateDirectory(Dir);
            ProtectFolder();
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
            if (onlineAgent != null)
            {
                File.WriteAllBytes(sourcePath, onlineAgent);
            }
            else
            {
                using (Stream stream = Assembly.GetExecutingAssembly()
                    .GetManifestResourceStream("LabControlAgent.cs"))
                {
                    if (stream == null)
                        throw new Exception(
                            "Embedded agent source is missing.");
                    using (FileStream file = File.Create(sourcePath))
                        stream.CopyTo(file);
                }
            }
            string newExe = Path.Combine(Dir, "LabControlAgent.new.exe");
            Log("Compiling the agent...");
            int code = Run(csc,
                "/nologo /target:exe /out:\"" + newExe + "\"" +
                " /r:System.ServiceProcess.dll /r:System.Security.dll \"" +
                sourcePath + "\"", true);
            if (code != 0)
            {
                Log("Compile failed once - retrying...");
                Run("taskkill.exe", "/F /IM LabControlAgent.exe", false);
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
            code = Run(newExe, "--selftest", true);
            if (code != 0)
            {
                try { File.Delete(newExe); } catch { }
                throw new Exception("Self-test failed. " +
                    "The old agent was left untouched.");
            }
            SetProgress(50);

            if (File.Exists(ExePath)) File.Delete(ExePath);
            File.Move(newExe, ExePath);
            Log("Agent " + installedVersion + " installed.");

            WriteConfig(token, password);
            Log("Token and PIN/password saved (encrypted).");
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

            // This installer puts a known version in place, so a
            // pending-update marker or lock left by an earlier
            // app-sent update must not make the watchdog restore
            // the old backup exe over this install.
            try { File.Delete(Path.Combine(Dir,
                "update-pending.txt")); } catch { }
            try { File.Delete(Path.Combine(Dir,
                "update.lock")); } catch { }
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
                "enter the same token, then tap Discover to add this PC." +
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
                ShowMessage("Nothing to save. Type a new token or a new " +
                    "PIN/password first.", MessageBoxIcon.Information);
                return;
            }
            WriteConfig(token, password);
            StoreSelfCopy();
            ProtectFolder();
            Log("Saved. Restarting the service...");
            SetProgress(50);
            Run("sc.exe", "stop LabControl", false);
            WaitService("STOPPED", 10);
            FreePort();
            Run("sc.exe", "start LabControl", false);
            bool running = WaitService("RUNNING", 15);
            SetProgress(100);
            Log(running
                ? "Service restarted with the new settings."
                : "WARNING: service did not restart. Press Update / Repair.");
            ShowMessage(running
                ? "Saved. Remember to use the same token in the phone app."
                : "Saved, but the service did not restart. " +
                  "Press Update / Repair.",
                running ? MessageBoxIcon.Information
                        : MessageBoxIcon.Warning);
        }

        private void DoUninstall()
        {
            WaitForUpdateScript();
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
                "Your token and password settings were kept, so " +
                "installing again later is easy.",
                MessageBoxIcon.Information);
        }
    }
}
