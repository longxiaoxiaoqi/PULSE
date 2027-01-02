using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Text;
using System.Drawing.Imaging;
using System.Windows.Forms;
using System.Threading;
using System.Diagnostics;

namespace Noun
{
    public class Tests
    {
        static int count = 0;
        static void Require(bool ok, string label)
        {
            if (!ok)
            {
                Console.Error.WriteLine("FAIL: " + label);
                throw new Exception(label);
            }
            count++;
        }

        static void Add(string file, long at, string type, string obj)
        {
            File.AppendAllText(file, "{\"timestamp\":\"" + Json.Local(at).ToUniversalTime().ToString("O") + "\",\"type\":\"" + type + "\",\"payload\":" + obj + "}\n", new UTF8Encoding(false));
        }

        static void QuotaTiming()
        {
            var data = new State();
            var timer = new QuotaSchedule();
            Require(timer.Start(0, 100, false, data), "initial query");
            Require(!timer.Start(29999, 129, true, data) && timer.Start(30000, 130, true, data), "active interval");
            Require(!timer.Start(329999, 429, false, data) && timer.Start(330000, 430, false, data), "idle interval");
            timer.Observe(new PointData { Finish = true, At = 400 }, 431);
            Require(!timer.Start(341000, 441, false, data), "ignore replayed finish");
            timer.Observe(new PointData { Finish = true, At = 441 }, 441);
            Require(timer.Start(341000, 441, false, data), "finish after activity stops");
            timer.Observe(new PointData { Finish = true, At = 442 }, 442);
            timer.Observe(new PointData { Finish = true, At = 443 }, 443);
            Require(!timer.Start(350999, 450, false, data) && timer.Start(351000, 451, false, data)
                && !timer.Start(361000, 461, false, data), "coalesce tasks while querying");
            timer.Refresh();
            Require(timer.Start(361001, 461, false, data), "resume");
            data.Five = new Window { Seen = 460, End = 462 };
            data.Week = new Window { Seen = 460, End = 490 };
            Require(timer.Start(362000, 462, false, data), "five-hour reset");
            Require(!timer.Start(376999, 476, false, data) && timer.Start(377000, 477, false, data), "one delayed reset retry");
            Require(timer.Start(390000, 490, false, data), "weekly reset");
            data.Week.End = 999;
            Require(!timer.Start(405000, 505, false, data), "fresh windows cancel retry");
            var retry = new QuotaSchedule();
            retry.Start(0, 100, false, new State());
            long ms = 20000;
            foreach (int delay in new[] { 5000, 10000, 20000, 40000, 60000, 60000 })
            {
                retry.Failed(ms);
                ms += delay;
                Require(!retry.Start(ms-1, 100, false, new State()) && retry.Start(ms, 100, false, new State()),
                    "bounded retry delay measured from completion");
            }
            retry.Succeeded();
            Require(!retry.Start(ms+60000, 100, false, new State()), "successful sync restores idle schedule");
            retry.Failed(ms+60000);
            Require(retry.Start(ms+65000, 100, false, new State()), "success resets failure backoff");
            retry.Failed(ms+65000);
            retry.Refresh();
            Require(retry.Start(ms+65001, 100, false, new State()), "manual refresh bypasses retry delay");
            var engine = new Engine(new Preferences { English = true }, true) { Ready = true };
            long n = Json.Now;
            engine.Data.Five = new Window { Seen = n - 301, End = n + 600, Official = true };
            engine.Data.Week = new Window { Seen = n, End = n + 600 };
            var painter = new Painter(engine);
            Require(painter.Source() == "5H Account " + Json.Local(n - 301).ToString("HH:mm") + "*"
                && painter.Source(true) == "7D Local " + Json.Local(n).ToString("HH:mm"), "independent source timestamps");
            engine.Data.Week.End = n;
            Require(painter.Source(true) == "7D Pending sync", "weekly pending");
        }

        static void TestData(string dir)
        {
            var p = new Preferences
            {
                Home = dir,
                Custom = 100,
                Pricing = 2
            };
            var e = new Engine(p, true);
            long n = Json.Now;
            var sessions = Directory.CreateDirectory(Path.Combine(dir, "sessions")).FullName;
            string file = Path.Combine(sessions, "1.jsonl");
            Add(file, n - 3, "turn_context", "{\"model\":\"gpt-6.3-astra\"}");
            Add(file, n - 2, "event_msg", "{\"type\":\"task_started\",\"turn_id\":\"abc\"}");
            string modern = "{\"response_id\":\"one\",\"usage\":{\"total_tokens\":1100,\"input_tokens\":1000,\"cached_input_tokens\":500,\"output_tokens\":100}}";
            string pair = "{\"type\":\"token_count\",\"info\":{\"total_token_usage\":{\"total_tokens\":1100},\"last_token_usage\":{\"total_tokens\":1100}},\"rate_limits\":{\"limit_id\":\"codex\",\"primary\":{\"window_minutes\":300,\"used_percent\":35,\"resets_at\":" + (n + 2400) + "},\"secondary\":{\"window_minutes\":10080,\"used_percent\":52,\"resets_at\":" + (n + 86400) + "}}}";
            Add(file, n - 1, "token_usage_record", modern);
            Add(file, n - 1, "event_msg", pair);
            Add(file, n - 1, "token_usage_record", modern);
            Add(file, n, "event_msg", "{\"type\":\"task_complete\"}");
            var reader = new LogReader(dir);
            foreach (var row in reader.Poll())
                e.Accept(row, true);
            Require(e.Total == 1100 && reader.Poll().Count == 0, "no duplicate usage");
            var stamp = Json.Local(n - 1).Date;
            var usageDay = e.CacheBetween(stamp, stamp);
            Require(usageDay.Input == 1000 && usageDay.Hits == 500 && e.LastCache.Fraction == .5, "deduplicated cache input");
            var checkCache = new Engine(p, true);
            checkCache.Accept(new PointData { At=n, Tokens=100, Input=100, Cached=0 }, false);
            checkCache.Accept(new PointData { At=n-86400, Tokens=900, Input=900, Cached=900 }, false);
            var from = Json.Local(n-86400).Date;
            var to = Json.Local(n).Date;
            Require(checkCache.LastCache.Input == 100 && checkCache.LastCache.Fraction == 0, "late history preserves actual zero");
            Require(checkCache.CacheBetween(from,to).Fraction == .9, "weighted cache across days");
            checkCache.Accept(new PointData { At=n, Tokens=80, Input=80 }, true);
            Require(checkCache.LastCache.Input == 0 && checkCache.CacheBetween(from,to).Partial, "missing cache is unknown");
            checkCache.Accept(new PointData { At=n, Tokens=80, Input=80, Cached=81 }, true);
            Require(checkCache.CacheBetween(from,to).Input == 1000, "invalid cache excluded");
            var jobs = new Engine(new Preferences(), true);
            jobs.Accept(new PointData { At=n, Task="a", Tokens=900, Input=900, Cached=900, USD=.1 }, true);
            jobs.Accept(new PointData { At=n, Task="b", Tokens=500, Input=500 }, true);
            jobs.Accept(new PointData { At=n, Task="a", Tokens=100, Input=100, Cached=0 }, true);
            jobs.Accept(new PointData { At=n, Task="a", Finish=true }, true);
            using (var receipt = new Painter(jobs))
            {
                Require(jobs.LastTaskCache.Fraction == .9 && jobs.LastCache.Fraction == 0, "task cache weighted separately from latest");
                Require(receipt.TaskReceipt(n).Contains(jobs.LastTaskCache.Rate) && receipt.TaskReceipt(n).Contains("−"), "price and task hit together");
                Require(receipt.TaskReceipt(n+3) != null && receipt.TaskReceipt(n+4) == null, "task toast duration");
                jobs.P.NoToast = true;
                Require(receipt.TaskReceipt(n) == null, "suppress task toast");
                jobs.P.NoToast = false;
                jobs.Accept(new PointData { At=n, Task="b", Finish=true }, true);
                Require(jobs.LastTaskCache.Partial && !receipt.TaskReceipt(n).Contains("%"), "no stale hit on incomplete task");
                jobs.Accept(new PointData { At=n, Task="b", Tokens=10, Input=10, Cached=0, Unknown=true }, true);
                jobs.Accept(new PointData { At=n, Task="b", Finish=true }, true);
                Require(receipt.TaskReceipt(n).Contains("%") && !receipt.TaskReceipt(n).Contains("−"), "zero hit even without price");
                jobs.Accept(new PointData { At=n, Task="c", Tokens=10, Input=10, Cached=8, USD=.2 }, true);
                jobs.Accept(new PointData { At=n, Task="c", Finish=true, Aborted=true }, true);
                Require(!receipt.TaskReceipt(n).Contains("%"), "aborted task keeps cost only");
            }
            Require(!e.Active && e.TaskSize == 1100, "turn completion");
            Require(Math.Abs(e.LastTask - .0574) < .0001, "cached subset pricing");
            Require(e.Money(n) == 65 && e.Data.Week.Left == 48, "quota windows");
            Require(e.Alert(n) == 1 && e.Alert(n + 700) == 2 && e.Alert(n + 1900) == 3, "thresholds");
            Require(e.Alert(n + 2401) == 0 && e.Money(n + 2400) == null, "no phantom reset");
            string old = Path.Combine(sessions, "2.jsonl");
            Add(old, n, "event_msg", pair);
            Add(old, n, "event_msg", pair);
            Require(reader.Poll().Sum(row => row.Tokens) == 1100, "legacy cumulative dedupe");
            File.AppendAllText(file, "{\"timestamp\":\"" + Json.Local(n).ToUniversalTime().ToString("O") + "\",\"type\":\"token_usage_record\",\"payload\":");
            Require(reader.Poll().Count == 0, "incomplete record");
            File.AppendAllText(file, modern.Replace("one", "two") + "}\n");
            Require(reader.Poll().Sum(row => row.Tokens) == 1100, "resume partial");
            var noRoots = Array.Empty<string>();
            var packageDir = Path.Combine(dir, "package");
            var resources = Directory.CreateDirectory(Path.Combine(packageDir, "app", "resources")).FullName;
            var packagedExe = Path.Combine(resources, "codex.exe");
            Require(Rpc.FindExecutable(noRoots, () => new[] { packageDir }) == null, "missing packaged CLI");
            Require(Rpc.FindExecutable(noRoots, () => throw new UnauthorizedAccessException()) == null, "package lookup failure allows retry");
            File.WriteAllText(packagedExe, "");
            Require(Rpc.FindExecutable(noRoots, () => new[] { dir, packageDir }) == packagedExe, "cold start without desktop or PATH");
            var priorExe = Path.Combine(dir, "codex.exe");
            File.WriteAllText(priorExe, "");
            Require(Rpc.FindExecutable(new[] { dir }, () => new[] { packageDir }) == priorExe, "existing CLI keeps priority");
            var data = Rpc.Decode(Json.Read("{\"result\":{\"rateLimitsByLimitId\":{\"codex\":{\"primary\":{\"windowDurationMins\":10080,\"usedPercent\":10,\"resetsAt\":2000000000},\"secondary\":{\"windowDurationMins\":300,\"usedPercent\":6,\"resetsAt\":2000000010}}}}}"));
            Require(data.Short.Used == 6 && data.Long.Used == 10, "bucket by duration");
            Require(Rpc.Decode(Json.Read("{\"result\":{\"rateLimits\":{\"primary\":{\"windowDurationMins\":15,\"usedPercent\":10,\"resetsAt\":2000000000}}}}")) == null, "ignore other durations");
            data.At = n + 2500;
            data.Short.Seen = data.At;
            e.Accept(data, true);
            e.Accept(data, true);
            Require(e.Data.Closed.Count == 1 && e.Data.Closed.First().Value[1] == 65, "close once");
            p.Pricing = 0;
            Require(e.Capacity == null, "uncalibrated");
            e.Accept(new PointData { At = n + 2502, USD = .5, Tokens = 2000, Short = new Window { Seen = n + 2502, End = data.Short.End, Used = 11 } }, false);
            Require(e.Capacity == 70, "calibration");
            var saved = Path.Combine(dir, "test.json");
            Json.Save(saved, e.Data);
            Json.Save(saved, e.Data);
            Require(Json.Load<State>(saved).Closed.Count == 1, "save/load");
        }

