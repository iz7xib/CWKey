// HF-Sun-SDR — decodificatore e keyer CW per SunSDR2 DX via TCI
// Copyright (C) 2026 IZ0JNY
// Assistente di «run» per i contest: Copyright (C) 2026 IZ7XIB
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HfSunSdr.Morse;
using Microsoft.Data.Sqlite;
namespace HfSunSdr.Contest
{
    /// <summary>Una stazione simulata che chiama il run.</summary>
    public sealed class SimStation
    {
        public string Call = "";
        public double Wpm = 22, PitchOffsetHz, SnrDb = 10, QsbDepthDb, QsbHz;
        public int Serial, CqZone, ItuZone, Calls;
        public string Name = "";
        /// <summary>Sigla di provincia (scambio ARI 40/80).</summary>
        public string Province = "";
        public int Number(ExchangeType t) => t switch { ExchangeType.RstCqZone => CqZone, ExchangeType.RstItuZone => ItuZone, _ => Serial };
    }

    /// <summary>Una trasmissione di una stazione dentro un «over»: <see cref="Delay"/> è l'attesa dall'inizio dell'over.</summary>
    public sealed record SimTx(SimStation Station, string Text, double Delay)
    {
        public double End => Delay + CwTiming.Seconds(Text, Station.Wpm);
    }

    /// <summary>Quel che si sente dopo la nostra trasmissione: una o più stazioni, anche sovrapposte.</summary>
    public sealed record SimOver(IReadOnlyList<SimTx> Tx)
    {
        public double Duration => Tx.Count == 0 ? 0 : Tx.Max(t => t.End);
    }

    public static class CwTiming
    {
        /// <summary>Durata in secondi del testo in CW alla velocità data (punto = 1,2/WPM s).</summary>
        public static double Seconds(string text, double wpm)
        {
            double units = 0;
            bool prev = false;
            foreach (char ch in (text ?? "").ToUpperInvariant())
            {
                if (ch == ' ') { units += 7; prev = false; continue; }
                if (!MorseCode.Encode.TryGetValue(ch, out var s)) continue;
                if (prev) units += 3;
                for (int i = 0; i < s.Length; i++) units += (s[i] == '.' ? 1 : 3) + (i < s.Length - 1 ? 1 : 0);
                prev = true;
            }
            return units * 1.2 / Math.Max(5, wpm);
        }
    }

    public sealed class PileUpOptions
    {
        public ExchangeType Exchange = ExchangeType.RstSerial;
        public int MaxCallers = 2;
        public double SnrDb = 12;
        /// <summary>Probabilità che nessuno risponda a un CQ.</summary>
        public double PNoAnswer = 0.08;
        /// <summary>Probabilità che il corrispondente chieda «AGN?» prima di dare lo scambio.</summary>
        public double PAgn = 0.12;
        public double PCutNumbers = 0.4;
        public double PNoRst = 0.15;
        public double PUnknownCall = 0.10;
        public double PQsb = 0.2;
        /// <summary>Quante volte una stazione richiama prima di rinunciare.</summary>
        public int Patience = 5;
        /// <summary>Scambio con provincia: probabilità che chiami una stazione non italiana.</summary>
        public double PForeign = 0.05;
        /// <summary>Scambio con provincia: probabilità che chiami una stazione già lavorata (doppio).</summary>
        public double PDupe = 0.06;
        /// <summary>Elenco delle province da cui pescare lo scambio (predefinito: l'elenco di base).</summary>
        public ItalianProvinces? Provinces;
    }

