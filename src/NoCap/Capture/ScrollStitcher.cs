using System;
using System.Collections.Generic;
using System.Linq;

namespace NoCap.Capture
{
    internal sealed class StitchOptions
    {
        /// <summary>Columns ignored when comparing rows (a scrollbar whose thumb moves between frames).</summary>
        public int IgnoreLeft, IgnoreRight;
        /// <summary>Longest result in rows (pixels along the scroll direction), footer included.</summary>
        public int MaxLength = 20000;
        /// <summary>Share of overlapping rows that must match when no exact overlap exists (a blinking caret, an animation).</summary>
        public double MinMatch = 0.95;
        /// <summary>Fewest overlapping rows that count as an overlap.</summary>
        public int MinOverlap = 6;
        /// <summary>
        /// When no overlap is found, append the whole frame anyway (true, the old behaviour) or reject the frame and leave
        /// the result as it was (false: a live capture scrolls back and tries a smaller step, so nothing is repeated).
        /// </summary>
        public bool AppendWithoutOverlap = true;
        /// <summary>
        /// Rows either side of the mouse pointer left out of the comparison when a frame comes with the pointer's row
        /// (you scroll yourself, so the pointer stays over the page and the row under it is highlighted on hover in
        /// both views, in the same place on screen while the content moves). Other rows still have to line up.
        /// </summary>
        public int PointerRadius = 48;
        /// <summary>
        /// Small parts that float over the page at a fixed place on screen while it scrolls under them (a chat's "jump to
        /// the newest" arrow, a "3 PRs" chip, a "back to top" button): where an earlier view showed one, the page from a
        /// later view, where those rows had moved clear of it, is put back, so it shows once, where the last view had it.
        /// </summary>
        public bool CoverFloatingParts = true;
    }

    internal sealed class StitchStep
    {
        public int Shift;        // distance scrolled in this frame
        public bool Nested;     // a scrollable section inside the page moved
        public bool IsEnd;       // the frame is identical to the previous one: nothing moved
        public bool NoOverlap;   // no confident overlap found; the whole frame body was appended (or, when Rejected, nothing)
        public bool Ambiguous;   // more than one position fitted about equally well (repeated rows): treated as no overlap
        public string Detail = "";   // how the match went (for the log)
        public bool Truncated;   // the maximum length was reached
        public bool Rejected;    // no confident overlap and AppendWithoutOverlap is off: the frame wasn't used
    }

    internal sealed class StitchResult
    {
        public int Width, Height;
        public int[] Pixels;     // BGRA, Width * Height
        public int Header, Footer;
        /// <summary>The columns that scroll (BandLeft inclusive, BandRight exclusive); columns outside stayed put (a sidebar).</summary>
        public int BandLeft, BandRight;
        public List<int> Shifts = new List<int>();
        public int Frames;
        public int NoOverlapCount;
        public int NestedRows;   // rows added inside the page by independently scrolled sections
        public int OverlayRows;  // rows of floating bars (a chat's message box) found over the scrolling part and kept once
        public int FloatingParts;   // most small fixed parts (an arrow button, a chip) found over the page at one join
        public int FloatingRowsLeft; // result rows where an earlier view's floating part couldn't be uncovered (no later view showed them clear); the last view's own parts don't count
        public bool ReachedEnd, Truncated;
    }

    /// <summary>
    /// Joins the frames of a scrolling capture into one tall image. Pure: works on BGRA int arrays, no screen or UI.
    /// <para>
    /// The first two different frames establish an initial viewport. A smaller section can scroll inside it,
    /// or a larger page can take over after the first section scrolls. Columns that are identical in both (a sidebar, a fixed
    /// panel beside the page) are left out of the moving band; rows identical within the band at the top and bottom
    /// are a fixed header and footer. Only the band is matched and appended, so fixed parts are kept exactly once:
    /// the header at the top, the footer at the bottom, and a sidebar at its own height in the first view (below it,
    /// the sidebar's own bottom edge continues, as if the window were taller; nothing of it is repeated).
    /// </para>
    /// <para>
    /// Rows are compared by 64-bit hashes over the band. A new frame is placed only where the overlap is confident:
    /// enough rows that appear once in the previous view must agree, at most 5% of the rows with anything on them may
    /// differ, and no other position may fit nearly as well (repeated or blank rows prove nothing). Otherwise the frame
    /// is rejected (a live capture then looks again or takes a smaller step) and nothing is guessed. A frame identical
    /// to the previous one means scrolling reached the end; it is never appended.
    /// </para>
    /// </summary>
    internal sealed partial class ScrollStitcher
    {
        private readonly int _w, _h;
        private readonly StitchOptions _o;
        private int[] _first, _prev;
        private int _prevPointer = -1;   // the pointer's row in the last accepted frame, or -1 when unknown
        private ulong[] _prevHash;
        private bool[] _prevPlain;
        private readonly List<int[]> _chunks = new List<int[]>();   // each chunk is whole rows, width _w
        private int _length;    // rows appended so far (footer not included)
        private bool _layoutKnown;
        private int _hint;
        private int _bandL, _bandR;      // moving columns
        private int[] _sideFill;         // colour for each column outside the band, below the first view
        private int _footer0;            // the fixed footer found with the layout (before any floating bar joined it)
        // floating parts: where each frame's rows went in the result (result row = screen row + pos), the parts found at
        // the last two joins (screen places), and the result rows an earlier view's part still covers (row -> columns)
        private int _prevPos;
        private readonly List<(int Start, int End, int Pos)> _sources = new List<(int, int, int)>();
        private List<Box> _floatPrev = new List<Box>(), _float = new List<Box>();
        // parts that were found and then lost: a button fading or sliding away (a chat's "jump to newest" arrow as the
        // end comes near) no longer stays put, so it isn't found again, yet its half-faded copies are still there
        private List<(Box Box, Box Part, int Left)> _fading = new List<(Box, Box, int)>();
        private const int FadeJoins = 8;   // how many joins a lost part's place stays suspect
        private const int FadeBack = 4;    // how many earlier views a newly found part's place is checked in (fading in)
        private readonly SortedDictionary<int, List<(int X0, int X1)>> _covered = new SortedDictionary<int, List<(int, int)>>();

        internal struct Box
        {
            public int X0, Y0, X1, Y1;   // screen place, ends exclusive
            public int Pixels;           // edge pixels that stayed put in it
            public int[] Anchors;        // pixels that stayed on the control while the page moved
            public int Seen;             // joins in a row it was found at this place
            public override string ToString() => X0 + "," + Y0 + " " + (X1 - X0) + "x" + (Y1 - Y0);
        }
        private readonly StitchResult _r = new StitchResult();

        public ScrollStitcher(int width, int height, StitchOptions options = null)
        {
            if (width <= 0 || height <= 0) throw new ArgumentException("Frames need a size.");
            _w = width; _h = height; _o = options ?? new StitchOptions();
            _r.Width = width;
            _bandL = 0; _bandR = width;
        }

        public int Width => _w;
        public int Length => _layoutKnown ? _length + _r.Footer + _inserted : (_first != null ? _h : 0);
        public int Frames => _r.Frames;
        public bool Finished => _r.ReachedEnd || _r.Truncated;
        /// <summary>Rows that scroll (frame height minus header and footer); known after two different frames.</summary>
        public int BodyHeight => _layoutKnown ? _h - _r.Header - _r.Footer : _h;
        public int BandLeft => _bandL;
        public int BandRight => _bandR;
        public int Header => _r.Header;
        public int Footer => _r.Footer;

        public StitchStep Add(int[] frame) => Add(frame, -1);

        /// <summary>
        /// Adds a frame. <paramref name="pointerRow"/> is the mouse pointer's row in it (along the scroll direction), or -1
        /// when the pointer is off the area: rows near it, in this frame and where it was in the previous one, prove nothing
        /// either way (a hover highlight under a still pointer stays put while the page moves).
        /// </summary>
        public StitchStep Add(int[] frame, int pointerRow) => Add(frame, pointerRow, true);

