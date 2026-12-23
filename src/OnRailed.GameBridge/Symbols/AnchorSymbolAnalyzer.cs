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
