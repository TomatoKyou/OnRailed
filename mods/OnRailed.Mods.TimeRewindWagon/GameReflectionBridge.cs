using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using OnRailed.Api;
using OnRailed.Api.Content;
using OnRailed.Api.LowLevel;

namespace OnRailed.Mods.TimeRewindWagon
{
    internal struct DebrisParticleFrame
    {
        public Vector3 Pos;
        public Vector3 Scale;
        public Vector3 Rot;
        public Vector4 Color;
        public float Alpha;
    }

    /// <summary>
    /// Centralized Low-Level reflection bridge into UnrailedPC.dll using ILowLevelSymbolResolver
    /// with structural fallbacks and zero compile-time dependency on UnrailedPC.dll.
    /// </summary>
    internal sealed class GameReflectionBridge
    {
        private readonly IModLogger _logger;
        private readonly Assembly _gameAsm;

        // Core types
        public Type GameType { get; private set; }
        public Type TrainType { get; private set; }
        public Type WagonBaseType { get; private set; }
        public Type LocoBaseType { get; private set; }
        public Type TankWagonType { get; private set; }
        public Type CraftWagonType { get; private set; }
        public Type BoxWagonType { get; private set; }
        public Type PlayerType { get; private set; }
        public Type TrainSystemType { get; private set; }
        public Type SimContextType { get; private set; }
        public Type DynamicObjectBaseType { get; private set; }
        public Type SpatialBaseType { get; private set; }
        public Type EntityBaseType { get; private set; }
        public Type TreeType { get; private set; }
        public Type RockType { get; private set; }
        public Type RailType { get; private set; }
        public Type BridgeType { get; private set; }
        public Type CommodityType { get; private set; }
        public Type BucketType { get; private set; }
        public Type DynamiteType { get; private set; }
        public Type AxeType { get; private set; }
        public Type PickaxeType { get; private set; }
        public Type TileCellBaseType { get; private set; }
        public Type TileGridCoordType { get; private set; }
        public Type BiomeEnumType { get; private set; }
        public Type DebrisEmitterType { get; private set; }
        public MethodInfo ParticleEmitterTickMethod { get; private set; }      // h.hG::A(Io, bool)

        // Debris particle internals (h.hG / L.LD / h.hf)
        private FieldInfo _particleListField;                                  // h.hG::asw (List<hf>)
        private Type _particleType;                                            // h.hf
        private ConstructorInfo _particleCtor;                                 // h.hf::.ctor()
        private FieldInfo _hfPosField;                                         // h.hf::asi
        private FieldInfo _hfScaleField;                                       // h.hf::asI
        private FieldInfo _hfRotField;                                         // h.hf::ask
        private FieldInfo _hfLifeField;                                        // h.hf::asL
        private FieldInfo _hfAliveField;                                       // h.hf::asM
        private MethodInfo _hfGetColorMethod;                                  // h.hf::B() -> Vector4
        private MethodInfo _hfSetColorMethod;                                  // h.hf::A(Vector4)
        private MethodInfo _hfGetAlphaMethod;                                  // h.hf::A() -> float
        private MethodInfo _hfSetAlphaMethod;                                  // h.hf::A(float)
        private MethodInfo _hfUpdateMatrixMethod;                              // h.hf::b()

        // Render / Camera (H.HR -> g.gr) & Shop preview custom model rendering (P.PW / Q.QD -> L.Lg.Bsj -> h.hM::A)
        private MethodInfo _hrSingletonGetter;
        private MethodInfo _hrGetRenderer;
        private MethodInfo _hrGetAssetManagerMethod;
        private FieldInfo _grViewProjField; // g.gr::anO = I().T() * I().q()
        public MethodInfo ShopOfferBaseDrawMethod { get; private set; } // P.PW::D(k.ky)
        public MethodInfo ShopUpgradeOfferRefreshMethod { get; private set; } // Q.QO::BI()
        private Type _shopWagonOfferType;                               // Q.QD
        private Type _shopUpgradeOfferType;                             // Q.QO
        private FieldInfo _shopWagonOfferWagonField;                    // Q.QD::cXF
        private FieldInfo _shopWagonPriceOffsetField;                   // Q.QD::cXI
        private MethodInfo _shopWagonTargetLevelMethod;                 // Q.QD::BJ()
        private MethodInfo _shopOfferIsSoldMethod;                      // P.PW::BK()
        private MethodInfo _shopOfferSetPriceMethod;                    // P.PW::D(int)
        private FieldInfo _assetModelsDictField;                        // L.Lg::Bsj
        private MethodInfo _gameModelDrawMethod;                        // h.hM::A(Matrix, g.gr, h.hS)
        private object _defaultRenderFlagsValue;                        // h.hS(0)
        private readonly Dictionary<string, object> _modelLookupCache = new Dictionary<string, object>(StringComparer.Ordinal);
        private object _modelLookupAssetMgr;

        // Native HUD button icon prompt (N.Ne::a(h.hP, GameTime) -> h.hP::A(bool,bool) + A(KH, Vector3, float) + B())
        public MethodInfo WorldRenderHudOverlayMethod { get; private set; } // N.Ne::a(h.hP, GameTime)
        private Type _renderContextType;
        private FieldInfo _renderCtxGrField;
        private MethodInfo _grGetHudMethod;
        private MethodInfo _hudBegin3DMethod;
        private MethodInfo _hudEnd3DMethod;
        private MethodInfo _hudDrawIcon3DMethod;
        private MethodInfo _hrGetInputManagerMethod;
        private MethodInfo _inputGetActiveDevicesMethod;
        private MethodInfo _inputGetAllDevicesMethod;
        private MethodInfo _inputGetDefaultDeviceMethod;
        private MethodInfo _deviceGetButtonIconMethod;
        private MethodInfo _iconSetGetAtTimeMethod;
        private MethodInfo _iconSetGetFirstMethod;
        private object _mainActionButtonEnumValue;

        // Train (m.mF)
        public MethodInfo TrainAdvanceTickMethod { get; private set; }         // m.mF::A(Io)
        public MethodInfo TrainRepositionMethod { get; private set; }          // m.mF::a(Io)
        public MethodInfo TrainClientProgressSyncSetter { get; private set; }  // m.mF/A::a(jF, float)
        private FieldInfo _trainProgressField;                                 // m.mF::CHo
        private FieldInfo _trainProgressSyncSlotField;                         // m.mF::CHD
        private MethodInfo _syncSlotMarkDirtyMethod;                           // L.Lq::A(jF)
        private MethodInfo _trainGetCarriagesMethod;                           // m.mF::ag()
        private MethodInfo _trainIsCrashedMethod;                              // m.mF::aF()
        private MethodInfo _trainSetCrashedMethod;                             // m.mF::C(bool)
        private MethodInfo _trainStartMovingMethod;                            // m.mF::av()
        private MethodInfo _trainIsMovingMethod;                               // m.mF::af()
        private MethodInfo _trainIsOnStationRailMethod;                        // m.mF::U()
        private MethodInfo _trainLengthMethod;                                 // m.mF::aT()
        private FieldInfo _trainTrackQueueField;                               // m.mF::CHp (j.jY<o.or>)
        private FieldInfo _trainTrackCountField;                               // m.mF::CHQ (int)
        private MethodInfo _trackQueueToListMethod;                            // j.jY<o.or>::D()
        private Type _stationRailType;                                         // P.PQ

        // Wagon (P.PL / p.ps / p.pn / p.pT)
        public MethodInfo WagonDashBumpMethod { get; private set; }            // P.PL::a(bool, bool, PK)
        public MethodInfo WagonSetDestroyedMethod { get; private set; }        // P.PL::D(bool)
        public MethodInfo WagonTickMethod { get; private set; }                // P.PL::A(Io)
        public MethodInfo LocoTickMethod { get; private set; }                 // p.ps::A(Io)
        public MethodInfo CraftWagonTickMethod { get; private set; }           // p.pn::A(Io)
        private MethodInfo _wagonWobbleMethod;                                 // P.PL::Bl()
        private MethodInfo _wagonGetOverheat;                                  // P.PL::BJ()
        private MethodInfo _wagonSetOverheat;                                  // P.PL::C(float)
        private MethodInfo _wagonIsBurning;                                    // P.PL::B()
        private MethodInfo _wagonIsDestroyed;                                  // P.PL::b()
        private FieldInfo _wagonDebrisField;                                   // P.PL::cok
        private PropertyInfo _physicsCollisionEnabledProp;                     // o.oi::Dcq
        private FieldInfo _craftTimerField;                                    // p.pn::cuK (Hy)
        private MethodInfo _timerGetProgress;                                  // Hy::C()
        private FieldInfo _timerElapsedField;

        // Player (P.PK) & Spatial (M.Mc / j.jF)
        public MethodInfo PlayerTickMethod { get; private set; }               // P.PK::A(Io)
        public MethodInfo PlayerMainActionMethod { get; private set; }         // P.PK::j(Io)
        public MethodInfo PlayerBotUpdateMethod { get; private set; }          // P.PK::l(Io)
        public MethodInfo SpatialParentSetterMethod { get; private set; }      // M.Mc::set_DCW(jb)
        private PropertyInfo _entityIdProp;                                    // j.jF::DCT
        private PropertyInfo _entityDisposedProp;                              // j.jF::DCs
        private MethodInfo _entityDestroyMethod;                               // j.jF::F(bool)
        private PropertyInfo _spatialLocalPosProp;                             // M.Mc::DCU
        private PropertyInfo _spatialWorldPosProp;                             // M.Mc::DCV
        private PropertyInfo _spatialWorldMatrixProp;                          // M.Mc::DCX
        private PropertyInfo _spatialParentProp;                               // M.Mc::DCW
        private PropertyInfo _spatialChildrenProp;                             // M.Mc::DCw
        private MethodInfo _spatialLayoutChildrenMethod;                       // M.Mc::H()
        private MethodInfo _spatialGetRotMethod;                               // M.Mc::D()
        private MethodInfo _spatialSetRotMethod;                               // M.Mc::a(Vector3)
        private MethodInfo _physicsSetVelMethod;                               // o.oi::B(Vector3)
        private MethodInfo _physicsSetAccelMethod;                             // o.oi::D(Vector3)
        private MethodInfo _playerGetHeldMethod;                               // P.PK::BK()
        private FieldInfo _playerBotField;                                     // P.PK::cng (j.jk)
        private MethodInfo _botIsEnabledMethod;                                // j.jL<PK>::A()
        private MethodInfo _bucketGetFilled;                                   // P.Pr::Bg()
        private MethodInfo _bucketSetFilled;                                   // P.Pr::D(bool)
        private MethodInfo _commodityGetKind;                                  // o.oN::at()
        private FieldInfo _simWorldField;                                      // I.Io::axW

