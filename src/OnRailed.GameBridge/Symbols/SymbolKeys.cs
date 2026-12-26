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

            // M5 Gameplay, Content, Modifier, Upgrade & Module types
            public const string SpatialBase = "SpatialBase";
            public const string DynamicObjectBase = "DynamicObjectBase";
            public const string PhysicsActorBase = "PhysicsActorBase";
            public const string LocomotiveEngine = "LocomotiveEngine";
            public const string SimContext = "SimContext";
            public const string RenderContext = "RenderContext";
            public const string LightSystem = "LightSystem";
            public const string HudOverlayInterface = "HudOverlayInterface";
            public const string PlayerEntity = "PlayerEntity";
            public const string ShopOfferBase = "ShopOfferBase";
            public const string ShopWagonOffer = "ShopWagonOffer";
            public const string ShopUpgradeOffer = "ShopUpgradeOffer";
            public const string CommodityItem = "CommodityItem";
            public const string CommodityTypeEnum = "CommodityTypeEnum";
            public const string RailTrack = "RailTrack";
            public const string BridgeEntity = "BridgeEntity";
            public const string DynamiteEntity = "DynamiteEntity";
            public const string BucketEntity = "BucketEntity";
            public const string TreeEntity = "TreeEntity";
            public const string RockEntity = "RockEntity";
            public const string TileCellBase = "TileCellBase";
            public const string WaterTileCell = "WaterTileCell";
            public const string TileGridCoord = "TileGridCoord";
            public const string TileBreakEffect = "TileBreakEffect";
            public const string ExplosionEffect = "ExplosionEffect";
            public const string ArcLauncherEntity = "ArcLauncherEntity";
            public const string ParticleEmitter = "ParticleEmitter";
            public const string ParticlePresetEnum = "ParticlePresetEnum";
            public const string SyncedPropCollector = "SyncedPropCollector";
            public const string SyncedSlot = "SyncedSlot";
            public const string SyncedPropFactory = "SyncedPropFactory";
            public const string SyncedRateEnum = "SyncedRateEnum";
            public const string RenderFlagsEnum = "RenderFlagsEnum";
            public const string HudDrawer = "HudDrawer";
            public const string ProgressBarStyleEnum = "ProgressBarStyleEnum";

            // World & Combat High-Level API types
            public const string CreatureBase = "CreatureBase";
            public const string CreatureHitEffect = "CreatureHitEffect";
            public const string AnimalMarkerInterface = "AnimalMarkerInterface";
            public const string CreatureEnemyCreep = "CreatureEnemyCreep";
            public const string CreatureEnemyGhost1 = "CreatureEnemyGhost1";
            public const string CreatureEnemyGhost2 = "CreatureEnemyGhost2";
            public const string CreatureEnemyBandit = "CreatureEnemyBandit";
            public const string CreatureEnemyBlob = "CreatureEnemyBlob";
            public const string CreatureEnemyYeti = "CreatureEnemyYeti";
            public const string CreatureNpcSheriff = "CreatureNpcSheriff";
            public const string CreatureNpcShopRobot = "CreatureNpcShopRobot";
            public const string CreatureNpcSupplyPlane = "CreatureNpcSupplyPlane";
            public const string CreatureAnimalGoatSheep = "CreatureAnimalGoatSheep";
            public const string CreatureAnimalSheep = "CreatureAnimalSheep";
            public const string CreatureAnimalSquirrel = "CreatureAnimalSquirrel";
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

            // M5 Gameplay, Content, Modifier, Upgrade & Module methods
            public const string WagonBaseCreateByType = "WagonBase.CreateByType";
            public const string WagonBaseGetCachedMaxLevel = "WagonBase.GetCachedMaxLevel";
            public const string WagonBaseGetCachedMaxLevelAlt = "WagonBase.GetCachedMaxLevelAlt";
            public const string WagonBaseRecalculateAdjacency = "WagonBase.RecalculateAdjacency";
            public const string WagonBaseTick = "WagonBase.Tick";
            public const string WagonBaseOnAttached = "WagonBase.OnAttached";
            public const string WagonBaseOnLevelChanged = "WagonBase.OnLevelChanged";
            public const string WagonBaseOnInteract = "WagonBase.OnInteract";
            public const string WagonBaseRenderModel = "WagonBase.RenderModel";
            public const string WagonBaseEmitLight = "WagonBase.EmitLight";
            public const string WagonBaseVisualUpdate = "WagonBase.VisualUpdate";
            public const string WagonBaseGetTypeEnum = "WagonBase.GetTypeEnum";
            public const string WagonBaseCanAcceptItem = "WagonBase.CanAcceptItem";
            public const string WagonBaseCanAcceptCommodity = "WagonBase.CanAcceptCommodity";
            public const string WagonBaseTryInsertItem = "WagonBase.TryInsertItem";
            public const string WagonBaseExtractItemAt = "WagonBase.ExtractItemAt";
            public const string WagonBaseLayoutChildren = "WagonBase.LayoutChildren";
            public const string WagonBaseSetOverheat = "WagonBase.SetOverheat";
            public const string WagonBaseSetMaxOverheat = "WagonBase.SetMaxOverheat";
            public const string WagonBaseSetDestroyed = "WagonBase.SetDestroyed";
            public const string WagonBaseIgnite = "WagonBase.Ignite";
            public const string LocomotiveEngineTick = "LocomotiveEngine.Tick";
            public const string TrainEntityGetMaxCarriages = "TrainEntity.GetMaxCarriages";
            public const string TrainEntityGetCarriages = "TrainEntity.GetCarriages";
            public const string TrainEntityGetLocomotive = "TrainEntity.GetLocomotive";
            public const string TrainEntityCoolAll = "TrainEntity.CoolAll";
            public const string TrainEntityExtinguishAll = "TrainEntity.ExtinguishAll";
            public const string TrainEntityStartMoving = "TrainEntity.StartMoving";
            public const string TrainEntityStopMoving = "TrainEntity.StopMoving";
            public const string ShopWagonOfferRefresh = "ShopWagonOffer.Refresh";
            public const string ShopUpgradeOfferRefresh = "ShopUpgradeOffer.Refresh";
            public const string ShopUpgradeOfferCanApplyTo = "ShopUpgradeOffer.CanApplyTo";
            public const string ShopUpgradeOfferApply = "ShopUpgradeOffer.Apply";
            public const string ShopWagonOfferCtor = "ShopWagonOffer.Ctor";
            public const string ShopUpgradeOfferCtor = "ShopUpgradeOffer.Ctor";
            public const string SyncedCollectorAdd = "SyncedPropCollector.Add";
            public const string EntityBaseCollectSynced = "EntityBase.CollectSynced";
            public const string EntityBaseInitSynced = "EntityBase.InitSynced";
            public const string EntityBaseDispose = "EntityBase.Dispose";
            public const string EntityBaseAddChild = "EntityBase.AddChild";
            public const string EntityBaseDestroy = "EntityBase.Destroy";
            public const string GameModelDraw = "GameModel.Draw";
            public const string GameModelDrawTinted = "GameModel.DrawTinted";
            public const string LightSystemAddLight = "LightSystem.AddLight";
            public const string CommodityItemCtor = "CommodityItem.Ctor";
            public const string RailTrackCtor = "RailTrack.Ctor";
            public const string BridgeEntityCtor = "BridgeEntity.Ctor";
            public const string DynamiteEntityCtor = "DynamiteEntity.Ctor";
            public const string BucketEntityCtor = "BucketEntity.Ctor";
            public const string TreeEntityCtor = "TreeEntity.Ctor";
            public const string RockEntityCtor = "RockEntity.Ctor";
            public const string TileBreakEffectCtor = "TileBreakEffect.Ctor";
            public const string ExplosionEffectCtor = "ExplosionEffect.Ctor";
            public const string CreatureHitEffectCtor = "CreatureHitEffect.Ctor";
            public const string ArcLauncherEntityCtor = "ArcLauncherEntity.Ctor";
            public const string ParticleEmitterCtor = "ParticleEmitter.Ctor";
            public const string ParticleEmitterSetPreset = "ParticleEmitter.SetPreset";
            public const string ParticleEmitterStart = "ParticleEmitter.Start";
            public const string ParticleEmitterStop = "ParticleEmitter.Stop";
            public const string ParticleEmitterUpdate = "ParticleEmitter.Update";
            public const string ParticleEmitterDraw = "ParticleEmitter.Draw";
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

            // M5 Gameplay, Synced Slot & Entity fields
            public const string WagonBaseMaxLevel = "WagonBase.MaxLevel";
            public const string WagonBaseMaxLevelCache = "WagonBase.MaxLevelCache";
            public const string WagonBaseModel = "WagonBase.Model";
            public const string WagonBaseLevel = "WagonBase.Level";
            public const string WagonBaseEffectiveLevel = "WagonBase.EffectiveLevel";
            public const string WagonBaseOverheat = "WagonBase.Overheat";
            public const string WagonBaseMaxOverheat = "WagonBase.MaxOverheat";
            public const string WagonBaseFrontNeighbor = "WagonBase.FrontNeighbor";
            public const string WagonBaseBackNeighbor = "WagonBase.BackNeighbor";
            public const string WagonBaseTrain = "WagonBase.Train";
            public const string WagonBaseDestroyed = "WagonBase.Destroyed";
            public const string ShopOfferPrice = "ShopOfferBase.Price";
            public const string ShopManagerOffers = "ShopManager.Offers";
            public const string TrainSystemTrains = "TrainSystem.Trains";
            public const string EntityBaseNetId = "EntityBase.NetId";
            public const string EntityBaseIsHost = "EntityBase.IsHost";
            public const string EntityBaseIsDisposed = "EntityBase.IsDisposed";
            public const string EntityBaseOwnerPeer = "EntityBase.OwnerPeer";
            public const string DynamicObjectModel = "DynamicObjectBase.Model";
            public const string DynamicObjectBiome = "DynamicObjectBase.Biome";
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
            Types.UiSelectWidget,
            Types.SpatialBase,
            Types.DynamicObjectBase,
            Types.PhysicsActorBase,
            Types.LocomotiveEngine,
            Types.SimContext,
            Types.RenderContext,
            Types.LightSystem,
            Types.HudOverlayInterface,
            Types.PlayerEntity,
            Types.ShopOfferBase,
            Types.ShopWagonOffer,
            Types.ShopUpgradeOffer,
            Types.CommodityItem,
            Types.CommodityTypeEnum,
            Types.RailTrack,
            Types.BridgeEntity,
            Types.DynamiteEntity,
            Types.BucketEntity,
            Types.TreeEntity,
            Types.RockEntity,
            Types.TileCellBase,
            Types.WaterTileCell,
            Types.TileGridCoord,
            Types.TileBreakEffect,
            Types.ExplosionEffect,
            Types.ArcLauncherEntity,
            Types.ParticleEmitter,
            Types.ParticlePresetEnum,
            Types.SyncedPropCollector,
            Types.SyncedSlot,
            Types.SyncedPropFactory,
            Types.SyncedRateEnum,
            Types.RenderFlagsEnum,
            Types.HudDrawer,
            Types.ProgressBarStyleEnum,
            Types.CreatureBase,
            Types.CreatureHitEffect,
            Types.AnimalMarkerInterface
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
            Methods.SettingsScreenOnClose,
            Methods.WagonBaseCreateByType,
            Methods.WagonBaseRecalculateAdjacency,
            Methods.WagonBaseTick,
            Methods.WagonBaseOnAttached,
            Methods.WagonBaseOnLevelChanged,
            Methods.WagonBaseOnInteract,
            Methods.WagonBaseRenderModel,
            Methods.WagonBaseEmitLight,
            Methods.WagonBaseVisualUpdate,
            Methods.WagonBaseGetTypeEnum,
            Methods.WagonBaseCanAcceptItem,
            Methods.WagonBaseTryInsertItem,
            Methods.WagonBaseExtractItemAt,
            Methods.WagonBaseLayoutChildren,
            Methods.WagonBaseSetOverheat,
            Methods.WagonBaseSetMaxOverheat,
            Methods.WagonBaseSetDestroyed,
            Methods.WagonBaseIgnite,
            Methods.LocomotiveEngineTick,
            Methods.TrainEntityGetMaxCarriages,
            Methods.TrainEntityGetCarriages,
            Methods.TrainEntityGetLocomotive,
            Methods.TrainEntityCoolAll,
            Methods.TrainEntityExtinguishAll,
            Methods.TrainEntityStartMoving,
            Methods.TrainEntityStopMoving,
            Methods.ShopWagonOfferRefresh,
            Methods.ShopUpgradeOfferRefresh,
            Methods.ShopUpgradeOfferCanApplyTo,
            Methods.ShopUpgradeOfferApply,
            Methods.ShopWagonOfferCtor,
            Methods.ShopUpgradeOfferCtor,
            Methods.SyncedCollectorAdd,
            Methods.EntityBaseCollectSynced,
            Methods.EntityBaseInitSynced,
            Methods.EntityBaseDispose,
            Methods.EntityBaseAddChild,
            Methods.EntityBaseDestroy,
            Methods.GameModelDraw,
            Methods.GameModelDrawTinted,
            Methods.LightSystemAddLight,
            Methods.CommodityItemCtor,
            Methods.RailTrackCtor,
            Methods.BridgeEntityCtor,
            Methods.DynamiteEntityCtor,
            Methods.BucketEntityCtor,
            Methods.TreeEntityCtor,
            Methods.RockEntityCtor,
            Methods.TileBreakEffectCtor,
            Methods.ExplosionEffectCtor,
            Methods.CreatureHitEffectCtor,
            Methods.ArcLauncherEntityCtor,
            Methods.ParticleEmitterCtor,
            Methods.ParticleEmitterSetPreset,
            Methods.ParticleEmitterStart,
            Methods.ParticleEmitterStop,
            Methods.ParticleEmitterUpdate,
            Methods.ParticleEmitterDraw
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
            Fields.UiSelectOnChanged,
            Fields.WagonBaseMaxLevel,
            Fields.WagonBaseModel,
            Fields.WagonBaseLevel,
            Fields.WagonBaseEffectiveLevel,
            Fields.WagonBaseOverheat,
            Fields.WagonBaseMaxOverheat,
            Fields.WagonBaseFrontNeighbor,
            Fields.WagonBaseBackNeighbor,
            Fields.WagonBaseTrain,
            Fields.WagonBaseDestroyed,
            Fields.ShopOfferPrice,
            Fields.ShopManagerOffers,
            Fields.TrainSystemTrains,
            Fields.EntityBaseOwnerPeer
        };
    }
}
