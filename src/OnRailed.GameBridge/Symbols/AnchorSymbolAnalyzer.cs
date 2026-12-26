using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;
using OnRailed.Runtime.Symbols;

namespace OnRailed.GameBridge.Symbols
{
    public sealed class SymbolAnalysisResult
    {
        public SymbolMap Map { get; }
        public List<string> Warnings { get; }
        public List<string> MissingRequired { get; }
        public bool IsComplete => MissingRequired.Count == 0;

        public SymbolAnalysisResult(SymbolMap map, List<string> warnings, List<string> missingRequired)
        {
            Map = map;
            Warnings = warnings;
            MissingRequired = missingRequired;
        }
    }

    /// <summary>
    /// Anchor-driven static Mono.Cecil analyzer that maps obfuscated UnrailedPC types, methods, fields, and wagons
    /// to stable logical keys without invoking any game code or static constructors.
    /// </summary>
    public static class AnchorSymbolAnalyzer
    {
        public static string ComputeSha256Hex(byte[] bytes)
        {
            if (bytes == null)
            {
                return string.Empty;
            }

            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                return sb.ToString();
            }
        }

        public static SymbolAnalysisResult Analyze(byte[] unrailedPcBytes, string gameBuildId)
        {
            if (unrailedPcBytes == null || unrailedPcBytes.Length == 0)
            {
                throw new ArgumentException("unrailedPcBytes must be non-empty.", nameof(unrailedPcBytes));
            }

            string sha256 = ComputeSha256Hex(unrailedPcBytes);
            using (var ms = new MemoryStream(unrailedPcBytes, writable: false))
            using (AssemblyDefinition asmDef = AssemblyDefinition.ReadAssembly(ms))
            {
                return Analyze(asmDef, sha256, gameBuildId);
            }
        }