        // World (N.NV) & Diff hooks & GameOver hooks
        public MethodInfo TreeHitMethod { get; private set; }                  // P.PS::Bi()
        public MethodInfo TreeBreakMethod { get; private set; }                // P.PS::BI()
        public MethodInfo RockHitMethod { get; private set; }                  // P.PO::Bi()
        public MethodInfo RockBreakMethod { get; private set; }                // P.PO::D(bool)
        public MethodInfo WorldPlaceRailMethod { get; private set; }           // N.NV::A(or, Vector3, mF, or, bool)
        public MethodInfo WorldPlaceOnTileMethod { get; private set; }         // N.NV::A(nn, int, int, bool)
        public MethodInfo WorldDropItemMethod { get; private set; }            // N.NV::A(nn, Vector3, bool, bool, PK)
        public MethodInfo RailSetConnectedTrainMethod { get; private set; }    // o.or::A(mF, bool)
        public MethodInfo GameDrawMethod { get; private set; }                 // I.In::Draw(GameTime)
        public MethodInfo SetRenderTargetMethod { get; private set; }          // GraphicsDevice::SetRenderTarget(RenderTarget2D)
        public List<MethodInfo> AiUpdateMethods { get; } = new List<MethodInfo>();
        public List<MethodInfo> AiBoolUpdateMethods { get; } = new List<MethodInfo>();
        public List<MethodInfo> GameModeGameOverMethods { get; } = new List<MethodInfo>();

        private FieldInfo _treeHitsField;                                      // P.PS::cpz
        private MethodInfo _treeSetHitsMethod;                                 // P.PS::c(int)
        private MethodInfo _treeGetVariantAMethod;                             // P.PS::BG()
        private MethodInfo _treeSetVariantAMethod;                             // P.PS::A(PS+A)
        private MethodInfo _treeGetVariantBMethod;                             // P.PS::Bf()
        private MethodInfo _treeSetVariantBMethod;                             // P.PS::A(PS+a)
        private ConstructorInfo _treeBiomeCtor;                                // P.PS(A, hc)
        private FieldInfo _rockHitsField;                                      // P.PO::cPy
        private MethodInfo _rockSetHitsMethod;                                 // P.PO::c(int)
        private ConstructorInfo _rockBiomeCtor;                                // P.PO(hc, bool)
        private MethodInfo _dynGetBiomeMethod;                                 // n.nn::BK()
        private FieldInfo _dynModelField;                                      // n.nn::CVo (h.hM)
        private MethodInfo _modelSetAnimMethod;                                // h.hM::A(hj.Type)
        private MethodInfo _modelSetFrameMethod;                               // h.hM::A(int)
        private object _animIdleEnumVal;
        private object _animMineEnumVal;

        private MethodInfo _worldGetTileObjMethod;                             // N.NV::a(int, int)
        private MethodInfo _worldGetTileCellMethod;                            // N.NV::B(int, int)
        private MethodInfo _worldGetRailMethod;                                // N.NV::E(KF)
        private MethodInfo _worldGetPlayersMethod;                             // N.NV::aG()
        private FieldInfo _worldTrainsField;                                   // N.NV trains list
        private ConstructorInfo _kfCtor;
        private ConstructorInfo _treeCtor;
        private ConstructorInfo _rockCtor;
        private ConstructorInfo _railCtor;
        private ConstructorInfo _commodityCtor;
        private Type _commodityEnumType;
        private ConstructorInfo _dynamiteCtor;
        private ConstructorInfo _bucketCtor;
        private PropertyInfo _railTrainProp;                                   // o.or::DcW
        private PropertyInfo _railIsPlacedProp;                                // o.or::Dcx
        private PropertyInfo _railLockedProp;                                  // o.or::DDa

        // Cached active instances captured during runtime
        private volatile object _lastTrainSystem;
        private volatile object _lastSimContext;
        private volatile object _lastTrain;

        public object LastTrainSystem => _lastTrainSystem;
        public object LastSimContext => _lastSimContext;
        public object LastTrain => _lastTrain;

        public GameReflectionBridge(ILowLevelSymbolResolver symbols, IModLogger logger)
        {
            _logger = logger;
            if (symbols == null) throw new ArgumentNullException(nameof(symbols));

            GameType = ResolveType(symbols, "Game");
            TrainType = ResolveType(symbols, "TrainEntity");
            WagonBaseType = ResolveType(symbols, "WagonBase");
            LocoBaseType = ResolveType(symbols, "LocomotiveBase");
            PlayerType = ResolveType(symbols, "PlayerEntity");
            TrainSystemType = ResolveType(symbols, "TrainSystem");
            SimContextType = ResolveType(symbols, "SimContext");
            DynamicObjectBaseType = ResolveType(symbols, "DynamicObjectBase");
            SpatialBaseType = ResolveType(symbols, "SpatialBase");
            EntityBaseType = ResolveType(symbols, "EntityBase");
            TreeType = ResolveType(symbols, "TreeEntity");
            RockType = ResolveType(symbols, "RockEntity");
            RailType = ResolveType(symbols, "RailTrack");
            BridgeType = ResolveType(symbols, "BridgeEntity");
            CommodityType = ResolveType(symbols, "CommodityItem");
            BucketType = ResolveType(symbols, "BucketEntity");
            DynamiteType = ResolveType(symbols, "DynamiteEntity");
            TileCellBaseType = ResolveType(symbols, "TileCellBase");
            TileGridCoordType = ResolveType(symbols, "TileGridCoord");

            _commodityEnumType = ResolveType(symbols, "CommodityTypeEnum");
            _commodityCtor = ResolveCtor(symbols, "CommodityItem.Ctor");
            _treeCtor = ResolveCtor(symbols, "TreeEntity.Ctor");
            _rockCtor = ResolveCtor(symbols, "RockEntity.Ctor");
            _railCtor = ResolveCtor(symbols, "RailTrack.Ctor");
            _dynamiteCtor = ResolveCtor(symbols, "DynamiteEntity.Ctor");
            _bucketCtor = ResolveCtor(symbols, "BucketEntity.Ctor");

            _gameAsm = symbols.GameAssembly ?? (TrainType ?? GameType)?.Assembly;
            ResolveAll(symbols);
        }

        private static Type ResolveType(ILowLevelSymbolResolver symbols, string key) =>
            symbols.TryResolveType(key, out Type t) ? t : null;

        private static MethodInfo ResolveMethod(ILowLevelSymbolResolver symbols, string key) =>
            symbols.TryResolveMethod(key, out MethodBase m) ? m as MethodInfo : null;

        private static ConstructorInfo ResolveCtor(ILowLevelSymbolResolver symbols, string key) =>
            symbols.TryResolveMethod(key, out MethodBase m) ? m as ConstructorInfo : null;

        private static FieldInfo ResolveField(ILowLevelSymbolResolver symbols, string key) =>
            symbols.TryResolveField(key, out FieldInfo f) ? f : null;

