using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OnRailed.Api;
using OnRailed.Api.Config;
using OnRailed.Runtime.Config;
using OnRailed.Runtime.Loader;
using OnRailed.Runtime.Manifest;
using OnRailed.Runtime.Versioning;

namespace OnRailed.Runtime.Tests
{
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static int Main()
        {
            Run("SemVersion parsing & precedence", TestSemVersion);
            Run("SemVersionRange matching", TestSemVersionRange);
            Run("ModManifest validation", TestModManifest);
            Run("ModDependencyResolver topological sort & suggests", TestResolverTopoAndSuggests);
            Run("ModDependencyResolver missing depends & cascade", TestResolverMissingCascade);
            Run("ModDependencyResolver breaks conflict", TestResolverBreaksConflict);
            Run("ModDependencyResolver cycle detection", TestResolverCycleDetection);
            Run("JsonModConfig bind/save/reload/syncPolicy", TestJsonModConfig);

            Console.WriteLine();
            Console.WriteLine("Results: " + _passed + " passed, " + _failed + " failed.");
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name + ": " + ex.Message);
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition)
            {
                throw new Exception(message);
            }
        }

        private static void TestSemVersion()
        {
            SemVersion v1 = SemVersion.Parse("1.2.3");
            SemVersion v2 = SemVersion.Parse("1.2.3-alpha.1");
            SemVersion v3 = SemVersion.Parse("1.2.3-alpha.2");
            SemVersion v4 = SemVersion.Parse("1.2.3-alpha.10");
            SemVersion v5 = SemVersion.Parse("1.2.3+build.42");
            SemVersion buildId = SemVersion.Parse("13338815");

            Assert(v2 < v3 && v3 < v4 && v4 < v1, "Prerelease precedence failed.");
            Assert(v1 == v5, "Build metadata must be ignored for equality.");
            Assert(buildId.Major == 13338815 && buildId.Minor == 0 && buildId.Patch == 0, "BuildID parse failed.");
            Assert(!SemVersion.TryParse("01.2.3", out _), "Leading zero in major should fail.");
            Assert(!SemVersion.TryParse("1.2.3-01", out _), "Leading zero in numeric prerelease should fail.");
        }

        private static void TestSemVersionRange()
        {
            Assert(SemVersionRange.Parse(">=0.1.0 <1.0.0").IsSatisfiedBy(SemVersion.Parse("0.1.0")), ">=0.1.0 <1.0.0 should match 0.1.0");
            Assert(!SemVersionRange.Parse(">=0.1.0 <1.0.0").IsSatisfiedBy(SemVersion.Parse("1.0.0")), ">=0.1.0 <1.0.0 should reject 1.0.0");

            Assert(SemVersionRange.Parse("^1.2.0").IsSatisfiedBy(SemVersion.Parse("1.9.9")), "^1.2.0 should match 1.9.9");
            Assert(!SemVersionRange.Parse("^1.2.0").IsSatisfiedBy(SemVersion.Parse("2.0.0")), "^1.2.0 should reject 2.0.0");
            Assert(SemVersionRange.Parse("^0.1.2").IsSatisfiedBy(SemVersion.Parse("0.1.9")), "^0.1.2 should match 0.1.9");
            Assert(!SemVersionRange.Parse("^0.1.2").IsSatisfiedBy(SemVersion.Parse("0.2.0")), "^0.1.2 should reject 0.2.0");

            Assert(SemVersionRange.Parse("~1.2.3").IsSatisfiedBy(SemVersion.Parse("1.2.9")), "~1.2.3 should match 1.2.9");
            Assert(!SemVersionRange.Parse("~1.2.3").IsSatisfiedBy(SemVersion.Parse("1.3.0")), "~1.2.3 should reject 1.3.0");

            Assert(SemVersionRange.Parse("1.x").IsSatisfiedBy(SemVersion.Parse("1.5.2")), "1.x should match 1.5.2");
            Assert(SemVersionRange.Parse("*").IsSatisfiedBy(SemVersion.Parse("9.9.9")), "* should match anything");
            Assert(SemVersionRange.Parse(">=13338815").IsSatisfiedBy(SemVersion.Parse("13338815")), ">=13338815 should match 13338815");
            Assert(SemVersionRange.Parse("<1.0.0 || >=2.0.0").IsSatisfiedBy(SemVersion.Parse("2.1.0")), "OR range should match 2.1.0");
            Assert(!SemVersionRange.Parse("<1.0.0 || >=2.0.0").IsSatisfiedBy(SemVersion.Parse("1.5.0")), "OR range should reject 1.5.0");
        }

        private static void TestModManifest()
        {
            string validJson = @"{
              ""schemaVersion"": 1,
              ""id"": ""industrial_rails"",
              ""version"": ""1.2.0"",
              ""environment"": ""both"",
              ""depends"": { ""onrailed"": "">=0.1.0"", ""unrailed"": "">=13338815"" }
            }";
            ModManifest valid = JsonConvert.DeserializeObject<ModManifest>(validJson);
            Assert(valid.TryValidate(out SemVersion ver, out ModEnvironment env, out string err), "Valid manifest failed: " + err);
            Assert(ver.ToString() == "1.2.0", "Unexpected version.");
            Assert(env == ModEnvironment.Both, "Unexpected environment.");

            Assert(!ModManifest.IsValidModId("onrailed"), "Reserved id 'onrailed' must fail.");
            Assert(!ModManifest.IsValidModId("unrailed"), "Reserved id 'unrailed' must fail.");
            Assert(!ModManifest.IsValidModId("InvalidCaps"), "Uppercase id must fail.");
            Assert(ModManifest.IsValidModId("mod_a1"), "Valid id failed.");
        }

        private static DiscoveredMod MakeMod(
            string id,
            string version,
            string env = "both",
            Dictionary<string, string> depends = null,
            Dictionary<string, string> suggests = null,
            Dictionary<string, string> breaks = null)
        {
            var m = new ModManifest
            {
                SchemaVersion = 1,
                Id = id,
                Version = version,
                Name = id,
                Environment = env,
                Depends = depends,
                Suggests = suggests,
                Breaks = breaks
            };
            Assert(m.TryValidate(out SemVersion v, out ModEnvironment e, out string err), "MakeMod invalid: " + err);
            return new DiscoveredMod("C:\\mods\\" + id, "C:\\mods\\" + id + "\\onrailed.mod.json", m, v, e);
        }

        private static void TestResolverTopoAndSuggests()
        {
            var mods = new List<DiscoveredMod>
            {
                MakeMod("mod_c", "1.0.0", depends: new Dictionary<string, string> { { "mod_b", "^1.0.0" } }),
                MakeMod("mod_b", "1.2.0", suggests: new Dictionary<string, string> { { "mod_a", "^2.0.0" } }),
                MakeMod("mod_a", "2.1.0")
            };

            ModResolutionResult res = ModDependencyResolver.Resolve(mods, SemVersion.Parse("0.1.0"), SemVersion.Parse("13338815"));
            string[] order = res.OrderedMods.Select(x => x.Metadata.Id).ToArray();
            Assert(res.RejectedMods.Count == 0, "Expected 0 rejected mods.");
            Assert(string.Join(",", order) == "mod_a,mod_b,mod_c", "Expected order mod_a,mod_b,mod_c got " + string.Join(",", order));
        }

        private static void TestResolverMissingCascade()
        {
            var mods = new List<DiscoveredMod>
            {
                MakeMod("mod_leaf", "1.0.0", depends: new Dictionary<string, string> { { "mod_mid", ">=1.0.0" } }),
                MakeMod("mod_mid", "1.0.0", depends: new Dictionary<string, string> { { "missing_lib", ">=1.0.0" } }),
                MakeMod("mod_ok", "1.0.0", depends: new Dictionary<string, string> { { "onrailed", ">=0.1.0 <1.0.0" }, { "unrailed", ">=13338815" } })
            };

            ModResolutionResult res = ModDependencyResolver.Resolve(mods, SemVersion.Parse("0.1.0"), SemVersion.Parse("13338815"));
            Assert(res.OrderedMods.Count == 1 && res.OrderedMods[0].Metadata.Id == "mod_ok", "Only mod_ok should survive.");
            Assert(res.RejectedMods.Count == 2, "Expected 2 cascading rejections.");
        }

        private static void TestResolverBreaksConflict()
        {
            var mods = new List<DiscoveredMod>
            {
                MakeMod("mod_new", "1.0.0", breaks: new Dictionary<string, string> { { "legacy_mod", "*" } }),
                MakeMod("legacy_mod", "0.9.0"),
                MakeMod("mod_good", "1.0.0")
            };

            ModResolutionResult res = ModDependencyResolver.Resolve(mods, SemVersion.Parse("0.1.0"), SemVersion.Parse("13338815"));
            Assert(res.OrderedMods.Count == 1 && res.OrderedMods[0].Metadata.Id == "mod_good", "Conflicting mods must be rejected.");
            Assert(res.RejectedMods.Count == 2, "Expected 2 rejected mods for breaks conflict.");
        }

        private static void TestResolverCycleDetection()
        {
            var mods = new List<DiscoveredMod>
            {
                MakeMod("cycle_a", "1.0.0", depends: new Dictionary<string, string> { { "cycle_b", "*" } }),
                MakeMod("cycle_b", "1.0.0", depends: new Dictionary<string, string> { { "cycle_a", "*" } }),
                MakeMod("solo_mod", "1.0.0")
            };

            ModResolutionResult res = ModDependencyResolver.Resolve(mods, SemVersion.Parse("0.1.0"), SemVersion.Parse("13338815"));
            Assert(res.OrderedMods.Count == 1 && res.OrderedMods[0].Metadata.Id == "solo_mod", "Solo mod should still load.");
            Assert(res.RejectedMods.Count == 2, "Expected 2 cyclic mods rejected.");
            Assert(res.RejectedMods.All(r => r.Reason.Contains("Circular")), "Cycle rejection reason missing.");
        }

        private static void TestJsonModConfig()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_cfg_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string cfgPath = Path.Combine(tempDir, "sample.json");

            try
            {
                var cfg1 = new JsonModConfig(cfgPath);
                IConfigEntry<string> title = cfg1.Bind("General", "Title", "Hello", "Window title", SyncPolicy.LocalOnly);
                IConfigEntry<double> mult = cfg1.Bind("Balance", "SpeedMultiplier", 1.5, "Train speed", SyncPolicy.HostEnforced);

                title.Value = "Custom Title";
                mult.Value = 2.25;
                cfg1.Save();

                Assert(File.Exists(cfgPath), "Config file was not written.");
                JObject json = JObject.Parse(File.ReadAllText(cfgPath));
                Assert(json["Balance"]["SpeedMultiplier"]["syncPolicy"].ToString() == "HostEnforced", "syncPolicy metadata missing.");

                var cfg2 = new JsonModConfig(cfgPath);
                IConfigEntry<string> title2 = cfg2.Bind("General", "Title", "Hello", "Window title", SyncPolicy.LocalOnly);
                IConfigEntry<double> mult2 = cfg2.Bind("Balance", "SpeedMultiplier", 1.5, "Train speed", SyncPolicy.HostEnforced);

                Assert(title2.Value == "Custom Title", "Reloaded Title mismatch: " + title2.Value);
                Assert(Math.Abs(mult2.Value - 2.25) < 1e-9, "Reloaded SpeedMultiplier mismatch: " + mult2.Value);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }
}
