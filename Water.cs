// aislop-ignore-file ai-slop/csharp-sync-over-async -- ctx.Result and call.Result are the hooked function's return value, not a Task
using ADMG101.ModApi.Guest;

namespace CharacterItems;

// Rides for the water. Each one is drawn in the place of the surfing Pokémon's picture, a sprite behind the rider, and the rider's
// picture is cut away where the ride is in front. Under water, the submarine takes the diving picture's place.
public sealed partial class ItemsMod
{
    private static readonly Item[] WaterRides =
    [
        new("JET SKI", "jet-ski", Use: "ride"), new("SAILBOAT", "sailboat", Use: "ride"), new("POOL FLOAT", "pool-float", Use: "ride"),
        new("RUBBER DUCK", "rubber-duck", Use: "ride"), new("SUBMARINE", "submarine", Use: "ride"), new("SURFBOARD", "surfboard", Use: "ride"),
    ];
    private static readonly string[] WaterNames = ["POKéMON", .. WaterRides.Select(r => r.Name)];
    private const int Sailboat = 2, Submarine = 5, Surfboard = 6, DivingArt = 6;
    private const int FirstSurfing = 51, ArtSize = 32 * 48, ArtTop = 16, RiderBelow = 8; // the rider's picture is 8 pixels above the ride's
    private const uint NeedsSurf = 10, NeedsDive = 11, NeedsSeashore = 12, NeedsCute = 13; // in a ride's setting, after the Elite Four
    private const byte WonCute = 1;                                 // State.Done
    private const uint Surfing = 8, DrawingMergedInto = 129384, CuteContest = 2, MasterRank = 3;

    // For each ride and then the diving submarine, view (front, behind, side), animation step and layer (behind the rider, in
    // front): 32x48 pixels, from 16 above the surfing Pokémon's picture. 0xFFFF is clear, 0x8000 + n a shade of the player's color.
    private static readonly byte[] WaterArt = Resource("water.bin");
    private static readonly int[] SurfingFrames = [0, 1, 2, 0, 0, 1, 1, 2, 2, 0, 1, 2]; // the view of each of the game's surfing pictures
    private static readonly bool[] Animated = [.. Enumerable.Range(0, WaterRides.Length).Select(r => Enumerable.Range(0, 3).Any(v =>
        !WaterArt.AsSpan(ArtAt(r, v, 0, 1) * 2, ArtSize * 2).SequenceEqual(WaterArt.AsSpan(ArtAt(r, v, 1, 1) * 2, ArtSize * 2))))];

    // The picture each ride, color and view makes, which is the same every time
    private readonly Dictionary<(int Ride, byte Color, int Animation), (byte[] Tiles, ushort[] Palette, int Width, int Height)> _mounts = [];

    private sealed partial class Player
    {
        public int EditWater, WaterRow = -1, ColorRow = -1, ShownSurf = -1;
        public uint ShownSurfImage;
        public byte EditWaterColor;
        public bool GarageWater, WritingSurfExtra;                  // the garage shows the water ride; the mod writes its own pictures
        public readonly byte[][] Stand = new byte[3][], SurfRider = new byte[3][], WaterPreview = new byte[3][];
        public byte[][]? SurfExtra;                                 // the surfing pictures with the front's other step
        public uint SurfExtraTiles, SurfExtraImage, WaterScratch, WaterTiles, BlobTiles, BlobImage, BlobOam, BlobPalette; // the mod's own memory
        public (int Ride, byte Color) BlobFor = (-1, 0);
    }

    private static int ArtAt(int art, int view, int step, int layer) => (((art * 3 + view) * 2 + step) * 2 + layer) * ArtSize;

    private static ushort ArtPixel(int at, int x, int y) => BitConverter.ToUInt16(WaterArt, (at + (y + ArtTop) * 32 + x) * 2);

