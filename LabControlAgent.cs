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

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.ServiceProcess;
using System.Text;
using System.Threading;

namespace LabControl
{
    internal class Config
    {
        public int Port = 8765;
        public string TokenHash = "";
        public string PasswordEnc = "";
        public string FilesFolderPath = "";
        public string Path = "";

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
                else if (key == "filesfolder") c.FilesFolderPath = val;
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
            if (!string.IsNullOrEmpty(FilesFolderPath))
                sb.AppendLine("filesfolder=" + FilesFolderPath);
            File.WriteAllText(Path, sb.ToString(), Encoding.UTF8);
        }
    }

    internal static class Log
    {
        private static readonly object Gate = new object();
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
                    File.AppendAllText(System.IO.Path.Combine(dir, "agent.log"),
                        line + Environment.NewLine, Encoding.UTF8);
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
        internal const string AgentVersion = "5.24";

        private readonly Config cfg;
        private TcpListener listener;
        private Thread thread;
        private volatile bool running;
        private static readonly object UnlockGate = new object();

        public AgentServer(Config cfg) { this.cfg = cfg; }

        public void Start()
        {
            Log.Write("Opening TCP port " + cfg.Port + " ...");
            listener = new TcpListener(IPAddress.Any, cfg.Port);
            try { listener.Start(); }
            catch (SocketException ex)
            {
                // AddressAlreadyInUse: another process (for example a
                // leftover test agent) holds our port and is answering
                // the phone while this service cannot start.
                if (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
                    throw new InvalidOperationException(
                        "port " + cfg.Port + " is already in use by " +
                        "another process. Close that process (or restart " +
                        "the PC) and start the service again.", ex);
                throw;
            }
            Log.Write("Port " + cfg.Port + " is open.");
            running = true;
            thread = new Thread(AcceptLoop);
            thread.IsBackground = true;
            thread.Start();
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
                Thread t = new Thread(HandleClient);
                t.IsBackground = true;
                t.Start(client);
            }
        }

        // Bytes of request body not yet read on this connection thread.
        // -1 = unknown (chunked). Used to drain before closing so an
        // early rejection is not destroyed by a TCP RST.
        [ThreadStatic]
        private static long unreadBodyBytes;

        private void HandleClient(object state)
        {
            TcpClient client = (TcpClient)state;
            unreadBodyBytes = 0;
            string remote = "?";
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
                    if (!ReadHeaders(stream, out method, out path, out query,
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
                    if (path == "/files/upload" && !wantsContinue)
                        unreadBodyBytes = IsChunked(headers) ? -1
                            : Math.Max(0, contentLength - leftover.Length);
                    if (wantsContinue && path != "/files/upload")
                    {
                        byte[] cont = Encoding.ASCII.GetBytes(
                            "HTTP/1.1 100 Continue\r\n\r\n");
                        stream.Write(cont, 0, cont.Length);
                        stream.Flush();
                    }
                    body = "";
                    if (path != "/files/upload")
                    {
                        if (contentLength < 0) contentLength = 0;
                        if (IsChunked(headers))
                        {
                            body = ReadChunkedBody(stream, leftover, 65536);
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
                            body = ReadBody(stream, leftover, (int)contentLength);
                        }
                    }

                    if (method == "OPTIONS")
                    {
                        Send(stream, 200, "text/plain; charset=utf-8", "");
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
                        string token = ExtractToken(body);
                        if (!Crypto.TokenMatches(token, cfg.TokenHash))
                        {
                            Log.Write("Rejected " + path + " from " + remote + " (wrong token)");
                            Thread.Sleep(1000); // slow down guessing
                            SendJson(stream, 401, false, "টোকেন ভুল। মোবাইলে সঠিক টোকেন দিন।");
                            return;
                        }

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

                    Send(stream, 404, "text/plain; charset=utf-8", "Not found");
                }
            }
            catch (Exception ex)
            {
                Log.Write("Client error from " + remote + ": " + ex.Message);
            }
            finally
            {
                // Close gracefully: signal end of our response, then drain
                // anything the client is still sending (e.g. an upload
                // body after an early rejection). Closing a socket with
                // unread received data makes Windows send a RST, which
                // can destroy the response and looks like a connection
                // reset on the phone.
                try
                {
                    // Drain any unread request body BEFORE signalling
                    // end of response: a FIN makes the phone abort
                    // writing the body ("connection reset"), and
                    // closing with unread data makes Windows send a
                    // RST that can destroy the response. Drain the
                    // exact remaining body when known, with a generous
                    // timeout for slow Wi-Fi / large files.
                    if (unreadBodyBytes != 0)
                    {
                        client.ReceiveTimeout = 5000;
                        NetworkStream ns = client.GetStream();
                        byte[] drain = new byte[65536];
                        DateTime until = DateTime.UtcNow.AddSeconds(120);
                        long limit = unreadBodyBytes > 0
                            ? unreadBodyBytes : MaxFileBytes + 1048576;
                        long drained = 0;
                        while (DateTime.UtcNow < until && drained < limit)
                        {
                            int n;
                            try { n = ns.Read(drain, 0, (int)Math.Min(
                                    drain.Length, limit - drained)); }
                            catch { break; }
                            if (n <= 0) break;
                            drained += n;
                        }
                    }
                    client.Client.Shutdown(SocketShutdown.Send);
                }
                catch { }
                try { client.Close(); } catch { }
            }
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

        private static string ReadBody(NetworkStream stream, byte[] leftover,
            int contentLength)
        {
            MemoryStream bodyMs = new MemoryStream();
            if (leftover.Length > 0)
                bodyMs.Write(leftover, 0, Math.Min(leftover.Length, contentLength));
            byte[] buf = new byte[4096];
            while (bodyMs.Length < contentLength)
            {
                int n = stream.Read(buf, 0, Math.Min(buf.Length,
                    contentLength - (int)bodyMs.Length));
                if (n <= 0) break;
                bodyMs.Write(buf, 0, n);
            }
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
        private class ChunkReader
        {
            private readonly NetworkStream stream;
            private readonly byte[] first;
            private int pos;
            public ChunkReader(NetworkStream stream, byte[] leftover)
            {
                this.stream = stream;
                this.first = leftover ?? new byte[0];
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
            byte[] leftover, int maxBytes)
        {
            ChunkReader reader = new ChunkReader(stream, leftover);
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
                if (ms.Length + size > maxBytes) return null;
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
        // Files live in one shared folder the PC user can also open.
        // Only plain file names inside that folder are ever touched.
        internal const long MaxFileBytes = 200L * 1024 * 1024; // 200 MB

        internal static string FilesFolder()
        {
            string pub = Environment.GetEnvironmentVariable("PUBLIC");
            if (string.IsNullOrEmpty(pub)) pub = @"C:\Users\Public";
            return Path.Combine(pub, "LabControlFiles");
        }

        internal static string FilesFolder(Config cfg)
        {
            if (cfg != null && !string.IsNullOrEmpty(cfg.FilesFolderPath))
            {
                string clean, error;
                if (ValidateFilesFolderPath(cfg.FilesFolderPath,
                        out clean, out error) && clean.Length > 0)
                    return clean;
            }
            return FilesFolder();
        }

        // Validates a user-chosen shared folder path (for example
        // D:\ClassFiles). Empty means "use the default folder".
        // The drive root and Windows system folders are refused so a
        // typo cannot expose the whole PC through file sharing.
        internal static bool ValidateFilesFolderPath(string input,
            out string clean, out string error)
        {
            clean = ""; error = "";
            if (string.IsNullOrEmpty(input) || input.Trim().Length == 0)
                return true;
            string path = input.Trim().Replace('/', '\\');
            while (path.Length > 3 && path.EndsWith("\\"))
                path = path.Substring(0, path.Length - 1);
            bool drive = path.Length >= 3 &&
                ((path[0] >= 'A' && path[0] <= 'Z') ||
                 (path[0] >= 'a' && path[0] <= 'z')) &&
                path[1] == ':' && path[2] == '\\';
            bool unc = path.StartsWith("\\\\");
            if (!drive && !unc)
            {
                error = "পুরো পথ দিন, যেমন D:\\ClassFiles";
                return false;
            }
            string[] parts = path.Split(new char[] { '\\' },
                StringSplitOptions.RemoveEmptyEntries);
            int minParts = drive ? 2 : 3; // drive+folder, server+share+folder
            if (parts.Length < minParts)
            {
                error = "ড্রাইভের মূল ফোল্ডার দেওয়া যাবে না, ভেতরে একটি ফোল্ডারের নাম দিন, যেমন D:\\ClassFiles";
                return false;
            }
            for (int i = drive ? 1 : 2; i < parts.Length; i++)
            {
                if (SafeFileName(parts[i]) != parts[i])
                {
                    error = "পথে অবৈধ অক্ষর আছে: " + parts[i];
                    return false;
                }
            }
            string lower = path.ToLowerInvariant();
            string[] blocked = { ":\\windows", ":\\program files",
                ":\\programdata\\labcontrol", ":\\system volume information",
                ":\\$recycle.bin", ":\\recovery" };
            foreach (string b in blocked)
            {
                if (lower.IndexOf(b) >= 0)
                {
                    error = "এই ফোল্ডার ব্যবহার করা যাবে না। অন্য একটি ফোল্ডার বেছে নিন, যেমন D:\\ClassFiles";
                    return false;
                }
            }
            clean = drive
                ? char.ToUpperInvariant(path[0]) + path.Substring(1)
                : path;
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

        // Validates a relative path inside the shared folder ("" = the
        // folder itself). Segments must be plain names; the resolved
        // full path must stay inside the shared folder.
        internal static bool SafeRelativePath(string rel, out string full,
            out string cleanRel)
        {
            return SafeRelativePath(rel, FilesFolder(), out full,
                out cleanRel);
        }

        internal static bool SafeRelativePath(string rel, string folder,
            out string full, out string cleanRel)
        {
            full = ""; cleanRel = "";
            if (string.IsNullOrEmpty(rel) || rel == "/")
            {
                full = folder;
                return true;
            }
            string[] parts = rel.Replace('\\', '/')
                .Split(new char[] { '/' },
                    StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                // "/", "//" and similar all mean the shared folder.
                if (rel.Trim('/', '\\', ' ').Length == 0)
                {
                    full = folder;
                    return true;
                }
                return false;
            }
            if (parts.Length > 12) return false;
            string cur = folder;
            foreach (string part in parts)
            {
                if (SafeFileName(part) != part) return false;
                cur = Path.Combine(cur, part);
            }
            string rootFull = Path.GetFullPath(folder);
            string fullPath = Path.GetFullPath(cur);
            if (!fullPath.Equals(rootFull,
                    StringComparison.OrdinalIgnoreCase) &&
                !fullPath.StartsWith(rootFull + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))
                return false;
            full = fullPath;
            cleanRel = string.Join("/", parts);
            return true;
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
            if (!Crypto.TokenMatches(token, cfg.TokenHash))
            {
                Log.Write("Rejected " + path + " from " + remote + " (wrong token)");
                Thread.Sleep(1000);
                SendJson(stream, 401, false, "টোকেন ভুল। মোবাইলে সঠিক টোকেন দিন।");
                return;
            }

            string folder = FilesFolder(cfg);

            if (path == "/files/setfolder")
            {
                string wanted = ExtractJsonString(body, "folder");
                if (string.IsNullOrEmpty(wanted))
                    wanted = ExtractJsonString(body, "path");
                string clean, error;
                if (!ValidateFilesFolderPath(wanted, out clean, out error))
                {
                    SendJson(stream, 400, false, error);
                    return;
                }
                string target = clean.Length == 0 ? FilesFolder() : clean;
                try
                {
                    Directory.CreateDirectory(target);
                    string probe = Path.Combine(target,
                        ".labcontrol-probe-" + Guid.NewGuid().ToString("N")
                        + ".tmp");
                    File.WriteAllText(probe, "ok");
                    File.Delete(probe);
                }
                catch (Exception ex)
                {
                    Log.Write("Set files folder failed: " + ex.Message);
                    SendJson(stream, 400, false,
                        "ওই ফোল্ডার তৈরি করা বা তাতে লেখা যায়নি। পথ ঠিক আছে কি না দেখুন, যেমন D:\\ClassFiles");
                    return;
                }
                try
                {
                    cfg.FilesFolderPath = clean;
                    cfg.Save();
                }
                catch (Exception ex)
                {
                    Log.Write("Save files folder failed: " + ex.Message);
                    SendJson(stream, 500, false,
                        "ফোল্ডারের পথ সংরক্ষণ করা যায়নি। আবার চেষ্টা করুন।");
                    return;
                }
                Log.Write("Files folder set to " + target + " from " + remote);
                string json = "{\"ok\":true,\"agent\":\"" + AgentVersion +
                    "\",\"folder\":\"" + JsonEscape(target) +
                    "\",\"message\":\"" + JsonEscape(
                        "ফাইলের ফোল্ডার বসানো হয়েছে: " + target) + "\"}";
                Send(stream, 200, "application/json; charset=utf-8", json);
                return;
            }

            try { Directory.CreateDirectory(folder); } catch { }

            if (path == "/files/list")
            {
                string rel = ExtractJsonString(body, "path");
                string dirFull, cleanRel;
                if (!SafeRelativePath(rel, folder, out dirFull, out cleanRel) ||
                    !Directory.Exists(dirFull))
                {
                    SendJson(stream, 404, false, "ফোল্ডারটি পাওয়া যায়নি।");
                    return;
                }
                StringBuilder sb = new StringBuilder();
                sb.Append("{\"ok\":true,\"agent\":\"")
                  .Append(AgentVersion).Append("\",\"pc\":\"")
                  .Append(JsonEscape(Environment.MachineName))
                  .Append("\",\"folder\":\"").Append(JsonEscape(folder))
                  .Append("\",\"path\":\"").Append(JsonEscape(cleanRel))
                  .Append("\",\"files\":[");
                bool firstEntry = true;
                // Folders first (so files the PC user keeps in a
                // subfolder are reachable), then files, newest first.
                try
                {
                    string[] dirs = Directory.GetDirectories(dirFull);
                    Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                    foreach (string d in dirs)
                    {
                        try
                        {
                            DirectoryInfo di = new DirectoryInfo(d);
                            if ((di.Attributes & FileAttributes.Hidden) != 0 &&
                                (di.Attributes & FileAttributes.System) != 0)
                                continue;
                            if (!firstEntry) sb.Append(",");
                            firstEntry = false;
                            string childRel = cleanRel.Length == 0
                                ? di.Name : cleanRel + "/" + di.Name;
                            sb.Append("{\"name\":\"")
                              .Append(JsonEscape(di.Name))
                              .Append("\",\"path\":\"")
                              .Append(JsonEscape(childRel))
                              .Append("\",\"dir\":true,\"size\":0,\"modified\":")
                              .Append(EpochMs(di.LastWriteTimeUtc))
                              .Append("}");
                        }
                        catch { }
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("Folder list failed: " + ex.Message);
                }
                try
                {
                    string[] files = Directory.GetFiles(dirFull);
                    Array.Sort(files, delegate(string a, string b)
                    {
                        try
                        {
                            return File.GetLastWriteTime(b).CompareTo(
                                File.GetLastWriteTime(a));
                        }
                        catch { return 0; }
                    });
                    foreach (string f in files)
                    {
                        try
                        {
                            FileInfo fi = new FileInfo(f);
                            // Hide our own in-progress upload temp files.
                            if (fi.Name.StartsWith(".labcontrol-") &&
                                fi.Name.EndsWith(".tmp"))
                                continue;
                            if (!firstEntry) sb.Append(",");
                            firstEntry = false;
                            string childRel = cleanRel.Length == 0
                                ? fi.Name : cleanRel + "/" + fi.Name;
                            sb.Append("{\"name\":\"")
                              .Append(JsonEscape(fi.Name))
                              .Append("\",\"path\":\"")
                              .Append(JsonEscape(childRel))
                              .Append("\",\"dir\":false,\"size\":")
                              .Append(fi.Length)
                              .Append(",\"modified\":")
                              .Append(EpochMs(fi.LastWriteTimeUtc))
                              .Append("}");
                        }
                        catch { }
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("File list failed: " + ex.Message);
                }
                sb.Append("]}");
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
                string dirFull, cleanRel;
                if (!SafeRelativePath(QueryValue(query, "dir"), folder,
                        out dirFull, out cleanRel) ||
                    !Directory.Exists(dirFull))
                {
                    SendJson(stream, 404, false, "ফোল্ডারটি পাওয়া যায়নি।");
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
                Log.Write("File upload started from " + remote + ": " +
                    (cleanRel.Length == 0 ? name : cleanRel + "/" + name) +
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
                                new ChunkReader(stream, leftover);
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
                                if (written + size > MaxFileBytes)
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
                    Log.Write("File received from " + remote + ": " + name +
                        " (" + written + " bytes)");
                    SendJson(stream, 200, true, "ফাইল পৌঁছেছে: " + name);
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

            // download / delete: "name" is a relative path inside the
            // shared folder (subfolders included).
            string relPath = ExtractJsonString(body, "name");
            string full, cleanPath;
            if (!SafeRelativePath(relPath, folder, out full, out cleanPath) ||
                cleanPath.Length == 0)
            {
                SendJson(stream, 400, false, "ফাইলের নাম ঠিক নয়।");
                return;
            }

            if (path == "/files/delete")
            {
                try
                {
                    if (!File.Exists(full))
                    {
                        SendJson(stream, 404, false, "ফাইলটি পাওয়া যায়নি।");
                        return;
                    }
                    try { File.SetAttributes(full, FileAttributes.Normal); }
                    catch { }
                    File.Delete(full);
                    Log.Write("File deleted from " + remote + ": " + cleanPath);
                    SendJson(stream, 200, true, "ফাইল মোছা হয়েছে: " +
                        Path.GetFileName(full));
                }
                catch (Exception ex)
                {
                    Log.Write("File delete failed: " + ex);
                    SendJson(stream, 500, false,
                        "ফাইল মোছা যায়নি। আবার চেষ্টা করুন।");
                }
                return;
            }

            // /files/download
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
                using (FileStream fs = new FileStream(full, FileMode.Open,
                        FileAccess.Read, FileShare.ReadWrite))
                {
                    byte[] buf = new byte[65536];
                    int n;
                    while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                        stream.Write(buf, 0, n);
                }
                stream.Flush();
                Log.Write("File sent to " + remote + ": " + cleanPath +
                    " (" + fi.Length + " bytes)");
            }
            catch (Exception ex)
            {
                Log.Write("File download failed: " + ex.Message);
            }
        }

        private static long EpochMs(DateTime utc)
        {
            return (long)(utc - new DateTime(1970, 1, 1, 0, 0, 0,
                DateTimeKind.Utc)).TotalMilliseconds;
        }

        private static bool IsFilePath(string p)
        {
            return p == "/files/list" || p == "/files/upload" ||
                   p == "/files/download" || p == "/files/delete" ||
                   p == "/files/setfolder";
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
                   p == "/restart" || p == "/cancel";
        }

        private static void SendJson(NetworkStream stream, int code, bool ok, string message)
        {
            string json = "{\"ok\":" + (ok ? "true" : "false") +
                          ",\"agent\":\"" + AgentVersion + "\"" +
                          ",\"locked\":" + (IsWorkstationLocked() ? "true" : "false") +
                          ",\"pc\":\"" + JsonEscape(Environment.MachineName) +
                          "\",\"mac\":\"" + JsonEscape(PrimaryMac()) +
                          "\",\"message\":\"" + JsonEscape(message) + "\"}";
            Send(stream, code, "application/json; charset=utf-8", json);
        }

        // Heuristic: the Windows lock screen runs as its own process (LogonUI.exe)
        // only while a session is locked. Checked fresh on every call since it
        // changes often; GetProcessesByName is cheap.
        private static bool IsWorkstationLocked()
        {
            try
            {
                return Process.GetProcessesByName("LogonUI").Length > 0;
            }
            catch
            {
                return false;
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
        // Called by the service (session 0, LocalSystem). Starts a helper
        // process as SYSTEM inside the interactive console session, on the
        // Winlogon desktop, where it can show the sign-in screen and type.
        public static bool RequestUnlock(Config cfg, out string detail)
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
            detail = "";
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

                Native.WaitForSingleObject(pi.hProcess, 8000);
                uint exitCode = 1;
                Native.GetExitCodeProcess(pi.hProcess, out exitCode);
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
            const int pollMs = 200;
            const int stableChecksNeeded = 4;   // ~800 ms of stable LogonUI
            const int minSettleMs = 1600;       // since prompt first seen
            const int maxWaitMs = 7000;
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
                    if (hDefault != IntPtr.Zero)
                        Native.SetThreadDesktop(hDefault);
                    Native.ClickAtPercent(50, 50);
                    Thread.Sleep(1200);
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
                    // second one focuses the settled box.
                    Native.ClickAtPercent(50, 54);
                    Thread.Sleep(350);
                    Native.ClickAtPercent(50, 54);
                    Thread.Sleep(350);
                    // Clear anything already in the box (leftover from an
                    // earlier partial attempt would corrupt the password).
                    Native.SendSelectAllAndClear();
                    Thread.Sleep(150);

                    Native.SendText(password);
                    // Short pause only: the whole password should sit in
                    // the box for as little time as possible.
                    Thread.Sleep(150);
                    Native.SendVirtualKey(0x0D); // Enter
                    Log.Write("Attempt " + attempt + ": typed " +
                        password.Length + " chars + Enter");

                    // Confirm: LogonUI exits and the desktop returns to
                    // Default when the unlock succeeds.
                    for (int i = 0; i < 20; i++)
                    {
                        Thread.Sleep(250);
                        if (LooksUnlocked(sessionId, hDefault, true))
                        {
                            Thread.Sleep(500);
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

        public static void SendText(string text)
        {
            foreach (char ch in text)
            {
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
                // 20 ms between characters: type fast so the password is
                // in the box for as short a time as possible (nobody in
                // front of the PC gets a chance to click the reveal-eye
                // button). The lost-first-characters bug was NOT typing speed - it was
                // typing before the box was ready, which
                // WaitForCredentialStable now prevents.
                Thread.Sleep(20);
            }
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

        public static void SendSelectAllAndClear()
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
            Thread.Sleep(120);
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
            Console.WriteLine("Use the SAME token and the SAME Windows password on every PC.");
            Console.WriteLine();

            string token;
            while (true)
            {
                Console.Write("Secret token (min 10 chars, letters/digits/-/_ only; Enter = generate): ");
                token = Console.ReadLine();
                if (token == null) token = "";
                token = token.Trim();
                if (token.Length == 0)
                {
                    token = Crypto.RandomToken(16);
                    Console.WriteLine("Generated token: " + token);
                    Console.WriteLine("Write it down. Use this same token on every PC and in the phone page.");
                    break;
                }
                bool valid = token.Length >= 10;
                foreach (char ch in token)
                {
                    if (!char.IsLetterOrDigit(ch) && ch != '-' && ch != '_') valid = false;
                }
                if (valid) break;
                Console.WriteLine("Invalid token. Try again.");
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
            try
            {
                if (File.Exists(configPath))
                    cfg.FilesFolderPath =
                        Config.Load(configPath).FilesFolderPath;
            }
            catch { }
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
            string fullPath, cleanRel;
            if (!AgentServer.SafeRelativePath("sub/file.txt",
                    out fullPath, out cleanRel) || cleanRel != "sub/file.txt")
                failures.Add("relative path ok");
            if (AgentServer.SafeRelativePath("../secret.txt",
                    out fullPath, out cleanRel))
                failures.Add("relative path traversal");
            if (AgentServer.SafeRelativePath("sub/../../secret.txt",
                    out fullPath, out cleanRel))
                failures.Add("relative path deep traversal");

            if (AgentServer.SafeFileName(" leading.txt") != " leading.txt")
                failures.Add("safe name leading space");
            if (AgentServer.SafeFileName(new string('a', 200) + ".txt").Length != 204)
                failures.Add("safe name long existing");
            if (!AgentServer.SafeRelativePath("//", out fullPath, out cleanRel))
                failures.Add("relative path root slashes");
            if (AgentServer.ExtractJsonString(
                    "{\"path\":null,\"name\":\"a\\nb\"}", "path") != "")
                failures.Add("json null value");
            if (AgentServer.ExtractJsonString(
                    "{\"name\":\"a\\nb\"}", "name") != "a\nb")
                failures.Add("json escape newline");
            Config fc = Config.Parse(
                "port=8765\ntokenhash=" + hash +
                "\npasswordenc=QUJD\nfilesfolder=D:\\ClassFiles\n",
                "config.txt");
            if (fc.FilesFolderPath != "D:\\ClassFiles")
                failures.Add("config filesfolder parse");
            string cleanFolder, folderError;
            if (!AgentServer.ValidateFilesFolderPath("D:\\ClassFiles",
                    out cleanFolder, out folderError) ||
                cleanFolder != "D:\\ClassFiles")
                failures.Add("files folder ok");
            if (!AgentServer.ValidateFilesFolderPath("",
                    out cleanFolder, out folderError) ||
                cleanFolder.Length != 0)
                failures.Add("files folder default");
            if (AgentServer.ValidateFilesFolderPath("ClassFiles",
                    out cleanFolder, out folderError))
                failures.Add("files folder relative reject");
            if (AgentServer.ValidateFilesFolderPath("C:\\",
                    out cleanFolder, out folderError))
                failures.Add("files folder root reject");
            if (AgentServer.ValidateFilesFolderPath("C:\\Windows\\Temp",
                    out cleanFolder, out folderError))
                failures.Add("files folder windows reject");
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
