using ADMG101.ModApi.Guest;

namespace CharacterItems;

// The hover bike and the bathtub, which move by themselves. Pictures the game has no place for are kept here, and shown by the clock.
public sealed partial class ItemsMod
{
    private const int Hoverbike = 5, Bathtub = 7, BikeFrames = 27, Views = 3, View = 32, Edge = 4; // a 32x32 picture starts 4 pixels into a 40x40 one
    private const int HoverTicks = 16, WaveTicks = 13, CurtainTicks = 4;              // 260 and 220 milliseconds
    private const uint HopAnims = 20, MachBike = 2, BikeFlags = 6;

    private static readonly ushort Jet = Rgb(12, 26, 31), Duck = Rgb(31, 26, 7), Beak = Rgb(29, 16, 4);

    // Under the hover bike, from the side and then from the front or behind
    private static readonly (int From, int To)[] SideJets = [(6, 9), (21, 24)], FrontJets = [(9, 10), (14, 17), (21, 22)];

    private static readonly string[] ShowerHead = ["KKKKKK.", "KSSSSSK", ".KNNNK."];
    private static readonly string[] DuckArt = ["..KKK..", ".KYYYK.", "OOYKYK.", ".YYYKK.", "KYYYYYK", "KYYYYK.", ".KKKK.."];

    private sealed partial class Player
    {
        public readonly byte[][] Riders = new byte[RidingPoses][];  // the normal riding poses, before a vehicle is painted on them
        public readonly List<byte[]> Extra = [];                    // more pictures of the vehicle
        public uint ExtraFrame, ExtraTiles, ExtraImage, Frames0;    // the mod's own memory, and the game's pictures while it draws
        public uint DrawingNow;                                     // the drawing that a picture is being painted for
        public byte Color;                                          // the vehicle's color, while it's painted
        public int Clock, ShownExtra = -1, MachCurtain, Ticks, TrickClock, ExtraCount;  // the extra picture on the map character now; frames on the map
    }

    private void AddRides()
    {
        uint avatar = _game.Symbols.Address("gPlayerAvatar"), sprites = _game.Symbols.Address("gSprites");
        uint spriteId = (uint)_game.Layout.Struct("PlayerAvatar")["spriteId"].Offset, running = 2; // runningState, a bit field
        uint held = _main + (uint)_game.Layout.Struct("Main")["heldKeys"].Offset;
        _game.Functions.HookReturn("CB2_Overworld", ctx =>
        {
            var p = Me;
            if (++p.Ticks % 3600 == 0) RememberHoliday();          // every minute or so
            SurfTick(ctx, p, avatar, sprites);
            if (p.Drawn.Vehicle is not (Hoverbike or Bathtub or >= Ufo) || (ctx.Read8(avatar) & BikeFlags) == 0 || p.ExtraTiles == 0) { p.ShownExtra = -1; return; }
            uint sprite = sprites + ctx.Read8(avatar + spriteId) * _sprite.Size;
            if ((ctx.Read8(sprite + _sprite.AnimBeginning.At) & _sprite.AnimBeginning.Mask) != 0) return;
            uint anim = ctx.Read8(sprite + _sprite.AnimNum), commands = ctx.Read32(ctx.Read32(sprite + _sprite.Anims) + anim * 4);
            uint image = ctx.Read16(commands + ctx.Read8(sprite + _sprite.AnimCmd) * 4u);
            uint shown = image;
            // Each of the Acro Bike's hops starts the trick's pictures again, and the curtain is open by then
            if (p.Drawn.Vehicle == Bathtub && anim is >= HopAnims and < HopAnims + 4 && p.Clock > 0 && IsHalfOpen((int)image)) image++;
            int forced = -1;                                        // one of the game's own pictures, in the place of the one it shows
            if (p.Drawn.Vehicle == Bathtub && (ctx.Read8(avatar) & MachBike) != 0 && image < Views * 3)
            {
                bool isHolding = (ctx.Read16(held) & 2) != 0 && (ctx.Read8(avatar + running) & 0x7F) == 0;
                p.MachCurtain = isHolding ? p.MachCurtain + 1 : p.MachCurtain > CurtainTicks ? CurtainTicks : Math.Max(0, p.MachCurtain - 1);
                int view = Riding[image].View;
                if (p.MachCurtain > 0) (image, forced) = ((uint)(OpenPictures[view] - (p.MachCurtain > CurtainTicks ? 0 : 1)), 0);
            }
            else p.MachCurtain = 0;
            if (p.Drawn.Vehicle >= Ufo)
            {
                bool isRunning = (ctx.Read8(avatar + running) & 0x7F) != 0;
                p.Clock++;
                p.TrickClock = image >= RidingPoses ? p.TrickClock + 1 : 0;
                int wild = WildPicture(p.Drawn.Vehicle, (int)image, isRunning, p.Clock, p.TrickClock);
                _game.Functions.Call(ctx, "RequestSpriteFrameImageCopy", (uint)wild, ctx.Read16(sprite + 4) & 0x3FFu, p.ExtraImage, 0);
                p.ShownExtra = wild;
                return;
            }
            bool isMoving = p.Drawn.Vehicle == Hoverbike ? image < Views && (ctx.Read8(avatar + running) & 0x7F) == 0 : IsOpen((int)image);
            p.Clock = isMoving ? p.Clock + 1 : 0;
            int extra = !isMoving ? -1
                : p.Drawn.Vehicle == Hoverbike ? (int)image + p.Clock / HoverTicks % 2 * Views
                : p.Clock / WaveTicks % 2 == 1 ? Riding[image].View : -1;
            bool isChanged = image != shown;
            uint tile = ctx.Read16(sprite + 4) & 0x3FFu;
            if (extra >= 0) _game.Functions.Call(ctx, "RequestSpriteFrameImageCopy", (uint)extra, tile, p.ExtraImage, 0);
            else if (p.ShownExtra != -1 || isChanged || forced >= 0) _game.Functions.Call(ctx, "RequestSpriteFrameImageCopy", image, tile, ctx.Read32(sprite + _sprite.Images), 0);
            p.ShownExtra = extra >= 0 ? extra : forced >= 0 ? -2 : -1;
        });
    }

