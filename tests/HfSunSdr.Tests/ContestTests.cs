// SPDX-License-Identifier: GPL-3.0-or-later
// Assistente di «run» per i contest: Copyright (C) 2026 IZ7XIB
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HfSunSdr.Contest;
using HfSunSdr.Morse;
using Xunit;
namespace HfSunSdr.Tests
{
    public class ContestTests : IDisposable
    {
        private readonly string _scp = Path.Combine(Path.GetTempPath(), "sunkey-test-contest-" + Guid.NewGuid().ToString("N") + ".scp");
        private readonly CallDatabase _db;
        private readonly CtyDat _cty = CtyDat.Load();

        public ContestTests()
        {
            File.WriteAllLines(_scp, new[] { "IU8ABC", "IK0ABC", "DL1XYZ", "EA4ZZ", "OK7NV", "W1AW" });
            _db = CallDatabase.Load(_scp)!;
        }

        public void Dispose() { try { File.Delete(_scp); } catch { } }

        private RunAssistant New(ExchangeType ex = ExchangeType.RstSerial) => new(new ContestConfig { Exchange = ex }, _db, _cty);

        // ---- scambio ----
        [Fact]
        public void CutNumbers()
        {
            Assert.Equal("599", ExchangeParser.DecutNumber("5NN"));
            Assert.Equal("019", ExchangeParser.DecutNumber("T1N"));
            Assert.Equal("001", ExchangeParser.DecutNumber("TT1"));
            Assert.Equal("100", ExchangeParser.DecutNumber("1TT"));
            Assert.Null(ExchangeParser.DecutNumber("AN"));      // senza cifre non è un numero
            Assert.Null(ExchangeParser.DecutNumber("IU8ABC"));
        }

        [Theory]
        [InlineData("5NN 012", "599", "012")]
        [InlineData("R 5NN T12", "599", "012")]
        [InlineData("TU 599 1NN", "599", "199")]
        [InlineData("5NN TT9", "599", "009")]
        [InlineData("012", null, "012")]
        public void ParsesRstSerial(string text, string? rst, string number)
        {
            var p = ExchangeParser.Parse(text, ExchangeType.RstSerial);
            Assert.True(p.Complete);
            Assert.Equal(rst, p.Rst);
            Assert.Equal(number, p.Number);
        }

        [Fact]
        public void ParsesZones()
        {
            var cq = ExchangeParser.Parse("5NN 15", ExchangeType.RstCqZone);
            Assert.True(cq.Complete); Assert.Equal(15, cq.NumberValue);
            Assert.False(ExchangeParser.Parse("5NN 45", ExchangeType.RstCqZone).Complete);      // zona CQ 1-40
            var itu = ExchangeParser.Parse("5NN 45", ExchangeType.RstItuZone);
            Assert.True(itu.Complete); Assert.Equal(45, itu.NumberValue);
            Assert.False(ExchangeParser.Parse("5NN 95", ExchangeType.RstItuZone).Complete);     // zona ITU 1-90
            var onlyRst = ExchangeParser.Parse("5NN", ExchangeType.RstItuZone);
            Assert.Equal(new[] { "ZONE" }, onlyRst.Missing);
        }

        [Fact]
        public void ParsesNameNumber()
        {
            var p = ExchangeParser.Parse("BOB 123", ExchangeType.NameNumber);
            Assert.True(p.Complete); Assert.Equal("BOB", p.Name); Assert.Equal("123", p.Number);
            var q = ExchangeParser.Parse("TU ANN T1", ExchangeType.NameNumber);
            Assert.Equal("ANN", q.Name); Assert.Equal("01", q.Number);
            Assert.Equal(new[] { "NR" }, ExchangeParser.Parse("BOB", ExchangeType.NameNumber).Missing);
            Assert.Equal(new[] { "NAME" }, ExchangeParser.Parse("123", ExchangeType.NameNumber).Missing);
        }

        [Fact]
        public void MergesOvers()
        {
            var a = ExchangeParser.Parse("5NN", ExchangeType.RstSerial);
            var b = ExchangeParser.Parse("T12 T12", ExchangeType.RstSerial);
            var m = ExchangeParser.Merge(b, new[] { a }, ExchangeType.RstSerial);
            Assert.True(m.Complete); Assert.Equal("599", m.Rst); Assert.Equal("012", m.Number);
        }