        /// <summary>
        /// Adds a frame; <paramref name="settled"/> false says the page may still have been moving or drawing when it was
        /// taken (scrolling yourself, NoCap doesn't wait). Such a frame must line up nearly everywhere, can't set the layout
        /// (the first move) and can't show a floating bar: part of a view drawn late looks just like one.
        /// </summary>
        public StitchStep Add(int[] frame, int pointerRow, bool settled)
        {
            if (frame == null || frame.Length != _w * _h) throw new ArgumentException("Every frame must be " + _w + " x " + _h + ".");
            var step = new StitchStep();
            if (Finished) { step.IsEnd = _r.ReachedEnd; step.Truncated = _r.Truncated; return step; }
            if (_first == null)
            {
                _first = frame; _prev = frame; _prevPointer = pointerRow;
                _prevHash = RowHashes(frame, _bandL, _bandR); _prevPlain = PlainRows(frame, _bandL, _bandR);
                _r.Frames = 1;
                if (_h > _o.MaxLength) { _r.Truncated = true; step.Truncated = true; }
                return step;
            }
            var current = RowHashes(frame, _bandL, _bandR);
            bool firstMove = !_layoutKnown;
            bool expand = !firstMove && OutsideChanged(current);
            // An inset can move while all the surrounding text stays still. Resolve that before
            // looking for floating bars or trying to move the entire page by the inset's shift.
            var inset = expand ? null : FindInset(frame, current, pointerRow, settled);
            // A half-painted page can look like a list clipped at one edge. Wait
            // for a stable frame or a second distinct movement in the same bounds.
            var pending = _pendingList;
            _pendingList = null;
            if (!firstMove && inset?.Wait == true &&
                (!SameList(pending, inset.Top, inset.Bottom, 0) || inset.Shift <= pending.Shift))
            {
                _pendingList = inset;
                return new StitchStep { Rejected = true, Detail = "waiting for the edge of the section to settle" };
            }
            if (!firstMove && inset != null && inset.Shift > 0)
            {
                AddInset(frame, inset, 0);
                _r.Frames++;
                _r.Shifts.Add(inset.Shift);
                _prev = frame; _prevHash = current; _prevPlain = PlainRows(frame, _bandL, _bandR); _prevPointer = pointerRow;
                return new StitchStep { Shift = inset.Shift, Nested = true, Truncated = _r.Truncated, Detail = inset.Detail };
            }
            bool compact = firstMove && inset?.Shift > 0;
            if (!compact && Unmoved(current, frame))
            {
                if (!settled) return new StitchStep { Rejected = true, Detail = "waiting for the moving view to settle" };
                _r.ReachedEnd = true; step.IsEnd = true; return step;
            }
            if (!firstMove && inset != null)
            {
                if (!inset.Wait) _r.NoOverlapCount++;
                return new StitchStep { Rejected = true, NoOverlap = !inset.Wait, Ambiguous = inset.Ambiguous, Detail = inset.Detail };
            }

            if (firstMove && !settled) { step.Rejected = true; step.Detail = "waiting for the page to stop before the first join"; return step; }
            int header = _r.Header, footer = _r.Footer, bandL = _bandL, bandR = _bandR;
            ulong[] prevHash = _prevHash, hash;
            bool[] prevPlain = _prevPlain, plain;
            if (compact)
            {
                // A short list can fit entirely inside the pointer exclusion, or be shorter
                // than the minimum page body. Its own overlap already proved the motion.
                header = inset.Top; footer = _h - inset.Bottom;
                bandL = inset.Left; bandR = inset.Right;
                hash = RowHashes(frame, bandL, bandR);
            }
            else if (firstMove || expand)
            {
                // which columns move, then which rows of those stay put at the top and bottom (sticky header, footer)
                DetectBand(_prev, frame, out bandL, out bandR);
                prevHash = RowHashes(_prev, bandL, bandR);
                hash = RowHashes(frame, bandL, bandR);
                ProposeLayout(prevHash, hash, out header, out footer);
                if (WidenOverQuietColumns(_prev, frame, header, _h - footer, ref bandL, ref bandR))
                {
                    prevHash = RowHashes(_prev, bandL, bandR);
                    hash = RowHashes(frame, bandL, bandR);
                }
                prevPlain = PlainRows(_prev, bandL, bandR);
            }
            else hash = current;
            plain = PlainRows(frame, bandL, bandR);
            int body = _h - header - footer;

            var match = compact ? new Match { Shift = inset.Shift } :
                FindShift(prevHash, prevPlain, hash, plain, header, body, _prev, frame, bandL, bandR,
                    _prevPointer, pointerRow, settled && !expand, checkInset: !firstMove && !expand);
            if (expand && !ProvesParent(match, prevHash, hash, prevPlain, header, footer))
            {
                // A changing toolbar is not a new viewport. Fall back to the established layout.
                expand = false;
                header = _r.Header; footer = _r.Footer; bandL = _bandL; bandR = _bandR; body = BodyHeight;
                hash = current; plain = PlainRows(frame, bandL, bandR);
                prevHash = _prevHash; prevPlain = _prevPlain;
                match = FindShift(prevHash, prevPlain, hash, plain, header, body, _prev, frame, bandL, bandR,
                    _prevPointer, pointerRow, settled);
            }
            if (ShortBody && !expand && match.Shift == 0 && !match.Ambiguous && (pointerRow >= 0 || _prevPointer >= 0))
            {
                var exact = ExactShift(prevHash, prevPlain, hash, plain, header, header + body);
                if (exact.Shift > 0) match = exact;
            }
            bool alike = false;
            if (match.Shift <= 0 && !match.Ambiguous)
            {
                // nothing lines up pixel for pixel: a scaled or recompressed view (a remote desktop) may still line up by likeness
                var like = LikenessShift(_prev, frame, bandL, bandR, header, body, _prevPointer, pointerRow, settled);
                if (like.Shift > 0) { match = like; alike = true; }
                else match.Note += "; " + like.Note;
            }
            if (!settled && match.Shift > 0 && match.Lead + match.Trail > 0)
                match = new Match { Note = "moving view with bars " + match.Lead + "/" + match.Trail + " at shift " + match.Shift + ": waiting for it to settle" };
            bool noOverlap = match.Shift <= 0;
            if (noOverlap)
            {
                _r.NoOverlapCount++; step.NoOverlap = true; step.Ambiguous = match.Ambiguous;
                step.Detail = (match.Ambiguous ? "ambiguous" : "no confident overlap") + "; closest: " + match.Note + (firstMove ? "; moving columns " + bandL + "-" + bandR : "");
                if (!_o.AppendWithoutOverlap) { step.Rejected = true; return step; }
                match.Shift = body; match.Lead = match.Trail = 0;
            }
            if ((firstMove || expand) && !noOverlap && !alike
                && WidenAligned(frame, header, _h - footer, match.Shift, ref bandL, ref bandR))
            {
                hash = RowHashes(frame, bandL, bandR);
                plain = PlainRows(frame, bandL, bandR);
            }
            _r.Frames++;
            if (expand) PromoteInset();
            if (firstMove || expand) CommitLayout(header, footer, bandL, bandR);
            // a bar floating over the scrolling part (a chat's message box, a "new messages" chip) stays put while the
            // content moves under it: count it with the footer or header so it's kept once instead of with every step
            if (match.Trail > 0) GrowFooter(match.Trail);
            if (match.Lead > 0) { _r.Header += match.Lead; _r.OverlayRows += match.Lead; }
            header = _r.Header; body = _h - _r.Header - _r.Footer;
            int shift = Math.Min(match.Shift, body);
            LastInset = null;
            if (match.Nested != null) AddInset(frame, match.Nested, shift);
            int room = _o.MaxLength - Length;
            int take = Math.Min(shift, Math.Max(0, room));
            if (take < shift) { _r.Truncated = true; step.Truncated = true; }
            int at = _length, pos = at - (header + body - shift);
            if (take > 0)
            {
                _chunks.Add(BandRows(frame, header + body - shift, take, _bandL, _bandR, _sideFill));
                _sources.Add((at, at + take, pos));
            }
            _length += take;
            if (!noOverlap && !alike && match.Nested == null && _o.CoverFloatingParts)
            {
                string fl = TrackFloating(_prev, frame, shift, header, header + body, _prevPos, pos, _prevPointer, pointerRow);
                if (fl.Length > 0) match.Note = fl;
            }
            step.Shift = shift + (match.Nested?.Shift ?? 0);
            _r.Shifts.Add(step.Shift);
            if (alike) step.Detail = "shift " + shift + ", lined up by " + match.Note;
            else if (!noOverlap) step.Detail = "shift " + shift + ", rows " + match.Evidence + ", pinned " + match.Proof + (match.Lead + match.Trail > 0 ? ", bars " + match.Lead + "/" + match.Trail : "")
                + (_float.Count > 0 && !string.IsNullOrEmpty(match.Note) ? ", " + match.Note : "");
            if (compact) { step.Nested = true; step.Detail = inset.Detail; }
            if (match.Nested != null)
            {
                step.Nested = true;
                step.Detail += ", " + match.Nested.Detail;
            }
            if (!noOverlap) _hint = shift;
            if (noOverlap || alike) { _floatPrev = _float = new List<Box>(); _fading = new List<(Box, Box, int)>(); _covered.Clear(); }   // an unmatched join, or one lined up only by likeness: exact floating-part tracking can't follow it
            _prev = frame; _prevHash = hash; _prevPlain = plain; _prevPointer = pointerRow; _prevPos = pos;
            return step;
        }

        /// <summary>
        /// True when the frame differs from the last one added only in rows near the pointer (now or then): a hover
        /// highlight or a tooltip, not a scroll. Changes nothing.
        /// </summary>
        public bool ChangedOnlyNearPointer(int[] frame, int pointerRow)
        {
            if (_prevHash == null || frame == null || frame.Length != _w * _h || (pointerRow < 0 && _prevPointer < 0)) return false;
            var hash = RowHashes(frame, _bandL, _bandR);
            bool any = false;
            for (int y = 0; y < _h; y++)
            {
                if (hash[y] == _prevHash[y]) continue;
                if (!NearPointer(y, pointerRow) && !NearPointer(y, _prevPointer)) return false;
                any = true;
            }
            if (any && ShortBody && ExactShift(_prevHash, _prevPlain, hash, PlainRows(frame, _bandL, _bandR),
                _r.Header, _h - _r.Footer).Shift > 0) return false;
            return any && !InsetMoved(frame, hash);
        }

        private bool InsetMoved(int[] frame, ulong[] hash) =>
            FindInset(frame, hash, -1, true)?.Shift > 0;

        private bool NearPointer(int row, int pointer) => pointer >= 0 && Math.Abs(row - pointer) <= _o.PointerRadius;

        /// <summary>A small section moving beside stationary text can look like an animation in full-width hashes.</summary>
        public bool IsUnmoved(int[] frame)
        {
            if (_prevHash == null || frame == null || frame.Length != _w * _h) return false;
            var hash = RowHashes(frame, _bandL, _bandR);
            return Unmoved(hash, frame) && !InsetMoved(frame, hash);
        }

