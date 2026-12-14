// aislop-ignore-file ai-slop/csharp-sync-over-async -- ctx.Result and call.Result are the hooked function's return value, not a Task
using ADMG101.ModApi.Guest;

namespace CharacterItems;

// The vehicles are painted over the game's bike, before the game chooses the character's 15 colors
public sealed partial class ItemsMod
{
    private const uint VehicleCount = 12;                            // the first is the game's own bike
    private static readonly string[] VehicleNames = ["NORMAL", "SPORTBIKE", "CHOPPER", "TRIKE", "SCOOTER", "HOVERBIKE", "GO-KART", "BATHTUB", "UFO", "FLYING CARPET", "CARDBOARD BOX", "SLEIGH"];

    private const int FirstBehindFace = 3;                          // from the scooter on, the handlebars stay out of the face in a trick
    private const int FirstRidingPose = 18, FirstSideView = 2, FrameSize = 40, LegPixel = 29 * FrameSize + 20, ShoePixel = 32 * FrameSize + 19;

    // The riding poses: which way they face (0 down, 1 left, 2 up), and how far the Acro Bike's tricks lift the front and the rear
    private static readonly (int View, int Front, int Rear)[] Riding =
    [
        (0, 0, 0), (2, 0, 0), (1, 0, 0), (0, 0, 0), (0, 0, 0), (2, 0, 0), (2, 0, 0), (1, 0, 0), (1, 0, 0),
        (0, 1, 1), (0, 3, 3), (0, 0, 0), (0, 1, 1), (2, 1, 1), (2, 2, 2), (2, 1, 1), (2, 1, 1),
        (1, 2, 0), (1, 4, 0), (1, 0, 2), (1, 0, 4), (0, 3, 3), (0, 3, 3), (2, 2, 2), (2, 2, 2), (1, 4, 0), (1, 4, 0),
    ];

    // 32x32 pixels for each vehicle and view: 0 keeps what's there, 1 clears it, 9 and 10 are the rider's leg and shoe, 6 is the
    // body's color, and the rest are these colors
    private static readonly byte[] VehicleArt = Resource("vehicles.bin");
    private static readonly ushort[] VehicleColors = [Rgb(0, 0, 0), Rgb(22, 22, 26), Rgb(7, 7, 15), Rgb(29, 29, 31), 0, Rgb(15, 8, 8), Rgb(30, 23, 5)];

    private sealed partial class Player
    {
        public bool IsOriginalRider;                                // Brendan or May themselves, not a created character
        public int Pose = -1;                                       // the pose being drawn
        public byte Leg, Shoe;                                      // the rider's colors, from the first side view
        public (int Vehicle, byte Color, int Wings, byte WingsColor, int Costume, int Water, byte WaterColor) Drawn = (-1, 0, 0, 0, 0, 0, 0); // on the map character
        public uint DrawingLook;                                    // the look the game is drawing a character's sprites from
    }

    private static ushort Rgb(int r, int g, int b) => (ushort)(r | g << 5 | b << 10);

    /// <summary>What a vehicle or wings are painted with: the game's drawing, which gets their colors, and the color the player chose.</summary>
    private readonly record struct Brush(GuestContext Ctx, uint Drawing, byte Color);

    /// <summary>A pixel of one of the drawing's colors, added to it if it isn't there yet.</summary>
    private static byte Ink(Brush b, ushort color) => FindColor(b.Ctx, b.Drawing, color);

    /// <summary>The vehicle's body color: the chosen color as the game shows it.</summary>
    private ushort Body(Brush b) => (ushort)_game.Functions.Call(b.Ctx, "ADMG_GetCharacterColor", BagColor, b.Color).AsUInt32();

