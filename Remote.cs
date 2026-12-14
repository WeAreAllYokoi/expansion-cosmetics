using System.Runtime.CompilerServices;
using ADMG101.ModApi;
using ADMG101.ModApi.Guest;

namespace CharacterItems;

// What a player's PC needs to paint this mod's pictures the way the player's game did: what the mod reads besides the look
// while it paints a character, and how to make each picture the mod made again. A game server's remote-screen mod asks for
// both through keyed providers; where it isn't loaded, nothing asks and nothing is recorded.
public sealed partial class ItemsMod
{
    // The first byte of how the mod says its game made a picture (remote-screen's AddMade): what the picture is
    private const byte WideMade = 1, ExtraMade = 2, SurfExtraMade = 3, SmallMade = 4, FramesMade = 5, WaterMade = 6,
        BoothMade = 7, BlobMade = 8, TrailMade = 9, GarageObjectMade = 10, GarageScreenMade = 11;

    // struct CharacterLook: 18 choices in 20 bytes, which is how remote-screen reads and writes the look
    private const int LookBytes = 20;

    // character-inputs: the flags, then what the mod reads besides the look while it paints a character, trails included
    private const int InputBytes = 12, TrailInput = 11;         // the trail is the last of the inputs
    private const byte InBoothFlag = 1, InGarageFlag = 2, GarageWaterFlag = 4, OriginalRiderFlag = 8, OtherLookFlag = 16;

    // The player a picture is being made again for: the inputs set on this thread. They are put away as soon as it's made.
    [ThreadStatic] private static Player? t_inputs;
    private readonly ConditionalWeakTable<object, Player> _remakes = [], _standIns = [];
    private Action<GuestContext, string, byte[], uint, int>? _record;

    private sealed partial class Player
    {
        public byte Facing;                                         // which way the mirror's small character faces
        public byte GenderChoice;                                   // which of the game's characters the look is of
    }

    private void AddRemote()
    {
        _mod.Provide<Func<GuestContext, byte[], byte[]>>(ModKey.Of(_mod.Manifest.Id, "make-picture"), MakePicture);
        _mod.Provide<Func<GuestContext, byte[]?>>(ModKey.Of(_mod.Manifest.Id, "character-inputs"), ctx => Inputs(ctx));
        _mod.Provide<Action<GuestContext, byte[]?>>(ModKey.Of(_mod.Manifest.Id, "use-character-inputs"), (_, bytes) => UseInputs(bytes));
        _mod.Provide<Func<GuestContext, byte[]?, int, (byte[] Tiles, ushort[] Palette, int Width, int Height)?>>(
            ModKey.Of(_mod.Manifest.Id, "surf-mount"), SurfMount);
        _mod.Provide<Func<GuestContext, int, byte[]?, (int X, int Y, int Facing, bool Moving),
            IReadOnlyList<(int Dx, int Dy, int Width, int Height, int Priority, byte[] Tiles, ushort[] Palette)>>>(
            ModKey.Of(_mod.Manifest.Id, "person-sprites"), PersonSprites);
        _mod.Provide<Func<GuestContext, byte[]?, (byte[] Tiles, int Width, int Height, int Frames)?>>(
            ModKey.Of(_mod.Manifest.Id, "wide-walk"), WideWalk);
        _mod.AllModsLoaded += () =>
        {
            if (_mod.Providers.TryGetKeyed<Action<GuestContext, string, byte[], uint, int>>(ModKey.Of("remote-screen", "record-made"), out var record, out _))
                _record = record;
        };
    }

