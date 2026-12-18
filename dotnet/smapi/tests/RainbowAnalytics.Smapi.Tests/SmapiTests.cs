using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using NUnit.Framework;
using RainbowAnalytics.Mods;
using RainbowAnalytics.Smapi;
using StardewModdingAPI;

namespace RainbowAnalytics.Smapi.Tests
{
    public class SmapiTests
    {
        [Test]
        public void ReadsDeveloperModeFromSmapisCommentedConfig()
        {
            const string config = "{\n  // \"DeveloperMode\": true, means verbose logs\n  \"DeveloperMode\": false,\n  \"CheckForUpdates\": true\n}";
            Assert.That(SmapiHost.JsonBool(config, "DeveloperMode"), Is.False);
            Assert.That(SmapiHost.JsonBool("{ \"DeveloperMode\" : true }", "DeveloperMode"), Is.True);
            Assert.That(SmapiHost.JsonBool("{ \"Other\": true }", "DeveloperMode"), Is.Null);
        }

        [Test]
        public void UserConfigWinsOverSmapisDefault()
        {
            string folder = Path.Combine(Path.GetTempPath(), "rainbow-smapi-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                File.WriteAllText(Path.Combine(folder, "config.json"), "{ \"DeveloperMode\": false }");
                Assert.That(SmapiHost.SmapiDeveloperMode(folder), Is.False);
                File.WriteAllText(Path.Combine(folder, "config.user.json"), "{ \"DeveloperMode\": true }");
                Assert.That(SmapiHost.SmapiDeveloperMode(folder), Is.True);
                Assert.That(SmapiHost.SmapiDeveloperMode(Path.Combine(folder, "missing")), Is.False);
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [Test]
        public void SplitsSmapisErrorTextIntoMessageAndStack()
        {
            string logged = "This mod failed in the GameLoop.UpdateTicked event. Technical details: \nSystem.NullReferenceException: Object reference not set to an instance of an object.\n   at BetterKegs.ModEntry.OnTick(Object sender, UpdateTickedEventArgs e) in C:\\src\\ModEntry.cs:line 40\n   at StardewModdingAPI.Framework.Events.ManagedEvent`1.Raise(TEventArgs args)";
            MonitorPatch.SplitStack(logged, out string text, out string stack);
            Assert.That(text, Does.StartWith("This mod failed").And.EndWith("instance of an object."));
            Assert.That(stack, Does.StartWith("   at BetterKegs.ModEntry.OnTick"));

            MonitorPatch.SplitStack("Couldn't read config.json", out text, out stack);
            Assert.That(text, Is.EqualTo("Couldn't read config.json"));
            Assert.That(stack, Is.Null);
        }

        [Test]
        public void ProgressionStatusAcceptsWhatModdersWrite()
        {
            Assert.That(RainbowApi.ParseStatus("start"), Is.EqualTo(ProgressionStatus.Start));
            Assert.That(RainbowApi.ParseStatus(" Failed "), Is.EqualTo(ProgressionStatus.Fail));
            Assert.That(RainbowApi.ParseStatus("complete"), Is.EqualTo(ProgressionStatus.Complete));
            Assert.That(RainbowApi.ParseStatus(null), Is.EqualTo(ProgressionStatus.Complete));
        }

        [Test]
        public void AskNamesEveryModTheReportGoesTo()
        {
            Assert.That(StardewUi.ModNames(new RainbowAskRequest { ModNames = new List<string> { "Better Kegs", "More Fish" } }), Is.EqualTo("Better Kegs, More Fish"));
            Assert.That(StardewUi.ModNames(null), Is.EqualTo("A mod"));
        }

        [Test]
        public void ApiMatchesTheInterfaceModsCopy()
        {
            // SMAPI proxies RainbowApi to the IRainbowAnalyticsApi each mod copies (api/IRainbowAnalyticsApi.cs)
            // by member name and signature, so every member of that file must exist here.
            string source = File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "IRainbowAnalyticsApi.cs"));
            foreach (string member in new[] { "bool Register(string modKey)", "bool Active", "void Event(string eventId)", "void Event(string eventId, double value)",
                "void Error(Exception exception)", "void Error(string message)", "void Breadcrumb(string text)", "void SetDimension(int slot, string value)" })
                Assert.That(source, Does.Contain(member));
            Type api = typeof(RainbowApi);
            Assert.That(api.GetMethod("Register", new[] { typeof(string) })?.ReturnType, Is.EqualTo(typeof(bool)));
            Assert.That(api.GetProperty("Active")?.PropertyType, Is.EqualTo(typeof(bool)));
            Assert.That(api.GetMethod("Event", new[] { typeof(string) }), Is.Not.Null);
            Assert.That(api.GetMethod("Event", new[] { typeof(string), typeof(double) }), Is.Not.Null);
            Assert.That(api.GetMethod("Error", new[] { typeof(Exception) }), Is.Not.Null);
            Assert.That(api.GetMethod("Error", new[] { typeof(string) }), Is.Not.Null);
            Assert.That(api.GetMethod("Breadcrumb", new[] { typeof(string) }), Is.Not.Null);
            Assert.That(api.GetMethod("Progression", new[] { typeof(string), typeof(string), typeof(string), typeof(string), typeof(int) }), Is.Not.Null);
            Assert.That(api.GetMethod("SetDimension", new[] { typeof(int), typeof(string) }), Is.Not.Null);
        }

