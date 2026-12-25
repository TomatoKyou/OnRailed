using System;
using System.Reflection;
using HarmonyLib;
using OnRailed.Api;

namespace OnRailed.GameBridge
{
    internal static class MethodLookup
    {
        internal static MethodInfo FindMethod(
            Assembly asm,
            string typeName,
            string methodName,
            bool isStatic,
            Type returnType,
            params Type[] parameterTypes)
        {
            Type type = asm.GetType(typeName, throwOnError: false);
            if (type == null)
            {
                return null;
            }

            BindingFlags flags = (isStatic ? BindingFlags.Static : BindingFlags.Instance) |
                                 BindingFlags.Public |
                                 BindingFlags.NonPublic |
                                 BindingFlags.DeclaredOnly;

            MethodInfo[] methods = type.GetMethods(flags);
            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo m = methods[i];
                if (!string.Equals(m.Name, methodName, StringComparison.Ordinal))
                {
                    continue;
                }

                if (returnType != null && m.ReturnType != returnType)
                {
                    continue;
                }

                ParameterInfo[] ps = m.GetParameters();
                if (ps.Length != parameterTypes.Length)
                {
                    continue;
                }

                bool match = true;
                for (int j = 0; j < ps.Length; j++)
                {
                    if (parameterTypes[j] != null && ps[j].ParameterType != parameterTypes[j])
                    {
                        match = false;
                        break;
                    }
                }

                if (match)
                {
                    return m;
                }
            }

            return null;
        }

        internal static bool TryPatch(
            Harmony harmony,
            MethodBase target,
            HarmonyMethod prefix,
            HarmonyMethod postfix,
            IModLogger logger,
            string description,
            HarmonyMethod finalizer = null,
            HarmonyMethod transpiler = null)
        {
            if (target == null)
            {
                logger?.Warn("Patch skipped (target method not found): " + description);
                return false;
            }

            try
            {
                harmony.Patch(target, prefix: prefix, postfix: postfix, transpiler: transpiler, finalizer: finalizer, ilmanipulator: null);
                logger?.Info("Patched: " + description);
                return true;
            }
            catch (Exception ex)
            {
                logger?.Error("Patch failed: " + description, ex);
                return false;
            }
        }
    }
}
