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
        internal Inset LastInset { get; private set; }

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

        internal sealed class Inset
        {
            public int Top, Bottom, Left, Right, Shift;
            public bool Ambiguous, Wait;
            public string Detail;
        }

        // Work in the new frame's coordinates. Usually the page is stationary. If one wheel
        // gesture moves both sections, compare against the old page shifted by the proven
        // outer distance, and require matching page text on BOTH sides of the table.
        private Inset FindInset(int[] frame, ulong[] hash, int pointer, bool settled, int page = 0)
        {
            int top = _r.Header, bottom = _h - _r.Footer - page;
            while (top < bottom && hash[top] == _prevHash[top + page]) top++;
            while (bottom > top && hash[bottom - 1] == _prevHash[bottom - 1 + page]) bottom--;
            int height = bottom - top;
            // The normal first-join logic handles larger views, including fixed sidebars.
            if (!_layoutKnown && height >= MinBody &&
                (height > _o.PointerRadius * 2 + 1 || (pointer < 0 && _prevPointer < 0))) return null;
            if (height < _o.MinOverlap * 2 || BodyHeight - page - height < Math.Max(12, BodyHeight / 16)) return null;

            // Blank margins can stay identical during an ordinary scroll. Require distinct
            // stationary content in the part of the page already known to scroll.
            bool Anchored(int from, int to)
            {
                var pinned = new HashSet<ulong>();
                for (int y = from; y < to; y++)
                    if (!_prevPlain[y + page] && (page == 0 || _prevHash[y] != hash[y])
                        && pinned.Add(hash[y]) && pinned.Count >= _o.MinOverlap) return true;
                return false;
            }
            bool above = Anchored(_r.Header, top), below = Anchored(bottom, _h - _r.Footer - page);
            if (page == 0 ? !above && !below : !above || !below) return null;

            // Take the full span, including separate columns of a table. Static labels beside
            // the section must not participate in the hash or repeat in the added rows.
            // The outer thumb also moved on a chained turn. Do not mistake it for the
            // edge of the table and accidentally include the table's own thumb in the hash.
            int limit = _bandR;
            if (page > 0) CompareRange(_bandL, _bandR, out _, out limit);
            int left = limit, right = _bandL;
            for (int y = top; y < bottom; y++)
            {
                int row = y * _w, old = (y + page) * _w;
                for (int x = _bandL; x < left; x++)
                    if (_prev[old + x] != frame[row + x]) { left = x; break; }
                for (int x = limit - 1; x >= right; x--)
                    if (_prev[old + x] != frame[row + x]) { right = x + 1; break; }
            }
            if (right - left < Math.Max(12, _w / 16)) return null;
            // During a repaint the unfinished half of a page can look stationary.
            if (!settled && (!above || !below))
                return new Inset { Wait = true, Detail = "waiting for the edge of the section to settle" };

            // A quiet last line may compare equal in two consecutive views. Keep an established
            // edge if that line still fits the overlap, so new rows stay after the previous ones.
            int pos = _prevPos + page;
            int slack = Math.Max(_o.MinOverlap, Math.Min(32, height / 6));
            foreach (var part in _insets)
                if (part.Row > pos + bottom && part.Row <= _length && part.Row - pos - bottom <= slack)
                    bottom = part.Row - pos;

            var a = RowHashes(_prev, left, right);
            var b = RowHashes(frame, left, right);
            var plainA = PlainRows(_prev, left, right);
            var plainB = PlainRows(frame, left, right);
            if (page > 0)
            {
                Array.Copy(a, page, a, 0, _h - page);
                Array.Copy(plainA, page, plainA, 0, _h - page);
            }
            var match = FindShift(a, plainA, b, plainB, top, bottom - top, page == 0 ? _prev : null, frame, left, right,
                _prevPointer - page, pointer, false);
            if (!match.Ambiguous && match.Shift == 0 && (pointer >= 0 || _prevPointer >= 0))
            {
                // In a short list the pointer exclusion can hide the entire overlap. Only
                // accept a second pass when every row in that overlap agrees exactly.
                var exact = ExactShift(a, plainA, b, plainB, top, bottom);
                if (exact.Shift > 0) match = exact;
            }
            if (match.Shift <= 0 || match.Lead + match.Trail != 0)
                return new Inset { Ambiguous = match.Ambiguous, Detail = "no confident overlap inside section " + top + "-" + bottom + ": " + match.Note };

            // An exact row-sized step can leave the first label of every row unchanged.
            // Extend over columns that also agree at the proven offset. Stop at the first
            // fixed neighbor whose pixels do not follow the table.
            int shift = match.Shift;
            bool Follows(int x)
            {
                for (int y = top; y + shift < bottom; y++)
                    if (frame[y * _w + x] != _prev[(y + shift + page) * _w + x]) return false;
                return true;
            }
            while (left > _bandL && Follows(left - 1)) left--;
            while (right < _bandR && Follows(right)) right++;

            return new Inset { Top = top, Bottom = bottom, Left = left, Right = right, Shift = shift,
                Detail = "section " + top + "-" + bottom + " moved " + match.Shift + " rows, pinned " + match.Proof };
        }

        private Match ExactShift(ulong[] before, bool[] plainBefore, ulong[] after, bool[] plainAfter, int top, int bottom)
        {
            var match = FindShift(before, plainBefore, after, plainAfter, top, bottom - top, allowLive: false);
            if (match.Shift <= 0 || match.Lead + match.Trail != 0) return default;
            for (int y = top; y + match.Shift < bottom; y++)
                if (before[y + match.Shift] != after[y]) return default;
            return match;
        }

        private bool ShortBody => _layoutKnown && BodyHeight <= _o.PointerRadius * 2 + 1;

        private void AddInset(int[] frame, Inset part, int page)
        {
            LastInset = part;
            int take = Math.Min(part.Shift, Math.Max(0, _o.MaxLength - Length));
            if (take > 0)
            {
                var fill = SideFill(frame, part.Top, part.Bottom, part.Left, part.Right);
                Insert(_prevPos + page + part.Bottom, BandRows(frame, part.Bottom - part.Shift, take, part.Left, part.Right, fill));
            }
            if (take < part.Shift) _r.Truncated = true;
        }

        // Tables often have wide gutters. DetectBand deliberately chooses the busiest group,
        // but other columns that independently demonstrate the same motion belong to it too.
        private bool WidenAligned(int[] frame, int top, int bottom, int shift, ref int left, ref int right)
        {
            int l = left, r = right;
            for (int x = 0; x < _w; x++)
            {
                if (x >= left && x < right) continue;
                int moved = 0, bad = 0;
                for (int y = top; y + shift < bottom; y++)
                {
                    int i = y * _w + x;
                    if (frame[i] == _prev[i]) continue;
                    if (frame[i] == _prev[i + shift * _w]) moved++;
                    else bad++;
                }
                if (moved >= _o.MinOverlap && bad * 10 <= moved)
                {
                    l = Math.Min(l, x);
                    r = Math.Max(r, x + 1);
                }
            }
            if (l == left && r == right) return false;
            left = l; right = r;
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
