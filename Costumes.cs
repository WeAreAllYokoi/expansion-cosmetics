using ADMG101.ModApi.Guest;

namespace CharacterItems;

// Costumes show only on the map. The hood is put on like a hat, and the body is painted over the character's before the head goes
// on, in every pose but riding. The big picture keeps the player's own clothes.
public sealed partial class ItemsMod
{
    private static readonly Item[] Costumes =
    [
        new("SHARK", "shark", HidesFrontHair: true, HasColor: false), new("DINOSAUR", "dinosaur", HidesFrontHair: true, HasColor: false),
        new("NINJA", "ninja", HidesFrontHair: true, HasColor: false), new("ASTRONAUT", "astronaut", HidesFrontHair: true, HasColor: false),
        new("DIVER", "diver", HidesFrontHair: true, HasColor: false),
        new("SANTA", "santa", HidesFrontHair: true, HasColor: false, Month: 12), new("SNOWMAN", "snowman", HidesFrontHair: true, HasColor: false, Month: 12),
        new("PUMPKIN", "pumpkin", HidesFrontHair: true, HasColor: false, Month: 10),
    ];
    private static int OfferedCostumes => Costumes.Length;

    private const int Hood = 32 + 104 * 32 / 2 + 104 * 24 / 2, BodyColors = 32, BodyViews = 15, Cell = FrameSize * FrameSize;
    private const int CostumeSize = Hood + BodyColors * 2 + 4 + BodyViews * Cell;
    // struct Pose, admg_character_draw.c: direction, column, head, headX, headY and prop. The build's table has each pose
    // 16 bytes apart (74 poses, 1184 bytes), with the bend at 8 and padding at 6-7 and 14-15
    private const uint DrawingFrames = 2152, DrawingParts = 4, PartSize24 = 24, PropsPart = 11, PoseSize = 16;
    private const int FirstWatering = 45, FirstFishing = 54, FirstDiving = 71;
    private static readonly byte[] CostumeArt = Resource("costumes.bin");

    private sealed partial class Player
    {
        public bool IsPicture;                                      // drawing the big picture, which shows no costume
        public Item? Hood;                                          // the costume's hood, while the head is loaded
    }

    private static ReadOnlySpan<byte> Body(int costume) => CostumeArt.AsSpan(costume * CostumeSize + Hood);
    private static ushort BodyColor(int costume, int code) => BitConverter.ToUInt16(Body(costume)[((code - 1) * 2)..]);

    private int CurrentCostume(Player p) =>
        p.InBooth ? p.EditCostume : p.NewGameWings is { } chosen ? chosen.Costume : ReadState().Costume;

    private void AddCostumes()
    {
        _game.Functions.Wrap("ADMG_DrawCharacterPicture", (_, next) =>
        {
            var p = Me;
            p.IsPicture = true;
            try { next(); } finally { p.IsPicture = false; }
        });
        // The body goes on before the head
        _game.Functions.Wrap("DrawHead", (ctx, next) =>
        {
            var p = Me;
            uint drawing = ctx.Argument(0), dest = ctx.Argument(1);
            int costume = CurrentCostume(p);
            if (ctx.Argument(2) == FrameSize && costume != 0 && !p.InGarage && !p.IsPicture && !p.IsOriginalRider)
                PaintSuit(ctx, drawing, dest, costume - 1, (int)ctx.Argument(4), (int)ctx.Argument(5));
            next();
        });
    }

    private (int Direction, int Column, int HeadX, int HeadY, int Prop) Pose(GuestContext ctx, int pose)
    {
        uint at = _game.Symbols.Address("sPoses") + (uint)pose * PoseSize;
        return (ctx.Read8(at), ctx.Read8(at + 1), (sbyte)ctx.Read8(at + 3), (sbyte)ctx.Read8(at + 4), ctx.Read8(at + 5));
    }

    private void DrawProp(GuestContext ctx, uint drawing, uint dest, int prop, int first, int last)
    {
        if (prop >= first && prop <= last)
            _game.Functions.CallUnvalidated(ctx, "DrawPart", dest, FrameSize, drawing + DrawingParts + PropsPart * PartSize24, 0, (uint)(prop - 1) * FrameSize, 0, FrameSize, FrameSize, 0, 0);
    }

