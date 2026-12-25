using System;
using System.Collections.Generic;

namespace OnRailed.Api.LowLevel
{
    /// <summary>
    /// Decoupled, <see cref="ResourceId"/>-keyed cross-mod interop service complementing typed <c>context.Services</c>.
    /// Enables mods without shared DLL references to exchange delegates, contract dictionaries, and duck-typed interface proxies.
    /// </summary>
    public interface ILowLevelInteropRegistry
    {
        /// <summary>Exports a delegate endpoint under this mod's namespace.</summary>
        /// <param name="endpointId">Unique endpoint ID (namespace must equal the owning mod ID).</param>
        /// <param name="handler">Non-null delegate to export.</param>
        void ExportDelegate(ResourceId endpointId, Delegate handler);

        /// <summary>Exports a dictionary-based contract map under this mod's namespace.</summary>
        /// <param name="endpointId">Unique endpoint ID (namespace must equal the owning mod ID).</param>
        /// <param name="contractMap">Non-null key/value contract dictionary.</param>
        void ExportMap(ResourceId endpointId, IReadOnlyDictionary<string, object> contractMap);

        /// <summary>Exports an arbitrary object instance under this mod's namespace for duck-typed proxy binding.</summary>
        /// <param name="endpointId">Unique endpoint ID (namespace must equal the owning mod ID).</param>
        /// <param name="serviceObject">Non-null object instance.</param>
        void ExportObject(ResourceId endpointId, object serviceObject);

        /// <summary>Checks whether an endpoint with the specified identifier is currently exported.</summary>
        /// <param name="endpointId">Endpoint identifier to query.</param>
        /// <returns><c>true</c> if present; otherwise <c>false</c>.</returns>
        bool Contains(ResourceId endpointId);

        /// <summary>Attempts to retrieve an exported raw delegate.</summary>
        /// <param name="endpointId">Endpoint identifier.</param>
        /// <param name="handler">Receives the exported delegate if found.</param>
        /// <returns><c>true</c> if a delegate endpoint exists; otherwise <c>false</c>.</returns>
        bool TryImportDelegate(ResourceId endpointId, out Delegate handler);

        /// <summary>Attempts to retrieve or signature-adapt an exported delegate to <typeparamref name="TDelegate"/>.</summary>
        /// <typeparam name="TDelegate">Target delegate type.</typeparam>
        /// <param name="endpointId">Endpoint identifier.</param>
        /// <param name="typedDelegate">Receives the adapted delegate instance if compatible.</param>
        /// <returns><c>true</c> if found and signature-compatible; otherwise <c>false</c>.</returns>
        bool TryImportDelegate<TDelegate>(ResourceId endpointId, out TDelegate typedDelegate) where TDelegate : class;

        /// <summary>Attempts to retrieve an exported contract dictionary.</summary>
        /// <param name="endpointId">Endpoint identifier.</param>
        /// <param name="contractMap">Receives the exported dictionary if found.</param>
        /// <returns><c>true</c> if a map endpoint exists; otherwise <c>false</c>.</returns>
        bool TryImportMap(ResourceId endpointId, out IReadOnlyDictionary<string, object> contractMap);

        /// <summary>
        /// Attempts to bind an exported object or contract dictionary to a consumer-defined interface <typeparamref name="TInterface"/>
        /// using a runtime-emitted duck-typed proxy.
        /// </summary>
        /// <typeparam name="TInterface">Visible public interface type declared by the consuming mod.</typeparam>
        /// <param name="endpointId">Endpoint identifier.</param>
        /// <param name="proxy">Receives the generated proxy implementing <typeparamref name="TInterface"/>.</param>
        /// <returns><c>true</c> if all interface members matched and the proxy was created; otherwise <c>false</c>.</returns>
        bool TryImportDuckTyped<TInterface>(ResourceId endpointId, out TInterface proxy) where TInterface : class;

        /// <summary>Invokes an exported delegate endpoint dynamically with the provided arguments.</summary>
        /// <param name="endpointId">Endpoint identifier.</param>
        /// <param name="arguments">Arguments array (may be <c>null</c> for zero-arg delegates).</param>
        /// <returns>The delegate's return value (or <c>null</c> for <c>void</c>).</returns>
        object Invoke(ResourceId endpointId, object[] arguments);
    }
}
