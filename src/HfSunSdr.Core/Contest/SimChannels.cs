// HF-Sun-SDR — decodificatore e keyer CW per SunSDR2 DX via TCI
// Copyright (C) 2026 IZ0JNY
// Assistente di «run» per i contest: Copyright (C) 2026 IZ7XIB
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HfSunSdr.Dsp;
using HfSunSdr.Morse;
namespace HfSunSdr.Contest
{
    /// <summary>Dal parlato delle stazioni a quel che il decodificatore scrive.</summary>
    public interface ISimChannel
    {
        string Hear(SimOver over);
    }

    /// <summary>
    /// Livello veloce: niente audio, il testo viene rovinato come fa un decodificatore vero: un elemento Morse cambiato
    /// (E↔I, S↔H, 5↔4...), caratteri persi o in più, parole unite o spezzate; chi si sovrappone si mescola.
    /// </summary>
    public sealed class FastChannel : ISimChannel
    {
        private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        private static readonly Dictionary<char, char[]> Neighbors = BuildNeighbors();
        private readonly Random _rnd;
        public FastChannel(int seed) { _rnd = new Random(seed); }

        private static Dictionary<char, char[]> BuildNeighbors()
        {
            var d = new Dictionary<char, char[]>();
            foreach (char a in Alphabet)
                d[a] = Alphabet.Where(b => b != a && OneElement(MorseCode.Encode[a], MorseCode.Encode[b])).ToArray();
            return d;
        }

        private static bool OneElement(string a, string b)
        {
            if (a.Length == b.Length) return a.Zip(b, (x, y) => x != y).Count(v => v) == 1;
            if (Math.Abs(a.Length - b.Length) != 1) return false;
            string s = a.Length < b.Length ? a : b, l = a.Length < b.Length ? b : a;
            for (int i = 0; i < l.Length; i++) if (l.Remove(i, 1) == s) return true;
            return false;
        }

        /// <summary>Probabilità di errore per carattere secondo l'SNR in 500 Hz (interpolata).</summary>
        public static double ErrorRate(double snrDb)
        {
            (double snr, double p)[] t = { (-6, 0.40), (-3, 0.27), (0, 0.17), (2, 0.11), (5, 0.06), (8, 0.03), (12, 0.012), (20, 0.003) };
            if (snrDb <= t[0].snr) return t[0].p;
            for (int i = 1; i < t.Length; i++)
                if (snrDb <= t[i].snr) return t[i - 1].p + (t[i].p - t[i - 1].p) * (snrDb - t[i - 1].snr) / (t[i].snr - t[i - 1].snr);
            return t[^1].p;
        }

        public string Corrupt(string text, double snrDb, double factor = 1)
        {
            double pe = Math.Min(0.6, ErrorRate(snrDb) * factor);
            var sb = new StringBuilder();
            foreach (char c in text)
            {
                if (c == ' ')
                {
                    double r0 = _rnd.NextDouble();
                    if (r0 < pe * 0.15) continue;                  // parole unite
                    sb.Append(' ');
                    continue;
                }
                if (_rnd.NextDouble() >= pe) { sb.Append(c); continue; }
                double r = _rnd.NextDouble();
                if (r < 0.6 && Neighbors.TryGetValue(c, out var nb) && nb.Length > 0) sb.Append(nb[_rnd.Next(nb.Length)]);
                else if (r < 0.8) { }                                // carattere perso
                else { sb.Append(_rnd.Next(3) switch { 0 => 'E', 1 => 'T', _ => Alphabet[_rnd.Next(26)] }); sb.Append(c); }
            }
            return sb.ToString();
        }

        private string Garble(IReadOnlyList<SimTx> group)
        {
            int n = group.Max(g => g.Text.Length);
            var sb = new StringBuilder();
            for (int i = 0; i < n; i++)
            {
                var from = group.Where(g => i < g.Text.Length).ToList();
                char c = from[_rnd.Next(from.Count)].Text[i];
                if (_rnd.NextDouble() < 0.15) continue;
                sb.Append(c);
            }
            return sb.ToString();
        }

