// aislop-ignore-file ai-slop/csharp-sync-over-async -- ctx.Result and call.Result are the hooked function's return value, not a Task
using ADMG101.ModApi.Content;
using ADMG101.ModApi.Guest;
using EmeraldExpansion.Sdk.Maps;
using EmeraldExpansion.Sdk.Scripts;

namespace CharacterItems;

// The garage beside the player's house, and its screen: the booth's, with rows of its own
public sealed partial class ItemsMod
{
    private const string Town = "MAP_LITTLEROOT_TOWN";
    private const int GarageId = 40;
    private const byte Edited = 0x40;                               // marks the booth's copy of the choices, to see when it's kept
    // Grass, metatile 1 at elevation 3, under the garage in build 44's map: solid, except the row in front of the door
    private const uint GrassUnderDoor = 0x3001, GrassUnderGarage = 0x3C01;
    private const uint Background = 13 * 14 * 32, Frame = 32 * 32 / 2, Picture = 64 * 64 / 2, ShapeAndSize = 0x80000000;

    private sealed partial class Player
    {
        public bool IsOpening, InGarage;
        public int EditVehicle;
        public byte[] EditColors = new byte[VehicleCount], LookBefore = [];
        public uint Standing, Frames, Small, SmallImage, SmallTemplate, SmallOam, GarageTiles, GaragePalette; // the mod's own memory
        public bool HasSmall;                                       // the small character's sprite has been replaced
        public bool HasGarageScreen;                                // the screen's background is made
    }

    private void AddGarage()
    {
        AddGarageOnMap();
        AddGarageScreen();
    }

    /// <summary>The garage beside the player's house, and its door.</summary>
    private void AddGarageOnMap()
    {
        // Empty until Littleroot loads, when they're made from the house beside the garage (GarageArt.cs)
        var palette = _game.Maps.AddObjectPalette("garage-colors", new ushort[16]);
        var graphics = _game.Maps.AddObjectGraphics("garage", g => g.Like("OBJ_EVENT_GFX_CABLE_CAR").Frames(new byte[64 * 64 / 2]).Palette(ContentRef.Added(palette)).Still());

        // 0 isn't the player's own, 1 is, and 2 is for players with no vehicle yet
        var door = _game.Scripts.Native("garage-door", call =>
        {
            bool isOwn = _game.Location.X < 10 == (Gender == 0);
            bool hasOne = ReadState().Unspent > 0 || Enumerable.Range(1, (int)VehicleCount - 1).Any(HasVehicle)
                || Enumerable.Range(1, WaterRides.Length).Any(w => WaterLock(call.Context, w) is null);
            call.Result = !isOwn ? 0u : hasOne ? 1u : 2u;
        });
        var open = _game.Scripts.Native("open-garage", call =>
        {
            Me.IsOpening = true;
            _game.Functions.Call(call.Context, "FadeScreen", 1, 0);
        });
        _game.Scripts.Define("garage", s => s
            .LockAll()
            .CallNative(door)
            .GotoIf("VAR_RESULT", Comparison.Equal, 0, s.Label("out"))
            .GotoIf("VAR_RESULT", Comparison.Equal, 2, s.Label("later"))
            .MsgBox("It's the garage.\\nChoose a ride?", MessageBox.YesNo).CloseMessage()
            .GotoIf("VAR_RESULT", Comparison.Equal, 0, s.Label("out"))
            .CallNative(open).Delay(24)
            .Special("ADMG_UseMirror").WaitState()
            .Goto(s.Label("out"))
            .Mark(s.Label("later")).MsgBox("It's the garage.\\nCome back once you earn a vehicle.", MessageBox.Default).CloseMessage()
            .Mark(s.Label("out")).ReleaseAll().End());
        string script = $"{_mod.Manifest.Id}:garage";
        _game.Maps.Patch(Town, patch => patch
            .AddObject(new MapObject { LocalId = GarageId, Graphics = ContentRef.Added(graphics), X = 1, Y = 8, Script = script })
            .AddSign(0, 8, script).AddSign(18, 8, script));

        // It stands on the outer side of the player's own house
        uint templates = (uint)_game.Layout.Struct("SaveBlock1")["objectEventTemplates"].Offset, block1 = _game.Symbols.Address("gSaveBlock1Ptr");
        var template = _game.Layout.Struct("ObjectEventTemplate");
        void PlaceGarage(GuestContext ctx)
        {
            if (_game.Location.MapName != Town) return;
            for (uint i = 0, at = ctx.Read32(block1) + templates; i < 64; i++, at += (uint)template.Size)
                if (ctx.Read8(at + (uint)template["localId"].Offset) == GarageId)
                {
                    ctx.Write16(at + (uint)template["x"].Offset, (ushort)(Gender == 0 ? 1 : 19));
                    uint id = at + (uint)template["graphicsId"].Offset; // at an odd address, so it's read a byte at a time
                    MakeGarageObject(ctx, ctx.Read8(id) | (uint)ctx.Read8(id + 1) << 8);
                }
        }
        _game.Functions.HookReturn("LoadObjEventTemplatesFromHeader", PlaceGarage);
        // A continued game takes its templates from the save without calling LoadObjEventTemplatesFromHeader, so the garage is placed here as well
        foreach (string load in new[] { "InitMap", "InitMapFromSavedGame" })
            _game.Functions.HookReturn(load, ctx =>
            {
                if (_game.Location.MapName != Town) return;
                PlaceGarage(ctx);
                for (uint x = Gender == 0 ? 0u : 18u, end = x + 2; x < end; x++)
                    for (uint y = 6; y < 10; y++) _game.Functions.Call(ctx, "MapGridSetMetatileIdAt", x + 7, y + 7, y == 9 ? GrassUnderDoor : GrassUnderGarage);
            });

    }

