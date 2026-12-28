using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;

namespace NoCap.Text
{
    internal enum SensitiveKind { Email, IPv4, IPv6, MacAddress, UrlWithToken, Phone, CardNumber, Guid, ProductKey, KeyLike }

    internal struct SensitiveMatch
    {
        public int Start;
        public int Length;
        public SensitiveKind Kind;
        public string Value;
        public int End => Start + Length;
        public override string ToString() => Kind + ": " + Value;
    }

    /// <summary>
    /// Finds things people usually hide before sharing a screenshot: email addresses, IPv4/IPv6 and MAC addresses,
    /// URLs that carry tokens, phone numbers, card numbers (Luhn-checked), GUIDs, product keys and long key- or
    /// serial-like strings. The pattern code works on plain text and needs no OCR, so it is fully testable;
    /// <see cref="FindRects"/> maps matches back to recognised word boxes.
    /// </summary>
    internal static class SmartRedactor
    {
        private const RegexOptions Opt = RegexOptions.CultureInvariant | RegexOptions.Compiled;

        private static readonly Regex Email = new Regex(@"(?<![\w.%+-])[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,24}(?![\w-])", Opt);
        private static readonly Regex Url = new Regex(@"(?<![\w/])(?:(?:https?|ftp)://|www\.)[^\s<>""'`]+", Opt | RegexOptions.IgnoreCase);
        private const string Octet = @"(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)";
        private static readonly Regex IPv4 = new Regex(@"(?<![\w.])" + Octet + @"(?:\." + Octet + @"){3}(?:/(?:3[0-2]|[12]?\d))?(?::\d{1,5})?(?![\w])(?!\.\d)", Opt);
        private static readonly Regex IPv6 = new Regex(@"(?<![\w:.])\[?(?=[0-9A-Fa-f]*:[0-9A-Fa-f]*:)[0-9A-Fa-f:]{2,39}(?:%[\w.]+)?\]?(?:/\d{1,3})?(?![\w:])", Opt);
        private static readonly Regex Mac = new Regex(@"(?<![\w:-])[0-9A-Fa-f]{2}([:-])(?:[0-9A-Fa-f]{2}\1){4}[0-9A-Fa-f]{2}(?![\w:-])|(?<![\w.])[0-9A-Fa-f]{4}\.[0-9A-Fa-f]{4}\.[0-9A-Fa-f]{4}(?![\w.])", Opt);
        private static readonly Regex Phone = new Regex(@"(?<![\w+])(?<cc>\+\d{1,3}[\s.-]?)?(?<area>\(\d{1,5}\)[\s.-]?)?(?<body>\d{1,5}(?:[\s.-]\d{2,5}){0,3}[\s.-]?\d{3,8})(?![\w])", Opt);
        private static readonly Regex Card = new Regex(@"(?<![\d-])(?:\d[ -]?){12,18}\d(?!\d)", Opt);
        private static readonly Regex Guid = new Regex(@"(?<![0-9A-Fa-f-])\{?[0-9A-Fa-f]{8}-(?:[0-9A-Fa-f]{4}-){3}[0-9A-Fa-f]{12}\}?(?![0-9A-Fa-f-])", Opt);
        private static readonly Regex ProductKey = new Regex(@"(?<![A-Za-z0-9-])[A-Za-z0-9]{5}(?:-[A-Za-z0-9]{5}){4}(?![A-Za-z0-9-])", Opt);
        private static readonly Regex Token = new Regex(@"\S+", Opt);
        private static readonly Regex Date = new Regex(@"^\d{4}[-./]\d{1,2}[-./]\d{1,2}$|^\d{1,2}[-./]\d{1,2}[-./]\d{2,4}$", Opt);