        // ---- scelta del chiamante ----
        [Fact]
        public void ChooserUsesScpAndRepetition()
        {
            var ch = new CallerChooser(_db, _cty) { MyCall = "IZ0JNY" };
            var known = ch.Choose("IU8ABC").Best!;
            Assert.Equal("IU8ABC", known.Call);
            Assert.True(known.Confidence >= 0.6);
            Assert.True(ch.Choose("IU8ABC IU8ABC").Best!.Confidence > known.Confidence);
            var unknown = ch.Choose("DL9ZZZ").Best!;
            Assert.True(unknown.Confidence < 0.6);
            Assert.True(ch.Choose("DL9ZZZ DL9ZZZ DL9ZZZ DL9ZZZ").Best!.Confidence >= 0.6);
        }

        [Fact]
        public void ChooserCorrectsOneElementError()
        {
            var ch = new CallerChooser(_db, _cty);
            var best = ch.Choose("IA4ZZ").Best!;          // E decodificata come I
            Assert.Equal("EA4ZZ", best.Call);
            Assert.True(best.Corrected);
            Assert.True(best.Confidence < ch.Choose("EA4ZZ").Best!.Confidence);
        }

        [Fact]
        public void ChooserFragmentsAndGarbage()
        {
            var ch = new CallerChooser(_db, _cty);
            var frag = ch.Choose("CQ IU8");
            Assert.Null(frag.Best); Assert.Equal("IU8", frag.Fragment);
            Assert.Null(ch.Choose("XYZ QRM").Best);
            Assert.Null(ch.Choose("5NN 012").Best);
        }

        [Fact]
        public void ChooserFlagsMultipleCallers()
        {
            var ch = new CallerChooser(_db, _cty);
            var c = ch.Choose("IU8ABC DL1XYZ");
            Assert.True(c.Ambiguous);
            Assert.Equal(2, c.All.Count);
            Assert.True(c.Best!.Confidence < 0.6);        // alla pari: non abbastanza sicuro
        }

        // ---- macchina a stati ----
        private static void Quiet(RunAssistant a, double from, double to)
        {
            for (double t = from; t <= to; t += 0.25) a.Tick(t);
        }

        /// <summary>Porta l'assistente a Listening dopo un CQ e dà il testo del chiamante: ritorna il tempo.</summary>
        private static double CallAndEvaluate(RunAssistant a, string heard)
        {
            a.Start(0);
            a.Confirm(0, 3);
            a.OnDecoded(heard, 5);
            Quiet(a, 5, 8);
            return 8;
        }

        [Fact]
        public void FullQso()
        {
            var a = New();
            var logged = new List<LoggedQso>();
            a.QsoLogged += logged.Add;
            a.Start(0);
            Assert.Equal(RunState.Cq, a.State);
            Assert.Equal(ProposalKind.Cq, a.Pending!.Kind);
            Assert.Equal("CQ TEST IZ0JNY", a.Pending.Text);
            Quiet(a, 0, 30);
            Assert.Equal(RunState.Cq, a.State);          // senza conferma non si muove
            Assert.True(a.Confirm(30, 3));
            Assert.Equal(RunState.Listening, a.State);
            a.OnDecoded("IU8ABC IU8ABC", 36);
            Quiet(a, 36, 39);
            Assert.Equal(RunState.ProposedCaller, a.State);
            Assert.Equal(ProposalKind.Exchange, a.Pending!.Kind);
            Assert.Equal("IU8ABC 5NN 001", a.Pending.Text);
            Assert.True(a.Pending.Confidence >= 0.6);
            Assert.True(a.Confirm(39, 2.5));
            Assert.Equal(RunState.SendingExchange, a.State);
            a.Tick(40);
            Assert.Equal(RunState.SendingExchange, a.State);
            a.Tick(42);
            Assert.Equal(RunState.AwaitingExchange, a.State);
            a.OnDecoded("R 5NN T12", 45);
            Quiet(a, 45, 48);
            Assert.Equal(RunState.Tu, a.State);
            Assert.Equal(ProposalKind.Tu, a.Pending!.Kind);
            Assert.True(a.Confirm(48, 0.5));
            Assert.Equal(RunState.Logged, a.State);
            var q = Assert.Single(logged);
            Assert.Equal("IU8ABC", q.Call);
            Assert.Equal("012", q.Received.Number);
            Assert.Equal(1, q.SentSerial);
            Assert.Equal(2, a.NextSerial);
            a.Tick(49);
            Assert.Equal(RunState.Listening, a.State);
        }

        [Fact]
        public void NoAnswerGoesBackToCq()
        {
            var a = New();
            a.Start(0); a.Confirm(0, 3);
            Quiet(a, 3, 5);
            Assert.Equal(RunState.Listening, a.State);
            Quiet(a, 5, 10);
            Assert.Equal(RunState.Cq, a.State);
            Assert.Equal(ProposalKind.Cq, a.Pending!.Kind);
            Assert.Equal(1, a.NoAnswers);
        }

