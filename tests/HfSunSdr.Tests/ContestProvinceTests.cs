// SPDX-License-Identifier: GPL-3.0-or-later
// Assistente di «run» per i contest: Copyright (C) 2026 IZ7XIB
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HfSunSdr.Contest;
using HfSunSdr.Morse;
using Xunit;
namespace HfSunSdr.Tests
{
    /// <summary>Contest 40/80 ARI: scambio con provincia, solo stazioni italiane, doppi e moltiplicatori per banda e modo, punteggio, Cabrillo.</summary>
    public class ContestProvinceTests : IDisposable
    {
        private const long F40 = 7_030_500, F80 = 3_533_200;
        private readonly string _scp = Path.Combine(Path.GetTempPath(), "sunkey-test-prov-" + Guid.NewGuid().ToString("N") + ".scp");
        private readonly List<string> _tmp = new();
        private readonly CallDatabase _db;
        private readonly CtyDat _cty = CtyDat.Load();

        public ContestProvinceTests()
        {
            File.WriteAllLines(_scp, new[] { "IU8ABC", "IK0ABC", "IZ1AAA", "IW2BBB", "DL1XYZ", "EA4ZZ" });
            _db = CallDatabase.Load(_scp)!;
        }

        public void Dispose()
        {
            try { File.Delete(_scp); } catch { }
            foreach (var f in _tmp) try { File.Delete(f); } catch { }
        }

        private string Tmp(string ext) { string p = Path.Combine(Path.GetTempPath(), "sunkey-test-prov-" + Guid.NewGuid().ToString("N") + ext); _tmp.Add(p); return p; }

        private RunAssistant New() => new(ContestConfig.Ari4080(), _db, _cty) { FrequencyHz = F40, UtcOrigin = new DateTime(2026, 12, 12, 15, 0, 0, DateTimeKind.Utc) };

        private static void Quiet(RunAssistant a, double from, double to) { for (double t = from; t <= to; t += 0.25) a.Tick(t); }

        // ---- sigle di provincia ----
        [Theory]
        [InlineData("5NN MI", "599", "MI")]
        [InlineData("599 RM", "599", "RM")]
        [InlineData("R 5NN BA BA", "599", "BA")]
        [InlineData("TU 5NN TO", "599", "TO")]
        [InlineData("MI", null, "MI")]                 // senza RST va bene lo stesso
        [InlineData("IU8ABC 5NN SS", "599", "SS")]
        public void ParsesProvince(string text, string? rst, string province)
        {
            var p = ExchangeParser.Parse(text, ExchangeType.RstProvince, "IU8ABC");
            Assert.True(p.Complete);
            Assert.Equal(rst, p.Rst);
            Assert.Equal(province, p.Province);
        }

        [Theory]
        [InlineData("5NN XQ")]          // sigla che non esiste
        [InlineData("599 MI MX")]       // una valida e una dubbia: meglio chiedere
        [InlineData("599 MI RM")]       // due province diverse
        [InlineData("599 M I")]         // lettere separate dal decodificatore
        [InlineData("599")]             // solo l'RST
        public void MisreadProvinceAsksPr(string text)
        {
            var p = ExchangeParser.Parse(text, ExchangeType.RstProvince);
            Assert.False(p.Complete);
            Assert.Null(p.Province);
            Assert.Equal(new[] { "PR" }, p.Missing);
        }

        [Fact]
        public void GarbageIsEmpty()
        {
            Assert.True(ExchangeParser.Parse("QRM", ExchangeType.RstProvince).Empty);
            Assert.False(ExchangeParser.Parse("5NN XQ", ExchangeType.RstProvince).Empty);
        }

        [Fact]
        public void MergeKeepsProvinceFromEarlierOver()
        {
            var a = ExchangeParser.Parse("5NN MI", ExchangeType.RstProvince);
            var b = ExchangeParser.Parse("R", ExchangeType.RstProvince);
            Assert.Equal("MI", ExchangeParser.Merge(b, new[] { a }, ExchangeType.RstProvince).Province);
        }

