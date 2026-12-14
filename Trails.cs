using ADMG101.ModApi.Guest;

namespace CharacterItems;

// Trails: little pictures that the player leaves behind while moving
public sealed partial class ItemsMod
{
    private static readonly Item[] Trails =
    [
        new("PETALS", "petals", HasColor: false, Use: "use"), new("SOOT", "soot", HasColor: false, Use: "use"),
        new("BUBBLES", "bubbles", HasColor: false, Use: "use"), new("SPARKLES", "sparkles", HasColor: false, Use: "use"),
        new("SNOWFLAKES", "snowflakes", HasColor: false, Month: 12, Use: "use"), new("HEARTS", "hearts", HasColor: false, Month: 2, Use: "use"),
        new("FIREWORKS", "fireworks", HasColor: false, Month: 1, Use: "use"),
    ];
    private static int OfferedTrails => Trails.Length;

    private const int TrailSize = 32 + 4 * 32, TrailTicks = 8, TrailLife = 10, BathLife = 9, MaxDots = 12, Behind = 6;
    private const uint TrailTag = 0x7A11;
    private const int Bubbles = 2;                                  // the bathtub leaves them by itself
    private static readonly byte[] TrailArt = Resource("trails.bin");

    // Where each of 12 dots starts beside the path, and whether it shows, from a fixed sequence so every game draws them alike
    private static readonly (int Dx, int Dy, bool On)[][] Jitter = [.. Enumerable.Range(0, 8).Select(kind =>
    {
        uint seed = (uint)kind * 2654435761u + 12345;
        uint Next() => seed = seed * 1103515245 + 12345;
        return Enumerable.Range(0, 12).Select(_ => ((int)(Next() >> 16) % 5, (int)(Next() >> 16) % 16, (Next() >> 16) % 4 != 0)).ToArray();
    })];

    /// <summary>How a dot of each trail drifts as it ages.</summary>
    private static (double X, double Y) Drift(int kind, int age, int k) => kind switch
    {
        0 => ((age * age + k) % 5 - 2, age / 2),
        1 => (0, -(age / 2)),
        2 => ((age + k) % 3 - 1, -age * 1.3),
        3 => (0, -age * .4),
        4 => ((age + k) % 4 - 2, -12 + age * 1.4),
        5 => ((age / 2 + k) % 3 - 1, -age * 1.5),
        _ => (0, -age * 2 - (k * 5) % 9),
    };

    private sealed class Dot { public uint Sprite; public int Age, K; }

    private sealed partial class Player
    {
        public int EditCostume, EditTrail, CostumeRow = -1, TrailRow = -1; // the rows' places in the booth's menu
        public readonly List<Dot> Dots = [];
        public int TrailClock, Emitted, LoadedTrail = -1;
        public uint TrailTemplate, TrailImages, TrailPalette, TrailTiles, TrailSpritePalette, TrailSheet;
    }

    /// <summary>The trail the player wears: the one being chosen in the mirror, or the one saved with the game.</summary>
    private int CurrentTrail(Player p) =>
        p.InBooth ? p.EditTrail : p.NewGameWings is { } chosen ? chosen.Trail : ReadState().Trail;

