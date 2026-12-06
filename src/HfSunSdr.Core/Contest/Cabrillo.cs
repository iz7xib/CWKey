// HF-Sun-SDR — decodificatore e keyer CW per SunSDR2 DX via TCI
// Copyright (C) 2026 IZ0JNY
// Assistente di «run» per i contest: Copyright (C) 2026 IZ7XIB
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
namespace HfSunSdr.Contest
{
    /// <summary>Campi dell'intestazione Cabrillo 3.0 (predefiniti per il Contest 40/80 ARI, tutti modificabili).</summary>
    public sealed class CabrilloHeader
    {
        public string CreatedBy { get; set; } = "CWKey contest assistant";
        public string Contest { get; set; } = "ARI-40-80";
        public string Callsign { get; set; } = "IZ7XIB";
        public string Name { get; set; } = "";
        public List<string> Address { get; set; } = new();
        /// <summary>Sigla ASC della sezione (es. «J11») oppure «NM».</summary>
        public string Location { get; set; } = "";
        public List<string> Soapbox { get; set; } = new();
        public string CategoryOperator { get; set; } = "SINGLE-OP";
        public string CategoryTransmitter { get; set; } = "ONE";
        public string CategoryAssisted { get; set; } = "NON-ASSISTED";
        public string CategoryBand { get; set; } = "ALL";
        public string CategoryPower { get; set; } = "LOW";
        public string CategoryMode { get; set; } = "CW";
        public string CategoryOverlay { get; set; } = "";
        public string CategoryStation { get; set; } = "FIXED";
    }

    /// <summary>Scrive il log nel formato Cabrillo 3.0, solo testo.</summary>
    public static class CabrilloWriter
    {
        private const string Eol = "\r\n";

        /// <summary>
        /// Riga QSO come nell'esempio del regolamento: «QSO:  3533 CW 2000-12-10 0711 I*****        599 RM     I*****        59  MI».
        /// Frequenza in kHz (intera, 5 colonne), nominativo 13 colonne, RST 3, scambio 6. I doppi vanno come «X-QSO:» (ignorati dal controllo).
        /// </summary>
        public static string QsoLine(string myCall, QsoEntry e)
        {
            var q = e.Qso;
            long khz = (long)Math.Round(q.FrequencyHz / 1000.0, MidpointRounding.AwayFromZero);
            string tag = e.Dupe ? "X-QSO:" : "QSO:";
            string line = string.Format(CultureInfo.InvariantCulture, "{0} {1,5} {2,-2} {3:yyyy-MM-dd} {3:HHmm} {4,-13} {5,-3} {6,-6} {7,-13} {8,-3} {9}",
                tag, khz, CabrilloMode(q.Mode), q.UtcTime.ToUniversalTime(), myCall.ToUpperInvariant(), Rst(q.SentRst), q.SentExchange, q.Call.ToUpperInvariant(), Rst(q.RcvdRst), q.RcvdExchange);
            return line.TrimEnd();
        }

        /// <summary>RST in cifre («5NN» → «599»); se manca si scrive 599, come si dà di norma in contest.</summary>
        private static string Rst(string rst)
        {
            var n = ExchangeParser.DecutNumber(rst ?? "");
            return n ?? "599";
        }

        private static string CabrilloMode(string mode) => mode.ToUpperInvariant() switch { "CW" => "CW", "SSB" or "PH" => "PH", "RTTY" or "FT8" or "DIGI" => "RY", var m => m };

        public static string Write(ContestLog log, CabrilloHeader h)
        {
            var sb = new StringBuilder();
            void F(string name, string value) { if (!string.IsNullOrWhiteSpace(value)) sb.Append(name).Append(": ").Append(value).Append(Eol); }
            sb.Append("START-OF-LOG: 3.0").Append(Eol);
            F("CREATED-BY", h.CreatedBy);
            F("CONTEST", h.Contest);
            F("CALLSIGN", h.Callsign.ToUpperInvariant());
            sb.Append("CLAIMED-SCORE: ").Append(log.ClaimedScore.ToString(CultureInfo.InvariantCulture)).Append(Eol);
            F("NAME", h.Name);
            foreach (var a in h.Address) F("ADDRESS", a);
            F("LOCATION", h.Location);
            foreach (var s in h.Soapbox) F("SOAPBOX", s);
            F("CATEGORY-OPERATOR", h.CategoryOperator);
            F("CATEGORY-TRANSMITTER", h.CategoryTransmitter);
            F("CATEGORY-ASSISTED", h.CategoryAssisted);
            F("CATEGORY-BAND", h.CategoryBand);
            F("CATEGORY-POWER", h.CategoryPower);
            F("CATEGORY-MODE", h.CategoryMode);
            F("CATEGORY-OVERLAY", h.CategoryOverlay);
            F("CATEGORY-STATION", h.CategoryStation);
            foreach (var e in log.Entries) sb.Append(QsoLine(h.Callsign, e)).Append(Eol);
            sb.Append("END-OF-LOG:").Append(Eol);
            return sb.ToString();
        }

        public static void WriteFile(string path, ContestLog log, CabrilloHeader h) => File.WriteAllText(path, Write(log, h), new UTF8Encoding(false));
    }
}
