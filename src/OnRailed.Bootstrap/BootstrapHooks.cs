using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Mono.Cecil;
using OnRailed.GameBridge;
using OnRailed.Runtime;

namespace OnRailed.Bootstrap
{
    internal static class BootstrapHooks
    {
        private const string BootstrapHarmonyId = "onrailed.bootstrap";

        [ThreadStatic]
        private static bool _inResolve;

        [ThreadStatic]
        private static bool _inLoadHook;

        [ThreadStatic]
        private static bool _currentCallIsUnrailedPc;

        private static volatile bool _unrailedCaptured;
        private static volatile Assembly _unrailedPcAssembly;

        private static string _gameRoot;
        private static string _coreDir;
        private static Harmony _harmony;
        private static MethodInfo _loadBytesMethod;

        internal static void ConfigurePaths(string gameRoot)
        {
            _gameRoot = gameRoot;
            _coreDir = Path.Combine(gameRoot, "onrailed", "core");
        }

        internal static Assembly ResolveCoreOrGame(object sender, ResolveEventArgs args)
        {
            if (_inResolve || args == null || string.IsNullOrEmpty(args.Name))
            {
                return null;
            }

            _inResolve = true;
            try
            {
                string simpleName = new AssemblyName(args.Name).Name;
                if (string.IsNullOrEmpty(simpleName) ||
                    simpleName.EndsWith(".resources", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                // 1. Pre-registered UnrailedPC resolution (LoadNeither context bridge)
                if (string.Equals(simpleName, "UnrailedPC", StringComparison.Ordinal))
                {
                    return _unrailedPcAssembly;
                }

                // 2. Reuse already-loaded assemblies to preserve type identity across Load/LoadFrom contexts
                Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < loaded.Length; i++)
                {
                    Assembly asm = loaded[i];
                    if (string.Equals(asm.GetName().Name, simpleName, StringComparison.OrdinalIgnoreCase))
                    {
                        return asm;
                    }
                }

                // 3. Probe onrailed\core\<name>.dll
                if (!string.IsNullOrEmpty(_coreDir))
                {
                    string candidate = Path.Combine(_coreDir, simpleName + ".dll");
                    if (File.Exists(candidate))
                    {
                        return Assembly.LoadFrom(candidate);
                    }
                }

                return null;
            }
            catch (Exception ex)
            {
                BootstrapLog.Warn("Bootstrap", "AssemblyResolve failed for '" + args.Name + "': " + ex.Message);
                return null;
            }
            finally
            {
                _inResolve = false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void InstallHooks()
        {
            _harmony = new Harmony(BootstrapHarmonyId);

            MethodInfo addResolve = typeof(AppDomain).GetEvent("AssemblyResolve").GetAddMethod();
            _harmony.Patch(
                addResolve,
                prefix: new HarmonyMethod(typeof(BootstrapHooks), nameof(OnAddAssemblyResolvePrefix)));

            _loadBytesMethod = typeof(Assembly).GetMethod(
                "Load",
                BindingFlags.Public | BindingFlags.Static,
                null,
                new[] { typeof(byte[]) },
                null);

            _harmony.Patch(
                _loadBytesMethod,
                prefix: new HarmonyMethod(typeof(BootstrapHooks), nameof(OnAssemblyLoadBytesPrefix)),
                postfix: new HarmonyMethod(typeof(BootstrapHooks), nameof(OnAssemblyLoadBytesPostfix)));

            BootstrapLog.Info(
                "Bootstrap",
                "Installed HarmonyX bootstrap hooks (AppDomain.add_AssemblyResolve & Assembly.Load(byte[])).");
        }

        private static bool OnAddAssemblyResolvePrefix(ResolveEventHandler __0)
        {
            try
            {
                string declAsm = __0 != null &&
                                 __0.Method != null &&
                                 __0.Method.DeclaringType != null
                    ? __0.Method.DeclaringType.Assembly.GetName().Name
                    : null;

                if (string.Equals(declAsm, "UnrailedObfuscator", StringComparison.Ordinal))
                {
                    BootstrapLog.Info(
                        "Bootstrap",
                        "Suppressed poisoned AppDomain.add_AssemblyResolve from UnrailedObfuscator (return false).");
                    return false;
                }
            }
            catch (Exception ex)
            {
                BootstrapLog.Warn("Bootstrap", "Error inspecting add_AssemblyResolve handler: " + ex.Message);
            }

            return true;
        }

        private static void OnAssemblyLoadBytesPrefix(byte[] __0)
        {
            _currentCallIsUnrailedPc = false;
            if (_unrailedCaptured || _inLoadHook || __0 == null)
            {
                return;
            }

            _inLoadHook = true;
            try
            {
                using (var ms = new MemoryStream(__0, writable: false))
                using (AssemblyDefinition asmDef = AssemblyDefinition.ReadAssembly(ms))
                {
                    if (string.Equals(asmDef.Name.Name, "UnrailedPC", StringComparison.Ordinal))
                    {
                        _currentCallIsUnrailedPc = true;
                        int totalTypes = CountTypesRecursive(asmDef.MainModule.Types);
                        BootstrapLog.Info(
                            "Bootstrap",
                            "Detected in-memory UnrailedPC via Mono.Cecil (" +
                            totalTypes + " types, " +
                            __0.Length + " bytes).");
                    }
                }
            }
            catch (Exception ex)
            {
                BootstrapLog.Warn("Bootstrap", "Mono.Cecil inspection skipped for byte[] assembly: " + ex.Message);
            }
            finally
            {
                _inLoadHook = false;
            }
        }

        private static void OnAssemblyLoadBytesPostfix(Assembly __result)
        {
            if (!_currentCallIsUnrailedPc || _unrailedCaptured || __result == null)
            {
                return;
            }

            _currentCallIsUnrailedPc = false;
            _unrailedCaptured = true;

            // Step A: Pre-register UnrailedPC in Bootstrap AssemblyResolve before booting mods
            _unrailedPcAssembly = __result;
            BootstrapLog.Info(
                "Bootstrap",
                "Pre-registered UnrailedPC in Bootstrap AssemblyResolve (" + __result.FullName + ").");

            // Step B: Unpatch Assembly.Load(byte[]) immediately (one-shot)
            _harmony.Unpatch(_loadBytesMethod, HarmonyPatchType.All, BootstrapHarmonyId);
            BootstrapLog.Info(
                "Bootstrap",
                "Unpatched Assembly.Load(byte[]) one-shot hook (" + BootstrapHarmonyId + ").");

            // Step C: Boot OnRailed.Runtime & OnRailed.GameBridge (NoInlining keeps early JIT clean)
            BootRuntime(_gameRoot, __result);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void BootRuntime(string gameRoot, Assembly unrailedPcAssembly)
        {
            try
            {
                RuntimeSession session = OnRailedRuntimeHost.PrepareSession(gameRoot, BootstrapLog.DrainBufferedLines());
                BootstrapLog.AttachSink((level, source, message, ex) =>
                {
                    OnRailed.Api.LogLevel parsed = OnRailed.Api.LogLevel.Info;
                    Enum.TryParse(level, ignoreCase: true, out parsed);
                    session.LogManager.Write(parsed, source, message, ex);
                });
                try
                {
                    OnRailedGameBridge.Initialize(session, unrailedPcAssembly);
                    OnRailedRuntimeHost.LoadAndInitializeMods(session);
                }
                catch (Exception ex)
                {
                    session.CreateLogger("Bootstrap").Fatal("Failed during GameBridge/mod initialization.", ex);
                    session.WriteCrashReport("Bootstrap.BootRuntime", ex);
                }
            }
            catch (Exception ex)
            {
                BootstrapLog.FlushFallback(ex);
            }
        }

        private static int CountTypesRecursive(Mono.Collections.Generic.Collection<TypeDefinition> types)
        {
            int count = 0;
            for (int i = 0; i < types.Count; i++)
            {
                count++;
                TypeDefinition typeDef = types[i];
                if (typeDef.HasNestedTypes)
                {
                    count += CountTypesRecursive(typeDef.NestedTypes);
                }
            }
            return count;
        }
    }
}