    /// <summary>Everything the mod reads besides the look while it paints the current player's character.</summary>
    private byte[] Inputs(GuestContext? ctx)
    {
        var p = Me;
        var state = ReadState();
        if (ctx is null && (p.InBooth || p.InGarage))
        {
            // The map character keeps the saved choices while the player browses.
            return
            [
                (byte)(p.IsOtherLook ? OtherLookFlag : 0),
                (byte)state.Vehicle,
                state.Colors[state.Vehicle],
                (byte)state.Wings,
                state.WingsColor,
                (byte)state.Costume,
                (byte)state.Water,
                state.WaterColor,
                0,
                0,
                Gender,
                (byte)state.Trail,
            ];
        }

        bool inGarage = p.InGarage;
        var (wings, wingsColor) = CurrentWings(p);
        byte flags = (byte)((p.InBooth ? InBoothFlag : 0) | (inGarage ? InGarageFlag : 0) | (p.GarageWater ? GarageWaterFlag : 0)
            | (inGarage && p.LookBefore.Length > IsOriginal && p.LookBefore[IsOriginal] == 1 ? OriginalRiderFlag : 0)
            | (p.IsOtherLook ? OtherLookFlag : 0));

        // A server's player-positions asks this with no context, and there is no booth to read then: the facing is 0
        byte facing = 0;
        if (ctx is not null && (p.InBooth || inGarage) && ctx.Read32(_booth) is var booth and not 0)
            facing = ctx.Read8(booth + BoothFacing);
        return
        [
            flags,
            (byte)(inGarage ? p.EditVehicle : state.Vehicle),
            inGarage ? p.EditColors[p.EditVehicle] : state.Colors[state.Vehicle],
            (byte)wings,
            wingsColor,
            (byte)(inGarage ? 0 : CurrentCostume(p)),
            (byte)(inGarage ? p.EditWater : state.Water),
            inGarage ? p.EditWaterColor : state.WaterColor,
            inGarage && p.LookBefore.Length > TrimColor ? p.LookBefore[TrimColor] : (byte)0,
            facing,
            Gender,
            (byte)CurrentTrail(p),
        ];
    }

    /// <summary>Makes every read the mod does while painting a character return the inputs' values, returning whether they were taken.</summary>
    private bool UseInputs(byte[]? bytes)
    {
        if (bytes is null)
        {
            t_inputs = null;
            return false;
        }

        int vehicle = bytes.Length >= InputBytes ? bytes[1] : -1;
        if (bytes.Length < InputBytes || vehicle >= VehicleCount || bytes[3] >= Wings.Length || bytes[5] > Costumes.Length
            || bytes[6] > WaterRides.Length || bytes[TrailInput] > Trails.Length || bytes[9] >= 4)
        {
            // Bad inputs fall back to an empty stand-in so Me doesn't read the viewer's own player or save
            var standIn = _standIns.GetValue(Guest.Machine.Current, _ => new Player());
            ResetPlayer(standIn);
            t_inputs = standIn;
            return false;
        }

        var p = _remakes.GetValue(Guest.Machine.Current, _ => new Player());
        ResetPlayer(p);
        byte flags = bytes[0];
        int wings = bytes[3], costume = bytes[5], water = bytes[6], trail = bytes[TrailInput];
        p.InBooth = (flags & InBoothFlag) != 0;
        p.InGarage = (flags & InGarageFlag) != 0;
        p.GarageWater = (flags & GarageWaterFlag) != 0;
        (p.EditVehicle, p.EditWings, p.EditWingsColor, p.EditCostume, p.EditWater, p.EditWaterColor, p.EditTrail) =
            (vehicle, wings, bytes[4], costume, water, bytes[7], trail);
        p.EditColors[vehicle] = bytes[2];
        p.LookBefore[IsOriginal] = (byte)((flags & OriginalRiderFlag) != 0 ? 1 : 0);
        p.LookBefore[TrimColor] = bytes[8];
        p.State = new State
        {
            Vehicle = vehicle, Colors = [.. p.EditColors], Wings = wings, WingsColor = bytes[4], Costume = costume,
            Trail = trail, Water = water, WaterColor = bytes[7],
        };
        p.Drawn = (vehicle, bytes[2], wings, bytes[4], costume, water, bytes[7]);
        (p.Facing, p.GenderChoice) = (bytes[9], bytes[10]);
        p.IsOriginalRider = (flags & OriginalRiderFlag) != 0;
        p.IsOtherLook = (flags & OtherLookFlag) != 0;
        t_inputs = p;
        return true;
    }