    /// <summary>The garage's screen: the booth's, with rows, pictures and a background of its own.</summary>
    private void AddGarageScreen()
    {
        _game.Functions.HookReturn("ADMG_OpenCharacterBooth", ctx =>
        {
            var p = Me;
            p.InGarage = p.IsOpening;
            p.IsOpening = false;
            if (!p.InGarage) { OpenBooth(ctx, p); return; }
            var state = ReadState();
            p.LookBefore = new byte[LookSize];
            ctx.ReadBytes(SavedLook, p.LookBefore);
            (p.EditVehicle, p.EditColors, p.HasSmall) = (state.Vehicle, [.. state.Colors], false);
            (p.EditWater, p.EditWaterColor, p.GarageWater, p.WaterRow, p.ColorRow) = (state.Water, state.WaterColor, false, -1, -1);
            uint look = ctx.Read32(_booth) + BoothLook;
            ctx.Write8(look + TrimColor, state.WaterColor);         // the COLOR row is the booth's TRIM row, which has its swatches
            ctx.Write8(look + IsOriginal, (byte)(state.Vehicle | Edited));
            ctx.Write8(look + BagColor, state.Colors[state.Vehicle]);
        });
        _game.Functions.Wrap("UpdateCharacter", (ctx, next) => { if (Me.InGarage) UpdateVehicle(ctx, Me); else UpdateBooth(ctx, Me, next); });
        _game.Functions.Wrap("UpdateMapCharacter", (ctx, next) => { if (Me.InGarage) ShowSmall(ctx, Me); else ShowBoothSmall(ctx, Me, next); });

        // The background is the garage's, not the mirror's
        _game.Functions.Wrap("CopyToWindowPixelBuffer", (ctx, next) =>
        {
            var p = Me;
            if (!p.InGarage || ctx.Argument(0) != 0 || ctx.Argument(2) != 0) { next(); return; }
            ReserveScreen(ctx, p);
            _game.Functions.Call(ctx, "CopyToWindowPixelBuffer", 0, p.GarageTiles, Background, 0);
        });
        _game.Functions.Wrap("LoadPalette", (ctx, next) =>
        {
            var p = Me;
            if (!p.InGarage || ctx.Argument(1) != 0) { next(); return; }
            ReserveScreen(ctx, p);
            uint from = p.GaragePalette;
            if (ctx.Argument(0) == from) next(); else _game.Functions.Call(ctx, "LoadPalette", from, 0, 32);
        });

        // Standing and walking pictures are 16 pixels wide. Vehicles and wings need 32.
        _game.Functions.Wrap("WriteFrames", (ctx, next) =>
        {
            var p = Me;
            uint drawing = ctx.Argument(0), count = ctx.Argument(3), width = ctx.Argument(4);
            if (width != 16)
            {
                next();
                if (count == BikeFrames && p.Extra.Count != 0) WriteExtra(ctx, p, drawing);
                if (ctx.Argument(2) == FirstSurfing && !p.InBooth && !p.WritingSurfExtra) WriteSurfExtra(ctx, drawing, p);
                return;
            }
            if (p.InGarage)
            {
                if (p.GarageWater) WriteWaterPreview(ctx, drawing, p);
                else
                {
                    uint at = ctx.Read32(_booth) + BoothLook;
                    _game.Functions.CallUnvalidated(ctx, "WriteFrames", drawing, p.Frames, 0, 3, 32, 4);
                    RecordPicture(ctx, FramesMade, at, p.Frames, 3 * (int)Frame);
                }
                return;
            }
            if (count == WalkFrames && !p.InBooth && p.Drawn.Water == Submarine) PaintDiving(ctx, drawing, p); // before the game's underwater colors
            next();
            if (count == 3 && p.InBooth) _game.Functions.CallUnvalidated(ctx, "WriteFrames", drawing, p.Frames, 0, 3, 32, 5);
            if (count != WalkFrames || (ReadState().Wings == 0 && CurrentCostume(p) == 0)) return;
            ReserveWide(p);
            _game.Functions.CallUnvalidated(ctx, "WriteFrames", drawing, p.Wide, 0, WalkFrames, 32, 5);
            RecordPicture(ctx, WideMade, p.DrawingLook, p.Wide, (int)(WalkFrames * Frame));
        });
    }

