using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using OnRailed.Api;
using OnRailed.Api.Events;
using OnRailed.GameBridge.Entities;
using OnRailed.GameBridge.Events;
using OnRailed.GameBridge.Isolation;
using OnRailed.GameBridge.Modifiers;
using OnRailed.GameBridge.Symbols;
using OnRailed.Runtime;
using OnRailed.Runtime.Persistence;

namespace OnRailed.GameBridge.Persistence
{
    internal static class SaveSidecarHooks
    {
        private static readonly ConditionalWeakTable<object, AbortedLoadMarker> AbortedLoaders =
            new ConditionalWeakTable<object, AbortedLoadMarker>();

        private static RuntimeSession _session;
        private static FieldInfo _saveTupleField;
        private static FieldInfo _worldField;
        private static FieldInfo _screenMgrField;
        private static MethodInfo _getTransportMethod;
        private static MethodInfo _transportDisconnectMethod;
        private static MethodInfo _screenMgrPopAllMethod;
        private static MethodInfo _screenMgrPushMethod;
        private static ConstructorInfo _mainMenuCtor;
        private static ConstructorInfo _menuWrapperCtor;
        private static MethodInfo _popupCreateMethod;
        private static IModLogger _logger;
        private static string _lastReplaySidecarPath;
        private static long _lastReplaySidecarTicks;
        private static string _activeLobbySaveFullPath;
        private static FieldInfo _lobbySaveTupleField;

        internal static bool HasActiveLobbySaveSelection => !string.IsNullOrEmpty(_activeLobbySaveFullPath);

        internal static void EnterFreshLobbyWorldScope()
        {
            if (_session == null || _session.Multiplayer.IsConnectedNonHostClient) return;
            if (!HasActiveLobbySaveSelection)
            {
                _session.ClearSaveConfigOverrides();
                _session.EnterSaveConfigScope();
            }
        }

        internal static void ClearActiveLobbySaveSelection()
        {
            _activeLobbySaveFullPath = null;
            _session?.ClearSaveConfigOverrides();
        }

        internal static void PersistActiveLobbySaveConfigs()
        {
            if (_session == null || string.IsNullOrEmpty(_activeLobbySaveFullPath))
            {
                return;
            }

            try
            {
                string sidecarPath = SaveSidecarMetadata.GetSidecarPath(_activeLobbySaveFullPath);
                SaveSidecarMetadata sidecar = null;
                if (File.Exists(sidecarPath))
                {
                    try { sidecar = SaveSidecarMetadata.Load(sidecarPath); } catch { sidecar = null; }
                }

                if (sidecar == null)
                {
                    sidecar = _session.CreateSaveSidecar();
                }
                else
                {
                    var exported = _session.ExportAllModConfigsForSave();
                    sidecar.ModConfigs = exported.Count > 0 ? exported : null;
                }

                sidecar.SaveAtomic(sidecarPath);
                _logger?.Info("SaveSidecar: Persisted per-save mod configs to '" + sidecarPath + "'.");
            }
            catch (Exception ex)
            {
                _logger?.Warn("SaveSidecar: Failed persisting Lobby per-save mod configs: " + ex.Message);
            }
        }

        private static readonly ConditionalWeakTable<object, VanillaTrainExtensionsSaveData> PendingExtensions =
            new ConditionalWeakTable<object, VanillaTrainExtensionsSaveData>();

        private sealed class AbortedLoadMarker
        {
            public string Reason { get; }
            public AbortedLoadMarker(string reason) { Reason = reason; }
        }

