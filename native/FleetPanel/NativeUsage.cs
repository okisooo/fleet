using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using Aether.Popup;

namespace FleetPanel
{
    internal sealed class NativeUsage : IDisposable
    {
        internal const int Width = 380;
        private const int RowHeight = 34;
        private const uint Dashboard = 1, Refresh = 2, Settings = 3;
        private static readonly PopupItem[] Empty = Array.Empty<PopupItem>();
        private static readonly PopupItem[] Header =
        {
            new PopupItem(Dashboard, "Dashboard", PopupItemFlags.Enabled),
            new PopupItem(Refresh, "Refresh", PopupItemFlags.Enabled),
            new PopupItem(Settings, "Settings", PopupItemFlags.Enabled),
        };

        private readonly NativePopup popup;
        private readonly DispatcherTimer clock;
        private readonly Dictionary<string, uint> ids = new Dictionary<string, uint>(StringComparer.Ordinal);
        private Dictionary<uint, string> actions = new Dictionary<uint, string>();
        private PanelData data = new PanelData();
        private Theme theme;
        private bool light;
        private bool disposed;
        private bool animating;
        private bool pending;
        private uint nextId = 3;

        public bool Visible { get; private set; }
        internal uint Height { get; private set; }
        public event Action<string> Action;
        public event Action<PopupAction> Lifecycle;
        public event Action<int> Failed;