    private void AddTrails()
    {
        uint avatar = _game.Symbols.Address("gPlayerAvatar"), sprites = _game.Symbols.Address("gSprites");
        uint spriteId = (uint)_game.Layout.Struct("PlayerAvatar")["spriteId"].Offset;
        _game.Functions.HookReturn("CB2_Overworld", ctx =>
        {
            var p = Me;
            var state = ReadState();
            bool isBath = p.Drawn.Vehicle == Bathtub && (ctx.Read8(avatar) & BikeFlags) != 0;
            int kind = state.Trail != 0 ? state.Trail - 1 : isBath ? Bubbles : -1;
            p.Dots.RemoveAll(d => !IsMine(ctx, p, d.Sprite));        // a new map takes every sprite away
            if (p.Dots.Count == 0 && p.LoadedTrail >= 0 && (kind != p.LoadedTrail || _game.Functions.Call(ctx, "IndexOfSpritePaletteTag", TrailTag).AsUInt32() == 0xFF))
            {
                _game.Functions.Call(ctx, "FreeSpritePaletteByTag", TrailTag);
                _game.Functions.Call(ctx, "FreeSpriteTilesByTag", TrailTag);
                p.LoadedTrail = -1;
            }
            // Dots are dropped twice as often as they age: a walking player moves twice as fast as the approved pictures' ground did
            bool isAging = ++p.TrailClock % TrailTicks == 0;
            if (p.TrailClock % (TrailTicks / 2) != 0) return;
            int life = kind == Bubbles && state.Trail == 0 ? BathLife : TrailLife;
            foreach (var d in isAging ? p.Dots.ToList() : [])
            {
                if (++d.Age > life) { _game.Functions.Call(ctx, "DestroySprite", d.Sprite); p.Dots.Remove(d); continue; }
                var (mx, my) = Drift(p.LoadedTrail, d.Age, d.K);
                ctx.Write16(d.Sprite + _sprite.X2, (ushort)(short)(int)mx);
                ctx.Write16(d.Sprite + _sprite.Y2, (ushort)(short)(int)my);
                int stage = Math.Min(3, d.Age * 4 / (life + 1)), before = Math.Min(3, (d.Age - 1) * 4 / (life + 1));
                if (stage != before) ctx.Write16(d.Sprite + 4, (ushort)(ctx.Read16(d.Sprite + 4) & ~0x3FF | (ctx.Read16(d.Sprite + _sprite.SheetStart) & 0x3FF) + stage));
            }
            bool isMoving = (ctx.Read8(avatar + 2) & 0x7F) == 2;
            if (kind < 0 || !isMoving || p.Dots.Count >= MaxDots) return;
            var jitter = Jitter[kind][p.Emitted++ % 12];
            if (!jitter.On) return;
            if (!LoadTrail(ctx, p, kind)) return;
            uint player = sprites + ctx.Read8(avatar + spriteId) * _sprite.Size;
            uint facing = _game.Functions.Call(ctx, "GetPlayerFacingDirection").AsUInt32();
            var (bx, by) = facing switch { 1 => (0, -Behind), 2 => (0, Behind), 3 => (Behind, 0), _ => (-Behind, 0) };
            if (isBath) (bx, by) = (bx * 5 / 3, by * 5 / 3);        // behind the tub, which is wider
            int spread = isBath && state.Trail == 0 ? 16 : 7;
            int x = (short)ctx.Read16(player + _sprite.X) + (short)ctx.Read16(player + _sprite.X2) + bx + jitter.Dx;
            int y = (short)ctx.Read16(player + _sprite.Y) + (short)ctx.Read16(player + _sprite.Y2) + 12 + by - jitter.Dy % spread;
            uint id = _game.Functions.Call(ctx, "CreateSprite", p.TrailTemplate, (uint)(x + 4), (uint)(y + 4), 0xFF).AsUInt32();
            if (id >= 64) return;
            uint sprite = sprites + id * _sprite.Size;
            ctx.Write8(sprite + _sprite.OffsetEnabled.At, (byte)(ctx.Read8(sprite + _sprite.OffsetEnabled.At) | _sprite.OffsetEnabled.Mask)); // it stays where it was left as the screen moves
            p.Dots.Add(new Dot { Sprite = sprite, K = (p.Emitted - 1) % 12 });
        });
    }

    private bool IsMine(GuestContext ctx, Player p, uint sprite) =>
        (ctx.Read8(sprite + _sprite.InUse.At) & _sprite.InUse.Mask) != 0 && ctx.Read32(sprite + _sprite.Template) == p.TrailTemplate;

    private bool LoadTrail(GuestContext ctx, Player p, int kind)
    {
        if (p.TrailTemplate == 0)
        {
            p.TrailTiles = Store(new byte[4 * 32]);
            p.TrailImages = Store(Words(p.TrailTiles, 32 | 1 << 16)); // relativeFrames
            p.TrailPalette = Store(new byte[32]);
            p.TrailSpritePalette = Store(Words(p.TrailPalette, TrailTag));
            uint oam = Store(Words(0, 2 << 10));                    // 8x8, and the map's people's priority
            p.TrailSheet = Store(Words(p.TrailTiles, 4 * 32, TrailTag));
            p.TrailTemplate = Store(Words(TrailTag, TrailTag, oam, _game.Symbols.Address("gDummySpriteAnimTable"), p.TrailImages,
                _game.Symbols.Address("gDummySpriteAffineAnimTable"), _game.Symbols.Address("SpriteCallbackDummy") | 1, 0, 0));
        }
        // The four stages are a sheet of tiles of the game's own, which nothing else can take
        if (p.LoadedTrail == kind && _game.Functions.Call(ctx, "GetSpriteTileStartByTag", TrailTag).AsUInt32() != 0xFFFF) return true;
        Write(p.TrailPalette, TrailArt.AsSpan(kind * TrailSize, 32));
        Write(p.TrailTiles, TrailArt.AsSpan(kind * TrailSize + 32, 4 * 32));
        RecordMade(ctx, p.TrailTiles, 4 * 32, TrailMade, (byte)kind);
        _game.Functions.Call(ctx, "FreeSpriteTilesByTag", TrailTag);
        _game.Functions.Call(ctx, "LoadSpriteSheet", p.TrailSheet);     // its answer is 0 both for no room and for the first tile
        if (_game.Functions.Call(ctx, "GetSpriteTileStartByTag", TrailTag).AsUInt32() == 0xFFFF) return false;
        uint slot = _game.Functions.Call(ctx, "LoadSpritePalette", p.TrailSpritePalette).AsUInt32();
        if (slot == 0xFF) return false;
        _game.Functions.Call(ctx, "UpdateSpritePaletteWithWeather", slot, 0);
        p.LoadedTrail = kind;
        return true;
    }

    // What another player's PC has seen of one person's trail: the trail the dots are drawn with, how many pictures have gone by,
    // the dots still to draw, and when they were last asked about
    private sealed class TrailPath
    {
        public long Seen;
        public int Kind = -1;
        public int Clock, Emitted;
        public readonly List<Dot> Dots = [];

