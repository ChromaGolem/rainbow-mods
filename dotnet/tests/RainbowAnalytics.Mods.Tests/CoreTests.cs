using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using NUnit.Framework;

namespace RainbowAnalytics.Mods.Tests
{
    [TestFixture, NonParallelizable]
    public class CoreTests
    {
        private FakeCollector _collector;
        private FakeHost _host;

        [SetUp]
        public void SetUp()
        {
            RainbowModCore.ResetForTests();
            RainbowModCore.NoticeDelaySeconds = 0;
            _collector = new FakeCollector();
            _host = new FakeHost();
        }

        [TearDown]
        public void TearDown()
        {
            RainbowModCore.ResetForTests();
            _collector.Dispose();
            try { Directory.Delete(_host.DataFolderPath, true); } catch (Exception) { }
        }

        private RainbowModOptions Local => new RainbowModOptions { Host = _collector.Host };

        private RainbowMod RegisterA() => RainbowMod.Register(this, FakeCollector.KeyA, Local);
        private RainbowMod RegisterB() => RainbowMod.Register(FakeHost.ModB, FakeCollector.KeyB, Local);

        private List<Dictionary<string, object>> Flushed(string key, string category, int atLeast = 1)
        {
            Assert.That(Wait.Until(() => { RainbowModCore.FlushForTests(); return _collector.For(key, category).Count >= atLeast; }),
                        $"expected {atLeast} {category} event(s) for {key}; got {_collector.For(key).Count} events in all, log:\n{string.Join("\n", _host.Lines)}");
            return _collector.For(key, category);
        }

        private void Settle()
        {
            for (int i = 0; i < 5; i++) { RainbowModCore.FlushForTests(); Wait.Until(() => false, 60); }
        }

        // ─── Sessions and context ─────────────────────────────────

        [Test]
        public void RegisteringBeforeStartWaitsForTheLoaderThenSendsSessionStartWithTheModList()
        {
            var handle = RegisterA();
            Assert.That(handle.Active, Is.False, "nothing runs before the adapter starts the core");
            RainbowModCore.Start(_host);
            Assert.That(handle.Active, Is.True);
            Assert.That(handle.ModId, Is.EqualTo("test.moda"));
            Assert.That(handle.Version, Is.EqualTo("1.4.0"));

            var start = Flushed(FakeCollector.KeyA, "user").Single();
            Assert.That(start["sdk_version"], Is.EqualTo("rainbow-test 0.1.0"));
            Assert.That(start["build"], Is.EqualTo("1.4.0"));
            Assert.That(start["host_game"], Is.EqualTo("fake-game"));
            Assert.That(start["host_game_version"], Is.EqualTo("1.0.3"));
            Assert.That(start["loader"], Is.EqualTo("fakeloader"));
            Assert.That(start["loader_version"], Is.EqualTo("5.4.23"));
            Assert.That(start["mod_id"], Is.EqualTo("test.moda"));
            var mods = ((List<object>)start["mods"]).Cast<Dictionary<string, object>>().ToList();
            Assert.That(mods.Select(m => m["id"]), Is.EquivalentTo(new[] { "test.moda", "test.modb", "someone.else" }));
            Assert.That(start["modpack_hash"], Is.EqualTo(RainbowModCore.ModpackHash(new[]
            {
                new KeyValuePair<string, string>("test.moda", "1.4.0"), new KeyValuePair<string, string>("test.modb", "2.0.1"),
                new KeyValuePair<string, string>("someone.else", "0.9"),
            })));
            Assert.That(start.ContainsKey("environment"), Is.False);
            Assert.That(_collector.BadSignatures, Is.Zero, "mod keys sign with themselves");
        }

        [Test]
        public void ModpackHashMatchesTheServersTestVector()
        {
            string hash = RainbowModCore.ModpackHash(new[] { new KeyValuePair<string, string>("B", "2"), new KeyValuePair<string, string>("a", "1.0"), new KeyValuePair<string, string>("b", "2") });
            Assert.That(hash, Is.EqualTo("a754b323def5d248"));
        }

        [Test]
        public void ModsShareOneInstallIdAndOnlyTheSessionStartCarriesTheList()
        {
            RainbowModCore.Start(_host);
            RegisterA().Event("config:hard_mode", 1);
            RegisterB();
            var a = Flushed(FakeCollector.KeyA, "user").Single();
            var b = Flushed(FakeCollector.KeyB, "user").Single();
            Assert.That(a["user_id"], Is.EqualTo(b["user_id"]));
            Assert.That(b["build"], Is.EqualTo("2.0.1"));
            var design = Flushed(FakeCollector.KeyA, "design").Single();
            Assert.That(design["event_id"], Is.EqualTo("config:hard_mode"));
            Assert.That(design["value"], Is.EqualTo(1d));
            Assert.That(design.ContainsKey("mods"), Is.False);
            Assert.That(design["modpack_hash"], Is.EqualTo(a["modpack_hash"]));
        }

