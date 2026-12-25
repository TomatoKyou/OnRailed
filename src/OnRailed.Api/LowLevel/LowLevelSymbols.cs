using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;

namespace OnRailed.Api.LowLevel
{
    /// <summary>
    /// Immutable metadata description of a method call instruction discovered during static IL inspection.
    /// </summary>
    public sealed class InspectedCallTarget
    {
        /// <summary>Gets the declaring CLR full type name of the called method.</summary>
        public string DeclaringTypeFullName { get; }

        /// <summary>Gets the called method name (or <c>.ctor</c> / <c>.cctor</c>).</summary>
        public string MethodName { get; }

        /// <summary>Gets the return CLR full type name of the called method.</summary>
        public string ReturnTypeFullName { get; }

        /// <summary>Gets the ordered parameter CLR full type names of the called method.</summary>
        public IReadOnlyList<string> ParameterTypeFullNames { get; }

        /// <summary>Initializes a new <see cref="InspectedCallTarget"/> instance.</summary>
        /// <param name="declaringTypeFullName">Declaring type full name.</param>
        /// <param name="methodName">Method name.</param>
        /// <param name="returnTypeFullName">Return type full name.</param>
        /// <param name="parameterTypeFullNames">Ordered parameter type full names.</param>
        public InspectedCallTarget(
            string declaringTypeFullName,
            string methodName,
            string returnTypeFullName,
            IEnumerable<string> parameterTypeFullNames)
        {
            DeclaringTypeFullName = declaringTypeFullName ?? string.Empty;
            MethodName = methodName ?? string.Empty;
            ReturnTypeFullName = returnTypeFullName ?? string.Empty;
            var list = parameterTypeFullNames != null ? new List<string>(parameterTypeFullNames) : new List<string>();
            ParameterTypeFullNames = new ReadOnlyCollection<string>(list);
        }
    }

    /// <summary>
    /// Immutable metadata description of a field load or store instruction discovered during static IL inspection.
    /// </summary>
    public sealed class InspectedFieldAccess
    {
        /// <summary>Gets the declaring CLR full type name of the accessed field.</summary>
        public string DeclaringTypeFullName { get; }

        /// <summary>Gets the accessed field name.</summary>
        public string FieldName { get; }

        /// <summary>Gets the CLR full type name of the field.</summary>
        public string FieldTypeFullName { get; }

        /// <summary>Gets whether the instruction writes to the field (<c>stfld</c>/<c>stsfld</c>).</summary>
        public bool IsWrite { get; }

        /// <summary>Initializes a new <see cref="InspectedFieldAccess"/> instance.</summary>
        /// <param name="declaringTypeFullName">Declaring type full name.</param>
        /// <param name="fieldName">Field name.</param>
        /// <param name="fieldTypeFullName">Field type full name.</param>
        /// <param name="isWrite"><c>true</c> for writes; <c>false</c> for reads or address loads.</param>
        public InspectedFieldAccess(
            string declaringTypeFullName,
            string fieldName,
            string fieldTypeFullName,
            bool isWrite)
        {
            DeclaringTypeFullName = declaringTypeFullName ?? string.Empty;
            FieldName = fieldName ?? string.Empty;
            FieldTypeFullName = fieldTypeFullName ?? string.Empty;
            IsWrite = isWrite;
        }
    }

    /// <summary>
    /// Read-only static metadata view of a CLR field (never executes type initializers).
    /// </summary>
    public interface IInspectedField
    {
        /// <summary>Gets the declaring type full name.</summary>
        string DeclaringTypeFullName { get; }

        /// <summary>Gets the field name.</summary>
        string Name { get; }

        /// <summary>Gets the field CLR type full name.</summary>
        string FieldTypeFullName { get; }

        /// <summary>Gets whether the field is static.</summary>
        bool IsStatic { get; }

        /// <summary>Gets whether the field is public.</summary>
        bool IsPublic { get; }
    }

    /// <summary>
    /// Read-only static metadata and IL summary view of a CLR method or constructor (never executes type initializers).
    /// </summary>
    public interface IInspectedMethod
    {
        /// <summary>Gets the declaring type full name.</summary>
        string DeclaringTypeFullName { get; }

        /// <summary>Gets the method name (or <c>.ctor</c> / <c>.cctor</c>).</summary>
        string Name { get; }

        /// <summary>Gets the return CLR type full name.</summary>
        string ReturnTypeFullName { get; }

        /// <summary>Gets whether the method is static.</summary>
        bool IsStatic { get; }

        /// <summary>Gets whether the method is public.</summary>
        bool IsPublic { get; }

        /// <summary>Gets whether the method is virtual.</summary>
        bool IsVirtual { get; }

        /// <summary>Gets whether the member is a constructor.</summary>
        bool IsConstructor { get; }

        /// <summary>Gets the ordered parameter CLR type full names.</summary>
        IReadOnlyList<string> ParameterTypeFullNames { get; }