    // The bathtub's curtain is open in the Acro Bike's tricks, and half open in the first picture of each
    private static bool IsHalfOpen(int riding) => riding is 9 or 11 or 13 or 15 or 17 or 19;
    private static readonly int[] OpenPictures = [10, 18, 14];      // open, by view; the picture before each is half open

    private static bool IsOpen(int riding) => riding > 9 && !IsHalfOpen(riding);

    /// <summary>Paints a vehicle that moves by itself on one of the riding poses. After the last one, it makes the extra pictures.</summary>
    private void PaintMoving(GuestContext ctx, uint drawing, uint frame, int riding, int vehicle, byte color)
    {
        var p = Me;
        (p.DrawingNow, p.Color) = (drawing, color);
        var pixels = new byte[FrameSize * FrameSize];
        ctx.ReadBytes(frame, pixels);
        if (riding == FirstSideView) (p.Leg, p.Shoe) = (pixels[LegPixel], pixels[ShoePixel]);
        if (riding < RidingPoses) p.Riders[riding] = [.. pixels];
        if (riding == 0) p.Extra.Clear();
        var (view, front, rear) = Riding[riding];
        var brush = new Brush(ctx, drawing, color);
        byte[] Rider(int of) => [.. p.Riders[of == 0 ? 0 : of == 1 ? 2 : 1]];

        if (vehicle >= Ufo)
        {
            // Until the clock's pictures take over, the game's show their first
            bool isTrick = riding >= RidingPoses;
            int standing = new[] { 0, 2, 1 }[view];
            pixels = isTrick ? PaintWild(brush, vehicle, standing, vehicle == Box ? 2 : 0, true)
                : PaintWild(brush, vehicle, vehicle == Box ? standing : riding, 0, false);
        }
        else if (vehicle == Hoverbike) PaintHoverbike(brush, pixels, view, (front, rear), riding < Views ? 2 : riding is 10 or 14 or 18 ? 4 : 3, 1);
        else
        {
            if (riding >= BikeFrames / 3) pixels = Rider(view);     // the tricks' poses lean back
            PaintBathtub(brush, pixels, view, IsOpen(riding) ? 2 : IsHalfOpen(riding) ? 1 : 0, riding < Views ? 1 : 0, 0);
        }
        ctx.WriteBytes(frame, pixels);
        if (p.InGarage || riding != BikeFrames - 1) return;

        ReserveExtra(p);
        if (vehicle >= Ufo)
        {
            foreach (byte[] extra in WildPictures(brush, vehicle)) CountExtra(ctx, drawing, p, extra);
            return;
        }
        for (int i = 0; i < (vehicle == Hoverbike ? 2 * Views : Views); i++)
        {
            // The hover bike's are by riding pose, low and then high. The bathtub's are by view, with the duck to the other side.
            byte[] extra = vehicle == Hoverbike ? [.. p.Riders[i % Views]] : Rider(i);
            if (vehicle == Hoverbike) PaintHoverbike(brush, extra, Riding[i % Views].View, (0, 0), 2 + i / Views, i / Views);
            else PaintBathtub(brush, extra, i, 2, 0, 1);
            CountExtra(ctx, drawing, p, extra);
        }
    }