    /// <summary>A GBA color: the art's own, or a shade of the ride's color (the art's light, middle and dark).</summary>
    /// <remarks>Where the game's light shade is the same as its middle one, as in its black (CLOTH_DARK_GRAY), the ride
    /// takes the vehicles' light, dark and darkest shades instead, so it still shows its shape.</remarks>
    private ushort RideColor(GuestContext ctx, ushort code, byte color)
    {
        if (code >= 0x8000)
        {
            bool isFlat = ClothShade(ctx, color, 0) == ClothShade(ctx, color, 1);
            return ClothShade(ctx, color, (code & 3) switch { 0 => 1, 1 => isFlat ? 2 : 0, _ => isFlat ? 3 : 2 });
        }
        return code;
    }

    private void AddWater()
    {
        // The rubber duck is for winning a Master Rank Cute contest. The game gives the ribbon only to a winner.
        uint standings = _game.Symbols.Address("gContestFinalStandings"), playerMon = _game.Symbols.Address("gContestPlayerMonIndex");
        uint category = _game.Symbols.Address("gSpecialVar_ContestCategory"), rank = _game.Symbols.Address("gSpecialVar_ContestRank");
        _game.Functions.Hook("GiveMonContestRibbon", ctx =>
        {
            if (ctx.Read8(standings + ctx.Read8(playerMon)) != 0 || ctx.Read16(category) != CuteContest || ctx.Read16(rank) != MasterRank) return;
            var state = ReadState();
            if ((state.Done & WonCute) != 0) return;
            state.Done |= WonCute;
            SaveState();
        });

        // The ride's picture, in the place of the surfing Pokémon's
        uint template = _game.Symbols.Address("gCharacterSurfBlobTemplate"), sprites = _game.Symbols.Address("gSprites");
        uint oamAt = template + 8, imagesAt = template + 16;      // struct SpriteTemplate: two u32 tags, then oam, anims and images
        uint gameImages = Guest.Memory.Read32(imagesAt), gamePalette = _game.Symbols.Address("gCharacterSurfBlobPalette");
        _game.Functions.Wrap("FldEff_SurfBlob", (ctx, next) =>
        {
            var p = Me;
            var state = ReadState();
            if (state.Water != 0)
            {
                PrepareBlob(ctx, p, state.Water, state.WaterColor);
                With(oamAt, Words(p.BlobOam), () => With(imagesAt, Words(p.BlobImage), next));
            }
            else next();
            uint id = ctx.Result;
            if (id >= 64) return;
            uint sprite = sprites + id * _sprite.Size, images = ctx.Read32(sprite + _sprite.Images);
            if (images != p.BlobImage && images != gameImages) return; // not a created character's
            // The palette stays loaded between rides, so it's written each time
            uint slot = (uint)ctx.Read16(sprite + 4) >> 12;
            _game.Functions.Call(ctx, "LoadPalette", images == p.BlobImage ? p.BlobPalette : gamePalette, 256 + slot * 16, 32);
            _game.Functions.Call(ctx, "UpdateSpritePaletteWithWeather", slot, 0);
        });
    }

    /// <summary>
    /// The ride another player is on, in the place of the game's surfing Pokémon: the ride's picture for the view the game's blob
    /// shows, in the ride's color. The game's own East view is its West picture mirrored, so that's how it's drawn here. Null for
    /// no ride, which leaves the game's Pokémon under them.
    /// </summary>
    private (byte[] Tiles, ushort[] Palette, int Width, int Height)? SurfMount(GuestContext ctx, byte[]? inputs, int animation)
    {
        if (inputs is null || inputs.Length < InputBytes || animation is < 0 or > 3) return null;
        int ride = inputs[6], color = inputs[7];
        if (ride is 0 || ride > WaterRides.Length) return null;
        if (_mounts.TryGetValue((ride, (byte)color, animation), out var made)) return made;

        var colors = new List<ushort>();
        byte[] all = RideTiles(ctx, ride, (byte)color, colors);
        int height = ride == Sailboat ? 64 : 32, size = height * 32 / 2, view = animation switch { 0 => 0, 1 => 1, _ => 2 };
        byte[] tiles = all.AsSpan(view * 2 * size, size).ToArray();
        if (animation == 3) tiles = Mirrored(tiles, 32, height);
        var palette = new ushort[16];
        for (int i = 0; i < colors.Count; i++) palette[i + 1] = colors[i]; // the ride's colors after the clear one
        made = (tiles, palette, 32, height);
        _mounts[(ride, (byte)color, animation)] = made;
        return made;
    }