        private void ResolveAll(ILowLevelSymbolResolver symbols)
        {
            const BindingFlags AnyInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

            // Game.Draw & GraphicsDevice.SetRenderTarget
            GameDrawMethod = GameType?.GetMethod("Draw", AnyInst | BindingFlags.DeclaredOnly, null, new[] { typeof(GameTime) }, null);
            SetRenderTargetMethod = typeof(GraphicsDevice).GetMethod(
                "SetRenderTarget",
                BindingFlags.Instance | BindingFlags.Public,
                null,
                new[] { typeof(RenderTarget2D) },
                null);

            // H.HR -> g.gr -> anO (View * Projection) & Wagon/Tool/Biome types
            if (_gameAsm != null)
            {
                Type hrType = _gameAsm.GetType("H.HR", false);
                Type grType = _gameAsm.GetType("g.gr", false);
                if (hrType != null && grType != null)
                {
                    _hrSingletonGetter = hrType.GetMethod("A", AnyStatic, null, Type.EmptyTypes, null);
                    _hrGetRenderer = hrType.GetMethod("G", AnyInst, null, Type.EmptyTypes, null);
                    _hrGetAssetManagerMethod = hrType.GetMethod("F", AnyInst, null, Type.EmptyTypes, null);
                    _grViewProjField = grType.GetField("anO", AnyInst);
                    _hrGetInputManagerMethod = hrType.GetMethod("i", AnyInst, null, Type.EmptyTypes, null);
                    _grGetHudMethod = grType.GetMethod("b", AnyInst, null, Type.EmptyTypes, null);
                }

                // Shop preview pedestal (P.PW / Q.QD / Q.QO) & custom model draw (L.Lg::Bsj -> h.hM::A)
                Type shopOfferBaseType = _gameAsm.GetType("P.PW", false);
                _shopWagonOfferType = _gameAsm.GetType("Q.QD", false);
                _shopUpgradeOfferType = ResolveType(symbols, "ShopUpgradeOffer") ?? _gameAsm.GetType("Q.QO", false);
                Type renderCtxForShop = _gameAsm.GetType("k.ky", false);
                if (shopOfferBaseType != null && renderCtxForShop != null)
                {
                    ShopOfferBaseDrawMethod = shopOfferBaseType.GetMethod("D", AnyInst | BindingFlags.DeclaredOnly, null, new[] { renderCtxForShop }, null);
                    _shopOfferIsSoldMethod = shopOfferBaseType.GetMethod("BK", AnyInst, null, Type.EmptyTypes, null);
                    _shopOfferSetPriceMethod = shopOfferBaseType.GetMethod("D", AnyInst, null, new[] { typeof(int) }, null);
                }
                if (_shopWagonOfferType != null)
                {
                    _shopWagonOfferWagonField = _shopWagonOfferType.GetField("cXF", AnyInst);
                    _shopWagonPriceOffsetField = _shopWagonOfferType.GetField("cXI", AnyInst);
                    _shopWagonTargetLevelMethod = _shopWagonOfferType.GetMethod("BJ", AnyInst, null, Type.EmptyTypes, null);
                }
                ShopUpgradeOfferRefreshMethod = ResolveMethod(symbols, "ShopUpgradeOffer.Refresh")
                    ?? _shopUpgradeOfferType?.GetMethod("BI", AnyInst | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                _assetModelsDictField = ResolveField(symbols, "AssetModelsDict");
                if (_assetModelsDictField == null && _hrGetAssetManagerMethod != null)
                {
                    _assetModelsDictField = _hrGetAssetManagerMethod.ReturnType?.GetField("Bsj", AnyInst);
                }
                _gameModelDrawMethod = ResolveMethod(symbols, "GameModel.Draw");
                Type renderFlagsEnum = ResolveType(symbols, "RenderFlagsEnum") ?? _gameAsm.GetType("h.hS", false);
                if (renderFlagsEnum != null && renderFlagsEnum.IsEnum)
                {
                    _defaultRenderFlagsValue = Enum.ToObject(renderFlagsEnum, 0);
                }
                if (_gameModelDrawMethod == null && grType != null && renderFlagsEnum != null)
                {
                    Type hmType = _gameAsm.GetType("h.hM", false);
                    _gameModelDrawMethod = hmType?.GetMethod("A", AnyInst, null, new[] { typeof(Matrix), grType, renderFlagsEnum }, null);
                }

                // Native interact button icon prompt resolution (N.Ne::a(h.hP, GameTime) + k.ky.Bpm for shop preview)
                _renderContextType = _gameAsm.GetType("k.ky", false);
                if (_renderContextType != null)
                {
                    _renderCtxGrField = _renderContextType.GetField("Bpm", AnyInst);
                }
                Type hudDrawerType = _grGetHudMethod?.ReturnType ?? _gameAsm.GetType("h.hP", false);
                Type khType = _gameAsm.GetType("K.KH", false);
                if (hudDrawerType != null && khType != null)
                {
                    _hudBegin3DMethod = hudDrawerType.GetMethod("A", AnyInst, null, new[] { typeof(bool), typeof(bool) }, null);
                    _hudEnd3DMethod = hudDrawerType.GetMethod("B", AnyInst, null, Type.EmptyTypes, null);
                    _hudDrawIcon3DMethod = hudDrawerType.GetMethod("A", AnyInst, null, new[] { khType, typeof(Vector3), typeof(float) }, null);
                    Type worldRenderType = _gameAsm.GetType("N.Ne", false);
                    WorldRenderHudOverlayMethod = worldRenderType?.GetMethod(
                        "a",
                        AnyInst | BindingFlags.DeclaredOnly,
                        null,
                        new[] { hudDrawerType, typeof(GameTime) },
                        null);
                }
                Type inputMgrType = _hrGetInputManagerMethod?.ReturnType ?? _gameAsm.GetType("i.ix", false);
                if (inputMgrType != null)
                {
                    _inputGetActiveDevicesMethod = inputMgrType.GetMethod("C", AnyInst, null, Type.EmptyTypes, null);
                    _inputGetAllDevicesMethod = inputMgrType.GetMethod("D", AnyInst, null, Type.EmptyTypes, null);
                    _inputGetDefaultDeviceMethod = inputMgrType.GetMethod("E", AnyInst, null, Type.EmptyTypes, null);
                }
                Type buttonEnumType = _gameAsm.GetType("i.iz+Button", false);
                Type deviceBaseType = _gameAsm.GetType("i.iZ", false);
                Type iconSetType = _gameAsm.GetType("h.ht", false);
                if (buttonEnumType != null && deviceBaseType != null)
                {
                    try { _mainActionButtonEnumValue = Enum.Parse(buttonEnumType, "MainAction"); }
                    catch { _mainActionButtonEnumValue = Enum.ToObject(buttonEnumType, 0x10UL); }
                    _deviceGetButtonIconMethod = deviceBaseType.GetMethod("A", AnyInst, null, new[] { buttonEnumType }, null);
                }
                if (iconSetType != null)
                {
                    _iconSetGetAtTimeMethod = iconSetType.GetMethod("A", AnyInst, null, new[] { typeof(double) }, null);
                    _iconSetGetFirstMethod = iconSetType.GetMethod("b", AnyInst, null, Type.EmptyTypes, null);
                }

                if (symbols.TryResolveWagonType("tank", out Type tw)) TankWagonType = tw;
                else TankWagonType = _gameAsm.GetType("p.pT", false);
                if (symbols.TryResolveWagonType("crafting", out Type cw)) CraftWagonType = cw;
                else CraftWagonType = _gameAsm.GetType("p.pn", false);
                if (symbols.TryResolveWagonType("box", out Type bw)) BoxWagonType = bw;
                else BoxWagonType = _gameAsm.GetType("p.pQ", false);

                AxeType = _gameAsm.GetType("P.PR", false);
                PickaxeType = _gameAsm.GetType("P.Pq", false);
                BiomeEnumType = _gameAsm.GetType("h.hc", false);
                DebrisEmitterType = _gameAsm.GetType("L.LD", false);

                Type hgType = _gameAsm.GetType("h.hG", false);
                _particleType = _gameAsm.GetType("h.hf", false);
                if (hgType != null && SimContextType != null)
                {
                    foreach (MethodInfo m in hgType.GetMethods(AnyInst | BindingFlags.DeclaredOnly))
                    {
                        ParameterInfo[] ps = m.GetParameters();
                        if (m.Name == "A" && m.ReturnType == typeof(void) &&
                            ps.Length == 2 && ps[0].ParameterType == SimContextType && ps[1].ParameterType == typeof(bool))
                        {
                            ParticleEmitterTickMethod = m;
                            break;
                        }
                    }
                    _particleListField = hgType.GetField("asw", AnyInst);
                }
                if (_particleType != null)
                {
                    _particleCtor = _particleType.GetConstructor(AnyInst, null, Type.EmptyTypes, null);
                    _hfPosField = _particleType.GetField("asi", AnyInst);
                    _hfScaleField = _particleType.GetField("asI", AnyInst);
                    _hfRotField = _particleType.GetField("ask", AnyInst);
                    _hfLifeField = _particleType.GetField("asL", AnyInst);
                    _hfAliveField = _particleType.GetField("asM", AnyInst);
                    foreach (MethodInfo m in _particleType.GetMethods(AnyInst | BindingFlags.DeclaredOnly))
                    {
                        ParameterInfo[] ps = m.GetParameters();
                        if (m.Name == "B" && ps.Length == 0 && m.ReturnType == typeof(Vector4)) _hfGetColorMethod = m;
                        else if (m.Name == "A" && ps.Length == 1 && ps[0].ParameterType == typeof(Vector4)) _hfSetColorMethod = m;
                        else if (m.Name == "A" && ps.Length == 0 && m.ReturnType == typeof(float)) _hfGetAlphaMethod = m;
                        else if (m.Name == "A" && ps.Length == 1 && ps[0].ParameterType == typeof(float)) _hfSetAlphaMethod = m;
                        else if (m.Name == "b" && ps.Length == 0 && m.ReturnType == typeof(void)) _hfUpdateMatrixMethod = m;
                    }
                }
            }

            // EntityBase / SpatialBase / DynamicObjectBase
            if (EntityBaseType != null)
            {
                _entityIdProp = EntityBaseType.GetProperty("DCT", BindingFlags.Instance | BindingFlags.Public);
                _entityDisposedProp = EntityBaseType.GetProperty("DCs", BindingFlags.Instance | BindingFlags.Public);
                _entityDestroyMethod = EntityBaseType.GetMethod("F", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(bool) }, null);
            }
            if (SpatialBaseType != null)
            {
                _spatialLocalPosProp = SpatialBaseType.GetProperty("DCU", BindingFlags.Instance | BindingFlags.Public);
                _spatialWorldPosProp = SpatialBaseType.GetProperty("DCV", BindingFlags.Instance | BindingFlags.Public);
                _spatialWorldMatrixProp = SpatialBaseType.GetProperty("DCX", BindingFlags.Instance | BindingFlags.Public);
                _spatialParentProp = SpatialBaseType.GetProperty("DCW", BindingFlags.Instance | BindingFlags.Public);
                SpatialParentSetterMethod = _spatialParentProp?.GetSetMethod(true);
                _spatialChildrenProp = SpatialBaseType.GetProperty("DCw", BindingFlags.Instance | BindingFlags.Public);
                _spatialLayoutChildrenMethod = SpatialBaseType.GetMethod("H", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _spatialGetRotMethod = SpatialBaseType.GetMethod("D", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _spatialSetRotMethod = SpatialBaseType.GetMethod("a", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(Vector3) }, null);
            }
            if (DynamicObjectBaseType != null)
            {
                _dynGetBiomeMethod = DynamicObjectBaseType.GetMethod("BK", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _dynModelField = DynamicObjectBaseType.GetField("CVo", AnyInst);
                if (_dynModelField != null)
                {
                    Type hmType = _dynModelField.FieldType;
                    Type animEnum = ResolveType(symbols, "ModelAnimationType");
                    if (animEnum != null && animEnum.IsEnum)
                    {
                        _modelSetAnimMethod = hmType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { animEnum }, null);
                        try { _animIdleEnumVal = Enum.Parse(animEnum, "Idle", true); } catch { }
                        try { _animMineEnumVal = Enum.Parse(animEnum, "Mine", true); } catch { }
                    }
                    _modelSetFrameMethod = hmType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(int) }, null);
                }
            }

            // SimContext
            if (SimContextType != null)
            {
                _simWorldField = SimContextType.GetField("axW", AnyInst);
            }