        public StitchResult Finish()
        {
            if (_first == null) throw new InvalidOperationException("No frames were added.");
            if (!_layoutKnown)
            {
                // one frame (or only identical ones): the result is that frame
                int rows = Math.Min(_h, _o.MaxLength);
                _chunks.Clear();
                AppendRows(_first, 0, rows);
                _length = rows;
            }
            else if (_r.Footer > 0) AppendRows(_prev, _h - _r.Footer, _r.Footer);

            int total = 0;
            foreach (var c in _chunks) total += c.Length / _w;
            var px = new int[(total + _inserted) * _w];
            int at = 0;
            foreach (var c in _chunks) { Array.Copy(c, 0, px, at, c.Length); at += c.Length; }
            // The last scroll can be shorter than a button. Its top half may be in the
            // overlap, where the output still has pixels from an earlier frame.
            // A part still fading out is shown as the last view has it too (often gone by then), over its fainter copies.
            foreach (var box in _float.Concat(_fading.Select(f => f.Box)))
                for (int y = Math.Max(box.Y0, -_prevPos); y < Math.Min(box.Y1, _length - _prevPos); y++)
                    Array.Copy(_prev, y * _w + box.X0, px, (_prevPos + y) * _w + box.X0, box.X1 - box.X0);
            ExpandRows(px, total);
            total += _inserted;
            if (_layoutKnown && _sideFill != null) ComposeSides(px, total);
            _r.Pixels = px;
            _r.Height = total;
            _r.NestedRows = _inserted;
            _r.FloatingRowsLeft = 0;   // the last view's own floating parts stay: that's where they are on screen
            foreach (int row in _covered.Keys) if (SourcePos(row) != _prevPos) _r.FloatingRowsLeft++;
            _r.BandLeft = _bandL; _r.BandRight = _bandR;
            return _r;
        }

        /// <summary>
        /// The result so far, shrunk to fit <paramref name="maxWidth"/> columns and showing its newest (last) rows when it
        /// is taller than <paramref name="maxHeight"/>. For the live preview; changes nothing. Each output pixel averages
        /// up to 3 x 3 source pixels so text stays readable when shrunk.
        /// </summary>
        public int[] SampleTail(int maxWidth, int maxHeight, out int width, out int height)
        {
            width = height = 0;
            if (_first == null || maxWidth <= 0 || maxHeight <= 0) return new int[0];
            int total = Length;
            double scale = Math.Min(1.0, maxWidth / (double)_w);
            width = Math.Max(1, (int)Math.Round(_w * scale));
            int scaledTotal = Math.Max(1, (int)Math.Round(total * scale));
            height = Math.Min(maxHeight, scaledTotal);
            int skip = scaledTotal - height;   // scaled rows above what is shown
            var starts = new List<int>(_chunks.Count);
            int acc = 0;
            foreach (var c in _chunks) { starts.Add(acc); acc += c.Length / _w; }
            var outPx = new int[width * height];
            double step = 1 / scale;
            int sub = scale < 0.99 ? 3 : 1;
            var rowArr = new int[sub][]; var rowOff = new int[sub];
            int insert = 0, extra = 0;
            for (int y = 0; y < height; y++)
            {
                double sy0 = (skip + y) * step;
                for (int k = 0; k < sub; k++)
                {
                    int sy = Math.Min(total - 1, (int)(sy0 + (k + 0.5) * step / sub));
                    // Source rows are visited in order, so walk the same insertions as Finish just once.
                    while (insert < _insets.Count && sy >= _insets[insert].Row + extra + _insets[insert].Pixels.Length / _w)
                        extra += _insets[insert++].Pixels.Length / _w;
                    if (insert < _insets.Count && sy >= _insets[insert].Row + extra)
                    {
                        rowArr[k] = _insets[insert].Pixels;
                        rowOff[k] = (sy - extra - _insets[insert].Row) * _w;
                    }
                    else VirtualRow(sy - extra, starts, out rowArr[k], out rowOff[k]);
                }
                for (int x = 0; x < width; x++)
                {
                    double sx0 = x * step;
                    int b = 0, g = 0, r = 0, n = 0;
                    for (int ky = 0; ky < sub; ky++)
                        for (int kx = 0; kx < sub; kx++)
                        {
                            int sx = Math.Min(_w - 1, (int)(sx0 + (kx + 0.5) * step / sub));
                            int p = rowArr[ky][rowOff[ky] + sx];
                            b += p & 0xFF; g += (p >> 8) & 0xFF; r += (p >> 16) & 0xFF; n++;
                        }
                    outPx[y * width + x] = unchecked((int)0xFF000000) | ((r / n) << 16) | ((g / n) << 8) | (b / n);
                }
            }
            return outPx;
        }

        /// <summary>Where row <paramref name="row"/> of the result so far lives: an array and the offset of its first pixel.</summary>
        private void VirtualRow(int row, List<int> starts, out int[] arr, out int offset)
        {
            if (!_layoutKnown) { arr = _first; offset = Math.Min(row, _h - 1) * _w; return; }
            if (row >= _length) { arr = _prev; offset = Math.Min(_h - 1, _h - _r.Footer + (row - _length)) * _w; return; }
            int lo = 0, hi = starts.Count - 1;
            while (lo < hi) { int mid = (lo + hi + 1) / 2; if (starts[mid] <= row) lo = mid; else hi = mid - 1; }
            arr = _chunks[lo]; offset = (row - starts[lo]) * _w;
        }

        // ---------------- layout: which columns and rows move ----------------

        /// <summary>
        /// The columns that changed between two frames, as one band. Runs of changed columns separated by short unchanged
        /// gaps (a margin, the space between words) are joined; the run with the most change wins, so a blinking caret
        /// or a hover highlight in a sidebar doesn't pull the sidebar into the band.
        /// </summary>
        internal void DetectBand(int[] a, int[] b, out int left, out int right)
        {
            var diff = new int[_w];
            for (int y = 0; y < _h; y++)
            {
                int row = y * _w;
                for (int x = 0; x < _w; x++) if (a[row + x] != b[row + x]) diff[x]++;
            }
            int gapMax = Math.Max(8, _w / 32);
            left = 0; right = _w;
            long bestSum = -1;
            int x0 = 0;
            while (x0 < _w)
            {
                while (x0 < _w && diff[x0] == 0) x0++;
                if (x0 >= _w) break;
                int x1 = x0, gap = 0, lastChanged = x0;
                long sum = 0;
                while (x1 < _w)
                {
                    if (diff[x1] > 0) { sum += diff[x1]; lastChanged = x1; gap = 0; }
                    else if (++gap > gapMax) break;
                    x1++;
                }
                if (sum > bestSum) { bestSum = sum; left = x0; right = lastChanged + 1; }
                x0 = lastChanged + 1;
            }
            if (bestSum <= 0) { left = 0; right = _w; return; }
            // a band too narrow to hold anything readable is noise: keep the whole width
            if (right - left < Math.Max(8, _w / 16)) { left = 0; right = _w; }
        }

        /// <summary>
        /// Grows the band over neighbouring columns that are the page's own background colour from top to bottom of the
        /// body in both frames (a page margin): they look the same either way, and content that appears there later is
        /// then kept. Stops at any other colour, such as a sidebar's edge line, so fixed panels stay out.
        /// </summary>
        private bool WidenOverQuietColumns(int[] a, int[] b, int top, int bottom, ref int left, ref int right)
        {
            if ((left == 0 && right == _w) || bottom - top < 2) return false;
            var counts = new Dictionary<int, int>();
            int bg = 0, bgCount = 0;
            for (int y = top; y < bottom; y += 2)
                for (int x = left; x < right; x += 2)
                {
                    int c = a[y * _w + x];
                    counts.TryGetValue(c, out int n);
                    counts[c] = ++n;
                    if (n > bgCount) { bgCount = n; bg = c; }
                }
            bool Quiet(int x)
            {
                for (int y = top; y < bottom; y++) if (a[y * _w + x] != bg || b[y * _w + x] != bg) return false;
                return true;
            }
            int l = left, r = right;
            while (l > 0 && Quiet(l - 1)) l--;
            while (r < _w && Quiet(r)) r++;
            bool changed = l != left || r != right;
            left = l; right = r;
            return changed;
        }

        private void ProposeLayout(ulong[] first, ulong[] second, out int top, out int bottom)
        {
            top = 0;
            while (top < _h && first[top] == second[top]) top++;
            bottom = 0;
            while (bottom < _h - top && first[_h - 1 - bottom] == second[_h - 1 - bottom]) bottom++;
            // keep enough body rows to find overlaps; give up the footer first, then the header
            int minBody = MinBody;
            if (_h - top - bottom < minBody) bottom = Math.Max(0, _h - top - minBody);
            if (_h - top - bottom < minBody) top = Math.Max(0, _h - bottom - minBody);
        }

        private int MinBody => Math.Max(_o.MinOverlap * 2, _h / 6);

        private void CommitLayout(int top, int bottom, int bandL, int bandR)
        {
            _r.Header = top; _r.Footer = bottom;
            _bandL = bandL; _bandR = bandR;
            _layoutKnown = true;
            _sideFill = SideFill(_first, top, _h - bottom, bandL, bandR);
            // the first frame contributes its header and body (sidebar included); the footer is added once, from the last frame
            int keep = Math.Min(_h - bottom, Math.Max(0, _o.MaxLength - bottom));
            if (keep < _h - bottom) _r.Truncated = true;
            AppendRows(_first, 0, keep);
            _length = keep;
            _footer0 = bottom;
            _sources.Add((0, keep, 0));
            _prevPos = 0;
        }

        /// <summary>
        /// What the fixed columns beside the band show below the first view. When the bottom of a fixed strip is quiet
        /// (its last rows are the same, like a sidebar's background and its edge line), each column carries on in its own
        /// colour, as a taller window would look. Otherwise the strip's most common colour fills it. Nothing is repeated.
        /// </summary>
        private int[] SideFill(int[] frame, int top, int bottom, int left, int right)
        {
            if (left == 0 && right == _w) return null;
            var fill = new int[_w];
            foreach (var (from, to) in new[] { (0, left), (right, _w) })
            {
                if (to <= from) continue;
                int last = Math.Max(top, bottom - 1);
                bool quiet = true;
                for (int k = 1; k <= 3 && quiet; k++)
                {
                    int y = last - k;
                    if (y < top) break;
                    for (int x = from; x < to && quiet; x++) quiet = frame[y * _w + x] == frame[last * _w + x];
                }
                if (quiet) { for (int x = from; x < to; x++) fill[x] = frame[last * _w + x]; continue; }
                var counts = new Dictionary<int, int>();
                int bestColour = frame[last * _w + from], bestCount = 0;
                for (int y = top; y < bottom; y += 2)
                    for (int x = from; x < to; x += 2)
                    {
                        int c = frame[y * _w + x];
                        counts.TryGetValue(c, out int n);
                        counts[c] = ++n;
                        if (n > bestCount) { bestCount = n; bestColour = c; }
                    }
                for (int x = from; x < to; x++) fill[x] = bestColour;
            }
            return fill;
        }

