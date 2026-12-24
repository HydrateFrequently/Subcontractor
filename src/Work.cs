using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CityMcp
{
    public sealed class ToolError : Exception
    {
        /// <summary>The rest of a list would fail in the same way, so do not go on with it.</summary>
        public readonly bool halt;
        public ToolError(string m, bool halt = false) : base(m) { this.halt = halt; }
    }

    /// <summary>
    /// Main-thread queue and cancellation. Every tool call carries a token that Stop and Disconnect cancel.
    /// Queued work checks it at the moment it runs, so nothing new starts after the player pressed the button.
    /// No game types, so it can be tested outside the game.
    /// </summary>
    public static class Work
    {
        private static readonly ConcurrentQueue<Action> s_Queue = new ConcurrentQueue<Action>();
        private static int s_Count;
        private static readonly AsyncLocal<CancellationToken> s_Token = new AsyncLocal<CancellationToken>();

        /// <summary>The token of the current tool call. It follows awaits, but not into queued main-thread work.</summary>
        public static CancellationToken Token { get => s_Token.Value; set => s_Token.Value = value; }

        private static readonly AsyncLocal<object> s_Here = new AsyncLocal<object>();
        [ThreadStatic] private static object t_Here;
        /// <summary>
        /// What the current call works for (a split build's job, Plans.Job), or null. It follows awaits and also into work queued here for the
        /// main thread, so that limits read there are the caller's, even when calls of several helpers are queued between each other.
        /// </summary>
        public static object Here { get => s_Here.Value ?? t_Here; set => s_Here.Value = value; }
        /// <summary>What the player has to finish before waiting work can go on, or null.</summary>
        public static volatile string Waiting;

        /// <summary>Where a long call is, in words, for the caller's progress and the chat window. heard is told of each change.</summary>
        public sealed class Teller { public volatile string text; public Action<string> heard; }
        private static readonly AsyncLocal<Teller> s_Tell = new AsyncLocal<Teller>();
        [ThreadStatic] private static Teller t_Tell;
        internal static Teller Tell { get => s_Tell.Value ?? t_Tell; set => s_Tell.Value = value; }
        /// <summary>A tool says where it is ("Junction 3 of 7: X"). Works after awaits and in main-thread work. Costs nothing when nobody listens.</summary>
        public static void Progress(string text)
        {
            var t = Tell;
            if (t == null || t.text == text) return;
            t.text = text;
            t.heard?.Invoke(text);
        }

        public static bool Any => Volatile.Read(ref s_Count) != 0;
        public static ToolError Stopped => new ToolError("Stopped by the player.", true);
        public static void Check() { if (Token.IsCancellationRequested) throw Stopped; }

        /// <summary>Queues f for the main thread. always: also run when stopped, only for putting things back.</summary>
        public static Task<T> Run<T>(Func<T> f, bool always = false)
        {
            var token = always ? default : Token;
            var here = Here; var tell = Tell;
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            s_Queue.Enqueue(() =>
            {
                var was = t_Here; var told = t_Tell;
                t_Here = here; t_Tell = tell;
                try { if (token.IsCancellationRequested) throw Stopped; tcs.TrySetResult(f()); }
                catch (Exception e) { tcs.TrySetException(e); }
                finally { t_Here = was; t_Tell = told; }
            });
            Interlocked.Increment(ref s_Count);
            return tcs.Task;
        }

        /// <summary>Main thread: runs queued work until the budget is used. Returns the number of jobs.</summary>
        public static int Step(double budgetMs, Stopwatch watch)
        {
            int n = 0;
            while (s_Queue.TryDequeue(out var job))
            {
                Interlocked.Decrement(ref s_Count);
                job();
                n++;
                if (watch.Elapsed.TotalMilliseconds >= budgetMs) break;
            }
            return n;
        }
    }

    /// <summary>Strict reading of JSON from outside.</summary>
    public static class Json
    {
        public static JObject Parse(string s)
        {
            using (var r = new JsonTextReader(new StringReader(s)) { MaxDepth = 32, DateParseHandling = DateParseHandling.None })
            {
                var o = JObject.Load(r);
                if (r.Read()) throw new JsonReaderException("text after the object");
                return o;
            }
        }

        /// <summary>The value when it is a string, else null.</summary>
        public static string Str(JToken t) => t != null && t.Type == JTokenType.String ? (string)t : null;
    }

    /// <summary>Warnings that a stranger can cause: at most one per 10 seconds, so the log cannot be flooded.</summary>
    public static class Quiet
    {
        private static readonly Stopwatch s_Watch = Stopwatch.StartNew();
        private static long s_Next;
        public static void Warn(string m)
        {
            long now = s_Watch.ElapsedMilliseconds, next = Interlocked.Read(ref s_Next);
            if (now < next || Interlocked.CompareExchange(ref s_Next, now + 10000, next) != next) return;
            Mod.log.Warn(m);
        }
    }
}
