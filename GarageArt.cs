using ADMG101.ModApi.Guest;

namespace CharacterItems;

// The garage's pictures are made in the player's own game, so the mod carries none of the game's art. garage.bin holds only what
// was drawn for the mod, and where the game's pixels go: Littleroot's house for the garage on the map, the booth's background for its
// screen. The colors are then brought down to 15, as the art was when it was approved.
public sealed partial class ItemsMod
{
    private const ushort Clear = 0xFFFF, FromGame = 0x8000;
    private const int GarageWidth = 32, GarageHeight = 54, HouseLeft = 28, HouseTop = 60, HouseWidth = 88, HouseHeight = 86;
    private const int ScreenWidth = 104, ScreenHeight = 112, MetatileTiles = 8, PrimaryCount = 512, PrimaryPalettes = 6;
    // struct Tileset, MapLayout and ObjectEventGraphicsInfo in build 44, which the SDK doesn't describe
    private const uint TilesetTiles = 4, TilesetPalettes = 8, TilesetMetatiles = 12, LayoutBlocks = 12, InfoPaletteTag = 2, InfoImages = 0x1C;
    private static readonly ushort[] GarageArt = ToWords(Resource("garage.bin"));

    private sealed partial class Player
    {
        public bool HasGarageObject;                                // the garage on the map has its pictures
    }

    /// <summary>In tests: compares a picture the game made with the art it was approved as, when CHARACTER_ITEMS_GARAGE names that file.</summary>
    [System.Diagnostics.Conditional("CHARACTER_ITEMS_TEST")]
    private void CheckGarage(string name, byte[] made, int offset)
    {
        if (Environment.GetEnvironmentVariable("CHARACTER_ITEMS_TEST") is null || Environment.GetEnvironmentVariable("CHARACTER_ITEMS_GARAGE") is not { } file) return;
        byte[] approved = File.ReadAllBytes(file).AsSpan(offset, made.Length).ToArray();
        _mod.Log.Info($"{name}: {(approved.SequenceEqual(made) ? "the same as approved" : $"{made.Zip(approved).Count(z => z.First != z.Second)} bytes differ")}");
    }

    private static ushort[] ToWords(byte[] bytes)
    {
        var words = new ushort[bytes.Length / 2];
        Buffer.BlockCopy(bytes, 0, words, 0, bytes.Length);
        return words;
    }

    /// <summary>Fills in the garage's map pictures and colors, which the mod adds empty, from the house beside it.</summary>
    private void MakeGarageObject(GuestContext ctx, uint graphicsId)
    {
        var p = Me;
        if (p.HasGarageObject) return;
        var (tiles, palette) = MakeGarageObjectTiles(ctx);
        CheckGarage("map garage", [.. tiles, .. palette], 0);
        uint info = _game.Functions.Call(ctx, "GetObjectEventGraphicsInfo", graphicsId).AsUInt32();
        uint pictures = ctx.Read32(ctx.Read32(info + InfoImages));
        Write(pictures, tiles);
        uint spritePalette = _game.Functions.CallUnvalidated(ctx, "FindObjectEventPaletteByTag", ctx.Read16(info + InfoPaletteTag)).AsUInt32();
        Write(ctx.Read32(spritePalette), palette);
        p.HasGarageObject = true;
        RecordMade(ctx, pictures, tiles.Length, GarageObjectMade);
    }

    /// <summary>The garage's map pictures and colors: Littleroot's house, with the garage's door and windows painted over it.</summary>
    private (byte[] Tiles, byte[] Palette) MakeGarageObjectTiles(GuestContext ctx)
    {
        int[] house = RenderHouse(ctx);
        var pixels = new int[64 * 64];
        Array.Fill(pixels, -1);
        for (int y = 0; y < GarageHeight; y++)
            for (int x = 0; x < GarageWidth; x++)
            {
                ushort v = GarageArt[y * GarageWidth + x];
                if (v == Clear) continue;
                int rgb = v >= FromGame ? house[v - FromGame] : v;
                if (v >= FromGame && y < 2 && Eight(rgb >> 5 & 31) > Eight(rgb & 31) + 40) continue; // the roof's outline corners are grass in the town
                pixels[(10 + y) * 64 + 8 + x] = rgb;
            }
        return Reduce(pixels, 64, 64);
    }