    // A picture mirrored left to right, as the game draws the East view of its own surf blob
    private static byte[] Mirrored(byte[] tiles, int width, int height)
    {
        var mirrored = new byte[tiles.Length];
        int across = width / 8;
        for (int row = 0; row < height / 8; row++)
            for (int column = 0; column < across; column++)
            {
                int from = (row * across + (across - 1 - column)) * 32, to = (row * across + column) * 32;
                for (int y = 0; y < 8; y++)
                    for (int x = 0; x < 8; x++)
                    {
                        int source = from + y * 4 + (7 - x) / 2;
                        int color = (7 - x) % 2 == 0 ? tiles[source] & 0xF : tiles[source] >> 4;
                        mirrored[to + y * 4 + x / 2] |= (byte)(x % 2 == 0 ? color : color << 4);
                    }
            }
        return mirrored;
    }

    /// <summary>The ride's six pictures (two steps for each view) and its 15 colors.</summary>
    private void PrepareBlob(GuestContext ctx, Player p, int ride, byte color)
    {
        if (p.BlobFor == (ride, color)) return;
        if (p.BlobTiles == 0)
        {
            p.BlobTiles = Store(new byte[6 * 2 * Frame]);
            p.BlobImage = Store(new byte[8]);
            p.BlobOam = Store(new byte[8]);
            p.BlobPalette = Store(new byte[32]);
        }
        var colors = new List<ushort>();
        var tiles = RideTiles(ctx, ride, color, colors);
        bool isTall = ride == Sailboat;
        int size = tiles.Length / 6;
        Write(p.BlobTiles, tiles);
        RecordMade(ctx, p.BlobTiles, tiles.Length, BlobMade, (byte)ride, color);
        Write(p.BlobImage, Words(p.BlobTiles, (uint)size | 1 << 16)); // relativeFrames
        uint word = Guest.Memory.Read32(_game.Symbols.Address("gObjectEventBaseOam_32x32"));
        if (isTall) word = (word & ~(3u << 14) & ~(3u << 30)) | 2u << 14 | 3u << 30; // 32x64
        Write(p.BlobOam, Words(word, Guest.Memory.Read32(_game.Symbols.Address("gObjectEventBaseOam_32x32") + 4)));
        Write(p.BlobPalette, [0, 0, .. colors.SelectMany(BitConverter.GetBytes), .. new byte[30 - colors.Count * 2]]);
        p.BlobFor = (ride, color);
    }

    /// <summary>The ride's six pictures (two steps for each view) as tiles, and the colors they use.</summary>
    private byte[] RideTiles(GuestContext ctx, int ride, byte color, List<ushort> colors)
    {
        bool isTall = ride == Sailboat;                             // the sail is 64 tall
        int top = isTall ? -ArtTop : 0, height = isTall ? 64 : 32, size = height * 32 / 2;
        var tiles = new byte[6 * size];
        for (int frame = 0; frame < 6; frame++)
            for (int layer = 0; layer < 2; layer++)
            {
                int at = ArtAt(ride - 1, frame / 2, frame % 2, layer);
                for (int y = top; y < 32; y++)
                    for (int x = 0; x < 32; x++)
                    {
                        ushort code = ArtPixel(at, x, y);
                        if (code == 0xFFFF) continue;
                        ushort rgb = RideColor(ctx, code, color);
                        int index = colors.IndexOf(rgb);
                        if (index < 0) { colors.Add(rgb); index = colors.Count - 1; }
                        if (index >= 15) throw new InvalidOperationException($"{WaterNames[ride]} has more than 15 colors.");
                        int row = y - top, b = frame * size + (row / 8 * 4 + x / 8) * 32 + row % 8 * 4 + x % 8 / 2;
                        tiles[b] = (byte)(x % 2 == 0 ? (tiles[b] & 0xF0) | (index + 1) : (tiles[b] & 0x0F) | (index + 1) << 4);
                    }
            }
        return tiles;
    }