        [Fact]
        public void ProvinceListValidationAndFile()
        {
            var d = ItalianProvinces.Default;
            foreach (var c in new[] { "MI", "RM", "BA", "TO", "NA", "SS", "CA", "AO", "BZ", "TN", "PA", "FM", "MB", "BT" }) Assert.True(d.IsValid(c), c);
            foreach (var c in new[] { "XX", "ZZ", "M", "MIL", "", "Q1" }) Assert.False(d.IsValid(c), c);
            Assert.True(d.IsValid("mi"));
            string f = Tmp(".txt");
            File.WriteAllText(f, "# elenco di prova\nMI, RM  # due province\nsu\n");
            var custom = ItalianProvinces.Load(f);
            Assert.Equal(3, custom.Count);
            Assert.True(custom.IsValid("SU"));
            Assert.False(custom.IsValid("BA"));
            Assert.False(ExchangeParser.Parse("599 BA", ExchangeType.RstProvince, null, custom).Complete);
            Assert.True(ExchangeParser.Parse("599 RM", ExchangeType.RstProvince, null, custom).Complete);
            File.WriteAllText(f, "# niente\n");
            Assert.Throws<InvalidDataException>(() => ItalianProvinces.Load(f));
        }

        // ---- stazioni italiane ----
        [Theory]
        [InlineData("IU8ABC", true)]
        [InlineData("IK0ABC", true)]
        [InlineData("IQ1XY", true)]             // sezioni IQ valide
        [InlineData("IZ7XIB", true)]
        [InlineData("IS0ABC", true)]            // Sardegna
        [InlineData("IT9ABC", true)]            // Sicilia
        [InlineData("IK0ABC/P", true)]
        [InlineData("DL1XYZ", false)]
        [InlineData("EA4ZZ", false)]
        [InlineData("9A/IK0ABC", false)]        // prefisso straniero
        [InlineData("IK0ABC/9A", false)]
        [InlineData("IU8ABC/MM", false)]        // mobile marittimo
        [InlineData("T77C", false)]             // San Marino
        [InlineData("HV0A", false)]             // Vaticano
        public void ItalianOnlyCheck(string call, bool italian)
        {
            Assert.Equal(italian, ItalianCall.IsItalian(call, _cty, out string why));
            if (!italian) Assert.NotEmpty(why);
        }

        [Fact]
        public void ForeignCallerIsNotProposedAndReasonSaysWhy()
        {
            var a = New();
            a.Start(0); a.Confirm(0, 3);
            a.OnDecoded("DL1XYZ DL1XYZ", 5);
            Quiet(a, 5, 8);
            Assert.Equal(ProposalKind.Cq, a.Pending!.Kind);
            Assert.True(a.Pending.NotValid);
            Assert.Equal("DL1XYZ", a.Pending.Call);
            Assert.Contains("non italiana", a.Pending.Reason);
            Assert.Equal(1, a.NotItalianFlagged);
            Assert.Empty(a.Contest.Entries);
        }

        [Fact]
        public void ForeignPrefixItalianIsRejected()
        {
            var a = New();
            a.Start(0); a.Confirm(0, 3);
            a.OnDecoded("9A/IK0ABC 9A/IK0ABC", 5);
            Quiet(a, 5, 8);
            Assert.NotEqual(ProposalKind.Exchange, a.Pending!.Kind);
            Assert.Empty(a.Contest.Entries);
        }

        // ---- run completo: doppi, moltiplicatori, punteggio ----
        /// <summary>Con l'assistente in ascolto: il chiamante dà il nominativo e lo scambio, l'operatore conferma tutto. Restituisce la proposta di TU (null se scartato).</summary>
        private static Proposal? Work(RunAssistant a, ref double t, string call, string exchange)
        {
            a.OnDecoded(call + " " + call, t + 1);
            Quiet(a, t + 1, t + 4);
            if (a.Pending!.Kind != ProposalKind.Exchange) { a.Confirm(t + 4, 1); t += 6; return null; }
            a.Confirm(t + 4, 2);
            a.Tick(t + 7);
            a.OnDecoded(exchange, t + 8);
            Quiet(a, t + 8, t + 11);
            var tu = a.Pending!;
            Assert.Equal(ProposalKind.Tu, tu.Kind);
            a.Confirm(t + 11, 0.5);
            a.Tick(t + 12);
            t += 14;
            return tu;
        }

