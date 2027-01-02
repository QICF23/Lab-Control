// Lab Control Agent - local-network Windows control helper.
// Runs as a LocalSystem Windows service. Listens on TCP 8765 (LAN only,
// firewall-restricted at install time). A request must carry the shared
// secret token; only then does the agent ask Windows to show the sign-in
// screen (SendSAS) and type the stored account password on the Winlogon
// desktop from a SYSTEM helper process in the console session.
//
// The account password is stored DPAPI-encrypted (LocalMachine scope) in
// config.txt next to the exe, ACL-restricted to SYSTEM + Administrators.
// The token is stored only as a SHA-256 hash.
//
// Modes:
//   (no args)          run as Windows service
//   --setup [config]   interactive setup (token + password prompt)
//   --console [config] run listener in console (debugging)
//   --helper [config]  internal: type password on Winlogon desktop
//   --lockws / --sleep internal: lock or sleep inside the user session
//   --selftest         offline logic tests, prints SELFTEST OK
//
// Agent updates arrive from the phone app (POST /agent/update) as
// signed source code. The RSA signature is verified against the
// public key built into this file before anything is compiled or
// installed, so holding the shared token alone is never enough to
// run new code on the PC.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Win32;
using System.ServiceProcess;
using System.Text;
using System.Threading;

[assembly: AssemblyVersion("7.4.2.0")]
[assembly: AssemblyFileVersion("7.4.2.0")]

namespace LabControl
{
    internal class Config
    {
        public int Port = 8765;
        public string TokenHash = "";
        public string PasswordEnc = "";
        public string Path = "";
        // 1 = also accept the old token-in-body protocol (phone app
        // before 7.4.0). Turn to 0 once every phone is on 7.4.0+.
        public bool LegacyToken = true;

        public static Config Load(string path)
        {
            Config c = new Config();
            c.Path = path;
            string text = File.ReadAllText(path, Encoding.UTF8);
            return Parse(text, path);
        }

        public static Config Parse(string text, string path)
        {
            Config c = new Config();
            c.Path = path;
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                string val = line.Substring(eq + 1).Trim();
                if (key == "port") { int p; if (int.TryParse(val, out p)) c.Port = p; }
                else if (key == "tokenhash") c.TokenHash = val.ToLowerInvariant();
                else if (key == "passwordenc") c.PasswordEnc = val;
                else if (key == "legacytoken") c.LegacyToken = val != "0";
            }
            return c;
        }