    /// <summary>Why the player can't ride this yet, or null when they can.</summary>
    private string? WaterLock(GuestContext ctx, int ride)
    {
        if (ride == 0 || EverythingUnlocked) return null;
        uint needs = _mod.Settings.GetEnum(WaterRides[ride - 1].Setting);
        bool Flag(string name) => _game.Flags.Get(ctx, _game.Flags.IdOf(name));
        return needs switch
        {
            0 => null,
            EliteFour => ReadState().Wins > 0 ? null : "Beat the ELITE FOUR\nto ride this.",
            NeedsSurf => Flag("FLAG_RECEIVED_HM_SURF") ? null : "You need SURF\nto ride this.",
            NeedsDive => Flag("FLAG_RECEIVED_HM_DIVE") ? null : "You need DIVE\nto ride this.",
            NeedsSeashore => Flag("FLAG_DEFEATED_SEASHORE_HOUSE") ? null : "Beat the SEASHORE HOUSE\nto ride this.",
            NeedsCute => (ReadState().Done & WonCute) != 0 ? null : "Win the CUTE MASTER RANK\nto ride this.",
            _ => Flag($"FLAG_BADGE0{needs}_GET") ? null : $"You need the {Badges[needs - 1]} BADGE\nto ride this.",
        };
    }

    /// <summary>
    /// On the map: keeps the rider standing and surfing as drawn, and paints the ride's front onto the surfing poses. Called for each
    /// pose before the game counts its colors.
    /// </summary>
    private void WaterPose(GuestContext ctx, uint drawing, uint frame, int pose, Player p)
    {
        if (p.InGarage) { if (p.GarageWater && pose < 3) GarageWaterPose(ctx, drawing, frame, pose, p); return; }
        if (pose < 3) p.Stand[pose] = p.IsOriginalRider ? OriginalPicture(ctx, drawing, false, pose) : Read(ctx, frame);
        if (pose is < FirstSurfing or >= FirstSurfing + 3) return;
        int view = pose - FirstSurfing, ride = p.Drawn.Water;
        var pixels = p.IsOriginalRider ? OriginalPicture(ctx, drawing, true, view) : Read(ctx, frame);
        p.SurfRider[view] = [.. pixels];
        if (ride != 0) ctx.WriteBytes(frame, SurfPicture(p, view, ride, 0));
        else if (p.IsOriginalRider) ctx.WriteBytes(frame, pixels);
        if (view != 2) return;
        p.SurfExtra = ride != 0 && Animated[ride - 1] ? [.. Enumerable.Range(0, 3).Select(v => SurfPicture(p, v, ride, 1))] : null;
    }

    /// <summary>
    /// The rider surfing on a ride: a 40x40 picture in the surfing poses' place. Where the ride is in front of the rider, the rider is
    /// cut away, so that the ride's own picture shows there in its own colors.
    /// </summary>
    private static byte[] SurfPicture(Player p, int view, int ride, int step)
    {
        byte[] pixels = ride == Surfboard ? Standing(p.Stand[view]) : [.. p.SurfRider[view]];
        if (ride == Submarine)                                      // a pixel lower, and cut off at the tower's rim
        {
            pixels.AsSpan(0, FrameSize * (FrameSize - 1)).CopyTo(pixels.AsSpan(FrameSize));
            pixels.AsSpan(0, FrameSize).Clear();
            pixels.AsSpan(25 * FrameSize).Clear();
        }
        int front = ArtAt(ride - 1, view, step, 1);
        for (int y = -RiderBelow; y < 32; y++)
            for (int x = 0; x < 32; x++)
                if (ArtPixel(front, x, y) != 0xFFFF) pixels[(y + RiderBelow) * FrameSize + x + Edge] = 0;
        return pixels;
    }