        // A separate test process serves the same newline-delimited protocol over stdin/stdout.
        static void ResponsePricing(string dir)
        {
            string home = Path.Combine(dir, "pricing");
            string file = Path.Combine(Directory.CreateDirectory(Path.Combine(home, "sessions")).FullName, "turn.jsonl");
            var p = new Preferences { Home = home, Fx = 7 };
            var engine = new Engine(p, true);
            long now = Json.Now;
            engine.Data.Five = new Window { Seen = now - 10, End = now + 3600 };
            engine.Data.Samples.Add(12.5);
            var reader = new LogReader(home);
            const string usage = "{\"input_tokens\":1000,\"cached_input_tokens\":500,\"output_tokens\":100,\"total_tokens\":1100}";
            const string pair = "{\"type\":\"token_count\",\"info\":{\"total_token_usage\":{\"total_tokens\":1100},\"last_token_usage\":" + usage + "}}";
            const string response = "{\"response_id\":\"first\",\"model\":\"gpt-6.3-astra\",\"usage\":" + usage + "}";
            foreach (var scenario in new[] { "reverse","split","missing","empty","zero","legacy","distinct","turn","later","different-id","same-id" })
            {
                var folder = Path.Combine(dir, "mixed-"+scenario);
                var path = Path.Combine(Directory.CreateDirectory(Path.Combine(folder,"sessions")).FullName,"log.jsonl");
                var log = new LogReader(folder);
                var m = new Engine(new Preferences { Home=folder },true) { Ready=true };
                void Read() { foreach (var row in log.Poll()) m.Accept(row,true); }
                Add(path,now-11,"turn_context",scenario=="reverse" ? "{\"model\":\"gpt-6.1-sol\"}" : "{\"model\":\"gpt-6.3-astra\"}");
                if (scenario=="missing" || scenario=="legacy") Add(path,now,"token_usage_record","{\"response_id\":\"first\"}");
                if (scenario=="empty") Add(path,now,"token_usage_record","{\"response_id\":\"first\",\"usage\":{}}");
                if (scenario=="zero") Add(path,now,"token_usage_record","{\"response_id\":\"first\",\"usage\":{\"total_tokens\":0}}");
                bool counter = scenario!="missing" && scenario!="empty" && scenario!="zero";
                string id = scenario=="different-id" ? "\"response_id\":\"other\"," :
                    scenario=="same-id" ? "\"response_id\":\"first\"," : "";
                if (counter) Add(path,scenario=="later" || scenario=="same-id" ? now-10 : now,"event_msg",
                    pair.Insert(1,id+"\"rate_limits\":{\"primary\":{\"window_minutes\":300,\"used_percent\":35,\"resets_at\":"+(now+3600)+"}},"));
                if (scenario=="split") Read();
                if (scenario=="turn") Add(path,now,"event_msg","{\"type\":\"task_started\",\"turn_id\":\"next\"}");
                if (scenario!="legacy")
                {
                    Add(path,now,"token_usage_record",response);
                    Add(path,now,"token_usage_record",response);
                    if (scenario=="distinct") Add(path,now,"token_usage_record",response.Replace("first","second"));
                }
                Read();
                long expected = scenario=="distinct" || scenario=="turn" || scenario=="later" || scenario=="different-id" ? 2200 : 1100;
                Require(m.Total==expected && log.Poll().Count==0 && log.Errors==0,scenario+" token dedup");
                Require(Math.Abs(m.Hours.Keys.Select(h=>h.Date).Distinct().Sum(day=>m.TokenValue(day).Value)-.0574*expected/1100)<1e-8,scenario+" value");
                if (counter) Require(m.Data.Five.Used==35,scenario+" quota retained");
                Require(new LogReader(folder).Poll().Sum(r=>r.Tokens)==expected,scenario+" replay");
            }
            Add(file, now - 5, "turn_context", "{\"model\":\"gpt-6.1-sol\"}");
            Add(file, now - 5, "event_msg", "{\"type\":\"task_started\",\"turn_id\":\"a\"}");
            Add(file, now - 4, "token_usage_record", response);
            Add(file, now - 4, "event_msg", pair);
            Add(file, now - 4, "token_usage_record", response);
            Add(file, now - 4, "event_msg", "{\"type\":\"task_complete\"}");
            foreach (var row in reader.Poll())
                engine.Accept(row, true);
            Require(engine.Model == "gpt-6.3-astra", "response model overrides context");
            Require(engine.Total == 1100 && reader.Poll().Count == 0, "response and paired counter counted once");
            Require(Math.Abs(engine.LastTask - .0574) < 1e-9, "response task price in CNY");
            Require(Math.Abs(engine.Data.RunningUsd - .0082) < 1e-9 && Math.Abs(engine.Data.PaidSince - .0082) < 1e-9, "response calibration and prediction");

            Add(file, now - 3, "token_usage_record", "{\"response_id\":\"second\",\"usage\":" + usage + "}");
            Add(file, now - 2, "token_usage_record", "{\"response_id\":\"third\",\"model\":\"  \",\"usage\":" + usage + "}");
            var fallback = reader.Poll();
            Require(fallback.Count == 2 && fallback.All(r => r.Model == "gpt-6.1-sol" && Math.Abs(r.USD - .00205) < 1e-9), "missing and blank models retain context");
            foreach (var row in fallback)
                engine.Accept(row, true);
            Add(file, now - 1, "event_msg", "{\"type\":\"task_started\",\"turn_id\":\"b\"}");
            Add(file, now - 1, "token_usage_record", "{\"response_id\":\"fourth\",\"model\":\"future-model\",\"usage\":" + usage + "}");
            Add(file, now, "event_msg", "{\"type\":\"task_complete\"}");
            foreach (var row in reader.Poll())
                engine.Accept(row, true);
            Require(engine.Total == 4400 && engine.UnknownCount == 1 && engine.Model == "future-model", "unknown response keeps name and tokens");
            Require(engine.LastTask == -1 && Math.Abs(engine.Data.RunningUsd - .0123) < 1e-9, "unknown response has no price");

            Json.Save(engine.Ledger, engine.Data);
            var restart = new Engine(p);
            foreach (var row in new LogReader(home).Poll())
                restart.Accept(row, false);
            Require(restart.Total == 4400 && restart.UnknownCount == 1 && Math.Abs(restart.Data.RunningUsd - .0123) < 1e-9, "restart rebuilds tokens without rebilling");
            Require(restart.Data.Samples.SequenceEqual(new[] { 12.5 }), "saved calibration unchanged");

            string legacy = Path.Combine(home, "sessions", "legacy.jsonl");
            Add(legacy, now, "turn_context", "{\"model\":\"gpt-6.1-sol\"}");
            Add(legacy, now, "event_msg", pair);
            var old = reader.Poll().Single();
            Require(old.Model == "gpt-6.1-sol" && Math.Abs(old.USD - .00205) < 1e-9, "legacy counter uses context");
        }

        static void Serve()
        {
            if (Json.Read(Console.ReadLine()).Str("method") != "initialize")
                return;
            Console.WriteLine("{\"id\":1,\"result\":{}}");
            if (Json.Read(Console.ReadLine()).Str("method") != "initialized")
                return;
            string mode = Path.GetFileName(Environment.GetEnvironmentVariable("CODEX_HOME"));
            void Identity(int id, string email)
            {
                var read = Json.Read(Console.ReadLine());
                if (read.Str("method") != "account/read" || read.Obj("params").Str("refreshToken") != "False") return;
                Console.WriteLine(new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(new {
                    id, result = new { account = new { type = "chatgpt", email, planType = "plus", workspaceName = "example" } }
                }));
            }
            Console.WriteLine(@"{""method"":""account/updated"",""params"":{}}");
            Identity(4, mode == "missing" ? null : "a@example.test");
            if (Json.Read(Console.ReadLine()).Str("method") != "account/rateLimits/read") return;
            if (mode == "timeout")
            {
                Thread.Sleep(6000);
                return;
            }

            if (mode == "error")
            {
                Console.WriteLine("{\"id\":2,\"error\":{\"code\":401}}");
                return;
            }

            Console.WriteLine("{\"id\":2,\"result\":{\"rateLimits\":{\"primary\":{\"windowDurationMins\":300,\"usedPercent\":43,\"resetsAt\":2000000000}}}}");
            if (mode == "missing") return;
            Identity(5, mode == "switch" ? "b@example.test" : "a@example.test");
            string line = Console.ReadLine();
            if (line == null || Json.Read(line).Str("method") != "account/usage/read")
                return;
            if (mode == "legacy")
            {
                Console.WriteLine("{\"id\":3,\"error\":{\"code\":-32601}}");
                return;
            }
            if (mode == "slow-days") { Thread.Sleep(6000); return; }

            Console.WriteLine("{\"id\":3,\"result\":{\"dailyUsageBuckets\":[{\"startDate\":\"2026-12-12\",\"tokens\":303},{\"startDate\":\"not-a-date\",\"tokens\":100}]}}");
            Identity(6, mode == "switch-days" ? "b@example.test" : "a@example.test");
        }

        // DrawToBitmap alone skips the finite update clip used by a real buffered WM_PAINT.
        sealed class CardPaintProbe : Control
        {
            internal void CheckCaption(RadioButton card)
            {
                using (var bmp = new Bitmap(card.Width, card.Height))
                using (var g = Graphics.FromImage(bmp))
                using (var args = new PaintEventArgs(g, card.ClientRectangle))
                {
                    g.SetClip(card.ClientRectangle);
                    InvokePaint(card, args);
                    int bottom = 0;
                    for (int y = card.Height * 2 / 3; y < card.Height * 9 / 10; y++)
                        for (int x = card.Width / 5; x < card.Width * 4 / 5; x++)
                            if (bmp.GetPixel(x, y).G < 165) bottom = y;
                    Require(bottom > card.Height * .81, "card caption lower half visible: " + card.Text);
                }
            }
        }

        static void AnimationTests()
        {
            var hover = new HoverMotion();
            Require(hover.Step(0,1,1000,false) == 0, "hover begins without an idle-time jump");
            float half = hover.Step(0,1,1150,false);
            Require(half == .5f && hover.Step(half,0,1150,false) == half, "hover reverses at current size");
            Require(hover.Step(half,0,1160,false) > .48f && hover.Step(half,0,1400,false) == 0,
                "hover reversal eases into exact resting size");
            Require(hover.Step(0,1,1500,true) == 1, "disabled hover growth is instant");
            var motion = new QuotaMotion();
            motion.Step(.8, 0);
            motion.Step(.4, 100);
            motion.Step(.4, 485);
            Require(Math.Abs(motion.Value - .6) < .00001, "elapsed-time quota midpoint");
            motion.Step(.2, 485);
            Require(Math.Abs(motion.Value - .6) < .00001 && !motion.Step(.2, 1255) && motion.Value == .2,
                "continuous quota retarget and exact endpoint");
            motion.Step(-1, 1300);
            Require(motion.Value == -1, "invalid observation clears interpolation");
            motion.Step(.7, 1400);
            Require(motion.Value == .7, "first observation after gap has no fictitious starting value");
            Bitmap buffer = null;
            try
            {
                var first = Win.Surface(ref buffer, new Size(292,24));
                first.SetPixel(0,23,Color.Red);
                using (var painter = new Painter(new Engine(new Preferences { DisableRpc=true }, true)))
                {
                    painter.Width = 292;
                    painter.Height = 24;
                    Require(painter.Frame(1, Win.Surface(ref buffer, first.Size)) == first && first.GetPixel(0,23).A == 0,
                        "reused window surface clears pixels outside glass");
                }
                Require(Win.Surface(ref buffer, new Size(210,7)) != first, "surface follows window dimensions");
            }
            finally { buffer?.Dispose(); }
        }