        internal static int Install(
            Harmony harmony,
            RuntimeSession session,
            SymbolBindingManager symbols,
            IModLogger logger,
            out bool essentialOk)
        {
            _session = session;
            _logger = logger;
            _saveTupleField = symbols.ResolveField(SymbolKeys.Fields.SessionLoaderSaveTuple);
            _worldField = symbols.ResolveField(SymbolKeys.Fields.SessionLoaderWorld);
            _screenMgrField = symbols.ResolveField(SymbolKeys.Fields.SessionLoaderScreenManager);
            _getTransportMethod = symbols.ResolveMethod(SymbolKeys.Methods.GameGetTransport);
            _transportDisconnectMethod = symbols.ResolveMethod(SymbolKeys.Methods.PhotonDisconnect);
            _screenMgrPopAllMethod = symbols.ResolveMethod(SymbolKeys.Methods.ScreenManagerPopAll);
            _screenMgrPushMethod = symbols.ResolveMethod(SymbolKeys.Methods.ScreenManagerPush);
            _mainMenuCtor = symbols.ResolveConstructor(SymbolKeys.Methods.MainMenuCtor);
            _menuWrapperCtor = symbols.ResolveConstructor(SymbolKeys.Methods.MenuWrapperCtor);
            _popupCreateMethod = symbols.ResolveMethod(SymbolKeys.Methods.PopupDialogCreate);

            int patched = 0;

            // 1. World save write -> write <slot>.sav.onrailed.json sidecar
            bool saveWriteOk = MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.SaveWriteEncrypted),
                prefix: null,
                postfix: new HarmonyMethod(typeof(SaveSidecarHooks), nameof(OnWriteEncryptedSavePostfix)),
                logger,
                "SaveSidecar: " + symbols.DescribeMethod(SymbolKeys.Methods.SaveWriteEncrypted) + " [write *.sav.onrailed.json]");
            if (saveWriteOk) patched++;

