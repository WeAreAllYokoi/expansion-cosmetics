// aislop-ignore-file ai-slop/csharp-sync-over-async -- ctx.Result and call.Result are the hooked function's return value, not a Task
using ADMG101.ModApi.Guest;

namespace CharacterItems;

// Wings stick out beside the character, so the walking pictures are 32 pixels wide with them, as the bike's are without
public sealed partial class ItemsMod
{
    private const byte OriginalColor = 0xFF;                        // a butterfly's own colors, until the player picks one
    private const uint PictureSize = 64, NormalGraphics = 34208, GraphicsSize = 36, WalkFrames = 18;
    private const int MapView = FrameSize * FrameSize, WingsSize = 3 * MapView + (int)(PictureSize * PictureSize);

    private static readonly Item?[] Wings =
    [
        null, new("BAT", "bat-wings", HasColor: false), new("BUTTERFLY", "butterfly-wings"), new("CAPE", "cape"),
        new("JET PACK", "jet-pack", HasColor: false), new("DRAGONFLY", "dragonfly", HasColor: false),
    ];
    private const int Cape = 3;

    // For each kind of wings: facing down, left and up, then the big picture. 0 is nothing, and the rest are these colors.
    private static readonly byte[] WingsArt = Resource("wings.bin");
    private static readonly ushort[] WingsColors = [Rgb(0, 0, 0), Rgb(9, 5, 13), Rgb(16, 9, 21), Rgb(15, 8, 3), Rgb(26, 14, 4), Rgb(31, 26, 7), Rgb(19, 26, 31), 0, 0, 0, 0,
        Rgb(31, 31, 31), Rgb(23, 24, 28), Rgb(30, 6, 12), Rgb(17, 18, 21), Rgb(9, 9, 12), Rgb(28, 31, 31), Rgb(19, 26, 31), Rgb(8, 13, 21)];
    private static readonly int[] WingsShades = [-1, -1, -1, 2, 0, 1, 1, 0, 1, 2, 3, -1, -1, -1, -1, -1, -1, -1, -1]; // in the color the player picked

    private sealed partial class Player
    {
        public int EditWings;
        public byte EditWingsColor;
        public (int Wings, byte Color, int Costume, int Trail)? NewGameWings;               // chosen before the new game's save exists
        public uint Wide, WideInfo, WideImage;                      // the walking pictures, 32 pixels wide
        public bool IsOtherLook;                                    // drawing someone else, like a link battle's opponent
    }

    private void AddWings()
    {
        // A battle's opening draws both players' looks; only the player's own has their wings
        _game.Functions.Wrap("ADMG_ShowLookOnSprite", (ctx, next) =>
        {
            var p = Me;
            p.IsOtherLook = ctx.Argument(0) != SavedLook;
            try { next(); } finally { p.IsOtherLook = false; }
        });

        // The big picture: behind everything that's drawn already
        _game.Functions.Wrap("DrawHead", (ctx, next) =>
        {
            uint drawing = ctx.Argument(0), dest = ctx.Argument(1), size = ctx.Argument(2);
            next();
            if (Me.IsOtherLook) return;
            var (kind, color) = CurrentWings(Me);
            if (size == PictureSize && kind != 0) PaintWings(new Brush(ctx, drawing, color), dest, PictureSize, (kind - 1) * WingsSize + 3 * MapView, (0, 0), false);
        });

        _game.Functions.HookReturn("ADMG_GetPlayerCharacterGraphicsInfo", ctx =>
        {
            uint normal = _game.Symbols.Address("sPlayerGraphics") + NormalGraphics;
            var p = Me;
            if (ctx.Result != normal || p.Wide == 0 || (ReadState().Wings == 0 && ReadState().Costume == 0)) return;
            // The walking animations, with the bike's size
            var info = new byte[GraphicsSize];
            var bike = new byte[GraphicsSize];
            ctx.ReadBytes(normal, info);
            ctx.ReadBytes(normal + GraphicsSize, bike);
            bike.AsSpan(6, 6).CopyTo(info.AsSpan(6));               // size, width and height
            bike.AsSpan(16, 8).CopyTo(info.AsSpan(16));             // oam and subspriteTables
            BitConverter.GetBytes(p.WideImage).CopyTo(info, 28);
            Write(p.WideInfo, info);
            ctx.Result = p.WideInfo;
        });
    }

    private (int Kind, byte Color) CurrentWings(Player p) =>
        p.InGarage ? (0, (byte)0) : p.InBooth ? (p.EditWings, p.EditWingsColor) : p.NewGameWings is { } chosen ? (chosen.Wings, chosen.Color) : (ReadState().Wings, ReadState().WingsColor);

    private void ReserveWide(Player p)
    {
        if (p.Wide != 0) return;
        p.WideInfo = Store(new byte[GraphicsSize]);
        uint tiles = Store(new byte[WalkFrames * Frame]);
        p.WideImage = Store(Words(tiles, Frame | 1 << 16));         // relativeFrames
        p.Wide = tiles;
    }

    /// <summary>Paints wings on one of the map's poses, following the rider's or walker's body.</summary>
    private void PaintPoseWings(GuestContext ctx, uint drawing, uint frame, int pose, int kind, byte color)
    {
        uint at = _game.Symbols.Address("sPoses") + (uint)pose * PoseSize;
        byte direction = ctx.Read8(at);                             // 0 down, 1 left, 3 up
        int headX = (sbyte)ctx.Read8(at + 3), headY = (sbyte)ctx.Read8(at + 4);
        int view = direction == 0 ? 0 : direction == 1 ? 1 : 2, standing = direction == 0 ? 2 : direction == 1 ? 3 : 4;
        // From the side and from behind, the wings are in front of the character
        PaintWings(new Brush(ctx, drawing, color), frame, FrameSize, (kind - 1) * WingsSize + view * MapView, (headX, headY - standing), view != 0);
    }

    /// <param name="move">How far the wings move from where the art has them, to follow the head</param>
    private void PaintWings(Brush b, uint dest, uint size, int art, (int X, int Y) move, bool inFront)
    {
        var (ctx, color) = (b.Ctx, b.Color);
        var (moveX, moveY) = move;
        var pixels = new byte[size * size];
        ctx.ReadBytes(dest, pixels);
        if (art / WingsSize + 1 == Cape && color == OriginalColor) color = 0;
        uint cloth = _game.Symbols.Address("sClothColors");
        Span<byte> colors = stackalloc byte[WingsColors.Length];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int code = WingsArt[art + y * (int)size + x], toX = x + moveX, toY = y + moveY;
                if (code == 0 || toX < 0 || toY < 0 || toX >= size || toY >= size) continue;
                int at = toY * (int)size + toX, shade = WingsShades[code - 1];
                if (pixels[at] != 0 && !inFront) continue;
                if (colors[code - 1] == 0)
                    colors[code - 1] = Ink(b, color == OriginalColor || shade < 0 ? WingsColors[code - 1] : ctx.Read16(cloth + color * 32u + (uint)shade * 2));
                pixels[at] = colors[code - 1];
            }
        ctx.WriteBytes(dest, pixels);
    }
}