        static void WelcomeTests(string dir)
        {
            var p = new Preferences();
            p.Places["screen"] = new[]{-12,5};
            Json.Save(Preferences.FileName,p);
            Require(!Welcome.Completed, "first start without welcome marker");
            foreach (bool en in new[]{false,true})
            using (var welcome = new Welcome(new Preferences { English=en }))
            {
                using (var frame = welcome.Frame(1,-1,out var origin))
                {
                    frame.Save(Path.Combine(dir,en?"welcome-en.png":"welcome-zh.png"));
                    Require(frame.Width > 300 && frame.Height > 180, "welcome fits display");
                }
                welcome.Destination = new Rectangle(-920,0,292,24);
                using (var end = welcome.Frame(2,1.21,out var dest))
                    Require(dest == welcome.Destination.Location && end.Size == welcome.Destination.Size, "welcome flight target");
            }
            Require(!Welcome.Completed, "dismissing guide does not acknowledge it");
            Welcome.Complete();
            Require(Welcome.Completed && Json.Load<Preferences>(Preferences.FileName).Places["screen"][0] == -12, "welcome completion independent of existing preferences");
        }

        static void Protocol(string dir)
        {
            string exe = Process.GetCurrentProcess().MainModule.FileName;
            PointData Query(string mode, bool days = true) => Rpc.Query(exe, Path.Combine(dir, mode), days, mode == "timeout" ? 500 : 4000).GetAwaiter().GetResult();
            var ok = Query("normal");
            Require(ok?.Short?.Left == 57 && ok.Short.Official, "account read");
            Require(ok.AccountKey.Length == 64 && Query("switch") == null, "reject mid-query account change");
            Require(Query("missing").AccountKey == "", "unidentified quota has no ledger");
            Require(ok.Days.Count == 1 && ok.Days[new DateTime(2026, 12, 12)] == 303, "daily report");
            Require(Query("legacy")?.Short?.Left == 57, "unsupported daily report");
            Require(Query("switch-days") == null, "discard daily totals after account switch");
            string early = "";
            PointData published = null;
            var stalled = Rpc.Query(exe, Path.Combine(dir, "slow-days"), true, 1500,
                key => early = key, row => published = row);
            Require(SpinWait.SpinUntil(() => Volatile.Read(ref published) != null, 1200) && !stalled.IsCompleted &&
                early == ok.AccountKey && published.AccountKey == early, "identity and verified quota precede stalled daily totals");
            Require(stalled.GetAwaiter().GetResult()?.Short?.Left == 57, "daily timeout keeps verified quota");
            published = null;
            Require(Rpc.Query(exe, Path.Combine(dir, "switch"), true, 4000, null,
                row => published = row).GetAwaiter().GetResult() == null && published == null, "no early publish across identities");
            Require(Query("normal", false).Days == null, "daily report opt-in");
            Require(Query("error") == null, "unauthenticated");
            var clock = Stopwatch.StartNew();
            Require(Query("timeout") == null && clock.ElapsedMilliseconds < 3500, "timeout");
        }

        static void ExhaustionEvents()
        {
            var cue = new ExhaustionCue();
            string mode = "Drop";
            var state = new State();
            long now = Json.Now, end = now + 3600;
            void Feed(double used, bool live = true, int age = 0)
            {
                var w = new Window { Seen = now - age, End = end, Used = used };
                var row = new PointData { At = w.Seen };
                if (state.WeeklyOnly) row.Long = state.Week = w;
                else row.Short = state.Five = w;
                cue.Observe(row, state, live, now, 100, mode);
            }
            Feed(100);
            Require(!cue.Active, "initial zero is silent");
            state.Plan = "plus";
            Feed(99);
            Feed(100);
            Require(!cue.Active, "initial zero cannot replay after correction");
            end++;
            state.Plan = "";
            Feed(98);
            state.Plan = "plus";
            Feed(100);
            Require(cue.Active, "plan resolved at zero still triggers within the same period");
            end++;
            Feed(97);
            state.Plan = "pro";
            Feed(100);
            Require(!cue.Active, "real plan change does not trigger across plans");
            Feed(90, false);
            Feed(100, false);
            Require(!cue.Active, "history is silent");
            end++;
            Feed(99.99);
            cue.Observe(new PointData { At = now, Short = new Window { Used = 100 } }, state, true, now, 0, mode);
            Require(!cue.Active, "rounded zero and unaccepted rows are silent");
            Feed(100);
            Require(cue.Active && cue.Kind == CueKind.Drop, "live short-window exhaustion starts drop");
            Feed(100);
            Require(cue.Active, "duplicate does not interrupt cue");
            cue.Advance(now, 100 + CueArt.Duration(cue.Kind));
            Require(!cue.Active, "cue expires by elapsed time");
            Feed(97);
            Feed(100);
            Require(!cue.Active, "same-window correction cannot replay cue");
            end++;
            Feed(100);
            Require(!cue.Active, "new window starts silently");
            Feed(92);
            state.WeeklyOnly = true;
            Feed(100);
            Require(!cue.Active, "no cross-period exhaustion");
            end++;
            Feed(98);
            Feed(100, true, 20);
            Require(!cue.Active, "late observation is silent");
            mode = "Tired";
            end++;
            Feed(98);
            Feed(100);
            Require(cue.Active && cue.Kind == CueKind.Tired, "weekly-only exhaustion starts second cue");
            cue.Reset();
            state = new State { WeeklyOnly = true };
            end--;
            Feed(100);
            Require(!cue.Active, "switch cancels and resets baseline");
            mode = "Heartbeat";
            end++;
            Feed(70);
            Feed(100);
            Require(cue.Active && cue.Kind == CueKind.Heartbeat, "third cue on independent account");
            cue.Advance(end, 101);
            Require(!cue.Active, "reset deadline stops cue");
            end = now;
            Feed(98);
            Feed(100);
            Require(!cue.Active, "expired observation is silent");
            for (int i=0; i<CueArt.Sequence.Length; i++)
            {
                mode = CueArt.Sequence[i].ToString();
                end = now + 5000 + i;
                Feed(90);
                Feed(100);
                Require(cue.Active && cue.Kind == CueArt.Sequence[i], "locked animation");
                cue.Advance(now,100+CueArt.Duration(cue.Kind));
                Require(!cue.Active,"individual cue duration");
            }
            mode = CuePicker.Off;
            end++;
            Feed(90); Feed(100);
            Require(!cue.Active, "off suppresses automatic animation");
            cue.Preview(CueKind.Ghost, 101);
            Feed(100);
            Require(cue.Previewing && cue.Kind == CueKind.Ghost, "manual preview independent of off");
            cue.Cancel();
            mode = CuePicker.RandomMode;
            Feed(90); Feed(100);
            Require(!cue.Active,"enabling cannot replay old exhaustion");
            end++;
            Feed(90);
            cue.Preview(null, 100);
            Feed(92);
            Require(cue.Previewing, "sync does not cancel preview");
            Feed(100);
            Require(cue.Active && !cue.Previewing,"live exhaustion takes precedence");
            mode = "Drop";
            end++;
            Feed(93); Feed(100);
            Require(cue.Layout(true,false,now,100)==0,"exhaustion starts at strip size");
            Require(cue.Layout(true,false,now,220)==.5f,"half-open compact frame");
            Require(cue.Layout(true,false,now,340)==1 && cue.Active,"full size before playback");
            Require(cue.Layout(true,false,now,2839)==1 && cue.Active,"opening does not shorten animation");
            Require(cue.Layout(true,false,now,2840)==1 && !cue.Active,"close only after full playback");
            Require(cue.Layout(true,false,now,2945)==.5f && cue.Layout(true,false,now,3050)==0,"return to strip");
            Feed(100);
            Require(!cue.Active,"same observation cannot reopen strip");
            cue.Preview(CueKind.Fish,100);
            Require(cue.Layout(true,true,now,100)==1,"disabled growth still plays");
            cue.Cancel();
            Require(cue.Layout(true,true,now,110)==0,"instant return on cancellation");
            cue.Preview(CueKind.Ghost,100);
            cue.Layout(true,false,now,100);
            Require(cue.Layout(false,false,now,200)==1 && cue.Active,"leave fullscreen during opening");
            Require(cue.Layout(false,false,now,3400)==0 && !cue.Active,"normal layout after leaving fullscreen");
            end++;
            Feed(87); Feed(100);
            cue.Layout(true,false,now,100);
            cue.Layout(true,false,now,160);
            cue.Layout(true,false,end,190);
            Require(!cue.Active && cue.Layout(true,false,end,420)==0,"deadline during expansion cancels and returns");
            var picker = new CuePicker(new Random(43));
            Require(new Preferences().AnimationMode()=="Random" &&
                new Preferences { NoParticles=true }.AnimationMode()=="Random", "random cues independent of particle preference");
            var picks = Enumerable.Range(0,10000).Select(i => picker.Pick("Random")).ToArray();
            Require(!picks.Zip(picks.Skip(1),(a,b)=>a==b).Any(v=>v), "random never repeats");
            Require(picks.Distinct().Count()==10 && CuePicker.Mode("invalid")=="Random","random reaches every animation");
            Require(Enumerable.Range(0,100).GroupBy(CuePicker.Group).Select(g=>g.Count()).SequenceEqual(new[]{50,30,17,3}), "ticket weights");
            foreach (bool english in new[]{false,true})
            {
                var prefs = new Preferences { English=english };
                CueKind? choice = null;
                using (var root = CueMenu.Create(prefs,m=>prefs.CueMode=m,k=>choice=k,()=>true))
                {
                    var items = root.DropDownItems;
                    Require(((ToolStripMenuItem)items["Random"]).Checked,"random default");
                    var locked = (ToolStripMenuItem)items["Fixed"];
                    var preview = (ToolStripMenuItem)items["Preview"];
                    foreach(var kind in CuePicker.Order)
                    {
                        locked.DropDownItems[kind.ToString()].PerformClick();
                        Require(prefs.CueMode==kind.ToString() && locked.Checked,"lock menu");
                        items["Off"].PerformClick();
                        preview.DropDownItems[kind.ToString()].PerformClick();
                        Require(choice==kind && prefs.CueMode=="Off" && !locked.Checked,"preview keeps off");
                    }
                    items["Random"].PerformClick();
                    Require(prefs.CueMode=="Random", "restore random mode");
                }
            }
            foreach (CueKind kind in Enum.GetValues(typeof(CueKind)))
            {
                foreach (float scale in new[] { 1f, 950f/780f, 1.25f, 1.5f })
                using (var frame = new Bitmap((int)(292*scale), (int)(110*scale)))
                using (var g = Graphics.FromImage(frame))
                {
                    Draw.Setup(g);
                    g.ScaleTransform(scale, scale);
                    for (int k = 0; k <= 101; k++)
                    {
                        // First sub-frame after the closing eyelid starts moving.
                        float t = k == 0 ? .13001f : (k-1) / 100f;
                        g.Clear(Color.Transparent);
                        var clip = g.Save();
                        g.SetClip(new RectangleF(0,0,292,24));
                        CueArt.Inside(g, kind, t, 292, 24, "02:36:15");
                        g.Restore(clip);
                        var saved = g.Save();
                        g.TranslateTransform(146,24);
                        CueArt.Outside(g, kind, t);
                        g.Restore(saved);
                        if (k == 41)
                        {
                            bool below = Enumerable.Range(25, 80).Any(y =>
                                Enumerable.Range(78,136).Any(x => frame.GetPixel((int)(x*scale), (int)(y*scale)).A > 0));
                            Require(below == CueArt.Extends(kind), "correct overlay for " + kind);
                            Require(frame.GetPixel((int)(146*scale), (int)(22*scale)).A > 0, "visible cue inside");
                        }
                    }
                    Require(frame.GetPixel((int)(146*scale), (int)(12*scale)).A == 0, "cue clears at end");
                }
            }
        }

