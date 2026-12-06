// HF-Sun-SDR — decodificatore e keyer CW per SunSDR2 DX via TCI
// Copyright (C) 2026 IZ0JNY
// Assistente di «run» per i contest: Copyright (C) 2026 IZ7XIB
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
namespace HfSunSdr.Contest
{
    /// <summary>Scambio ricevuto: i campi che si sono capiti e quelli che mancano (nomi «NR», «ZONE», «NAME»).</summary>
    public sealed record ParsedExchange(string? Rst, string? Number, string? Name, IReadOnlyList<string> Missing, string? Province = null)
    {
        public bool Complete => Missing.Count == 0;
        /// <summary>Non si è capito nulla.</summary>
        public bool Empty => Rst == null && Number == null && Name == null && Province == null;
        public int? NumberValue => int.TryParse(Number, out int n) ? n : null;
        public override string ToString() => string.Join(' ', new[] { Name, Rst, Number, Province }.Where(s => s != null));
    }

    /// <summary>Riconosce lo scambio nel testo decodificato, anche con i numeri abbreviati (T=0, N=9, A=1).</summary>
    public static class ExchangeParser
    {
        private static readonly HashSet<string> Stop = new()
        {
            "TU", "DE", "R", "TEST", "CQ", "QRZ", "K", "KN", "BK", "AGN", "PSE", "NR", "NAME", "ZONE", "RPT", "NO", "QSL", "73", "GL", "CWT", "EE", "UR", "FB",
        };
        private static readonly Regex RstLoose = new(@"^[1-5][1-9][1-9]$", RegexOptions.Compiled);
        private static readonly Regex RstStrict = new(@"^5[7-9]9$", RegexOptions.Compiled);

        /// <summary>
        /// Un numero scritto con le cifre abbreviate: T→0, N→9, A→1 («5NN» → «599», «T1N» → «019»). null se il pezzo
        /// non è un numero; deve contenere almeno una cifra vera, così parole come «AN» o «NA» non diventano numeri.
        /// </summary>
        public static string? DecutNumber(string token)
        {
            if (token.Length == 0 || token.Length > 6) return null;
            bool digit = false;
            var sb = new StringBuilder(token.Length);
            foreach (char c in token)
            {
                if (c is >= '0' and <= '9') { digit = true; sb.Append(c); }
                else if (c == 'T') sb.Append('0');
                else if (c == 'N') sb.Append('9');
                else if (c == 'A') sb.Append('1');
                else return null;
            }
            return digit ? sb.ToString() : null;
        }

        private static List<string> Tokens(string text)
        {
            var list = new List<string>();
            foreach (var raw in (text ?? "").ToUpperInvariant().Split(new[] { ' ', '\t', '\r', '\n', '=', ',', '.', ';', ':' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string t = raw.Trim('?', '!', '-', '/');
                if (t.Length > 0 && !Stop.Contains(t)) list.Add(t);
            }
            return list;
        }

        /// <summary>Analizza un «over» secondo il tipo di scambio. <paramref name="ignoreCall"/>: il nominativo del corrispondente, che non è un campo.</summary>
        public static ParsedExchange Parse(string text, ExchangeType type, string? ignoreCall = null, ItalianProvinces? provinces = null)
        {
            var nums = new List<string>();
            string? name = null;
            var twoLetters = new List<string>();     // scambio con provincia: i pezzi di due lettere (sigla valida o no)
            foreach (var t in Tokens(text))
            {
                if (ignoreCall != null && t == ignoreCall) continue;
                if (type == ExchangeType.RstProvince && t.Length == 2 && t.All(char.IsAsciiLetter)) twoLetters.Add(t);
                string? n = DecutNumber(t);
                if (n != null) { nums.Add(n); continue; }
                if (type == ExchangeType.NameNumber && name == null && t.Length is >= 2 and <= 10 && t.All(char.IsAsciiLetter)) name = t;
            }
            string? rst = null, number = null, province = null;
            var missing = new List<string>();
            switch (type)
            {
                case ExchangeType.RstSerial:
                    if (nums.Count >= 2) { if (RstLoose.IsMatch(nums[0])) { rst = nums[0]; number = nums[1]; } else number = nums[0]; }
                    else if (nums.Count == 1) { if (RstStrict.IsMatch(nums[0])) rst = nums[0]; else number = nums[0]; }
                    if (number == null) missing.Add("NR");
                    break;
                case ExchangeType.RstCqZone:
                case ExchangeType.RstItuZone:
                    {
                        int max = type == ExchangeType.RstCqZone ? 40 : 90;
                        bool InRange(string s) => s.Length <= 2 && int.TryParse(s, out int z) && z >= 1 && z <= max;
                        if (nums.Count >= 2) { if (RstLoose.IsMatch(nums[0])) { rst = nums[0]; if (InRange(nums[1])) number = nums[1]; } else if (InRange(nums[0])) number = nums[0]; }
                        else if (nums.Count == 1) { if (nums[0].Length == 3 && RstLoose.IsMatch(nums[0])) rst = nums[0]; else if (InRange(nums[0])) number = nums[0]; }
                        if (number == null) missing.Add("ZONE");
                        break;
                    }
                case ExchangeType.RstProvince:
                    {
                        // RST: il primo gruppo di tre cifre. Provincia: solo se si è sentita UNA sigla valida e nessun altro pezzo di due lettere
                        // (un «MI MX» o un «XQ» può essere un errore di decodifica: meglio chiedere «PR?» che registrare una sigla sbagliata).
                        foreach (var n in nums) if (RstLoose.IsMatch(n)) { rst = n; break; }
                        var set = provinces ?? ItalianProvinces.Default;
                        var valid = twoLetters.Where(set.IsValid).Distinct().ToList();
                        if (valid.Count == 1 && twoLetters.Distinct().Count() == 1) province = valid[0];
                        if (province == null) missing.Add("PR");
                        break;
                    }
                default:
                    if (nums.Count > 0) number = nums[0];
                    if (name == null) missing.Add("NAME");
                    if (number == null) missing.Add("NR");
                    break;
            }
            return new ParsedExchange(rst, number, name, missing, province);
        }

        /// <summary>I campi mancanti di <paramref name="latest"/> presi dagli «over» precedenti (dal più recente).</summary>
        public static ParsedExchange Merge(ParsedExchange latest, IEnumerable<ParsedExchange> older, ExchangeType type)
        {
            string? rst = latest.Rst, number = latest.Number, name = latest.Name, province = latest.Province;
            foreach (var o in older)
            {
                rst ??= o.Rst; number ??= o.Number; name ??= o.Name; province ??= o.Province;
            }
            var missing = new List<string>();
            if (type == ExchangeType.RstProvince) { if (province == null) missing.Add("PR"); return new ParsedExchange(rst, number, name, missing, province); }
            if (number == null) missing.Add(type is ExchangeType.RstCqZone or ExchangeType.RstItuZone ? "ZONE" : "NR");
            if (type == ExchangeType.NameNumber && name == null) missing.Insert(0, "NAME");
            return new ParsedExchange(rst, number, name, missing, province);
        }
    }
}