        /// <summary>
        /// The fixed columns beside the band, drawn once: the first view's down to the fixed footer at the top, the
        /// footer's own at the bottom, and their bottom edge carried on in between. A floating bar that joined the
        /// footer later belongs to the band only, so the sidebar's bottom never shows twice.
        /// </summary>
        private void ComposeSides(int[] px, int total)
        {
            int f0 = Math.Min(_footer0, total);
            for (int r = 0; r < total; r++)
            {
                int[] from; int offset;
                if (r >= total - f0) { from = _prev; offset = (_h - (total - r)) * _w; }
                else if (r < _h - _footer0) { from = _first; offset = r * _w; }
                else { from = _sideFill; offset = 0; }
                Array.Copy(from, offset, px, r * _w, _bandL);
                Array.Copy(from, offset + _bandR, px, r * _w + _bandR, _w - _bandR);
            }
        }

        /// <summary>Moves rows from the bottom of the scrolling part into the footer, taking them back off the result.</summary>
        private void GrowFooter(int rows)
        {
            rows = Math.Min(rows, Math.Max(0, _h - _r.Header - _r.Footer - MinBody));
            if (rows <= 0) return;
            _r.Footer += rows;
            _r.OverlayRows += rows;
            TrimEnd(rows);
        }

        private void TrimEnd(int rows)
        {
            while (rows > 0 && _chunks.Count > 0)
            {
                var last = _chunks[_chunks.Count - 1];
                int n = last.Length / _w;
                if (n <= rows) { _chunks.RemoveAt(_chunks.Count - 1); rows -= n; _length -= n; continue; }
                var cut = new int[(n - rows) * _w];
                Array.Copy(last, cut, cut.Length);
                _chunks[_chunks.Count - 1] = cut;
                _length -= rows;
                rows = 0;
            }
            for (int i = _sources.Count - 1; i >= 0; i--)
            {
                var src = _sources[i];
                if (src.Start >= _length) _sources.RemoveAt(i);
                else if (src.End > _length) _sources[i] = (src.Start, _length, src.Pos);
            }
            var gone = new List<int>();
            foreach (var k in _covered.Keys) if (k >= _length) gone.Add(k);
            foreach (var k in gone) _covered.Remove(k);
        }

        internal struct Match
        {
            public int Shift;   // rows the content moved; 0 = no confident overlap found
            public int Lead;    // rows at the top of the scrolling part that didn't move (a floating bar)
            public int Trail;   // rows at the bottom of the scrolling part that didn't move
            public int Evidence;
            public int Proof;   // agreeing rows that occur only once in the previous view
            public Inset Nested;  // a wheel turn moved both a section and its parent
            public bool Ambiguous;
            public string Note;
        }

        /// <summary>
        /// How many rows the body moved between two frames. Plain rows (one colour, like the blank space between chat
        /// messages) prove nothing, and neither do rows that occur more than once in the previous view (card edges, the
        /// inside of text boxes, list separators), since they agree at many offsets. A shift qualifies only when enough
        /// rows with something on them agree, at least <see cref="StitchOptions.MinMatch"/> of them, and enough of the
        /// agreeing rows are ones that occur once (they pin the position). A band at the bottom (or top) of the overlap
        /// that disagrees is a bar floating over the content, reported as Trail (or Lead) rather than ruining the match.
        /// The best-scoring shift wins; when another shift well apart from it has about as much proof, the match is
        /// ambiguous and no shift is returned.
        /// </summary>
        internal Match FindShift(ulong[] prev, bool[] prevPlain, ulong[] cur, bool[] curPlain, int header, int body,
            int[] prevPx = null, int[] curPx = null, int left = 0, int right = 0, int prevPointer = -1, int curPointer = -1, bool allowLive = true, bool checkInset = false)
        {
            var best = new Match();
            int bestScore = int.MinValue;
            int minEvidence = Math.Max(_o.MinOverlap, Math.Min(16, body / 8));
            int minProof = Math.Max(_o.MinOverlap, Math.Min(10, body / 10));
            var seen = new Dictionary<ulong, int>();
            for (int i = 0; i < body; i++)
            {
                if (prevPlain[header + i]) continue;
                seen.TryGetValue(prev[header + i], out int c);
                seen[prev[header + i]] = c + 1;
            }
            var once = new bool[body];
            for (int i = 0; i < body; i++) once[i] = !prevPlain[header + i] && seen[prev[header + i]] == 1;
            // Each row of the new view that occurs once in the last view votes for the shift that puts it there. Only the
            // shifts with the most votes are looked at closely: fast (no scan of every shift), and a part of the page that
            // changes by itself (an animation, a video, a ticking clock) costs votes instead of spoiling every shift.
            var votes = ShiftVotes(prev, cur, curPlain, once, header, body, prevPointer, curPointer);
            var shifts = TopShifts(votes, 6);
            if (checkInset && shifts.Count > 0 && votes[shifts[0]] >= minProof
                && (shifts.Count < 3 || votes[shifts[2]] < minProof))
            {
                // A wheel turn may finish the list and move its parent. The thumb
                // and hover can hide the second offset across the full width. In
                // that case require an independently proven shift in the same list.
                bool two = shifts.Count >= 2 && votes[shifts[1]] >= minProof;
                if (two || LastInset != null)
                {
                    int page = two ? Math.Min(shifts[0], shifts[1]) : shifts[0];
                    var part = FindInset(curPx, cur, curPointer, allowLive, page);
                    if (part?.Shift > 0 && (two ? page + part.Shift == Math.Max(shifts[0], shifts[1])
                        : SameList(LastInset, part.Top, part.Bottom, page)))
                        return new Match { Shift = page, Nested = part, Proof = votes[page], Evidence = votes[page] + part.Proof };
                }
            }
            var candidates = new List<Match>();
            int nearD = 0, nearN = 0, nearM = 0, nearU = -1, nearLead = 0, nearTrail = 0, nearRuns = 0;
            string nearBad = "";
            var same = new bool[body];
            var plain = new bool[body];
            foreach (int d in shifts)
            {
                int overlap = body - d;
                for (int i = 0; i < overlap; i++)
                {
                    same[i] = prev[header + d + i] == cur[header + i];
                    plain[i] = same[i] && prevPlain[header + d + i] && curPlain[header + i];
                    // under the pointer (where it is now, or where it was): a hover highlight, neither for nor against
                    if (NearPointer(header + i, curPointer) || NearPointer(header + d + i, prevPointer)) same[i] = plain[i] = true;
                }
                int trail = Band(same, plain, overlap, fromEnd: true);
                // a floating bar stays where it is on screen while the content moves under it; rows that merely differ
                // (a hover fading, a caret) aren't one
                if (trail > 0 && !Stays(prevPx, curPx, left, right, header + body - trail, header + body, -d)) trail = 0;
                int lead = Band(same, plain, overlap - trail, fromEnd: false);
                if (lead > 0 && !Stays(prevPx, curPx, left, right, header, header + lead, d)) lead = 0;
                if (lead + trail > body / 2) continue;
                int n = 0, m = 0, u = 0, runs = 0, firstBad = -1, lastBad = -1;
                bool inRun = false;
                for (int i = lead; i < overlap - trail; i++)
                {
                    if (plain[i]) continue;
                    n++;
                    if (!same[i])
                    {
                        m++;
                        if (!inRun) { runs++; inRun = true; }
                        if (firstBad < 0) firstBad = i;
                        lastBad = i;
                    }
                    else { inRun = false; if (once[d + i]) u++; }
                }
                // rows that differ only by a slight shade (text part way through a fade, a colour animation) agree
                if (m > n * (1 - _o.MinMatch) && prevPx != null && n >= minEvidence && m <= n / 2)
                {
                    m = 0; runs = 0; inRun = false; firstBad = lastBad = -1;
                    for (int i = lead; i < overlap - trail; i++)
                    {
                        if (plain[i] || same[i]) { if (!plain[i]) inRun = false; continue; }
                        if (NearRow(prevPx, curPx, left, right, header + d + i, header + i))
                        {
                            inRun = false;
                            if (once[d + i]) u++;   // a row found only once still pins the place, a shade off or not
                            continue;
                        }
                        m++;
                        if (!inRun) { runs++; inRun = true; }
                        if (firstBad < 0) firstBad = i;
                        lastBad = i;
                    }
                }
                if (u > nearU || (u == nearU && m < nearM)) { nearU = u; nearD = d; nearN = n; nearM = m; nearLead = lead; nearTrail = trail; nearRuns = runs; nearBad = firstBad < 0 ? "" : ", differing rows " + firstBad + "-" + lastBad; }
                // a few rows that changed in a few spots (a blinking caret, a spinner, a hover fading) don't spoil a match
                // that many rows found only once pin down; widespread differences, or a lot of changed rows, still do
                bool spot = runs <= 4 && m <= Math.Max(24, body / 8) && u >= 2 * m * runs;
                // most rows agree (a caret, a hover, a few changed spots aside), or: a lot of rows found only once agree and
                // at least ~half the rows with something on them do; the rest is part of the page changing by itself
                bool strict = m <= n * (1 - _o.MinMatch) || spot;
                bool live = allowLive && m * 10 <= n * 6 && u >= 2 * minProof && u >= votes[d] * 3 / 4;
                if (n < minEvidence || u < minProof || (!strict && !live)) continue;
                int score = n - 10 * m - 2 * (lead + trail) + 2 * u;
                var cand = new Match { Shift = d, Lead = lead, Trail = trail, Evidence = n, Proof = u };
                candidates.Add(cand);
                if (score > bestScore || (score == bestScore && Closer(d, best.Shift)))
                {
                    bestScore = score;
                    best = cand;
                }
            }
            if (best.Shift > 0)
                for (int d = 1; d < votes.Length; d++)
                    if (Math.Abs(d - best.Shift) > 2 && votes[d] * 2 >= votes[best.Shift] && votes[d] >= minProof)
                        return new Match { Ambiguous = true, Note = "shifts " + best.Shift + " and " + d + " both fit (" + votes[best.Shift] + " and " + votes[d] + " rows found once)" };
            if (best.Shift > 0)
                foreach (var c in candidates)
                    if (Math.Abs(c.Shift - best.Shift) > 2 && c.Proof * 2 >= best.Proof)
                        return new Match { Ambiguous = true, Note = "shifts " + best.Shift + " and " + c.Shift + " both fit (" + best.Proof + " and " + c.Proof + " pinned rows)" };
            string note = "shift " + nearD + ", " + nearN + " rows with content, " + nearM + " differ, " + Math.Max(0, nearU) + " pinned (need " + minEvidence + ", at most "
                + (int)(nearN * (1 - _o.MinMatch)) + " differing, " + minProof + " pinned), " + nearRuns + " differing spot(s)" + nearBad + ", bars " + nearLead + "/" + nearTrail
                + ", header " + header + ", body " + body + (shifts.Count == 0 ? ", no row found once in the last view turns up" : ", most votes " + votes[shifts[0]] + " at shift " + shifts[0]);
            if (best.Shift <= 0) best.Note = note + PixelNote(prev, prevPlain, cur, curPlain, prevPx, curPx, left, right, header, body, nearD);
            return best;
        }

