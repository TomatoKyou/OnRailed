using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OnRailed.Api;
using OnRailed.Api.Audio;
using OnRailed.Api.Config;
using OnRailed.Api.Content;
using OnRailed.Api.Events;
using OnRailed.Api.LowLevel;
using OnRailed.Api.Modifiers;
using OnRailed.Api.Registries;
using OnRailed.Api.Services;
using OnRailed.Runtime.Assets;
using OnRailed.Runtime.Audio;
using OnRailed.Runtime.Config;
using OnRailed.Runtime.Events;
using OnRailed.Runtime.Hashing;
using OnRailed.Runtime.Loader;
using OnRailed.Runtime.Localization;
using OnRailed.Runtime.Logging;
using OnRailed.Runtime.Manifest;
using OnRailed.Runtime.Modifiers;
using OnRailed.Runtime.Network;
using OnRailed.Runtime.Persistence;
using OnRailed.Runtime.Registries;
using OnRailed.Runtime.Services;
using OnRailed.Runtime.Symbols;
using OnRailed.Runtime.Ui;
using OnRailed.Runtime.Versioning;
using OnRailed.Runtime.World;

namespace OnRailed.Runtime.Tests
{
    public interface IDuckCalc
    {
        int Add(int a, int b);
        string Echo(string msg);
    }

    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static int Main()
        {
            Run("ResourceId validation & TryParse", TestResourceId);
            Run("SemVersion parsing & precedence", TestSemVersion);
            Run("SemVersionRange matching & prerelease edge cases", TestSemVersionRange);
            Run("ModManifest validation", TestModManifest);
            Run("ModDiscovery rejections feed resolver", TestModDiscoveryRejections);
            Run("ModDependencyResolver topological sort & suggests", TestResolverTopoAndSuggests);
            Run("ModDependencyResolver soft suggests cycle avoidance", TestResolverSoftSuggestsCycle);
            Run("ModDependencyResolver missing depends & cascade", TestResolverMissingCascade);
            Run("ModDependencyResolver breaks conflict & framework breaks", TestResolverBreaksConflict);
            Run("ModDependencyResolver cycle detection before breaks", TestResolverCycleBeforeBreaks);
            Run("ModDependencyResolver duplicate IDs report paths", TestResolverDuplicateIds);
            Run("JsonModConfig bind/save/reload/syncPolicy", TestJsonModConfig);
            Run("JsonModConfig BoxedValue, clone default, IsDirty, corrupt backup", TestJsonModConfigHardening);
            Run("ModEventBus priority order, cancellation, monitor guard & reentrant unsubscribe", TestEventBusOrderingAndMonitor);
            Run("ModEventBus per-mod exception isolation & circuit breaker", TestEventBusCircuitBreaker);
            Run("ModServiceRegistry publish, lookup, duplicate rejection & rollback", TestServiceRegistry);
            Run("SymbolMap atomic save & load round-trip", TestSymbolMapRoundTrip);
            Run("XxHash64 official specification test vectors", TestXxHash64Vectors);
            Run("ModRegistries namespace guard, client prohibition, freeze & rollback", TestModRegistries);
            Run("GameplaySchemaHasher data normalization & presentation asset exclusion", TestGameplaySchemaHasher);
            Run("SaveSidecarMetadata round-trip, ID rebinding & maxSavedUshort+1 allocation", TestSaveSidecarAndIdRebinding);
            Run("JsonModConfig HostEnforced remote override without disk pollution", TestHostEnforcedConfigOverlay);
            Run("VoxModelParser & ObjModelParser face culling, palette, MTL & normals", TestVoxAndObjParsers);
            Run("ShelfAtlasPacker deterministic padded packing, multi-page & oversized", TestShelfAtlasPacker);
            Run("LocalizationManager BCP-47/Unrailed locale sync & ModAssetCatalog scan", TestLocalizationAndAssetCatalog);
            Run("ModConfigUiGenerator native Settings.ui JSON DSL generation", TestModConfigUiGenerator);
            Run("VanillaTrainModifierStore 5-stage pipeline, conflict warn & BoxWagon alias", TestModifierPipeline);
            Run("StartingTrainModifier registration, priority order, validation & rollback", TestStartingTrainModifiers);
            Run("M5 immediate validation, Freeze, client rejection & rollback", TestM5ImmediateValidation);
            Run("DefineSynced<T> auto-probing, 14-prop cap & virtual HH byte allocation", TestSyncedProbeAndVirtualBytes);
            Run("GameplaySchemaHasher sensitivity to modifiers, Lv.4+ tiers & modules", TestGameplaySchemaHasherM5);
            Run("SaveSidecarMetadata v2 round-trip, v1 compat & missing module rejection", TestSaveSidecarV2AndCompat);
            Run("M5.5 ModManifest usesLowLevelApi opt-in & CrashReport blame isolation", TestLowLevelManifestAndCrashReport);
            Run("M5.5 LowLevelSaveDataStore JSON/binary round-trip, participants & reset", TestLowLevelSaveDataStore);
            Run("M5.5 LowLevelInteropStore delegates, namespace guard, rollback & duck-typed proxy", TestLowLevelInteropStore);
            Run("High-level IAudioService bus pause, mute, ducking, StopAll & rollback", TestHighLevelAudioBusControls);
            Run("Per-save mod config overrides, sidecar persistence & host-follow-all sync", TestPerSaveModConfigsAndHostFollowAll);
            Run("Redesigned ModConfigUiGenerator headers, decimal format, help footer & lobby read-only", TestModConfigUiRedesignedAndReadOnly);
            Run("High-level SegmentQueryGeometry (line/beam tiles, distances) & CombatAction wire codec", TestSegmentQueryGeometryAndCombatWire);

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

        private static void TestResourceId()
        {
            Assert(ResourceId.TryParse("mymod:items/iron_ore", out ResourceId id) && id.IsValid, "Valid ResourceId rejected.");
            Assert(id.ToString() == "mymod:items/iron_ore", "Unexpected ResourceId.ToString().");

            Assert(!ResourceId.TryParse("mymod:/foo", out _), "Leading slash must be rejected.");
            Assert(!ResourceId.TryParse("mymod:foo/", out _), "Trailing slash must be rejected.");
            Assert(!ResourceId.TryParse("mymod:a//b", out _), "Empty path segment must be rejected.");
            Assert(!ResourceId.TryParse("mymod:/", out _), "Slash-only path must be rejected.");

            ResourceId empty = default(ResourceId);
            Assert(!empty.IsValid, "default(ResourceId).IsValid must be false.");
            Assert(empty.ToString() == string.Empty, "default(ResourceId).ToString() must be empty.");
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
            Assert(!SemVersion.TryParse("1.2", out _, allowPartial: false), "Strict SemVer should reject partial 1.2.");
            Assert(SemVersion.TryParse("1.2.0", out _, allowPartial: false), "Strict SemVer should accept 1.2.0.");
            Assert(!SemVersion.TryParse("01.2.3", out _), "Leading zero in major should fail.");
            Assert(!SemVersion.TryParse("1.2.3-01", out _), "Leading zero in numeric prerelease should fail.");
        }

        private static void TestSemVersionRange()
        {
            Assert(SemVersionRange.Parse(">=0.1.0 <1.0.0").IsSatisfiedBy(SemVersion.Parse("0.1.0")), ">=0.1.0 <1.0.0 should match 0.1.0");
            Assert(!SemVersionRange.Parse(">=0.1.0 <1.0.0").IsSatisfiedBy(SemVersion.Parse("1.0.0")), ">=0.1.0 <1.0.0 should reject 1.0.0");

            // Prerelease upper-bound & gating rules
            Assert(!SemVersionRange.Parse("^1.0.0").IsSatisfiedBy(SemVersion.Parse("2.0.0-alpha.1")), "^1.0.0 must reject 2.0.0-alpha.1");
            Assert(!SemVersionRange.Parse("^0.1.0").IsSatisfiedBy(SemVersion.Parse("0.2.0-alpha.1")), "^0.1.0 must reject 0.2.0-alpha.1");
            Assert(!SemVersionRange.Parse("~1.2.3").IsSatisfiedBy(SemVersion.Parse("1.3.0-rc.1")), "~1.2.3 must reject 1.3.0-rc.1");
            Assert(!SemVersionRange.Parse("1.x").IsSatisfiedBy(SemVersion.Parse("2.0.0-alpha.1")), "1.x must reject 2.0.0-alpha.1");
            Assert(!SemVersionRange.Parse(">=0.1.0 <1.0.0").IsSatisfiedBy(SemVersion.Parse("1.0.0-alpha.1")), ">=0.1.0 <1.0.0 must reject 1.0.0-alpha.1");
            Assert(!SemVersionRange.Parse(">=0.1.0 <1.0.0").IsSatisfiedBy(SemVersion.Parse("0.1.0-alpha.1")), ">=0.1.0 <1.0.0 must reject 0.1.0-alpha.1");
            Assert(SemVersionRange.Parse(">=0.1.0-alpha.1 <1.0.0").IsSatisfiedBy(SemVersion.Parse("0.1.0-alpha.2")), "Explicit prerelease lower bound should match 0.1.0-alpha.2");

            // Operator spacing & hyphen ranges
            Assert(SemVersionRange.Parse(">= 1.0.0 < 2.0.0").IsSatisfiedBy(SemVersion.Parse("1.5.0")), "Space after operator should work.");
            Assert(SemVersionRange.Parse("1.0.0 - 2.0.0").IsSatisfiedBy(SemVersion.Parse("2.0.0")), "Hyphen range should include upper bound.");
            Assert(!SemVersionRange.Parse("1.0.0 - 2.0.0").IsSatisfiedBy(SemVersion.Parse("2.0.1")), "Hyphen range should reject 2.0.1.");

            // Caret / tilde / wildcards / overflow safety
            Assert(SemVersionRange.Parse("^1.2.0").IsSatisfiedBy(SemVersion.Parse("1.9.9")), "^1.2.0 should match 1.9.9");
            Assert(!SemVersionRange.Parse("^1.2.0").IsSatisfiedBy(SemVersion.Parse("2.0.0")), "^1.2.0 should reject 2.0.0");
            Assert(SemVersionRange.Parse("^0.1.2").IsSatisfiedBy(SemVersion.Parse("0.1.9")), "^0.1.2 should match 0.1.9");
            Assert(!SemVersionRange.Parse("^0.1.2").IsSatisfiedBy(SemVersion.Parse("0.2.0")), "^0.1.2 should reject 0.2.0");
            Assert(SemVersionRange.Parse("~1.2.3").IsSatisfiedBy(SemVersion.Parse("1.2.9")), "~1.2.3 should match 1.2.9");
            Assert(!SemVersionRange.Parse("~1.2.3").IsSatisfiedBy(SemVersion.Parse("1.3.0")), "~1.2.3 should reject 1.3.0");
            Assert(SemVersionRange.Parse("~1+build.1").IsSatisfiedBy(SemVersion.Parse("1.9.0")), "~1+build.1 should allow 1.9.0");
            Assert(SemVersionRange.Parse("*.*").IsSatisfiedBy(SemVersion.Parse("1.2.3")), "*.* should match 1.2.3");
            Assert(!SemVersionRange.TryParse("1.*.3", out _), "Malformed 1.*.3 must fail.");
            Assert(!SemVersionRange.TryParse("01.x", out _), "Leading zero 01.x must fail.");
            Assert(!SemVersionRange.TryParse("^2147483647.0.0", out _), "Overflow caret must return false without throwing.");
            Assert(!SemVersionRange.TryParse("", out _, allowEmptyAsAny: false), "Empty range should fail when allowEmptyAsAny=false.");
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

            ModManifest emptyBreaks = JsonConvert.DeserializeObject<ModManifest>(@"{
              ""schemaVersion"": 1,
              ""id"": ""bad_breaks"",
              ""version"": ""1.0.0"",
              ""breaks"": { ""other_mod"": """" }
            }");
            Assert(!emptyBreaks.TryValidate(out _, out _, out _), "Empty breaks range must fail validation.");

            ModManifest partialVer = JsonConvert.DeserializeObject<ModManifest>(@"{
              ""schemaVersion"": 1,
              ""id"": ""partial_ver"",
              ""version"": ""1.2""
            }");
            Assert(!partialVer.TryValidate(out _, out _, out _), "Partial mod version 1.2 must fail strict validation.");

            ModManifest emptyEntry = JsonConvert.DeserializeObject<ModManifest>(@"{
              ""schemaVersion"": 1,
              ""id"": ""empty_entry"",
              ""version"": ""1.0.0"",
              ""entrypoints"": { ""main"": [] }
            }");
            Assert(!emptyEntry.TryValidate(out _, out _, out _), "Empty entrypoints.main must fail validation.");

            ModManifest blankEntry = JsonConvert.DeserializeObject<ModManifest>(@"{
              ""schemaVersion"": 1,
              ""id"": ""blank_entry"",
              ""version"": ""1.0.0"",
              ""entrypoints"": { ""main"": ["" ""] }
            }");
            Assert(!blankEntry.TryValidate(out _, out _, out _), "Blank entrypoint spec must fail validation.");

            Assert(!ModManifest.IsValidModId("onrailed"), "Reserved id 'onrailed' must fail.");
            Assert(!ModManifest.IsValidModId("unrailed"), "Reserved id 'unrailed' must fail.");
            Assert(!ModManifest.IsValidModId("InvalidCaps"), "Uppercase id must fail.");
            Assert(ModManifest.IsValidModId("mod_a1"), "Valid id failed.");
        }

        private static void TestModDiscoveryRejections()
        {
            string tempMods = Path.Combine(Path.GetTempPath(), "onrailed_disc_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(tempMods, "corrupt_mod"));
            Directory.CreateDirectory(Path.Combine(tempMods, "bad_entry_mod"));
            Directory.CreateDirectory(Path.Combine(tempMods, "good_mod"));

            try
            {
                File.WriteAllText(Path.Combine(tempMods, "corrupt_mod", "onrailed.mod.json"), "{ broken json");
                File.WriteAllText(Path.Combine(tempMods, "bad_entry_mod", "onrailed.mod.json"),
                    @"{ ""schemaVersion"": 1, ""id"": ""bad_entry_mod"", ""version"": ""1.0.0"", ""entrypoints"": { ""main"": [] } }");
                File.WriteAllText(Path.Combine(tempMods, "good_mod", "onrailed.mod.json"),
                    @"{ ""schemaVersion"": 1, ""id"": ""good_mod"", ""version"": ""1.0.0"", ""entrypoints"": { ""main"": [""Good.Mod, Good.dll""] } }");

                ModDiscoveryResult discovery = ModDiscovery.DiscoverWithRejections(tempMods, null);
                ModResolutionResult res = ModDependencyResolver.Resolve(
                    discovery.DiscoveredMods,
                    SemVersion.Parse("0.1.0"),
                    SemVersion.Parse("13338815"),
                    discovery.RejectedMods);

                Assert(res.OrderedMods.Count == 1 && res.OrderedMods[0].Metadata.Id == "good_mod", "Expected only good_mod ordered.");
                Assert(res.RejectedMods.Count == 2, "Expected 2 rejected manifests from discovery, got " + res.RejectedMods.Count);
            }
            finally
            {
                try { Directory.Delete(tempMods, recursive: true); } catch { }
            }
        }

        private static DiscoveredMod MakeMod(
            string id,
            string version,
            string env = "both",
            Dictionary<string, string> depends = null,
            Dictionary<string, string> suggests = null,
            Dictionary<string, string> breaks = null,
            string dirOverride = null)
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
            string dir = dirOverride ?? ("C:\\mods\\" + id);
            return new DiscoveredMod(dir, dir + "\\onrailed.mod.json", m, v, e);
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

        private static void TestResolverSoftSuggestsCycle()
        {
            var mods = new List<DiscoveredMod>
            {
                MakeMod("mod_a", "1.0.0", depends: new Dictionary<string, string> { { "mod_b", "*" } }),
                MakeMod("mod_b", "1.0.0", suggests: new Dictionary<string, string> { { "mod_a", "*" } })
            };

            ModResolutionResult res = ModDependencyResolver.Resolve(mods, SemVersion.Parse("0.1.0"), SemVersion.Parse("13338815"));
            string[] order = res.OrderedMods.Select(x => x.Metadata.Id).ToArray();
            Assert(res.RejectedMods.Count == 0, "Soft suggests cycle must NOT reject mods.");
            Assert(string.Join(",", order) == "mod_b,mod_a", "Expected mod_b,mod_a got " + string.Join(",", order));
            Assert(res.Warnings.Any(w => w.Contains("would create a dependency cycle")), "Expected cycle-ignored warning.");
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
                MakeMod("mod_bad_fw", "1.0.0", breaks: new Dictionary<string, string> { { "onrailed", "0.1.0" } }),
                MakeMod("mod_bad_build", "1.0.0", breaks: new Dictionary<string, string> { { "unrailed", "<14000000" } }),
                MakeMod("mod_good", "1.0.0")
            };

            ModResolutionResult res = ModDependencyResolver.Resolve(mods, SemVersion.Parse("0.1.0"), SemVersion.Parse("13338815"));
            Assert(res.OrderedMods.Count == 1 && res.OrderedMods[0].Metadata.Id == "mod_good", "Only mod_good should survive.");
            Assert(res.RejectedMods.Count == 4, "Expected 4 rejected mods for breaks conflicts.");
        }

        private static void TestResolverCycleBeforeBreaks()
        {
            var mods = new List<DiscoveredMod>
            {
                MakeMod("cycle_a", "1.0.0",
                    depends: new Dictionary<string, string> { { "cycle_b", "*" } },
                    breaks: new Dictionary<string, string> { { "innocent_mod", "*" } }),
                MakeMod("cycle_b", "1.0.0", depends: new Dictionary<string, string> { { "cycle_a", "*" } }),
                MakeMod("innocent_mod", "1.0.0")
            };

            ModResolutionResult res = ModDependencyResolver.Resolve(mods, SemVersion.Parse("0.1.0"), SemVersion.Parse("13338815"));
            Assert(res.OrderedMods.Count == 1 && res.OrderedMods[0].Metadata.Id == "innocent_mod", "Cyclic mod must not break innocent_mod.");
            Assert(res.RejectedMods.Count == 2, "Expected 2 cyclic mods rejected.");
            Assert(res.RejectedMods.All(r => r.Reason.Contains("Circular")), "Cycle rejection reason missing.");
        }

        private static void TestResolverDuplicateIds()
        {
            var mods = new List<DiscoveredMod>
            {
                MakeMod("dup_mod", "1.0.0", dirOverride: "C:\\mods\\folder_one"),
                MakeMod("dup_mod", "2.0.0", dirOverride: "C:\\mods\\folder_two")
            };

            ModResolutionResult res = ModDependencyResolver.Resolve(mods, SemVersion.Parse("0.1.0"), SemVersion.Parse("13338815"));
            Assert(res.OrderedMods.Count == 0, "Duplicate IDs must both be rejected.");
            Assert(res.RejectedMods.Count == 2, "Expected 2 rejection records for duplicate IDs.");
            Assert(res.RejectedMods.Any(r => r.Reason.Contains("folder_one")) &&
                   res.RejectedMods.Any(r => r.Reason.Contains("folder_two")),
                "Both conflicting folder paths must be reported.");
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

                Assert(cfg1.IsDirty, "Config should be dirty when binding new entries.");
                title.Value = "Custom Title";
                mult.Value = 2.25;
                cfg1.Save();
                Assert(!cfg1.IsDirty, "Config should not be dirty after Save().");

                Assert(File.Exists(cfgPath), "Config file was not written.");
                JObject json = JObject.Parse(File.ReadAllText(cfgPath));
                Assert(json["Balance"]["SpeedMultiplier"]["syncPolicy"].ToString() == "HostEnforced", "syncPolicy metadata missing.");

                var cfg2 = new JsonModConfig(cfgPath);
                IConfigEntry<string> title2 = cfg2.Bind("General", "Title", "Hello", "Window title", SyncPolicy.LocalOnly);
                IConfigEntry<double> mult2 = cfg2.Bind("Balance", "SpeedMultiplier", 1.5, "Train speed", SyncPolicy.HostEnforced);

                Assert(!cfg2.IsDirty, "Config loaded cleanly from disk should not be dirty.");
                Assert(title2.Value == "Custom Title", "Reloaded Title mismatch: " + title2.Value);
                Assert(Math.Abs(mult2.Value - 2.25) < 1e-9, "Reloaded SpeedMultiplier mismatch: " + mult2.Value);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static void TestJsonModConfigHardening()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_cfg_harden_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string cfgPath = Path.Combine(tempDir, "harden.json");

            try
            {
                var cfg = new JsonModConfig(cfgPath);
                IConfigEntry<int?> optInt = cfg.Bind<int?>("Types", "OptionalInt", 10, "Nullable int");
                IConfigEntry<SyncPolicy> policy = cfg.Bind("Types", "Policy", SyncPolicy.LocalOnly, "Enum value");
                IConfigEntry<List<string>> tags = cfg.Bind("Types", "Tags", new List<string> { "alpha" }, "List cloning");

                // BoxedValue conversions for Nullable<T> and enum
                optInt.BoxedValue = null;
                Assert(optInt.Value == null, "Nullable<int> BoxedValue null assignment failed.");
                optInt.BoxedValue = 42L;
                Assert(optInt.Value == 42, "Nullable<int> BoxedValue long->int? failed.");

                policy.BoxedValue = "HostEnforced";
                Assert(policy.Value == SyncPolicy.HostEnforced, "Enum BoxedValue string parse failed.");
                policy.BoxedValue = 0;
                Assert(policy.Value == SyncPolicy.LocalOnly, "Enum BoxedValue int parse failed.");

                // Mutable DefaultValue must not alias Value
                tags.Value.Add("beta");
                Assert(tags.DefaultValue.Count == 1 && tags.DefaultValue[0] == "alpha", "DefaultValue list was mutated through Value!");
                tags.ResetToDefault();
                Assert(tags.Value.Count == 1 && tags.Value[0] == "alpha", "ResetToDefault did not restore original list.");

                // Corrupt JSON backup preservation
                File.WriteAllText(cfgPath, "{ invalid json !!!");
                var corruptCfg = new JsonModConfig(cfgPath);
                string[] backups = Directory.GetFiles(tempDir, "harden.json.corrupt-*.bak");
                Assert(backups.Length == 1, "Corrupt config backup file was not created.");
                Assert(!corruptCfg.IsDirty, "Corrupt config must not immediately mark dirty to overwrite.");
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private interface IDummyService
        {
            string Name { get; }
        }

        private sealed class DummyServiceImpl : IDummyService
        {
            public string Name { get; }
            public DummyServiceImpl(string name) { Name = name; }
        }

        private static void TestEventBusOrderingAndMonitor()
        {
            var bus = new ModEventBus(logger: null, maxFaultsPerMod: 3);
            IEventBus modA = bus.CreateScopedBus("mod_a");
            IEventBus modB = bus.CreateScopedBus("mod_b");

            var order = new List<string>();
            IDisposable lowSub = null;

            modA.Subscribe<GameOverCheckingEvent>(e =>
            {
                order.Add("monitor:" + e.IsCancelled);
                // Misbehaving monitor tries to uncancel
                e.IsCancelled = false;
            }, EventPriority.Monitor);

            lowSub = modB.Subscribe<GameOverCheckingEvent>(e => order.Add("low"), EventPriority.Low);

            modA.Subscribe<GameOverCheckingEvent>(e =>
            {
                order.Add("highest");
                // Reentrantly dispose lower-priority subscription during dispatch
                lowSub.Dispose();
            }, EventPriority.Highest);

            modB.Subscribe<GameOverCheckingEvent>(e =>
            {
                order.Add("normal_1");
                e.IsCancelled = true;
            }, EventPriority.Normal);

            modA.Subscribe<GameOverCheckingEvent>(e => order.Add("normal_2"), EventPriority.Normal);

            var evt = new GameOverCheckingEvent(new object());
            bus.Publish(evt);

            Assert(evt.IsCancelled, "Monitor handler must not be able to mutate IsCancelled.");
            Assert(string.Join(",", order) == "highest,normal_1,normal_2,monitor:True",
                "Unexpected priority/reentrant order: " + string.Join(",", order));
        }

        private static void TestEventBusCircuitBreaker()
        {
            var bus = new ModEventBus(logger: null, maxFaultsPerMod: 3);
            IEventBus badMod = bus.CreateScopedBus("broken_mod");
            IEventBus goodMod = bus.CreateScopedBus("healthy_mod");

            int badCalls = 0;
            int goodCalls = 0;

            badMod.Subscribe<TrainSpeedCalculatingEvent>(e =>
            {
                badCalls++;
                throw new InvalidOperationException("Boom");
            }, EventPriority.High);

            goodMod.Subscribe<TrainSpeedCalculatingEvent>(e =>
            {
                goodCalls++;
                e.CalculatedSpeed = e.BaseSpeed * 2f;
            }, EventPriority.Normal);

            for (int i = 0; i < 6; i++)
            {
                var evt = new TrainSpeedCalculatingEvent(1.5f);
                bus.Publish(evt);
                Assert(Math.Abs(evt.CalculatedSpeed - 3.0f) < 1e-5f, "Healthy mod must still execute despite broken mod throwing.");
            }

            Assert(badCalls == 3, "Circuit breaker should trip after exactly 3 faults; saw " + badCalls);
            Assert(goodCalls == 6, "Healthy mod should run on all 6 events; saw " + goodCalls);
            Assert(bus.IsCircuitOpen("broken_mod"), "broken_mod circuit should be open.");
            Assert(!bus.IsCircuitOpen("healthy_mod"), "healthy_mod circuit should remain closed.");

            bus.UnsubscribeAllForMod("healthy_mod");
            Assert(bus.HasSubscribers<TrainSpeedCalculatingEvent>(), "broken_mod entry remains registered though tripped.");
            bus.UnsubscribeAllForMod("broken_mod");
            Assert(!bus.HasSubscribers<TrainSpeedCalculatingEvent>(), "No subscribers should remain after unsubscribing all mods.");
        }

        private static void TestServiceRegistry()
        {
            var registry = new ModServiceRegistry(logger: null);
            IModServiceRegistry modA = registry.CreateScopedRegistry("mod_a");
            IModServiceRegistry modB = registry.CreateScopedRegistry("mod_b");

            Assert(!modB.Contains<IDummyService>(), "Service should not exist before publish.");
            modA.Publish<IDummyService>(new DummyServiceImpl("alpha"));
            Assert(modB.Contains<IDummyService>(), "Service should exist after publish.");
            Assert(modB.TryGet<IDummyService>(out IDummyService svc) && svc.Name == "alpha", "TryGet failed.");

            bool duplicateThrew = false;
            try
            {
                modB.Publish<IDummyService>(new DummyServiceImpl("hijack"));
            }
            catch (InvalidOperationException)
            {
                duplicateThrew = true;
            }
            Assert(duplicateThrew, "Duplicate service publication must throw InvalidOperationException.");

            registry.UnpublishAllForMod("mod_a");
            Assert(!modB.TryGet<IDummyService>(out _), "UnpublishAllForMod must remove services of rolled-back mod.");
        }

        private static void TestSymbolMapRoundTrip()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_sym_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string mapPath = Path.Combine(tempDir, "13338815.json");

            try
            {
                var map = new SymbolMap
                {
                    GameBuildId = "13338815",
                    AssemblySha256 = "abcdef0123456789",
                    GeneratedAtUtc = "2026-12-24T00:00:00Z"
                };
                map.Types["Game"] = "I.In";
                map.Methods["Game.LoadContent"] = new MethodSymbol
                {
                    DeclaringType = "I.In",
                    Name = "LoadContent",
                    IsStatic = false,
                    ReturnType = "System.Void"
                };
                map.Wagons["box"] = "p.pQ";

                map.SaveAtomic(mapPath);
                SymbolMap loaded = SymbolMap.Load(mapPath);
                Assert(loaded != null, "SymbolMap.Load returned null.");
                Assert(loaded.GameBuildId == "13338815", "BuildId mismatch.");
                Assert(loaded.Types["Game"] == "I.In", "Type mapping mismatch.");
                Assert(loaded.Methods["Game.LoadContent"].Name == "LoadContent", "Method mapping mismatch.");
                Assert(loaded.Wagons["box"] == "p.pQ", "Wagon mapping mismatch.");
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static void TestXxHash64Vectors()
        {
            // Official Yann Collet xxHash64 reference vectors
            Assert(XxHash64.Compute(new byte[0], 0UL) == 0xEF46DB3751D8E999UL, "XXH64 empty seed=0 mismatch.");
            Assert(XxHash64.Compute(new byte[0], 2654435761UL) == 0xAC75FDA2929B17EFUL, "XXH64 empty prime seed mismatch.");

            var sanity = new byte[101];
            uint prime = 2654435761U;
            uint byteGen = prime;
            for (int i = 0; i < sanity.Length; i++)
            {
                sanity[i] = (byte)(byteGen >> 24);
                unchecked { byteGen *= byteGen; }
            }

            Assert(XxHash64.Compute(new[] { sanity[0] }, 0UL) == 0x4FCE394CC88952D8UL, "XXH64 1-byte seed=0 mismatch.");
            Assert(XxHash64.Compute(sanity.Take(14).ToArray(), 0UL) == 0xCFFA8DB881BC3A3DUL, "XXH64 14-byte seed=0 mismatch.");
            Assert(XxHash64.Compute(sanity, 0UL) == 0x0EAB543384F878ADUL, "XXH64 101-byte seed=0 mismatch.");

            // Streaming chunked equivalence
            var streaming = new XxHash64(0UL);
            streaming.Update(sanity, 0, 7);
            streaming.Update(sanity, 7, 35);
            streaming.Update(sanity, 42, 59);
            Assert(streaming.Digest() == 0x0EAB543384F878ADUL, "XXH64 streaming chunked digest mismatch.");
        }

        private static void TestModRegistries()
        {
            var container = new ModRegistryContainer();
            IModRegistries bothMod = container.CreateScopedRegistries("industrial_rails", ModEnvironment.Both);
            IModRegistries clientMod = container.CreateScopedRegistries("jp_translation", ModEnvironment.Client);

            var wagonDef = new WagonDefinition.Builder(new ResourceId("industrial_rails", "models/laser_miner"))
                .WithFootprint(1.8f, 0.95f)
                .WithMaxLevel(4)
                .WithSyncedProperty<int>("heat")
                .WithSyncedProperty<float>("charge")
                .Build();

            bothMod.Wagons.Register(new ResourceId("industrial_rails", "laser_miner"), wagonDef);
            Assert(bothMod.Wagons.Count == 1, "Wagon count should be 1.");

            // Foreign namespace spoofing must throw
            bool foreignThrew = false;
            try { bothMod.Wagons.Register(new ResourceId("other_mod", "hack"), wagonDef); }
            catch (InvalidOperationException) { foreignThrew = true; }
            Assert(foreignThrew, "Registering under foreign namespace must throw.");

            // Reserved namespace must throw
            bool reservedThrew = false;
            try
            {
                IModRegistries fakeCore = container.CreateScopedRegistries("unrailed", ModEnvironment.Both);
                fakeCore.Wagons.Register(new ResourceId("unrailed", "box"), wagonDef);
            }
            catch (InvalidOperationException) { reservedThrew = true; }
            Assert(reservedThrew, "Registering under reserved 'unrailed' namespace must throw.");

            // Client-only mod prohibited from gameplay registries, allowed in UiScreens
            bool clientGameplayThrew = false;
            try
            {
                var clientItem = new ItemDefinition.Builder(new ResourceId("jp_translation", "icon")).Build();
                clientMod.Items.Register(new ResourceId("jp_translation", "bad_item"), clientItem);
            }
            catch (InvalidOperationException) { clientGameplayThrew = true; }
            Assert(clientGameplayThrew, "Client mod registering gameplay content must throw.");

            clientMod.UiScreens.Register(new ResourceId("jp_translation", "font_cfg"), new UiScreenDefinition("ui/font_cfg.ui.json"));
            Assert(clientMod.UiScreens.Count == 1, "Client mod UiScreen registration should succeed.");

            // Host-only mod prohibited from gameplay registries (Design Section 8)
            IModRegistries hostMod = container.CreateScopedRegistries("host_rules", ModEnvironment.Host);
            bool hostGameplayThrew = false;
            try
            {
                hostMod.Biomes.Register(new ResourceId("host_rules", "custom_biome"), new BiomeDefinition("biome.host"));
            }
            catch (InvalidOperationException) { hostGameplayThrew = true; }
            Assert(hostGameplayThrew, "Host-only mod registering gameplay content must throw.");

            // Cross-registry ResourceId collision across replicable entity registries must throw during Register
            bool crossRegThrew = false;
            try
            {
                bothMod.Items.Register(
                    new ResourceId("industrial_rails", "laser_miner"),
                    new ItemDefinition.Builder(new ResourceId("industrial_rails", "m_dup")).Build());
            }
            catch (InvalidOperationException) { crossRegThrew = true; }
            Assert(crossRegThrew, "Cross-registry ResourceId collision across Wagons/Items must throw during Register.");

            // Rollback before freeze
            IModRegistries failedMod = container.CreateScopedRegistries("broken_mod", ModEnvironment.Both);
            failedMod.Biomes.Register(new ResourceId("broken_mod", "lava"), new BiomeDefinition("biome.lava"));
            Assert(container.Biomes.Count == 1, "Biome should be registered prior to rollback.");
            container.UnregisterAllForMod("broken_mod");
            Assert(container.Biomes.Count == 0, "UnregisterAllForMod should clean up failed mod entries.");

            // Freeze immutability
            container.Freeze();
            Assert(container.IsFrozen, "Container should report IsFrozen.");

            bool postFreezeThrew = false;
            try { bothMod.Biomes.Register(new ResourceId("industrial_rails", "late_biome"), new BiomeDefinition("biome.late")); }
            catch (InvalidOperationException) { postFreezeThrew = true; }
            Assert(postFreezeThrew, "Registering after Freeze() must throw.");
        }

        private static void TestGameplaySchemaHasher()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_schema_" + Guid.NewGuid().ToString("N"));
            string hostModDir = Path.Combine(tempDir, "host_peer", "industrial_rails");
            string clientModDir = Path.Combine(tempDir, "client_peer", "industrial_rails");
            string extraClientOnlyDir = Path.Combine(tempDir, "client_peer", "ui_polish");

            try
            {
                Directory.CreateDirectory(Path.Combine(hostModDir, "assets", "data"));
                Directory.CreateDirectory(Path.Combine(hostModDir, "assets", "lang"));
                Directory.CreateDirectory(Path.Combine(clientModDir, "assets", "data"));
                Directory.CreateDirectory(Path.Combine(clientModDir, "assets", "lang"));
                Directory.CreateDirectory(Path.Combine(clientModDir, "assets", "textures"));
                Directory.CreateDirectory(Path.Combine(extraClientOnlyDir, "assets", "data"));

                // Host writes LF without BOM; Client writes UTF-8 BOM + CRLF + junk files + modified lang/ja.json + extra client-only mod
                File.WriteAllBytes(
                    Path.Combine(hostModDir, "assets", "data", "recipes.json"),
                    System.Text.Encoding.UTF8.GetBytes("{\n  \"cost\": 3\n}\n"));
                File.WriteAllText(Path.Combine(hostModDir, "assets", "lang", "ja.json"), "{ \"title\": \"Host Translation\" }");

                byte[] bom = { 0xEF, 0xBB, 0xBF };
                byte[] crlfBody = System.Text.Encoding.UTF8.GetBytes("{\r\n  \"cost\": 3\r\n}\r\n");
                File.WriteAllBytes(
                    Path.Combine(clientModDir, "assets", "data", "recipes.json"),
                    bom.Concat(crlfBody).ToArray());
                File.WriteAllText(Path.Combine(clientModDir, "assets", "data", ".DS_Store"), "junk");
                File.WriteAllText(Path.Combine(clientModDir, "assets", "data", "Thumbs.db"), "junk");
                File.WriteAllText(Path.Combine(clientModDir, "assets", "data", "recipes.json.bak"), "junk");
                File.WriteAllText(Path.Combine(clientModDir, "assets", "lang", "ja.json"), "{ \"title\": \"Personal JP Localization Fix!\" }");
                File.WriteAllBytes(Path.Combine(clientModDir, "assets", "textures", "custom.png"), new byte[] { 1, 2, 3, 4 });
                File.WriteAllText(Path.Combine(extraClientOnlyDir, "assets", "data", "ignored.json"), "{ \"x\": 1 }");

                ModRegistryContainer BuildFrozenRegs(bool swapSyncedOrder = false)
                {
                    var c = new ModRegistryContainer();
                    IModRegistries r = c.CreateScopedRegistries("industrial_rails", ModEnvironment.Both);
                    var wb = new WagonDefinition.Builder(new ResourceId("industrial_rails", "miner")).WithFootprint(1.6f, 0.9f);
                    if (!swapSyncedOrder)
                    {
                        wb.WithSyncedProperty<int>("a").WithSyncedProperty<float>("b");
                    }
                    else
                    {
                        wb.WithSyncedProperty<float>("b").WithSyncedProperty<int>("a");
                    }
                    r.Wagons.Register(new ResourceId("industrial_rails", "miner"), wb.Build());
                    c.Freeze();
                    return c;
                }

                DiscoveredMod MakeMod(string id, string dir, ModEnvironment env)
                {
                    string envStr = env == ModEnvironment.Client ? "client" : "both";
                    var manifest = new ModManifest
                    {
                        SchemaVersion = 1,
                        Id = id,
                        Version = "1.2.0",
                        Name = id,
                        Environment = envStr
                    };
                    return new DiscoveredMod(
                        dir,
                        Path.Combine(dir, "onrailed.mod.json"),
                        manifest,
                        SemVersion.Parse("1.2.0"),
                        env);
                }

                string hostHash = GameplaySchemaHasher.ComputeHex(
                    BuildFrozenRegs(),
                    new[] { MakeMod("industrial_rails", hostModDir, ModEnvironment.Both) });

                string clientHash = GameplaySchemaHasher.ComputeHex(
                    BuildFrozenRegs(),
                    new[]
                    {
                        MakeMod("industrial_rails", clientModDir, ModEnvironment.Both),
                        MakeMod("ui_polish", extraClientOnlyDir, ModEnvironment.Client)
                    });

                Assert(hostHash == clientHash,
                    "BOM/CRLF normalization, lang/textures changes, junk files, and client-only mods must produce identical GameplaySchemaHash (" +
                    hostHash + " vs " + clientHash + ").");

                // Changing synced property declaration order MUST alter GameplaySchemaHash
                string reorderedHash = GameplaySchemaHasher.ComputeHex(
                    BuildFrozenRegs(swapSyncedOrder: true),
                    new[] { MakeMod("industrial_rails", hostModDir, ModEnvironment.Both) });
                Assert(hostHash != reorderedHash, "Reordering DefineSynced properties must alter GameplaySchemaHash.");

                // Modifying assets/data/recipes.json MUST alter GameplaySchemaHash
                File.WriteAllText(Path.Combine(clientModDir, "assets", "data", "recipes.json"), "{\n  \"cost\": 99\n}\n");
                string tamperedDataHash = GameplaySchemaHasher.ComputeHex(
                    BuildFrozenRegs(),
                    new[] { MakeMod("industrial_rails", clientModDir, ModEnvironment.Both) });
                Assert(hostHash != tamperedDataHash, "Changing assets/data/*.json must alter GameplaySchemaHash.");

                // Regression: Mod root itself being an NTFS junction (e.g. Vortex/r2modman/mklink /J) MUST still hash assets/data/*.json identically!
                string junctionModDir = Path.Combine(tempDir, "host_mod_junction");
                using (var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c mklink /J \"" + junctionModDir + "\" \"" + hostModDir + "\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }))
                {
                    proc.WaitForExit(5000);
                    Assert(proc.ExitCode == 0 && Directory.Exists(junctionModDir), "Failed to create NTFS junction for test.");
                }

                try
                {
                    string junctionHash = GameplaySchemaHasher.ComputeHex(
                        BuildFrozenRegs(),
                        new[] { MakeMod("industrial_rails", junctionModDir, ModEnvironment.Both) });
                    Assert(junctionHash == hostHash,
                        "Junctioned mod root must produce the exact same GameplaySchemaHash as regular directory (" +
                        junctionHash + " vs " + hostHash + ").");

                    // Meanwhile, a junction INSIDE assets/data/ pointing outside MUST still be ignored!
                    string outsideDir = Path.Combine(tempDir, "outside_secret");
                    Directory.CreateDirectory(outsideDir);
                    File.WriteAllText(Path.Combine(outsideDir, "secret.json"), "{\"escape\":true}\n");
                    string innerJunction = Path.Combine(hostModDir, "assets", "data", "linked_sub");
                    using (var proc2 = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = "/c mklink /J \"" + innerJunction + "\" \"" + outsideDir + "\"",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    }))
                    {
                        proc2.WaitForExit(5000);
                        Assert(proc2.ExitCode == 0, "Failed to create inner NTFS junction for test.");
                    }

                    try
                    {
                        string withInnerJunctionHash = GameplaySchemaHasher.ComputeHex(
                            BuildFrozenRegs(),
                            new[] { MakeMod("industrial_rails", hostModDir, ModEnvironment.Both) });
                        Assert(withInnerJunctionHash == hostHash,
                            "Reparse point inside assets/data/ must still be excluded from GameplaySchemaHash.");
                    }
                    finally
                    {
                        try { Directory.Delete(innerJunction, recursive: false); } catch { }
                    }
                }
                finally
                {
                    try { Directory.Delete(junctionModDir, recursive: false); } catch { }
                }
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static void TestSaveSidecarAndIdRebinding()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_sidecar_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string sidecarPath = SaveSidecarMetadata.GetSidecarPath(Path.Combine(tempDir, "SLOT1.sav"));

            try
            {
                // Initial session had industrial_rails with non-default IDs (e.g. 4105)
                var savedSidecar = new SaveSidecarMetadata
                {
                    OnRailedVersion = "0.1.0",
                    GameBuildId = "13338815"
                };
                savedSidecar.Mods.Add(new SaveSidecarModEntry { Id = "industrial_rails", Version = "1.0.0" });
                savedSidecar.EntityTypeMap["4105"] = "industrial_rails:laser_wagon";
                savedSidecar.BiomeIdMap["108"] = "industrial_rails:volcanic_ridge";
                savedSidecar.SaveAtomic(sidecarPath);

                SaveSidecarMetadata reloaded = SaveSidecarMetadata.Load(sidecarPath);
                Assert(reloaded != null && reloaded.EntityTypeMap["4105"] == "industrial_rails:laser_wagon", "Sidecar reload failed.");

                // Now user adds a SECOND mod 'alpha_mod' (which sorts alphabetically BEFORE 'industrial_rails'!).
                // Saved 'industrial_rails:laser_wagon' MUST retain 4105, and new 'alpha_mod:drill_wagon' MUST get maxSavedUshort + 1 = 4106!
                var regs = new ModRegistryContainer();
                var alpha = regs.CreateScopedRegistries("alpha_mod", ModEnvironment.Both);
                var ind = regs.CreateScopedRegistries("industrial_rails", ModEnvironment.Both);

                alpha.Wagons.Register(
                    new ResourceId("alpha_mod", "drill_wagon"),
                    new WagonDefinition.Builder(new ResourceId("alpha_mod", "m1")).Build());
                alpha.Biomes.Register(
                    new ResourceId("alpha_mod", "crystal_cave"),
                    new BiomeDefinition("biome.crystal"));

                ind.Wagons.Register(
                    new ResourceId("industrial_rails", "laser_wagon"),
                    new WagonDefinition.Builder(new ResourceId("industrial_rails", "m2")).Build());
                ind.Biomes.Register(
                    new ResourceId("industrial_rails", "volcanic_ridge"),
                    new BiomeDefinition("biome.volcanic"));

                regs.Freeze();

                var mapping = new SessionIdMapping();
                mapping.InitializeDefaults(regs);

                var activeMods = new List<ModMetadata>
                {
                    new ModMetadata("alpha_mod", "1.0.0", "Alpha", "", new string[0], "MIT", ModEnvironment.Both),
                    new ModMetadata("industrial_rails", "1.1.0", "Ind", "", new string[0], "MIT", ModEnvironment.Both)
                };

                bool ok = mapping.ApplySaveSidecar(reloaded, activeMods, out string err, out List<string> missing);
                Assert(ok, "ApplySaveSidecar failed: " + err);
                Assert(mapping.TryGetEntityNetId(new ResourceId("industrial_rails", "laser_wagon"), out ushort laserId) && laserId == 4105,
                    "Saved entity ID must remain 4105, got " + laserId);
                Assert(mapping.TryGetEntityNetId(new ResourceId("alpha_mod", "drill_wagon"), out ushort drillId) && drillId == 4106,
                    "Newly added mod entity must receive maxSavedUshort+1 (4106), got " + drillId);
                Assert(mapping.TryGetBiomeId(new ResourceId("industrial_rails", "volcanic_ridge"), out int volcId) && volcId == 108,
                    "Saved biome ID must remain 108, got " + volcId);
                Assert(mapping.TryGetBiomeId(new ResourceId("alpha_mod", "crystal_cave"), out int crysId) && crysId == 109,
                    "Newly added biome must receive maxSavedBiome+1 (109), got " + crysId);

                // Missing required mod must fail cleanly and report missing mod ID
                var onlyAlpha = new List<ModMetadata> { activeMods[0] };
                bool missingOk = mapping.ApplySaveSidecar(reloaded, onlyAlpha, out string missingErr, out List<string> missingList);
                Assert(!missingOk && missingList.Count == 1 && missingList[0].StartsWith("industrial_rails@"),
                    "Missing mod detection failed: " + missingErr);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static void TestHostEnforcedConfigOverlay()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_hostcfg_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string cfgPath = Path.Combine(tempDir, "mod.json");

            try
            {
                var cfg = new JsonModConfig(cfgPath);
                IConfigEntry<double> speed = cfg.Bind("Balance", "Speed", 1.0, "Host speed", SyncPolicy.HostEnforced);
                IConfigEntry<string> hudColor = cfg.Bind("UI", "Color", "Blue", "Local HUD", SyncPolicy.LocalOnly);
                cfg.Save();
                Assert(!cfg.IsDirty, "Config should be clean after initial Save.");

                var overrides = new Dictionary<string, string>
                {
                    ["Balance\0Speed"] = "2.75",
                    ["UI\0Color"] = "\"Red\"", // Malicious attempt to override LocalOnly setting!
                    ["Balance\0LazyRate"] = "9.5", // Pending override before Bind()
                    ["Balance\0DepthBomb"] = new string('[', 200) + new string(']', 200) // Deep nesting DoS attempt
                };

                cfg.ApplyRemoteHostOverrides(overrides);
                Assert(Math.Abs(speed.Value - 2.75) < 1e-9, "HostEnforced override did not take effect.");
                Assert(hudColor.Value == "Blue", "LocalOnly setting must NEVER be overridden by remote Host!");
                Assert(!cfg.IsDirty, "Remote HostEnforced override must not mark local config dirty.");

                // Lazy Bind() must pick up cached HostEnforced override, and DepthBomb must not crash!
                IConfigEntry<double> lazyRate = cfg.Bind("Balance", "LazyRate", 1.0, "", SyncPolicy.HostEnforced);
                IConfigEntry<object> depthBomb = cfg.Bind<object>("Balance", "DepthBomb", null, "", SyncPolicy.HostEnforced);
                Assert(Math.Abs(lazyRate.Value - 9.5) < 1e-9, "Lazy Bind() did not receive pending HostEnforced override.");
                Assert(depthBomb.Value == null, "Deeply nested JSON bomb must be rejected safely.");

                // Saving while connected must write local value (1.0), NOT host value (2.75)!
                cfg.Save();
                var verifyDisk = new JsonModConfig(cfgPath);
                IConfigEntry<double> diskSpeed = verifyDisk.Bind("Balance", "Speed", 1.0, "", SyncPolicy.HostEnforced);
                Assert(Math.Abs(diskSpeed.Value - 1.0) < 1e-9, "Disk config was polluted by remote HostEnforced override!");

                cfg.ClearRemoteHostOverrides();
                Assert(Math.Abs(speed.Value - 1.0) < 1e-9, "ClearRemoteHostOverrides did not restore local value.");
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static byte[] BuildMinimalVoxWithSizeAndVoxels(int sx, int sy, int sz, params byte[][] voxels)
        {
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms, System.Text.Encoding.ASCII))
            {
                byte[] children;
                using (var cm = new MemoryStream())
                using (var cbw = new BinaryWriter(cm, System.Text.Encoding.ASCII))
                {
                    cbw.Write(System.Text.Encoding.ASCII.GetBytes("SIZE"));
                    cbw.Write(12);
                    cbw.Write(0);
                    cbw.Write(sx);
                    cbw.Write(sy);
                    cbw.Write(sz);

                    cbw.Write(System.Text.Encoding.ASCII.GetBytes("XYZI"));
                    cbw.Write(4 + voxels.Length * 4);
                    cbw.Write(0);
                    cbw.Write(voxels.Length);
                    for (int i = 0; i < voxels.Length; i++)
                    {
                        cbw.Write(voxels[i][0]);
                        cbw.Write(voxels[i][1]);
                        cbw.Write(voxels[i][2]);
                        cbw.Write(voxels[i][3]);
                    }

                    // RGBA chunk (256 entries; entry 0 -> colorIndex 1 = red, entry 1 -> colorIndex 2 = green)
                    cbw.Write(System.Text.Encoding.ASCII.GetBytes("RGBA"));
                    cbw.Write(1024);
                    cbw.Write(0);
                    cbw.Write((byte)255); cbw.Write((byte)10); cbw.Write((byte)20); cbw.Write((byte)255);
                    cbw.Write((byte)30); cbw.Write((byte)240); cbw.Write((byte)40); cbw.Write((byte)255);
                    for (int i = 2; i < 256; i++)
                    {
                        cbw.Write((byte)255); cbw.Write((byte)255); cbw.Write((byte)255); cbw.Write((byte)255);
                    }
                    children = cm.ToArray();
                }

                bw.Write(System.Text.Encoding.ASCII.GetBytes("VOX "));
                bw.Write(150);
                bw.Write(System.Text.Encoding.ASCII.GetBytes("MAIN"));
                bw.Write(0);
                bw.Write(children.Length);
                bw.Write(children);
                return ms.ToArray();
            }
        }

        private static byte[] BuildMinimalVoxTwoAdjacentVoxels()
        {
            return BuildMinimalVoxWithSizeAndVoxels(2, 1, 1,
                new byte[] { 0, 0, 0, 1 },
                new byte[] { 1, 0, 0, 2 });
        }

        private static void TestVoxAndObjParsers()
        {
            // 1. MagicaVoxel .vox: 2 adjacent voxels share 2 interior faces -> 12 - 2 = 10 exposed quads = 40 verts, 60 indices!
            byte[] voxBytes = BuildMinimalVoxTwoAdjacentVoxels();
            List<MeshFrameData> frames = VoxModelParser.ParseBytes(voxBytes, "test_vox", scale: 1.0f);
            Assert(frames.Count == 1, "Expected 1 VOX frame.");
            Assert(frames[0].Vertices.Count == 40, "Expected 40 culled vertices (10 faces * 4), got " + frames[0].Vertices.Count);
            Assert(frames[0].Indices.Count == 60, "Expected 60 culled indices (10 faces * 6), got " + frames[0].Indices.Count);
            Assert(frames[0].Vertices.Any(v => v.R == 255 && v.G == 10 && v.B == 20), "Custom RGBA palette color #1 not applied.");
            Assert(frames[0].Vertices.Any(v => v.R == 30 && v.G == 240 && v.B == 40), "Custom RGBA palette color #2 not applied.");

            // 1b. Native Unrailed Z-up verification on asymmetric 2x1x3 grid (X centered [-1,1], Y centered [-0.5,0.5], Z up [0,3])
            byte[] tallVoxBytes = BuildMinimalVoxWithSizeAndVoxels(2, 1, 3,
                new byte[] { 0, 0, 0, 1 },
                new byte[] { 1, 0, 2, 2 });
            List<MeshFrameData> tallFrames = VoxModelParser.ParseBytes(tallVoxBytes, "tall_vox", scale: 1.0f);
            Assert(tallFrames.Count == 1, "Expected 1 frame for tall VOX.");
            MeshFrameData tall = tallFrames[0];
            float minX = tall.Vertices.Min(v => v.X), maxX = tall.Vertices.Max(v => v.X);
            float minY = tall.Vertices.Min(v => v.Y), maxY = tall.Vertices.Max(v => v.Y);
            float minZ = tall.Vertices.Min(v => v.Z), maxZ = tall.Vertices.Max(v => v.Z);
            Assert(Math.Abs(minX - (-1.0f)) < 1e-5f && Math.Abs(maxX - 1.0f) < 1e-5f,
                "VOX X bounds must be centered [-1, 1], got [" + minX + ", " + maxX + "].");
            Assert(Math.Abs(minY - (-0.5f)) < 1e-5f && Math.Abs(maxY - 0.5f) < 1e-5f,
                "VOX Y bounds must be centered [-0.5, 0.5], got [" + minY + ", " + maxY + "].");
            Assert(Math.Abs(minZ - 0.0f) < 1e-5f && Math.Abs(maxZ - 3.0f) < 1e-5f,
                "VOX Z bounds must preserve native Z-up [0, 3], got [" + minZ + ", " + maxZ + "].");

            // Verify all 6 outward normals & right-handed CCW winding (cross(b-a, c-a) . n > 0 on every triangle)
            var seenNormals = new HashSet<string>();
            for (int t = 0; t < tall.Indices.Count; t += 3)
            {
                MeshVertex a = tall.Vertices[tall.Indices[t]];
                MeshVertex b = tall.Vertices[tall.Indices[t + 1]];
                MeshVertex c = tall.Vertices[tall.Indices[t + 2]];
                float ux = b.X - a.X, uy = b.Y - a.Y, uz = b.Z - a.Z;
                float vx = c.X - a.X, vy = c.Y - a.Y, vz = c.Z - a.Z;
                float cx = uy * vz - uz * vy;
                float cy = uz * vx - ux * vz;
                float cz = ux * vy - uy * vx;
                float dot = cx * a.Nx + cy * a.Ny + cz * a.Nz;
                Assert(dot > 0.5f,
                    "Triangle #" + (t / 3) + " winding disagrees with outward normal (" + a.Nx + "," + a.Ny + "," + a.Nz + "), dot=" + dot);
                seenNormals.Add(((int)Math.Round(a.Nx)) + "," + ((int)Math.Round(a.Ny)) + "," + ((int)Math.Round(a.Nz)));
            }
            Assert(seenNormals.Count == 6, "Expected all 6 axis-aligned face normals (±X, ±Y, ±Z), got " + seenNormals.Count);

            // Verify flipWinding reverses triangle winding while preserving outward normals
            MeshFrameData flipped = VoxModelParser.ParseBytes(tallVoxBytes, "tall_vox_flip", scale: 1.0f, flipWinding: true)[0];
            for (int t = 0; t < flipped.Indices.Count; t += 3)
            {
                MeshVertex a = flipped.Vertices[flipped.Indices[t]];
                MeshVertex b = flipped.Vertices[flipped.Indices[t + 1]];
                MeshVertex c = flipped.Vertices[flipped.Indices[t + 2]];
                float ux = b.X - a.X, uy = b.Y - a.Y, uz = b.Z - a.Z;
                float vx = c.X - a.X, vy = c.Y - a.Y, vz = c.Z - a.Z;
                float dot = (uy * vz - uz * vy) * a.Nx + (uz * vx - ux * vz) * a.Ny + (ux * vy - uy * vx) * a.Nz;
                Assert(dot < -0.5f, "flipWinding=true should invert triangle winding.");
            }

            // 2. Wavefront .obj + .mtl quad triangulation + negative indices + auto-normals
            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_obj_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                File.WriteAllText(Path.Combine(tempDir, "mat.mtl"), "newmtl red_paint\nKd 1.0 0.0 0.5\n");
                string objText =
                    "mtllib mat.mtl\n" +
                    "v 0 0 0\n" +
                    "v 1 0 0\n" +
                    "v 1 0 1\n" +
                    "v 0 0 1\n" +
                    "usemtl red_paint\n" +
                    "f -4 -3 -2 -1\n";

                MeshFrameData objMesh = ObjModelParser.ParseText(objText, "quad_test", tempDir, scale: 2.0f);
                Assert(objMesh.Vertices.Count == 6 && objMesh.Indices.Count == 6,
                    "Quad fan triangulation should produce 2 triangles (6 verts, 6 indices).");
                Assert(objMesh.Vertices[0].R == 255 && objMesh.Vertices[0].G == 0 && Math.Abs(objMesh.Vertices[0].B - 128) <= 1,
                    "MTL Kd diffuse color was not applied.");
                Assert(Math.Abs(Math.Abs(objMesh.Vertices[0].Ny) - 1.0f) < 1e-4f,
                    "Auto-computed flat normal should be unit ±Y.");
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static void TestShelfAtlasPacker()
        {
            var inputs = new List<AtlasInputRect>
            {
                new AtlasInputRect("mod:a", 64, 64),
                new AtlasInputRect("mod:b", 128, 32),
                new AtlasInputRect("mod:c", 128, 128),
                new AtlasInputRect("mod:d", 200, 150),
                new AtlasInputRect("mod:huge", 4096, 2048)
            };

            AtlasPackResult pack = ShelfAtlasPacker.Pack(inputs, maxAtlasSize: 256, padding: 2);
            Assert(pack.StandaloneKeys.Count == 1 && pack.StandaloneKeys[0] == "mod:huge",
                "Oversized sprite must be routed to StandaloneKeys.");
            Assert(pack.Pages.Count >= 1, "Expected at least 1 packed atlas page.");

            // Verify every non-oversized sprite was placed exactly once and no two rects overlap on the same page
            int placedCount = 0;
            for (int p = 0; p < pack.Pages.Count; p++)
            {
                AtlasPagePlan page = pack.Pages[p];
                Assert(page.Width <= 256 && page.Height <= 256, "Atlas page exceeded maxAtlasSize.");
                for (int i = 0; i < page.Placements.Count; i++)
                {
                    AtlasPlacement a = page.Placements[i];
                    Assert(a.X >= 0 && a.Y >= 0 && a.X + a.Width <= page.Width && a.Y + a.Height <= page.Height,
                        "Placement out of atlas page bounds: " + a.Key);
                    for (int j = i + 1; j < page.Placements.Count; j++)
                    {
                        AtlasPlacement b = page.Placements[j];
                        bool overlap = a.X < b.X + b.Width && a.X + a.Width > b.X &&
                                       a.Y < b.Y + b.Height && a.Y + a.Height > b.Y;
                        Assert(!overlap, "Overlapping atlas placements: " + a.Key + " vs " + b.Key);
                    }
                    placedCount++;
                }
            }
            Assert(placedCount == 4, "All 4 packable sprites must be placed, got " + placedCount);
        }

        private static void TestLocalizationAndAssetCatalog()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_m4assets_" + Guid.NewGuid().ToString("N"));
            string modDir = Path.Combine(tempDir, "sample_mod");
            Directory.CreateDirectory(Path.Combine(modDir, "assets", "models"));
            Directory.CreateDirectory(Path.Combine(modDir, "assets", "textures"));
            Directory.CreateDirectory(Path.Combine(modDir, "assets", "sounds"));
            Directory.CreateDirectory(Path.Combine(modDir, "assets", "audio", "sfx"));
            Directory.CreateDirectory(Path.Combine(modDir, "assets", "ui"));
            Directory.CreateDirectory(Path.Combine(modDir, "assets", "lang"));

            try
            {
                File.WriteAllBytes(Path.Combine(modDir, "assets", "models", "crate.vox"), BuildMinimalVoxTwoAdjacentVoxels());
                File.WriteAllBytes(Path.Combine(modDir, "assets", "models", "my-laser.v2.vox"), BuildMinimalVoxTwoAdjacentVoxels());
                File.WriteAllBytes(Path.Combine(modDir, "assets", "textures", "icon.png"), new byte[] { 137, 80, 78, 71 });
                File.WriteAllBytes(Path.Combine(modDir, "assets", "textures", ".DS_Store"), new byte[] { 0 });
                File.WriteAllBytes(Path.Combine(modDir, "assets", "sounds", "ding.ogg"), new byte[] { 79, 103, 103, 83 });
                File.WriteAllBytes(Path.Combine(modDir, "assets", "audio", "chime.wav"), new byte[] { 82, 73, 70, 70 });
                File.WriteAllBytes(Path.Combine(modDir, "assets", "audio", "sfx", "horn.ogg"), new byte[] { 79, 103, 103, 83 });
                File.WriteAllText(Path.Combine(modDir, "assets", "ui", "panel.ui.json"), "[[],[],[\"text\",\"hi\"]]");
                File.WriteAllText(Path.Combine(modDir, "assets", "lang", "en.json"), "{\"sample_mod:hello\":\"Hello!\",\"Settings\":\"Modded Settings\"}");
                File.WriteAllText(Path.Combine(modDir, "assets", "lang", "ja.json"), "{\"sample_mod:hello\":\"こんにちは！\"}");

                var manifest = new ModManifest
                {
                    SchemaVersion = 1,
                    Id = "sample_mod",
                    Version = "1.0.0",
                    Name = "Sample Mod",
                    Environment = "client"
                };
                var mod = new DiscoveredMod(modDir, Path.Combine(modDir, "onrailed.mod.json"), manifest, SemVersion.Parse("1.0.0"), ModEnvironment.Client);

                var loc = new LocalizationManager();
                loc.AttachVanillaFallback((k, l) => k == "Settings" && l == "ja" ? "設定" : null);
                var catalog = new ModAssetCatalog();
                catalog.ScanActiveMods(new[] { mod }, new HashSet<string>(new[] { "sample_mod" }), null, loc);

                Assert(catalog.HasModel(new ResourceId("sample_mod", "crate")), "VOX model was not cataloged.");
                Assert(catalog.HasModel(new ResourceId("sample_mod", "my_laser_v2")), "Hyphen/dot filename normalization failed.");
                Assert(catalog.HasSprite(new ResourceId("sample_mod", "icon")), "PNG sprite was not cataloged.");
                Assert(catalog.RegisteredSprites.Count == 1, ".DS_Store must be ignored by ModAssetCatalog.");
                Assert(catalog.HasSound(new ResourceId("sample_mod", "ding")) &&
                       catalog.TryGetSoundPath(new ResourceId("sample_mod", "ding"), out string dingPath) &&
                       File.Exists(dingPath), "OGG sound in assets/sounds/ was not cataloged.");
                Assert(catalog.HasSound(new ResourceId("sample_mod", "chime")) &&
                       catalog.TryGetSoundPath(new ResourceId("sample_mod", "chime"), out string chimePath) &&
                       File.Exists(chimePath), "WAV sound in assets/audio/ was not cataloged or resolvable via TryGetSoundPath.");
                Assert(catalog.HasSound(new ResourceId("sample_mod", "sfx/horn")) &&
                       catalog.TryGetSoundPath(new ResourceId("sample_mod", "sfx/horn"), out string hornPath) &&
                       File.Exists(hornPath), "Nested OGG sound in assets/audio/sfx/ was not cataloged or resolvable via TryGetSoundPath.");
                Assert(catalog.TryGetUiJson("sample_mod:panel.ui.json", out string uiJson) && uiJson.Contains("hi"), "UI json lookup failed.");

                // Locale normalization & precedence: exact mod locale -> vanilla locale -> mod "en" fallback
                loc.SetCurrentLocale("Japanese");
                Assert(loc.CurrentLocale == "ja", "Expected 'Japanese' -> 'ja', got " + loc.CurrentLocale);
                Assert(loc.Get("sample_mod:hello") == "こんにちは！", "Japanese translation lookup failed.");
                Assert(loc.Get("Settings") == "設定", "Mod en.json must NOT clobber vanilla Japanese localization!");
                Assert(loc.Get("onrailed:mods_settings") == "Mod設定", "Built-in Japanese Mods settings label failed.");

                loc.SetCurrentLocale("ChineseSimpl");
                Assert(loc.CurrentLocale == "zh-cn", "Expected 'ChineseSimpl' -> 'zh-cn'.");
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private enum SampleMode { Normal, Turbo, Chaos }

        private static void TestModConfigUiGenerator()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_uicfg_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var core = new CoreConfig();
                var logMgr = LogManager.Initialize(tempDir, LogLevel.Warn, 1, null);
                var manifest = new ModManifest
                {
                    SchemaVersion = 1,
                    Id = "cool_mod",
                    Version = "2.0.0",
                    Name = "Cool \"Quoted\" Mod",
                    Environment = "both"
                };
                var mod = new DiscoveredMod(tempDir, Path.Combine(tempDir, "onrailed.mod.json"), manifest, SemVersion.Parse("2.0.0"), ModEnvironment.Both);
                var res = new ModResolutionResult(new List<DiscoveredMod> { mod }, new List<RejectedMod>(), new List<string>());
                var session = new RuntimeSession(tempDir, new SemVersion(0, 1, 0), "13338815", core, logMgr, res);
                session.SetInitializedMods(new List<ModMetadata> { mod.Metadata });

                var cfg = new JsonModConfig(Path.Combine(tempDir, "cool_mod.json"));
                cfg.Bind("Gameplay", "EnableLaser", true, "Laser toggle", SyncPolicy.HostEnforced);
                cfg.Bind("Gameplay", "SpeedFactor", 1.5f, "Speed multiplier", SyncPolicy.HostEnforced);
                cfg.Bind("Gameplay", "NegativeOffset", -10, "Negative int stays read-only", SyncPolicy.LocalOnly);
                cfg.Bind("Gameplay", "HugeFloat", 15000.5, "Float > 10,000.0 must stay read-only to avoid 100x slider truncation", SyncPolicy.LocalOnly);
                cfg.Bind("Gameplay", "LargeInt", 500000, "Int <= 1,000,000 remains slider-safe", SyncPolicy.LocalOnly);
                cfg.Bind("Gameplay", "Mode", SampleMode.Turbo, "Game mode", SyncPolicy.LocalOnly);
                cfg.Bind("UI", "Banner", "Hello", "Text label", SyncPolicy.LocalOnly);
                session.RegisterModConfig("cool_mod", cfg);

                string uiJson = ModConfigUiGenerator.GenerateSettingsUiJson(session);
                JArray parsed = JArray.Parse(uiJson);
                Assert(parsed.Count == 3, "Unrailed JSON UI DSL root must be a 3-element array [styles, macros, root].");
                Assert(uiJson.Contains("OnRailedToggle") && uiJson.Contains("OnRailedNumber") && uiJson.Contains("OnRailedEnum"),
                    "Generated Settings UI missing expected OnRailed widgets.");
                Assert(!uiJson.Contains("\"OnRailedNumber\",\"cool_mod\",\"Gameplay\",\"NegativeOffset\""),
                    "Negative numeric config must NOT bind to min=0 slider widget.");
                Assert(!uiJson.Contains("\"OnRailedNumber\",\"cool_mod\",\"Gameplay\",\"HugeFloat\""),
                    "Float/double > 10,000.0 must NOT bind to 100x-scaled slider widget.");
                Assert(uiJson.Contains("\"OnRailedNumber\",\"cool_mod\",\"Gameplay\",\"LargeInt\""),
                    "Int <= 1,000,000 should bind to slider widget.");
                Assert(uiJson.Contains(ModConfigUiGenerator.WidgetNoticeBanner), "Settings UI should include mode notice banner.");
                Assert(!uiJson.Contains("[Host]"), "Technical [Host] badge should not clutter user-facing labels.");
                logMgr.FlushAndClose();
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private sealed class ProbeWagonBehavior : WagonBehavior
        {
            public readonly ISyncedProperty<int> Charge;
            public readonly ISyncedProperty<float> Tank;
            public ProbeWagonBehavior()
            {
                Charge = DefineSynced<int>("charge", 10);
                Tank = DefineSynced<float>("tank", 0.5f);
            }
        }

        private sealed class TooManyPropsBehavior : WagonBehavior
        {
            public TooManyPropsBehavior()
            {
                for (int i = 0; i < 15; i++) DefineSynced<int>("p" + i, i);
            }
        }

        private sealed class ProbeModuleBehavior : WagonModuleBehavior
        {
            public readonly ISyncedProperty<float> Coolant;
            public ProbeModuleBehavior()
            {
                Coolant = DefineSynced<float>("coolant", 100f);
            }
        }

        private sealed class DummyShopModifier : ShopOfferModifier { }

        private sealed class DummyStartingTrainModifier : StartingTrainModifier
        {
            public readonly string Tag;
            public DummyStartingTrainModifier(string tag) { Tag = tag; }
            public override void OnBuildStartingTrain(IStartingTrainContext context) { }
        }

        private static void TestStartingTrainModifiers()
        {
            // StartingWagonEntry normalization & validation
            var normalized = new StartingWagonEntry(VanillaContentIds.BoxWagon, 2);
            Assert(normalized.WagonId == VanillaContentIds.StorageWagon && normalized.Level == 2,
                "StartingWagonEntry must normalize box_wagon to storage_wagon.");
            AssertThrows<ArgumentOutOfRangeException>(() => new StartingWagonEntry(VanillaContentIds.CraftingWagon, 0),
                "StartingWagonEntry Level < 1 must throw.");

            var container = new ModRegistryContainer();
            var clientMod = container.CreateScopedRegistries("ui_only", ModEnvironment.Client);
            var modZ = container.CreateScopedRegistries("mod_z", ModEnvironment.Both);
            var modA = container.CreateScopedRegistries("mod_a", ModEnvironment.Both);

            AssertThrows<InvalidOperationException>(() =>
                clientMod.Modifiers.RegisterStartingTrainModifier(new DummyStartingTrainModifier("c")),
                "Client mod must be rejected from RegisterStartingTrainModifier.");
            AssertThrows<ArgumentNullException>(() =>
                modA.Modifiers.RegisterStartingTrainModifier(null),
                "Null StartingTrainModifier must throw.");
            AssertThrows<ArgumentException>(() =>
                modA.Modifiers.RegisterStartingTrainModifier(new DummyStartingTrainModifier("m"), EventPriority.Monitor),
                "Monitor priority must be rejected for RegisterStartingTrainModifier.");

            // Register in reverse order to verify deterministic priority -> OwnerModId -> Sequence sort
            modZ.Modifiers.RegisterStartingTrainModifier(new DummyStartingTrainModifier("z_norm"), EventPriority.Normal);
            modA.Modifiers.RegisterStartingTrainModifier(new DummyStartingTrainModifier("a_norm_1"), EventPriority.Normal);
            modA.Modifiers.RegisterStartingTrainModifier(new DummyStartingTrainModifier("a_norm_2"), EventPriority.Normal);
            modZ.Modifiers.RegisterStartingTrainModifier(new DummyStartingTrainModifier("z_high"), EventPriority.High);

            // Rollback test for a temporary mod before Freeze
            var tempMod = container.CreateScopedRegistries("mod_temp", ModEnvironment.Both);
            tempMod.Modifiers.RegisterStartingTrainModifier(new DummyStartingTrainModifier("temp"), EventPriority.Highest);
            container.UnregisterAllForMod("mod_temp");

            container.Freeze();

            AssertThrows<InvalidOperationException>(() =>
                modA.Modifiers.RegisterStartingTrainModifier(new DummyStartingTrainModifier("late")),
                "Post-Freeze RegisterStartingTrainModifier must throw.");

            var list = container.Modifiers.StartingTrainModifiers;
            Assert(list.Count == 4, "Expected 4 starting train modifiers after rollback, got " + list.Count);
            Assert(((DummyStartingTrainModifier)list[0].Modifier).Tag == "z_high", "Expected High priority first.");
            Assert(((DummyStartingTrainModifier)list[1].Modifier).Tag == "a_norm_1", "Expected mod_a seq 1 second.");
            Assert(((DummyStartingTrainModifier)list[2].Modifier).Tag == "a_norm_2", "Expected mod_a seq 2 third.");
            Assert(((DummyStartingTrainModifier)list[3].Modifier).Tag == "z_norm", "Expected mod_z Normal last.");
        }

        private static void TestModifierPipeline()
        {
            var store = new VanillaTrainModifierStore();
            // Register in reverse order to prove load-order independence & tie-breaking
            store.RegisterWagonModifier("mod_z", ModEnvironment.Both, VanillaContentIds.BoxWagon, null, WagonStat.StorageCapacity, ModifierOp.BaseOverride, 10f, EventPriority.Normal);
            store.RegisterWagonModifier("mod_a", ModEnvironment.Both, VanillaContentIds.StorageWagon, null, WagonStat.StorageCapacity, ModifierOp.BaseOverride, 12f, EventPriority.Normal);
            store.RegisterWagonModifier("mod_b", ModEnvironment.Both, VanillaContentIds.StorageWagon, null, WagonStat.StorageCapacity, ModifierOp.FlatAdd, 3f, EventPriority.Normal);
            store.RegisterWagonModifier("mod_c", ModEnvironment.Both, VanillaContentIds.AnyWagon, null, WagonStat.StorageCapacity, ModifierOp.PercentAdd, 0.2f, EventPriority.Normal);
            store.RegisterWagonModifier("mod_d", ModEnvironment.Both, VanillaContentIds.StorageWagon, null, WagonStat.StorageCapacity, ModifierOp.PercentAdd, 0.3f, EventPriority.Normal);
            store.RegisterWagonModifier("mod_e", ModEnvironment.Both, VanillaContentIds.StorageWagon, null, WagonStat.StorageCapacity, ModifierOp.Multiply, 2.0f, EventPriority.Normal);
            store.RegisterWagonModifier("mod_f", ModEnvironment.Both, VanillaContentIds.StorageWagon, null, WagonStat.StorageCapacity, ModifierOp.Clamp, 40f, EventPriority.Normal);
            store.Freeze();

            // Stage 1: BaseOverride tie-break -> mod_a (Ordinal < mod_z) = 12
            // Stage 2: FlatAdd -> 12 + 3 = 15
            // Stage 3: PercentAdd -> 15 * (1 + 0.2 + 0.3) = 22.5
            // Stage 4: Multiply -> 22.5 * 2 = 45
            // Stage 5: Clamp -> min(45, 40) = 40
            float result = store.EvaluateWagonStat(VanillaContentIds.BoxWagon, 1, WagonStat.StorageCapacity, 3f);
            Assert(Math.Abs(result - 40f) < 0.001f, "Expected deterministic 5-stage result 40, got " + result);

            // High priority BaseOverride beats mod_a
            var store2 = new VanillaTrainModifierStore();
            store2.RegisterWagonModifier("mod_a", ModEnvironment.Both, VanillaContentIds.StorageWagon, null, WagonStat.StorageCapacity, ModifierOp.BaseOverride, 12f, EventPriority.Normal);
            store2.RegisterWagonModifier("mod_z", ModEnvironment.Both, VanillaContentIds.StorageWagon, null, WagonStat.StorageCapacity, ModifierOp.BaseOverride, 7f, EventPriority.High);
            store2.Freeze();
            float r2 = store2.EvaluateWagonStat(VanillaContentIds.StorageWagon, 1, WagonStat.StorageCapacity, 3f);
            Assert(Math.Abs(r2 - 7f) < 0.001f, "Expected High priority BaseOverride 7, got " + r2);

            // Runtime BaseOverride beats static Normal, and higher cumulative tier BaseOverride beats lower tier
            var tiers = new List<WagonStatModifierSpec>
            {
                new WagonStatModifierSpec(WagonStat.StorageCapacity, ModifierOp.BaseOverride, 15f), // Lv.4
                new WagonStatModifierSpec(WagonStat.StorageCapacity, ModifierOp.BaseOverride, 25f)  // Lv.5
            };
            float rTier = store2.EvaluateWagonStat(VanillaContentIds.StorageWagon, 5, WagonStat.StorageCapacity, 3f, tiers);
            Assert(Math.Abs(rTier - 25f) < 0.001f, "Expected Lv.5 tier BaseOverride 25 to beat Lv.4 15 and static Normal 12, got " + rTier);

            var runtime = new List<RuntimeModifierEntry>
            {
                new RuntimeModifierEntry(1, (int)WagonStat.StorageCapacity, ModifierOp.BaseOverride, 33f, 5f, false)
            };
            float rRuntime = store2.EvaluateWagonStat(VanillaContentIds.StorageWagon, 5, WagonStat.StorageCapacity, 3f, tiers, runtime);
            Assert(Math.Abs(rRuntime - 33f) < 0.001f, "Expected runtime BaseOverride 33 to beat tier/static overrides, got " + rRuntime);
        }

        private static void TestM5ImmediateValidation()
        {
            var container = new ModRegistryContainer();
            var clientMod = container.CreateScopedRegistries("ui_only", ModEnvironment.Client);
            var bothMod = container.CreateScopedRegistries("core_mod", ModEnvironment.Both);

            AssertThrows<InvalidOperationException>(() =>
                clientMod.Modifiers.RegisterLocomotiveModifier(VanillaContentIds.SteamEngine, LocomotiveStat.SpeedCurveBase, ModifierOp.FlatAdd, 1f),
                "Client mod must be rejected from Modifiers.");
            AssertThrows<InvalidOperationException>(() =>
                clientMod.Upgrades.RegisterTier(VanillaContentIds.CraftingWagon, 4, new UpgradeTierDefinition.Builder(5).Build()),
                "Client mod must be rejected from Upgrades.RegisterTier.");
            AssertThrows<ArgumentOutOfRangeException>(() =>
                bothMod.Modifiers.RegisterWagonModifier(VanillaContentIds.StorageWagon, WagonStat.StorageCapacity, ModifierOp.FlatAdd, float.NaN),
                "NaN modifier value must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() =>
                bothMod.Modifiers.RegisterWagonModifier(VanillaContentIds.StorageWagon, WagonStat.StorageCapacity, ModifierOp.Multiply, -1f),
                "Negative Multiply modifier must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() =>
                bothMod.Upgrades.RegisterTier(VanillaContentIds.CraftingWagon, 3, new UpgradeTierDefinition.Builder(3).Build()),
                "Tier < 4 must throw ArgumentOutOfRangeException.");
            AssertThrows<ArgumentNullException>(() =>
                bothMod.Upgrades.RegisterTier(VanillaContentIds.CraftingWagon, 4, null),
                "Null tier must throw ArgumentNullException.");
            AssertThrows<ArgumentNullException>(() =>
                bothMod.Upgrades.RegisterShopOfferModifier(null),
                "Null ShopOfferModifier must throw ArgumentNullException.");

            bothMod.Modifiers.RegisterWagonModifier(VanillaContentIds.StorageWagon, WagonStat.StorageCapacity, ModifierOp.FlatAdd, 5f);
            bothMod.Upgrades.RegisterTier(VanillaContentIds.CraftingWagon, 4, new UpgradeTierDefinition.Builder(6).Build());
            bothMod.Upgrades.RegisterShopOfferModifier(new DummyShopModifier());
            container.UnregisterAllForMod("core_mod");
            Assert(container.Modifiers.WagonRules.Count == 0 && container.Upgrades.Tiers.Count == 0 && container.Upgrades.ShopModifiers.Count == 0,
                "Rollback must remove all registered modifiers, tiers, and shop modifiers.");

            container.Freeze();
            AssertThrows<InvalidOperationException>(() =>
                bothMod.Modifiers.RegisterWagonModifier(VanillaContentIds.StorageWagon, WagonStat.StorageCapacity, ModifierOp.FlatAdd, 1f),
                "Post-Freeze modifier registration must throw.");
            AssertThrows<InvalidOperationException>(() =>
                bothMod.Upgrades.RegisterTier(VanillaContentIds.CraftingWagon, 4, new UpgradeTierDefinition.Builder(5).Build()),
                "Post-Freeze tier registration must throw.");
        }

        private static void TestSyncedProbeAndVirtualBytes()
        {
            WagonDefinition wd = new WagonDefinition.Builder(new ResourceId("m5", "m_omni"), () => new ProbeWagonBehavior()).Build();
            Assert(wd.SyncedProperties.Count == 2 && wd.SyncedProperties[0].Key == "charge" && wd.SyncedProperties[1].Key == "tank",
                "WagonBehavior DefineSynced<T> auto-probe failed.");

            WagonModuleDefinition md = new WagonModuleDefinition.Builder(new ResourceId("m5", "m_cooler"), () => new ProbeModuleBehavior()).Build();
            Assert(md.SyncedProperties.Count == 1 && md.SyncedProperties[0].Key == "coolant",
                "WagonModuleBehavior DefineSynced<T> auto-probe failed.");

            AssertThrows<InvalidOperationException>(() =>
                new WagonDefinition.Builder(new ResourceId("m5", "m_too_many"), () => new TooManyPropsBehavior()).Build(),
                "Exceeding 14 synced properties must throw.");

            var reg = new ModRegistryContainer();
            var scoped = reg.CreateScopedRegistries("m5", ModEnvironment.Both);
            scoped.Wagons.Register(new ResourceId("m5", "omni"), wd);
            scoped.WagonModules.Register(new ResourceId("m5", "cooler"), md);
            reg.Freeze();

            var map = new SessionIdMapping();
            map.InitializeDefaults(reg);
            Assert(map.TryGetVirtualWagonByte(new ResourceId("m5", "omni"), out byte wb) && wb >= 32 && wb <= 191,
                "Virtual wagon byte out of [32, 191].");
            Assert(map.TryGetVirtualModuleByte(new ResourceId("m5", "cooler"), out byte mb) && mb >= 192 && mb <= 254,
                "Virtual module byte out of [192, 254].");
        }

        private static void TestGameplaySchemaHasherM5()
        {
            string ComputeHash(bool includeMod, bool includeTier, bool includeModule, EventPriority? startingTrainPriority = null)
            {
                var reg = new ModRegistryContainer();
                var scoped = reg.CreateScopedRegistries("m5", ModEnvironment.Both);
                if (includeMod)
                {
                    scoped.Modifiers.RegisterWagonModifier(VanillaContentIds.StorageWagon, WagonStat.StorageCapacity, ModifierOp.FlatAdd, 2f);
                }
                if (includeTier)
                {
                    scoped.Upgrades.RegisterTier(VanillaContentIds.CraftingWagon, 4, new UpgradeTierDefinition.Builder(5).Build());
                }
                if (startingTrainPriority.HasValue)
                {
                    scoped.Modifiers.RegisterStartingTrainModifier(
                        new DummyStartingTrainModifier("schema"),
                        startingTrainPriority.Value);
                }
                if (includeModule)
                {
                    scoped.WagonModules.Register(
                        new ResourceId("m5", "cooler"),
                        new WagonModuleDefinition.Builder(new ResourceId("m5", "m_cooler"), () => new ProbeModuleBehavior()).Build());
                }
                reg.Freeze();
                return GameplaySchemaHasher.ComputeHex(reg, new List<DiscoveredMod>(), new HashSet<string>());
            }

            string hBase = ComputeHash(false, false, false);
            string hMod = ComputeHash(true, false, false);
            string hTier = ComputeHash(false, true, false);
            string hModule = ComputeHash(false, false, true);
            string hStartNormal = ComputeHash(false, false, false, EventPriority.Normal);
            string hStartHigh = ComputeHash(false, false, false, EventPriority.High);
            Assert(hBase != hMod && hBase != hTier && hBase != hModule,
                "GameplaySchemaHash must change when modifiers, Lv.4+ tiers, or modules change.");
            Assert(hBase != hStartNormal,
                "GameplaySchemaHash must change when a StartingTrainModifier is registered.");
            Assert(hStartNormal != hStartHigh,
                "GameplaySchemaHash must change when StartingTrainModifier priority changes.");
        }

        private static void TestSaveSidecarV2AndCompat()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_savev2_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                // 1. V1 backward compat
                string v1Path = Path.Combine(tempDir, "legacy.sav.onrailed.json");
                File.WriteAllText(v1Path, "{\"schemaVersion\":1,\"onRailedVersion\":\"0.1.0\",\"gameBuildId\":\"13338815\",\"mods\":[],\"entityTypeMap\":{},\"biomeIdMap\":{}}");
                AssertThrows<InvalidDataException>(() => SaveSidecarMetadata.Load(v1Path), "Legacy schemaVersion 1 must be rejected.");


                // 2. V2 round-trip + modCustomData + missing module validation
                var ext = new VanillaTrainExtensionsSaveData();
                ext.Carriages.Add(new VanillaCarriageExtensionEntry
                {
                    TrainIndex = 0,
                    CarriageIndex = 1,
                    VanillaType = "unrailed:storage_wagon",
                    ExtendedLevel = 4,
                    AttachedModules = new List<string> { "m5:cooler" },
                    SyncedProperties = new Dictionary<string, JToken> { ["0:m5:cooler:coolant"] = new JValue("55.5") }
                });
                var custom = new Dictionary<string, JToken> { ["future_mod"] = JObject.Parse("{\"flag\":true}") };
                SaveSidecarMetadata v2 = SaveSidecarMetadata.Create(
                    "0.1.0", "13338815", new List<ModMetadata>(), new Dictionary<ushort, ResourceId>(), new Dictionary<int, ResourceId>(), ext, custom);
                string v2Path = Path.Combine(tempDir, "slot0.sav.onrailed.json");
                v2.SaveAtomic(v2Path);

                SaveSidecarMetadata loadedV2 = SaveSidecarMetadata.Load(v2Path);
                Assert(loadedV2.SchemaVersion == 2, "Expected schemaVersion 2.");
                Assert(loadedV2.VanillaTrainExtensions.Carriages[0].ExtendedLevel == 4, "ExtendedLevel round-trip failed.");
                Assert(loadedV2.ModCustomData["future_mod"]["flag"].Value<bool>(), "modCustomData preservation failed.");

                var emptyReg = new ModRegistryContainer();
                emptyReg.Freeze();
                Assert(!loadedV2.ValidateExtensionReferences(emptyReg, out string err, out List<string> missing) && missing.Contains("m5:cooler"),
                    "Missing module must fail ValidateExtensionReferences.");

                var okReg = new ModRegistryContainer();
                var okScoped = okReg.CreateScopedRegistries("m5", ModEnvironment.Both);
                okScoped.WagonModules.Register(
                    new ResourceId("m5", "cooler"),
                    new WagonModuleDefinition.Builder(new ResourceId("m5", "m_cooler"), () => new ProbeModuleBehavior()).Build());
                okScoped.Upgrades.RegisterTier(
                    VanillaContentIds.StorageWagon,
                    4,
                    new UpgradeTierDefinition.Builder(4).Build());
                okReg.Freeze();
                Assert(loadedV2.ValidateExtensionReferences(okReg, out _, out _),
                    "Registered module and Lv.4 tier must pass ValidateExtensionReferences.");

                // Missing Lv.4+ extended tier must fail validation (prevents silent downgrade to Lv.3)
                var tierMissingExt = new VanillaTrainExtensionsSaveData();
                tierMissingExt.Carriages.Add(new VanillaCarriageExtensionEntry
                {
                    TrainIndex = 0,
                    CarriageIndex = 2,
                    VanillaType = "unrailed:crafting_wagon",
                    ExtendedLevel = 4
                });
                SaveSidecarMetadata v2Tier = SaveSidecarMetadata.Create(
                    "0.1.0", "13338815", new List<ModMetadata>(), new Dictionary<ushort, ResourceId>(), new Dictionary<int, ResourceId>(), tierMissingExt, null);
                Assert(!v2Tier.ValidateExtensionReferences(okReg, out _, out List<string> missingTiers) && missingTiers.Contains("unrailed:crafting_wagon@Lv.4"),
                    "Missing Lv.4+ extended tier must fail ValidateExtensionReferences.");
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private sealed class TestSaveParticipant : LowLevelSaveDataParticipant
        {
            public int BeforeSaveCalls;
            public int AfterLoadCalls;
            public int ResetCalls;
            public string LastLoadedJson;
            public byte[] LastLoadedBytes;

            public override void OnBeforeSave(ILowLevelSaveDataWriter writer)
            {
                BeforeSaveCalls++;
                writer.SetJson("tier", "{\"research\":3}");
                writer.SetBytes("blob", new byte[] { 10, 20, 30, 40 });
            }

            public override void OnAfterLoad(ILowLevelSaveDataReader reader)
            {
                AfterLoadCalls++;
                reader.TryGetJson("tier", out LastLoadedJson);
                reader.TryGetBytes("blob", out LastLoadedBytes);
            }

            public override void OnSessionReset()
            {
                ResetCalls++;
            }
        }

        private sealed class DummyInteropTarget
        {
            public int Add(int a, int b) { return a + b; }
            public string Echo(string msg) { return "echo:" + msg; }
        }

        private sealed class FakePatchBackend : OnRailed.Runtime.LowLevel.ILowLevelBridgeBackend
        {
            public ILowLevelSymbolResolver CreateSymbolResolver(string modId) => null;
            public ILowLevelPatchService CreatePatchService(string modId) => null;
            public ILowLevelRenderInputService CreateRenderInputService(string modId) => null;
            public void UnregisterAllForMod(string modId) { }
            public void Shutdown() { }
            public IReadOnlyList<string> FormatActivePatchesReport() =>
                new[] { "onrailed.mod.ll_mod [Postfix, priority=400] -> m.mF::aO()" };
        }

        private static void TestLowLevelManifestAndCrashReport()
        {
            ModManifest defaultManifest = JsonConvert.DeserializeObject<ModManifest>(
                "{\"schemaVersion\":1,\"id\":\"normal_mod\",\"version\":\"1.0.0\",\"environment\":\"both\"}");
            Assert(defaultManifest.TryValidate(out SemVersion v1, out ModEnvironment e1, out _), "Normal manifest should validate.");
            ModMetadata meta1 = defaultManifest.ToMetadata(v1, e1);
            Assert(!meta1.UsesLowLevelApi, "UsesLowLevelApi must default to false.");

            ModManifest llManifest = JsonConvert.DeserializeObject<ModManifest>(
                "{\"schemaVersion\":1,\"id\":\"ll_mod\",\"version\":\"2.3.4\",\"environment\":\"both\",\"usesLowLevelApi\":true}");
            Assert(llManifest.TryValidate(out SemVersion v2, out ModEnvironment e2, out _), "LowLevel manifest should validate.");
            ModMetadata meta2 = llManifest.ToMetadata(v2, e2);
            Assert(meta2.UsesLowLevelApi, "UsesLowLevelApi must be true when set.");

            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_ll_crash_" + Guid.NewGuid().ToString("N"));
            LogManager logMgr = null;
            try
            {
                Directory.CreateDirectory(tempDir);
                CoreConfig cfg = CoreConfig.LoadOrCreate(tempDir);
                logMgr = LogManager.Initialize(tempDir, LogLevel.Info, 2, null);
                var res = new ModResolutionResult(new List<DiscoveredMod>(), new List<RejectedMod>(), new List<string>());
                var session = new RuntimeSession(tempDir, new SemVersion(0, 1, 0), "13338815", cfg, logMgr, res);
                session.SetInitializedMods(new List<ModMetadata> { meta1, meta2 });
                session.LowLevelBackend = new FakePatchBackend();
                session.RegisterModAssembly(typeof(Program).Assembly, meta2);

                Assert(session.FormatLowLevelActiveBanner() == "[LOW-LEVEL MODS ACTIVE: ll_mod@2.3.4]",
                    "Unexpected banner: " + session.FormatLowLevelActiveBanner());

                Exception boom;
                try { throw new InvalidOperationException("simulated boom"); }
                catch (Exception caught) { boom = caught; }
                string crashFile = session.WriteCrashReport("UnitTest", boom);
                Assert(!string.IsNullOrEmpty(crashFile) && File.Exists(crashFile), "Crash file should be written.");
                string content = File.ReadAllText(crashFile);
                Assert(content.Contains("[LOW-LEVEL MODS ACTIVE: ll_mod@2.3.4]"), "Crash report missing Low-Level banner.");
                Assert(content.Contains("onrailed.mod.ll_mod [Postfix, priority=400] -> m.mF::aO()"), "Crash report missing scoped patch list.");
                Assert(content.Contains("Suspected Mod Assemblies in Exception"), "Crash report missing suspected mod assemblies section.");
            }
            finally
            {
                logMgr?.FlushAndClose();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static void TestLowLevelSaveDataStore()
        {
            var store = new LowLevelSaveDataStore(null);
            ILowLevelSaveDataService modA = store.CreateScopedService("mod_a");
            var participant = new TestSaveParticipant();
            using (modA.RegisterParticipant(participant))
            {
                modA.SetJson("legacy", "42");
                AssertThrows<JsonReaderException>(() => modA.SetJson("bad", "{not json"), "Invalid JSON must fail immediately.");

                Dictionary<string, JToken> exported = store.ExportForSidecar();
                Assert(participant.BeforeSaveCalls == 1, "OnBeforeSave should fire once.");
                Assert(exported.ContainsKey("mod_a"), "mod_a section missing.");

                // Save v2 round-trip through SaveSidecarMetadata
                SaveSidecarMetadata sc = SaveSidecarMetadata.Create(
                    "0.1.0", "13338815", new List<ModMetadata>(), new Dictionary<ushort, ResourceId>(), new Dictionary<int, ResourceId>(), null, exported);
                string tempFile = Path.Combine(Path.GetTempPath(), "onrailed_ll_save_" + Guid.NewGuid().ToString("N") + ".json");
                try
                {
                    sc.SaveAtomic(tempFile);
                    SaveSidecarMetadata reloaded = SaveSidecarMetadata.Load(tempFile);

                    store.ResetSessionState();
                    Assert(participant.ResetCalls == 1 && !modA.TryGetJson("tier", out _), "Reset must clear session data.");

                    store.ImportFromSidecar(reloaded.ModCustomData);
                    Assert(participant.AfterLoadCalls == 1, "OnAfterLoad should fire once.");
                    Assert(participant.LastLoadedJson != null && participant.LastLoadedJson.Contains("3"), "JSON round-trip mismatch.");
                    Assert(participant.LastLoadedBytes != null && participant.LastLoadedBytes.SequenceEqual(new byte[] { 10, 20, 30, 40 }), "Binary round-trip mismatch.");
                }
                finally
                {
                    try { File.Delete(tempFile); } catch { }
                }

                // Raw hand-written v2 JObject compatibility
                var raw = new Dictionary<string, JToken> { ["mod_a"] = JObject.Parse("{\"globalResearchTier\":7}") };
                store.ImportFromSidecar(raw);
                Assert(modA.TryGetJson("globalResearchTier", out string rawVal) && rawVal == "7", "Raw v2 object should be readable via TryGetJson.");
            }
        }

        private static void TestLowLevelInteropStore()
        {
            var store = new LowLevelInteropStore(null);
            ILowLevelInteropRegistry modA = store.CreateScopedRegistry("mod_a");
            ILowLevelInteropRegistry modB = store.CreateScopedRegistry("mod_b");

            var fnId = new ResourceId("mod_a", "sum");
            var objId = new ResourceId("mod_a", "calc");
            var mapId = new ResourceId("mod_a", "calc_map");

            AssertThrows<InvalidOperationException>(() => modB.ExportDelegate(fnId, new Func<int, int, int>((a, b) => a + b)), "Foreign namespace must throw.");
            modA.ExportDelegate(fnId, new Func<int, int, int>((a, b) => a + b));
            AssertThrows<InvalidOperationException>(() => modA.ExportDelegate(fnId, new Func<int, int, int>((a, b) => a - b)), "Duplicate endpoint must throw.");

            Assert(modB.TryImportDelegate(fnId, out Func<int, int, int> importedFn) && importedFn(3, 4) == 7, "Typed delegate import failed.");
            Assert(Equals(modB.Invoke(fnId, new object[] { 5, 6 }), 11), "Dynamic invoke failed.");

            modA.ExportObject(objId, new DummyInteropTarget());
            Assert(modB.TryImportDuckTyped(objId, out IDuckCalc objProxy), "Object duck-typed proxy failed.");
            Assert(objProxy.Add(8, 9) == 17 && objProxy.Echo("hi") == "echo:hi", "Object proxy invocation mismatch.");

            modA.ExportMap(mapId, new Dictionary<string, object>
            {
                ["Add"] = new Func<int, int, int>((a, b) => a * b),
                ["Echo"] = new Func<string, string>(s => "map:" + s)
            });
            Assert(modB.TryImportDuckTyped(mapId, out IDuckCalc mapProxy), "Map duck-typed proxy failed.");
            Assert(mapProxy.Add(3, 5) == 15 && mapProxy.Echo("ok") == "map:ok", "Map proxy invocation mismatch.");

            store.UnpublishAllForMod("mod_a");
            Assert(!modB.Contains(fnId) && !modB.Contains(objId) && !modB.Contains(mapId), "Rollback must remove all endpoints for mod_a.");
        }

        private sealed class FakeAudioBackend : IAudioBackend
        {
            public readonly bool[] Paused = new bool[3];
            public readonly bool[] Muted = new bool[3];
            public readonly float[] VanillaVolume = { 0.8f, 1.0f, 0.5f };
            public readonly float[] Multipliers = { 1.0f, 1.0f, 1.0f };
            public int PauseToggleCalls;
            public int StopAllCalls;
            public AudioBus LastStopBus;
            public bool LastStopFade;

            public AudioPlaybackHandle PlayFile(string filePath, AudioBus bus, float volume, bool loop) => AudioPlaybackHandle.Invalid;
            public bool Stop(AudioPlaybackHandle handle) => false;
            public bool SetVolume(AudioPlaybackHandle handle, float volume) => false;
            public bool IsPlaying(AudioPlaybackHandle handle) => false;
            public float GetBusVolume(AudioBus bus)
            {
                int i = (int)bus;
                if (Muted[i]) return 0f;
                float v = VanillaVolume[i] * Multipliers[i];
                if (bus == AudioBus.Atmosphere)
                {
                    if (Muted[(int)AudioBus.Music]) return 0f;
                    v *= VanillaVolume[(int)AudioBus.Music] * Multipliers[(int)AudioBus.Music];
                }
                return v;
            }
            public void SetBusPauseOverride(AudioBus bus, bool active)
            {
                Paused[(int)bus] = active;
                PauseToggleCalls++;
            }
            public void SetBusMuteOverride(AudioBus bus, bool active) => Muted[(int)bus] = active;
            public void SetBusVolumeMultiplier(AudioBus bus, float multiplier) => Multipliers[(int)bus] = multiplier;
            public void StopAllOnBus(AudioBus bus, bool allowFadeOut)
            {
                StopAllCalls++;
                LastStopBus = bus;
                LastStopFade = allowFadeOut;
            }
            public bool IsBusPaused(AudioBus bus) => Paused[(int)bus] || (bus == AudioBus.Atmosphere && Paused[(int)AudioBus.Music]);
            public bool IsBusMuted(AudioBus bus) => Muted[(int)bus] || (bus == AudioBus.Atmosphere && Muted[(int)AudioBus.Music]);
            public void DisposeAll() { }
        }

        private static void TestHighLevelAudioBusControls()
        {
            var catalog = new ModAssetCatalog(null);
            var coord = new ModAudioCoordinator(catalog, null);
            IAudioService modA = coord.CreateScopedService("mod_a");
            IAudioService modB = coord.CreateScopedService("mod_b");

            AssertThrows<ArgumentOutOfRangeException>(() => modA.PauseBus((AudioBus)99), "Invalid bus must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => modA.AddBusVolumeMultiplier(AudioBus.Music, -0.1f), "Negative multiplier must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => modA.AddBusVolumeMultiplier(AudioBus.Music, 2.5f), "Multiplier > 2 must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => modA.AddBusVolumeMultiplier(AudioBus.Music, float.NaN), "NaN multiplier must throw.");

            IDisposable prePauseA = modA.PauseBus(AudioBus.Music);
            Assert(modA.IsBusPaused(AudioBus.Music) && modA.IsBusPaused(AudioBus.Atmosphere), "Music pause must also pause child Atmosphere.");

            var backend = new FakeAudioBackend();
            coord.AttachBackend(backend);
            Assert(backend.Paused[(int)AudioBus.Music] && backend.PauseToggleCalls == 1, "Late backend attach must receive active pause override.");

            IDisposable pauseB = modB.PauseBus(AudioBus.Music);
            Assert(backend.PauseToggleCalls == 1, "Second pause lease must not redundantly toggle backend.");
            prePauseA.Dispose();
            prePauseA.Dispose();
            Assert(backend.Paused[(int)AudioBus.Music], "Bus must stay paused while modB still holds a lease.");
            pauseB.Dispose();
            Assert(!backend.Paused[(int)AudioBus.Music] && !modA.IsBusPaused(AudioBus.Music), "Bus must resume once all leases are disposed.");

            IDisposable duckA = modA.AddBusVolumeMultiplier(AudioBus.Music, 0.5f);
            IDisposable duckB = modB.AddBusVolumeMultiplier(AudioBus.Music, 0.25f);
            Assert(Math.Abs(backend.Multipliers[(int)AudioBus.Music] - 0.125f) < 1e-5f, "Ducking multipliers must compose multiplicatively.");
            Assert(Math.Abs(modA.GetBusVolume(AudioBus.Music) - 0.1f) < 1e-5f, "Effective bus volume must be 0.8 * 0.125 = 0.1.");

            IDisposable muteA = modA.MuteBus(AudioBus.Effects);
            Assert(backend.Muted[(int)AudioBus.Effects] && modB.IsBusMuted(AudioBus.Effects), "MuteBus must activate backend mute.");

            modA.StopAllOnBus(AudioBus.Music);
            Assert(backend.StopAllCalls == 1 && backend.LastStopBus == AudioBus.Music && backend.LastStopFade, "1-arg StopAllOnBus must default to fade-out.");
            modB.StopAllOnBus(AudioBus.Effects, false);
            Assert(backend.StopAllCalls == 2 && backend.LastStopBus == AudioBus.Effects && !backend.LastStopFade, "2-arg StopAllOnBus(false) must pass immediate cut.");

            coord.ReleaseAllForMod("mod_a");
            Assert(!backend.Muted[(int)AudioBus.Effects], "Rollback must unmute Effects owned by mod_a.");
            Assert(Math.Abs(backend.Multipliers[(int)AudioBus.Music] - 0.25f) < 1e-5f, "Rollback of mod_a must leave mod_b's 0.25x ducking intact.");

            coord.Shutdown();
            Assert(Math.Abs(backend.Multipliers[(int)AudioBus.Music] - 1.0f) < 1e-5f, "Shutdown must reset bus volume multiplier to 1.0.");
            duckA.Dispose();
            duckB.Dispose();
            muteA.Dispose();
        }

        private static void TestPerSaveModConfigsAndHostFollowAll()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_savecfg_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var core = new CoreConfig();
                var logMgr = LogManager.Initialize(tempDir, LogLevel.Warn, 1, null);
                var manifest = new ModManifest
                {
                    SchemaVersion = 1,
                    Id = "rewind_test",
                    Version = "0.1.0",
                    Name = "Rewind Test",
                    Environment = "both"
                };
                var mod = new DiscoveredMod(tempDir, Path.Combine(tempDir, "onrailed.mod.json"), manifest, SemVersion.Parse("0.1.0"), ModEnvironment.Both);
                var res = new ModResolutionResult(new List<DiscoveredMod> { mod }, new List<RejectedMod>(), new List<string>());
                var session = new RuntimeSession(tempDir, new SemVersion(0, 1, 0), "13338815", core, logMgr, res);
                session.SetInitializedMods(new List<ModMetadata> { mod.Metadata });

                string cfgPath = Path.Combine(tempDir, "rewind_test.json");
                var cfg = new JsonModConfig(cfgPath);
                IConfigEntry<float> historySec = cfg.Bind("Gameplay", "rewind_history_seconds", 60.0f, "Seconds", SyncPolicy.HostEnforced);
                IConfigEntry<float> seVol = cfg.Bind("Audio", "se_volume", 1.0f, "Volume", SyncPolicy.LocalOnly);
                cfg.Save();
                session.RegisterModConfig("rewind_test", cfg);

                // Enter per-save scope and edit without polluting global disk config
                session.EnterSaveConfigScope();
                Assert(session.HasActiveSaveConfigScope, "Save config scope should be active.");
                cfg.TrySetValueRespectingSaveScope(historySec, 30.0f);
                cfg.TrySetValueRespectingSaveScope(seVol, 0.5f);
                Assert(Math.Abs(historySec.Value - 30.0f) < 1e-5f, "Save-scoped value must take effect.");
                Assert(Math.Abs(seVol.Value - 0.5f) < 1e-5f, "Save-scoped LocalOnly value must take effect.");

                // Save sidecar and verify round-trip
                SaveSidecarMetadata sidecar = session.CreateSaveSidecar();
                string sidecarPath = SaveSidecarMetadata.GetSidecarPath(Path.Combine(tempDir, "slot1.sav"));
                sidecar.SaveAtomic(sidecarPath);

                // Clearing save scope must restore global defaults (60.0 / 1.0)
                session.ClearSaveConfigOverrides();
                Assert(!session.HasActiveSaveConfigScope, "Save config scope should be cleared.");
                Assert(Math.Abs(historySec.Value - 60.0f) < 1e-5f, "Global value must remain 60.0 after leaving save scope.");
                Assert(Math.Abs(seVol.Value - 1.0f) < 1e-5f, "Global LocalOnly value must remain 1.0.");

                // Reload sidecar and apply per-save overrides
                SaveSidecarMetadata reloaded = SaveSidecarMetadata.Load(sidecarPath);
                Assert(reloaded.ModConfigs != null && reloaded.ModConfigs.ContainsKey("rewind_test"), "Sidecar must persist modConfigs.");
                session.ApplySaveConfigOverrides(reloaded.ModConfigs);
                Assert(Math.Abs(historySec.Value - 30.0f) < 1e-5f && Math.Abs(seVol.Value - 0.5f) < 1e-5f,
                    "Applying reloaded sidecar modConfigs must restore both HostEnforced and LocalOnly per-save values.");

                // Host-follow-all multiplayer export must include LocalOnly entries too, and remote apply must override both!
                Dictionary<string, Dictionary<string, string>> exportedAll = session.ExportAllHostEnforcedConfigs();
                Assert(exportedAll.ContainsKey("rewind_test") &&
                       exportedAll["rewind_test"].ContainsKey("Gameplay\0rewind_history_seconds") &&
                       exportedAll["rewind_test"].ContainsKey("Audio\0se_volume"),
                    "ExportAllHostEnforcedConfigs must export all entries (including LocalOnly) for host-follow-all sync.");

                session.ClearSaveConfigOverrides();
                session.ApplyRemoteHostEnforcedConfigs(exportedAll);
                Assert(Math.Abs(historySec.Value - 30.0f) < 1e-5f && Math.Abs(seVol.Value - 0.5f) < 1e-5f,
                    "Client ApplyRemoteHostEnforcedConfigs must mirror ALL Host settings (including LocalOnly).");

                session.ClearAllRemoteConfigOverrides();
                Assert(Math.Abs(historySec.Value - 60.0f) < 1e-5f && Math.Abs(seVol.Value - 1.0f) < 1e-5f,
                    "Disconnecting must restore local values cleanly.");

                logMgr.FlushAndClose();
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static void TestModConfigUiRedesignedAndReadOnly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_ui_redesign_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var core = new CoreConfig();
                var logMgr = LogManager.Initialize(tempDir, LogLevel.Warn, 1, null);
                var manifest = new ModManifest
                {
                    SchemaVersion = 1,
                    Id = "ui_mod",
                    Version = "1.2.3",
                    Name = "UI Mod",
                    Environment = "both"
                };
                var mod = new DiscoveredMod(tempDir, Path.Combine(tempDir, "onrailed.mod.json"), manifest, SemVersion.Parse("1.2.3"), ModEnvironment.Both);
                var res = new ModResolutionResult(new List<DiscoveredMod> { mod }, new List<RejectedMod>(), new List<string>());
                var session = new RuntimeSession(tempDir, new SemVersion(0, 1, 0), "13338815", core, logMgr, res);
                session.SetInitializedMods(new List<ModMetadata> { mod.Metadata });

                var cfg = new JsonModConfig(Path.Combine(tempDir, "ui_mod.json"));
                cfg.Bind("Gameplay", "armed_window_seconds", 5.0f, "Arm window", SyncPolicy.HostEnforced);
                cfg.Bind("Audio", "se_volume", 1.0f, "SE volume", SyncPolicy.LocalOnly);
                session.RegisterModConfig("ui_mod", cfg);

                Assert(ModConfigUiGenerator.HumanizeKey("armed_window_seconds") == "Armed Window Seconds", "snake_case humanization failed.");
                Assert(ModConfigUiGenerator.HumanizeKey("se_volume") == "SE Volume", "SE acronym humanization failed.");
                Assert(ModConfigUiGenerator.FormatSliderNumberDisplay(typeof(float), 500) == "5.00", "Float slider display must format 500 -> 5.00.");
                Assert(ModConfigUiGenerator.FormatSliderNumberDisplay(typeof(int), 42) == "42", "Int slider display must remain integer.");

                string editableJson = ModConfigUiGenerator.GenerateSettingsUiJson(session, forceReadOnly: false, lobbyDirectMode: false);
                JArray.Parse(editableJson);
                Assert(editableJson.Contains(ModConfigUiGenerator.WidgetModHeader), "Must emit non-focusable OnRailedModHeader.");
                Assert(editableJson.Contains(ModConfigUiGenerator.WidgetSectionHeader), "Must emit non-focusable OnRailedSectionHeader.");
                Assert(editableJson.Contains(ModConfigUiGenerator.WidgetHelpFooter), "Must emit OnRailedHelpFooter.");
                Assert(editableJson.Contains("\"EnableUnevenScroll\":true"), "Must enable uneven scroll for styled headers.");

                // Non-host lobby read-only mode must convert every editable widget to OnRailedReadOnlyRow and omit SetFocus:menuDiv
                string roLobbyJson = ModConfigUiGenerator.GenerateSettingsUiJson(session, forceReadOnly: true, lobbyDirectMode: true);
                JArray.Parse(roLobbyJson);
                Assert(roLobbyJson.Contains(ModConfigUiGenerator.WidgetNoticeBanner), "Read-only mode must show notice banner.");
                Assert(roLobbyJson.Contains(ModConfigUiGenerator.WidgetReadOnlyRow), "Read-only mode must render OnRailedReadOnlyRow.");
                Assert(!roLobbyJson.Contains(ModConfigUiGenerator.WidgetNumber), "Read-only mode must NOT render interactive sliders.");
                Assert(!roLobbyJson.Contains("SetFocus:menuDiv"), "Lobby direct mode must omit OnFocusLose:SetFocus:menuDiv for single-ESC close.");

                logMgr.FlushAndClose();
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static void TestSegmentQueryGeometryAndCombatWire()
        {
            // 1. DistancePointToSegment2D
            float d0 = SegmentQueryGeometry.DistancePointToSegment2D(new Float3(0f, 0f, 0f), new Float3(10f, 0f, 0f), new Float3(5f, 3f, 99f), out float t0);
            Assert(Math.Abs(d0 - 3f) < 1e-4f && Math.Abs(t0 - 0.5f) < 1e-4f, "Expected midpoint perpendicular distance 3 and t=0.5.");

            float dClamp = SegmentQueryGeometry.DistancePointToSegment2D(new Float3(0f, 0f, 0f), new Float3(10f, 0f, 0f), new Float3(-4f, 0f, 0f), out float tClamp);
            Assert(Math.Abs(dClamp - 4f) < 1e-4f && tClamp == 0f, "Expected clamped start distance 4 and t=0.");

            float dZero = SegmentQueryGeometry.DistancePointToSegment2D(new Float3(2f, 2f, 0f), new Float3(2f, 2f, 0f), new Float3(5f, 6f, 0f), out float tZero);
            Assert(Math.Abs(dZero - 5f) < 1e-4f && tZero == 0f, "Expected degenerate segment distance 5.");

            // 2. GetTilesAlongSegment: horizontal beam
            List<TileCoord> horiz = SegmentQueryGeometry.GetTilesAlongSegment(new Float3(0f, 0f, 0f), new Float3(4f, 0f, 0f), 0f);
            Assert(horiz.Count == 5, "Expected 5 tiles along (0,0)->(4,0), got " + horiz.Count);
            for (int i = 0; i < 5; i++)
            {
                Assert(horiz[i].X == i && horiz[i].Y == 0, "Expected ordered tile (" + i + ",0), got " + horiz[i]);
            }

            // 3. GetTilesAlongSegment: beam with width includes adjacent rows and is monotonic from width=0
            List<TileCoord> wide = SegmentQueryGeometry.GetTilesAlongSegment(new Float3(0f, 0f, 0f), new Float3(2f, 0f, 0f), 1.5f);
            Assert(wide.Contains(new TileCoord(1, 1)) && wide.Contains(new TileCoord(1, -1)), "Wide beam should include Y=+-1 neighbors.");

            // Diagonal corner-graze monotonicity: width=0 must be a subset of width=0.001 and width=0.5
            var diagStart = new Float3(0f, 0.45f, 0f);
            var diagEnd = new Float3(2.45f, 2.9f, 0f);
            List<TileCoord> diag0 = SegmentQueryGeometry.GetTilesAlongSegment(diagStart, diagEnd, 0f);
            List<TileCoord> diagTiny = SegmentQueryGeometry.GetTilesAlongSegment(diagStart, diagEnd, 0.001f);
            List<TileCoord> diagMid = SegmentQueryGeometry.GetTilesAlongSegment(diagStart, diagEnd, 0.5f);
            for (int i = 0; i < diag0.Count; i++)
            {
                Assert(diagTiny.Contains(diag0[i]), "width=0.001 must be a superset of width=0 (missing " + diag0[i] + ").");
            }
            for (int i = 0; i < diagTiny.Count; i++)
            {
                Assert(diagMid.Contains(diagTiny[i]), "width=0.5 must be a superset of width=0.001 (missing " + diagTiny[i] + ").");
            }

            // 4. Negative/NaN width and non-finite coordinates throw
            AssertThrows<ArgumentOutOfRangeException>(() => SegmentQueryGeometry.GetTilesAlongSegment(Float3.Zero, Float3.One, -0.1f), "Negative width must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => SegmentQueryGeometry.GetTilesAlongSegment(Float3.Zero, Float3.One, float.NaN), "NaN width must throw.");
            AssertThrows<ArgumentOutOfRangeException>(() => SegmentQueryGeometry.GetTilesAlongSegment(new Float3(float.NaN, 0f, 0f), Float3.One, 0f), "NaN start must throw.");

            // 5. CombatAction player-kill wire codec round-trip & malformed rejection
            byte[] encoded = OnRailedWireProtocol.EncodePlayerKillRequest(1337);
            Assert(encoded.Length == 5, "Expected 5-byte combat player-kill payload.");
            Assert(OnRailedWireProtocol.TryDecodePlayerKillRequest(encoded, out int decodedId) && decodedId == 1337, "Failed decoding valid player-kill payload.");
            Assert(!OnRailedWireProtocol.TryDecodePlayerKillRequest(new byte[] { 1, 0, 0, 0, 0 }, out _), "EntityId 0 must be rejected.");
            Assert(!OnRailedWireProtocol.TryDecodePlayerKillRequest(new byte[] { 99, 1, 0, 0, 0 }, out _), "Unknown combat action kind must be rejected.");
            Assert(!OnRailedWireProtocol.TryDecodePlayerKillRequest(new byte[] { 1, 2, 3 }, out _), "Short payload must be rejected.");
        }

        private static void AssertThrows<T>(Action action, string message) where T : Exception
        {
            try
            {
                action();
            }
            catch (T)
            {
                return;
            }
            throw new Exception(message + " (expected " + typeof(T).Name + ")");
        }
    }
}
