// HF-Sun-SDR — decodificatore e keyer CW per SunSDR2 DX via TCI
// Copyright (C) 2026 IZ0JNY
// Assistente di «run» per i contest: Copyright (C) 2026 IZ7XIB
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using HfSunSdr.Morse;
namespace HfSunSdr.Contest
{
    public enum RunState
    {
        /// <summary>Fermo: non propone nulla finché non si chiama <see cref="RunAssistant.Start"/>.</summary>
        Idle,
        /// <summary>C'è da proporre (o confermare) un CQ.</summary>
        Cq,
        /// <summary>CQ inviato: si ascolta chi chiama.</summary>
        Listening,
        /// <summary>Nominativo scelto: si propone lo scambio.</summary>
        ProposedCaller,
        /// <summary>Scambio confermato, in invio.</summary>
        SendingExchange,
        /// <summary>Si attende lo scambio del corrispondente.</summary>
        AwaitingExchange,
        /// <summary>Scambio completo: si propone il TU.</summary>
        Tu,
        /// <summary>QSO registrato (stato di passaggio: poi si torna ad ascoltare).</summary>
        Logged,
    }

    public enum ProposalKind
    {
        Cq,
        /// <summary>Nominativo + scambio.</summary>
        Exchange,
        /// <summary>Richiesta di aiuto: «IU8?», «AGN?», «NR?», «QRZ?».</summary>
        Query,
        /// <summary>Si ripete il nostro scambio perché il corrispondente non l'ha preso.</summary>
        Repeat,
        Tu,
    }

    /// <summary>Quel che l'assistente suggerisce di inviare: l'invio spetta a chi lo usa, dopo la conferma dell'operatore.</summary>
    /// <param name="Dupe">Il nominativo è già nel log per questa banda e modo: non vale punti.</param>
    /// <param name="NewMultiplier">Lo scambio completa un nuovo moltiplicatore (provincia) per questa banda e modo.</param>
    /// <param name="NotValid">Il QSO non conta per il contest (stazione non italiana): il motivo è in <paramref name="Reason"/>.</param>
    public sealed record Proposal(ProposalKind Kind, string Text, string Reason, double Confidence, string? Call, bool Dupe = false, bool NewMultiplier = false, bool NotValid = false);

    public sealed record LoggedQso(string Call, ParsedExchange Received, string SentText, int SentSerial, double Time, double Confidence);

    /// <summary>
    /// Assistente supervisionato per il «run» in un contest. Logica pura con il tempo passato da fuori (secondi):
    /// non trasmette mai e non conosce la radio. Riceve il testo decodificato (<see cref="OnDecoded"/>) e il passare del
    /// tempo (<see cref="Tick"/>), e propone cosa inviare (<see cref="Pending"/>, evento <see cref="Proposed"/>).
    /// Va avanti solo quando l'operatore conferma (<see cref="Confirm"/>, in futuro Invio); <see cref="Cancel"/> è Esc.
    /// </summary>
    public sealed class RunAssistant
    {
        private readonly ContestConfig _cfg;
        private readonly CallerChooser _chooser;
        private readonly CtyDat? _cty;
        private string _cur = "";                         // «over» in corso
        private readonly List<string> _callerOvers = new();
        private readonly List<string> _exchOvers = new();
        private double _lastText = double.NegativeInfinity, _phaseStart, _txEnd, _listenFrom;
        private int _queries;
        private string _call = "";
        private double _callConf;
        private bool _afterCq;                          // si ascolta dopo un nostro CQ (non dopo un TU)
        private string _lastSentExchange = "";

        public RunState State { get; private set; } = RunState.Idle;
        public Proposal? Pending { get; private set; }
        /// <summary>Il nominativo con cui si sta lavorando (vuoto se nessuno).</summary>
        public string Call => _call;
        public double CallConfidence => _callConf;
        /// <summary>Numero progressivo del prossimo QSO.</summary>
        public int NextSerial { get; private set; }
        public IReadOnlyList<LoggedQso> Log => _log;
        private readonly List<LoggedQso> _log = new();
        public int NoAnswers { get; private set; }
        public int QueriesSent { get; private set; }
        public int Aborted { get; private set; }
        public int CallCorrections { get; private set; }
        /// <summary>Chiamanti scartati perché doppi (stessa banda e modo).</summary>
        public int DupesFlagged { get; private set; }
        /// <summary>Chiamanti scartati perché non italiani (solo se <see cref="ContestConfig.ItalianOnly"/>).</summary>
        public int NotItalianFlagged { get; private set; }
        /// <summary>Il log del contest: QSO con ora UTC, frequenza, banda, modo; doppi, moltiplicatori e punteggio.</summary>
        public ContestLog Contest { get; }
        /// <summary>Frequenza esatta della radio in Hz, che chi usa l'assistente aggiorna (l'assistente non conosce la radio). 0 = sconosciuta.</summary>
        public long FrequencyHz { get; set; }
        /// <summary>Istante UTC corrispondente al tempo 0 di <see cref="Tick"/>/<see cref="Confirm"/> (predefinito: la creazione dell'assistente).</summary>
        public DateTime UtcOrigin { get; set; } = DateTime.UtcNow;
        private string Band => ContestBands.Band(FrequencyHz);