        private static readonly string[] VersionWords = { "version", "ver", "ver.", "v", "v.", "build", "release", "rev", "rev.", "firmware", "fw" };
        private static readonly string[] TokenParams =
        {
            "token", "access_token", "id_token", "refresh_token", "auth", "authorization", "key", "apikey", "api_key", "api-key",
            "sig", "signature", "secret", "client_secret", "code", "password", "passwd", "pwd", "pass", "session", "sessionid",
            "sid", "jwt", "otp", "ticket", "x-amz-signature", "x-amz-credential", "sv", "se", "sp", "st",
        };

        /// <summary>Every sensitive thing in one line of text (word boundaries are spaces).</summary>
        public static List<SensitiveMatch> FindMatches(string text)
        {
            var found = new List<SensitiveMatch>();
            if (string.IsNullOrWhiteSpace(text)) return found;

            foreach (Match m in Email.Matches(text)) Add(found, m, SensitiveKind.Email);
            foreach (Match m in Url.Matches(text))
            {
                string url = m.Value.TrimEnd('.', ',', ';', ')', ']', '!', '?');
                if (UrlHasToken(url)) found.Add(new SensitiveMatch { Start = m.Index, Length = url.Length, Kind = SensitiveKind.UrlWithToken, Value = url });
            }
            foreach (Match m in IPv4.Matches(text))
                if (!PrecededByVersionWord(text, m.Index)) Add(found, m, SensitiveKind.IPv4);
            foreach (Match m in IPv6.Matches(text))
                if (IsIPv6(m.Value)) Add(found, m, SensitiveKind.IPv6);
            foreach (Match m in Mac.Matches(text)) Add(found, m, SensitiveKind.MacAddress);
            foreach (Match m in Guid.Matches(text)) Add(found, m, SensitiveKind.Guid);
            foreach (Match m in ProductKey.Matches(text))
                if (m.Value.Count(char.IsDigit) >= 2) Add(found, m, SensitiveKind.ProductKey);
            foreach (Match m in Card.Matches(text))
            {
                string digits = new string(m.Value.Where(char.IsDigit).ToArray());
                if (digits.Length >= 13 && digits.Length <= 19 && Luhn(digits)) Add(found, m, SensitiveKind.CardNumber);
            }
            foreach (Match m in Phone.Matches(text))
                if (IsPhone(m) && !PrecededByVersionWord(text, m.Index) && !Overlaps(found, m.Index, m.Length, SensitiveKind.CardNumber)) Add(found, m, SensitiveKind.Phone);

            foreach (Match m in Token.Matches(text))
            {
                int lead = 0, trail = 0;
                string t = m.Value;
                while (lead < t.Length && "\"'([{<,;:!?".IndexOf(t[lead]) >= 0) lead++;
                while (trail < t.Length - lead && "\"')]}>,;:!?.".IndexOf(t[t.Length - 1 - trail]) >= 0) trail++;
                string core = t.Substring(lead, t.Length - lead - trail);
                int start = m.Index + lead;
                if (core.Length == 0 || Covered(found, start, core.Length)) continue;
                if (IsKeyLike(core)) found.Add(new SensitiveMatch { Start = start, Length = core.Length, Kind = SensitiveKind.KeyLike, Value = core });
            }
            return found.OrderBy(f => f.Start).ThenByDescending(f => f.Length).ToList();
        }

        /// <summary>True when the text holds anything <see cref="FindMatches"/> would hide.</summary>
        public static bool IsSensitive(string text) => FindMatches(text).Count > 0;

        private static void Add(List<SensitiveMatch> list, Match m, SensitiveKind kind) =>
            list.Add(new SensitiveMatch { Start = m.Index, Length = m.Length, Kind = kind, Value = m.Value });

        private static bool Overlaps(List<SensitiveMatch> list, int start, int length, SensitiveKind kind) =>
            list.Any(f => f.Kind == kind && f.Start < start + length && start < f.End);

        private static bool Covered(List<SensitiveMatch> list, int start, int length) =>
            list.Any(f => f.Start <= start && f.End >= start + length);