        [Fact]
        public void DupesAndMultipliersPerBandAndMode()
        {
            var a = New();
            double t = 0;
            a.Start(0); a.Confirm(0, 3);
            t = 3;
            var q1 = Work(a, ref t, "IU8ABC", "5NN MI");
            Assert.NotNull(q1);
            Assert.True(q1!.NewMultiplier);
            Assert.Contains("NUOVO MOLTIPLICATORE MI", q1.Reason);
            Assert.False(q1.Dupe);

            var q2 = Work(a, ref t, "IK0ABC", "599 MI");           // stessa provincia, stessa banda: non è nuovo
            Assert.NotNull(q2);
            Assert.False(q2!.NewMultiplier);

            // stesso nominativo, stessa banda e modo: doppio
            a.OnDecoded("IU8ABC IU8ABC", t + 1);
            Quiet(a, t + 1, t + 4);
            Assert.True(a.Pending!.Dupe);
            Assert.Contains("DUPE", a.Pending.Reason);
            Assert.NotEqual(ProposalKind.Exchange, a.Pending.Kind);
            Assert.Equal(1, a.DupesFlagged);
            a.Confirm(t + 4, 1); t += 6;
            Assert.Equal(2, a.Contest.ValidQsos);

            // su 80 m lo stesso nominativo e la stessa provincia valgono di nuovo
            a.FrequencyHz = F80;
            var q3 = Work(a, ref t, "IU8ABC", "599 MI");
            Assert.NotNull(q3);
            Assert.True(q3!.NewMultiplier);
            Assert.False(q3.Dupe);

            Assert.Equal(3, a.Contest.ValidQsos);
            Assert.Equal(2, a.Contest.Multipliers);
            Assert.Equal(9, a.Contest.QsoPoints);
            Assert.Equal(18, a.Contest.ClaimedScore);
            var by = a.Contest.MultipliersByBandMode();
            Assert.Equal(1, by["40m CW"]);
            Assert.Equal(1, by["80m CW"]);
            var e = a.Contest.Entries[0].Qso;
            Assert.Equal(F40, e.FrequencyHz);
            Assert.Equal("40m", e.Band);
            Assert.Equal("CW", e.Mode);
            Assert.Equal("599", e.SentRst);
            Assert.Equal("BA", e.SentExchange);
            Assert.Equal("MI", e.RcvdExchange);
            Assert.Equal(DateTimeKind.Utc, e.UtcTime.Kind);
        }

        [Fact]
        public void CorrectionToDupeCallIsNotLogged()
        {
            var a = New();
            double t = 3;
            a.Start(0); a.Confirm(0, 3);
            Assert.NotNull(Work(a, ref t, "IK0ABC", "5NN RM"));
            a.OnDecoded("IU8ABC IU8ABC", t + 1);
            Quiet(a, t + 1, t + 4);
            Assert.Equal(ProposalKind.Exchange, a.Pending!.Kind);
            a.Confirm(t + 4, 2);
            a.Tick(t + 7);
            a.OnDecoded("NO IK0ABC IK0ABC", t + 8);            // il corrispondente è uno già lavorato
            Quiet(a, t + 8, t + 11);
            Assert.Equal(ProposalKind.Cq, a.Pending!.Kind);
            Assert.True(a.Pending.Dupe);
            Assert.Equal("IK0ABC", a.Pending.Call);
            Assert.Single(a.Contest.Entries);
        }

