using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using OnRailed.Api;
using OnRailed.Api.Content;
using OnRailed.Api.Modifiers;
using OnRailed.GameBridge.Symbols;
using OnRailed.Runtime;
using OnRailed.Runtime.Modifiers;

namespace OnRailed.GameBridge.Entities
{
    /// <summary>
    /// Concrete ITrain wrapper around Unrailed's m.mF train entity, including temporary/persistent speed modifiers.
    /// </summary>
    internal sealed class GameTrainWrapper : ITrain
    {
        private static readonly ConditionalWeakTable<object, GameTrainWrapper> Cache =
            new ConditionalWeakTable<object, GameTrainWrapper>();

        private static MethodInfo _getTrainId;
        private static MethodInfo _getHeadPos;
        private static MethodInfo _getBiome;
        private static MethodInfo _isMoving;
        private static MethodInfo _isGameOver;
        private static MethodInfo _getCurrentSpeed;
        private static MethodInfo _getBaseSpeed;
        private static MethodInfo _getDistanceBonus;
        private static MethodInfo _getBrake;
        private static MethodInfo _setBrake;
        private static MethodInfo _getMaxCarriages;
        private static MethodInfo _getTotalOverheatRatio;
        private static MethodInfo _getLoco;
        private static MethodInfo _getCarriages;
        private static MethodInfo _startMoving;
        private static MethodInfo _stopMoving;
        private static MethodInfo _coolAll;
        private static MethodInfo _extinguishAll;
        private static MethodInfo _getRailsAhead;
        private static RuntimeSession _session;

        private readonly object _native;
        private readonly object _modSync = new object();
        private readonly List<RuntimeModifierEntry> _speedModifiers = new List<RuntimeModifierEntry>();
        private long _nextModHandle = 1;

        internal object NativeTrain => _native;

        internal static void Initialize(RuntimeSession session, SymbolBindingManager symbols)
        {
            _session = session;
            if (symbols == null) return;
            Type trainType = symbols.ResolveType(SymbolKeys.Types.TrainEntity);
            if (trainType != null)
            {
                _getTrainId = trainType.GetMethod("ah", BindingFlags.Instance | BindingFlags.Public);
                _getHeadPos = trainType.GetMethod("aI", BindingFlags.Instance | BindingFlags.Public);
                _getBiome = trainType.GetMethod("aJ", BindingFlags.Instance | BindingFlags.Public);
                _isMoving = trainType.GetMethod("af", BindingFlags.Instance | BindingFlags.Public);
                _isGameOver = trainType.GetMethod("aF", BindingFlags.Instance | BindingFlags.Public);
                _getCurrentSpeed = symbols.ResolveMethod(SymbolKeys.Methods.TrainCalculateSpeed);
                _getBaseSpeed = trainType.GetMethod("ab", BindingFlags.Instance | BindingFlags.Public);
                _getDistanceBonus = trainType.GetMethod("Y", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _getBrake = trainType.GetMethod("y", BindingFlags.Instance | BindingFlags.Public);
                _setBrake = trainType.GetMethod("c", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(float) }, null);
                _getMaxCarriages = symbols.ResolveMethod(SymbolKeys.Methods.TrainEntityGetMaxCarriages);
                _getTotalOverheatRatio = trainType.GetMethod("as", BindingFlags.Instance | BindingFlags.Public);
                _getLoco = symbols.ResolveMethod(SymbolKeys.Methods.TrainEntityGetLocomotive);
                _getCarriages = symbols.ResolveMethod(SymbolKeys.Methods.TrainEntityGetCarriages);
                _startMoving = symbols.ResolveMethod(SymbolKeys.Methods.TrainEntityStartMoving);
                _stopMoving = symbols.ResolveMethod(SymbolKeys.Methods.TrainEntityStopMoving);
                _coolAll = symbols.ResolveMethod(SymbolKeys.Methods.TrainEntityCoolAll);
                _extinguishAll = symbols.ResolveMethod(SymbolKeys.Methods.TrainEntityExtinguishAll);
            }

            Type trainSystem = symbols.ResolveType(SymbolKeys.Types.TrainSystem);
            Type railType = symbols.ResolveType(SymbolKeys.Types.RailTrack);
            if (trainSystem != null && trainType != null && railType != null)
            {
                _getRailsAhead = trainSystem.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { trainType, railType }, null);
            }
        }