            // TrainEntity (m.mF)
            if (TrainType != null)
            {
                _trainGetCarriagesMethod = ResolveMethod(symbols, "TrainEntity.GetCarriages")
                    ?? TrainType.GetMethod("ag", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _trainProgressField = TrainType.GetField("CHo", AnyInst);
                _trainProgressSyncSlotField = TrainType.GetField("CHD", AnyInst);
                _trainIsCrashedMethod = TrainType.GetMethod("aF", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _trainSetCrashedMethod = TrainType.GetMethod("C", AnyInst, null, new[] { typeof(bool) }, null);
                _trainStartMovingMethod = ResolveMethod(symbols, "TrainEntity.StartMoving")
                    ?? TrainType.GetMethod("av", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _trainIsMovingMethod = TrainType.GetMethod("af", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _trainIsOnStationRailMethod = TrainType.GetMethod("U", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _trainLengthMethod = TrainType.GetMethod("aT", AnyInst, null, Type.EmptyTypes, null);
                _trainTrackQueueField = TrainType.GetField("CHp", AnyInst);
                _trainTrackCountField = TrainType.GetField("CHQ", AnyInst);
                if (_trainTrackQueueField != null)
                {
                    _trackQueueToListMethod = _trainTrackQueueField.FieldType.GetMethod("D", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                }
                _stationRailType = TrainType.Assembly.GetType("P.PQ", throwOnError: false);

                if (_trainProgressSyncSlotField != null && EntityBaseType != null)
                {
                    _syncSlotMarkDirtyMethod = _trainProgressSyncSlotField.FieldType.GetMethod(
                        "A", BindingFlags.Instance | BindingFlags.Public, null, new[] { EntityBaseType }, null);
                }
                if (SimContextType != null)
                {
                    TrainAdvanceTickMethod = TrainType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { SimContextType }, null);
                    TrainRepositionMethod = TrainType.GetMethod("a", BindingFlags.Instance | BindingFlags.Public, null, new[] { SimContextType }, null);
                }

                // Locate nested compiler-generated CHo deserializer (m.mF/A::a(jF, float)) that clamps CHo monotonically
                if (EntityBaseType != null)
                {
                    Type nested = TrainType.GetNestedType("A", BindingFlags.NonPublic | BindingFlags.Public);
                    if (nested != null)
                    {
                        foreach (MethodInfo mi in nested.GetMethods(AnyInst | BindingFlags.DeclaredOnly))
                        {
                            if (mi.ReturnType != typeof(void)) continue;
                            ParameterInfo[] ps = mi.GetParameters();
                            if (ps.Length == 2 && ps[0].ParameterType == EntityBaseType && ps[1].ParameterType == typeof(float))
                            {
                                int bodyLen = mi.GetMethodBody()?.GetILAsByteArray()?.Length ?? 0;
                                if (bodyLen >= 25)
                                {
                                    TrainClientProgressSyncSetter = mi;
                                    break;
                                }
                            }
                        }
                    }
                }
            }

            // WagonBase / Loco / Craft
            if (WagonBaseType != null)
            {
                if (PlayerType != null)
                {
                    WagonDashBumpMethod = WagonBaseType.GetMethod("a", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(bool), typeof(bool), PlayerType }, null);
                }
                if (SimContextType != null)
                {
                    WagonTickMethod = WagonBaseType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly, null, new[] { SimContextType }, null);
                }
                WagonSetDestroyedMethod = WagonBaseType.GetMethod("D", BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly, null, new[] { typeof(bool) }, null);
                _wagonWobbleMethod = WagonBaseType.GetMethod("Bl", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _wagonGetOverheat = WagonBaseType.GetMethod("BJ", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _wagonSetOverheat = WagonBaseType.GetMethod("C", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(float) }, null);
                _wagonIsBurning = WagonBaseType.GetMethod("B", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _wagonIsDestroyed = WagonBaseType.GetMethod("b", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _wagonDebrisField = WagonBaseType.GetField("cok", AnyInst);
                _physicsCollisionEnabledProp = WagonBaseType.GetProperty("Dcq", BindingFlags.Instance | BindingFlags.Public);
            }
            if (LocoBaseType != null && SimContextType != null)
            {
                LocoTickMethod = LocoBaseType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly, null, new[] { SimContextType }, null);
            }
            if (CraftWagonType != null)
            {
                if (SimContextType != null)
                {
                    CraftWagonTickMethod = CraftWagonType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly, null, new[] { SimContextType }, null);
                }
                _craftTimerField = CraftWagonType.GetField("cuK", AnyInst);
                if (_craftTimerField != null)
                {
                    Type hyType = _craftTimerField.FieldType;
                    _timerGetProgress = hyType.GetMethod("C", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                    foreach (FieldInfo f in hyType.GetFields(AnyInst | BindingFlags.DeclaredOnly))
                    {
                        if (f.FieldType == typeof(float))
                        {
                            _timerElapsedField = f;
                            break;
                        }
                    }
                }
            }

            // Player / Bot / Bucket / Commodity
            if (PlayerType != null)
            {
                if (SimContextType != null)
                {
                    PlayerTickMethod = PlayerType.GetMethod("A", AnyInst | BindingFlags.DeclaredOnly, null, new[] { SimContextType }, null);
                }
                _playerGetHeldMethod = PlayerType.GetMethod("BK", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _physicsSetVelMethod = PlayerType.GetMethod("B", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(Vector3) }, null);
                _physicsSetAccelMethod = PlayerType.GetMethod("D", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(Vector3) }, null);
                _playerBotField = PlayerType.GetField("cng", AnyInst);
                if (_playerBotField != null)
                {
                    Type botBase = _playerBotField.FieldType.BaseType;
                    if (botBase != null)
                    {
                        _botIsEnabledMethod = botBase.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                        // j.jL<PK>::A(Io, PK) — main Bot AI update loop invoked from P.PK::l(Io)!
                        if (SimContextType != null)
                        {
                            MethodInfo botBaseTick = botBase.GetMethod("A", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { SimContextType, PlayerType }, null);
                            if (botBaseTick != null) AiUpdateMethods.Add(botBaseTick);
                        }
                    }
                }
                if (SimContextType != null)
                {
                    PlayerMainActionMethod = PlayerType.GetMethod("j", AnyInst | BindingFlags.DeclaredOnly, null, new[] { SimContextType }, null);
                    PlayerBotUpdateMethod = PlayerType.GetMethod("l", AnyInst | BindingFlags.DeclaredOnly, null, new[] { SimContextType }, null);
                }
            }
            if (BucketType != null)
            {
                _bucketGetFilled = BucketType.GetMethod("Bg", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _bucketSetFilled = BucketType.GetMethod("D", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(bool) }, null);
            }
            if (CommodityType != null)
            {
                _commodityGetKind = CommodityType.GetMethod("at", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            }

            // World (N.NV)
            if (TrainSystemType != null)
            {
                _worldTrainsField = ResolveField(symbols, "TrainSystem.Trains");
                _worldGetTileObjMethod = TrainSystemType.GetMethod("a", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(int), typeof(int) }, null);
                _worldGetTileCellMethod = TrainSystemType.GetMethod("B", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(int), typeof(int) }, null);
                _worldGetPlayersMethod = TrainSystemType.GetMethod("aG", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                if (TileGridCoordType != null)
                {
                    _kfCtor = TileGridCoordType.GetConstructor(new[] { typeof(int), typeof(int) });
                    _worldGetRailMethod = TrainSystemType.GetMethod("E", BindingFlags.Instance | BindingFlags.Public, null, new[] { TileGridCoordType }, null);
                }
                if (RailType != null && TrainType != null)
                {
                    WorldPlaceRailMethod = TrainSystemType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { RailType, typeof(Vector3), TrainType, RailType, typeof(bool) }, null);
                    RailSetConnectedTrainMethod = RailType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { TrainType, typeof(bool) }, null);
                    _railTrainProp = RailType.GetProperty("DcW", BindingFlags.Instance | BindingFlags.Public);
                    _railIsPlacedProp = RailType.GetProperty("Dcx", BindingFlags.Instance | BindingFlags.Public);
                    _railLockedProp = RailType.GetProperty("DDa", BindingFlags.Instance | BindingFlags.Public);
                }
                if (DynamicObjectBaseType != null)
                {
                    WorldPlaceOnTileMethod = TrainSystemType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { DynamicObjectBaseType, typeof(int), typeof(int), typeof(bool) }, null);
                    if (PlayerType != null)
                    {
                        WorldDropItemMethod = TrainSystemType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { DynamicObjectBaseType, typeof(Vector3), typeof(bool), typeof(bool), PlayerType }, null);
                    }
                }
            }

            // Trees / Rocks (including biome-preserving constructors!)
            if (TreeType != null)
            {
                TreeHitMethod = TreeType.GetMethod("Bi", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                TreeBreakMethod = TreeType.GetMethod("BI", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _treeHitsField = TreeType.GetField("cpz", AnyInst);
                _treeSetHitsMethod = TreeType.GetMethod("c", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(int) }, null);
                _treeGetVariantAMethod = TreeType.GetMethod("BG", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _treeGetVariantBMethod = TreeType.GetMethod("Bf", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                Type varAEnum = TreeType.GetNestedType("A", BindingFlags.Public | BindingFlags.NonPublic);
                Type varBEnum = TreeType.GetNestedType("a", BindingFlags.Public | BindingFlags.NonPublic);
                if (varAEnum != null) _treeSetVariantAMethod = TreeType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { varAEnum }, null);
                if (varBEnum != null) _treeSetVariantBMethod = TreeType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { varBEnum }, null);
                if (varAEnum != null && BiomeEnumType != null)
                {
                    _treeBiomeCtor = TreeType.GetConstructor(new[] { varAEnum, BiomeEnumType });
                }
            }
            if (RockType != null)
            {
                RockHitMethod = RockType.GetMethod("Bi", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                RockBreakMethod = RockType.GetMethod("D", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(bool) }, null);
                _rockHitsField = RockType.GetField("cPy", AnyInst);
                _rockSetHitsMethod = RockType.GetMethod("c", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(int) }, null);
                if (BiomeEnumType != null)
                {
                    _rockBiomeCtor = RockType.GetConstructor(new[] { BiomeEnumType, typeof(bool) });
                }
            }