        public sealed class Dot
        {
            public int X, Y;                                    // the picture's top left in map pixels, where it was left
            public int DriftX, DriftY;                          // how far it has drifted since
            public int Age, K;
        }
    }

    private const int ForgetTrailAfter = 3000;                  // milliseconds a person can go unasked about before they're forgotten
    private static readonly (int Dx, int Dy, int Width, int Height, int Priority, byte[] Tiles, ushort[] Palette)[] NoTrail = [];
    private readonly Dictionary<int, TrailPath> _trails = [];
    private readonly List<int> _forgotten = [];
    private readonly Dictionary<(int Kind, int Stage), byte[]> _dotTiles = [];
    private readonly Dictionary<int, ushort[]> _dotPalettes = [];

    /// <summary>
    /// Another player's trail: the dots their own game would have left behind them, each placed by how far it is from their feet.
    /// A dot is dropped every four pictures while they walk, ages every eight, and is drawn until it is ten pictures old.
    /// </summary>
    private IReadOnlyList<(int Dx, int Dy, int Width, int Height, int Priority, byte[] Tiles, ushort[] Palette)> PersonSprites(
        GuestContext _, int person, byte[]? inputs, (int X, int Y, int Facing, bool Moving) feet)
    {
        long now = Environment.TickCount64;
        ForgetTrails(now);
        int kind = -1;
        if (inputs is { Length: >= InputBytes })
        {
            int trail = inputs[TrailInput];
            if (trail > 0 && trail <= Trails.Length) kind = trail - 1;
        }

        if (!_trails.TryGetValue(person, out var path))
        {
            if (kind < 0) return NoTrail;
            _trails[person] = path = new TrailPath();
        }

        path.Seen = now;
        if (kind >= 0) path.Kind = kind;
        path.Clock++;
        // Dots are dropped twice as often as they age, as the mod's own trail drops them
        if (path.Clock % (TrailTicks / 2) != 0) return DotsOf(path, feet);
        if (path.Clock % TrailTicks == 0)
        {
            for (int i = path.Dots.Count - 1; i >= 0; i--)
            {
                var dot = path.Dots[i];
                if (++dot.Age > TrailLife) { path.Dots.RemoveAt(i); continue; }
                var (x, y) = Drift(path.Kind, dot.Age, dot.K);
                (dot.DriftX, dot.DriftY) = ((int)x, (int)y);
            }
        }

        if (kind < 0 || !feet.Moving || path.Dots.Count >= MaxDots) return DotsOf(path, feet);
        var jitter = Jitter[kind][path.Emitted++ % 12];
        if (!jitter.On) return DotsOf(path, feet);
        var (bx, by) = feet.Facing switch { 1 => (0, -Behind), 2 => (0, Behind), 3 => (Behind, 0), _ => (-Behind, 0) };
        path.Dots.Add(new TrailPath.Dot
        {
            X = feet.X + bx + jitter.Dx, Y = feet.Y + by - jitter.Dy % 7 - 4, K = (path.Emitted - 1) % 12,
        });
        return DotsOf(path, feet);
    }

    // The dots left so far, where they are now from the person's feet
    private IReadOnlyList<(int Dx, int Dy, int Width, int Height, int Priority, byte[] Tiles, ushort[] Palette)> DotsOf(
        TrailPath path, (int X, int Y, int Facing, bool Moving) feet)
    {
        if (path.Dots.Count == 0) return NoTrail;
        var shown = new List<(int Dx, int Dy, int Width, int Height, int Priority, byte[] Tiles, ushort[] Palette)>(path.Dots.Count);
        foreach (var dot in path.Dots)
        {
            int stage = Math.Min(3, dot.Age * 4 / (TrailLife + 1));
            shown.Add((dot.X + dot.DriftX - feet.X, dot.Y + dot.DriftY - feet.Y, 8, 8, 2, DotTiles(path.Kind, stage), DotPalette(path.Kind)));
        }
        return shown;
    }

    // A dot's picture at one of its four stages, and the colors it uses, which are the same for every dot of a trail
    private byte[] DotTiles(int kind, int stage)
    {
        if (!_dotTiles.TryGetValue((kind, stage), out var tiles))
        {
            tiles = TrailArt.AsSpan(kind * TrailSize + 32 + stage * 32, 32).ToArray();
            _dotTiles[(kind, stage)] = tiles;
        }
        return tiles;
    }

    private ushort[] DotPalette(int kind)
    {
        if (!_dotPalettes.TryGetValue(kind, out var palette))
        {
            palette = new ushort[16];
            Buffer.BlockCopy(TrailArt, kind * TrailSize, palette, 0, 32);
            _dotPalettes[kind] = palette;
        }
        return palette;
    }

    // A person not asked about for a few seconds has left the screen, so their trail goes with them
    private void ForgetTrails(long now)
    {
        _forgotten.Clear();
        foreach (var (number, path) in _trails)
            if (now - path.Seen > ForgetTrailAfter) _forgotten.Add(number);
        foreach (int number in _forgotten) _trails.Remove(number);
    }
}
