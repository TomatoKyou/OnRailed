namespace OnRailed.GameBridge.Symbols
{
    public static class SymbolKeys
    {
        public static class Types
        {
            public const string EntryPoint = "EntryPoint";
            public const string GameBoot = "GameBoot";
            public const string Game = "Game";
            public const string GameManager = "GameManager";
            public const string VersionInfo = "VersionInfo";
            public const string CrashHandler = "CrashHandler";
            public const string TelemetryClient = "TelemetryClient";
            public const string StorageService = "StorageService";
            public const string ScorePayload = "ScorePayload";
            public const string ReplayRetryUploader = "ReplayRetryUploader";
            public const string PhotonBridge = "PhotonBridge";
            public const string PhotonRoomInfo = "PhotonRoomInfo";
            public const string PhotonTransport = "PhotonTransport";
            public const string PhotonRoomPeer = "PhotonRoomPeer";
            public const string NetworkTransportInterface = "NetworkTransportInterface";
            public const string SettingsStore = "SettingsStore";
            public const string CrossplayToggleClosure = "CrossplayToggleClosure";
            public const string AssetManager = "AssetManager";
            public const string NetworkReplication = "NetworkReplication";
            public const string EntityCreator = "EntityCreator";
            public const string SaveManager = "SaveManager";
            public const string SessionLoader = "SessionLoader";
            public const string MainMenuScreen = "MainMenuScreen";
            public const string MenuWrapperScreen = "MenuWrapperScreen";
            public const string DebugMenu = "DebugMenu";
            public const string EntityBase = "EntityBase";
            public const string ReplicationModeEnum = "ReplicationModeEnum";
            public const string WagonBase = "WagonBase";
            public const string LocomotiveBase = "LocomotiveBase";
            public const string ItemPropBase = "ItemPropBase";
            public const string ColliderShape = "ColliderShape";
            public const string TileBase = "TileBase";
            public const string WagonTypeEnum = "WagonTypeEnum";
            public const string TrainEntity = "TrainEntity";
            public const string TrainSystem = "TrainSystem";
            public const string StatisticsDispatcher = "StatisticsDispatcher";
            public const string BiomeEnum = "BiomeEnum";
            public const string BiomeSelector = "BiomeSelector";
            public const string ShopManager = "ShopManager";
            public const string MapChunk = "MapChunk";

            // M4 Asset, Audio, Localization & UI pipeline types
            public const string VertexPositionColorNormal = "VertexPositionColorNormal";
            public const string MeshData = "MeshData";
            public const string MeshPart = "MeshPart";
            public const string ModelAnimationType = "ModelAnimationType";
            public const string GameModel = "GameModel";
            public const string SpriteEntry = "SpriteEntry";
            public const string LocalizationManager = "LocalizationManager";
            public const string LocalizationLanguageEnum = "LocalizationLanguageEnum";
            public const string LocalizationKeyEnum = "LocalizationKeyEnum";
            public const string AudioManager = "AudioManager";
            public const string UiParser = "UiParser";
            public const string SettingsScreen = "SettingsScreen";
            public const string UiElementBase = "UiElementBase";
            public const string UiTextLabel = "UiTextLabel";
            public const string UiToggleWidget = "UiToggleWidget";
            public const string UiSliderWidget = "UiSliderWidget";
            public const string UiSelectWidget = "UiSelectWidget";
        }

        public static class Methods
        {
            public const string GameBootMain = "GameBoot.Main";
            public const string GameInitialize = "Game.Initialize";
            public const string GameLoadContent = "Game.LoadContent";
            public const string GameUpdate = "Game.Update";
            public const string GameGetTransport = "Game.GetTransport";
            public const string VersionGetDisplay = "VersionInfo.GetDisplayVersion";
            public const string VersionGetPhotonApp = "VersionInfo.GetPhotonAppVersion";

            public const string CrashLaunchDumper = "CrashHandler.LaunchDumper";
            public const string CrashOnUnhandledException = "CrashHandler.OnUnhandledException";
            public const string CrashWriteMinidump = "CrashHandler.WriteMinidump";
            public const string TelemetrySendStatEvent = "TelemetryClient.SendStatEvent";

            public const string StorageUploadReplayHigh = "StorageService.UploadReplayHigh";
            public const string StorageUploadReplayRaw = "StorageService.UploadReplayRaw";
            public const string StorageUploadPendingQueue = "StorageService.UploadPendingQueue";
            public const string StorageFileExists = "StorageService.FileExists";
            public const string StorageWriteBytes = "StorageService.WriteBytes";
            public const string StorageDeleteFile = "StorageService.DeleteFile";
            public const string ReplayRetryPending = "ReplayRetryUploader.RetryPending";

            public const string PhotonInit = "PhotonBridge.Init";
            public const string PhotonJoinOrCreateRoom = "PhotonBridge.JoinOrCreateRoom";
            public const string PhotonJoinRoom = "PhotonBridge.JoinRoom";
            public const string PhotonJoinRandomRoom = "PhotonBridge.JoinRandomRoom";
            public const string PhotonSetRoomSettings = "PhotonBridge.SetRoomSettings";
            public const string PhotonGetRoomName = "PhotonRoomInfo.GetRoomName";

            public const string PhotonOnEventCallback = "PhotonTransport.OnEventCallback";
            public const string PhotonSendToPeer = "PhotonTransport.SendToPeer";
            public const string PhotonSendBroadcast = "PhotonTransport.SendBroadcast";
            public const string PhotonDisconnect = "PhotonTransport.Disconnect";
            public const string PhotonIsHost = "PhotonTransport.IsHost";
            public const string PhotonGetLocalPeerId = "PhotonTransport.GetLocalPeerId";
            public const string PhotonGetRoomPeers = "PhotonTransport.GetRoomPeers";

            public const string SettingsGetBool2 = "SettingsStore.GetBool2";
            public const string SettingsGetBool3 = "SettingsStore.GetBool3";
            public const string CrossplayToggleExecute = "CrossplayToggleClosure.Execute";

            public const string AssetLoadUiJson = "AssetManager.LoadUiJson";
            public const string TrainCalculateSpeed = "TrainEntity.CalculateSpeed";
            public const string TrainSetGameOver = "TrainEntity.SetGameOver";
            public const string StatisticsRecord = "StatisticsDispatcher.Record";
            public const string ShopGenerate = "ShopManager.GenerateShop";
            public const string BiomeSelectEndless = "BiomeSelector.SelectEndless";
            public const string BiomeSelectQuick = "BiomeSelector.SelectQuick";
            public const string BiomeSelectVersus = "BiomeSelector.SelectVersus";
            public const string MapChunkCtor = "MapChunk.Ctor";

            public const string EntityCreatorRegisterDefaults = "EntityCreator.RegisterDefaults";
            public const string EntityCreatorRegister = "EntityCreator.Register";
            public const string WagonBaseCtor = "WagonBase.Ctor";
            public const string LocomotiveBaseCtor = "LocomotiveBase.Ctor";
            public const string ItemPropBaseCtor = "ItemPropBase.Ctor";
            public const string ColliderShapeRadiusCtor = "ColliderShape.RadiusCtor";
            public const string TileBaseCtor = "TileBase.Ctor";

            public const string SaveWriteEncrypted = "SaveManager.WriteEncryptedSave";
            public const string SaveOpenStream = "SaveManager.OpenEncryptedStream";
            public const string SessionLoaderCtor = "SessionLoader.Ctor";
            public const string SessionLoaderUpdate = "SessionLoader.Update";
            public const string SessionLoaderBuildWorld = "SessionLoader.BuildWorld";
            public const string SessionLoaderLoadSave = "SessionLoader.LoadSaveData";

            public const string ScreenManagerPopAll = "ScreenManager.PopAll";
            public const string ScreenManagerPush = "ScreenManager.Push";
            public const string MainMenuCtor = "MainMenuScreen.Ctor";
            public const string MenuWrapperCtor = "MenuWrapperScreen.Ctor";
            public const string PopupDialogCreate = "PopupDialog.Create";

            // M4 Asset, Audio, Localization & UI pipeline methods
            public const string AssetLoadModels = "AssetManager.LoadModels";
            public const string AssetLoadSprites = "AssetManager.LoadSprites";
            public const string AssetLoadSounds = "AssetManager.LoadSounds";
            public const string AssetLoadInitialAssets = "AssetManager.LoadInitialAssets";
            public const string VertexCtor = "VertexPositionColorNormal.Ctor";
            public const string MeshDataCtor = "MeshData.Ctor";
            public const string MeshDataGetVertices = "MeshData.GetVertices";
            public const string MeshDataAddIndex = "MeshData.AddIndex";
            public const string MeshPartCtor = "MeshPart.Ctor";
            public const string MeshPartSetId = "MeshPart.SetId";
            public const string GameModelCtor = "GameModel.Ctor";
            public const string SpriteEntryCtor = "SpriteEntry.Ctor";

            public const string LocalizationGetText = "LocalizationManager.GetText";
            public const string LocalizationGetTextForLang = "LocalizationManager.GetTextForLang";
            public const string LocalizationSetLanguage = "LocalizationManager.SetLanguage";
            public const string LocalizationGetCurrentLanguage = "LocalizationManager.GetCurrentLanguage";

            public const string AudioSetBusVolume = "AudioManager.SetBusVolume";

            public const string UiParserResolveLabel = "UiParser.ResolveLabel";
            public const string UiParserRegisterWidget = "UiParser.RegisterWidget";
            public const string UiTextLabelCtor = "UiTextLabel.Ctor";
            public const string UiToggleWidgetCtor = "UiToggleWidget.Ctor";
            public const string UiSliderWidgetCtor = "UiSliderWidget.Ctor";
            public const string UiSelectWidgetCtor = "UiSelectWidget.Ctor";
            public const string UiSelectWidgetAddChild = "UiSelectWidget.AddChild";
            public const string UiSelectWidgetGetIndex = "UiSelectWidget.GetIndex";

            public const string SettingsScreenGetMenus = "SettingsScreen.GetMenus";
            public const string SettingsScreenRegisterAccessibility = "SettingsScreen.RegisterAccessibility";
            public const string SettingsScreenOnClose = "SettingsScreen.OnClose";
        }

        public static class Fields
        {
            public const string BiomeForceOverride = "BiomeSelector.ForceOverride";
            public const string SessionLoaderSaveTuple = "SessionLoader.SaveTuple";
            public const string SessionLoaderWorld = "SessionLoader.World";
            public const string SessionLoaderScreenManager = "SessionLoader.ScreenManager";
            public const string PhotonRoomPeerId = "PhotonRoomPeer.PeerId";
            public const string PhotonRoomPeerIsHost = "PhotonRoomPeer.IsHost";
            public const string EntityCreatorIdToType = "EntityCreator.IdToType";
            public const string EntityCreatorTypeToId = "EntityCreator.TypeToId";
            public const string EntityCreatorTypeToFactory = "EntityCreator.TypeToFactory";

            // M4 Asset, Audio & UI fields
            public const string AssetModelsDict = "AssetManager.ModelsDict";
            public const string AssetMeshPartList = "AssetManager.MeshPartList";
            public const string AssetSpritesDict = "AssetManager.SpritesDict";
            public const string AssetAudioManager = "AssetManager.AudioManager";
            public const string AudioStudioSystem = "AudioManager.StudioSystem";
            public const string SettingsScreenUiParser = "SettingsScreen.UiParser";
            public const string UiToggleOnChanged = "UiToggleWidget.OnChanged";
            public const string UiSliderOnChanged = "UiSliderWidget.OnChanged";
            public const string UiSelectOnChanged = "UiSelectWidget.OnChanged";
        }

        public static readonly string[] RequiredTypes =
        {
            Types.EntryPoint,
            Types.GameBoot,
            Types.Game,
            Types.GameManager,
            Types.VersionInfo,
            Types.CrashHandler,
            Types.TelemetryClient,
            Types.StorageService,
            Types.ScorePayload,
            Types.ReplayRetryUploader,
            Types.PhotonBridge,
            Types.PhotonRoomInfo,
            Types.PhotonTransport,
            Types.PhotonRoomPeer,
            Types.SettingsStore,
            Types.CrossplayToggleClosure,
            Types.AssetManager,
            Types.EntityCreator,
            Types.SaveManager,
            Types.SessionLoader,
            Types.MainMenuScreen,
            Types.MenuWrapperScreen,
            Types.EntityBase,
            Types.ReplicationModeEnum,
            Types.WagonBase,
            Types.LocomotiveBase,
            Types.ItemPropBase,
            Types.ColliderShape,
            Types.TileBase,
            Types.TrainEntity,
            Types.StatisticsDispatcher,
            Types.BiomeEnum,
            Types.BiomeSelector,
            Types.ShopManager,
            Types.MapChunk,
            Types.VertexPositionColorNormal,
            Types.MeshData,
            Types.MeshPart,
            Types.ModelAnimationType,
            Types.GameModel,
            Types.SpriteEntry,
            Types.LocalizationManager,
            Types.LocalizationLanguageEnum,
            Types.LocalizationKeyEnum,
            Types.AudioManager,
            Types.UiParser,
            Types.SettingsScreen,
            Types.UiElementBase,
            Types.UiTextLabel,
            Types.UiToggleWidget,
            Types.UiSliderWidget,
            Types.UiSelectWidget
        };

        public static readonly string[] RequiredMethods =
        {
            Methods.GameBootMain,
            Methods.GameInitialize,
            Methods.GameLoadContent,
            Methods.GameUpdate,
            Methods.GameGetTransport,
            Methods.VersionGetDisplay,
            Methods.VersionGetPhotonApp,
            Methods.CrashLaunchDumper,
            Methods.CrashOnUnhandledException,
            Methods.CrashWriteMinidump,
            Methods.TelemetrySendStatEvent,
            Methods.StorageUploadReplayHigh,
            Methods.StorageUploadReplayRaw,
            Methods.StorageUploadPendingQueue,
            Methods.StorageFileExists,
            Methods.StorageWriteBytes,
            Methods.StorageDeleteFile,
            Methods.ReplayRetryPending,
            Methods.PhotonInit,
            Methods.PhotonJoinOrCreateRoom,
            Methods.PhotonJoinRoom,
            Methods.PhotonSetRoomSettings,
            Methods.PhotonGetRoomName,
            Methods.PhotonOnEventCallback,
            Methods.PhotonSendToPeer,
            Methods.PhotonSendBroadcast,
            Methods.PhotonDisconnect,
            Methods.PhotonIsHost,
            Methods.PhotonGetLocalPeerId,
            Methods.PhotonGetRoomPeers,
            Methods.SettingsGetBool2,
            Methods.SettingsGetBool3,
            Methods.CrossplayToggleExecute,
            Methods.AssetLoadUiJson,
            Methods.TrainCalculateSpeed,
            Methods.TrainSetGameOver,
            Methods.StatisticsRecord,
            Methods.ShopGenerate,
            Methods.BiomeSelectEndless,
            Methods.MapChunkCtor,
            Methods.EntityCreatorRegisterDefaults,
            Methods.EntityCreatorRegister,
            Methods.WagonBaseCtor,
            Methods.LocomotiveBaseCtor,
            Methods.ItemPropBaseCtor,
            Methods.ColliderShapeRadiusCtor,
            Methods.TileBaseCtor,
            Methods.SaveWriteEncrypted,
            Methods.SaveOpenStream,
            Methods.SessionLoaderCtor,
            Methods.SessionLoaderUpdate,
            Methods.SessionLoaderBuildWorld,
            Methods.SessionLoaderLoadSave,
            Methods.ScreenManagerPopAll,
            Methods.ScreenManagerPush,
            Methods.MainMenuCtor,
            Methods.MenuWrapperCtor,
            Methods.AssetLoadModels,
            Methods.AssetLoadSprites,
            Methods.AssetLoadSounds,
            Methods.AssetLoadInitialAssets,
            Methods.VertexCtor,
            Methods.MeshDataCtor,
            Methods.MeshDataGetVertices,
            Methods.MeshDataAddIndex,
            Methods.MeshPartCtor,
            Methods.MeshPartSetId,
            Methods.GameModelCtor,
            Methods.SpriteEntryCtor,
            Methods.LocalizationGetText,
            Methods.LocalizationGetTextForLang,
            Methods.LocalizationSetLanguage,
            Methods.LocalizationGetCurrentLanguage,
            Methods.AudioSetBusVolume,
            Methods.UiParserResolveLabel,
            Methods.UiParserRegisterWidget,
            Methods.UiTextLabelCtor,
            Methods.UiToggleWidgetCtor,
            Methods.UiSliderWidgetCtor,
            Methods.UiSelectWidgetCtor,
            Methods.UiSelectWidgetAddChild,
            Methods.UiSelectWidgetGetIndex,
            Methods.SettingsScreenGetMenus,
            Methods.SettingsScreenRegisterAccessibility,
            Methods.SettingsScreenOnClose
        };

        public static readonly string[] RequiredFields =
        {
            Fields.SessionLoaderSaveTuple,
            Fields.SessionLoaderWorld,
            Fields.SessionLoaderScreenManager,
            Fields.PhotonRoomPeerId,
            Fields.PhotonRoomPeerIsHost,
            Fields.EntityCreatorIdToType,
            Fields.EntityCreatorTypeToId,
            Fields.EntityCreatorTypeToFactory,
            Fields.AssetModelsDict,
            Fields.AssetMeshPartList,
            Fields.AssetSpritesDict,
            Fields.AssetAudioManager,
            Fields.AudioStudioSystem,
            Fields.SettingsScreenUiParser,
            Fields.UiToggleOnChanged,
            Fields.UiSliderOnChanged,
            Fields.UiSelectOnChanged
        };
    }
}
