using System;
using System.Diagnostics;
using System.Threading;

namespace FleetPanel
{
    /// <summary>
    /// Follows the screen behind the flyout on its own thread. Reading the screen
    /// back costs 6-9 ms (Windows syncs the composed frame first), so doing it on
    /// the UI thread capped drawing near 100 fps. Here it never blocks drawing:
    /// the UI takes the newest frame when it renders. No WPF objects live here.
    /// </summary>
    internal sealed class LiveBackdrop
    {
        private readonly object gate = new object();
        private Thread thread;
        private volatile bool running;
        private readonly ManualResetEventSlim stopping = new ManualResetEventSlim(false);
        private int left, top, width, height;
        private byte[] frame;
        private int frameWidth, frameHeight;
        private bool pending;
        private int captures;
        private double totalMs;

        public int Captures { get { lock (gate) return captures; } }

        public double TotalMs { get { lock (gate) return totalMs; } }

        public void Start(int l, int t, int w, int h)
        {
            Move(l, t, w, h);
            if (running)
            {
                return;
            }
            lock (gate)
            {
                captures = 0;
                totalMs = 0;
            }
            running = true;
            stopping.Reset();
            thread = new Thread(Run) { IsBackground = true, Name = "fleet-glass" };
            thread.Start();
        }

        public void Move(int l, int t, int w, int h)
        {
            lock (gate)
            {
                left = l;
                top = t;
                width = w;
                height = h;
            }
        }

        public void Stop()
        {
            running = false;
            stopping.Set();
            // A new open must not revive the previous worker before it exits.
            // Wake its paced wait immediately; only an in-flight copy can remain.
            thread?.Join();
            thread = null;
        }

        /// <summary>The newest frame, if one arrived since the last call.</summary>
        public bool TryTake(ref byte[] target, out int w, out int h)
        {
            lock (gate)
            {
                w = frameWidth;
                h = frameHeight;
                if (!pending || frame == null)
                {
                    return false;
                }
                if (target == null || target.Length != frame.Length)
                {
                    target = new byte[frame.Length];
                }
                Buffer.BlockCopy(frame, 0, target, 0, frame.Length);
                pending = false;
                return true;
            }
        }

        private void Run()
        {
            var still = 0;
            long last = 0;
            var clock = new Stopwatch();
            using (var screen = new ScreenCapture())
            {
                while (running)
                {
                    int l, t, w, h;
                    lock (gate)
                    {
                        l = left;
                        t = top;
                        w = width;
                        h = height;
                    }
                    if (w <= 0 || h <= 0)
                    {
                        stopping.Wait(16);
                        continue;
                    }
                    // Nearest-pixel shrink is enough for the blurred live glass.
                    screen.Prepare(w, h, Native.COLORONCOLOR);
                    clock.Restart();
                    var ok = screen.Copy(l, t, w, h);
                    clock.Stop();
                    if (!ok)
                    {
                        stopping.Wait(16);
                        continue;
                    }
                    // Sixty copies a second while something behind moves: under a blur that
                    // is as live as the display, at a fraction of a core. A still screen
                    // is checked four times less often until it moves again.
                    var signature = screen.Fingerprint();
                    still = signature == last ? still + 1 : 0;
                    var rest = (still > 12 ? 66.0 : 1000.0 / 60) - clock.Elapsed.TotalMilliseconds;
                    lock (gate)
                    {
                        captures++;
                        totalMs += clock.Elapsed.TotalMilliseconds;
                    }
                    if (rest >= 1)
                    {
                        stopping.Wait((int)Math.Ceiling(rest));
                    }
                    lock (gate)
                    {
                        if (signature == last)
                        {
                            continue;
                        }
                        last = signature;
                        screen.Read(ref frame, out frameWidth, out frameHeight);
                        pending = true;
                    }
                }
            }
        }
    }
}
