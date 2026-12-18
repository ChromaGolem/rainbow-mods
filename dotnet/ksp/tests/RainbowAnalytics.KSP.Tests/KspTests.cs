using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using RainbowAnalytics.KSP;
using RainbowAnalytics.Mods;

namespace RainbowAnalytics.KSP.Tests
{
    public class KspTests
    {
        private static string Here => Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "../../../.."));
        private string _temp;

        [SetUp]
        public void SetUp() => _temp = Path.Combine(Path.GetTempPath(), "rainbow-ksp-" + Guid.NewGuid().ToString("N"));

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_temp)) Directory.Delete(_temp, true);
        }

        [Test]
        public void SettingsStartOnWithANoticeInAConfigNodeFile()
        {
            var settings = new KspSettings(_temp);
            Assert.That(settings.Core.CrashReports, Is.True);
            Assert.That(settings.Core.Mode, Is.EqualTo(RainbowConsentMode.Notice));
            string text = File.ReadAllText(settings.Path);
            Assert.That(text, Does.Contain("RAINBOW_ANALYTICS\n{"));
            Assert.That(text, Does.Contain("sendCrashReports = True"));
            settings.Set("sendCrashReports", false);
            Assert.That(new KspSettings(_temp).Core.CrashReports, Is.False);
        }

        [Test]
        public void ATypoNeverTurnsReportingOn()
        {
            var settings = new KspSettings(_temp);
            settings.Apply("RAINBOW_ANALYTICS\n{\n\tsendCrashReports = False // off\n\taskBeforeSending = sure\n\t// developmentData = True\n}");
            Assert.That(settings.Core.CrashReports, Is.False);
            Assert.That(settings.Core.Mode, Is.EqualTo(RainbowConsentMode.Notice));
            Assert.That(settings.Development, Is.False);
        }

        [Test]
        public void KspAvcVersionFilesInBothShapes()
        {
            Assert.That(GameDataIndex.ParseVersionFile("{\"NAME\":\"MechJeb2\",\"VERSION\":{\"MAJOR\":2,\"MINOR\":15,\"PATCH\":1,\"BUILD\":0}}"), Is.EqualTo(("MechJeb2", "2.15.1")));
            Assert.That(GameDataIndex.ParseVersionFile("{\"NAME\": \"Kerbal Engineer Redux\", \"VERSION\": {\"MAJOR\": 1, \"MINOR\": 1, \"PATCH\": 9, \"BUILD\": 4}}"), Is.EqualTo(("Kerbal Engineer Redux", "1.1.9.4")));
            Assert.That(GameDataIndex.ParseVersionFile("{\"VERSION\": \"3.2.0\"}"), Is.EqualTo(((string)null, "3.2.0")));
            Assert.That(GameDataIndex.ParseVersionFile("not json"), Is.EqualTo(((string)null, (string)null)));
        }

        [Test]
        public void GameDataFoldersAreTheModList()
        {
            string gameData = Path.Combine(_temp, "GameData");
            Directory.CreateDirectory(Path.Combine(gameData, "Squad", "Parts"));
            Directory.CreateDirectory(Path.Combine(gameData, "MechJeb2", "Plugins"));
            Directory.CreateDirectory(Path.Combine(gameData, "PartsOnlyPack", "Parts"));
            Directory.CreateDirectory(Path.Combine(gameData, "BetterBurnLog", "Plugins"));
            File.WriteAllText(Path.Combine(gameData, "MechJeb2", "MechJeb2.version"), "{\"NAME\":\"MechJeb 2\",\"VERSION\":{\"MAJOR\":2,\"MINOR\":15,\"PATCH\":1,\"BUILD\":0}}");
            Assembly modAssembly = typeof(Assert).Assembly, otherAssembly = typeof(KspTests).Assembly;
            var plugins = new[]
            {
                new KeyValuePair<Assembly, string>(modAssembly, Path.Combine(gameData, "BetterBurnLog", "Plugins", "BetterBurnLog.dll")),
                new KeyValuePair<Assembly, string>(otherAssembly, Path.Combine(gameData, "ModuleManager.4.2.3.dll")),
            };
            var mods = GameDataIndex.Build(gameData, plugins, "1.12.5");
            Assert.That(mods.Select(m => m.Id), Is.EqualTo(new[] { "BetterBurnLog", "MechJeb2", "PartsOnlyPack", "Squad", "ModuleManager" }));
            var byId = mods.ToDictionary(m => m.Id);
            Assert.That(byId["Squad"].Version, Is.EqualTo("1.12.5"));
            Assert.That(byId["Squad"].Assemblies, Is.Empty);
            Assert.That(byId["MechJeb2"].Name, Is.EqualTo("MechJeb 2"));
            Assert.That(byId["MechJeb2"].Version, Is.EqualTo("2.15.1"));
            Assert.That(byId["BetterBurnLog"].Assemblies, Is.EqualTo(new[] { modAssembly }));
            Assert.That(byId["ModuleManager"].Assemblies, Is.EqualTo(new[] { otherAssembly }));
            Assert.That(GameDataIndex.Find(mods, modAssembly)?.Id, Is.EqualTo("BetterBurnLog"));
            Assert.That(GameDataIndex.Find(mods, "mechjeb2")?.Id, Is.EqualTo("MechJeb2"));
            Assert.That(GameDataIndex.Find(mods, new object()), Is.Null);
        }

        [Test]
        public void ALogLinesPrefixNamesItsMod()
        {
            var mod = new LoadedMod { Id = "BetterBurnLog", Name = "Better Burn Log", LogSource = "BetterBurnLog" };
            mod.Assemblies.Add(typeof(Assert).Assembly);
            var mods = new[] { mod };
            Assert.That(GameDataIndex.SourceOf("[BetterBurnLog] burn time is NaN", mods), Is.EqualTo("BetterBurnLog"));
            Assert.That(GameDataIndex.SourceOf("[Better Burn Log] x", mods), Is.EqualTo("BetterBurnLog"));
            Assert.That(GameDataIndex.SourceOf("[nunit.framework] x", mods), Is.EqualTo("BetterBurnLog"), "a plugin dll's name");
            Assert.That(GameDataIndex.SourceOf("[KSPCommunityFixes] x", mods), Is.Null);
            Assert.That(GameDataIndex.SourceOf("NullReferenceException", mods), Is.Null);
        }

        [Test]
        public void TheVersionFileMatchesTheLibrary()
        {
            string props = File.ReadAllText(Path.Combine(Here, "../Directory.Build.props"));
            string version = Regex.Match(props, "<Version>(.*?)</Version>").Groups[1].Value;
            var parsed = GameDataIndex.ParseVersionFile(File.ReadAllText(Path.Combine(Here, "GameData/RainbowAnalytics/RainbowAnalytics.version")));
            Assert.That(parsed.Version, Is.EqualTo(version), "RainbowAnalytics.version vs dotnet/Directory.Build.props");
            Assert.That(File.ReadAllText(Path.Combine(Here, "RainbowAnalytics.netkan")), Does.Contain("\"identifier\": \"RainbowAnalytics\""));
        }
    }
}