        /// <summary>Gets the distinct string literals loaded via <c>ldstr</c> in the method body.</summary>
        IReadOnlyList<string> StringLiterals { get; }

        /// <summary>Gets outgoing <c>call</c>, <c>callvirt</c>, and <c>newobj</c> targets referenced in the body.</summary>
        IReadOnlyList<InspectedCallTarget> OutgoingCalls { get; }

        /// <summary>Gets field loads and stores referenced in the body.</summary>
        IReadOnlyList<InspectedFieldAccess> FieldAccesses { get; }

        /// <summary>Gets the IL instruction count of the method body (0 when abstract or extern).</summary>
        int InstructionCount { get; }
    }

    /// <summary>
    /// Read-only static metadata view of a CLR type in <c>UnrailedPC</c> (never executes type initializers).
    /// </summary>
    public interface IInspectedType
    {
        /// <summary>Gets the full CLR type name (nested types use <c>+</c>).</summary>
        string FullName { get; }

        /// <summary>Gets the namespace name (empty for nested or global types).</summary>
        string Namespace { get; }

        /// <summary>Gets the simple type name.</summary>
        string Name { get; }

        /// <summary>Gets the base CLR type full name, or empty for interfaces and <see cref="object"/>.</summary>
        string BaseTypeFullName { get; }

        /// <summary>Gets whether the type is an enum.</summary>
        bool IsEnum { get; }

        /// <summary>Gets whether the type is a value type.</summary>
        bool IsValueType { get; }

        /// <summary>Gets whether the type is an interface.</summary>
        bool IsInterface { get; }

        /// <summary>Gets whether the type is abstract.</summary>
        bool IsAbstract { get; }

        /// <summary>Gets whether the type is sealed.</summary>
        bool IsSealed { get; }

        /// <summary>Gets implemented interface full names.</summary>
        IReadOnlyList<string> InterfaceFullNames { get; }

        /// <summary>Gets declared fields of the type.</summary>
        IReadOnlyList<IInspectedField> Fields { get; }

        /// <summary>Gets declared methods and constructors of the type.</summary>
        IReadOnlyList<IInspectedMethod> Methods { get; }
    }

    /// <summary>
    /// Read-only static metadata inspection view passed to <see cref="CustomSymbolAnchor.Analyze"/>.
    /// Backed by static PE metadata so inspecting types never triggers static constructors (<c>.cctor</c>).
    /// </summary>
    public interface ISymbolInspectionContext
    {
        /// <summary>Gets the active game Steam BuildID.</summary>
        string GameBuildId { get; }

        /// <summary>Gets the SHA-256 hex digest of the decrypted <c>UnrailedPC</c> assembly bytes.</summary>
        string AssemblySha256 { get; }

        /// <summary>Gets all types (including nested types) in the game assembly.</summary>
        IReadOnlyList<IInspectedType> Types { get; }

        /// <summary>Attempts to locate an inspected type by its full CLR name.</summary>
        /// <param name="fullName">Full CLR type name (nested types delimited by <c>+</c>).</param>
        /// <param name="type">Receives the matching inspected type if found.</param>
        /// <returns><c>true</c> if found; otherwise <c>false</c>.</returns>
        bool TryGetType(string fullName, out IInspectedType type);

        /// <summary>Finds all methods whose bodies contain a string literal matching the supplied substring.</summary>
        /// <param name="literalSubstring">Case-sensitive substring to match against <c>ldstr</c> operands.</param>
        /// <returns>Matching inspected methods (empty if none).</returns>
        IReadOnlyList<IInspectedMethod> FindMethodsContainingString(string literalSubstring);
    }

    /// <summary>
    /// Output sink used by <see cref="CustomSymbolAnchor.Analyze"/> to record resolved logical symbol keys.
    /// </summary>
    public interface ISymbolAnchorOutput
    {
        /// <summary>Records a resolved CLR type binding.</summary>
        /// <param name="key">Mod-local logical symbol key.</param>
        /// <param name="clrFullName">Full CLR type name in the game assembly.</param>
        void RecordType(string key, string clrFullName);

        /// <summary>Records a resolved method or constructor binding.</summary>
        /// <param name="key">Mod-local logical symbol key.</param>
        /// <param name="method">Inspected method definition to bind.</param>
        void RecordMethod(string key, IInspectedMethod method);

        /// <summary>Records a resolved field binding.</summary>
        /// <param name="key">Mod-local logical symbol key.</param>
        /// <param name="field">Inspected field definition to bind.</param>
        void RecordField(string key, IInspectedField field);
    }

    /// <summary>
    /// Base class for mod-defined static IL symbol anchors resolved without triggering game type initializers.
    /// Results are cached per BuildID and assembly SHA-256 in <c>onrailed/bindings/&lt;build_id&gt;.mod.&lt;mod_id&gt;.json</c>.
    /// </summary>
    public abstract class CustomSymbolAnchor
    {
        /// <summary>Gets the stable unique identifier for this anchor within the owning mod.</summary>
        public abstract string AnchorId { get; }

