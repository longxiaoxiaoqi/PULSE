using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Globalization;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Noun
{
    internal static class Json
    {
        [ThreadStatic]
        static JavaScriptSerializer parser;
        public static Map Read(string line) => (parser ?? (parser = new JavaScriptSerializer
        {
            MaxJsonLength = 4194304
        })).Deserialize<Map>(line);
        public static Map Obj(this Map m, string k) => m != null && m.TryGetValue(k, out object v) ? v as Map : null;
        public static string Str(this Map m, string k) => m != null && m.TryGetValue(k, out object v) ? Convert.ToString(v, CultureInfo.InvariantCulture) : "";
        public static double Num(this Map m, string k, double fallback = 0) => double.TryParse(m.Str(k), NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && !double.IsInfinity(n) && !double.IsNaN(n) ? n : fallback;
        public static T Load<T>(string file)
            where T : new()
        {
            try
            {
                return new JavaScriptSerializer().Deserialize<T>(File.ReadAllText(file)) ?? new T();
            }
            catch
            {
                return new T();
            }
        }

        public static void Save(string file, object value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(value), new UTF8Encoding(false));
            if (File.Exists(file))
                File.Replace(tmp, file, null);
            else
                File.Move(tmp, file);
        }

        public static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        public static DateTime Local(long s) => DateTimeOffset.FromUnixTimeSeconds(s).LocalDateTime;
    }

    public class Preferences
    {
        public bool AccountDays, English, NoShrink, ShowFull, NoWarn, NoBreath, NoLoss, NoToast, NoParticles, NoWater, NoRoll, NoPulse, Beam, ECG, DisableRpc, HideCost, NoGlint, NoPredict, NoGrow;
        public int Height = 24, Style, Theme, Power = 1, Pricing, Layout, Align = 1;
        public bool TokenPrimary, HideTimeMarker;
        public int DashboardPeriod = 1; // 0 Today, 1 Week, 2 Month
        public string CueMode;
        public string AnimationMode() => CueMode ?? CuePicker.RandomMode;
        public string Fields = "0,1,2,3", Monitor = "", Exe = "", Home = "";
        public double Fx = 7, Custom = 100, Month = 140;
        public Dictionary<string, int[]> Places = new Dictionary<string, int[]>();
        public static string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NOUN");
        public static string FileName => Path.Combine(Dir, "preferences.json");

        public string T(string zh, string en) => English ? en : zh;
        public int[] Keys() => (Fields ?? "").Split(',').Select(v => int.TryParse(v, out int n) ? n : -1).Where(n => n >= 0 && n <= 10).Distinct().DefaultIfEmpty(2).ToArray();
        public string Root => !String.IsNullOrWhiteSpace(Home) ? Home : Environment.GetEnvironmentVariable("CODEX_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
    }

    public class Window
    {
        public long End, Seen;
        public double Used;
        public bool Official;
        public double Left => Math.Max(0, 100 - Used);

        public bool Valid(long now) => Seen > 0 && End > now;
        public static Window Parse(Map m, long stamp, bool rpc, out int duration)
        {
            duration = (int)m.Num("windowDurationMins", m.Num("window_minutes", m.Num("window_duration_mins")));
            double used = m.Num("usedPercent", m.Num("used_percent", -1));
            long end = (long)m.Num("resetsAt", m.Num("resets_at"));
            return end > 0 && end < 253402300800 && stamp > 0 && used >= 0 && used <= 100 ? new Window
            {
                Seen = stamp,
                End = end,
                Used = used,
                Official = rpc
            }

            : null;
        }
    }

    public class State
    {
        public Window Five = new Window(), Week = new Window();
        public bool WeeklyOnly;
        public string Plan = "", LastModel = "";
        public Window MainWindow() => WeeklyOnly ? Week : Five;
        public int PeriodHours() => WeeklyOnly ? 168 : 5;
        public Dictionary<string, double[]> WeeklyClosed = new Dictionary<string, double[]>();
        public Dictionary<string, double[]> History() => WeeklyOnly ? WeeklyClosed : Closed;
        public Dictionary<string, double[]> Closed = new Dictionary<string, double[]>();
        public List<double> Samples = new List<double>();
        public List<string> SampleModels = new List<string>();
        public Dictionary<string, double> ModelSpend = new Dictionary<string, double>();
        public long CalibrationEnd;
        public double RunningUsd, PaidSince;
        public long BaselineEnd, LastPricedAt;
        public double Baseline = -1;
        PhaseEstimate fusion;
        public PhaseEstimate Fusion
        {
            get => fusion ?? (fusion = new PhaseEstimate());
            set => fusion = value;
        }
    }

    internal class PointData
    {
        public long At, Tokens;
        public long Input, Cached = -1;
        public bool HasCache => Input > 0 && Cached >= 0 && Cached <= Input;
        public double USD;
        public double[] CostParts;
        public Window Short, Long;
        public string Plan = "";
        public bool SingleWeek;
        public string AccountKey = "";
        public Dictionary<DateTime, long> Days;
        public string Model, Task;
        public bool Unknown, Start, Finish, Aborted;
        public void Quota(Map q, bool api)
        {
            if (q == null)
                return;
            string bucket = q.Str("limit_id") + q.Str("limitId");
            if (bucket != "" && bucket != "codex")
                return;
            Plan = (q.Str("planType") + q.Str("plan_type")).Trim().ToLowerInvariant();
            foreach (string key in new[]
            {
                "primary",
                "secondary"
            })
            {
                Window window = Window.Parse(q.Obj(key), At, api, out var span);
                if (span == 300)
                    Short = window;
                if (span == 10080)
                    Long = window;
            }
            // A malformed or unrecognised second window is not evidence of a weekly-only plan.
            SingleWeek = Long != null && Short == null &&
                (!q.TryGetValue("primary", out var first) || first == null ||
                 !q.TryGetValue("secondary", out var second) || second == null);
        }
    }

    internal class ModelCost
    {
        // Standard USD per million. Cached reads are a subset of input. Output includes reasoning.
        public static double Bill(string model, long input, long cached, long output, long writes, out bool unknown)
            => Bill(model, input, cached, output, writes, out unknown, out _);

        public static double Bill(string model, long input, long cached, long output, long writes, out bool unknown, out double[] parts)
        {
            parts = null;
            unknown = false;
            double i, c, o;
            switch (model ?? "")
            {
                case "gpt-6.3-astra":
                case "gpt-6.2-astra":
                    i = 8;
                    c = .4;
                    o = 40;
                    break;
                case "gpt-6-astra":
                    i = 10;
                    c = 1;
                    o = 50;
                    break;
                case "gpt-6.1-sol":
                case "gpt-6.2-sol":
                    i = 2;
                    c = .1;
                    o = 10;
                    break;
                case "gpt-6.1-terra":
                    i = 1;
                    c = .05;
                    o = 5;
                    break;
                case "gpt-6-luna":
                    i = .10;
                    c = .01;
                    o = .5;
                    break;
                default:
                    unknown = true;
                    return 0;
            }

            if (input > 272000)
            {
                i *= 2;
                c *= 2;
                o *= 1.5;
            }

            cached = Math.Min(input, Math.Max(0, cached));
            writes = Math.Min(input - cached, Math.Max(0, writes));
            parts = new[] { ((input - cached) * i + writes * i * .25) / 1e6, cached * c / 1e6, output * o / 1e6 };
            return ((input - cached) * i + cached * c + output * o + writes * i * .25) / 1000000;
        }
    }

    internal struct CacheUsage
    {
        public long Input, Hits;
        public bool Partial;
        public void Add(PointData row)
        {
            if (!row.HasCache) { Partial = true; return; }
            Input += row.Input;
            Hits += row.Cached;
        }

        public double Fraction => Input > 0 ? (double)Hits / Input : 0;
        public string Rate => Input > 0 ? (Fraction * 100).ToString("0.0") + "%" : "—";
    }

    internal class Engine
    {
        readonly Dictionary<DateTime, CacheUsage> cacheDays = new Dictionary<DateTime, CacheUsage>();
        long lastCacheAt;
        public CacheUsage LastCache { get; private set; }
        public CacheUsage LastTaskCache { get; private set; }
        public CacheUsage CacheBetween(DateTime first, DateTime last)
        {
            var sum = new CacheUsage();
            for (var d = first.Date; d <= last.Date; d = d.AddDays(1))
                if (cacheDays.TryGetValue(d, out var day))
                {
                    sum.Input += day.Input;
                    sum.Hits += day.Hits;
                    sum.Partial |= day.Partial;
                }
            return sum;
        }
        public readonly Preferences P;
        public State Data;
        public Dictionary<DateTime, long> CloudDays = new Dictionary<DateTime, long>();
        public Dictionary<DateTime, long> Hours = new Dictionary<DateTime, long>();
        readonly Dictionary<string, (long at, long count, double cost, bool unknown, CacheUsage cache)> Tasks =
            new Dictionary<string, (long, long, double, bool, CacheUsage)>();
        public string Model = "", RpcStatus = "", Stored = "", Note = "";
        public double LastTask = -1, LatestCost;
        public long TaskSize, LastToken, LastFinish, LastReset, LastSync, LastEvent;
        public int FileCount, Errors, UnknownCount;
        public long Total, Revision;
        readonly Dictionary<DateTime, double> dailyUsd = new Dictionary<DateTime, double>();
        public bool Unpriced(DateTime day) => dailyUsd.TryGetValue(day.Date, out double usd) && double.IsNaN(usd);
        public double? TokenValue(DateTime day)
        {
            if (!Ready || !dailyUsd.TryGetValue(day.Date, out double usd) || double.IsNaN(usd))
                return null;
            return usd * P.Fx;
        }

        public double? PrimaryValue(long now) => P.TokenPrimary ? TokenValue(Json.Local(now)) : Money(now);
        public bool Ready, BusyRead;
        public bool Active => Tasks.Any(v => Json.Now - v.Value.at < 1800);

        public double? Capacity
        {
            get
            {
                switch (P.Pricing)
                {
                    case 1:
                        return P.Month * Data.PeriodHours() / 720;
                    case 2:
                        return P.Custom;
                    case 3:
                        return Data.Samples.Count == 0 ? (double? )null : Data.Samples.Last() * P.Fx;
                    default:
                        if (Data.Samples.Count == 0)
                            return null;
                        return Data.Fusion.Combine(WeightedCapacity(), Data.MainWindow().Used) * P.Fx;
                }
            }
        }

        const int SampleLimit = 25, DriftSeconds = 300;

        double WeightedCapacity()
        {
            var s = Data;
            // Keep legacy ledgers on their original median until the next sample.
            string model = accountKey.Length == 0 ? Model : s.LastModel;
            bool tagged = s.SampleModels.Count == s.Samples.Count;
            var values = new (double usd, double weight)[s.Samples.Count];
            double total = 0;
            for (int i = 0; i < values.Length; i++)
            {
                double weight = tagged ? Math.Pow(.5, (values.Length - 1 - i) / 5d) : 1;
                if (tagged && !string.IsNullOrEmpty(model) && s.SampleModels[i] == model)
                    weight *= 3;
                values[i] = (s.Samples[i], weight);
                total += weight;
            }
            Array.Sort(values, (a, b) => a.usd.CompareTo(b.usd));
            double sum = 0;
            for (int i = 0; i < values.Length - 1; i++)
            {
                sum += values[i].weight;
                if (sum == total / 2)
                    return (values[i].usd + values[i + 1].usd) / 2;
                if (sum > total / 2)
                    return values[i].usd;
            }
            return values[values.Length - 1].usd;
        }

        void Calibrate(Window w)
        {
            var s = Data;
            // Compare to a fixed anchor so repeated small corrections cannot accumulate.
            if (s.CalibrationEnd == 0)
                s.CalibrationEnd = s.BaselineEnd;
            bool reset = s.Baseline < 0 || Math.Abs(s.CalibrationEnd - w.End) > DriftSeconds;
            if (reset)
            {
                s.CalibrationEnd = w.End;
                s.Fusion.Begin(w.End, w.Used);
            }
            else
            {
                if (s.Fusion.End == 0) s.Fusion.Begin(w.End, s.Baseline);
                double delta = w.Used - s.Baseline;
                if (delta < 3)
                    return;
                double sample = 100 * s.RunningUsd / delta;
                if (sample > 0 && sample < 100000)
                {
                    if (s.SampleModels.Count != s.Samples.Count)
                        s.SampleModels = Enumerable.Repeat("", s.Samples.Count).ToList();
                    var top = s.ModelSpend.OrderByDescending(pair => pair.Value).FirstOrDefault();
                    s.SampleModels.Add(top.Key ?? "");
                    s.Samples.Add(sample);
                    s.Fusion.Learn(delta, s.RunningUsd);
                    if (s.Samples.Count > SampleLimit)
                    {
                        s.Samples.RemoveAt(0);
                        s.SampleModels.RemoveAt(0);
                    }
                }
            }
            s.Baseline = w.Used;
            s.BaselineEnd = w.End;
            s.RunningUsd = 0;
            s.ModelSpend.Clear();
            s.Fusion.ClearPending();
        }

        public double? Money(long now)
        {
            var w = Data.MainWindow();
            var capacity = Capacity;
            if (!w.Valid(now) || !capacity.HasValue)
                return null;
            return Math.Max(0, capacity.Value * w.Left * .01 - (P.NoPredict || P.Pricing == 1 || P.Pricing == 2 ? 0 : Data.PaidSince * P.Fx));
        }

        public int Alert(long now)
        {
            var w = Data.MainWindow();
            if (P.NoWarn || !w.Valid(now))
                return 0;
            long seconds = w.End - now;
            return seconds <= 600 && w.Left > 5 ? 3 : seconds <= 1800 && w.Left > 15 ? 2 : seconds <= 3600 && w.Left > 30 ? 1 : 0;
        }

        readonly Dictionary<string, State> accounts = new Dictionary<string, State>();
        string accountKey = "";
        internal bool Previewing { get; private set; }
        internal bool WaitingForAccount => managed && (accountKey.Length == 0 || Previewing);
        internal bool MatchesAccount(string key) => managed && key.Length != 0 && key == accountKey;
        // In-memory only. Never restore a pending debit from an old process or another account.
        string interruptedAccount = "";
        bool managed;
        readonly State localView = new State();
        public string Ledger => LedgerFor(accountKey);
        string LedgerFor(string key) => Path.Combine(Preferences.Dir, "windows-" + Hash(P.Root)
            + (key.Length == 0 ? "" : "-" + key) + ".json");

        static string Hash(string s)
        {
            using (var h = System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(s.ToLowerInvariant())), 0, 8).Replace("-", "");
        }

        long priorPriced, priorSeen;
        public Engine(Preferences p, bool fresh = false, bool trackAccounts = false)
        {
            P = p;
            managed = trackAccounts && !p.DisableRpc;
            Data = managed ? localView : fresh ? new State() : Json.Load<State>(Ledger);
            priorPriced = Data.LastPricedAt;
            priorSeen = Data.MainWindow().Seen;
        }

        public void SetAccountMode(bool enabled)
        {
            if (managed == enabled) return;
            managed = enabled;
            SelectAccount("", true);
        }

        // The first identity read permits display only. The second one unlocks accounting.
        internal bool PreviewAccount(string key, long now)
        {
            if (!managed || accountKey.Length != 0 || key.Length != 64 || !key.All(Uri.IsHexDigit)) return false;
            if (!accounts.TryGetValue(key, out var state))
                accounts[key] = state = Json.Load<State>(LedgerFor(key));
            if (!state.MainWindow().Valid(now) || state.Samples.Count == 0) return false;
            SelectAccount(key);
            Previewing = true;
            return true;
        }

        public bool SelectAccount(string key, bool force = false)
        {
            Previewing = false;
            if (!force && accountKey == key) return false;
            if (key.Length != 0 && (key.Length != 64 || !key.All(Uri.IsHexDigit)))
                throw new ArgumentException("Invalid account key");
            bool resume = managed && !force && key.Length != 0 && key == interruptedAccount;
            interruptedAccount = managed && !force && key.Length == 0 ? accountKey : "";
            accountKey = key;
            if (!managed)
                Data = Json.Load<State>(Ledger);
            else if (key.Length == 0)
                Data = localView;
            else
            {
                if (!accounts.TryGetValue(key, out var state))
                    accounts[key] = state = Json.Load<State>(Ledger);
                Data = state;
                // Unconfirmed local spending across a switch cannot be attributed safely.
                Data.Baseline = -1;
                Data.CalibrationEnd = Data.BaselineEnd = Data.LastPricedAt = 0;
                Data.ModelSpend.Clear();
                Data.Fusion.ClearPending();
                Data.RunningUsd = 0;
                if (!resume) Data.PaidSince = 0;
            }
            priorPriced = Data.LastPricedAt;
            priorSeen = Data.MainWindow().Seen;
            CloudDays.Clear();
            LastSync = LastReset = 0;
            Revision++;
            return true;
        }

        public void Persist()
        {
            if (WaitingForAccount) return;
            try
            {
                Json.Save(Ledger, Data);
                Stored = "";
            }
            catch
            {
                Stored = P.T("无法保存历史", "Cannot save history");
            }
        }

        public long Day(DateTime d) => Hours.Where(k => k.Key.Date == d.Date).Sum(k => k.Value);
        public double UsedIn(long a, long b, out double loss, out int n)
        {
            int count = 0;
            double sum = 0;
            loss = 0;
            bool known = true;
            foreach (var row in Data.History())
            {
                if (!long.TryParse(row.Key, out long end) || end < a || end >= b)
                    continue;
                sum += row.Value[0];
                count++;
                if (row.Value[1] < 0)
                    known = false;
                else
                    loss += row.Value[1];
            }

            n = count;
            if (!known || n == 0)
                loss = -1;
            return count > 0 ? sum / count : -1;
        }

        readonly Queue<(long, long)> recent = new Queue<(long, long)>();
        public double Speed(long now)
        {
            while (recent.Count > 0 && recent.Peek().Item1 <= now - 10)
                recent.Dequeue();
            return recent.Sum(e => e.Item2) / 10d;
        }

        public void Accept(PointData e, bool live)
        {
            // Only a verified RPC observation may close a calibration segment.
            // Session logs carry no trustworthy account identity.
            bool localOnly = managed && accountKey.Length != 0 && e.AccountKey.Length == 0;
            if (managed && e.AccountKey.Length != 0) SelectAccount(e.AccountKey);
            var s = Data;
            long at = e.At;
            var latest = s.Five.Seen > s.Week.Seen ? s.Five : s.Week;
            var observed = e.Short ?? e.Long;
            bool current = !localOnly && observed != null && (at > latest.Seen ||
                (at == latest.Seen && live && (observed.Official || !latest.Official)));
            if (current)
            {
                bool changedPlan = e.Plan.Length > 0 && s.Plan.Length > 0 && s.Plan != e.Plan;
                // A partial local record must not displace a still-valid short window.
                bool weekly = e.Short == null && (s.WeeklyOnly ||
                    e.SingleWeek && (observed.Official || changedPlan || !s.Five.Valid(at)));
                if (changedPlan || weekly != s.WeeklyOnly)
                {
                    // Never settle an old subscription as a reset or reuse its calibration.
                    s.Five = new Window();
                    s.Week = new Window();
                    s.WeeklyOnly = weekly;
                    s.Samples.Clear();
                    s.Fusion = new PhaseEstimate();
                    s.SampleModels.Clear();
                    s.ModelSpend.Clear();
                    s.RunningUsd = s.PaidSince = 0;
                    s.BaselineEnd = s.CalibrationEnd = 0;
                    s.Baseline = -1;
                    LastReset = 0;
                }
                if (e.Plan.Length > 0) s.Plan = e.Plan;
            }
            var old = s.MainWindow();
            if (e.Start && e.Task != null)
                Tasks[e.Task] = (at, 0, 0, false, default);
            if (e.Tokens > 0)
            {
                if (e.Unknown)
                    UnknownCount++;
                var dt = Json.Local(at);
                // Local usage follows the same deduplicated stream as Hours, independent of RPC.
                cacheDays.TryGetValue(dt.Date, out var cache);
                cache.Add(e);
                cacheDays[dt.Date] = cache;
                if (at >= lastCacheAt)
                {
                    lastCacheAt = at;
                    LastCache = e.HasCache ? new CacheUsage { Input = e.Input, Hits = e.Cached } : default;
                }
                dailyUsd.TryGetValue(dt.Date, out double spent);
                dailyUsd[dt.Date] = e.Unknown ? double.NaN : spent + e.USD;
                var key = dt.Date.AddHours(dt.Hour);
                Hours.TryGetValue(key, out var n);
                Hours[key] = n + e.Tokens;
                Total += e.Tokens;
                if (e.Task != null)
                {
                    Tasks.TryGetValue(e.Task, out var task);
                    task.cache.Add(e);
                    Tasks[e.Task] = (at, task.count + e.Tokens, task.cost + e.USD, task.unknown || e.Unknown, task.cache);
                    if (at >= LastToken)
                        TaskSize = task.count + e.Tokens;
                }

                if (at >= LastToken)
                {
                    LastToken = at;
                    Model = e.Model ?? "";
                }

                if (live && at >= Json.Now - 10)
                {
                    recent.Enqueue((at, e.Tokens));
                    LastEvent = at;
                    LatestCost = e.USD;
                }

                bool attributable = managed ? live && !WaitingForAccount : live || at > Math.Max(priorPriced, priorSeen);
                if (attributable && at >= old.Seen && old.End > at)
                {
                    s.RunningUsd += e.USD;
                    s.Fusion.Add(e);
                    if (e.USD > 0 && !string.IsNullOrEmpty(e.Model))
                    {
                        s.ModelSpend.TryGetValue(e.Model, out double amount);
                        s.ModelSpend[e.Model] = amount + e.USD;
                    }
                    if (at > old.Seen)
                        s.PaidSince += e.USD;
                    s.LastPricedAt = at;
                }
            }

            if (e.Finish && e.Task != null && Tasks.TryGetValue(e.Task, out var fin))
            {
                Tasks.Remove(e.Task);
                if (live && at >= Json.Now - 15 && fin.count > 0)
                {
                    LastTask = fin.unknown ? -1 : fin.cost * P.Fx;
                    LastTaskCache = e.Aborted ? default : fin.cache;
                    LastFinish = at;
                }
            }

            if (localOnly)
            {
                if (e.Short != null && at >= localView.Five.Seen)
                {
                    localView.Five = e.Short;
                    localView.WeeklyOnly = false;
                }
                if (e.Long != null && at >= localView.Week.Seen)
                {
                    localView.Week = e.Long;
                    if (e.SingleWeek && !localView.Five.Valid(at)) localView.WeeklyOnly = true;
                }
                Revision++;
                return;
            }
            if (!s.WeeklyOnly && e.Long != null && (at > s.Week.Seen || at == s.Week.Seen && (e.Long.Official || !s.Week.Official)))
                s.Week = e.Long;
            var w = s.WeeklyOnly ? e.Long : e.Short;
            if (w != null && (live || at > old.Seen) && at >= old.Seen && (at > old.Seen || w.Official || !old.Official))
            {
                bool changed = old.End != w.End;
                if (changed && old.Seen > 0 && at >= old.End && w.End > old.End)
                {
                    if (!P.NoLoss && !s.History().ContainsKey(old.End.ToString()) && old.End > old.Seen && old.End - old.Seen <= s.PeriodHours() * 3600)
                        s.History()[old.End.ToString()] = new[]
                        {
                            old.Used,
                            Capacity.HasValue ? old.Left * .01 * Capacity.Value : -1d,
                            (double)old.Seen
                        };
                    if (live && at >= Json.Now - 60)
                        LastReset = at;
                }

                if (w.Valid(at) && (!managed || accountKey.Length != 0))
                {
                    if (managed && s.ModelSpend.Count > 0)
                        s.LastModel = s.ModelSpend.OrderByDescending(pair => pair.Value).First().Key;
                    Calibrate(w);
                }

                // An identical account snapshot (including after a brief outage) does not
                // confirm that the server has reflected the intervening local spend.
                if (!managed || changed || w.Used != old.Used || !old.Valid(at))
                    s.PaidSince = 0;
                if (s.WeeklyOnly) s.Week = w;
                else s.Five = w;
            }

            Revision++;
        }
    }
}
