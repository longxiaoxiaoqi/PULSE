using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Globalization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Noun
{
    internal sealed class LogReader
    {
        sealed class Cursor
        {
            public long Pos, Mark, Size;
            public bool Modern;
            public string Model = "", Turn;
            public PointData Legacy;
            public long LegacyPoll, LegacyInput, LegacyOutput;
            public string LegacyId;
        }

        long poll;
        public int Errors, Files;
        readonly Dictionary<string, Cursor> cursors = new Dictionary<string, Cursor>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> ids = new HashSet<string>();
        readonly string root;
        public LogReader(string home)
        {
            root = home;
        }

        // Read complete JSONL records only. Discard large content records without allocating their text.
        readonly byte[] block = new byte[65536];
        static bool Wanted(string header) => header.Contains("\"token_count\"") || header.Contains("\"token_usage_record\"") || header.Contains("\"turn_context\"") || header.Contains("\"task_started\"") || header.Contains("\"task_complete\"") || header.Contains("\"turn_aborted\"");
        void Lines(string file, Cursor cursor, Action<string> consume)
        {
            using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan))
            {
                if (f.Length < cursor.Pos)
                {
                    cursor.Pos = 0;
                    cursor.Mark = 0;
                    cursor.Legacy = null;
                    cursor.Modern = false;
                }

                long pos = f.Position = cursor.Pos;
                using (var line = new MemoryStream(2048))
                {
                    int got;
                    bool skip = false;
                    while ((got = f.Read(block, 0, block.Length)) > 0)
                    {
                        int start = 0;
                        while (start < got)
                        {
                            int end = Array.IndexOf(block, (byte)10, start, got - start);
                            int stop = end < 0 ? got : end;
                            if (stop - start + line.Length > 2097152)
                                skip = true;
                            if (!skip && line.Length == 0 && stop - start >= 210 && !Wanted(Encoding.UTF8.GetString(block, start, 210)))
                                skip = true;
                            if (!skip)
                                line.Write(block, start, stop - start);
                            if (end < 0)
                                break;
                            if (!skip && line.Length > 0)
                            {
                                var buf = line.GetBuffer();
                                var header = Encoding.UTF8.GetString(buf, 0, Math.Min(210, (int)line.Length));
                                if (Wanted(header))
                                    consume(Encoding.UTF8.GetString(buf, 0, (int)line.Length).TrimStart('\ufeff'));
                            }

                            cursor.Pos = pos + end + 1;
                            skip = false;
                            line.SetLength(0);
                            start = end + 1;
                        }

                        pos += got;
                    }
                }

                cursor.Size = pos;
            }
        }

        public List<PointData> Poll()
        {
            poll++;
            var list = new List<PointData>();
            Files = 0;
            foreach (var dir in new[]
            {
                "sessions",
                "archived_sessions"
            })
            {
                string folder = Path.Combine(root, dir);
                if (!Directory.Exists(folder))
                    continue;
                try
                {
                    foreach (var path in Directory.EnumerateFiles(folder, "*.jsonl", SearchOption.AllDirectories))
                    {
                        try
                        {
                            var file = new FileInfo(path);
                            if (file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-370))
                                continue;
                            Files++;
                            string key = file.Name;
                            if (!cursors.TryGetValue(key, out var cur))
                                cursors[key] = cur = new Cursor
                                {
                                    Turn = key
                                };
                            if (cur.Size == file.Length && cur.Pos <= file.Length)
                                continue;
                            Lines(path, cur, s =>
                            {
                                try
                                {
                                    Parse(Json.Read(s), key, cur, list);
                                }
                                catch
                                {
                                    Errors++;
                                }
                            });
                        }
                        catch (IOException)
                        {
                            Errors++;
                        }
                        catch (UnauthorizedAccessException)
                        {
                            Errors++;
                        }
                    }
                }
                catch (Exception)
                {
                    Errors++;
                }
            }

            return list.OrderBy(e => e.At).ToList();
        }

        void Parse(Map r, string id, Cursor c, List<PointData> list)
        {
            var p = r.Obj("payload");
            if (p == null)
                return;
            string type = r.Str("type");
            if (type == "turn_context")
            {
                c.Model = p.Str("model");
                return;
            }

            var k = type == "event_msg" ? p.Str("type") : type;
            if (!DateTimeOffset.TryParse(r.Str("timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt))
                return;
            var at = dt.ToUnixTimeSeconds();
            if (at > Json.Now + 600 || at <= 0)
                return;
            var e = new PointData
            {
                At = at,
                Task = c.Turn,
                Model = c.Model
            };
            if (k == "task_started")
            {
                c.Legacy = null;
                c.Turn = id + ":" + p.Str("turn_id");
                e.Task = c.Turn;
                e.Start = true;
                list.Add(e);
                return;
            }

            if (k == "task_complete" || k == "turn_aborted")
            {
                e.Finish = true;
                e.Aborted = k == "turn_aborted";
                list.Add(e);
                return;
            }

            Map u;
            bool modern = k == "token_usage_record";
            long total = 0;
            if (modern)
            {
                u = p.Obj("usage");
                // The response may use a different model without changing the turn context.
                string responseModel = p.Str("model");
                if (!string.IsNullOrWhiteSpace(responseModel))
                    e.Model = responseModel;
            }
            else if (k == "token_count")
            {
                e.Quota(p.Obj("rate_limits"), false);
                Map info = p.Obj("info");
                total = (long)info.Obj("total_token_usage").Num("total_tokens");
                u = info.Obj("last_token_usage");
                if (c.Modern || total > 0 && c.Mark == total || u == null)
                {
                    list.Add(e);
                    return;
                }
            }
            else
                return;
            long input = (long)u.Num("input_tokens"), output = (long)u.Num("output_tokens");
            e.Tokens = (long)u.Num("total_tokens", input + output);
            // Invalid placeholders must not claim a response ID or disable legacy accounting.
            if (e.Tokens <= 0 || input < 0 || output < 0)
            {
                if (!modern)
                {
                    e.Tokens = 0;
                    list.Add(e);
                }
                return;
            }
            e.Input = input;
            if (long.TryParse(u.Str("cached_input_tokens"), out var cached))
                e.Cached = cached;
            e.USD = ModelCost.Bill(e.Model, input, (long)u.Num("cached_input_tokens"), output, (long)u.Num("cache_write_input_tokens"), out e.Unknown, out e.CostParts);
            string rid = p.Str("response_id");
            if (modern)
            {
                c.Modern = true;
                var prior = c.Legacy;
                c.Legacy = null;
                if (rid.Length > 0 && !ids.Add(rid)) return;
                // The first response can follow its legacy counter, even across two Polls.
                // Prefer explicit IDs. Without one, require a nearby matching usage in this turn.
                if (prior != null && prior.Task == e.Task && prior.Tokens == e.Tokens &&
                    (rid.Length > 0 && c.LegacyId.Length > 0 ? rid == c.LegacyId :
                        Math.Abs(prior.At - at) <= 2 &&
                        (c.LegacyInput < 0 || c.LegacyInput == input) &&
                        (c.LegacyOutput < 0 || c.LegacyOutput == output)))
                {
                    if (c.LegacyPoll != poll) return; // already delivered; never mutate a prior batch
                    // Leave the quota and timestamp on the original row. Price the usage
                    // with the actual response model before the engine sees the batch.
                    prior.Model = e.Model;
                    prior.USD = e.USD;
                    prior.CostParts = e.CostParts;
                    if (e.HasCache)
                    {
                        prior.Input = e.Input;
                        prior.Cached = e.Cached;
                    }
                    prior.Unknown = e.Unknown;
                    return;
                }
            }
            else
            {
                if (total > 0) c.Mark = total;
                c.Legacy = e;
                c.LegacyId = rid;
                c.LegacyPoll = poll;
                c.LegacyInput = (long)u.Num("input_tokens", -1);
                c.LegacyOutput = (long)u.Num("output_tokens", -1);
            }
            list.Add(e);
        }
    }

    internal static class Rpc
    {
        public static string Find(Preferences p)
        {
            if (!string.IsNullOrWhiteSpace(p.Exe))
                return File.Exists(p.Exe) && Path.GetExtension(p.Exe).Equals(".exe", StringComparison.OrdinalIgnoreCase) ? p.Exe : null;
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var roots = new List<string>
            {
                Path.Combine(home, @".local\bin"),
                Path.Combine(home, @".codex\bin"),
                Path.Combine(home, @"AppData\Local\Microsoft\WindowsApps")
            };
            foreach (var name in new[]
            {
                "Codex",
                "ChatGPT"
            })
            {
                try
                {
                    foreach (var app in Process.GetProcessesByName(name))
                    {
                        using (app)
                        {
                            var dir = Path.GetDirectoryName(app.MainModule.FileName);
                            if (dir.IndexOf("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) >= 0)
                                roots.Add(Path.Combine(dir, "resources"));
                        }
                    }
                }
                catch
                {
                }
            }

            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                string clean = dir.Trim(' ', '"');
                if (!Path.IsPathRooted(clean) || clean.StartsWith(@"\\"))
                    continue;
                roots.Add(clean);
                if (clean.EndsWith("npm", StringComparison.OrdinalIgnoreCase))
                {
                    roots.Add(Path.Combine(clean, @"node_modules\@openai\codex\node_modules\@openai\codex-win32-x64\vendor\x86_64-pc-windows-msvc\codex"));
                    roots.Add(Path.Combine(clean, @"node_modules\@openai\codex\vendor\x86_64-pc-windows-msvc\codex"));
                }
            }

            try
            {
                string ext = Path.Combine(home, @".vscode\extensions");
                if (Directory.Exists(ext))
                    foreach (var folder in Directory.GetDirectories(ext, "openai.chatgpt-*").OrderByDescending(x => x))
                        roots.Add(Path.Combine(folder, @"bin\windows-x86_64"));
            }
            catch
            {
            }

            return FindExecutable(roots, RegisteredCodexLocations);
        }

        // At sign-in the desktop process may not exist and its resources are not on PATH.
        static IEnumerable<string> RegisteredCodexLocations()
        {
            var type = Type.GetType("Windows.Management.Deployment.PackageManager, Windows.Management.Deployment, ContentType=WindowsRuntime", true);
            dynamic manager = Activator.CreateInstance(type);
            foreach (dynamic package in manager.FindPackagesForUser("", "OpenAI.Codex_2p2nqsd0c76g0"))
                yield return (string)package.InstalledLocation.Path;
        }

        internal static string FindExecutable(IEnumerable<string> roots, Func<IEnumerable<string>> packages)
        {
            var existing = roots.Select(dir => Path.Combine(dir, "codex.exe")).FirstOrDefault(File.Exists);
            if (existing != null) return existing;
            try
            {
                foreach (string location in packages())
                {
                    if (string.IsNullOrWhiteSpace(location) || !Path.IsPathRooted(location)) continue;
                    var path = Path.Combine(location, @"app\resources\codex.exe");
                    if (File.Exists(path)) return path;
                }
            }
            catch (Exception)
            {
                // Package registration may still be in progress. Let the normal retry run.
            }
            return null;
        }

        internal static PointData Decode(Map packet)
        {
            var result = packet.Obj("result");
            var q = result.Obj("rateLimitsByLimitId").Obj("codex") ?? result.Obj("rateLimits");
            var data = new PointData
            {
                At = Json.Now
            };
            data.Quota(q, true);
            return data.Short == null && data.Long == null ? null : data;
        }

        internal static Dictionary<DateTime, long> ReadDays(Map packet)
        {
            var days = new Dictionary<DateTime, long>();
            var result = packet.Obj("result");
            if (result != null && result.TryGetValue("dailyUsageBuckets", out var rows) && rows is System.Collections.IEnumerable seq)
            {
                foreach (var item in seq)
                {
                    var row = item as Map;
                    if (DateTime.TryParseExact(row.Str("startDate"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                    {
                        double n = row.Num("tokens", -1);
                        if (n >= 0 && n < 1e15)
                            days[day] = (long)n;
                    }
                }
            }

            return days;
        }

        internal static string Identity(Map packet)
        {
            var account = packet.Obj("result").Obj("account");
            string email = account.Str("email").Trim().ToLowerInvariant();
            if (account.Str("type") != "chatgpt" || email.Length == 0) return "";
            // The current app-server schema exposes a workspace name, not a stable workspace ID.
            string workspace = account.Str("workspaceName").Trim();
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(
                    "pulse-account-v1\0" + email + "\0" + workspace))).Replace("-", "");
        }

        public static async Task<PointData> Query(string exe, string home, bool withDays = false, int timeoutMs = 20000,
            Action<string> identified = null, Action<PointData> confirmed = null)
        {
            if (exe == null)
                return null;
            var cfg = new ProcessStartInfo(exe, "app-server")
            {
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false)
            };
            cfg.EnvironmentVariables["CODEX_HOME"] = home;
            using (var proc = new Process
            {
                StartInfo = cfg
            })
            {
                proc.Start();
                try
                {
                    proc.ErrorDataReceived += (o, e) =>
                    {
                    };
                    proc.BeginErrorReadLine();
                    var writer = proc.StandardInput;
                    writer.WriteLine("{\"method\":\"initialize\",\"id\":1,\"params\":{\"clientInfo\":{\"name\":\"pulse_windows\",\"title\":\"PULSE\",\"version\":\"1.5.0\"}}}");
                    writer.Flush();
                    var watch = Stopwatch.StartNew();
                    PointData quota = null;
                    Dictionary<DateTime, long> days = null;
                    string identity = "";
                    bool verified = false;
                    void ReadIdentity(int id)
                    {
                        writer.WriteLine("{\"method\":\"account/read\",\"id\":" + id + ",\"params\":{\"refreshToken\":false}}");
                        writer.Flush();
                    }
                    for (int n = 0; n < 120 && watch.ElapsedMilliseconds < timeoutMs; n++)
                    {
                        var read = proc.StandardOutput.ReadLineAsync();
                        if (await Task.WhenAny(read, Task.Delay(Math.Max(1, timeoutMs - (int)watch.ElapsedMilliseconds))) != read)
                            break;
                        string line = await read;
                        if (line == null)
                            break;
                        if (!line.StartsWith("{"))
                            continue;
                        Map msg = Json.Read(line);
                        string id = msg.Str("id");
                        if (identity.Length > 0 && msg.Str("method") == "account/updated") return null;
                        if (msg.Obj("error") != null && id != "4")
                            return verified ? quota : null;
                        if (id == "1")
                        {
                            writer.WriteLine("{\"method\":\"initialized\",\"params\":{}}");
                            ReadIdentity(4);
                        }
                        else if (id == "4")
                        {
                            identity = Identity(msg);
                            identified?.Invoke(identity);
                            writer.WriteLine("{\"method\":\"account/rateLimits/read\",\"id\":2}");
                            writer.Flush();
                        }
                        else if (id == "2")
                        {
                            quota = Decode(msg);
                            if (quota == null || identity.Length == 0) return quota;
                            ReadIdentity(5);
                        }
                        else if (id == "5" && quota != null)
                        {
                            if (identity != Identity(msg)) return null;
                            quota.AccountKey = identity;
                            verified = true;
                            confirmed?.Invoke(quota);
                            if (!withDays) return quota;
                            // Give optional statistics their own budget after publishing the quota.
                            watch.Restart();
                            writer.WriteLine("{\"method\":\"account/usage/read\",\"id\":3}");
                            writer.Flush();
                        }
                        else if (id == "3" && verified)
                        {
                            days = ReadDays(msg);
                            ReadIdentity(6);
                        }
                        else if (id == "6" && verified && days != null)
                        {
                            if (identity != Identity(msg)) return null;
                            quota.Days = days;
                            return quota;
                        }
                    }

                    return verified ? quota : null;
                }
                finally
                {
                    try
                    {
                        proc.StandardInput.Close();
                    }
                    catch
                    {
                    }

                    try
                    {
                        if (!proc.WaitForExit(700))
                            proc.Kill();
                    }
                    catch
                    {
                    }
                }
            }
        }
    }
}