        // Returns a plain reason when the config is unusable, else null.
        // A broken config must never make the service vanish silently:
        // the caller logs this reason before giving up.
        public string Validate()
        {
            if (Port < 1 || Port > 65535)
                return "config port is invalid: " + Port;
            if (string.IsNullOrEmpty(TokenHash))
                return "config has no tokenhash (run setup-again.bat)";
            if (TokenHash.Length != 64)
                return "config tokenhash is damaged (length " +
                    TokenHash.Length + ", expected 64; run setup-again.bat)";
            foreach (char ch in TokenHash)
            {
                bool hex = (ch >= '0' && ch <= '9') ||
                    (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F');
                if (!hex)
                    return "config tokenhash is damaged (not hex; " +
                        "run setup-again.bat)";
            }
            if (string.IsNullOrEmpty(PasswordEnc))
                return "config has no passwordenc (run setup-again.bat)";
            try { Convert.FromBase64String(PasswordEnc); }
            catch
            {
                return "config passwordenc is damaged (not base64; " +
                    "run setup-again.bat)";
            }
            return null;
        }

        public void Save()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# Lab Control config - do not share this file");
            sb.AppendLine("port=" + Port);
            sb.AppendLine("tokenhash=" + TokenHash);
            sb.AppendLine("passwordenc=" + PasswordEnc);
            sb.AppendLine("legacytoken=" + (LegacyToken ? "1" : "0"));
            string dir = System.IO.Path.GetDirectoryName(
                System.IO.Path.GetFullPath(Path));
            bool protectedDir = AclGuard.IsProtectedDir(dir);
            byte[] oldBytes = null;
            if (File.Exists(Path))
            {
                try { oldBytes = File.ReadAllBytes(Path); }
                catch { }
            }
            if (protectedDir)
            {
                // Lock the folder down BEFORE the secret is
                // written, so the file never exists with the
                // readable default ProgramData ACL. If the ACL
                // cannot be set, refuse to save at all: the old
                // config (if any) stays untouched instead of a
                // new secret landing in a readable file.
                Directory.CreateDirectory(dir);
                if (!AclGuard.Repair(dir))
                    throw new IOException(
                        "could not lock down " + dir +
                        " (SYSTEM + Administrators only), so the " +
                        "config was not saved. Run setup as " +
                        "administrator and try again.");
                AclGuard.PrepareWritableFile(Path);
            }
            try
            {
                File.WriteAllText(Path, sb.ToString(),
                    Encoding.UTF8);
            }
            catch (UnauthorizedAccessException)
            {
                // A read-only attribute or a broken file ACL
                // (owner SYSTEM, deny ACE) can refuse the write
                // even for Administrators (reported 2027-01-01).
                // Delete and recreate: the fresh file inherits
                // the locked-down folder ACL.
                AclGuard.PrepareWritableFile(Path);
                File.Delete(Path);
                File.WriteAllText(Path, sb.ToString(),
                    Encoding.UTF8);
            }
            if (protectedDir && !AclGuard.Repair(dir))
            {
                // The post-write repair failed: do not leave the
                // new secret in a file whose ACL is not proven.
                // Restore the previous config (or remove the new
                // one) and report the save as failed.
                try
                {
                    AclGuard.PrepareWritableFile(Path);
                    if (oldBytes != null)
                        File.WriteAllBytes(Path, oldBytes);
                    else if (File.Exists(Path))
                        File.Delete(Path);
                    AclGuard.Repair(dir);
                }
                catch { }
                throw new IOException(
                    "could not lock down " + dir +
                    " after writing the config, so the previous " +
                    "config was restored and the save failed. " +
                    "Run setup as administrator and try again.");
            }
        }
    }

    internal static class Log
    {
        private static readonly object Gate = new object();
        private static int fallbackAclDone = 0;
        public static bool ToConsole = false;

        public static void Write(string message)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message;
            lock (Gate)
            {
                bool written = false;
                try
                {
                    string dir = AppDomain.CurrentDomain.BaseDirectory;
                    string logPath = System.IO.Path.Combine(dir,
                        "agent.log");
                    try
                    {
                        File.AppendAllText(logPath,
                            line + Environment.NewLine, Encoding.UTF8);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        // Read-only attribute / broken ACL on the
                        // log must not silence logging.
                        AclGuard.ClearReadOnly(logPath);
                        File.AppendAllText(logPath,
                            line + Environment.NewLine, Encoding.UTF8);
                    }
                    written = true;
                }
                catch { }
                if (!written)
                {
                    // The exe folder may be unwritable in odd states; the
                    // log must still land somewhere install.bat can show.
                    try
                    {
                        string dir = System.IO.Path.Combine(
                            Environment.GetFolderPath(
                                Environment.SpecialFolder.CommonApplicationData),
                            "LabControl");
                        Directory.CreateDirectory(dir);
                        File.AppendAllText(
                            System.IO.Path.Combine(dir, "agent.log"),
                            line + Environment.NewLine, Encoding.UTF8);
                        // A freshly created fallback folder would
                        // inherit the readable ProgramData ACL; lock
                        // it down once.
                        if (Interlocked.Exchange(
                                ref fallbackAclDone, 1) == 0)
                            AclGuard.Repair(dir);
                    }
                    catch { }
                }
                if (ToConsole) { try { Console.WriteLine(line); } catch { } }
            }
        }

        // Startup failures also go to the Windows Event Log, so even if
        // agent.log cannot be written the reason is never lost.
        public static void Fatal(string message)
        {
            Write("FATAL: " + message);
            try
            {
                if (!EventLog.SourceExists("LabControlAgent"))
                    EventLog.CreateEventSource("LabControlAgent", "Application");
                EventLog.WriteEntry("LabControlAgent", message,
                    EventLogEntryType.Error);
            }
            catch { }
        }
    }

    // Folder ACL guard. C:\ProgramData\LabControl holds config.txt
    // (token hash + DPAPI-encrypted sign-in password), the logs and
    // the exes. DPAPI LocalMachine can be decrypted by ANY local
    // process, so the real protection is this ACL: SYSTEM and
    // Administrators only, inheritance removed, applied to the whole
    // tree (/T) so files created before the ACL was fixed (older
    // installs) are covered too. Well-known SIDs are used instead of
    // account names so it also works on localised Windows:
    // S-1-5-18 SYSTEM, S-1-5-32-544 Administrators,
    // S-1-5-32-545 Users, S-1-1-0 Everyone, S-1-5-11 Authenticated
    // Users. New files the agent creates afterwards inherit the
    // restricted folder ACL.
    internal static class AclGuard
    {
        public static string ProtectedDir()
        {
            return System.IO.Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.CommonApplicationData),
                "LabControl");
        }

        public static bool IsProtectedDir(string dir)
        {
            try
            {
                string a = System.IO.Path.GetFullPath(dir)
                    .TrimEnd('\\');
                string b = System.IO.Path.GetFullPath(ProtectedDir())
                    .TrimEnd('\\');
                return string.Equals(a, b,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static bool RepairIfProtected(string dir)
        {
            if (!IsProtectedDir(dir)) return true;
            return Repair(dir);
        }

        // Files the agent/installer own inside the protected
        // folder. A read-only attribute on any of them makes
        // later writes fail with "Access denied" even for
        // Administrators, so repairs clear it on these known
        // names only (never on unrelated user files).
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

        public static void ClearReadOnly(string path)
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

        internal static DirectorySecurity BuildDirSecurity()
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

        internal static FileSecurity BuildFileSecurity()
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
        internal static string SecurityLockdownProblem(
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

        internal static bool SecurityIsLockedDown(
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
        internal static bool ResetOne(string path, bool isDir)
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

        // Make one existing file writable by SYSTEM +
        // Administrators again: take ownership, grant full
        // control, drop grant AND deny ACEs for ordinary users
        // (a leftover deny ACE for Authenticated Users blocks
        // even an elevated administrator), then clear the
        // read-only attribute. Best effort, never throws.
        public static void PrepareWritableFile(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) ||
                    !File.Exists(path)) return;
                if (Environment.OSVersion.Platform ==
                        PlatformID.Win32NT)
                    ResetOne(path, false);
                ClearReadOnly(path);
            }
            catch { }
        }

        // Returns true when icacls succeeded. Never throws and never
        // blocks for long: a failed repair must not stop the agent
        // from starting, but it is logged by the caller.
        public static bool Repair(string dir)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
                return false;
            try
            {
                if (string.IsNullOrEmpty(dir) ||
                    !Directory.Exists(dir)) return false;
                if (System.IO.Path.GetFullPath(dir)
                        .TrimEnd('\\').Length <= 2) return false;
                // Folder first, then every file in it (known
                // names and anything else present), each reset
                // and verified. The service exe and config must
                // end up readable or the repair is a failure.
                bool ok = ResetOne(dir, true);
                if (!ok)
                    Log.Write("WARNING: ACL reset of folder " +
                        dir + " failed: " + LastAclError);
                string[] files;
                try { files = Directory.GetFiles(dir); }
                catch { files = new string[0]; }
                foreach (string f in files)
                {
                    string fn = System.IO.Path.GetFileName(f);
                    bool critical =
                        fn.Equals("config.txt",
                            StringComparison.OrdinalIgnoreCase) ||
                        fn.Equals("LabControlAgent.exe",
                            StringComparison.OrdinalIgnoreCase);
                    if (!ResetOne(f, false))
                    {
                        Log.Write("WARNING: ACL reset of " + f +
                            " failed: " + LastAclError +
                            (critical ? "." :
                                " (not critical, continuing)."));
                        if (critical) ok = false;
                    }
                    ClearReadOnly(f);
                }
                foreach (string name in KnownFiles)
                    ClearReadOnly(System.IO.Path.Combine(dir, name));
                string cfg = System.IO.Path.Combine(dir,
                    "config.txt");
                if (File.Exists(cfg) && !CanReadFile(cfg))
                    ok = false;
                string exe = System.IO.Path.Combine(dir,
                    "LabControlAgent.exe");
                if (File.Exists(exe) && !CanReadFile(exe))
                    ok = false;
                return ok;
            }
            catch (Exception ex)
            {
                Log.Write("WARNING: ACL repair of " + dir +
                    " failed: " + ex.GetType().Name + ": " +
                    ex.Message);
                return false;
            }
        }

        private static bool RunIcacls(string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(
                    "icacls.exe", args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    // Read both streams on side threads: reading
                    // stdout to the end first can deadlock when
                    // the child fills the stderr pipe, and the
                    // timeout below would never be reached - the
                    // service then hangs in START_PENDING and
                    // never listens (reported 2027-01-01).
                    Thread tOut = new Thread(new ThreadStart(delegate
                    {
                        try { p.StandardOutput.ReadToEnd(); }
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
                    if (!p.WaitForExit(15000))
                    {
                        try { p.Kill(); } catch { }
                        return false;
                    }
                    tOut.Join(2000);
                    tErr.Join(2000);
                    return p.ExitCode == 0;
                }
            }
            catch { return false; }
        }
    }

    // Per-remote-IP token failure counter with exponential lockout:
    // 5 failures lock that IP out for 60 s, doubling each time
    // (60, 120, 240, capped at 300 s). The token is checked
    // FIRST: a correct token always succeeds and resets the
    // counter, even during a lockout - after a token change the
    // phone's old-token retries must not lock out the new correct
    // token (reported 2027-01-01). The lock only slows down
    // wrong guesses: a wrong token during a lockout is refused
    // as Locked and does not extend the lock.
    internal static class TokenGuard
    {
        internal const int Ok = 0;
        internal const int Bad = 1;
        internal const int Locked = 2;

        private class Entry
        {
            public int Failures;
            public int LockLevel;
            public DateTime LockedUntilUtc = DateTime.MinValue;
            public DateTime LastSeenUtc = DateTime.UtcNow;
        }

        private static readonly object Gate = new object();
        private static readonly Dictionary<string, Entry> Entries =
            new Dictionary<string, Entry>();

        internal static int Check(string remote, string token,
            string expectedHash, out int lockedSeconds)
        {
            return Evaluate(remote, Crypto.TokenMatches(token, expectedHash),
                out lockedSeconds);
        }

        // Lockout bookkeeping for one request whose credential check
        // was already done by the caller.
        internal static int Evaluate(string remote, bool matched,
            out int lockedSeconds)
        {
            lockedSeconds = 0;
            string key = string.IsNullOrEmpty(remote) ? "?" : remote;
            lock (Gate)
            {
                Entry e;
                if (!Entries.TryGetValue(key, out e))
                {
                    if (Entries.Count > 1024) Purge();
                    e = new Entry();
                    Entries[key] = e;
                }
                e.LastSeenUtc = DateTime.UtcNow;
                DateTime now = DateTime.UtcNow;
                if (matched)
                {
                    e.Failures = 0;
                    e.LockLevel = 0;
                    e.LockedUntilUtc = DateTime.MinValue;
                    return Ok;
                }
                if (now < e.LockedUntilUtc)
                {
                    lockedSeconds = (int)Math.Ceiling(
                        (e.LockedUntilUtc - now).TotalSeconds);
                    return Locked;
                }
                e.Failures++;
                if (e.Failures >= 5)
                {
                    int seconds = 60 << Math.Min(e.LockLevel, 2);
                    if (seconds > 300) seconds = 300;
                    e.LockLevel++;
                    e.Failures = 0;
                    e.LockedUntilUtc = now.AddSeconds(seconds);
                    lockedSeconds = seconds;
                    return Locked;
                }
                return Bad;
            }
        }

        private static void Purge()
        {
            List<string> dead = new List<string>();
            DateTime now = DateTime.UtcNow;
            foreach (KeyValuePair<string, Entry> kv in Entries)
                if (kv.Value.LockedUntilUtc <= now &&
                    kv.Value.Failures == 0)
                    dead.Add(kv.Key);
            foreach (string k in dead) Entries.Remove(k);
        }
    }

    // One-time nonces for signed requests (protocol 7.4.0+). A nonce
    // lives 30 seconds and is removed the first time it is used, so a
    // captured request cannot be replayed.
    internal static class LanNonces
    {
        private static readonly object Gate = new object();
        private static readonly Dictionary<string, DateTime> Pending =
            new Dictionary<string, DateTime>();

        // Null when too many nonces are waiting (flood guard).
        internal static string Issue()
        {
            byte[] b = new byte[16];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
                rng.GetBytes(b);
            string n = Convert.ToBase64String(b);
            lock (Gate)
            {
                DateTime now = DateTime.UtcNow;
                foreach (string k in new List<string>(Pending.Keys))
                    if (Pending[k] < now) Pending.Remove(k);
                if (Pending.Count >= 256) return null;
                Pending[n] = now.AddSeconds(30);
            }
            return n;
        }

        internal static bool Consume(string nonce)
        {
            if (string.IsNullOrEmpty(nonce)) return false;
            lock (Gate)
            {
                DateTime exp;
                if (!Pending.TryGetValue(nonce, out exp)) return false;
                Pending.Remove(nonce);
                return exp >= DateTime.UtcNow;
            }
        }
    }

    internal static class Crypto
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("LabControl-v1");

        public static string Sha256Hex(string text)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
                StringBuilder sb = new StringBuilder();
                foreach (byte b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        internal static byte[] HexToBytes(string hex)
        {
            byte[] b = new byte[hex.Length / 2];
            for (int i = 0; i < b.Length; i++)
                b[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return b;
        }

        internal static string BytesToHex(byte[] data)
        {
            StringBuilder sb = new StringBuilder(data.Length * 2);
            foreach (byte b in data) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        internal static string Sha256HexBytes(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
                return BytesToHex(sha.ComputeHash(data));
        }

        internal static string Sha256FileHex(string path)
        {
            using (FileStream fs = File.OpenRead(path))
            using (SHA256 sha = SHA256.Create())
                return BytesToHex(sha.ComputeHash(fs));
        }

        internal static byte[] HmacSha256(byte[] key, string message)
        {
            using (HMACSHA256 h = new HMACSHA256(key))
                return h.ComputeHash(Encoding.UTF8.GetBytes(message));
        }

        // The signed text. Every field is bound: the method, the exact
        // request target (with query), the one-time nonce and the hash
        // of the body.
        internal static string MacPayload(string method, string target,
            string nonce, string bodyHashHex)
        {
            return "LC1\n" + method + "\n" + target + "\n" + nonce +
                "\n" + bodyHashHex;
        }

        // key = SHA-256(token) = the stored tokenhash (32 bytes).
        internal static bool MacMatches(string tokenHashHex, string method,
            string target, string nonce, string bodyHashHex, string macB64)
        {
            if (string.IsNullOrEmpty(tokenHashHex) ||
                tokenHashHex.Length != 64) return false;
            byte[] expect = HmacSha256(HexToBytes(tokenHashHex),
                MacPayload(method, target, nonce, bodyHashHex));
            byte[] got;
            try { got = Convert.FromBase64String(macB64); }
            catch { return false; }
            if (got.Length != expect.Length) return false;
            int diff = 0;
            for (int i = 0; i < got.Length; i++) diff |= got[i] ^ expect[i];
            return diff == 0;
        }

        // XOR key stream from HMAC(key, nonce, counter). Used only to hide
        // the NEW password inside /password/change; the body itself is
        // already authenticated by the MAC.
        internal static byte[] XorStream(byte[] key, string nonce, byte[] data)
        {
            byte[] output = new byte[data.Length];
            int pos = 0;
            for (int counter = 0; pos < data.Length; counter++)
            {
                byte[] block = HmacSha256(key, "LC1-ENC\n" + nonce + "\n" +
                    counter.ToString(
                        System.Globalization.CultureInfo.InvariantCulture));
                for (int i = 0; i < block.Length && pos < data.Length; i++, pos++)
                    output[pos] = (byte)(data[pos] ^ block[i]);
            }
            return output;
        }

        public static bool TokenMatches(string supplied, string expectedHash)
        {
            if (string.IsNullOrEmpty(supplied) || string.IsNullOrEmpty(expectedHash)) return false;
            string actual = Sha256Hex(supplied);
            if (actual.Length != expectedHash.Length) return false;
            int diff = 0;
            for (int i = 0; i < actual.Length; i++) diff |= actual[i] ^ expectedHash[i];
            return diff == 0;
        }

        public static string EncryptPassword(string password)
        {
            byte[] plain = Encoding.UTF8.GetBytes(password);
            byte[] enc = ProtectedData.Protect(plain, Entropy, DataProtectionScope.LocalMachine);
            return Convert.ToBase64String(enc);
        }

        public static string DecryptPassword(string encBase64)
        {
            byte[] enc = Convert.FromBase64String(encBase64);
            byte[] plain = ProtectedData.Unprotect(enc, Entropy, DataProtectionScope.LocalMachine);
            return Encoding.UTF8.GetString(plain);
        }

        public static string RandomToken(int length)
        {
            const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789";
            byte[] bytes = new byte[length];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
                rng.GetBytes(bytes);
            StringBuilder sb = new StringBuilder();
            foreach (byte b in bytes) sb.Append(chars[b % chars.Length]);
            return sb.ToString();
        }
    }

    internal class AgentService : ServiceBase
    {
        private AgentServer server;
        private string configPath;

        public AgentService(string configPath)
        {
            this.configPath = configPath;
            ServiceName = "LabControl";
        }

        protected override void OnStart(string[] args)
        {
            // Listen FIRST, repair the folder ACL afterwards on a
            // background thread. The 5.40 order (icacls /T before
            // the listener) could keep the service in
            // START_PENDING past the SCM timeout when icacls was
            // slow or hung, so the PC never answered the app
            // (reported 2027-01-01). The ACL still gets repaired
            // on every start, seconds later, and the installer
            // also locks the folder down before writing config.
            Log.Write("Service starting. Config: " + configPath);
            try
            {
                if (!File.Exists(configPath))
                    throw new InvalidOperationException(
                        "config file not found: " + configPath +
                        " (run install.bat or setup-again.bat)");
                Config cfg = Config.Load(configPath);
                string problem = cfg.Validate();
                if (problem != null)
                    throw new InvalidOperationException(problem);
                Log.Write("Config OK. Port " + cfg.Port +
                    ", token and password present.");
                server = new AgentServer(cfg);
                server.Start();
                Log.Write("Service started, listening on port " + cfg.Port);
                string cfgPathCopy = configPath;
                Thread acl = new Thread(new ThreadStart(delegate
                {
                    bool aclOk = false;
                    try
                    {
                        string cfgDir = Path.GetDirectoryName(
                            Path.GetFullPath(cfgPathCopy));
                        aclOk = AclGuard.Repair(cfgDir);
                        string baseDir =
                            AppDomain.CurrentDomain.BaseDirectory;
                        if (!string.Equals(
                                Path.GetFullPath(baseDir).TrimEnd('\\'),
                                Path.GetFullPath(cfgDir).TrimEnd('\\'),
                                StringComparison.OrdinalIgnoreCase))
                            aclOk = AclGuard.Repair(baseDir) && aclOk;
                    }
                    catch { }
                    Log.Write(aclOk
                        ? "Folder ACL checked: SYSTEM + Administrators only."
                        : "WARNING: folder ACL repair did not fully " +
                          "succeed; config may be readable by other users.");
                }));
                acl.IsBackground = true;
                acl.Start();
                Config startedCfg = cfg;
                Thread afterStart = new Thread(new ThreadStart(
                    delegate
                    {
                        AgentServer.AfterServiceStart(startedCfg);
                    }));
                afterStart.IsBackground = true;
                afterStart.Start();
            }
            catch (Exception ex)
            {
                // Never die quietly: log the exact reason, then let the
                // service manager record the failure (recovery restart
                // and the Event Log entry both depend on it).
                Log.Fatal("Service could not start: " + ex.Message);
                throw;
            }
        }

        protected override void OnStop()
        {
            Log.Write("Service stopping.");
            if (server != null) server.Stop();
            Log.Write("Service stopped");
        }
    }

    internal class AgentServer
    {
        internal const string AgentVersion = "7.4.2";

        private readonly Config cfg;
        private TcpListener listener;
        private Thread thread;
        private volatile bool running;
        private static readonly object UnlockGate = new object();
        private static readonly object PasswordChangeGate = new object();
        // At most 16 connections at once; extra ones are closed
        // immediately instead of each holding a thread forever
        // (slow-loris). The phone needs only a few at a time.
        private static readonly SemaphoreSlim ConnectionSlots =
            new SemaphoreSlim(16, 16);
        // At most 4 connections may sit in the post-response
        // body-drain phase at once (see HandleClient finally):
        // draining protects the response from a TCP RST, but it
        // must never be usable to exhaust connection slots or
        // threads (reported 2027-01-01).
        private static readonly SemaphoreSlim DrainSlots =
            new SemaphoreSlim(4, 4);
        private static int rejectedConnections = 0;

        public AgentServer(Config cfg) { this.cfg = cfg; }

        public void Start()
        {
            Log.Write("Opening TCP port " + cfg.Port + " ...");
            listener = new TcpListener(IPAddress.Any, cfg.Port);
            try { listener.Start(); }
            catch (SocketException ex)
            {
                // AddressAlreadyInUse: another process already holds
                // the port, so this service cannot start.
                if (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
                    throw new InvalidOperationException(
                        "port " + cfg.Port + " is already in use by " +
                        "another process. Close that process (or restart " +
                        "the PC) and start the service again.", ex);
                throw;
            }
            Log.Write("Port " + cfg.Port + " is open.");
            WriteVersionFile();
            running = true;
            thread = new Thread(AcceptLoop);
            thread.IsBackground = true;
            thread.Start();
            Thread sync = new Thread(InstallerSyncLoop);
            sync.IsBackground = true;
            sync.Start();
        }

        public void Stop()
        {
            running = false;
            try { listener.Stop(); } catch { }
        }

        private void AcceptLoop()
        {
            while (running)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch { if (!running) break; continue; }
                if (!ConnectionSlots.Wait(0))
                {
                    int n = Interlocked.Increment(
                        ref rejectedConnections);
                    if (n == 1 || n % 100 == 0)
                        Log.Write("Connection limit reached; " +
                            "refused connection #" + n + ".");
                    try { client.Close(); } catch { }
                    continue;
                }
                try
                {
                    Thread t = new Thread(HandleClient);
                    t.IsBackground = true;
                    t.Start(client);
                }
                catch
                {
                    ConnectionSlots.Release();
                    try { client.Close(); } catch { }
                }
            }
        }

        // Bytes of request body not yet read on this connection thread.
        // -1 = unknown (chunked). Used to drain before closing so an
        // early rejection is not destroyed by a TCP RST.
        [ThreadStatic]
        private static long unreadBodyBytes;

        // Whether this connection proved the token. Only an
        // authenticated rejection (e.g. a large upload refused
        // for its name/size) earns the long drain that lets the
        // phone finish sending and read the real error; an
        // unauthenticated body is drained briefly at most.
        [ThreadStatic]
        private static bool tokenProved;

        private void HandleClient(object state)
        {
            TcpClient client = (TcpClient)state;
            unreadBodyBytes = 0;
            tokenProved = false;
            string remote = "?";
            // Absolute deadline for the header + small-body phase:
            // a client dripping one byte every few seconds cannot
            // hold this connection (and its slot) past 15 s. Large
            // authenticated file transfers get their own, size-
            // based deadline later.
            DateTime deadline = DateTime.UtcNow.AddSeconds(15);
            try
            {
                remote = ((IPEndPoint)client.Client.RemoteEndPoint).Address.ToString();
                client.ReceiveTimeout = 8000;
                client.SendTimeout = 8000;
                NetworkStream stream = client.GetStream();
                {
                    string method, path, query, body;
                    Dictionary<string, string> headers;
                    byte[] leftover;
                    long contentLength;
                    if (!ReadHeaders(stream, deadline, out method,
                            out path, out query,
                            out headers, out leftover, out contentLength))
                    {
                        Send(stream, 400, "text/plain; charset=utf-8", "Bad request");
                        return;
                    }
                    // Android HttpURLConnection in streaming mode sends
                    // "Expect: 100-continue" and waits for the interim
                    // response before sending the body. Without this reply
                    // both sides wait and the upload times out.
                    string expect;
                    bool wantsContinue = headers.TryGetValue("expect",
                        out expect) && expect.IndexOf("100-continue",
                            StringComparison.OrdinalIgnoreCase) >= 0;
                    // For uploads the interim reply is sent only after
                    // token/name/size validation (in HandleFileRequest).
                    // Sending it first and then rejecting made the phone
                    // start streaming the body into a closing socket,
                    // which it reported as "connection reset" instead of
                    // the real error.
                    // With Expect: 100-continue the upload body has not
                    // been sent yet; unread is set when we send the 100.
                    if ((path == "/files/upload" || path == "/agent/update")
                            && !wantsContinue)
                        unreadBodyBytes = IsChunked(headers) ? -1
                            : Math.Max(0, contentLength - leftover.Length);
                    if (wantsContinue && path != "/files/upload"
                            && path != "/agent/update")
                    {
                        byte[] cont = Encoding.ASCII.GetBytes(
                            "HTTP/1.1 100 Continue\r\n\r\n");
                        stream.Write(cont, 0, cont.Length);
                        stream.Flush();
                    }
                    body = "";
                    if (path != "/files/upload" && path != "/agent/update")
                    {
                        if (contentLength < 0) contentLength = 0;
                        if (IsChunked(headers))
                        {
                            body = ReadChunkedBody(stream, leftover,
                                65536, deadline);
                            if (body == null)
                            {
                                Send(stream, 400, "text/plain; charset=utf-8", "Bad request");
                                return;
                            }
                        }
                        else
                        {
                            if (contentLength < 0 || contentLength > 65536)
                            {
                                unreadBodyBytes = Math.Max(0,
                                    contentLength - leftover.Length);
                                Send(stream, 400, "text/plain; charset=utf-8", "Bad request");
                                return;
                            }
                            body = ReadBody(stream, leftover,
                                (int)contentLength, deadline);
                            if (body == null)
                            {
                                Send(stream, 400, "text/plain; charset=utf-8", "Bad request");
                                return;
                            }
                        }
                    }

                    if (method == "OPTIONS")
                    {
                        Send(stream, 200, "text/plain; charset=utf-8", "");
                        return;
                    }

                    if (method == "GET" && path == "/auth/nonce")
                    {
                        string issued = LanNonces.Issue();
                        if (issued == null)
                            SendJson(stream, 503, false,
                                "অনেক অনুরোধ। একটু পরে আবার চেষ্টা করুন।");
                        else
                            Send(stream, 200, "application/json; charset=utf-8",
                                "{\"ok\":true,\"nonce\":\"" + issued + "\"}");
                        return;
                    }

                    if (method == "GET" && (path == "/" || path == "/index.html"))
                    {
                        Send(stream, 200, "text/plain; charset=utf-8",
                            "Lab Control Agent চলছে: " + Environment.MachineName +
                            ". মোবাইল অ্যাপ ব্যবহার করুন।");
                        return;
                    }

                    if (method == "POST" && IsActionPath(path))
                    {
                        string macNonce;
                        if (!Authorize(stream, remote, path,
                                path + (query.Length > 0 ? "?" + query : ""),
                                method, headers, body, ExtractToken(body),
                                out macNonce))
                            return;

                        if (path == "/status")
                        {
                            SendJson(stream, 200, true,
                                "চালু আছে: " + Environment.MachineName);
                            return;
                        }

                        if (path == "/test")
                        {
                            Log.Write("Test signal from " + remote);
                            SendJson(stream, 200, true,
                                "টেস্ট সিগন্যাল পৌঁছেছে: " + Environment.MachineName);
                            return;
                        }

                        if (path == "/password/change")
                        {
                            // Change the lab password on this PC. The
                            // current password was already proved by
                            // CheckToken above (with lockout); the app
                            // sends the new derived token, never the
                            // phrase itself. Only its hash is stored,
                            // and it takes effect immediately, so the
                            // owner can change the password on every
                            // PC from the phone in one go.
                            string newToken;
                            if (macNonce != null &&
                                body.IndexOf("newTokenEnc",
                                    StringComparison.Ordinal) >= 0)
                            {
                                newToken = "";
                                try
                                {
                                    byte[] enc = Convert.FromBase64String(
                                        ExtractJsonString(body, "newTokenEnc"));
                                    newToken = Encoding.UTF8.GetString(
                                        Crypto.XorStream(
                                            Crypto.HexToBytes(cfg.TokenHash),
                                            macNonce, enc));
                                }
                                catch { newToken = ""; }
                            }
                            else
                            {
                                newToken = ExtractJsonString(body, "newToken");
                            }
                            bool valid = newToken.Length >= 16 &&
                                newToken.Length <= 128;
                            foreach (char ch in newToken)
                                if (!char.IsLetterOrDigit(ch) &&
                                    ch != '-' && ch != '_')
                                    valid = false;
                            if (!valid)
                            {
                                SendJson(stream, 400, false,
                                    "নতুন password ঠিক নয়।");
                                return;
                            }
                            lock (PasswordChangeGate)
                            {
                                string oldHash = cfg.TokenHash;
                                cfg.TokenHash =
                                    Crypto.Sha256Hex(newToken);
                                try
                                {
                                    cfg.Save();
                                }
                                catch (Exception ex)
                                {
                                    cfg.TokenHash = oldHash;
                                    Log.Write("Password change failed " +
                                        "from " + remote + ": " +
                                        ex.Message);
                                    SendJson(stream, 500, false,
                                        "Password বদলানো যায়নি। " +
                                        "আগেরটাই আছে।");
                                    return;
                                }
                            }
                            Log.Write("Lab password changed from " +
                                remote);
                            SendJson(stream, 200, true,
                                "Password বদলানো হয়েছে: " +
                                Environment.MachineName);
                            return;
                        }

                        if (path == "/unlock")
                        {
                            lock (UnlockGate)
                            {
                                Log.Write("Unlock requested from " + remote);
                                string detail;
                                bool ok = Unlocker.RequestUnlock(cfg, out detail);
                                Log.Write("Unlock result: " + (ok ? "OK" : "FAILED") + " - " + detail);
                                SendJson(stream, ok ? 200 : 500, ok,
                                    ok ? detail : "আনলক ব্যর্থ: " + detail);
                            }
                            return;
                        }

                        // lock / sleep / shutdown / restart / cancel
                        string actionDetail;
                        bool actionOk;
                        lock (UnlockGate)
                        {
                            actionOk = PowerActions.Run(path, out actionDetail);
                            Log.Write("Action " + path + " from " + remote + ": " +
                                (actionOk ? "OK" : "FAILED") + " - " + actionDetail);
                        }
                        SendJson(stream, actionOk ? 200 : 500, actionOk,
                            actionOk ? actionDetail : "কাজ ব্যর্থ: " + actionDetail);
                        return;
                    }

                    if (method == "POST" && IsFilePath(path))
                    {
                        HandleFileRequest(stream, client, path, query, headers,
                            leftover, contentLength, body, remote,
                            wantsContinue);
                        return;
                    }

                    if (method == "POST" && path == "/agent/update")
                    {
                        HandleAgentUpdate(stream, client, headers,
                            leftover, contentLength, remote, wantsContinue);
                        return;
                    }

                    Send(stream, 404, "text/plain; charset=utf-8", "Not found");
                }
            }
            catch (Exception ex)
            {
                Log.Write("Client error from " + remote + ": " + ex.Message);
            }
            finally
            {
                // The response is already sent. Release the
                // connection slot BEFORE any body drain: draining
                // an unauthenticated upload body used to hold one
                // of the 16 slots for up to 120 s, so 16 wrong-
                // token uploads could make the PC stop answering
                // altogether (reported 2027-01-01).
                ConnectionSlots.Release();
                // Close gracefully: drain anything the client is
                // still sending (e.g. an upload body after an
                // early rejection) BEFORE signalling end of
                // response: a FIN makes the phone abort writing
                // the body ("connection reset"), and closing a
                // socket with unread received data makes Windows
                // send a RST, which can destroy the response.
                // That RST protection stays, but bounded: at most
                // 4 drains at once, the long 120 s drain only
                // after the token was proved (a real phone whose
                // large upload was refused), and only a brief
                // drain for unauthenticated bodies - enough for
                // in-flight bytes so the 401 still arrives, never
                // enough to stall the agent.
                try
                {
                    if (unreadBodyBytes != 0 && DrainSlots.Wait(0))
                    {
                        try
                        {
                            client.ReceiveTimeout = 5000;
                            NetworkStream ns = client.GetStream();
                            byte[] drain = new byte[65536];
                            int drainSeconds = !tokenProved ? 5
                                : (unreadBodyBytes > 1048576
                                    ? 120 : 15);
                            DateTime until = DateTime.UtcNow
                                .AddSeconds(drainSeconds);
                            long limit = unreadBodyBytes > 0
                                ? unreadBodyBytes
                                : MaxFileBytes + 1048576;
                            long drained = 0;
                            while (DateTime.UtcNow < until &&
                                    drained < limit)
                            {
                                int n;
                                try { n = ns.Read(drain, 0,
                                        (int)Math.Min(drain.Length,
                                            limit - drained)); }
                                catch { break; }
                                if (n <= 0) break;
                                drained += n;
                            }
                        }
                        finally { DrainSlots.Release(); }
                    }
                    client.Client.Shutdown(SocketShutdown.Send);
                }
                catch { }
                try { client.Close(); } catch { }
            }
        }

        // Shared token check with per-IP lockout (TokenGuard).
        // Sends the 401 itself; true means the token was correct.
        // Every authenticated request goes through here.
        // 7.4.0+ phones send MAC headers and the token never crosses the
        // network. Older phones send the token itself; that is accepted
        // only while cfg.LegacyToken is on.
        private bool Authorize(NetworkStream stream, string remote,
            string path, string target, string method,
            Dictionary<string, string> headers, string bodyText,
            string legacyToken, out string usedNonce)
        {
            usedNonce = null;
            string mac;
            if (!headers.TryGetValue("x-lc-mac", out mac))
            {
                if (!cfg.LegacyToken)
                {
                    Log.Write("Rejected " + path + " from " + remote +
                        " (legacy token turned off)");
                    SendJson(stream, 401, false,
                        "এই অ্যাপ পুরনো। Lab Control অ্যাপ আপডেট করুন।");
                    return false;
                }
                return CheckToken(stream, remote, legacyToken, path);
            }

            string nonce, bodyHash;
            if (!headers.TryGetValue("x-lc-nonce", out nonce) ||
                !headers.TryGetValue("x-lc-body-sha256", out bodyHash) ||
                string.IsNullOrEmpty(nonce))
            {
                Log.Write("Rejected " + path + " from " + remote +
                    " (auth headers missing)");
                SendJson(stream, 400, false,
                    "অনুরোধ ঠিক নয়। আবার চেষ্টা করুন।");
                return false;
            }
            // An expired or reused nonce is not a wrong password, so it
            // does not count toward the lockout.
            if (!LanNonces.Consume(nonce))
            {
                Log.Write("Rejected " + path + " from " + remote +
                    " (nonce expired or reused)");
                SendJson(stream, 401, false,
                    "সেশন শেষ হয়েছে। আবার চেষ্টা করুন।");
                return false;
            }
            usedNonce = nonce;
            bodyHash = bodyHash.ToLowerInvariant();
            bool bodyOk = bodyText == null ||
                string.Equals(Crypto.Sha256Hex(bodyText), bodyHash,
                    StringComparison.Ordinal);
            bool matched = bodyOk && Crypto.MacMatches(cfg.TokenHash,
                method, target, nonce, bodyHash, mac);

            int lockedSeconds;
            int result = TokenGuard.Evaluate(remote, matched,
                out lockedSeconds);
            if (result == TokenGuard.Ok)
            {
                tokenProved = true;
                return true;
            }
            if (result == TokenGuard.Locked)
            {
                Log.Write("Rejected " + path + " from " + remote +
                    " (token lockout, " + lockedSeconds + " s left)");
                Thread.Sleep(1000);
                SendJson(stream, 401, false,
                    "অনেকবার ভুল Master password দেওয়া হয়েছে। " +
                    lockedSeconds +
                    " সেকেন্ড পরে আবার চেষ্টা করুন।");
                return false;
            }
            Log.Write("Rejected " + path + " from " + remote + " (bad MAC)");
            Thread.Sleep(1000);
            SendJson(stream, 401, false,
                "Master password ভুল। মোবাইলে সঠিক Master password দিন।");
            return false;
        }

        private bool CheckToken(NetworkStream stream, string remote,
            string token, string path)
        {
            int lockedSeconds;
            int result = TokenGuard.Check(remote, token,
                cfg.TokenHash, out lockedSeconds);
            if (result == TokenGuard.Ok)
            {
                tokenProved = true;
                return true;
            }
            if (result == TokenGuard.Locked)
            {
                Log.Write("Rejected " + path + " from " + remote +
                    " (token lockout, " + lockedSeconds + " s left)");
                Thread.Sleep(1000);
                SendJson(stream, 401, false,
                    "অনেকবার ভুল Master password দেওয়া হয়েছে। " +
                    lockedSeconds +
                    " সেকেন্ড পরে আবার চেষ্টা করুন।");
                return false;
            }
            Log.Write("Rejected " + path + " from " + remote +
                " (wrong token)");
            Thread.Sleep(1000); // slow down guessing
            SendJson(stream, 401, false,
                "Master password ভুল। মোবাইলে সঠিক Master password দিন।");
            return false;
        }

        // Remaining milliseconds until a deadline, for read
        // timeouts; <= 0 means the deadline has passed.
        internal static int RemainingMs(DateTime deadlineUtc)
        {
            double ms = (deadlineUtc - DateTime.UtcNow)
                .TotalMilliseconds;
            if (ms <= 0) return 0;
            if (ms > 120000) return 120000;
            return (int)ms;
        }

        internal static string ExtractToken(string body)
        {
            return ExtractJsonString(body, "token");
        }

        // Minimal JSON object string extractor: finds "key" as an actual
        // key (followed by ':'), then decodes its string value with
        // proper escape handling. Returns "" for missing/null/non-string.
        internal static string ExtractJsonString(string body, string key)
        {
            if (string.IsNullOrEmpty(body)) return "";
            string needle = "\"" + key + "\"";
            int from = 0;
            while (from < body.Length)
            {
                int i = body.IndexOf(needle, from);
                if (i < 0) return "";
                int j = i + needle.Length;
                while (j < body.Length && char.IsWhiteSpace(body[j])) j++;
                if (j >= body.Length || body[j] != ':')
                {
                    from = i + needle.Length;
                    continue;
                }
                j++;
                while (j < body.Length && char.IsWhiteSpace(body[j])) j++;
                if (j >= body.Length || body[j] != '"') return "";
                StringBuilder sb = new StringBuilder();
                for (j = j + 1; j < body.Length; j++)
                {
                    char ch = body[j];
                    if (ch == '"') return sb.ToString();
                    if (ch == '\\' && j + 1 < body.Length)
                    {
                        char e = body[j + 1];
                        if (e == 'u' && j + 5 < body.Length)
                        {
                            int code;
                            if (int.TryParse(body.Substring(j + 2, 4),
                                    System.Globalization.NumberStyles.HexNumber,
                                    null, out code))
                            {
                                sb.Append((char)code);
                                j += 5;
                                continue;
                            }
                        }
                        switch (e)
                        {
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            default: sb.Append(e); break;
                        }
                        j++;
                        continue;
                    }
                    sb.Append(ch);
                }
                return sb.ToString();
            }
            return "";
        }

        private static bool ReadHeaders(NetworkStream stream,
            DateTime deadlineUtc,
            out string method, out string path, out string query,
            out Dictionary<string, string> headers, out byte[] leftover,
            out long contentLength)
        {
            method = ""; path = ""; query = "";
            headers = new Dictionary<string, string>();
            leftover = new byte[0]; contentLength = -1;
            MemoryStream ms = new MemoryStream();
            byte[] buf = new byte[4096];
            int headerEnd = -1;
            while (headerEnd < 0)
            {
                int remain = RemainingMs(deadlineUtc);
                if (remain <= 0) return false;
                stream.ReadTimeout = remain;
                int n = stream.Read(buf, 0, buf.Length);
                if (n <= 0) return false;
                ms.Write(buf, 0, n);
                if (ms.Length > 65536) return false;
                headerEnd = IndexOfHeaderEnd(ms.ToArray());
            }
            byte[] all = ms.ToArray();
            string header = Encoding.ASCII.GetString(all, 0, headerEnd);
            string[] lines = header.Split(new string[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return false;
            string[] first = lines[0].Split(' ');
            if (first.Length < 2) return false;
            method = first[0].ToUpperInvariant();
            path = first[1];
            int q = path.IndexOf('?');
            if (q >= 0) { query = path.Substring(q + 1); path = path.Substring(0, q); }

            for (int li = 1; li < lines.Length; li++)
            {
                string line = lines[li];
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                string name = line.Substring(0, colon).Trim().ToLowerInvariant();
                string value = line.Substring(colon + 1).Trim();
                string existing;
                headers[name] = headers.TryGetValue(name, out existing)
                    ? existing + ", " + value : value;
            }
            string cl;
            if (headers.TryGetValue("content-length", out cl) &&
                (!long.TryParse(cl.Trim(),
                    System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out contentLength) || contentLength < 0))
                return false;

            int bodyStart = headerEnd + 4;
            if (all.Length > bodyStart)
            {
                leftover = new byte[all.Length - bodyStart];
                Array.Copy(all, bodyStart, leftover, 0, leftover.Length);
            }
            return true;
        }

        // Returns the body, or null when it arrived truncated
        // (deadline passed or the client stopped early). A
        // truncated body must never be handed on silently: a
        // half-received JSON could otherwise be misread as a
        // different request (reported 2027-01-01).
        private static string ReadBody(NetworkStream stream, byte[] leftover,
            int contentLength, DateTime deadlineUtc)
        {
            MemoryStream bodyMs = new MemoryStream();
            if (leftover.Length > 0)
                bodyMs.Write(leftover, 0, Math.Min(leftover.Length, contentLength));
            byte[] buf = new byte[4096];
            while (bodyMs.Length < contentLength)
            {
                int remain = RemainingMs(deadlineUtc);
                if (remain <= 0) return null;
                stream.ReadTimeout = remain;
                int n = stream.Read(buf, 0, Math.Min(buf.Length,
                    contentLength - (int)bodyMs.Length));
                if (n <= 0) return null;
                bodyMs.Write(buf, 0, n);
            }
            if (bodyMs.Length != contentLength) return null;
            return Encoding.UTF8.GetString(bodyMs.ToArray());
        }

        private static bool IsChunked(Dictionary<string, string> headers)
        {
            string te;
            return headers.TryGetValue("transfer-encoding", out te) &&
                te.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // Buffered reader over the leftover bytes + socket, for chunked
        // transfer decoding (line-based chunk sizes, then raw bytes).
        // One chunk may be at most 1 MB; anything larger is
        // refused before a byte of it is read.
        internal const long MaxChunkBytes = 1048576;

        // Overflow-safe chunk size check: comparing
        // current + size > max wraps negative for a chunk size
        // near long.MaxValue and lets the check pass, so compare
        // size against the room left instead.
        internal static bool ChunkSizeAllowed(long size,
            long current, long max)
        {
            if (size < 0 || size > MaxChunkBytes) return false;
            if (current < 0 || current > max) return false;
            return size <= max - current;
        }

        private class ChunkReader
        {
            private readonly NetworkStream stream;
            private readonly byte[] first;
            private readonly DateTime deadlineUtc;
            private int pos;
            public ChunkReader(NetworkStream stream, byte[] leftover,
                DateTime deadlineUtc)
            {
                this.stream = stream;
                this.first = leftover ?? new byte[0];
                this.deadlineUtc = deadlineUtc;
            }
            public int Read(byte[] buf, int offset, int count)
            {
                if (pos < first.Length)
                {
                    int n = Math.Min(count, first.Length - pos);
                    Array.Copy(first, pos, buf, offset, n);
                    pos += n;
                    return n;
                }
                int remain = RemainingMs(deadlineUtc);
                if (remain <= 0)
                    throw new IOException("read deadline passed");
                // Per-read timeout stays bounded (120 s max) even
                // when the overall transfer deadline is far away.
                stream.ReadTimeout = remain;
                return stream.Read(buf, offset, count);
            }
            public string ReadLine()
            {
                StringBuilder sb = new StringBuilder();
                byte[] one = new byte[1];
                while (true)
                {
                    int n = Read(one, 0, 1);
                    if (n <= 0) return sb.Length == 0 ? null : sb.ToString();
                    if (one[0] == 10) break;
                    if (one[0] != 13) sb.Append((char)one[0]);
                    if (sb.Length > 8192) return null;
                }
                return sb.ToString();
            }
            public bool ReadExact(byte[] buf, int count)
            {
                int done = 0;
                while (done < count)
                {
                    int n = Read(buf, done, count - done);
                    if (n <= 0) return false;
                    done += n;
                }
                return true;
            }
        }

        // Returns the decoded body, or null if it is malformed/too large.
        private static string ReadChunkedBody(NetworkStream stream,
            byte[] leftover, int maxBytes, DateTime deadlineUtc)
        {
            ChunkReader reader = new ChunkReader(stream, leftover,
                deadlineUtc);
            MemoryStream ms = new MemoryStream();
            byte[] buf = new byte[8192];
            while (true)
            {
                string line = reader.ReadLine();
                if (line == null) return null;
                int semi = line.IndexOf(';');
                if (semi >= 0) line = line.Substring(0, semi);
                long size;
                if (!long.TryParse(line.Trim(),
                        System.Globalization.NumberStyles.HexNumber,
                        null, out size) || size < 0) return null;
                if (size == 0)
                {
                    // Trailer lines until an empty line.
                    string trailer;
                    do { trailer = reader.ReadLine(); }
                    while (!string.IsNullOrEmpty(trailer));
                    break;
                }
                if (!ChunkSizeAllowed(size, ms.Length, maxBytes))
                    return null;
                long remaining = size;
                while (remaining > 0)
                {
                    int want = (int)Math.Min(buf.Length, remaining);
                    if (!reader.ReadExact(buf, want)) return null;
                    ms.Write(buf, 0, want);
                    remaining -= want;
                }
                if (reader.ReadLine() == null) return null; // chunk CRLF
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        // ---------- file sharing ----------
        // Sending a file from the phone always saves it into the PC
        // user's Downloads folder. Browsing shows every drive, folder
        // and file; a file can be downloaded to the phone. There is no
        // delete operation. Every request needs the token.
        internal const long MaxFileBytes = 200L * 1024 * 1024; // 200 MB
        internal const int MaxListEntries = 1000;

        // The profile folder of the user signed in at the
        // console, or null when nobody is signed in. The service
        // runs as LocalSystem, so its own profile is not the
        // user's: resolve the console session user instead.
        internal static string ConsoleUserProfile()
        {
            try
            {
                uint session = Native.WTSGetActiveConsoleSessionId();
                IntPtr token;
                if (session == 0xFFFFFFFF ||
                    !Native.WTSQueryUserToken(session, out token))
                    return null;
                try
                {
                    string sid;
                    using (WindowsIdentity identity =
                            new WindowsIdentity(token))
                        sid = identity.User.Value;
                    using (RegistryKey profile = Registry.LocalMachine
                        .OpenSubKey(
                            @"SOFTWARE\Microsoft\Windows NT\" +
                            @"CurrentVersion\ProfileList\" + sid))
                    {
                        if (profile != null)
                        {
                            string image = profile.GetValue(
                                "ProfileImagePath") as string;
                            if (!string.IsNullOrEmpty(image))
                                return Environment
                                    .ExpandEnvironmentVariables(image);
                        }
                    }
                }
                finally { Native.CloseHandle(token); }
            }
            catch { }
            return null;
        }

        private static string PublicDownloadsFolder()
        {
            string pub = Environment.GetEnvironmentVariable("PUBLIC");
            if (string.IsNullOrEmpty(pub)) pub = @"C:\Users\Public";
            return Path.Combine(pub, "Downloads");
        }

        // The Downloads folder of the user signed in at the
        // console, honouring a redirected Downloads known folder.
        // With nobody signed in the file goes to the Public
        // Downloads folder - never into whichever student profile
        // was used most recently.
        internal static string DownloadsFolder()
        {
            try
            {
                uint session = Native.WTSGetActiveConsoleSessionId();
                IntPtr token;
                if (session != 0xFFFFFFFF &&
                    Native.WTSQueryUserToken(session, out token))
                {
                    try
                    {
                        string sid;
                        using (WindowsIdentity identity =
                                new WindowsIdentity(token))
                            sid = identity.User.Value;
                        string profilePath = ConsoleUserProfile();
                        using (RegistryKey shell = Registry.Users.OpenSubKey(
                            sid + @"\Software\Microsoft\Windows\" +
                            @"CurrentVersion\Explorer\User Shell Folders"))
                        {
                            if (shell != null)
                            {
                                string known = shell.GetValue(
                                    "{374DE290-123F-4565-9164-39C4925E467B}")
                                    as string;
                                if (!string.IsNullOrEmpty(known))
                                {
                                    // Expand %USERPROFILE% against the
                                    // console user's profile, not this
                                    // service's (LocalSystem) profile:
                                    // the plain expansion sent files to
                                    // the system profile's Downloads,
                                    // where the user never sees them.
                                    if (profilePath != null)
                                        known = known.Replace(
                                            "%USERPROFILE%", profilePath);
                                    known = Environment.ExpandEnvironmentVariables(known);
                                    if (Path.IsPathRooted(known) &&
                                        known.IndexOf("systemprofile",
                                            StringComparison.OrdinalIgnoreCase) < 0)
                                        return known;
                                }
                            }
                        }
                        if (profilePath != null)
                            return Path.Combine(profilePath, "Downloads");
                    }
                    finally { Native.CloseHandle(token); }
                }
            }
            catch { }
            return PublicDownloadsFolder();
        }

        // ---------- file-share deny list ----------
        // Even with the token, the file browser must never serve
        // the agent's own folder (config, logs, exes), the Windows
        // folder, or another user's profile. The console user's
        // own profile and Public stay browsable, so sending a file
        // to Downloads and fetching class files still work.
        private static readonly object DenyGate = new object();
        private static string cachedConsoleProfile = null;
        private static DateTime cachedConsoleProfileAt =
            DateTime.MinValue;

        private static string CachedConsoleProfile()
        {
            lock (DenyGate)
            {
                if ((DateTime.UtcNow - cachedConsoleProfileAt)
                        .TotalSeconds < 10)
                    return cachedConsoleProfile;
                cachedConsoleProfile = ConsoleUserProfile();
                cachedConsoleProfileAt = DateTime.UtcNow;
                return cachedConsoleProfile;
            }
        }

        private static string CanonicalPath(string path)
        {
            try
            {
                string full = Path.GetFullPath(path);
                // Resolve junctions/symlinks/subst drives for paths
                // that exist, so a link inside an allowed folder
                // cannot smuggle the browser into a denied one.
                string resolved = Native.ResolveFinalPath(full);
                if (!string.IsNullOrEmpty(resolved)) full = resolved;
                if (full.Length > 3)
                    full = full.TrimEnd('\\');
                return full;
            }
            catch { return path ?? ""; }
        }

        private static bool IsUnder(string path, string root)
        {
            if (string.IsNullOrEmpty(root)) return false;
            string r = CanonicalPath(root);
            return string.Equals(path, r,
                       StringComparison.OrdinalIgnoreCase) ||
                   path.StartsWith(r + "\\",
                       StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsDeniedPath(string full)
        {
            if (string.IsNullOrEmpty(full)) return false;
            string path = CanonicalPath(full);
            // The agent's own folder(s).
            if (IsUnder(path, AppDomain.CurrentDomain.BaseDirectory))
                return true;
            if (IsUnder(path, AclGuard.ProtectedDir())) return true;
            // The Windows folder.
            string windows = Environment.GetFolderPath(
                Environment.SpecialFolder.Windows);
            if (string.IsNullOrEmpty(windows))
                windows = Environment.GetEnvironmentVariable(
                    "SystemRoot");
            if (string.IsNullOrEmpty(windows)) windows = @"C:\Windows";
            if (IsUnder(path, windows)) return true;
            // The console user's own profile is fine.
            string own = CachedConsoleProfile();
            if (own != null && IsUnder(path, own)) return false;
            // Other users' profiles: anything under the Users root
            // except Public (and the Users root itself, whose
            // listing is filtered entry by entry).
            string pub = Environment.GetEnvironmentVariable("PUBLIC");
            string usersRoot = null;
            if (!string.IsNullOrEmpty(pub))
                usersRoot = Path.GetDirectoryName(
                    CanonicalPath(pub));
            if (string.IsNullOrEmpty(usersRoot))
            {
                string drive = Environment.GetEnvironmentVariable(
                    "SystemDrive");
                if (string.IsNullOrEmpty(drive)) drive = "C:";
                usersRoot = drive + @"\Users";
            }
            if (IsUnder(path, usersRoot) &&
                !string.Equals(path, CanonicalPath(usersRoot),
                    StringComparison.OrdinalIgnoreCase))
            {
                string rest = path.Substring(
                    CanonicalPath(usersRoot).Length + 1);
                int slash = rest.IndexOf('\\');
                string profileName = slash >= 0
                    ? rest.Substring(0, slash) : rest;
                if (!profileName.Equals("Public",
                        StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        // Validates an absolute browse path from the phone: "" means
        // the drive list, otherwise "C:/" or "C:/Folder/File.txt".
        // Dot segments and characters Windows forbids are refused, so
        // the resolved path is always the one that was asked for.
        internal static bool SafeBrowsePath(string input, out string full,
            out string clean)
        {
            full = ""; clean = "";
            if (string.IsNullOrEmpty(input) || input.Trim().Length == 0)
                return true;
            string path = input.Trim().Replace('\\', '/');
            while (path.Length > 3 && path.EndsWith("/"))
                path = path.Substring(0, path.Length - 1);
            if (path.Length < 3 ||
                !((path[0] >= 'A' && path[0] <= 'Z') ||
                  (path[0] >= 'a' && path[0] <= 'z')) ||
                path[1] != ':' || path[2] != '/')
                return false;
            string[] parts = path.Substring(3).Split(
                new char[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 32) return false;
            foreach (string part in parts)
            {
                if (part == "." || part == ".." || part.Length > 255)
                    return false;
                foreach (char ch in part)
                {
                    if (ch == ':' || ch == '*' || ch == '?' || ch == '"' ||
                        ch == '<' || ch == '>' || ch == '|' || ch < 32)
                        return false;
                }
            }
            string drive = char.ToUpperInvariant(path[0]) + ":";
            clean = drive + "/" + string.Join("/", parts);
            try { full = Path.GetFullPath(clean.Replace('/', '\\')); }
            catch { return false; }
            return true;
        }

        // Returns a safe plain file name, or "" if the name is not usable.
        internal static string SafeFileName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            if (name.Trim().Length == 0 || name.Length > 255) return "";
            if (name.EndsWith(".") || name.EndsWith(" ")) return "";
            if (name == "." || name == "..") return "";
            foreach (char ch in name)
            {
                if (ch == '/' || ch == '\\' || ch == ':' || ch == '*' ||
                    ch == '?' || ch == '"' || ch == '<' || ch == '>' ||
                    ch == '|' || ch < 32)
                    return "";
            }
            if (Path.GetFileName(name) != name) return "";
            return name;
        }

        // Turns an uploaded file name into a usable plain name instead of
        // rejecting it: drops any folder part, replaces characters
        // Windows forbids, trims trailing dots/spaces, avoids reserved
        // device names and truncates very long names (keeping the
        // extension). Returns "" only when nothing usable remains.
        internal static string SanitizeFileName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            int slash = Math.Max(name.LastIndexOf('/'),
                name.LastIndexOf('\\'));
            if (slash >= 0) name = name.Substring(slash + 1);
            StringBuilder sb = new StringBuilder();
            foreach (char ch in name.Trim())
            {
                if (ch == '/' || ch == '\\' || ch == ':' || ch == '*' ||
                    ch == '?' || ch == '"' || ch == '<' || ch == '>' ||
                    ch == '|' || ch < 32)
                    sb.Append('_');
                else
                    sb.Append(ch);
            }
            name = sb.ToString().Trim().TrimEnd('.', ' ');
            if (name.Length == 0 || name == "." || name == "..") return "";
            string stem = name;
            int dot = name.LastIndexOf('.');
            if (dot > 0) stem = name.Substring(0, dot);
            string upper = stem.ToUpperInvariant();
            if (upper == "CON" || upper == "PRN" || upper == "AUX" ||
                upper == "NUL" ||
                (upper.Length == 4 &&
                 (upper.StartsWith("COM") || upper.StartsWith("LPT")) &&
                 upper[3] >= '1' && upper[3] <= '9'))
                name = "_" + name;
            if (name.Length > 180)
            {
                string ext = "";
                int d = name.LastIndexOf('.');
                if (d > 0 && name.Length - d <= 21) ext = name.Substring(d);
                name = name.Substring(0, 180 - ext.Length)
                           .TrimEnd('.', ' ') + ext;
            }
            return SafeFileName(name);
        }

        private static string QueryValue(string query, string key)
        {
            if (string.IsNullOrEmpty(query)) return "";
            foreach (string pair in query.Split('&'))
            {
                int eq = pair.IndexOf('=');
                if (eq <= 0) continue;
                if (pair.Substring(0, eq) == key)
                {
                    try
                    {
                        return Uri.UnescapeDataString(
                            pair.Substring(eq + 1).Replace("+", " "));
                    }
                    catch { return ""; }
                }
            }
            return "";
        }


        // ---------- signed agent update ----------
        // The phone app downloads the new agent source and its RSA
        // signature, then posts both here. Nothing is compiled or
        // installed unless the signature verifies against this public
        // key (the private key never leaves the developer) and the
        // shared token matches. The update itself is applied by a
        // small script this agent writes: it stops the service,
        // keeps the old exe as a backup, puts the new exe in place,
        // starts the service again, and restores the backup if the
        // new agent does not come up listening. Config, token and
        // password files are never touched.
        private const string UpdatePublicModulus =
            "2sNWGOlRJyR28pUrcwBYcNQEVLtvdhgwKFZ53plGfIZYMNh9fg3/gkM5lK+yZ95rP+IaIhm9ED1X458bfOM9b8myd3FzuG4avvkBNywN87/lG+ekiget4ojqxxdE8oZubiaH7AJO/gXBtnJpXn4h2VSz/N/ZPGa9YT4fa+tcQJtsJAv9bgIyeJhKsnP2Gj1JWOXjFKAeBSXfBLM3uIEJCz/XCqXMA7tK+xo8b+m4uWId6eB8FrGnEdBXYcqqXmMO3rLN2cMNFeDAFnYWOAtNSUYzL0FeEc3Pn/yEAgfkK6GHCCZw4Z3UrhB5rvsMS/ZZpAWsKITEmUmOHsgPf+hDlQ==";
        private const string UpdatePublicExponent = "AQAB";
        private const long MaxUpdateBytes = 2L * 1024 * 1024;
        private static readonly object UpdateGate = new object();

        internal static bool VerifyUpdateSignature(byte[] data,
            string signatureBase64)
        {
            try
            {
                if (data == null || data.Length == 0 ||
                    string.IsNullOrEmpty(signatureBase64)) return false;
                byte[] signature = Convert.FromBase64String(
                    signatureBase64.Trim());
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
                        CryptoConfig.MapNameToOID("SHA256"), signature);
                }
            }
            catch { return false; }
        }

        // Compares dotted versions: negative when a < b, 0 when equal.
        internal static int CompareVersions(string a, string b)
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


        // ---------- stored installer stays current ----------
        // A copy of LabControlSetup.exe is kept next to the agent
        // (C:\ProgramData\LabControl\LabControlSetup.exe, inside the
        // SYSTEM + Administrators only folder) so repair or token
        // changes never need a fresh download. After every app-sent
        // update the new agent checks that copy: if it is older than
        // this agent, the latest installer is downloaded from the
        // project repository, its RSA signature is verified against
        // the same public key as agent updates, and only then does
        // it replace the stored copy. Any failure leaves the old
        // stored installer untouched.
        private const string UpdateBaseUrl =
            "https://raw.githubusercontent.com/QICF23/Lab-Control/main/";

        private string StoredInstallerPath()
        {
            string dir = Path.GetDirectoryName(
                Path.GetFullPath(cfg.Path));
            return Path.Combine(dir, "LabControlSetup.exe");
        }

        private static string FileVersionOf(string path)
        {
            try
            {
                if (!File.Exists(path)) return "";
                string v = FileVersionInfo.GetVersionInfo(path)
                    .FileVersion;
                if (string.IsNullOrEmpty(v)) return "";
                string[] parts = v.Split('.');
                if (parts.Length >= 2) return parts[0] + "." + parts[1];
                return v;
            }
            catch { return ""; }
        }

        private void InstallerSyncLoop()
        {
            Thread.Sleep(15000);
            while (running)
            {
                bool done = false;
                try { done = SyncStoredInstaller(); }
                catch (Exception ex)
                {
                    Log.Write("Stored installer sync failed: " +
                        ex.Message);
                }
                // Up to date: re-check rarely. Behind or offline:
                // retry sooner so an app-sent update is followed by
                // a current stored installer without a restart.
                int waitMs = done ? 6 * 60 * 60 * 1000 : 30 * 60 * 1000;
                for (int waited = 0; waited < waitMs && running;
                     waited += 5000)
                    Thread.Sleep(5000);
            }
        }

        private static byte[] DownloadBytes(string url, int maxBytes)
        {
            ServicePointManager.SecurityProtocol =
                (SecurityProtocolType)3072; // TLS 1.2
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = 30000;
            req.ReadWriteTimeout = 30000;
            req.UserAgent = "LabControlAgent";
            using (HttpWebResponse resp =
                (HttpWebResponse)req.GetResponse())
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

        // True when the stored installer is at least as new as this
        // agent (nothing more to do for now).
        private bool SyncStoredInstaller()
        {
            string stored = StoredInstallerPath();
            string have = FileVersionOf(stored);
            if (have.Length > 0 &&
                CompareVersions(have, AgentVersion) >= 0)
                return true;
            string json = Encoding.UTF8.GetString(DownloadBytes(
                UpdateBaseUrl + "updates/latest.json", 65536));
            string latest = ExtractJsonString(json, "version");
            string installer = ExtractJsonString(json, "installer");
            string signature =
                ExtractJsonString(json, "installerSignature");
            if (latest.Length == 0 ||
                CompareVersions(latest, AgentVersion) < 0 ||
                installer != "LabControlSetup.exe" ||
                signature != "LabControlSetup.exe.sig")
            {
                Log.Write("Stored installer: online information " +
                    "not usable yet; keeping the stored copy.");
                return false;
            }
            byte[] raw = DownloadBytes(UpdateBaseUrl + installer,
                8 * 1024 * 1024);
            // The repository copy is base64 text; a raw exe is also
            // accepted. Either way the signature decides.
            byte[] exe = raw;
            if (raw.Length < 2 || raw[0] != (byte)'M' ||
                raw[1] != (byte)'Z')
            {
                string text = Encoding.UTF8.GetString(raw);
                exe = Convert.FromBase64String(
                    text.Replace(" ", "").Replace("\r", "")
                        .Replace("\n", "").Replace("\t", ""));
            }
            string sig = Encoding.UTF8.GetString(DownloadBytes(
                UpdateBaseUrl + signature, 65536));
            if (exe.Length < 2 || exe[0] != (byte)'M' ||
                exe[1] != (byte)'Z' ||
                !VerifyUpdateSignature(exe, sig.Trim()))
            {
                Log.Write("Stored installer: signature did not " +
                    "verify; keeping the stored copy.");
                return false;
            }
            string tmp = stored + ".new";
            string bak = stored + ".bak";
            WriteBytesRobust(tmp, exe);
            string got = FileVersionOf(tmp);
            if (got.Length == 0 ||
                CompareVersions(got, AgentVersion) < 0)
            {
                try { File.Delete(tmp); } catch { }
                Log.Write("Stored installer: downloaded version " +
                    got + " is not current; keeping the stored copy.");
                return false;
            }
            try
            {
                if (File.Exists(stored))
                {
                    try { DeleteRobust(bak); } catch { }
                    AclGuard.PrepareWritableFile(stored);
                    try
                    {
                        File.Replace(tmp, stored, bak);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        DeleteRobust(stored);
                        File.Move(tmp, stored);
                    }
                    try { DeleteRobust(bak); } catch { }
                }
                else File.Move(tmp, stored);
            }
            catch
            {
                try { DeleteRobust(tmp); } catch { }
                throw;
            }
            AclGuard.RepairIfProtected(
                Path.GetDirectoryName(stored));
            Log.Write("Stored installer updated to " + got + ".");
            return true;
        }

        // The version the posted source claims to be, from its own
        // AgentVersion constant; "" when it does not look like agent
        // source at all.
        internal static string SourceAgentVersion(string source)
        {
            if (string.IsNullOrEmpty(source) ||
                source.IndexOf("namespace LabControl") < 0) return "";
            string needle = "AgentVersion = \"";
            int i = source.IndexOf(needle);
            if (i < 0) return "";
            i += needle.Length;
            int j = source.IndexOf('"', i);
            if (j <= i || j - i > 20) return "";
            string v = source.Substring(i, j - i);
            foreach (char ch in v)
                if (!char.IsDigit(ch) && ch != '.') return "";
            return v;
        }

        // Write a file in the agent folder even when an older
        // copy is read-only or carries a broken ACL (owner
        // SYSTEM, deny ACE): prepare it, and if the write is
        // still refused, delete and recreate so the fresh file
        // inherits the locked-down folder ACL. Without this a
        // single stale file can block every later update with
        // "Access denied" (reported 2027-01-01).
        internal static void WriteTextRobust(string path,
            string text, Encoding encoding)
        {
            AclGuard.PrepareWritableFile(path);
            try { File.WriteAllText(path, text, encoding); }
            catch (UnauthorizedAccessException)
            {
                AclGuard.PrepareWritableFile(path);
                File.Delete(path);
                File.WriteAllText(path, text, encoding);
            }
        }

        internal static void WriteBytesRobust(string path,
            byte[] data)
        {
            AclGuard.PrepareWritableFile(path);
            try { File.WriteAllBytes(path, data); }
            catch (UnauthorizedAccessException)
            {
                AclGuard.PrepareWritableFile(path);
                File.Delete(path);
                File.WriteAllBytes(path, data);
            }
        }

        internal static void DeleteRobust(string path)
        {
            try
            {
                AclGuard.ClearReadOnly(path);
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
                AclGuard.PrepareWritableFile(path);
                if (File.Exists(path)) File.Delete(path);
            }
        }

        private void HandleAgentUpdate(NetworkStream stream,
            TcpClient client, Dictionary<string, string> headers,
            byte[] leftover, long contentLength, string remote,
            bool wantsContinue)
        {
            string token;
            if (!headers.TryGetValue("x-labcontrol-token", out token))
                token = "";
            string updNonce;
            if (!Authorize(stream, remote, "/agent/update", "/agent/update",
                    "POST", headers, null, token, out updNonce))
                return;
            bool macUpdate = updNonce != null;
            string updBodyHash = "";
            if (macUpdate) headers.TryGetValue("x-lc-body-sha256",
                out updBodyHash);
            string signature, claimedVersion;
            if (!headers.TryGetValue("x-labcontrol-signature",
                    out signature)) signature = "";
            if (!headers.TryGetValue("x-labcontrol-version",
                    out claimedVersion)) claimedVersion = "";
            bool chunked = IsChunked(headers);
            if ((!chunked && (contentLength <= 0 ||
                    contentLength > MaxUpdateBytes)) ||
                signature.Length == 0 || claimedVersion.Length == 0)
            {
                SendJson(stream, 400, false,
                    "আপডেটের অনুরোধ ঠিক নয়। আবার চেষ্টা করুন।");
                return;
            }
            if (!Monitor.TryEnter(UpdateGate))
            {
                SendJson(stream, 409, false,
                    "আপডেট ইতিমধ্যে চলছে। কিছুক্ষণ অপেক্ষা করুন।");
                return;
            }
            try
            {
                client.ReceiveTimeout = 120000;
                client.SendTimeout = 120000;
                if (wantsContinue)
                {
                    byte[] cont = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 100 Continue\r\n\r\n");
                    stream.Write(cont, 0, cont.Length);
                    stream.Flush();
                    unreadBodyBytes = chunked ? -1
                        : Math.Max(0, contentLength - leftover.Length);
                }
                byte[] data = ReadRawBody(stream, leftover,
                    contentLength, chunked, MaxUpdateBytes,
                    DateTime.UtcNow.AddSeconds(180));
                unreadBodyBytes = 0;
                if (data == null || data.Length == 0)
                {
                    SendJson(stream, 400, false,
                        "আপডেট ফাইল পুরোপুরি পৌঁছায়নি, আবার চেষ্টা করুন।");
                    return;
                }
                if (macUpdate && !string.Equals(
                        Crypto.Sha256HexBytes(data),
                        updBodyHash.ToLowerInvariant(),
                        StringComparison.Ordinal))
                {
                    Log.Write("Agent update rejected from " + remote +
                        ": body hash mismatch");
                    SendJson(stream, 400, false,
                        "আপডেট ফাইলটি ঠিক নয়। আবার চেষ্টা করুন।");
                    return;
                }
                string source = Encoding.UTF8.GetString(data);
                string sourceVersion = SourceAgentVersion(source);
                if (sourceVersion.Length == 0 ||
                    sourceVersion != claimedVersion)
                {
                    Log.Write("Agent update rejected from " + remote +
                        ": version mismatch (claimed " + claimedVersion +
                        ", source " + sourceVersion + ")");
                    SendJson(stream, 400, false,
                        "আপডেট ফাইলটি ঠিক নয়। আবার চেষ্টা করুন।");
                    return;
                }
                if (CompareVersions(sourceVersion, AgentVersion) < 0)
                {
                    Log.Write("Agent update rejected from " + remote +
                        ": downgrade " + AgentVersion + " -> " +
                        sourceVersion);
                    SendJson(stream, 400, false,
                        "পুরনো সংস্করণে ফিরে যাওয়া যাবে না।");
                    return;
                }
                if (!VerifyUpdateSignature(data, signature))
                {
                    Log.Write("Agent update rejected from " + remote +
                        ": signature verification failed");
                    SendJson(stream, 403, false,
                        "আপডেটের স্বাক্ষর মেলেনি, তাই বসানো হয়নি।");
                    return;
                }
                WriteUpdateState("received", "Update accepted, checking it");
                Log.Write("Agent update " + AgentVersion + " -> " +
                    sourceVersion + " received from " + remote +
                    ", signature OK. Compiling...");
                string detail;
                bool conflict;
                if (!PrepareUpdate(source, out detail, out conflict))
                {
                    Log.Write("Agent update failed: " + detail);
                    WriteUpdateState("failed", "Update not applied, old agent kept: " + detail);
                    SendJson(stream, conflict ? 409 : 500, false,
                        conflict
                            ? "আপডেট ইতিমধ্যে চলছে। কিছুক্ষণ অপেক্ষা করুন।"
                            : "আপডেট বসানো যায়নি। আগের সংস্করণই চলছে।");
                    return;
                }
                Log.Write("Agent update prepared; service will restart " +
                    "into " + sourceVersion + ".");
                SendJson(stream, 200, true,
                    "আপডেট বসানো হচ্ছে, পিসি আবার সাড়া দেবে।");
            }
            catch (Exception ex)
            {
                Log.Write("Agent update error: " + ex.Message);
                try
                {
                    SendJson(stream, 500, false,
                        "আপডেট বসানো যায়নি। আগের সংস্করণই চলছে।");
                }
                catch { }
            }
            finally { Monitor.Exit(UpdateGate); }
        }

        private byte[] ReadRawBody(NetworkStream stream, byte[] leftover,
            long contentLength, bool chunked, long maxBytes,
            DateTime deadlineUtc)
        {
            MemoryStream ms = new MemoryStream();
            byte[] buf = new byte[65536];
            if (chunked)
            {
                ChunkReader reader = new ChunkReader(stream, leftover,
                    deadlineUtc);
                while (true)
                {
                    string line = reader.ReadLine();
                    if (line == null) return null;
                    int semi = line.IndexOf(';');
                    if (semi >= 0) line = line.Substring(0, semi);
                    long size;
                    if (!long.TryParse(line.Trim(),
                            System.Globalization.NumberStyles.HexNumber,
                            null, out size) || size < 0) return null;
                    if (size == 0)
                    {
                        string trailer;
                        do { trailer = reader.ReadLine(); }
                        while (!string.IsNullOrEmpty(trailer));
                        break;
                    }
                    if (!ChunkSizeAllowed(size, ms.Length, maxBytes))
                        return null;
                    long remaining = size;
                    while (remaining > 0)
                    {
                        int want = (int)Math.Min(buf.Length, remaining);
                        if (!reader.ReadExact(buf, want)) return null;
                        ms.Write(buf, 0, want);
                        remaining -= want;
                    }
                    if (reader.ReadLine() == null) return null;
                }
                return ms.ToArray();
            }
            if (leftover.Length > 0)
            {
                int take = (int)Math.Min(leftover.Length, contentLength);
                ms.Write(leftover, 0, take);
            }
            while (ms.Length < contentLength)
            {
                int remain = RemainingMs(deadlineUtc);
                if (remain <= 0) return null;
                stream.ReadTimeout = remain;
                int n = stream.Read(buf, 0, (int)Math.Min(
                    buf.Length, contentLength - ms.Length));
                if (n <= 0) break;
                ms.Write(buf, 0, n);
            }
            return ms.Length == contentLength ? ms.ToArray() : null;
        }

        // Compiles the verified source next to the running exe,
        // self-tests the result, then hands over to a detached script
        // that swaps the exe and restarts the service with rollback.
        // Returns false (old agent untouched) on any failure before
        // the handover.
        // True while an update lock file is younger than
        // 10 minutes. A lock timestamped far in the future
        // (clock change) counts as stale, not as a fresh lock.
        internal static bool IsLockFresh(DateTime lockUtc,
            DateTime nowUtc)
        {
            double age = (nowUtc - lockUtc).TotalMinutes;
            return age < 10 && age > -10;
        }

        private bool PrepareUpdate(string source, out string detail,
            out bool conflict)
        {
            detail = "";
            conflict = false;
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            string srcPath = Path.Combine(dir, "LabControlAgent.update.cs");
            string newExe = Path.Combine(dir, "LabControlAgent.new.exe");
            string lockPath = Path.Combine(dir, "update.lock");
            // The detached swap script runs for a minute or more
            // after this request answers; the lock file stops a
            // second update (app retry, second phone) from
            // overwriting the files mid-swap. The script deletes
            // the lock on every exit path; a lock older than
            // 10 minutes is treated as abandoned.
            try
            {
                if (File.Exists(lockPath) && IsLockFresh(
                        File.GetLastWriteTimeUtc(lockPath),
                        DateTime.UtcNow))
                {
                    conflict = true;
                    detail = "another update is already in progress";
                    return false;
                }
                WriteTextRobust(lockPath,
                    DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss") +
                    " UTC, " + AgentVersion + " -> " +
                    SourceAgentVersion(source) + Environment.NewLine,
                    new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                detail = "could not create update lock: " + ex.Message;
                return false;
            }
            bool handedOver = false;
            try
            {
                WriteTextRobust(srcPath, source,
                    new UTF8Encoding(false));
                string csc = FindCompiler();
                if (csc == null)
                {
                    detail = ".NET Framework compiler not found";
                    return false;
                }
                try { DeleteRobust(newExe); } catch { }
                WriteUpdateState("compiling", "Compiling the new agent");
                string output;
                int code = RunProcess(csc,
                    "/nologo /target:exe /out:\"" + newExe + "\"" +
                    " /r:System.ServiceProcess.dll" +
                    " /r:System.Security.dll \"" + srcPath + "\"",
                    120000, out output);
                if (code != 0 || !File.Exists(newExe))
                {
                    detail = "compile failed: " + output;
                    return false;
                }
                WriteUpdateState("selftest", "Self-testing the new agent");
                code = RunProcess(newExe, "--selftest", 60000, out output);
                if (code != 0 ||
                    output.IndexOf("SELFTEST OK") < 0)
                {
                    detail = "new agent self-test failed: " + output;
                    try { DeleteRobust(newExe); } catch { }
                    return false;
                }
                if (new FileInfo(newExe).Length == 0)
                {
                    detail = "compiled agent is empty";
                    try { DeleteRobust(newExe); } catch { }
                    return false;
                }
                try
                {
                    AclGuard.ClearReadOnly(
                        Path.Combine(dir, "update.log"));
                    File.AppendAllText(Path.Combine(dir, "update.log"),
                        "[" + DateTime.Now.ToString(
                            "yyyy-MM-dd HH:mm:ss") +
                        "] Update verified and compiled, handing over " +
                        "to the swap script." + Environment.NewLine);
                }
                catch { }
                WriteUpdateState("handover", "Handed over to the swap script");
                string scriptPath = Path.Combine(dir, "apply-update.cmd");
                WriteTextRobust(scriptPath,
                    UpdateScript(dir, cfg.Port,
                        SourceAgentVersion(source)),
                    Encoding.ASCII);
                // Launch the swap script fully detached from this
                // service (one-time scheduled task as SYSTEM), so
                // stopping the service can never take the script
                // down with it mid-swap. Fall back to a direct
                // start if Task Scheduler is unavailable.
                if (!LaunchDetached(scriptPath, dir))
                {
                    ProcessStartInfo psi = new ProcessStartInfo(
                        "cmd.exe", "/c \"" + scriptPath + "\"");
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    psi.WorkingDirectory = dir;
                    Process.Start(psi);
                }
                // The script owns the lock from here and deletes
                // it on every exit path.
                handedOver = true;
                return true;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return false;
            }
            finally
            {
                if (!handedOver)
                {
                    try { DeleteRobust(lockPath); } catch { }
                }
            }
        }

        private static bool LaunchDetached(string scriptPath, string dir)
        {
            try
            {
                string output;
                int code = RunProcess("schtasks.exe",
                    "/create /tn LabControlAgentUpdate /tr \"cmd.exe /c "
                    + scriptPath + "\" /sc once /st 23:59"
                    + " /ru SYSTEM /rl HIGHEST /f", 30000, out output);
                if (code != 0) return false;
                code = RunProcess("schtasks.exe",
                    "/run /tn LabControlAgentUpdate", 30000, out output);
                return code == 0;
            }
            catch { return false; }
        }

        private static string FindCompiler()
        {
            string win = Environment.GetFolderPath(
                Environment.SpecialFolder.Windows);
            string[] candidates = {
                Path.Combine(win,
                    "Microsoft.NET\\Framework64\\v4.0.30319\\csc.exe"),
                Path.Combine(win,
                    "Microsoft.NET\\Framework\\v4.0.30319\\csc.exe")
            };
            foreach (string c in candidates)
                if (File.Exists(c)) return c;
            return null;
        }

        private static int RunProcess(string exe, string args,
            int timeoutMs, out string output)
        {
            output = "";
            ProcessStartInfo psi = new ProcessStartInfo(exe, args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                // Async reads on both streams (see RunIcacls):
                // sequential ReadToEnd can deadlock on a full
                // pipe and the timeout would never fire.
                string stdout = "";
                string stderr = "";
                Thread tOut = new Thread(new ThreadStart(delegate
                {
                    try { stdout = p.StandardOutput.ReadToEnd(); }
                    catch { }
                }));
                Thread tErr = new Thread(new ThreadStart(delegate
                {
                    try { stderr = p.StandardError.ReadToEnd(); }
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
                    output = stdout + stderr + " (timed out)";
                    return -1;
                }
                tOut.Join(5000);
                tErr.Join(5000);
                output = (stdout + stderr).Trim();
                return p.ExitCode;
            }
        }

        // The swap script. It runs detached as SYSTEM after this
        // process has answered the phone. Every step is logged to
        // update.log.
        //
        // IMPORTANT: never use timeout.exe for the waits here. The
        // script is launched from the service, which has no console
        // and no usable stdin, so timeout.exe exits immediately
        // ("Input redirection is not supported") and every wait
        // becomes a no-op. That made the old script check for
        // LISTENING only milliseconds after "sc start", conclude
        // the new agent had failed, and roll back while the new
        // service was still starting - the stop/taskkill/restore
        // race could leave the service stopped with no agent
        // answering (reported 2026-12-30). ping is the reliable
        // sleep in this context.
        //
        // Safety order: back up the running exe first (copying a
        // running exe is fine), verify the backup and the new exe
        // exist before stopping anything, write the pending
        // marker, swap, start, and wait a real 40 seconds for the
        // port plus up to 20 seconds for the new agent to prove
        // its version (agent-version.txt, written by the agent
        // itself at start - no token ever goes into a script).
        // On any failure the backup is copied back (kept, not
        // moved, so it survives for another attempt) and the
        // service is started again, with retries, so the PC is
        // never left without an agent. The pending marker stays
        // after a successful swap until the new agent has run
        // for 60 seconds and deletes it (AfterServiceStart); the
        // watchdog task restores the backup if a pending update
        // never comes up. The update lock is deleted on every
        // exit path.
        private static string AclCmdLine()
        {
            // Take ownership for Administrators FIRST (7.2.4:
            // a broken DACL can otherwise refuse every later
            // icacls write), then grant SYSTEM+Administrators,
            // remove ordinary users, and only then drop
            // inheritance, in separate commands: the DACL must
            // never pass through an empty/locked-out state
            // (5.43, Error 5 on a real PC).
            return "icacls \"%DIR%\" /setowner " +
                "\"*S-1-5-32-544\" /T /C /Q " +
                ">>\"%LOG%\" 2>&1 & " +
                "icacls \"%DIR%\" " +
                "/grant \"*S-1-5-18:(OI)(CI)F\" " +
                "\"*S-1-5-32-544:(OI)(CI)F\" /T /C /Q " +
                ">>\"%LOG%\" 2>&1 & " +
                "icacls \"%DIR%\" " +
                "/remove:g \"*S-1-5-32-545\" \"*S-1-1-0\" " +
                "\"*S-1-5-11\" " +
                "/remove:d \"*S-1-5-32-545\" \"*S-1-1-0\" " +
                "\"*S-1-5-11\" /T /C /Q >>\"%LOG%\" 2>&1 & " +
                "icacls \"%DIR%\" /inheritance:r /T /C /Q " +
                ">>\"%LOG%\" 2>&1";
        }

        private static string UpdateScript(string dir, int port,
            string expectedVersion)
        {
            string d = dir.TrimEnd('\\');
            string[] lines = {
                "@echo off",
                "set \"DIR=" + d + "\"",
                "set \"LOG=%DIR%\\update.log\"",
                "set \"PORT=" + port + "\"",
                "set \"EXPECTED=" + expectedVersion + "\"",
                "schtasks /delete /tn LabControlAgentUpdate /f >nul 2>&1",
                "attrib -R \"%DIR%\\update.lock\" >nul 2>&1",
                "echo %DATE% %TIME% swap started>>\"%DIR%\\update.lock\"",
                "call :log \"Applying agent update to %EXPECTED%...\"",
                "call :stage swapping \"Applying update\"",
                "sc failure LabControl reset= 86400 actions= restart/5000/restart/10000/restart/30000 >>\"%LOG%\" 2>&1",
                "sc failureflag LabControl 1 >>\"%LOG%\" 2>&1",
                "rem Give the HTTP response time to reach the phone.",
                "ping -n 4 127.0.0.1 >nul",
                "if not exist \"%DIR%\\LabControlAgent.new.exe\" goto abortnonew",
                "for %%F in (\"%DIR%\\LabControlAgent.new.exe\") do set \"NEWSIZE=%%~zF\"",
                "if \"%NEWSIZE%\"==\"0\" goto abortnonew",
                "for %%F in (\"%DIR%\\LabControlAgent.exe\") do set \"OLDSIZE=%%~zF\"",
                "attrib -R \"%DIR%\\LabControlAgent.bak.exe\" >nul 2>&1",
                "copy /Y \"%DIR%\\LabControlAgent.exe\" \"%DIR%\\LabControlAgent.bak.exe\" >>\"%LOG%\" 2>&1",
                "if errorlevel 1 goto abortbackup",
                "if not exist \"%DIR%\\LabControlAgent.bak.exe\" goto abortbackup",
                "for %%F in (\"%DIR%\\LabControlAgent.bak.exe\") do set \"BAKSIZE=%%~zF\"",
                "if not \"%BAKSIZE%\"==\"%OLDSIZE%\" goto abortbackup",
                "call :log \"Backup of the current agent saved.\"",
                "rem Pending marker: stays until the new agent has run",
                "rem for 60 seconds and deletes it itself.",
                "attrib -R \"%DIR%\\update-pending.txt\" >nul 2>&1",
                "echo version=%EXPECTED%>\"%DIR%\\update-pending.txt\"",
                "echo attempts=0>>\"%DIR%\\update-pending.txt\"",
                "sc stop LabControl >>\"%LOG%\" 2>&1",
                "call :waitstopped 20",
                "taskkill /F /IM LabControlAgent.exe >>\"%LOG%\" 2>&1",
                "ping -n 2 127.0.0.1 >nul",
                "del /F /Q \"%DIR%\\agent-version.txt\" >nul 2>&1",
                "attrib -R \"%DIR%\\LabControlAgent.exe\" >nul 2>&1",
                "move /Y \"%DIR%\\LabControlAgent.new.exe\" \"%DIR%\\LabControlAgent.exe\" >>\"%LOG%\" 2>&1",
                "if errorlevel 1 goto rollback",
                AclCmdLine(),
                "call :log \"New agent in place, starting service...\"",
                "call :stage starting \"Starting the new agent\"",
                "sc start LabControl >>\"%LOG%\" 2>&1",
                "call :waitlistening 40",
                "if not defined LISTENING goto rollbacklog",
                "call :stage verifying \"Waiting for the new version\"",
                "call :waitversion 20",
                "if defined VEROK goto done",
                "call :log \"New agent is listening but did not prove version %EXPECTED%, rolling back.\"",
                "goto rollback",
                ":rollbacklog",
                "call :log \"New agent did not come up, rolling back.\"",
                ":rollback",
                "call :stage rollingback \"Rolling back to the previous agent\"",
                "attrib -R \"%DIR%\\update.lock\" >nul 2>&1",
                "echo %DATE% %TIME% rollback>>\"%DIR%\\update.lock\"",
                "sc stop LabControl >>\"%LOG%\" 2>&1",
                "call :waitstopped 20",
                "taskkill /F /IM LabControlAgent.exe >>\"%LOG%\" 2>&1",
                "ping -n 2 127.0.0.1 >nul",
                "attrib -R \"%DIR%\\LabControlAgent.exe\" >nul 2>&1",
                "set \"COPYOK=\"",
                "copy /Y \"%DIR%\\LabControlAgent.bak.exe\" \"%DIR%\\LabControlAgent.exe\" >>\"%LOG%\" 2>&1",
                "if not errorlevel 1 set \"COPYOK=1\"",
                "if not defined COPYOK call :log \"WARNING: restoring the backup exe failed; keeping the pending marker so the watchdog retries.\"",
                AclCmdLine(),
                "del /F /Q \"%DIR%\\agent-version.txt\" >nul 2>&1",
                "sc start LabControl >>\"%LOG%\" 2>&1",
                "call :waitlistening 40",
                "if defined LISTENING goto rolledback",
                "call :log \"Agent still not listening, retrying service start...\"",
                "for /L %%i in (1,1,5) do (",
                "  sc start LabControl >>\"%LOG%\" 2>&1",
                "  ping -n 4 127.0.0.1 >nul",
                "  call :checklistening",
                "  if defined LISTENING goto recovered",
                ")",
                "call :log \"ERROR: agent is not listening after update and rollback.\"",
                "call :stage failed \"Agent did not start after rollback\"",
                "sc query LabControl >>\"%LOG%\" 2>&1",
                "del /F /Q \"%DIR%\\update.lock\" >nul 2>&1",
                "exit /b 1",
                ":recovered",
                "call :log \"Agent is listening again after retries.\"",
                "rem Keep the pending marker if the new agent is",
                "rem the one running (it still has to prove itself)",
                "rem or if the rollback copy failed (the watchdog",
                "rem must retry the restore).",
                "findstr /x /c:\"%EXPECTED%\" \"%DIR%\\agent-version.txt\" >nul 2>&1",
                "if errorlevel 1 if defined COPYOK del /F /Q \"%DIR%\\update-pending.txt\" >nul 2>&1",
                "del /F /Q \"%DIR%\\update.lock\" >nul 2>&1",
                "exit /b 0",
                ":rolledback",
                "call :stage rolledback \"Previous agent restored\"",
                "call :log \"Rolled back to the previous agent, listening.\"",
                "if defined COPYOK del /F /Q \"%DIR%\\update-pending.txt\" >nul 2>&1",
                "if not defined COPYOK call :log \"Rollback copy had failed; pending marker kept for the watchdog.\"",
                "del /F /Q \"%DIR%\\update.lock\" >nul 2>&1",
                "exit /b 0",
                ":abortnonew",
                "call :stage failed \"Update aborted, old agent kept\"",
                "call :log \"ERROR: new agent file missing, update aborted, current agent untouched.\"",
                "sc start LabControl >>\"%LOG%\" 2>&1",
                "del /F /Q \"%DIR%\\update.lock\" >nul 2>&1",
                "exit /b 1",
                ":abortbackup",
                "call :stage failed \"Update aborted, old agent kept\"",
                "call :log \"ERROR: could not back up the current agent, update aborted, current agent untouched.\"",
                "sc start LabControl >>\"%LOG%\" 2>&1",
                "del /F /Q \"%DIR%\\update.lock\" >nul 2>&1",
                "exit /b 1",
                ":done",
                "call :log \"Agent update applied; new agent listening and version %EXPECTED% confirmed.\"",
                "call :stage done \"Update applied\"",
                "del /F /Q \"%DIR%\\LabControlAgent.update.cs\" >nul 2>&1",
                "del /F /Q \"%DIR%\\update.lock\" >nul 2>&1",
                "exit /b 0",
                ":waitstopped",
                "for /L %%i in (1,1,%~1) do (",
                "  sc query LabControl | findstr /C:\"STOPPED\" >nul 2>&1",
                "  if not errorlevel 1 exit /b 0",
                "  ping -n 2 127.0.0.1 >nul",
                ")",
                "exit /b 0",
                ":checklistening",
                "set \"LISTENING=\"",
                "netstat -an | findstr /C:\":%PORT% \" | findstr /C:\"LISTENING\" >nul 2>&1",
                "if not errorlevel 1 set \"LISTENING=1\"",
                "exit /b 0",
                ":waitlistening",
                "set \"LISTENING=\"",
                "for /L %%i in (1,1,%~1) do (",
                "  if not defined LISTENING (",
                "    call :checklistening",
                "    if not defined LISTENING ping -n 2 127.0.0.1 >nul",
                "  )",
                ")",
                "if not defined LISTENING call :checklistening",
                "exit /b 0",
                ":waitversion",
                "set \"VEROK=\"",
                "for /L %%i in (1,1,%~1) do (",
                "  if not defined VEROK (",
                "    findstr /x /c:\"%EXPECTED%\" \"%DIR%\\agent-version.txt\" >nul 2>&1",
                "    if not errorlevel 1 set \"VEROK=1\"",
                "    if not defined VEROK ping -n 2 127.0.0.1 >nul",
                "  )",
                ")",
                "exit /b 0",
                ":stage",
                "echo stage=%~1>\"%DIR%\\update-state.txt\"",
                "echo message=%~2>>\"%DIR%\\update-state.txt\"",
                "exit /b 0",
                ":log",
                "echo [%DATE% %TIME%] %~1 >> \"%LOG%\"",
                "exit /b 0"
            };
            StringBuilder sb = new StringBuilder();
            foreach (string line in lines) sb.AppendLine(line);
            return sb.ToString();
        }

        // ---------- pending-update proof + watchdog ----------
        // After a swap, update-pending.txt remains until the new
        // agent has stayed up for 60 seconds. Each start of the
        // new agent counts an attempt; if it keeps crashing
        // before proving itself (4th start), it hands over to the
        // restore script, which puts the backup exe back. If the
        // new agent cannot start at all, the watchdog scheduled
        // task (every 5 minutes and at boot) notices the marker
        // with nothing listening and restores the backup. A
        // failed update therefore never leaves the PC without a
        // working agent.
        internal static bool ParsePendingMarker(string text,
            out string version, out int attempts)
        {
            version = "";
            attempts = 0;
            if (string.IsNullOrEmpty(text)) return false;
            foreach (string raw in text.Replace("\r\n", "\n")
                         .Split('\n'))
            {
                string line = raw.Trim().TrimStart('\ufeff');
                if (line.StartsWith("version="))
                    version = line.Substring(8).Trim();
                else if (line.StartsWith("attempts="))
                    int.TryParse(line.Substring(9).Trim(),
                        out attempts);
            }
            return version.Length > 0;
        }

        private void WriteVersionFile()
        {
            try
            {
                WriteTextRobust(Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory,
                    "agent-version.txt"),
                    AgentVersion + Environment.NewLine,
                    new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Log.Write("WARNING: could not write " +
                    "agent-version.txt: " + ex.Message);
            }
        }

        // Byte-for-byte file comparison (same length and same
        // content). Used to tell "the swap never happened" (the
        // running exe is still the backup) from a real pending
        // update. False on any error or missing file.
        internal static bool FilesIdentical(string a, string b)
        {
            try
            {
                FileInfo fa = new FileInfo(a);
                FileInfo fb = new FileInfo(b);
                if (!fa.Exists || !fb.Exists) return false;
                if (fa.Length != fb.Length) return false;
                using (FileStream sa = fa.OpenRead())
                using (FileStream sb = fb.OpenRead())
                {
                    byte[] ba = new byte[65536];
                    byte[] bb = new byte[65536];
                    while (true)
                    {
                        int na = sa.Read(ba, 0, ba.Length);
                        int nb = sb.Read(bb, 0, bb.Length);
                        if (na != nb) return false;
                        if (na == 0) return true;
                        for (int i = 0; i < na; i++)
                            if (ba[i] != bb[i]) return false;
                    }
                }
            }
            catch { return false; }
        }

        internal static void AfterServiceStart(Config cfg)
        {
            try
            {
                string dir = AppDomain.CurrentDomain.BaseDirectory;
                EnsureWatchdog(dir, cfg.Port);
                string marker = Path.Combine(dir,
                    "update-pending.txt");
                if (!File.Exists(marker)) return;
                string version;
                int attempts;
                if (!ParsePendingMarker(
                        File.ReadAllText(marker),
                        out version, out attempts))
                {
                    try { DeleteRobust(marker); } catch { }
                    return;
                }
                if (version != AgentVersion)
                {
                    // An older agent is running again (rollback
                    // finished), a swap is still in flight, or
                    // power was lost between writing the marker
                    // and moving the new exe into place - then
                    // the exe on disk is still identical to the
                    // backup and there is nothing to roll back:
                    // clear the marker instead of letting the
                    // watchdog restart/restore a healthy agent.
                    // Only once no swap can still be running
                    // (update lock absent or stale); if the lock
                    // is fresh, re-check after it goes stale.
                    string exePath = Path.Combine(dir,
                        "LabControlAgent.exe");
                    string bakPath = Path.Combine(dir,
                        "LabControlAgent.bak.exe");
                    string lockPath = Path.Combine(dir,
                        "update.lock");
                    bool identical = FilesIdentical(exePath,
                        bakPath);
                    bool lockFresh = File.Exists(lockPath) &&
                        IsLockFresh(
                            File.GetLastWriteTimeUtc(lockPath),
                            DateTime.UtcNow);
                    if (identical && !lockFresh)
                    {
                        Log.Write("Pending-update marker for " +
                            version + " but the agent exe is " +
                            "identical to the backup (swap never " +
                            "happened or rollback already done); " +
                            "clearing marker, no restart needed.");
                        try { DeleteRobust(marker); } catch { }
                        try { DeleteRobust(lockPath); } catch { }
                        return;
                    }
                    if (identical && lockFresh)
                    {
                        Thread recheck = new Thread(
                            new ThreadStart(delegate
                        {
                            Thread.Sleep(11 * 60 * 1000);
                            try
                            {
                                string v;
                                int a;
                                if (File.Exists(marker) &&
                                    ParsePendingMarker(
                                        File.ReadAllText(marker),
                                        out v, out a) &&
                                    v != AgentVersion &&
                                    FilesIdentical(exePath,
                                        bakPath) &&
                                    !(File.Exists(lockPath) &&
                                        IsLockFresh(
                                            File.GetLastWriteTimeUtc(
                                                lockPath),
                                            DateTime.UtcNow)))
                                {
                                    DeleteRobust(marker);
                                    DeleteRobust(lockPath);
                                    Log.Write("Cleared pending-" +
                                        "update marker for " + v +
                                        ": exe identical to " +
                                        "backup, no rollback " +
                                        "needed.");
                                }
                            }
                            catch { }
                        }));
                        recheck.IsBackground = true;
                        recheck.Start();
                        return;
                    }
                    // Only clear a marker that is clearly stale.
                    double ageMinutes = (DateTime.UtcNow -
                        File.GetLastWriteTimeUtc(marker))
                        .TotalMinutes;
                    if (ageMinutes > 10)
                    {
                        Log.Write("Clearing stale pending-update " +
                            "marker for " + version + " (running " +
                            AgentVersion + ").");
                        try { DeleteRobust(marker); } catch { }
                    }
                    return;
                }
                attempts++;
                Log.Write("Pending update to " + version +
                    ": start attempt " + attempts + ".");
                if (attempts >= 4)
                {
                    Log.Write("New agent did not stay up; " +
                        "restoring the previous agent.");
                    string restore = Path.Combine(dir,
                        "restore-agent.cmd");
                    WriteIfChanged(restore,
                        RestoreScript(dir, cfg.Port));
                    if (!LaunchDetached(restore, dir))
                    {
                        ProcessStartInfo psi = new ProcessStartInfo(
                            "cmd.exe", "/c \"" + restore + "\"");
                        psi.UseShellExecute = false;
                        psi.CreateNoWindow = true;
                        psi.WorkingDirectory = dir;
                        Process.Start(psi);
                    }
                    return;
                }
                WriteTextRobust(marker,
                    "version=" + version + Environment.NewLine +
                    "attempts=" + attempts + Environment.NewLine,
                    new UTF8Encoding(false));
                Thread proof = new Thread(new ThreadStart(delegate
                {
                    Thread.Sleep(60000);
                    try
                    {
                        string v;
                        int a;
                        if (File.Exists(marker) &&
                            ParsePendingMarker(
                                File.ReadAllText(marker),
                                out v, out a) &&
                            v == AgentVersion)
                        {
                            DeleteRobust(marker);
                            Log.Write("Update to " + AgentVersion +
                                " confirmed after 60 s uptime.");
                        }
                    }
                    catch { }
                }));
                proof.IsBackground = true;
                proof.Start();
            }
            catch (Exception ex)
            {
                Log.Write("Pending-update check failed: " +
                    ex.Message);
            }
        }

        // Writes the watchdog + restore scripts and (re)creates
        // the watchdog scheduled tasks, so PCs that only ever
        // update from the app get the safety net without an
        // installer run. Failures are logged, never fatal.
        // Rewriting a .cmd file while cmd.exe is running it can
        // corrupt the run (batch files are read by offset), so
        // only write when the content actually changed.
        private static void WriteIfChanged(string path, string text)
        {
            try
            {
                if (File.Exists(path) &&
                    File.ReadAllText(path, Encoding.ASCII) == text)
                    return;
            }
            catch { }
            WriteTextRobust(path, text, Encoding.ASCII);
        }

        private static void EnsureWatchdog(string dir, int port)
        {
            try
            {
                WriteIfChanged(Path.Combine(dir, "watchdog.cmd"),
                    WatchdogScript(dir, port));
                WriteIfChanged(Path.Combine(dir,
                    "restore-agent.cmd"),
                    RestoreScript(dir, port));
                string watchdog = Path.Combine(dir, "watchdog.cmd");
                string output;
                int code = RunProcess("schtasks.exe",
                    "/create /tn LabControlAgentWatchdog " +
                    "/tr \"cmd.exe /c " + watchdog + "\" " +
                    "/sc minute /mo 5 /ru SYSTEM /rl HIGHEST /f",
                    15000, out output);
                if (code != 0)
                    Log.Write("WARNING: watchdog task not created: " +
                        output);
                code = RunProcess("schtasks.exe",
                    "/create /tn LabControlAgentWatchdogBoot " +
                    "/tr \"cmd.exe /c " + watchdog + "\" " +
                    "/sc onstart /delay 0002:00 " +
                    "/ru SYSTEM /rl HIGHEST /f",
                    15000, out output);
                if (code != 0)
                    Log.Write("WARNING: boot watchdog task not " +
                        "created: " + output);
            }
            catch (Exception ex)
            {
                Log.Write("WARNING: watchdog setup failed: " +
                    ex.Message);
            }
        }

        private static string WatchdogScript(string dir, int port)
        {
            string d = dir.TrimEnd('\\');
            string[] lines = {
                "@echo off",
                "set \"DIR=" + d + "\"",
                "set \"LOG=%DIR%\\update.log\"",
                "set \"PORT=" + port + "\"",
                "rem Only a pending update needs the watchdog.",
                "if not exist \"%DIR%\\update-pending.txt\" exit /b 0",
                "rem A swap/installer still running owns the exe;",
                "rem never race it. A lock older than 10 minutes is",
                "rem abandoned (power loss) and no longer blocks.",
                "if not exist \"%DIR%\\update.lock\" goto lockfree",
                "powershell -NoProfile -Command \"if (((Get-Date)-(Get-Item ($env:DIR+'\\update.lock')).LastWriteTime).TotalMinutes -gt 10) {exit 0} else {exit 1}\" >nul 2>&1",
                "if errorlevel 1 exit /b 0",
                "del /F /Q \"%DIR%\\update.lock\" >nul 2>&1",
                "call :log \"Watchdog: cleared a stale update lock.\"",
                ":lockfree",
                "set \"PENDING=\"",
                "for /f \"usebackq tokens=1,2 delims==\" %%A in (\"%DIR%\\update-pending.txt\") do if \"%%A\"==\"version\" set \"PENDING=%%B\"",
                "if \"%PENDING%\"==\"\" exit /b 0",
                "call :check",
                "if defined VEROK if defined LISTENING exit /b 0",
                "rem The service may simply not have started yet",
                "rem (boot): start it and wait up to 120 seconds,",
                "rem checking every few seconds, before deciding",
                "rem the pending update failed. 20 seconds was too",
                "rem short on a slow boot and rolled back healthy",
                "rem updates.",
                "sc start LabControl >>\"%LOG%\" 2>&1",
                "set \"PROVEN=\"",
                "for /L %%i in (1,1,24) do (",
                "  if not defined PROVEN (",
                "    call :check",
                "    if defined VEROK if defined LISTENING set \"PROVEN=1\"",
                "    if \"%%i\"==\"12\" sc start LabControl >>\"%LOG%\" 2>&1",
                "    if not defined PROVEN ping -n 6 127.0.0.1 >nul",
                "  )",
                ")",
                "if defined PROVEN exit /b 0",
                "call :check",
                "if defined VEROK if defined LISTENING exit /b 0",
                "rem Someone else (installer, swap script, another",
                "rem watchdog) may have taken over while we waited.",
                "if not exist \"%DIR%\\update-pending.txt\" exit /b 0",
                "if exist \"%DIR%\\update.lock\" exit /b 0",
                "if not exist \"%DIR%\\LabControlAgent.bak.exe\" exit /b 0",
                "rem Power lost between marker and exe move (or a",
                "rem rollback already finished): the exe is still",
                "rem identical to the backup, so restoring it would",
                "rem only restart a healthy agent for nothing.",
                "fc /b \"%DIR%\\LabControlAgent.exe\" \"%DIR%\\LabControlAgent.bak.exe\" >nul 2>&1",
                "if not errorlevel 1 goto identical",
                "call :log \"Watchdog: pending update %PENDING% never came up, restoring the previous agent.\"",
                "attrib -R \"%DIR%\\update.lock\" >nul 2>&1",
                "echo %DATE% %TIME% watchdog restore>>\"%DIR%\\update.lock\"",
                "sc stop LabControl >>\"%LOG%\" 2>&1",
                "call :waitstopped 20",
                "taskkill /F /IM LabControlAgent.exe >>\"%LOG%\" 2>&1",
                "ping -n 2 127.0.0.1 >nul",
                "attrib -R \"%DIR%\\LabControlAgent.exe\" >nul 2>&1",
                "copy /Y \"%DIR%\\LabControlAgent.bak.exe\" \"%DIR%\\LabControlAgent.exe\" >>\"%LOG%\" 2>&1",
                "if errorlevel 1 goto restorefailed",
                AclCmdLine(),
                "del /F /Q \"%DIR%\\agent-version.txt\" >nul 2>&1",
                "sc start LabControl >>\"%LOG%\" 2>&1",
                "call :waitlistening 40",
                "if not defined LISTENING goto restorednotlistening",
                "del /F /Q \"%DIR%\\update-pending.txt\" >nul 2>&1",
                "del /F /Q \"%DIR%\\update.lock\" >nul 2>&1",
                "call :log \"Watchdog: previous agent restored and listening.\"",
                "exit /b 0",
                ":identical",
                "call :log \"Watchdog: agent exe is identical to the backup (swap never happened or rollback already done); not restoring.\"",
                "sc start LabControl >>\"%LOG%\" 2>&1",
                "call :waitlistening 40",
                "if defined LISTENING del /F /Q \"%DIR%\\update-pending.txt\" >nul 2>&1",
                "if defined LISTENING del /F /Q \"%DIR%\\update.lock\" >nul 2>&1",
                "if defined LISTENING call :log \"Watchdog: agent listening; pending marker cleared without a restart.\"",
                "if not defined LISTENING call :log \"Watchdog: agent still not listening; marker kept, will retry starting it.\"",
                "exit /b 0",
                ":restorednotlistening",
                "call :log \"Watchdog ERROR: previous agent restored but not listening; marker kept for the next watchdog run.\"",
                "del /F /Q \"%DIR%\\update.lock\" >nul 2>&1",
                "exit /b 1",
                ":restorefailed",
                "call :log \"Watchdog ERROR: restoring the backup exe failed; marker kept so the next watchdog run retries.\"",
                "del /F /Q \"%DIR%\\update.lock\" >nul 2>&1",
                "sc start LabControl >>\"%LOG%\" 2>&1",
                "exit /b 1",
                ":check",
                "set \"LISTENING=\"",
                "set \"VEROK=\"",
                "netstat -an | findstr /C:\":%PORT% \" | findstr /C:\"LISTENING\" >nul 2>&1",
                "if not errorlevel 1 set \"LISTENING=1\"",
                "findstr /x /c:\"%PENDING%\" \"%DIR%\\agent-version.txt\" >nul 2>&1",
                "if not errorlevel 1 set \"VEROK=1\"",
                "exit /b 0",
                ":waitlistening",
                "set \"LISTENING=\"",
                "for /L %%i in (1,1,%~1) do (",
                "  if not defined LISTENING (",
                "    netstat -an | findstr /C:\":%PORT% \" | findstr /C:\"LISTENING\" >nul 2>&1",
                "    if not errorlevel 1 set \"LISTENING=1\"",
                "    if not defined LISTENING ping -n 2 127.0.0.1 >nul",
                "  )",
                ")",
                "exit /b 0",
                ":waitstopped",
                "for /L %%i in (1,1,%~1) do (",
                "  sc query LabControl | findstr /C:\"STOPPED\" >nul 2>&1",
                "  if not errorlevel 1 exit /b 0",
                "  ping -n 2 127.0.0.1 >nul",
                ")",
                "exit /b 0",
                ":log",
                "echo [%DATE% %TIME%] %~1 >> \"%LOG%\"",
                "exit /b 0"
            };
            StringBuilder sb = new StringBuilder();
            foreach (string line in lines) sb.AppendLine(line);
            return sb.ToString();
        }

        private static string RestoreScript(string dir, int port)
        {
            string d = dir.TrimEnd('\\');
            string[] lines = {
                "@echo off",
                "set \"DIR=" + d + "\"",
                "set \"LOG=%DIR%\\update.log\"",
                "set \"PORT=" + port + "\"",
                "schtasks /delete /tn LabControlAgentUpdate /f >nul 2>&1",
                "call :log \"Restoring the previous agent...\"",
                "attrib -R \"%DIR%\\update.lock\" >nul 2>&1",
                "echo %DATE% %TIME% restore>>\"%DIR%\\update.lock\"",
                "ping -n 3 127.0.0.1 >nul",
                "if not exist \"%DIR%\\LabControlAgent.bak.exe\" goto nobak",
                "sc stop LabControl >>\"%LOG%\" 2>&1",
                "call :waitstopped 20",
                "taskkill /F /IM LabControlAgent.exe >>\"%LOG%\" 2>&1",
                "ping -n 2 127.0.0.1 >nul",
                "attrib -R \"%DIR%\\LabControlAgent.exe\" >nul 2>&1",
                "copy /Y \"%DIR%\\LabControlAgent.bak.exe\" \"%DIR%\\LabControlAgent.exe\" >>\"%LOG%\" 2>&1",
                "if errorlevel 1 goto restorefailed",
                AclCmdLine(),
                "del /F /Q \"%DIR%\\agent-version.txt\" >nul 2>&1",
                "sc start LabControl >>\"%LOG%\" 2>&1",
                "call :waitlistening 40",
                "if not defined LISTENING goto restorednotlistening",
                "del /F /Q \"%DIR%\\update-pending.txt\" >nul 2>&1",
                "del /F /Q \"%DIR%\\update.lock\" >nul 2>&1",
                "call :log \"Previous agent restored and listening.\"",
                "exit /b 0",
                ":restorednotlistening",
                "call :log \"ERROR: previous agent restored but not listening; marker kept for the watchdog.\"",
                "del /F /Q \"%DIR%\\update.lock\" >nul 2>&1",
                "exit /b 1",
                ":nobak",
                "call :log \"ERROR: no backup agent to restore.\"",
                "del /F /Q \"%DIR%\\update-pending.txt\" >nul 2>&1",
                "del /F /Q \"%DIR%\\update.lock\" >nul 2>&1",
                "exit /b 1",
                ":restorefailed",
                "call :log \"ERROR: restoring the backup exe failed; marker kept so the watchdog retries.\"",
                "del /F /Q \"%DIR%\\update.lock\" >nul 2>&1",
                "sc start LabControl >>\"%LOG%\" 2>&1",
                "exit /b 1",
                ":waitlistening",
                "set \"LISTENING=\"",
                "for /L %%i in (1,1,%~1) do (",
                "  if not defined LISTENING (",
                "    netstat -an | findstr /C:\":%PORT% \" | findstr /C:\"LISTENING\" >nul 2>&1",
                "    if not errorlevel 1 set \"LISTENING=1\"",
                "    if not defined LISTENING ping -n 2 127.0.0.1 >nul",
                "  )",
                ")",
                "exit /b 0",
                ":waitstopped",
                "for /L %%i in (1,1,%~1) do (",
                "  sc query LabControl | findstr /C:\"STOPPED\" >nul 2>&1",
                "  if not errorlevel 1 exit /b 0",
                "  ping -n 2 127.0.0.1 >nul",
                ")",
                "exit /b 0",
                ":log",
                "echo [%DATE% %TIME%] %~1 >> \"%LOG%\"",
                "exit /b 0"
            };
            StringBuilder sb = new StringBuilder();
            foreach (string line in lines) sb.AppendLine(line);
            return sb.ToString();
        }

        private void HandleFileRequest(NetworkStream stream, TcpClient client,
            string path, string query, Dictionary<string, string> headers,
            byte[] leftover, long contentLength, string body, string remote,
            bool wantsContinue)
        {
            string token;
            if (path == "/files/upload")
            {
                if (!headers.TryGetValue("x-labcontrol-token", out token))
                    token = "";
            }
            else
            {
                token = ExtractToken(body);
            }
            string fileNonce;
            if (!Authorize(stream, remote, path,
                    path + (query.Length > 0 ? "?" + query : ""), "POST",
                    headers, path == "/files/upload" ? null : body, token,
                    out fileNonce)) return;
            bool macFile = fileNonce != null;
            string fileBodyHash = "";
            if (macFile) headers.TryGetValue("x-lc-body-sha256",
                out fileBodyHash);

            if (path == "/files/list")
            {
                string rel = ExtractJsonString(body, "path");
                string dirFull, cleanPath;
                if (!SafeBrowsePath(rel, out dirFull, out cleanPath))
                {
                    SendJson(stream, 400, false, "পথটি ঠিক নয়।");
                    return;
                }
                if (cleanPath.Length > 0 && IsDeniedPath(dirFull))
                {
                    SendJson(stream, 403, false,
                        "এই ফোল্ডারটি খোলা যাবে না।");
                    return;
                }
                StringBuilder sb = new StringBuilder();
                sb.Append("{\"ok\":true,\"agent\":\"")
                  .Append(AgentVersion).Append("\",\"pc\":\"")
                  .Append(JsonEscape(Environment.MachineName))
                  .Append("\",\"folder\":\"")
                  .Append(JsonEscape(DownloadsFolder()))
                  .Append("\",\"path\":\"").Append(JsonEscape(cleanPath))
                  .Append("\",\"files\":[");
                bool firstEntry = true;
                bool truncated = false;
                int entryCount = 0;
                if (cleanPath.Length == 0)
                {
                    // Drive list.
                    foreach (DriveInfo drive in DriveInfo.GetDrives())
                    {
                        try
                        {
                            if (!drive.IsReady) continue;
                            string letter = drive.Name.Substring(0, 2);
                            string label = letter;
                            try
                            {
                                if (!string.IsNullOrEmpty(drive.VolumeLabel))
                                    label = letter + " (" + drive.VolumeLabel + ")";
                            }
                            catch { }
                            if (!firstEntry) sb.Append(",");
                            firstEntry = false;
                            sb.Append("{\"name\":\"")
                              .Append(JsonEscape(label))
                              .Append("\",\"path\":\"")
                              .Append(JsonEscape(letter + "/"))
                              .Append("\",\"dir\":true,\"size\":0,\"modified\":0}");
                        }
                        catch { }
                    }
                }
                else
                {
                    if (!Directory.Exists(dirFull))
                    {
                        SendJson(stream, 404, false, "ফোল্ডারটি পাওয়া যায়নি।");
                        return;
                    }
                    // Folders first, then files, each by name. Entries
                    // that cannot be read are skipped so one protected
                    // item never breaks the whole list.
                    string[] dirs = null;
                    string[] files = null;
                    try { dirs = Directory.GetDirectories(dirFull); }
                    catch (UnauthorizedAccessException)
                    {
                        SendJson(stream, 403, false,
                            "এই ফোল্ডার খোলার অনুমতি নেই।");
                        return;
                    }
                    catch (Exception ex)
                    {
                        Log.Write("Folder list failed: " + ex.Message);
                        SendJson(stream, 500, false,
                            "ফোল্ডারটি খোলা যায়নি। আবার চেষ্টা করুন।");
                        return;
                    }
                    try { files = Directory.GetFiles(dirFull); }
                    catch { files = new string[0]; }
                    Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                    foreach (string d in dirs)
                    {
                        if (IsDeniedPath(d)) continue;
                        if (entryCount >= MaxListEntries)
                        { truncated = true; break; }
                        try
                        {
                            DirectoryInfo di = new DirectoryInfo(d);
                            if (!firstEntry) sb.Append(",");
                            firstEntry = false;
                            entryCount++;
                            sb.Append("{\"name\":\"")
                              .Append(JsonEscape(di.Name))
                              .Append("\",\"path\":\"")
                              .Append(JsonEscape(ChildPath(cleanPath, di.Name)))
                              .Append("\",\"dir\":true,\"size\":0,\"modified\":")
                              .Append(EpochMs(di.LastWriteTimeUtc))
                              .Append("}");
                        }
                        catch { }
                    }
                    foreach (string f in files)
                    {
                        if (IsDeniedPath(f)) continue;
                        if (entryCount >= MaxListEntries)
                        { truncated = true; break; }
                        try
                        {
                            FileInfo fi = new FileInfo(f);
                            // Hide our own in-progress upload temp files.
                            if (fi.Name.StartsWith(".labcontrol-") &&
                                fi.Name.EndsWith(".tmp"))
                                continue;
                            if (!firstEntry) sb.Append(",");
                            firstEntry = false;
                            entryCount++;
                            sb.Append("{\"name\":\"")
                              .Append(JsonEscape(fi.Name))
                              .Append("\",\"path\":\"")
                              .Append(JsonEscape(ChildPath(cleanPath, fi.Name)))
                              .Append("\",\"dir\":false,\"size\":")
                              .Append(fi.Length)
                              .Append(",\"modified\":")
                              .Append(EpochMs(fi.LastWriteTimeUtc))
                              .Append("}");
                        }
                        catch { }
                    }
                }
                sb.Append("],\"truncated\":")
                  .Append(truncated ? "true" : "false").Append("}");
                Send(stream, 200, "application/json; charset=utf-8", sb.ToString());
                return;
            }

            if (path == "/files/upload")
            {
                // Validate everything before telling the phone to send
                // the body (100 Continue). Rejecting after that made
                // the phone stream into a closing socket and report a
                // connection reset instead of the real error.
                string name = SanitizeFileName(QueryValue(query, "name"));
                if (name.Length == 0)
                {
                    SendJson(stream, 400, false, "ফাইলের নাম ঠিক নয়।");
                    return;
                }
                string dirFull = DownloadsFolder();
                if (IsDeniedPath(dirFull))
                {
                    SendJson(stream, 500, false,
                        "Downloads ফোল্ডারে ফাইল রাখা যায়নি।");
                    return;
                }
                try { Directory.CreateDirectory(dirFull); }
                catch
                {
                    SendJson(stream, 500, false,
                        "Downloads ফোল্ডারে ফাইল রাখা যায়নি।");
                    return;
                }
                bool chunked = IsChunked(headers);
                if (!chunked && contentLength < 0)
                {
                    SendJson(stream, 400, false,
                        "ফাইল পাঠানোর অনুরোধ ঠিক নয়। আবার চেষ্টা করুন।");
                    return;
                }
                if (!chunked && contentLength > MaxFileBytes)
                {
                    SendJson(stream, 400, false,
                        "ফাইলটি অনেক বড়। সর্বোচ্চ ২০০ MB পাঠানো যায়।");
                    return;
                }
                string dest = Path.Combine(dirFull, name);
                if (Directory.Exists(dest))
                {
                    SendJson(stream, 400, false,
                        "একই নামে একটি ফোল্ডার আছে, ফাইল রাখা যায়নি।");
                    return;
                }
                client.ReceiveTimeout = 120000;
                client.SendTimeout = 120000;
                if (wantsContinue)
                {
                    byte[] cont = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 100 Continue\r\n\r\n");
                    stream.Write(cont, 0, cont.Length);
                    stream.Flush();
                    unreadBodyBytes = chunked ? -1
                        : Math.Max(0, contentLength - leftover.Length);
                }
                // Overall transfer deadline sized to the file
                // (at least ~32 KB/s) so a stalled upload cannot
                // hold its connection slot forever, while a slow
                // but real Wi-Fi transfer is never cut off. The
                // per-read timeout stays 120 s.
                DateTime transferDeadline = DateTime.UtcNow
                    .AddSeconds(chunked ? 3600
                        : 120 + contentLength / 32768);
                Log.Write("File upload started from " + remote + ": " +
                    name + " to " + dirFull +
                    (chunked ? " (chunked)" :
                        " (" + contentLength + " bytes)"));
                // Short temp name: name + suffix could exceed the
                // Windows path length limit for long file names.
                string tmp = Path.Combine(dirFull, ".labcontrol-" +
                    Guid.NewGuid().ToString("N") + ".tmp");
                long written = 0;
                try
                {
                    using (FileStream fs = new FileStream(tmp, FileMode.Create,
                            FileAccess.Write, FileShare.None))
                    {
                        byte[] buf = new byte[65536];
                        if (chunked)
                        {
                            ChunkReader reader =
                                new ChunkReader(stream, leftover,
                                    transferDeadline);
                            while (true)
                            {
                                string line = reader.ReadLine();
                                if (line == null)
                                    throw new IOException("chunk size missing");
                                int semi = line.IndexOf(';');
                                if (semi >= 0) line = line.Substring(0, semi);
                                long size;
                                if (!long.TryParse(line.Trim(),
                                        System.Globalization.NumberStyles.HexNumber,
                                        null, out size) || size < 0)
                                    throw new IOException("bad chunk size");
                                if (size == 0)
                                {
                                    string trailer;
                                    do { trailer = reader.ReadLine(); }
                                    while (!string.IsNullOrEmpty(trailer));
                                    break;
                                }
                                if (!ChunkSizeAllowed(size, written,
                                        MaxFileBytes))
                                    throw new IOException("file too large");
                                long remaining = size;
                                while (remaining > 0)
                                {
                                    int want = (int)Math.Min(
                                        buf.Length, remaining);
                                    if (!reader.ReadExact(buf, want))
                                        throw new IOException("chunk truncated");
                                    fs.Write(buf, 0, want);
                                    written += want;
                                    remaining -= want;
                                }
                                if (reader.ReadLine() == null)
                                    throw new IOException("chunk ending missing");
                            }
                        }
                        else
                        {
                            if (leftover.Length > 0)
                            {
                                int take = (int)Math.Min(
                                    leftover.Length, contentLength);
                                fs.Write(leftover, 0, take);
                                written += take;
                            }
                            while (written < contentLength)
                            {
                                int remain = RemainingMs(
                                    transferDeadline);
                                if (remain <= 0)
                                    throw new IOException(
                                        "upload deadline passed");
                                stream.ReadTimeout = remain;
                                int n = stream.Read(buf, 0, (int)Math.Min(
                                    buf.Length, contentLength - written));
                                if (n <= 0) break;
                                fs.Write(buf, 0, n);
                                written += n;
                            }
                        }
                    }
                    if (!chunked && written != contentLength)
                    {
                        unreadBodyBytes = 0;
                        try { File.Delete(tmp); } catch { }
                        SendJson(stream, 400, false,
                            "ফাইল পুরোপুরি পৌঁছায়নি, আবার চেষ্টা করুন।");
                        return;
                    }
                    if (macFile && !string.Equals(
                            Crypto.Sha256FileHex(tmp),
                            fileBodyHash.ToLowerInvariant(),
                            StringComparison.Ordinal))
                    {
                        unreadBodyBytes = 0;
                        try { File.Delete(tmp); } catch { }
                        Log.Write("File upload rejected from " + remote +
                            ": body hash mismatch");
                        SendJson(stream, 400, false,
                            "ফাইল পুরোপুরি পৌঁছায়নি বা বদলে গেছে। আবার চেষ্টা করুন।");
                        return;
                    }
                    if (File.Exists(dest))
                    {
                        try
                        {
                            File.SetAttributes(dest, FileAttributes.Normal);
                        }
                        catch { }
                        File.Delete(dest);
                    }
                    unreadBodyBytes = 0;
                    File.Move(tmp, dest);
                    Log.Write("File received from " + remote + ": " + dest +
                        " (" + written + " bytes)");
                    SendJson(stream, 200, true, "ফাইল পৌঁছেছে: " + name, dest);
                }
                catch (Exception ex)
                {
                    if (!chunked)
                        unreadBodyBytes = Math.Max(0, contentLength - written);
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                    Log.Write("File upload failed: " + ex);
                    SendJson(stream, 500, false,
                        "ফাইল রাখা যায়নি। আবার চেষ্টা করুন।");
                }
                return;
            }

            // /files/download: "name" is an absolute browse path.
            string relPath = ExtractJsonString(body, "name");
            string full, dlClean;
            if (!SafeBrowsePath(relPath, out full, out dlClean) ||
                dlClean.Length == 0)
            {
                SendJson(stream, 400, false, "ফাইলের নাম ঠিক নয়।");
                return;
            }
            if (IsDeniedPath(full))
            {
                Log.Write("File download refused (protected path) " +
                    "from " + remote + ": " + dlClean);
                SendJson(stream, 403, false,
                    "এই ফাইলটি পাঠানো যাবে না।");
                return;
            }
            if (!File.Exists(full))
            {
                SendJson(stream, 404, false, "ফাইলটি পাওয়া যায়নি।");
                return;
            }
            client.ReceiveTimeout = 120000;
            client.SendTimeout = 120000;
            try
            {
                FileInfo fi = new FileInfo(full);
                string head = "HTTP/1.1 200 OK\r\n" +
                    "Content-Type: application/octet-stream\r\n" +
                    "Content-Length: " + fi.Length + "\r\n" +
                    "Cache-Control: no-store\r\n" +
                    "Connection: close\r\n\r\n";
                byte[] headBytes = Encoding.ASCII.GetBytes(head);
                stream.Write(headBytes, 0, headBytes.Length);
                DateTime sendDeadline = DateTime.UtcNow
                    .AddSeconds(120 + fi.Length / 32768);
                using (FileStream fs = new FileStream(full, FileMode.Open,
                        FileAccess.Read, FileShare.ReadWrite))
                {
                    byte[] buf = new byte[65536];
                    int n;
                    while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                    {
                        int remain = RemainingMs(sendDeadline);
                        if (remain <= 0)
                            throw new IOException(
                                "download deadline passed");
                        stream.WriteTimeout = remain;
                        stream.Write(buf, 0, n);
                    }
                }
                stream.Flush();
                Log.Write("File sent to " + remote + ": " + dlClean +
                    " (" + fi.Length + " bytes)");
            }
            catch (Exception ex)
            {
                Log.Write("File download failed: " + ex.Message);
            }
        }

        private static string ChildPath(string parent, string name)
        {
            return parent.EndsWith("/") ? parent + name
                : parent + "/" + name;
        }

        private static long EpochMs(DateTime utc)
        {
            return (long)(utc - new DateTime(1970, 1, 1, 0, 0, 0,
                DateTimeKind.Utc)).TotalMilliseconds;
        }

        private static bool IsFilePath(string p)
        {
            return p == "/files/list" || p == "/files/upload" ||
                   p == "/files/download";
        }

        private static int IndexOfHeaderEnd(byte[] data)
        {
            for (int i = 0; i + 3 < data.Length; i++)
            {
                if (data[i] == 13 && data[i + 1] == 10 && data[i + 2] == 13 && data[i + 3] == 10)
                    return i;
            }
            return -1;
        }

        private static bool IsActionPath(string p)
        {
            return p == "/status" || p == "/test" || p == "/unlock" ||
                   p == "/lock" || p == "/sleep" || p == "/shutdown" ||
                   p == "/restart" || p == "/cancel" ||
                   p == "/password/change";
        }

        private static void SendJson(NetworkStream stream, int code, bool ok, string message)
        {
            SendJson(stream, code, ok, message, null);
        }

        // Update progress. PrepareUpdate and the swap script (:stage) write
        // update-state.txt; /status reports it. The phone reads it, so a
        // failed update says where it stopped, instead of only "no answer".
        private static string UpdateStatePath()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "update-state.txt");
        }

        internal static void WriteUpdateState(string stage, string message)
        {
            try
            {
                string msg = (message ?? "").Replace("\r", " ").Replace("\n", " ");
                if (msg.Length > 300) msg = msg.Substring(0, 300);
                string path = UpdateStatePath();
                AclGuard.ClearReadOnly(path);
                File.WriteAllText(path,
                    "stage=" + stage + Environment.NewLine +
                    "message=" + msg + Environment.NewLine +
                    "at=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") +
                    Environment.NewLine,
                    new UTF8Encoding(false));
            }
            catch { }
        }

        internal static void ReadUpdateState(out string stage, out string message)
        {
            stage = "";
            message = "";
            try
            {
                string path = UpdateStatePath();
                if (!File.Exists(path)) return;
                foreach (string raw in File.ReadAllLines(path))
                {
                    if (raw.StartsWith("stage=")) stage = raw.Substring(6).Trim();
                    else if (raw.StartsWith("message=")) message = raw.Substring(8);
                }
            }
            catch { }
        }

        private static void SendJson(NetworkStream stream, int code, bool ok,
            string message, string savedPath)
        {
            string stage, stageMsg;
            ReadUpdateState(out stage, out stageMsg);
            string json = "{\"ok\":" + (ok ? "true" : "false") +
                          ",\"agent\":\"" + AgentVersion + "\"" +
                          ",\"update\":\"" + JsonEscape(stage) + "\"" +
                          ",\"updateMessage\":\"" + JsonEscape(stageMsg) + "\"" +
                          ",\"locked\":" + (IsWorkstationLocked() ? "true" : "false") +
                          ",\"pc\":\"" + JsonEscape(Environment.MachineName) +
                          "\",\"mac\":\"" + JsonEscape(PrimaryMac()) +
                          "\",\"message\":\"" + JsonEscape(message) + "\"" +
                          (savedPath == null ? "" :
                              ",\"path\":\"" + JsonEscape(savedPath) + "\"") +
                          "}";
            Send(stream, code, "application/json; charset=utf-8", json);
        }

        // Lock state via the proven signal, checked inside the console
        // session by a short-lived helper (--lockstate): unlocked means
        // the input desktop is Default and the foreground window is not
        // the lock picture. Process existence must NOT be used here:
        // LogonUI/LockApp stay resident after unlock, which made the app
        // report "locked" on an unlocked PC. Cached briefly so status
        // polls do not spawn a helper every time.
        private static readonly object _lockStateGate = new object();
        private static bool _cachedLocked = false;
        private static DateTime _cachedLockedAt = DateTime.MinValue;

        private static bool IsWorkstationLocked()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
                return false;
            lock (_lockStateGate)
            {
                if ((DateTime.UtcNow - _cachedLockedAt).TotalMilliseconds < 2000)
                    return _cachedLocked;
                try
                {
                    string detail;
                    uint code;
                    bool ran = Unlocker.RunInUserSession("--lockstate",
                        out detail, out code);
                    // Helper exit: 0 = unlocked, 10 = locked.
                    if (ran || code == 10) _cachedLocked = (code == 10);
                    else if (code == 0) _cachedLocked = false;
                }
                catch { }
                _cachedLockedAt = DateTime.UtcNow;
                return _cachedLocked;
            }
        }


        private static string _cachedMac = null;

        // Primary NIC MAC (for Wake-on-LAN from the phone app). Cached; "" if unknown.
        private static string PrimaryMac()
        {
            if (_cachedMac != null) return _cachedMac;
            string mac = "";
            try
            {
                NetworkInterface fallback = null;
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    byte[] addr = nic.GetPhysicalAddress().GetAddressBytes();
                    if (addr.Length != 6) continue;
                    if (fallback == null) fallback = nic;
                    IPInterfaceProperties props = nic.GetIPProperties();
                    bool hasGateway = false;
                    foreach (GatewayIPAddressInformation gw in props.GatewayAddresses)
                    {
                        if (gw.Address != null &&
                            gw.Address.AddressFamily == AddressFamily.InterNetwork &&
                            !gw.Address.Equals(IPAddress.Any))
                        {
                            hasGateway = true;
                            break;
                        }
                    }
                    if (hasGateway) { fallback = nic; break; }
                }
                if (fallback != null)
                {
                    byte[] b = fallback.GetPhysicalAddress().GetAddressBytes();
                    string[] parts = new string[b.Length];
                    for (int i = 0; i < b.Length; i++) parts[i] = b[i].ToString("X2");
                    mac = string.Join(":", parts);
                }
            }
            catch { mac = ""; }
            _cachedMac = mac;
            return mac;
        }

        internal static string JsonEscape(string s)
        {
            if (s == null) return "";
            StringBuilder sb = new StringBuilder();
            foreach (char ch in s)
            {
                if (ch == '"') sb.Append("\\\"");
                else if (ch == '\\') sb.Append("\\\\");
                else if (ch == '\r') sb.Append("\\r");
                else if (ch == '\n') sb.Append("\\n");
                else if (ch == '\t') sb.Append("\\t");
                else if (ch < 32) sb.Append("\\u").Append(((int)ch).ToString("x4"));
                else sb.Append(ch);
            }
            return sb.ToString();
        }

        private static void Send(NetworkStream stream, int code, string contentType, string text)
        {
            SendBytes(stream, code, contentType, Encoding.UTF8.GetBytes(text));
        }

        private static void SendBytes(NetworkStream stream, int code, string contentType, byte[] payload)
        {
            string status = code == 200 ? "OK" : code == 400 ? "Bad Request" :
                            code == 401 ? "Unauthorized" : code == 404 ? "Not Found" :
                            "Internal Server Error";
            string head = "HTTP/1.1 " + code + " " + status + "\r\n" +
                          "Content-Type: " + contentType + "\r\n" +
                          "Content-Length: " + payload.Length + "\r\n" +
                          "Access-Control-Allow-Origin: *\r\n" +
                          "Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n" +
                          "Access-Control-Allow-Headers: Content-Type\r\n" +
                          "Cache-Control: no-store\r\n" +
                          "Connection: close\r\n\r\n";
            byte[] headBytes = Encoding.ASCII.GetBytes(head);
            stream.Write(headBytes, 0, headBytes.Length);
            stream.Write(payload, 0, payload.Length);
            stream.Flush();
        }
    }

    internal static class PowerActions
    {
        // Lock and sleep must run in the interactive user session, so they go
        // through a helper started there. Shutdown/restart use shutdown.exe.
        public static bool Run(string path, out string detail)
        {
            detail = "";
            string name = Environment.MachineName;
            try
            {
                switch (path)
                {
                    case "/lock":
                        if (!Unlocker.RunInUserSession("--lockws", out detail)) return false;
                        detail = "লক করা হয়েছে: " + name;
                        return true;

                    case "/sleep":
                        if (!Unlocker.RunInUserSession("--sleep", out detail)) return false;
                        detail = "স্লিপ মোডে পাঠানো হয়েছে: " + name;
                        return true;

                    case "/shutdown":
                        return StartShutdown("/s /t 0 /c \"Lab Control shutdown\"",
                            "এখনই বন্ধ হচ্ছে: " + name, out detail);

                    case "/restart":
                        return StartShutdown("/r /t 0 /c \"Lab Control restart\"",
                            "এখনই রিস্টার্ট হচ্ছে: " + name, out detail);

                    case "/cancel":
                        return StartShutdown("/a", "বন্ধ/রিস্টার্ট বাতিল করা হয়েছে: " + name, out detail);
                }
                detail = "Unknown action";
                return false;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return false;
            }
        }

        private static bool StartShutdown(string args, string okText, out string detail)
        {
            ProcessStartInfo psi = new ProcessStartInfo("shutdown.exe", args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            Process p = Process.Start(psi);
            if (p == null)
            {
                detail = "shutdown.exe চালানো যায়নি";
                return false;
            }
            using (p)
            {
                p.WaitForExit(5000);
            }
            detail = okText;
            return true;
        }
    }

    internal static class Unlocker
    {
        // 1 while an unlock helper is (or may still be) running.
        // A second helper typing into the same credential box at
        // the same time garbles the password and can trip the
        // Windows account-lockout policy, so a new unlock is
        // refused until the previous helper is known to be gone.
        private static int helperRunning = 0;

        // Called by the service (session 0, LocalSystem). Starts a helper
        // process as SYSTEM inside the interactive console session, on the
        // Winlogon desktop, where it can show the sign-in screen and type.
        public static bool RequestUnlock(Config cfg, out string detail)
        {
            detail = "";
            if (Interlocked.CompareExchange(ref helperRunning, 1, 0)
                    != 0)
            {
                detail = "আগের আনলক এখনো চলছে, একটু পরে আবার চেষ্টা করুন।";
                return false;
            }
            try
            {
                return RequestUnlockInner(cfg, out detail);
            }
            finally
            {
                Interlocked.Exchange(ref helperRunning, 0);
            }
        }

        private static bool RequestUnlockInner(Config cfg,
            out string detail)
        {
            detail = "";
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
            {
                detail = "Windows only";
                return false;
            }

            uint sessionId = Native.WTSGetActiveConsoleSessionId();
            if (sessionId == 0xFFFFFFFF)
            {
                detail = "No active console session";
                return false;
            }

            Process winlogon = null;
            foreach (Process p in Process.GetProcessesByName("winlogon"))
            {
                try { if ((uint)p.SessionId == sessionId) { winlogon = p; break; } }
                catch { }
            }
            if (winlogon == null)
            {
                detail = "winlogon process not found in session " + sessionId;
                return false;
            }

            Native.EnablePrivilege("SeDebugPrivilege");
            Native.EnablePrivilege("SeTcbPrivilege");
            Native.EnablePrivilege("SeAssignPrimaryTokenPrivilege");
            Native.EnablePrivilege("SeIncreaseQuotaPrivilege");

            IntPtr hToken = IntPtr.Zero, hDup = IntPtr.Zero, env = IntPtr.Zero;
            Native.PROCESS_INFORMATION pi = new Native.PROCESS_INFORMATION();
            try
            {
                const uint TOKEN_ALL = 0x000F01FF;
                if (!Native.OpenProcessToken(winlogon.Handle, TOKEN_ALL, out hToken))
                {
                    detail = "OpenProcessToken failed, error " + Marshal.GetLastWin32Error();
                    return false;
                }
                if (!Native.DuplicateTokenEx(hToken, Native.MAXIMUM_ALLOWED, IntPtr.Zero,
                        Native.SECURITY_IMPERSONATION_LEVEL.SecurityImpersonation,
                        Native.TOKEN_TYPE.TokenPrimary, out hDup))
                {
                    detail = "DuplicateTokenEx failed, error " + Marshal.GetLastWin32Error();
                    return false;
                }

                Native.CreateEnvironmentBlock(out env, hDup, false);

                Native.STARTUPINFO si = new Native.STARTUPINFO();
                si.cb = Marshal.SizeOf(typeof(Native.STARTUPINFO));
                si.lpDesktop = "WinSta0\\Winlogon";

                string exe = Assembly.GetExecutingAssembly().Location;
                string cmd = "\"" + exe + "\" --helper \"" + cfg.Path + "\"";
                uint flags = Native.CREATE_UNICODE_ENVIRONMENT | Native.CREATE_NO_WINDOW;

                uint exitCode = 4;
                for (int spawnAttempt = 1; spawnAttempt <= 2; spawnAttempt++)
                {
                    if (!Native.CreateProcessAsUser(hDup, null, cmd, IntPtr.Zero,
                            IntPtr.Zero, false, flags, env,
                            AppDomain.CurrentDomain.BaseDirectory, ref si, out pi))
                    {
                        detail = "CreateProcessAsUser failed, error " +
                            Marshal.GetLastWin32Error();
                        return false;
                    }
                    uint wait = Native.WaitForSingleObject(pi.hProcess, 40000);
                    if (wait != 0)
                    {
                        // Never leave a timed-out helper typing:
                        // kill it and confirm it is gone before
                        // another unlock can start.
                        Log.Write("Helper timed out; terminating it.");
                        Native.TerminateProcess(pi.hProcess, 1);
                        Native.WaitForSingleObject(pi.hProcess, 5000);
                        detail = "Helper timed out";
                        return false;
                    }
                    Native.GetExitCodeProcess(pi.hProcess, out exitCode);
                    Native.CloseHandle(pi.hThread);
                    Native.CloseHandle(pi.hProcess);
                    pi.hThread = IntPtr.Zero;
                    pi.hProcess = IntPtr.Zero;
                    Log.Write("Helper exit code " + exitCode +
                        " (spawn attempt " + spawnAttempt + ")");
                    if (exitCode != 4 || spawnAttempt == 2) break;
                    // Helper confirmed the lock picture is showing but could
                    // not dismiss it. Only a service may send SAS, so do it
                    // here and run the helper again.
                    Native.SendSAS(false);
                    Log.Write("Service sent SAS, respawning helper");
                    Thread.Sleep(900);
                }
                if (exitCode == 2)
                {
                    detail = "আগেই আনলক ছিল: " + Environment.MachineName;
                    return true;
                }
                if (exitCode == 3 || exitCode == 4)
                {
                    detail = "পাসওয়ার্ড দেওয়ার পরও লক আছে। PIN চালু আছে কি না, " +
                             "আর সংরক্ষিত পাসওয়ার্ড ঠিক আছে কি না দেখুন।";
                    return false;
                }
                if (exitCode != 0)
                {
                    detail = "Helper exit code " + exitCode + " (see agent.log)";
                    return false;
                }
                detail = "আনলক হয়েছে: " + Environment.MachineName;
                return true;
            }
            finally
            {
                if (pi.hThread != IntPtr.Zero) Native.CloseHandle(pi.hThread);
                if (pi.hProcess != IntPtr.Zero) Native.CloseHandle(pi.hProcess);
                if (env != IntPtr.Zero) Native.DestroyEnvironmentBlock(env);
                if (hDup != IntPtr.Zero) Native.CloseHandle(hDup);
                if (hToken != IntPtr.Zero) Native.CloseHandle(hToken);
            }
        }

        // Starts this exe with the given arguments in the console user's session
        // (Default desktop), as SYSTEM. Used for lock and sleep.
        public static bool RunInUserSession(string args, out string detail)
        {
            uint ignored;
            return RunInUserSession(args, out detail, out ignored);
        }

        public static bool RunInUserSession(string args, out string detail,
            out uint exitCode)
        {
            detail = "";
            exitCode = 1;
            uint sessionId = Native.WTSGetActiveConsoleSessionId();
            if (sessionId == 0xFFFFFFFF)
            {
                detail = "কোনো সক্রিয় লগইন সেশন নেই";
                return false;
            }

            Process winlogon = null;
            foreach (Process p in Process.GetProcessesByName("winlogon"))
            {
                try { if ((uint)p.SessionId == sessionId) { winlogon = p; break; } }
                catch { }
            }
            if (winlogon == null)
            {
                detail = "winlogon পাওয়া যায়নি";
                return false;
            }

            Native.EnablePrivilege("SeDebugPrivilege");
            Native.EnablePrivilege("SeTcbPrivilege");
            Native.EnablePrivilege("SeAssignPrimaryTokenPrivilege");
            Native.EnablePrivilege("SeIncreaseQuotaPrivilege");

            IntPtr hToken = IntPtr.Zero, hDup = IntPtr.Zero, env = IntPtr.Zero;
            Native.PROCESS_INFORMATION pi = new Native.PROCESS_INFORMATION();
            try
            {
                const uint TOKEN_ALL = 0x000F01FF;
                if (!Native.OpenProcessToken(winlogon.Handle, TOKEN_ALL, out hToken))
                {
                    detail = "OpenProcessToken failed, error " + Marshal.GetLastWin32Error();
                    return false;
                }
                if (!Native.DuplicateTokenEx(hToken, Native.MAXIMUM_ALLOWED, IntPtr.Zero,
                        Native.SECURITY_IMPERSONATION_LEVEL.SecurityImpersonation,
                        Native.TOKEN_TYPE.TokenPrimary, out hDup))
                {
                    detail = "DuplicateTokenEx failed, error " + Marshal.GetLastWin32Error();
                    return false;
                }

                Native.CreateEnvironmentBlock(out env, hDup, false);

                Native.STARTUPINFO si = new Native.STARTUPINFO();
                si.cb = Marshal.SizeOf(typeof(Native.STARTUPINFO));
                si.lpDesktop = "WinSta0\\Default";

                string exe = Assembly.GetExecutingAssembly().Location;
                string cmd = "\"" + exe + "\" " + args;
                uint flags = Native.CREATE_UNICODE_ENVIRONMENT | Native.CREATE_NO_WINDOW;

                if (!Native.CreateProcessAsUser(hDup, null, cmd, IntPtr.Zero,
                        IntPtr.Zero, false, flags, env,
                        AppDomain.CurrentDomain.BaseDirectory, ref si, out pi))
                {
                    detail = "CreateProcessAsUser failed, error " + Marshal.GetLastWin32Error();
                    return false;
                }

                if (Native.WaitForSingleObject(pi.hProcess, 8000)
                        != 0)
                {
                    Native.TerminateProcess(pi.hProcess, 1);
                    Native.WaitForSingleObject(pi.hProcess, 5000);
                }
                Native.GetExitCodeProcess(pi.hProcess, out exitCode);
                if (args != "--lockstate")
                    Log.Write("User-session helper " + args + " exit code " + exitCode);
                if (exitCode != 0)
                {
                    detail = "কাজটি সম্পন্ন হয়নি (কোড " + exitCode + ")";
                    return false;
                }
                return true;
            }
            finally
            {
                if (pi.hThread != IntPtr.Zero) Native.CloseHandle(pi.hThread);
                if (pi.hProcess != IntPtr.Zero) Native.CloseHandle(pi.hProcess);
                if (env != IntPtr.Zero) Native.DestroyEnvironmentBlock(env);
                if (hDup != IntPtr.Zero) Native.CloseHandle(hDup);
                if (hToken != IntPtr.Zero) Native.CloseHandle(hToken);
            }
        }

        // Runs as SYSTEM in the console session on the Winlogon desktop.
        // State snapshot helpers. The lock-screen picture (time/date) is
        // shown by LockApp on the Default desktop; the credential prompt is
        // LogonUI on the Winlogon desktop; unlocked means neither process
        // is present. WTS SessionFlags alone proved unreliable, so combine
        // all three signals.
        private static bool HasLogonUI(int sessionId)
        {
            return Native.SessionHasProcess(sessionId, "LogonUI");
        }

        private static bool HasLockApp(int sessionId)
        {
            return Native.SessionHasProcess(sessionId, "LockApp") ||
                   Native.SessionHasProcess(sessionId, "LockAppHost");
        }

        private static void LogState(string tag, int sessionId)
        {
            Log.Write(tag + ": lockState=" + Native.SessionLockState(sessionId) +
                " inputDesktop=" + Native.GetInputDesktopName() +
                " foreground=" + Native.ForegroundProcessName() +
                " LogonUI=" + HasLogonUI(sessionId) +
                " LockApp=" + HasLockApp(sessionId));
        }

        private static bool InputIs(string name)
        {
            return string.Equals(Native.GetInputDesktopName(), name,
                StringComparison.OrdinalIgnoreCase);
        }

        // Unlocked = input desktop is Default and the foreground window is
        // not the lock-screen picture. Process existence is NOT used:
        // LockApp/LogonUI can stay resident in the session after unlock,
        // which previously made successful unlocks report as failures.
        // afterTyping relaxes the empty-foreground case, because the
        // Winlogon -> Default transition right after Enter is itself the
        // unlock signal.
        private static bool LooksUnlocked(int sessionId, IntPtr hDefault,
            bool afterTyping)
        {
            if (!InputIs("Default")) return false;
            if (hDefault != IntPtr.Zero) Native.SetThreadDesktop(hDefault);
            string fg = Native.ForegroundProcessName();
            if (string.Equals(fg, "LockApp", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fg, "LockAppHost", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fg, "LogonUI", StringComparison.OrdinalIgnoreCase))
                return false;
            if (fg.Length == 0 && !afterTyping && HasLockApp(sessionId) &&
                Native.SessionLockState(sessionId) == 0)
                return false;
            return true;
        }

        // Only type when the credential prompt desktop is actually the
        // input desktop. Never type based on process existence alone.
        private static bool CredentialReady(int sessionId)
        {
            return InputIs("Winlogon");
        }

        // Typing-race guard (Claude re-review, 2027-01-01): between the
        // CredentialReady check and the click/clear/type batches there
        // were 0.5-0.8 s of sleeps. If the input desktop changed in that
        // gap (the user unlocked by hand, a timeout switched desktops),
        // password characters - or Ctrl+A/Delete - would land in
        // whatever app had focus on the Default desktop. So re-verify
        // the Winlogon desktop immediately before every input batch,
        // and again before every typed character. The checks are two
        // cheap Win32 queries, far below the existing sleeps, so the
        // unlock speed is unchanged.
        private static bool StillOnWinlogon(string stage)
        {
            if (InputIs("Winlogon")) return true;
            Log.Write("Input desktop changed before " + stage +
                " (now " + Native.GetInputDesktopName() +
                "), not sending input");
            return false;
        }

        // Before the password itself is typed, the foreground process on
        // the Winlogon desktop must be the credential prompt. A brief
        // poll covers the transient empty foreground during the prompt
        // animation; in the normal case LogonUI is already foreground
        // and this returns at once. Any other foreground process means
        // the keystrokes would not go to the credential box, so typing
        // is refused rather than risked.
        private static bool ForegroundIsCredentialPrompt()
        {
            for (int i = 0; i < 10; i++)
            {
                if (!InputIs("Winlogon")) return false;
                string fg = Native.ForegroundProcessName();
                if (string.Equals(fg, "LogonUI",
                        StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(fg, "LockApp",
                        StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(fg, "LockAppHost",
                        StringComparison.OrdinalIgnoreCase))
                    return true;
                if (fg.Length > 0)
                {
                    Log.Write("Foreground is " + fg +
                        ", not the credential prompt, not typing");
                    return false;
                }
                Thread.Sleep(50);
            }
            Log.Write("Credential prompt never became foreground, " +
                "not typing");
            return false;
        }

        // Exit code when input is refused mid-attempt: unlocked means
        // the desktop changed because sign-in already happened; still
        // locked on the first attempt asks the service for SAS, on the
        // second it is simply a failed attempt.
        private static int RefusedResult(int sessionId, IntPtr hDefault,
            int attempt)
        {
            if (LooksUnlocked(sessionId, hDefault, true))
                return attempt == 1 ? 2 : 0;
            return attempt == 1 ? 4 : 3;
        }

        // Wait until the credential prompt is really ready for typing.
        // Input desktop "Winlogon" alone is NOT enough: on a slow or
        // just-booted PC the desktop switches before LogonUI has finished
        // its animation, loaded the user tile and focused the PIN/password
        // box, so the first typed characters were lost and the first
        // attempt showed "password incorrect" (reported 2026-12-29; the
        // retry then succeeded because by then everything was ready).
        // Require LogonUI in the foreground on the Winlogon desktop for
        // several consecutive checks AND a minimum settle time since the
        // prompt was first seen. If the foreground signal never settles
        // (unexpected layout), fall back to proceeding anyway after the
        // timeout - the caller still checks CredentialReady() and the
        // already-unlocked guard before typing.
        private static void WaitForCredentialStable(int sessionId,
            IntPtr hWinlogon, IntPtr hDefault)
        {
            const int pollMs = 100;
            const int stableChecksNeeded = 3;   // ~300 ms of stable LogonUI
            const int minSettleMs = 900;        // since prompt first seen
            const int maxWaitMs = 5000;
            int waited = 0;
            int stable = 0;
            int sinceFirstSeen = -1;
            while (waited <= maxWaitMs)
            {
                if (LooksUnlocked(sessionId, hDefault, false)) return;
                if (hWinlogon != IntPtr.Zero)
                    Native.SetThreadDesktop(hWinlogon);
                bool prompt = InputIs("Winlogon");
                string fg = prompt ? Native.ForegroundProcessName() : "";
                if (prompt)
                {
                    if (sinceFirstSeen < 0) sinceFirstSeen = 0;
                    if (string.Equals(fg, "LogonUI",
                            StringComparison.OrdinalIgnoreCase))
                        stable++;
                    else
                        stable = 0;
                    if (stable >= stableChecksNeeded &&
                        sinceFirstSeen >= minSettleMs)
                    {
                        Log.Write("Credential prompt stable after " +
                            waited + " ms (foreground=" + fg + ")");
                        return;
                    }
                }
                else
                {
                    stable = 0;
                    sinceFirstSeen = -1;
                }
                Thread.Sleep(pollMs);
                waited += pollMs;
                if (sinceFirstSeen >= 0) sinceFirstSeen += pollMs;
            }
            Log.Write("Credential prompt stability wait timed out after " +
                waited + " ms, proceeding with caution");
        }

        // Runs as SYSTEM in the console session on the Winlogon desktop.
        // --lockstate: runs in the console session. Exit 0 = unlocked,
        // 10 = locked, using the same proven signal as the unlock helper.
        public static int LockStateMain()
        {
            try
            {
                int sessionId = Process.GetCurrentProcess().SessionId;
                IntPtr hDefault = Native.OpenDesktop("Default", 0, false,
                    Native.GENERIC_ALL);
                bool unlocked = LooksUnlocked(sessionId, hDefault, false);
                if (hDefault != IntPtr.Zero) Native.CloseDesktop(hDefault);
                return unlocked ? 0 : 10;
            }
            catch { return 10; }
        }

        public static int HelperMain(string configPath)
        {
            IntPtr hWinlogon = IntPtr.Zero;
            IntPtr hDefault = IntPtr.Zero;
            try
            {
                int sessionId = Process.GetCurrentProcess().SessionId;
                Log.Write("Helper started, session " + sessionId);
                Config cfg = Config.Load(configPath);
                string password = Crypto.DecryptPassword(cfg.PasswordEnc);

                hWinlogon = Native.OpenDesktop("Winlogon", 0, false,
                    Native.GENERIC_ALL);
                hDefault = Native.OpenDesktop("Default", 0, false,
                    Native.GENERIC_ALL);
                if (InputIs("Default") && hDefault != IntPtr.Zero)
                    Native.SetThreadDesktop(hDefault);
                LogState("Helper initial state", sessionId);

                // Safety: never type when already unlocked - the password
                // would land in whatever app is focused.
                if (LooksUnlocked(sessionId, hDefault, false))
                {
                    Log.Write("Already unlocked, nothing to type");
                    return 2;
                }

                // Dismiss the lock-screen picture if it is showing. It lives
                // on the Default desktop, so click from that desktop; a
                // click injected from the Winlogon desktop never reaches it.
                for (int dismiss = 0; dismiss < 3 && !CredentialReady(sessionId);
                     dismiss++)
                {
                    // Never click into a session that unlocked meanwhile.
                    if (LooksUnlocked(sessionId, hDefault, false)) return 2;
                    if (hDefault != IntPtr.Zero)
                        Native.SetThreadDesktop(hDefault);
                    Native.ClickAtPercent(50, 50);
                    // Poll instead of a fixed sleep: the prompt usually
                    // appears within a few hundred ms of the click.
                    for (int w = 0; w < 12 && !CredentialReady(sessionId);
                         w++)
                        Thread.Sleep(100);
                    if (hWinlogon != IntPtr.Zero)
                        Native.SetThreadDesktop(hWinlogon);
                    LogState("After dismiss click " + (dismiss + 1), sessionId);
                    if (LooksUnlocked(sessionId, hDefault, false)) return 2;
                }

                if (hWinlogon != IntPtr.Zero)
                    Native.SetThreadDesktop(hWinlogon);

                if (!CredentialReady(sessionId))
                {
                    Log.Write("Credential prompt never appeared, not typing");
                    // Exit 4 tells the service to send SAS and respawn us.
                    return LooksUnlocked(sessionId, hDefault, false) ? 2 : 4;
                }

                // Do not type into a prompt that is still animating /
                // initialising - that is how the first characters were
                // lost on slow, just-booted PCs.
                WaitForCredentialStable(sessionId, hWinlogon, hDefault);

                for (int attempt = 1; attempt <= 2; attempt++)
                {
                    if (LooksUnlocked(sessionId, hDefault, attempt > 1))
                    {
                        Log.Write("Session is unlocked, stopping");
                        return attempt == 1 ? 2 : 0;
                    }
                    if (!CredentialReady(sessionId))
                    {
                        LogState("Credential prompt gone before attempt " +
                            attempt, sessionId);
                        return LooksUnlocked(sessionId, hDefault, true) ? 0 : 4;
                    }

                    if (attempt == 2)
                    {
                        // The "incorrect password" message animates back
                        // to the prompt; wait for it to settle too.
                        WaitForCredentialStable(sessionId, hWinlogon,
                            hDefault);
                        if (LooksUnlocked(sessionId, hDefault, true))
                            return 0;
                        if (!CredentialReady(sessionId))
                            return LooksUnlocked(sessionId, hDefault, true)
                                ? 0 : 4;
                    }

                    if (hWinlogon != IntPtr.Zero)
                        Native.SetThreadDesktop(hWinlogon);
                    // Focus the PIN/password box (centred on screen).
                    // Click twice with a pause: if the first click landed
                    // while the prompt was still moving into place, the
                    // second one focuses the settled box. The Winlogon
                    // desktop is re-verified immediately before every
                    // input batch: if it changed during a sleep, the
                    // click/clear/typing would hit a focused app instead
                    // of the credential prompt.
                    if (!StillOnWinlogon("focus click"))
                        return RefusedResult(sessionId, hDefault, attempt);
                    Native.ClickAtPercent(50, 54);
                    Thread.Sleep(180);
                    if (!StillOnWinlogon("second focus click"))
                        return RefusedResult(sessionId, hDefault, attempt);
                    Native.ClickAtPercent(50, 54);
                    Thread.Sleep(180);
                    // Clear anything already in the box (leftover from an
                    // earlier partial attempt would corrupt the password).
                    if (!StillOnWinlogon("clear"))
                        return RefusedResult(sessionId, hDefault, attempt);
                    Native.SendSelectAllAndClear(delegate
                    {
                        return StillOnWinlogon("clear backspace");
                    });
                    Thread.Sleep(80);

                    // The password itself needs the strongest check:
                    // Winlogon desktop AND the credential prompt in the
                    // foreground, verified right before typing, and the
                    // desktop again before every character. If either
                    // fails, nothing (or nothing more) is typed and
                    // Enter is never sent.
                    if (hWinlogon != IntPtr.Zero)
                        Native.SetThreadDesktop(hWinlogon);
                    if (!StillOnWinlogon("typing") ||
                        !ForegroundIsCredentialPrompt())
                        return RefusedResult(sessionId, hDefault, attempt);
                    bool typedAll = Native.SendText(password, delegate
                    {
                        return StillOnWinlogon("typing");
                    });
                    if (!typedAll)
                    {
                        Log.Write("Typing stopped mid-password, " +
                            "Enter not sent");
                        return RefusedResult(sessionId, hDefault, attempt);
                    }
                    // Short pause only: the whole password should sit in
                    // the box for as little time as possible.
                    Thread.Sleep(80);
                    if (!StillOnWinlogon("Enter"))
                        return RefusedResult(sessionId, hDefault, attempt);
                    Native.SendVirtualKey(0x0D); // Enter
                    Log.Write("Attempt " + attempt + ": typed " +
                        password.Length + " chars + Enter");

                    // Confirm: LogonUI exits and the desktop returns to
                    // Default when the unlock succeeds.
                    for (int i = 0; i < 33; i++)
                    {
                        Thread.Sleep(150);
                        if (LooksUnlocked(sessionId, hDefault, true))
                        {
                            Thread.Sleep(250);
                            if (LooksUnlocked(sessionId, hDefault, true))
                            {
                                LogState("Unlock confirmed", sessionId);
                                return 0;
                            }
                        }
                    }
                    LogState("Attempt " + attempt + " still locked", sessionId);
                }
                return 3;
            }
            catch (Exception ex)
            {
                Log.Write("Helper error: " + ex);
                return 1;
            }
            finally
            {
                if (hWinlogon != IntPtr.Zero) Native.CloseDesktop(hWinlogon);
                if (hDefault != IntPtr.Zero) Native.CloseDesktop(hDefault);
            }
        }
    }

    internal static class Native
    {
        public const uint MAXIMUM_ALLOWED = 0x02000000;
        public const uint GENERIC_ALL = 0x10000000;
        public const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
        public const uint CREATE_NO_WINDOW = 0x08000000;

        public enum SECURITY_IMPERSONATION_LEVEL
        {
            SecurityAnonymous, SecurityIdentification,
            SecurityImpersonation, SecurityDelegation
        }

        public enum TOKEN_TYPE { TokenPrimary = 1, TokenImpersonation = 2 }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX, dwY, dwXSize, dwYSize;
            public int dwXCountChars, dwYCountChars;
            public int dwFillAttribute;
            public int dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PROCESS_INFORMATION
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        [DllImport("kernel32.dll")]
        public static extern uint WTSGetActiveConsoleSessionId();

        [DllImport("wtsapi32.dll", SetLastError = true)]
        public static extern bool WTSQueryUserToken(uint sessionId,
            out IntPtr token);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool LockWorkStation();

        [DllImport("powrprof.dll", SetLastError = true)]
        public static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

        public static int LockNow()
        {
            return LockWorkStation() ? 0 : 1;
        }

        public static int SleepNow()
        {
            EnablePrivilege("SeShutdownPrivilege");
            return SetSuspendState(false, true, false) ? 0 : 1;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr h);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint WaitForSingleObject(IntPtr h, uint ms);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetExitCodeProcess(IntPtr h, out uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool TerminateProcess(IntPtr h,
            uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true,
            CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateFile(string fileName,
            uint access, uint share, IntPtr security,
            uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true,
            CharSet = CharSet.Unicode)]
        private static extern uint GetFinalPathNameByHandle(
            IntPtr file, StringBuilder path, uint size, uint flags);

        // The real path behind junctions, symlinks and subst
        // drives, or "" when it cannot be resolved (missing path,
        // no permission). Used by the file-share deny list.
        public static string ResolveFinalPath(string path)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
                return "";
            IntPtr h = CreateFile(path, 0x00000080, // FILE_READ_ATTRIBUTES
                0x00000007, // share read/write/delete
                IntPtr.Zero, 3, // OPEN_EXISTING
                0x02000000, // FILE_FLAG_BACKUP_SEMANTICS (folders)
                IntPtr.Zero);
            if (h == new IntPtr(-1)) return "";
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                uint n = GetFinalPathNameByHandle(h, sb,
                    (uint)sb.Capacity, 0);
                if (n == 0 || n >= sb.Capacity) return "";
                string result = sb.ToString();
                if (result.StartsWith("\\\\?\\UNC\\"))
                    result = "\\\\" + result.Substring(8);
                else if (result.StartsWith("\\\\?\\"))
                    result = result.Substring(4);
                return result;
            }
            catch { return ""; }
            finally { CloseHandle(h); }
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool OpenProcessToken(IntPtr process, uint access,
            out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool DuplicateTokenEx(IntPtr existing, uint access,
            IntPtr attributes, SECURITY_IMPERSONATION_LEVEL level,
            TOKEN_TYPE type, out IntPtr newToken);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool CreateProcessAsUser(IntPtr token, string appName,
            string commandLine, IntPtr processAttrs, IntPtr threadAttrs,
            bool inheritHandles, uint flags, IntPtr environment, string directory,
            ref STARTUPINFO startupInfo, out PROCESS_INFORMATION processInfo);

        [DllImport("userenv.dll", SetLastError = true)]
        public static extern bool CreateEnvironmentBlock(out IntPtr env,
            IntPtr token, bool inherit);

        [DllImport("userenv.dll", SetLastError = true)]
        public static extern bool DestroyEnvironmentBlock(IntPtr env);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr OpenDesktop(string name, uint flags,
            bool inherit, uint access);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetThreadDesktop(IntPtr desktop);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool CloseDesktop(IntPtr desktop);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr OpenInputDesktop(uint flags, bool inherit,
            uint access);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool GetUserObjectInformation(IntPtr obj, int index,
            IntPtr info, int length, out int needed);

        // "Winlogon" when locked / at sign-in, "Default" when unlocked.
        public static string GetInputDesktopName()
        {
            IntPtr desk = OpenInputDesktop(0, false, 0x0001); // DESKTOP_READOBJECTS
            if (desk == IntPtr.Zero) return "";
            try
            {
                IntPtr buf = Marshal.AllocHGlobal(512);
                try
                {
                    int needed;
                    if (!GetUserObjectInformation(desk, 2, buf, 512, out needed))
                        return "";
                    return Marshal.PtrToStringUni(buf) ?? "";
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            finally { CloseDesktop(desk); }
        }

        [DllImport("sas.dll")]
        public static extern void SendSAS(bool asUser);

        // ---- session lock state ----
        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSQuerySessionInformation(IntPtr server,
            int sessionId, int infoClass, out IntPtr buffer, out int bytes);

        [DllImport("wtsapi32.dll")]
        private static extern void WTSFreeMemory(IntPtr memory);

        // 0 = locked, 1 = unlocked, -1 = unknown.
        // WTSSessionInfoEx (25) -> WTSINFOEX_LEVEL1.SessionFlags at offset 12:
        // WTS_SESSIONSTATE_LOCK = 0, WTS_SESSIONSTATE_UNLOCK = 1.
        public static int SessionLockState(int sessionId)
        {
            IntPtr buffer;
            int bytes;
            if (!WTSQuerySessionInformation(IntPtr.Zero, sessionId, 25,
                    out buffer, out bytes))
                return -1;
            try
            {
                if (bytes < 16) return -1;
                int flags = Marshal.ReadInt32(buffer, 12);
                if (flags == 0) return 0;
                if (flags == 1) return 1;
                return -1;
            }
            finally { WTSFreeMemory(buffer); }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window,
            out uint processId);

        public static string ForegroundProcessName()
        {
            try
            {
                IntPtr window = GetForegroundWindow();
                if (window == IntPtr.Zero) return "";
                uint pid;
                GetWindowThreadProcessId(window, out pid);
                if (pid == 0) return "";
                return Process.GetProcessById((int)pid).ProcessName;
            }
            catch { return ""; }
        }

        public static bool SessionHasProcess(int sessionId, string name)
        {
            try
            {
                foreach (Process p in Process.GetProcessesByName(name))
                {
                    try { if (p.SessionId == sessionId) return true; }
                    catch { }
                }
            }
            catch { }
            return false;
        }

        // ---- privileges ----
        [StructLayout(LayoutKind.Sequential)]
        private struct LUID { public uint LowPart; public int HighPart; }

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID_AND_ATTRIBUTES
        {
            public LUID Luid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_PRIVILEGES
        {
            public uint PrivilegeCount;
            public LUID_AND_ATTRIBUTES Privileges;
        }

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool LookupPrivilegeValue(string system, string name,
            out LUID luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll,
            ref TOKEN_PRIVILEGES newState, int length, IntPtr prev, IntPtr returned);

        public static void EnablePrivilege(string name)
        {
            IntPtr token;
            if (!OpenProcessToken(Process.GetCurrentProcess().Handle, 0x0028, out token))
                return;
            try
            {
                LUID luid;
                if (!LookupPrivilegeValue(null, name, out luid)) return;
                TOKEN_PRIVILEGES tp = new TOKEN_PRIVILEGES();
                tp.PrivilegeCount = 1;
                tp.Privileges.Luid = luid;
                tp.Privileges.Attributes = 0x00000002; // SE_PRIVILEGE_ENABLED
                AdjustTokenPrivileges(token, false, ref tp,
                    Marshal.SizeOf(typeof(TOKEN_PRIVILEGES)), IntPtr.Zero, IntPtr.Zero);
            }
            finally { CloseHandle(token); }
        }

        // ---- keyboard input ----
        private const int INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint KEYEVENTF_UNICODE = 0x0004;

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx, dy;
            public uint mouseData, dwFlags, time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk, wScan;
            public uint dwFlags, time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL, wParamH;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public int type;
            public InputUnion U;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint count, INPUT[] inputs, int size);

        // Types text, re-checking stillSafe before every character.
        // Returns false the moment the guard fails, with the remaining
        // characters unsent, so a desktop switch mid-password cannot
        // leak the rest of it into a focused app.
        public static bool SendText(string text, Func<bool> stillSafe)
        {
            foreach (char ch in text)
            {
                if (stillSafe != null && !stillSafe()) return false;
                INPUT[] inputs = new INPUT[2];
                inputs[0].type = INPUT_KEYBOARD;
                inputs[0].U.ki.wVk = 0;
                inputs[0].U.ki.wScan = ch;
                inputs[0].U.ki.dwFlags = KEYEVENTF_UNICODE;
                inputs[1].type = INPUT_KEYBOARD;
                inputs[1].U.ki.wVk = 0;
                inputs[1].U.ki.wScan = ch;
                inputs[1].U.ki.dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP;
                SendInput(2, inputs, Marshal.SizeOf(typeof(INPUT)));
                // 10 ms between characters: type fast so the password is
                // in the box for as short a time as possible (nobody in
                // front of the PC gets a chance to click the reveal-eye
                // button). The lost-first-characters bug was NOT typing speed - it was
                // typing before the box was ready, which
                // WaitForCredentialStable now prevents.
                Thread.Sleep(10);
            }
            return true;
        }

        public static void SendVirtualKey(ushort vk)
        {
            INPUT[] inputs = new INPUT[2];
            inputs[0].type = INPUT_KEYBOARD;
            inputs[0].U.ki.wVk = vk;
            inputs[1].type = INPUT_KEYBOARD;
            inputs[1].U.ki.wVk = vk;
            inputs[1].U.ki.dwFlags = KEYEVENTF_KEYUP;
            SendInput(2, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        public static void SendSelectAllAndClear(Func<bool> stillSafe)
        {
            INPUT[] inputs = new INPUT[4];
            inputs[0].type = INPUT_KEYBOARD;
            inputs[0].U.ki.wVk = 0x11; // Ctrl down
            inputs[1].type = INPUT_KEYBOARD;
            inputs[1].U.ki.wVk = 0x41; // A down
            inputs[2].type = INPUT_KEYBOARD;
            inputs[2].U.ki.wVk = 0x41;
            inputs[2].U.ki.dwFlags = KEYEVENTF_KEYUP;
            inputs[3].type = INPUT_KEYBOARD;
            inputs[3].U.ki.wVk = 0x11;
            inputs[3].U.ki.dwFlags = KEYEVENTF_KEYUP;
            SendInput(4, inputs, Marshal.SizeOf(typeof(INPUT)));
            Thread.Sleep(60);
            // The Backspace is a separate batch after a sleep: only send
            // it if the desktop is still the credential prompt, or it
            // would delete a selection in a focused app.
            if (stillSafe == null || stillSafe())
                SendVirtualKey(0x08); // Backspace
        }

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        // Click at a percentage position of the primary screen. Used to
        // dismiss the lock-screen picture and focus the credential box,
        // which Windows centres on the sign-in screen.
        public static void ClickAtPercent(int xPercent, int yPercent)
        {
            int width = GetSystemMetrics(0);  // SM_CXSCREEN
            int height = GetSystemMetrics(1); // SM_CYSCREEN
            if (width <= 0 || height <= 0) return;
            int x = width * xPercent / 100;
            int y = height * yPercent / 100;

            const int INPUT_MOUSE = 0;
            const uint MOUSEEVENTF_MOVE = 0x0001;
            const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
            const uint MOUSEEVENTF_LEFTUP = 0x0004;
            const uint MOUSEEVENTF_ABSOLUTE = 0x8000;

            INPUT[] inputs = new INPUT[3];
            inputs[0].type = INPUT_MOUSE;
            inputs[0].U.mi.dx = x * 65535 / width;
            inputs[0].U.mi.dy = y * 65535 / height;
            inputs[0].U.mi.dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE;
            inputs[1].type = INPUT_MOUSE;
            inputs[1].U.mi.dwFlags = MOUSEEVENTF_LEFTDOWN;
            inputs[2].type = INPUT_MOUSE;
            inputs[2].U.mi.dwFlags = MOUSEEVENTF_LEFTUP;
            SendInput(3, inputs, Marshal.SizeOf(typeof(INPUT)));
            Log.Write("Clicked at " + xPercent + "%," + yPercent +
                "% (" + x + "," + y + " of " + width + "x" + height + ")");
        }
    }

    internal static class Program
    {
        private static string DefaultConfigPath()
        {
            return System.IO.Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory, "config.txt");
        }

        private static int Main(string[] args)
        {
            string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "";
            string configPath = args.Length > 1 ? args[1] : DefaultConfigPath();

            if (mode == "--selftest") return SelfTest();
            if (mode == "--setup") return Setup(configPath);
            if (mode == "--helper") return Unlocker.HelperMain(configPath);
            if (mode == "--lockstate") return Unlocker.LockStateMain();
            if (mode == "--lockws") return Native.LockNow();
            if (mode == "--sleep") return Native.SleepNow();

            if (mode == "--console")
            {
                Log.ToConsole = true;
                Log.Write("Console mode starting. Config: " + configPath);
                try
                {
                    Config cfg = Config.Load(configPath);
                    string problem = cfg.Validate();
                    if (problem != null)
                        throw new InvalidOperationException(problem);
                    AgentServer server = new AgentServer(cfg);
                    server.Start();
                    Console.WriteLine("Lab Control console mode on port " +
                        cfg.Port + ". Press Enter to stop.");
                    Console.ReadLine();
                    server.Stop();
                    return 0;
                }
                catch (Exception ex)
                {
                    Log.Fatal("Console mode could not start: " + ex.Message);
                    Console.WriteLine("ERROR: " + ex.Message);
                    return 1;
                }
            }

            // Service mode. When double-clicked by a user this will fail;
            // that is expected - use install.bat / --console instead.
            Log.Write("Agent process starting in service mode. Config: " +
                configPath);
            ServiceBase.Run(new AgentService(configPath));
            Log.Write("Agent process exiting (service mode).");
            return 0;
        }

        private static int Setup(string configPath)
        {
            Console.WriteLine("=== Lab Control setup ===");
            Console.WriteLine("Use the SAME token on every PC, and this PC's own sign-in PIN or password.");
            Console.WriteLine();

            // A NEW token must be at least 16 characters. The
            // token already stored on this PC may be re-entered
            // as-is (older 10-character tokens keep working), so
            // re-running setup never breaks the other PCs.
            string existingHash = "";
            try
            {
                if (File.Exists(configPath))
                    existingHash = Config.Load(configPath).TokenHash;
            }
            catch { }
            string token;
            while (true)
            {
                Console.Write("Secret token (min 16 chars for a new token, letters/digits/-/_ only; Enter = generate): ");
                token = Console.ReadLine();
                if (token == null) token = "";
                token = token.Trim();
                if (token.Length == 0)
                {
                    token = Crypto.RandomToken(20);
                    Console.WriteLine("Generated token: " + token);
                    Console.WriteLine("Write it down. Use this same token on every PC and in the phone app.");
                    break;
                }
                bool sameAsExisting = existingHash.Length > 0 &&
                    Crypto.Sha256Hex(token) == existingHash;
                bool valid = token.Length >= 16 ||
                    (sameAsExisting && token.Length >= 10);
                foreach (char ch in token)
                {
                    if (!char.IsLetterOrDigit(ch) && ch != '-' && ch != '_') valid = false;
                }
                if (valid) break;
                Console.WriteLine("Invalid token. A new token needs at least 16 characters. Try again.");
            }

            string password;
            while (true)
            {
                Console.Write("Sign-in password/PIN of this PC (whatever the lock screen asks for): ");
                password = ReadMasked();
                Console.Write("Type it again: ");
                string again = ReadMasked();
                if (password.Length > 0 && password == again) break;
                Console.WriteLine("Passwords do not match or are empty. Try again.");
            }

            Config cfg = new Config();
            cfg.Path = configPath;
            cfg.Port = 8765;
            cfg.TokenHash = Crypto.Sha256Hex(token);
            cfg.PasswordEnc = Crypto.EncryptPassword(password);
            string dir = System.IO.Path.GetDirectoryName(configPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            cfg.Save();
            Console.WriteLine("Saved config: " + configPath);
            Console.WriteLine("Password stored DPAPI-encrypted; token stored as hash only.");
            return 0;
        }

        private static string ReadMasked()
        {
            StringBuilder sb = new StringBuilder();
            while (true)
            {
                ConsoleKeyInfo key = Console.ReadKey(true);
                if (key.Key == ConsoleKey.Enter) { Console.WriteLine(); break; }
                if (key.Key == ConsoleKey.Backspace)
                {
                    if (sb.Length > 0)
                    {
                        sb.Length--;
                        Console.Write("\b \b");
                    }
                    continue;
                }
                if (key.KeyChar != '\0')
                {
                    sb.Append(key.KeyChar);
                    Console.Write("*");
                }
            }
            return sb.ToString();
        }

        private static int SelfTest()
        {
            List<string> failures = new List<string>();

            // Token hash + match
            string hash = Crypto.Sha256Hex("TestToken123");
            if (!Crypto.TokenMatches("TestToken123", hash)) failures.Add("token match");
            if (Crypto.TokenMatches("WrongToken123", hash)) failures.Add("token reject");
            if (Crypto.TokenMatches("", hash)) failures.Add("empty token reject");

            // JSON token extraction
            if (AgentServer.ExtractToken("{\"token\":\"abc-123_X\"}") != "abc-123_X")
                failures.Add("extract token");
            if (AgentServer.ExtractToken("{}") != "") failures.Add("extract empty");

            // Config parsing
            Config c = Config.Parse(
                "# comment\nport=8765\ntokenhash=" + hash + "\npasswordenc=QUJD\n",
                "config.txt");
            if (c.Port != 8765 || c.TokenHash != hash || c.PasswordEnc != "QUJD")
                failures.Add("config parse");
            if (c.Validate() != null) failures.Add("config validate ok");
            Config badCfg = Config.Parse("port=8765\n", "config.txt");
            if (badCfg.Validate() == null) failures.Add("config validate empty");
            badCfg = Config.Parse(
                "port=99999\ntokenhash=" + hash + "\npasswordenc=QUJD\n",
                "config.txt");
            if (badCfg.Validate() == null) failures.Add("config validate port");
            badCfg = Config.Parse(
                "port=8765\ntokenhash=xyz\npasswordenc=QUJD\n", "config.txt");
            if (badCfg.Validate() == null) failures.Add("config validate hash");
            badCfg = Config.Parse(
                "port=8765\ntokenhash=" + hash + "\npasswordenc=!!!\n",
                "config.txt");
            if (badCfg.Validate() == null) failures.Add("config validate pw");

            // JSON escaping
            if (AgentServer.JsonEscape("a\"b\\c") != "a\\\"b\\\\c")
                failures.Add("json escape");

            // File name safety (no folder escape)
            if (AgentServer.SafeFileName("class.pdf") != "class.pdf")
                failures.Add("safe name ok");
            if (AgentServer.SafeFileName("..\\secret.txt") != "")
                failures.Add("safe name traversal");
            if (AgentServer.SafeFileName("../secret.txt") != "")
                failures.Add("safe name slash");
            if (AgentServer.SafeFileName("..") != "")
                failures.Add("safe name dotdot");
            if (AgentServer.SafeFileName("") != "")
                failures.Add("safe name empty");
            if (AgentServer.SanitizeFileName("bad:name?.txt") != "bad_name_.txt")
                failures.Add("sanitize invalid chars");
            if (AgentServer.SanitizeFileName("folder/file.txt") != "file.txt")
                failures.Add("sanitize folder part");
            string longName = new string('a', 190) + ".txt";
            string sanitized = AgentServer.SanitizeFileName(longName);
            if (sanitized.Length != 180 || !sanitized.EndsWith(".txt"))
                failures.Add("sanitize long name");
            string fullPath, cleanPath;
            if (!AgentServer.SafeBrowsePath("D:/ClassFiles/file.txt",
                    out fullPath, out cleanPath) ||
                cleanPath != "D:/ClassFiles/file.txt")
                failures.Add("browse path ok");
            if (!AgentServer.SafeBrowsePath("",
                    out fullPath, out cleanPath) || cleanPath.Length != 0)
                failures.Add("browse path drives");
            if (!AgentServer.SafeBrowsePath("c:/",
                    out fullPath, out cleanPath) || cleanPath != "C:/")
                failures.Add("browse path drive root");
            if (AgentServer.SafeBrowsePath("C:/../secret.txt",
                    out fullPath, out cleanPath))
                failures.Add("browse path traversal");
            if (AgentServer.SafeBrowsePath("C:/a/../../secret.txt",
                    out fullPath, out cleanPath))
                failures.Add("browse path deep traversal");
            if (AgentServer.SafeBrowsePath("relative/file.txt",
                    out fullPath, out cleanPath))
                failures.Add("browse path relative reject");
            if (AgentServer.SafeBrowsePath("\\\\server\\share",
                    out fullPath, out cleanPath))
                failures.Add("browse path unc reject");
            if (AgentServer.SafeBrowsePath("C:/bad:name.txt",
                    out fullPath, out cleanPath))
                failures.Add("browse path invalid char");
            if (AgentServer.SafeFileName(" leading.txt") != " leading.txt")
                failures.Add("safe name leading space");
            if (AgentServer.SafeFileName(new string('a', 200) + ".txt").Length != 204)
                failures.Add("safe name long existing");
            if (AgentServer.ExtractJsonString(
                    "{\"path\":null,\"name\":\"a\\nb\"}", "path") != "")
                failures.Add("json null value");
            if (AgentServer.ExtractJsonString(
                    "{\"name\":\"a\\nb\"}", "name") != "a\nb")
                failures.Add("json escape newline");
            if (string.IsNullOrEmpty(AgentServer.DownloadsFolder()))
                failures.Add("downloads folder resolves");

            // Signed-update checks: the known-good signature must
            // verify, a tampered payload or signature must not.
            byte[] sigData = Encoding.UTF8.GetBytes(
                "LabControl update signature test");
            string goodSig =
                "RdOqmHyB78iLIldo0Qk7JcFJGwk0GaspHigNAbP6ra74VXcZfatFVOYLo0mGv/jA6bRKSiof7B+cmTt9cgIApLi1rOY9qgkUVev53hYk/syyi1z7o6JrD2fZMkFqOMJt3urMWOGofBAqOBDWVH13VvAdUkBSACLWwFYP4bgbQD6uKLqpcs646Ac11P7xV7rl7vRfFpUFd9/Qj5o1Vn/7eRenGSr20+v20qH3ASagI2wUcSSPrQ5UL9I7SbTa9idtZFSfQtpAADf7Lf6fvdV8dT2HXWkftM49tnI/f8lKudrKBbzXUgCpn2948aXwPQVDtexosXjTIRSkTsaKKZeWBA==";
            if (!AgentServer.VerifyUpdateSignature(sigData, goodSig))
                failures.Add("update signature ok");
            byte[] tampered = Encoding.UTF8.GetBytes(
                "LabControl update signature test!");
            if (AgentServer.VerifyUpdateSignature(tampered, goodSig))
                failures.Add("update signature tampered data");
            if (AgentServer.VerifyUpdateSignature(sigData,
                    Convert.ToBase64String(new byte[256])))
                failures.Add("update signature wrong signature");
            if (AgentServer.VerifyUpdateSignature(sigData, "not base64!"))
                failures.Add("update signature garbage");
            if (AgentServer.CompareVersions("5.28", "5.27") <= 0)
                failures.Add("version compare newer");
            if (AgentServer.CompareVersions("5.27", "5.28") >= 0)
                failures.Add("version compare older");
            if (AgentServer.CompareVersions("5.28", "5.28") != 0)
                failures.Add("version compare equal");
            if (AgentServer.CompareVersions("5.10", "5.9") <= 0)
                failures.Add("version compare numeric");
            if (AgentServer.SourceAgentVersion(
                    "namespace LabControl { class X { " +
                    "const string AgentVersion = \"9.9\"; } }") != "9.9")
                failures.Add("source version parse");
            if (AgentServer.SourceAgentVersion("hello") != "")
                failures.Add("source version reject");

            // Chunk size guard: overflow and oversize refused.
            if (AgentServer.ChunkSizeAllowed(long.MaxValue, 1, 65536))
                failures.Add("chunk overflow");
            if (AgentServer.ChunkSizeAllowed(1048577, 0,
                    AgentServer.MaxFileBytes))
                failures.Add("chunk over 1 MB");
            if (!AgentServer.ChunkSizeAllowed(1048576, 0,
                    AgentServer.MaxFileBytes))
                failures.Add("chunk 1 MB ok");
            if (AgentServer.ChunkSizeAllowed(100, 65500, 65536))
                failures.Add("chunk over room");
            if (!AgentServer.ChunkSizeAllowed(36, 65500, 65536))
                failures.Add("chunk fits room");
            if (AgentServer.ChunkSizeAllowed(-1, 0, 65536))
                failures.Add("chunk negative");

            // Token lockout: 5 failures lock the IP for wrong
            // guesses, but a correct token always succeeds and
            // resets the counter, even during the lock.
            string guardHash = Crypto.Sha256Hex("CorrectToken123456");
            int lockedSecs;
            string guardIp = "203.0.113.9";
            for (int i = 0; i < 4; i++)
                if (TokenGuard.Check(guardIp, "wrong", guardHash,
                        out lockedSecs) != TokenGuard.Bad)
                    failures.Add("lockout early");
            if (TokenGuard.Check(guardIp, "CorrectToken123456",
                    guardHash, out lockedSecs) != TokenGuard.Ok)
                failures.Add("lockout reset by success");
            int lastResult = TokenGuard.Bad;
            for (int i = 0; i < 5; i++)
                lastResult = TokenGuard.Check(guardIp, "wrong",
                    guardHash, out lockedSecs);
            if (lastResult != TokenGuard.Locked || lockedSecs <= 0)
                failures.Add("lockout after 5 failures");
            if (TokenGuard.Check(guardIp, "still-wrong",
                    guardHash, out lockedSecs) != TokenGuard.Locked)
                failures.Add("lockout refuses wrong token");
            if (TokenGuard.Check(guardIp, "CorrectToken123456",
                    guardHash, out lockedSecs) != TokenGuard.Ok)
                failures.Add("correct token succeeds during lockout");
            if (TokenGuard.Check(guardIp, "wrong",
                    guardHash, out lockedSecs) != TokenGuard.Bad)
                failures.Add("lockout cleared by correct token");

            // File-share deny list.
            string winDir = Environment.GetFolderPath(
                Environment.SpecialFolder.Windows);
            if (winDir.Length > 0 && !AgentServer.IsDeniedPath(
                    System.IO.Path.Combine(winDir, "System32")))
                failures.Add("deny windows folder");
            if (!AgentServer.IsDeniedPath(System.IO.Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory,
                    "config.txt")))
                failures.Add("deny agent folder");
            string publicDir = Environment.GetEnvironmentVariable(
                "PUBLIC");
            if (string.IsNullOrEmpty(publicDir))
                publicDir = @"C:\Users\Public";
            if (AgentServer.IsDeniedPath(System.IO.Path.Combine(
                    publicDir, "Downloads", "class.pdf")))
                failures.Add("allow public downloads");

            // Pending-update marker + update lock freshness.
            string markerVersion;
            int markerAttempts;
            // Version-agnostic on purpose: a release version
            // bump must never break this test (5.43 shipped
            // with input 5.42 but expected 5.43, so every
            // self-test failed and no update could install).
            if (!AgentServer.ParsePendingMarker(
                    "version=9.9\r\nattempts=2\r\n",
                    out markerVersion, out markerAttempts) ||
                markerVersion != "9.9" || markerAttempts != 2)
                failures.Add("pending marker parse (expected " +
                    "version=9.9 attempts=2, got version=" +
                    markerVersion + " attempts=" +
                    markerAttempts + ")");
            if (AgentServer.ParsePendingMarker("garbage",
                    out markerVersion, out markerAttempts))
                failures.Add("pending marker reject");
            DateTime nowUtc = DateTime.UtcNow;
            if (!AgentServer.IsLockFresh(
                    nowUtc.AddMinutes(-5), nowUtc))
                failures.Add("lock fresh");
            if (AgentServer.IsLockFresh(
                    nowUtc.AddMinutes(-11), nowUtc))
                failures.Add("lock stale");
            if (AgentServer.IsLockFresh(
                    nowUtc.AddMinutes(30), nowUtc))
                failures.Add("lock future stale");
            // Identical-file check (swap-never-happened guard).
            string identA = Path.Combine(Path.GetTempPath(),
                "labcontrol-ident-a-" +
                Guid.NewGuid().ToString("N") + ".tmp");
            string identB = Path.Combine(Path.GetTempPath(),
                "labcontrol-ident-b-" +
                Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(identA,
                    new byte[] { 1, 2, 3, 4, 5 });
                File.WriteAllBytes(identB,
                    new byte[] { 1, 2, 3, 4, 5 });
                if (!AgentServer.FilesIdentical(identA, identB))
                    failures.Add("files identical same content");
                File.WriteAllBytes(identB,
                    new byte[] { 1, 2, 3, 4, 6 });
                if (AgentServer.FilesIdentical(identA, identB))
                    failures.Add("files identical different content");
                if (AgentServer.FilesIdentical(identA,
                        identA + ".missing"))
                    failures.Add("files identical missing file");
            }
            catch (Exception ex)
            {
                failures.Add("files identical test: " + ex.Message);
            }
            finally
            {
                try { File.Delete(identA); } catch { }
                try { File.Delete(identB); } catch { }
            }
            // ACL construction (5.43): exactly SYSTEM +
            // Administrators Full Control, protected, no deny,
            // no Users/Everyone/Authenticated Users.
            try
            {
                string aclProblem =
                    AclGuard.SecurityLockdownProblem(
                        AclGuard.BuildDirSecurity());
                if (aclProblem.Length > 0)
                    failures.Add("acl dir security: " +
                        aclProblem);
                aclProblem = AclGuard.SecurityLockdownProblem(
                    AclGuard.BuildFileSecurity());
                if (aclProblem.Length > 0)
                    failures.Add("acl file security: " +
                        aclProblem);
                DirectorySecurity bad = AclGuard.BuildDirSecurity();
                bad.AddAccessRule(new FileSystemAccessRule(
                    new SecurityIdentifier("S-1-5-32-545"),
                    FileSystemRights.Read,
                    AccessControlType.Allow));
                if (AclGuard.SecurityIsLockedDown(bad))
                    failures.Add("acl users rejected");
                DirectorySecurity deny = AclGuard.BuildDirSecurity();
                deny.AddAccessRule(new FileSystemAccessRule(
                    new SecurityIdentifier("S-1-5-11"),
                    FileSystemRights.FullControl,
                    AccessControlType.Deny));
                if (AclGuard.SecurityIsLockedDown(deny))
                    failures.Add("acl deny rejected");
            }
            catch (Exception ex)
            {
                failures.Add("acl test: " + ex.Message);
            }
            if (failures.Count == 0)
            {
                Console.WriteLine("SELFTEST OK");
                return 0;
            }
            Console.WriteLine("SELFTEST FAILED: " + string.Join(", ", failures.ToArray()));
            return 1;
        }
    }
}
