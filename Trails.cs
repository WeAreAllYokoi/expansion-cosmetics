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
    private const uint TrailTag = 0x7A11, SpriteX = 0x20, SpriteX2 = 0x24, SpriteTemplate = 0x14, SpriteInUse = 0x3E, OffsetEnabled = 2, SheetStart = 0x40;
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
                ctx.Write16(d.Sprite + SpriteX2, (ushort)(short)(int)mx);
                ctx.Write16(d.Sprite + SpriteX2 + 2, (ushort)(short)(int)my);
                int stage = Math.Min(3, d.Age * 4 / (life + 1)), before = Math.Min(3, (d.Age - 1) * 4 / (life + 1));
                if (stage != before) ctx.Write16(d.Sprite + 4, (ushort)(ctx.Read16(d.Sprite + 4) & ~0x3FF | (ctx.Read16(d.Sprite + SheetStart) & 0x3FF) + stage));
            }
            bool isMoving = (ctx.Read8(avatar + 2) & 0x7F) == 2;
            if (kind < 0 || !isMoving || p.Dots.Count >= MaxDots) return;
            var jitter = Jitter[kind][p.Emitted++ % 12];
            if (!jitter.On) return;
            if (!LoadTrail(ctx, p, kind)) return;
            uint player = sprites + ctx.Read8(avatar + spriteId) * SpriteSize;
            uint facing = _game.Functions.Call(ctx, "GetPlayerFacingDirection").AsUInt32();
            var (bx, by) = facing switch { 1 => (0, -Behind), 2 => (0, Behind), 3 => (Behind, 0), _ => (-Behind, 0) };
            if (isBath) (bx, by) = (bx * 5 / 3, by * 5 / 3);        // behind the tub, which is wider
            int spread = isBath && state.Trail == 0 ? 16 : 7;
            int x = (short)ctx.Read16(player + SpriteX) + (short)ctx.Read16(player + SpriteX2) + bx + jitter.Dx;
            int y = (short)ctx.Read16(player + SpriteX + 2) + (short)ctx.Read16(player + SpriteX2 + 2) + 12 + by - jitter.Dy % spread;
            uint id = _game.Functions.Call(ctx, "CreateSprite", p.TrailTemplate, (uint)(x + 4), (uint)(y + 4), 0xFF).AsUInt32();
            if (id >= 64) return;
            uint sprite = sprites + id * SpriteSize;
            ctx.Write8(sprite + SpriteInUse, (byte)(ctx.Read8(sprite + SpriteInUse) | OffsetEnabled)); // it stays where it was left as the screen moves
            p.Dots.Add(new Dot { Sprite = sprite, K = (p.Emitted - 1) % 12 });
        });
    }

    private static bool IsMine(GuestContext ctx, Player p, uint sprite) => (ctx.Read8(sprite + SpriteInUse) & 1) != 0 && ctx.Read32(sprite + SpriteTemplate) == p.TrailTemplate;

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
                _game.Symbols.Address("gDummySpriteAffineAnimTable"), _game.Symbols.Address("SpriteCallbackDummy") | 1, 0));
        }
        // The four stages are a sheet of tiles of the game's own, which nothing else can take
        if (p.LoadedTrail == kind && _game.Functions.Call(ctx, "GetSpriteTileStartByTag", TrailTag).AsUInt32() != 0xFFFF) return true;
        Write(p.TrailPalette, TrailArt.AsSpan(kind * TrailSize, 32));
        Write(p.TrailTiles, TrailArt.AsSpan(kind * TrailSize + 32, 4 * 32));
        _game.Functions.Call(ctx, "FreeSpriteTilesByTag", TrailTag);
        _game.Functions.Call(ctx, "LoadSpriteSheet", p.TrailSheet);     // its answer is 0 both for no room and for the first tile
        if (_game.Functions.Call(ctx, "GetSpriteTileStartByTag", TrailTag).AsUInt32() == 0xFFFF) return false;
        uint slot = _game.Functions.Call(ctx, "LoadSpritePalette", p.TrailSpritePalette).AsUInt32();
        if (slot == 0xFF) return false;
        _game.Functions.Call(ctx, "UpdateSpritePaletteWithWeather", slot, 0);
        p.LoadedTrail = kind;
        return true;
    }
}