    private void AddVehicles()
    {
        uint infos = _game.Symbols.Address("gObjectEventGraphicsInfoPointers");
        uint[] bikes = [.. new[] { "BrendanMach", "BrendanAcro", "MayMach", "MayAcro" }.Select(b => _game.Symbols.Address($"gObjectEventGraphicsInfo_{b}Bike"))];
        uint[] surfing = [.. new[] { "Brendan", "May" }.Select(n => _game.Symbols.Address($"gObjectEventGraphicsInfo_{n}Surfing"))];
        uint[] underwater = [.. new[] { "Brendan", "May" }.Select(n => _game.Symbols.Address($"gObjectEventGraphicsInfo_{n}Underwater"))];
        _game.Functions.Wrap("ADMG_UpdateCharacterGraphics", (ctx, next) =>
        {
            var p = Me;
            var state = ReadState();
            var now = (state.Vehicle, state.Colors[state.Vehicle], state.Wings, state.WingsColor, state.Costume, state.Water, state.WaterColor);
            if (p.Drawn != now) ctx.Write8(ctx.Argument(0) + GraphicsIsDrawn, 0); // the game only looks for changes in its own choices
            p.Drawn = now;
            next();
        });
        _game.Functions.Wrap("ADMG_DrawCharacterSprites", (ctx, next) =>
        {
            var p = Me;
            p.IsOriginalRider = ctx.Read8(ctx.Argument(0) + IsOriginal) == 1;
            (p.Pose, p.DrawingLook) = (0, ctx.Argument(0));
            try { next(); } finally { (p.Pose, p.IsOriginalRider, p.DrawingLook) = (-1, false, 0); }
        });
        // The game doesn't draw the original Brendan and May like created characters, except on a vehicle here
        _game.Functions.Wrap("ADMG_GetPlayerCharacterGraphicsInfo", (ctx, next) =>
        {
            uint id = ctx.Argument(0);
            next();
            if (ctx.Result != 0 || ctx.Read8(SavedLook + IsOriginal) != 1) return;
            var state = ReadState();
            uint info = ctx.Read32(infos + id * 4);
            int bike = Array.IndexOf(bikes, info) - Gender * 2;
            // CHARACTER_GFX_MACH_BIKE is 1, then the Acro Bike, surfing and under water
            int graphics = bike is 0 or 1 && state.Vehicle != 0 ? bike + 1
                : info == surfing[Gender] && state.Water != 0 ? 3 : info == underwater[Gender] && state.Water == Submarine ? 4 : -1;
            if (graphics < 0) return;
            _game.Functions.Call(ctx, "ADMG_GetPlayerCharacterPalette"); // brings the pictures up to date
            ctx.Result = _game.Symbols.Address("sPlayerGraphics") + NormalGraphics + (uint)graphics * GraphicsSize;
        });
        _game.Functions.Wrap("CountFrame", (ctx, next) =>
        {
            var p = Me;
            if (p.Pose >= 0)
            {
                int pose = p.Pose++, riding = pose - (p.InGarage ? 0 : FirstRidingPose);
                var (vehicle, color) = p.InGarage ? (p.EditVehicle, p.EditColors[p.EditVehicle]) : p.InBooth ? (0, (byte)0) : (p.Drawn.Vehicle, p.Drawn.Color);
                if (p.IsOriginalRider) DrawOriginalRider(ctx, ctx.Argument(0), ctx.Argument(1), riding, vehicle > 0);
                var (wings, wingsColor) = CurrentWings(p);
                int costume = p.InGarage || p.IsOriginalRider ? 0 : CurrentCostume(p);
                bool isRiding = pose is >= FirstRidingPose and < FirstWatering;
                if (costume != 0 && !isRiding) PaintCostumeBack(ctx, ctx.Argument(0), ctx.Argument(1), pose, costume - 1);
                if (wings != 0 && !p.IsOriginalRider && (costume == 0 || isRiding)) PaintPoseWings(ctx, ctx.Argument(0), ctx.Argument(1), pose, wings, wingsColor);
                if (riding == 0 && !p.InGarage) p.Frames0 = ctx.Argument(1);
                if (p.InGarage && p.GarageWater) { }                    // the garage shows the water ride instead
                else if (vehicle is Hoverbike or Bathtub or >= Ufo && riding >= 0 && riding < Riding.Length) PaintMoving(ctx, ctx.Argument(0), ctx.Argument(1), riding, vehicle, color);
                else if (vehicle > 0 && riding >= 0 && riding < Riding.Length) Paint(ctx, ctx.Argument(0), ctx.Argument(1), riding, vehicle - 1, color);
                if (!p.InBooth) WaterPose(ctx, ctx.Argument(0), ctx.Argument(1), pose, p);
            }
            next();
        });
    }

