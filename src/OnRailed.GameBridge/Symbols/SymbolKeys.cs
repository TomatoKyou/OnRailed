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
            public const string SettingsStore = "SettingsStore";
            public const string CrossplayToggleClosure = "CrossplayToggleClosure";
            public const string AssetManager = "AssetManager";
            public const string NetworkReplication = "NetworkReplication";
            public const string EntityCreator = "EntityCreator";
            public const string SaveManager = "SaveManager";
            public const string SessionLoader = "SessionLoader";
            public const string DebugMenu = "DebugMenu";
            public const string WagonBase = "WagonBase";
            public const string WagonTypeEnum = "WagonTypeEnum";
            public const string TrainEntity = "TrainEntity";
            public const string TrainSystem = "TrainSystem";
            public const string StatisticsDispatcher = "StatisticsDispatcher";
            public const string BiomeEnum = "BiomeEnum";
            public const string BiomeSelector = "BiomeSelector";
            public const string ShopManager = "ShopManager";
            public const string MapChunk = "MapChunk";
        }

        public static class Methods
        {
            public const string GameBootMain = "GameBoot.Main";
            public const string GameInitialize = "Game.Initialize";
            public const string GameLoadContent = "Game.LoadContent";
            public const string GameUpdate = "Game.Update";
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
            public const string ReplayRetryPending = "ReplayRetryUploader.RetryPending";

            public const string PhotonInit = "PhotonBridge.Init";
            public const string PhotonJoinOrCreateRoom = "PhotonBridge.JoinOrCreateRoom";
            public const string PhotonJoinRoom = "PhotonBridge.JoinRoom";
            public const string PhotonJoinRandomRoom = "PhotonBridge.JoinRandomRoom";
            public const string PhotonSetRoomSettings = "PhotonBridge.SetRoomSettings";
            public const string PhotonGetRoomName = "PhotonRoomInfo.GetRoomName";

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
        }

        public static class Fields
        {
            public const string BiomeForceOverride = "BiomeSelector.ForceOverride";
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
            Types.SettingsStore,
            Types.CrossplayToggleClosure,
            Types.AssetManager,
            Types.EntityCreator,
            Types.WagonBase,
            Types.TrainEntity,
            Types.StatisticsDispatcher,
            Types.BiomeEnum,
            Types.BiomeSelector,
            Types.ShopManager,
            Types.MapChunk
        };

        public static readonly string[] RequiredMethods =
        {
            Methods.GameBootMain,
            Methods.GameInitialize,
            Methods.GameLoadContent,
            Methods.GameUpdate,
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
            Methods.ReplayRetryPending,
            Methods.PhotonInit,
            Methods.PhotonJoinOrCreateRoom,
            Methods.PhotonJoinRoom,
            Methods.PhotonSetRoomSettings,
            Methods.PhotonGetRoomName,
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
            Methods.EntityCreatorRegisterDefaults
        };
    }
}
