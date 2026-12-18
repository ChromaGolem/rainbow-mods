using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NUnit.Framework;
using RainbowAnalytics.RimWorld;

namespace RainbowAnalytics.RimWorld.Tests
{
    public class RimWorldTests
    {
        private static string ModFolder => Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "../../../../RainbowAnalytics"));
        private static string SourceFolder => Path.GetFullPath(Path.Combine(ModFolder, "../Source"));

        [Test]
        public void ALocalModWithAProjectIsTheAuthorsMachine()
        {
            string root = Path.Combine(Path.GetTempPath(), "rainbow-rw-" + Guid.NewGuid().ToString("N"));
            string mods = Path.Combine(root, "RimWorld", "Mods");
            string workshop = Path.Combine(root, "workshop", "content", "294100", "123");
            try
            {
                Directory.CreateDirectory(Path.Combine(mods, "BetterBeds", "Source"));
                Directory.CreateDirectory(Path.Combine(mods, "Downloaded"));
                Directory.CreateDirectory(Path.Combine(workshop, "Source"));
                File.WriteAllText(Path.Combine(mods, "BetterBeds", "Source", "BetterBeds.csproj"), "<Project />");
                File.WriteAllText(Path.Combine(workshop, "Source", "Published.csproj"), "<Project />");

                Assert.That(RimWorldHost.IsLocalSource(Path.Combine(mods, "BetterBeds"), mods), Is.True);
                Assert.That(RimWorldHost.IsLocalSource(Path.Combine(mods, "Downloaded"), mods), Is.False, "no project");
                Assert.That(RimWorldHost.IsLocalSource(workshop, mods), Is.False, "Workshop mods often ship their source");
                Assert.That(RimWorldHost.IsLocalSource(null, mods), Is.False);
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        [Test]
        public void EverySupportedVersionHasALoadFolder()
        {
            var about = XDocument.Load(Path.Combine(ModFolder, "About", "About.xml"));
            string[] supported = about.Root.Element("supportedVersions").Elements("li").Select(e => e.Value).ToArray();
            var load = XDocument.Load(Path.Combine(ModFolder, "loadFolders.xml"));
            string[] folders = load.Root.Elements().Select(e => e.Name.LocalName.TrimStart('v')).ToArray();
            Assert.That(folders, Is.EqualTo(supported));
            Assert.That(about.Root.Element("packageId").Value, Is.EqualTo("ChromaGolem.RainbowAnalytics"));
            string props = File.ReadAllText(Path.Combine(ModFolder, "../../Directory.Build.props"));
            string libraryVersion = Regex.Match(props, "<Version>(.*?)</Version>").Groups[1].Value;
            Assert.That(about.Root.Element("modVersion").Value, Is.EqualTo(libraryVersion), "About.xml modVersion vs dotnet/Directory.Build.props");
            string csproj = File.ReadAllText(Path.Combine(SourceFolder, "RainbowAnalytics.RimWorld.csproj"));
            foreach (string version in supported)
                Assert.That(csproj, Does.Contain($"'$(RimWorldVersion)' == '{version}'"), $"no reference assemblies picked for {version}");
        }

        [Test]
        public void EveryTranslatedKeyExistsInEnglish()
        {
            var keyed = XDocument.Load(Path.Combine(ModFolder, "Languages", "English", "Keyed", "RainbowAnalytics.xml"));
            var defined = keyed.Root.Elements().Select(e => e.Name.LocalName).ToHashSet();
            var used = Directory.GetFiles(SourceFolder, "*.cs")
                .SelectMany(f => Regex.Matches(File.ReadAllText(f), "\"(RainbowAnalytics_\\w+)\"\\.Translate").Select(m => m.Groups[1].Value))
                .ToHashSet();
            Assert.That(used, Is.Not.Empty);
            Assert.That(used.Except(defined), Is.Empty, "keys used in code but missing from Keyed/RainbowAnalytics.xml");
            Assert.That(defined.Except(used), Is.Empty, "keys in Keyed/RainbowAnalytics.xml no code uses");
        }

        [Test]
        public void AFailedPatchIsMatchedToTheModWhoseFileItNames()
        {
            var mods = new[]
            {
                ("D:/Steam/steamapps/workshop/content/294100/2009463077", "[Harmony]", "brrainz.harmony"),
                ("C:/Games/RimWorld/Mods/BetterBeds", "[Better Beds]", "you.betterbeds"),
            };
            string patch = "[Better Beds] Patch operation Verse.PatchOperationReplace(Defs/ThingDef[defName=\"Bed\"]/statBases/Comfort) failed\nfile: C:\\Games\\RimWorld\\Mods\\BetterBeds\\Patches\\Beds.xml";
            Assert.That(RimWorldHost.ModMentionedIn(patch, mods), Is.EqualTo("you.betterbeds"));
            Assert.That(RimWorldHost.ModMentionedIn("Something failed\nfile: C:/Games/RimWorld/Mods/BetterBeds/Patches/Beds.xml", mods), Is.EqualTo("you.betterbeds"));
            Assert.That(RimWorldHost.ModMentionedIn("file: C:/Games/RimWorld/Mods/BetterBedsExtra/Patches/x.xml", mods), Is.Null, "a folder that only starts the same");
            Assert.That(RimWorldHost.ModMentionedIn("Could not resolve cross-reference to Verse.ThingDef named Bedd", mods), Is.Null);
        }

        [Test]
        public void AskNamesEveryModTheReportGoesTo()
        {
            var request = new RainbowAnalytics.Mods.RainbowAskRequest();
            request.ModNames.Add("Better Beds");
            Assert.That(RimWorldHost.ModNames(request), Is.EqualTo("Better Beds"));
            Assert.That(RimWorldHost.ModNames(null), Is.EqualTo("A mod"));
        }
    }
}