        public string Hear(SimOver over)
        {
            // gruppi di trasmissioni che si sovrappongono nel tempo
            var ordered = over.Tx.OrderBy(t => t.Delay).ToList();
            var groups = new List<List<SimTx>>();
            double end = double.NegativeInfinity;
            foreach (var tx in ordered)
            {
                if (groups.Count > 0 && tx.Delay < end - 0.15) { groups[^1].Add(tx); end = Math.Max(end, tx.End); }
                else { groups.Add(new List<SimTx> { tx }); end = tx.End; }
            }
            var parts = new List<string>();
            foreach (var g in groups)
            {
                if (g.Count == 1) { parts.Add(Corrupt(g[0].Text, g[0].Station.SnrDb)); continue; }
                var by = g.OrderByDescending(t => t.Station.SnrDb).ToList();
                double margin = by[0].Station.SnrDb - by[1].Station.SnrDb;
                if (margin >= 10) parts.Add(Corrupt(by[0].Text, by[0].Station.SnrDb, 1.5));
                else if (margin >= 5 && _rnd.NextDouble() < 0.5) parts.Add(Corrupt(by[0].Text, by[0].Station.SnrDb, 2.5));
                else parts.Add(Corrupt(Garble(g), by[0].Station.SnrDb, 1.5));
            }
            return string.Join(' ', parts);
        }
    }

    /// <summary>
    /// Livello audio: i chiamanti sono generati con <see cref="MorseSynth"/> (velocità, SNR e pitch diversi, QSB se richiesto),
    /// sommati nello stesso audio a 8 kHz con rumore e decodificati dalla catena vera (<see cref="CwReceiver"/>, DeepCW se c'è il modello).
    /// </summary>
    public sealed class AudioChannel : ISimChannel
    {
        public const int Rate = 8000;
        private readonly DeepCwModel? _deep;
        private readonly Random _rnd;
        private readonly double _refSnr;
        private int _n;
        public double AudioSeconds { get; private set; }
        public double BasePitchHz { get; set; } = 600;

        /// <param name="refSnrDb">SNR (dB in 500 Hz) di un segnale di ampiezza 0,5: fissa il livello del rumore.</param>
        public AudioChannel(DeepCwModel? deep, double refSnrDb, int seed) { _deep = deep; _refSnr = refSnrDb; _rnd = new Random(seed); }

        private double Gauss()
        {
            double u1 = 1.0 - _rnd.NextDouble(), u2 = _rnd.NextDouble();
            return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
        }

        public string Hear(SimOver over)
        {
            const double lead = 0.5, tail = 1.5;
            int n = (int)((lead + over.Duration + tail) * Rate);
            var x = new float[n];
            foreach (var tx in over.Tx)
            {
                var st = tx.Station;
                double amp = 0.5 * Math.Pow(10, (st.SnrDb - _refSnr) / 20);
                var syn = new MorseSynth { SampleRate = Rate, Wpm = st.Wpm, PitchHz = BasePitchHz + st.PitchOffsetHz, Amplitude = amp, Jitter = 0.04, LeadInMs = 0, TailMs = 0, Seed = ++_n };
                var s = syn.Generate(tx.Text);
                int off = (int)((lead + tx.Delay) * Rate);
                double ph = _rnd.NextDouble() * 2 * Math.PI;
                for (int i = 0; i < s.Length && off + i < n; i++)
                {
                    double g = st.QsbDepthDb > 0 ? Math.Pow(10, -st.QsbDepthDb * (0.5 + 0.5 * Math.Sin(ph + 2 * Math.PI * st.QsbHz * (tx.Delay + i / (double)Rate))) / 20) : 1;
                    x[off + i] += (float)(s[i] * g);
                }
            }
            double std = Math.Sqrt(0.5 * 0.5 / 2 / Math.Pow(10, _refSnr / 10) * (Rate / 2.0) / 500.0);
            for (int i = 0; i < n; i++) x[i] += (float)(std * Gauss());
            AudioSeconds += n / (double)Rate;
            var rx = new CwReceiver(BasePitchHz, 100, _deep) { AutoTrack = true, AutoWidth = true };
            var sb = new StringBuilder();
            if (rx.Deep != null) rx.Deep.Text += t => sb.Append(t);
            else rx.Decoder.Text += t => sb.Append(t);
            for (int i = 0; i < n; i += 160) { int c = Math.Min(160, n - i); rx.Process(x[i..(i + c)], c, Rate); }
            rx.Deep?.Flush();
            return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }
    }
}