        [Test]
        public void ChangedModListIsSentAgainOnTheNextEvent()
        {
            RainbowModCore.Start(_host);
            var handle = RegisterA();
            Flushed(FakeCollector.KeyA, "user");
            _host.Mods.Add(new LoadedMod { Id = "late.mod", Version = "1.0" });
            RainbowModCore.ModListChanged();
            handle.Event("opened:menu");
            var design = Flushed(FakeCollector.KeyA, "design").Single();
            var ids = ((List<object>)design["mods"]).Cast<Dictionary<string, object>>().Select(m => m["id"]);
            Assert.That(ids, Does.Contain("late.mod"));
        }

        [Test]
        public void DevelopmentRunsGoToDevelopmentData()
        {
            _host.IsDevelopment = true;
            RainbowModCore.Start(_host);
            RegisterA();
            Assert.That(Flushed(FakeCollector.KeyA, "user").Single()["environment"], Is.EqualTo("development"));
        }

        [Test]
        public void ABadKeyGivesADoNothingHandleAndAWarning()
        {
            RainbowModCore.Start(_host);
            var handle = RainbowMod.Register(this, "paste-your-key-here", Local);
            Assert.That(handle.Active, Is.False);
            Assert.DoesNotThrow(() => { handle.Event("x"); handle.Error(new Exception("x")); handle.Breadcrumb("x"); });
            Assert.That(_host.Lines.Any(l => l.Contains("isn't a mod key")), Is.True);
            Assert.That(RainbowMod.For("nothing").Active, Is.False);
        }

        [Test]
        public void ForFindsTheHandleFromAnyObjectInTheModsAssembly()
        {
            RainbowModCore.Start(_host);
            var handle = RegisterA();
            Assert.That(RainbowMod.For(new CoreTests()), Is.SameAs(handle));
            Assert.That(RainbowMod.For("test.moda"), Is.SameAs(handle));
            Assert.That(RainbowMod.Register(this, FakeCollector.KeyA), Is.SameAs(handle), "registering twice returns the same handle");
        }

        [Test]
        public void ModsRegisteredThroughLoaderObjectsGetTheirOwnHandlesAndAssemblies()
        {
            RainbowModCore.Start(_host);
            // Strings come from mscorlib, like SMAPI's IModInfo comes from SMAPI: the loader's answer must win
            var b = RainbowMod.Register("test.modb", FakeCollector.KeyB, Local);
            var a = RainbowMod.Register("test.moda", FakeCollector.KeyA, Local);
            Assert.That(a, Is.Not.SameAs(b));
            Assert.That(b.ModId, Is.EqualTo("test.modb"));
            Assert.That(RainbowMod.For(new FakeModB.ModB()), Is.SameAs(b));
            Assert.That(b.Session.Owns(typeof(string).Assembly), Is.False, "never the loader's own assembly");
            RainbowModCore.ReportException(FakeGame.World.Catch(FakeModB.ModB.Boom));
            Flushed(FakeCollector.KeyB, "error");
        }

        // ─── Attribution ──────────────────────────────────────────

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ModAThrows() => throw new ArgumentException("Mod A broke");

        private static Exception Catch(Action action)
        {
            try { action(); } catch (Exception e) { return e; }
            return null;
        }

        [Test]
        public void AnExceptionGoesOnlyToTheModsWhoseCodeIsInItsStack()
        {
            RainbowModCore.Start(_host);
            RegisterA();
            RegisterB();
            // Caught by "game" code, as a loader would: only the throwing mod's frames are in each
            RainbowModCore.ReportException(FakeGame.World.Catch(ModAThrows));
            RainbowModCore.ReportException(FakeGame.World.Catch(FakeModB.ModB.Boom));
            RainbowModCore.ReportException(FakeGame.World.Catch(FakeGame.World.Crash));   // the game's own: nobody's
            var a = Flushed(FakeCollector.KeyA, "error").Single();
            var b = Flushed(FakeCollector.KeyB, "error").Single();
            Settle();
            Assert.That(_collector.For(FakeCollector.KeyA, "error"), Has.Count.EqualTo(1));
            Assert.That(_collector.For(FakeCollector.KeyB, "error"), Has.Count.EqualTo(1));
            Assert.That((string)a["message"], Does.StartWith("System.ArgumentException: Mod A broke"));
            Assert.That((string)a["message"], Does.Contain("ModAThrows"));
            Assert.That(a["severity"], Is.EqualTo("error"));
            Assert.That(((Dictionary<string, object>)a["custom_fields"])["rainbow_attributed_by"], Is.EqualTo("stack"));
            Assert.That((string)b["message"], Does.Contain("ModB broke"));
        }