        [Test]
        public void SeesErrorLinesInTheRealSmapiLogWithTheWritersModId()
        {
            var seen = new List<(string text, string stack, string source)>();
            MonitorPatch.Sink = (text, stack, source) => seen.Add((text, stack, source));
            var harmony = new Harmony("rainbow.tests." + Guid.NewGuid().ToString("N"));
            try
            {
                Assert.That(MonitorPatch.Apply(harmony, RealMonitor(null, "Tests")), Is.True, "SMAPI's Monitor.Log is where the patch expects it");

                IMonitor kegs = RealMonitor("YourName.BetterKegs", "Better Kegs");
                kegs.Log("Loaded 3 kegs", LogLevel.Info);
                kegs.Log("Couldn't update kegs: System.InvalidOperationException: boom\n   at BetterKegs.ModEntry.UpdateKegs() in ModEntry.cs:line 9", LogLevel.Error);
                kegs.LogOnce("Content pack has no Data/Shops entry", LogLevel.Error);
                RealMonitor(MonitorPatch.OwnId, "Rainbow Analytics").Log("our own line", LogLevel.Error);

                Assert.That(seen.Count, Is.EqualTo(2), string.Join(" | ", seen));
                Assert.That(seen[0].source, Is.EqualTo("YourName.BetterKegs"));
                Assert.That(seen[0].text, Is.EqualTo("Couldn't update kegs: System.InvalidOperationException: boom"));
                Assert.That(seen[0].stack, Does.Contain("BetterKegs.ModEntry.UpdateKegs"));
                Assert.That(seen[1].text, Is.EqualTo("Content pack has no Data/Shops entry"));
            }
            finally
            {
                harmony.UnpatchAll(harmony.Id);
                MonitorPatch.Sink = (text, stack, source) => RainbowModCore.ReportLog(text, stack, source);
            }
        }

        /// <summary>SMAPI's own internal Monitor, as SMAPI builds one per mod, writing to a temp log.</summary>
        private static IMonitor RealMonitor(string modId, string source)
        {
            Assembly smapi = typeof(IMonitor).Assembly;
            Type monitorType = smapi.GetType("StardewModdingAPI.Framework.Monitor", true);
            Type logFileType = smapi.GetType("StardewModdingAPI.Framework.Logging.LogFileManager", true);
            ConstructorInfo ctor = monitorType.GetConstructors()[0];
            Type writerType = ctor.GetParameters()[3].ParameterType;
            object logFile = Activator.CreateInstance(logFileType, Path.Combine(Path.GetTempPath(), "rainbow-smapi-test.txt"));
            object writer = WriterFor(writerType);
            var monitor = (IMonitor)ctor.Invoke(new object[] { modId, source, logFile, writer, (Func<int?>)(() => null) });
            monitorType.GetProperty("WriteToConsole", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.SetValue(monitor, false);
            return monitor;
        }

        private static object WriterFor(Type writerInterface)
        {
            Type[] types;
            try { types = writerInterface.Assembly.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = e.Types; } // the game's own types aren't here
            foreach (Type type in types)
                if (type != null && !type.IsAbstract && !type.IsInterface && writerInterface.IsAssignableFrom(type))
                    return RuntimeHelpers.GetUninitializedObject(type); // never used: console output is off
            throw new InvalidOperationException("No IConsoleWriter in SMAPI");
        }
    }
}