        static void StripEvents()
        {
            long now = Json.Now, end = now + 3600;
            var motion = new StripActivity();
            void Observe(double used, long ms, bool live = true, int age = 0)
            {
                var item = new PointData { At = now - age, Short = new Window { Used = used, Seen = now - age, End = end } };
                motion.Observe(item, item.Short, live, now, ms);
            }
            Observe(10, 0, false);
            Observe(12, 1, false);
            Observe(12, 2);
            Require(motion.Debit(2) == 0, "history and unchanged sync stay quiet");
            Observe(13, 10);
            Require(motion.Debit(10) == 1 && motion.Debit(1360) == 0, "one quota pulse ends");
            Observe(11, 1400);
            Observe(13, 1410);
            Observe(14, 1420, true, 60);
            Require(motion.Debit(1420) == 0, "correction and stale replay stay quiet");
            Observe(15, 1430);
            Require(motion.Debit(1430) == 1, "new high triggers pulse");
            end += 18000;
            Observe(20, 1440);
            Require(motion.Debit(1440) == 0, "reset cancels old debit without retriggering");
            var local = new PointData { Tokens = 50, At = now };
            motion.Observe(local, null, false, now, 1500);
            Require(motion.LastTokenMs < 0, "local history stays quiet");
            motion.Observe(local, null, true, now, 1600);
            Require(motion.LastTokenMs == 1600 && motion.Debit(1600) == 0, "local activity distinct from quota");
        }

        static void BoundaryTests(string dir)
        {
            var p = new Preferences
            {
                Home = dir
            };
            var e = new Engine(p, true);
            long now = Json.Now;
            var w = e.Data.Five = new Window
            {
                Seen = now - 5,
                End = now + 3600,
                Used = 70
            };
            Require(e.Alert(now) == 0, "strict 30%");
            w.Used = 69;
            Require(e.Alert(now) == 1 && e.Alert(now - 1) == 0, "hour");
            w.Used = 85;
            Require(e.Alert(now + 1800) == 0, "strict 15%");
            w.Used = 84;
            Require(e.Alert(now + 1800) == 2, "half hour");
            w.Used = 95;
            Require(e.Alert(now + 3000) == 0, "strict 5%");
            w.Used = 94;
            Require(e.Alert(now + 3000) == 3, "10 minutes");
            using (var strip = new Painter(e) { Mini = true, Width = Painter.StripWidth, Height = Painter.StripHeight, BaseHeight = Painter.StripHeight, Level = .6 })
            {
                e.Data.Five = new Window { Seen = now, Used = 40 };
                Color Sample(int seconds)
                {
                    e.Data.Five.End = Json.Now + seconds;
                    using (var frame = strip.Frame(1)) return frame.GetPixel(40, 2);
                }
                var normal = Sample(4000);
                foreach (float factor in new[] { 1f, 1.25f, 1.5f })
                {
                    strip.Pop = strip.Debit = 0;
                    int x = (int)(105 * factor), y = (int)(3.5 * factor);
                    using (var idle = strip.Frame(factor))
                    {
                        Require(idle.Height == Math.Round(7 * factor) && idle.Width == Math.Round(210 * factor), "strip dimensions");
                        strip.Pop = .5f;
                        using (var local = strip.Frame(factor))
                            Require(local.GetPixel(x, y).B > idle.GetPixel(x, y).B + 60, "local token light");
                        strip.Debit = .82f;
                        using (var debit = strip.Frame(factor))
                            Require(debit.GetPixel((int)(21 * factor), y).G > idle.GetPixel((int)(21 * factor), y).G, "confirmed quota beat");
                        p.NoPulse = true;
                        using (var quiet = strip.Frame(factor))
                            Require(quiet.GetPixel(x, y) == idle.GetPixel(x, y), "strip respects disabled pulse");
                        p.NoPulse = false;
                    }
                }
                strip.Pop = strip.Debit = 0;
                var amber = Sample(3500);
                var orange = Sample(1200);
                var red = Sample(500);
                Require(normal.G > normal.R && amber.R > amber.G && amber.G > Sample(1900).G, "strip amber fade");
                Require(orange.R > orange.G && orange.G > orange.B + 20 && red.R > red.G + 50 && Math.Abs(red.G - red.B) < 20, "strip orange and red");
                p.NoBreath = true;
                Require(Sample(500).R > Sample(500).G + 100, "strip steady red");
                p.NoBreath = false;
                p.NoWarn = true;
                Require(Sample(500) == normal, "strip warnings disabled");
                p.NoWarn = false;
                e.Data.Five = w;
            }
            e.Data.Samples.Add(8);
            var use = new PointData
            {
                At = now - 1,
                Tokens = 500,
                USD = .1
            };
            e.Accept(use, true);
            e.Persist();
            var restored = new Engine(p);
            restored.Accept(use, false);
            Require(Math.Abs(restored.Data.PaidSince - .1) < .00001, "no double debit on restart");
            Require(Math.Abs(restored.Money(now).Value - 2.66) < .001, "interim value");
            p.Pricing = 1;
            Require(Math.Abs(e.Capacity.Value - p.Month / 144) < .0001, "amortization");
            p.Places["screen"] = new[]
            {
                -12,
                5
            };
            Json.Save(Preferences.FileName, p);
            Require(Json.Load<Preferences>(Preferences.FileName).Places["screen"][0] == -12, "saved placement");
            e.Accept(new PointData { At = now, Short = new Window { Seen = now, End = now + 3610, Used = 7 } }, true);
            Require(e.Data.Closed.Count == 0, "rescheduled deadline");
        }

        static void Calibration(string dir)
        {
            var p = new Preferences { Home = Path.Combine(dir, "calibration"), Fx = 1 };
            var e = new Engine(p, true);
            long now = Json.Now, end = now + 3600;
            void Observe(int t, int drift, int used)
            {
                var w = new Window { Seen = now + t, End = end + drift, Used = used };
                e.Accept(new PointData { At = w.Seen, Short = w }, true);
            }
            PointData Spend(int t, string model, double usd)
            {
                var row = new PointData { At = now + t, Tokens = 1, Model = model, USD = usd };
                e.Accept(row, true);
                return row;
            }

            File.WriteAllText(e.Ledger, "{\"Samples\":[10,20]}");
            e = new Engine(p);
            Require(e.Capacity == 15, "untagged ledger retains median");
            Observe(0, 0, 10);
            var first = Spend(0, "A", .75);
            e.Persist();
            e = new Engine(p);
            e.Accept(first, false);
            Require(e.Data.RunningUsd == .75 && e.Data.PaidSince == 0, "same second replay counted once without predebit");
            Observe(1, 128, 12);
            Observe(2, -3, 11);
            Spend(3, "B", .15);
            Observe(4, 300, 13);
            Require(e.Data.SampleModels.SequenceEqual(new[] { "", "", "A" }) &&
                Math.Abs(e.Data.Samples.Last() - 30) < 1e-8, "drift, rollback and largest spend across restart");
            Require(e.Capacity == 20, "recent weighted median");
            Spend(5, "A", .3);
            Require(Math.Abs(e.Capacity.Value - 30) < 1e-8, "matching model gets extra weight");
            Observe(6, 301, 16);
            Require(e.Data.Samples.Count == 3 && e.Data.RunningUsd == 0 && e.Data.ModelSpend.Count == 0,
                "drift bounded by first deadline");
            Observe(7, 301, 19);
            Require(e.Data.Baseline == 19 && e.Data.Samples.Count == 3, "no synthetic zero price sample");
            for (int i = 0; i < 26; i++)
            {
                Spend(8 + i * 2, i % 2 == 0 ? "A" : "B", .03 * (i + 1));
                Observe(9 + i * 2, 301, 22 + i * 3);
            }
            e.Persist();
            var saved = new Engine(p);
            Require(saved.Data.Samples.Count == 25 && saved.Data.SampleModels.Count == 25 &&
                saved.Data.Samples.First() == 2 && saved.Data.SampleModels.First() == "B", "paired history capped and saved");
            p.Pricing = 3;
            Require(Math.Abs(saved.Capacity.Value - 26) < 1e-8, "latest price mode unchanged");
        }

        static void AppearanceAndValue()
        {
            var screen = new Rectangle(-1920, 0, 1920, 1080);
            var rect = new Win.RECT { l = -1920, t = 0, r = 0, b = 1080 };
            Require(Win.CoversBounds(screen, rect, false), "borderless fullscreen collapses");
            rect.b -= 40;
            Require(!Win.CoversBounds(screen, rect, false), "ordinary window stays visible");
            Require(Win.CoversBounds(screen, rect, true), "maximized window collapses");
            var p = new Preferences { Fx = 7, TokenPrimary = true };
            var e = new Engine(p, true) { Ready = true };
            using (var glass = new Painter(e) { Width = 292, Height = 24 })
            {
                using (var compact = glass.Frame(1.25f))
                {
                    int alpha = compact.GetPixel(18, 4).A;
                    Require(alpha >= 62 && alpha <= 80, "compact glass E opacity");
                }
                glass.Width = 368;
                glass.Height = Painter.DetailHeight;
                glass.Hover = true;
                using (var details = glass.Frame(1.25f))
                {
                    int alpha = details.GetPixel(225, 52).A;
                    Require(alpha >= 81 && alpha <= 99, "expanded glass E opacity");
                }
            }
            long now = Json.Now;
            var day = Json.Local(now).Date;
            Require(!e.PrimaryValue(now).HasValue, "missing daily price");
            e.Accept(new PointData { At = now, Tokens = 1100, USD = .0082 }, false);
            e.Accept(new PointData { At = now, Tokens = 1100, USD = .00205 }, true);
            e.CloudDays[day] = 90000;
            Require(Math.Abs(e.PrimaryValue(now).Value - .07175) < 1e-8 && !e.Money(now).HasValue, "local token value independent of quota and cloud");
            Require(Draw.Money(p, 70) == "≈¥70.00", "Chinese yuan");
            p.English = true;
            Require(Draw.Money(p, 70) == "≈$10.00" && Draw.Money(p, null) == "≈$ —", "US dollars and missing price");
            Require(Draw.Money(p, 3.5, "−") == "−$0.50", "task receipt in dollars");
            p.Fx = 8;
            Require(Draw.Money(p, 80) == "≈$10.00" && Draw.Money(p, e.PrimaryValue(now)) == "≈$0.01", "saved exchange rate and daily USD");
            p.English = false;
            Require(Math.Abs(e.TokenValue(day).Value - .082) < 1e-8 && !e.TokenValue(day.AddDays(1)).HasValue, "date and currency");
            e.Accept(new PointData { At = now, Tokens = 10, Unknown = true }, true);
            Require(!e.PrimaryValue(now).HasValue && e.Unpriced(day), "no partial daily valuation");
            var a = new Painter(e);
            foreach (float scale in new[] { 1f, 1.25f, 1.5f })
            {
                float prev = 0;
                for (int i = 0; i <= 10; i++)
                {
                    float u = Painter.Ease(i / 10f);
                    a.Reveal = u;
                    a.Hover = u > .5f;
                    a.Width = 292 + 76 * u;
                    a.Height = 24 + (Painter.DetailHeight - 24) * u;
                    using (var frame = a.Frame(scale))
                        Require(u >= prev && u <= 1 && frame.GetPixel(frame.Width / 2, 4).A > 0, "continuous glass transition");
                    prev = u;
                }
            }
        }