    private void CountExtra(GuestContext ctx, uint drawing, Player p, byte[] extra)
    {
        p.Extra.Add(extra);
        Write(p.ExtraFrame, extra);
        int pose = p.Pose;
        p.Pose = -1;
        try { _game.Functions.CallUnvalidated(ctx, "CountFrame", drawing, p.ExtraFrame); } finally { p.Pose = pose; } // so that its colors are kept
    }

    private const int MaxExtra = RidingPoses * 4 + Views * TrickPictures;

    private static void ReserveExtra(Player p)
    {
        if (p.ExtraTiles != 0) return;
        uint tiles = Store(new byte[MaxExtra * Frame]);
        p.ExtraImage = Store(Words(tiles, Frame | 1 << 16));        // relativeFrames
        p.ExtraFrame = Store(new byte[FrameSize * FrameSize]);
        p.ExtraTiles = tiles;
    }

    /// <summary>Turns the extra pictures into tiles, in the place of the bike's, which are done by now.</summary>
    private void WriteExtra(GuestContext ctx, Player p, uint drawing)
    {
        // Taken off the list first, because 27 at a time looks like the game's own bike to the hook on WriteFrames
        var extra = p.Extra.ToList();
        p.Extra.Clear();
        for (int first = 0; first < extra.Count; first += BikeFrames)
        {
            int count = Math.Min(BikeFrames, extra.Count - first);
            for (int i = 0; i < count; i++) ctx.WriteBytes(p.Frames0 + (uint)(i * FrameSize * FrameSize), extra[first + i]);
            _game.Functions.CallUnvalidated(ctx, "WriteFrames", drawing, p.ExtraTiles + (uint)first * Frame, FirstRidingPose, (uint)count, View, Edge);
        }
        p.ExtraCount = extra.Count;
        if (extra.Count != 0) RecordPicture(ctx, ExtraMade, p.DrawingLook, p.ExtraTiles, extra.Count * (int)Frame);
    }

    /// <param name="tilt">How far the Acro Bike's trick lifts the front and the rear</param>
    /// <param name="lift">How far the whole bike floats up</param>
    private void PaintHoverbike(Brush b, byte[] pixels, int view, (int Front, int Rear) tilt, int glow, int lift)
    {
        var (front, rear) = tilt;
        PaintArt(b, pixels, Hoverbike - 1, view, tilt);
        if (lift != 0)
        {
            pixels.AsSpan(lift * FrameSize).CopyTo(pixels);
            pixels.AsSpan((FrameSize - lift) * FrameSize).Clear();
        }
        byte jet = Ink(b, Jet);
        var jets = view == 1 ? SideJets : FrontJets;
        for (int k = 0; k < jets.Length; k++)
        {
            var (from, to) = jets[k];
            int bottom = View - 4;
            for (int y = 20; y < View; y++)
                for (int x = from; x <= to; x++) if (pixels[(y + Edge) * FrameSize + x + Edge] != 0) bottom = y;
            for (int h = 0; h < glow + (front != rear && k == 1 ? 1 : 0) && bottom + 1 + h < View; h++)
                for (int x = from + (h > 1 ? 1 : 0); x <= to - (h > 1 ? 1 : 0); x++) pixels[(bottom + 1 + h + Edge) * FrameSize + x + Edge] = jet;
        }
    }