    /// <summary>Elenco dei nominativi di SCP.DB (o del file di testo) per scegliere le stazioni simulate.</summary>
    public static class ScpCalls
    {
        public static List<string> Read(CallDatabase db, int minRate = 3)
        {
            var list = new List<string>();
            var head = new byte[16];
            using (var f = File.OpenRead(db.Path)) f.Read(head, 0, 16);
            if (Encoding.ASCII.GetString(head).StartsWith("SQLite format 3", StringComparison.Ordinal))
            {
                using var con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db.Path, Mode = SqliteOpenMode.ReadOnly }.ToString());
                con.Open();
                using var cmd = con.CreateCommand();
                cmd.CommandText = "SELECT callsign FROM callsigns WHERE annual_rate >= $r";
                cmd.Parameters.AddWithValue("$r", minRate);
                using var r = cmd.ExecuteReader();
                while (r.Read()) list.Add(r.GetString(0).Trim().ToUpperInvariant());
            }
            else
                foreach (var line in File.ReadLines(db.Path))
                {
                    string c = line.Trim().ToUpperInvariant();
                    if (c.Length >= 3 && !c.StartsWith('#')) list.Add(c);
                }
            return list.Where(c => c.Length is >= 4 and <= 6 && !c.Contains('/')).ToList();
        }
    }

    /// <summary>
    /// Le altre stazioni: rispondono al CQ, danno lo scambio quando le chiamiamo, a volte chiedono «AGN?» o correggono il
    /// loro nominativo se lo sbagliamo di poco. Non conosce la radio: riceve il testo che avremmo trasmesso e dice cosa si sentirebbe.
    /// </summary>
    public sealed class PileUpWorld
    {
        private static readonly string[] Names = { "BOB", "ANN", "MIKE", "JOHN", "LUIGI", "PAOLO", "GIO", "TOM", "SAM", "ED", "PETE", "NICK", "ALEX", "MARK" };
        private static readonly string[] Prefixes = { "I", "IK", "IZ", "DL", "F", "EA", "G", "OH", "SP", "OK", "HA", "YU", "LY", "UA", "OE", "PA", "ON" };
        private readonly PileUpOptions _o;
        private readonly Random _rnd;
        private readonly List<string> _pool;
        private readonly List<string> _foreign = new();                 // scambio con provincia: nominativi non italiani
        private readonly List<string> _worked = new();                  // nominativi già lavorati (per i doppi)
        private readonly Dictionary<string, string> _provOf = new();    // la provincia di ogni nominativo resta la stessa
        private readonly List<string> _provCodes;
        private readonly CallDatabase? _db;
        private readonly CtyDat? _cty;
        private readonly List<SimStation> _pile = new();
        private bool _partnerAsked;

        /// <summary>La stazione con cui si sta lavorando (ha dato lo scambio o ha avuto il nostro).</summary>
        public SimStation? Partner { get; private set; }
        public IReadOnlyList<SimStation> Pile => _pile;

        public PileUpWorld(PileUpOptions o, int seed, CallDatabase? db, CtyDat? cty)
        {
            _o = o; _rnd = new Random(seed); _db = db; _cty = cty;
            _pool = db != null ? ScpCalls.Read(db) : new List<string>();
            _provCodes = (o.Provinces ?? ItalianProvinces.Default).Codes.OrderBy(c => c, StringComparer.Ordinal).ToList();
            if (o.Exchange == ExchangeType.RstProvince)
            {
                _foreign = _pool.Where(c => !ItalianCall.IsItalian(c, cty)).ToList();
                _pool = _pool.Where(c => ItalianCall.IsItalian(c, cty)).ToList();
            }
        }

        private double U(double a, double b) => a + (b - a) * _rnd.NextDouble();

        private static readonly string[] ItalianPrefixes = { "I", "IK", "IZ", "IU", "IW", "IQ" };
        private static readonly string[] ForeignPrefixes = Prefixes.Where(x => !x.StartsWith('I')).ToArray();

        private string NewCall(bool foreign = false)
        {
            bool prov = _o.Exchange == ExchangeType.RstProvince;
            var pool = foreign ? _foreign : _pool;
            var prefixes = !prov ? Prefixes : foreign ? ForeignPrefixes : ItalianPrefixes;
            for (int guard = 0; guard < 200; guard++)
            {
                string c;
                if (pool.Count > 0 && _rnd.NextDouble() >= _o.PUnknownCall) c = pool[_rnd.Next(pool.Count)];
                else if (pool.Count > 0)
                {
                    // nominativo valido ma fuori da SCP: si cambia l'ultima lettera di uno noto
                    string b = pool[_rnd.Next(pool.Count)];
                    c = b[..^1] + (char)('A' + _rnd.Next(26));
                    if (_db != null && _db.Contains(c)) continue;
                }
                else c = prefixes[_rnd.Next(prefixes.Length)] + _rnd.Next(10) + (char)('A' + _rnd.Next(26)) + (char)('A' + _rnd.Next(26)) + (char)('A' + _rnd.Next(26));
                if (_pile.Any(s => s.Call == c)) continue;
                if (_cty != null && !_cty.Check(c).Valid) continue;
                if (prov && (ItalianCall.IsItalian(c, _cty) == foreign || _worked.Contains(c))) continue;     // i doppi si scelgono a parte (PDupe)
                return c;
            }
            return "IK0ABC";
        }

        private SimStation Spawn()
        {
            string call;
            if (_o.Exchange == ExchangeType.RstProvince)
            {
                var free = _worked.Where(w => _pile.All(p => p.Call != w)).ToList();
                call = free.Count > 0 && _rnd.NextDouble() < _o.PDupe ? free[_rnd.Next(free.Count)] : NewCall(_rnd.NextDouble() < _o.PForeign);
                if (!_provOf.TryGetValue(call, out var pr)) _provOf[call] = pr = _provCodes[_rnd.Next(_provCodes.Count)];
            }
            else call = NewCall();
            var s = new SimStation { Call = call, Province = _provOf.GetValueOrDefault(call, ""), Wpm = Math.Round(U(20, 32)), SnrDb = _o.SnrDb + U(-4, 4) };
            for (int tries = 0; tries < 20; tries++)
            {
                s.PitchOffsetHz = Math.Round(U(-100, 100));
                if (_pile.All(p => Math.Abs(p.PitchOffsetHz - s.PitchOffsetHz) >= 40)) break;
            }
            if (_rnd.NextDouble() < _o.PQsb) { s.QsbDepthDb = U(6, 15); s.QsbHz = U(0.1, 0.4); }
            var e = _cty?.Lookup(s.Call);
            s.CqZone = e?.CqZone ?? _rnd.Next(1, 41);
            s.ItuZone = e?.ItuZone ?? _rnd.Next(1, 91);
            s.Serial = _o.Exchange == ExchangeType.NameNumber ? _rnd.Next(1, 3000) : _rnd.Next(1, 400);
            s.Name = Names[_rnd.Next(Names.Length)];
            return s;
        }

        private static int EditDistance(string a, string b)
        {
            var d = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
            for (int j = 0; j <= b.Length; j++) d[0, j] = j;
            for (int i = 1; i <= a.Length; i++)
                for (int j = 1; j <= b.Length; j++)
                    d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            return d[a.Length, b.Length];
        }

        private SimOver CallersOver(IEnumerable<SimStation> who)
        {
            var tx = new List<SimTx>();
            double start = U(0.3, 0.7);
            foreach (var s in who.ToList())
            {
                s.Calls++;
                string c = _rnd.NextDouble() < 0.5 ? s.Call + " " + s.Call : s.Call;
                tx.Add(new SimTx(s, c, start + (tx.Count == 0 ? 0 : U(0, 1.0))));
            }
            _pile.RemoveAll(s => s.Calls > _o.Patience);
            return new SimOver(tx);
        }

        private string NumberText(int n, int width)
        {
            string s = n.ToString().PadLeft(width, '0');
            if (_rnd.NextDouble() < _o.PCutNumbers) s = s.Replace('0', 'T').Replace('9', 'N');
            return s;
        }

        private string ExchangeText(SimStation s)
        {
            string rst = _rnd.NextDouble() < _o.PNoRst ? "" : _rnd.NextDouble() < _o.PCutNumbers ? "5NN" : "599";
            string pre = _rnd.Next(3) switch { 0 => "R ", 1 => "TU ", _ => "" };
            string body = _o.Exchange switch
            {
                ExchangeType.RstSerial => rst + " " + NumberText(s.Serial, 3),
                ExchangeType.RstCqZone => (rst.Length == 0 ? "5NN" : rst) + " " + NumberText(s.CqZone, 2),
                ExchangeType.RstItuZone => (rst.Length == 0 ? "5NN" : rst) + " " + NumberText(s.ItuZone, 2),
                ExchangeType.RstProvince => (rst + " " + s.Province).Trim(),
                _ => s.Name + " " + NumberText(s.Serial, 1),
            };
            return (pre + body).Trim();
        }

        private SimOver One(SimStation s, string text) => new(new[] { new SimTx(s, text, U(0.3, 0.8)) });

        private SimOver ExchangeOver(SimStation s) => One(s, ExchangeText(s));

        /// <summary>Il testo che l'assistente ha fatto inviare (dopo la conferma): cosa si sente di risposta (null = silenzio).</summary>
        public SimOver? OnWeSent(string text)
        {
            string t = (text ?? "").Trim().ToUpperInvariant();
            var toks = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (toks.Length == 0) return null;
            if (toks[0] == "TU")
            {
                if (Partner != null) { _pile.Remove(Partner); _worked.Add(Partner.Call); }
                Partner = null; _partnerAsked = false;
                return _pile.Count > 0 ? CallersOver(_pile) : null;
            }
            if (toks.Contains("CQ"))
            {
                Partner = null; _partnerAsked = false;
                if (_pile.Count == 0 && _rnd.NextDouble() >= _o.PNoAnswer)
                    for (int i = _rnd.Next(1, _o.MaxCallers + 1); i > 0; i--) _pile.Add(Spawn());
                return _pile.Count > 0 ? CallersOver(_pile) : null;
            }
            if (t.EndsWith('?'))
            {
                string q = t.TrimEnd('?').Trim();
                if (Partner != null)
                {
                    if (q == "PR") return One(Partner, Partner.Province + " " + Partner.Province);
                    if (q is "NR" or "ZONE") return One(Partner, NumberText(Partner.Number(_o.Exchange), _o.Exchange == ExchangeType.RstSerial ? 3 : 2) + " " + NumberText(Partner.Number(_o.Exchange), _o.Exchange == ExchangeType.RstSerial ? 3 : 2));
                    if (q == "NAME") return One(Partner, Partner.Name + " " + Partner.Name);
                    return ExchangeOver(Partner);
                }
                var match = q is "AGN" or "QRZ" or "" ? _pile.ToList()
                    : _pile.Where(s => s.Call.Contains(q) || EditDistance(s.Call, q) <= 2).ToList();
                if (match.Count == 0) match = _pile.ToList();
                return match.Count > 0 ? CallersOver(match) : null;
            }
            // tocca allo scambio: c'è un nominativo nel testo?
            string? callTok = toks.FirstOrDefault(x => x.Any(char.IsAsciiDigit) && x.Any(char.IsAsciiLetter) && ExchangeParser.DecutNumber(x) == null);
            if (callTok == null)
                return Partner != null ? ExchangeOver(Partner) : null;      // ripetizione del nostro scambio
            var exact = _pile.FirstOrDefault(s => s.Call == callTok);
            if (exact != null)
            {
                Partner = exact;
                if (!_partnerAsked && _rnd.NextDouble() < _o.PAgn) { _partnerAsked = true; return One(exact, _rnd.Next(2) == 0 ? "AGN?" : "?"); }
                _partnerAsked = false;
                return ExchangeOver(exact);
            }
            var near = _pile.Where(s => EditDistance(s.Call, callTok) <= 2).OrderBy(s => EditDistance(s.Call, callTok)).FirstOrDefault();
            if (near != null) { Partner = null; return One(near, "NO " + near.Call + " " + near.Call); }
            Partner = null;
            return _pile.Count > 0 && _rnd.NextDouble() < 0.7 ? CallersOver(_pile) : null;
        }
    }
}