        [Test]
        public void UnityStyleTextStacksAreAttributedByTypeName()
        {
            RainbowModCore.Start(_host);
            RegisterB();
            RainbowModCore.ReportLog("NullReferenceException: Object reference not set to an instance of an object",
                                     "FakeModB.ModB.Boom () [0x00000] in <8f1d2c>:0\nUnityEngine.Events.InvokableCall.Invoke () [0x00010] in <abc>:0");
            RainbowModCore.ReportLog("Something else broke", "SomeGame.Player:Update() (at ./Player.cs:12)");
            RainbowModCore.ReportLog("Logged with colon frames", "FakeModB.ModB:Boom() (at ./ModB.cs:9)");
            var errors = Flushed(FakeCollector.KeyB, "error", 2);
            Settle();
            Assert.That(_collector.For(FakeCollector.KeyB, "error"), Has.Count.EqualTo(2));
            Assert.That(errors.Select(e => (string)e["message"]), Has.None.Contains("Something else broke"));
        }

        [TestCase("   at FakeModB.ModB.Boom() in /src/ModB.cs:line 12", TestName = "DotNetTextFrames")]
        [TestCase("  at FakeModB.ModB+Inventory`1+Slot[T].Add (T item) [0x00000] in <abc>:0", TestName = "MonoNestedGenericFrames")]
        [TestCase("   at FakeModB.ModB.Inventory`1.Slot.Add[T](T item)", TestName = "DotNetNestedGenericFrames")]
        [TestCase("   at FakeModB.ModB.<>c.<Boom>b__0_0()", TestName = "DotNetLambdaFrames")]
        [TestCase("Verse.Log:Error (string)\nFakeModB.ModB:Boom () (at ModB.cs:3)", TestName = "UnityColonFrames")]
        public void TextStacksInEveryLoadersFormatAreAttributed(string stack)
        {
            RainbowModCore.Start(_host);
            RegisterB();
            RainbowModCore.ReportLog("Exception: broke", stack);
            Flushed(FakeCollector.KeyB, "error");
        }

        [Test]
        public void ShutdownLetsGoOfEverythingAndAllowsAFreshStart()
        {
            RainbowModCore.Start(_host);
            var handle = RegisterA();
            Flushed(FakeCollector.KeyA, "user");
            RainbowModCore.Shutdown();
            Assert.That(Wait.Until(() => _collector.For(FakeCollector.KeyA, "session_end").Count == 1), Is.True);
            Assert.That(RainbowModCore.Started, Is.False);
            Assert.That(handle.Active, Is.False);
            Assert.That(RainbowMod.For(this).Active, Is.False);

            RainbowModCore.Start(_host);
            Assert.That(RegisterA().Active, Is.True);
            Assert.That(Flushed(FakeCollector.KeyA, "user", 2), Has.Count.EqualTo(2));
        }

        [Test]
        public void AHarmonyPatchMakesTheGamesFramesTheModsToo()
        {
            var harmony = new Harmony("test.moda.harmony");
            harmony.Patch(AccessTools.Method(typeof(FakeGame.World), nameof(FakeGame.World.Update)),
                          postfix: new HarmonyMethod(typeof(CoreTests), nameof(UpdatePostfix)));
            try
            {
                RainbowModCore.Start(_host);
                RegisterA();
                RegisterB();
                // Mono's names for a patched method's frames, and HarmonyX's DMD wrapper name
                RainbowModCore.ReportLog("NullReferenceException: patched update", "FakeGame.World.Update_Patch1 () [0x00000] in <0>:0");
                RainbowModCore.ReportLog("NullReferenceException: dmd update",
                                         "  at (wrapper dynamic-method) FakeGame.World.DMD<FakeGame.World::Update>()\n  at FakeGame.World.Call (System.Action callback)");
                var errors = Flushed(FakeCollector.KeyA, "error", 2);
                Assert.That(errors.Select(e => ((Dictionary<string, object>)e["custom_fields"])["rainbow_attributed_by"]), Is.All.EqualTo("harmony"));
                Settle();
                Assert.That(_collector.For(FakeCollector.KeyB, "error"), Is.Empty, "Mod B doesn't patch Update");
            }
            finally { harmony.UnpatchAll("test.moda.harmony"); }
        }