        static void TodayTotals()
        {
            var p = new Preferences { AccountDays = true };
            Require(p.DashboardPeriod == 1, "default dashboard week");
            using (var invalid = new Dashboard(new Engine(new Preferences { DashboardPeriod = 7 }, true)))
                Require(invalid.SelectedPeriod == 1, "invalid dashboard period falls back to week");
            var e = new Engine(p, true);
            var today = new DateTime(2026, 12, 29);
            var yesterday = today.AddDays(-1);
            e.Hours[yesterday] = 27818306;
            e.Hours[today.AddHours(9)] = 24730691;
            e.Hours[today.AddHours(18)] = 22861456;
            e.CloudDays[yesterday] = 24643020;
            e.CloudDays[today] = 24730691;
            var days = Dashboard.DailyTotals(e, today, out bool account, out bool local);
            Require(account && local && days[today] == 47592147 && days.Values.Sum() == 72235167, "lagging account uses local today without adding");
            Require(days[yesterday] == 24643020 && e.CloudDays[today] == 24730691, "history and raw account unchanged");
            days = Dashboard.DailyTotals(e, today.AddDays(1), out account, out local);
            Require(days[today] == 24730691, "rollover returns previous day to account totals");
            e.CloudDays[today] = 47592147;
            days = Dashboard.DailyTotals(e, today, out account, out local);
            Require(!local && days[today] == 47592147, "tie prefers account");
            e.CloudDays[today] = 51000000;
            days = Dashboard.DailyTotals(e, today, out account, out local);
            Require(!local && days[today] == 51000000, "larger account wins");
            e.CloudDays.Remove(today);
            days = Dashboard.DailyTotals(e, today, out account, out local);
            Require(local && days[today] == 47592147 && !e.CloudDays.ContainsKey(today), "missing today uses local display copy");
            p.AccountDays = false;
            days = Dashboard.DailyTotals(e, today, out account, out local);
            Require(!account && local && days[yesterday] == 27818306, "account disabled keeps local history");
        }

        static void WindowUsage()
        {
            var engine = new Engine(new Preferences(), true);
            var day = new DateTime(2026, 12, 30, 0, 0, 0, DateTimeKind.Local);
            long midnight = new DateTimeOffset(day).ToUnixTimeSeconds();
            long now = midnight + 43200;
            engine.Data.Five = new Window { Seen = now, End = now + 3600, Used = 38 };
            Require(Dashboard.Usage(engine, 0, now) == (-1d, -1d, 0, 38d),
                "live usage is separate even without settlements");
            void Add(long end, double used, double unused) =>
                engine.Data.Closed[end.ToString()] = new[] { used, unused, end - 5d };
            Add(midnight, 100, 0);
            Add(now, 70, 30);
            Add(now + 1, 80, 20);
            Add(midnight - 2 * 86400, 40, 60);
            Add(midnight - 29 * 86400, 10, 90);
            Add(midnight - 30 * 86400, 0, 100);
            Require(Dashboard.Usage(engine, 0, now) == (85d, 30d, 2, 38d), "today through now inclusive");
            Require(Dashboard.Usage(engine, 1, now) == (70d, 90d, 3, 38d), "week from Monday midnight");
            Require(Dashboard.Usage(engine, 2, now) == (55d, 180d, 4, 38d), "month from first midnight");
            engine.Data.Five.Used = 49;
            Require(Dashboard.Usage(engine, 1, now) == (70d, 90d, 3, 49d), "live progress cannot change average");
            engine.Data.Five.End = now;
            Require(Dashboard.Usage(engine, 0, now).current == -1, "expired live usage is unknown");
            engine.Data.WeeklyOnly = true;
            engine.Data.Week = new Window { Seen = now, End = now + 60000, Used = 17 };
            engine.Data.WeeklyClosed[midnight.ToString()] = new[] { 90d, -1d, midnight - 1d };
            Require(Dashboard.Usage(engine, 2, now) == (90d, -1d, 1, 17d), "weekly-only and unknown loss");
        }