        /// <summary>
        /// For each shift d, how many rows of the new view equal a row found only once in the last view d rows further
        /// down (rows near the pointer, now or then, don't vote: a hover highlight stays put on screen).
        /// </summary>
        private int[] ShiftVotes(ulong[] prev, ulong[] cur, bool[] curPlain, bool[] once, int header, int body, int prevPointer, int curPointer)
        {
            var at = new Dictionary<ulong, int>();
            for (int i = 0; i < body; i++)
                if (once[i] && !NearPointer(header + i, prevPointer)) at[prev[header + i]] = i;
            var votes = new int[Math.Max(1, body - _o.MinOverlap + 1)];
            for (int i = 0; i < body; i++)
            {
                if (curPlain[header + i] || NearPointer(header + i, curPointer)) continue;
                if (!at.TryGetValue(cur[header + i], out int p)) continue;
                int d = p - i;
                if (d >= 1 && d < votes.Length) votes[d]++;
            }
            return votes;
        }

        /// <summary>The shifts with the most votes (at least 2), best first; the last step's shift is looked at too when it has any.</summary>
        private List<int> TopShifts(int[] votes, int count)
        {
            var list = new List<int>();
            for (int d = 1; d < votes.Length; d++) if (votes[d] >= 2) list.Add(d);
            list.Sort((a, b) => votes[b] != votes[a] ? votes[b].CompareTo(votes[a]) : a.CompareTo(b));
            if (list.Count > count) list.RemoveRange(count, list.Count - count);
            if (_hint > 0 && _hint < votes.Length && votes[_hint] > 0 && !list.Contains(_hint)) list.Add(_hint);
            return list;
        }

        /// <summary>
        /// Rows at one end of the overlap that disagree: a floating bar, and any rows between it and that end (content
        /// still scrolling under a bar that doesn't reach the edge). The first mismatch must be within an eighth of the
        /// overlap from the end; the band runs on through short agreeing gaps (parts of the bar the same colour in both
        /// frames) and stops where 4 rows with something on them agree in a row. A band of under 3 mismatching rows
        /// (a blinking caret) isn't a band.
        /// </summary>
        private static int Band(bool[] same, bool[] plain, int count, bool fromEnd)
        {
            int slack = Math.Max(2, count / 8);
            int first = -1, last = -1, agreeing = 0, mismatched = 0;
            for (int k = 0; k < count; k++)
            {
                int i = fromEnd ? count - 1 - k : k;
                if (!same[i])
                {
                    if (first < 0) { if (k > slack) break; first = k; }
                    last = k; agreeing = 0; mismatched++;
                    continue;
                }
                if (plain[i] || first < 0) continue;
                if (++agreeing >= 4) break;
            }
            if (first < 0 || mismatched < 3) return 0;
            return last + 1;
        }

        /// <summary>
        /// The fallback when no rows line up exactly: a view that's scaled or recompressed on its way to the screen (a
        /// remote desktop shown smaller than the far screen, a video stream) redraws every row a little differently after
        /// a scroll, so no row is ever found again pixel for pixel, though the page plainly moved. Each row is boiled down
        /// to the brightness of short runs of pixels, and the shift where the rows with something on them look most
        /// alike wins, but only when it's clearly better than every other shift (staying put included), the rows agree
        /// closely there and only a few disagree. Anything less is no match, as before.
        /// </summary>
        internal Match LikenessShift(int[] prevPx, int[] curPx, int bandL, int bandR, int header, int body, int prevPointer, int curPointer, bool settled)
        {
            var none = new Match();
            if (prevPx == null || curPx == null || body < 32) { none.Note = "likeness: too little to compare"; return none; }
            CompareRange(bandL, bandR, out int x0, out int x1);
            const int B = 4;   // pixels per run
            int nb = (x1 - x0) / B;
            if (nb < 4) { none.Note = "likeness: too narrow"; return none; }
            var sp = Runs(prevPx, x0, nb, B, header, body, out var busyP);
            var sc = Runs(curPx, x0, nb, B, header, body, out var busyC);
            // coarse runs (four times longer) for the first sweep over every shift
            int nc = nb / 4;
            var cp = Coarse(sp, nb, nc, body); var cc = Coarse(sc, nb, nc, body);
            int minOverlap = Math.Max(_o.MinOverlap, Math.Max(24, body / 8));
            int minRows = Math.Max(_o.MinOverlap, Math.Min(16, body / 8));
            int maxD = body - minOverlap;
            if (maxD < 1) { none.Note = "likeness: view too short"; return none; }
            var coarse = new double[maxD + 1];
            for (int d = 0; d <= maxD; d++)
                coarse[d] = Cost(cp, cc, busyP, busyC, nc, d, body, header, prevPointer, curPointer, 2, minRows / 2, out _, out _);
            // look closely at the best few dips (and around them, as the coarse sweep skips every other row)
            var dips = new List<int>();
            for (int d = 0; d <= maxD; d++)
            {
                if (double.IsInfinity(coarse[d])) continue;
                if ((d > 0 && coarse[d - 1] < coarse[d]) || (d < maxD && coarse[d + 1] < coarse[d])) continue;
                dips.Add(d);
            }
            dips.Sort((a, b) => coarse[a].CompareTo(coarse[b]));
            if (dips.Count > 6) dips.RemoveRange(6, dips.Count - 6);
            if (!dips.Contains(0)) dips.Add(0);   // staying put (redrawn in place) always competes
            var fine = new Dictionary<int, double>();
            int best = -1;
            foreach (int c in dips)
                for (int d = Math.Max(0, c - 2); d <= Math.Min(maxD, c + 2); d++)
                {
                    if (fine.ContainsKey(d)) continue;
                    fine[d] = Cost(sp, sc, busyP, busyC, nb, d, body, header, prevPointer, curPointer, 1, minRows, out _, out _);
                    if (!double.IsInfinity(fine[d]) && (best < 0 || fine[d] < fine[best])) best = d;
                }
            if (best <= 0) { none.Note = best == 0 ? "likeness: looks redrawn in place, not scrolled" : "likeness: too few rows with something on them"; return none; }
            double m1 = fine[best], m2 = double.PositiveInfinity;
            int second = -1;
            foreach (var kv in fine)
                if ((Math.Abs(kv.Key - best) > 3 || kv.Key == 0) && kv.Value < m2) { m2 = kv.Value; second = kv.Key; }
            Cost(sp, sc, busyP, busyC, nb, best, body, header, prevPointer, curPointer, 1, minRows, out int rows, out int bad, Math.Max(16, 3 * m1));
            int allowBad = Math.Max(2, (int)(rows * (settled ? 0.06 : 0.03)));
            string note = "likeness: shift " + best + ", " + rows + " rows, off by " + m1.ToString("0.0") + " (next best " + (second < 0 ? "none" : second + " at " + m2.ToString("0.0")) + "), " + bad + " rows unlike (at most " + allowBad + ")";
            if (m1 > 8 || m2 < 2 * m1 + 3 || bad > allowBad || rows < minRows) { none.Note = note; return none; }
            return new Match { Shift = best, Evidence = rows, Proof = 0, Note = note };
        }

        /// <summary>Each row's brightness (0-255, green weighted most) averaged over runs of b pixels; busy marks rows with something on them.</summary>
        private int[] Runs(int[] px, int x0, int nb, int b, int header, int body, out bool[] busy)
        {
            var r = new int[body * nb];
            busy = new bool[body];
            for (int i = 0; i < body; i++)
            {
                int row = (header + i) * _w + x0, lo = int.MaxValue, hi = int.MinValue;
                for (int k = 0; k < nb; k++)
                {
                    int sum = 0;
                    for (int x = 0; x < b; x++)
                    {
                        int p = px[row + k * b + x];
                        sum += ((p >> 16) & 0xFF) * 2 + ((p >> 8) & 0xFF) * 5 + (p & 0xFF);
                    }
                    int v = sum / (8 * b);
                    r[i * nb + k] = v;
                    if (v < lo) lo = v;
                    if (v > hi) hi = v;
                }
                busy[i] = hi - lo >= 24;
            }
            return r;
        }

