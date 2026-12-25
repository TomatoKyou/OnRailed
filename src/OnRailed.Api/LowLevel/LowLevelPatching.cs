using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;

namespace OnRailed.Api.LowLevel
{
    /// <summary>
    /// Opaque handle representing a scoped Harmony patch applied through <see cref="ILowLevelPatchService"/>.
    /// </summary>
    public struct LowLevelPatchHandle : IEquatable<LowLevelPatchHandle>
    {
        /// <summary>Gets the framework-assigned numeric handle identifier.</summary>
        public long Id { get; }

        /// <summary>Gets whether this handle refers to a registered patch operation.</summary>
        public bool IsValid
        {
            get { return Id > 0; }
        }

        /// <summary>Initializes a new <see cref="LowLevelPatchHandle"/>.</summary>
        /// <param name="id">Positive handle identifier.</param>
        public LowLevelPatchHandle(long id)
        {
            Id = id;
        }

        /// <inheritdoc />
        public bool Equals(LowLevelPatchHandle other)
        {
            return Id == other.Id;
        }

        /// <inheritdoc />
        public override bool Equals(object obj)
        {
            return obj is LowLevelPatchHandle other && Equals(other);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            return Id.GetHashCode();
        }
    }

    /// <summary>
    /// Immutable Harmony patch specification used with <see cref="ILowLevelPatchService.Patch"/>.
    /// </summary>
    public sealed class LowLevelPatchSpec
    {
        /// <summary>Gets the optional static Prefix patch method.</summary>
        public MethodInfo Prefix { get; }

        /// <summary>Gets the optional static Postfix patch method.</summary>
        public MethodInfo Postfix { get; }

        /// <summary>Gets the optional static IL Transpiler patch method.</summary>
        public MethodInfo Transpiler { get; }

        /// <summary>Gets the optional static Finalizer patch method.</summary>
        public MethodInfo Finalizer { get; }

        /// <summary>Gets the Harmony priority value (higher runs first; default 400 = Normal).</summary>
        public int Priority { get; }

        /// <summary>Gets Harmony IDs that this patch should execute before.</summary>
        public IReadOnlyList<string> Before { get; }

        /// <summary>Gets Harmony IDs that this patch should execute after.</summary>
        public IReadOnlyList<string> After { get; }

        private LowLevelPatchSpec(Builder builder)
        {
            Prefix = builder.Prefix;
            Postfix = builder.Postfix;
            Transpiler = builder.Transpiler;
            Finalizer = builder.Finalizer;
            Priority = builder.Priority;
            Before = new ReadOnlyCollection<string>(new List<string>(builder.Before));
            After = new ReadOnlyCollection<string>(new List<string>(builder.After));
        }

        /// <summary>
        /// Fluent builder for creating validated <see cref="LowLevelPatchSpec"/> instances.
        /// </summary>
        public sealed class Builder
        {
            internal MethodInfo Prefix { get; private set; }
            internal MethodInfo Postfix { get; private set; }
            internal MethodInfo Transpiler { get; private set; }
            internal MethodInfo Finalizer { get; private set; }
            internal int Priority { get; private set; } = 400;
            internal List<string> Before { get; } = new List<string>();
            internal List<string> After { get; } = new List<string>();

            /// <summary>Sets the static Prefix patch method.</summary>
            /// <param name="prefix">Static non-generic-definition method.</param>
            /// <returns>This builder.</returns>
            public Builder WithPrefix(MethodInfo prefix)
            {
                ValidatePatchMethod(prefix, nameof(prefix));
                Prefix = prefix;
                return this;
            }

            /// <summary>Sets the static Postfix patch method.</summary>
            /// <param name="postfix">Static non-generic-definition method.</param>
            /// <returns>This builder.</returns>
            public Builder WithPostfix(MethodInfo postfix)
            {
                ValidatePatchMethod(postfix, nameof(postfix));
                Postfix = postfix;
                return this;
            }

            /// <summary>Sets the static IL Transpiler patch method.</summary>
            /// <param name="transpiler">Static non-generic-definition method.</param>
            /// <returns>This builder.</returns>
            public Builder WithTranspiler(MethodInfo transpiler)
            {
                ValidatePatchMethod(transpiler, nameof(transpiler));
                Transpiler = transpiler;
                return this;
            }

            /// <summary>Sets the static Finalizer patch method.</summary>
            /// <param name="finalizer">Static non-generic-definition method.</param>
            /// <returns>This builder.</returns>
            public Builder WithFinalizer(MethodInfo finalizer)
            {
                ValidatePatchMethod(finalizer, nameof(finalizer));
                Finalizer = finalizer;
                return this;
            }

            /// <summary>Sets the Harmony execution priority (default 400).</summary>
            /// <param name="priority">Harmony numeric priority value.</param>
            /// <returns>This builder.</returns>
            public Builder WithPriority(int priority)
            {
                Priority = priority;
                return this;
            }