    /// <param name="open">0 is closed, 1 half open and 2 open</param>
    private void PaintBathtub(Brush b, byte[] pixels, int view, int open, int sway, int wave)
    {
        ushort body = Body(b);
        bool isSide = view == 1;
        int At(int x, int y) => (y + Edge) * FrameSize + x + Edge;
        byte Color(char c) => Ink(b, c switch
        {
            'K' => VehicleColors[0], 'S' => VehicleColors[1], 'N' => VehicleColors[2], 'W' => VehicleColors[3], 'Y' => Duck, 'O' => Beak, 'C' => Jet, 'R' => body,
            'D' => Rgb((body & 31) * 17 / 25, (body >> 5 & 31) * 17 / 25, (body >> 10) * 17 / 25), _ => Skin(b.Ctx, c == 'a' ? 0u : 1u),
        });
        void Put(string[] art, int left, int top)
        {
            // aislop-ignore-next-line ai-slop/csharp-index-loop -- x and y are where each pixel goes
            for (int y = 0; y < art.Length; y++)
                for (int x = 0; x < art[y].Length; x++)
                    if (art[y][x] != '.' && left + x is >= 0 and < View) pixels[At(left + x, top + y)] = Color(art[y][x]);
        }

        for (int y = 22; y < View; y++)
            for (int x = -Edge; x < View + Edge; x++)
                if (y >= 25 || (isSide ? x < 11 + (y == 22 ? 1 : 0) : y >= 23 && x is < 9 or > 22)) pixels[At(x, y)] = 0;
        var (left, right) = isSide ? (4, 27) : (6, 25);             // the curtain's rail
        for (int y = 0; y < 24; y++)                                // a tall hat stops at the rail, and wings at the curtain's ends
            for (int x = -Edge; x < View + Edge; x++)
                if (y < 7 || x < left || x > right) pixels[At(x, y)] = 0;
        byte[] rider = [.. pixels];
        if (open != 0)
        {
            foreach (int x in new[] { 12, 14, 16, 18 })
                for (int y = 6; y < 24; y++)
                    if ((y + x + wave * 2) % 5 < 2 && rider[At(x, y)] == 0) pixels[At(x, y)] = Color('C');
            if (open == 2)
            {
                int arm = isSide ? 4 : 24, tip = arm - (wave == 0 ? 1 : 3) + (isSide ? 2 : 1);
                Put(["KaAK", "KaAK", "KaAK", "KaAK", "KaAK", "KaAK", "KaAK"], arm - 1, 17);
                Put(DuckArt, tip - 2, 11);
            }
        }
        for (int x = left; x <= right; x++)
            for (int y = 4; y < 7; y++) if (pixels[At(x, y)] == 0) pixels[At(x, y)] = Color(y == 5 ? 'S' : 'K');
        for (int y = 6, x = isSide ? left : right; y < 24; y++) if (pixels[At(x, y)] == 0) pixels[At(x, y)] = Color('N');
        Put(ShowerHead, 12, 1);

        int from = left, to = open == 0 ? right : open == 1 ? (left + right) / 2 - 2 : left + 3;
        if (isSide && open != 0) (from, to) = (left + right - to, right);
        for (int x = from; x <= to; x++)
            for (int y = 6; y < 24; y++)
            {
                bool isFold = (x + sway + (y > 15 ? sway : 0)) % 4 == 0;
                pixels[At(x, y)] = Color(x == from || x == to ? 'K' : open == 0 && y > 6 && rider[At(x, y)] != 0 ? 'D' : isFold ? 'W' : 'R');
            }
        PaintArt(b, pixels, Bathtub - 1, view, (0, 0));
    }

    /// <summary>A shade of one of the player's colors: 0 is the color, 1 lighter, 2 darker.</summary>
    private ushort ClothShade(GuestContext ctx, byte color, int shade) => ctx.Read16(_game.Symbols.Address("sClothColors") + color * 32u + (uint)shade * 2);

    private ushort Skin(GuestContext ctx, uint shade)
    {
        if (Me.IsOriginalRider) return ctx.Read16(_game.Symbols.Address(Gender == 0 ? "gObjectEventPal_Brendan" : "gObjectEventPal_May") + (2 + shade) * 2);
        return ctx.Read16(_game.Symbols.Address("sSkinColors") + Choice(ctx, ctx.Read32(Me.DrawingNow), 1) * 10 + (1 + shade) * 2);
    }
}
