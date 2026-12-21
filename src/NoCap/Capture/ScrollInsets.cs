using System;
using System.Collections.Generic;

namespace NoCap.Capture
{
    internal sealed partial class ScrollStitcher
    {
        // Match physical frames in page coordinates. A table scrolling inside a stationary page adds
        // rows at its bottom edge, without moving any of the page's anchors or floating controls.
        // Keep only those extra rows, in page order. Equal anchors retain capture order.
        private readonly List<(int Row, int[] Pixels)> _insets = new List<(int, int[])>();
        private int _inserted;

        private void Insert(int row, int[] pixels)
        {
            int i = _insets.Count;
            while (i > 0 && _insets[i - 1].Row > row) i--;
            _insets.Insert(i, (row, pixels));
            _inserted += pixels.Length / _w;
        }

        private void ExpandRows(int[] result, int rows)
        {
            // Work backwards in the final allocation so the unread page stays intact.
            int extra = _inserted;
            for (int i = _insets.Count - 1; i >= 0; i--)
            {
                var (row, pixels) = _insets[i];
                Array.Copy(result, row * _w, result, (row + extra) * _w, (rows - row) * _w);
                extra -= pixels.Length / _w;
                Array.Copy(pixels, 0, result, (row + extra) * _w, pixels.Length);
                rows = row;
            }
        }

        private bool TryInset(int[] frame, ulong[] hash, int pointer, bool settled, out StitchStep step)
        {
            step = null;
            int top = _r.Header, bottom = _h - _r.Footer;
            while (top < bottom && hash[top] == _prevHash[top]) top++;
            while (bottom > top && hash[bottom - 1] == _prevHash[bottom - 1]) bottom--;
            int height = bottom - top;
            if (height < _o.MinOverlap * 2 || BodyHeight - height < Math.Max(12, BodyHeight / 16)) return false;

            // Blank margins can stay identical during an ordinary scroll. Require stationary,
            // distinct content in the part of the page already known to scroll.
            var pinned = new HashSet<ulong>();
            for (int y = _r.Header; y < _h - _r.Footer && pinned.Count < _o.MinOverlap; y++)
                if ((y < top || y >= bottom) && !_prevPlain[y]) pinned.Add(_prevHash[y]);
            if (pinned.Count < _o.MinOverlap) return false;

            // Take the full span, including separate columns of a table. Static labels beside
            // the section must not participate in the hash or repeat in the added rows.
            int left = _bandR, right = _bandL;
            for (int y = top; y < bottom; y++)
            {
                int row = y * _w;
                for (int x = _bandL; x < left; x++)
                    if (_prev[row + x] != frame[row + x]) { left = x; break; }
                for (int x = _bandR - 1; x >= right; x--)
                    if (_prev[row + x] != frame[row + x]) { right = x + 1; break; }
            }
            if (right - left < Math.Max(12, _w / 16)) return false;
            // During a repaint the unfinished half of a page can look stationary.
            if (!settled && (top == _r.Header || bottom == _h - _r.Footer))
            {
                step = new StitchStep { Rejected = true, Detail = "waiting for the edge of the section to settle" };
                return true;
            }
            // A quiet last line may compare equal in two consecutive views. Keep a previously
            // established bottom edge when that line is still in the overlap.
            foreach (var part in _insets)
                if (part.Row > _prevPos + bottom && part.Row <= _length && part.Row - _prevPos - bottom <= _o.MinOverlap)
                    bottom = part.Row - _prevPos;

            var a = RowHashes(_prev, left, right);
            var b = RowHashes(frame, left, right);
            var plainA = PlainRows(_prev, left, right);
            var plainB = PlainRows(frame, left, right);
            var match = FindShift(a, plainA, b, plainB, top, bottom - top, _prev, frame, left, right,
                _prevPointer, pointer, false);
            if (!match.Ambiguous && match.Shift == 0 && (pointer >= 0 || _prevPointer >= 0))
            {
                // In a short list the pointer exclusion can hide the entire overlap. Only
                // accept a second pass when every row in that overlap agrees exactly.
                var exact = FindShift(a, plainA, b, plainB, top, bottom - top, allowLive: false);
                if (exact.Shift > 0)
                {
                    int y = top;
                    while (y + exact.Shift < bottom && a[y + exact.Shift] == b[y]) y++;
                    if (y + exact.Shift == bottom) match = exact;
                }
            }
            if (match.Shift <= 0 || match.Lead + match.Trail != 0)
            {
                _r.NoOverlapCount++;
                step = new StitchStep { Rejected = true, NoOverlap = true, Ambiguous = match.Ambiguous,
                    Detail = "no confident overlap inside section " + top + "-" + bottom + ": " + match.Note };
                return true;
            }

            int take = Math.Min(match.Shift, Math.Max(0, _o.MaxLength - Length));
            if (take > 0)
            {
                var fill = SideFill(frame, top, bottom, left, right);
                Insert(_prevPos + bottom, BandRows(frame, bottom - match.Shift, take, left, right, fill));
            }
            _r.Frames++;
            _r.Shifts.Add(match.Shift);
            _r.Truncated = take < match.Shift;
            _prev = frame; _prevHash = hash; _prevPlain = PlainRows(frame, _bandL, _bandR); _prevPointer = pointer;
            step = new StitchStep { Shift = match.Shift, InsetHeight = height, Truncated = _r.Truncated,
                Detail = "section " + top + "-" + bottom + " moved " + match.Shift + " rows, pinned " + match.Proof };
            return true;
        }

        // When the very first scroll is inside the table, the page above and below it initially
        // looks like a fixed header and footer. Only reclassify it on evidence of a wider scroll.
        private bool OutsideChanged(ulong[] hash)
        {
            if (_insets.Count != 0 || _r.OverlayRows != 0) return false;
            int changed = 0;
            for (int y = 0; y < _h; y++)
                if ((y < _r.Header || y >= _h - _r.Footer) && hash[y] != _prevHash[y]) changed++;
            return changed >= Math.Max(12, _o.MinOverlap);
        }

        private bool ProvesParent(Match match, ulong[] before, ulong[] after, bool[] plain, int header, int footer)
        {
            if (match.Shift <= 0 || match.Lead + match.Trail != 0 || header > _r.Header || footer > _r.Footer) return false;
            var moved = new HashSet<ulong>();
            for (int y = header; y + match.Shift < _h - footer; y++)
            {
                int old = y + match.Shift;
                if (y >= _r.Header && old < _h - _r.Footer) continue;
                if (!plain[old] && before[old] == after[y] && before[y] != after[y]) moved.Add(after[y]);
            }
            return moved.Count >= _o.MinOverlap;
        }

        private void PromoteInset()
        {
            // The first chunk is the original viewport minus its footer. Later chunks already
            // contain just the new table rows, so reuse them and start the page from that first view.
            for (int i = 1; i < _chunks.Count; i++) Insert(_h - _r.Footer, _chunks[i]);
            _chunks.Clear();
            _sources.Clear();
            _float.Clear(); _floatPrev.Clear(); _fading.Clear(); _covered.Clear();
        }
    }
}
