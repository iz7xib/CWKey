// HF-Sun-SDR — decodificatore e keyer CW per SunSDR2 DX via TCI
// Copyright (C) 2026 IZ0JNY
// Assistente di «run» per i contest: Copyright (C) 2026 IZ7XIB
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using HfSunSdr.Morse;
namespace HfSunSdr.Contest
{
    /// <summary>
    /// Le sigle automobilistiche delle province italiane, per lo scambio del Contest 40/80 ARI («599 MI»).
    /// <para>
    /// FONTE: l'elenco delle sigle automobilistiche provinciali (ISTAT / codici delle targhe), come lo conosco alla data di
    /// scrittura (2026); non è stato possibile verificarlo in rete (il lavoro è fatto offline) e il regolamento ARI non ne dà uno.
    /// INCERTEZZA: la Sardegna ha riordinato le province (L.R. 9/2023, operativa dal 2025) e non ho verificato quali sigle usi
    /// il contest. Per non scartare un QSO valido l'elenco di base contiene sia le sigle attuali (CA, SS, NU, OR, SU) sia quelle
    /// storiche (CI, VS, OG, OT). Per correggere l'elenco senza ricompilare si passa un file di testo
    /// (<see cref="Load"/>, <c>--provinces</c> nella riga di comando): una o più sigle per riga, separate da spazi o virgole,
    /// «#» inizia un commento.
    /// </para>
    /// </summary>
    public sealed class ItalianProvinces
    {
        // Abruzzo, Basilicata, Calabria, Campania, Emilia-Romagna, Friuli-Venezia Giulia, Lazio, Liguria, Lombardia, Marche, Molise,
        // Piemonte, Puglia, Sardegna (attuali e storiche), Sicilia, Toscana, Trentino-Alto Adige, Umbria, Valle d'Aosta, Veneto
        private const string DefaultCodes =
            "AQ CH PE TE  MT PZ  CZ CS KR RC VV  AV BN CE NA SA  BO FE FC MO PR PC RA RE RN  GO PN TS UD  FR LT RI RM VT  GE IM SP SV " +
            "BG BS CO CR LC LO MN MI MB PV SO VA  AN AP FM MC PU  CB IS  AL AT BI CN NO TO VB VC  BA BT BR FG LE TA  " +
            "CA SS NU OR SU  CI VS OG OT  AG CL CT EN ME PA RG SR TP  AR FI GR LI LU MS PI PT PO SI  BZ TN  PG TR  AO  BL PD RO TV VE VR VI";

        private readonly HashSet<string> _codes;

        public ItalianProvinces(IEnumerable<string> codes)
        {
            _codes = new HashSet<string>(codes.Select(c => c.Trim().ToUpperInvariant()).Where(c => c.Length == 2), StringComparer.Ordinal);
        }

        public static ItalianProvinces Default { get; } = new(DefaultCodes.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        public IReadOnlyCollection<string> Codes => _codes;
        public int Count => _codes.Count;

        public bool IsValid(string? code) => code != null && _codes.Contains(code.Trim().ToUpperInvariant());

        /// <summary>Legge l'elenco da un file di testo (sigle separate da spazi o virgole, «#» commento). Un file senza sigle è un errore.</summary>
        public static ItalianProvinces Load(string path)
        {
            var list = new List<string>();
            foreach (var line in File.ReadLines(path))
            {
                string l = line.Split('#')[0];
                foreach (var t in l.Split(new[] { ' ', '\t', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                    if (t.Length == 2 && t.All(char.IsAsciiLetter)) list.Add(t);
            }
            if (list.Count == 0) throw new InvalidDataException("nessuna sigla di provincia in " + path);
            return new ItalianProvinces(list);
        }

        /// <summary>Il file se c'è, altrimenti l'elenco di base.</summary>
        public static ItalianProvinces LoadOrDefault(string? path) => !string.IsNullOrWhiteSpace(path) ? Load(path!) : Default;
    }

    /// <summary>Controllo «stazione italiana» del regolamento: contano solo i QSO con stazioni che operano da territorio italiano.</summary>
    public static class ItalianCall
    {
        private static readonly HashSet<string> Entities = new(StringComparer.OrdinalIgnoreCase) { "Italy", "Sardinia", "Sicily" };
        private static readonly HashSet<string> HarmlessSuffixes = new(StringComparer.Ordinal) { "P", "M", "A", "QRP", "QRPP" };
        private static readonly Regex Fallback = new(@"^I[A-Z0-9]?[0-9][A-Z]{1,4}$", RegexOptions.Compiled);

        /// <summary>
        /// true se il nominativo è di una stazione italiana (Italia, Sardegna, Sicilia secondo cty.dat; le sezioni IQ valgono).
        /// Un prefisso aggiunto o straniero (9A/IK0ABC, I/DL1ABC) o un suffisso diverso da /P /M /A /QRP o da una cifra (es. /MM) lo esclude:
        /// non si può sapere da dove opera. <paramref name="reason"/> dice perché non va bene.
        /// </summary>
        public static bool IsItalian(string call, CtyDat? cty, out string reason)
        {
            reason = "";
            call = (call ?? "").Trim().ToUpperInvariant();
            if (call.Length == 0) { reason = "nominativo vuoto"; return false; }
            var parts = call.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 1)
            {
                string main = parts.OrderByDescending(p => p.Length).First();
                bool skippedMain = false;
                foreach (var p in parts)
                {
                    if (!skippedMain && p == main) { skippedMain = true; continue; }
                    if (HarmlessSuffixes.Contains(p) || (p.Length == 1 && char.IsAsciiDigit(p[0]))) continue;
                    reason = $"{call}: prefisso o suffisso «{p}», non si può dire che operi dall'Italia";
                    return false;
                }
                call = main;
            }
            if (cty == null)
            {
                if (Fallback.IsMatch(call)) return true;
                reason = $"{call}: prefisso non italiano";
                return false;
            }
            var e = cty.Lookup(call);
            if (e == null) { reason = $"{call}: prefisso sconosciuto"; return false; }
            if (!Entities.Contains(e.Name)) { reason = $"{call}: stazione non italiana ({e.Name}), non vale per il contest"; return false; }
            return true;
        }

        public static bool IsItalian(string call, CtyDat? cty) => IsItalian(call, cty, out _);
    }
}
