using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;

namespace OnRailed.Api.Content
{
    /// <summary>
    /// Immutable finite 2D floating-point vector used for footprints, sizes, and local offsets.
    /// </summary>
    public readonly struct Float2 : IEquatable<Float2>
    {
        /// <summary>Zero vector <c>(0, 0)</c>.</summary>
        public static readonly Float2 Zero = new Float2(0f, 0f);

        /// <summary>Unit vector <c>(1, 1)</c>.</summary>
        public static readonly Float2 One = new Float2(1f, 1f);

        /// <summary>Gets the X component.</summary>
        public float X { get; }

        /// <summary>Gets the Y component.</summary>
        public float Y { get; }

        /// <summary>
        /// Initializes a new <see cref="Float2"/> with finite X and Y components.
        /// </summary>
        /// <param name="x">The X component (must be finite).</param>
        /// <param name="y">The Y component (must be finite).</param>
        public Float2(float x, float y)
        {
            if (float.IsNaN(x) || float.IsInfinity(x))
            {
                throw new ArgumentOutOfRangeException(nameof(x), "Float2.X must be finite.");
            }
            if (float.IsNaN(y) || float.IsInfinity(y))
            {
                throw new ArgumentOutOfRangeException(nameof(y), "Float2.Y must be finite.");
            }

            X = x;
            Y = y;
        }

        /// <inheritdoc />
        public bool Equals(Float2 other) => X.Equals(other.X) && Y.Equals(other.Y);

        /// <inheritdoc />
        public override bool Equals(object obj) => obj is Float2 other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                return (X.GetHashCode() * 397) ^ Y.GetHashCode();
            }
        }

        /// <inheritdoc />
        public override string ToString() =>
            "(" + X.ToString("R", CultureInfo.InvariantCulture) + ", " + Y.ToString("R", CultureInfo.InvariantCulture) + ")";
    }

    /// <summary>
    /// Immutable finite 3D floating-point vector used for world positions, offsets, rotations (radians), and scales.
    /// Unrailed uses a Z-up coordinate system (X = east/along track, Y = north, Z = vertical elevation).
    /// </summary>
    public readonly struct Float3 : IEquatable<Float3>
    {
        /// <summary>Zero vector <c>(0, 0, 0)</c>.</summary>
        public static readonly Float3 Zero = new Float3(0f, 0f, 0f);

        /// <summary>Unit vector <c>(1, 1, 1)</c>.</summary>
        public static readonly Float3 One = new Float3(1f, 1f, 1f);

        /// <summary>Gets the X component (horizontal, typically along train travel).</summary>
        public float X { get; }

        /// <summary>Gets the Y component (horizontal, perpendicular to travel).</summary>
        public float Y { get; }

        /// <summary>Gets the Z component (vertical elevation).</summary>
        public float Z { get; }

        /// <summary>
        /// Initializes a new <see cref="Float3"/> with finite components.
        /// </summary>
        /// <param name="x">The X component (must be finite).</param>
        /// <param name="y">The Y component (must be finite).</param>
        /// <param name="z">The Z component (must be finite).</param>
        public Float3(float x, float y, float z)
        {
            if (float.IsNaN(x) || float.IsInfinity(x))
            {
                throw new ArgumentOutOfRangeException(nameof(x), "Float3.X must be finite.");
            }
            if (float.IsNaN(y) || float.IsInfinity(y))
            {
                throw new ArgumentOutOfRangeException(nameof(y), "Float3.Y must be finite.");
            }
            if (float.IsNaN(z) || float.IsInfinity(z))
            {
                throw new ArgumentOutOfRangeException(nameof(z), "Float3.Z must be finite.");
            }

            X = x;
            Y = y;
            Z = z;
        }

        /// <summary>Computes the squared Euclidean distance between two vectors.</summary>
        /// <param name="a">First vector.</param>
        /// <param name="b">Second vector.</param>
        /// <returns>The squared distance.</returns>
        public static float DistanceSquared(Float3 a, Float3 b)
        {
            float dx = a.X - b.X;
            float dy = a.Y - b.Y;
            float dz = a.Z - b.Z;
            return dx * dx + dy * dy + dz * dz;
        }

        /// <summary>Computes the Euclidean distance between two vectors.</summary>
        /// <param name="a">First vector.</param>
        /// <param name="b">Second vector.</param>
        /// <returns>The Euclidean distance.</returns>
        public static float Distance(Float3 a, Float3 b) => (float)Math.Sqrt(DistanceSquared(a, b));

        /// <summary>Adds two vectors component-wise.</summary>
        /// <param name="left">Left operand.</param>
        /// <param name="right">Right operand.</param>
        /// <returns>The component-wise sum.</returns>
        public static Float3 operator +(Float3 left, Float3 right) =>
            new Float3(left.X + right.X, left.Y + right.Y, left.Z + right.Z);

        /// <summary>Subtracts two vectors component-wise.</summary>
        /// <param name="left">Left operand.</param>
        /// <param name="right">Right operand.</param>
        /// <returns>The component-wise difference.</returns>
        public static Float3 operator -(Float3 left, Float3 right) =>
            new Float3(left.X - right.X, left.Y - right.Y, left.Z - right.Z);

        /// <summary>Scales a vector by a finite scalar.</summary>
        /// <param name="left">Vector operand.</param>
        /// <param name="scalar">Scalar factor (must be finite).</param>
        /// <returns>The scaled vector.</returns>
        public static Float3 operator *(Float3 left, float scalar) =>
            new Float3(left.X * scalar, left.Y * scalar, left.Z * scalar);

        /// <summary>Compares two vectors for exact component equality.</summary>
        public static bool operator ==(Float3 left, Float3 right) => left.Equals(right);

        /// <summary>Compares two vectors for inequality.</summary>
        public static bool operator !=(Float3 left, Float3 right) => !left.Equals(right);

        /// <inheritdoc />
        public bool Equals(Float3 other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);

        /// <inheritdoc />
        public override bool Equals(object obj) => obj is Float3 other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                int hash = X.GetHashCode();
                hash = (hash * 397) ^ Y.GetHashCode();
                return (hash * 397) ^ Z.GetHashCode();
            }
        }

        /// <inheritdoc />
        public override string ToString() =>
            "(" + X.ToString("R", CultureInfo.InvariantCulture) + ", " +
            Y.ToString("R", CultureInfo.InvariantCulture) + ", " +
            Z.ToString("R", CultureInfo.InvariantCulture) + ")";
    }

    /// <summary>
    /// Integer tile grid coordinate in the Unrailed world map.
    /// </summary>
    public readonly struct TileCoord : IEquatable<TileCoord>
    {
        /// <summary>Gets the integer X tile coordinate.</summary>
        public int X { get; }

        /// <summary>Gets the integer Y tile coordinate.</summary>
        public int Y { get; }

        /// <summary>Initializes a new <see cref="TileCoord"/>.</summary>
        /// <param name="x">Tile X coordinate.</param>
        /// <param name="y">Tile Y coordinate.</param>
        public TileCoord(int x, int y)
        {
            X = x;
            Y = y;
        }

        /// <summary>Computes the Manhattan distance between two tile coordinates.</summary>
        /// <param name="a">First tile coordinate.</param>
        /// <param name="b">Second tile coordinate.</param>
        /// <returns>The Manhattan distance in tiles.</returns>
        public static int ManhattanDistance(TileCoord a, TileCoord b) =>
            Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);

        /// <summary>Computes the squared Euclidean distance in tiles.</summary>
        /// <param name="a">First tile coordinate.</param>
        /// <param name="b">Second tile coordinate.</param>
        /// <returns>The squared distance in tile units.</returns>
        public static int DistanceSquared(TileCoord a, TileCoord b)
        {
            int dx = a.X - b.X;
            int dy = a.Y - b.Y;
            return dx * dx + dy * dy;
        }

        /// <summary>Returns a new coordinate offset by <paramref name="right"/>.</summary>
        public static TileCoord operator +(TileCoord left, TileCoord right) =>
            new TileCoord(left.X + right.X, left.Y + right.Y);

        /// <summary>Returns the difference between two tile coordinates.</summary>
        public static TileCoord operator -(TileCoord left, TileCoord right) =>
            new TileCoord(left.X - right.X, left.Y - right.Y);

        /// <summary>Tests coordinate equality.</summary>
        public static bool operator ==(TileCoord left, TileCoord right) => left.Equals(right);

        /// <summary>Tests coordinate inequality.</summary>
        public static bool operator !=(TileCoord left, TileCoord right) => !left.Equals(right);

        /// <inheritdoc />
        public bool Equals(TileCoord other) => X == other.X && Y == other.Y;

        /// <inheritdoc />
        public override bool Equals(object obj) => obj is TileCoord other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                return (X * 397) ^ Y;
            }
        }

        /// <inheritdoc />
        public override string ToString() => "(" + X + ", " + Y + ")";
    }

    /// <summary>
    /// Immutable 8-bit-per-channel RGBA color value independent of FNA.
    /// </summary>
    public readonly struct ColorRgba : IEquatable<ColorRgba>
    {
        /// <summary>Opaque white <c>(255, 255, 255, 255)</c>.</summary>
        public static readonly ColorRgba White = new ColorRgba(255, 255, 255, 255);

        /// <summary>Opaque red <c>(255, 64, 64, 255)</c>.</summary>
        public static readonly ColorRgba Red = new ColorRgba(255, 64, 64, 255);

        /// <summary>Opaque green <c>(64, 224, 96, 255)</c>.</summary>
        public static readonly ColorRgba Green = new ColorRgba(64, 224, 96, 255);

        /// <summary>Opaque blue <c>(72, 160, 255, 255)</c>.</summary>
        public static readonly ColorRgba Blue = new ColorRgba(72, 160, 255, 255);

        /// <summary>Opaque orange <c>(255, 165, 0, 255)</c>.</summary>
        public static readonly ColorRgba Orange = new ColorRgba(255, 165, 0, 255);

        /// <summary>Gets the red channel (0-255).</summary>
        public byte R { get; }

        /// <summary>Gets the green channel (0-255).</summary>
        public byte G { get; }

        /// <summary>Gets the blue channel (0-255).</summary>
        public byte B { get; }

        /// <summary>Gets the alpha channel (0-255).</summary>
        public byte A { get; }

        /// <summary>Initializes a new RGBA color.</summary>
        /// <param name="r">Red channel (0-255).</param>
        /// <param name="g">Green channel (0-255).</param>
        /// <param name="b">Blue channel (0-255).</param>
        /// <param name="a">Alpha channel (0-255).</param>
        public ColorRgba(byte r, byte g, byte b, byte a)
        {
            R = r;
            G = g;
            B = b;
            A = a;
        }

        /// <summary>Linearly interpolates between two colors.</summary>
        /// <param name="a">Start color at <paramref name="t"/> = 0.</param>
        /// <param name="b">End color at <paramref name="t"/> = 1.</param>
        /// <param name="t">Interpolation factor (clamped to [0, 1]).</param>
        /// <returns>The interpolated color.</returns>
        public static ColorRgba Lerp(ColorRgba a, ColorRgba b, float t)
        {
            if (float.IsNaN(t)) t = 0f;
            if (t < 0f) t = 0f;
            if (t > 1f) t = 1f;
            return new ColorRgba(
                (byte)Math.Round(a.R + (b.R - a.R) * t),
                (byte)Math.Round(a.G + (b.G - a.G) * t),
                (byte)Math.Round(a.B + (b.B - a.B) * t),
                (byte)Math.Round(a.A + (b.A - a.A) * t));
        }

        /// <summary>Tests color equality.</summary>
        public static bool operator ==(ColorRgba left, ColorRgba right) => left.Equals(right);

        /// <summary>Tests color inequality.</summary>
        public static bool operator !=(ColorRgba left, ColorRgba right) => !left.Equals(right);

        /// <inheritdoc />
        public bool Equals(ColorRgba other) => R == other.R && G == other.G && B == other.B && A == other.A;

        /// <inheritdoc />
        public override bool Equals(object obj) => obj is ColorRgba other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode() => (R << 24) | (G << 16) | (B << 8) | A;

        /// <inheritdoc />
        public override string ToString() => "rgba(" + R + ", " + G + ", " + B + ", " + A + ")";
    }

    /// <summary>
    /// Simulation tick timing information passed to behavior <c>OnTick</c> callbacks.
    /// </summary>
    public readonly struct GameTick : IEquatable<GameTick>
    {
        /// <summary>Gets the monotonically increasing simulation tick index.</summary>
        public long TickNumber { get; }

        /// <summary>Gets the elapsed simulation time for this tick in seconds.</summary>
        public float DeltaSeconds { get; }

        /// <summary>Gets the total elapsed game time in seconds.</summary>
        public double TotalSeconds { get; }

        /// <summary>Initializes a new <see cref="GameTick"/>.</summary>
        /// <param name="tickNumber">Simulation tick index.</param>
        /// <param name="deltaSeconds">Elapsed tick duration in seconds (must be finite and non-negative).</param>
        /// <param name="totalSeconds">Total elapsed game time in seconds (must be finite and non-negative).</param>
        public GameTick(long tickNumber, float deltaSeconds, double totalSeconds)
        {
            if (float.IsNaN(deltaSeconds) || float.IsInfinity(deltaSeconds) || deltaSeconds < 0f)
            {
                throw new ArgumentOutOfRangeException(nameof(deltaSeconds), "DeltaSeconds must be finite and non-negative.");
            }
            if (double.IsNaN(totalSeconds) || double.IsInfinity(totalSeconds) || totalSeconds < 0.0)
            {
                throw new ArgumentOutOfRangeException(nameof(totalSeconds), "TotalSeconds must be finite and non-negative.");
            }

            TickNumber = tickNumber;
            DeltaSeconds = deltaSeconds;
            TotalSeconds = totalSeconds;
        }

        /// <inheritdoc />
        public bool Equals(GameTick other) =>
            TickNumber == other.TickNumber &&
            DeltaSeconds.Equals(other.DeltaSeconds) &&
            TotalSeconds.Equals(other.TotalSeconds);

        /// <inheritdoc />
        public override bool Equals(object obj) => obj is GameTick other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                int hash = TickNumber.GetHashCode();
                hash = (hash * 397) ^ DeltaSeconds.GetHashCode();
                return (hash * 397) ^ TotalSeconds.GetHashCode();
            }
        }
    }

    /// <summary>
    /// Metadata hint categorizing a custom wagon's role.
    /// Note: vanilla companion Bot AI treats all custom wagons as collision-only and does not target them
    /// for delivery or interaction tasks; this hint is reserved for metadata and comparator ordering.
    /// </summary>
    public enum BotInteractionArchetype
    {
        /// <summary>No special bot interaction.</summary>
        None = 0,
        /// <summary>Treated as a resource storage container.</summary>
        Storage = 1,
        /// <summary>Treated as a track or item crafter.</summary>
        Crafter = 2,
        /// <summary>Accepts fuel items (wood or iron).</summary>
        FuelConsumer = 3,
        /// <summary>Interactable utility wagon.</summary>
        UtilityInteractable = 4,
        /// <summary>Cooling/water tank wagon.</summary>
        TankCooler = 5
    }

    /// <summary>
    /// Built-in vanilla particle emitter presets attachable to wagons via <see cref="IWagonInstance.SetParticleEmitter"/>.
    /// </summary>
    public enum ParticlePreset
    {
        /// <summary>Locomotive exhaust smoke.</summary>
        Smoke = 0,
        /// <summary>Overheat flame particles.</summary>
        Fire = 1,
        /// <summary>Pressurized steam puff.</summary>
        Steam = 2,
        /// <summary>Glowing spark particles (e.g. supercharger/overclock).</summary>
        Sparks = 3,
        /// <summary>Mining laser beam particles.</summary>
        MiningBeam = 4,
        /// <summary>Underwater bubble trail.</summary>
        UnderwaterBubbles = 5,
        /// <summary>Ambient dust particles.</summary>
        Dust = 6
    }

    /// <summary>
    /// High-level classification of a world map tile.
    /// </summary>
    public enum TileKind
    {
        /// <summary>Empty passable ground.</summary>
        EmptyGround = 0,
        /// <summary>Harvestable wood tree tile.</summary>
        Tree = 1,
        /// <summary>Harvestable iron rock tile.</summary>
        Rock = 2,
        /// <summary>Water or lava liquid tile requiring a bridge to cross.</summary>
        Water = 3,
        /// <summary>Placed bridge tile over liquid.</summary>
        Bridge = 4,
        /// <summary>Tile occupied by a rail track.</summary>
        Rail = 5,
        /// <summary>Station or shop ground tile.</summary>
        Station = 6,
        /// <summary>Out-of-bounds or void boundary tile.</summary>
        VoidOrBoundary = 7,
        /// <summary>Custom mod-registered tile entity.</summary>
        CustomTile = 8,
        /// <summary>Other non-resource obstacle entity.</summary>
        Obstacle = 9
    }

    /// <summary>
    /// High-level classification of a dynamic entity in the world.
    /// </summary>
    public enum WorldEntityKind
    {
        /// <summary>Dropped commodity, rail, bucket, dynamite, or custom item.</summary>
        DroppedItem = 0,
        /// <summary>Animal entity (cow, duck, camel, etc.).</summary>
        Animal = 1,
        /// <summary>Hostile bandit/enemy entity.</summary>
        Enemy = 2,
        /// <summary>Human or bot player entity.</summary>
        Player = 3,
        /// <summary>Train wagon or locomotive carriage.</summary>
        Wagon = 4,
        /// <summary>Dynamic projectile or explosive entity.</summary>
        Projectile = 5,
        /// <summary>Custom mod-registered entity.</summary>
        CustomEntity = 6,
        /// <summary>Any other entity.</summary>
        Other = 7,
        /// <summary>Friendly or neutral NPC entity (sheriff, shop robot, supply plane).</summary>
        Npc = 8
    }

    /// <summary>
    /// Vanilla Unrailed biome identifiers aligned with the game's internal biome enum.
    /// </summary>
    public enum VanillaBiomeKind
    {
        /// <summary>Default grassland/plains biome.</summary>
        Grassland = 0,
        /// <summary>Desert biome.</summary>
        Desert = 1,
        /// <summary>Snow biome.</summary>
        Snow = 2,
        /// <summary>Lava/volcanic biome.</summary>
        Lava = 3,
        /// <summary>Space biome.</summary>
        Space = 4,
        /// <summary>Underwater biome.</summary>
        Underwater = 5,
        /// <summary>Mars biome.</summary>
        Mars = 6,
        /// <summary>Ending/invalid sentinel biome.</summary>
        Ending = 7
    }

    /// <summary>
    /// Immutable shop placement rule governing when and how a custom wagon appears in station shops.
    /// </summary>
    public sealed class WagonShopRule
    {
        /// <summary>Default rule: bolt price 2, weight 1.0, allowed in all biomes.</summary>
        public static readonly WagonShopRule Default = new Builder(2).WithSelectionWeight(1.0f).Build();

        /// <summary>Rule disabling automatic station shop spawning.</summary>
        public static readonly WagonShopRule NotSoldInShop = new Builder(0).WithSelectionWeight(0.0f).Build();

        /// <summary>Gets the base bolt cost of the wagon in the shop.</summary>
        public int BaseBoltPrice { get; }

        /// <summary>Gets the relative shop lottery weight (0 excludes the wagon from random shop draws).</summary>
        public float SelectionWeight { get; }

        /// <summary>Gets the minimum 0-indexed station number before the wagon may appear.</summary>
        public int MinStationIndex { get; }

        /// <summary>Gets whether at most one copy of this wagon may exist on a train at once.</summary>
        public bool UniquePerTrain { get; }

        /// <summary>Gets the allowed biomes (empty means allowed in all biomes).</summary>
        public IReadOnlyList<VanillaBiomeKind> AllowedBiomes { get; }

        private WagonShopRule(Builder builder)
        {
            BaseBoltPrice = builder.BaseBoltPrice;
            SelectionWeight = builder.SelectionWeight;
            MinStationIndex = builder.MinStationIndex;
            UniquePerTrain = builder.UniquePerTrain;
            AllowedBiomes = new ReadOnlyCollection<VanillaBiomeKind>(new List<VanillaBiomeKind>(builder.AllowedBiomes));
        }

        /// <summary>Checks whether this rule permits appearing in the specified biome.</summary>
        /// <param name="biome">Target shop biome.</param>
        /// <returns><c>true</c> if allowed.</returns>
        public bool IsAllowedInBiome(VanillaBiomeKind biome)
        {
            if (AllowedBiomes.Count == 0) return true;
            for (int i = 0; i < AllowedBiomes.Count; i++)
            {
                if (AllowedBiomes[i] == biome) return true;
            }
            return false;
        }

        /// <summary>Fluent builder for <see cref="WagonShopRule"/>.</summary>
        public sealed class Builder
        {
            internal int BaseBoltPrice { get; }
            internal float SelectionWeight { get; private set; } = 1.0f;
            internal int MinStationIndex { get; private set; }
            internal bool UniquePerTrain { get; private set; }
            internal List<VanillaBiomeKind> AllowedBiomes { get; } = new List<VanillaBiomeKind>();

            /// <summary>Creates a new shop rule builder with the required base bolt price.</summary>
            /// <param name="baseBoltPrice">Non-negative base bolt price.</param>
            public Builder(int baseBoltPrice)
            {
                if (baseBoltPrice < 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(baseBoltPrice), "BaseBoltPrice must be >= 0.");
                }
                BaseBoltPrice = baseBoltPrice;
            }

            /// <summary>Sets the relative lottery weight (0 disables random shop appearance).</summary>
            /// <param name="weight">Finite non-negative weight.</param>
            /// <returns>This builder instance.</returns>
            public Builder WithSelectionWeight(float weight)
            {
                if (float.IsNaN(weight) || float.IsInfinity(weight) || weight < 0f)
                {
                    throw new ArgumentOutOfRangeException(nameof(weight), "SelectionWeight must be finite and >= 0.");
                }
                SelectionWeight = weight;
                return this;
            }

            /// <summary>Sets the minimum station index before this wagon can appear.</summary>
            /// <param name="minStationIndex">Non-negative station index.</param>
            /// <returns>This builder instance.</returns>
            public Builder WithMinStationIndex(int minStationIndex)
            {
                if (minStationIndex < 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(minStationIndex), "MinStationIndex must be >= 0.");
                }
                MinStationIndex = minStationIndex;
                return this;
            }

            /// <summary>Controls whether only one instance may be owned per train.</summary>
            /// <param name="uniquePerTrain"><c>true</c> to disallow duplicates.</param>
            /// <returns>This builder instance.</returns>
            public Builder WithUniquePerTrain(bool uniquePerTrain)
            {
                UniquePerTrain = uniquePerTrain;
                return this;
            }

            /// <summary>Restricts shop availability to include the specified biome.</summary>
            /// <param name="biome">Allowed vanilla biome.</param>
            /// <returns>This builder instance.</returns>
            public Builder AllowInBiome(VanillaBiomeKind biome)
            {
                if (!Enum.IsDefined(typeof(VanillaBiomeKind), biome))
                {
                    throw new ArgumentOutOfRangeException(nameof(biome), "Invalid VanillaBiomeKind.");
                }
                if (!AllowedBiomes.Contains(biome))
                {
                    AllowedBiomes.Add(biome);
                }
                return this;
            }

            /// <summary>Constructs the immutable <see cref="WagonShopRule"/>.</summary>
            /// <returns>A new <see cref="WagonShopRule"/> instance.</returns>
            public WagonShopRule Build() => new WagonShopRule(this);
        }
    }

    /// <summary>
    /// Supported primitive value types for replicated entity and module properties.
    /// </summary>
    public enum SyncedPropertyValueKind
    {
        /// <summary>Boolean value (<see cref="bool"/>).</summary>
        Bool = 1,
        /// <summary>Signed 32-bit integer (<see cref="int"/>).</summary>
        Int32 = 2,
        /// <summary>Unsigned 32-bit integer (<see cref="uint"/>).</summary>
        UInt32 = 3,
        /// <summary>Signed 64-bit integer (<see cref="long"/>).</summary>
        Int64 = 4,
        /// <summary>Single-precision floating-point (<see cref="float"/>).</summary>
        Single = 5,
        /// <summary>Double-precision floating-point (<see cref="double"/>).</summary>
        Double = 6
    }

    /// <summary>
    /// Schema descriptor for a single replicated property declared on an entity or wagon module.
    /// </summary>
    public readonly struct SyncedPropertySpec : IEquatable<SyncedPropertySpec>
    {
        /// <summary>Gets the property key unique within its declaring definition.</summary>
        public string Key { get; }

        /// <summary>Gets the primitive value kind used on the wire and in replication slots.</summary>
        public SyncedPropertyValueKind Kind { get; }

        /// <summary>Initializes a new <see cref="SyncedPropertySpec"/>.</summary>
        /// <param name="key">Non-empty property key.</param>
        /// <param name="kind">Supported primitive kind.</param>
        public SyncedPropertySpec(string key, SyncedPropertyValueKind kind)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException("Synced property key must be non-empty.", nameof(key));
            }
            if (!Enum.IsDefined(typeof(SyncedPropertyValueKind), kind))
            {
                throw new ArgumentOutOfRangeException(nameof(kind), "Invalid SyncedPropertyValueKind.");
            }

            Key = key.Trim();
            Kind = kind;
        }

        /// <summary>Maps a CLR primitive value type to its <see cref="SyncedPropertyValueKind"/>.</summary>
        /// <typeparam name="T">Supported value type (<c>bool</c>, <c>int</c>, <c>uint</c>, <c>long</c>, <c>float</c>, <c>double</c>).</typeparam>
        /// <returns>The corresponding <see cref="SyncedPropertyValueKind"/>.</returns>
        public static SyncedPropertyValueKind ResolveKind<T>() where T : struct
        {
            Type t = typeof(T);
            if (t == typeof(bool)) return SyncedPropertyValueKind.Bool;
            if (t == typeof(int)) return SyncedPropertyValueKind.Int32;
            if (t == typeof(uint)) return SyncedPropertyValueKind.UInt32;
            if (t == typeof(long)) return SyncedPropertyValueKind.Int64;
            if (t == typeof(float)) return SyncedPropertyValueKind.Single;
            if (t == typeof(double)) return SyncedPropertyValueKind.Double;

            throw new NotSupportedException(
                "Type '" + t.FullName + "' is not supported for synced replication properties. " +
                "Supported types: bool, int, uint, long, float, double.");
        }

        /// <inheritdoc />
        public bool Equals(SyncedPropertySpec other) =>
            string.Equals(Key, other.Key, StringComparison.Ordinal) && Kind == other.Kind;

        /// <inheritdoc />
        public override bool Equals(object obj) => obj is SyncedPropertySpec other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                return ((Key != null ? StringComparer.Ordinal.GetHashCode(Key) : 0) * 397) ^ (int)Kind;
            }
        }
    }

    /// <summary>
    /// Handle to a network-replicated primitive property backed by Unrailed's native <c>LP&lt;T&gt;</c> slots
    /// (or Event 182 deltas for attached vanilla wagon modules).
    /// </summary>
    /// <typeparam name="T">Supported primitive value type.</typeparam>
    public interface ISyncedProperty<T> where T : struct
    {
        /// <summary>Gets the stable property key.</summary>
        string Key { get; }

        /// <summary>Gets or sets the replicated value (changes propagate from the authoritative host).</summary>
        T Value { get; set; }

        /// <summary>Gets the default value supplied when defining the property.</summary>
        T DefaultValue { get; }
    }
}