    /// <summary>The garage's screen: the booth's background with the inside of the garage drawn over it.</summary>
    private void MakeGarageScreen(GuestContext ctx, Player p)
    {
        var (tiles, palette) = MakeGarageScreenTiles(ctx);
        CheckGarage("garage screen", [.. tiles, .. palette], 64 * 64 / 2 + 32);
        Write(p.GarageTiles, tiles);
        Write(p.GaragePalette, palette);
        RecordMade(ctx, p.GarageTiles, tiles.Length, GarageScreenMade);
    }

    /// <summary>The garage's screen pictures and colors, over the booth's own background.</summary>
    private (byte[] Tiles, byte[] Palette) MakeGarageScreenTiles(GuestContext ctx)
    {
        uint booth = Guest.Machine.NativeMemory.Allocate(ScreenWidth * ScreenHeight / 2, "character-items"), colors = _game.Symbols.Address("sBackgroundPal");
        try
        {
            _game.Functions.Call(ctx, "DecompressDataWithHeaderWram", _game.Symbols.Address("sBackgroundGfx"), booth);
            var pixels = new int[ScreenWidth * ScreenHeight];
            for (int y = 0; y < ScreenHeight; y++)
                for (int x = 0; x < ScreenWidth; x++)
                {
                    ushort v = GarageArt[GarageWidth * GarageHeight + y * ScreenWidth + x];
                    pixels[y * ScreenWidth + x] = v != FromGame ? v : ctx.Read16(colors + 2u * (uint)Nibble(ctx, booth, (y / 8 * (ScreenWidth / 8) + x / 8) * 32, x % 8, y % 8));
                }
            return Reduce(pixels, ScreenWidth, ScreenHeight);
        }
        finally { Guest.Machine.NativeMemory.Free(booth); }
    }

    /// <summary>Littleroot Town from (28, 60), 88x86, as 15-bit colors: the house the garage stands beside.</summary>
    private int[] RenderHouse(GuestContext ctx)
    {
        if (!_game.Maps.TryFind(Town, out var town)) throw new InvalidOperationException($"{Town} wasn't found.");
        uint primary = town.PrimaryTileset, secondary = town.SecondaryTileset, blocks = ctx.Read32(town.LayoutAddress + LayoutBlocks);
        var buffers = new List<uint>();
        try
        {
            uint Tiles(uint tileset)
            {
                if ((ctx.Read8(tileset) & 1) == 0) return ctx.Read32(tileset + TilesetTiles);
                uint buffer = Guest.Machine.NativeMemory.Allocate(PrimaryCount * 32, "character-items"); // room for the most tiles a tileset has
                buffers.Add(buffer);
                _game.Functions.Call(ctx, "DecompressDataWithHeaderWram", ctx.Read32(tileset + TilesetTiles), buffer);
                return buffer;
            }
            uint[] tiles = [Tiles(primary), Tiles(secondary)];
            ushort background = ctx.Read16(ctx.Read32(primary + TilesetPalettes));
            var house = new int[HouseWidth * HouseHeight];
            for (int y = 0; y < HouseHeight; y++)
                for (int x = 0; x < HouseWidth; x++)
                {
                    int tx = HouseLeft + x, ty = HouseTop + y;
                    int metatile = ctx.Read16(blocks + (uint)((ty / 16 * town.Width + tx / 16) * 2)) & 1023;
                    bool isPrimary = metatile < PrimaryCount;
                    uint entries = ctx.Read32((isPrimary ? primary : secondary) + TilesetMetatiles) + (uint)((isPrimary ? metatile : metatile - PrimaryCount) * MetatileTiles * 2);
                    int color = background, lx = tx % 16, ly = ty % 16;
                    for (int q = 0; q < MetatileTiles; q++)                // the bottom layer, then the top
                    {
                        int qx = q % 4 % 2 * 8, qy = q % 4 / 2 * 8;
                        if (lx < qx || lx >= qx + 8 || ly < qy || ly >= qy + 8) continue;
                        int entry = ctx.Read16(entries + (uint)q * 2), tile = entry & 1023, pal = entry >> 12;
                        int px = (entry & 0x400) != 0 ? 7 - (lx - qx) : lx - qx, py = (entry & 0x800) != 0 ? 7 - (ly - qy) : ly - qy;
                        uint source = tile < PrimaryCount ? tiles[0] : tiles[1];
                        int v = Nibble(ctx, source, (tile % PrimaryCount) * 32, px, py);
                        if (v != 0) color = ctx.Read16(ctx.Read32((pal < PrimaryPalettes ? primary : secondary) + TilesetPalettes) + (uint)(pal * 32 + v * 2));
                    }
                    house[y * HouseWidth + x] = color;
                }
            return house;
        }
        finally
        {
            foreach (uint buffer in buffers) Guest.Machine.NativeMemory.Free(buffer);
        }
    }