    /// <summary>The standing picture, in the middle of a surfboard: 6 rows higher than in the standing pose's own picture.</summary>
    private static byte[] Standing(byte[] stand)
    {
        var pixels = new byte[FrameSize * FrameSize];
        for (int y = 0; y + 6 < FrameSize; y++) stand.AsSpan((y + 6) * FrameSize + 12, 16).CopyTo(pixels.AsSpan(y * FrameSize + 12));
        return pixels;
    }

    private void PaintLayer(GuestContext ctx, uint drawing, byte[] pixels, int at, byte color, int below = RiderBelow)
    {
        for (int y = -ArtTop; y < 32; y++)
            for (int x = 0; x < 32; x++)
            {
                ushort code = ArtPixel(at, x, y);
                if (code != 0xFFFF && y + below >= 0 && (y + below) * FrameSize < pixels.Length) pixels[(y + below) * FrameSize + x + Edge] = FindColor(ctx, drawing, RideColor(ctx, code, color));
            }
    }

    /// <summary>The submarine under water, with its glass dome over the rider, in the place of the diving poses.</summary>
    private void PaintDiving(GuestContext ctx, uint drawing, Player p)
    {
        for (int view = 0; view < 3; view++)
        {
            var pixels = new byte[FrameSize * FrameSize];
            PaintLayer(ctx, drawing, pixels, ArtAt(DivingArt, view, 0, 0), p.Drawn.WaterColor);
            byte[] rider = p.SurfRider[view];                       // 3 lower than surfing, sitting in the hull
            for (int y = 3; y < 28; y++)
                for (int x = 0; x < FrameSize; x++)
                    if (rider[(y - 3) * FrameSize + x] != 0) pixels[y * FrameSize + x] = rider[(y - 3) * FrameSize + x];
            PaintLayer(ctx, drawing, pixels, ArtAt(DivingArt, view, 0, 1), p.Drawn.WaterColor);
            ctx.WriteBytes(drawing + DrawingFrames + (uint)(FirstDiving + view) * FrameSize * FrameSize, pixels);
        }
    }

    /// <summary>Counts a picture's colors, so that the character's 15 include them.</summary>
    private void CountScratch(GuestContext ctx, uint drawing, Player p, byte[] pixels)
    {
        if (p.WaterScratch == 0) p.WaterScratch = Store(new byte[FrameSize * FrameSize]);
        var frame = new byte[FrameSize * FrameSize];
        pixels.AsSpan(0, Math.Min(pixels.Length, frame.Length)).CopyTo(frame);
        Write(p.WaterScratch, frame);
        int pose = p.Pose;
        p.Pose = -1;
        try { _game.Functions.CallUnvalidated(ctx, "CountFrame", drawing, p.WaterScratch); } finally { p.Pose = pose; }
    }

    /// <summary>The surfing pictures with the front's other step, after the game's own surfing pictures are written.</summary>
    private void WriteSurfExtra(GuestContext ctx, uint drawing, Player p)
    {
        if (p.SurfExtra is null) return;
        if (p.SurfExtraTiles == 0)
        {
            p.SurfExtraTiles = Store(new byte[3 * Frame]);
            p.SurfExtraImage = Store(Words(p.SurfExtraTiles, Frame | 1 << 16));
        }
        uint frames = drawing + DrawingFrames + FirstSurfing * FrameSize * FrameSize;
        var before = new byte[3 * FrameSize * FrameSize];
        ctx.ReadBytes(frames, before);
        for (int i = 0; i < 3; i++) ctx.WriteBytes(frames + (uint)(i * FrameSize * FrameSize), p.SurfExtra[i]);
        p.WritingSurfExtra = true;
        try
        {
            _game.Functions.CallUnvalidated(ctx, "WriteFrames", drawing, p.SurfExtraTiles, FirstSurfing, 3, View, 0);
            RecordPicture(ctx, SurfExtraMade, p.DrawingLook, p.SurfExtraTiles, 3 * (int)Frame);
        }
        finally { p.WritingSurfExtra = false; ctx.WriteBytes(frames, before); }
    }