        internal static GameTrainWrapper Wrap(object nativeTrain)
        {
            if (nativeTrain == null) return null;
            return Cache.GetValue(nativeTrain, t => new GameTrainWrapper(t));
        }

        private GameTrainWrapper(object native)
        {
            _native = native;
        }

        public int TrainId
        {
            get
            {
                if (_getTrainId == null) return 0;
                try { return Convert.ToInt32(_getTrainId.Invoke(_native, null)); } catch { return 0; }
            }
        }

        public Float3 HeadPosition
        {
            get
            {
                if (_getHeadPos == null) return Float3.Zero;
                try
                {
                    Vector3 v = (Vector3)_getHeadPos.Invoke(_native, null);
                    return new Float3(v.X, v.Y, v.Z);
                }
                catch { return Float3.Zero; }
            }
        }

        public VanillaBiomeKind CurrentBiome
        {
            get
            {
                if (_getBiome == null) return VanillaBiomeKind.Grassland;
                try { return (VanillaBiomeKind)Convert.ToInt32(_getBiome.Invoke(_native, null)); } catch { return VanillaBiomeKind.Grassland; }
            }
        }

        public bool IsMoving
        {
            get
            {
                if (_isMoving == null) return false;
                try { return Convert.ToBoolean(_isMoving.Invoke(_native, null)); } catch { return false; }
            }
        }

        public bool IsGameOver
        {
            get
            {
                if (_isGameOver == null) return false;
                try { return Convert.ToBoolean(_isGameOver.Invoke(_native, null)); } catch { return false; }
            }
        }

        public float CurrentSpeed
        {
            get
            {
                if (_getCurrentSpeed == null) return 0f;
                try { return Convert.ToSingle(_getCurrentSpeed.Invoke(_native, null)); } catch { return 0f; }
            }
        }

        public float BaseSpeed
        {
            get
            {
                if (_getBaseSpeed == null) return 0f;
                try { return Convert.ToSingle(_getBaseSpeed.Invoke(_native, null)); } catch { return 0f; }
            }
        }

        public float BrakeReduction
        {
            get
            {
                if (_getBrake == null) return 0f;
                try { return Convert.ToSingle(_getBrake.Invoke(_native, null)); } catch { return 0f; }
            }
            set
            {
                if (float.IsNaN(value) || float.IsInfinity(value))
                    throw new ArgumentOutOfRangeException(nameof(value), "BrakeReduction must be finite.");
                if (_setBrake == null) return;
                try { _setBrake.Invoke(_native, new object[] { value }); } catch { }
            }
        }

        public int TracksAheadCount
        {
            get
            {
                object world = GameWorldContextWrapper.ActiveTrainSystem;
                if (world == null || _getRailsAhead == null) return 0;
                try
                {
                    if (_getRailsAhead.Invoke(world, new object[] { _native, null }) is ICollection col)
                    {
                        return col.Count;
                    }
                }
                catch { }
                return 0;
            }
        }

        public int MaxCarriageCapacity
        {
            get
            {
                if (_getMaxCarriages == null) return 6;
                try { return Convert.ToInt32(_getMaxCarriages.Invoke(_native, null)); } catch { return 6; }
            }
        }

        public float TotalOverheatRatio
        {
            get
            {
                if (_getTotalOverheatRatio == null) return 0f;
                try { return Convert.ToSingle(_getTotalOverheatRatio.Invoke(_native, null)); } catch { return 0f; }
            }
        }