        private static int[] Coarse(int[] runs, int nb, int nc, int body)
        {
            var r = new int[body * nc];
            for (int i = 0; i < body; i++)
                for (int k = 0; k < nc; k++)
                {
                    int o = i * nb + k * 4;
                    r[i * nc + k] = (runs[o] + runs[o + 1] + runs[o + 2] + runs[o + 3]) / 4;
                }
            return r;
        }

        /// <summary>
        /// How unlike the overlap is at shift d: the mean brightness difference per run over the rows that have something
        /// on them in either view (rows near the pointer left out). Infinity when fewer than minRows rows count.
        /// Also counts the rows whose own mean difference is over badOver.
        /// </summary>
        private double Cost(int[] p, int[] c, bool[] busyP, bool[] busyC, int n, int d, int body, int header, int prevPointer, int curPointer,
            int rowStep, int minRows, out int rows, out int bad, double badOver = double.MaxValue)
        {
            long sum = 0; rows = 0; bad = 0;
            for (int i = 0; i + d < body; i += rowStep)
            {
                if (!busyC[i] && !busyP[i + d]) continue;
                if (NearPointer(header + i, curPointer) || NearPointer(header + d + i, prevPointer)) continue;
                int op = (i + d) * n, oc = i * n;
                long rs = 0;
                for (int k = 0; k < n; k++) rs += Math.Abs(p[op + k] - c[oc + k]);
                sum += rs; rows++;
                if (rs > badOver * n) bad++;
            }
            return rows < Math.Max(1, minRows) ? double.PositiveInfinity : (double)sum / ((long)rows * n);
        }

        /// <summary>True when two rows differ nowhere by more than a slight shade (each colour channel within 24).</summary>
        private bool NearRow(int[] a, int[] b, int left, int right, int ya, int yb)
        {
            CompareRange(left, right, out int x0, out int x1);
            int ra = ya * _w, rb = yb * _w;
            for (int x = x0; x < x1; x++)
            {
                int p = a[ra + x], q = b[rb + x];
                if (p == q) continue;
                if (Math.Abs((p & 0xFF) - (q & 0xFF)) > 24 || Math.Abs(((p >> 8) & 0xFF) - ((q >> 8) & 0xFF)) > 24 || Math.Abs(((p >> 16) & 0xFF) - ((q >> 16) & 0xFF)) > 24) return false;
            }
            return true;
        }

        /// <summary>For diagnosis: where the rows that differ at shift d differ (columns and how many pixels), a few of them.</summary>
        private string PixelNote(ulong[] prev, bool[] prevPlain, ulong[] cur, bool[] curPlain, int[] prevPx, int[] curPx, int left, int right, int header, int body, int d)
        {
            if (prevPx == null || curPx == null || d <= 0) return "";
            CompareRange(left, right, out int x0, out int x1);
            var sb = new System.Text.StringBuilder("; where:");
            int shown = 0;
            for (int i = 0; i < body - d && shown < 10; i++)
            {
                int yp = header + d + i, yc = header + i;
                if (prev[yp] == cur[yc] || (prevPlain[yp] && curPlain[yc])) continue;
                int a = -1, b = -1, n = 0, pa = 0, ca = 0;
                for (int x = x0; x < x1; x++)
                    if (prevPx[yp * _w + x] != curPx[yc * _w + x]) { if (a < 0) { a = x; pa = prevPx[yp * _w + x]; ca = curPx[yc * _w + x]; } b = x; n++; }
                sb.Append(" row ").Append(i).Append(" x ").Append(a).Append('-').Append(b).Append(" (").Append(n).Append(" px, ")
                  .Append((ca & 0xFFFFFF).ToString("X6")).Append(" now, ").Append((pa & 0xFFFFFF).ToString("X6")).Append(" before);");
                shown++;
            }
            return sb.ToString();
        }

        /// <summary>
        /// Whether rows [from, to) look more like they stayed put than like they moved with the content: more of their
        /// pixels (in the compared columns) equal the other frame at the same place than at the moved place. For the
        /// bottom rows <paramref name="moved"/> is -d (the previous frame's row y is the new frame's row y - d); for the
        /// top rows it is d. Without the frames it can't tell and says yes.
        /// </summary>
        private bool Stays(int[] prevPx, int[] curPx, int left, int right, int from, int to, int moved)
        {
            if (prevPx == null || curPx == null) return true;
            CompareRange(left, right, out int x0, out int x1);
            long still = 0, along = 0;
            for (int y = from; y < to; y++)
            {
                int ys = moved < 0 ? y : y + moved;          // row in the previous frame
                int yc = moved < 0 ? y + moved : y;          // its moved place in the new frame
                if (ys < 0 || ys >= _h || yc < 0 || yc >= _h) continue;
                int rowP = y * _w, rowC = y * _w, rowS = ys * _w, rowM = yc * _w;
                for (int x = x0; x < x1; x++)
                {
                    if (prevPx[rowP + x] == curPx[rowC + x]) still++;
                    if (prevPx[rowS + x] == curPx[rowM + x]) along++;
                }
            }
            return still > along;
        }

        private bool Closer(int d, int than) => than <= 0 || (_hint > 0 ? Math.Abs(d - _hint) < Math.Abs(than - _hint) : d < than);

        private void AppendRows(int[] frame, int fromRow, int rows)
        {
            if (rows <= 0) return;
            var chunk = new int[rows * _w];
            Array.Copy(frame, fromRow * _w, chunk, 0, chunk.Length);
            _chunks.Add(chunk);
        }

        /// <summary>New rows from a later frame: the band from the frame, the fixed columns beside it from <see cref="_sideFill"/>.</summary>
        private int[] BandRows(int[] frame, int fromRow, int rows, int left, int right, int[] fill)
        {
            var chunk = new int[rows * _w];
            if (fill == null) { Array.Copy(frame, fromRow * _w, chunk, 0, chunk.Length); return chunk; }
            for (int y = 0; y < rows; y++)
            {
                int to = y * _w;
                Array.Copy(fill, 0, chunk, to, left);
                Array.Copy(frame, (fromRow + y) * _w + left, chunk, to + left, right - left);
                Array.Copy(fill, right, chunk, to + right, _w - right);
            }
            return chunk;
        }

        /// <summary>The columns of [left, right) that are compared: the scrollbar edges of the band are left out.</summary>
        private void CompareRange(int left, int right, out int from, out int to)
        {
            from = left + Math.Max(0, _o.IgnoreLeft);
            to = right - Math.Max(0, _o.IgnoreRight);
            if (to - from < (right - left) / 2) { from = left; to = right; }
        }

        /// <summary>Rows that are one colour across the compared columns: blank space carries no position.</summary>
        private bool[] PlainRows(int[] frame, int bandL, int bandR)
        {
            CompareRange(bandL, bandR, out int left, out int right);
            var plain = new bool[_h];
            for (int y = 0; y < _h; y++)
            {
                int row = y * _w, c = frame[row + left];
                bool one = true;
                for (int x = left + 1; x < right && one; x++) one = frame[row + x] == c;
                plain[y] = one;
            }
            return plain;
        }

        private ulong[] RowHashes(int[] frame, int bandL, int bandR)
        {
            CompareRange(bandL, bandR, out int left, out int right);
            var hashes = new ulong[_h];
            for (int y = 0; y < _h; y++)
            {
                ulong h = 14695981039346656037UL;
                int row = y * _w;
                for (int x = left; x < right; x++)
                {
                    h ^= (uint)frame[row + x];
                    h *= 1099511628211UL;
                }
                hashes[y] = h;
            }
            return hashes;
        }

        /// <summary>
        /// True when nothing scrolled: the frame equals the previous one (over the moving band, once that is known), or
        /// nearly does (a blinking caret, a ticking clock) and no exact shift explains the difference.
        /// </summary>
        private bool Unmoved(ulong[] cur, int[] frame)
        {
            int same = 0;
            for (int i = 0; i < _h; i++) if (cur[i] == _prevHash[i]) same++;
            if (same == _h) return true;
            int header = _layoutKnown ? _r.Header : 0, body = _layoutKnown ? _h - _r.Header - _r.Footer : _h;
            if (same >= _h * _o.MinMatch)
            {
                // nearly all the same: moved only if the content lines up exactly one or more rows further on
                for (int d = 1; d <= body - _o.MinOverlap; d++)
                {
                    bool all = true;
                    for (int i = 0; i < body - d && all; i++) all = _prevHash[header + d + i] == cur[header + i];
                    if (all) return false;
                }
                return true;
            }
            // a lot changed, but maybe only something on the page that changes by itself (a spinner, a video, a clock):
            // it stayed put if most rows with something on them are where they were and nothing votes for a shift.
            // Before the first join the rows span the whole width, fixed sidebar and all, so a page that moved beside
            // a sidebar would have no row that matches anywhere: compare only the columns that changed (v0.1.21 called
            // a real first scroll "nothing moved" that way)
            ulong[] prevHash = _prevHash; bool[] prevPlain = _prevPlain;
            if (!_layoutKnown && frame != null && _first != null)
            {
                DetectBand(_first, frame, out int l, out int r);
                prevHash = RowHashes(_first, l, r); prevPlain = PlainRows(_first, l, r);
                cur = RowHashes(frame, l, r);
            }
            int content = 0, stay = 0;
            for (int i = header; i < header + body; i++)
            {
                if (prevPlain[i]) continue;
                content++;
                if (cur[i] == prevHash[i]) stay++;
            }
            if (content == 0 || stay * 2 < content) return false;
            var seen = new Dictionary<ulong, int>();
            for (int i = 0; i < body; i++) if (!prevPlain[header + i]) { seen.TryGetValue(prevHash[header + i], out int c); seen[prevHash[header + i]] = c + 1; }
            var once = new bool[body];
            for (int i = 0; i < body; i++) once[i] = !prevPlain[header + i] && seen[prevHash[header + i]] == 1;
            var plain = new bool[_h];   // the new frame's plain rows aren't known here; any row may vote
            var votes = ShiftVotes(prevHash, cur, plain, once, header, body, -1, -1);
            int best = 0;
            for (int d = 1; d < votes.Length; d++) best = Math.Max(best, votes[d]);
            return best < Math.Max(_o.MinOverlap, Math.Min(10, body / 10)) && best * 2 < stay;
        }