            // AI update methods: Bot AI (j.jk::A(Io)->bool, j.jk::A(jl,PK,NV)->void), Enemies, Animals
            if (_gameAsm != null && SimContextType != null)
            {
                Type botType = _gameAsm.GetType("j.jk", false);
                if (botType != null)
                {
                    foreach (MethodInfo m in botType.GetMethods(AnyInst | BindingFlags.DeclaredOnly))
                    {
                        ParameterInfo[] ps = m.GetParameters();
                        if (m.ReturnType == typeof(bool) && ps.Length == 1 && ps[0].ParameterType == SimContextType)
                        {
                            AiBoolUpdateMethods.Add(m);
                        }
                        else if (m.ReturnType == typeof(void) && ps.Length == 3 &&
                                 PlayerType != null && TrainSystemType != null &&
                                 ps[1].ParameterType == PlayerType && ps[2].ParameterType == TrainSystemType)
                        {
                            AiUpdateMethods.Add(m);
                        }
                    }
                }

                string[] aiTypeNames = { "p.pE", "p.pe", "p.pF", "p.pJ", "p.Pj", "p.pK" };
                for (int i = 0; i < aiTypeNames.Length; i++)
                {
                    Type aiType = _gameAsm.GetType(aiTypeNames[i], false);
                    if (aiType == null) continue;
                    foreach (MethodInfo m in aiType.GetMethods(AnyInst | BindingFlags.DeclaredOnly))
                    {
                        if (m.ReturnType != typeof(void)) continue;
                        ParameterInfo[] ps = m.GetParameters();
                        if (ps.Length == 1 && ps[0].ParameterType == SimContextType)
                        {
                            AiUpdateMethods.Add(m);
                        }
                    }
                }

                // GameMode::W() overrides (used by screen manager L.Lv/L.LX to trigger Game Over after derailment)
                Type gameModeBase = _gameAsm.GetType("m.mI", false);
                if (gameModeBase != null)
                {
                    Type[] allTypes;
                    try { allTypes = _gameAsm.GetTypes(); }
                    catch (ReflectionTypeLoadException ex) { allTypes = ex.Types; }
                    if (allTypes != null)
                    {
                        for (int i = 0; i < allTypes.Length; i++)
                        {
                            Type t = allTypes[i];
                            if (t == null || t.IsAbstract || !gameModeBase.IsAssignableFrom(t) || t == gameModeBase) continue;
                            MethodInfo wm = t.GetMethod("W", BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                            if (wm != null && wm.ReturnType == typeof(bool))
                            {
                                GameModeGameOverMethods.Add(wm);
                            }
                        }
                    }
                }
            }

            _logger?.Info(
                "TimeRewindBridge resolved: Draw=" + (GameDrawMethod != null) +
                ", ViewProj=" + (_grViewProjField != null) +
                ", DashBump=" + (WagonDashBumpMethod != null) +
                ", BotDriver=" + (PlayerBotUpdateMethod != null) +
                ", AiVoidHooks=" + AiUpdateMethods.Count +
                ", AiBoolHooks=" + AiBoolUpdateMethods.Count +
                ", GameOverHooks=" + GameModeGameOverMethods.Count);
        }

        public void CaptureActiveContext(object train, object simContext)
        {
            if (train != null) _lastTrain = train;
            if (simContext != null)
            {
                _lastSimContext = simContext;
                if (_simWorldField != null)
                {
                    try
                    {
                        object w = _simWorldField.GetValue(simContext);
                        if (w != null) _lastTrainSystem = w;
                    }
                    catch { }
                }
            }
        }

        public void CaptureTrainSystem(object trainSystem)
        {
            if (trainSystem != null) _lastTrainSystem = trainSystem;
        }

        public bool TryGetViewProjectionMatrix(out Matrix viewProj)
        {
            viewProj = Matrix.Identity;
            if (_hrSingletonGetter == null || _hrGetRenderer == null || _grViewProjField == null) return false;
            try
            {
                object hr = _hrSingletonGetter.Invoke(null, null);
                if (hr == null) return false;
                object gr = _hrGetRenderer.Invoke(hr, null);
                if (gr == null) return false;
                viewProj = (Matrix)_grViewProjField.GetValue(gr);
                return true;
            }
            catch { return false; }
        }

        public bool TryProjectWorldToScreenUV(Vector3 worldPos, out Vector2 uv)
        {
            uv = new Vector2(0.5f, 0.5f);
            if (!TryGetViewProjectionMatrix(out Matrix vp)) return false;
            Vector4 clip = Vector4.Transform(new Vector4(worldPos, 1f), vp);
            if (Math.Abs(clip.W) < 1e-5f) return false;
            float ndcX = clip.X / clip.W;
            float ndcY = clip.Y / clip.W;
            uv = new Vector2(ndcX * 0.5f + 0.5f, 0.5f - ndcY * 0.5f);
            return true;
        }

        public object GetPrimaryTrain()
        {
            if (_lastTrainSystem != null && _worldTrainsField != null)
            {
                try
                {
                    if (_worldTrainsField.GetValue(_lastTrainSystem) is IList trains && trains.Count > 0)
                    {
                        _lastTrain = trains[0];
                        return trains[0];
                    }
                }
                catch { }
            }
            return _lastTrain;
        }

        public float GetTrainProgress(object nativeTrain)
        {
            if (nativeTrain == null || _trainProgressField == null) return 0f;
            try { return Convert.ToSingle(_trainProgressField.GetValue(nativeTrain)); } catch { return 0f; }
        }

        public bool IsTrainCrashed(object nativeTrain)
        {
            if (nativeTrain == null || _trainIsCrashedMethod == null) return false;
            try { return Convert.ToBoolean(_trainIsCrashedMethod.Invoke(nativeTrain, null)); } catch { return false; }
        }

        public void SetTrainCrashed(object nativeTrain, bool crashed)
        {
            if (nativeTrain == null || _trainSetCrashedMethod == null) return;
            try { _trainSetCrashedMethod.Invoke(nativeTrain, new object[] { crashed }); } catch { }
        }

        public void RepositionTrainCarriages(object nativeTrain)
        {
            if (nativeTrain == null || TrainRepositionMethod == null) return;
            try { TrainRepositionMethod.Invoke(nativeTrain, new object[] { _lastSimContext }); } catch { }
        }

        public bool IsTrainMoving(object nativeTrain)
        {
            if (nativeTrain == null || _trainIsMovingMethod == null) return false;
            try { return Convert.ToBoolean(_trainIsMovingMethod.Invoke(nativeTrain, null)); } catch { return false; }
        }

        public bool IsTrainOnStationRail(object nativeTrain)
        {
            if (nativeTrain == null || _trainIsOnStationRailMethod == null) return false;
            try { return Convert.ToBoolean(_trainIsOnStationRailMethod.Invoke(nativeTrain, null)); } catch { return false; }
        }

        public bool IsTrainInStationOrStopped(object nativeTrain)
        {
            if (nativeTrain == null) return true;
            if (IsTrainOnStationRail(nativeTrain)) return true;
            if (!IsTrainMoving(nativeTrain) && !IsTrainCrashed(nativeTrain)) return true;
            return false;
        }

        public float GetTrainLength(object nativeTrain)
        {
            if (nativeTrain == null || _trainLengthMethod == null) return 0f;
            try { return Math.Max(0f, Convert.ToSingle(_trainLengthMethod.Invoke(nativeTrain, null))); } catch { return 0f; }
        }