        private static bool PrecededByVersionWord(string text, int index)
        {
            int end = index;
            while (end > 0 && char.IsWhiteSpace(text[end - 1])) end--;
            int start = end;
            while (start > 0 && !char.IsWhiteSpace(text[start - 1])) start--;
            if (end == start) return false;
            string word = text.Substring(start, end - start).TrimEnd(':').ToLowerInvariant();
            return VersionWords.Contains(word);
        }

        private static bool IsIPv6(string candidate)
        {
            string s = candidate.Trim('[', ']');
            int slash = s.IndexOf('/');
            if (slash >= 0) s = s.Substring(0, slash);
            s = s.TrimEnd(']');
            int hexDigits = s.Count(Uri.IsHexDigit);
            int groups = s.Split(':').Count(g => g.Length > 0);
            if (hexDigits < 4 || groups < 2) return false;
            return IPAddress.TryParse(s, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6;
        }

        private static bool IsPhone(Match m)
        {
            string body = m.Groups["body"].Value;
            bool hasCc = m.Groups["cc"].Success, hasArea = m.Groups["area"].Success;
            int digits = m.Value.Count(char.IsDigit);
            if (digits < 10 || digits > 15) return false;
            var seps = body.Where(c => c == ' ' || c == '-' || c == '.').Distinct().ToList();
            if (seps.Count > 1) return false;                         // 2026-12-05 13.45 is a timestamp, not a number
            if (seps.Count == 0 && !hasCc && !hasArea) return false;   // a bare run of digits is an ID, not a phone number
            if (Date.IsMatch(body)) return false;
            var parts = body.Split(' ', '-', '.');
            if (seps.Count == 1 && seps[0] == '.' && parts.Length == 4 && parts.All(p => p.Length <= 3)) return false; // IPv4-shaped
            return true;
        }

        private static bool UrlHasToken(string url)
        {
            int q = url.IndexOfAny(new[] { '?', '#' });
            if (q >= 0)
            {
                foreach (var pair in url.Substring(q + 1).Split('&', '#', ';'))
                {
                    int eq = pair.IndexOf('=');
                    if (eq <= 0) continue;
                    string name = pair.Substring(0, eq).ToLowerInvariant();
                    string value = pair.Substring(eq + 1);
                    if (value.Length == 0) continue;
                    if (TokenParams.Contains(name) || name.EndsWith("token") || name.EndsWith("secret") || name.EndsWith("key") || IsKeyLike(Uri.UnescapeDataString(value))) return true;
                }
            }
            // credentials in the authority (user:pass@host) or a key-like path segment (signed links, invite codes)
            int scheme = url.IndexOf("://", StringComparison.Ordinal);
            string rest = scheme >= 0 ? url.Substring(scheme + 3) : url;
            int cut = rest.IndexOfAny(new[] { '?', '#' });
            if (cut >= 0) rest = rest.Substring(0, cut);
            int slash = rest.IndexOf('/');
            string authority = slash >= 0 ? rest.Substring(0, slash) : rest;
            if (authority.Contains("@")) return true;
            return slash >= 0 && rest.Substring(slash).Split('/').Any(IsKeyLike);
        }

        /// <summary>Luhn checksum over a string of digits (card numbers, IMEIs).</summary>
        public static bool Luhn(string digits)
        {
            if (string.IsNullOrEmpty(digits)) return false;
            int sum = 0; bool dbl = false;
            for (int i = digits.Length - 1; i >= 0; i--)
            {
                char c = digits[i];
                if (c < '0' || c > '9') return false;
                int d = c - '0';
                if (dbl) { d *= 2; if (d > 9) d -= 9; }
                sum += d; dbl = !dbl;
            }
            return sum % 10 == 0;
        }

        /// <summary>
        /// Key, token or serial: long mixed-up strings such as API keys, hashes and device serials, but not words,
        /// CamelCase names, versions or plain numbers.
        /// </summary>
        public static bool IsKeyLike(string t)
        {
            if (string.IsNullOrEmpty(t) || t.Length < 10) return false;
            if (t.Contains("@") || t.Contains("://")) return false;
            foreach (char c in t)
                if (!(c < 128 && (char.IsLetterOrDigit(c) || "+/=_.-".IndexOf(c) >= 0))) return false;
            int digits = t.Count(char.IsDigit), upper = t.Count(char.IsUpper), lower = t.Count(char.IsLower), letters = upper + lower;

            // hashes and hex identifiers
            string hex = t.Replace("-", "").Replace(":", "");
            if (hex.Length >= 16 && hex.All(Uri.IsHexDigit) && digits >= 2 && letters >= 1) return true;

            // device serials: a segment that keeps switching between letters and digits (5CG1234XYZ)
            foreach (var seg in t.Split('-', '_', '.'))
            {
                if (seg.Length < 8) continue;
                int sd = seg.Count(char.IsDigit), sl = seg.Count(char.IsLetter);
                if (sd >= 2 && sl >= 2 && Switches(seg, letterDigitOnly: true) >= 3) return true;
            }

            // API keys, base64 and JWTs: long, every class present and changing class far more often than words do
            if (t.Length >= 20 && digits >= 1 && upper >= 1 && lower >= 1 && Switches(t, letterDigitOnly: false) * 3 >= t.Length) return true;

            // upper-case access keys (AKIA...)
            if (t.Length >= 16 && lower == 0 && digits >= 1 && upper >= 12 && t.All(c => char.IsUpper(c) || char.IsDigit(c))) return true;
            return false;
        }

        private static int Switches(string s, bool letterDigitOnly)
        {
            int count = 0, last = -1;
            foreach (char c in s)
            {
                int cls = char.IsDigit(c) ? 0 : letterDigitOnly ? (char.IsLetter(c) ? 1 : -1) : char.IsUpper(c) ? 1 : char.IsLower(c) ? 2 : 3;
                if (cls < 0) continue;
                if (last >= 0 && cls != last) count++;
                last = cls;
            }
            return count;
        }

        /// <summary>
        /// Rectangles (image pixels) covering every recognised word that is, or is part of, something sensitive.
        /// One rectangle per match (the union of its words), padded and clamped to the image; overlapping ones merged.
        /// </summary>
        public static List<Rect> FindRects(OcrResult result, double padding = 3, double imageWidth = 0, double imageHeight = 0)
        {
            var rects = new List<Rect>();
            if (result == null) return rects;
            foreach (var line in result.Lines)
            {
                if (line.Words.Count == 0) continue;
                var sb = new StringBuilder();
                var spans = new List<(int Start, int End, OcrWord Word)>();
                foreach (var w in line.Words)
                {
                    if (sb.Length > 0) sb.Append(' ');
                    int s = sb.Length;
                    sb.Append(w.Text ?? "");
                    spans.Add((s, sb.Length, w));
                }
                foreach (var m in FindMatches(sb.ToString()))
                {
                    var r = Rect.Empty;
                    foreach (var sp in spans)
                        if (sp.Start < m.End && m.Start < sp.End) r.Union(sp.Word.Bounds);
                    if (r.IsEmpty) continue;
                    r.Inflate(padding, padding);
                    if (imageWidth > 0 && imageHeight > 0)
                    {
                        r.Intersect(new Rect(0, 0, imageWidth, imageHeight));
                        if (r.IsEmpty) continue;
                    }
                    rects.Add(r);
                }
            }
            return Merge(rects);
        }

        private static List<Rect> Merge(List<Rect> rects)
        {
            var list = new List<Rect>(rects);
            bool merged = true;
            while (merged)
            {
                merged = false;
                for (int i = 0; i < list.Count && !merged; i++)
                    for (int j = i + 1; j < list.Count; j++)
                    {
                        if (!list[i].IntersectsWith(list[j])) continue;
                        var u = list[i]; u.Union(list[j]);
                        list[i] = u; list.RemoveAt(j);
                        merged = true;
                        break;
                    }
            }
            return list;
        }
    }
}