    /// <summary>Shows the rider's picture with the front's other step while the ride's picture shows its other step.</summary>
    private void SurfTick(GuestContext ctx, Player p, uint avatar, uint sprites)
    {
        uint objectEvents = _game.Symbols.Address("gObjectEvents");
        var avatarLayout = _game.Layout.Struct("PlayerAvatar");
        var objectEvent = _game.Layout.Struct("ObjectEvent");
        if (p.SurfExtra is null || p.SurfExtraImage == 0 || (ctx.Read8(avatar) & Surfing) == 0) { p.ShownSurf = -1; return; }
        uint player = sprites + ctx.Read8(avatar + (uint)avatarLayout["spriteId"].Offset) * _sprite.Size;
        uint holder = objectEvents + ctx.Read8(avatar + (uint)avatarLayout["objectEventId"].Offset) * (uint)objectEvent.Size;
        uint blob = sprites + ctx.Read8(holder + (uint)objectEvent["fieldEffectSpriteId"].Offset) * _sprite.Size;
        var beginning = _sprite.AnimBeginning;
        if (ctx.Read32(blob + _sprite.Images) != p.BlobImage || ((ctx.Read8(player + beginning.At) | ctx.Read8(blob + beginning.At)) & beginning.Mask) != 0) return;
        uint Image(uint sprite) => ctx.Read16(ctx.Read32(ctx.Read32(sprite + _sprite.Anims) + ctx.Read8(sprite + _sprite.AnimNum) * 4u) + ctx.Read8(sprite + _sprite.AnimCmd) * 4u);
        uint image = Image(player);
        if (image >= SurfingFrames.Length) return;
        int shown = Image(blob) % 2 == 1 ? SurfingFrames[image] : -1;
        if (shown == p.ShownSurf && image == p.ShownSurfImage) return;
        uint tile = ctx.Read16(player + 4) & 0x3FFu;
        if (shown >= 0) _game.Functions.Call(ctx, "RequestSpriteFrameImageCopy", (uint)shown, tile, p.SurfExtraImage, 0);
        else _game.Functions.Call(ctx, "RequestSpriteFrameImageCopy", image, tile, ctx.Read32(player + _sprite.Images), 0);
        (p.ShownSurf, p.ShownSurfImage) = (shown, image);
    }

    /// <summary>The garage's picture of the rider on the water ride: 32x48, in the drawing's colors, which are counted.</summary>
    private void GarageWaterPose(GuestContext ctx, uint drawing, uint frame, int view, Player p)
    {
        int ride = p.EditWater;
        byte[] rider = p.IsOriginalRider
            ? ride == Surfboard ? Standing(OriginalPicture(ctx, drawing, false, view)) : OriginalPicture(ctx, drawing, true, view)
            : ride == Surfboard ? Standing(Read(ctx, frame)) : Read(ctx, frame);
        if (p.IsOriginalRider) ctx.WriteBytes(frame, new byte[FrameSize * FrameSize]);
        var image = new byte[FrameSize * FrameSize + 8 * FrameSize]; // 40 wide and 48 tall, from 16 above the ride's picture
        void Layer(int at) => PaintLayer(ctx, drawing, image, at, p.EditWaterColor, ArtTop);
        if (ride == 0) PaintGameBlob(ctx, drawing, image, view);
        else Layer(ArtAt(ride - 1, view, 0, 0));
        if (ride == Submarine)
        {
            rider.AsSpan(0, FrameSize * (FrameSize - 1)).CopyTo(rider.AsSpan(FrameSize));
            rider.AsSpan(0, FrameSize).Clear();
            rider.AsSpan(25 * FrameSize).Clear();
        }
        for (int y = 0; y < FrameSize; y++)
            for (int x = 0; x < FrameSize; x++)
                if (rider[y * FrameSize + x] != 0) image[(y + ArtTop - RiderBelow) * FrameSize + x] = rider[y * FrameSize + x];
        if (ride != 0) Layer(ArtAt(ride - 1, view, 0, 1));
        p.WaterPreview[view] = image;
        CountScratch(ctx, drawing, p, image);
        CountScratch(ctx, drawing, p, image[(FrameSize * FrameSize)..]);
    }

