using System;
using System.Collections.Generic;
using OnRailed.Api.Content;

namespace OnRailed.Api.Modifiers
{
    /// <summary>
    /// Deterministic five-stage synthesis operation for train and wagon stat modifiers.
    /// Stages run in ascending enum order regardless of mod load order.
    /// </summary>
    public enum ModifierOp
    {
        /// <summary>Replaces the base value (highest <see cref="Events.EventPriority"/> wins; ties break by Ordinal ModId).</summary>
        BaseOverride = 0,
        /// <summary>Adds a flat delta to the base value: <c>base + sum(flat)</c>.</summary>
        FlatAdd = 1,
        /// <summary>Adds to a shared additive percentage multiplier: <c>v * max(0, 1 + sum(percent))</c>.</summary>
        PercentAdd = 2,
        /// <summary>Multiplies independently: <c>v * product(mult)</c>. Value must be &gt;= 0.</summary>
        Multiply = 3,
        /// <summary>Tightens the final upper clamp bound: <c>min(v, clamp)</c>. Value must be &gt;= 0.</summary>
        Clamp = 4
    }

    /// <summary>
    /// Modifiable locomotive and train-level gameplay statistics.
    /// </summary>
    public enum LocomotiveStat
    {
        /// <summary>Base train speed (tiles per second).</summary>
        SpeedCurveBase = 0,
        /// <summary>Scaling factor applied to distance-driven speed progression.</summary>
        DistanceSpeedScale = 1,
        /// <summary>Speed penalty factor applied per attached non-locomotive carriage.</summary>
        WeightPenaltyFactor = 2,
        /// <summary>Overheat accumulation rate multiplier (seconds of heat per real second).</summary>
        OverheatRate = 3,
        /// <summary>Maximum overheat capacity (seconds before ignition).</summary>
        OverheatCapacity = 4,
        /// <summary>Cooling reduction efficiency multiplier when overheat drops.</summary>
        CoolingEfficiency = 5,
        /// <summary>Brake deceleration response multiplier.</summary>
        BrakeResponse = 6,
        /// <summary>Maximum number of carriages (including the locomotive) allowed on the train.</summary>
        MaxCarriageCount = 7
    }

    /// <summary>
    /// Modifiable wagon gameplay statistics.
    /// </summary>
    public enum WagonStat
    {
        /// <summary>Crafting, transforming, dynamite, or milk production speed multiplier.</summary>
        CraftSpeed = 0,
        /// <summary>Mining or collecting cycle speed multiplier.</summary>
        MiningSpeed = 1,
        /// <summary>Maximum item/resource/animal storage capacity.</summary>
        StorageCapacity = 2,
        /// <summary>Water tank or energy charge capacity.</summary>
        TankCapacity = 3,
        /// <summary>Effective action, beam, light, explosion, or aura radius (tiles or carriages).</summary>
        EffectRadius = 4,
        /// <summary>Fuel consumption duration efficiency multiplier.</summary>
        ResourceEfficiency = 5,
        /// <summary>Overheat capacity threshold for this carriage (seconds before ignition).</summary>
        OverheatThreshold = 6,
        /// <summary>Additive bonus to effective wagon level (analogous to supercharger buff).</summary>
        EffectiveLevelBonus = 7
    }