        /// <summary>Gets the schema version for this anchor. Increment to invalidate cached results after anchor logic changes.</summary>
        public virtual int SchemaVersion
        {
            get { return 1; }
        }

        /// <summary>
        /// Inspects static game metadata and records resolved symbol keys into <paramref name="output"/>.
        /// </summary>
        /// <param name="context">Read-only metadata inspection context.</param>
        /// <param name="output">Output sink for resolved type, method, and field bindings.</param>
        public abstract void Analyze(ISymbolInspectionContext context, ISymbolAnchorOutput output);
    }

    /// <summary>
    /// Low-level symbol resolver providing access to OnRailed's resolved bindings, session entity/wagon IDs,
    /// and mod-registered <see cref="CustomSymbolAnchor"/> analyzers.
    /// </summary>
    public interface ILowLevelSymbolResolver
    {
        /// <summary>Gets the live loaded <c>UnrailedPC</c> assembly.</summary>
        Assembly GameAssembly { get; }

        /// <summary>Gets the active game Steam BuildID.</summary>
        string GameBuildId { get; }

        /// <summary>Gets all known logical type symbol keys.</summary>
        IReadOnlyCollection<string> KnownTypeKeys { get; }

        /// <summary>Gets all known logical method symbol keys.</summary>
        IReadOnlyCollection<string> KnownMethodKeys { get; }

        /// <summary>Gets all known logical field symbol keys.</summary>
        IReadOnlyCollection<string> KnownFieldKeys { get; }

        /// <summary>Attempts to resolve a logical type key from mod anchors or core bindings.</summary>
        /// <param name="symbolKey">Logical symbol key.</param>
        /// <param name="type">Receives the resolved CLR <see cref="Type"/>.</param>
        /// <returns><c>true</c> if resolved; otherwise <c>false</c>.</returns>
        bool TryResolveType(string symbolKey, out Type type);

        /// <summary>Attempts to resolve a logical method or constructor key from mod anchors or core bindings.</summary>
        /// <param name="symbolKey">Logical symbol key.</param>
        /// <param name="method">Receives the resolved <see cref="MethodBase"/>.</param>
        /// <returns><c>true</c> if resolved; otherwise <c>false</c>.</returns>
        bool TryResolveMethod(string symbolKey, out MethodBase method);

        /// <summary>Attempts to resolve a logical field key from mod anchors or core bindings.</summary>
        /// <param name="symbolKey">Logical symbol key.</param>
        /// <param name="field">Receives the resolved <see cref="FieldInfo"/>.</param>
        /// <returns><c>true</c> if resolved; otherwise <c>false</c>.</returns>
        bool TryResolveField(string symbolKey, out FieldInfo field);

        /// <summary>Attempts to resolve a vanilla wagon CLR type by canonical wagon key (e.g. <c>box</c>, <c>crafting</c>, <c>tank</c>).</summary>
        /// <param name="vanillaWagonKey">Vanilla wagon key from the symbol map.</param>
        /// <param name="wagonClrType">Receives the resolved CLR <see cref="Type"/>.</param>
        /// <returns><c>true</c> if resolved; otherwise <c>false</c>.</returns>
        bool TryResolveWagonType(string vanillaWagonKey, out Type wagonClrType);

        /// <summary>Attempts to retrieve the session virtual <c>H.HH</c> byte (<c>32..191</c>) allocated for a custom wagon.</summary>
        /// <param name="customWagonId">Registered custom wagon identifier.</param>
        /// <param name="virtualWagonByte">Receives the virtual enum byte value.</param>
        /// <returns><c>true</c> if allocated; otherwise <c>false</c>.</returns>
        bool TryGetVirtualWagonByte(ResourceId customWagonId, out byte virtualWagonByte);

        /// <summary>Attempts to retrieve the session virtual <c>H.HH</c> byte (<c>192..254</c>) allocated for a wagon module.</summary>
        /// <param name="moduleId">Registered wagon module identifier.</param>
        /// <param name="virtualModuleByte">Receives the virtual enum byte value.</param>
        /// <returns><c>true</c> if allocated; otherwise <c>false</c>.</returns>
        bool TryGetVirtualModuleByte(ResourceId moduleId, out byte virtualModuleByte);

        /// <summary>Attempts to retrieve the session replication <see cref="ushort"/> network ID (<c>4096..65535</c>) for a custom entity.</summary>
        /// <param name="entityId">Registered replicable entity identifier.</param>
        /// <param name="networkId">Receives the assigned network ID.</param>
        /// <returns><c>true</c> if assigned; otherwise <c>false</c>.</returns>
        bool TryGetEntityNetworkId(ResourceId entityId, out ushort networkId);

        /// <summary>
        /// Registers and immediately resolves (or loads from cache) a mod-defined <see cref="CustomSymbolAnchor"/>.
        /// </summary>
        /// <param name="anchor">Custom anchor analyzer instance.</param>
        void RegisterAnchor(CustomSymbolAnchor anchor);
    }
}