    /// <summary>The game's own surfing Pokémon, for the garage's picture.</summary>
    private void PaintGameBlob(GuestContext ctx, uint drawing, byte[] image, int view)
    {
        uint tiles = _game.Symbols.Address("gObjectEventPic_SurfBlob") + (uint)view * 2 * Frame, palette = _game.Symbols.Address("gCharacterSurfBlobPalette");
        for (uint y = 0; y < 32; y++)
            for (uint x = 0; x < 32; x++)
            {
                int pair = ctx.Read8(tiles + (y / 8 * 4 + x / 8) * 32 + y % 8 * 4 + x % 8 / 2), color = x % 2 == 0 ? pair & 15 : pair >> 4;
                if (color != 0) image[(y + ArtTop) * FrameSize + x + Edge] = FindColor(ctx, drawing, ctx.Read16(palette + (uint)color * 2));
            }
    }

    /// <summary>The garage's pictures as 32x64 tiles, in the character's 15 colors, once the game has chosen them.</summary>
    private void WriteWaterPreview(GuestContext ctx, uint drawing, Player p)
    {
        if (p.WaterTiles == 0) p.WaterTiles = Store(new byte[3 * 2 * Frame]);
        var merged = new byte[128];
        ctx.ReadBytes(drawing + DrawingMergedInto, merged);
        var tiles = new byte[3 * 2 * Frame];
        for (int view = 0; view < 3; view++)
            for (int y = 0; y < 48; y++)
                for (int x = 0; x < 32; x++)
                {
                    int color = p.WaterPreview[view][y * FrameSize + x + Edge];
                    if (color == 0) continue;
                    int row = y + 16, b = view * 2 * (int)Frame + (row / 8 * 4 + x / 8) * 32 + row % 8 * 4 + x % 8 / 2;
                    tiles[b] |= (byte)(x % 2 == 0 ? merged[color] : merged[color] << 4);
                }
        Write(p.WaterTiles, tiles);
        RecordPicture(ctx, WaterMade, ctx.Read32(_booth) + BoothLook, p.WaterTiles, tiles.Length);
    }

    /// <summary>Brendan's or May's own picture surfing or standing, facing one way, placed in a 40x40 one as the game crops it.</summary>
    private byte[] OriginalPicture(GuestContext ctx, uint drawing, bool isSurfing, int view)
    {
        string name = Gender == 0 ? "Brendan" : "May", picture = isSurfing ? "Surfing" : "NormalRunning";
        // The surfing pictures are 32 wide, two to a view; the standing ones 16 wide, one to a view
        int index = isSurfing ? view * 2 : view, width = isSurfing ? 32 : 16, left = isSurfing ? Edge : 12, top = isSurfing ? 0 : 5;
        var pixels = new byte[FrameSize * FrameSize];
        uint tiles = _game.Symbols.Address($"gObjectEventPic_{name}{picture}") + (uint)(index * width * 32 / 2), palette = _game.Symbols.Address($"gObjectEventPal_{name}");
        for (int y = 0; y < 32; y++)
            for (int x = 0; x < width; x++)
            {
                int pair = ctx.Read8(tiles + (uint)((y / 8 * (width / 8) + x / 8) * 32 + y % 8 * 4 + x % 8 / 2)), color = x % 2 == 0 ? pair & 15 : pair >> 4;
                if (color != 0 && y + top < FrameSize) pixels[(y + top) * FrameSize + x + left] = FindColor(ctx, drawing, ctx.Read16(palette + (uint)color * 2));
            }
        return pixels;
    }

    private static byte[] Read(GuestContext ctx, uint frame)
    {
        var pixels = new byte[FrameSize * FrameSize];
        ctx.ReadBytes(frame, pixels);
        return pixels;
    }
}