    /// <summary>
    /// Immutable specification of a single <see cref="WagonStat"/> modifier attached to an upgrade tier or module.
    /// </summary>
    public readonly struct WagonStatModifierSpec : IEquatable<WagonStatModifierSpec>
    {
        /// <summary>Gets the target wagon statistic.</summary>
        public WagonStat Stat { get; }

        /// <summary>Gets the synthesis operation stage.</summary>
        public ModifierOp Operation { get; }

        /// <summary>Gets the finite numeric modifier value.</summary>
        public float Value { get; }

        /// <summary>Initializes and validates a new <see cref="WagonStatModifierSpec"/>.</summary>
        /// <param name="stat">Target wagon stat.</param>
        /// <param name="operation">Synthesis operation.</param>
        /// <param name="value">Finite value (&gt;= 0 for <see cref="ModifierOp.Multiply"/> and <see cref="ModifierOp.Clamp"/>).</param>
        public WagonStatModifierSpec(WagonStat stat, ModifierOp operation, float value)
        {
            if (!Enum.IsDefined(typeof(WagonStat), stat))
            {
                throw new ArgumentOutOfRangeException(nameof(stat), "Invalid WagonStat value.");
            }
            if (!Enum.IsDefined(typeof(ModifierOp), operation))
            {
                throw new ArgumentOutOfRangeException(nameof(operation), "Invalid ModifierOp value.");
            }
            if (float.IsNaN(value) || float.IsInfinity(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), "Modifier value must be finite.");
            }
            if ((operation == ModifierOp.Multiply || operation == ModifierOp.Clamp) && value < 0f)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "Multiply and Clamp modifier values must be >= 0.");
            }

            Stat = stat;
            Operation = operation;
            Value = value;
        }

        /// <inheritdoc />
        public bool Equals(WagonStatModifierSpec other) =>
            Stat == other.Stat && Operation == other.Operation && Value.Equals(other.Value);

        /// <inheritdoc />
        public override bool Equals(object obj) => obj is WagonStatModifierSpec other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                int hash = (int)Stat;
                hash = (hash * 397) ^ (int)Operation;
                return (hash * 397) ^ Value.GetHashCode();
            }
        }
    }

    /// <summary>
    /// Registry for static vanilla and custom locomotive/wagon parameter modifiers.
    /// Registrations are only permitted during <see cref="IModEntrypoint.OnInitialize"/> by <see cref="ModEnvironment.Both"/> mods
    /// and are included in <c>GameplaySchemaHash</c>.
    /// </summary>
    public interface IVanillaTrainModifierRegistry
    {
        /// <summary>Gets whether the modifier registry has been frozen after initialization.</summary>
        bool IsFrozen { get; }

        /// <summary>
        /// Registers a locomotive stat modifier at <see cref="Events.EventPriority.Normal"/> priority.
        /// Must be called during <see cref="IModEntrypoint.OnInitialize"/>.
        /// </summary>
        /// <param name="targetLocomotiveId">Target locomotive ID or <see cref="Content.VanillaContentIds.AnyLocomotive"/>.</param>
        /// <param name="stat">Locomotive stat to modify.</param>
        /// <param name="operation">Five-stage synthesis operation.</param>
        /// <param name="value">Finite modifier value (&gt;= 0 for Multiply/Clamp).</param>
        void RegisterLocomotiveModifier(
            ResourceId targetLocomotiveId,
            LocomotiveStat stat,
            ModifierOp operation,
            float value);

        /// <summary>
        /// Registers a locomotive stat modifier with an explicit priority.
        /// Must be called during <see cref="IModEntrypoint.OnInitialize"/>.
        /// </summary>
        /// <param name="targetLocomotiveId">Target locomotive ID or <see cref="Content.VanillaContentIds.AnyLocomotive"/>.</param>
        /// <param name="stat">Locomotive stat to modify.</param>
        /// <param name="operation">Five-stage synthesis operation.</param>
        /// <param name="value">Finite modifier value (&gt;= 0 for Multiply/Clamp).</param>
        /// <param name="priority">Ordering priority (cannot be <see cref="Events.EventPriority.Monitor"/>).</param>
        void RegisterLocomotiveModifier(
            ResourceId targetLocomotiveId,
            LocomotiveStat stat,
            ModifierOp operation,
            float value,
            Events.EventPriority priority);

        /// <summary>
        /// Registers a wagon stat modifier applying to all levels at <see cref="Events.EventPriority.Normal"/> priority.
        /// Must be called during <see cref="IModEntrypoint.OnInitialize"/>.
        /// </summary>
        /// <param name="targetWagonId">Target wagon ID or <see cref="Content.VanillaContentIds.AnyWagon"/>.</param>
        /// <param name="stat">Wagon stat to modify.</param>
        /// <param name="operation">Five-stage synthesis operation.</param>
        /// <param name="value">Finite modifier value (&gt;= 0 for Multiply/Clamp).</param>
        void RegisterWagonModifier(
            ResourceId targetWagonId,
            WagonStat stat,
            ModifierOp operation,
            float value);

        /// <summary>
        /// Registers a wagon stat modifier applying to all levels with an explicit priority.
        /// Must be called during <see cref="IModEntrypoint.OnInitialize"/>.
        /// </summary>
        /// <param name="targetWagonId">Target wagon ID or <see cref="Content.VanillaContentIds.AnyWagon"/>.</param>
        /// <param name="stat">Wagon stat to modify.</param>
        /// <param name="operation">Five-stage synthesis operation.</param>
        /// <param name="value">Finite modifier value (&gt;= 0 for Multiply/Clamp).</param>
        /// <param name="priority">Ordering priority (cannot be <see cref="Events.EventPriority.Monitor"/>).</param>
        void RegisterWagonModifier(
            ResourceId targetWagonId,
            WagonStat stat,
            ModifierOp operation,
            float value,
            Events.EventPriority priority);

        /// <summary>
        /// Registers a wagon stat modifier applying only at the specified 1-indexed wagon level.
        /// Must be called during <see cref="IModEntrypoint.OnInitialize"/>.
        /// </summary>
        /// <param name="targetWagonId">Target wagon ID or <see cref="Content.VanillaContentIds.AnyWagon"/>.</param>
        /// <param name="level">1-indexed wagon level (&gt;= 1).</param>
        /// <param name="stat">Wagon stat to modify.</param>
        /// <param name="operation">Five-stage synthesis operation.</param>
        /// <param name="value">Finite modifier value (&gt;= 0 for Multiply/Clamp).</param>
        /// <param name="priority">Ordering priority (cannot be <see cref="Events.EventPriority.Monitor"/>).</param>
        void RegisterWagonModifierAtLevel(
            ResourceId targetWagonId,
            int level,
            WagonStat stat,
            ModifierOp operation,
            float value,
            Events.EventPriority priority);

        /// <summary>
        /// Registers a starting-train composition modifier at <see cref="Events.EventPriority.Normal"/> priority.
        /// Must be called during <see cref="IModEntrypoint.OnInitialize"/> by a <see cref="ModEnvironment.Both"/> mod.
        /// </summary>
        /// <param name="modifier">Non-null modifier instance.</param>
        void RegisterStartingTrainModifier(StartingTrainModifier modifier);

        /// <summary>
        /// Registers a starting-train composition modifier with an explicit ordering priority.
        /// Must be called during <see cref="IModEntrypoint.OnInitialize"/> by a <see cref="ModEnvironment.Both"/> mod.
        /// </summary>
        /// <param name="modifier">Non-null modifier instance.</param>
        /// <param name="priority">Ordering priority (cannot be <see cref="Events.EventPriority.Monitor"/>).</param>
        void RegisterStartingTrainModifier(StartingTrainModifier modifier, Events.EventPriority priority);
    }

    /// <summary>
    /// Identifies which native initial-train setup path invoked <see cref="StartingTrainModifier.OnBuildStartingTrain"/>.
    /// </summary>
    public enum StartingTrainTrigger
    {
        /// <summary>Standard / quick / sandbox initial train setup (locomotive + tank + storage + crafter).</summary>
        Standard = 0,
        /// <summary>Fresh Endless mode run with no saved carriage composition.</summary>
        Endless = 1,
        /// <summary>Preset carriage list setup (e.g., challenge or preset start).</summary>
        Preset = 2
    }

    /// <summary>
    /// Immutable entry describing a single non-locomotive wagon in a starting train composition.
    /// </summary>
    public readonly struct StartingWagonEntry : IEquatable<StartingWagonEntry>
    {
        /// <summary>Gets the canonical vanilla or custom wagon resource ID.</summary>
        public ResourceId WagonId { get; }

        /// <summary>Gets the 1-indexed initial wagon level (&gt;= 1).</summary>
        public int Level { get; }

        /// <summary>Initializes a new <see cref="StartingWagonEntry"/> at level 1.</summary>
        /// <param name="wagonId">Valid vanilla or custom wagon ID.</param>
        public StartingWagonEntry(ResourceId wagonId)
            : this(wagonId, 1)
        {
        }

        /// <summary>Initializes a new <see cref="StartingWagonEntry"/>.</summary>
        /// <param name="wagonId">Valid vanilla or custom wagon ID.</param>
        /// <param name="level">1-indexed wagon level (&gt;= 1).</param>
        public StartingWagonEntry(ResourceId wagonId, int level)
        {
            if (!wagonId.IsValid) throw new ArgumentException("wagonId must be valid.", nameof(wagonId));
            if (level < 1) throw new ArgumentOutOfRangeException(nameof(level), "level must be >= 1 (1-indexed).");
            WagonId = VanillaContentIds.NormalizeWagonId(wagonId);
            Level = level;
        }

        /// <inheritdoc />
        public bool Equals(StartingWagonEntry other) => WagonId == other.WagonId && Level == other.Level;

        /// <inheritdoc />
        public override bool Equals(object obj) => obj is StartingWagonEntry other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked { return (WagonId.GetHashCode() * 397) ^ Level; }
        }
    }

    /// <summary>
    /// Mutable context passed to <see cref="StartingTrainModifier.OnBuildStartingTrain"/> on the host
    /// when a new run's initial train is assembled (excluding Tutorial and background menu trains).
    /// </summary>
    /// <remarks>
    /// Adding wagons beyond the starting station's initial rail length leaves trailing wagons off-rail
    /// until the train advances forward (vanilla behavior). Respecting <see cref="MaxCarriageCapacity"/>
    /// is left to mod authors' discretion.
    /// </remarks>
    public interface IStartingTrainContext
    {
        /// <summary>Gets which setup path triggered this starting train build.</summary>
        StartingTrainTrigger Trigger { get; }

        /// <summary>Gets the train instance being assembled.</summary>
        ITrain Train { get; }

        /// <summary>
        /// Gets the current ordered list of non-locomotive starting wagons (index 0 is directly behind the locomotive).
        /// </summary>
        IReadOnlyList<StartingWagonEntry> Wagons { get; }

        /// <summary>
        /// Gets the locomotive's maximum carriage capacity (including the locomotive itself), or 0 if unavailable.
        /// </summary>
        int MaxCarriageCapacity { get; }

        /// <summary>Appends a level-1 wagon to the tail of the starting train.</summary>
        /// <param name="wagonId">Canonical vanilla or custom wagon ID.</param>
        void AppendWagon(ResourceId wagonId);

        /// <summary>Appends a wagon to the tail of the starting train at the specified level.</summary>
        /// <param name="wagonId">Canonical vanilla or custom wagon ID.</param>
        /// <param name="level">1-indexed initial level (&gt;= 1).</param>
        void AppendWagon(ResourceId wagonId, int level);

        /// <summary>Inserts a level-1 wagon at the specified 0-based index in <see cref="Wagons"/>.</summary>
        /// <param name="index">Insertion index in range [0, <see cref="Wagons"/>.Count].</param>
        /// <param name="wagonId">Canonical vanilla or custom wagon ID.</param>
        void InsertWagon(int index, ResourceId wagonId);

        /// <summary>Inserts a wagon at the specified 0-based index in <see cref="Wagons"/> at the specified level.</summary>
        /// <param name="index">Insertion index in range [0, <see cref="Wagons"/>.Count].</param>
        /// <param name="wagonId">Canonical vanilla or custom wagon ID.</param>
        /// <param name="level">1-indexed initial level (&gt;= 1).</param>
        void InsertWagon(int index, ResourceId wagonId, int level);

        /// <summary>Replaces the wagon at the specified 0-based index in <see cref="Wagons"/> with a level-1 wagon.</summary>
        /// <param name="index">Target index in range [0, <see cref="Wagons"/>.Count - 1].</param>
        /// <param name="wagonId">Replacement vanilla or custom wagon ID.</param>
        void ReplaceWagon(int index, ResourceId wagonId);

        /// <summary>Replaces the wagon at the specified 0-based index in <see cref="Wagons"/> at the specified level.</summary>
        /// <param name="index">Target index in range [0, <see cref="Wagons"/>.Count - 1].</param>
        /// <param name="wagonId">Replacement vanilla or custom wagon ID.</param>
        /// <param name="level">1-indexed initial level (&gt;= 1).</param>
        void ReplaceWagon(int index, ResourceId wagonId, int level);

        /// <summary>Removes the wagon at the specified 0-based index in <see cref="Wagons"/>.</summary>
        /// <param name="index">Index to remove.</param>
        /// <returns><c>true</c> if removed; <c>false</c> if out of range.</returns>
        bool RemoveWagonAt(int index);

        /// <summary>Removes all starting wagons matching <paramref name="wagonId"/>.</summary>
        /// <param name="wagonId">Canonical vanilla or custom wagon ID.</param>
        /// <returns>Number of removed wagons.</returns>
        int RemoveWagons(ResourceId wagonId);

        /// <summary>Removes all non-locomotive wagons from the starting composition.</summary>
        void ClearWagons();
    }

    /// <summary>
    /// Base class for modifying the initial wagon composition of newly created trains on the host.
    /// Subclass this abstract class and register it via <see cref="IVanillaTrainModifierRegistry.RegisterStartingTrainModifier(StartingTrainModifier)"/>.
    /// </summary>
    public abstract class StartingTrainModifier
    {
        /// <summary>
        /// Called on the host immediately after a new run's initial train is assembled.
        /// </summary>
        /// <param name="context">Mutable starting wagon composition context.</param>
        public virtual void OnBuildStartingTrain(IStartingTrainContext context) { }
    }
}
