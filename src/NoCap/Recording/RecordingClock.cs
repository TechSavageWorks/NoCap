using System;
using System.Diagnostics;

namespace NoCap.Recording
{
    /// <summary>
    /// The one clock a recording runs on. Video frame slots and the amount of audio written are both derived from
    /// it, so pausing freezes both and they stay in sync. Times are in 100 ns units (TimeSpan ticks).
    /// </summary>
    internal sealed class RecordingClock
    {
        private readonly Stopwatch _watch = new Stopwatch();
        private readonly object _gate = new object();
        private long _pausedTotal, _pauseStart;
        private bool _paused, _started, _stopped;

        /// <summary>Changes on every resume, so audio sources know to drop what arrived while paused.</summary>
        public int Generation { get; private set; }

        public bool IsPaused { get { lock (_gate) return _paused; } }

        /// <summary>True while time is running (started, not paused, not stopped).</summary>
        public bool IsRunning { get { lock (_gate) return _started && !_paused && !_stopped; } }

        public void Start()
        {
            lock (_gate) { if (_started) return; _started = true; _watch.Start(); Generation++; }
        }

        public void Pause()
        {
            lock (_gate)
            {
                if (!_started || _paused || _stopped) return;
                _paused = true;
                _pauseStart = _watch.Elapsed.Ticks;
            }
        }

        public void Resume()
        {
            lock (_gate)
            {
                if (!_paused || _stopped) return;
                _pausedTotal += _watch.Elapsed.Ticks - _pauseStart;
                _paused = false;
                Generation++;
            }
        }

        /// <summary>Freezes the clock for good and returns the final time.</summary>
        public long Stop()
        {
            lock (_gate)
            {
                if (!_stopped)
                {
                    if (!_paused) _pauseStart = _watch.Elapsed.Ticks;
                    _paused = true;
                    _stopped = true;
                }
                return NowLocked();
            }
        }

        /// <summary>Recording time so far, not counting pauses.</summary>
        public long Now { get { lock (_gate) return NowLocked(); } }

        public TimeSpan Elapsed => TimeSpan.FromTicks(Now);

        private long NowLocked()
        {
            if (!_started) return 0;
            long end = _paused ? _pauseStart : _watch.Elapsed.Ticks;
            return Math.Max(0, end - _pausedTotal);
        }
    }
}