        private static void UpdatePostfix(ref int __result) => __result += 1;

        [Test]
        public void ErrorsAModLogsItselfAreAttributedByItsLogSource()
        {
            RainbowModCore.Start(_host);
            RegisterB();
            RainbowModCore.ReportLog("Couldn't read config.json", null, "Mod B");
            RainbowModCore.ReportLog("Couldn't read config.json", null, "Somebody Else");
            var error = Flushed(FakeCollector.KeyB, "error").Single();
            Assert.That(((Dictionary<string, object>)error["custom_fields"])["rainbow_attributed_by"], Is.EqualTo("log_source"));
        }

        [Test]
        public void EachDistinctErrorIsSentOncePerSession()
        {
            RainbowModCore.Start(_host);
            RegisterB();
            for (int i = 0; i < 5; i++) RainbowModCore.ReportException(Catch(FakeModB.ModB.Boom));
            Flushed(FakeCollector.KeyB, "error");
            Settle();
            Assert.That(_collector.For(FakeCollector.KeyB, "error"), Has.Count.EqualTo(1));
        }

        [Test]
        public void PlayerNamesAreTakenOutOfPaths()
        {
            RainbowModCore.Start(_host);
            var handle = RegisterA();
            handle.Error(@"Couldn't open C:\Users\Jane Doe\AppData\LocalLow\Game\save.json or /home/jdoe/.config/game or /Users/jd/Library");
            string message = (string)Flushed(FakeCollector.KeyA, "error").Single()["message"];
            Assert.That(message, Does.Contain(@"C:\Users\<user>\AppData"));
            Assert.That(message, Does.Contain("/home/<user>/.config"));
            Assert.That(message, Does.Contain("/Users/<user>/Library"));
            Assert.That(message, Does.Not.Contain("Jane"));
        }

        [Test]
        public void BreadcrumbsGoWithTheModsErrors()
        {
            RainbowModCore.Start(_host);
            var handle = RegisterA();
            handle.Breadcrumb("Opened the shop");
            handle.Error(new InvalidOperationException("Shop broke"));
            var error = Flushed(FakeCollector.KeyA, "error").Single();
            var crumbs = ((List<object>)error["breadcrumbs"]).Cast<Dictionary<string, object>>();
            Assert.That(crumbs.Select(c => c["message"]), Does.Contain("Opened the shop"));
        }

        // ─── What the player allows ───────────────────────────────

        [Test]
        public void TurningCrashReportsOffSendsNothing()
        {
            _host.CurrentSettings.CrashReports = false;
            RainbowModCore.Start(_host);
            var handle = RegisterA();
            handle.Event("x");
            handle.Error("y");
            RainbowModCore.ReportException(Catch(ModAThrows));
            Settle();
            Assert.That(_collector.Events, Is.Empty);
            Assert.That(handle.Active, Is.False);
            Assert.That(_host.Notices, Is.Empty);
        }

        [Test]
        public void TurningUsageOffKeepsErrorsAndSessionsButNotTheModsEvents()
        {
            _host.CurrentSettings.UsageEvents = false;
            RainbowModCore.Start(_host);
            var handle = RegisterA();
            handle.Event("config:hard_mode");
            handle.Progression(ProgressionStatus.Start, "world1");
            handle.Error("Broke");
            Flushed(FakeCollector.KeyA, "user");
            Flushed(FakeCollector.KeyA, "error");
            Settle();
            Assert.That(_collector.For(FakeCollector.KeyA, "design"), Is.Empty);
            Assert.That(_collector.For(FakeCollector.KeyA, "progression"), Is.Empty);
        }

        [Test]
        public void TurningItOffMidGameDropsWhatWasQueued()
        {
            RainbowModCore.Start(_host);
            var handle = RegisterA();
            Flushed(FakeCollector.KeyA, "user");
            handle.Event("queued:then:off");
            _host.CurrentSettings.CrashReports = false;
            Settle();
            Assert.That(_collector.For(FakeCollector.KeyA, "design"), Is.Empty);
        }