    private static void Reserve(Player p)
    {
        if (p.Standing != 0) return;
        p.GarageTiles = Store(new byte[Background]);
        p.GaragePalette = Store(new byte[32]);
        p.Frames = Store(new byte[3 * Frame]);
        p.Small = Store(new byte[2 * Frame]);
        p.SmallImage = Store(Words(p.Small, Frame, p.Small, 2 * Frame)); // the booth's 32x32, then the garage's 32x64
        p.SmallOam = Store(Words(ShapeAndSize, 2 << 10, 2 << 14 | 3u << 30, 2 << 10)); // with the booth's own priority
        p.SmallTemplate = Store(new byte[SpriteTemplateSize]);
        p.Standing = Store(new byte[800]);                          // last, so that it says whether everything is there
    }

    private void ReserveScreen(GuestContext ctx, Player p)
    {
        Reserve(p);
        if (p.HasGarageScreen) return;
        MakeGarageScreen(ctx, p);
        p.HasGarageScreen = true;
    }

    private void UpdateVehicle(GuestContext ctx, Player p)
    {
        uint booth = ctx.Read32(_booth), look = booth + BoothLook;
        int vehicle = ctx.Read8(look + IsOriginal) & ~Edited;
        if (vehicle != p.EditVehicle) ctx.Write8(look + BagColor, p.EditColors[vehicle]);
        p.EditVehicle = vehicle;
        p.EditColors[vehicle] = ctx.Read8(look + BagColor);
        p.EditWaterColor = ctx.Read8(look + TrimColor);
        p.GarageWater = MenuRow(ctx) == p.WaterRow || MenuRow(ctx) == p.ColorRow;

        // The game draws its three standing poses, which are the first riding ones for now, or the surfing ones
        Reserve(p);
        uint poses = _game.Symbols.Address("sPoses"), size = PoseSize;
        int first = !p.GarageWater ? FirstRidingPose : p.EditWater == Surfboard ? 0 : FirstSurfing;
        (p.Pose, p.IsOriginalRider) = (0, p.LookBefore[IsOriginal] == 1);
        try
        {
            With(poses, At(poses + (uint)first * size, 3 * (int)size).ToArray(),
                () => With(look + TrimColor, [p.LookBefore[TrimColor]], // the clothes keep their own trim
                    () => _game.Functions.CallUnvalidated(ctx, "ADMG_DrawStandingCharacter", look, p.Standing)));
        }
        finally { (p.Pose, p.IsOriginalRider) = (-1, false); }

        // The big picture is the side view, twice its size: 64x64 for a vehicle, or up to 64x128 for a water ride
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
        // The head's and the body's sprites are in the same place; for a water ride, the head's is moved up to show the top half
        ctx.WriteBytes(booth + BoothTiles, big.AsSpan(0, (int)Picture));
        ctx.WriteBytes(booth + BoothTiles + Picture, big.AsSpan((int)Picture));
        RecordPicture(ctx, BoothMade, look, booth + BoothTiles, 2 * (int)Picture);
        uint head = Sprite(ctx, booth, 0);
        ctx.Write16(head + _sprite.Y, (ushort)(ctx.Read16(Sprite(ctx, booth, 1) + _sprite.Y) - (p.GarageWater ? 64 : 0)));
        if (!p.HasSmall) ReplaceSmall(ctx, p, booth);
        for (uint i = 0; i < 3; i++)
        {
            uint sprite = Sprite(ctx, booth, i);
            _game.Functions.Call(ctx, "LoadPalette", p.Standing, 256 + (uint)(ctx.Read16(sprite + 4) >> 12) * 16, 32);
            if (i < 2) _game.Functions.Call(ctx, "StartSpriteAnim", sprite, 0);
        }
        ShowSmall(ctx, p);
    }