    /// <summary>The costume's body, over the character's in one of the map's poses.</summary>
    private void PaintSuit(GuestContext ctx, uint drawing, uint dest, int costume, int x, int y)
    {
        int pose = (int)((dest - drawing - DrawingFrames) / Cell);
        if (pose is >= FirstRidingPose and < FirstWatering) return;  // on a vehicle only the hood shows
        var (direction, column, _, _, prop) = Pose(ctx, pose);
        var body = Body(costume);
        bool isSolid = body[BodyColors * 2] != 0, hasArms = pose is >= FirstFishing and < FirstDiving;
        int step = column == 13 ? 3 : column is 0 or 3 ? 1 : column is 2 or 5 ? 2 : 0;
        int view = direction == 0 ? 0 : direction == 1 ? 1 : 2, dx = x - 10, dy = y - 10 - (direction == 0 ? 2 : direction == 3 ? 4 : 3);

        var colors = new ushort[128];
        for (int i = 0; i < colors.Length; i++) colors[i] = ctx.Read16(drawing + DrawingColors + (uint)i * 2);
        var pixels = new byte[Cell];
        ctx.ReadBytes(dest, pixels);
        var found = new Dictionary<ushort, byte>();
        byte Find(ushort color) => found.TryGetValue(color, out byte at) ? at : found[color] = FindColor(ctx, drawing, color);

        // A fishing rod is blue, and stays in front of the costume
        var rod = new bool[Cell];
        if (hasArms)
            for (int i = 0; i < Cell; i++)
            {
                ushort c = colors[pixels[i]];
                if (pixels[i] == 0 || (c >> 10 & 31) <= (c & 31) + 5) continue;
                for (int a = -1; a < 2; a++)
                    for (int e = -1; e < 2; e++)
                    {
                        int j = i + a * FrameSize + e;
                        if (j >= 0 && j < Cell && pixels[j] != 0 && (colors[pixels[j]] == 0 || j == i)) rod[j] = true;
                    }
            }
        if (!hasArms && isSolid)
        {
            ctx.WriteBytes(dest, new byte[Cell]);
            DrawProp(ctx, drawing, dest, prop, 10, 13);             // the wheel and what's surfed on
            ctx.ReadBytes(dest, pixels);
        }
        else
            for (int i = 0; i < Cell; i++)
            {
                if (pixels[i] == 0 || rod[i]) continue;
                ushort c = colors[pixels[i]];
                int light = (c & 31) * 3 + (c >> 5 & 31) * 5 + (c >> 10 & 31) * 2;
                if (light > 90) pixels[i] = Find(BodyColor(costume, body[BodyColors * 2 + 1 + (light > 190 ? 0 : light > 130 ? 1 : 2)] + 1));
            }
        var art = body.Slice(BodyColors * 2 + 4 + (view * 4 + step) * Cell, Cell);
        for (int i = 0; i < Cell; i++)
        {
            int toX = i % FrameSize + dx, toY = i / FrameSize + dy;
            if (art[i] != 0 && toX is >= 0 and < FrameSize && toY is >= 0 and < FrameSize && !rod[toY * FrameSize + toX])
                pixels[toY * FrameSize + toX] = Find(BodyColor(costume, art[i]));
        }
        ctx.WriteBytes(dest, pixels);
        DrawProp(ctx, drawing, dest, prop, 1, 6);                   // a watering can stays in front
    }

    /// <summary>What the costume has on its back, which follows the head like wings.</summary>
    private void PaintCostumeBack(GuestContext ctx, uint drawing, uint frame, int pose, int costume)
    {
        var (direction, _, headX, headY, _) = Pose(ctx, pose);
        int view = direction == 0 ? 0 : direction == 1 ? 1 : 2, move = (headY - (direction == 0 ? 2 : direction == 3 ? 4 : 3)) * FrameSize + headX;
        var art = Body(costume).Slice(BodyColors * 2 + 4 + (12 + view) * Cell, Cell);
        var pixels = new byte[Cell];
        ctx.ReadBytes(frame, pixels);
        for (int i = 0; i < Cell; i++)
        {
            int to = i + move;
            if (art[i] == 0 || to < 0 || to >= Cell || (view == 0 && pixels[to] != 0)) continue; // behind the body from the front
            pixels[to] = FindColor(ctx, drawing, BodyColor(costume, art[i]));
        }
        ctx.WriteBytes(frame, pixels);
    }
}
