using System;
using System.Collections.Generic;
using System.Linq;

namespace NoCap.Recording
{
    /// <summary>A half-open time range [Start, End) in 100 ns units.</summary>
    internal struct TimeRange : IEquatable<TimeRange>
    {
        public long Start, End;
        public TimeRange(long start, long end) { Start = start; End = end; }
        public long Length => End - Start;
        public bool Contains(long t) => t >= Start && t < End;
        public bool Equals(TimeRange o) => Start == o.Start && End == o.End;
        public override bool Equals(object obj) => obj is TimeRange r && Equals(r);
        public override int GetHashCode() => Start.GetHashCode() * 31 + End.GetHashCode();
        public override string ToString() => "[" + Start + ", " + End + ")";
    }

    /// <summary>
    /// What to keep of a recording: the source timeline minus removed ranges (trimmed ends and cut middle sections).
    /// Pure arithmetic on timestamps, shared by playback, MP4 re-encoding and GIF export, and tested by the self-test.
    /// </summary>
    internal sealed class TrimPlan
    {
        private readonly List<TimeRange> _removed = new List<TimeRange>();

        public long Duration { get; }

        public TrimPlan(long duration)
        {
            if (duration < 0) throw new ArgumentOutOfRangeException(nameof(duration));
            Duration = duration;
        }

        public IReadOnlyList<TimeRange> Removed => _removed;
        public bool IsEdited => _removed.Count > 0;

        public TrimPlan Clone()
        {
            var c = new TrimPlan(Duration);
            c._removed.AddRange(_removed);
            return c;
        }

        /// <summary>Cuts [start, end) out (clamped to the recording, merged with neighbours).</summary>
        public void Remove(long start, long end)
        {
            if (start > end) { var t = start; start = end; end = t; }
            start = Math.Max(0, start); end = Math.Min(Duration, end);
            if (end <= start) return;
            _removed.Add(new TimeRange(start, end));
            _removed.Sort((a, b) => a.Start.CompareTo(b.Start));
            for (int i = 0; i < _removed.Count - 1;)
            {
                if (_removed[i + 1].Start <= _removed[i].End)
                {
                    _removed[i] = new TimeRange(_removed[i].Start, Math.Max(_removed[i].End, _removed[i + 1].End));
                    _removed.RemoveAt(i + 1);
                }
                else i++;
            }
        }

        /// <summary>Keeps only [start, end) of what is currently kept.</summary>
        public void KeepOnly(long start, long end)
        {
            if (start > end) { var t = start; start = end; end = t; }
            Remove(0, start);
            Remove(end, Duration);
        }

        public void Reset() => _removed.Clear();

        /// <summary>The parts that stay, in order.</summary>
        public IReadOnlyList<TimeRange> Kept
        {
            get
            {
                var kept = new List<TimeRange>();
                long at = 0;
                foreach (var r in _removed)
                {
                    if (r.Start > at) kept.Add(new TimeRange(at, r.Start));
                    at = Math.Max(at, r.End);
                }
                if (at < Duration) kept.Add(new TimeRange(at, Duration));
                return kept;
            }
        }

        public long OutputDuration => Duration - _removed.Sum(r => r.Length);

        public bool IsRemoved(long t) => _removed.Any(r => r.Contains(t));

        /// <summary>Source time to output time, or -1 when <paramref name="t"/> was cut (or is outside the recording).</summary>
        public long Map(long t)
        {
            if (t < 0 || t >= Duration) return -1;
            long before = 0;
            foreach (var r in _removed)
            {
                if (r.Contains(t)) return -1;
                if (r.End <= t) before += r.Length;
                else break;
            }
            return t - before;
        }

        /// <summary>Output time back to source time (for the playhead after edits).</summary>
        public long Unmap(long output)
        {
            if (output <= 0) return Kept.Count > 0 ? Kept[0].Start : 0;
            long acc = 0;
            foreach (var k in Kept)
            {
                if (output < acc + k.Length) return k.Start + (output - acc);
                acc += k.Length;
            }
            return Duration;
        }

        /// <summary>The first kept time at or after <paramref name="t"/>; Duration when nothing is kept after it.</summary>
        public long NextKept(long t)
        {
            foreach (var r in _removed) if (r.Contains(t)) t = r.End;
            return Math.Min(t, Duration);
        }

        /// <summary>
        /// For frames starting at <paramref name="starts"/> (ascending; the last one lasts until <paramref name="end"/>),
        /// which frames appear in the output and for how long. Frames cut entirely are left out; a frame split by a cut
        /// keeps the total of its visible parts.
        /// </summary>
        public List<KeyValuePair<int, long>> MapFrames(IList<long> starts, long end)
        {
            var result = new List<KeyValuePair<int, long>>();
            var kept = Kept;
            for (int i = 0; i < starts.Count; i++)
            {
                long a = starts[i], b = i + 1 < starts.Count ? starts[i + 1] : end;
                if (b <= a) continue;
                long visible = 0;
                foreach (var k in kept)
                {
                    long s = Math.Max(a, k.Start), e = Math.Min(b, k.End);
                    if (e > s) visible += e - s;
                }
                if (visible <= 0) continue;
                result.Add(new KeyValuePair<int, long>(i, visible));
            }
            return result;
        }

        /// <summary>The kept pieces of an audio chunk [t, t + frames): (offset in frames, frame count, output time).</summary>
        public List<Tuple<int, int, long>> SplitAudio(long time, int frames, int rate)
        {
            var pieces = new List<Tuple<int, int, long>>();
            long chunkEnd = time + frames * 10_000_000L / rate;
            foreach (var k in Kept)
            {
                long s = Math.Max(time, k.Start), e = Math.Min(chunkEnd, k.End);
                if (e <= s) continue;
                int from = (int)Math.Round((s - time) * (double)rate / 10_000_000);
                int to = (int)Math.Round((e - time) * (double)rate / 10_000_000);
                from = Math.Max(0, Math.Min(frames, from)); to = Math.Max(from, Math.Min(frames, to));
                if (to > from) pieces.Add(Tuple.Create(from, to - from, Map(s) < 0 ? 0 : Map(s)));
            }
            return pieces;
        }
    }
}
