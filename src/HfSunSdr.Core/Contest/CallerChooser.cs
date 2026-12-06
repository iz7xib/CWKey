// HF-Sun-SDR — decodificatore e keyer CW per SunSDR2 DX via TCI
// Copyright (C) 2026 IZ0JNY
// Assistente di «run» per i contest: Copyright (C) 2026 IZ7XIB
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using HfSunSdr.Morse;
namespace HfSunSdr.Contest
{
    /// <summary>Un nominativo candidato con la confidenza (0-1) e il motivo.</summary>
    public sealed record CallerCandidate(string Call, double Confidence, bool InDatabase, bool Corrected, bool CtyValid, int Count, string Reason);

    /// <summary>Esito della scelta: il migliore, tutti i candidati, un frammento (es. «IU8») se non c'è un nominativo intero.</summary>
    public sealed record CallerChoice(CallerCandidate? Best, IReadOnlyList<CallerCandidate> All, string? Fragment, bool Ambiguous);

    /// <summary>
    /// Sceglie chi ha risposto al CQ dal testo decodificato: forma del nominativo, validità del prefisso (cty.dat),
    /// presenza in SCP, correzione di un elemento Morse e ripetizione.
    /// </summary>
    public sealed class CallerChooser
    {
        private static readonly Regex Shape = new(@"^(?:[A-Z0-9]{1,3}/)?[A-Z0-9]{1,3}[0-9][A-Z]{1,4}(?:/[A-Z0-9]{1,3})?$", RegexOptions.Compiled);
        private static readonly HashSet<string> NotCalls = new() { "TU", "DE", "CQ", "QRZ", "TEST", "AGN", "PSE", "NR", "NO", "UR", "73", "K", "KN", "R" };
        private readonly CallDatabase? _db;
        private readonly CtyDat? _cty;
        public string MyCall { get; set; } = "";

        public CallerChooser(CallDatabase? db, CtyDat? cty) { _db = db; _cty = cty; }

        public static bool SameCall(string a, string b) => string.Equals(CallDatabase.Base(a), CallDatabase.Base(b), StringComparison.Ordinal) || a == b;

        public CallerChoice Choose(string text)
        {
            var counts = new Dictionary<string, int>();
            var fragments = new Dictionary<string, int>();
            foreach (var raw in (text ?? "").ToUpperInvariant().Split(new[] { ' ', '\t', '\r', '\n', '=', ',', '.', ';', ':' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string t = raw.Trim('?', '!', '-');
                if (t.Length < 2 || NotCalls.Contains(t) || t == MyCall || ExchangeParser.DecutNumber(t) != null) continue;
                if (Shape.IsMatch(t) && (_cty == null || _cty.Check(t).Valid)) counts[t] = counts.GetValueOrDefault(t) + 1;
                else if (t.Any(char.IsAsciiDigit) && t.Any(char.IsAsciiLetter) && t.All(c => char.IsAsciiLetterOrDigit(c) || c == '/')) fragments[t] = fragments.GetValueOrDefault(t) + 1;
            }
            // le varianti sbagliate di un elemento si sommano al nominativo noto
            var merged = new Dictionary<string, (int count, bool corrected)>();
            foreach (var kv in counts)
            {
                string c = kv.Key;
                bool corrected = false;
                // come in Callsign.Find: si corregge solo quel che si è sentito una volta; ripetuto uguale è probabilmente giusto, anche se nuovo
                if (_db != null && kv.Value == 1 && !_db.Contains(c))
                {
                    string? fix = _db.Correct(c);
                    if (fix != null && fix != c) { c = fix; corrected = true; }
                }
                var cur = merged.TryGetValue(c, out var m) ? m : (0, true);
                merged[c] = (cur.Item1 + kv.Value, cur.Item2 && corrected);
            }
            var list = new List<CallerCandidate>();
            foreach (var kv in merged)
            {
                string c = kv.Key;
                int n = kv.Value.count;
                bool known = _db != null && _db.Contains(c);
                bool cty = _cty == null || _cty.Check(c).Valid;
                double conf = cty ? 0.15 : 0;
                string why = cty ? "prefisso valido" : "prefisso sconosciuto";
                if (known) { conf += kv.Value.corrected ? 0.30 : 0.45; why += kv.Value.corrected ? ", corretto con SCP" : ", in SCP"; }
                else why += ", non in SCP";
                if (n >= 2) { conf += 0.25; why += $", visto {n} volte"; }
                if (n >= 3) conf += 0.10;
                if (n >= 4) conf += 0.15;
                list.Add(new CallerCandidate(c, Math.Min(0.99, Math.Round(conf, 3)), known, kv.Value.corrected, cty, n, why));
            }
            list.Sort((a, b) => b.Confidence.CompareTo(a.Confidence));
            bool ambiguous = list.Count >= 2 && list[1].Confidence >= 0.4 && list[1].Confidence >= list[0].Confidence - 0.1;
            if (ambiguous)
            {
                // più chiamanti alla pari: meno sicuri di aver preso quello giusto
                list[0] = list[0] with { Confidence = Math.Round(list[0].Confidence * 0.85, 3), Reason = list[0].Reason + ", più chiamanti" };
            }
            string? frag = null;
            foreach (var f in fragments.OrderByDescending(f => f.Key.Length)) { frag = f.Key; break; }
            return new CallerChoice(list.Count > 0 ? list[0] : null, list, frag, ambiguous);
        }
    }
}