    private uint Sprite(GuestContext ctx, uint booth, uint index) => _game.Symbols.Address("gSprites") + ctx.Read8(booth + BoothSprites + index) * _sprite.Size;

    /// <summary>The booth's small character is 16 pixels wide, so the garage has a wider one.</summary>
    private void ReplaceSmall(GuestContext ctx, Player p, uint booth)
    {
        uint old = Sprite(ctx, booth, 2);
        Write(p.SmallTemplate, Words(0xFFFF, 2, p.InGarage ? p.SmallOam + 8 : p.SmallOam, ctx.Read32(old + _sprite.Anims), p.InGarage ? p.SmallImage + 8 : p.SmallImage,
            _game.Symbols.Address("gDummySpriteAffineAnimTable"), _game.Symbols.Address("SpriteCallbackDummy") | 1, 0, 0));
        _game.Functions.Call(ctx, "DestroySprite", old);
        ctx.Write8(booth + BoothSprites + 2, (byte)_game.Functions.Call(ctx, "CreateSprite", p.SmallTemplate, 92, p.InGarage ? 76u : 90u, 2).AsUInt32());
        p.HasSmall = true;
    }

    private void ShowSmall(GuestContext ctx, Player p)
    {
        uint booth = ctx.Read32(_booth);
        byte facing = ctx.Read8(booth + BoothFacing);
        uint view = facing == 0 ? 0u : facing == 2 ? 1u : 2u;
        Write(p.Small, p.GarageWater ? At(p.WaterTiles + view * 2 * Frame, 2 * (int)Frame).ToArray()
            : [.. new byte[Frame], .. At(p.Frames + view * Frame, (int)Frame)]);
        RecordPicture(ctx, SmallMade, booth + BoothLook, p.Small, 2 * (int)Frame);
        _game.Functions.Call(ctx, "StartSpriteAnim", Sprite(ctx, booth, 2), facing == 3 ? 1u : 0u);
    }