        public event Action<Proposal>? Proposed;
        public event Action<LoggedQso>? QsoLogged;
        public event Action<string>? QsoAborted;

        public RunAssistant(ContestConfig cfg, CallDatabase? db, CtyDat? cty, ContestLog? log = null)
        {
            _cfg = cfg; _cty = cty;
            Contest = log ?? new ContestLog(cfg.Exchange == ExchangeType.RstProvince ? cfg.Provinces : null, cfg.PointsPerQso);
            _chooser = new CallerChooser(db, cty) { MyCall = cfg.MyCall.ToUpperInvariant() };
            NextSerial = cfg.FirstSerial;
        }

        /// <summary>Si parte: propone il primo CQ.</summary>
        public void Start(double now) => ProposeCq(now, "inizio del run");

        /// <summary>L'operatore conferma la proposta (Invio): <paramref name="txSeconds"/> è la durata dell'invio, <paramref name="editedText"/> il testo se l'ha modificato.</summary>
        /// <returns>false se non c'era nessuna proposta.</returns>
        public bool Confirm(double now, double txSeconds = 0, string? editedText = null)
        {
            var p = Pending;
            if (p == null) return false;
            Pending = null;
            _txEnd = now + txSeconds;
            switch (p.Kind)
            {
                case ProposalKind.Cq:
                    NewCallerPhase(_txEnd);
                    _call = ""; _callConf = 0; _afterCq = true;
                    State = RunState.Listening;
                    break;
                case ProposalKind.Exchange:
                    _call = p.Call ?? _call; _callConf = p.Confidence;
                    _lastSentExchange = editedText ?? p.Text;
                    _exchOvers.Clear(); _queries = 0;
                    State = RunState.SendingExchange;
                    break;
                case ProposalKind.Query:
                    QueriesSent++; _queries++;
                    _phaseStart = _txEnd; _listenFrom = _txEnd;
                    break;
                case ProposalKind.Repeat:
                    _phaseStart = _txEnd; _listenFrom = _txEnd; _queries++;
                    break;
                case ProposalKind.Tu:
                    {
                        var rx = MergedExchange();
                        var q = new LoggedQso(_call, rx, _lastSentExchange, NextSerial, now, _callConf);
                        _log.Add(q);
                        Contest.Add(new QsoRecord(UtcOrigin.AddSeconds(now), FrequencyHz, Band, _cfg.Mode, _call, ExchangeParser.DecutNumber(_cfg.SentRst) ?? _cfg.SentRst, SentExchangeValue(),
                            rx.Rst ?? "", ReceivedExchangeValue(rx)));
                        NextSerial++;
                        State = RunState.Logged;
                        try { QsoLogged?.Invoke(q); } catch { }
                        break;
                    }
            }
            return true;
        }

        /// <summary>Esc: scarta la proposta e il QSO in corso; l'assistente si ferma finché non si richiama <see cref="Start"/>.</summary>
        public void Cancel(double now)
        {
            if (Pending == null && State == RunState.Idle) return;
            bool inQso = State is RunState.ProposedCaller or RunState.SendingExchange or RunState.AwaitingExchange or RunState.Tu;
            Pending = null;
            State = RunState.Idle;
            if (inQso) { Aborted++; try { QsoAborted?.Invoke("annullato dall'operatore"); } catch { } }
        }

        /// <summary>Testo decodificato arrivato all'istante <paramref name="now"/>.</summary>
        public void OnDecoded(string text, double now)
        {
            Advance(now);
            if (string.IsNullOrEmpty(text) || (_cur.Length == 0 && text.Trim().Length == 0)) return;
            switch (State)
            {
                case RunState.Listening:
                case RunState.ProposedCaller:
                    if (now < _listenFrom) return;
                    break;
                case RunState.AwaitingExchange:
                    if (now < _listenFrom) return;
                    break;
                default: return;
            }
            _cur += text;
            if (text.Trim().Length > 0) _lastText = now;
        }