        [Fact]
        public void LogDupeRuleIsPerBandAndMode()
        {
            var log = new ContestLog(ItalianProvinces.Default);
            var t = new DateTime(2026, 12, 12, 16, 0, 0, DateTimeKind.Utc);
            QsoRecord R(string call, string band, string mode, string prov) => new(t, band == "40m" ? F40 : F80, band, mode, call, "5NN", "BA", "599", prov);
            Assert.False(log.Add(R("IU8ABC", "40m", "CW", "MI")).Dupe);
            Assert.True(log.Add(R("IU8ABC/P", "40m", "CW", "MI")).Dupe);        // /P è lo stesso nominativo
            Assert.False(log.Add(R("IU8ABC", "80m", "CW", "MI")).Dupe);
            Assert.False(log.Add(R("IU8ABC", "40m", "SSB", "MI")).Dupe);         // altro modo
            var dupe = log.Entries[1];
            Assert.Equal(0, dupe.Points);
            Assert.False(dupe.NewMultiplier);
            Assert.Equal(3, log.ValidQsos);
            Assert.Equal(1, log.Dupes);
            Assert.Equal(3, log.Multipliers);                                    // MI su 40m CW, 80m CW, 40m SSB
            Assert.Equal(9 * 3, log.ClaimedScore);
        }

        [Fact]
        public void InvalidProvinceIsNoMultiplier()
        {
            var log = new ContestLog(ItalianProvinces.Default);
            var e = log.Add(new QsoRecord(DateTime.UtcNow, F40, "40m", "CW", "IU8ABC", "5NN", "BA", "599", "XX"));
            Assert.False(e.NewMultiplier);
            Assert.Equal(0, log.Multipliers);
            Assert.Equal(0, log.ClaimedScore);
        }

        [Fact]
        public void LogIsPersistedAndReloadable()
        {
            string f = Tmp(".log");
            var log = new ContestLog(ItalianProvinces.Default) { Path = f };
            var t = new DateTime(2026, 12, 12, 15, 30, 5, DateTimeKind.Utc);
            log.Add(new QsoRecord(t, F40, "40m", "CW", "IU8ABC", "5NN", "BA", "599", "MI"));
            log.Add(new QsoRecord(t.AddMinutes(1), F40, "40m", "CW", "IK0ABC", "5NN", "BA", "589", "RM"));
            log.Add(new QsoRecord(t.AddMinutes(2), F40, "40m", "CW", "IU8ABC", "5NN", "BA", "599", "MI"));
            var back = ContestLog.Load(f, ItalianProvinces.Default);
            Assert.Equal(3, back.Entries.Count);
            Assert.Equal(log.Entries.Select(e => e.Qso), back.Entries.Select(e => e.Qso));
            Assert.True(back.Entries[2].Dupe);
            Assert.Equal(2, back.Multipliers);
            Assert.Equal(log.ClaimedScore, back.ClaimedScore);
            Assert.Equal(12, back.ClaimedScore);
            Assert.Equal(f, back.Path);
            string g = Tmp(".log");
            back.Save(g);
            Assert.Equal(log.ClaimedScore, ContestLog.Load(g, ItalianProvinces.Default).ClaimedScore);
        }

        // ---- Cabrillo ----
        [Fact]
        public void CabrilloQsoLineLayout()
        {
            var e = new QsoEntry(new QsoRecord(new DateTime(2000, 12, 10, 7, 11, 0, DateTimeKind.Utc), 3_533_000, "80m", "CW", "IK0ABC", "5NN", "BA", "599", "RM"), false, true, 3);
            string expected = "QSO:  3533 CW 2000-12-10 0711 IZ7XIB" + new string(' ', 8) + "599 BA" + new string(' ', 5) + "IK0ABC" + new string(' ', 8) + "599 RM";
            Assert.Equal(expected, CabrilloWriter.QsoLine("IZ7XIB", e));
            // lo stesso schema dell'esempio del regolamento: «QSO:  3533 CW 2000-12-10 0711 I*****        599 RM     I*****        59  MI»
            var ex = new QsoEntry(new QsoRecord(new DateTime(2000, 12, 10, 7, 11, 0, DateTimeKind.Utc), 3_533_000, "80m", "CW", "I*****", "599", "RM", "59", "MI"), false, false, 3);
            Assert.Equal("QSO:  3533 CW 2000-12-10 0711 I*****        599 RM     I*****        59  MI", CabrilloWriter.QsoLine("I*****", ex));
            var dupe = e with { Dupe = true, Points = 0 };
            Assert.StartsWith("X-QSO:", CabrilloWriter.QsoLine("IZ7XIB", dupe));
        }