        static void AnnualActivity()
        {
            var p = new Preferences { AccountDays = true };
            var e = new Engine(p, true) { Ready = true };
            var today = DateTime.Today;
            for (int i = 0; i < 38; i++) e.Hours[today.AddDays(-i)] = 500;
            for (int i = 0; i < 125; i++) e.CloudDays[today.AddDays(-i)] = 9000;
            using (var d = new Dashboard(e))
            {
                d.ClientSize = new Size(732, Dashboard.LogicalHeight);
                Bitmap RenderTab(int period)
                {
                    d.SelectPeriod(period);
                    var bmp = new Bitmap(732, Dashboard.LogicalHeight);
                    d.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size));
                    return bmp;
                }
                bool Same(Bitmap a, Bitmap b, int y, int height)
                {
                    var region = new Rectangle(24, y, 684, height);
                    using (var x = a.Clone(region, a.PixelFormat))
                    using (var z = b.Clone(region, b.PixelFormat))
                    using (var left = new MemoryStream())
                    using (var right = new MemoryStream())
                    {
                        x.Save(left, ImageFormat.Bmp);
                        z.Save(right, ImageFormat.Bmp);
                        return left.ToArray().SequenceEqual(right.ToArray());
                    }
                }
                int Active(Bitmap b)
                {
                    int count = 0;
                    for (int i = 0; i < 364; i++)
                        if (b.GetPixel(33 + i / 7 * 13, 458 + i % 7 * 13).R < 220) count++;
                    return count;
                }
                using (var day = RenderTab(0))
                using (var week = RenderTab(1))
                using (var month = RenderTab(2))
                {
                    Require(Active(day) == 125 && Same(day, week, 400, 173) && Same(day, month, 400, 173),
                        "identical annual account heatmap across tabs");
                    e.Hours[today] = 47592147;
                    using (var mixedDay = RenderTab(0))
                    using (var mixedWeek = RenderTab(1))
                    using (var mixedMonth = RenderTab(2))
                        Require(Active(mixedDay) == 125 && Same(mixedDay, mixedWeek, 400, 173) &&
                            Same(mixedDay, mixedMonth, 400, 173), "local override uses same heatmap peak on all tabs");
                    e.Hours[today] = 500;
                    p.AccountDays = false;
                    using (var local = RenderTab(0))
                    using (var localWeek = RenderTab(1))
                    {
                        Require(Active(local) == 38 && Same(local, localWeek, 400, 173), "disabled account uses local heatmap");
                        Require(Same(day, local, 74, 303) && !Same(week, localWeek, 74, 303), "hourly data stays local while weekly totals switch");
                        p.AccountDays = true;
                        e.CloudDays.Clear();
                        using (var fallback = RenderTab(2))
                            Require(Same(local, fallback, 400, 173), "missing account falls back to local heatmap");
                    }
                }
            }
        }

        static void DisplayTests(string dir)
        {
            var screens = new[]
            {
                new Size(1366, 768), new Size(1920, 1080), new Size(2048, 1080),
                new Size(2560, 1440), new Size(3440, 1440), new Size(3840, 2160),
                new Size(1080, 1920)
            };
            var prefs = new Preferences();
            var engine = new Engine(prefs, true) { Ready = true };
            engine.Data.Five = new Window { Seen = Json.Now, End = Json.Now + 4000, Used = 37 };
            engine.Data.Week = new Window { Seen = Json.Now, End = Json.Now + 300000, Used = 21 };
            var registration = new StartupShortcut(Path.Combine(dir, "dpi-test"), Application.ExecutablePath);
            using (var d = new Dashboard(engine))
            using (var desktop = new Panel { Size = new Size(4096, 3000) })
            using (var settings = new Settings(engine, true, registration))
            using (var painter = new Painter(engine) { Level = .63 })
            {
                // Avoid the physical desktop track-size limit for offscreen 4K renders.
                d.TopLevel = settings.TopLevel = false;
                desktop.Controls.Add(d);
                desktop.Controls.Add(settings);
                d.Show();
                settings.Show();
                Require(d.IsHandleCreated && settings.IsHandleCreated, "offscreen child handles");
                settings.ApplyDisplay(desktop.Bounds, 1.25f);
                var originalFont = settings.Font;
                settings.ApplyDisplay(desktop.Bounds, 1.26f);
                Require(ReferenceEquals(originalFont, settings.Font) && settings.Font.GetHeight(96) > 0,
                    "equal pixel sizes keep a usable font across display changes");
                var buttons = settings.Controls.OfType<Button>().ToArray();
                foreach (var size in screens)
                foreach (float dpi in new[] { 1f, 1.25f, 1.5f, 1.75f, 2f, 2.5f, 3f, 1f })
                {
                    var area = new Rectangle(-size.Width, -180, size.Width, size.Height - (int)(48 * dpi));
                    var anchor = new Point(3000, 2400);
                    d.ApplyDisplay(area, dpi, anchor);
                    settings.ApplyDisplay(area, dpi);
                    Require(settings.Font.Unit == GraphicsUnit.Pixel &&
                        settings.Font.Size == Math.Round(13 * settings.ClientSize.Width / 512d), "settings text uses integer pixel sizes");
                    Require(area.Contains(d.Bounds) && area.Contains(settings.Bounds), "dialogs remain on negative-coordinate display");
                    Require(buttons.All(b => settings.ClientRectangle.Contains(b.Bounds)) &&
                        settings.AcceptButton == null && buttons.Length == 2 && settings.CancelButton != null, "footer controls fit");
                    Require(settings.Controls.OfType<Panel>().All(page => page.Controls.Cast<Control>().All(c =>
                        page.ClientRectangle.Contains(c.Bounds))), "display change preserves settings rows");
                    Require(d.Width == DisplayLayout.Dialog(new Size(732, Dashboard.LogicalHeight), area, dpi).Width &&
                        Math.Abs(d.Height - d.Width * (double)Dashboard.LogicalHeight / 732) < 1, "dashboard retains proportions " + size + " DPI " + dpi + " actual " + d.Bounds + " expected " + DisplayLayout.Dialog(new Size(732, Dashboard.LogicalHeight), area, dpi));
                    if (dpi == 1)
                        Require(d.Width == 732 && settings.Width == 512, "no accumulated scaling error");
                    float scale = DisplayLayout.Fit(new Size(368, Painter.DetailHeight), area.Size, dpi);
                    foreach (var logical in new[] { new Size(210, 7), new Size(292, 24), new Size(368, Painter.DetailHeight), new Size(58, 58) })
                    {
                        painter.Width = logical.Width;
                        painter.BaseHeight = painter.Height = logical.Height;
                        painter.Mini = logical.Height == Painter.StripHeight;
                        painter.Hover = logical.Height == Painter.DetailHeight;
                        prefs.Style = logical.Width == 58 ? 2 : 0;
                        using (var bmp = painter.Frame(scale))
                        {
                            var box = DisplayLayout.Within(area, bmp.Size, anchor);
                            Require(area.Contains(box) && bmp.Width == Math.Round(logical.Width * scale) &&
                                bmp.Height == Math.Round(logical.Height * scale), "widget and clip fit display");
                        }
                    }
                    if ((size.Width == 1920 && dpi == 1.25f) || (size.Width == 2560 && dpi == 1.5f) ||
                        (size.Width == 3840 && dpi == 2) || (size.Width == 1366 && dpi == 1.5f))
                    {
                        foreach (Form form in new Form[] { d, settings })
                        using (var bmp = new Bitmap(form.Width, form.Height))
                        {
                            form.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size));
                            if (form == settings)
                            {
                                Require(buttons.Single(b => b.Text.Length > 0).Text.Contains("数据源"), "sources navigation retained");
                            }
                            bmp.Save(Path.Combine(dir, form.GetType().Name + "-" + size.Width + ".png"));
                        }
                    }
                }
            }
            var dest = new Rectangle(-2560, 100, 2560, 1400);
            Require(DisplayLayout.Restore(new[] { 960, 510, 1920, 1020 }, dest, new Size(438, 36)) ==
                new Point(-1499, 800), "saved widget center scales to new work area");
            Require(DisplayLayout.Restore(new[] { 960, 510 }, dest, new Size(438, 36)) ==
                new Point(-1819, 610), "old two-coordinate positions remain readable");
        }

        static void AccountIsolation(string dir)
        {
            Require(Preferences.Dir == dir, "test ledgers isolated before first persistence");
            string Key(string mail, string workspace = "one") => Rpc.Identity(Json.Read(
                new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(new {
                    result = new { account = new { type = "chatgpt", email = mail, workspaceName = workspace } }
                })));
            string a = Key("a@example.test"), b = Key("b@example.test");
            Require(a != b && a == Key(" A@example.test ") && a != Key("a@example.test", "two"), "stable private identity");
            var p = new Preferences { Home = Path.Combine(dir, "shared-home"), Fx = 1 };
            var legacy = new Engine(p, true);
            legacy.Data.Samples.Add(999);
            legacy.Persist();
            string old = File.ReadAllText(legacy.Ledger);
            var e = new Engine(p, trackAccounts: true);
            long n = Json.Now;
            PointData Snap(string key, int t, int used) => new PointData { At = n + t, AccountKey = key,
                Plan = "plus", Short = new Window { Official = true, Seen = n + t, End = n + 9000, Used = used } };
            void Spend(int t, double cost) => e.Accept(new PointData { At = n + t, Model = "sample", USD = cost, Tokens = 50 }, true);
            Require(!e.Capacity.HasValue, "never attribute anonymous legacy samples");
            e.Accept(Snap(a, 0, 10), true);
            Spend(1, 5);
            e.Accept(Snap(a, 2, 15), true);
            e.Persist();
            string pathA = e.Ledger;
            var boot = new Engine(p, trackAccounts: true);
            using (var view = new Painter(boot))
            {
                Require(view.EstimateStatus() == "同步中" && !boot.PreviewAccount(b,n), "startup never borrows another account");
                Require(!boot.PreviewAccount(a,n+9100), "expired cache never shown as restored quota");
                Require(boot.PreviewAccount(a,n+4) && boot.Money(n+4) == 85 && view.Source().Contains("缓存"),
                    "current account cache available before live quota");
                string original = File.ReadAllText(pathA);
                boot.Accept(new PointData { At = n+4, Tokens = 2, USD = 10 }, true);
                boot.Persist();
                Require(boot.Data.PaidSince == 0 && boot.Data.RunningUsd == 0 && boot.Total == 2 &&
                    File.ReadAllText(pathA) == original, "read-only preview cannot attribute new tokens or persist");
                boot.Accept(Snap(a,5,18),true);
                boot.LastSync = n+5; // Host records completion after accepting the verified snapshot.
                Require(!boot.Previewing && boot.Money(n+5) == 82 && view.Source().Contains("账户"), "verified result replaces cache");
                boot.SelectAccount("");
                Require(boot.Money(n+5) == null && view.EstimateStatus() == "同步中", "failure hides preview");
                boot.Accept(Snap(b,6,15),true);
                Require(view.EstimateStatus() == "校准中", "verified new account learns separately");
            }
            Require(e.Capacity == 100 && !File.ReadAllText(pathA).Contains("example.test"), "account A private ledger");
            e.CloudDays[DateTime.Today] = 42;
            Spend(3, 99);
            var unknown = Snap("", 4, 75);
            unknown.Short.Official = false;
            e.Accept(unknown, true);
            Require(e.Data.Samples.Count == 1 && e.Data.Five.Used == 15, "unverified log cannot calibrate A");
            e.Accept(Snap(b, 5, 20), true);
            Require(e.Capacity == null && e.Ledger != pathA && e.CloudDays.Count == 0 && e.Data.RunningUsd == 0, "B same plan starts clean");
            Spend(6, 20);
            e.Accept(Snap(b, 7, 25), true);
            e.Persist();
            Require(e.Capacity == 400 && e.Total == 150, "account B calibration and local totals");
            e.Accept(Snap(a, 8, 70), true);
            Require(e.Capacity == 100 && e.Data.Samples.Count == 1 && e.Data.PaidSince == 0, "A restored without cross-account spend");
            e.SelectAccount("");
            e.Persist();
            Require(!e.Capacity.HasValue && File.ReadAllText(legacy.Ledger) == old, "anonymous fallback cannot overwrite legacy");
            e = new Engine(p, trackAccounts: true);
            e.Accept(Snap(b, 9, 27), true);
            Require(e.Capacity == 400, "B restored after restart");
            e.Accept(Snap(a, 10, 75), true);
            Require(e.Capacity == 100 && e.Data.SampleModels.Single() == "sample", "A restored after restart");
            Spend(11,5);
            double before = e.Money(n+11).Value;
            e.SelectAccount("");
            Spend(12,42);
            e.Accept(Snap(a,13,75),true);
            Require(e.Money(n+13)==before && e.Data.PaidSince==5,"same account outage keeps only verified pending spend");
            e.Accept(Snap(a,14,75),true);
            Require(e.Money(n+14)==before,"unchanged snapshots do not refund pending spend");
            e.Accept(Snap(a,15,76),true);
            Require(e.Data.PaidSince==0,"changed usage reconciles pending spend");
            Spend(16,3);
            e.SelectAccount("");
            e.Accept(Snap(b,17,40),true);
            e.Accept(Snap(a,18,76),true);
            Require(e.Data.PaidSince==0 && e.Data.RunningUsd==0,"switch via unknown identity invalidates pending spend");
            Spend(19,3);
            e.SelectAccount("");
            var renewed=Snap(a,20,76);
            renewed.Short.End+=18000;
            e.Accept(renewed,true);
            Require(e.Data.PaidSince==0,"new window clears prior debit even with equal usage");
        }

        static void Pace(string dir)
        {
            long n = Json.Now;
            var p = new Preferences { Pricing = 2, Custom = 200 };
            var e = new Engine(p, true) { Ready = true };
            using (var a = new Painter(e) { Width = 292, Height = 24, Level = .7 })
            {
                Require(a.TimeLeft(n) < 0, "no marker without observation");
                e.Data.Five = new Window { Seen = n, End = n + 9000, Used = 30 };
                Require(a.TimeLeft(n) == .5 && a.TimeLeft(n + 9000) < 0, "5h midpoint and expiry");
                e.Data.WeeklyOnly = true;
                e.Data.Week = new Window { Seen = n, End = n + 302400, Used = 30 };
                Require(a.TimeLeft(n) == .5 && a.TimeLeft(n + 151200) == .25, "weekly marker tracks time");
                Require(Painter.PaceColor(-.2).R > 170 && Painter.PaceColor(.2).G > 120 &&
                    Painter.PaceColor(-.02) == Painter.PaceColor(.02), "pace colors and neutral band");
                foreach (float scale in new[] { 1f, 1.25f, 1.5f, 3f })
                using (var shown = a.Frame(scale))
                {
                    p.HideTimeMarker = true;
                    using (var hidden = a.Frame(scale))
                    {
                        int x = (int)(146 * scale), y = (int)(21 * scale);
                        Require(shown.GetPixel(x,y) != hidden.GetPixel(x,y) &&
                            shown.GetPixel(x / 2,y) == hidden.GetPixel(x / 2,y), "marker toggles independently");
                    }
                    p.HideTimeMarker = false;
                }
                using (var b = new Bitmap(936, 342))
                using (var g = Graphics.FromImage(b))
                {
                    g.Clear(Color.FromArgb(222,235,243));
                    for (int i = 0; i < 3; i++)
                    {
                        e.Data.Week.Used = 30 + i * 20;
                        a.Level = e.Data.Week.Left / 100;
                        a.Pop = .74f;
                        using (var snap = a.Frame(3)) g.DrawImageUnscaled(snap, 30, 27 + i * 108);
                    }
                    b.Save(Path.Combine(dir, "pace.png"));
                }
                a.Hover = true;
                a.Width = 368;
                a.Height = Painter.DetailHeight;
                a.Pop = 0;
                using (var snap = a.Frame(2)) snap.Save(Path.Combine(dir, "pace-detail.png"));
                p.English = true;
                using (var snap = a.Frame(2)) snap.Save(Path.Combine(dir, "pace-en.png"));
            }
            string path = Path.Combine(dir, "marker-test.json");
            File.WriteAllText(path, "{}");
            Require(!Json.Load<Preferences>(path).HideTimeMarker, "legacy preferences marker default");
            p.HideTimeMarker = true;
            Json.Save(path, p);
            Require(Json.Load<Preferences>(path).HideTimeMarker, "marker survives restart");
        }

        static void Subscriptions(string dir)
        {
            long n = Json.Now;
            var p = new Preferences { Fx = 1 };
            var e = new Engine(p, true) { Ready = true };
            PointData ReadQuota(string plan, long at, long end, int used, bool dual = false)
            {
                var row = new PointData { At = at };
                var packet = new { planType = plan, primary = new { windowDurationMins = 10080, usedPercent = used, resetsAt = end },
                    secondary = dual ? new { windowDurationMins = 300, usedPercent = 12, resetsAt = at + 18000 } : null };
                row.Quota(Json.Read(new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(packet)), true);
                return row;
            }
            e.Accept(ReadQuota("plus", n - 5, n + 300000, 20, true), true);
            e.Data.Samples.Add(100);
            Require(!e.Data.WeeklyOnly && e.Money(n) == 88, "plus dual");
            e.Accept(ReadQuota("pro", n, n + 300000, 20), true);
            Require(e.Data.WeeklyOnly && e.Data.Five.Seen == 0 && e.Capacity == null && e.LastReset == 0, "weekly clears old calibration");
            e.Accept(ReadQuota("plus", n - 1, n + 300000, 20, true), false);
            Require(e.Data.WeeklyOnly && e.Data.Plan == "pro", "ignore older dual replay");
            e.Accept(new PointData { At = n + 1, USD = 10, Tokens = 4000 }, true);
            e.Accept(ReadQuota("pro", n + 2, n + 300000, 25), true);
            Require(e.Capacity == 200 && e.Money(n + 2) == 150, "weekly sample");
            Require(e.Alert(n + 299900) == 3 && e.Money(n + 300000) == null, "weekly expiry");
            p.Pricing = 1;
            p.Month = 720;
            Require(e.Capacity == 168, "weekly monthly proration");
            p.Pricing = 0;
            string path = Path.Combine(dir, "weekly.json");
            Json.Save(path, e.Data);
            var restored = Json.Load<State>(path);
            Require(restored.WeeklyOnly && restored.MainWindow().Used == 25 && restored.Samples.Single() == 200, "weekly ledger");
            using (var a = new Painter(e) { Width = 292, Height = 24, Level = .75 })
            {
                using (var b = a.Frame(2)) b.Save(Path.Combine(dir, "weekly.png"));
                a.Hover = true;
                a.Width = 368;
                a.Height = Painter.DetailHeight;
                using (var b = a.Frame(2)) b.Save(Path.Combine(dir, "weekly-details.png"));
                p.English = true;
                using (var b = a.Frame(2)) b.Save(Path.Combine(dir, "weekly-en.png"));
            }
            e.Accept(ReadQuota("pro", n + 300001, n + 904800, 0), true);
            Require(e.Data.WeeklyClosed.Count == 1 && e.Data.Closed.Count == 0, "weekly settlement");
            e.Accept(ReadQuota("business", n + 300002, n + 904800, 0, true), true);
            Require(!e.Data.WeeklyOnly && e.Capacity == null && e.Data.History().Count == 0, "standard dual again");
            e.Accept(ReadQuota("business", n + 300003, n + 904800, 0), true);
            Require(e.Data.WeeklyOnly, "premium same plan label");
            var local = new PointData { At = n };
            local.Quota(Json.Read(@"{""plan_type"":""pro"",""secondary"":{""window_minutes"":10080,""used_percent"":12,""resets_at"":2000000000}}"), false);
            var offline = new Engine(p, true);
            offline.Accept(local, false);
            Require(offline.Data.WeeklyOnly && offline.Data.MainWindow().Left == 88, "local weekly secondary");
            offline.Accept(ReadQuota("pro", n + 1, n + 500000, 10, true), true);
            local.At = local.Long.Seen = n + 2;
            offline.Accept(local, true);
            Require(!offline.Data.WeeklyOnly && offline.Data.Five.Valid(n + 2), "partial local update preserves valid 5h");
            var partial = new PointData { At = n + 3 };
            partial.Quota(Json.Read(@"{""primary"":{""window_minutes"":300},""secondary"":{""window_minutes"":10080,""used_percent"":12,""resets_at"":2000000000}}"), true);
            offline.Accept(partial, true);
            Require(!offline.Data.WeeklyOnly, "malformed short window cannot switch mode");
        }

        static void Render(string dir)
        {
            var p = new Preferences();
            long n = Json.Now;
            var e = new Engine(p, true)
            {
                Ready = true,
                Model = "gpt-6.3-astra",
                LastToken = n,
                TaskSize = 44720,
                RpcStatus = "TEST"
            };
            e.Data.Samples.Add(7.67);
            e.Data.Five = new Window
            {
                Seen = n,
                Used = 32,
                End = n + 5020
            };
            e.Data.Week = new Window
            {
                Seen = n - 420,
                Official = true,
                Used = 58,
                End = n + 300000
            };
            for (int i = 0; i < 364; i++)
                {
                long amount = (long)(272000 * Math.Pow(Math.Abs(Math.Sin(i * 3.66 + 1)), 3));
                e.Accept(new PointData { At=n-i*86400L, Tokens=amount, Input=amount*9/10, Cached=amount*(82-i%9)/100 }, false);
            }
            for (int i = 1; i <= 36; i++)
                e.Data.Closed[(n - i * 18000).ToString()] = new[]
                {
                    60 + 20 * Math.Cos(i),
                    10 + 8 * Math.Cos(i),
                    n - i * 18000d - 12
                };
            var a = new Painter(e)
            {
                Width = 292,
                Height = 24,
                Level = .68,
                Pop = .68f
            };
            using (var strip = new Bitmap(1000, 605))
            using (var g = Graphics.FromImage(strip))
            {
                using (var backdrop = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, 1000, 605), Color.FromArgb(134, 185, 228), Color.FromArgb(253, 218, 184), 31))
                    g.FillRectangle(backdrop, 0, 0, 1000, 605);
                using (var snap = a.Frame(3))
                    g.DrawImageUnscaled(snap, 62, 0);
                a.Hover = true;
                a.Width = 368;
                a.Height = Painter.DetailHeight;
                using (var snap = a.Frame(2.5f))
                    g.DrawImageUnscaled(snap, 40, 146);
                strip.Save(Path.Combine(dir, "render.png"), ImageFormat.Png);
                p.English = true;
                using (var english = a.Frame(1.25f))
                    english.Save(Path.Combine(dir, "quota-en.png"), ImageFormat.Png);
                p.English = false;
            }

            var sample = new Engine(p, true) { Ready = true };
            sample.Accept(new PointData { At = n, Task = "sample", Model = "gpt-6.3-astra", Tokens = 31840000, Input = 30000000, Cached = 28920000, USD = 162.26 / p.Fx }, false);
            var toast = new Engine(p, true);
            toast.Accept(new PointData { At=Json.Now, Task="receipt", Tokens=1100, Input=1000, Cached=964, USD=.82/p.Fx }, true);
            toast.Accept(new PointData { At=Json.Now, Task="receipt", Finish=true }, true);
            using (var painter = new Painter(toast) { Width=292, Height=24, Level=.68 })
            using (var image = painter.Frame(2))
                image.Save(Path.Combine(dir, "receipt.png"), ImageFormat.Png);
            sample.Data.Samples.Add(75.99 / (.63 * p.Fx));
            sample.Data.Five = new Window { Seen = n, Used = 37, End = n + 6591 };
            sample.Data.Week = new Window { Seen = n, Used = 21, End = n + 574200 };
            using (var details = new Painter(sample) { Hover = true, Width = 368, Height = Painter.DetailHeight, Level = .63 })
            {
                foreach (bool english in new[] { false, true })
                {
                    p.English = english;
                    p.TokenPrimary = english;
                    foreach (float scale in new[] { 1f, 1.25f, 1.5f })
                    using (var snap = details.Frame(scale))
                    {
                        Require(snap.Width == 368 * scale && snap.Height == Math.Round(Painter.DetailHeight * scale), "hover dimensions");
                        snap.Save(Path.Combine(dir, "detail-" + (english ? "en-" : "zh-") + (int)(100 * scale) + ".png"));
                    }
                }
                p.English = p.TokenPrimary = false;
            }

            Require(Dashboard.HeaderAt(462, 37) == 0 && Dashboard.HeaderAt(525, 37) == 1 &&
                Dashboard.HeaderAt(585, 37) == 2, "dashboard period buttons");
            Require(Dashboard.HeaderAt(656, 37) == 3 && Dashboard.HeaderAt(700, 37) == 4 &&
                Dashboard.HeaderAt(700, 68) == -1, "dashboard title bar hit regions");
            foreach (bool english in new[] { false, true })
            {
                p.English = english;
                using (var d = new Dashboard(e))
                {
                    Require(!d.TopMost && d.FormBorderStyle == FormBorderStyle.None, "ordinary integrated dashboard");
                    foreach (int period in new[] { 0, 1, 2 })
                    {
                        d.SelectPeriod(period);
                        Require(d.BarAt(291, 180) == 0 && d.BarAt(674, 180) == -1 &&
                            d.BarAt(160, 180) == -1 && d.BarAt(350, 456) == -1, "plot excludes cards and heatmap");
                        foreach (float scale in new[] { 1f, 1.25f, 1.5f })
                        {
                            d.ClientSize = new Size((int)(732 * scale), (int)(Dashboard.LogicalHeight * scale));
                            using (var b = new Bitmap(d.Width, d.Height))
                            {
                                d.DrawToBitmap(b, new Rectangle(Point.Empty, d.Size));
                                var center = b.GetPixel((int)((463 + 62 * period) * scale), (int)(27 * scale));
                                Require(center.R > 248 && center.G > 248, "dashboard active tab at display scale");
                                if (!english && period == 1 && scale == 1)
                                    b.Save(Path.Combine(dir, "dashboard.png"));
                                if (scale == 1.25f)
                                    b.Save(Path.Combine(dir, "dashboard-" + (english ? "en" : "zh") + period + ".png"));
                            }
                        }
                    }
                }
            }
            p.English = false;

            foreach (float scale in new[]
            {
                1,
                1.25f,
                1.5f
            })
            {
                using (var edge = new Bitmap(161, 139, PixelFormat.Format32bppPArgb))
                using (var mask = FineArt.Corners(edge, 20 * scale))
                {
                    int partial = 0;
                    for (int y = 0; y < 30; y++)
                    for (int x = 0; x < 30; x++)
                    {
                        int alpha = edge.GetPixel(x,y).A;
                        if (alpha == 0) continue;
                        if (alpha == 255 || mask.IsVisible(x,y) || edge.GetPixel(160-x,138-y).A != alpha)
                            throw new InvalidDataException("Overlapping or asymmetric dialog edge");
                        partial++;
                    }
                    Require(partial > 10 && !mask.IsVisible(0,0) && mask.IsVisible(80,0), "dialog corners " + scale);
                }
                using (var target = new Bitmap(96, 96))
                using (var graphics = Graphics.FromImage(target))
                {
                    int paints = 0;
                    graphics.ScaleTransform(scale,scale);
                    Action<Graphics> fill = layer => { paints++; layer.FillRectangle(Brushes.Red, 8, 8, 16, 16); };
                    for (int i = 0; i < 2; i++)
                        FineArt.Paint(graphics, new RectangleF(8,8,16,16), "test", fill);
                    int start = (int)(8*scale);
                    Require(paints == 1 && target.GetPixel(start,start).A == 255 &&
                        target.GetPixel(start-1,start).A == 0, "cached tile preserves pixel boundaries " + scale);
                    graphics.TranslateTransform(30,0);
                    Draw.Box(graphics, Color.Blue, 8,8,16,16,3);
                    Require(target.GetPixel((int)(46*scale),(int)(16*scale)).B == 255, "translated box " + scale);
                }
                foreach (int mode in Enumerable.Range(0, 8))
                {
                    p.Style = mode;
                    a.Mini = mode == 3;
                    a.Hover = false;
                    a.Width = a.GaugeLayout ? a.GaugeSize.Width : mode == 3 ? Painter.StripWidth : 292;
                    a.Height = a.GaugeLayout ? a.GaugeSize.Height : mode == 3 ? Painter.StripHeight : 24;
                    using (var b = a.Frame(scale))
                        Require(b.Height == Math.Round(a.Height * scale), "size");
                    int px = (int)Math.Round(a.Width * scale), py = (int)Math.Round(a.Height * scale);
                    using (var edge = new Bitmap(px, py, PixelFormat.Format32bppPArgb))
                    using (var region = a.WindowRegion(scale, edge))
                    {
                        Require(region.IsVisible(a.Width * scale / 2, a.Height * scale / 2)
                            && (mode != 2 || !region.IsVisible(2, 2)), "glass clip keeps center and trims ring corners");
                        bool symmetric = true, separate = true;
                        var levels = new bool[256];
                        for (int y = 0; y < py; y++)
                        for (int x = 0; x <= px / 2; x++)
                        {
                            byte alpha = edge.GetPixel(x,y).A;
                            symmetric &= alpha == edge.GetPixel(px - 1 - x,y).A;
                            if (alpha == 0) continue;
                            levels[alpha] = true;
                            separate &= !region.IsVisible(x,y) && !region.IsVisible(px - 1 - x,y);
                        }
                        Require(symmetric && separate && !levels[255] && levels.Count(v => v) >= 2,
                            "partial edge coverage outside blur, style " + mode + " scale " + scale);
                    }
                }

                p.Style = 0;
                a.Mini = false;
                a.Hover = true;
                a.Width = 368;
                a.Height = Painter.DetailHeight;
                using (var region = a.WindowRegion(scale))
                using (var expanded = a.Frame(scale))
                {
                    int y = expanded.Height / 2;
                    foreach (int x in new[] { (int)(4 * scale), expanded.Width - (int)(4 * scale) })
                        Require(!region.IsVisible(x, y) && expanded.GetPixel(x, y).A == 0, "clear outside docked glass");
                    Require(region.IsVisible(12 * scale, y) && region.IsVisible(expanded.Width - 12 * scale, y)
                        && !region.IsVisible(12 * scale, expanded.Height - 2), "glass follows expanded bottom curve");
                }
            }

            foreach (int mode in new[] { 2, 6, 7 })
            {
                var gaugeEngine = new Engine(new Preferences { Style = mode, DisableRpc = true }, true);
                gaugeEngine.Data.Five = new Window { Seen = n, End = n + 7200, Used = 23.6 };
                gaugeEngine.Data.Week = new Window { Seen = n, End = n + 360000, Used = 58.8 };
                using (var gauge = new Painter(gaugeEngine))
                foreach (bool weekly in new[] { false, true })
                {
                    gaugeEngine.Data.WeeklyOnly = weekly;
                    gauge.Width = gauge.BaseWidth = gauge.GaugeSize.Width;
                    gauge.Height = gauge.BaseHeight = gauge.GaugeSize.Height;
                    gauge.Reveal = 0;
                    using (var snap = gauge.Frame(2))
                    {
                        Require(snap.GetPixel(0, 0).A == 0 && snap.GetPixel(snap.Width / 2, snap.Height / 2).A > 0,
                            "gauge glass and transparent corners");
                        snap.Save(Path.Combine(dir, "gauge-" + mode + (weekly ? "-week" : "") + ".png"));
                    }
                    gauge.Reveal = .3f;
                    gauge.Width += (gauge.DetailWidth - gauge.Width) * gauge.Reveal;
                    gauge.Height += (Painter.DetailHeight - gauge.Height) * gauge.Reveal;
                    using (var mid = gauge.Frame(1.25f))
                        Require(mid.Width > gauge.BaseWidth * 1.25f, "gauge hover transition");
                }
            }
            foreach (bool english in new[] { false, true })
            {
                var prefs = new Preferences { English = english, Style = 4, Theme = 3, Fx = 7.3, NoWater = true };
                var engine = new Engine(prefs, true);
                string startupDir = Path.Combine(dir, "startup " + english);
                var startup = new StartupShortcut(startupDir, Application.ExecutablePath);
                using (var dialog = new Settings(engine, true, startup))
                {
                    dialog.Shown += (sender, args) =>
                    {
                        var page = dialog.Controls.OfType<Panel>().Single(panel => panel.Visible && panel.Controls.Count > 0);
                        Require(!dialog.Controls.OfType<TabControl>().Any(), "single settings page");
                        using (var b = new Bitmap(dialog.Width, dialog.Height))
                        {
                            dialog.DrawToBitmap(b, new Rectangle(Point.Empty, b.Size));
                            b.Save(Path.Combine(dir, english ? "settings-en.png" : "settings.png"));
                        }
                        var groups = page.Controls.OfType<Panel>().OrderBy(group => group.Top).ToArray();
                        Require(page.Controls.OfType<Label>().All(label => label.Right <= page.Width &&
                            groups.All(group => !label.Bounds.IntersectsWith(group.Bounds))), "labels fit alongside controls");
                        Require(groups.Length == 3 && groups.All(group => group.Controls.OfType<RadioButton>().Count(r => r.Checked) == 1), "one choice per group");
                        var switches = page.Controls.OfType<CheckBox>().OrderBy(c => c.Top).ToArray();
                        Require(switches.Length == 3 && !switches[2].Checked, "startup defaults off");
                        switches[0].Checked = false;
                        Require(switches[1].Name == "TimeMarker" && switches[1].Checked, "time marker defaults on");
                        switches[1].Checked = false;
                        switches[2].Checked = true;
                        Require(groups[0].Controls.OfType<RadioButton>().Count() == 6, "legacy position card retained");
                        Require(startup.Enabled, "startup enabled before closing");
                        Require(prefs.NoShrink && prefs.HideTimeMarker, "switches apply while open");
                        groups[1].Controls.OfType<RadioButton>().Single(r => !r.Checked).Checked = true;
                        groups[2].Controls.OfType<RadioButton>().Last().Checked = true;
                        var more = dialog.Controls.OfType<Button>().OrderBy(b => b.Left).First();
                        more.PerformClick();
                        Require(!page.Visible && dialog.Controls.OfType<Panel>().Count(panel => panel.Visible && panel.Controls.Count > 0) == 1, "sources opened");
                        var sourcePage = dialog.Controls.OfType<Panel>().Single(panel => panel.Visible);
                        var sourceSwitches = sourcePage.Controls.OfType<CheckBox>().OrderBy(c => c.Top).ToArray();
                        sourceSwitches[0].Checked = false;
                        sourceSwitches[1].Checked = true;
                        var sourcePrefs = Json.Load<Preferences>(Preferences.FileName);
                        Require(sourcePrefs.DisableRpc && sourcePrefs.AccountDays && dialog.Visible, "source switches apply immediately");
                        sourceSwitches[0].Checked = true;
                        sourceSwitches[1].Checked = false;
                        Require(!prefs.DisableRpc && !prefs.AccountDays, "source switches reversible");
                        using (var b = new Bitmap(dialog.Width, dialog.Height))
                        {
                            dialog.DrawToBitmap(b, new Rectangle(Point.Empty, b.Size));
                            b.Save(Path.Combine(dir, english ? "sources-en.png" : "sources.png"));
                        }
                        more.PerformClick();
                        Require(page.Visible, "sources returned");
                        var saved = Json.Load<Preferences>(Preferences.FileName);
                        Require(dialog.Visible && dialog.AcceptButton == null && prefs.English != english &&
                            dialog.Text.Contains(english ? "设置" : "Settings") && saved.TokenPrimary &&
                            saved.English == prefs.English && saved.NoShrink && saved.HideTimeMarker, "immediate language, value and persistence");
                        dialog.CancelButton.PerformClick();
                    };
                    dialog.ShowDialog();
                    Require(startup.Enabled && prefs.TokenPrimary && prefs.English != english, "close keeps live changes");
                    Require(prefs.Style == 4 && prefs.Theme == 3 && prefs.NoWater && prefs.Fx == 7.3, "preserve legacy preferences");
                }
                var installed = new StartupShortcut(startupDir, Path.Combine(dir, "Program Files", "PULSE.exe"));
                Require(!installed.Enabled, "different executable does not inherit startup");
                installed.Set(true);
                Require(installed.Enabled && !startup.Enabled && Directory.GetFiles(startupDir).Length == 1, "switch to installed target without duplicates");
                prefs.Style = 0;
                prefs.English = english;
                prefs.NoShrink = prefs.TokenPrimary = false;
                using (var dialog = new Settings(engine, true, installed))
                {
                    dialog.Shown += (sender, args) =>
                    {
                        var page = dialog.Controls.OfType<Panel>().Single(panel => panel.Visible && panel.Controls.Count > 0);
                        var cards = page.Controls.OfType<Panel>().OrderBy(g => g.Top).First().Controls.OfType<RadioButton>().ToArray();
                        var toggle = page.Controls.OfType<CheckBox>().Single(c => c.Name == "AutoStart");
                        Require(cards.Length == 5 && cards[0].Checked && toggle.Checked, "five position cards and current shortcut");
                        toggle.Checked = false;
                        using (var b = new Bitmap(dialog.Width, dialog.Height))
                        {
                            dialog.DrawToBitmap(b, new Rectangle(Point.Empty, b.Size));
                            b.Save(Path.Combine(dir, english ? "cards-en.png" : "cards.png"));
                        }
                        cards[2].PerformClick();
                        Require(dialog.Visible && prefs.Style == 2 && !installed.Enabled &&
                            Json.Load<Preferences>(Preferences.FileName).Style == 2, "rings and startup applied while open");
                        dialog.Close();
                    };
                    dialog.ShowDialog();
                    Require(Directory.GetFiles(startupDir).Length == 0, "no shortcut residue");
                }
                using (var dialog = new Settings(engine, true, installed))
                using (var probe = new CardPaintProbe())
                {
                    dialog.Show();
                    var page = dialog.Controls.OfType<Panel>().Single(panel => panel.Visible && panel.Controls.Count > 0);
                    var group = page.Controls.OfType<Panel>().OrderBy(g => g.Top).First();
                    foreach (float dpi in new[] { 1f, 1.25f, 1.5f })
                    {
                        dialog.ApplyDisplay(Screen.PrimaryScreen.WorkingArea, dpi);
                        foreach (var card in group.Controls.OfType<RadioButton>()) probe.CheckCaption(card);
                    }
                }
                using (var dialog = new Settings(engine, true, installed))
                {
                    dialog.Shown += (sender, args) =>
                    {
                        var more = dialog.Controls.OfType<Button>().Single(b => b.Text.Length > 0);
                        more.PerformClick();
                        var source = dialog.Controls.OfType<Panel>().Single(panel => panel.Visible);
                        var home = source.Controls.OfType<TextBox>().OrderBy(b => b.Top).Last();
                        home.Text = dir;
                        Require(prefs.Home != dir, "typing does not commit a partial source");
                        more.PerformClick();
                    };
                    dialog.ShowDialog();
                    Require(prefs.Home == dir && Json.Load<Preferences>(Preferences.FileName).Home == dir, "back commits a valid directory");
                }
                prefs.Style = 4;
                var painter = new Painter(engine) { Width = 292, Height = 24 };
                using (var fixedGlass = painter.Frame(1))
                {
                    prefs.Theme = 4;
                    using (var adaptive = painter.Frame(1))
                    {
                        var pixel = fixedGlass.GetPixel(30, 3);
                        Require(pixel.R > 220 && pixel == adaptive.GetPixel(30, 3), "legacy themes use the same light glass");
                    }
                }
            }
        }

        [STAThread]
        static void PhaseCalibration(string dir)
        {
            var f = new PhaseEstimate { Robust = 90, Bayesian = 30 };
            f.Begin(1000, 17);
            f.Begin(1100, 23);
            foreach (var pair in new[] { (0, 60d), (5, 67.5), (10, 75d), (15, 78.75), (20, 82.5), (30, 90d), (40, 90d) })
                Require(f.Combine(60, 17 + pair.Item1) == pair.Item2, "phase interpolation " + pair.Item1);
            f.Begin(2000, 2);
            Require(f.Combine(60, 2) == 60, "new period starts at first observation");
            var p = new Preferences { Home = Path.Combine(dir, "phase"), Fx = 1 };
            var e = new Engine(p, true, true);
            long n = Json.Now;
            string a = new string('a', 64), b = new string('b', 64);
            PointData Snap(int t, int used, string key) => new PointData { At = n+t, Plan = "plus", AccountKey = key,
                Short = new Window { Official = true, Seen = n+t, End = n+6000, Used = used } };
            e.Accept(Snap(0, 10, a), true);
            for (int i = 1; i <= 3; i++)
            {
                e.Accept(new PointData { At = n+2*i-1, Model = i == 2 ? "gpt-6.3-astra" : "gpt-6-astra",
                    Tokens = 100, USD = .1*i+.06, CostParts = new[] { .1*i, .02, .04 } }, true);
                var snap = Snap(2*i, 10+5*i, a);
                e.Accept(snap, true);
                e.Accept(snap, true);
                Require(e.Data.Fusion.Rows.Count == i, "learn once per completed segment");
                if (i == 2)
                {
                    e.Persist();
                    e = new Engine(p, trackAccounts: true);
                    e.Accept(snap, true);
                }
            }
            f = e.Data.Fusion;
            Require(Math.Abs(f.Robust - 5.730721734089342) < 1e-9 &&
                Math.Abs(f.Bayesian - 3.861954761270093) < 1e-9, "mixed model prototype after restart");
            Require(f.Origin == 10 && Math.Abs(e.Capacity.Value - f.Combine(5.2, 25)) < 1e-9, "phase survives restart");
            var saved = e.Capacity;
            e.Accept(Snap(7, 25, b), true);
            Require(e.Data.Fusion.Rows.Count == 0 && !e.Capacity.HasValue, "no shared model between accounts");
            e.Accept(Snap(8, 25, a), true);
            Require(e.Capacity == saved, "resume original phase");
            var changed = Snap(9, 26, a);
            changed.Plan = "pro";
            e.Accept(changed, true);
            Require(e.Data.Fusion.Rows.Count == 0 && !e.Capacity.HasValue, "plan resets regression");
            var old = Path.Combine(dir, "legacy-phase.json");
            File.WriteAllText(old, "{\"Samples\":[5]}");
            Require(Json.Load<State>(old).Fusion.Combine(5, 90) == 5, "legacy fallback");
        }

        public static void Main(string[] args)
        {
            if (args.FirstOrDefault() == "app-server")
            {
                Serve();
                return;
            }

            Application.EnableVisualStyles();
            var dir = Directory.CreateDirectory(Path.Combine(args.Length > 0 ? args[0] : Path.GetTempPath(), "NOUN-test-" + Guid.NewGuid().ToString("N"))).FullName;
            Preferences.Dir = dir;
            Console.WriteLine(dir);
            AnimationTests();
            AccountIsolation(dir);
            PhaseCalibration(dir);
            Pace(dir);
            Subscriptions(dir);
            QuotaTiming();
            TestData(dir);
            StripEvents();
            BoundaryTests(dir);
            ResponsePricing(dir);
            Calibration(dir);
            AppearanceAndValue();
            Protocol(dir);
            // Menu creation installs a WinForms synchronization context. Run synchronous RPC fixtures first.
            WelcomeTests(dir);
            ExhaustionEvents();
            TodayTotals();
            AnnualActivity();
            WindowUsage();
            DisplayTests(dir);
            Render(dir);
            Console.WriteLine("PASS: " + count);
        }
    }
}
