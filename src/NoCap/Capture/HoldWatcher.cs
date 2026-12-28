using System;
using System.Windows.Threading;

namespace NoCap.Capture
{
    /// <summary>
    /// After a hotkey press, tells a tap from a hold: the key let go before <see cref="HoldMs"/> is a tap (the normal capture),
    /// still down after it is a hold (the hold action). Watches the key state on the UI thread with a short timer that stops itself.
    /// </summary>
    internal sealed class HoldWatcher
    {
        public enum Outcome { Waiting, Tap, Hold }

        private readonly Func<bool> _isDown;
        private readonly Func<DateTime> _now;
        private DateTime _started;
        private DispatcherTimer _timer;

        public int HoldMs { get; }
        public bool Running => _timer != null;

        public HoldWatcher(int holdMs, Func<bool> isDown, Func<DateTime> now = null)
        {
            HoldMs = Math.Max(150, Math.Min(3000, holdMs));
            _isDown = isDown;
            _now = now ?? (() => DateTime.UtcNow);
        }

        /// <summary>The decision for one look at the key.</summary>
        public static Outcome Decide(bool down, double heldMs, int holdMs) => !down ? Outcome.Tap : heldMs >= holdMs ? Outcome.Hold : Outcome.Waiting;

        /// <summary>One look at the key (the timer calls this; tests call it directly).</summary>
        public Outcome Check() => Decide(_isDown(), (_now() - _started).TotalMilliseconds, HoldMs);

        /// <summary>Starts watching; <paramref name="done"/> runs once with Tap or Hold.</summary>
        public void Start(Action<Outcome> done)
        {
            Stop();
            _started = _now();
            _timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(20) };
            _timer.Tick += (s, e) =>
            {
                var o = Check();
                if (o == Outcome.Waiting) return;
                Stop();
                done(o);
            };
            _timer.Start();
        }

        public void Stop()
        {
            _timer?.Stop();
            _timer = null;
        }

        /// <summary>True while the key is physically down.</summary>
        public static bool KeyDown(System.Windows.Forms.Keys key) => (CaptureNative.GetAsyncKeyState((int)key) & 0x8000) != 0;
    }
}