        public static SymbolAnalysisResult Analyze(AssemblyDefinition asmDef, string assemblySha256, string gameBuildId)
        {
            if (asmDef == null) throw new ArgumentNullException(nameof(asmDef));

            var map = new SymbolMap
            {
                SchemaVersion = SymbolMap.CurrentSchemaVersion,
                GameBuildId = gameBuildId ?? "unknown",
                AssemblySha256 = assemblySha256 ?? string.Empty,
                GeneratedAtUtc = DateTime.UtcNow.ToString("O")
            };

            var warnings = new List<string>();
            var allTypes = new List<TypeDefinition>();
            var typeByFullName = new Dictionary<string, TypeDefinition>(StringComparer.Ordinal);
            CollectAllTypes(asmDef.MainModule.Types, allTypes, typeByFullName);

            // Build string literal index -> list of methods referencing that literal
            var methodsByString = new Dictionary<string, List<MethodDefinition>>(StringComparer.Ordinal);
            for (int i = 0; i < allTypes.Count; i++)
            {
                TypeDefinition t = allTypes[i];
                for (int j = 0; j < t.Methods.Count; j++)
                {
                    MethodDefinition m = t.Methods[j];
                    if (!m.HasBody) continue;
                    var ins = m.Body.Instructions;
                    for (int k = 0; k < ins.Count; k++)
                    {
                        if (ins[k].OpCode == OpCodes.Ldstr && ins[k].Operand is string s)
                        {
                            if (!methodsByString.TryGetValue(s, out List<MethodDefinition> list))
                            {
                                list = new List<MethodDefinition>();
                                methodsByString[s] = list;
                            }
                            if (list.Count == 0 || list[list.Count - 1] != m)
                            {
                                list.Add(m);
                            }
                        }
                    }
                }
            }

            // 1. EntryPoint & GameBoot (k.kL -> k.kM::A(string[], bool))
            MethodDefinition entryMethod = asmDef.EntryPoint;
            if (entryMethod != null && entryMethod.DeclaringType != null)
            {
                RegisterType(map, SymbolKeys.Types.EntryPoint, entryMethod.DeclaringType);
                MethodDefinition bootMethod = FindCalleeMatching(
                    entryMethod,
                    typeByFullName,
                    m => m.IsStatic &&
                         m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 2 &&
                         m.Parameters[0].ParameterType.FullName == "System.String[]" &&
                         m.Parameters[1].ParameterType.FullName == "System.Boolean");
                if (bootMethod != null)
                {
                    RegisterType(map, SymbolKeys.Types.GameBoot, bootMethod.DeclaringType);
                    RegisterMethod(map, SymbolKeys.Methods.GameBootMain, bootMethod);
                }
            }

            // 2. Game subclass (I.In : Microsoft.Xna.Framework.Game)
            TypeDefinition gameType = null;
            for (int i = 0; i < allTypes.Count; i++)
            {
                if (allTypes[i].BaseType != null &&
                    string.Equals(allTypes[i].BaseType.FullName, "Microsoft.Xna.Framework.Game", StringComparison.Ordinal))
                {
                    gameType = allTypes[i];
                    break;
                }
            }

            if (gameType != null)
            {
                RegisterType(map, SymbolKeys.Types.Game, gameType);
                RegisterMethod(map, SymbolKeys.Methods.GameInitialize, FindMethod(gameType, "Initialize", false, "System.Void"));
                RegisterMethod(map, SymbolKeys.Methods.GameLoadContent, FindMethod(gameType, "LoadContent", false, "System.Void"));
                RegisterMethod(map, SymbolKeys.Methods.GameUpdate, FindMethod(gameType, "Update", false, "System.Void", "Microsoft.Xna.Framework.GameTime"));
            }

            // 3. GameManager (H.HR)
            TypeDefinition gameManagerType = FindOuterDeclaringTypeByString(methodsByString, "PreventJoinOutsideOfShop")
                ?? FindOuterDeclaringTypeByString(methodsByString, "https://unrailed-online.com:8443");
            RegisterType(map, SymbolKeys.Types.GameManager, gameManagerType);

            // 4. VersionInfo (g.gS)
            MethodDefinition versionDisplay = FindMethodByString(
                methodsByString,
                "-Demo",
                m => m.IsStatic && m.ReturnType.FullName == "System.String" && m.Parameters.Count == 0);
            MethodDefinition versionPhoton = FindMethodByString(
                methodsByString,
                "-Cross",
                m => m.IsStatic && m.ReturnType.FullName == "System.String" && m.Parameters.Count == 0);
            if (versionDisplay != null)
            {
                RegisterType(map, SymbolKeys.Types.VersionInfo, versionDisplay.DeclaringType);
                RegisterMethod(map, SymbolKeys.Methods.VersionGetDisplay, versionDisplay);
            }
            if (versionPhoton != null)
            {
                if (!map.Types.ContainsKey(SymbolKeys.Types.VersionInfo))
                {
                    RegisterType(map, SymbolKeys.Types.VersionInfo, versionPhoton.DeclaringType);
                }
                RegisterMethod(map, SymbolKeys.Methods.VersionGetPhotonApp, versionPhoton);
            }

            // 5. CrashHandler (K.KI)
            TypeDefinition crashType = FindDeclaringTypeByString(methodsByString, "UnrailedCrashDumper.exe");
            if (crashType != null)
            {
                RegisterType(map, SymbolKeys.Types.CrashHandler, crashType);
                RegisterMethod(
                    map,
                    SymbolKeys.Methods.CrashLaunchDumper,
                    FindMethod(crashType, null, true, "System.Void", "System.String", "System.Boolean", "System.Collections.Generic.List`1<System.String>"));
                RegisterMethod(
                    map,
                    SymbolKeys.Methods.CrashOnUnhandledException,
                    FindMethod(crashType, null, true, "System.Void", "System.Object", "System.UnhandledExceptionEventArgs"));
                RegisterMethod(
                    map,
                    SymbolKeys.Methods.CrashWriteMinidump,
                    FindMethod(crashType, null, true, "System.Void", "System.String", "System.String", "System.Collections.Generic.List`1<System.String>"));
            }

            // 6. TelemetryClient (M.Mt)
            TypeDefinition telemetryType = FindOuterDeclaringTypeByString(methodsByString, "/statEvent?build=");
            if (telemetryType != null)
            {
                RegisterType(map, SymbolKeys.Types.TelemetryClient, telemetryType);
                RegisterMethod(
                    map,
                    SymbolKeys.Methods.TelemetrySendStatEvent,
                    FindMethod(telemetryType, null, false, "System.Void", "System.String"));
            }

            // 7. StorageService (M.Mr) & ScorePayload (L.LO) & ReplayRetryUploader (g.gy)
            TypeDefinition storageType = FindOuterDeclaringTypeByString(methodsByString, "/uploadReplay");
            TypeDefinition scorePayloadType = FindOuterDeclaringTypeByStringContaining(methodsByString, "\"uniqueGameId\"");
            if (scorePayloadType != null)
            {
                RegisterType(map, SymbolKeys.Types.ScorePayload, scorePayloadType);
            }

            if (storageType != null)
            {
                RegisterType(map, SymbolKeys.Types.StorageService, storageType);
                if (scorePayloadType != null)
                {
                    RegisterMethod(
                        map,
                        SymbolKeys.Methods.StorageUploadReplayHigh,
                        FindMethod(storageType, null, false, "System.Threading.Tasks.Task`1<System.Boolean>", "System.String", scorePayloadType.FullName, "System.Boolean"));
                }

                RegisterMethod(
                    map,
                    SymbolKeys.Methods.StorageUploadReplayRaw,
                    FindMethod(storageType, null, false, "System.String", "System.String", "System.String", "System.String", "System.Byte[]"));

                RegisterMethod(
                    map,
                    SymbolKeys.Methods.StorageFileExists,
                    FindMethod(storageType, null, false, "System.Threading.Tasks.Task`1<System.Boolean>", "System.String"));

                RegisterMethod(
                    map,
                    SymbolKeys.Methods.StorageWriteBytes,
                    FindMethod(storageType, null, false, "System.Void", "System.String", "System.Byte[]", "System.Int32", "System.Int32"));

                MethodDefinition deleteFile = FindMethodPredicate(
                    storageType,
                    m => !m.IsStatic &&
                         m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 1 &&
                         m.Parameters[0].ParameterType.FullName == "System.String" &&
                         (ReferencesString(m, "Delete") || CallsMethodContaining(m, "StorageContainer::DeleteFile")));
                RegisterMethod(map, SymbolKeys.Methods.StorageDeleteFile, deleteFile);

                // Pending queue uploader: instance void() calling Task.Run(Action)
                MethodDefinition pendingQueue = FindMethodPredicate(
                    storageType,
                    m => !m.IsStatic &&
                         !m.IsConstructor &&
                         m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 0 &&
                         CallsMethodContaining(m, "System.Threading.Tasks.Task::Run"));
                RegisterMethod(map, SymbolKeys.Methods.StorageUploadPendingQueue, pendingQueue);
            }

            MethodDefinition retryUpload = FindMethodByString(
                methodsByString,
                ".notsubmitted",
                m => m.IsStatic && m.ReturnType.FullName == "System.Void" && m.Parameters.Count == 0);
            if (retryUpload != null)
            {
                RegisterType(map, SymbolKeys.Types.ReplayRetryUploader, retryUpload.DeclaringType);
                RegisterMethod(map, SymbolKeys.Methods.ReplayRetryPending, retryUpload);
            }

            // 8. PhotonBridge (a.aP), PhotonRoomInfo (a.aO), PhotonTransport (k.kq)
            TypeDefinition photonBridgeType = null;
            for (int i = 0; i < allTypes.Count; i++)
            {
                TypeDefinition t = allTypes[i];
                for (int j = 0; j < t.Methods.Count; j++)
                {
                    MethodDefinition m = t.Methods[j];
                    if (m.IsPInvokeImpl &&
                        m.PInvokeInfo != null &&
                        m.PInvokeInfo.Module != null &&
                        string.Equals(m.PInvokeInfo.Module.Name, "PhotonBridge", StringComparison.OrdinalIgnoreCase))
                    {
                        photonBridgeType = t;
                        break;
                    }
                }
                if (photonBridgeType != null) break;
            }

            if (photonBridgeType != null)
            {
                RegisterType(map, SymbolKeys.Types.PhotonBridge, photonBridgeType);

                RegisterMethod(map, SymbolKeys.Methods.PhotonInit, FindWrapperCallingPInvoke(photonBridgeType, "init", "System.Boolean", 2));
                RegisterMethod(map, SymbolKeys.Methods.PhotonJoinOrCreateRoom, FindWrapperCallingPInvoke(photonBridgeType, "opJoinOrCreateRoom", "System.Boolean", 6));
                RegisterMethod(map, SymbolKeys.Methods.PhotonJoinRoom, FindWrapperCallingPInvoke(photonBridgeType, "opJoinRoom", "System.Boolean", 1));
                RegisterMethod(map, SymbolKeys.Methods.PhotonJoinRandomRoom, FindWrapperCallingPInvoke(photonBridgeType, "opJoinRandomRoom", "System.Boolean", 1));
                RegisterMethod(map, SymbolKeys.Methods.PhotonSetRoomSettings, FindWrapperCallingPInvoke(photonBridgeType, "setRoomSettings", "System.Boolean", 8));

                // PhotonRoomInfo (a.aO) from PInvoke getCurrentRoom(IntPtr, out a.aO)
                MethodDefinition getCurRoomPInvoke = FindPInvokeByEntryPoint(photonBridgeType, "getCurrentRoom");
                if (getCurRoomPInvoke != null && getCurRoomPInvoke.Parameters.Count >= 2)
                {
                    TypeReference byRef = getCurRoomPInvoke.Parameters[1].ParameterType;
                    TypeReference elem = byRef is ByReferenceType brt ? brt.ElementType : byRef;
                    if (typeByFullName.TryGetValue(elem.FullName, out TypeDefinition roomInfoType))
                    {
                        RegisterType(map, SymbolKeys.Types.PhotonRoomInfo, roomInfoType);
                        RegisterMethod(
                            map,
                            SymbolKeys.Methods.PhotonGetRoomName,
                            FindMethod(roomInfoType, null, false, "System.String"));
                    }
                }
            }

            TypeDefinition photonTransport = FindOuterDeclaringTypeByString(methodsByString, "ns.exitgames.com")
                ?? FindOuterDeclaringTypeByString(methodsByString, "RegionListRecved");
            RegisterType(map, SymbolKeys.Types.PhotonTransport, photonTransport);

            if (photonTransport != null && photonBridgeType != null)
            {
                // Game.GetTransport (static method on Game returning an interface implemented by PhotonTransport)
                if (gameType != null)
                {
                    var implementedIfaces = new HashSet<string>(StringComparer.Ordinal);
                    for (int i = 0; i < photonTransport.Interfaces.Count; i++)
                    {
                        implementedIfaces.Add(photonTransport.Interfaces[i].InterfaceType.FullName);
                    }

                    MethodDefinition getTransport = FindMethodPredicate(
                        gameType,
                        m => m.IsStatic && m.Parameters.Count == 0 && implementedIfaces.Contains(m.ReturnType.FullName));
                    if (getTransport != null)
                    {
                        RegisterMethod(map, SymbolKeys.Methods.GameGetTransport, getTransport);
                        if (typeByFullName.TryGetValue(getTransport.ReturnType.FullName, out TypeDefinition transportIface))
                        {
                            RegisterType(map, SymbolKeys.Types.NetworkTransportInterface, transportIface);
                        }
                    }
                }

                // Event receive callback: void k.kq::A(int, byte, byte[], int)
                RegisterMethod(
                    map,
                    SymbolKeys.Methods.PhotonOnEventCallback,
                    FindMethod(photonTransport, null, false, "System.Void", "System.Int32", "System.Byte", "System.Byte[]", "System.Int32"));

                // Direct (non-chunked) opRaiseEvent send wrappers calling PhotonBridge directly
                MethodDefinition sendToPeer = FindMethodPredicate(
                    photonTransport,
                    m => !m.IsStatic &&
                         m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 6 &&
                         m.Parameters[0].ParameterType.FullName == "System.Byte" &&
                         m.Parameters[1].ParameterType.FullName == "System.Byte[]" &&
                         m.Parameters[2].ParameterType.FullName == "System.Int32" &&
                         m.Parameters[3].ParameterType.FullName == "System.Int32" &&
                         m.Parameters[4].ParameterType.FullName == "System.Boolean" &&
                         m.Parameters[5].ParameterType.FullName == "System.Int32" &&
                         CallsAnyMethodOnType(m, photonBridgeType.FullName));
                RegisterMethod(map, SymbolKeys.Methods.PhotonSendToPeer, sendToPeer);

                MethodDefinition sendBroadcast = FindMethodPredicate(
                    photonTransport,
                    m => !m.IsStatic &&
                         m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 5 &&
                         m.Parameters[0].ParameterType.FullName == "System.Byte" &&
                         m.Parameters[1].ParameterType.FullName == "System.Byte[]" &&
                         m.Parameters[2].ParameterType.FullName == "System.Int32" &&
                         m.Parameters[3].ParameterType.FullName == "System.Int32" &&
                         m.Parameters[4].ParameterType.FullName == "System.Boolean" &&
                         CallsAnyMethodOnType(m, photonBridgeType.FullName));
                RegisterMethod(map, SymbolKeys.Methods.PhotonSendBroadcast, sendBroadcast);

                // Disconnect: void() called right after "Disconnect because of Dispose()" in Dispose helper
                MethodDefinition disposeHelper = FindMethodPredicate(
                    photonTransport,
                    m => !m.IsStatic && ReferencesString(m, "Disconnect because of Dispose()"));
                MethodDefinition disconnectMethod = FindCalleeMatching(
                    disposeHelper,
                    typeByFullName,
                    m => !m.IsStatic &&
                         string.Equals(m.DeclaringType.FullName, photonTransport.FullName, StringComparison.Ordinal) &&
                         m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 0 &&
                         CallsAnyMethodOnType(m, photonBridgeType.FullName));
                RegisterMethod(map, SymbolKeys.Methods.PhotonDisconnect, disconnectMethod);

                // IsHost: bool() called inside room-player-count updater (which calls setRoomPlayerCountAndScore wrapper)
                MethodDefinition isHostMethod = null;
                MethodDefinition setCountWrapper = FindWrapperCallingPInvoke(photonBridgeType, "setRoomPlayerCountAndScore", "System.Boolean", 2);
                if (setCountWrapper != null)
                {
                    MethodDefinition roomUpdater = FindMethodPredicate(
                        photonTransport,
                        m => !m.IsStatic && m.Parameters.Count == 0 && CallsExactMethod(m, setCountWrapper));
                    isHostMethod = FindCalleeMatching(
                        roomUpdater,
                        typeByFullName,
                        m => !m.IsStatic &&
                             string.Equals(m.DeclaringType.FullName, photonTransport.FullName, StringComparison.Ordinal) &&
                             m.ReturnType.FullName == "System.Boolean" &&
                             m.Parameters.Count == 0 &&
                             !CallsAnyMethodOnType(m, photonBridgeType.FullName));
                    RegisterMethod(map, SymbolKeys.Methods.PhotonIsHost, isHostMethod);
                }

                // GetLocalPeerId: int() on PhotonTransport calling PhotonBridge wrapper for PInvoke "getIdInRoom"
                MethodDefinition getIdWrapper = FindWrapperCallingPInvoke(photonBridgeType, "getIdInRoom", "System.Int32", 0);
                if (getIdWrapper != null)
                {
                    MethodDefinition getLocalPeerId = FindMethodPredicate(
                        photonTransport,
                        m => !m.IsStatic &&
                             m.ReturnType.FullName == "System.Int32" &&
                             m.Parameters.Count == 0 &&
                             m.HasBody &&
                             m.Body.Instructions.Count <= 12 &&
                             CallsExactMethod(m, getIdWrapper));
                    RegisterMethod(map, SymbolKeys.Methods.PhotonGetLocalPeerId, getLocalPeerId);
                }

                // PhotonRoomPeer (i.in) & PhotonTransport.GetRoomPeers (k.kq::L() -> IReadOnlyCollection<i.in>)
                MethodDefinition getPeerById = FindMethodPredicate(
                    photonTransport,
                    m => !m.IsStatic &&
                         m.Parameters.Count == 1 &&
                         m.Parameters[0].ParameterType.FullName == "System.Int32" &&
                         typeByFullName.ContainsKey(m.ReturnType.FullName) &&
                         !m.ReturnType.IsValueType);
                if (getPeerById != null && typeByFullName.TryGetValue(getPeerById.ReturnType.FullName, out TypeDefinition roomPeerType))
                {
                    RegisterType(map, SymbolKeys.Types.PhotonRoomPeer, roomPeerType);

                    string roCollName = "System.Collections.Generic.IReadOnlyCollection`1<" + roomPeerType.FullName + ">";
                    MethodDefinition getRoomPeers = FindMethod(photonTransport, null, false, roCollName);
                    RegisterMethod(map, SymbolKeys.Methods.PhotonGetRoomPeers, getRoomPeers);

                    for (int i = 0; i < roomPeerType.Fields.Count; i++)
                    {
                        FieldDefinition fd = roomPeerType.Fields[i];
                        if (!fd.IsStatic && fd.FieldType.FullName == "System.Int32")
                        {
                            RegisterField(map, SymbolKeys.Fields.PhotonRoomPeerId, fd, isStatic: false);
                            break;
                        }
                    }

                    // Match the native player struct bool() getter (a.an::b()) called in PhotonIsHost to the bool field stored on PhotonRoomPeer
                    string nativeIsMasterCall = FindFirstStructBoolCall(isHostMethod);
                    if (nativeIsMasterCall != null && getPeerById.HasBody)
                    {
                        var ins = getPeerById.Body.Instructions;
                        for (int i = 0; i + 1 < ins.Count; i++)
                        {
                            if (ins[i].OpCode == OpCodes.Call &&
                                ins[i].Operand is MethodReference mr &&
                                string.Equals(mr.FullName, nativeIsMasterCall, StringComparison.Ordinal) &&
                                ins[i + 1].OpCode == OpCodes.Stfld &&
                                ins[i + 1].Operand is FieldReference fr &&
                                string.Equals(fr.DeclaringType.FullName, roomPeerType.FullName, StringComparison.Ordinal))
                            {
                                RegisterField(map, SymbolKeys.Fields.PhotonRoomPeerIsHost, fr, isStatic: false);
                                break;
                            }
                        }
                    }
                }
            }

            // 9. SettingsStore (h.hZ) via "enable_cross"
            if (methodsByString.TryGetValue("enable_cross", out List<MethodDefinition> crossCallers))
            {
                for (int i = 0; i < crossCallers.Count && !map.Types.ContainsKey(SymbolKeys.Types.SettingsStore); i++)
                {
                    MethodDefinition caller = crossCallers[i];
                    var ins = caller.Body.Instructions;
                    for (int k = 0; k < ins.Count; k++)
                    {
                        if (ins[k].OpCode == OpCodes.Ldstr && string.Equals(ins[k].Operand as string, "enable_cross", StringComparison.Ordinal))
                        {
                            for (int look = k + 1; look < Math.Min(ins.Count, k + 8); look++)
                            {
                                if ((ins[look].OpCode == OpCodes.Call || ins[look].OpCode == OpCodes.Callvirt) &&
                                    ins[look].Operand is MethodReference mr &&
                                    mr.ReturnType.FullName == "System.Boolean" &&
                                    mr.Parameters.Count >= 2 &&
                                    mr.Parameters[0].ParameterType.FullName == "System.String" &&
                                    mr.Parameters[1].ParameterType.FullName == "System.Boolean" &&
                                    typeByFullName.TryGetValue(mr.DeclaringType.FullName, out TypeDefinition settingsType))
                                {
                                    RegisterType(map, SymbolKeys.Types.SettingsStore, settingsType);
                                    RegisterMethod(
                                        map,
                                        SymbolKeys.Methods.SettingsGetBool2,
                                        FindMethod(settingsType, mr.Name, false, "System.Boolean", "System.String", "System.Boolean"));
                                    RegisterMethod(
                                        map,
                                        SymbolKeys.Methods.SettingsGetBool3,
                                        FindMethod(settingsType, mr.Name, false, "System.Boolean", "System.String", "System.Boolean", "System.Boolean"));
                                    break;
                                }
                            }
                        }
                    }
                }
            }

            // 10. CrossplayToggleClosure (O.OJ+A::B())
            MethodDefinition crossplayToggle = FindMethodByString(
                methodsByString,
                "crossplay.enable",
                m => !m.IsStatic && m.ReturnType.FullName == "System.Void" && m.Parameters.Count == 0);
            if (crossplayToggle != null)
            {
                RegisterType(map, SymbolKeys.Types.CrossplayToggleClosure, crossplayToggle.DeclaringType);
                RegisterMethod(map, SymbolKeys.Methods.CrossplayToggleExecute, crossplayToggle);
            }

            // 11. AssetManager (L.Lg) & LoadUiJson (L.Lg::D(string))
            TypeDefinition assetManagerType = FindOuterDeclaringTypeByString(methodsByString, "Content/meshes/models.xnb");
            if (assetManagerType != null)
            {
                RegisterType(map, SymbolKeys.Types.AssetManager, assetManagerType);
                MethodDefinition loadUiJson = FindMethodPredicate(
                    assetManagerType,
                    m => !m.IsStatic &&
                         m.ReturnType.FullName == "System.String" &&
                         m.Parameters.Count == 1 &&
                         m.Parameters[0].ParameterType.FullName == "System.String" &&
                         ReferencesString(m, "Content/Ui/"));
                RegisterMethod(map, SymbolKeys.Methods.AssetLoadUiJson, loadUiJson);
            }

            // 12. NetworkReplication (N.NB), EntityCreator (j.jc), SaveManager (N.NA), SessionLoader (N.No)
            RegisterType(map, SymbolKeys.Types.NetworkReplication, FindOuterDeclaringTypeByString(methodsByString, "NetworkReplication: Disposed stateTimeline"));
            TypeDefinition entityCreatorType = FindOuterDeclaringTypeByString(methodsByString, " might be missing in EntityCreator");
            TypeDefinition entityBaseType = null;
            MethodDefinition registerDefaults = null;
            if (entityCreatorType != null)
            {
                RegisterType(map, SymbolKeys.Types.EntityCreator, entityCreatorType);
                registerDefaults = FindMethodPredicate(
                    entityCreatorType,
                    m => !m.IsStatic &&
                         m.IsVirtual &&
                         !m.IsConstructor &&
                         m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 0 &&
                         m.HasBody &&
                         m.Body.Instructions.Count > 50);
                RegisterMethod(map, SymbolKeys.Methods.EntityCreatorRegisterDefaults, registerDefaults);

                // void j.jc::A(ushort, Type, Func<j.jF>) -> also yields EntityBase (j.jF)
                MethodDefinition registerSingle = FindMethodPredicate(
                    entityCreatorType,
                    m => !m.IsStatic &&
                         !m.IsConstructor &&
                         m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 3 &&
                         m.Parameters[0].ParameterType.FullName == "System.UInt16" &&
                         m.Parameters[1].ParameterType.FullName == "System.Type" &&
                         m.Parameters[2].ParameterType is GenericInstanceType git &&
                         git.ElementType.FullName == "System.Func`1");
                if (registerSingle != null)
                {
                    RegisterMethod(map, SymbolKeys.Methods.EntityCreatorRegister, registerSingle);
                    var funcGit = (GenericInstanceType)registerSingle.Parameters[2].ParameterType;
                    if (typeByFullName.TryGetValue(funcGit.GenericArguments[0].FullName, out entityBaseType))
                    {
                        RegisterType(map, SymbolKeys.Types.EntityBase, entityBaseType);
                    }
                }

                // EntityCreator dictionary fields (BEb, BEC, BEc) for live in-place resynchronization
                for (int i = 0; i < entityCreatorType.Fields.Count; i++)
                {
                    FieldDefinition fd = entityCreatorType.Fields[i];
                    if (fd.IsStatic || !(fd.FieldType is GenericInstanceType git) ||
                        git.ElementType.FullName != "System.Collections.Generic.Dictionary`2")
                    {
                        continue;
                    }

                    string k = git.GenericArguments[0].FullName;
                    string v = git.GenericArguments[1].FullName;
                    if (k == "System.UInt16" && v == "System.Type")
                    {
                        RegisterField(map, SymbolKeys.Fields.EntityCreatorIdToType, fd, isStatic: false);
                    }
                    else if (k == "System.Type" && v == "System.UInt16")
                    {
                        RegisterField(map, SymbolKeys.Fields.EntityCreatorTypeToId, fd, isStatic: false);
                    }
                    else if (k == "System.Type" && v.StartsWith("System.Func`1<", StringComparison.Ordinal))
                    {
                        RegisterField(map, SymbolKeys.Fields.EntityCreatorTypeToFactory, fd, isStatic: false);
                    }
                }
            }

            TypeDefinition saveManagerType = FindOuterDeclaringTypeByString(methodsByString, "CreateSaveGameData.WriteAll()")
                ?? FindOuterDeclaringTypeByString(methodsByString, "ReadReplayData");
            if (saveManagerType != null)
            {
                RegisterType(map, SymbolKeys.Types.SaveManager, saveManagerType);
                MethodDefinition writeEncrypted = FindMethodPredicate(
                    saveManagerType,
                    m => m.ReturnType.FullName == "System.Boolean" &&
                         m.Parameters.Count == 3 &&
                         m.Parameters[0].ParameterType.FullName == "System.Byte[]" &&
                         m.Parameters[1].ParameterType.FullName == "System.Int32" &&
                         m.Parameters[2].ParameterType.FullName == "System.String");
                RegisterMethod(map, SymbolKeys.Methods.SaveWriteEncrypted, writeEncrypted);

                MethodDefinition openStream = FindMethodPredicate(
                    saveManagerType,
                    m => m.ReturnType.FullName == "System.IO.Stream" &&
                         m.Parameters.Count == 1 &&
                         m.Parameters[0].ParameterType.FullName == "System.String");
                RegisterMethod(map, SymbolKeys.Methods.SaveOpenStream, openStream);
            }

            TypeDefinition sessionLoaderType = FindOuterDeclaringTypeByString(methodsByString, "Abort loading due to missing roomInfo");
            if (sessionLoaderType != null)
            {
                RegisterType(map, SymbolKeys.Types.SessionLoader, sessionLoaderType);

                MethodDefinition loaderCtor = FindMethodPredicate(
                    sessionLoaderType,
                    m => m.IsConstructor &&
                         !m.IsStatic &&
                         m.Parameters.Count == 4 &&
                         m.Parameters[2].ParameterType.FullName.StartsWith("System.Tuple`2<System.String,System.IO.Stream>", StringComparison.Ordinal));
                RegisterMethod(map, SymbolKeys.Methods.SessionLoaderCtor, loaderCtor);

                MethodDefinition loaderUpdate = FindMethodPredicate(
                    sessionLoaderType,
                    m => !m.IsStatic && ReferencesString(m, "Abort loading due to missing roomInfo"));
                RegisterMethod(map, SymbolKeys.Methods.SessionLoaderUpdate, loaderUpdate);

                MethodDefinition buildWorld = FindMethodPredicate(
                    sessionLoaderType,
                    m => !m.IsStatic &&
                         m.ReturnType.FullName == "System.Boolean" &&
                         m.Parameters.Count == 0 &&
                         entityCreatorType != null &&
                         InstantiatesType(m, entityCreatorType.FullName));
                RegisterMethod(map, SymbolKeys.Methods.SessionLoaderBuildWorld, buildWorld);

                MethodDefinition loadSaveData = FindMethodPredicate(
                    sessionLoaderType,
                    m => !m.IsStatic &&
                         m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 0 &&
                         ReferencesString(m, "brokenSavegame.sav"));
                RegisterMethod(map, SymbolKeys.Methods.SessionLoaderLoadSave, loadSaveData);

                for (int i = 0; i < sessionLoaderType.Fields.Count; i++)
                {
                    FieldDefinition fd = sessionLoaderType.Fields[i];
                    if (!fd.IsStatic &&
                        fd.FieldType.FullName.StartsWith("System.Tuple`3<System.String,System.Byte[],System.Int32>", StringComparison.Ordinal))
                    {
                        RegisterField(map, SymbolKeys.Fields.SessionLoaderSaveTuple, fd, isStatic: false);
                        break;
                    }
                }

                // Extract exact native abort sequence symbols from "Abort loading due to missing roomInfo" in SessionLoader.Update
                ResolveSessionLoaderAbortSymbols(map, loaderUpdate, loadSaveData, typeByFullName);
            }

            // 13. DebugMenu (I.IF) -> all 15 vanilla wagons, WagonBase (P.PL), WagonTypeEnum (H.HH),
            //     TrainSystem (N.NV), StatisticsDispatcher (m.mQ), BiomeEnum (h.hc), BiomeSelector (h.hC)
            TypeDefinition debugMenuType = FindOuterDeclaringTypeByString(methodsByString, "Add Box wagon");
            TypeDefinition wagonBaseType = null;
            TypeDefinition wagonTypeEnum = null;
            TypeDefinition biomeEnumType = null;
            TypeDefinition biomeSelectorType = null;

            if (debugMenuType != null)
            {
                RegisterType(map, SymbolKeys.Types.DebugMenu, debugMenuType);

                // 13a. All "Add <Name> wagon" entries -> wagon subclasses & common base P.PL
                var wagonTypes = new List<TypeDefinition>();
                for (int i = 0; i < debugMenuType.Methods.Count; i++)
                {
                    MethodDefinition dm = debugMenuType.Methods[i];
                    if (!dm.HasBody) continue;
                    var ins = dm.Body.Instructions;
                    for (int k = 0; k < ins.Count; k++)
                    {
                        if (ins[k].OpCode == OpCodes.Ldstr &&
                            ins[k].Operand is string label &&
                            label.StartsWith("Add ", StringComparison.Ordinal) &&
                            label.EndsWith(" wagon", StringComparison.Ordinal))
                        {
                            MethodDefinition callback = FindNextLdftnTarget(ins, k, typeByFullName);
                            TypeDefinition wagonType = FindFirstInstantiatedTypeInAssembly(callback, typeByFullName);
                            if (wagonType == null && callback != null && callback.HasBody)
                            {
                                // Debug menu Action wraps a second Func<WagonBase> factory delegate (e.g. I.IF/A::aB -> I.IF/A::ab)
                                MethodDefinition factory = FindNextLdftnTarget(callback.Body.Instructions, -1, typeByFullName);
                                wagonType = FindFirstInstantiatedTypeInAssembly(factory, typeByFullName);
                            }
                            if (wagonType != null)
                            {
                                string wagonKey = NormalizeWagonKey(label);
                                map.Wagons[wagonKey] = ToClrTypeName(wagonType);
                                wagonTypes.Add(wagonType);
                            }
                        }
                    }
                }

                if (wagonTypes.Count > 0)
                {
                    wagonBaseType = FindCommonBaseType(wagonTypes, typeByFullName);
                    if (wagonBaseType != null)
                    {
                        RegisterType(map, SymbolKeys.Types.WagonBase, wagonBaseType);

                        // WagonTypeEnum (H.HH): enum returned by a virtual parameterless method on WagonBase
                        for (int i = 0; i < wagonBaseType.Methods.Count; i++)
                        {
                            MethodDefinition wm = wagonBaseType.Methods[i];
                            if (!wm.IsStatic && wm.IsVirtual && wm.Parameters.Count == 0 &&
                                typeByFullName.TryGetValue(wm.ReturnType.FullName, out TypeDefinition retType) &&
                                retType.IsEnum && retType.Fields.Count >= 15)
                            {
                                wagonTypeEnum = retType;
                                RegisterType(map, SymbolKeys.Types.WagonTypeEnum, wagonTypeEnum);
                                break;
                            }
                        }
                    }
                }

                // 13b. "Spawn station reached event" -> TrainSystem (N.NV) & StatisticsDispatcher (m.mQ::A)
                MethodDefinition stationCallback = FindDebugMenuCallback(debugMenuType, "Spawn station reached event", typeByFullName);
                if (stationCallback != null && stationCallback.HasBody)
                {
                    var ins = stationCallback.Body.Instructions;
                    for (int k = 0; k < ins.Count; k++)
                    {
                        if ((ins[k].OpCode == OpCodes.Call || ins[k].OpCode == OpCodes.Callvirt) &&
                            ins[k].Operand is GenericInstanceMethod gim &&
                            gim.GenericArguments.Count == 1 &&
                            typeByFullName.TryGetValue(gim.GenericArguments[0].FullName, out TypeDefinition trainSysType))
                        {
                            RegisterType(map, SymbolKeys.Types.TrainSystem, trainSysType);
                        }

                        if (ins[k].OpCode == OpCodes.Call &&
                            ins[k].Operand is MethodReference mr &&
                            mr.Parameters.Count >= 2 &&
                            mr.Parameters[1].ParameterType.FullName == "GameEngine.StatisticsType")
                        {
                            MethodDefinition statDef = ResolveMethodDefinition(mr, typeByFullName);
                            if (statDef != null)
                            {
                                RegisterType(map, SymbolKeys.Types.StatisticsDispatcher, statDef.DeclaringType);
                                RegisterMethod(map, SymbolKeys.Methods.StatisticsRecord, statDef);
                            }
                        }
                    }
                }

                // 13c. "force grass" -> stsfld BiomeEnum BiomeSelector::ForceOverride (h.hC::aSE)
                MethodDefinition forceGrassCallback = FindDebugMenuCallback(debugMenuType, "force grass", typeByFullName);
                if (forceGrassCallback != null && forceGrassCallback.HasBody)
                {
                    var ins = forceGrassCallback.Body.Instructions;
                    for (int k = 0; k < ins.Count; k++)
                    {
                        if (ins[k].OpCode == OpCodes.Stsfld && ins[k].Operand is FieldReference fr)
                        {
                            if (typeByFullName.TryGetValue(fr.DeclaringType.FullName, out biomeSelectorType) &&
                                typeByFullName.TryGetValue(fr.FieldType.FullName, out biomeEnumType))
                            {
                                RegisterType(map, SymbolKeys.Types.BiomeSelector, biomeSelectorType);
                                RegisterType(map, SymbolKeys.Types.BiomeEnum, biomeEnumType);
                                RegisterField(map, SymbolKeys.Fields.BiomeForceOverride, fr, isStatic: true);
                                break;
                            }
                        }
                    }
                }
            }

            // 14. BiomeSelector methods (h.hC::A/a/B returning List<h.hc>)
            if (biomeSelectorType != null && biomeEnumType != null)
            {
                string listBiomeName = "System.Collections.Generic.List`1<" + biomeEnumType.FullName + ">";
                var selectors = new List<MethodDefinition>();
                for (int i = 0; i < biomeSelectorType.Methods.Count; i++)
                {
                    MethodDefinition bm = biomeSelectorType.Methods[i];
                    if (bm.IsStatic &&
                        bm.HasBody &&
                        bm.Parameters.Count == 1 &&
                        string.Equals(bm.ReturnType.FullName, listBiomeName, StringComparison.Ordinal))
                    {
                        selectors.Add(bm);
                    }
                }

                // Order by IL instruction count descending: Endless (83) > Quick (57) > Versus (33)
                selectors.Sort((a, b) => b.Body.Instructions.Count.CompareTo(a.Body.Instructions.Count));
                if (selectors.Count >= 1) RegisterMethod(map, SymbolKeys.Methods.BiomeSelectEndless, selectors[0]);
                if (selectors.Count >= 2) RegisterMethod(map, SymbolKeys.Methods.BiomeSelectQuick, selectors[1]);
                if (selectors.Count >= 3) RegisterMethod(map, SymbolKeys.Methods.BiomeSelectVersus, selectors[2]);
            }

            // 15. TrainEntity (m.mF), TrainCalculateSpeed (m.mF::ac), TrainSetGameOver (m.mF::C(bool))
            TypeDefinition trainType = null;
            if (wagonBaseType != null && gameManagerType != null)
            {
                string listWagonName = "System.Collections.Generic.List`1<" + wagonBaseType.FullName + ">";
                for (int i = 0; i < allTypes.Count; i++)
                {
                    TypeDefinition candidate = allTypes[i];
                    MethodDefinition wagonGetter = FindMethod(candidate, null, false, listWagonName);
                    if (wagonGetter == null) continue;

                    // Verify this is the train entity by finding its tick method calling GameManager::bool() and Train::float()
                    for (int j = 0; j < candidate.Methods.Count; j++)
                    {
                        MethodDefinition tickMethod = candidate.Methods[j];
                        if (tickMethod.IsStatic || tickMethod.Parameters.Count != 1 || tickMethod.ReturnType.FullName != "System.Void" || !tickMethod.HasBody)
                        {
                            continue;
                        }

                        if (TryExtractTrainHooks(tickMethod, candidate, gameManagerType, typeByFullName, out MethodDefinition calcSpeed, out MethodDefinition setGameOver))
                        {
                            trainType = candidate;
                            RegisterType(map, SymbolKeys.Types.TrainEntity, trainType);
                            RegisterMethod(map, SymbolKeys.Methods.TrainCalculateSpeed, calcSpeed);
                            RegisterMethod(map, SymbolKeys.Methods.TrainSetGameOver, setGameOver);
                            break;
                        }
                    }

                    if (trainType != null) break;
                }
            }

            // 16. ShopManager (O.Of::A(m.mF, h.hc)) & MapChunk (J.Jk::.ctor(int, int, bool, h.hc))
            if (trainType != null && biomeEnumType != null && wagonBaseType != null)
            {
                string listWagonName = "System.Collections.Generic.List`1<" + wagonBaseType.FullName + ">";
                MethodDefinition bestShopMethod = null;
                int bestShopSize = -1;

                for (int i = 0; i < allTypes.Count; i++)
                {
                    TypeDefinition t = allTypes[i];
                    for (int j = 0; j < t.Methods.Count; j++)
                    {
                        MethodDefinition m = t.Methods[j];
                        if (m.IsStatic || !m.HasBody || m.Parameters.Count != 2) continue;
                        if (!string.Equals(m.Parameters[0].ParameterType.FullName, trainType.FullName, StringComparison.Ordinal)) continue;
                        if (!string.Equals(m.Parameters[1].ParameterType.FullName, biomeEnumType.FullName, StringComparison.Ordinal)) continue;
                        if (!CallsMethodOnTypeReturning(m, trainType.FullName, listWagonName)) continue;

                        if (m.Body.Instructions.Count > bestShopSize)
                        {
                            bestShopSize = m.Body.Instructions.Count;
                            bestShopMethod = m;
                        }
                    }
                }

                if (bestShopMethod != null)
                {
                    RegisterType(map, SymbolKeys.Types.ShopManager, bestShopMethod.DeclaringType);
                    RegisterMethod(map, SymbolKeys.Methods.ShopGenerate, bestShopMethod);

                    if (typeByFullName.TryGetValue(bestShopMethod.ReturnType.FullName, out TypeDefinition chunkType))
                    {
                        RegisterType(map, SymbolKeys.Types.MapChunk, chunkType);
                        MethodDefinition chunkCtor = FindMethod(
                            chunkType,
                            ".ctor",
                            false,
                            "System.Void",
                            "System.Int32",
                            "System.Int32",
                            "System.Boolean",
                            biomeEnumType.FullName);
                        RegisterMethod(map, SymbolKeys.Methods.MapChunkCtor, chunkCtor);
                    }
                }
            }

            // Validate required symbols (types and methods)
            ResolveEntityReplicationBases(
                map,
                registerDefaults,
                entityBaseType,
                wagonBaseType,
                trainType,
                typeByFullName);

            ResolveAssetAudioLocalizationUiSymbols(
                map,
                assetManagerType,
                methodsByString,
                allTypes,
                typeByFullName);

            ResolveM5GameplaySymbols(
                map,
                allTypes,
                typeByFullName,
                methodsByString);

            var missing = new List<string>();
            for (int i = 0; i < SymbolKeys.RequiredTypes.Length; i++)
            {
                string key = SymbolKeys.RequiredTypes[i];
                if (!map.Types.ContainsKey(key))
                {
                    missing.Add("Type:" + key);
                }
            }

            for (int i = 0; i < SymbolKeys.RequiredMethods.Length; i++)
            {
                string key = SymbolKeys.RequiredMethods[i];
                if (!map.Methods.ContainsKey(key))
                {
                    missing.Add("Method:" + key);
                }
            }

            for (int i = 0; i < SymbolKeys.RequiredFields.Length; i++)
            {
                string key = SymbolKeys.RequiredFields[i];
                if (!map.Fields.ContainsKey(key))
                {
                    missing.Add("Field:" + key);
                }
            }

            if (map.Wagons.Count < 10)
            {
                warnings.Add("Expected >= 10 vanilla wagon types from DebugMenu anchor, found " + map.Wagons.Count + ".");
            }

            return new SymbolAnalysisResult(map, warnings, missing);
        }

