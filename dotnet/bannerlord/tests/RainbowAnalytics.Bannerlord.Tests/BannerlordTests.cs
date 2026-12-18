using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NUnit.Framework;
using RainbowAnalytics.Bannerlord;
using RainbowAnalytics.Mods;

namespace RainbowAnalytics.Bannerlord.Tests
{
    /// <summary>Stands in for TaleWorlds.DotNet.Managed: an engine entry point an exception escapes through.</summary>
    public static class FakeEngine
    {
        public static int Ticks;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ApplicationTick(float dt)
        {
            Ticks++;
            if (dt < 0) throw new InvalidOperationException("boom from a mod");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void TickComponentsOuter(float dt) => TickComponentsInner(dt);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void TickComponentsInner(float dt)
        {
            if (dt < 0) throw new ArgumentException("nested");
        }
    }

    public class BannerlordTests
    {
        private static string ModuleFolder => Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "../../../../RainbowAnalytics"));
        private static string Library => Path.GetFullPath(Path.Combine(ModuleFolder, "../.."));
        private string _temp;

        [SetUp]
        public void SetUp() => _temp = Path.Combine(Path.GetTempPath(), "rainbow-bl-" + Guid.NewGuid().ToString("N"));

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_temp)) Directory.Delete(_temp, true);
        }

        [Test]
        public void SettingsStartOnWithANoticeAndWriteAFilePlayersCanRead()
        {
            var settings = new BannerlordSettings(_temp);
            var core = settings.Core;
            Assert.That(core.CrashReports, Is.True);
            Assert.That(core.UsageEvents, Is.True);
            Assert.That(core.Mode, Is.EqualTo(RainbowConsentMode.Notice));
            Assert.That(settings.Development, Is.False);
            string text = File.ReadAllText(settings.Path);
            Assert.That(text, Does.Contain("SendCrashReports=true"));
            Assert.That(text, Does.Contain("rainbow.off"));
        }

        [Test]
        public void TurningItOffIsWrittenAndReadBack()
        {
            var settings = new BannerlordSettings(_temp);
            settings.Set("SendCrashReports", false);
            settings.Set("AskBeforeSending", true);
            var again = new BannerlordSettings(_temp);
            Assert.That(again.Core.CrashReports, Is.False);
            Assert.That(again.Core.Mode, Is.EqualTo(RainbowConsentMode.Ask));
            Assert.Throws<ArgumentException>(() => again.Set("Nope", true));
        }

        [Test]
        public void ATypoNeverTurnsReportingOn()
        {
            var settings = new BannerlordSettings(_temp);
            settings.Apply("SendCrashReports = false\nAskBeforeSending=maybe\n; DevelopmentData=true\nsendusageevents=OFF");
            var core = settings.Core;
            Assert.That(core.CrashReports, Is.False);
            Assert.That(core.UsageEvents, Is.False, "keys are case-insensitive");
            Assert.That(core.Mode, Is.EqualTo(RainbowConsentMode.Notice), "a bad value keeps the default");
            Assert.That(settings.Development, Is.False, "comments are ignored");
        }

        [Test]
        public void ModuleVersionsLoseTheirVAndTrailingChangeSet()
        {
            Assert.That(ModuleIndex.CleanVersion("v1.2.3.0"), Is.EqualTo("1.2.3"));
            Assert.That(ModuleIndex.CleanVersion("v1.2.12.77991"), Is.EqualTo("1.2.12.77991"));
            Assert.That(ModuleIndex.CleanVersion("e1.8.0"), Is.EqualTo("e1.8.0"));
            Assert.That(ModuleIndex.CleanVersion(null), Is.EqualTo(""));
        }

        [Test]
        public void AModuleOwnsTheAssembliesInItsFolderButOfficialModulesOwnNone()
        {
            var nunit = typeof(Assert).Assembly;
            string folder = Path.GetDirectoryName(nunit.Location);
            var modules = new[]
            {
                new ModuleEntry { Id = "Native", Name = "Native", Version = "v1.2.12.0", FolderPath = folder, IsOfficial = true },
                new ModuleEntry { Id = "BetterSieges", Name = "Better Sieges", Version = "v2.1.0.0", FolderPath = folder },
                new ModuleEntry { Id = "Elsewhere", Name = "Elsewhere", Version = "v1.0.0.0", FolderPath = Path.Combine(_temp, "Elsewhere"), DllNames = { Path.GetFileName(nunit.Location) } },
            };
            var mods = ModuleIndex.Build(modules, new[] { nunit });
            Assert.That(mods.Select(m => m.Id), Is.EqualTo(new[] { "Native", "BetterSieges", "Elsewhere" }));
            Assert.That(mods[0].Assemblies, Is.Empty);
            Assert.That(mods[1].Assemblies, Is.EqualTo(new[] { nunit }));
            Assert.That(mods[1].Version, Is.EqualTo("2.1.0"));
            Assert.That(mods[2].Assemblies, Is.Empty, "a DLLName in another module's folder isn't this module's");
            Assert.That(ModuleIndex.Find(mods, new object()), Is.Null, "an object from no module's code");
            Assert.That(ModuleIndex.Find(mods, nunit)?.Id, Is.EqualTo("BetterSieges"));
            Assert.That(ModuleIndex.Find(mods, "bettersieges")?.Id, Is.EqualTo("BetterSieges"));
        }

        [Test]
        public void ACrashIsSeenOnceAndStillCrashes()
        {
            var seen = new List<Exception>();
            CrashHooks.OnException = seen.Add;
            var targets = CrashHooks.FindEntryPoints(new[]
            {
                new[] { typeof(FakeEngine).FullName + ", " + typeof(FakeEngine).Assembly.GetName().Name, "ApplicationTick" },
                new[] { typeof(FakeEngine).FullName + ", " + typeof(FakeEngine).Assembly.GetName().Name, "TickComponents*" },
                new[] { "TaleWorlds.Missing, TaleWorlds.Missing", "Tick" },
            });
            Assert.That(targets.Select(t => t.Name), Is.EquivalentTo(new[] { "ApplicationTick", "TickComponentsOuter", "TickComponentsInner" }));
            // Harmony must be loaded for the hooks to find it, as Bannerlord.Harmony loads it before us
            _ = typeof(HarmonyLib.Harmony).Assembly;
            Assert.That(CrashHooks.Install(targets, Assert.Fail), Is.EqualTo(3));
            try
            {
                FakeEngine.ApplicationTick(1);
                Assert.That(seen, Is.Empty, "no exception, nothing reported");
                var thrown = Assert.Throws<InvalidOperationException>(() => FakeEngine.ApplicationTick(-1));
                Assert.That(seen, Is.EqualTo(new Exception[] { thrown }), "the same exception, passed on unchanged");
                Assert.Throws<ArgumentException>(() => FakeEngine.TickComponentsOuter(-1));
                Assert.That(seen.Count, Is.EqualTo(2), "an exception passing two watched frames is reported once");
            }
            finally
            {
                new HarmonyLib.Harmony(CrashHooks.HarmonyId).UnpatchAll(CrashHooks.HarmonyId);
                CrashHooks.OnException = null;
            }
        }

        [Test]
        public void TheEngineEntryPointNamesAreReal()
        {
            // The names CrashHooks patches, checked against the game's reference assemblies (tests/run.sh passes their folder)
            string refs = Environment.GetEnvironmentVariable("BANNERLORD_REFS");
            if (string.IsNullOrEmpty(refs)) Assert.Ignore("BANNERLORD_REFS not set");
            foreach (var entry in CrashHooks.EntryPoints)
            {
                string[] type = entry[0].Split(',');
                string file = Path.Combine(refs, type[1].Trim() + ".dll");
                Assert.That(File.Exists(file), file);
                string name = entry[1].TrimEnd('*');
                Assert.That(MethodNames(file, type[0].Trim()).Any(m => entry[1].EndsWith("*") ? m.StartsWith(name) : m == name),
                            $"{type[0]}.{entry[1]} is missing from {refs}");
            }
        }

        [Test]
        public void TheModuleFileMatchesTheDll()
        {
            var module = XDocument.Load(Path.Combine(ModuleFolder, "SubModule.xml")).Root;
            string version = Regex.Match(File.ReadAllText(Path.Combine(Library, "Directory.Build.props")), "<Version>(.*?)</Version>").Groups[1].Value;
            Assert.That(module.Element("Id").Attribute("value").Value, Is.EqualTo(BannerlordHostId));
            Assert.That(module.Element("Version").Attribute("value").Value, Is.EqualTo("v" + version), "SubModule.xml vs dotnet/Directory.Build.props");
            var sub = module.Element("SubModules").Element("SubModule");
            string dll = Path.Combine(ModuleFolder, "bin", "Win64_Shipping_Client", sub.Element("DLLName").Attribute("value").Value);
            Assert.That(File.Exists(dll), dll);
            string classType = sub.Element("SubModuleClassType").Attribute("value").Value;
            int dot = classType.LastIndexOf('.');
            Assert.That(TypeNames(dll), Does.Contain((classType.Substring(0, dot), classType.Substring(dot + 1))));
            Assert.That(File.ReadAllText(Path.Combine(ModuleFolder, "../Source/RainbowCommands.cs")), Does.Contain($"Version = \"{version}\""));
        }

        private const string BannerlordHostId = "RainbowAnalytics";

        private static List<(string, string)> TypeNames(string dll)
        {
            using var pe = new PEReader(File.OpenRead(dll));
            var md = pe.GetMetadataReader();
            return md.TypeDefinitions.Select(h => md.GetTypeDefinition(h)).Select(t => (md.GetString(t.Namespace), md.GetString(t.Name))).ToList();
        }

        private static List<string> MethodNames(string dll, string fullName)
        {
            using var pe = new PEReader(File.OpenRead(dll));
            var md = pe.GetMetadataReader();
            foreach (var h in md.TypeDefinitions)
            {
                var t = md.GetTypeDefinition(h);
                string name = md.GetString(t.Namespace) + "." + md.GetString(t.Name);
                if (name == fullName) return t.GetMethods().Select(m => md.GetString(md.GetMethodDefinition(m).Name)).ToList();
            }
            return new List<string>();
        }
    }
}