        /// <summary>Il tempo passa: chiude gli «over», scade le attese, propone.</summary>
        public void Tick(double now)
        {
            Advance(now);
            switch (State)
            {
                case RunState.Listening:
                case RunState.ProposedCaller:
                    if (_cur.Trim().Length > 0 && now - _lastText >= _cfg.EndOfOverGap) EvaluateCaller(now);
                    else if (_cur.Trim().Length == 0 && Pending == null && now - _phaseStart >= (_afterCq || _callerOvers.Count > 0 ? _cfg.ReplyWait : _cfg.AfterTuWait))
                    {
                        if (State == RunState.Listening)
                        {
                            if (_afterCq || _callerOvers.Count > 0) { NoAnswers++; ProposeCq(now, "nessuna risposta"); }
                            else ProposeCq(now, "nessuno chiama dopo il TU");
                        }
                    }
                    break;
                case RunState.AwaitingExchange:
                    if (_cur.Trim().Length > 0 && now - _lastText >= _cfg.EndOfOverGap) EvaluateExchange(now);
                    else if (_cur.Trim().Length == 0 && Pending == null && now - _phaseStart >= _cfg.ExchangeWait)
                    {
                        if (_queries >= _cfg.MaxQueries) Abort(now, "il corrispondente non risponde");
                        else Propose(new Proposal(ProposalKind.Query, "AGN?", "nessuno scambio ricevuto", 0, _call));
                    }
                    break;
            }
        }

        // ---- passaggi di stato legati al solo tempo ----
        private void Advance(double now)
        {
            if (State == RunState.SendingExchange && now >= _txEnd)
            {
                State = RunState.AwaitingExchange;
                _cur = ""; _phaseStart = _txEnd; _listenFrom = _txEnd; _queries = 0;
            }
            else if (State == RunState.Logged)
            {
                // dopo il TU si ascolta se il resto del pile chiama ancora
                NewCallerPhase(_txEnd);
                _call = ""; _callConf = 0; _afterCq = false;
                State = RunState.Listening;
            }
        }

        private void NewCallerPhase(double from)
        {
            _cur = ""; _callerOvers.Clear(); _exchOvers.Clear();
            _phaseStart = from; _listenFrom = from; _queries = 0;
        }

        private void Propose(Proposal p)
        {
            Pending = p;
            try { Proposed?.Invoke(p); } catch { }
        }

        private void ProposeCq(double now, string reason, string? rejectedCall = null, bool dupe = false, bool notValid = false)
        {
            State = RunState.Cq;
            _call = ""; _callConf = 0; _cur = "";
            Propose(new Proposal(ProposalKind.Cq, _cfg.Fill(_cfg.CqTemplate, "", NextSerial), reason, 1, rejectedCall, dupe, false, notValid));
        }

        private void Abort(double now, string reason, bool dupe = false, bool notValid = false)
        {
            Aborted++;
            try { QsoAborted?.Invoke(reason); } catch { }
            ProposeCq(now, reason, dupe || notValid ? _call : null, dupe, notValid);
        }

        private string SentExchangeValue() => _cfg.Exchange switch
        {
            ExchangeType.RstProvince => _cfg.MyProvince,
            ExchangeType.RstCqZone or ExchangeType.RstItuZone => _cfg.MyZone.ToString("00"),
            ExchangeType.NameNumber => _cfg.MyName + " " + NextSerial.ToString("000"),
            _ => NextSerial.ToString("000"),
        };

        private static string ReceivedExchangeValue(ParsedExchange rx) => rx.Province ?? (rx.Name != null ? rx.Name + " " + rx.Number : rx.Number ?? "");

        /// <summary>Controlli del regolamento su un nominativo: null se va bene, altrimenti il motivo (e il tipo).</summary>
        private string? RuleProblem(string call, out bool dupe)
        {
            dupe = false;
            if (_cfg.ItalianOnly && !ItalianCall.IsItalian(call, _cty, out string why)) { NotItalianFlagged++; return why; }
            if (_cfg.CheckDupes && Contest.IsDupe(call, Band, _cfg.Mode))
            {
                dupe = true; DupesFlagged++;
                return $"DUPE: {call} già lavorato su {Band} {_cfg.Mode}, non vale punti";
            }
            return null;
        }

        private string ExchangeText(string call) => _cfg.Fill(_cfg.ExchangeTemplate, call, NextSerial);

