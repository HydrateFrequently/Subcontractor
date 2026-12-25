using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CityMcp
{
    /// <summary>
    /// Small HTTP/1.1 server on loopback only. Every request needs a session token from Pairing, except pairing itself
    /// and the server's own proof of identity. Any request with a foreign Host or an Origin header is refused, so web pages cannot reach it.
    /// Strangers and logged-in clients have separate connection limits, so strangers cannot keep a client out.
    /// </summary>
    public sealed class HttpServer : IDisposable
    {
        private const int MaxBody = 1024 * 1024, MaxStrangers = 16, MaxClients = 24;
        private const int StrangerMs = 5000, RequestMs = 15000, IdleMs = 120000;
        private readonly Config m_Config;
        private TcpListener m_Listener;
        private volatile bool m_Stop;
        private readonly List<Conn> m_Strangers = new List<Conn>(); // oldest first; also the lock
        private int m_Clients;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private sealed class Conn
        {
            public TcpClient tcp;
            public bool known;

            /// <summary>The other side has closed the connection.</summary>
            public bool Gone()
            {
                try { return tcp.Client.Poll(0, SelectMode.SelectRead) && tcp.Client.Available == 0; }
                catch { return true; }
            }
        }

        private sealed class BadRequest : Exception { public BadRequest(string m) : base(m) { } }

        public HttpServer(Config c) { m_Config = c; }

        public void Start()
        {
            new Thread(() => { if (Listen()) AcceptLoop(); }) { IsBackground = true, Name = "CityMcp accept" }.Start();
        }

        /// <summary>Keeps trying: the system can hold the port for about a minute after the game was closed.</summary>
        private bool Listen()
        {
            for (bool told = false; !m_Stop; Thread.Sleep(1000))
            {
                TcpListener l = null;
                try
                {
                    l = new TcpListener(IPAddress.Loopback, m_Config.port);
                    l.ExclusiveAddressUse = true; // on Windows, stops another program from sharing the port
                    l.Start();
                    m_Listener = l;
                    if (m_Stop) { l.Stop(); return false; }
                    Mod.log.Info($"MCP server on http://127.0.0.1:{m_Config.port}/mcp");
                    return true;
                }
                catch (Exception e)
                {
                    try { l?.Stop(); } catch { }
                    if (!told) Mod.log.Warn($"Port {m_Config.port} is not free yet, trying again: {e.Message}");
                    told = true;
                }
            }
            return false;
        }

        public void Dispose()
        {
            m_Stop = true;
            try { m_Listener?.Stop(); } catch { }
        }

        private void AcceptLoop()
        {
            while (!m_Stop)
            {
                TcpClient tcp;
                try { tcp = m_Listener.AcceptTcpClient(); }
                catch { if (m_Stop) return; Thread.Sleep(100); continue; }
                var c = new Conn { tcp = tcp };
                Conn old = null;
                lock (m_Strangers)
                {
                    if (m_Strangers.Count >= MaxStrangers)
                    {
                        // Drop the oldest silent one. A real client has sent its request long before its turn comes.
                        old = m_Strangers[0];
                        m_Strangers.RemoveAt(0);
                    }
                    m_Strangers.Add(c);
                }
                if (old != null) Close(old.tcp);
                new Thread(() =>
                {
                    try { Serve(c); }
                    catch (IOException) { }
                    catch (SocketException) { }
                    catch (ObjectDisposedException) { }
                    catch (Exception e) { Quiet.Warn("connection: " + e.Message); }
                    finally
                    {
                        Close(c.tcp);
                        lock (m_Strangers) { if (c.known) m_Clients--; else m_Strangers.Remove(c); }
                    }
                })
                { IsBackground = true, Name = "CityMcp client" }.Start();
            }
        }

        private static void Close(TcpClient c)
        {
            try { c.Client.Shutdown(SocketShutdown.Both); } catch { } // wakes a blocked read
            try { c.Close(); } catch { }
        }

        /// <summary>Moves a connection to the clients' limit once it has shown a valid token.</summary>
        private bool Admit(Conn c)
        {
            lock (m_Strangers)
            {
                if (c.known) return true;
                if (!m_Strangers.Contains(c) || m_Clients >= MaxClients) return false;
                m_Strangers.Remove(c);
                m_Clients++;
                return c.known = true;
            }
        }

        private void Serve(Conn c)
        {
            var client = c.tcp;
            client.NoDelay = true;
            client.SendTimeout = 15000;
            var net = client.GetStream();
            var input = new Input(client, net);
            input.Deadline(StrangerMs); // for everything a stranger does on this connection
            while (!m_Stop)
            {
                if (c.known) { input.Deadline(IdleMs); if (!input.Wait()) return; input.Deadline(RequestMs); }
                string[] parts; Dictionary<string, string> h;
                try { if (!Head(input, out parts, out h)) return; }
                catch (BadRequest e) { Refuse(client, net, 400, e.Message); return; }
                // Refuse unauthenticated callers before reading their body.
                if (!Local(h)) { Refuse(client, net, 403, "forbidden"); return; }
                string path = parts[1].Split('?')[0];
                bool open = path == "/pair/start" || path == "/pair/finish" || path == "/hello";
                h.TryGetValue("Authorization", out var auth);
                if (!open)
                {
                    if (!Pairing.Check(auth, out _, out _)) { Refuse(client, net, 401, "unauthorized"); return; }
                    if (!Admit(c)) { Refuse(client, net, 503, "too many connections"); return; }
                    input.Deadline(RequestMs);
                }
                if (h.ContainsKey("Transfer-Encoding")) { Refuse(client, net, 411, "send Content-Length"); return; }
                int length = 0;
                if (h.TryGetValue("Content-Length", out var cl))
                {
                    if (cl.Length == 0 || cl.Length > 12 || !long.TryParse(cl, NumberStyles.None, CultureInfo.InvariantCulture, out long n)) { Refuse(client, net, 400, "bad Content-Length"); return; }
                    if (n > (open ? 2048 : MaxBody)) { Refuse(client, net, 413, "too large"); return; }
                    length = (int)n;
                }
                if (h.TryGetValue("Expect", out var ex) && ex.StartsWith("100"))
                { var b = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n"); net.Write(b, 0, b.Length); }
                var body = new byte[length];
                if (!input.Fill(body)) return;
                bool keep = !(h.TryGetValue("Connection", out var conn) && conn.Equals("close", StringComparison.OrdinalIgnoreCase));

                // The body may have arrived long after the headers, so the session is checked again now.
                CancellationToken life = default, work = default;
                if (!open && !Pairing.Check(auth, out life, out work)) { Refuse(client, net, 401, "unauthorized"); return; }
                h.TryGetValue("MCP-Protocol-Version", out var version);
                h.TryGetValue("Accept", out var accept);
                var events = accept != null && accept.IndexOf("text/event-stream", StringComparison.OrdinalIgnoreCase) >= 0 ? new Events(net) : null;
                Route(parts[0], path, version, Utf8.GetString(body), life, work, c.Gone, events, out int status, out string reply);
                // Once events have been sent the answer is the last of them, and the end of the connection ends the stream.
                if (events != null && events.Open) { if (!life.IsCancellationRequested) events.Send(reply); return; }
                // It may also have ended during the work or a long poll.
                if (life.IsCancellationRequested) { Refuse(client, net, 401, "unauthorized"); return; }
                Send(net, status, reply, keep);
                if (!keep) return;
            }
        }

        /// <summary>Messages before the answer of a long call, as server-sent events. Opens with the first one, so every other answer stays plain JSON.</summary>
        private sealed class Events
        {
            private readonly Stream m_To;
            private bool m_Broken;
            public bool Open { get; private set; }
            public Events(Stream to) { m_To = to; }

            /// <summary>A client that has gone away is noticed by Conn.Gone, which ends its work.</summary>
            public void Send(string json)
            {
                if (m_Broken || string.IsNullOrEmpty(json)) return;
                string text = "event: message\ndata: " + json + "\n\n"; // the JSON is one line
                if (!Open) text = "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n" + text;
                Open = true;
                var b = Utf8.GetBytes(text);
                try { m_To.Write(b, 0, b.Length); } catch (IOException) { m_Broken = true; } catch (ObjectDisposedException) { m_Broken = true; }
            }
        }

        /// <summary>Reads the request line and headers. False: the other side closed. Anything unusual is refused.</summary>
        private static bool Head(Input input, out string[] parts, out Dictionary<string, string> h)
        {
            h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            parts = null;
            int left = 16384;
            string request = input.Line(ref left);
            if (request == null) return false;
            parts = request.Split(' ');
            if (parts.Length != 3 || parts[2] != "HTTP/1.1") throw new BadRequest("bad request line");
            for (string line; (line = input.Line(ref left)) != "";)
            {
                if (line == null) return false;
                int i = line.IndexOf(':');
                if (i <= 0 || h.Count >= 64) throw new BadRequest("bad header");
                string name = line.Substring(0, i);
                foreach (char x in name) if (!(x >= 'a' && x <= 'z' || x >= 'A' && x <= 'Z' || x >= '0' && x <= '9' || x == '-' || x == '_')) throw new BadRequest("bad header");
                if (h.ContainsKey(name)) throw new BadRequest("repeated header");
                h[name] = line.Substring(i + 1).Trim(' ', '\t');
            }
            return true;
        }

        private bool Local(Dictionary<string, string> h) =>
            !h.ContainsKey("Origin") && h.TryGetValue("Host", out var host) && (host == $"127.0.0.1:{m_Config.port}" || host == $"localhost:{m_Config.port}");

        private void Route(string method, string path, string version, string body, CancellationToken life, CancellationToken work, Func<bool> gone, Events events, out int status, out string reply)
        {
            status = 200; reply = "";
            try
            {
                switch (path)
                {
                    case "/pair/start":
                    case "/pair/finish":
                    case "/hello":
                        if (method != "POST") { status = 405; return; }
                        var q = Json.Parse(body);
                        var answer = path == "/hello" ? Pairing.Hello(q) : path == "/pair/start" ? Pairing.Start(q, m_Config.port) : Pairing.Finish(q);
                        if (answer == null) { status = path == "/hello" ? 401 : 403; reply = "{\"error\":\"refused\"}"; }
                        else reply = answer.ToString(Formatting.None);
                        return;
                    case "/mcp":
                        if (method != "POST") { status = 405; return; }
                        if (version != null && !Mcp.Supports(version)) { status = 400; reply = "{\"error\":\"unsupported MCP-Protocol-Version\"}"; return; }
                        reply = Mcp.Handle(body, work, gone, Chat.IsApp(life), events == null ? (Action<string>)null : events.Send);
                        if (reply == null) { status = 202; reply = ""; }
                        return;
                    case "/chat/next":
                        if (method != "POST") { status = 405; return; }
                        reply = Chat.Next(25000, life, gone) ?? "";
                        return;
                    case "/chat/event":
                        if (method != "POST") { status = 405; return; }
                        Chat.Event(Json.Parse(body), life);
                        reply = "{}";
                        return;
                    default:
                        status = 404;
                        return;
                }
            }
            catch (JsonException) { status = 400; reply = "{\"error\":\"bad json\"}"; }
            catch (Exception e) { Quiet.Warn("request failed: " + e); status = 500; reply = "{\"error\":\"internal\"}"; }
        }

        private static void Send(Stream s, int status, string body, bool keep)
        {
            var b = Utf8.GetBytes(body ?? "");
            var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {(status < 300 ? "OK" : "Error")}\r\nContent-Type: application/json\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n{(status == 401 ? "WWW-Authenticate: Bearer realm=\"CityMcp\"\r\n" : "")}Content-Length: {b.Length}\r\nConnection: {(keep ? "keep-alive" : "close")}\r\n\r\n");
            var all = new byte[head.Length + b.Length]; // one write, one packet
            Buffer.BlockCopy(head, 0, all, 0, head.Length);
            Buffer.BlockCopy(b, 0, all, head.Length, b.Length);
            s.Write(all, 0, all.Length);
        }

        /// <summary>Answers, then drains for at most half a second so the caller gets the reply and not a reset.</summary>
        private static void Refuse(TcpClient client, Stream s, int status, string why)
        {
            Send(s, status, "{\"error\":\"" + why + "\"}", false);
            client.Client.Shutdown(SocketShutdown.Send);
            var input = new Input(client, s);
            input.Deadline(500);
            input.Fill(new byte[65536]);
        }

        /// <summary>Buffered reading with one deadline for the whole message, so slow senders gain nothing.</summary>
        private sealed class Input
        {
            private readonly TcpClient m_Client;
            private readonly Stream m_Stream;
            private readonly byte[] m_Buffer = new byte[16384];
            private readonly Stopwatch m_Watch = Stopwatch.StartNew();
            private int m_At, m_End;
            private long m_Until;

            public Input(TcpClient c, Stream s) { m_Client = c; m_Stream = s; }
            public void Deadline(int ms) { m_Until = m_Watch.ElapsedMilliseconds + ms; }

            /// <summary>Waits for at least one byte. False: the other side closed.</summary>
            public bool Wait()
            {
                if (m_At < m_End) return true;
                long left = m_Until - m_Watch.ElapsedMilliseconds;
                if (left <= 0) throw new IOException("deadline");
                m_Client.ReceiveTimeout = (int)left;
                m_At = 0;
                m_End = m_Stream.Read(m_Buffer, 0, m_Buffer.Length);
                return m_End > 0;
            }

            public bool Fill(byte[] b)
            {
                for (int n = 0; n < b.Length;)
                {
                    if (!Wait()) return false;
                    int k = Math.Min(b.Length - n, m_End - m_At);
                    Buffer.BlockCopy(m_Buffer, m_At, b, n, k);
                    m_At += k; n += k;
                }
                return true;
            }

            /// <summary>One line that must end in CR LF. left: bytes still allowed for the whole head.</summary>
            public string Line(ref int left)
            {
                var sb = new StringBuilder();
                while (Wait())
                {
                    char c = (char)m_Buffer[m_At++];
                    if (--left < 0) throw new BadRequest("headers too long");
                    if (c == '\r')
                    {
                        if (!Wait()) return null;
                        if (m_Buffer[m_At++] != '\n') throw new BadRequest("bad line ending");
                        left--;
                        return sb.ToString();
                    }
                    if (c < ' ' && c != '\t' || c == 127) throw new BadRequest("bad character");
                    sb.Append(c);
                }
                return null;
            }
        }
    }
}