        /// <summary>
        /// Computes the minimum safe train progress (CHo) that keeps the locomotive strictly past any station rail (P.PQ)
        /// and keeps all carriages within the retained CHp track queue bounds.
        /// </summary>
        public float GetMinSafeTrainProgress(object nativeTrain)
        {
            if (nativeTrain == null) return 0f;
            float trainLen = GetTrainLength(nativeTrain);
            // At biome start (baseTrackIdx == 0), rear overhang (CHo < trainLen) is valid for 5+ starting wagons.
            // Only enforce trainLen once old rails have actually been pruned off the back of CHp (baseTrackIdx > 0).
            float floor = 0f;
            try
            {
                if (_trainTrackQueueField != null && _trainTrackCountField != null && _trackQueueToListMethod != null)
                {
                    object queue = _trainTrackQueueField.GetValue(nativeTrain);
                    if (queue != null && _trackQueueToListMethod.Invoke(queue, null) is IList rails && rails.Count > 0)
                    {
                        int totalCount = Convert.ToInt32(_trainTrackCountField.GetValue(nativeTrain));
                        int baseTrackIdx = totalCount - rails.Count;

                        if (baseTrackIdx > 0)
                        {
                            floor = Math.Max(floor, baseTrackIdx + trainLen + 0.05f);
                        }

                        if (_stationRailType != null)
                        {
                            int lastStationIdx = -1;
                            for (int i = rails.Count - 1; i >= 0; i--)
                            {
                                object r = rails[i];
                                if (r != null && _stationRailType.IsInstanceOfType(r))
                                {
                                    lastStationIdx = i;
                                    break;
                                }
                            }
                            if (lastStationIdx >= 0)
                            {
                                float stationExitFloor = baseTrackIdx + lastStationIdx + 1.05f;
                                floor = Math.Max(floor, stationExitFloor);
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            return floor;
        }

        public void SetTrainProgress(object nativeTrain, float progress, bool markNetworkDirty)
        {
            if (nativeTrain == null || _trainProgressField == null) return;
            try
            {
                float safeProgress = Math.Max(GetMinSafeTrainProgress(nativeTrain), progress);
                _trainProgressField.SetValue(nativeTrain, safeProgress);
                if (markNetworkDirty && _trainProgressSyncSlotField != null && _syncSlotMarkDirtyMethod != null)
                {
                    object slot = _trainProgressSyncSlotField.GetValue(nativeTrain);
                    if (slot != null) _syncSlotMarkDirtyMethod.Invoke(slot, new[] { nativeTrain });
                }
                if (TrainRepositionMethod != null)
                {
                    TrainRepositionMethod.Invoke(nativeTrain, new object[] { _lastSimContext });
                }
            }
            catch { }
        }

        public IList GetTrainCarriages(object nativeTrain)
        {
            if (nativeTrain == null || _trainGetCarriagesMethod == null) return null;
            try { return _trainGetCarriagesMethod.Invoke(nativeTrain, null) as IList; } catch { return null; }
        }

        public IList GetWorldPlayers()
        {
            if (_lastTrainSystem == null || _worldGetPlayersMethod == null) return null;
            try { return _worldGetPlayersMethod.Invoke(_lastTrainSystem, null) as IList; } catch { return null; }
        }

        public bool IsPlayerBot(object nativePlayer)
        {
            if (nativePlayer == null || _playerBotField == null || _botIsEnabledMethod == null) return false;
            try
            {
                object bot = _playerBotField.GetValue(nativePlayer);
                return bot != null && Convert.ToBoolean(_botIsEnabledMethod.Invoke(bot, null));
            }
            catch { return false; }
        }

        public void TriggerWagonWobble(object nativeWagon)
        {
            if (nativeWagon == null || _wagonWobbleMethod == null) return;
            try { _wagonWobbleMethod.Invoke(nativeWagon, null); } catch { }
        }

        public float GetWagonOverheat(object nativeWagon)
        {
            if (nativeWagon == null || _wagonGetOverheat == null) return 0f;
            try { return Convert.ToSingle(_wagonGetOverheat.Invoke(nativeWagon, null)); } catch { return 0f; }
        }

        public void SetWagonOverheat(object nativeWagon, float value)
        {
            if (nativeWagon == null || _wagonSetOverheat == null) return;
            try { _wagonSetOverheat.Invoke(nativeWagon, new object[] { Math.Max(0f, value) }); } catch { }
        }

        public bool IsWagonDestroyed(object nativeWagon)
        {
            if (nativeWagon == null || _wagonIsDestroyed == null) return false;
            try { return Convert.ToBoolean(_wagonIsDestroyed.Invoke(nativeWagon, null)); } catch { return false; }
        }

        public void ClearWagonDebrisAndRestoreCollision(object nativeWagon)
        {
            if (nativeWagon == null) return;
            try
            {
                if (_wagonDebrisField != null && _wagonDebrisField.GetValue(nativeWagon) != null)
                {
                    _wagonDebrisField.SetValue(nativeWagon, null);
                }
                if (_physicsCollisionEnabledProp != null && _physicsCollisionEnabledProp.CanWrite)
                {
                    _physicsCollisionEnabledProp.SetValue(nativeWagon, true, null);
                }
            }
            catch { }
        }

        public bool IsDebrisEmitter(object obj) =>
            obj != null && DebrisEmitterType != null && DebrisEmitterType.IsInstanceOfType(obj);

        public DebrisParticleFrame[] CaptureWagonDebris(object nativeWagon)
        {
            if (nativeWagon == null || _wagonDebrisField == null || _particleListField == null || _hfPosField == null)
                return null;
            try
            {
                object cok = _wagonDebrisField.GetValue(nativeWagon);
                if (cok == null) return null;
                IList list = _particleListField.GetValue(cok) as IList;
                if (list == null || list.Count == 0) return new DebrisParticleFrame[0];

                var frames = new DebrisParticleFrame[list.Count];
                for (int i = 0; i < list.Count; i++)
                {
                    object hf = list[i];
                    if (hf == null) continue;
                    frames[i] = new DebrisParticleFrame
                    {
                        Pos = (Vector3)_hfPosField.GetValue(hf),
                        Scale = _hfScaleField != null ? (Vector3)_hfScaleField.GetValue(hf) : Vector3.One * 0.25f,
                        Rot = _hfRotField != null ? (Vector3)_hfRotField.GetValue(hf) : Vector3.Zero,
                        Color = _hfGetColorMethod != null ? (Vector4)_hfGetColorMethod.Invoke(hf, null) : Vector4.One,
                        Alpha = _hfGetAlphaMethod != null ? (float)_hfGetAlphaMethod.Invoke(hf, null) : 1f
                    };
                }
                return frames;
            }
            catch
            {
                return null;
            }
        }

        public void ApplyWagonDebris(
            object nativeWagon,
            DebrisParticleFrame[] prev,
            DebrisParticleFrame[] next,
            float alpha)
        {
            if (nativeWagon == null || prev == null || _wagonDebrisField == null ||
                _particleListField == null || _hfPosField == null || _particleCtor == null)
                return;

            try
            {
                object cok = _wagonDebrisField.GetValue(nativeWagon);
                if (cok == null) return;
                IList list = _particleListField.GetValue(cok) as IList;
                if (list == null) return;

                int targetCount = prev.Length;
                while (list.Count < targetCount)
                {
                    list.Add(_particleCtor.Invoke(null));
                }
                while (list.Count > targetCount)
                {
                    list.RemoveAt(list.Count - 1);
                }

                bool canBlend = next != null && next.Length > 0;
                for (int i = 0; i < targetCount; i++)
                {
                    object hf = list[i];
                    if (hf == null) continue;

                    DebrisParticleFrame a = prev[i];
                    Vector3 pos;
                    Vector3 rot;
                    Vector3 scale;
                    float aVal;

                    if (canBlend && i < next.Length)
                    {
                        DebrisParticleFrame b = next[i];
                        pos = Vector3.Lerp(a.Pos, b.Pos, alpha);
                        rot = Vector3.Lerp(a.Rot, b.Rot, alpha);
                        scale = Vector3.Lerp(a.Scale, b.Scale, alpha);
                        aVal = RubiksCubeAnimator.Lerp(a.Alpha, b.Alpha, alpha);
                    }
                    else
                    {
                        pos = a.Pos;
                        rot = a.Rot;
                        scale = a.Scale;
                        aVal = a.Alpha;
                    }

                    _hfPosField.SetValue(hf, pos);
                    if (_hfScaleField != null) _hfScaleField.SetValue(hf, scale);
                    if (_hfRotField != null) _hfRotField.SetValue(hf, rot);
                    if (_hfLifeField != null) _hfLifeField.SetValue(hf, 10f);
                    if (_hfAliveField != null) _hfAliveField.SetValue(hf, true);
                    _hfSetColorMethod?.Invoke(hf, new object[] { a.Color });
                    _hfSetAlphaMethod?.Invoke(hf, new object[] { aVal });
                    _hfUpdateMatrixMethod?.Invoke(hf, null);
                }
            }
            catch { }
        }

        public void ReviveWagon(object nativeWagon)
        {
            if (nativeWagon == null) return;
            try
            {
                if (IsWagonDestroyed(nativeWagon) && WagonSetDestroyedMethod != null)
                {
                    WagonSetDestroyedMethod.Invoke(nativeWagon, new object[] { false });
                }
                if (_wagonDebrisField != null)
                {
                    _wagonDebrisField.SetValue(nativeWagon, null);
                }
                if (_physicsCollisionEnabledProp != null && _physicsCollisionEnabledProp.CanWrite)
                {
                    _physicsCollisionEnabledProp.SetValue(nativeWagon, true, null);
                }
            }
            catch { }
        }

        public float GetCraftTimerProgress(object nativeWagon)
        {
            if (nativeWagon == null || CraftWagonType == null || !CraftWagonType.IsInstanceOfType(nativeWagon)) return 0f;
            if (_craftTimerField == null || _timerGetProgress == null) return 0f;
            try
            {
                object hy = _craftTimerField.GetValue(nativeWagon);
                return hy != null ? Convert.ToSingle(_timerGetProgress.Invoke(hy, null)) : 0f;
            }
            catch { return 0f; }
        }

        public void SetCraftTimerElapsed(object nativeWagon, float progress)
        {
            if (nativeWagon == null || CraftWagonType == null || !CraftWagonType.IsInstanceOfType(nativeWagon)) return;
            if (_craftTimerField == null || _timerElapsedField == null) return;
            try
            {
                object hy = _craftTimerField.GetValue(nativeWagon);
                if (hy != null) _timerElapsedField.SetValue(hy, Math.Max(0f, progress));
            }
            catch { }
        }

        public int GetEntityId(object nativeEntity)
        {
            if (nativeEntity == null || _entityIdProp == null) return 0;
            try { return Convert.ToInt32(_entityIdProp.GetValue(nativeEntity, null)); } catch { return 0; }
        }

        public bool IsEntityDisposed(object nativeEntity)
        {
            if (nativeEntity == null || _entityDisposedProp == null) return true;
            try { return Convert.ToBoolean(_entityDisposedProp.GetValue(nativeEntity, null)); } catch { return true; }
        }

        public void DestroyEntity(object nativeEntity, bool silent = false)
        {
            if (nativeEntity == null || _entityDestroyMethod == null) return;
            try
            {
                if (!IsEntityDisposed(nativeEntity))
                {
                    _entityDestroyMethod.Invoke(nativeEntity, new object[] { silent });
                }
            }
            catch { }
        }

        public Vector3 GetWorldPos(object nativeEntity)
        {
            if (nativeEntity == null || _spatialWorldPosProp == null) return Vector3.Zero;
            try { return (Vector3)_spatialWorldPosProp.GetValue(nativeEntity, null); } catch { return Vector3.Zero; }
        }

        public Vector3 GetLocalPos(object nativeEntity)
        {
            if (nativeEntity == null || _spatialLocalPosProp == null) return Vector3.Zero;
            try { return (Vector3)_spatialLocalPosProp.GetValue(nativeEntity, null); } catch { return Vector3.Zero; }
        }

        public void SetLocalPos(object nativeEntity, Vector3 pos)
        {
            if (nativeEntity == null || _spatialLocalPosProp == null) return;
            try { _spatialLocalPosProp.SetValue(nativeEntity, pos, null); } catch { }
        }

        public Matrix GetWorldMatrix(object nativeEntity)
        {
            if (nativeEntity == null || _spatialWorldMatrixProp == null) return Matrix.Identity;
            try { return (Matrix)_spatialWorldMatrixProp.GetValue(nativeEntity, null); } catch { return Matrix.Identity; }
        }

        public object GetParent(object nativeEntity)
        {
            if (nativeEntity == null || _spatialParentProp == null) return null;
            try { return _spatialParentProp.GetValue(nativeEntity, null); } catch { return null; }
        }

        public void SetParent(object child, object parent)
        {
            if (child == null || _spatialParentProp == null) return;
            try { _spatialParentProp.SetValue(child, parent, null); } catch { }
        }

        public void LayoutChildren(object parent)
        {
            if (parent == null || _spatialLayoutChildrenMethod == null) return;
            try { _spatialLayoutChildrenMethod.Invoke(parent, null); } catch { }
        }

        public IList GetChildren(object nativeEntity)
        {
            if (nativeEntity == null || _spatialChildrenProp == null) return null;
            try { return _spatialChildrenProp.GetValue(nativeEntity, null) as IList; } catch { return null; }
        }

        public float GetRotationZ(object nativeEntity)
        {
            return GetRotation(nativeEntity).Z;
        }

        public Vector3 GetRotation(object nativeEntity)
        {
            if (nativeEntity == null || _spatialGetRotMethod == null) return Vector3.Zero;
            try { return (Vector3)_spatialGetRotMethod.Invoke(nativeEntity, null); } catch { return Vector3.Zero; }
        }

        public void SetRotation(object nativeEntity, Vector3 rot)
        {
            if (nativeEntity == null || _spatialSetRotMethod == null) return;
            try { _spatialSetRotMethod.Invoke(nativeEntity, new object[] { rot }); } catch { }
        }

        public void StopPhysicsMotion(object nativeEntity)
        {
            if (nativeEntity == null) return;
            try { _physicsSetVelMethod?.Invoke(nativeEntity, new object[] { Vector3.Zero }); } catch { }
            try { _physicsSetAccelMethod?.Invoke(nativeEntity, new object[] { Vector3.Zero }); } catch { }
        }

        public object GetPlayerHeldItem(object nativePlayer)
        {
            if (nativePlayer == null || _playerGetHeldMethod == null) return null;
            try { return _playerGetHeldMethod.Invoke(nativePlayer, null); } catch { return null; }
        }

        public bool IsGroundContainer(object obj) =>
            obj != null && TileCellBaseType != null && TileCellBaseType.IsInstanceOfType(obj);

        public bool IsPlacedOrConnectedRail(object obj)
        {
            if (obj == null || RailType == null || !RailType.IsInstanceOfType(obj)) return false;
            if (obj.GetType() != RailType) return true; // Station rail PQ etc.
            try
            {
                if (_railTrainProp != null && _railTrainProp.GetValue(obj, null) != null) return true;
                if (_railIsPlacedProp != null && Convert.ToBoolean(_railIsPlacedProp.GetValue(obj, null))) return true;
                if (_railLockedProp != null && Convert.ToBoolean(_railLockedProp.GetValue(obj, null))) return true;
            }
            catch { return true; }
            return false;
        }

        public bool IsRailLockedByTrain(object rail)
        {
            if (rail == null || RailType == null || !RailType.IsInstanceOfType(rail)) return false;
            try { return _railLockedProp != null && Convert.ToBoolean(_railLockedProp.GetValue(rail, null)); }
            catch { return true; }
        }

        /// <summary>
        /// Synchronizes non-L.Lq rail runtime links (DcW connected train) after L.Lq slots rewind.
        /// Note: DcM must remain true on player-crafted tracks (only pre-built tracks have DcM=false).
        /// </summary>
        public void SyncRailStateAfterRewind(object entity)
        {
            if (entity == null || RailType == null || entity.GetType() != RailType) return;
            try
            {
                bool isPlaced = _railIsPlacedProp != null && Convert.ToBoolean(_railIsPlacedProp.GetValue(entity, null));
                bool isLocked = _railLockedProp != null && Convert.ToBoolean(_railLockedProp.GetValue(entity, null));
                if (!isPlaced && !isLocked && _railTrainProp != null && _railTrainProp.GetValue(entity, null) != null)
                {
                    RailSetConnectedTrainMethod?.Invoke(entity, new object[] { null, false });
                }
            }
            catch { }
        }

        public bool IsTrackableMovableItem(object obj, out bool isPermanentTool)
        {
            isPermanentTool = false;
            if (obj == null) return false;
            if ((AxeType != null && AxeType.IsInstanceOfType(obj)) ||
                (PickaxeType != null && PickaxeType.IsInstanceOfType(obj)) ||
                (BucketType != null && BucketType.IsInstanceOfType(obj)))
            {
                isPermanentTool = true;
                return true;
            }
            if (CommodityType != null && CommodityType.IsInstanceOfType(obj)) return true;
            if (DynamiteType != null && DynamiteType.IsInstanceOfType(obj)) return true;
            if (RailType != null && RailType.IsInstanceOfType(obj) && obj.GetType() == RailType && !IsPlacedOrConnectedRail(obj))
                return true;
            return false;
        }

        public object GetEntityBiomeEnum(object dynEntity)
        {
            if (dynEntity == null || _dynGetBiomeMethod == null) return null;
            try { return _dynGetBiomeMethod.Invoke(dynEntity, null); } catch { return null; }
        }

        public object GetTreeVariantA(object tree)
        {
            if (tree == null || _treeGetVariantAMethod == null) return null;
            try { return _treeGetVariantAMethod.Invoke(tree, null); } catch { return null; }
        }

        public object GetTreeVariantB(object tree)
        {
            if (tree == null || _treeGetVariantBMethod == null) return null;
            try { return _treeGetVariantBMethod.Invoke(tree, null); } catch { return null; }
        }

        public int GetTreeHits(object tree)
        {
            if (tree == null || _treeHitsField == null) return 0;
            try { return Convert.ToInt32(_treeHitsField.GetValue(tree)); } catch { return 0; }
        }

        public void SetTreeHitsAndVisual(object tree, int hits)
        {
            if (tree == null) return;
            try
            {
                int clamped = Math.Max(0, hits);
                _treeSetHitsMethod?.Invoke(tree, new object[] { clamped });
                if (_physicsCollisionEnabledProp != null && _physicsCollisionEnabledProp.CanWrite)
                {
                    _physicsCollisionEnabledProp.SetValue(tree, true, null);
                }
                UpdateResourceVisualFrame(tree, clamped);
            }
            catch { }
        }

        public int GetRockHits(object rock)
        {
            if (rock == null || _rockHitsField == null) return 0;
            try { return Convert.ToInt32(_rockHitsField.GetValue(rock)); } catch { return 0; }
        }

        public void SetRockHitsAndVisual(object rock, int hits)
        {
            if (rock == null) return;
            try
            {
                int clamped = Math.Max(0, hits);
                _rockSetHitsMethod?.Invoke(rock, new object[] { clamped });
                if (_physicsCollisionEnabledProp != null && _physicsCollisionEnabledProp.CanWrite)
                {
                    _physicsCollisionEnabledProp.SetValue(rock, true, null);
                }
                UpdateResourceVisualFrame(rock, clamped);
            }
            catch { }
        }

        public void UpdateResourceVisualFrame(object resourceEntity, int hits)
        {
            if (_dynModelField == null || _modelSetAnimMethod == null) return;
            try
            {
                object model = _dynModelField.GetValue(resourceEntity);
                if (model == null) return;
                if (hits <= 0 && _animIdleEnumVal != null)
                {
                    _modelSetAnimMethod.Invoke(model, new[] { _animIdleEnumVal });
                    _modelSetFrameMethod?.Invoke(model, new object[] { 0 });
                }
                else if (hits > 0 && _animMineEnumVal != null)
                {
                    _modelSetAnimMethod.Invoke(model, new[] { _animMineEnumVal });
                    _modelSetFrameMethod?.Invoke(model, new object[] { hits - 1 });
                }
            }
            catch { }
        }

        public object GetTileObject(int x, int y)
        {
            if (_lastTrainSystem == null || _worldGetTileObjMethod == null) return null;
            try { return _worldGetTileObjMethod.Invoke(_lastTrainSystem, new object[] { x, y }); } catch { return null; }
        }

        public object GetTileCell(int x, int y)
        {
            if (_lastTrainSystem == null || _worldGetTileCellMethod == null) return null;
            try { return _worldGetTileCellMethod.Invoke(_lastTrainSystem, new object[] { x, y }); } catch { return null; }
        }

        public object GetRailAt(int x, int y)
        {
            if (_lastTrainSystem == null || _worldGetRailMethod == null || _kfCtor == null) return null;
            try
            {
                object kf = _kfCtor.Invoke(new object[] { x, y });
                return _worldGetRailMethod.Invoke(_lastTrainSystem, new[] { kf });
            }
            catch { return null; }
        }

        public bool TryRespawnTree(int x, int y, int hits, object biomeEnum, object varA, object varB)
        {
            if (_lastTrainSystem == null || WorldPlaceOnTileMethod == null) return false;
            try
            {
                object existing = GetTileObject(x, y);
                if (existing != null && TreeType != null && TreeType.IsInstanceOfType(existing))
                {
                    SetTreeHitsAndVisual(existing, hits);
                    return true;
                }
                // If chopped wood (oN) is sitting on the tile cell, remove that loose commodity first so the tree can respawn!
                if (existing != null && CommodityType != null && CommodityType.IsInstanceOfType(existing))
                {
                    DestroyEntity(existing, true);
                    existing = GetTileObject(x, y);
                }
                if (existing != null) return false;

                object tree = null;
                if (_treeBiomeCtor != null && varA != null && biomeEnum != null)
                {
                    tree = _treeBiomeCtor.Invoke(new[] { varA, biomeEnum });
                }
                else if (_treeCtor != null)
                {
                    tree = _treeCtor.Invoke(null);
                }
                if (tree == null) return false;
                if (varB != null && _treeSetVariantBMethod != null)
                {
                    try { _treeSetVariantBMethod.Invoke(tree, new[] { varB }); } catch { }
                }

                bool ok = Convert.ToBoolean(WorldPlaceOnTileMethod.Invoke(_lastTrainSystem, new object[] { tree, x, y, true }));
                if (ok) SetTreeHitsAndVisual(tree, hits);
                return ok;
            }
            catch { return false; }
        }

        public bool TryRespawnRock(int x, int y, int hits, object biomeEnum)
        {
            if (_lastTrainSystem == null || WorldPlaceOnTileMethod == null) return false;
            try
            {
                object existing = GetTileObject(x, y);
                if (existing != null && RockType != null && RockType.IsInstanceOfType(existing))
                {
                    SetRockHitsAndVisual(existing, hits);
                    return true;
                }
                // If mined iron (oN) is sitting on the tile cell, remove that loose commodity first so the rock can respawn!
                if (existing != null && CommodityType != null && CommodityType.IsInstanceOfType(existing))
                {
                    DestroyEntity(existing, true);
                    existing = GetTileObject(x, y);
                }
                if (existing != null) return false;

                object rock = null;
                if (_rockBiomeCtor != null && biomeEnum != null)
                {
                    rock = _rockBiomeCtor.Invoke(new object[] { biomeEnum, false });
                }
                else if (_rockCtor != null)
                {
                    rock = _rockCtor.Invoke(null);
                }
                if (rock == null) return false;

                bool ok = Convert.ToBoolean(WorldPlaceOnTileMethod.Invoke(_lastTrainSystem, new object[] { rock, x, y, true }));
                if (ok) SetRockHitsAndVisual(rock, hits);
                return ok;
            }
            catch { return false; }
        }

        public bool TryRemoveRailAt(int x, int y, object railObj)
        {
            try
            {
                object target = railObj != null && !IsEntityDisposed(railObj) ? railObj : GetRailAt(x, y);
                if (target == null || IsEntityDisposed(target)) return false;
                if (RailType != null && target.GetType() != RailType) return false;
                if (IsRailLockedByTrain(target)) return false;

                if (RailSetConnectedTrainMethod != null)
                {
                    try { RailSetConnectedTrainMethod.Invoke(target, new object[] { null, false }); } catch { }
                }
                DestroyEntity(target, true);
                return true;
            }
            catch { return false; }
        }

        public bool TryRemoveBridgeAt(int x, int y, object bridgeObj)
        {
            try
            {
                object target = bridgeObj != null && !IsEntityDisposed(bridgeObj) ? bridgeObj : GetTileObject(x, y);
                if (target == null || IsEntityDisposed(target)) return false;
                if (BridgeType != null && !BridgeType.IsInstanceOfType(target)) return false;
                if (GetRailAt(x, y) != null) return false;
                DestroyEntity(target, true);
                return true;
            }
            catch { return false; }
        }

        public ResourceId ClassifyItem(object item)
        {
            if (item == null) return default(ResourceId);
            if (CommodityType != null && CommodityType.IsInstanceOfType(item) && _commodityGetKind != null)
            {
                try
                {
                    int k = Convert.ToInt32(_commodityGetKind.Invoke(item, null));
                    if (k == 0) return VanillaContentIds.Wood;
                    if (k == 1) return VanillaContentIds.Iron;
                }
                catch { }
            }
            if (RailType != null && RailType.IsInstanceOfType(item) && item.GetType() == RailType)
                return VanillaContentIds.Track;
            if (BucketType != null && BucketType.IsInstanceOfType(item))
                return VanillaContentIds.Bucket;
            if (DynamiteType != null && DynamiteType.IsInstanceOfType(item))
                return VanillaContentIds.Dynamite;
            if (AxeType != null && AxeType.IsInstanceOfType(item))
                return VanillaContentIds.Axe;
            if (PickaxeType != null && PickaxeType.IsInstanceOfType(item))
                return VanillaContentIds.Pickaxe;
            return default(ResourceId);
        }

        public bool IsBucketFilled(object item)
        {
            if (item == null || BucketType == null || !BucketType.IsInstanceOfType(item) || _bucketGetFilled == null) return false;
            try { return Convert.ToBoolean(_bucketGetFilled.Invoke(item, null)); } catch { return false; }
        }

        public void SetBucketFilled(object item, bool filled)
        {
            if (item == null || BucketType == null || !BucketType.IsInstanceOfType(item) || _bucketSetFilled == null) return;
            try { _bucketSetFilled.Invoke(item, new object[] { filled }); } catch { }
        }

        public object CreateVanillaItem(ResourceId id)
        {
            if (!id.IsValid) return null;
            try
            {
                if (id == VanillaContentIds.Wood && _commodityCtor != null && _commodityEnumType != null)
                    return _commodityCtor.Invoke(new object[] { Enum.ToObject(_commodityEnumType, 0), Enum.ToObject(_commodityCtor.GetParameters()[1].ParameterType, 0) });
                if (id == VanillaContentIds.Iron && _commodityCtor != null && _commodityEnumType != null)
                    return _commodityCtor.Invoke(new object[] { Enum.ToObject(_commodityEnumType, 1), Enum.ToObject(_commodityCtor.GetParameters()[1].ParameterType, 0) });
                if (id == VanillaContentIds.Track && _railCtor != null)
                    return _railCtor.Invoke(null);
                if (id == VanillaContentIds.Dynamite && _dynamiteCtor != null)
                    return _dynamiteCtor.Invoke(new object[] { 0 });
                if (id == VanillaContentIds.Bucket && _bucketCtor != null)
                    return _bucketCtor.Invoke(null);
            }
            catch { }
            return null;
        }

        public void DrawMainActionButtonPromptOnHud(object hud, object nativeWagon, float globalTime)
        {
            if (hud == null || nativeWagon == null ||
                _hudBegin3DMethod == null || _hudEnd3DMethod == null || _hudDrawIcon3DMethod == null ||
                _hrSingletonGetter == null || _hrGetInputManagerMethod == null ||
                _deviceGetButtonIconMethod == null || _mainActionButtonEnumValue == null)
            {
                return;
            }

            try
            {
                object hr = _hrSingletonGetter.Invoke(null, null);
                if (hr == null) return;
                object inputMgr = _hrGetInputManagerMethod.Invoke(hr, null);
                if (inputMgr == null) return;

                object device = null;
                if (_inputGetActiveDevicesMethod != null)
                {
                    Array active = _inputGetActiveDevicesMethod.Invoke(inputMgr, null) as Array;
                    if (active != null && active.Length > 0) device = active.GetValue(0);
                }
                if (device == null && _inputGetAllDevicesMethod != null)
                {
                    Array all = _inputGetAllDevicesMethod.Invoke(inputMgr, null) as Array;
                    if (all != null && all.Length > 0) device = all.GetValue(0);
                }
                if (device == null && _inputGetDefaultDeviceMethod != null)
                {
                    device = _inputGetDefaultDeviceMethod.Invoke(inputMgr, null);
                }
                if (device == null) return;

                object iconSet = _deviceGetButtonIconMethod.Invoke(device, new[] { _mainActionButtonEnumValue });
                if (iconSet == null) return;

                object kh = _iconSetGetAtTimeMethod != null
                    ? _iconSetGetAtTimeMethod.Invoke(iconSet, new object[] { (double)globalTime })
                    : _iconSetGetFirstMethod?.Invoke(iconSet, null);
                if (kh == null) return;

                Vector3 wp = GetWorldPos(nativeWagon);
                float bob = 0.06f * (float)Math.Sin(globalTime * 6.0f);
                Vector3 pos = new Vector3(wp.X, wp.Y, wp.Z + 1.85f + bob);
                _hudBegin3DMethod.Invoke(hud, new object[] { true, true });
                try
                {
                    _hudDrawIcon3DMethod.Invoke(hud, new object[] { kh, pos, 1f });
                }
                finally
                {
                    _hudEnd3DMethod.Invoke(hud, null);
                }
            }
            catch
            {
            }
        }

        public bool IsRubiksWagonShopOffer(object offer)
        {
            if (offer == null || _shopWagonOfferType == null || _shopWagonOfferWagonField == null) return false;
            if (!_shopWagonOfferType.IsInstanceOfType(offer)) return false;
            try
            {
                if (_shopOfferIsSoldMethod != null && Convert.ToBoolean(_shopOfferIsSoldMethod.Invoke(offer, null)))
                {
                    return false;
                }
                object wagon = _shopWagonOfferWagonField.GetValue(offer);
                if (wagon == null) return false;
                string typeName = wagon.GetType().FullName ?? string.Empty;
                if (typeName.IndexOf("rubiks_wagon", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                PropertyInfo defIdProp = wagon.GetType().GetProperty("DefinitionId", BindingFlags.Instance | BindingFlags.Public);
                if (defIdProp != null)
                {
                    object defId = defIdProp.GetValue(wagon, null);
                    if (defId != null && defId.ToString().IndexOf("rubiks_wagon", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        public int GetShopOfferTargetLevel(object offer)
        {
            if (offer == null || _shopUpgradeOfferType == null || !_shopUpgradeOfferType.IsInstanceOfType(offer))
            {
                return 1;
            }
            try
            {
                if (_shopWagonTargetLevelMethod != null)
                {
                    int zeroIndexed = Convert.ToInt32(_shopWagonTargetLevelMethod.Invoke(offer, null));
                    return Math.Max(1, zeroIndexed + 1);
                }
            }
            catch
            {
            }
            return 1;
        }

        public void ApplyRubiksWagonUpgradePrice(object offer)
        {
            if (offer == null || _shopUpgradeOfferType == null || _shopOfferSetPriceMethod == null || _shopWagonTargetLevelMethod == null) return;
            if (!_shopUpgradeOfferType.IsInstanceOfType(offer)) return;
            if (!IsRubiksWagonShopOffer(offer)) return;

            try
            {
                int zeroIndexed = Convert.ToInt32(_shopWagonTargetLevelMethod.Invoke(offer, null));
                int offset = _shopWagonPriceOffsetField != null ? Convert.ToInt32(_shopWagonPriceOffsetField.GetValue(offer)) : 0;
                int basePrice = zeroIndexed == 1 ? 2 : (zeroIndexed >= 2 ? 3 : 1);
                _shopOfferSetPriceMethod.Invoke(offer, new object[] { Math.Max(0, basePrice + offset) });
            }
            catch
            {
            }
        }

        public void DrawCustomModelInPass(
            object renderCtx,
            Matrix parentWorldMatrix,
            ResourceId modelId,
            Float3 localOffset,
            Float3 localRotationRadians,
            Float3 localScale)
        {
            if (renderCtx == null || !modelId.IsValid ||
                _renderCtxGrField == null || _gameModelDrawMethod == null ||
                _defaultRenderFlagsValue == null || _hrSingletonGetter == null ||
                _hrGetAssetManagerMethod == null || _assetModelsDictField == null)
            {
                return;
            }

            try
            {
                object gr = _renderCtxGrField.GetValue(renderCtx);
                if (gr == null) return;

                object hr = _hrSingletonGetter.Invoke(null, null);
                if (hr == null) return;
                object assetMgr = _hrGetAssetManagerMethod.Invoke(hr, null);
                if (assetMgr == null) return;

                if (!ReferenceEquals(_modelLookupAssetMgr, assetMgr))
                {
                    _modelLookupCache.Clear();
                    _modelLookupAssetMgr = assetMgr;
                }

                string key = modelId.ToString();
                if (!_modelLookupCache.TryGetValue(key, out object model) || model == null)
                {
                    if (_assetModelsDictField.GetValue(assetMgr) is IDictionary dict)
                    {
                        if (dict.Contains(key)) model = dict[key];
                        else
                        {
                            string slashKey = modelId.Namespace + "/" + modelId.Path;
                            if (dict.Contains(slashKey)) model = dict[slashKey];
                            else if (dict.Contains(modelId.Path)) model = dict[modelId.Path];
                        }
                    }
                    if (model != null) _modelLookupCache[key] = model;
                }
                if (model == null) return;

                Matrix local = Matrix.CreateScale(localScale.X, localScale.Y, localScale.Z) *
                               Matrix.CreateFromYawPitchRoll(localRotationRadians.Y, localRotationRadians.X, localRotationRadians.Z) *
                               Matrix.CreateTranslation(localOffset.X, localOffset.Y, localOffset.Z);
                Matrix world = local * parentWorldMatrix;
                _gameModelDrawMethod.Invoke(model, new object[] { world, gr, _defaultRenderFlagsValue });
            }
            catch
            {
            }
        }

        public void DropItemAt(ResourceId id, Vector3 worldPos)
        {
            if (_lastTrainSystem == null || WorldDropItemMethod == null) return;
            object item = CreateVanillaItem(id);
            if (item == null) return;
            try
            {
                WorldDropItemMethod.Invoke(_lastTrainSystem, new object[] { item, worldPos, true, false, null });
            }
            catch
            {
                DestroyEntity(item, true);
            }
        }
    }
}
