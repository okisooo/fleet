using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace FleetPanel
{
    /// <summary>panel.json, written by the tray (panel_model.py). The panel only lays it out.</summary>
    internal sealed class PanelData
    {
        public double Ts;
        // Compare every field except the collection timestamp. Freshness, account
        // status and coverage timestamps remain part of the displayed content.
        public string ContentKey;
        public int Live;
        public int Cached;
        public List<Provider> Providers = new List<Provider>();
        /// <summary>Every upcoming reset and expiry across accounts, soonest first.</summary>
        public List<ResetLine> Resets = new List<ResetLine>();
        /// <summary>Each account's waiting reset tokens, the soonest to expire first.</summary>
        public List<TokenSummary> Tokens = new List<TokenSummary>();
        public List<Inactive> Inactive = new List<Inactive>();
        public List<Known> Known = new List<Known>();
        public Dictionary<string, string> ApiAccounts = new Dictionary<string, string>();
        public HashSet<string> DisabledApiAccounts = new HashSet<string>();
        public string Units = "used", TrayIcon = "xo-meter";
        public bool Alerts = true, Cost = true;
        public Summary Summary;
        public List<Provider> History = new List<Provider>();
        public double? LogFiles, PendingFiles, SkippedArchives;

        public static PanelData Load(string path)
        {
            var text = File.ReadAllText(path);
            var serializer = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
            var root = serializer.DeserializeObject(text)
                as Dictionary<string, object>;
            var data = new PanelData();
            if (root == null)
            {
                return data;
            }
            data.Ts = Num(root, "ts") ?? 0;
            data.Live = (int)(Num(root, "live") ?? 0);
            data.Cached = (int)(Num(root, "cached") ?? 0);
            if (root.TryGetValue("settings", out var s) && s is Dictionary<string, object> settings)
            {
                data.Units = Str(settings, "units") == "left" ? "left" : "used";
                var icon = Str(settings, "tray_icon");
                if (icon != "") data.TrayIcon = icon;
                data.Alerts = !(settings.TryGetValue("alerts", out var a) && a is bool on && !on);
                data.Cost = !(settings.TryGetValue("cost", out var k) && k is bool shown && !shown);
            }
            if (root.TryGetValue("summary", out var sm) && sm is Dictionary<string, object> summary)
            {
                data.Summary = new Summary
                {
                    Today = Num(summary, "today"), Week = Num(summary, "week"), Month = Num(summary, "month"),
                    State = Str(summary, "state"),
                    Estimated = summary.TryGetValue("estimated", out var es) && es is bool est && est,
                };
            }
            foreach (var item in List(root, "providers"))
            {
                var p = new Provider
                {
                    Id = Str(item, "id"), Name = Str(item, "name"), Icon = Str(item, "icon"), Mark = Str(item, "mark"),
                    Plan = Str(item, "plan"), Detail = Str(item, "detail"), Kind = Str(item, "kind"),
                    Note = Str(item, "note"),
                    Groups = ParseGroups(item, "groups"), AllGroups = ParseGroups(item, "all_groups"),
                };
                if (item.TryGetValue("account", out var ac) && ac is Dictionary<string, object> account)
                    p.AccountMode = Str(account, "mode");
                if (item.TryGetValue("freshness", out var f) && f is Dictionary<string, object> fresh)
                {
                    p.FreshKind = Str(fresh, "kind");
                    p.FreshReason = Str(fresh, "reason");
                    p.FreshAt = Num(fresh, "at");
                    p.FreshStale = fresh.TryGetValue("stale", out var st) && st is bool stale && stale;
                }
                if (item.TryGetValue("balance", out var b) && b is Dictionary<string, object> balance)
                {
                    p.Balance = new Balance
                    {
                        Value = Str(balance, "value"), Label = Str(balance, "label"),
                        Low = balance.TryGetValue("low", out var low) && low is bool isLow && isLow,
                    };
                }
                if (item.TryGetValue("glance", out var gl) && gl is Dictionary<string, object> glance
                    && glance.TryGetValue("row", out var gr) && gr is Dictionary<string, object> glanceRow)
                {
                    p.Glance = new Glance
                    {
                        Row = ParseRow(glanceRow),
                        Blocked = glance.TryGetValue("blocked", out var bl) && bl is bool blocked && blocked,
                    };
                    foreach (var a in List(glance, "alerts"))
                    {
                        p.Glance.Alerts.Add(new GlanceAlert { Kind = Str(a, "kind"), Label = Str(a, "label"), At = Num(a, "at") });
                    }
                }
                if (item.TryGetValue("spend", out var sp) && sp is Dictionary<string, object> spend)
                {
                    p.Spend = ParseSpend(spend);
                }
                if (item.TryGetValue("gpu", out var gp) && gp is Dictionary<string, object> gpu)
                {
                    p.Gpu = ParseGpu(gpu);
                }
                data.Providers.Add(p);
            }
            foreach (var item in List(root, "resets"))
            {
                var line = new ResetLine
                {
                    Id = Str(item, "id"), Name = Str(item, "name"), Icon = Str(item, "icon"), Mark = Str(item, "mark"),
                    Kind = Str(item, "kind"), State = Str(item, "state"), Value = Str(item, "value"),
                    At = Num(item, "at") ?? 0,
                };
                if (item.TryGetValue("labels", out var labels) && labels is IEnumerable names && !(labels is string))
                {
                    foreach (var name in names)
                    {
                        if (name != null) line.Labels.Add(Convert.ToString(name, CultureInfo.InvariantCulture));
                    }
                }
                if (line.At > 0) data.Resets.Add(line);
            }
            foreach (var item in List(root, "tokens"))
            {
                var waiting = new TokenSummary
                {
                    Id = Str(item, "id"), Name = Str(item, "name"), Icon = Str(item, "icon"), Mark = Str(item, "mark"),
                    Count = (int)(Num(item, "count") ?? 0), Usable = (int)(Num(item, "usable") ?? 0), Next = Num(item, "next"),
                    Tokens = Expiries(item),
                };
                if (waiting.Count > 0) data.Tokens.Add(waiting);
            }
            foreach (var item in List(root, "inactive"))
            {
                data.Inactive.Add(new Inactive
                {
                    Id = Str(item, "id"),
                    Name = Str(item, "name"), Icon = Str(item, "icon"), Mark = Str(item, "mark"),
                    Label = Str(item, "label"), Tooltip = Str(item, "tooltip"), Action = Str(item, "action"),
                });
            }
            foreach (var item in List(root, "known"))
            {
                data.Known.Add(new Known
                {
                    Id = Str(item, "id"), Name = Str(item, "name"),
                    Hidden = item.TryGetValue("hidden", out var h) && h is bool hidden && hidden,
                });
            }
            foreach (var item in List(root, "api_accounts"))
            {
                data.ApiAccounts[Str(item, "id")] = Str(item, "source");
                if (item.TryGetValue("enabled", out var en) && en is bool enabled && !enabled)
                    data.DisabledApiAccounts.Add(Str(item, "id"));
            }
            foreach (var item in List(root, "history"))
            {
                if (item.TryGetValue("spend", out var sp) && sp is Dictionary<string, object> spend)
                    data.History.Add(new Provider { Id = Str(item, "id"), Name = Str(item, "name"),
                        Icon = Str(item, "icon"), Mark = Str(item, "mark"), Spend = ParseSpend(spend) });
            }
            if (root.TryGetValue("coverage", out var cv) && cv is Dictionary<string, object> coverage)
            {
                data.LogFiles = Num(coverage, "files"); data.PendingFiles = Num(coverage, "pending_files");
                data.SkippedArchives = Num(coverage, "skipped_zst");
            }
            root.Remove("ts");
            data.ContentKey = serializer.Serialize(root);
            return data;
        }

        private static List<Group> ParseGroups(Dictionary<string, object> provider, string key) =>
            List(provider, key).Select(group => new Group
            {
                Title = Str(group, "title"),
                Rows = List(group, "rows").Select(ParseRow).ToList(),
            }).ToList();

        private static Row ParseRow(Dictionary<string, object> r) => new Row
        {
            Label = Str(r, "label"), Short = Str(r, "short"), Pct = Num(r, "pct"), Value = Str(r, "value"),
            ResetAt = Num(r, "reset_at"), Elapsed = Num(r, "elapsed"), Reserve = Num(r, "reserve"),
            RunoutAt = Num(r, "runout_at"), State = Str(r, "state"), Rate = Num(r, "rate"),
            Amount = Num(r, "amount"), AmountTotal = Num(r, "amount_total"),
            Count = (int)(Num(r, "count") ?? 0), Usable = (int)(Num(r, "usable") ?? 0), Tokens = Expiries(r),
            Since = Num(r, "since"), Today = Num(r, "today"),
        };

        /// <summary>A reset-token list: [{"expires", "count"}], soonest first.</summary>
        private static List<TokenExpiry> Expiries(Dictionary<string, object> map)
        {
            var expiries = new List<TokenExpiry>();
            foreach (var t in List(map, "tokens"))
            {
                var at = Num(t, "expires");
                if (at != null) expiries.Add(new TokenExpiry { Expires = at.Value, Count = Math.Max(1, (int)(Num(t, "count") ?? 1)), Kind = Str(t, "kind") });
            }
            expiries.Sort((a, b) => a.Expires.CompareTo(b.Expires));
            return expiries;
        }

        private static Spend ParseSpend(Dictionary<string, object> map)
        {
            var spend = new Spend
            {
                Today = Totals(map, "today"), Window = Totals(map, "window"), Week = Totals(map, "week"),
                Month = Totals(map, "month"), WindowLabel = Str(map, "window_label"),
                Estimated = map.TryGetValue("estimated", out var e) && e is bool estimated && estimated,
            };
            if (map.TryGetValue("rate", out var r) && r is Dictionary<string, object> rate)
            {
                spend.CostPerHour = Num(rate, "cost_per_hour");
                spend.TokensPerMin = Num(rate, "tokens_per_min");
            }
            if (map.TryGetValue("hourly", out var h) && h is IEnumerable hours && !(h is string))
            {
                foreach (var v in hours)
                {
                    try { spend.Hourly.Add(Convert.ToDouble(v ?? 0, CultureInfo.InvariantCulture)); }
                    catch (Exception) { spend.Hourly.Add(0); }
                }
            }
            foreach (var m in List(map, "models"))
            {
                spend.Models.Add(new Share { Name = Str(m, "name"), Cost = Num(m, "cost") ?? 0, Part = Num(m, "share") ?? 0, Tokens = Num(m, "tokens") ?? 0 });
            }
            foreach (var m in List(map, "projects"))
            {
                spend.Projects.Add(new Share { Name = Str(m, "name"), Cost = Num(m, "cost") ?? 0, Part = Num(m, "share") ?? 0 });
            }
            foreach (var day in List(map, "daily"))
                spend.Daily.Add(new Day { Label = Str(day, "day"), Cost = Num(day, "cost") ?? 0, Tokens = Num(day, "tokens") ?? 0 });
            spend.Unpriced = Num(map, "unpriced") ?? 0;
            return spend;
        }

        private static Totals Totals(Dictionary<string, object> map, string key)
        {
            if (!map.TryGetValue(key, out var value) || !(value is Dictionary<string, object> t))
            {
                return null;
            }
            return new Totals
            {
                Cost = Num(t, "cost") ?? 0, Tokens = Num(t, "tokens") ?? 0, Input = Num(t, "input") ?? 0,
                Output = Num(t, "output") ?? 0, CacheRead = Num(t, "cache_read") ?? 0,
                CacheWrite = Num(t, "cache_write") ?? 0,
            };
        }

        private static Gpu ParseGpu(Dictionary<string, object> map)
        {
            var gpu = new Gpu
            {
                Balance = Num(map, "balance"), SpendHr = Num(map, "spend_hr"), HoursLeft = Num(map, "hours_left"),
                Today = Num(map, "today"), Month = Num(map, "month"), Alert = Str(map, "alert"),
                Running = (int)(Num(map, "running") ?? 0),
                Low = map.TryGetValue("low", out var low) && low is bool isLow && isLow,
                Stale = map.TryGetValue("stale", out var stale) && stale is bool isStale && isStale,
            };
            foreach (var pod in List(map, "pods"))
            {
                gpu.Pods.Add(new Pod
                {
                    Name = Str(pod, "name"), GpuName = Str(pod, "gpu"), Status = Str(pod, "status"),
                    Count = (int)(Num(pod, "count") ?? 0), CostHr = Num(pod, "cost_hr"), Uptime = Num(pod, "uptime"),
                    Running = pod.TryGetValue("running", out var r) && r is bool on && on,
                });
            }
            return gpu;
        }

        private static IEnumerable<Dictionary<string, object>> List(Dictionary<string, object> map, string key)
        {
            if (map.TryGetValue(key, out var value) && value is IEnumerable items && !(value is string))
            {
                foreach (var item in items)
                {
                    if (item is Dictionary<string, object> entry)
                    {
                        yield return entry;
                    }
                }
            }
        }

        private static string Str(Dictionary<string, object> map, string key) =>
            map.TryGetValue(key, out var value) && value != null ? Convert.ToString(value, CultureInfo.InvariantCulture) : "";

        private static double? Num(Dictionary<string, object> map, string key)
        {
            if (!map.TryGetValue(key, out var value) || value == null)
            {
                return null;
            }
            try
            {
                return Convert.ToDouble(value, CultureInfo.InvariantCulture);
            }
            catch (FormatException)
            {
                return null;
            }
            catch (InvalidCastException)
            {
                return null;
            }
        }
    }

    internal sealed class Provider
    {
        public string Id = "", Name = "", Icon = "", Mark = "", Plan = "", Detail = "", FreshKind = "", FreshReason = "", Kind = "";
        public double? FreshAt;
        public bool FreshStale;
        public string AccountMode = "";
        /// <summary>A sentence about a figure that needs one (how API credits are counted).</summary>
        public string Note = "";
        public Balance Balance;
        public List<Group> Groups = new List<Group>();
        public List<Group> AllGroups = new List<Group>();
        /// <summary>The closed account: the limit that stops it first and what needs attention.
        /// Null for an account without limits (a balance, a month's spend).</summary>
        public Glance Glance;
        public Spend Spend;
        /// <summary>RunPod: credit, burn per hour and pods. Null for every other account.</summary>
        public Gpu Gpu;
    }

    /// <summary>RunPod's account: what is left, what it burns now, and which pods run.</summary>
    internal sealed class Gpu
    {
        public double? Balance, SpendHr, HoursLeft, Today, Month;
        public bool Low, Stale;
        public int Running;
        /// <summary>"running", "low" or "": what the closed row warns about.</summary>
        public string Alert = "";
        public List<Pod> Pods = new List<Pod>();
    }

    internal sealed class Pod
    {
        public string Name = "", GpuName = "", Status = "";
        public int Count;
        public double? CostHr, Uptime;
        public bool Running;
    }

    /// <summary>What the tokens in local agent logs would cost at API list prices.</summary>
    internal sealed class Spend
    {
        public Totals Today, Window, Week, Month;
        public string WindowLabel = "";
        public double? CostPerHour, TokensPerMin;
        public bool Estimated;
        public double Unpriced;
        public List<double> Hourly = new List<double>();
        public List<Day> Daily = new List<Day>();
        public List<Share> Models = new List<Share>();
        public List<Share> Projects = new List<Share>();
    }

    internal sealed class Totals
    {
        public double Cost, Tokens, Input, Output, CacheRead, CacheWrite;
    }

    internal sealed class Share
    {
        public string Name = "";
        public double Cost, Part, Tokens;
    }

    internal sealed class Day
    {
        public string Label = "";
        public double Cost, Tokens;
    }

    internal sealed class Summary
    {
        public double? Today, Week, Month;
        public bool Estimated;
        public string State = "";
    }

    internal sealed class Glance
    {
        public Row Row;
        /// <summary>A used-up limit stops the whole account until Row resets.</summary>
        public bool Blocked;
        public List<GlanceAlert> Alerts = new List<GlanceAlert>();
    }

    /// <summary>"full", "high" or "runout", the limit it is about, and when.</summary>
    internal sealed class GlanceAlert
    {
        public string Kind = "", Label = "";
        public double? At;
    }

    internal sealed class Balance
    {
        public string Value = "", Label = "";
        public bool Low;
    }

    internal sealed class Group
    {
        public string Title = "";
        public List<Row> Rows = new List<Row>();
    }

    internal sealed class Row
    {
        public string Label = "", Short = "", Value = "", State = "";
        public double? Pct, ResetAt, Elapsed, Reserve, RunoutAt;
        /// <summary>Percentage points per hour lately, from Fleet's own readings.</summary>
        public double? Rate;
        /// <summary>A dollar meter's amounts (API credits): spent, and the whole grant.</summary>
        public double? Amount, AmountTotal;
        /// <summary>API credits: when the counted spend began, and today's (UTC) share of it.</summary>
        public double? Since, Today;
        /// <summary>Reset tokens: how many wait, how many could be redeemed now, and their expiries.</summary>
        public int Count, Usable;
        public List<TokenExpiry> Tokens = new List<TokenExpiry>();
    }

    /// <summary>Reset tokens that expire together.</summary>
    internal sealed class TokenExpiry
    {
        public double Expires;
        public int Count;
        /// <summary>Claude's kind of reset ("Fable reset", "Weekly reset"); empty for Codex.</summary>
        public string Kind = "";
    }

    /// <summary>One account's waiting reset tokens.</summary>
    internal sealed class TokenSummary
    {
        public string Id = "", Name = "", Icon = "", Mark = "";
        public int Count, Usable;
        public double? Next;
        public List<TokenExpiry> Tokens = new List<TokenExpiry>();
    }

    /// <summary>One line of the resets list: an account's limits that reset together,
    /// or an expiry (reset tokens, API credits).</summary>
    internal sealed class ResetLine
    {
        public string Id = "", Name = "", Icon = "", Mark = "", Kind = "", State = "", Value = "";
        public List<string> Labels = new List<string>();
        public double At;
    }

    internal sealed class Inactive
    {
        public string Id = "", Name = "", Icon = "", Mark = "", Label = "", Tooltip = "", Action = "";
    }

    internal sealed class Known
    {
        public string Id = "", Name = "";
        public bool Hidden;
    }

    internal static class Clock
    {
        public static double Now() => (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;

        // Reset times arrive a fraction of a second either side of the minute
        // (7:59:59.5 for an 8:00 reset), so clock times round to the nearest minute.
        private static DateTime Local(double epoch) =>
            new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(Math.Round(epoch / 60) * 60).ToLocalTime();

        /// <summary>"in 41 min", "in 4 h 5 min", "in 1 d 11 h": a countdown in plain words.</summary>
        public static string In(double? epoch)
        {
            if (epoch == null)
            {
                return "";
            }
            var seconds = (long)Math.Max(0, epoch.Value - Now());
            if (seconds < 60) return "now";
            if (seconds < 3600) return "in " + Math.Max(1, seconds / 60) + " min";
            if (seconds < 86400)
            {
                var minutes = seconds / 60 % 60;
                return "in " + seconds / 3600 + " h" + (minutes > 0 ? " " + minutes + " min" : "");
            }
            var hours = seconds / 3600 % 24;
            return "in " + seconds / 86400 + " d" + (hours > 0 ? " " + hours + " h" : "");
        }

        /// <summary>The local clock time, in the user's own format ("0:20", "12:20 AM").</summary>
        public static string At(double? epoch) =>
            // A non-breaking space keeps "12:43 AM" together when a caption wraps.
            epoch == null ? "" : Local(epoch.Value).ToString("t", CultureInfo.CurrentCulture).Replace(' ', ' ');

        /// <summary>"12 seconds ago", "4 minutes ago".</summary>
        public static string Ago(double epoch)
        {
            var seconds = (int)Math.Max(0, Now() - epoch);
            if (seconds < 60) return seconds + (seconds == 1 ? " second ago" : " seconds ago");
            var minutes = seconds / 60;
            if (minutes < 60) return minutes + (minutes == 1 ? " minute ago" : " minutes ago");
            var hours = minutes / 60;
            return hours + (hours == 1 ? " hour ago" : " hours ago");
        }

        /// <summary>"12s", "4m", "2h": how old a reading is.</summary>
        public static string Age(double epoch)
        {
            var seconds = Math.Max(0, Now() - epoch);
            if (seconds < 60) return (int)seconds + "s";
            if (seconds < 3600) return (int)(seconds / 60) + "m";
            if (seconds < 172800) return (int)(seconds / 3600) + "h";
            return (int)(seconds / 86400) + "d";
        }

        /// <summary>"41m 08s", "4h 10m", "5d 7h": a countdown narrow enough for a column.
        /// The last hour counts seconds too, so a reset that is close visibly ticks.</summary>
        public static string Left(double? epoch)
        {
            if (epoch == null)
            {
                return "";
            }
            var seconds = (long)Math.Max(0, epoch.Value - Now());
            if (seconds < 1) return "now";
            if (seconds < 60) return seconds + "s";
            if (seconds < 3600) return seconds / 60 + "m " + (seconds % 60).ToString("00", CultureInfo.InvariantCulture) + "s";
            if (seconds < 86400)
            {
                var minutes = seconds / 60 % 60;
                return seconds / 3600 + "h" + (minutes > 0 ? " " + minutes + "m" : "");
            }
            var hours = seconds / 3600 % 24;
            return seconds / 86400 + "d" + (hours > 0 ? " " + hours + "h" : "");
        }

        /// <summary>"1:19 AM" within the day, "Fri 8:00 AM" later in the week, "Dec 5"
        /// beyond it: short enough for a table column.</summary>
        public static string Day(double? epoch)
        {
            if (epoch == null)
            {
                return "";
            }
            var at = Local(epoch.Value);
            // Within a day the clock time says it; past that, the weekday too, and
            // a week or more out only the date is unambiguous.
            if (at - DateTime.Now < TimeSpan.FromHours(20)) return At(epoch);
            if ((at.Date - DateTime.Now.Date).TotalDays < 7) return at.ToString("ddd ", CultureInfo.CurrentCulture) + At(epoch);
            return at.ToString("MMM d", CultureInfo.CurrentCulture);
        }

        /// <summary>The exact local moment: "11:30 PM" today, "Wed 2:00 AM" within the
        /// week, "Dec 5 6:16 AM" later.</summary>
        public static string When(double? epoch)
        {
            if (epoch == null)
            {
                return "";
            }
            var at = Local(epoch.Value);
            var days = (at.Date - DateTime.Now.Date).TotalDays;
            if (days < 1) return At(epoch);
            if (days < 7) return at.ToString("ddd ", CultureInfo.CurrentCulture) + At(epoch);
            return at.ToString("MMM d ", CultureInfo.CurrentCulture) + At(epoch);
        }

        /// <summary>"Nov 5": the local date alone.</summary>
        public static string Date(double? epoch) =>
            epoch == null ? "" : Local(epoch.Value).ToString("MMM d", CultureInfo.CurrentCulture);

        /// <summary>"Resets Thu, Nov 20 at 8:00 AM": a full sentence for a tooltip.</summary>
        public static string Full(string verb, double? epoch)
        {
            if (epoch == null)
            {
                return "";
            }
            var at = Local(epoch.Value);
            return verb + " " + at.ToString("ddd, MMM d", CultureInfo.CurrentCulture) + " at " + At(epoch);
        }
    }

    /// <summary>Money and token counts the way the flyout prints them.</summary>
    internal static class Format
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>"$0.42", "$86.20", "$412", "$10,565", "$123k"; compact drops cents from $10 up.</summary>
        public static string Money(double usd, bool compact = false)
        {
            if (usd < 0.005) return "$0";
            if (usd < (compact ? 10 : 100)) return "$" + usd.ToString("0.00", Inv);
            if (usd < 100000) return "$" + usd.ToString("#,0", Inv);
            if (usd < 1000000) return "$" + (usd / 1000).ToString("0", Inv) + "k";
            return "$" + (usd / 1000000).ToString("0.0", Inv) + "M";
        }

        /// <summary>"980", "41k", "12.4M", "1.2B".</summary>
        public static string Tokens(double count)
        {
            if (count < 1000) return Math.Round(count).ToString(Inv);
            if (count < 1000000) return (count / 1000).ToString(count < 10000 ? "0.0" : "0", Inv) + "k";
            if (count < 1000000000) return (count / 1000000).ToString(count < 100000000 ? "0.0" : "0", Inv) + "M";
            return (count / 1000000000).ToString("0.0", Inv) + "B";
        }

        public static string Percent(double share) => Math.Round(share * 100).ToString(Inv) + "%";
    }
}
