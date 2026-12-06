// HF-Sun-SDR — decodificatore e keyer CW per SunSDR2 DX via TCI
// Copyright (C) 2026 IZ0JNY
// Assistente di «run» per i contest: Copyright (C) 2026 IZ7XIB
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Linq;
using HfSunSdr.Dsp;
using HfSunSdr.Morse;
namespace HfSunSdr.Contest
{
    public sealed class ContestBenchOptions
    {
        public int Qsos = 100;
        public bool Audio;
        public double SnrDb = 12;
        public int Callers = 2;
        public int Seed = 1;
        public ExchangeType Exchange = ExchangeType.RstSerial;
        public double MyWpm = 28;
        public double Qsb = 0.2;
        /// <summary>Ritardo della decodifica dopo la fine dell'over (s).</summary>
        public double DecoderLatency = 0.4;
        /// <summary>Se non è null riceve la cronaca (proposte, testo sentito, stato).</summary>
        public Action<string>? Trace;
    }

    public sealed record ContestBenchResult(int Requested, int Completed, int WrongCall, int WrongExchange, int Queries, int Aborted, int NoAnswers,
        int CallCorrections, double SimSeconds, bool TimedOut, double AudioSeconds)
    {
        public double SecondsPerQso => Completed == 0 ? 0 : SimSeconds / Completed;
    }

    /// <summary>
    /// Fa fare all'assistente tanti QSO contro il pile-up simulato. Chi conferma è l'operatore simulato, che preme Invio a
    /// ogni proposta; il tempo è simulato (l'invio dura quanto il CW alla velocità <see cref="ContestBenchOptions.MyWpm"/>).
    /// </summary>
    public static class ContestBench
    {
        public static ContestBenchResult Run(ContestBenchOptions o, CallDatabase? db, CtyDat? cty, DeepCwModel? deep = null)
        {
            var cfg = new ContestConfig { Exchange = o.Exchange };
            var asst = new RunAssistant(cfg, db, cty);
            var world = new PileUpWorld(new PileUpOptions { Exchange = o.Exchange, MaxCallers = o.Callers, SnrDb = o.SnrDb, PQsb = o.Audio ? o.Qsb : 0 }, o.Seed, db, cty);
            AudioChannel? audio = o.Audio ? new AudioChannel(deep, o.SnrDb, o.Seed + 1000) : null;
            ISimChannel channel = audio ?? (ISimChannel)new FastChannel(o.Seed + 1000);
            int wrongCall = 0, wrongEx = 0;
            asst.QsoLogged += q =>
            {
                var p = world.Partner;
                if (p == null || q.Call != p.Call) { wrongCall++; if (p == null) { wrongEx++; return; } }
                bool ok = q.Received.NumberValue == p.Number(o.Exchange) && (o.Exchange != ExchangeType.NameNumber || q.Received.Name == p.Name);
                if (!ok) wrongEx++;
            };
            double t = 0, limit = o.Qsos * 240.0;
            var inbox = new System.Collections.Generic.Queue<(double time, string text)>();
            var tr = o.Trace;
            asst.Start(t);
            while (asst.Log.Count < o.Qsos && t < limit)
            {
                if (asst.Pending is { } p)
                {
                    double tx = CwTiming.Seconds(p.Text, o.MyWpm);
                    string sent = p.Text;
                    tr?.Invoke($"{t,7:0.0} [{asst.State}] {p.Kind} \"{p.Text}\" ({p.Reason}, {p.Confidence:0.00})");
                    asst.Confirm(t, tx);
                    t += tx;
                    inbox.Clear();
                    var over = world.OnWeSent(sent);
                    if (over != null)
                    {
                        // il decodificatore scrive le parole man mano che le sente, fino alla fine dell'over
                        string heard = channel.Hear(over);
                        tr?.Invoke($"{t,7:0.0}   sentito: \"{heard}\"  da: {string.Join(", ", over.Tx.Select(x => x.Station.Call + ":" + x.Text))}");
                        double first = over.Tx.Min(x => x.Delay), end = over.Duration + o.DecoderLatency;
                        // si consegna carattere per carattere, con il tempo di ciascuno in CW (a 25 WPM), fino alla fine dell'over
                        double total = 0;
                        var cum = new double[heard.Length];
                        for (int i = 0; i < heard.Length; i++) { total += heard[i] == ' ' ? 0.3 : CwTiming.Seconds(heard[i].ToString(), 25) + 0.1; cum[i] = total; }
                        for (int i = 0; i < heard.Length; i++)
                            inbox.Enqueue((t + first + (end - first) * cum[i] / Math.Max(total, 1e-6), heard[i].ToString()));                    }
                    continue;
                }
                t += 0.2;
                while (inbox.Count > 0 && inbox.Peek().time <= t) asst.OnDecoded(inbox.Dequeue().text, t);
                asst.Tick(t);
            }
            return new ContestBenchResult(o.Qsos, asst.Log.Count, wrongCall, wrongEx, asst.QueriesSent, asst.Aborted, asst.NoAnswers,
                asst.CallCorrections, t, asst.Log.Count < o.Qsos, audio?.AudioSeconds ?? 0);
        }
    }
}