        public ILocomotiveInstance Locomotive
        {
            get
            {
                if (_getLoco == null) return null;
                try
                {
                    object loco = _getLoco.Invoke(_native, null);
                    return loco != null ? GameWagonWrapper.WrapLocomotive(loco) : null;
                }
                catch { return null; }
            }
        }

        public IReadOnlyList<IWagonInstance> Carriages
        {
            get
            {
                var result = new List<IWagonInstance>();
                if (_getCarriages == null) return new ReadOnlyCollection<IWagonInstance>(result);
                try
                {
                    if (_getCarriages.Invoke(_native, null) is IList list)
                    {
                        for (int i = 0; i < list.Count; i++)
                        {
                            object w = list[i];
                            if (w != null)
                            {
                                result.Add(GameWagonWrapper.Wrap(w));
                            }
                        }
                    }
                }
                catch { }
                return new ReadOnlyCollection<IWagonInstance>(result);
            }
        }

        public IWagonInstance GetCarriageAt(int carriageIndex)
        {
            if (carriageIndex < 0) return null;
            IReadOnlyList<IWagonInstance> cars = Carriages;
            return carriageIndex < cars.Count ? cars[carriageIndex] : null;
        }

        public void SetMoving(bool moving)
        {
            try
            {
                if (moving) _startMoving?.Invoke(_native, null);
                else _stopMoving?.Invoke(_native, null);
            }
            catch { }
        }

        public void CoolAll(float amount)
        {
            if (float.IsNaN(amount) || float.IsInfinity(amount) || amount < 0f)
                throw new ArgumentOutOfRangeException(nameof(amount), "Cooling amount must be finite and >= 0.");
            try { _coolAll?.Invoke(_native, new object[] { amount }); } catch { }
        }

        public void ExtinguishAll()
        {
            try { _extinguishAll?.Invoke(_native, null); } catch { }
        }

        public TemporaryModifierHandle ApplyTemporarySpeedModifier(ModifierOp operation, float value, float durationSeconds)
        {
            ValidateSpeedMod(operation, value);
            if (float.IsNaN(durationSeconds) || float.IsInfinity(durationSeconds) || durationSeconds <= 0f)
                throw new ArgumentOutOfRangeException(nameof(durationSeconds), "durationSeconds must be finite and > 0.");

            lock (_modSync)
            {
                long id = _nextModHandle++;
                _speedModifiers.Add(new RuntimeModifierEntry(id, (int)LocomotiveStat.SpeedCurveBase, operation, value, durationSeconds, isPersistent: false));
                return new TemporaryModifierHandle(id);
            }
        }

        public TemporaryModifierHandle ApplyPersistentSpeedModifier(ModifierOp operation, float value)
        {
            ValidateSpeedMod(operation, value);
            lock (_modSync)
            {
                long id = _nextModHandle++;
                _speedModifiers.Add(new RuntimeModifierEntry(id, (int)LocomotiveStat.SpeedCurveBase, operation, value, 0f, isPersistent: true));
                return new TemporaryModifierHandle(id);
            }
        }

        public bool RemoveTemporaryModifier(TemporaryModifierHandle handle)
        {
            if (!handle.IsValid) return false;
            lock (_modSync)
            {
                for (int i = _speedModifiers.Count - 1; i >= 0; i--)
                {
                    if (_speedModifiers[i].HandleId == handle.Id)
                    {
                        _speedModifiers.RemoveAt(i);
                        return true;
                    }
                }
            }
            return false;
        }

        internal void TickRuntimeModifiers(float dtSeconds)
        {
            if (dtSeconds <= 0f) return;
            lock (_modSync)
            {
                for (int i = _speedModifiers.Count - 1; i >= 0; i--)
                {
                    RuntimeModifierEntry e = _speedModifiers[i];
                    if (e.IsPersistent) continue;
                    e.RemainingSeconds -= dtSeconds;
                    if (e.RemainingSeconds <= 0f)
                    {
                        _speedModifiers.RemoveAt(i);
                    }
                }
            }
        }