    private static void ResetPlayer(Player p)
    {
        p.InBooth = p.InGarage = p.GarageWater = false;
        (p.EditVehicle, p.EditWings, p.EditWingsColor, p.EditCostume, p.EditWater, p.EditWaterColor, p.EditTrail) = (0, 0, 0, 0, 0, 0, 0);
        if (p.EditColors.Length != VehicleCount) p.EditColors = new byte[VehicleCount];
        else Array.Clear(p.EditColors);
        if (p.LookBefore.Length != LookSize) p.LookBefore = new byte[LookSize];
        else Array.Clear(p.LookBefore);
        p.State = new State();
        p.Drawn = (0, 0, 0, OriginalColor, 0, 0, 0);
        (p.Facing, p.GenderChoice) = (0, 0);
        (p.Pose, p.DrawingLook) = (-1, 0);
        p.IsOriginalRider = p.IsOtherLook = p.IsPicture = p.IsBorrowing = p.IsHatless = p.WritingSurfExtra = false;
        p.Hood = null;
        p.NewGameWings = null;
        p.ExtraCount = 0;
    }

    /// <summary>The 32-wide walking frames drawn while inputs are applied, when the player wears wings or a costume.</summary>
    private (byte[] Tiles, int Width, int Height, int Frames)? WideWalk(GuestContext ctx, byte[]? bytes)
    {
        if (t_inputs is not { } p || p.Wide == 0 || p.State is not { } state || (state.Wings == 0 && state.Costume == 0)) return null;
        return (Read(p.Wide, (int)(WalkFrames * Frame)), 32, 32, (int)WalkFrames);
    }

    /// <summary>Makes again a picture the mod's game made, from how it was made: the kind, then what it needs.</summary>
    private byte[] MakePicture(GuestContext ctx, byte[] how)
    {
        try
        {
            if (how.Length == 0) throw Unsupported();
            byte kind = how[0];
            if (kind is >= WideMade and <= BoothMade)
            {
                if (how.Length < 1 + LookBytes + InputBytes) throw Unsupported();
                return MakeFromDrawing(ctx, kind, how.AsSpan(1, LookBytes).ToArray(), how[(1 + LookBytes)..]);
            }

            return kind switch
            {
                BlobMade when how.Length >= 3 && how[1] > 0 && how[1] <= WaterRides.Length => RideTiles(ctx, how[1], how[2], []),
                TrailMade when how.Length >= 2 && how[1] < Trails.Length => TrailArt.AsSpan(how[1] * TrailSize + 32, 4 * 32).ToArray(),
                GarageObjectMade => MakeGarageObjectTiles(ctx).Tiles,
                GarageScreenMade => MakeGarageScreenTiles(ctx).Tiles,
                _ => throw Unsupported(),
            };
        }
        finally
        {
            t_inputs = null;
        }
    }