    private static byte FindColor(GuestContext ctx, uint drawing, ushort color)
    {
        uint count = ctx.Read32(drawing + DrawingColorCount);
        if (count is 0 or > 126) throw new InvalidOperationException("The game's drawing isn't laid out as expected.");
        for (uint i = 1; i <= count; i++)
            if (ctx.Read16(drawing + DrawingColors + i * 2) == color) return (byte)i;
        ctx.Write16(drawing + DrawingColors + (count + 1) * 2, color);
        ctx.Write32(drawing + DrawingColorCount, count + 1);
        return (byte)(count + 1);
    }

    /// <summary>Replaces a pose with Brendan's or May's own picture on the Acro Bike, or with nothing when they aren't riding.</summary>
    private void DrawOriginalRider(GuestContext ctx, uint drawing, uint frame, int riding, bool onVehicle)
    {
        string name = Gender == 0 ? "Brendan" : "May";
        var pixels = new byte[FrameSize * FrameSize];
        byte Color(uint color) => FindColor(ctx, drawing, ctx.Read16(_game.Symbols.Address($"gObjectEventPal_{name}") + color * 2));
        if (riding >= 0 && riding < Riding.Length)
        {
            uint tiles = _game.Symbols.Address($"gObjectEventPic_{name}AcroBike") + (uint)riding * Frame;
            for (uint y = 0; y < 32; y++)
                for (uint x = 0; x < 32; x++)
                {
                    int pair = ctx.Read8(tiles + (y / 8 * 4 + x / 8) * 32 + y % 8 * 4 + x % 8 / 2), color = x % 2 == 0 ? pair & 15 : pair >> 4;
                    if (color != 0) pixels[(y + 4) * FrameSize + x + 4] = Color((uint)color);
                }

            // Brendan's clothes are all black from the side, like most of a vehicle
            if (onVehicle && Gender == 0 && Riding[riding].View == 1)
            {
                byte black = Color(15), jacket = Color(5);
                var before = pixels.ToArray();
                for (int y = 24; y < 33; y++)
                    for (int x = 14; x < 28; x++)
                    {
                        int at = y * FrameSize + x;
                        byte[] around = [before[at - FrameSize], before[at + FrameSize], before[at - 1], before[at + 1]];
                        if (before[at] == black && !around.Contains((byte)0) && around.Count(c => c == black) >= 3) pixels[at] = jacket;
                    }
                (pixels[LegPixel], pixels[ShoePixel]) = (Color(6), Color(13));
            }
        }
        ctx.WriteBytes(frame, pixels);
    }

    private void Paint(GuestContext ctx, uint drawing, uint frame, int riding, int vehicle, byte color)
    {
        var (view, front, rear) = Riding[riding];
        var pixels = new byte[FrameSize * FrameSize];
        ctx.ReadBytes(frame, pixels);
        var p = Me;
        if (riding == FirstSideView) (p.Leg, p.Shoe) = (pixels[LegPixel], pixels[ShoePixel]);
        PaintArt(new Brush(ctx, drawing, color), pixels, vehicle, view, (front, rear));
        ctx.WriteBytes(frame, pixels);
    }

    /// <param name="lift">How far the Acro Bike's trick lifts the front and the rear</param>
    private void PaintArt(Brush b, byte[] pixels, int vehicle, int view, (int Front, int Rear) lift)
    {
        var p = Me;
        var (front, rear) = lift;
        ushort body = Body(b);
        byte[] before = [.. pixels];
        for (int x = 0; x < 32; x++)
        {
            int toRear = Math.Clamp(x + 4 - 13, 0, 12), up = front == rear ? front : (front * (12 - toRear) + rear * toRear + 6) / 12;
            for (int y = 0; y < 32; y++)
            {
                int code = VehicleArt[(vehicle * 3 + view) * 1024 + y * 32 + x], at = (y + 4 - up) * FrameSize + x + 4;
                if (code == 0 || at < 0) continue;
                if (vehicle >= FirstBehindFace && front != rear && y < 24 && (code == 1 || before[(y + 4 - front) * FrameSize + x + 4] != 0)) continue; // the handlebars, in a trick
                pixels[at] = code switch { 1 => 0, 9 => p.Leg, 10 => p.Shoe, 6 => Ink(b, body), 11 or 12 or 13 => Ink(b, ClothShade(b.Ctx, b.Color, code - 10)), _ => Ink(b, VehicleColors[code - 2]) };
            }
            for (int y = 36 - up; y < FrameSize; y++) pixels[y * FrameSize + x + 4] = 0; // what the lifted bike leaves behind
        }
    }
}