        internal List<RuntimeModifierEntry> SnapshotSpeedModifiers()
        {
            lock (_modSync)
            {
                return _speedModifiers.Count > 0 ? new List<RuntimeModifierEntry>(_speedModifiers) : null;
            }
        }

        internal float ApplySpeedModifiers(float vanillaSpeed)
        {
            if (_session == null) return vanillaSpeed;
            float speed = vanillaSpeed;
            ILocomotiveInstance loco = Locomotive;
            ResourceId locoId = (loco != null && loco.DefinitionId.IsValid) ? loco.DefinitionId : VanillaContentIds.SteamEngine;

            if (_session.Registries.Modifiers.HasAnyLocomotiveModifier(locoId, LocomotiveStat.DistanceSpeedScale) &&
                _getDistanceBonus != null)
            {
                try
                {
                    float distBonus = Convert.ToSingle(_getDistanceBonus.Invoke(_native, null));
                    float scale = _session.Registries.Modifiers.EvaluateLocomotiveStat(
                        locoId, LocomotiveStat.DistanceSpeedScale, 1.0f);
                    speed += distBonus * (scale - 1.0f);
                }
                catch { }
            }

            if (_session.Registries.Modifiers.HasAnyLocomotiveModifier(locoId, LocomotiveStat.WeightPenaltyFactor) &&
                _getCarriages != null)
            {
                try
                {
                    if (_getCarriages.Invoke(_native, null) is IList cars)
                    {
                        const float vanillaBasePenalty = 0.025f;
                        float penalty = _session.Registries.Modifiers.EvaluateLocomotiveStat(
                            locoId, LocomotiveStat.WeightPenaltyFactor, vanillaBasePenalty);
                        speed -= Math.Max(0, cars.Count - 1) * (penalty - vanillaBasePenalty);
                    }
                }
                catch { }
            }

            if (_session.Registries.Modifiers.HasAnyLocomotiveModifier(locoId, LocomotiveStat.BrakeResponse))
            {
                float brake = BrakeReduction;
                if (brake > 0f)
                {
                    float resp = _session.Registries.Modifiers.EvaluateLocomotiveStat(
                        locoId, LocomotiveStat.BrakeResponse, 1.0f);
                    speed -= brake * (resp - 1.0f);
                }
            }

            List<RuntimeModifierEntry> runtime = SnapshotSpeedModifiers();
            bool hasStatic = _session.Registries.Modifiers.HasAnyLocomotiveModifier(locoId, LocomotiveStat.SpeedCurveBase);
            if (hasStatic || (runtime != null && runtime.Count > 0))
            {
                speed = _session.Registries.Modifiers.EvaluateLocomotiveStat(
                    locoId,
                    LocomotiveStat.SpeedCurveBase,
                    Math.Max(0f, speed),
                    runtime);
            }
            return Math.Max(0f, speed);
        }

        internal int IndexOfCarriage(object nativeWagon)
        {
            if (nativeWagon == null || _getCarriages == null) return -1;
            try
            {
                if (_getCarriages.Invoke(_native, null) is IList list)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (ReferenceEquals(list[i], nativeWagon)) return i;
                    }
                }
            }
            catch { }
            return -1;
        }

        private static void ValidateSpeedMod(ModifierOp operation, float value)
        {
            if (!Enum.IsDefined(typeof(ModifierOp), operation))
                throw new ArgumentOutOfRangeException(nameof(operation));
            if (float.IsNaN(value) || float.IsInfinity(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            if ((operation == ModifierOp.Multiply || operation == ModifierOp.Clamp) && value < 0f)
                throw new ArgumentOutOfRangeException(nameof(value));
        }
    }
}