        [Fact]
        public void CabrilloFileHeaderAndQsos()
        {
            var log = new ContestLog(ItalianProvinces.Default);
            var t = new DateTime(2026, 12, 12, 15, 10, 0, DateTimeKind.Utc);
            log.Add(new QsoRecord(t, 7_030_000, "40m", "CW", "IU8ABC", "5NN", "BA", "599", "MI"));
            log.Add(new QsoRecord(t.AddMinutes(1), 3_533_000, "80m", "CW", "IK0ABC", "5NN", "BA", "", "RM"));
            var h = new CabrilloHeader { Callsign = "iz7xib", Location = "J11", Name = "Fabio", Address = { "Via Roma 1", "70100 Bari" } };
            string txt = CabrilloWriter.Write(log, h);
            var lines = txt.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal("START-OF-LOG: 3.0", lines[0]);
            Assert.Equal("END-OF-LOG:", lines[^1]);
            Assert.Contains("CONTEST: ARI-40-80", lines);
            Assert.Contains("CALLSIGN: IZ7XIB", lines);
            Assert.Contains("LOCATION: J11", lines);
            Assert.Contains("CLAIMED-SCORE: 12", lines);       // 2 QSO × 3 punti × 2 moltiplicatori
            Assert.Contains("NAME: Fabio", lines);
            Assert.Contains("ADDRESS: Via Roma 1", lines);
            Assert.Contains("ADDRESS: 70100 Bari", lines);
            foreach (var k in new[] { "CREATED-BY", "CATEGORY-OPERATOR", "CATEGORY-TRANSMITTER", "CATEGORY-ASSISTED", "CATEGORY-BAND", "CATEGORY-POWER", "CATEGORY-MODE", "CATEGORY-STATION" })
                Assert.Contains(lines, l => l.StartsWith(k + ": ", StringComparison.Ordinal));
            Assert.Contains("CATEGORY-MODE: CW", lines);
            Assert.DoesNotContain(lines, l => l.StartsWith("CATEGORY-OVERLAY", StringComparison.Ordinal));     // vuoto: omesso
            var qso = lines.Where(l => l.StartsWith("QSO:", StringComparison.Ordinal)).ToList();
            Assert.Equal(2, qso.Count);
            Assert.Equal("QSO:  7030 CW 2026-12-12 1510 IZ7XIB        599 BA     IU8ABC        599 MI", qso[0]);
            Assert.Equal("QSO:  3533 CW 2026-12-12 1511 IZ7XIB        599 BA     IK0ABC        599 RM", qso[1]);     // RST ricevuto mancante: 599
        }

        // ---- simulatore ----
        [Fact]
        public void ProvinceBenchRunsOffline()
        {
            var r = ContestBench.Run(new ContestBenchOptions { Qsos = 60, Seed = 5, SnrDb = 15, Exchange = ExchangeType.RstProvince }, _db, _cty);
            Assert.Equal(60, r.Completed);
            Assert.False(r.TimedOut);
            Assert.Equal(0, r.DupesLogged);
            Assert.True(r.Multipliers > 0);
            Assert.Equal(r.ContestLog!.QsoPoints * r.Multipliers, r.ClaimedScore);
            Assert.All(r.ContestLog.Entries, e => Assert.True(ItalianCall.IsItalian(e.Qso.Call, _cty)));
        }

        [Fact]
        public void ConfigAri4080Defaults()
        {
            var c = ContestConfig.Ari4080();
            Assert.Equal("IZ7XIB", c.MyCall);
            Assert.Equal("5NN BA", c.Fill("{RST} {PROV}", "", 1));
            Assert.Equal("CQ TEST IZ7XIB", c.Fill(c.CqTemplate, "", 1));
            Assert.Equal("IU8ABC 5NN BA", c.Fill(c.ExchangeTemplate, "IU8ABC", 1));
            Assert.True(c.ItalianOnly && c.CheckDupes);
            Assert.Equal(3, c.PointsPerQso);
        }
    }
}