            // 2. Replay binary write -> write <replay>.rep.onrailed.json sidecar
            if (MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.StorageWriteBytes),
                prefix: null,
                postfix: new HarmonyMethod(typeof(SaveSidecarHooks), nameof(OnStorageWriteBytesPostfix)),
                logger,
                "SaveSidecar: " + symbols.DescribeMethod(SymbolKeys.Methods.StorageWriteBytes) + " [write *.rep.onrailed.json]"))
            {
                patched++;
            }

            // 3. Delete file -> clean up accompanying *.onrailed.json sidecar
            if (MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.StorageDeleteFile),
                prefix: null,
                postfix: new HarmonyMethod(typeof(SaveSidecarHooks), nameof(OnStorageDeleteFilePostfix)),
                logger,
                "SaveSidecar: " + symbols.DescribeMethod(SymbolKeys.Methods.StorageDeleteFile) + " [delete *.onrailed.json]"))
            {
                patched++;
            }

            // 4. Direct encrypted stream open for replays (Replay viewer O.OH::A(string))
            // Note: World saves (*.sav) are validated & rebound exclusively in OnSessionLoaderBuildWorldPrefix
            // so missing/corrupt sidecars follow the native SessionLoader abort + popup UI path.
            bool openStreamOk = MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.SaveOpenStream),
                prefix: new HarmonyMethod(typeof(SaveSidecarHooks), nameof(OnSaveOpenStreamPrefix)),
                postfix: null,
                logger,
                "SaveSidecar: " + symbols.DescribeMethod(SymbolKeys.Methods.SaveOpenStream) + " [validate & rebind *.rep sidecar on stream open]");
            if (openStreamOk) patched++;

            // 5. SessionLoader lifecycle: reset IDs on fresh local game, halt state machine on abort, validate & rebind BEFORE new j.jc()
            bool loaderCtorOk = MethodLookup.TryPatch(
                harmony,
                symbols.ResolveConstructor(SymbolKeys.Methods.SessionLoaderCtor),
                prefix: null,
                postfix: new HarmonyMethod(typeof(SaveSidecarHooks), nameof(OnSessionLoaderCtorPostfix)),
                logger,
                "SaveSidecar: " + symbols.DescribeMethod(SymbolKeys.Methods.SessionLoaderCtor) + " [reset/prepare session ID table]");
            if (loaderCtorOk) patched++;

            bool loaderUpdateOk = MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.SessionLoaderUpdate),
                prefix: new HarmonyMethod(typeof(SaveSidecarHooks), nameof(OnSessionLoaderUpdatePrefix)),
                postfix: null,
                logger,
                "SaveSidecar: " + symbols.DescribeMethod(SymbolKeys.Methods.SessionLoaderUpdate) + " [halt aborted state machine]");
            if (loaderUpdateOk) patched++;

            bool buildWorldOk = MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.SessionLoaderBuildWorld),
                prefix: new HarmonyMethod(typeof(SaveSidecarHooks), nameof(OnSessionLoaderBuildWorldPrefix)),
                postfix: null,
                logger,
                "SaveSidecar: " + symbols.DescribeMethod(SymbolKeys.Methods.SessionLoaderBuildWorld) + " [validate & rebind *.sav.onrailed.json before new j.jc()]");
            if (buildWorldOk) patched++;

            bool loadSaveOk = MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.SessionLoaderLoadSave),
                prefix: new HarmonyMethod(typeof(SaveSidecarHooks), nameof(OnSessionLoaderLoadSavePrefix)),
                postfix: new HarmonyMethod(typeof(SaveSidecarHooks), nameof(OnSessionLoaderLoadSavePostfix)),
                logger,
                "SaveSidecar: " + symbols.DescribeMethod(SymbolKeys.Methods.SessionLoaderLoadSave) + " [guard aborted load & restore v2 extensions]");
            if (loadSaveOk) patched++;

            // 6. Lobby save slot selection (O.OH::A(string)) -> load/clear per-save mod configs immediately in Lobby
            try
            {
                Type lobbyType = symbols.ResolveType(SymbolKeys.Types.Game)?.Assembly.GetType("O.OH", throwOnError: false);
                if (lobbyType != null)
                {
                    _lobbySaveTupleField = lobbyType.GetField("CzO", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
                    MethodInfo lobbySelectSave = lobbyType.GetMethod("A", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly, null, new[] { typeof(string) }, null);
                    if (lobbySelectSave != null && MethodLookup.TryPatch(
                        harmony,
                        lobbySelectSave,
                        prefix: null,
                        postfix: new HarmonyMethod(typeof(SaveSidecarHooks), nameof(OnLobbySelectSavePostfix)),
                        logger,
                        "SaveSidecar: O.OH::A(string) [load/clear per-save mod configs when selecting save slot in Lobby]"))
                    {
                        patched++;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.Warn("SaveSidecar: Could not hook O.OH::A(string) for lobby save selection: " + ex.Message);
            }

            essentialOk = saveWriteOk &&
                          openStreamOk &&
                          loaderCtorOk &&
                          loaderUpdateOk &&
                          buildWorldOk &&
                          loadSaveOk &&
                          _saveTupleField != null &&
                          _worldField != null &&
                          _screenMgrField != null &&
                          _screenMgrPopAllMethod != null &&
                          _screenMgrPushMethod != null &&
                          _mainMenuCtor != null &&
                          _menuWrapperCtor != null;
            return patched;
        }

        private static void OnWriteEncryptedSavePostfix(string __2, bool __result)
        {
            if (!__result || _session == null || !IsWorldSaveRelativePath(__2))
            {
                return;
            }

            if (!_session.HasAnyActiveMods)
            {
                // Clean up any stale sidecar left from an earlier modded save in the same slot
                DeleteSidecarForRelativePath(__2, "overwritten without active mods");
                return;
            }

            WriteSidecarForRelativePath(__2);
        }

        private static void OnStorageWriteBytesPostfix(string __0)
        {
            if (_session == null || !IsReplayRelativePath(__0))
            {
                return;
            }

            if (!_session.HasAnyBothMods)
            {
                DeleteSidecarForRelativePath(__0, "replay overwritten without active gameplay mods");
                return;
            }

            long nowTicks = DateTime.UtcNow.Ticks;
            if (string.Equals(_lastReplaySidecarPath, __0, StringComparison.OrdinalIgnoreCase) &&
                nowTicks - _lastReplaySidecarTicks < TimeSpan.FromSeconds(1).Ticks)
            {
                return;
            }

            _lastReplaySidecarPath = __0;
            _lastReplaySidecarTicks = nowTicks;
            WriteSidecarForRelativePath(__0);
        }

        private static void OnStorageDeleteFilePostfix(string __0)
        {
            if (_session == null || string.IsNullOrWhiteSpace(__0))
            {
                return;
            }

            DeleteSidecarForRelativePath(__0, "parent file deleted");
        }

        private static void OnSaveOpenStreamPrefix(string __0)
        {
            if (_session == null || string.IsNullOrWhiteSpace(__0) || _session.Multiplayer.IsClientSyncCompleted)
            {
                return;
            }

            // World saves (*.sav) are validated in OnSessionLoaderBuildWorldPrefix so abort transitions cleanly to MainMenu + popup.
            if (!IsReplayRelativePath(__0))
            {
                return;
            }

            string fullPath = TryResolveSafeStoragePath(__0);
            if (fullPath == null) return;

            string sidecarPath = SaveSidecarMetadata.GetSidecarPath(fullPath);
            if (!File.Exists(sidecarPath))
            {
                _session.IdMapping.ResetToDefaults();
                _session.LowLevelSaveData.ResetSessionState();
                return;
            }

            SaveSidecarMetadata sidecar;
            try
            {
                sidecar = SaveSidecarMetadata.Load(sidecarPath);
            }
            catch (Exception ex)
            {
                string corruptReason = "Corrupt replay sidecar '" + Path.GetFileName(sidecarPath) + "': " + ex.Message;
                _logger?.Error("SaveSidecar: Aborted opening replay '" + __0 + "' — " + corruptReason);
                _session.EventBus.Publish(new SaveLoadAbortedEvent(__0, corruptReason, new string[0]));
                throw new InvalidDataException(corruptReason, ex);
            }

            if (!sidecar.ValidateExtensionReferences(_session.Registries, out string repExtErr, out List<string> repMissingMods))
            {
                _logger?.Error("SaveSidecar: Aborted opening replay '" + __0 + "' — " + repExtErr);
                _session.EventBus.Publish(new SaveLoadAbortedEvent(__0, repExtErr, repMissingMods));
                throw new InvalidDataException(repExtErr);
            }

            if (!_session.IdMapping.ApplySaveSidecar(
                sidecar,
                _session.InitializedModMetadata,
                out string errorReason,
                out List<string> missingMods))
            {
                _logger?.Error("SaveSidecar: Aborted opening replay '" + __0 + "' — " + errorReason);
                _session.EventBus.Publish(new SaveLoadAbortedEvent(__0, errorReason, missingMods));
                throw new InvalidDataException(errorReason);
            }

            _session.ImportModCustomDataFromSave(sidecar.ModCustomData);
            _logger?.Info("SaveSidecar: Applied replay sidecar ID table from '" + sidecarPath + "' prior to stream deserialization.");
        }

        private static void OnLobbySelectSavePostfix(object __instance, string __0)
        {
            if (_session == null || _session.Multiplayer.IsConnectedNonHostClient)
            {
                return;
            }

            try
            {
                object saveTuple = __instance != null && _lobbySaveTupleField != null
                    ? _lobbySaveTupleField.GetValue(__instance)
                    : null;

                if (string.IsNullOrWhiteSpace(__0) || saveTuple == null)
                {
                    _activeLobbySaveFullPath = null;
                    _session.ClearSaveConfigOverrides();
                    _session.EnterSaveConfigScope();
                    _session.Multiplayer.BroadcastUpdatedRegistrySync();
                    return;
                }

                string fullPath = TryResolveSafeStoragePath(__0);
                if (fullPath == null) return;

                _activeLobbySaveFullPath = fullPath;
                string sidecarPath = SaveSidecarMetadata.GetSidecarPath(fullPath);
                if (File.Exists(sidecarPath))
                {
                    try
                    {
                        SaveSidecarMetadata sidecar = SaveSidecarMetadata.Load(sidecarPath);
                        if (sidecar != null && sidecar.ModConfigs != null && sidecar.ModConfigs.Count > 0)
                        {
                            _session.ApplySaveConfigOverrides(sidecar.ModConfigs);
                            _logger?.Info("SaveSidecar: Loaded per-save mod configs in Lobby from '" + sidecarPath + "'.");
                        }
                        else
                        {
                            _session.EnterSaveConfigScope();
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger?.Warn("SaveSidecar: Failed reading per-save mod configs in Lobby: " + ex.Message);
                        _session.EnterSaveConfigScope();
                    }
                }
                else
                {
                    _session.EnterSaveConfigScope();
                }

                _session.Multiplayer.BroadcastUpdatedRegistrySync();
            }
            catch (Exception ex)
            {
                _logger?.Warn("SaveSidecar: Error in OnLobbySelectSavePostfix: " + ex.Message);
            }
        }

        private static void OnSessionLoaderCtorPostfix(object __2)
        {
            if (_session == null) return;
            GameEventHooks.ResetSessionBehaviors();
            GameWorldContextWrapper.ClearActiveContext();
            VanillaModifierAndUpgradeHooks.ResetDeltaQueue();

            if (__2 == null && !_session.Multiplayer.IsClientSyncCompleted)
            {
                // Keep any Lobby world-scoped config edits active for this brand-new world so they
                // take effect immediately and persist into *.sav.onrailed.json on first save.
                _activeLobbySaveFullPath = null;
                _session.IdMapping.ResetToDefaults();
                _session.LowLevelSaveData.ResetSessionState();
                _session.EnterSaveConfigScope();
            }
        }

        private static bool OnSessionLoaderUpdatePrefix(object __instance)
        {
            if (__instance != null && AbortedLoaders.TryGetValue(__instance, out _))
            {
                return false;
            }
            return true;
        }

        private static bool OnSessionLoaderBuildWorldPrefix(object __instance, ref bool __result)
        {
            if (_session == null || __instance == null)
            {
                return true;
            }

            if (AbortedLoaders.TryGetValue(__instance, out _))
            {
                __result = false;
                return false;
            }

            // Remote clients never override Host-synced Event 181 ID tables with local save files
            if (_session.Multiplayer.IsClientSyncCompleted)
            {
                return true;
            }

            string relativeSavePath;
            string fullSavePath;
            try
            {
                relativeSavePath = TryExtractSavePath(__instance);
                if (string.IsNullOrWhiteSpace(relativeSavePath))
                {
                    return true;
                }

                fullSavePath = TryResolveSafeStoragePath(relativeSavePath);
                if (fullSavePath == null)
                {
                    return true;
                }
            }
            catch (Exception ex)
            {
                _logger?.Warn("SaveSidecar: Error inspecting SessionLoader save path: " + ex.Message);
                return true;
            }

            string sidecarPath = SaveSidecarMetadata.GetSidecarPath(fullSavePath);
            if (!File.Exists(sidecarPath))
            {
                _activeLobbySaveFullPath = fullSavePath;
                _session.IdMapping.ResetToDefaults();
                _session.LowLevelSaveData.ResetSessionState();
                _session.ClearSaveConfigOverrides();
                _session.EnterSaveConfigScope();
                _session.Multiplayer.BroadcastUpdatedRegistrySync();
                return true;
            }

            SaveSidecarMetadata sidecar;
            try
            {
                sidecar = SaveSidecarMetadata.Load(sidecarPath);
            }
            catch (Exception ex)
            {
                AbortSaveLoad(__instance, relativeSavePath, "Corrupt save sidecar '" + Path.GetFileName(sidecarPath) + "': " + ex.Message, new string[0]);
                __result = false; // Do NOT advance N.No::COi state machine!
                return false;
            }

            if (!sidecar.ValidateExtensionReferences(_session.Registries, out string savExtErr, out List<string> savMissingMods))
            {
                AbortSaveLoad(__instance, relativeSavePath, savExtErr, savMissingMods);
                __result = false;
                return false;
            }

            if (!_session.IdMapping.ApplySaveSidecar(
                sidecar,
                _session.InitializedModMetadata,
                out string errorReason,
                out List<string> missingMods))
            {
                AbortSaveLoad(__instance, relativeSavePath, errorReason, missingMods);
                __result = false;
                return false;
            }

            if (sidecar.VanillaTrainExtensions != null && sidecar.VanillaTrainExtensions.Carriages.Count > 0)
            {
                PendingExtensions.Remove(__instance);
                PendingExtensions.Add(__instance, sidecar.VanillaTrainExtensions);
            }

            _session.ImportModCustomDataFromSave(sidecar.ModCustomData);
            if (sidecar.ModConfigs != null && sidecar.ModConfigs.Count > 0)
            {
                _session.ApplySaveConfigOverrides(sidecar.ModConfigs);
            }
            else
            {
                _session.EnterSaveConfigScope();
            }
            _activeLobbySaveFullPath = fullSavePath;

            // If Host loaded a save while verified multiplayer peers are already in the room, push updated Event 181 table!
            _session.Multiplayer.BroadcastUpdatedRegistrySync();

            _logger?.Info(
                "SaveSidecar: Restored entity/biome ID table from '" + sidecarPath + "' (" +
                sidecar.EntityTypeMap.Count + " saved entity IDs, " + sidecar.BiomeIdMap.Count + " saved biome IDs).");
            return true;
        }

        private static bool OnSessionLoaderLoadSavePrefix(object __instance)
        {
            if (__instance != null && AbortedLoaders.TryGetValue(__instance, out _))
            {
                return false;
            }
            return true;
        }

        private static void OnSessionLoaderLoadSavePostfix(object __instance)
        {
            if (_session == null || __instance == null || AbortedLoaders.TryGetValue(__instance, out _))
            {
                return;
            }

            if (PendingExtensions.TryGetValue(__instance, out VanillaTrainExtensionsSaveData pending))
            {
                PendingExtensions.Remove(__instance);
                try
                {
                    object loaderWorld = _worldField != null ? _worldField.GetValue(__instance) : null;
                    GameWorldContextWrapper ctx = GameWorldContextWrapper.TryFromSessionLoaderWorld(loaderWorld);
                    if (ctx != null && ctx.Trains.Count > 0)
                    {
                        _session.PendingSaveExtensionRestorer?.Invoke(pending);
                        _session.Multiplayer.BroadcastUpdatedRegistrySync();
                        _logger?.Info("SaveSidecar: Restored " + pending.Carriages.Count + " vanilla carriage extension record(s) from save v2.");
                    }
                    else
                    {
                        VanillaModifierAndUpgradeHooks.DeferRestoreExtensions(pending);
                        _logger?.Info("SaveSidecar: Deferred restore of " + pending.Carriages.Count + " vanilla carriage extension record(s) until world TrainSystem is active.");
                    }
                }
                catch (Exception ex)
                {
                    _logger?.Warn("SaveSidecar: Failed restoring vanilla carriage extensions: " + ex.Message);
                }
            }
        }

        private static void AbortSaveLoad(object loaderInstance, string savePath, string reason, IReadOnlyList<string> missingMods)
        {
            AbortedLoaders.Remove(loaderInstance);
            AbortedLoaders.Add(loaderInstance, new AbortedLoadMarker(reason));

            _logger?.Error("SaveSidecar: Aborted loading '" + savePath + "' — " + reason);
            _session?.EventBus.Publish(new SaveLoadAbortedEvent(savePath, reason, missingMods));

            ExecuteNativeSessionLoaderAbort(loaderInstance, reason);
        }

        private static void ExecuteNativeSessionLoaderAbort(object loaderInstance, string reason)
        {
            try
            {
                // Exact native N.No::B abort sequence:
                // 1. Dispose world (this.COd?.Dispose())
                if (_worldField != null && _worldField.GetValue(loaderInstance) is IDisposable world)
                {
                    try { world.Dispose(); } catch { }
                }

                // 2. Disconnect network transport (I.In.B()?.a())
                if (_getTransportMethod != null && _transportDisconnectMethod != null)
                {
                    try
                    {
                        object transport = _getTransportMethod.Invoke(null, null);
                        if (transport != null &&
                            _transportDisconnectMethod.DeclaringType != null &&
                            _transportDisconnectMethod.DeclaringType.IsInstanceOfType(transport))
                        {
                            _transportDisconnectMethod.Invoke(transport, null);
                        }
                    }
                    catch { }
                }

                // 3. Pop screen stack & push MainMenu wrapper + error popup dialog
                object screenMgr = _screenMgrField?.GetValue(loaderInstance);
                if (screenMgr == null || _screenMgrPopAllMethod == null || _screenMgrPushMethod == null ||
                    _mainMenuCtor == null || _menuWrapperCtor == null)
                {
                    return;
                }

                _screenMgrPopAllMethod.Invoke(screenMgr, null);
                object mainMenu = _mainMenuCtor.Invoke(null);
                object wrappedMenu = _menuWrapperCtor.Invoke(new[] { mainMenu, (object)true });
                _screenMgrPushMethod.Invoke(screenMgr, new[] { wrappedMenu });

                if (_popupCreateMethod != null)
                {
                    object popup = _popupCreateMethod.Invoke(null, new object[]
                    {
                        "OnRailed — Save Incompatible",
                        reason ?? "Required mod(s) are missing.",
                        null,
                        false
                    });
                    if (popup != null)
                    {
                        _screenMgrPushMethod.Invoke(screenMgr, new[] { popup });
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.Warn("SaveSidecar: Could not complete native UI abort transition: " + ex.Message);
            }
        }

        private static void DeleteSidecarForRelativePath(string relativePath, string reason)
        {
            try
            {
                string targetFile = TryResolveSafeStoragePath(relativePath);
                if (targetFile == null) return;

                string sidecarPath = SaveSidecarMetadata.GetSidecarPath(targetFile);
                if (File.Exists(sidecarPath))
                {
                    File.Delete(sidecarPath);
                    _logger?.Info("SaveSidecar: Removed stale sidecar '" + sidecarPath + "' (" + reason + ").");
                }
            }
            catch (Exception ex)
            {
                _logger?.Warn("SaveSidecar: Failed deleting sidecar for '" + relativePath + "': " + ex.Message);
            }
        }

        private static void WriteSidecarForRelativePath(string relativePath)
        {
            try
            {
                string fullFilePath = TryResolveSafeStoragePath(relativePath);
                if (fullFilePath == null)
                {
                    return;
                }

                string sidecarPath = SaveSidecarMetadata.GetSidecarPath(fullFilePath);
                SaveSidecarMetadata sidecar = _session.CreateSaveSidecar();
                sidecar.SaveAtomic(sidecarPath);
                _logger?.Info("SaveSidecar: Wrote '" + sidecarPath + "' (" + sidecar.EntityTypeMap.Count + " entities, " + sidecar.BiomeIdMap.Count + " biomes).");
            }
            catch (Exception ex)
            {
                _logger?.Error("SaveSidecar: Failed writing sidecar for '" + relativePath + "'.", ex);
            }
        }

        private static string TryExtractSavePath(object sessionLoaderInstance)
        {
            if (_saveTupleField == null || sessionLoaderInstance == null)
            {
                return null;
            }

            object tupleObj = _saveTupleField.GetValue(sessionLoaderInstance);
            if (tupleObj == null)
            {
                return null;
            }

            PropertyInfo item1Prop = tupleObj.GetType().GetProperty("Item1", BindingFlags.Instance | BindingFlags.Public);
            return item1Prop?.GetValue(tupleObj, null) as string;
        }

        private static string TryResolveSafeStoragePath(string relativePath)
        {
            if (_session == null || string.IsNullOrWhiteSpace(relativePath))
            {
                return null;
            }

            try
            {
                string baseDir = Path.GetFullPath(SaveStorageIsolation.ResolveActiveAllPlayersDirectory(_session))
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string basePrefix = baseDir + Path.DirectorySeparatorChar;

                string sanitizedRel = relativePath.TrimStart('/', '\\').Replace('/', Path.DirectorySeparatorChar);
                string fullPath = Path.GetFullPath(Path.Combine(baseDir, sanitizedRel));
                if (!fullPath.StartsWith(basePrefix, StringComparison.OrdinalIgnoreCase))
                {
                    _logger?.Warn("SaveSidecar: Rejected out-of-bounds storage path '" + relativePath + "'.");
                    return null;
                }

                return fullPath;
            }
            catch (Exception ex)
            {
                _logger?.Warn("SaveSidecar: Invalid storage path '" + relativePath + "': " + ex.Message);
                return null;
            }
        }

        internal static bool IsWorldSaveRelativePath(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath)) return false;
            string norm = relativePath.Replace('\\', '/').Trim();
            if (!norm.EndsWith(".sav", StringComparison.OrdinalIgnoreCase)) return false;

            string fileName = Path.GetFileName(norm);
            if (string.Equals(fileName, "brokenSavegame.sav", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileName, "achievements.sav", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileName, "progress.sav", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return true;
        }

        internal static bool IsReplayRelativePath(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath)) return false;
            string norm = relativePath.Replace('\\', '/').Trim();
            return norm.EndsWith(".rep", StringComparison.OrdinalIgnoreCase);
        }
    }
}