        private static bool TryExtractTrainHooks(
            MethodDefinition tickMethod,
            TypeDefinition trainType,
            TypeDefinition gameManagerType,
            Dictionary<string, TypeDefinition> typeByFullName,
            out MethodDefinition calcSpeed,
            out MethodDefinition setGameOver)
        {
            calcSpeed = null;
            setGameOver = null;

            var ins = tickMethod.Body.Instructions;
            bool callsTrainStat = false;

            for (int i = 0; i < ins.Count; i++)
            {
                Instruction cur = ins[i];
                if ((cur.OpCode == OpCodes.Call || cur.OpCode == OpCodes.Callvirt) && cur.Operand is MethodReference mr)
                {
                    // Speed calculation: early parameterless float method on TrainEntity
                    if (calcSpeed == null &&
                        i < 20 &&
                        string.Equals(mr.DeclaringType.FullName, trainType.FullName, StringComparison.Ordinal) &&
                        mr.ReturnType.FullName == "System.Single" &&
                        mr.Parameters.Count == 0)
                    {
                        calcSpeed = ResolveMethodDefinition(mr, typeByFullName);
                    }

                    if (mr.Parameters.Count >= 2 && mr.Parameters[1].ParameterType.FullName == "GameEngine.StatisticsType")
                    {
                        callsTrainStat = true;
                    }

                    // Game-over sequence: callvirt bool GameManager::*(void) -> brfalse/brtrue -> ret -> ldarg.0 -> ldc.i4.1 -> call void TrainEntity::*(bool)
                    if (setGameOver == null &&
                        string.Equals(mr.DeclaringType.FullName, gameManagerType.FullName, StringComparison.Ordinal) &&
                        mr.ReturnType.FullName == "System.Boolean" &&
                        mr.Parameters.Count == 0)
                    {
                        for (int look = i + 1; look < Math.Min(ins.Count, i + 8); look++)
                        {
                            if (ins[look].OpCode == OpCodes.Ldc_I4_1 &&
                                look + 1 < ins.Count &&
                                (ins[look + 1].OpCode == OpCodes.Call || ins[look + 1].OpCode == OpCodes.Callvirt) &&
                                ins[look + 1].Operand is MethodReference setGoRef &&
                                string.Equals(setGoRef.DeclaringType.FullName, trainType.FullName, StringComparison.Ordinal) &&
                                setGoRef.ReturnType.FullName == "System.Void" &&
                                setGoRef.Parameters.Count == 1 &&
                                setGoRef.Parameters[0].ParameterType.FullName == "System.Boolean")
                            {
                                setGameOver = ResolveMethodDefinition(setGoRef, typeByFullName);
                                break;
                            }
                        }
                    }
                }
            }

            return callsTrainStat && calcSpeed != null && setGameOver != null;
        }

        private static MethodDefinition FindDebugMenuCallback(
            TypeDefinition debugMenuType,
            string buttonText,
            Dictionary<string, TypeDefinition> typeByFullName)
        {
            for (int i = 0; i < debugMenuType.Methods.Count; i++)
            {
                MethodDefinition m = debugMenuType.Methods[i];
                if (!m.HasBody) continue;
                var ins = m.Body.Instructions;
                for (int k = 0; k < ins.Count; k++)
                {
                    if (ins[k].OpCode == OpCodes.Ldstr &&
                        string.Equals(ins[k].Operand as string, buttonText, StringComparison.Ordinal))
                    {
                        MethodDefinition target = FindNextLdftnTarget(ins, k, typeByFullName);
                        if (target != null)
                        {
                            return target;
                        }
                    }
                }
            }
            return null;
        }

        private static MethodDefinition FindNextLdftnTarget(
            Mono.Collections.Generic.Collection<Instruction> instructions,
            int startIndex,
            Dictionary<string, TypeDefinition> typeByFullName)
        {
            int limit = Math.Min(instructions.Count, startIndex + 12);
            for (int i = startIndex + 1; i < limit; i++)
            {
                if (instructions[i].OpCode == OpCodes.Ldftn && instructions[i].Operand is MethodReference mr)
                {
                    return ResolveMethodDefinition(mr, typeByFullName);
                }
            }
            return null;
        }

        private static TypeDefinition FindFirstInstantiatedTypeInAssembly(
            MethodDefinition method,
            Dictionary<string, TypeDefinition> typeByFullName)
        {
            if (method == null || !method.HasBody) return null;
            var ins = method.Body.Instructions;
            for (int i = 0; i < ins.Count; i++)
            {
                if (ins[i].OpCode == OpCodes.Newobj &&
                    ins[i].Operand is MethodReference ctorRef &&
                    typeByFullName.TryGetValue(ctorRef.DeclaringType.FullName, out TypeDefinition td))
                {
                    return td;
                }
            }
            return null;
        }

        private static TypeDefinition FindCommonBaseType(
            List<TypeDefinition> types,
            Dictionary<string, TypeDefinition> typeByFullName)
        {
            var chain = new List<TypeDefinition>();
            TypeDefinition cur = types[0];
            while (cur != null && cur.BaseType != null && typeByFullName.TryGetValue(cur.BaseType.FullName, out TypeDefinition parent))
            {
                chain.Add(parent);
                cur = parent;
            }

            for (int c = 0; c < chain.Count; c++)
            {
                TypeDefinition candidate = chain[c];
                bool allDerive = true;
                for (int i = 1; i < types.Count; i++)
                {
                    if (!DerivesFrom(types[i], candidate.FullName, typeByFullName))
                    {
                        allDerive = false;
                        break;
                    }
                }
                if (allDerive)
                {
                    return candidate;
                }
            }

            return null;
        }

        private static bool DerivesFrom(TypeDefinition type, string baseFullName, Dictionary<string, TypeDefinition> typeByFullName)
        {
            TypeDefinition cur = type;
            while (cur != null && cur.BaseType != null)
            {
                if (string.Equals(cur.BaseType.FullName, baseFullName, StringComparison.Ordinal))
                {
                    return true;
                }
                if (!typeByFullName.TryGetValue(cur.BaseType.FullName, out cur))
                {
                    break;
                }
            }
            return false;
        }

        private static string NormalizeWagonKey(string debugLabel)
        {
            // "Add Bucket Buff wagon" -> "bucket_buff"
            string body = debugLabel.Substring("Add ".Length, debugLabel.Length - "Add ".Length - " wagon".Length).Trim();
            var sb = new StringBuilder(body.Length);
            bool lastUnderscore = false;
            for (int i = 0; i < body.Length; i++)
            {
                char ch = body[i];
                if (char.IsLetterOrDigit(ch))
                {
                    sb.Append(char.ToLowerInvariant(ch));
                    lastUnderscore = false;
                }
                else if (!lastUnderscore && sb.Length > 0)
                {
                    sb.Append('_');
                    lastUnderscore = true;
                }
            }
            return sb.ToString().TrimEnd('_');
        }

        private static MethodDefinition FindPInvokeByEntryPoint(TypeDefinition type, string entryPoint)
        {
            for (int i = 0; i < type.Methods.Count; i++)
            {
                MethodDefinition m = type.Methods[i];
                if (m.IsPInvokeImpl &&
                    m.PInvokeInfo != null &&
                    string.Equals(m.PInvokeInfo.EntryPoint, entryPoint, StringComparison.Ordinal))
                {
                    return m;
                }
            }
            return null;
        }

        private static MethodDefinition FindWrapperCallingPInvoke(
            TypeDefinition type,
            string pinvokeEntryPoint,
            string expectedReturnType,
            int expectedParamCount)
        {
            MethodDefinition pinvoke = FindPInvokeByEntryPoint(type, pinvokeEntryPoint);
            if (pinvoke == null) return null;

            for (int i = 0; i < type.Methods.Count; i++)
            {
                MethodDefinition m = type.Methods[i];
                if (m.IsStatic || m.IsPInvokeImpl || !m.HasBody) continue;
                if (m.Parameters.Count != expectedParamCount) continue;
                if (expectedReturnType != null && !string.Equals(m.ReturnType.FullName, expectedReturnType, StringComparison.Ordinal)) continue;
                if (CallsExactMethod(m, pinvoke))
                {
                    return m;
                }
            }
            return null;
        }