    /// <summary>Makes one of the pictures the game's own character drawing fills, the way the mod's game painted it.</summary>
    private byte[] MakeFromDrawing(GuestContext ctx, byte kind, byte[] look, byte[] inputs)
    {
        // Asking for the game's sprite size brings its own sheet up to date, so it must happen before the inputs take over
        int sprites = kind is WideMade or ExtraMade or SurfExtraMade ? SpritesSize(ctx) : 0;
        if (kind is WideMade or ExtraMade or SurfExtraMade && sprites == 0) throw Unsupported();
        if (!UseInputs(inputs) || t_inputs is not { } p) throw Unsupported();
        Reserve(p);
        uint lookAt = Alloc(ctx, (uint)look.Length), drawingAt = 0;
        try
        {
            if (lookAt == 0) throw new InvalidDataException("The game has no room to make a character's picture.");
            ctx.WriteBytes(lookAt, look);
            switch (kind)
            {
                case WideMade:
                case ExtraMade:
                case SurfExtraMade:
                    drawingAt = Alloc(ctx, (uint)sprites);
                    if (drawingAt == 0) throw new InvalidDataException("The game has no room to make a character's picture.");
                    _game.Functions.Call(ctx, "ADMG_DrawCharacterSprites", lookAt, drawingAt);
                    if (kind == WideMade)
                    {
                        if (p.Wide == 0) throw Unsupported();
                        return Read(p.Wide, (int)(WalkFrames * Frame));
                    }
                    if (kind == SurfExtraMade)
                    {
                        if (p.SurfExtraTiles == 0) throw Unsupported();
                        return Read(p.SurfExtraTiles, 3 * (int)Frame);
                    }
                    int extra = p.ExtraTiles == 0 ? 0 : p.ExtraCount;
                    if (extra == 0) throw Unsupported();
                    return Read(p.ExtraTiles, extra * (int)Frame);
                case SmallMade:
                    if (p.InGarage) { GarageDraw(ctx, p, lookAt, look); return SmallGarage(p); }
                    if (!p.InBooth) throw Unsupported();
                    BoothStanding(ctx, p, lookAt);
                    return SmallBooth(ctx, p, look);
                case FramesMade:
                    if (!p.InGarage) throw Unsupported();
                    GarageDraw(ctx, p, lookAt, look);
                    return Read(p.Frames, 3 * (int)Frame);
                case WaterMade:
                    if (!p.InGarage) throw Unsupported();
                    GarageDraw(ctx, p, lookAt, look);
                    if (p.WaterTiles == 0) throw Unsupported();
                    return Read(p.WaterTiles, 3 * 2 * (int)Frame);
                case BoothMade:
                    if (!p.InGarage) throw Unsupported();
                    GarageDraw(ctx, p, lookAt, look);
                    return GarageBig(p);
                default:
                    throw Unsupported();
            }
        }
        finally
        {
            Free(ctx, lookAt);
            Free(ctx, drawingAt);
            t_inputs = null;
        }
    }

    /// <summary>The garage's standing picture, drawn as the garage draws it: the riding or surfing poses in the standing ones' place.</summary>
    private void GarageDraw(GuestContext ctx, Player p, uint lookAt, byte[] look)
    {
        uint poses = _game.Symbols.Address("sPoses"), size = PoseSize;
        int first = !p.GarageWater ? FirstRidingPose : p.EditWater == Surfboard ? 0 : FirstSurfing;
        (p.Pose, p.IsOriginalRider) = (0, p.LookBefore[IsOriginal] == 1);
        try
        {
            With(poses, At(poses + (uint)first * size, 3 * (int)size).ToArray(), () =>
            {
                byte trim = look[TrimColor];                        // the clothes keep their own trim
                ctx.WriteBytes(lookAt + TrimColor, [p.LookBefore[TrimColor]]);
                try { _game.Functions.CallUnvalidated(ctx, "ADMG_DrawStandingCharacter", lookAt, p.Standing); }
                finally { ctx.WriteBytes(lookAt + TrimColor, [trim]); }
            });
        }
        finally { (p.Pose, p.IsOriginalRider) = (-1, false); }
    }

    /// <summary>The mirror's standing picture, drawn as the mirror draws it, with the pose that lets wings show.</summary>
    private void BoothStanding(GuestContext ctx, Player p, uint look)
    {
        p.Pose = 0;
        try { _game.Functions.CallUnvalidated(ctx, "ADMG_DrawStandingCharacter", look, p.Standing); }
        finally { p.Pose = -1; }
    }

    private static byte[] SmallGarage(Player p)
    {
        int view = p.Facing == 0 ? 0 : p.Facing == 2 ? 1 : 2;
        if (p.GarageWater)
        {
            if (p.WaterTiles == 0) throw Unsupported();
            return At(p.WaterTiles + (uint)view * 2 * Frame, 2 * (int)Frame).ToArray();
        }

        var tiles = new byte[2 * Frame];
        At(p.Frames + (uint)view * Frame, (int)Frame).CopyTo(tiles.AsSpan((int)Frame));
        return tiles;
    }