            /// <summary>Adds a Harmony ID that this patch requests to run before.</summary>
            /// <param name="harmonyId">Non-empty Harmony ID.</param>
            /// <returns>This builder.</returns>
            public Builder AddBefore(string harmonyId)
            {
                if (string.IsNullOrWhiteSpace(harmonyId))
                {
                    throw new ArgumentException("harmonyId must be non-empty.", nameof(harmonyId));
                }
                Before.Add(harmonyId.Trim());
                return this;
            }

            /// <summary>Adds a Harmony ID that this patch requests to run after.</summary>
            /// <param name="harmonyId">Non-empty Harmony ID.</param>
            /// <returns>This builder.</returns>
            public Builder AddAfter(string harmonyId)
            {
                if (string.IsNullOrWhiteSpace(harmonyId))
                {
                    throw new ArgumentException("harmonyId must be non-empty.", nameof(harmonyId));
                }
                After.Add(harmonyId.Trim());
                return this;
            }

            /// <summary>Builds and validates the immutable <see cref="LowLevelPatchSpec"/>.</summary>
            /// <returns>The constructed specification.</returns>
            public LowLevelPatchSpec Build()
            {
                if (Prefix == null && Postfix == null && Transpiler == null && Finalizer == null)
                {
                    throw new InvalidOperationException("LowLevelPatchSpec requires at least one of Prefix, Postfix, Transpiler, or Finalizer.");
                }
                return new LowLevelPatchSpec(this);
            }

            private static void ValidatePatchMethod(MethodInfo method, string paramName)
            {
                if (method == null)
                {
                    throw new ArgumentNullException(paramName);
                }
                if (!method.IsStatic || method.IsGenericMethodDefinition)
                {
                    throw new ArgumentException("Harmony patch method must be static and not a generic method definition.", paramName);
                }
            }
        }
    }

    /// <summary>
    /// Diagnostic record describing an active scoped Harmony patch applied by a Low-Level mod.
    /// </summary>
    public sealed class LowLevelPatchInfo
    {
        /// <summary>Gets the owning mod identifier.</summary>
        public string OwnerModId { get; }

        /// <summary>Gets the scoped Harmony ID (<c>onrailed.mod.&lt;mod_id&gt;</c>).</summary>
        public string HarmonyId { get; }

        /// <summary>Gets the patched target method or constructor.</summary>
        public MethodBase TargetMethod { get; }

        /// <summary>Gets a comma-separated description of active patch kinds (e.g. <c>Prefix, Postfix</c>).</summary>
        public string PatchKinds { get; }

        /// <summary>Gets the configured Harmony priority value.</summary>
        public int Priority { get; }

        /// <summary>Initializes a new <see cref="LowLevelPatchInfo"/> instance.</summary>
        /// <param name="ownerModId">Owning mod ID.</param>
        /// <param name="harmonyId">Scoped Harmony ID.</param>
        /// <param name="targetMethod">Patched target method.</param>
        /// <param name="patchKinds">Comma-separated patch kind list.</param>
        /// <param name="priority">Harmony priority.</param>
        public LowLevelPatchInfo(
            string ownerModId,
            string harmonyId,
            MethodBase targetMethod,
            string patchKinds,
            int priority)
        {
            OwnerModId = ownerModId ?? string.Empty;
            HarmonyId = harmonyId ?? string.Empty;
            TargetMethod = targetMethod;
            PatchKinds = patchKinds ?? string.Empty;
            Priority = priority;
        }
    }

    /// <summary>
    /// Mod-scoped Harmony patch service enforcing fail-closed protection over OnRailed safety isolation hooks.
    /// </summary>
    public interface ILowLevelPatchService
    {
        /// <summary>Gets the scoped Harmony ID (<c>onrailed.mod.&lt;mod_id&gt;</c>) managed by this instance.</summary>
        string HarmonyId { get; }

        /// <summary>
        /// Applies a scoped Harmony patch to <paramref name="target"/> and logs any conflict ordering with existing patches.
        /// Throws <see cref="UnauthorizedAccessException"/> if <paramref name="target"/> belongs to OnRailed safety isolation or core assemblies.
        /// </summary>
        /// <param name="target">Target method or constructor to patch.</param>
        /// <param name="spec">Validated patch specification.</param>
        /// <returns>Handle that can remove this patch later.</returns>
        LowLevelPatchHandle Patch(MethodBase target, LowLevelPatchSpec spec);

        /// <summary>Removes a previously applied patch belonging to this mod.</summary>
        /// <param name="handle">Patch handle returned by <see cref="Patch"/>.</param>
        /// <returns><c>true</c> if the patch was found and removed; otherwise <c>false</c>.</returns>
        bool Unpatch(LowLevelPatchHandle handle);

        /// <summary>Removes all scoped Harmony patches applied by this mod.</summary>
        /// <returns>Number of patch registrations removed.</returns>
        int UnpatchAll();

        /// <summary>Gets a snapshot of all currently active scoped patches applied by this mod.</summary>
        /// <returns>Read-only list of active patch records.</returns>
        IReadOnlyList<LowLevelPatchInfo> GetAppliedPatches();
    }
}