        private static bool CallsExactMethod(MethodDefinition caller, MethodDefinition target)
        {
            if (caller == null || target == null || !caller.HasBody) return false;
            string targetFull = target.FullName;
            var ins = caller.Body.Instructions;
            for (int i = 0; i < ins.Count; i++)
            {
                if ((ins[i].OpCode == OpCodes.Call || ins[i].OpCode == OpCodes.Callvirt) &&
                    ins[i].Operand is MethodReference mr &&
                    string.Equals(mr.FullName, targetFull, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private static string FindFirstStructBoolCall(MethodDefinition method)
        {
            if (method == null || !method.HasBody) return null;
            var ins = method.Body.Instructions;
            for (int i = 0; i < ins.Count; i++)
            {
                if (ins[i].OpCode == OpCodes.Call &&
                    ins[i].Operand is MethodReference mr &&
                    mr.ReturnType.FullName == "System.Boolean" &&
                    mr.Parameters.Count == 0 &&
                    mr.DeclaringType.IsValueType)
                {
                    return mr.FullName;
                }
            }
            return null;
        }

        private static void ResolveSessionLoaderAbortSymbols(
            SymbolMap map,
            MethodDefinition loaderUpdate,
            MethodDefinition loadSaveData,
            Dictionary<string, TypeDefinition> typeByFullName)
        {
            if (loaderUpdate != null && loaderUpdate.HasBody)
            {
                var ins = loaderUpdate.Body.Instructions;
                int anchorIdx = -1;
                for (int i = 0; i < ins.Count; i++)
                {
                    if (ins[i].OpCode == OpCodes.Ldstr &&
                        string.Equals(ins[i].Operand as string, "Abort loading due to missing roomInfo", StringComparison.Ordinal))
                    {
                        anchorIdx = i;
                        break;
                    }
                }

                if (anchorIdx >= 0)
                {
                    FieldReference worldField = null;
                    FieldReference screenMgrField = null;
                    MethodDefinition popAllMethod = null;
                    MethodDefinition mainMenuCtor = null;
                    MethodDefinition wrapperCtor = null;
                    MethodDefinition pushMethod = null;

                    int end = Math.Min(ins.Count, anchorIdx + 30);
                    for (int i = anchorIdx + 1; i < end; i++)
                    {
                        if (ins[i].OpCode == OpCodes.Ldfld && ins[i].Operand is FieldReference fr)
                        {
                            if (worldField == null &&
                                i + 1 < end &&
                                (ins[i + 1].OpCode == OpCodes.Brfalse_S || ins[i + 1].OpCode == OpCodes.Brfalse ||
                                 (ins[i + 1].OpCode == OpCodes.Callvirt && ins[i + 1].Operand.ToString().IndexOf("::Dispose()", StringComparison.Ordinal) >= 0)))
                            {
                                worldField = fr;
                            }
                            else if (screenMgrField == null &&
                                     i + 1 < end &&
                                     ins[i + 1].OpCode == OpCodes.Callvirt &&
                                     ins[i + 1].Operand is MethodReference popRef &&
                                     popRef.Parameters.Count == 0 &&
                                     popRef.ReturnType.FullName == "System.Void")
                            {
                                screenMgrField = fr;
                                popAllMethod = ResolveMethodDefinition(popRef, typeByFullName);
                            }
                        }
                        else if (ins[i].OpCode == OpCodes.Newobj && ins[i].Operand is MethodReference ctorRef)
                        {
                            if (mainMenuCtor == null && ctorRef.Parameters.Count == 0)
                            {
                                mainMenuCtor = ResolveMethodDefinition(ctorRef, typeByFullName);
                            }
                            else if (mainMenuCtor != null && wrapperCtor == null && ctorRef.Parameters.Count == 2 &&
                                     ctorRef.Parameters[1].ParameterType.FullName == "System.Boolean")
                            {
                                wrapperCtor = ResolveMethodDefinition(ctorRef, typeByFullName);
                            }
                        }
                        else if (wrapperCtor != null && pushMethod == null &&
                                 ins[i].OpCode == OpCodes.Callvirt &&
                                 ins[i].Operand is MethodReference pushRef &&
                                 pushRef.Parameters.Count == 1 &&
                                 pushRef.ReturnType.FullName == "System.Void")
                        {
                            pushMethod = ResolveMethodDefinition(pushRef, typeByFullName);
                        }
                    }

                    if (worldField != null) RegisterField(map, SymbolKeys.Fields.SessionLoaderWorld, worldField, isStatic: false);
                    if (screenMgrField != null) RegisterField(map, SymbolKeys.Fields.SessionLoaderScreenManager, screenMgrField, isStatic: false);
                    if (popAllMethod != null) RegisterMethod(map, SymbolKeys.Methods.ScreenManagerPopAll, popAllMethod);
                    if (pushMethod != null) RegisterMethod(map, SymbolKeys.Methods.ScreenManagerPush, pushMethod);
                    if (mainMenuCtor != null)
                    {
                        RegisterType(map, SymbolKeys.Types.MainMenuScreen, mainMenuCtor.DeclaringType);
                        RegisterMethod(map, SymbolKeys.Methods.MainMenuCtor, mainMenuCtor);
                    }
                    if (wrapperCtor != null)
                    {
                        RegisterType(map, SymbolKeys.Types.MenuWrapperScreen, wrapperCtor.DeclaringType);
                        RegisterMethod(map, SymbolKeys.Methods.MenuWrapperCtor, wrapperCtor);
                    }
                }
            }

            if (loadSaveData != null && loadSaveData.HasBody)
            {
                MethodDefinition popupCreate = FindCalleeMatching(
                    loadSaveData,
                    typeByFullName,
                    m => m.IsStatic &&
                         m.Parameters.Count == 4 &&
                         m.Parameters[0].ParameterType.FullName == "System.String" &&
                         m.Parameters[1].ParameterType.FullName == "System.String" &&
                         m.Parameters[2].ParameterType.FullName == "System.Action" &&
                         m.Parameters[3].ParameterType.FullName == "System.Boolean");
                if (popupCreate != null)
                {
                    RegisterMethod(map, SymbolKeys.Methods.PopupDialogCreate, popupCreate);
                }
            }
        }

        private static void ResolveEntityReplicationBases(
            SymbolMap map,
            MethodDefinition registerDefaults,
            TypeDefinition entityBaseType,
            TypeDefinition wagonBaseType,
            TypeDefinition trainType,
            Dictionary<string, TypeDefinition> typeByFullName)
        {
            TypeDefinition repModeEnum = null;

            // 1. WagonBase.Ctor: public/protected .ctor(string, float, float, ReplicationModeEnum)
            if (wagonBaseType != null)
            {
                MethodDefinition wagonCtor = FindMethodPredicate(
                    wagonBaseType,
                    m => m.IsConstructor &&
                         !m.IsStatic &&
                         (m.IsPublic || m.IsFamily) &&
                         m.Parameters.Count == 4 &&
                         m.Parameters[0].ParameterType.FullName == "System.String" &&
                         m.Parameters[1].ParameterType.FullName == "System.Single" &&
                         m.Parameters[2].ParameterType.FullName == "System.Single" &&
                         typeByFullName.TryGetValue(m.Parameters[3].ParameterType.FullName, out TypeDefinition p3) &&
                         p3.IsEnum);
                if (wagonCtor != null)
                {
                    RegisterMethod(map, SymbolKeys.Methods.WagonBaseCtor, wagonCtor);
                    repModeEnum = typeByFullName[wagonCtor.Parameters[3].ParameterType.FullName];
                    RegisterType(map, SymbolKeys.Types.ReplicationModeEnum, repModeEnum);
                }
            }

            // 2. LocomotiveBase (p.ps : P.PL) returned by parameterless getter on TrainEntity (m.mF::aM()) with public .ctor()
            if (trainType != null && wagonBaseType != null)
            {
                for (int i = 0; i < trainType.Methods.Count; i++)
                {
                    MethodDefinition tm = trainType.Methods[i];
                    if (!tm.IsStatic && tm.Parameters.Count == 0 &&
                        typeByFullName.TryGetValue(tm.ReturnType.FullName, out TypeDefinition retTd) &&
                        retTd.IsPublic && !retTd.IsSealed &&
                        !string.Equals(retTd.FullName, wagonBaseType.FullName, StringComparison.Ordinal) &&
                        DerivesFrom(retTd, wagonBaseType.FullName, typeByFullName))
                    {
                        MethodDefinition locoCtor = FindMethod(retTd, ".ctor", false, "System.Void");
                        if (locoCtor != null && (locoCtor.IsPublic || locoCtor.IsFamily))
                        {
                            RegisterType(map, SymbolKeys.Types.LocomotiveBase, retTd);
                            RegisterMethod(map, SymbolKeys.Methods.LocomotiveBaseCtor, locoCtor);
                            break;
                        }
                    }
                }
            }

            // 3. ItemPropBase (P.Pk) + ColliderShape (L.Ld) + TileBase (n.nq) from EntityCreator.RegisterDefaults (j.jc::A())
            if (registerDefaults != null && registerDefaults.HasBody && entityBaseType != null)
            {
                var directChildCounts = new Dictionary<string, int>(StringComparer.Ordinal);
                var ins = registerDefaults.Body.Instructions;
                for (int i = 0; i < ins.Count; i++)
                {
                    if (ins[i].OpCode == OpCodes.Ldtoken && ins[i].Operand is TypeReference tr &&
                        typeByFullName.TryGetValue(tr.FullName, out TypeDefinition regTd) &&
                        regTd.BaseType != null)
                    {
                        string baseFull = regTd.BaseType.FullName;
                        directChildCounts[baseFull] = directChildCounts.TryGetValue(baseFull, out int c) ? c + 1 : 1;
                    }
                }

                TypeDefinition bestItemPropBase = null;
                MethodDefinition bestItemPropCtor = null;
                TypeDefinition bestColliderShape = null;
                MethodDefinition bestColliderCtor = null;
                int bestItemPropChildren = -1;

                TypeDefinition bestTileBase = null;
                MethodDefinition bestTileCtor = null;
                int bestTileChildren = -1;

                foreach (KeyValuePair<string, int> kvp in directChildCounts)
                {
                    if (!typeByFullName.TryGetValue(kvp.Key, out TypeDefinition baseTd) ||
                        !baseTd.IsPublic || baseTd.IsSealed ||
                        !DerivesFrom(baseTd, entityBaseType.FullName, typeByFullName))
                    {
                        continue;
                    }

                    // ItemPropBase (P.Pk): .ctor(float, float, float, ColliderShape) where ColliderShape is public with public .ctor(float)
                    MethodDefinition itemCtor = FindMethodPredicate(
                        baseTd,
                        m => m.IsConstructor &&
                             (m.IsPublic || m.IsFamily) &&
                             !m.IsStatic &&
                             m.Parameters.Count == 4 &&
                             m.Parameters[0].ParameterType.FullName == "System.Single" &&
                             m.Parameters[1].ParameterType.FullName == "System.Single" &&
                             m.Parameters[2].ParameterType.FullName == "System.Single");
                    if (itemCtor != null &&
                        typeByFullName.TryGetValue(itemCtor.Parameters[3].ParameterType.FullName, out TypeDefinition shapeTd) &&
                        shapeTd.IsPublic)
                    {
                        MethodDefinition radiusCtor = FindMethod(shapeTd, ".ctor", false, "System.Void", "System.Single");
                        if (radiusCtor != null && radiusCtor.IsPublic && kvp.Value > bestItemPropChildren)
                        {
                            bestItemPropChildren = kvp.Value;
                            bestItemPropBase = baseTd;
                            bestItemPropCtor = itemCtor;
                            bestColliderShape = shapeTd;
                            bestColliderCtor = radiusCtor;
                        }
                    }

                    // TileBase (n.nq : M.Mc): non-EntityBase direct child base with public/protected .ctor(ReplicationModeEnum)
                    if (repModeEnum != null &&
                        baseTd.BaseType != null &&
                        !string.Equals(baseTd.BaseType.FullName, entityBaseType.FullName, StringComparison.Ordinal))
                    {
                        MethodDefinition tileCtor = FindMethod(baseTd, ".ctor", false, "System.Void", repModeEnum.FullName);
                        if (tileCtor != null && (tileCtor.IsPublic || tileCtor.IsFamily) && kvp.Value > bestTileChildren)
                        {
                            bestTileChildren = kvp.Value;
                            bestTileBase = baseTd;
                            bestTileCtor = tileCtor;
                        }
                    }
                }

                if (bestItemPropBase != null)
                {
                    RegisterType(map, SymbolKeys.Types.ItemPropBase, bestItemPropBase);
                    RegisterMethod(map, SymbolKeys.Methods.ItemPropBaseCtor, bestItemPropCtor);
                    RegisterType(map, SymbolKeys.Types.ColliderShape, bestColliderShape);
                    RegisterMethod(map, SymbolKeys.Methods.ColliderShapeRadiusCtor, bestColliderCtor);
                }

                if (bestTileBase != null)
                {
                    RegisterType(map, SymbolKeys.Types.TileBase, bestTileBase);
                    RegisterMethod(map, SymbolKeys.Methods.TileBaseCtor, bestTileCtor);
                }
            }
        }

        private static bool CallsAnyMethodOnType(MethodDefinition caller, string declaringTypeFullName)
        {
            if (caller == null || !caller.HasBody) return false;
            var ins = caller.Body.Instructions;
            for (int i = 0; i < ins.Count; i++)
            {
                if ((ins[i].OpCode == OpCodes.Call || ins[i].OpCode == OpCodes.Callvirt) &&
                    ins[i].Operand is MethodReference mr &&
                    string.Equals(mr.DeclaringType.FullName, declaringTypeFullName, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool InstantiatesType(MethodDefinition caller, string typeFullName)
        {
            if (caller == null || !caller.HasBody) return false;
            var ins = caller.Body.Instructions;
            for (int i = 0; i < ins.Count; i++)
            {
                if (ins[i].OpCode == OpCodes.Newobj &&
                    ins[i].Operand is MethodReference ctorRef &&
                    string.Equals(ctorRef.DeclaringType.FullName, typeFullName, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool CallsMethodOnTypeReturning(MethodDefinition caller, string declaringTypeFullName, string returnTypeFullName)
        {
            if (caller == null || !caller.HasBody) return false;
            var ins = caller.Body.Instructions;
            for (int i = 0; i < ins.Count; i++)
            {
                if ((ins[i].OpCode == OpCodes.Call || ins[i].OpCode == OpCodes.Callvirt) &&
                    ins[i].Operand is MethodReference mr &&
                    string.Equals(mr.DeclaringType.FullName, declaringTypeFullName, StringComparison.Ordinal) &&
                    string.Equals(mr.ReturnType.FullName, returnTypeFullName, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool CallsMethodContaining(MethodDefinition caller, string substring)
        {
            if (caller == null || !caller.HasBody) return false;
            var ins = caller.Body.Instructions;
            for (int i = 0; i < ins.Count; i++)
            {
                if ((ins[i].OpCode == OpCodes.Call || ins[i].OpCode == OpCodes.Callvirt) &&
                    ins[i].Operand is MethodReference mr &&
                    mr.FullName.IndexOf(substring, StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool ReferencesString(MethodDefinition method, string literal)
        {
            if (method == null || !method.HasBody) return false;
            var ins = method.Body.Instructions;
            for (int i = 0; i < ins.Count; i++)
            {
                if (ins[i].OpCode == OpCodes.Ldstr &&
                    string.Equals(ins[i].Operand as string, literal, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private static MethodDefinition FindCalleeMatching(
            MethodDefinition caller,
            Dictionary<string, TypeDefinition> typeByFullName,
            Func<MethodDefinition, bool> predicate)
        {
            if (caller == null || !caller.HasBody) return null;
            var ins = caller.Body.Instructions;
            for (int i = 0; i < ins.Count; i++)
            {
                if ((ins[i].OpCode == OpCodes.Call || ins[i].OpCode == OpCodes.Callvirt) &&
                    ins[i].Operand is MethodReference mr)
                {
                    MethodDefinition def = ResolveMethodDefinition(mr, typeByFullName);
                    if (def != null && predicate(def))
                    {
                        return def;
                    }
                }
            }
            return null;
        }

        private static MethodDefinition ResolveMethodDefinition(
            MethodReference mr,
            Dictionary<string, TypeDefinition> typeByFullName)
        {
            if (mr == null || mr.DeclaringType == null) return null;
            if (!typeByFullName.TryGetValue(mr.DeclaringType.FullName, out TypeDefinition td))
            {
                return null;
            }

            for (int i = 0; i < td.Methods.Count; i++)
            {
                MethodDefinition m = td.Methods[i];
                if (!string.Equals(m.Name, mr.Name, StringComparison.Ordinal)) continue;
                if (m.Parameters.Count != mr.Parameters.Count) continue;
                if (!string.Equals(m.ReturnType.FullName, mr.ReturnType.FullName, StringComparison.Ordinal)) continue;

                bool match = true;
                for (int p = 0; p < m.Parameters.Count; p++)
                {
                    if (!string.Equals(m.Parameters[p].ParameterType.FullName, mr.Parameters[p].ParameterType.FullName, StringComparison.Ordinal))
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

        private static TypeDefinition FindDeclaringTypeByString(
            Dictionary<string, List<MethodDefinition>> methodsByString,
            string literal)
        {
            if (methodsByString.TryGetValue(literal, out List<MethodDefinition> list) && list.Count > 0)
            {
                return list[0].DeclaringType;
            }
            return null;
        }

        private static TypeDefinition FindOuterDeclaringTypeByString(
            Dictionary<string, List<MethodDefinition>> methodsByString,
            string literal)
        {
            TypeDefinition td = FindDeclaringTypeByString(methodsByString, literal);
            while (td != null && td.IsNested && td.DeclaringType != null)
            {
                td = td.DeclaringType;
            }
            return td;
        }

        private static TypeDefinition FindOuterDeclaringTypeByStringContaining(
            Dictionary<string, List<MethodDefinition>> methodsByString,
            string substring)
        {
            foreach (KeyValuePair<string, List<MethodDefinition>> kvp in methodsByString)
            {
                if (kvp.Key.IndexOf(substring, StringComparison.Ordinal) >= 0 && kvp.Value.Count > 0)
                {
                    TypeDefinition td = kvp.Value[0].DeclaringType;
                    while (td != null && td.IsNested && td.DeclaringType != null)
                    {
                        td = td.DeclaringType;
                    }
                    return td;
                }
            }
            return null;
        }

        private static MethodDefinition FindMethodByString(
            Dictionary<string, List<MethodDefinition>> methodsByString,
            string literal,
            Func<MethodDefinition, bool> predicate)
        {
            if (!methodsByString.TryGetValue(literal, out List<MethodDefinition> list))
            {
                return null;
            }

            for (int i = 0; i < list.Count; i++)
            {
                if (predicate(list[i]))
                {
                    return list[i];
                }
            }
            return null;
        }

        private static MethodDefinition FindMethod(
            TypeDefinition type,
            string exactName,
            bool isStatic,
            string returnTypeFullName,
            params string[] paramTypeFullNames)
        {
            if (type == null) return null;
            for (int i = 0; i < type.Methods.Count; i++)
            {
                MethodDefinition m = type.Methods[i];
                if (m.IsStatic != isStatic) continue;
                if (exactName != null && !string.Equals(m.Name, exactName, StringComparison.Ordinal)) continue;
                if (returnTypeFullName != null && !string.Equals(m.ReturnType.FullName, returnTypeFullName, StringComparison.Ordinal)) continue;
                if (m.Parameters.Count != paramTypeFullNames.Length) continue;

                bool match = true;
                for (int p = 0; p < paramTypeFullNames.Length; p++)
                {
                    if (paramTypeFullNames[p] != null &&
                        !string.Equals(m.Parameters[p].ParameterType.FullName, paramTypeFullNames[p], StringComparison.Ordinal))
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

        private static MethodDefinition FindMethodPredicate(TypeDefinition type, Func<MethodDefinition, bool> predicate)
        {
            if (type == null) return null;
            for (int i = 0; i < type.Methods.Count; i++)
            {
                if (predicate(type.Methods[i]))
                {
                    return type.Methods[i];
                }
            }
            return null;
        }

        private static void CollectAllTypes(
            Mono.Collections.Generic.Collection<TypeDefinition> source,
            List<TypeDefinition> allTypes,
            Dictionary<string, TypeDefinition> byName)
        {
            for (int i = 0; i < source.Count; i++)
            {
                TypeDefinition td = source[i];
                allTypes.Add(td);
                if (!byName.ContainsKey(td.FullName))
                {
                    byName[td.FullName] = td;
                }

                if (td.HasNestedTypes)
                {
                    CollectAllTypes(td.NestedTypes, allTypes, byName);
                }
            }
        }

        private static void ResolveAssetAudioLocalizationUiSymbols(
            SymbolMap map,
            TypeDefinition assetManagerType,
            Dictionary<string, List<MethodDefinition>> methodsByString,
            List<TypeDefinition> allTypes,
            Dictionary<string, TypeDefinition> typeByFullName)
        {
            // 17. AssetManager (L.Lg) models, sprites, sounds, and initial assets
            if (assetManagerType != null)
            {
                // 17a. 3D model pipeline: Content/meshes/models.xnb -> L.Lg::A(Action<h.hM>), L.Lg::m(), h.hU, K.Kc, h.hl, h.hj+Type, h.hM
                MethodDefinition loadModelsStream = FindMethodPredicate(
                    assetManagerType,
                    m => m.IsStatic &&
                         m.HasBody &&
                         m.Parameters.Count == 1 &&
                         m.Parameters[0].ParameterType is GenericInstanceType git &&
                         git.ElementType.FullName == "System.Action`1" &&
                         ReferencesString(m, "Content/meshes/models.xnb"));

                TypeDefinition gameModelType = null;
                TypeDefinition meshPartType = null;
                TypeDefinition meshDataType = null;
                TypeDefinition vertexType = null;
                TypeDefinition animEnumType = null;

                if (loadModelsStream != null &&
                    loadModelsStream.Parameters[0].ParameterType is GenericInstanceType actionGit &&
                    typeByFullName.TryGetValue(actionGit.GenericArguments[0].FullName, out gameModelType))
                {
                    RegisterType(map, SymbolKeys.Types.GameModel, gameModelType);

                    // Inspect newobj instructions inside LoadModelsStream to find K.Kc, h.hU, h.hl, h.hM ctors
                    var ins = loadModelsStream.Body.Instructions;
                    for (int i = 0; i < ins.Count; i++)
                    {
                        if (ins[i].OpCode != OpCodes.Newobj || !(ins[i].Operand is MethodReference ctorRef)) continue;
                        MethodDefinition ctorDef = ResolveMethodDefinition(ctorRef, typeByFullName);
                        if (ctorDef == null) continue;

                        if (ctorDef.DeclaringType == gameModelType && ctorDef.Parameters.Count == 4)
                        {
                            RegisterMethod(map, SymbolKeys.Methods.GameModelCtor, ctorDef);
                            if (ctorDef.Parameters[0].ParameterType is GenericInstanceType dictGit &&
                                dictGit.GenericArguments.Count == 2)
                            {
                                if (typeByFullName.TryGetValue(dictGit.GenericArguments[0].FullName, out animEnumType))
                                {
                                    RegisterType(map, SymbolKeys.Types.ModelAnimationType, animEnumType);
                                }
                                if (dictGit.GenericArguments[1] is GenericInstanceType listGit &&
                                    listGit.GenericArguments.Count == 1 &&
                                    typeByFullName.TryGetValue(listGit.GenericArguments[0].FullName, out meshPartType))
                                {
                                    RegisterType(map, SymbolKeys.Types.MeshPart, meshPartType);
                                }
                            }
                        }
                        else if (ctorDef.Parameters.Count == 3 &&
                                 ctorDef.Parameters[0].ParameterType.FullName == "Microsoft.Xna.Framework.Vector3" &&
                                 ctorDef.Parameters[1].ParameterType.FullName == "Microsoft.Xna.Framework.Vector3" &&
                                 ctorDef.Parameters[2].ParameterType.FullName == "Microsoft.Xna.Framework.Color")
                        {
                            vertexType = ctorDef.DeclaringType;
                            RegisterType(map, SymbolKeys.Types.VertexPositionColorNormal, vertexType);
                            RegisterMethod(map, SymbolKeys.Methods.VertexCtor, ctorDef);
                        }
                        else if (ctorDef.Parameters.Count == 2 &&
                                 ctorDef.Parameters[1].ParameterType.FullName.StartsWith("System.Nullable`1<Microsoft.Xna.Framework.Matrix>", StringComparison.Ordinal) &&
                                 typeByFullName.TryGetValue(ctorDef.Parameters[0].ParameterType.FullName, out TypeDefinition paramMeshData))
                        {
                            // h.hl::.ctor(K.Kc, Matrix?) -> reliably discovers K.Kc from h.hl ctor parameter
                            meshDataType = paramMeshData;
                            RegisterType(map, SymbolKeys.Types.MeshData, meshDataType);
                            MethodDefinition mdCtor = FindMethodPredicate(
                                meshDataType,
                                m => m.IsConstructor && !m.IsStatic && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == "System.Int32");
                            RegisterMethod(map, SymbolKeys.Methods.MeshDataCtor, mdCtor);
                        }
                    }

                    if (meshPartType != null && meshDataType != null)
                    {
                        MethodDefinition meshPartCtor = FindMethodPredicate(
                            meshPartType,
                            m => m.IsConstructor &&
                                 !m.IsStatic &&
                                 m.Parameters.Count == 2 &&
                                 m.Parameters[0].ParameterType.FullName == meshDataType.FullName);
                        RegisterMethod(map, SymbolKeys.Methods.MeshPartCtor, meshPartCtor);

                        MethodDefinition meshPartSetId = FindMethodPredicate(
                            meshPartType,
                            m => !m.IsStatic &&
                                 !m.IsConstructor &&
                                 !m.IsPrivate &&
                                 m.ReturnType.FullName == "System.Void" &&
                                 m.Parameters.Count == 1 &&
                                 m.Parameters[0].ParameterType.FullName == "System.Int32" &&
                                 m.HasBody &&
                                 m.Body.Instructions.Count <= 8);
                        RegisterMethod(map, SymbolKeys.Methods.MeshPartSetId, meshPartSetId);
                    }

                    if (meshDataType != null && vertexType != null)
                    {
                        string listVertName = "System.Collections.Generic.List`1<" + vertexType.FullName + ">";
                        MethodDefinition getVerts = FindMethodPredicate(
                            meshDataType,
                            m => !m.IsStatic &&
                                 m.Parameters.Count == 0 &&
                                 m.ReturnType.FullName == listVertName);
                        RegisterMethod(map, SymbolKeys.Methods.MeshDataGetVertices, getVerts);

                        // K.Kc::a(int): private void(int) that adds an index to List<short> or promotes to List<int> (> 32767)
                        MethodDefinition addIndex = FindMethodPredicate(
                            meshDataType,
                            m => !m.IsStatic &&
                                 !m.IsConstructor &&
                                 m.ReturnType.FullName == "System.Void" &&
                                 m.Parameters.Count == 1 &&
                                 m.Parameters[0].ParameterType.FullName == "System.Int32" &&
                                 m.HasBody &&
                                 ReferencesInt32(m, 32767));
                        RegisterMethod(map, SymbolKeys.Methods.MeshDataAddIndex, addIndex);
                    }

                    // L.Lg::m() is virtual, calls A(Action<hM>) (exact parameter type match!), and populates BsK
                    MethodDefinition loadModels = FindMethodPredicate(
                        assetManagerType,
                        m => !m.IsStatic &&
                             m.IsVirtual &&
                             !m.IsConstructor &&
                             m.ReturnType.FullName == "System.Void" &&
                             m.Parameters.Count == 0 &&
                             m.HasBody &&
                             CallsMethod(m, loadModelsStream));
                    RegisterMethod(map, SymbolKeys.Methods.AssetLoadModels, loadModels);
                }

                // 17b. 2D sprite pipeline: Content/sprites/info -> L.Lg::M(), L.Lg::Bsl, K.KH
                MethodDefinition loadSprites = FindMethodPredicate(
                    assetManagerType,
                    m => !m.IsStatic &&
                         !m.IsConstructor &&
                         m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 0 &&
                         ReferencesString(m, "Content/sprites/info"));
                RegisterMethod(map, SymbolKeys.Methods.AssetLoadSprites, loadSprites);

                // 17c. Sounds & Initial assets
                MethodDefinition loadSounds = FindMethodPredicate(
                    assetManagerType,
                    m => !m.IsStatic &&
                         !m.IsConstructor &&
                         m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 0 &&
                         (ReferencesString(m, "Content\\sounds\\Master Bank.bank") ||
                          ReferencesString(m, "Content/sounds/Master Bank.bank")));
                RegisterMethod(map, SymbolKeys.Methods.AssetLoadSounds, loadSounds);

                MethodDefinition loadInitial = FindMethodPredicate(
                    assetManagerType,
                    m => !m.IsStatic &&
                         !m.IsConstructor &&
                         m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 0 &&
                         ReferencesString(m, "fonts/fontUnicode"));
                RegisterMethod(map, SymbolKeys.Methods.AssetLoadInitialAssets, loadInitial);

                // 17d. AssetManager fields: Bsj (Dictionary<string, hM>), BsK (List<hl>), Bsl (Dictionary<string, KH>), Bsa (h.hX)
                TypeDefinition audioManagerType = FindOuterDeclaringTypeByString(methodsByString, "bus:/Music/Atmosphere");
                if (audioManagerType != null)
                {
                    RegisterType(map, SymbolKeys.Types.AudioManager, audioManagerType);
                }

                TypeDefinition spriteEntryType = null;
                for (int i = 0; i < assetManagerType.Fields.Count; i++)
                {
                    FieldDefinition fd = assetManagerType.Fields[i];
                    if (fd.IsStatic) continue;

                    if (gameModelType != null &&
                        fd.FieldType is GenericInstanceType dictModel &&
                        dictModel.ElementType.FullName == "System.Collections.Generic.Dictionary`2" &&
                        dictModel.GenericArguments[0].FullName == "System.String" &&
                        dictModel.GenericArguments[1].FullName == gameModelType.FullName)
                    {
                        RegisterField(map, SymbolKeys.Fields.AssetModelsDict, fd, isStatic: false);
                    }
                    else if (meshPartType != null &&
                             fd.FieldType is GenericInstanceType listPart &&
                             listPart.ElementType.FullName == "System.Collections.Generic.List`1" &&
                             listPart.GenericArguments[0].FullName == meshPartType.FullName)
                    {
                        RegisterField(map, SymbolKeys.Fields.AssetMeshPartList, fd, isStatic: false);
                    }
                    else if (audioManagerType != null &&
                             string.Equals(fd.FieldType.FullName, audioManagerType.FullName, StringComparison.Ordinal))
                    {
                        RegisterField(map, SymbolKeys.Fields.AssetAudioManager, fd, isStatic: false);
                    }
                    else if (fd.FieldType is GenericInstanceType dictSprite &&
                             dictSprite.ElementType.FullName == "System.Collections.Generic.Dictionary`2" &&
                             dictSprite.GenericArguments[0].FullName == "System.String" &&
                             typeByFullName.TryGetValue(dictSprite.GenericArguments[1].FullName, out TypeDefinition candidateSprite))
                    {
                        MethodDefinition spriteCtor = FindMethodPredicate(
                            candidateSprite,
                            m => m.IsConstructor &&
                                 !m.IsStatic &&
                                 m.Parameters.Count == 6 &&
                                 m.Parameters[0].ParameterType.FullName == "Microsoft.Xna.Framework.Graphics.Texture2D" &&
                                 m.Parameters[1].ParameterType.FullName == "Microsoft.Xna.Framework.Rectangle" &&
                                 m.Parameters[2].ParameterType.FullName == "Microsoft.Xna.Framework.Rectangle" &&
                                 m.Parameters[3].ParameterType.FullName == "System.String" &&
                                 m.Parameters[4].ParameterType.FullName == "System.Boolean" &&
                                 m.Parameters[5].ParameterType.FullName == "System.Single");
                        if (spriteCtor != null)
                        {
                            spriteEntryType = candidateSprite;
                            RegisterType(map, SymbolKeys.Types.SpriteEntry, spriteEntryType);
                            RegisterMethod(map, SymbolKeys.Methods.SpriteEntryCtor, spriteCtor);
                            RegisterField(map, SymbolKeys.Fields.AssetSpritesDict, fd, isStatic: false);
                        }
                    }
                }

                // 17e. AudioManager (h.hX): StudioSystem field (c.cr) & SetBusVolume(BusEnum, float)
                if (audioManagerType != null)
                {
                    TypeDefinition busEnumType = null;
                    for (int i = 0; i < audioManagerType.NestedTypes.Count; i++)
                    {
                        if (audioManagerType.NestedTypes[i].IsEnum)
                        {
                            busEnumType = audioManagerType.NestedTypes[i];
                            break;
                        }
                    }

                    if (busEnumType != null)
                    {
                        MethodDefinition setBusVol = FindMethodPredicate(
                            audioManagerType,
                            m => !m.IsStatic &&
                                 m.ReturnType.FullName == "System.Void" &&
                                 m.Parameters.Count == 2 &&
                                 m.Parameters[0].ParameterType.FullName == busEnumType.FullName &&
                                 m.Parameters[1].ParameterType.FullName == "System.Single");
                        RegisterMethod(map, SymbolKeys.Methods.AudioSetBusVolume, setBusVol);
                    }

                    for (int i = 0; i < audioManagerType.Fields.Count; i++)
                    {
                        FieldDefinition fd = audioManagerType.Fields[i];
                        if (fd.IsStatic) continue;
                        if (typeByFullName.TryGetValue(fd.FieldType.FullName, out TypeDefinition fType) &&
                            fType.IsValueType &&
                            HasPInvokeEntryPoint(fType, "FMOD_Studio_System_GetCoreSystem"))
                        {
                            RegisterField(map, SymbolKeys.Fields.AudioStudioSystem, fd, isStatic: false);
                            break;
                        }
                    }
                }
            }

            // 18. LocalizationManager (H.HU)
            TypeDefinition locType = FindOuterDeclaringTypeByString(methodsByString, "Error: missing translation for ");
            if (locType != null)
            {
                RegisterType(map, SymbolKeys.Types.LocalizationManager, locType);

                TypeDefinition langEnum = null;
                TypeDefinition idEnum = null;
                for (int i = 0; i < locType.NestedTypes.Count; i++)
                {
                    TypeDefinition nt = locType.NestedTypes[i];
                    if (!nt.IsEnum) continue;
                    if (string.Equals(nt.Name, "LanguageID", StringComparison.Ordinal))
                    {
                        langEnum = nt;
                    }
                    else if (string.Equals(nt.Name, "ID", StringComparison.Ordinal))
                    {
                        idEnum = nt;
                    }
                }

                if (langEnum != null) RegisterType(map, SymbolKeys.Types.LocalizationLanguageEnum, langEnum);
                if (idEnum != null) RegisterType(map, SymbolKeys.Types.LocalizationKeyEnum, idEnum);

                if (idEnum != null)
                {
                    MethodDefinition getText = FindMethodPredicate(
                        locType,
                        m => m.IsStatic &&
                             m.ReturnType.FullName == "System.String" &&
                             m.Parameters.Count == 1 &&
                             m.Parameters[0].ParameterType.FullName == idEnum.FullName);
                    RegisterMethod(map, SymbolKeys.Methods.LocalizationGetText, getText);
                }

                if (idEnum != null && langEnum != null)
                {
                    MethodDefinition getTextForLang = FindMethodPredicate(
                        locType,
                        m => m.IsStatic &&
                             m.ReturnType.FullName == "System.String" &&
                             m.Parameters.Count == 2 &&
                             m.Parameters[0].ParameterType.FullName == idEnum.FullName &&
                             m.Parameters[1].ParameterType.FullName == langEnum.FullName);
                    RegisterMethod(map, SymbolKeys.Methods.LocalizationGetTextForLang, getTextForLang);
                }

                if (langEnum != null)
                {
                    MethodDefinition setLang = FindMethodPredicate(
                        locType,
                        m => m.IsStatic &&
                             m.ReturnType.FullName == "System.Void" &&
                             m.Parameters.Count == 2 &&
                             m.Parameters[0].ParameterType.FullName == langEnum.FullName &&
                             m.Parameters[1].ParameterType.FullName == "System.Boolean");
                    RegisterMethod(map, SymbolKeys.Methods.LocalizationSetLanguage, setLang);

                    MethodDefinition getCurrentLang = FindMethodPredicate(
                        locType,
                        m => m.IsStatic &&
                             m.Parameters.Count == 0 &&
                             m.ReturnType.FullName == langEnum.FullName);
                    RegisterMethod(map, SymbolKeys.Methods.LocalizationGetCurrentLanguage, getCurrentLang);
                }
            }

            // 19. UiParser (H.HA) & UiElementBase (I.If) & UiTextLabel (L.Ll)
            TypeDefinition uiParserType = FindOuterDeclaringTypeByString(methodsByString, "Translation Label declaration not found: ");
            TypeDefinition uiElementBaseType = null;
            if (uiParserType != null)
            {
                RegisterType(map, SymbolKeys.Types.UiParser, uiParserType);

                MethodDefinition resolveLabel = FindMethodPredicate(
                    uiParserType,
                    m => m.IsStatic &&
                         m.ReturnType.FullName == "System.String" &&
                         m.Parameters.Count == 1 &&
                         m.Parameters[0].ParameterType.FullName == "System.String" &&
                         ReferencesString(m, "Translation Label declaration not found: "));
                RegisterMethod(map, SymbolKeys.Methods.UiParserResolveLabel, resolveLabel);

                MethodDefinition registerWidget = FindMethodPredicate(
                    uiParserType,
                    m => !m.IsStatic &&
                         m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 2 &&
                         m.Parameters[0].ParameterType.FullName == "System.String" &&
                         m.Parameters[1].ParameterType is GenericInstanceType fnGit &&
                         fnGit.ElementType.FullName == "System.Func`2" &&
                         fnGit.GenericArguments[0].FullName == "System.Collections.Generic.List`1<System.String>");
                if (registerWidget != null)
                {
                    RegisterMethod(map, SymbolKeys.Methods.UiParserRegisterWidget, registerWidget);
                    if (registerWidget.Parameters[1].ParameterType is GenericInstanceType fnGit &&
                        typeByFullName.TryGetValue(fnGit.GenericArguments[1].FullName, out uiElementBaseType))
                    {
                        RegisterType(map, SymbolKeys.Types.UiElementBase, uiElementBaseType);
                    }
                }

                // Find UiTextLabel (L.Ll) via "text" widget factory in H.HA..cctor
                MethodDefinition uiCctor = FindMethodPredicate(uiParserType, m => m.IsConstructor && m.IsStatic && m.HasBody);
                if (uiCctor != null)
                {
                    MethodDefinition textCallback = FindStringCallbackMethod(uiCctor, "text", typeByFullName);
                    TypeDefinition labelType = FindFirstInstantiatedTypeInAssembly(textCallback, typeByFullName);
                    if (labelType != null)
                    {
                        RegisterType(map, SymbolKeys.Types.UiTextLabel, labelType);
                        MethodDefinition labelCtor = FindMethodPredicate(
                            labelType,
                            m => m.IsConstructor &&
                                 !m.IsStatic &&
                                 m.Parameters.Count == 2 &&
                                 m.Parameters[0].ParameterType.FullName == "System.String" &&
                                 m.Parameters[1].ParameterType.FullName == "System.Boolean");
                        RegisterMethod(map, SymbolKeys.Methods.UiTextLabelCtor, labelCtor);
                    }
                }
            }

            // 20. SettingsScreen (H.Ha) & native settings widgets (o.oj Toggle, n.nx Slider, n.nI Select)
            TypeDefinition settingsScreenType = FindOuterDeclaringTypeByString(methodsByString, "content:Settings.ui");
            if (settingsScreenType != null)
            {
                RegisterType(map, SymbolKeys.Types.SettingsScreen, settingsScreenType);

                MethodDefinition getMenus = FindMethodPredicate(
                    settingsScreenType,
                    m => m.IsStatic &&
                         m.Parameters.Count == 0 &&
                         m.ReturnType.FullName == "System.Collections.Generic.List`1<System.String[]>" &&
                         ReferencesString(m, "ManageGamepads"));
                RegisterMethod(map, SymbolKeys.Methods.SettingsScreenGetMenus, getMenus);

                MethodDefinition regAccess = FindMethodPredicate(
                    settingsScreenType,
                    m => !m.IsStatic &&
                         m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 0 &&
                         ReferencesString(m, "ToggleMotionSickness"));
                RegisterMethod(map, SymbolKeys.Methods.SettingsScreenRegisterAccessibility, regAccess);

                // Extract OnClose (H.Ha::B()) from BuildUi (H.Ha::a()) -> ldftn passed to new Action(this.B)
                MethodDefinition buildUi = FindMethodPredicate(
                    settingsScreenType,
                    m => !m.IsStatic &&
                         m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 0 &&
                         ReferencesString(m, "content:Settings.ui"));
                if (buildUi != null && buildUi.HasBody)
                {
                    var ins = buildUi.Body.Instructions;
                    for (int i = 0; i < ins.Count; i++)
                    {
                        if (ins[i].OpCode == OpCodes.Ldftn && ins[i].Operand is MethodReference mr)
                        {
                            MethodDefinition target = ResolveMethodDefinition(mr, typeByFullName);
                            if (target != null &&
                                target.DeclaringType == settingsScreenType &&
                                !target.IsStatic &&
                                target.Parameters.Count == 0 &&
                                target.ReturnType.FullName == "System.Void")
                            {
                                RegisterMethod(map, SymbolKeys.Methods.SettingsScreenOnClose, target);
                                break;
                            }
                        }
                    }
                }

                // H.Ha::aPc (UiParser field)
                if (uiParserType != null)
                {
                    for (int i = 0; i < settingsScreenType.Fields.Count; i++)
                    {
                        FieldDefinition fd = settingsScreenType.Fields[i];
                        if (!fd.IsStatic && string.Equals(fd.FieldType.FullName, uiParserType.FullName, StringComparison.Ordinal))
                        {
                            RegisterField(map, SymbolKeys.Fields.SettingsScreenUiParser, fd, isStatic: false);
                            break;
                        }
                    }
                }

                // Native Toggle widget (o.oj) from "ToggleMotionSickness"
                if (regAccess != null)
                {
                    MethodDefinition toggleFactory = FindStringCallbackMethod(regAccess, "ToggleMotionSickness", typeByFullName);
                    TypeDefinition toggleType = FindFirstInstantiatedTypeInAssembly(toggleFactory, typeByFullName);
                    if (toggleType != null)
                    {
                        RegisterType(map, SymbolKeys.Types.UiToggleWidget, toggleType);
                        MethodDefinition toggleCtor = FindMethodPredicate(
                            toggleType,
                            m => m.IsConstructor &&
                                 !m.IsStatic &&
                                 m.Parameters.Count == 4 &&
                                 m.Parameters[0].ParameterType.FullName == "System.String" &&
                                 m.Parameters[1].ParameterType.FullName == "System.Boolean" &&
                                 m.Parameters[2].ParameterType.FullName == "System.String" &&
                                 m.Parameters[3].ParameterType.FullName == "System.String");
                        RegisterMethod(map, SymbolKeys.Methods.UiToggleWidgetCtor, toggleCtor);

                        for (int i = 0; i < toggleType.Fields.Count; i++)
                        {
                            FieldDefinition fd = toggleType.Fields[i];
                            if (!fd.IsStatic && fd.FieldType.FullName == "System.Action`1<System.Boolean>")
                            {
                                RegisterField(map, SymbolKeys.Fields.UiToggleOnChanged, fd, isStatic: false);
                                break;
                            }
                        }
                    }

                    // Native Select widget (n.nI) from "ToggleCompasWagonSize"
                    MethodDefinition selectFactory = FindStringCallbackMethod(regAccess, "ToggleCompasWagonSize", typeByFullName);
                    if (selectFactory != null && selectFactory.HasBody)
                    {
                        TypeDefinition selectType = null;
                        var sins = selectFactory.Body.Instructions;
                        for (int i = 0; i < sins.Count; i++)
                        {
                            if (sins[i].OpCode == OpCodes.Newobj && sins[i].Operand is MethodReference mr)
                            {
                                MethodDefinition cd = ResolveMethodDefinition(mr, typeByFullName);
                                if (cd != null &&
                                    cd.Parameters.Count == 1 &&
                                    cd.Parameters[0].ParameterType.FullName == "System.Int32" &&
                                    !cd.DeclaringType.IsNested)
                                {
                                    selectType = cd.DeclaringType;
                                    RegisterType(map, SymbolKeys.Types.UiSelectWidget, selectType);
                                    RegisterMethod(map, SymbolKeys.Methods.UiSelectWidgetCtor, cd);
                                    break;
                                }
                            }
                        }

                        if (selectType != null)
                        {
                            if (uiElementBaseType != null)
                            {
                                MethodDefinition addChild = FindMethodPredicate(
                                    selectType,
                                    m => !m.IsStatic &&
                                         !m.IsConstructor &&
                                         m.ReturnType.FullName == "System.Void" &&
                                         m.Parameters.Count == 1 &&
                                         m.Parameters[0].ParameterType.FullName == uiElementBaseType.FullName);
                                RegisterMethod(map, SymbolKeys.Methods.UiSelectWidgetAddChild, addChild);
                            }

                            MethodDefinition getIdx = FindMethodPredicate(
                                selectType,
                                m => !m.IsStatic &&
                                     !m.IsVirtual &&
                                     !m.IsConstructor &&
                                     !string.Equals(m.Name, "GetHashCode", StringComparison.Ordinal) &&
                                     m.Parameters.Count == 0 &&
                                     m.ReturnType.FullName == "System.Int32");
                            RegisterMethod(map, SymbolKeys.Methods.UiSelectWidgetGetIndex, getIdx);

                            // Find stfld for awk (OnChanged delegate field on base class m.ms)
                            for (int i = 0; i < sins.Count; i++)
                            {
                                if (sins[i].OpCode == OpCodes.Stfld &&
                                    sins[i].Operand is FieldReference fr &&
                                    typeByFullName.TryGetValue(fr.FieldType.FullName, out TypeDefinition delType) &&
                                    delType.BaseType != null &&
                                    delType.BaseType.FullName == "System.MulticastDelegate")
                                {
                                    RegisterField(map, SymbolKeys.Fields.UiSelectOnChanged, fr, isStatic: false);
                                    break;
                                }
                            }
                        }
                    }
                }

                // Native Slider widget (n.nx) from "AudioVolume"
                MethodDefinition regAudio = FindMethodPredicate(
                    settingsScreenType,
                    m => !m.IsStatic &&
                         m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 0 &&
                         ReferencesString(m, "AudioVolume"));
                if (regAudio != null)
                {
                    MethodDefinition sliderFactory = FindStringCallbackMethod(regAudio, "AudioVolume", typeByFullName);
                    if (sliderFactory != null && sliderFactory.HasBody)
                    {
                        var lins = sliderFactory.Body.Instructions;
                        for (int i = 0; i < lins.Count; i++)
                        {
                            if (lins[i].OpCode == OpCodes.Newobj && lins[i].Operand is MethodReference mr)
                            {
                                MethodDefinition cd = ResolveMethodDefinition(mr, typeByFullName);
                                if (cd != null &&
                                    cd.Parameters.Count == 2 &&
                                    cd.Parameters[0].ParameterType.FullName == "System.Int32" &&
                                    cd.Parameters[1].ParameterType.FullName == "System.Int32")
                                {
                                    TypeDefinition sliderType = cd.DeclaringType;
                                    RegisterType(map, SymbolKeys.Types.UiSliderWidget, sliderType);
                                    RegisterMethod(map, SymbolKeys.Methods.UiSliderWidgetCtor, cd);

                                    for (int f = 0; f < sliderType.Fields.Count; f++)
                                    {
                                        FieldDefinition fd = sliderType.Fields[f];
                                        if (!fd.IsStatic && fd.FieldType.FullName == "System.Action`1<System.Int32>")
                                        {
                                            RegisterField(map, SymbolKeys.Fields.UiSliderOnChanged, fd, isStatic: false);
                                            break;
                                        }
                                    }
                                    break;
                                }
                            }
                        }
                    }
                }
            }
        }

        private static bool ReferencesInt32(MethodDefinition method, int value)
        {
            if (method == null || !method.HasBody) return false;
            var ins = method.Body.Instructions;
            for (int i = 0; i < ins.Count; i++)
            {
                if (ins[i].OpCode == OpCodes.Ldc_I4 && ins[i].Operand is int v && v == value)
                {
                    return true;
                }
                if (ins[i].OpCode == OpCodes.Ldc_I4_S && ins[i].Operand is sbyte sv && sv == value)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool CallsMethod(MethodDefinition caller, MethodDefinition target)
        {
            if (caller == null || target == null || !caller.HasBody) return false;
            var ins = caller.Body.Instructions;
            for (int i = 0; i < ins.Count; i++)
            {
                if ((ins[i].OpCode == OpCodes.Call || ins[i].OpCode == OpCodes.Callvirt) &&
                    ins[i].Operand is MethodReference mr &&
                    string.Equals(mr.DeclaringType.FullName, target.DeclaringType.FullName, StringComparison.Ordinal) &&
                    string.Equals(mr.Name, target.Name, StringComparison.Ordinal) &&
                    mr.Parameters.Count == target.Parameters.Count)
                {
                    bool allParamsMatch = true;
                    for (int p = 0; p < mr.Parameters.Count; p++)
                    {
                        if (!string.Equals(mr.Parameters[p].ParameterType.FullName, target.Parameters[p].ParameterType.FullName, StringComparison.Ordinal))
                        {
                            allParamsMatch = false;
                            break;
                        }
                    }
                    if (allParamsMatch) return true;
                }
            }
            return false;
        }

        private static bool HasPInvokeEntryPoint(TypeDefinition type, string entryPoint)
        {
            if (type == null) return false;
            for (int i = 0; i < type.Methods.Count; i++)
            {
                MethodDefinition m = type.Methods[i];
                if (m.HasPInvokeInfo && m.PInvokeInfo != null &&
                    string.Equals(m.PInvokeInfo.EntryPoint, entryPoint, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private static MethodDefinition FindStringCallbackMethod(
            MethodDefinition hostMethod,
            string exactString,
            Dictionary<string, TypeDefinition> typeByFullName)
        {
            if (hostMethod == null || !hostMethod.HasBody) return null;
            var ins = hostMethod.Body.Instructions;
            for (int i = 0; i < ins.Count; i++)
            {
                if (ins[i].OpCode == OpCodes.Ldstr &&
                    ins[i].Operand is string s &&
                    string.Equals(s, exactString, StringComparison.Ordinal))
                {
                    MethodDefinition cb = FindNextLdftnTarget(ins, i, typeByFullName);
                    if (cb != null) return cb;
                }
            }
            return null;
        }

        private static void RegisterType(SymbolMap map, string key, TypeDefinition typeDef)
        {
            if (typeDef != null)
            {
                map.Types[key] = ToClrTypeName(typeDef);
            }
        }

        private static void RegisterMethod(SymbolMap map, string key, MethodDefinition methodDef)
        {
            if (methodDef == null) return;

            var paramNames = new List<string>(methodDef.Parameters.Count);
            for (int i = 0; i < methodDef.Parameters.Count; i++)
            {
                paramNames.Add(ToClrTypeName(methodDef.Parameters[i].ParameterType));
            }

            map.Methods[key] = new MethodSymbol
            {
                DeclaringType = ToClrTypeName(methodDef.DeclaringType),
                Name = methodDef.Name,
                IsStatic = methodDef.IsStatic,
                ReturnType = ToClrTypeName(methodDef.ReturnType),
                ParameterTypes = paramNames
            };
        }

        private static void RegisterField(SymbolMap map, string key, FieldReference fieldRef, bool isStatic)
        {
            if (fieldRef == null) return;

            map.Fields[key] = new FieldSymbol
            {
                DeclaringType = ToClrTypeName(fieldRef.DeclaringType),
                Name = fieldRef.Name,
                IsStatic = isStatic,
                FieldType = ToClrTypeName(fieldRef.FieldType)
            };
        }

        private static void ResolveM5GameplaySymbols(
            SymbolMap map,
            List<TypeDefinition> allTypes,
            Dictionary<string, TypeDefinition> typeByFullName,
            Dictionary<string, List<MethodDefinition>> methodsByString)
        {
            TypeDefinition GetResolved(string key)
            {
                if (map.Types.TryGetValue(key, out string clr))
                {
                    string cecil = clr.Replace('+', '/');
                    if (typeByFullName.TryGetValue(cecil, out TypeDefinition td))
                        return td;
                }
                return null;
            }

            TypeDefinition entityBase = GetResolved(SymbolKeys.Types.EntityBase);
            TypeDefinition wagonBase = GetResolved(SymbolKeys.Types.WagonBase);
            TypeDefinition locoBase = GetResolved(SymbolKeys.Types.LocomotiveBase);
            TypeDefinition wagonTypeEnum = GetResolved(SymbolKeys.Types.WagonTypeEnum);
            TypeDefinition trainType = GetResolved(SymbolKeys.Types.TrainEntity);
            TypeDefinition trainSystem = GetResolved(SymbolKeys.Types.TrainSystem);
            TypeDefinition shopManager = GetResolved(SymbolKeys.Types.ShopManager);
            TypeDefinition gameModel = GetResolved(SymbolKeys.Types.GameModel);
            TypeDefinition biomeEnum = GetResolved(SymbolKeys.Types.BiomeEnum);

            // 1. Entity hierarchy: PhysicsActorBase (o.oi) -> DynamicObjectBase (n.nn) -> SpatialBase (M.Mc) -> EntityBase (j.jF)
            TypeDefinition physicsBase = wagonBase != null && wagonBase.BaseType != null && typeByFullName.TryGetValue(wagonBase.BaseType.FullName, out TypeDefinition pb) ? pb : null;
            TypeDefinition dynamicBase = physicsBase != null && physicsBase.BaseType != null && typeByFullName.TryGetValue(physicsBase.BaseType.FullName, out TypeDefinition db) ? db : null;
            TypeDefinition spatialBase = dynamicBase != null && dynamicBase.BaseType != null && typeByFullName.TryGetValue(dynamicBase.BaseType.FullName, out TypeDefinition sb) ? sb : null;
            RegisterType(map, SymbolKeys.Types.PhysicsActorBase, physicsBase);
            RegisterType(map, SymbolKeys.Types.DynamicObjectBase, dynamicBase);
            RegisterType(map, SymbolKeys.Types.SpatialBase, spatialBase);

            // 2. Synced replication infrastructure (i.iG, i.Lq, i.iF, i.ic) from j.jF::A(ref iG)
            if (entityBase != null)
            {
                MethodDefinition collectMethod = FindMethodPredicate(
                    entityBase,
                    m => !m.IsStatic && m.IsVirtual && m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 1 && m.Parameters[0].ParameterType is ByReferenceType brt &&
                         typeByFullName.ContainsKey(brt.ElementType.FullName));
                if (collectMethod != null)
                {
                    RegisterMethod(map, SymbolKeys.Methods.EntityBaseCollectSynced, collectMethod);
                    TypeDefinition collectorType = typeByFullName[((ByReferenceType)collectMethod.Parameters[0].ParameterType).ElementType.FullName];
                    RegisterType(map, SymbolKeys.Types.SyncedPropCollector, collectorType);

                    MethodDefinition addSlot = FindMethodPredicate(
                        collectorType,
                        m => !m.IsStatic && m.ReturnType.FullName == "System.Void" && m.Parameters.Count == 1 &&
                             typeByFullName.ContainsKey(m.Parameters[0].ParameterType.FullName));
                    if (addSlot != null)
                    {
                        RegisterMethod(map, SymbolKeys.Methods.SyncedCollectorAdd, addSlot);
                        RegisterType(map, SymbolKeys.Types.SyncedSlot, typeByFullName[addSlot.Parameters[0].ParameterType.FullName]);
                    }
                }

                // EntityBase.InitSynced (F()): virtual void() that initializes BEE (LP<int>)
                MethodDefinition initSynced = FindMethodPredicate(
                    entityBase,
                    m => !m.IsStatic && m.IsVirtual && !m.IsConstructor && m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 0 && m.HasBody && m.Body.Instructions.Count >= 3 && m.Body.Instructions.Count <= 15 &&
                         m.Body.Instructions[0].OpCode == OpCodes.Ldarg_0 &&
                         CallsMethodContaining(m, "::A<System.Int32>("));
                RegisterMethod(map, SymbolKeys.Methods.EntityBaseInitSynced, initSynced);

                if (initSynced != null)
                {
                    var ins = initSynced.Body.Instructions;
                    for (int i = 0; i < ins.Count; i++)
                    {
                        if (ins[i].OpCode == OpCodes.Call && ins[i].Operand is MethodReference mr && mr.IsGenericInstance)
                        {
                            if (typeByFullName.TryGetValue(mr.DeclaringType.FullName, out TypeDefinition factoryTd))
                            {
                                RegisterType(map, SymbolKeys.Types.SyncedPropFactory, factoryTd);
                            }
                            if (mr.Parameters.Count == 1 && typeByFullName.TryGetValue(mr.Parameters[0].ParameterType.FullName, out TypeDefinition rateTd) && rateTd.IsEnum)
                            {
                                RegisterType(map, SymbolKeys.Types.SyncedRateEnum, rateTd);
                            }
                        }
                        if (ins[i].OpCode == OpCodes.Stfld && ins[i].Operand is FieldReference fr)
                        {
                            RegisterField(map, SymbolKeys.Fields.EntityBaseOwnerPeer, fr, isStatic: false);
                        }
                    }
                }

                // Dispose: virtual void m() calling DCr?.Invoke(this)
                MethodDefinition disposeMethod = FindMethodPredicate(
                    entityBase,
                    m => !m.IsStatic && m.IsVirtual && !m.IsConstructor && m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 0 && m.HasBody && m.Body.Instructions.Count >= 8 && m.Body.Instructions.Count <= 30 &&
                         CallsMethodContaining(m, "::Invoke("));
                RegisterMethod(map, SymbolKeys.Methods.EntityBaseDispose, disposeMethod);

                // AddChild: non-virtual public void(EntityBase)
                RegisterMethod(map, SymbolKeys.Methods.EntityBaseAddChild,
                    FindMethodPredicate(entityBase, m => !m.IsStatic && !m.IsVirtual && m.IsPublic && !m.IsConstructor &&
                        m.ReturnType.FullName == "System.Void" && m.Parameters.Count == 1 &&
                        string.Equals(m.Parameters[0].ParameterType.FullName, entityBase.FullName, StringComparison.Ordinal)));

                // Destroy: public void(bool) calling Dispose (F(bool)), not the 4-instr setter E(bool)
                RegisterMethod(map, SymbolKeys.Methods.EntityBaseDestroy,
                    FindMethodPredicate(entityBase, m => !m.IsStatic && !m.IsVirtual && m.IsPublic && !m.IsConstructor &&
                        m.ReturnType.FullName == "System.Void" && m.Parameters.Count == 1 &&
                        m.Parameters[0].ParameterType.FullName == "System.Boolean" &&
                        m.HasBody && m.Body.Instructions.Count > 10 &&
                        (disposeMethod == null || CallsExactMethod(m, disposeMethod))));
            }

            // 3. WagonBase methods & fields (P.PL)
            TypeDefinition simCtx = null;
            TypeDefinition renderCtx = null;
            TypeDefinition lightSys = null;
            TypeDefinition playerType = null;
            TypeDefinition renderFlagsEnum = null;
            TypeDefinition commodityItem = null;
            TypeDefinition commodityTypeEnum = null;

            if (wagonBase != null && wagonTypeEnum != null)
            {
                // GetTypeEnum: virtual HH()
                MethodDefinition getTypeEnum = FindMethodPredicate(
                    wagonBase,
                    m => !m.IsStatic && m.IsVirtual && m.Parameters.Count == 0 &&
                         string.Equals(m.ReturnType.FullName, wagonTypeEnum.FullName, StringComparison.Ordinal));
                RegisterMethod(map, SymbolKeys.Methods.WagonBaseGetTypeEnum, getTypeEnum);

                // CreateByType: static PL B(HH)
                MethodDefinition createByType = FindMethodPredicate(
                    wagonBase,
                    m => m.IsStatic && m.Parameters.Count == 1 &&
                         string.Equals(m.Parameters[0].ParameterType.FullName, wagonTypeEnum.FullName, StringComparison.Ordinal) &&
                         string.Equals(m.ReturnType.FullName, wagonBase.FullName, StringComparison.Ordinal));
                RegisterMethod(map, SymbolKeys.Methods.WagonBaseCreateByType, createByType);

                // GetCachedMaxLevel: static int(HH) (two overloads A and a)
                var maxLvlMethods = new List<MethodDefinition>();
                for (int i = 0; i < wagonBase.Methods.Count; i++)
                {
                    MethodDefinition m = wagonBase.Methods[i];
                    if (m.IsStatic && m.Parameters.Count == 1 &&
                        string.Equals(m.Parameters[0].ParameterType.FullName, wagonTypeEnum.FullName, StringComparison.Ordinal) &&
                        m.ReturnType.FullName == "System.Int32")
                    {
                        maxLvlMethods.Add(m);
                    }
                }
                if (maxLvlMethods.Count >= 1) RegisterMethod(map, SymbolKeys.Methods.WagonBaseGetCachedMaxLevel, maxLvlMethods[0]);
                if (maxLvlMethods.Count >= 2) RegisterMethod(map, SymbolKeys.Methods.WagonBaseGetCachedMaxLevelAlt, maxLvlMethods[1]);

                // MaxLevelCache: static Dictionary<HH, int> (first one)
                for (int i = 0; i < wagonBase.Fields.Count; i++)
                {
                    FieldDefinition fd = wagonBase.Fields[i];
                    if (fd.IsStatic && fd.FieldType is GenericInstanceType git &&
                        git.ElementType.FullName == "System.Collections.Generic.Dictionary`2" &&
                        string.Equals(git.GenericArguments[0].FullName, wagonTypeEnum.FullName, StringComparison.Ordinal) &&
                        git.GenericArguments[1].FullName == "System.Int32")
                    {
                        RegisterField(map, SymbolKeys.Fields.WagonBaseMaxLevelCache, fd, isStatic: true);
                        break;
                    }
                }

                // MaxLevel: public int field coD
                for (int i = 0; i < wagonBase.Fields.Count; i++)
                {
                    FieldDefinition fd = wagonBase.Fields[i];
                    if (!fd.IsStatic && fd.IsPublic && !fd.IsLiteral && fd.FieldType.FullName == "System.Int32")
                    {
                        RegisterField(map, SymbolKeys.Fields.WagonBaseMaxLevel, fd, isStatic: false);
                        break;
                    }
                }

                // Model field on DynamicObjectBase (CVo)
                if (gameModel != null && dynamicBase != null)
                {
                    for (int i = 0; i < dynamicBase.Fields.Count; i++)
                    {
                        FieldDefinition fd = dynamicBase.Fields[i];
                        if (!fd.IsStatic && string.Equals(fd.FieldType.FullName, gameModel.FullName, StringComparison.Ordinal))
                        {
                            RegisterField(map, SymbolKeys.Fields.DynamicObjectModel, fd, isStatic: false);
                            RegisterField(map, SymbolKeys.Fields.WagonBaseModel, fd, isStatic: false);
                            break;
                        }
                    }
                }

                // Biome field on DynamicObjectBase (CVR)
                if (biomeEnum != null && dynamicBase != null)
                {
                    for (int i = 0; i < dynamicBase.Fields.Count; i++)
                    {
                        FieldDefinition fd = dynamicBase.Fields[i];
                        if (!fd.IsStatic && string.Equals(fd.FieldType.FullName, biomeEnum.FullName, StringComparison.Ordinal))
                        {
                            RegisterField(map, SymbolKeys.Fields.DynamicObjectBiome, fd, isStatic: false);
                            break;
                        }
                    }
                }

                // WagonBase.Tick: virtual void(Io) referencing "sfx_train_burning" or calling Nv ctor
                MethodDefinition wagonTick = FindMethodPredicate(
                    wagonBase,
                    m => !m.IsStatic && m.IsVirtual && m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 1 && m.HasBody && m.Body.Instructions.Count > 25 &&
                         !m.Parameters[0].ParameterType.IsValueType &&
                         typeByFullName.ContainsKey(m.Parameters[0].ParameterType.FullName));
                if (wagonTick != null)
                {
                    RegisterMethod(map, SymbolKeys.Methods.WagonBaseTick, wagonTick);
                    simCtx = typeByFullName[wagonTick.Parameters[0].ParameterType.FullName];
                    RegisterType(map, SymbolKeys.Types.SimContext, simCtx);
                }

                // WagonBase.RenderModel: virtual void(Matrix, Matrix, ky, hS)
                MethodDefinition renderModel = FindMethodPredicate(
                    wagonBase,
                    m => !m.IsStatic && m.IsVirtual && m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 4 &&
                         m.Parameters[0].ParameterType.FullName == "Microsoft.Xna.Framework.Matrix" &&
                         m.Parameters[1].ParameterType.FullName == "Microsoft.Xna.Framework.Matrix");
                if (renderModel != null)
                {
                    RegisterMethod(map, SymbolKeys.Methods.WagonBaseRenderModel, renderModel);
                    if (typeByFullName.TryGetValue(renderModel.Parameters[2].ParameterType.FullName, out renderCtx))
                        RegisterType(map, SymbolKeys.Types.RenderContext, renderCtx);
                    if (typeByFullName.TryGetValue(renderModel.Parameters[3].ParameterType.FullName, out renderFlagsEnum))
                        RegisterType(map, SymbolKeys.Types.RenderFlagsEnum, renderFlagsEnum);
                }

                // WagonBase.VisualUpdate: override void c(ky)
                if (renderCtx != null)
                {
                    MethodDefinition visUpdate = FindMethodPredicate(
                        wagonBase,
                        m => !m.IsStatic && m.IsVirtual && m.ReturnType.FullName == "System.Void" &&
                             m.Parameters.Count == 1 &&
                             string.Equals(m.Parameters[0].ParameterType.FullName, renderCtx.FullName, StringComparison.Ordinal) &&
                             m.HasBody && m.Body.Instructions.Count > 40);
                    RegisterMethod(map, SymbolKeys.Methods.WagonBaseVisualUpdate, visUpdate);
                }

                // WagonBase.EmitLight: virtual void(mO, float)
                MethodDefinition emitLight = FindMethodPredicate(
                    wagonBase,
                    m => !m.IsStatic && m.IsVirtual && m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 2 && m.Parameters[1].ParameterType.FullName == "System.Single" &&
                         typeByFullName.ContainsKey(m.Parameters[0].ParameterType.FullName));
                if (emitLight != null)
                {
                    RegisterMethod(map, SymbolKeys.Methods.WagonBaseEmitLight, emitLight);
                    lightSys = typeByFullName[emitLight.Parameters[0].ParameterType.FullName];
                    RegisterType(map, SymbolKeys.Types.LightSystem, lightSys);
                    RegisterMethod(map, SymbolKeys.Methods.LightSystemAddLight,
                        FindMethod(lightSys, null, false, "System.Void", "Microsoft.Xna.Framework.Vector3", "System.Single", "System.Single", "System.Single"));
                }

                // WagonBase.OnInteract: protected virtual bool A(bool, bool, PK)
                MethodDefinition onInteract = FindMethodPredicate(
                    wagonBase,
                    m => !m.IsStatic && m.IsVirtual && m.IsFamily && m.ReturnType.FullName == "System.Boolean" &&
                         m.Parameters.Count == 3 &&
                         m.Parameters[0].ParameterType.FullName == "System.Boolean" &&
                         m.Parameters[1].ParameterType.FullName == "System.Boolean" &&
                         typeByFullName.ContainsKey(m.Parameters[2].ParameterType.FullName));
                if (onInteract != null)
                {
                    RegisterMethod(map, SymbolKeys.Methods.WagonBaseOnInteract, onInteract);
                    playerType = typeByFullName[onInteract.Parameters[2].ParameterType.FullName];
                    RegisterType(map, SymbolKeys.Types.PlayerEntity, playerType);
                }

                // WagonBase.CanAcceptItem (C(nn)), CanAcceptCommodity (a(oN.A)), TryInsertItem (A(nn,bool)), ExtractItemAt (c(Vector3)), LayoutChildren (H())
                if (dynamicBase != null)
                {
                    MethodDefinition canAccept = FindMethodPredicate(
                        wagonBase,
                        m => !m.IsStatic && m.IsVirtual && m.IsPublic && m.ReturnType.FullName == "System.Boolean" &&
                             m.Parameters.Count == 1 &&
                             string.Equals(m.Parameters[0].ParameterType.FullName, dynamicBase.FullName, StringComparison.Ordinal) &&
                             !m.IsReuseSlot);
                    // Fallback: reuse slot returning false with tiny body
                    if (canAccept == null)
                    {
                        canAccept = FindMethodPredicate(
                            wagonBase,
                            m => !m.IsStatic && m.IsVirtual && m.IsPublic && m.ReturnType.FullName == "System.Boolean" &&
                                 m.Parameters.Count == 1 &&
                                 string.Equals(m.Parameters[0].ParameterType.FullName, dynamicBase.FullName, StringComparison.Ordinal) &&
                                 m.HasBody && m.Body.Instructions.Count <= 4);
                    }
                    RegisterMethod(map, SymbolKeys.Methods.WagonBaseCanAcceptItem, canAccept);

                    MethodDefinition canAcceptComm = FindMethodPredicate(
                        wagonBase,
                        m => !m.IsStatic && m.IsVirtual && m.IsPublic && m.ReturnType.FullName == "System.Boolean" &&
                             m.Parameters.Count == 1 &&
                             typeByFullName.TryGetValue(m.Parameters[0].ParameterType.FullName, out TypeDefinition et) && et.IsEnum);
                    if (canAcceptComm != null)
                    {
                        RegisterMethod(map, SymbolKeys.Methods.WagonBaseCanAcceptCommodity, canAcceptComm);
                        commodityTypeEnum = typeByFullName[canAcceptComm.Parameters[0].ParameterType.FullName];
                        RegisterType(map, SymbolKeys.Types.CommodityTypeEnum, commodityTypeEnum);
                        if (commodityTypeEnum.DeclaringType != null)
                        {
                            commodityItem = commodityTypeEnum.DeclaringType;
                            RegisterType(map, SymbolKeys.Types.CommodityItem, commodityItem);
                            RegisterMethod(map, SymbolKeys.Methods.CommodityItemCtor,
                                FindMethodPredicate(commodityItem, m => m.IsConstructor && !m.IsStatic && m.Parameters.Count == 2));
                        }
                    }

                    RegisterMethod(map, SymbolKeys.Methods.WagonBaseTryInsertItem,
                        FindMethod(wagonBase, null, false, "System.Boolean", dynamicBase.FullName, "System.Boolean"));
                    RegisterMethod(map, SymbolKeys.Methods.WagonBaseExtractItemAt,
                        FindMethod(dynamicBase, null, false, dynamicBase.FullName, "Microsoft.Xna.Framework.Vector3"));
                }

                // LayoutChildren (H()): virtual void() on SpatialBase
                if (spatialBase != null)
                {
                    RegisterMethod(map, SymbolKeys.Methods.WagonBaseLayoutChildren,
                        FindMethodPredicate(spatialBase, m => !m.IsStatic && m.IsVirtual && m.IsPublic && !m.IsConstructor &&
                            m.ReturnType.FullName == "System.Void" && m.Parameters.Count == 0 &&
                            m.HasBody && m.Body.Instructions.Count <= 3));
                }

                // Ignite (Bb()): protected virtual void() referencing "sfx_train_burning"
                MethodDefinition igniteMethod = FindMethodPredicate(
                    wagonBase,
                    m => !m.IsStatic && m.IsVirtual && m.IsFamily && m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 0 && ReferencesString(m, "sfx_train_burning"));
                RegisterMethod(map, SymbolKeys.Methods.WagonBaseIgnite, igniteMethod);

                // Destroyed setter (D(bool)) calls Ba() which references "sfx_train_explode"
                MethodDefinition explodeMethod = FindMethodPredicate(
                    wagonBase,
                    m => !m.IsStatic && m.IsVirtual && m.IsFamily && m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 0 && ReferencesString(m, "sfx_train_explode"));
                if (explodeMethod != null)
                {
                    MethodDefinition setDestroyed = FindMethodPredicate(
                        wagonBase,
                        m => !m.IsStatic && m.IsPublic && m.ReturnType.FullName == "System.Void" &&
                             m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == "System.Boolean" &&
                             CallsExactMethod(m, explodeMethod));
                    RegisterMethod(map, SymbolKeys.Methods.WagonBaseSetDestroyed, setDestroyed);
                    if (setDestroyed != null && setDestroyed.HasBody)
                    {
                        var ins = setDestroyed.Body.Instructions;
                        for (int i = 0; i < ins.Count; i++)
                        {
                            if (ins[i].OpCode == OpCodes.Stfld && ins[i].Operand is FieldReference fr && fr.FieldType.FullName == "System.Boolean")
                            {
                                RegisterField(map, SymbolKeys.Fields.WagonBaseDestroyed, fr, isStatic: false);
                                break;
                            }
                        }
                    }
                }

                // RecalculateAdjacency (BN()): calls A(PL, int) which checks isinst Supercharger, isinst Ghost, isinst QL!
                MethodDefinition adjHelper = FindMethodPredicate(
                    wagonBase,
                    m => !m.IsStatic && m.IsPrivate && m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 2 &&
                         string.Equals(m.Parameters[0].ParameterType.FullName, wagonBase.FullName, StringComparison.Ordinal) &&
                         m.Parameters[1].ParameterType.FullName == "System.Int32");
                if (adjHelper != null)
                {
                    MethodDefinition recalcAdj = FindMethodPredicate(
                        wagonBase,
                        m => !m.IsStatic && m.IsPublic && m.ReturnType.FullName == "System.Void" &&
                             m.Parameters.Count == 0 && CallsExactMethod(m, adjHelper));
                    RegisterMethod(map, SymbolKeys.Methods.WagonBaseRecalculateAdjacency, recalcAdj);

                    // Find LocomotiveEngine (Q.QL) inside adjHelper: isinst deriving from LocomotiveBase (p.ps)
                    if (locoBase != null && adjHelper.HasBody)
                    {
                        var ins = adjHelper.Body.Instructions;
                        for (int i = 0; i < ins.Count; i++)
                        {
                            if (ins[i].OpCode == OpCodes.Isinst && ins[i].Operand is TypeReference tr &&
                                typeByFullName.TryGetValue(tr.FullName, out TypeDefinition td) &&
                                DerivesFrom(td, locoBase.FullName, typeByFullName))
                            {
                                RegisterType(map, SymbolKeys.Types.LocomotiveEngine, td);
                                if (simCtx != null)
                                {
                                    RegisterMethod(map, SymbolKeys.Methods.LocomotiveEngineTick,
                                        FindMethodPredicate(td, m => !m.IsStatic && m.IsVirtual && m.IsPublic &&
                                            m.ReturnType.FullName == "System.Void" && m.Parameters.Count == 1 &&
                                            string.Equals(m.Parameters[0].ParameterType.FullName, simCtx.FullName, StringComparison.Ordinal) &&
                                            (wagonTick == null || string.Equals(m.Name, wagonTick.Name, StringComparison.Ordinal))));
                                }
                                break;
                            }
                        }
                    }

                    // Extract WagonBase.SetOverheat / SetMaxOverheat / Level / EffectiveLevel from setters
                    if (wagonTick != null && wagonTick.HasBody)
                    {
                        var ins = wagonTick.Body.Instructions;
                        for (int i = 0; i < ins.Count; i++)
                        {
                            if (ins[i].OpCode == OpCodes.Callvirt && ins[i].Operand is MethodReference mr &&
                                string.Equals(mr.DeclaringType.FullName, wagonBase.FullName, StringComparison.Ordinal) &&
                                mr.ReturnType.FullName == "System.Void" && mr.Parameters.Count == 1 &&
                                mr.Parameters[0].ParameterType.FullName == "System.Single")
                            {
                                RegisterMethod(map, SymbolKeys.Methods.WagonBaseSetOverheat, ResolveMethodDefinition(mr, typeByFullName));
                                break;
                            }
                        }
                    }
                    if (adjHelper.HasBody)
                    {
                        var ins = adjHelper.Body.Instructions;
                        for (int i = 0; i < ins.Count; i++)
                        {
                            if ((ins[i].OpCode == OpCodes.Call || ins[i].OpCode == OpCodes.Callvirt) &&
                                ins[i].Operand is MethodReference mr &&
                                string.Equals(mr.DeclaringType.FullName, wagonBase.FullName, StringComparison.Ordinal) &&
                                mr.ReturnType.FullName == "System.Void" && mr.Parameters.Count == 1 &&
                                mr.Parameters[0].ParameterType.FullName == "System.Single")
                            {
                                RegisterMethod(map, SymbolKeys.Methods.WagonBaseSetMaxOverheat, ResolveMethodDefinition(mr, typeByFullName));
                                break;
                            }
                        }
                    }

                    // Overheat & MaxOverheat fields
                    for (int i = 0; i < wagonBase.Fields.Count; i++)
                    {
                        FieldDefinition fd = wagonBase.Fields[i];
                        if (fd.IsStatic || fd.FieldType.FullName != "System.Single") continue;
                        if (fd.IsPrivate && !map.Fields.ContainsKey(SymbolKeys.Fields.WagonBaseOverheat))
                        {
                            // Wait to assign from SetOverheat method body below
                        }
                    }
                    if (map.Methods.TryGetValue(SymbolKeys.Methods.WagonBaseSetOverheat, out MethodSymbol sohSym))
                    {
                        MethodDefinition sohDef = FindMethod(wagonBase, sohSym.Name, false, "System.Void", "System.Single");
                        if (sohDef != null && sohDef.HasBody)
                        {
                            for (int i = 0; i < sohDef.Body.Instructions.Count; i++)
                            {
                                if (sohDef.Body.Instructions[i].OpCode == OpCodes.Stfld &&
                                    sohDef.Body.Instructions[i].Operand is FieldReference fr &&
                                    fr.FieldType.FullName == "System.Single")
                                {
                                    RegisterField(map, SymbolKeys.Fields.WagonBaseOverheat, fr, isStatic: false);
                                    break;
                                }
                            }
                        }
                    }
                    if (map.Methods.TryGetValue(SymbolKeys.Methods.WagonBaseSetMaxOverheat, out MethodSymbol smhSym))
                    {
                        MethodDefinition smhDef = FindMethod(wagonBase, smhSym.Name, false, "System.Void", "System.Single");
                        if (smhDef != null && smhDef.HasBody)
                        {
                            for (int i = 0; i < smhDef.Body.Instructions.Count; i++)
                            {
                                if (smhDef.Body.Instructions[i].OpCode == OpCodes.Stfld &&
                                    smhDef.Body.Instructions[i].Operand is FieldReference fr &&
                                    fr.FieldType.FullName == "System.Single")
                                {
                                    RegisterField(map, SymbolKeys.Fields.WagonBaseMaxOverheat, fr, isStatic: false);
                                    break;
                                }
                            }
                        }
                    }

                    // Level (coF) & EffectiveLevel (cof): compiler-generated backing field for EffectiveLevel setter D(int), manual private field for Level setter c(int)
                    var intSetters = new List<MethodDefinition>();
                    for (int i = 0; i < wagonBase.Methods.Count; i++)
                    {
                        MethodDefinition m = wagonBase.Methods[i];
                        if (!m.IsStatic && m.ReturnType.FullName == "System.Void" && m.Parameters.Count == 1 &&
                            m.Parameters[0].ParameterType.FullName == "System.Int32" && !m.IsConstructor)
                        {
                            intSetters.Add(m);
                        }
                    }
                    for (int i = 0; i < intSetters.Count; i++)
                    {
                        MethodDefinition m = intSetters[i];
                        if (m.IsPrivate && m.HasBody && m.Body.Instructions.Count <= 5)
                        {
                            for (int k = 0; k < m.Body.Instructions.Count; k++)
                            {
                                if (m.Body.Instructions[k].OpCode == OpCodes.Stfld &&
                                    m.Body.Instructions[k].Operand is FieldReference fr)
                                {
                                    RegisterField(map, SymbolKeys.Fields.WagonBaseEffectiveLevel, fr, isStatic: false);
                                    break;
                                }
                            }
                        }
                        else if (m.IsPublic && m.HasBody && m.Body.Instructions.Count > 10)
                        {
                            for (int k = 0; k < m.Body.Instructions.Count; k++)
                            {
                                if (m.Body.Instructions[k].OpCode == OpCodes.Stfld &&
                                    m.Body.Instructions[k].Operand is FieldReference fr)
                                {
                                    RegisterField(map, SymbolKeys.Fields.WagonBaseLevel, fr, isStatic: false);
                                    break;
                                }
                            }
                        }
                    }

                    // OnLevelChanged (BD()) is called directly from Level setter c(int)
                    MethodDefinition levelSetter = intSetters.Find(m => m.IsPublic && m.HasBody && m.Body.Instructions.Count > 10);
                    if (levelSetter != null)
                    {
                        MethodDefinition onLvlChanged = FindCalleeMatching(
                            levelSetter,
                            typeByFullName,
                            m => !m.IsStatic && m.IsVirtual && m.IsFamily && m.DeclaringType == wagonBase &&
                                 m.ReturnType.FullName == "System.Void" && m.Parameters.Count == 0);
                        RegisterMethod(map, SymbolKeys.Methods.WagonBaseOnLevelChanged, onLvlChanged);
                    }

                    // OnAttached (Bc()): virtual void() called from TrainEntity.InsertWagon (A(int, PL))
                    if (trainType != null)
                    {
                        MethodDefinition insertWagon = FindMethod(trainType, null, false, "System.Void", "System.Int32", wagonBase.FullName);
                        if (insertWagon != null)
                        {
                            MethodDefinition onAttached = FindCalleeMatching(
                                insertWagon,
                                typeByFullName,
                                m => !m.IsStatic && m.IsVirtual && m.IsPublic && m.DeclaringType == wagonBase &&
                                     m.ReturnType.FullName == "System.Void" && m.Parameters.Count == 0);
                            RegisterMethod(map, SymbolKeys.Methods.WagonBaseOnAttached, onAttached);

                            // TrainEntity.at() sets FrontNeighbor (coJ) and BackNeighbor (coj) and Train (coK)
                            MethodDefinition relink = FindCalleeMatching(
                                insertWagon,
                                typeByFullName,
                                m => !m.IsStatic && m.IsPrivate && m.DeclaringType == trainType &&
                                     m.ReturnType.FullName == "System.Void" && m.Parameters.Count == 0 &&
                                     CallsExactMethod(m, recalcAdj));
                            if (relink != null && relink.HasBody)
                            {
                                var setterCalls = new List<MethodDefinition>();
                                foreach (Instruction ins in relink.Body.Instructions)
                                {
                                    if (ins.OpCode == OpCodes.Callvirt && ins.Operand is MethodReference mr &&
                                        string.Equals(mr.DeclaringType.FullName, wagonBase.FullName, StringComparison.Ordinal) &&
                                        mr.Parameters.Count == 1 &&
                                        string.Equals(mr.Parameters[0].ParameterType.FullName, wagonBase.FullName, StringComparison.Ordinal))
                                    {
                                        MethodDefinition sDef = ResolveMethodDefinition(mr, typeByFullName);
                                        if (sDef != null && !setterCalls.Contains(sDef)) setterCalls.Add(sDef);
                                    }
                                    if (ins.OpCode == OpCodes.Callvirt && ins.Operand is MethodReference tmr &&
                                        string.Equals(tmr.DeclaringType.FullName, wagonBase.FullName, StringComparison.Ordinal) &&
                                        tmr.Parameters.Count == 1 &&
                                        string.Equals(tmr.Parameters[0].ParameterType.FullName, trainType.FullName, StringComparison.Ordinal))
                                    {
                                        MethodDefinition tSet = ResolveMethodDefinition(tmr, typeByFullName);
                                        if (tSet != null && tSet.HasBody)
                                        {
                                            foreach (Instruction ti in tSet.Body.Instructions)
                                            {
                                                if (ti.OpCode == OpCodes.Stfld && ti.Operand is FieldReference tfr)
                                                {
                                                    RegisterField(map, SymbolKeys.Fields.WagonBaseTrain, tfr, isStatic: false);
                                                    break;
                                                }
                                            }
                                        }
                                    }
                                }
                                if (setterCalls.Count >= 1 && setterCalls[0].HasBody)
                                {
                                    foreach (Instruction fi in setterCalls[0].Body.Instructions)
                                        if (fi.OpCode == OpCodes.Stfld && fi.Operand is FieldReference ffr)
                                        { RegisterField(map, SymbolKeys.Fields.WagonBaseFrontNeighbor, ffr, isStatic: false); break; }
                                }
                                if (setterCalls.Count >= 2 && setterCalls[1].HasBody)
                                {
                                    foreach (Instruction bi in setterCalls[1].Body.Instructions)
                                        if (bi.OpCode == OpCodes.Stfld && bi.Operand is FieldReference bfr)
                                        { RegisterField(map, SymbolKeys.Fields.WagonBaseBackNeighbor, bfr, isStatic: false); break; }
                                }
                            }
                        }
                    }
                }
            }

            // 4. TrainEntity methods (m.mF)
            if (trainType != null && wagonBase != null)
            {
                string listWagonName = "System.Collections.Generic.List`1<" + wagonBase.FullName + ">";
                RegisterMethod(map, SymbolKeys.Methods.TrainEntityGetCarriages, FindMethod(trainType, null, false, listWagonName));
                RegisterMethod(map, SymbolKeys.Methods.TrainEntityGetMaxCarriages,
                    FindMethodPredicate(trainType, m => !m.IsStatic && m.ReturnType.FullName == "System.Int32" &&
                        m.Parameters.Count == 0 && m.HasBody && m.Body.Instructions.Count >= 15 && m.Body.Instructions.Count <= 55 &&
                        ReferencesInt32(m, 11)));
                if (locoBase != null)
                {
                    RegisterMethod(map, SymbolKeys.Methods.TrainEntityGetLocomotive, FindMethod(trainType, null, false, locoBase.FullName));
                }
                if (map.Methods.TryGetValue(SymbolKeys.Methods.WagonBaseSetOverheat, out MethodSymbol soh))
                {
                    MethodDefinition coolAll = FindMethodPredicate(
                        trainType,
                        m => !m.IsStatic && m.IsPublic && m.ReturnType.FullName == "System.Void" &&
                             m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == "System.Single" &&
                             m.HasBody && CallsMethodContaining(m, "::" + soh.Name + "("));
                    RegisterMethod(map, SymbolKeys.Methods.TrainEntityCoolAll, coolAll);

                    MethodDefinition extAll = FindMethodPredicate(
                        trainType,
                        m => !m.IsStatic && m.IsPublic && m.ReturnType.FullName == "System.Void" &&
                             m.Parameters.Count == 0 && m.HasBody && m.Body.Instructions.Count <= 25 &&
                             CallsMethodContaining(m, "::" + soh.Name + "("));
                    RegisterMethod(map, SymbolKeys.Methods.TrainEntityExtinguishAll, extAll);
                }

                // StartMoving (av) / StopMoving (aV): public void() calling OnStartMoving/OnStopMoving on wagons
                MethodDefinition startMove = FindMethodPredicate(
                    trainType,
                    m => !m.IsStatic && m.IsPublic && m.ReturnType.FullName == "System.Void" &&
                         m.Parameters.Count == 0 && ReferencesString(m, "./"));
                RegisterMethod(map, SymbolKeys.Methods.TrainEntityStartMoving, startMove);

                if (startMove != null)
                {
                    MethodDefinition stopMove = FindMethodPredicate(
                        trainType,
                        m => !m.IsStatic && m.IsPublic && m.ReturnType.FullName == "System.Void" &&
                             m.Parameters.Count == 0 && m.HasBody && m.Body.Instructions.Count >= 18 && m.Body.Instructions.Count <= 35 &&
                             m != startMove && CallsMethodContaining(m, "::A(") &&
                             ReferencesFieldType(m, listWagonName.Replace("System.Collections.Generic.List`1<", "").TrimEnd('>')) == false);
                    // Reliable fallback: TrainEntity.c(bool) calls av() on true and aV() on false
                    MethodDefinition setMoving = FindMethodPredicate(
                        trainType,
                        m => !m.IsStatic && m.IsPrivate && m.ReturnType.FullName == "System.Void" &&
                             m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == "System.Boolean" &&
                             CallsExactMethod(m, startMove));
                    if (setMoving != null && setMoving.HasBody)
                    {
                        foreach (Instruction ins in setMoving.Body.Instructions)
                        {
                            if (ins.OpCode == OpCodes.Call && ins.Operand is MethodReference mr &&
                                string.Equals(mr.DeclaringType.FullName, trainType.FullName, StringComparison.Ordinal) &&
                                mr.Parameters.Count == 0 && !string.Equals(mr.Name, startMove.Name, StringComparison.Ordinal))
                            {
                                RegisterMethod(map, SymbolKeys.Methods.TrainEntityStopMoving, ResolveMethodDefinition(mr, typeByFullName));
                                break;
                            }
                        }
                    }
                    else
                    {
                        RegisterMethod(map, SymbolKeys.Methods.TrainEntityStopMoving, stopMove);
                    }
                }
            }

            // 5. TrainSystem.Trains field (N.NV::CPA)
            if (trainSystem != null && trainType != null)
            {
                string listTrainName = "System.Collections.Generic.List`1<" + trainType.FullName + ">";
                for (int i = 0; i < trainSystem.Fields.Count; i++)
                {
                    FieldDefinition fd = trainSystem.Fields[i];
                    if (!fd.IsStatic && string.Equals(fd.FieldType.FullName, listTrainName, StringComparison.Ordinal))
                    {
                        RegisterField(map, SymbolKeys.Fields.TrainSystemTrains, fd, isStatic: false);
                        break;
                    }
                }
            }

            // 6. Shop offers: ShopOfferBase (P.PW), ShopWagonOffer (Q.QD), ShopUpgradeOffer (Q.QO)
            if (shopManager != null && wagonTypeEnum != null && wagonBase != null)
            {
                MethodDefinition genShop = map.Methods.TryGetValue(SymbolKeys.Methods.ShopGenerate, out MethodSymbol gs)
                    ? FindMethod(shopManager, gs.Name, false, gs.ReturnType, gs.ParameterTypes.ToArray())
                    : null;
                TypeDefinition shopWagonOffer = null;
                TypeDefinition shopUpgradeOffer = null;
                if (genShop != null && genShop.HasBody)
                {
                    foreach (Instruction ins in genShop.Body.Instructions)
                    {
                        if (ins.OpCode == OpCodes.Newobj && ins.Operand is MethodReference ctorRef &&
                            typeByFullName.TryGetValue(ctorRef.DeclaringType.FullName, out TypeDefinition td))
                        {
                            if (ctorRef.Parameters.Count == 4 &&
                                string.Equals(ctorRef.Parameters[0].ParameterType.FullName, shopManager.FullName, StringComparison.Ordinal) &&
                                ctorRef.Parameters[1].ParameterType.FullName == "System.Int32" &&
                                string.Equals(ctorRef.Parameters[2].ParameterType.FullName, wagonTypeEnum.FullName, StringComparison.Ordinal) &&
                                ctorRef.Parameters[3].ParameterType.FullName == "System.Int32")
                            {
                                shopWagonOffer = td;
                                RegisterType(map, SymbolKeys.Types.ShopWagonOffer, shopWagonOffer);
                            }
                            else if (ctorRef.Parameters.Count == 4 &&
                                string.Equals(ctorRef.Parameters[0].ParameterType.FullName, wagonTypeEnum.FullName, StringComparison.Ordinal) &&
                                string.Equals(ctorRef.Parameters[3].ParameterType.FullName, shopManager.FullName, StringComparison.Ordinal))
                            {
                                shopUpgradeOffer = td;
                                RegisterType(map, SymbolKeys.Types.ShopUpgradeOffer, shopUpgradeOffer);
                            }
                        }
                    }
                }

                if (shopWagonOffer != null && shopWagonOffer.BaseType != null &&
                    typeByFullName.TryGetValue(shopWagonOffer.BaseType.FullName, out TypeDefinition shopOfferBase))
                {
                    RegisterType(map, SymbolKeys.Types.ShopOfferBase, shopOfferBase);

                    string listOfferName = "System.Collections.Generic.List`1<" + shopOfferBase.FullName + ">";
                    for (int i = 0; i < shopManager.Fields.Count; i++)
                    {
                        FieldDefinition fd = shopManager.Fields[i];
                        if (!fd.IsStatic && string.Equals(fd.FieldType.FullName, listOfferName, StringComparison.Ordinal))
                        {
                            RegisterField(map, SymbolKeys.Fields.ShopManagerOffers, fd, isStatic: false);
                            break;
                        }
                    }

                    // ShopOfferBase.Price (cQu): compiler-generated int field set by D(int)
                    MethodDefinition priceSetter = FindMethodPredicate(
                        shopOfferBase,
                        m => !m.IsStatic && m.IsFamily && m.ReturnType.FullName == "System.Void" &&
                             m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == "System.Int32" &&
                             m.HasBody && m.Body.Instructions.Count <= 5);
                    if (priceSetter != null)
                    {
                        foreach (Instruction ins in priceSetter.Body.Instructions)
                        {
                            if (ins.OpCode == OpCodes.Stfld && ins.Operand is FieldReference fr)
                            {
                                RegisterField(map, SymbolKeys.Fields.ShopOfferPrice, fr, isStatic: false);
                                break;
                            }
                        }
                    }

                    RegisterMethod(map, SymbolKeys.Methods.ShopWagonOfferCtor,
                        FindMethod(shopWagonOffer, ".ctor", false, "System.Void", shopManager.FullName, "System.Int32", wagonTypeEnum.FullName, "System.Int32"));
                    RegisterMethod(map, SymbolKeys.Methods.ShopWagonOfferRefresh,
                        FindMethodPredicate(shopWagonOffer, m => !m.IsStatic && m.IsVirtual && m.IsFamily &&
                            m.ReturnType.FullName == "System.Void" && m.Parameters.Count == 0 &&
                            m.HasBody && m.Body.Instructions.Count > 50));
                }

                if (shopUpgradeOffer != null)
                {
                    RegisterMethod(map, SymbolKeys.Methods.ShopUpgradeOfferCtor,
                        FindMethod(shopUpgradeOffer, ".ctor", false, "System.Void", wagonTypeEnum.FullName, "System.Int32", "System.Int32", shopManager.FullName));
                    RegisterMethod(map, SymbolKeys.Methods.ShopUpgradeOfferRefresh,
                        FindMethodPredicate(shopUpgradeOffer, m => !m.IsStatic && m.IsVirtual && m.IsFamily &&
                            m.ReturnType.FullName == "System.Void" && m.Parameters.Count == 0));
                    RegisterMethod(map, SymbolKeys.Methods.ShopUpgradeOfferCanApplyTo,
                        FindMethod(shopUpgradeOffer, null, false, "System.Boolean", wagonBase.FullName));
                    RegisterMethod(map, SymbolKeys.Methods.ShopUpgradeOfferApply,
                        FindMethodPredicate(shopUpgradeOffer, m => !m.IsStatic && m.IsVirtual && m.IsPublic &&
                            m.ReturnType.FullName == "System.Void" && m.Parameters.Count == 0 &&
                            m.HasBody && m.Body.Instructions.Count >= 6 && m.Body.Instructions.Count <= 20));
                }
            }

            // 7. World tiles, items, entities, particles, overlay & GameModel draw
            if (gameModel != null && renderFlagsEnum != null)
            {
                RegisterMethod(map, SymbolKeys.Methods.GameModelDraw,
                    FindMethodPredicate(gameModel, m => !m.IsStatic && m.Parameters.Count == 3 &&
                        m.Parameters[0].ParameterType.FullName == "Microsoft.Xna.Framework.Matrix" &&
                        string.Equals(m.Parameters[2].ParameterType.FullName, renderFlagsEnum.FullName, StringComparison.Ordinal)));
                RegisterMethod(map, SymbolKeys.Methods.GameModelDrawTinted,
                    FindMethodPredicate(gameModel, m => !m.IsStatic && m.Parameters.Count == 4 &&
                        m.Parameters[0].ParameterType.FullName == "Microsoft.Xna.Framework.Matrix" &&
                        m.Parameters[1].ParameterType.FullName == "Microsoft.Xna.Framework.Vector4" &&
                        string.Equals(m.Parameters[3].ParameterType.FullName, renderFlagsEnum.FullName, StringComparison.Ordinal)));
            }

            // HudOverlayInterface (J.JZ): interface with single void(RenderContext) method implemented by DynamiteWagon
            if (renderCtx != null && map.Wagons.TryGetValue("dynamite", out string dynClr) &&
                typeByFullName.TryGetValue(dynClr, out TypeDefinition dynWagon))
            {
                for (int i = 0; i < dynWagon.Interfaces.Count; i++)
                {
                    if (typeByFullName.TryGetValue(dynWagon.Interfaces[i].InterfaceType.FullName, out TypeDefinition ifaceTd) &&
                        ifaceTd.IsInterface && ifaceTd.Methods.Count == 1 &&
                        ifaceTd.Methods[0].Parameters.Count == 1 &&
                        string.Equals(ifaceTd.Methods[0].Parameters[0].ParameterType.FullName, renderCtx.FullName, StringComparison.Ordinal))
                    {
                        RegisterType(map, SymbolKeys.Types.HudOverlayInterface, ifaceTd);
                        break;
                    }
                }
            }

            // HudDrawer (h.hP) & ProgressBarStyleEnum (hr.A) from renderCtx.b()
            if (renderCtx != null)
            {
                foreach (FieldDefinition fd in renderCtx.Fields)
                {
                    if (fd.IsStatic || !typeByFullName.TryGetValue(fd.FieldType.FullName, out TypeDefinition grTd)) continue;
                    MethodDefinition getHud = FindMethodPredicate(
                        grTd,
                        m => !m.IsStatic && m.Parameters.Count == 0 &&
                             typeByFullName.TryGetValue(m.ReturnType.FullName, out TypeDefinition hd) &&
                             FindMethodPredicate(hd, hm => !hm.IsStatic &&
                                 (hm.Parameters.Count == 5 || hm.Parameters.Count == 6) &&
                                 hm.Parameters[0].ParameterType.FullName == "System.String" &&
                                 hm.Parameters[1].ParameterType.FullName == "Microsoft.Xna.Framework.Vector3") != null);
                    if (getHud != null && typeByFullName.TryGetValue(getHud.ReturnType.FullName, out TypeDefinition hudDrawer))
                    {
                        RegisterType(map, SymbolKeys.Types.HudDrawer, hudDrawer);
                        MethodDefinition drawBar = FindMethodPredicate(
                            hudDrawer,
                            hm => !hm.IsStatic && hm.Parameters.Count == 4 &&
                                  hm.Parameters[0].ParameterType.FullName == "System.Single" &&
                                  hm.Parameters[1].ParameterType.FullName == "Microsoft.Xna.Framework.Vector3" &&
                                  hm.Parameters[3].ParameterType.FullName == "System.Int32");
                        if (drawBar != null && typeByFullName.TryGetValue(drawBar.Parameters[2].ParameterType.FullName, out TypeDefinition barEnum))
                        {
                            RegisterType(map, SymbolKeys.Types.ProgressBarStyleEnum, barEnum);
                        }
                        break;
                    }
                }
            }

            // RailTrack (o.or) resolved deterministically from TrainSystem::A(or, Vector3, mF, or, bool); fallback to "Track_1_straight" deriving from DynamicObjectBase
            TypeDefinition railType = null;
            if (trainSystem != null && trainType != null)
            {
                MethodDefinition placeRail = FindMethodPredicate(
                    trainSystem,
                    m => !m.IsStatic && m.ReturnType.FullName == "System.Boolean" &&
                         m.Parameters.Count == 5 &&
                         m.Parameters[1].ParameterType.FullName == "Microsoft.Xna.Framework.Vector3" &&
                         string.Equals(m.Parameters[2].ParameterType.FullName, trainType.FullName, StringComparison.Ordinal) &&
                         string.Equals(m.Parameters[0].ParameterType.FullName, m.Parameters[3].ParameterType.FullName, StringComparison.Ordinal) &&
                         m.Parameters[4].ParameterType.FullName == "System.Boolean");
                if (placeRail != null)
                {
                    typeByFullName.TryGetValue(placeRail.Parameters[0].ParameterType.FullName, out railType);
                }
            }
            if (railType == null && dynamicBase != null && methodsByString.TryGetValue("Track_1_straight", out List<MethodDefinition> trackCallers))
            {
                for (int i = 0; i < trackCallers.Count; i++)
                {
                    TypeDefinition cand = trackCallers[i].DeclaringType;
                    while (cand.DeclaringType != null) cand = cand.DeclaringType;
                    if (DerivesFrom(cand, dynamicBase.FullName, typeByFullName))
                    {
                        railType = cand;
                        break;
                    }
                }
            }
            if (railType != null)
            {
                RegisterType(map, SymbolKeys.Types.RailTrack, railType);
                RegisterMethod(map, SymbolKeys.Methods.RailTrackCtor, FindMethod(railType, ".ctor", false, "System.Void"));
            }

            // BridgeEntity (o.oM) from "sfx_bridge_build" caller or TileCellBase
            TypeDefinition bridgeType = null;
            if (methodsByString.TryGetValue("sfx_bridge_build", out List<MethodDefinition> bridgeCallers))
            {
                for (int i = 0; i < bridgeCallers.Count; i++)
                {
                    MethodDefinition bc = bridgeCallers[i];
                    if (!bc.HasBody) continue;
                    foreach (Instruction ins in bc.Body.Instructions)
                    {
                        if (ins.OpCode == OpCodes.Newobj && ins.Operand is MethodReference cr &&
                            cr.Parameters.Count == 1 && cr.Parameters[0].ParameterType.FullName == "System.Boolean" &&
                            typeByFullName.TryGetValue(cr.DeclaringType.FullName, out bridgeType))
                        {
                            RegisterType(map, SymbolKeys.Types.BridgeEntity, bridgeType);
                            RegisterMethod(map, SymbolKeys.Methods.BridgeEntityCtor, ResolveMethodDefinition(cr, typeByFullName));
                            break;
                        }
                    }
                    if (bridgeType != null) break;
                }
            }

            // DynamiteEntity (P.Pn) from "sfx_dynamite_timer"
            TypeDefinition dynamiteType = FindOuterDeclaringTypeByString(methodsByString, "sfx_dynamite_timer");
            if (dynamiteType != null)
            {
                RegisterType(map, SymbolKeys.Types.DynamiteEntity, dynamiteType);
                RegisterMethod(map, SymbolKeys.Methods.DynamiteEntityCtor,
                    FindMethod(dynamiteType, ".ctor", false, "System.Void", "System.Int32"));

                // ExplosionEffect (m.mU) instantiated in DynamiteEntity explode method
                for (int i = 0; i < dynamiteType.Methods.Count; i++)
                {
                    MethodDefinition dm = dynamiteType.Methods[i];
                    if (!dm.HasBody) continue;
                    foreach (Instruction ins in dm.Body.Instructions)
                    {
                        if (ins.OpCode == OpCodes.Newobj && ins.Operand is MethodReference cr &&
                            cr.Parameters.Count == 2 &&
                            cr.Parameters[0].ParameterType.FullName == "Microsoft.Xna.Framework.Vector3" &&
                            cr.Parameters[1].ParameterType.FullName == "System.Single" &&
                            typeByFullName.TryGetValue(cr.DeclaringType.FullName, out TypeDefinition expTd))
                        {
                            RegisterType(map, SymbolKeys.Types.ExplosionEffect, expTd);
                            RegisterMethod(map, SymbolKeys.Methods.ExplosionEffectCtor, ResolveMethodDefinition(cr, typeByFullName));
                            break;
                        }
                    }
                }
            }

            // BucketEntity (P.Pr) from "sfx_bucket_fill"
            TypeDefinition bucketType = FindOuterDeclaringTypeByString(methodsByString, "sfx_bucket_fill");
            if (bucketType != null)
            {
                RegisterType(map, SymbolKeys.Types.BucketEntity, bucketType);
                RegisterMethod(map, SymbolKeys.Methods.BucketEntityCtor, FindMethod(bucketType, ".ctor", false, "System.Void"));
            }

            // TreeEntity (P.PS) from "sfx_axe_wood" & RockEntity (P.PO) from "sfx_pickaxe_stone"
            TypeDefinition treeType = FindOuterDeclaringTypeByString(methodsByString, "sfx_axe_wood");
            if (treeType != null)
            {
                RegisterType(map, SymbolKeys.Types.TreeEntity, treeType);
                RegisterMethod(map, SymbolKeys.Methods.TreeEntityCtor, FindMethod(treeType, ".ctor", false, "System.Void"));
            }
            TypeDefinition rockType = FindOuterDeclaringTypeByString(methodsByString, "sfx_pickaxe_stone");
            if (rockType != null)
            {
                RegisterType(map, SymbolKeys.Types.RockEntity, rockType);
                RegisterMethod(map, SymbolKeys.Methods.RockEntityCtor, FindMethod(rockType, ".ctor", false, "System.Void"));
            }

            // TileCellBase (N.NW) from "Snow" / "SpaceDust" static ctor
            TypeDefinition tileCellType = FindOuterDeclaringTypeByString(methodsByString, "SpaceDust");
            if (tileCellType != null)
            {
                RegisterType(map, SymbolKeys.Types.TileCellBase, tileCellType);
            }

            // CreatureBase (P.Pk) from unique "sfx_tool_hit_enemy", CreatureHitEffect (m.mE), and AnimalMarkerInterface (HF)
            TypeDefinition creatureBase = FindOuterDeclaringTypeByString(methodsByString, "sfx_tool_hit_enemy");
            if (creatureBase != null)
            {
                RegisterType(map, SymbolKeys.Types.CreatureBase, creatureBase);
                if (entityBase != null && dynamicBase != null)
                {
                    for (int i = 0; i < allTypes.Count; i++)
                    {
                        TypeDefinition td = allTypes[i];
                        if (!DerivesFrom(td, entityBase.FullName, typeByFullName)) continue;
                        MethodDefinition hitCtor = FindMethod(td, ".ctor", false, "System.Void", creatureBase.FullName, dynamicBase.FullName);
                        if (hitCtor != null)
                        {
                            RegisterType(map, SymbolKeys.Types.CreatureHitEffect, td);
                            RegisterMethod(map, SymbolKeys.Methods.CreatureHitEffectCtor, hitCtor);
                            // Locate HF (AnimalMarkerInterface): first Isinst to an empty/marker interface in m.mE methods
                            for (int mIdx = 0; mIdx < td.Methods.Count; mIdx++)
                            {
                                MethodDefinition hm = td.Methods[mIdx];
                                if (!hm.HasBody) continue;
                                foreach (Instruction ins in hm.Body.Instructions)
                                {
                                    if (ins.OpCode == OpCodes.Isinst && ins.Operand is TypeReference tr &&
                                        typeByFullName.TryGetValue(tr.FullName, out TypeDefinition ifaceTd) &&
                                        ifaceTd.IsInterface && ifaceTd.Methods.Count == 0)
                                    {
                                        RegisterType(map, SymbolKeys.Types.AnimalMarkerInterface, ifaceTd);
                                        break;
                                    }
                                }
                                if (map.Types.ContainsKey(SymbolKeys.Types.AnimalMarkerInterface)) break;
                            }
                            break;
                        }
                    }
                }

                // Anchor-resolve CreatureBase subclasses by model/SFX literals so classification never hardcodes obfuscated names
                RegisterCreatureSubclassByString(map, methodsByString, creatureBase, typeByFullName, "Creep", SymbolKeys.Types.CreatureEnemyCreep);
                RegisterCreatureSubclassByString(map, methodsByString, creatureBase, typeByFullName, "Bandit_1", SymbolKeys.Types.CreatureEnemyBandit);
                RegisterCreatureSubclassByString(map, methodsByString, creatureBase, typeByFullName, "Blob_1", SymbolKeys.Types.CreatureEnemyBlob);
                RegisterCreatureSubclassByString(map, methodsByString, creatureBase, typeByFullName, "Yeti_1", SymbolKeys.Types.CreatureEnemyYeti);
                RegisterCreatureSubclassByString(map, methodsByString, creatureBase, typeByFullName, "Sheriff_1", SymbolKeys.Types.CreatureNpcSheriff);
                RegisterCreatureSubclassByString(map, methodsByString, creatureBase, typeByFullName, "Worker_44", SymbolKeys.Types.CreatureNpcShopRobot);
                RegisterCreatureSubclassByString(map, methodsByString, creatureBase, typeByFullName, "Plane_1", SymbolKeys.Types.CreatureNpcSupplyPlane);
                RegisterCreatureSubclassByString(map, methodsByString, creatureBase, typeByFullName, "Goat_1", SymbolKeys.Types.CreatureAnimalGoatSheep);
                RegisterCreatureSubclassByString(map, methodsByString, creatureBase, typeByFullName, "Squirrel_1", SymbolKeys.Types.CreatureAnimalSquirrel);

                // Ghost_1 is used by two CreatureBase subclasses (p.pe and p.pK)
                if (methodsByString.TryGetValue("Ghost_1", out List<MethodDefinition> ghostMethods))
                {
                    var ghostTypes = new List<TypeDefinition>();
                    for (int g = 0; g < ghostMethods.Count; g++)
                    {
                        TypeDefinition outer = GetOuterType(ghostMethods[g].DeclaringType);
                        if (outer != null && DerivesFrom(outer, creatureBase.FullName, typeByFullName) && !ghostTypes.Contains(outer))
                        {
                            ghostTypes.Add(outer);
                        }
                    }
                    if (ghostTypes.Count >= 1) RegisterType(map, SymbolKeys.Types.CreatureEnemyGhost1, ghostTypes[0]);
                    if (ghostTypes.Count >= 2) RegisterType(map, SymbolKeys.Types.CreatureEnemyGhost2, ghostTypes[1]);
                }

                // Sheep_1 is used by both Goat/Sheep (p.pL) and Sheep-only (p.pl)
                if (methodsByString.TryGetValue("Sheep_1", out List<MethodDefinition> sheepMethods))
                {
                    map.Types.TryGetValue(SymbolKeys.Types.CreatureAnimalGoatSheep, out string goatFullName);
                    for (int s = 0; s < sheepMethods.Count; s++)
                    {
                        TypeDefinition outer = GetOuterType(sheepMethods[s].DeclaringType);
                        if (outer != null && DerivesFrom(outer, creatureBase.FullName, typeByFullName) &&
                            !string.Equals(outer.FullName, goatFullName, StringComparison.Ordinal))
                        {
                            RegisterType(map, SymbolKeys.Types.CreatureAnimalSheep, outer);
                            break;
                        }
                    }
                }
            }

            // WaterTileCell (o.oC) from trainSystem Bridge placement method (checks isinst oC)
            if (tileCellType != null && bridgeCallers != null && bridgeCallers.Count > 0 && bridgeCallers[0].HasBody)
            {
                foreach (Instruction ins in bridgeCallers[0].Body.Instructions)
                {
                    if (ins.OpCode == OpCodes.Isinst && ins.Operand is TypeReference tr &&
                        typeByFullName.TryGetValue(tr.FullName, out TypeDefinition wt) &&
                        DerivesFrom(wt, tileCellType.FullName, typeByFullName))
                    {
                        RegisterType(map, SymbolKeys.Types.WaterTileCell, wt);
                        break;
                    }
                }
            }

            // TileGridCoord (K.KF) & TileBreakEffect (N.Nv) from WagonBase.Tick
            if (trainSystem != null)
            {
                MethodDefinition worldToTile = FindMethodPredicate(
                    trainSystem,
                    m => m.IsStatic && m.Parameters.Count == 1 &&
                         m.Parameters[0].ParameterType.FullName == "Microsoft.Xna.Framework.Vector3" &&
                         m.ReturnType.IsValueType &&
                         typeByFullName.ContainsKey(m.ReturnType.FullName));
                if (worldToTile != null && typeByFullName.TryGetValue(worldToTile.ReturnType.FullName, out TypeDefinition gridCoord))
                {
                    RegisterType(map, SymbolKeys.Types.TileGridCoord, gridCoord);
                    if (entityBase != null)
                    {
                        for (int i = 0; i < allTypes.Count; i++)
                        {
                            TypeDefinition td = allTypes[i];
                            if (!DerivesFrom(td, entityBase.FullName, typeByFullName)) continue;
                            MethodDefinition ctor = FindMethod(td, ".ctor", false, "System.Void", gridCoord.FullName, "System.Boolean");
                            if (ctor != null)
                            {
                                RegisterType(map, SymbolKeys.Types.TileBreakEffect, td);
                                RegisterMethod(map, SymbolKeys.Methods.TileBreakEffectCtor, ctor);
                                break;
                            }
                        }
                    }
                }
            }

            // ArcLauncherEntity (Q.QG+A) nested inside SlotWagon
            if (map.Wagons.TryGetValue("slot", out string slotClr) &&
                typeByFullName.TryGetValue(slotClr, out TypeDefinition slotTd) &&
                spatialBase != null)
            {
                for (int i = 0; i < slotTd.NestedTypes.Count; i++)
                {
                    TypeDefinition nt = slotTd.NestedTypes[i];
                    if (DerivesFrom(nt, spatialBase.FullName, typeByFullName))
                    {
                        RegisterType(map, SymbolKeys.Types.ArcLauncherEntity, nt);
                        RegisterMethod(map, SymbolKeys.Methods.ArcLauncherEntityCtor, FindMethod(nt, ".ctor", false, "System.Void"));
                        break;
                    }
                }
            }

            // ParticleEmitter (h.hG) & ParticlePresetEnum (h.hG+A) from WagonBase field coI
            if (wagonBase != null)
            {
                for (int i = 0; i < wagonBase.Fields.Count; i++)
                {
                    FieldDefinition fd = wagonBase.Fields[i];
                    if (fd.IsStatic || !fd.IsFamily) continue;
                    if (!typeByFullName.TryGetValue(fd.FieldType.FullName, out TypeDefinition pType)) continue;
                    if (pType.NestedTypes.Count >= 1 && pType.NestedTypes[0].IsEnum && pType.NestedTypes[0].Fields.Count >= 20)
                    {
                        RegisterType(map, SymbolKeys.Types.ParticleEmitter, pType);
                        TypeDefinition pEnum = pType.NestedTypes[0];
                        RegisterType(map, SymbolKeys.Types.ParticlePresetEnum, pEnum);
                        RegisterMethod(map, SymbolKeys.Methods.ParticleEmitterCtor,
                            FindMethodPredicate(pType, m => m.IsConstructor && !m.IsStatic &&
                                m.Parameters.Count == 2 && m.Parameters[1].ParameterType.FullName == "System.Single"));
                        RegisterMethod(map, SymbolKeys.Methods.ParticleEmitterSetPreset,
                            FindMethodPredicate(pType, m => !m.IsStatic && m.IsPublic && m.ReturnType.FullName == "System.Void" &&
                                m.Parameters.Count == 1 &&
                                string.Equals(m.Parameters[0].ParameterType.FullName, pEnum.FullName, StringComparison.Ordinal) &&
                                m.HasBody && m.Body.Instructions.Count > 20));
                        var voidNoArg = new List<MethodDefinition>();
                        for (int mIdx = 0; mIdx < pType.Methods.Count; mIdx++)
                        {
                            MethodDefinition pm = pType.Methods[mIdx];
                            if (!pm.IsStatic && pm.IsPublic && !pm.IsConstructor && pm.ReturnType.FullName == "System.Void" &&
                                pm.Parameters.Count == 0 && pm.HasBody && pm.Body.Instructions.Count <= 12)
                            {
                                voidNoArg.Add(pm);
                            }
                        }
                        // h() Start calls asW.D(), A(true), a(false); I() Stop calls asW.d(), A(false) (no stfld int)
                        for (int v = 0; v < voidNoArg.Count; v++)
                        {
                            MethodDefinition vm = voidNoArg[v];
                            bool hasTrue = false;
                            bool hasFalse = false;
                            bool writesInt = false;
                            foreach (Instruction ins in vm.Body.Instructions)
                            {
                                if (ins.OpCode == OpCodes.Ldc_I4_1) hasTrue = true;
                                if (ins.OpCode == OpCodes.Ldc_I4_0) hasFalse = true;
                                if (ins.OpCode == OpCodes.Stfld && ins.Operand is FieldReference wfr && wfr.FieldType.FullName == "System.Int32")
                                    writesInt = true;
                            }
                            if (hasTrue && !writesInt && !map.Methods.ContainsKey(SymbolKeys.Methods.ParticleEmitterStart))
                                RegisterMethod(map, SymbolKeys.Methods.ParticleEmitterStart, vm);
                            else if (hasFalse && !hasTrue && !writesInt && !map.Methods.ContainsKey(SymbolKeys.Methods.ParticleEmitterStop))
                                RegisterMethod(map, SymbolKeys.Methods.ParticleEmitterStop, vm);
                        }
                        if (simCtx != null)
                        {
                            RegisterMethod(map, SymbolKeys.Methods.ParticleEmitterUpdate,
                                FindMethod(pType, null, false, "System.Void", simCtx.FullName, "System.Boolean"));
                        }
                        if (renderCtx != null)
                        {
                            foreach (FieldDefinition rfd in renderCtx.Fields)
                            {
                                if (!rfd.IsStatic && rfd.FieldType.FullName != "System.Single" && !rfd.FieldType.IsPrimitive)
                                {
                                    MethodDefinition drawM = FindMethod(pType, null, false, "System.Void", rfd.FieldType.FullName);
                                    if (drawM != null)
                                    {
                                        RegisterMethod(map, SymbolKeys.Methods.ParticleEmitterDraw, drawM);
                                        break;
                                    }
                                }
                            }
                        }
                        break;
                    }
                }
            }
        }

        private static void RegisterCreatureSubclassByString(
            SymbolMap map,
            Dictionary<string, List<MethodDefinition>> methodsByString,
            TypeDefinition creatureBase,
            Dictionary<string, TypeDefinition> typeByFullName,
            string anchorLiteral,
            string symbolKey)
        {
            if (!methodsByString.TryGetValue(anchorLiteral, out List<MethodDefinition> methods)) return;
            for (int i = 0; i < methods.Count; i++)
            {
                TypeDefinition outer = GetOuterType(methods[i].DeclaringType);
                if (outer != null && DerivesFrom(outer, creatureBase.FullName, typeByFullName))
                {
                    RegisterType(map, symbolKey, outer);
                    return;
                }
            }
        }

        private static TypeDefinition GetOuterType(TypeDefinition td)
        {
            while (td != null && td.DeclaringType != null)
            {
                td = td.DeclaringType;
            }
            return td;
        }

        private static bool ReferencesFieldType(MethodDefinition method, string typeFullName)
        {
            if (method == null || !method.HasBody) return false;
            foreach (Instruction ins in method.Body.Instructions)
            {
                if ((ins.OpCode == OpCodes.Ldfld || ins.OpCode == OpCodes.Stfld) && ins.Operand is FieldReference fr &&
                    fr.FieldType.FullName.IndexOf(typeFullName, StringComparison.Ordinal) >= 0)
                    return true;
            }
            return false;
        }

        internal static string ToClrTypeName(TypeReference typeRef)
        {
            if (typeRef == null) return string.Empty;

            if (typeRef is ArrayType arrayType)
            {
                return ToClrTypeName(arrayType.ElementType) + "[]";
            }

            if (typeRef is ByReferenceType byRefType)
            {
                return ToClrTypeName(byRefType.ElementType) + "&";
            }

            if (typeRef is GenericInstanceType git)
            {
                var sb = new StringBuilder();
                sb.Append(ToClrTypeName(git.ElementType));
                sb.Append('[');
                for (int i = 0; i < git.GenericArguments.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(ToClrTypeName(git.GenericArguments[i]));
                }
                sb.Append(']');
                return sb.ToString();
            }

            // Convert Mono.Cecil nested separator '/' to CLR '+'
            return typeRef.FullName.Replace('/', '+');
        }
    }
}