        [Theory]
        [InlineData("CQ IU8", "IU8?")]            // frammento
        [InlineData("DL9ZZZ", "DL9ZZZ?")]         // nominativo valido ma sconosciuto, visto una volta
        [InlineData("XYZ", "AGN?")]               // niente di riconoscibile
        public void LowConfidenceAsksForHelp(string heard, string query)
        {
            var a = New();
            CallAndEvaluate(a, heard);
            Assert.Equal(RunState.Listening, a.State);
            Assert.Equal(ProposalKind.Query, a.Pending!.Kind);
            Assert.Equal(query, a.Pending.Text);
        }

        [Fact]
        public void QueryRepeatedCallBuildsConfidence()
        {
            var a = New();
            double t = CallAndEvaluate(a, "DL9ZZZ");
            Assert.Equal(ProposalKind.Query, a.Pending!.Kind);
            a.Confirm(t, 1.5);
            for (int i = 0; i < 3; i++)
            {
                a.OnDecoded("DL9ZZZ DL9ZZZ", t + 4);
                Quiet(a, t + 4, t + 8);
                if (a.Pending!.Kind == ProposalKind.Exchange) break;
                a.Confirm(t + 8, 1.5);
                t += 8;
            }
            Assert.Equal(ProposalKind.Exchange, a.Pending!.Kind);
            Assert.Equal("DL9ZZZ", a.Pending.Call);
        }

        [Fact]
        public void TooManyQueriesAbortsToCq()
        {
            var a = New();
            int aborted = 0;
            a.QsoAborted += _ => aborted++;
            double t = CallAndEvaluate(a, "XYZ");
            for (int i = 0; i < 6 && a.Pending!.Kind == ProposalKind.Query; i++)
            {
                a.Confirm(t, 1);
                a.OnDecoded("XYZ", t + 3);
                Quiet(a, t + 3, t + 6);
                t += 6;
            }
            Assert.Equal(ProposalKind.Cq, a.Pending!.Kind);
            Assert.Equal(1, aborted);
        }

        private static RunAssistant ToAwaiting(RunAssistant a)
        {
            CallAndEvaluate(a, "IU8ABC IU8ABC");
            a.Confirm(8, 2);
            a.Tick(10.5);
            Assert.Equal(RunState.AwaitingExchange, a.State);
            return a;
        }

        [Fact]
        public void MissingNumberAsksNrThenCompletes()
        {
            var a = ToAwaiting(New());
            a.OnDecoded("5NN", 12);
            Quiet(a, 12, 15);
            Assert.Equal(ProposalKind.Query, a.Pending!.Kind);
            Assert.Equal("NR?", a.Pending.Text);
            a.Confirm(15, 1);
            a.OnDecoded("T12", 18);
            Quiet(a, 18, 21);
            Assert.Equal(ProposalKind.Tu, a.Pending!.Kind);
        }

        [Fact]
        public void UnreadableExchangeAsksAgn()
        {
            var a = ToAwaiting(New());
            a.OnDecoded("QRM XQ", 12);
            Quiet(a, 12, 15);
            Assert.Equal("AGN?", a.Pending!.Text);
        }

        [Fact]
        public void NoExchangeAtAllAsksAgnAfterTimeout()
        {
            var a = ToAwaiting(New());
            Quiet(a, 10.5, 17);
            Assert.Equal(ProposalKind.Query, a.Pending!.Kind);
            Assert.Equal("AGN?", a.Pending.Text);
        }

        [Fact]
        public void PartnerAsksAgnResendsOurExchange()
        {
            var a = ToAwaiting(New());
            a.OnDecoded("AGN?", 12);
            Quiet(a, 12, 15);
            Assert.Equal(ProposalKind.Repeat, a.Pending!.Kind);
            Assert.Equal("5NN 001", a.Pending.Text);
        }

        [Fact]
        public void CallerCorrectsHisCall()
        {
            var a = ToAwaiting(New());
            a.OnDecoded("NO IK0ABC IK0ABC", 12);
            Quiet(a, 12, 15);
            Assert.Equal(RunState.ProposedCaller, a.State);
            Assert.Equal(ProposalKind.Exchange, a.Pending!.Kind);
            Assert.Equal("IK0ABC 5NN 001", a.Pending.Text);
            Assert.Equal(1, a.CallCorrections);
        }

        [Fact]
        public void CorrectedCallWithExchangeIsLogged()
        {
            var a = ToAwaiting(New());
            LoggedQso? q = null;
            a.QsoLogged += x => q = x;
            a.OnDecoded("IK0ABC 5NN 077", 12);
            Quiet(a, 12, 15);
            Assert.Equal(ProposalKind.Tu, a.Pending!.Kind);
            a.Confirm(15);
            Assert.Equal("IK0ABC", q!.Call);
            Assert.Equal("077", q.Received.Number);
        }

