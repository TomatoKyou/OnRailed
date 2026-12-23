using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OnRailed.Api;
using OnRailed.Api.Config;
using OnRailed.Api.Events;
using OnRailed.Api.Services;
using OnRailed.Runtime.Config;
using OnRailed.Runtime.Events;
using OnRailed.Runtime.Loader;
using OnRailed.Runtime.Manifest;
using OnRailed.Runtime.Services;
using OnRailed.Runtime.Symbols;
using OnRailed.Runtime.Versioning;

namespace OnRailed.Runtime.Tests
{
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
    }
}