        // ---- scelta del chiamante ----
        private void EvaluateCaller(double now)
        {
            string over = _cur.Trim(); _cur = "";
            _callerOvers.Add(over);
            if (_callerOvers.Count > 6) _callerOvers.RemoveAt(0);
            var choice = _chooser.Choose(string.Join(' ', _callerOvers));
            var best = choice.Best;
            if (best != null && best.Confidence >= _cfg.AcceptConfidence)
            {
                string? problem = RuleProblem(best.Call, out bool isDupe);
                if (problem != null) { ProposeCq(now, problem, best.Call, isDupe, !isDupe); return; }
                State = RunState.ProposedCaller;
                Propose(new Proposal(ProposalKind.Exchange, ExchangeText(best.Call), best.Reason, best.Confidence, best.Call));
                return;
            }
            State = RunState.Listening;
            if (_queries >= _cfg.MaxQueries) { Abort(now, "troppi tentativi per il nominativo"); return; }
            if (best != null)
                Propose(new Proposal(ProposalKind.Query, best.Call + "?", "nominativo poco sicuro: " + best.Reason, best.Confidence, best.Call));
            else if (choice.Fragment != null)
                Propose(new Proposal(ProposalKind.Query, choice.Fragment + "?", "nominativo incompleto", 0.2, null));
            else
                Propose(new Proposal(ProposalKind.Query, "AGN?", "nessun nominativo riconosciuto", 0, null));
        }

        // ---- scambio del corrispondente ----
        private ParsedExchange MergedExchange()
        {
            if (_exchOvers.Count == 0) return new ParsedExchange(null, null, null, new[] { "NR" });
            var list = _exchOvers.Select(o => ExchangeParser.Parse(o, _cfg.Exchange, _call, _cfg.Provinces)).ToList();
            var latest = list[^1];
            list.RemoveAt(list.Count - 1);
            list.Reverse();
            return ExchangeParser.Merge(latest, list, _cfg.Exchange);
        }

        private static bool AsksRepeat(string over)
        {
            if (over.Contains('?')) return true;
            foreach (var t in over.ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (t is "AGN" or "PSE" or "RPT") return true;
            return false;
        }

        private void EvaluateExchange(double now)
        {
            string over = _cur.Trim(); _cur = "";
            _exchOvers.Add(over);
            if (_exchOvers.Count > 6) _exchOvers.RemoveAt(0);
            var choice = _chooser.Choose(over);
            bool hasCurrent = choice.All.Any(c => CallerChooser.SameCall(c.Call, _call)) || over.ToUpperInvariant().Contains(_call);
            var alt = choice.All.FirstOrDefault(c => !CallerChooser.SameCall(c.Call, _call) && (c.Confidence >= _cfg.CorrectionConfidence || (c.Count >= 2 && c.CtyValid)));
            bool corrected = false;
            if (alt != null && !hasCurrent)
            {
                // il corrispondente ha detto un altro nominativo: era quello giusto
                _call = alt.Call; _callConf = alt.Confidence; corrected = true; CallCorrections++;
            }
            if (corrected)
            {
                // il nominativo corretto passa gli stessi controlli del regolamento (doppio, stazione italiana)
                string? problem = RuleProblem(_call, out bool isDupe);
                if (problem != null) { Abort(now, problem, isDupe, !isDupe); return; }
            }
            var rx = MergedExchange();
            if (rx.Complete)
            {
                bool newMult = rx.Province != null && Contest.IsNewMultiplier(Band, _cfg.Mode, rx.Province);
                Propose(new Proposal(ProposalKind.Tu, _cfg.Fill(_cfg.TuTemplate, _call, NextSerial),
                    $"scambio ricevuto: {rx}" + (corrected ? " (nominativo corretto)" : "") + (newMult ? $", NUOVO MOLTIPLICATORE {rx.Province} su {Band} {_cfg.Mode}" : ""), _callConf, _call, false, newMult));
                State = RunState.Tu;
                return;
            }
            if (_queries >= _cfg.MaxQueries) { Abort(now, "scambio non ricevuto"); return; }
            if (corrected)
            {
                State = RunState.ProposedCaller;
                Propose(new Proposal(ProposalKind.Exchange, ExchangeText(_call), $"nominativo corretto dal corrispondente: {_call}", _callConf, _call));
                return;
            }
            if (rx.Empty)
            {
                if (hasCurrent || AsksRepeat(over))
                    Propose(new Proposal(ProposalKind.Repeat, ExchangeText("").Trim(), "il corrispondente chiede di ripetere", _callConf, _call));
                else
                    Propose(new Proposal(ProposalKind.Query, "AGN?", "scambio non decodificato", 0, _call));
                return;
            }
            Propose(new Proposal(ProposalKind.Query, rx.Missing[0] + "?", "scambio incompleto: " + rx, 0.3, _call));
        }
    }
}