        // ---------------- floating parts: fixed on screen over the moving page ----------------

        /// <summary>
        /// After a join (content moved up <paramref name="d"/> rows from <paramref name="a"/> to <paramref name="b"/>):
        /// finds the small parts that stayed put on screen inside the scrolling part, notes the result rows they cover in
        /// both views, and puts the page back over any covered rows that <paramref name="b"/> shows clear of them.
        /// Returns a note for the log (empty when nothing floats).
        /// </summary>
        private string TrackFloating(int[] a, int[] b, int d, int top, int bottom, int posA, int posB, int pointerA, int pointerB)
        {
            _floatPrev = _float;
            _float = FindFloating(a, b, d, top, bottom, pointerA, pointerB);
            // a part found before is still there if its place looks the same in both views: this join may not show
            // enough of its edges against the page moving under it (a plain stretch of page, a hover), and a copy
            // left uncounted would repeat
            foreach (var old in _floatPrev)
            {
                if (old.Y0 < top || old.Y1 > bottom || !StillThere(a, b, old)) continue;
                int same = _float.FindIndex(f => old.X0 < f.X1 && f.X0 < old.X1 && old.Y0 < f.Y1 && f.Y0 < old.Y1);
                if (same < 0) _float.Add(old);
                else
                {
                    var f = _float[same];
                    f.X0 = Math.Min(f.X0, old.X0); f.X1 = Math.Max(f.X1, old.X1);
                    f.Y0 = Math.Min(f.Y0, old.Y0); f.Y1 = Math.Max(f.Y1, old.Y1);
                    _float[same] = f;
                }
            }
            for (int i = 0; i < _float.Count; i++)
            {
                var f = _float[i]; int seen = 0;
                foreach (var old in _floatPrev) if (Overlaps(old, f)) seen = Math.Max(seen, old.Seen);
                f.Seen = seen + 1; _float[i] = f;
            }
            if (_float.Count > _r.FloatingParts) _r.FloatingParts = _float.Count;
            foreach (var box in _float)
            {
                Cover(box, posA);
                Cover(box, posB);
            }
            // a part that fades or slides in shows up in a few views before it stays put long enough to be found, and
            // a part merged with one found before hides that it is new: put the page from a back over its place in the
            // few views before a (they have scrolled out of b, but a still shows them clear of it)
            var earlier = new List<int>();
            for (int i = _sources.Count - 1; i >= 0 && earlier.Count < FadeBack; i--)
            {
                int p = _sources[i].Pos;
                if (p != posA && p != posB && !earlier.Contains(p)) earlier.Add(p);
            }
            int backRows = 0;
            foreach (var box in _float)
                if (box.Seen >= 2) foreach (int p in earlier) backRows += BackFill(a, top, bottom, posA, Widen(box, top, bottom), p);
            // a part that was there and isn't now may be fading or sliding away: keep its place (widened, as a slide
            // moves it) covered until the page shows through it cleanly or a few joins have passed
            var fading = new List<(Box Box, Box Part, int Left)>();
            foreach (var old in _floatPrev)
                if (old.Seen >= 2 && !_float.Exists(f => Overlaps(f, old))) fading.Add((Widen(old, top, bottom), old, FadeJoins));
            foreach (var f in _fading)
                if (f.Left > 1 && !_float.Exists(x => Overlaps(x, f.Part)) && !fading.Exists(x => Overlaps(x.Part, f.Part))) fading.Add((f.Box, f.Part, f.Left - 1));
            _fading = new List<(Box, Box, int)>();
            foreach (var f in fading)
            {
                if (f.Box.Y0 < top || f.Box.Y1 > bottom) continue;
                Cover(f.Box, posA);
                if (Clean(a, b, d, bottom, f.Part)) continue;
                Cover(f.Box, posB);
                _fading.Add(f);
            }
            if (_covered.Count == 0) return "";
            int fixedRows = Uncover(b, top, bottom, posB, pointerB);
            return _float.Count + _fading.Count == 0 ? "" : "floating part(s) " + string.Join("; ", _float)
                + (_fading.Count > 0 ? ", fading " + string.Join("; ", _fading.ConvertAll(f => f.Box)) : "")
                + ", rows uncovered " + fixedRows + (backRows > 0 ? ", put back " + backRows : "") + ", still covered " + _covered.Count;
        }

        /// <summary>
        /// The small parts inside the scrolling part that stayed put between two views: edge pixels the same at the same
        /// place in both but not where the page's scroll puts them (moving content always matches its moved place, so only
        /// something fixed on screen, or a changed spot, can do this). Pixels are gathered in 8 x 8 cells; joined cells
        /// with enough such pixels make a part, grown over the edge rows that don't follow the scroll either (a shadow).
        /// Parts must be small: a quarter of the scrolling part at most.
        /// </summary>
        internal List<Box> FindFloating(int[] a, int[] b, int d, int top, int bottom, int pointerA = -1, int pointerB = -1)
        {
            var found = new List<Box>();
            if (d <= 0 || bottom - top < 16) return found;
            // Ignore scrollbar margins when estimating movement, but inspect the full
            // band we actually copy. Floating buttons often sit in that margin.
            int x0 = _bandL, x1 = _bandR;
            const int C = 8;
            int cw = (x1 - x0 + C - 1) / C, ch = (bottom - top + C - 1) / C;
            var count = new int[cw * ch];
            var minX = new int[cw * ch]; var maxX = new int[cw * ch]; var minY = new int[cw * ch]; var maxY = new int[cw * ch];
            for (int y = top; y < bottom; y++)
            {
                int row = y * _w;
                bool down = y + d < bottom, up = y - d >= top;
                if (!down && !up) continue;
                int rowDown = (y + d) * _w, rowUp = (y - d) * _w;
                int cy = (y - top) / C;
                for (int x = x0; x < x1; x++)
                {
                    int p = b[row + x];
                    if (a[row + x] != p) continue;
                    if (down && a[rowDown + x] == p) continue;
                    if (up && b[rowUp + x] == a[row + x]) continue;
                    // only edges count (an outline, a glyph): inside a patch of one colour the same place can agree by
                    // chance (two bubbles' backgrounds), and the place the scroll points to may itself be under a part
                    if ((x == x0 || b[row + x - 1] == p) && (x == x1 - 1 || b[row + x + 1] == p) && (y == top || b[row - _w + x] == p) && (y == bottom - 1 || b[row + _w + x] == p)) continue;
                    int c = cy * cw + (x - x0) / C;
                    if (count[c]++ == 0) { minX[c] = maxX[c] = x; minY[c] = maxY[c] = y; }
                    else { if (x < minX[c]) minX[c] = x; if (x > maxX[c]) maxX[c] = x; if (y > maxY[c]) maxY[c] = y; }
                }
            }
            var seen = new bool[cw * ch];
            var stack = new Stack<int>();
            long maxArea = (long)(x1 - x0) * (bottom - top) / 4;
            for (int c0 = 0; c0 < count.Length; c0++)
            {
                if (seen[c0] || count[c0] < 2) continue;
                var box = new Box { X0 = int.MaxValue, Y0 = int.MaxValue, X1 = int.MinValue, Y1 = int.MinValue };
                int pixels = 0;
                stack.Push(c0); seen[c0] = true;
                while (stack.Count > 0)
                {
                    int c = stack.Pop();
                    pixels += count[c];
                    box.X0 = Math.Min(box.X0, minX[c]); box.X1 = Math.Max(box.X1, maxX[c] + 1);
                    box.Y0 = Math.Min(box.Y0, minY[c]); box.Y1 = Math.Max(box.Y1, maxY[c] + 1);
                    int cx = c % cw, cy = c / cw;
                    for (int ny = cy - 1; ny <= cy + 1; ny++)
                        for (int nx = cx - 1; nx <= cx + 1; nx++)
                        {
                            if (nx < 0 || ny < 0 || nx >= cw || ny >= ch) continue;
                            int n = ny * cw + nx;
                            if (seen[n] || count[n] < 2) continue;
                            seen[n] = true; stack.Push(n);
                        }
                }
                // Even a single-cell glyph can be fixed. Its edges must stay at the same
                // screen pixels and disagree with the aligned page in both available views.
                if (pixels < 12 || box.X1 - box.X0 < 3 || box.Y1 - box.Y0 < 3) continue;
                if ((long)(box.X1 - box.X0) * (box.Y1 - box.Y0) > maxArea) continue;
                box.Pixels = pixels;
                found.Add(box);
            }
            // A part also shows where the scroll points from its place: what the other view has there is the part, so
            // a few pixels that agree there by chance (dense text in both views) look fixed too. Of two parts the scroll
            // links (one d rows above the other), the one with fewer such pixels for its size is that echo.
            var echo = new bool[found.Count];
            for (int i = 0; i < found.Count; i++)
                for (int j = 0; j < found.Count; j++)
                {
                    Box p = found[i], q = found[j];   // q is d rows above p?
                    if (i == j || p.X0 >= q.X1 || q.X0 >= p.X1 || q.Y0 + d >= p.Y1 || p.Y0 >= q.Y1 + d) continue;
                    if (Density(q) < Density(p)) echo[j] = true; else echo[i] = true;
                }
            var keep = new List<Box>();
            for (int i = 0; i < found.Count; i++)
            {
                if (echo[i]) continue;
                var box = found[i];
                var anchors = new List<int>();
                for (int y = box.Y0; y < box.Y1; y++)
                    for (int x = box.X0; x < box.X1; x++)
                    {
                        int at = y * _w + x, color = b[at];
                        if (a[at] == color && (y + d < bottom || y - d >= top) && (y + d >= bottom || a[at + d * _w] != color)
                            && (y - d < top || b[at - d * _w] != color)) anchors.Add(at);
                    }
                int samples = Math.Min(48, anchors.Count);
                box.Anchors = new int[samples];
                for (int k = 0; k < samples; k++) box.Anchors[k] = anchors[(int)((long)k * anchors.Count / samples)];
                GrowOverEdge(a, b, d, top, bottom, x0, x1, ref box);
                keep.Add(box);
            }
            return keep;
        }