    private byte[] SmallBooth(GuestContext ctx, Player p, byte[] look)
    {
        int view = p.Facing == 0 ? 0 : p.Facing == 2 ? 1 : 2;
        if (p.EditWings != 0 && (look[IsOriginal] & ~Edited) == 0)
        {
            return At(p.Frames + (uint)view * Frame, (int)Frame).ToArray();
        }

        var narrow = new byte[Frame / 2];
        if ((look[IsOriginal] & ~Edited) == 1)
        {
            // The game's own map character, which the mirror shows for a look that's Brendan's or May's
            uint info = _game.Symbols.Address(look[0] == 0 ? "gObjectEventGraphicsInfo_BrendanNormal" : "gObjectEventGraphicsInfo_MayNormal");
            ctx.ReadBytes(ctx.Read32(ctx.Read32(info + InfoImages)) + (uint)view * (Frame / 2), narrow);
        }
        else At(p.Standing + 32 + (uint)view * (Frame / 2), (int)(Frame / 2)).CopyTo(narrow);

        var tiles = new byte[Frame];
        for (int row = 0; row < 4; row++) narrow.AsSpan(row * 64, 64).CopyTo(tiles.AsSpan(row * 128 + 32));
        return tiles;
    }

    /// <summary>The mirror's big side view, doubled from the third view of the garage's picture, as UpdateVehicle makes it.</summary>
    private static byte[] GarageBig(Player p)
    {
        if (p.Frames == 0 || p.GarageWater && p.WaterTiles == 0) throw Unsupported();
        var side = p.GarageWater ? At(p.WaterTiles + 2 * 2 * Frame, 2 * (int)Frame) : At(p.Frames + 2 * Frame, (int)Frame);
        int rows = p.GarageWater ? 128 : 64;
        var big = new byte[2 * Picture];
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < 64; x++)
            {
                int from = y / 16 * 4 * 32 + x / 16 * 32 + y / 2 % 8 * 4 + x / 2 % 8 / 2, to = (y + 128 - rows) / 8 * 8 * 32 + x / 8 * 32 + y % 8 * 4 + x % 8 / 2;
                int color = x / 2 % 2 == 0 ? side[from] & 15 : side[from] >> 4;
                big[to] |= (byte)(x % 2 == 0 ? color : color << 4);
            }
        return big;
    }

    private static int s_spritesSize = -1;

    /// <summary>struct CharacterSprites' size: the game puts the player's palette right after the sprites.</summary>
    private int SpritesSize(GuestContext ctx)
    {
        if (s_spritesSize < 0)
        {
            uint palette = _game.Functions.Call(ctx, "ADMG_GetPlayerCharacterPalette").Value;
            uint sprites = _game.Functions.Call(ctx, "ADMG_GetPlayerCharacterSprites").Value;
            uint size = palette - sprites;
            s_spritesSize = size is 0 or > 0x40000 ? 0 : (int)size;
        }
        return s_spritesSize;
    }

    private uint Alloc(GuestContext ctx, uint size) => _game.Functions.Call(ctx, "Alloc_", size, 0u).Value;

    private void Free(GuestContext ctx, uint address)
    {
        if (address != 0) _game.Functions.Call(ctx, "Free", address);
    }

    private static byte[] Read(uint address, int size) => At(address, size).ToArray();

    private static NotSupportedException Unsupported() => new("A picture is made in a way this mod doesn't know.");

    /// <summary>Tells a server's book how a picture was made from the character's drawing, for a player's PC to make again.</summary>
    private void RecordPicture(GuestContext ctx, byte kind, uint look, uint address, int size)
    {
        if (t_inputs is not null || _record is null || look == 0 || address == 0 || size <= 0) return;
        var how = new byte[1 + LookBytes + InputBytes];
        how[0] = kind;
        ctx.ReadBytes(look, how.AsSpan(1, LookBytes));
        Inputs(ctx).CopyTo(how, 1 + LookBytes);
        _record(ctx, _mod.Manifest.Id, how, address, size);
    }

    /// <summary>Tells a server's book how a picture was made from what the mod knows alone, for a player's PC to make again.</summary>
    private void RecordMade(GuestContext ctx, uint address, int size, params byte[] how)
    {
        if (t_inputs is not null || _record is null || address == 0 || size <= 0) return;
        _record(ctx, _mod.Manifest.Id, how, address, size);
    }
}