    private static int Nibble(GuestContext ctx, uint tiles, int tileOffset, int x, int y)
    {
        int pair = ctx.Read8(tiles + (uint)(tileOffset + y * 4 + x / 2));
        return x % 2 == 0 ? pair & 15 : pair >> 4;
    }

    /// <summary>A 5-bit channel as the decomp's palette files give it in 8 bits.</summary>
    private static int Eight(int channel) => channel * 255 / 31;

    /// <summary>
    /// Brings a picture's colors down to 15 the way its art was made: the least-used color goes into its nearest, until 15 are left.
    /// Returns 4-bit tiles and 16 colors, the first clear. -1 is a clear pixel.
    /// </summary>
    private static (byte[] Tiles, byte[] Palette) Reduce(int[] pixels, int width, int height)
    {
        var order = new List<int>();
        var count = new Dictionary<int, long>();
        foreach (int c in pixels)
        {
            if (c < 0) continue;
            if (!count.TryAdd(c, 1)) count[c]++;
            else order.Add(c);
        }
        static long Distance(int a, int b)
        {
            long d = 0;
            for (int s = 0, i = 0; s <= 10; s += 5, i++) { long k = (a >> s & 31) * 8 - (b >> s & 31) * 8; d += new[] { 2, 4, 3 }[i] * k * k; }
            return d;
        }
        var into = new Dictionary<int, int>();
        while (order.Count > 15)
        {
            (int g, int i) best = (0, 0);
            long least = long.MaxValue;
            foreach (int g in order)
                foreach (int i in order)
                {
                    if (i == g || count[i] < count[g]) continue;
                    long d = Distance(g, i), key = d * d * count[g];
                    if (key < least) (least, best) = (key, (g, i));
                }
            count[best.i] += count[best.g];
            count.Remove(best.g);
            order.Remove(best.g);
            into[best.g] = best.i;
        }
        var palette = order.OrderBy(c => c).ToList();
        int Index(int c)
        {
            if (c < 0) return 0;
            while (into.TryGetValue(c, out int next)) c = next;
            return palette.IndexOf(c) + 1;
        }
        var tiles = new List<byte>();
        for (int ty = 0; ty < height; ty += 8)
            for (int tx = 0; tx < width; tx += 8)
                for (int y = 0; y < 8; y++)
                    for (int x = 0; x < 8; x += 2)
                        tiles.Add((byte)(Index(pixels[(ty + y) * width + tx + x]) | Index(pixels[(ty + y) * width + tx + x + 1]) << 4));
        return ([.. tiles], [0, 0, .. palette.SelectMany(c => BitConverter.GetBytes((ushort)c)), .. new byte[30 - palette.Count * 2]]);
    }
}