        private static bool Overlaps(Box p, Box q) => p.X0 < q.X1 && q.X0 < p.X1 && p.Y0 < q.Y1 && q.Y0 < p.Y1;

        /// <summary>A lost part's place, grown by half its size each way (a button sliding out as it fades).</summary>
        private Box Widen(Box box, int top, int bottom)
        {
            int mx = (box.X1 - box.X0) / 2, my = (box.Y1 - box.Y0) / 2;
            box.X0 = Math.Max(_bandL, box.X0 - mx); box.X1 = Math.Min(_bandR, box.X1 + mx);
            box.Y0 = Math.Max(top, box.Y0 - my); box.Y1 = Math.Min(bottom, box.Y1 + my);
            return box;
        }

        /// <summary>
        /// True when <paramref name="b"/> shows plain page in the place: every pixel there is the one the scroll brought
        /// up from <paramref name="a"/>. Unknown (not enough rows below to compare, as for a part just above a message
        /// box) counts as not clean: the place then stays covered for <see cref="FadeJoins"/> joins.
        /// </summary>
        private bool Clean(int[] a, int[] b, int d, int bottom, Box box)
        {
            int n = 0, odd = 0;
            for (int y = box.Y0; y < box.Y1 && y + d < bottom; y++)
                for (int x = box.X0; x < box.X1; x++) { n++; if (b[y * _w + x] != a[(y + d) * _w + x]) odd++; }
            return n >= (box.X1 - box.X0) * (box.Y1 - box.Y0) / 4 && odd * 100 <= n;
        }

        /// <summary>Track the control itself when a small scroll leaves too few newly exposed edges to detect it again.</summary>
        private bool StillThere(int[] a, int[] b, Box box)
        {
            int same = 0;
            foreach (int at in box.Anchors) if (a[at] == b[at]) same++;
            return box.Anchors.Length >= 4 && same * 4 >= box.Anchors.Length * 3;
        }

        private static double Density(Box b) => b.Pixels / (double)Math.Max(1, (b.X1 - b.X0) * (b.Y1 - b.Y0));

        /// <summary>
        /// Widens a floating part by a 4-pixel margin, then by up to 16 more on each side while the next line still has
        /// at least two pixels that don't follow the scroll: a soft shadow or a glow round a button. Too wide costs
        /// nothing (the page from a later view goes there), too narrow leaves a ring behind.
        /// </summary>
        private void GrowOverEdge(int[] a, int[] b, int d, int top, int bottom, int x0, int x1, ref Box box)
        {
            bool Odd(int x, int y)
            {
                int i = y * _w + x, p = b[i];
                bool down = y + d < bottom, up = y - d >= top;
                if (down && a[(y + d) * _w + x] == p) return false;
                if (up && b[(y - d) * _w + x] == a[i]) return false;
                return down || up;
            }
            bool Line(int fx, int tx, int fy, int ty)
            {
                int odd = 0, n = 0;
                for (int y = fy; y < ty; y++) for (int x = fx; x < tx; x++) { n++; if (Odd(x, y)) odd++; }
                return odd >= 2;
            }
            box.X0 = Math.Max(x0, box.X0 - 4); box.X1 = Math.Min(x1, box.X1 + 4);
            box.Y0 = Math.Max(top, box.Y0 - 4); box.Y1 = Math.Min(bottom, box.Y1 + 4);
            for (int k = 0; k < 16 && box.Y0 > top && Line(box.X0, box.X1, box.Y0 - 1, box.Y0); k++) box.Y0--;
            for (int k = 0; k < 16 && box.Y1 < bottom && Line(box.X0, box.X1, box.Y1, box.Y1 + 1); k++) box.Y1++;
            for (int k = 0; k < 16 && box.X0 > x0 && Line(box.X0 - 1, box.X0, box.Y0, box.Y1); k++) box.X0--;
            for (int k = 0; k < 16 && box.X1 < x1 && Line(box.X1, box.X1 + 1, box.Y0, box.Y1); k++) box.X1++;
        }

        /// <summary>Notes the result rows a part covers in the view whose rows went to the result at <paramref name="pos"/>.</summary>
        private void Cover(Box box, int pos)
        {
            for (int y = box.Y0; y < box.Y1; y++)
            {
                int r = y + pos;
                if (r < 0 || r >= _length || SourcePos(r) != pos) continue;
                if (!_covered.TryGetValue(r, out var spans)) _covered[r] = spans = new List<(int X0, int X1)>();
                int left = box.X0, right = box.X1;
                for (int i = spans.Count - 1; i >= 0; i--)
                {
                    var existing = spans[i];
                    if (existing.X1 < left || existing.X0 > right) continue;
                    left = Math.Min(left, existing.X0); right = Math.Max(right, existing.X1);
                    spans.RemoveAt(i);
                }
                spans.Add((left, right));
            }
        }

        /// <summary>
        /// Copies the page from <paramref name="a"/> over <paramref name="box"/>'s place in the view whose rows went to the
        /// result at <paramref name="pos"/>, where a shows those rows clear of every floating part. Returns how many rows.
        /// </summary>
        private int BackFill(int[] a, int top, int bottom, int posA, Box box, int pos)
        {
            List<int> starts = null;
            int n = 0;
            for (int y = box.Y0; y < box.Y1; y++)
            {
                int r = y + pos, ya = r - posA;
                if (r < 0 || r >= _length || ya < top || ya >= bottom || SourcePos(r) != pos || _covered.ContainsKey(r)) continue;
                bool Hides(Box f) => ya >= f.Y0 && ya < f.Y1 && box.X0 < f.X1 && box.X1 > f.X0;
                if (_float.Exists(Hides) || _floatPrev.Exists(Hides) || _fading.Exists(f => Hides(f.Box))) continue;
                if (starts == null)
                {
                    starts = new List<int>(_chunks.Count);
                    int acc = 0;
                    foreach (var c in _chunks) { starts.Add(acc); acc += c.Length / _w; }
                }
                VirtualRow(r, starts, out int[] arr, out int offset);
                Array.Copy(a, ya * _w + box.X0, arr, offset + box.X0, box.X1 - box.X0);
                n++;
            }
            return n;
        }

        /// <summary>Where the result row came from: the pos of the view it was copied from, or int.MinValue.</summary>
        private int SourcePos(int row)
        {
            for (int i = _sources.Count - 1; i >= 0; i--)
                if (row >= _sources[i].Start && row < _sources[i].End) return _sources[i].Pos;
            return int.MinValue;
        }

        /// <summary>Copies the page from <paramref name="b"/> over covered result rows it shows clear of every floating part. Returns how many.</summary>
        private int Uncover(int[] b, int top, int bottom, int pos, int pointer)
        {
            var done = new List<int>();
            var starts = new List<int>(_chunks.Count);
            int acc = 0;
            foreach (var c in _chunks) { starts.Add(acc); acc += c.Length / _w; }
            foreach (var kv in _covered)
            {
                int r = kv.Key, y = r - pos;
                if (y < top || y >= bottom || SourcePos(r) == pos) continue;
                VirtualRow(r, starts, out int[] arr, out int offset);
                var spans = kv.Value;
                for (int i = spans.Count - 1; i >= 0; i--)
                {
                    var span = spans[i];
                    bool Covers(Box f) => y >= f.Y0 && y < f.Y1 && span.X0 < f.X1 && span.X1 > f.X0;
                    if (_float.Exists(Covers) || _floatPrev.Exists(Covers) || _fading.Exists(f => Covers(f.Box))) continue;
                    Array.Copy(b, y * _w + span.X0, arr, offset + span.X0, span.X1 - span.X0);
                    spans.RemoveAt(i);
                }
                if (spans.Count == 0) done.Add(r);
            }
            foreach (var r in done) _covered.Remove(r);
            return done.Count;
        }

        // ---------------- helpers ----------------

        /// <summary>Stitches a list of frames in one go (what the self-test feeds). Horizontal frames are transposed, stitched and turned back.</summary>
        public static StitchResult Stitch(IList<int[]> frames, int width, int height, StitchOptions options = null, bool horizontal = false)
        {
            if (frames == null || frames.Count == 0) throw new ArgumentException("No frames.");
            var s = horizontal ? new ScrollStitcher(height, width, options) : new ScrollStitcher(width, height, options);
            foreach (var f in frames)
            {
                var step = s.Add(horizontal ? Transpose(f, width, height) : f);
                if (step.IsEnd || step.Truncated) break;
            }
            var r = s.Finish();
            if (horizontal)
            {
                r.Pixels = Transpose(r.Pixels, r.Width, r.Height);
                int w = r.Height; r.Height = r.Width; r.Width = w;
            }
            return r;
        }

        /// <summary>Swaps rows and columns: a w x h image becomes h x w.</summary>
        public static int[] Transpose(int[] px, int width, int height)
        {
            var t = new int[px.Length];
            for (int y = 0; y < height; y++)
            {
                int row = y * width;
                for (int x = 0; x < width; x++) t[x * height + y] = px[row + x];
            }
            return t;
        }
    }
}
