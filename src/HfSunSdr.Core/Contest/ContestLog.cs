// HF-Sun-SDR — decodificatore e keyer CW per SunSDR2 DX via TCI
// Copyright (C) 2026 IZ0JNY
// Assistente di «run» per i contest: Copyright (C) 2026 IZ7XIB
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using HfSunSdr.Morse;
namespace HfSunSdr.Contest
{
    /// <summary>Le bande dei contest HF a partire dalla frequenza esatta.</summary>
    public static class ContestBands
    {
        public static string Band(long hz) => hz switch
        {
            >= 1_800_000 and <= 2_000_000 => "160m",
            >= 3_500_000 and <= 4_000_000 => "80m",
            >= 7_000_000 and <= 7_300_000 => "40m",
            >= 14_000_000 and <= 14_350_000 => "20m",
            >= 21_000_000 and <= 21_450_000 => "15m",
            >= 28_000_000 and <= 29_700_000 => "10m",
            _ => "?",
        };
    }

    /// <summary>Un QSO come si scrive nel log: ora UTC, frequenza esatta, scambio inviato e ricevuto (per il contest ARI: sigla di provincia).</summary>
    public sealed record QsoRecord(DateTime UtcTime, long FrequencyHz, string Band, string Mode, string Call,
        string SentRst, string SentExchange, string RcvdRst, string RcvdExchange);

    /// <summary>Un QSO nel log con quel che il regolamento ne ricava: doppio (nessun punto), nuovo moltiplicatore, punti.</summary>
    public sealed record QsoEntry(QsoRecord Qso, bool Dupe, bool NewMultiplier, int Points);

    /// <summary>
    /// Log di contest in memoria, con file opzionale (<see cref="Path"/>: ogni QSO aggiunto viene accodato). Doppi e moltiplicatori
    /// si calcolano per banda + modo: un nominativo vale una volta per banda e modo, le province valgono una volta per banda e modo.
    /// Punteggio = (punti dei QSO validi) × (moltiplicatori), come nel regolamento del Contest 40/80 ARI (CW = 3 punti per QSO).
    /// Nel file si salvano solo i dati del QSO; doppi, moltiplicatori e punteggio si ricalcolano ricaricandolo.
    /// </summary>
    public sealed class ContestLog
    {
        private const string FileHeader = "# CWKey contest log v1\tutc\thz\tband\tmode\tcall\tsentRst\tsentExch\trcvdRst\trcvdExch";
        private readonly ItalianProvinces? _provinces;
        private readonly List<QsoEntry> _entries = new();
        private readonly HashSet<string> _worked = new(StringComparer.Ordinal);
        private readonly HashSet<string> _mults = new(StringComparer.Ordinal);

        /// <summary>File di appoggio: se impostato, ogni <see cref="Add"/> accoda una riga.</summary>
        public string? Path { get; set; }
        public int PointsPerQso { get; }
        public IReadOnlyList<QsoEntry> Entries => _entries;

        /// <param name="provinces">Se non è null, lo scambio ricevuto che è una di queste sigle conta come moltiplicatore.</param>
        public ContestLog(ItalianProvinces? provinces = null, int pointsPerQso = 3) { _provinces = provinces; PointsPerQso = pointsPerQso; }

        private static string Key(string call, string band, string mode) => band + "|" + mode.ToUpperInvariant() + "|" + CallDatabase.Base(call.ToUpperInvariant());
        private static string MultKey(string band, string mode, string prov) => band + "|" + mode.ToUpperInvariant() + "|" + prov.ToUpperInvariant();

        public bool IsDupe(string call, string band, string mode) => _worked.Contains(Key(call, band, mode));

        /// <summary>true se la provincia è valida e non ancora lavorata su quella banda e modo.</summary>
        public bool IsNewMultiplier(string band, string mode, string? province) =>
            _provinces != null && province != null && _provinces.IsValid(province) && !_mults.Contains(MultKey(band, mode, province));

        public int ValidQsos => _entries.Count(e => !e.Dupe);
        public int Dupes => _entries.Count(e => e.Dupe);
        public int Multipliers => _mults.Count;
        public int QsoPoints => _entries.Sum(e => e.Points);
        public int ClaimedScore => QsoPoints * Multipliers;

        /// <summary>Moltiplicatori lavorati per «banda modo»: ad esempio «40m CW» → 12.</summary>
        public IReadOnlyDictionary<string, int> MultipliersByBandMode() =>
            _mults.GroupBy(m => { var p = m.Split('|'); return p[0] + " " + p[1]; }).ToDictionary(g => g.Key, g => g.Count());

        public QsoEntry Add(QsoRecord q) => Add(q, true);

        private QsoEntry Add(QsoRecord q, bool persist)
        {
            string key = Key(q.Call, q.Band, q.Mode);
            bool dupe = _worked.Contains(key);
            bool mult = !dupe && IsNewMultiplier(q.Band, q.Mode, q.RcvdExchange);
            var e = new QsoEntry(q, dupe, mult, dupe ? 0 : PointsPerQso);
            _worked.Add(key);
            if (mult) _mults.Add(MultKey(q.Band, q.Mode, q.RcvdExchange));
            _entries.Add(e);
            if (persist && Path != null) Append(q);
            return e;
        }

        private static string Line(QsoRecord q) => string.Join('\t', q.UtcTime.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            q.FrequencyHz.ToString(CultureInfo.InvariantCulture), q.Band, q.Mode, q.Call, q.SentRst, q.SentExchange, q.RcvdRst, q.RcvdExchange);

        private void Append(QsoRecord q)
        {
            bool isNew = !File.Exists(Path!) || new FileInfo(Path!).Length == 0;
            using var w = new StreamWriter(Path!, true, new UTF8Encoding(false));
            if (isNew) w.Write(FileHeader + "\n");
            w.Write(Line(q) + "\n");
        }

        /// <summary>Scrive tutto il log nel file (sostituendolo).</summary>
        public void Save(string path)
        {
            var sb = new StringBuilder(FileHeader).Append('\n');
            foreach (var e in _entries) sb.Append(Line(e.Qso)).Append('\n');
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        /// <summary>Ricarica un log salvato; doppi, moltiplicatori e punteggio sono ricalcolati. <see cref="Path"/> resta impostato sul file.</summary>
        public static ContestLog Load(string path, ItalianProvinces? provinces = null, int pointsPerQso = 3)
        {
            var log = new ContestLog(provinces, pointsPerQso);
            foreach (var line in File.ReadLines(path))
            {
                if (line.Length == 0 || line[0] == '#') continue;
                var f = line.Split('\t');
                if (f.Length < 9) throw new InvalidDataException("riga del log non valida: " + line);
                var t = DateTime.Parse(f[0], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
                log.Add(new QsoRecord(t, long.Parse(f[1], CultureInfo.InvariantCulture), f[2], f[3], f[4], f[5], f[6], f[7], f[8]), false);
            }
            log.Path = path;
            return log;
        }
    }
}