        public NativeUsage(bool light, bool activate = true, bool keepOpen = false)
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            this.light = light;
            theme = Theme.Create(light);
            clock = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            clock.Tick += (s, e) => Render();
            try
            {
                popup = new NativePopup(Width, 180, true, message =>
                {
                    if (!dispatcher.HasShutdownStarted)
                    {
                        dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => Receive(message)));
                    }
                }, activate: activate, keepOpen: keepOpen);
                Render();
            }
            catch
            {
                popup?.Dispose();
                throw;
            }
        }

        public void Update(PanelData model, bool useLight)
        {
            data = model ?? new PanelData();
            if (light != useLight)
            {
                light = useLight;
                theme = Theme.Create(light);
            }
            if (!animating) Render();
            else pending = true;
        }

        public void Anchor(double[] box)
        {
            if (box != null && box.Length == 4)
                popup.Anchor(new PopupAnchor((int)box[0], (int)box[1], (int)box[2], (int)box[3]));
        }

        public void Show(double[] box)
        {
            Anchor(box);
            Render();
            Visible = animating = true;
            popup.Show();
        }

        public void Hide()
        {
            Visible = animating = false;
            clock.Stop();
            popup.Hide();
        }

        private void Receive(PopupAction message)
        {
            if (disposed) return;
            switch (message.Kind)
            {
                case PopupActionKind.Opened:
                    Visible = true;
                    break;
                case PopupActionKind.Landed:
                    animating = false;
                    if (Visible)
                    {
                        if (pending) Render();
                        clock.Start();
                    }
                    break;
                case PopupActionKind.Closed:
                    if (!Visible) message.Value = 0;
                    Visible = animating = false;
                    clock.Stop();
                    break;
                case PopupActionKind.Invoke:
                    if (message.Id == Dashboard) Action?.Invoke("dashboard");
                    else if (message.Id == Refresh) Action?.Invoke("refresh");
                    else if (message.Id == Settings) Action?.Invoke("settings");
                    else if (actions.TryGetValue(message.Id, out var action)) Action?.Invoke(action);
                    break;
                case PopupActionKind.Failed:
                    clock.Stop();
                    Failed?.Invoke(message.Value);
                    break;
            }
            Lifecycle?.Invoke(message);
        }

        private static uint Rgb(System.Windows.Media.Color value) =>
            (uint)((value.R << 16) | (value.G << 8) | value.B);

        private uint Key(string key)
        {
            if (!ids.TryGetValue(key, out var id)) ids[key] = id = ++nextId;
            return id;
        }

        private void Render()
        {
            if (disposed) return;
            var rows = new List<PopupItem>();
            var nextActions = new Dictionary<uint, string>();
            var left = data.Units == "left";

            void Add(string key, string label, string detail = "", string value = "", string right = "",
                     string color = "", PopupItemFlags flags = 0, int level = 0, string action = "")
            {
                var id = Key(key);
                if (action.Length > 0)
                {
                    flags |= PopupItemFlags.Enabled;
                    nextActions.Add(id, action);
                }
                rows.Add(new PopupItem(id, label, flags, color.Length == 0 ? 0 : Rgb(theme.Inlay(color)),
                    level: level, detail: detail, valueText: value, rightDetail: right));
            }

            void Section(string title, string hint, string color) =>
                Add("title:" + title, title, value: hint, color: color, flags: PopupItemFlags.Section);

            void Limit(string key, string name, Row limit, string color, string action, bool secondary = false, string notice = "", string figure = null)
            {
                var meter = limit.Pct.HasValue;
                var displayed = meter ? Math.Max(0, Math.Min(100, left ? 100 - limit.Pct.Value : limit.Pct.Value)) : 0;
                var detail = meter
                    ? Math.Round(displayed) + (left ? "% left" : "% used")
                    : limit.Value;
                if (figure != null) detail = figure;
                if (notice.Length > 0) detail = string.Join(" · ", new[] { detail, notice }.Where(s => s.Length > 0));
                var flags = (meter ? PopupItemFlags.Meter : 0) | (secondary ? PopupItemFlags.Secondary : 0);
                Add(key, name, detail, Clock.When(limit.ResetAt), Clock.Left(limit.ResetAt), color,
                    flags, (int)Math.Round(displayed * 30 / 100), action);
            }

            var accounts = data.Providers.Where(p => p.Glance != null).ToList();
            if (accounts.Count > 0 || data.Inactive.Count > 0)
            {
                Section("Accounts", left ? "Left · Resets" : "Used · Resets", "antigrav");
                foreach (var account in accounts)
                {
                    var action = "provider:" + account.Id;
                    var pools = account.Groups.Count > 1 && account.Groups.Any(group => group.Title.Length > 0);
                    if (pools)
                    {
                        Add(action, account.Name, value: account.Plan, color: account.Id, action: action);
                        for (var i = 0; i < account.Groups.Count; ++i)
                        {
                            var group = account.Groups[i];
                            for (var j = 0; j < group.Rows.Count; ++j)
                            {
                                var row = group.Rows[j];
                                var name = string.Join(" · ", new[] { group.Title, PanelView.WindowShortLabel(row) }.Where(s => s.Length > 0));
                                Limit(action + ":" + i + ":" + j, name, row, group.Title, action, secondary: true);
                            }
                        }
                    }
                    else
                    {
                        var row = account.Glance.Row;
                        var label = row == null ? account.Name : account.Name + " · " + PanelView.WindowShortLabel(row);
                        var alert = account.Glance.Alerts.FirstOrDefault();
                        if (row == null) Add(action, label, account.Detail, color: account.Id, action: action);
                        else Limit(action, label, row, account.Id, action, notice: account.Glance.Blocked ? "Limit reached"
                            : alert?.Kind == "runout" && alert.At.HasValue ? "Out " + Clock.In(alert.At) : "");
                    }
                }
                for (var i = 0; i < data.Inactive.Count; ++i)
                {
                    var item = data.Inactive[i];
                    Add("inactive:" + i, item.Name, item.Label, action: item.Action);
                }
            }

            var resets = data.Resets.Where(item => item.At > Clock.Now()).OrderBy(item => item.At).ToList();
            if (resets.Count > 0 || data.Tokens.Count > 0)
            {
                Section("Resets", "Local time", "antigrav");
                foreach (var token in data.Tokens)
                {
                    Add("tokens:" + token.Id, token.Name + " · Reset tokens", token.Usable + " ready",
                        Clock.When(token.Next), Clock.Left(token.Next), token.Id, action: "resets");
                }
                for (var i = 0; i < resets.Count; ++i)
                {
                    var reset = resets[i];
                    Add("reset:" + reset.Id + ":" + reset.Kind + ":" + reset.At + ":" + i, reset.Name,
                        reset.Labels.Count > 0 ? string.Join(" · ", reset.Labels) : reset.Value,
                        Clock.When(reset.At), Clock.Left(reset.At), reset.Id, action: "resets");
                }
            }

            var api = data.Providers.Where(p => p.Glance == null).ToList();
            var summary = data.Cost && data.Summary?.State != "off" ? data.Summary : null;
            if (api.Count > 0 || summary != null)
            {
                Section("API & credits", "Spend · Balances", "openai");
                if (summary != null)
                {
                    var span = new[] { Cost("7d", summary.Week), Cost("30d", summary.Month) };
                    Add("api:value", "API value", string.Join(" · ", span.Where(s => s.Length > 0)),
                        Cost("Today", summary.Today), color: "openai", action: "dashboard");
                }
                foreach (var account in api)
                {
                    var action = "provider:" + account.Id;
                    var values = account.Groups.SelectMany(group => group.Rows).ToList();
                    var credit = PanelView.CreditsRow(account);
                    if (credit != null)
                    {
                        string figure;
                        if (credit.Amount.HasValue && credit.AmountTotal.HasValue)
                        {
                            var amount = left ? Math.Max(0, credit.AmountTotal.Value - credit.Amount.Value) : credit.Amount.Value;
                            figure = Format.Money(amount, compact: true) + (left ? " left" : " used");
                        }
                        else figure = credit.Value + " · Add admin key";
                        Limit(action, account.Name + " · Credits", credit, account.Id, action, figure: figure);
                    }
                    else
                    {
                        Add(action, account.Name, account.Balance?.Label ?? account.Detail,
                            account.Balance?.Value ?? values.FirstOrDefault(row => row.Value.Length > 0)?.Value ?? "",
                            color: account.Id, action: action);
                    }
                }
            }

            if (rows.Count == 0) Add("empty", "No usage to show yet");
            var footer = data.Ts > 0 ? "Updated " + Clock.Ago(data.Ts) : "Waiting for usage";
            if (summary?.Today != null) footer += summary.Estimated ? "  ·  Est. API list prices" : "  ·  API list prices";
            if (!Visible)
            {
                Height = (uint)Math.Max(180, Math.Min(820, 76 + RowHeight * rows.Count));
                popup.SetHeight(Height);
            }
            popup.Submit("Fleet", footer, false, 0, rows, Empty, Header, dark: !light);
            actions = nextActions;
            pending = false;
        }

        private static string Cost(string label, double? value) =>
            value.HasValue ? label + " " + Format.Money(value.Value, compact: true) : "";

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            clock.Stop();
            popup.Dispose();
        }
    }
}
