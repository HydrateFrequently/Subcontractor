using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace CityMcp
{
    /// <summary>
    /// Login for local clients. Nothing here is ever written to disk or to a log.
    /// The player presses Connect. One program may then agree on a key with the game (Diffie-Hellman, RFC 7919 group ffdhe3072).
    /// Both show the same six digits, made from everything that was exchanged, and the player presses Allow when they match.
    /// The client first sends only a hash of its values, so nobody in between can pick values until the digits fit. See SECURITY.md.
    /// </summary>
    public static class Pairing
    {
        private const int OpenSeconds = 120, AllowSeconds = 90, MaxSessions = 4, KeyBytes = 384;
        private const double SessionSeconds = 12 * 3600, IdleSeconds = 30 * 60, LookSeconds = 1;

        /// <summary>RFC 7919, appendix A.2, ffdhe3072. The generator is 2.</summary>
        private static readonly BigInteger s_P = Number(Hex(
            "ffffffffffffffffadf85458a2bb4a9aafdc5620273d3cf1d8b9c583ce2d3695a9e13641146433fbcc939dce249b3ef97d2fe363630c75d8f681b202aec4617a" +
            "d3df1ed5d5fd65612433f51f5f066ed0856365553ded1af3b557135e7f57c935984f0c70e0e68b77e2a689daf3efe8721df158a136ade73530acca4f483a797a" +
            "bc0ab182b324fb61d108a94bb2c8e3fbb96adab760d7f4681d4f42a3de394df4ae56ede76372bb190b07a7c8ee0a6d709e02fce1cdf7e2ecc03404cd28342f61" +
            "9172fe9ce98583ff8e4f1232eef28183c3fe3b1b4c6fad733bb5fcbc2ec22005c58ef1837d1683b2c6f34a26c1b2effa886b4238611fcfdcde355b3b6519035b" +
            "bc34f4def99c023861b46fc9d6e6c9077ad91d2691f7f7ee598cb0fac186d91caefe130985139270b4130c93bc437944f4fd4452e2d74dd364f2e21e71f54bff" +
            "5cae82ab9c9df69ee86d2bc522363a0dabc521979b0deada1dbf9a42d5c4484e0abcd06bfa53ddef3c1b20ee3fd59d7c25e41d2b66c62e37ffffffffffffffff", KeyBytes));

        public sealed class Session
        {
            internal string id;
            internal byte[] hash, proofKey;
            internal double born, used;
            internal readonly CancellationTokenSource life = new CancellationTokenSource();
            internal CancellationTokenSource work = new CancellationTokenSource();
        }

        private static readonly object s_Lock = new object();
        private static readonly Stopwatch s_Watch = Stopwatch.StartNew(); // monotonic, not changed by the system clock
        private static readonly List<Session> s_Sessions = new List<Session>();
        /// <summary>The game's own half of the key agreement. Made when Connect is pressed, used for one program.</summary>
        private sealed class Own { public BigInteger secret; public byte[] open; }
        /// <summary>The one program that asked after Connect.</summary>
        private sealed class Peer { public byte[] commit, id, nonce; public Task<Agreed> agreed; public byte[] open, theirs; public bool shown, allowed; public double since; }
        private sealed class Agreed { public byte[] key, transcript; public string digits; }
        private static Task<Own> s_Own; // not null while the player lets a program connect
        private static Peer s_Peer;
        private static double s_Expires;
        private static int s_Port;

        /// <summary>Moves the clock in tests.</summary>
        internal static double TestOffset;
        private static double Now => s_Watch.Elapsed.TotalSeconds + TestOffset;

        /// <summary>The digits to show now, such as "123 456", or an empty string. They are not a secret.</summary>
        public static string Digits { get { lock (s_Lock) return s_Peer != null && s_Peer.shown && !s_Peer.allowed ? s_Peer.agreed.Result.digits : ""; } }

        /// <summary>The player pressed Connect and nothing has connected yet.</summary>
        public static bool Open { get { lock (s_Lock) return s_Own != null; } }

        /// <summary>Number of clients that can use the tools now, the chat bridge included.</summary>
        public static int Clients { get { lock (s_Lock) return s_Sessions.Count; } }
        /// <summary>For the window: programs that called in the last ten minutes. A program that quit stays allowed until it idles out,
        /// and counting it showed "connected" for an app that was closed (seen in the game on 2026-12-22).</summary>
        public static int Active { get { lock (s_Lock) return s_Sessions.Count(x => Now - x.used < 600); } }

        private static byte[] Random(int n)
        {
            var b = new byte[n];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            return b;
        }

        /// <summary>The player pressed Connect: for two minutes one program may ask.</summary>
        public static void Begin()
        {
            lock (s_Lock)
            {
                Forget();
                s_Own = Task.Run(() =>
                {
                    var x = Number(Random(48)); // RFC 7919 asks for at least 275 bits with this group
                    return new Own { secret = x, open = Bytes(BigInteger.ModPow(2, x, s_P)) };
                });
                s_Expires = Now + OpenSeconds;
            }
            Chat.Touch();
        }

        /// <summary>The last finished pairing, for a client that did not get the answer. It holds no key and no token.</summary>
        private sealed class Done { public byte[] id, proof; public JObject answer; public double until; }
        private static Done s_Done;

        private static void Forget() { s_Own = null; s_Peer = null; }

        /// <summary>Connect is withdrawn, or the player said No.</summary>
        public static void Cancel() { lock (s_Lock) Forget(); Chat.Touch(); }

        /// <summary>The player pressed Allow. digits: what the window showed, so a change at the last moment is not allowed by accident.</summary>
        public static void Allow(string digits)
        {
            lock (s_Lock)
            {
                if (s_Peer == null || !s_Peer.shown || s_Peer.allowed || digits != s_Peer.agreed.Result.digits || Now >= s_Expires) return;
                if (Now - s_Peer.since < LookSeconds) return; // the second half of a double click on Connect
                s_Peer.allowed = true;
            }
            Chat.Touch();
        }

        /// <summary>Removes an expired request and expired sessions. Called from the main thread 10 times per second.</summary>
        public static void Tick()
        {
            List<Session> gone;
            bool changed;
            lock (s_Lock)
            {
                gone = Purge();
                changed = s_Own != null && Now >= s_Expires;
                if (changed) Forget();
            }
            End(gone);
            if (changed || gone.Count > 0) Chat.Touch();
        }

        private static byte[] Commit(byte[] open, byte[] nonce) => Hash(Encoding.ASCII.GetBytes("citymcp-commit-v3\0").Concat(open).Concat(nonce).ToArray());

        private static Agreed Agree(Own own, Peer p, int port)
        {
            // Fixed lengths, so two different exchanges never give the same bytes.
            var t = Encoding.ASCII.GetBytes("citymcp-pair-v3\0").Concat(new[] { (byte)(port >> 8), (byte)port }).Concat(p.id).Concat(p.open).Concat(own.open).Concat(p.theirs).Concat(p.nonce).ToArray();
            ulong n = 0;
            foreach (var b in Hash(Encoding.ASCII.GetBytes("digits\0").Concat(t).ToArray()).Take(8)) n = n << 8 | b;
            string d = (n % 1000000).ToString("D6");
            var shared = Bytes(BigInteger.ModPow(Number(p.open), own.secret, s_P));
            var key = Mac(Hash(t), "key", shared); // HKDF-Extract with the transcript as salt
            Array.Clear(shared, 0, shared.Length);
            return new Agreed { key = key, transcript = t, digits = d.Substring(0, 3) + " " + d.Substring(3) };
        }

        /// <summary>
        /// First message: the hash of the client's values. Null means refused, with no reason given.
        /// Only one program may ask per Connect. A second one ends both, because otherwise a program could try until its digits fit.
        /// </summary>
        public static JObject Start(JObject q, int port)
        {
            var commit = Hex(Json.Str(q["commit"]), 32);
            lock (s_Lock)
            {
                if (commit == null || s_Own == null || Now >= s_Expires) return null;
                if (!s_Own.IsCompleted) return new JObject { ["wait"] = true };
                if (s_Peer == null) { s_Port = port; s_Peer = new Peer { commit = commit, id = Random(16), nonce = Random(32) }; }
                if (Same(commit, s_Peer.commit)) return new JObject { ["id"] = Hex(s_Peer.id), ["server_public"] = Hex(s_Own.Result.open), ["server_nonce"] = Hex(s_Peer.nonce) };
                Forget();
            }
            Two();
            return null;
        }

        private static void Two()
        {
            Chat.Note("Two programs asked to connect at the same time, so both were refused. Keep only one Subcontractor app open and click Connect again. If only one was open, another program on this computer is trying to connect.");
            Quiet.Warn("Pairing: two programs asked at once");
        }

        /// <summary>
        /// Second message: the client's values and its proof that it has the key. Asked again until the player decides.
        /// Opens a session after Allow and returns the game's proof.
        /// </summary>
        public static JObject Finish(JObject q)
        {
            byte[] id = Hex(Json.Str(q["id"]), 16), open = Hex(Json.Str(q["client_public"]), KeyBytes), nonce = Hex(Json.Str(q["client_nonce"]), 32), proof = Hex(Json.Str(q["client_proof"]), 32);
            if (id == null || open == null || nonce == null || proof == null) return null;
            var gone = new List<Session>();
            JObject answer = null;
            bool changed = false;
            lock (s_Lock)
            {
                // The answer got lost on the way: the same client gets it again, as long as its session is there.
                if (s_Done != null && Now < s_Done.until && Same(id, s_Done.id) && Same(proof, s_Done.proof)) return (JObject)s_Done.answer.DeepClone();
                var p = s_Peer;
                // Strangers do not know the id, and cannot find values for the hash. They cancel nothing.
                if (p == null || Now >= s_Expires || !Same(id, p.id) || !Same(Commit(open, nonce), p.commit)) return null;
                if (p.agreed == null)
                {
                    var y = Number(open);
                    if (y <= 1 || y >= s_P - 1) { Forget(); changed = true; } // RFC 7919, 5.1
                    else
                    {
                        p.open = open; p.theirs = nonce;
                        var own = s_Own.Result; int port = s_Port;
                        p.agreed = Task.Run(() => Agree(own, p, port));
                    }
                }
                if (!changed)
                {
                    if (!p.agreed.IsCompleted) return new JObject { ["wait"] = true }; // never wait here: that would hold a connection
                    var k = p.agreed.GetAwaiter().GetResult();
                    if (!Same(proof, Mac(k.key, "client", k.transcript))) { Forget(); changed = true; }
                    else if (!p.allowed)
                    {
                        if (!p.shown) { p.shown = changed = true; p.since = Now; s_Expires = Math.Max(s_Expires, Now + AllowSeconds); }
                        answer = new JObject { ["wait"] = true };
                    }
                    else
                    {
                        changed = true;
                        var token = Encoding.ASCII.GetBytes(Hex(Mac(k.key, "session token", k.transcript)));
                        gone = Purge();
                        while (s_Sessions.Count >= MaxSessions) { gone.Add(s_Sessions[0]); s_Sessions.RemoveAt(0); }
                        s_Sessions.Add(new Session { id = Hex(Mac(k.key, "session id", k.transcript)), hash = Hash(token), proofKey = Mac(k.key, "server identity", k.transcript), born = Now, used = Now });
                        answer = new JObject { ["server_proof"] = Hex(Mac(k.key, "server", k.transcript)) };
                        Array.Clear(k.key, 0, k.key.Length);
                        Array.Clear(token, 0, token.Length);
                        Forget(); // one program per Connect
                        s_Done = new Done { id = id, proof = proof, answer = answer, until = Now + 30 };
                    }
                }
            }
            End(gone);
            if (answer?["server_proof"] != null) Mod.log.Info("Pairing: a client connected");
            if (changed) Chat.Touch();
            return answer;
        }

        /// <summary>
        /// Proves to a client that this is still the same game, before it sends its token on a new connection.
        /// Null: no such session. The session id is not a secret and opens nothing.
        /// </summary>
        public static JObject Hello(JObject q)
        {
            string id = Json.Str(q["session"]);
            var nonce = Hex(Json.Str(q["nonce"]), 32);
            if (id == null || nonce == null) return null;
            lock (s_Lock)
            {
                foreach (var s in s_Sessions) if (s.id == id) return new JObject { ["proof"] = Hex(Mac(s.proofKey, "hello", nonce)) };
                return null;
            }
        }

        /// <summary>Takes expired sessions off the list. The caller ends them outside the lock.</summary>
        private static List<Session> Purge()
        {
            var gone = s_Sessions.FindAll(s => Now - s.born >= SessionSeconds || Now - s.used >= IdleSeconds);
            if (gone.Count > 0) s_Sessions.RemoveAll(gone.Contains);
            return gone;
        }

        private static void End(List<Session> gone) { foreach (var s in gone) { s.life.Cancel(); s.work.Cancel(); } }

        /// <summary>
        /// Checks an Authorization header. Only hashes of tokens are kept, and all of them are compared.
        /// life ends with the session, work also ends when the player presses Stop.
        /// </summary>
        public static bool Check(string header, out CancellationToken life, out CancellationToken work)
        {
            life = work = default;
            if (header == null || header.Length != 7 + 64 || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return false;
            var hash = Hash(Encoding.ASCII.GetBytes(header.Substring(7)));
            List<Session> gone;
            Session found = null;
            lock (s_Lock)
            {
                gone = Purge();
                foreach (var s in s_Sessions) if (Same(hash, s.hash)) found = s;
                if (found != null) { found.used = Now; life = found.life.Token; work = found.work.Token; }
            }
            End(gone);
            return found != null;
        }

        /// <summary>A session for the agent inside the game. Its token hash is random, so nothing can log in to it from outside.</summary>
        internal static CancellationToken Local()
        {
            var gone = new List<Session>();
            var s = new Session { id = Hex(Random(32)), hash = Random(32), proofKey = Random(32), born = Now, used = Now };
            lock (s_Lock)
            {
                while (s_Sessions.Count >= MaxSessions) { gone.Add(s_Sessions[0]); s_Sessions.RemoveAt(0); }
                s_Sessions.Add(s);
                Forget();
            }
            End(gone);
            Chat.Touch();
            return s.life.Token;
        }

        /// <summary>Keeps that session from becoming idle, and gives the token that Stop cancels. False: it has ended.</summary>
        internal static bool Use(CancellationToken life, out CancellationToken work)
        {
            lock (s_Lock)
                foreach (var s in s_Sessions) if (s.life.Token == life) { s.born = s.used = Now; work = s.work.Token; return true; }
            work = new CancellationToken(true);
            return false;
        }

        internal static bool Use(CancellationToken life) => Use(life, out var unused);

        /// <summary>Goes up with every Stop and Disconnect, for what outlives the call that made it.</summary>
        public static volatile int Stops;

        /// <summary>Ends the running tool calls of all clients and refuses new ones until ResumeWork. They stay connected.</summary>
        public static void StopWork()
        {
            List<CancellationTokenSource> old;
            lock (s_Lock) { old = s_Sessions.Select(s => s.work).ToList(); Stops++; }
            foreach (var c in old) c.Cancel();
        }

        /// <summary>Allows tool calls again after StopWork.</summary>
        public static void ResumeWork()
        {
            lock (s_Lock) foreach (var s in s_Sessions) if (s.work.IsCancellationRequested) s.work = new CancellationTokenSource();
        }

        /// <summary>The agent of this session has ended, so nothing of it may go on. Other sessions are not touched.</summary>
        public static void EndWork(CancellationToken life)
        {
            CancellationTokenSource old = null;
            lock (s_Lock) foreach (var s in s_Sessions) if (s.life.Token == life) { old = s.work; s.work = new CancellationTokenSource(); }
            old?.Cancel();
            ResumeWork();
        }

        public static void RevokeAll()
        {
            List<Session> gone;
            lock (s_Lock) { gone = s_Sessions.ToList(); s_Sessions.Clear(); Forget(); s_Done = null; Stops++; }
            End(gone); // before Drop, so a waiting poll sees it
            Mod.log.Info("Pairing: all clients disconnected");
            Chat.Drop();
        }

        private static byte[] Mac(byte[] key, string label, byte[] data)
        {
            using (var h = new HMACSHA256(key)) return h.ComputeHash(Encoding.ASCII.GetBytes(label + "\0").Concat(data).ToArray());
        }

        private static byte[] Hash(byte[] b) { using (var h = SHA256.Create()) return h.ComputeHash(b); }

        /// <summary>Comparison whose time does not depend on the contents.</summary>
        [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
        private static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            int d = 0;
            for (int i = 0; i < a.Length; i++) d |= a[i] ^ b[i];
            return d == 0;
        }

        /// <summary>Big-endian bytes to a number that is never negative.</summary>
        private static BigInteger Number(byte[] b) => new BigInteger(Enumerable.Reverse(b).Concat(new byte[] { 0 }).ToArray());
        private static byte[] Bytes(BigInteger n)
        {
            var little = n.ToByteArray();
            var r = new byte[KeyBytes];
            for (int i = 0; i < little.Length && i < KeyBytes; i++) r[KeyBytes - 1 - i] = little[i];
            return r;
        }

        private static string Hex(byte[] b) => BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();

        private static byte[] Hex(string s, int bytes)
        {
            if (s == null || s.Length != bytes * 2) return null;
            var r = new byte[bytes];
            for (int i = 0; i < bytes; i++)
                if (!byte.TryParse(s.Substring(i * 2, 2), System.Globalization.NumberStyles.AllowHexSpecifier, null, out r[i])) return null;
            return r;
        }
    }
}