        [Fact]
        public void CancelDropsProposalAndQso()
        {
            var a = ToAwaiting(New());
            a.OnDecoded("AGN?", 12);
            Quiet(a, 12, 15);
            Assert.NotNull(a.Pending);
            a.Cancel(15);
            Assert.Null(a.Pending);
            Assert.Equal(RunState.Idle, a.State);
            Assert.False(a.Confirm(16));
            Assert.Equal(1, a.Aborted);
            a.Start(20);
            Assert.Equal(ProposalKind.Cq, a.Pending!.Kind);
        }

        [Fact]
        public void EditedProposalIsConfirmedWithoutChangingFlow()
        {
            var a = New();
            CallAndEvaluate(a, "IU8ABC IU8ABC");
            Assert.True(a.Confirm(8, 2, "IU8ABC 5NN 001 001"));
            Assert.Equal(RunState.SendingExchange, a.State);
        }

        [Fact]
        public void ZoneExchangeTemplate()
        {
            var a = new RunAssistant(new ContestConfig { Exchange = ExchangeType.RstCqZone, MyZone = 15 }, _db, _cty);
            CallAndEvaluate(a, "IU8ABC IU8ABC");
            Assert.Equal("IU8ABC 5NN 15", a.Pending!.Text);
        }

        // ---- niente trasmissione ----
        [Fact]
        public void ProposalsOnlyUntilConfirmed()
        {
            var a = New();
            var proposals = new List<Proposal>();
            a.Proposed += proposals.Add;
            a.Start(0);
            a.OnDecoded("IU8ABC IU8ABC", 1);
            Quiet(a, 0, 100);
            Assert.Equal(RunState.Cq, a.State);
            Assert.Single(proposals);
            Assert.Empty(a.Log);
        }

        [Fact]
        public void AssistantHasNoTransmitApi()
        {
            var asm = typeof(RunAssistant).Assembly;
            var types = asm.GetTypes().Where(t => t.Namespace == "HfSunSdr.Contest").ToList();
            Assert.NotEmpty(types);
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            static IEnumerable<Type> Used(Type t, BindingFlags f)
            {
                foreach (var fi in t.GetFields(f)) yield return fi.FieldType;
                foreach (var pi in t.GetProperties(f)) yield return pi.PropertyType;
                foreach (var ei in t.GetEvents(f)) yield return ei.EventHandlerType!;
                foreach (var m in t.GetMethods(f).Cast<MethodBase>().Concat(t.GetConstructors(f)))
                {
                    foreach (var p in m.GetParameters()) yield return p.ParameterType;
                    if (m is MethodInfo mi) yield return mi.ReturnType;
                }
            }
            foreach (var t in types)
                foreach (var u in Used(t, all))
                {
                    var names = new[] { u }.Concat(u.IsGenericType ? u.GetGenericArguments() : Array.Empty<Type>());
                    foreach (var n in names)
                        Assert.False(n.Namespace is "HfSunSdr.Rig" or "HfSunSdr.Tci" or "HfSunSdr.Flex" || n.Name.Contains("IRadio") || (n.Namespace?.StartsWith("System.Net") ?? false),
                            $"{t.Name} usa {n.FullName}");
                }
            foreach (var t in types)
                Assert.DoesNotContain(t.GetMethods(all), m => m.Name.Contains("SendCw", StringComparison.OrdinalIgnoreCase) || m.Name.StartsWith("Transmit", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void ContestSourcesNeverReferenceRadioOrNetwork()
        {
            string? dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "HF-Sun-SDR.sln"))) dir = Path.GetDirectoryName(dir);
            if (dir == null) return;       // fuori dal repository: resta il controllo sui tipi
            var files = Directory.GetFiles(Path.Combine(dir, "src", "HfSunSdr.Core", "Contest"), "*.cs");
            Assert.NotEmpty(files);
            foreach (var f in files)
            {
                string src = File.ReadAllText(f);
                foreach (var bad in new[] { "IRadio", "SendCw", "TciClient", "FlexClient", "System.Net", "HfSunSdr.Rig", "HfSunSdr.Tci", "HfSunSdr.Flex" })
                    Assert.False(src.Contains(bad, StringComparison.Ordinal), $"{Path.GetFileName(f)} contiene {bad}");
            }
        }

        // ---- simulatore ----
        [Fact]
        public void FastBenchCompletesQsosOffline()
        {
            var r = ContestBench.Run(new ContestBenchOptions { Qsos = 60, Seed = 7, SnrDb = 15 }, _db, _cty);
            Assert.Equal(60, r.Completed);
            Assert.False(r.TimedOut);
            Assert.True(r.SecondsPerQso > 0);
        }
    }
}
