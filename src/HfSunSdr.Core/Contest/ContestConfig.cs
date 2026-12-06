// HF-Sun-SDR — decodificatore e keyer CW per SunSDR2 DX via TCI
// Copyright (C) 2026 IZ0JNY
// Assistente di «run» per i contest: Copyright (C) 2026 IZ7XIB
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
namespace HfSunSdr.Contest
{
    /// <summary>Tipo di scambio che il contest richiede al corrispondente.</summary>
    public enum ExchangeType
    {
        /// <summary>RST + numero progressivo.</summary>
        RstSerial,
        /// <summary>RST + zona CQ (1-40).</summary>
        RstCqZone,
        /// <summary>RST + zona ITU (1-90).</summary>
        RstItuZone,
        /// <summary>Nome + numero (stile CWops CWT).</summary>
        NameNumber,
    }

    /// <summary>Impostazioni dell'assistente di run: scambio del contest, testi da inviare, soglie e tempi (secondi simulati o reali).</summary>
    public sealed class ContestConfig
    {
        public string MyCall { get; set; } = "IZ0JNY";
        public ExchangeType Exchange { get; set; } = ExchangeType.RstSerial;
        public string MyName { get; set; } = "FABIO";
        /// <summary>Zona CQ (o ITU, secondo il contest) da inviare.</summary>
        public int MyZone { get; set; } = 15;
        public string SentRst { get; set; } = "5NN";
        /// <summary>Primo numero progressivo da inviare.</summary>
        public int FirstSerial { get; set; } = 1;
        /// <summary>Testo dello scambio inviato; segnaposto {CALL} {MYCALL} {RST} {NR} {ZONE} {NAME}. Vuoto = predefinito del tipo di scambio.</summary>
        public string? SentTemplate { get; set; }
        public string CqTemplate { get; set; } = "CQ TEST {MYCALL}";
        public string TuTemplate { get; set; } = "TU";
        /// <summary>Confidenza minima per proporre il nominativo intero.</summary>
        public double AcceptConfidence { get; set; } = 0.6;
        /// <summary>Confidenza minima di un nominativo diverso dal nostro per considerarlo una correzione del corrispondente.</summary>
        public double CorrectionConfidence { get; set; } = 0.5;
        /// <summary>Silenzio che chiude un «over» del corrispondente.</summary>
        public double EndOfOverGap { get; set; } = 1.5;
        /// <summary>Attesa di una risposta al CQ (o a una richiesta) prima di richiamare.</summary>
        public double ReplyWait { get; set; } = 5;
        /// <summary>Attesa di altri chiamanti dopo il TU prima di rifare il CQ.</summary>
        public double AfterTuWait { get; set; } = 2.5;
        /// <summary>Attesa dello scambio del corrispondente prima di chiedere di ripetere.</summary>
        public double ExchangeWait { get; set; } = 5;
        /// <summary>Richieste di ripetizione consentite per un QSO prima di lasciarlo cadere.</summary>
        public int MaxQueries { get; set; } = 3;

        /// <summary>Il modello dello scambio inviato (predefinito secondo il tipo).</summary>
        public string ExchangeTemplate => !string.IsNullOrWhiteSpace(SentTemplate) ? SentTemplate! : Exchange switch
        {
            ExchangeType.RstSerial => "{CALL} {RST} {NR}",
            ExchangeType.RstCqZone or ExchangeType.RstItuZone => "{CALL} {RST} {ZONE}",
            _ => "{CALL} {NAME} {NR}",
        };

        /// <summary>Sostituisce i segnaposto; il numero è a tre cifre.</summary>
        public string Fill(string template, string call, int serial) => template
            .Replace("{MYCALL}", MyCall, StringComparison.OrdinalIgnoreCase)
            .Replace("{CALL}", call, StringComparison.OrdinalIgnoreCase)
            .Replace("{RST}", SentRst, StringComparison.OrdinalIgnoreCase)
            .Replace("{NR}", serial.ToString("000"), StringComparison.OrdinalIgnoreCase)
            .Replace("{ZONE}", MyZone.ToString("00"), StringComparison.OrdinalIgnoreCase)
            .Replace("{NAME}", MyName, StringComparison.OrdinalIgnoreCase);
    }
}