        [Test]
        public void TheNoticeIsShownOnceNamingEveryRegisteredMod()
        {
            RainbowModCore.Start(_host);
            RegisterA();
            RegisterB();
            RainbowModCore.TickOnce(0);
            RainbowModCore.TickOnce(0);
            Assert.That(_host.Notices, Has.Count.EqualTo(1));
            Assert.That(_host.Notices[0].Text, Does.Contain("Mod A, Mod B send error reports"));
            Assert.That(_host.Notices[0].Text, Does.Contain("random install id"));

            // The next launch remembers it
            string folder = _host.DataFolderPath;
            RainbowModCore.ResetForTests();
            RainbowModCore.NoticeDelaySeconds = 0;
            _host = new FakeHost { DataFolderPath = folder };
            RainbowModCore.Start(_host);
            RegisterA();
            RainbowModCore.TickOnce(0);
            Assert.That(_host.Notices, Is.Empty);
        }

        [Test]
        public void AskModeSendsNothingUntilThePlayerSaysYes()
        {
            _host.CurrentSettings.Mode = RainbowConsentMode.Ask;
            RainbowModCore.Start(_host);
            var handle = RegisterB();
            handle.Event("not:yet");
            RainbowModCore.ReportException(Catch(FakeModB.ModB.Boom));
            RainbowModCore.ReportLog("Second error while asking", "FakeModB.ModB.Boom ()");
            Settle();
            Assert.That(_collector.Events, Is.Empty, "no session, no events, no errors before the answer");
            Assert.That(_host.Asks, Has.Count.EqualTo(1), "one question at a time");
            Assert.That(_host.Asks[0].Request.Question, Is.EqualTo("Send this error report to the author of Mod B?"));
            Assert.That(_host.Notices, Is.Empty, "ask mode shows no notice");

            _host.Asks[0].Answer(RainbowAskAnswer.Yes);
            var errors = Flushed(FakeCollector.KeyB, "error", 2);
            Assert.That(errors, Has.Count.EqualTo(2));
            Flushed(FakeCollector.KeyB, "user");
            handle.Event("still:not:usage");
            Settle();
            Assert.That(_collector.For(FakeCollector.KeyB, "design"), Is.Empty, "yes covers error reports, not usage");
        }

        [Test]
        public void AskModeNoDropsTheReportAndStopsAskingThisRun()
        {
            _host.CurrentSettings.Mode = RainbowConsentMode.Ask;
            RainbowModCore.Start(_host);
            RegisterB();
            RainbowModCore.ReportException(Catch(FakeModB.ModB.Boom));
            _host.Asks[0].Answer(RainbowAskAnswer.No);
            Settle();
            RainbowModCore.ReportLog("Another", "FakeModB.ModB.Boom ()");
            Settle();
            Assert.That(_collector.Events, Is.Empty);
            Assert.That(_host.Asks, Has.Count.EqualTo(1));
        }

        [Test]
        public void AskModeAlwaysIsRememberedAndAllowsUsage()
        {
            _host.CurrentSettings.Mode = RainbowConsentMode.Ask;
            RainbowModCore.Start(_host);
            var handle = RegisterB();
            RainbowModCore.ReportException(Catch(FakeModB.ModB.Boom));
            _host.Asks[0].Answer(RainbowAskAnswer.Always);
            Flushed(FakeCollector.KeyB, "error");
            handle.Event("now:allowed");
            Flushed(FakeCollector.KeyB, "design");

            string folder = _host.DataFolderPath;
            RainbowModCore.ResetForTests();
            _host = new FakeHost { DataFolderPath = folder };
            _host.CurrentSettings.Mode = RainbowConsentMode.Ask;
            RainbowModCore.Start(_host);
            RegisterB();
            Assert.That(RainbowModCore.Allowed(usage: true), Is.True);
        }

        // ─── Network ──────────────────────────────────────────────

        [Test]
        public void ARateLimitedAnswerPausesSendingWithoutResending()
        {
            RainbowModCore.Start(_host);
            var handle = RegisterA();
            _collector.RateLimit = true;
            Wait.Until(() => { RainbowModCore.FlushForTests(); return _collector.Posts >= 1; });
            int posts = _collector.Posts;
            handle.Event("after:limit");
            Settle();
            Assert.That(_collector.Posts, Is.EqualTo(posts), "paused until Retry-After");
            Assert.That(handle.Session.Paused, Is.True);
        }

        [Test]
        public void QuitSendsSessionEnd()
        {
            RainbowModCore.Start(_host);
            RegisterA();
            Flushed(FakeCollector.KeyA, "user");
            RainbowModCore.Quit();
            Assert.That(Wait.Until(() => _collector.For(FakeCollector.KeyA, "session_end").Count == 1), Is.True);
            Assert.DoesNotThrow(RainbowModCore.Quit);
        }
    }
}