    private void DrawGarageMenu(GuestContext ctx)
    {
        var p = Me;
        uint booth = ctx.Read32(_booth);
        List<byte> list = p.EditVehicle == 0 ? [RowLook] : [RowLook, RowBag];
        p.WaterRow = list.Count;
        list.Add(RowLook);
        p.ColorRow = p.EditWater == 0 ? -1 : list.Count;
        if (p.EditWater != 0) list.Add(RowTrim);
        list.Add(RowDone);
        byte[] rows = [.. list];
        ctx.WriteBytes(booth + BoothRows, rows);
        ctx.Write8(booth + BoothRowCount, (byte)rows.Length);
        if (ctx.Read8(booth + BoothRow) >= rows.Length) ctx.Write8(booth + BoothRow, (byte)(rows.Length - 1));
        bool isWater = MenuRow(ctx) == p.WaterRow || MenuRow(ctx) == p.ColorRow;
        if (isWater != p.GarageWater) _game.Functions.Call(ctx, "UpdateCharacter"); // the picture follows the cursor

        void Call(string name, params uint[] arguments) => _game.Functions.Call(ctx, name, arguments);
        uint Width(string text) => (uint)_game.Functions.Call(ctx, "GetStringWidth", NormalFont, Text(text), 0).AsInt32();
        void Print(uint x, uint y, uint text) => Call("AddTextPrinterParameterized3", MenuWindow, NormalFont, x, y, TextColors(), SkipDraw, text);

        Call("DrawStdFrameWithCustomTileAndPalette", MenuWindow, 0, 1, 13);
        Call("FillWindowPixelBuffer", MenuWindow, 0x11);
        for (uint i = 0; i < rows.Length; i++)
        {
            uint y = i * 16;
            bool isWaterRow = i == p.WaterRow;
            Print(7, y, Text(isWaterRow ? "WATER" : rows[i] switch { RowLook => "BIKE", RowBag => "BODY", RowTrim => "COLOR", _ => "DONE" }));
            string? value = isWaterRow ? WaterNames[p.EditWater] : rows[i] == RowLook ? VehicleNames[p.EditVehicle] : null;
            if (value is not null) Print(116 - Width(value), y, Text(value));
            if (rows[i] is not (RowBag or RowTrim)) continue;
            uint color = rows[i] == RowBag ? _game.Functions.Call(ctx, "ADMG_GetCharacterColor", BagColor, p.EditColors[p.EditVehicle]).AsUInt32()
                : _game.Functions.Call(ctx, "ADMG_GetCharacterColor", TrimColor, p.EditWaterColor).AsUInt32();
            Write(p.Standing + 796, BitConverter.GetBytes(color));  // past the picture's colors, which are read by now
            Call("LoadPalette", p.Standing + 796, 160 + 6 + i, 2);
            Call("FillWindowPixelRect", MenuWindow, 0x44, 105, y + 3, 10, 11);
            Call("FillWindowPixelRect", MenuWindow, (6 + i) * 0x11, 106, y + 4, 8, 9);
        }
        Print(0, ctx.Read8(booth + BoothRow) * 16u, _game.Symbols.Address("gText_SelectorArrow2"));
        Call("CopyWindowToVram", MenuWindow, 3);
        Call("DrawArrow", 4, 0, 4);
        Call("DrawArrow", 5, 0, 12);
    }

    // Transparent, dark gray and light gray, as the booth's text is
    private uint TextColors()
    {
        var p = Me;
        if (!p.Texts.TryGetValue("", out uint at)) p.Texts[""] = at = Store([0, 2, 3]);
        return at;
    }

    /// <summary>Takes over what the player kept, and puts their look back, as soon as the booth has saved it.</summary>
    private void KeepVehicle(GuestContext ctx, Player p)
    {
        ctx.WriteBytes(SavedLook, p.LookBefore);
        var state = ReadState();
        if (!HasVehicle(p.EditVehicle)) { state.Owned |= (ushort)(1 << p.EditVehicle); state.Unspent--; }
        (state.Vehicle, state.Colors, state.Water, state.WaterColor) = (p.EditVehicle, [.. p.EditColors], p.EditWater, p.EditWaterColor);
        SaveState();
    }
}
