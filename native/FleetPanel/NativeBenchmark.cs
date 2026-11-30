using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Aether.Popup;

namespace FleetPanel
{
    internal static class NativeBenchmark
    {
        // Isolated process and a frozen model. No tray, cache signals, or key storage.
        internal static int Run(string coordinates, bool cold, string model)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Dispatcher.BeginInvoke(new Action(async () => app.Shutdown(await Measure(coordinates, cold, model))));
            return app.Run();
        }

        private static async Task<int> Measure(string coordinates, bool cold, string model)
        {
            using (var input = new StreamReader(Console.OpenStandardInput()))
            using (var output = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true })
            {
                try
                {
                    var anchor = coordinates.Split(',').Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
                    if (anchor.Length != 4) throw new ArgumentException("Expected four physical anchor coordinates.");
                    using (var popup = new NativeUsage(light: true, activate: false, keepOpen: true))
                    {
                        popup.Lifecycle += message =>
                        {
                            if (message.Kind == PopupActionKind.Opened) output.WriteLine("OPEN " + Stopwatch.GetTimestamp());
                            else if (message.Kind == PopupActionKind.Landed) output.WriteLine("LAND " + Stopwatch.GetTimestamp());
                            else if (message.Kind == PopupActionKind.Closed) output.WriteLine("HIDDEN");
                        };
                        popup.Failed += error => output.WriteLine("FAILED " + error.ToString("X8"));
                        popup.Anchor(anchor);
                        popup.Update(PanelData.Load(model), true);
                        output.WriteLine("READY " + popup.Height);
                        if (cold) popup.Show(anchor);
                        while (await Task.Run(input.ReadLine) is string line)
                        {
                            if (line == "open") popup.Show(anchor);
                            else if (line == "hide") popup.Hide();
                            else if (line == "quit") return 0;
                        }
                    }
                    return 0;
                }
                catch (Exception ex)
                {
                    output.WriteLine("FAILED " + ex.GetType().FullName);
                    return 1;
                }
            }
        }
    }
}
