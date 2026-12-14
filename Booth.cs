using ADMG101.ModApi.Guest;

namespace CharacterItems;

// The booth's menu with a row for wings, and what its screen says and allows for items that are still locked. The garage uses
// the same screen.
public sealed partial class ItemsMod
{
    private const byte StateMenu = 1;
    private const byte RowLook = 0, RowSkin = 1, RowEyes = 2, RowHair = 3, RowHairTie = 4, RowHat = 5, RowHatTrim = 6, RowTop = 7, RowTrim = 8,
        RowGloves = 9, RowBottom = 10, RowShoes = 11, RowBag = 12, RowDone = 13;
    private const uint Clothes = 8, PantsColor = 10, TrimColor = 14, NoChoice = 18;
    private const uint MenuWindow = 1, MessageWindow = 2, NormalFont = 1, SkipDraw = 0xFFFFFFFF, VisibleRows = 6;
    private const int GameRows = (int)(BoothRowCount - BoothRows);  // how many rows the game's list holds
    private const ushort KeysA = 1, KeysB = 2, KeysRight = 0x10, KeysLeft = 0x20, KeysUp = 0x40, KeysDown = 0x80, KeysR = 0x100, KeysL = 0x200;

    private sealed partial class Player
    {
        public bool InBooth;
        public uint Help, TextColors;                               // the game's own help text
        public string? Shown;                                       // what the mod shows instead
        public int WingsSlot = -1;                                  // the choice that holds the wings' color while the booth is open
        public byte WingsSlotValue;
        // With more rows than the game's list holds, the mod moves the cursor itself: LongRow is where it is, and the game's
        // list ends with that row, so the game still reads the row it's on
        public int LongRow = -1, LongCount;
    }

    private uint _rows, _hairStyles;

    private void AddBooth()
    {
        uint confirm = _game.Symbols.Address("sText_Confirm"), color = _game.Symbols.Address("gStringVar4");
        uint failure = (uint)_game.Ids.Tables["songs"]["SE_FAILURE"], select = (uint)_game.Ids.Tables["songs"]["SE_SELECT"];
        _rows = _game.Symbols.Address("sRows");
        _hairStyles = _game.Symbols.Address("sHairStyles");

        _game.Functions.Wrap("DrawMenu", (ctx, _) => { if (Me.InGarage) DrawGarageMenu(ctx); else DrawBoothMenu(ctx, Me); });
        _game.Functions.Wrap("ChangeStyle", (ctx, next) =>
        {
            var p = Me;
            int by = (int)ctx.Argument(0);
            if (!p.InGarage && MenuRow(ctx) is int row && (row == p.CostumeRow || row == p.TrailRow))
            {
                _game.Functions.Call(ctx, "PlaySE", select);
                if (row == p.CostumeRow) p.EditCostume = (p.EditCostume + OfferedCostumes + 1 + by) % (OfferedCostumes + 1);
                else p.EditTrail = (p.EditTrail + OfferedTrails + 1 + by) % (OfferedTrails + 1);
                _game.Functions.Call(ctx, "UpdateCharacter");
                _game.Functions.Call(ctx, "DrawMenu");
                return;
            }
            if (p.InGarage && MenuRow(ctx) == p.WaterRow)
            {
                _game.Functions.Call(ctx, "PlaySE", select);
                p.EditWater = (p.EditWater + WaterNames.Length + by) % WaterNames.Length;
                _game.Functions.Call(ctx, "UpdateCharacter");
                _game.Functions.Call(ctx, "DrawMenu");
                return;
            }
            if (p.InGarage || !IsWingsRow(ctx, p)) { next(); return; }
            _game.Functions.Call(ctx, "PlaySE", select);
            p.EditWings = (p.EditWings + Wings.Length + by) % Wings.Length;
            _game.Functions.Call(ctx, "UpdateCharacter");
            _game.Functions.Call(ctx, "DrawMenu");
        });
        _game.Functions.Wrap("AddTextPrinterParameterized3", (ctx, next) =>
        {
            var p = Me;
            uint text = ctx.Argument(6);
            if (ctx.Read32(_booth) == 0 || ctx.Argument(0) != MessageWindow) { next(); return; }
            if (p.Help == 0) (p.Help, p.TextColors) = (text, ctx.Argument(4));
            string? instead = text == color && (p.InGarage || IsWingsRow(ctx, p)) ? $"{(!p.InGarage ? "BACK" : MenuRow(ctx) == p.ColorRow ? "RIDE" : "BODY")} color\nA: OK   B: Back"
                : text == confirm && p.InGarage ? "Take this one?" : null;
            if (instead is null) { next(); return; }
            _game.Functions.Call(ctx, "AddTextPrinterParameterized3", MessageWindow, NormalFont, ctx.Argument(2), ctx.Argument(3), ctx.Argument(4), SkipDraw, Text(instead));
        });

        _game.Functions.Wrap("CB2_Booth", (ctx, next) =>
        {
            var p = Me;
            uint booth = ctx.Read32(_booth), keys = _main + _keys;
            string? locked = LockedText(ctx, p, booth);
            bool isTaking = false;
            if (ctx.Read8(booth + BoothState) == StateMenu && !p.InGarage && p.LongRow >= 0 && (ctx.Read16(_main + _repeatedKeys) & (KeysUp | KeysDown)) != 0)
            {
                // Like the game, a move takes the frame: no other key counts in it
                int by = (ctx.Read16(_main + _repeatedKeys) & KeysUp) != 0 ? -1 : 1;
                ushort others = KeysA | KeysB | KeysLeft | KeysRight | KeysUp | KeysDown | KeysL | KeysR;
                ctx.Write16(keys, (ushort)(ctx.Read16(keys) & ~others));
                ctx.Write16(_main + _repeatedKeys, (ushort)(ctx.Read16(_main + _repeatedKeys) & ~others));
                _game.Functions.Call(ctx, "PlaySE", select);
                p.LongRow = (p.LongRow + p.LongCount + by) % p.LongCount;
                _game.Functions.Call(ctx, "DrawMenu");
            }
            if (ctx.Read8(booth + BoothState) == StateMenu && (ctx.Read16(keys) & KeysA) != 0)
            {
                bool isIgnored = false;
                if (CurrentRow(ctx, booth) == RowDone)
                {
                    isIgnored = locked is not null;                 // it can't be kept
                    if (isIgnored) _game.Functions.Call(ctx, "PlaySE", failure);
                    else if (p.InGarage && !HasVehicle(p.EditVehicle)) isTaking = true;
                }
                else if (!p.InGarage && IsWingsRow(ctx, p)) isIgnored = Wings[p.EditWings] is not { HasColor: true };
                else if (!p.InGarage && CurrentRow(ctx, booth) == RowHat) isIgnored = Find(Hats, GameHats, ctx.Read8(booth + BoothLook + Hat)) is { HasColor: false };
                if (isIgnored) ctx.Write16(keys, (ushort)(ctx.Read16(keys) & ~1));
            }
            uint mark = booth + BoothLook + IsOriginal;
            ctx.Write8(mark, (byte)(ctx.Read8(mark) | Edited));

            // In a new game the booth asks before it closes, which is how the garage asks too
            if (isTaking) ctx.Write8(booth + BoothIsNewGame, 1);
            next();
            if (IsMarked(ctx.Read8(SavedLook + IsOriginal))) { if (p.InGarage) KeepVehicle(ctx, p); else KeepWings(ctx, p); }
            booth = ctx.Read32(_booth);
            if (booth == 0) { p.InGarage = p.InBooth = false; p.Help = 0; p.Shown = null; p.LongRow = -1; return; }
            if (isTaking) ctx.Write8(booth + BoothIsNewGame, 0);

            if (ctx.Read8(booth + BoothState) != StateMenu) { p.Shown = null; return; } // the game shows its help again afterwards
            locked = LockedText(ctx, p, booth);
            if (locked == p.Shown) return;
            p.Shown = locked;
            _game.Functions.Call(ctx, "FillWindowPixelBuffer", MessageWindow, 0x11);
            _game.Functions.Call(ctx, "AddTextPrinterParameterized3", MessageWindow, NormalFont, 4, 0, p.TextColors, SkipDraw, locked is null ? p.Help : Text(locked));
            _game.Functions.Call(ctx, "CopyWindowToVram", MessageWindow, 2);
        });
    }

    // 0xFF is a choice that was never made
    private static bool IsMarked(byte value) => value != 0xFF && (value & Edited) != 0;

    private int MenuRow(GuestContext ctx) => Me.LongRow >= 0 ? Me.LongRow : ctx.Read8(ctx.Read32(_booth) + BoothRow);

    private static byte CurrentRow(GuestContext ctx, uint booth) => ctx.Read8(booth + BoothRows + ctx.Read8(booth + BoothRow));

    private void OpenBooth(GuestContext ctx, Player p)
    {
        p.InBooth = true;
        p.WingsSlot = -1;
        p.LongRow = -1;
        p.HasSmall = false;
        Reserve(p);
        uint booth = ctx.Read32(_booth), mark = booth + BoothLook + IsOriginal;
        ctx.Write8(mark, (byte)((ctx.Read8(mark) == 1 ? 1 : 0) | Edited));
        RememberHoliday();
        var state = ReadState();
        (p.EditWings, p.EditWingsColor, p.EditCostume, p.EditTrail) = ctx.Read8(booth + BoothIsNewGame) != 0
            ? p.NewGameWings ?? (0, OriginalColor, 0, 0) : (state.Wings, state.WingsColor, state.Costume, state.Trail);
    }

    /// <summary>
    /// The row for wings stands in for one that these clothes don't have, and its color is kept in that row's choice until the
    /// booth closes.
    /// </summary>
    private void UseWingsSlot(GuestContext ctx, Player p)
    {
        uint look = ctx.Read32(_booth) + BoothLook;
        int slot = (int)(Choice(ctx, look, Clothes) == 0 ? TrimColor : PantsColor);
        if (slot == p.WingsSlot) { p.EditWingsColor = ctx.Read8(look + (uint)slot); return; }
        if (p.WingsSlot >= 0) ctx.Write8(look + (uint)p.WingsSlot, p.WingsSlotValue);
        (p.WingsSlot, p.WingsSlotValue) = (slot, ctx.Read8(look + (uint)slot));
        ctx.Write8(look + (uint)slot, p.EditWingsColor);
    }

    private bool IsWingsRow(GuestContext ctx, Player p) =>
        p.InBooth && CurrentRow(ctx, ctx.Read32(_booth)) == (p.WingsSlot == TrimColor ? RowTrim : RowBottom);

    private uint Choice(GuestContext ctx, uint look, uint choice) => _game.Functions.Call(ctx, "ADMG_GetCharacterChoice", look, choice).AsUInt32();

    private void KeepWings(GuestContext ctx, Player p)
    {
        ctx.Write8(SavedLook + IsOriginal, (byte)(ctx.Read8(SavedLook + IsOriginal) & ~Edited));
        if (p.WingsSlot >= 0) ctx.Write8(SavedLook + (uint)p.WingsSlot, p.WingsSlotValue);
        if (ctx.Read8(ctx.Read32(_booth) + BoothIsNewGame) != 0) { p.NewGameWings = (p.EditWings, p.EditWingsColor, p.EditCostume, p.EditTrail); return; }
        var state = ReadState();
        (state.Wings, state.WingsColor, state.Costume, state.Trail) = (p.EditWings, p.EditWingsColor, p.EditCostume, p.EditTrail);
        SaveState();
    }

    private void UpdateBooth(GuestContext ctx, Player p, Action next)
    {
        if (p.InBooth)
        {
            UseWingsSlot(ctx, p);
            if (!p.HasSmall) ReplaceSmall(ctx, p, ctx.Read32(_booth));
        }
        p.Pose = 0;
        try { next(); } finally { p.Pose = -1; }
    }

    /// <summary>The small character, in the middle of a wider sprite when it has no wings.</summary>
    private void ShowBoothSmall(GuestContext ctx, Player p, Action next)
    {
        next();
        if (!p.InBooth) return;
        uint booth = ctx.Read32(_booth);
        byte facing = ctx.Read8(booth + BoothFacing);
        var tiles = new byte[Frame];
        if (p.EditWings != 0 && Choice(ctx, booth + BoothLook, IsOriginal) == 0)
            At(p.Frames + (facing == 0 ? 0u : facing == 2 ? 1u : 2u) * Frame, (int)Frame).CopyTo(tiles);
        else
        {
            var narrow = new byte[Frame / 2];
            ctx.ReadBytes(booth + BoothTiles + 2 * Picture, narrow);
            for (int row = 0; row < 4; row++) narrow.AsSpan(row * 64, 64).CopyTo(tiles.AsSpan(row * 128 + 32));
        }
        Write(p.Small, tiles);
        RecordPicture(ctx, SmallMade, booth + BoothLook, p.Small, (int)Frame);
        _game.Functions.Call(ctx, "StartSpriteAnim", Sprite(ctx, booth, 2), facing == 3 ? 1u : 0u);
    }

    /// <summary>Why what's chosen can't be kept, for the row the cursor is on. On DONE, it's for everything that's chosen.</summary>
    private string? LockedText(GuestContext ctx, Player p, uint booth)
    {
        byte row = CurrentRow(ctx, booth);
        if (p.InGarage)
        {
            bool isWater = MenuRow(ctx) == p.WaterRow || MenuRow(ctx) == p.ColorRow;
            string? bike = !(row == RowDone || (row == RowLook && !isWater)) || HasVehicle(p.EditVehicle) ? null
                : p.EditVehicle == Sleigh ? $"Play in {Months[SleighMonth - 1]}\nto ride this."
                : ReadState().Unspent == 0 ? "Beat the ELITE FOUR with\na new team to ride this." : null;
            return bike ?? (row == RowDone || MenuRow(ctx) == p.WaterRow ? WaterLock(ctx, p.EditWater) : null);
        }
        uint look = booth + BoothLook;
        if ((ctx.Read8(look + IsOriginal) & ~Edited) == 1) return null;
        bool isDone = row == RowDone;
        string? text = null;
        if (isDone || row == RowHat) text = Find(Hats, GameHats, ctx.Read8(look + Hat)) is { } hat ? LockText(ctx, hat) : null;
        if (text is null && (isDone || row == RowEyes)) text = Find(Glasses, GameEyes, ctx.Read8(look + Eyes)) is { } glasses ? LockText(ctx, glasses) : null;
        if (text is null && (isDone || IsWingsRow(ctx, p))) text = Wings[p.EditWings] is { } wings ? LockText(ctx, wings) : null;
        if (text is null && (isDone || MenuRow(ctx) == p.CostumeRow) && p.EditCostume != 0) text = LockText(ctx, Costumes[p.EditCostume - 1]);
        if (text is null && (isDone || MenuRow(ctx) == p.TrailRow) && p.EditTrail != 0) text = LockText(ctx, Trails[p.EditTrail - 1]);
        return text;
    }

    private void DrawBoothMenu(GuestContext ctx, Player p)
    {
        uint booth = ctx.Read32(_booth), look = booth + BoothLook;
        UseWingsSlot(ctx, p);
        uint C(uint choice) => Choice(ctx, look, choice);
        uint clothes = C(Clothes), hat = C(Hat), hair = C(Hair), gender = C(0);
        bool isGirl = gender == 1, isOriginal = C(IsOriginal) != 0;
        byte wingsRow = p.WingsSlot == TrimColor ? RowTrim : RowBottom;
        bool hasTie = hair < Bald && ctx.Read8(_hairStyles + hair * 8 + 4) != 0;
        bool hasTrim = Find(Hats, GameHats, hat) is { } own ? own.HasTrim : ctx.Read8(HatNames(p) + hat * 8 + 4) != 0;

        List<byte> rows = isOriginal ? [RowLook] : [RowLook, RowSkin, RowEyes, RowHair];
        if (!isOriginal)
        {
            if (hasTie) rows.Add(RowHairTie);
            rows.Add(RowHat);
            if (hasTrim) rows.Add(RowHatTrim);
            rows.Add(RowTop);
            if (clothes == 1 || (clothes == 2 && !isGirl)) rows.Add(RowTrim);
            rows.Add(RowGloves);
            if (clothes == 0) rows.AddRange([RowBottom, RowShoes]);
            rows.AddRange([RowBag, wingsRow, RowLook, RowLook]);
        }
        (p.CostumeRow, p.TrailRow) = isOriginal ? (-1, -1) : (rows.Count - 2, rows.Count - 1);
        rows.Add(RowDone);
        int row = p.LongRow >= 0 ? p.LongRow : ctx.Read8(booth + BoothRow);
        row = Math.Min(row, rows.Count - 1);                        // a change can hide rows
        bool isLong = rows.Count > GameRows;
        (p.LongRow, p.LongCount) = isLong ? (row, rows.Count) : (-1, 0);
        byte[] gameRows = isLong ? [.. rows.Take(GameRows - 1), rows[Math.Max(row, GameRows - 1)]] : [.. rows];
        ctx.WriteBytes(booth + BoothRows, gameRows);
        ctx.Write8(booth + BoothRowCount, (byte)gameRows.Length);
        ctx.Write8(booth + BoothRow, (byte)Math.Min(row, GameRows - 1));

        int first = ctx.Read8(booth + BoothFirstRow);
        first = Math.Clamp(first, row - (int)VisibleRows + 1, row);
        first = Math.Min(first, Math.Max(rows.Count - (int)VisibleRows, 0));
        ctx.Write8(booth + BoothFirstRow, (byte)first);

        void Call(string name, params uint[] arguments) => _game.Functions.Call(ctx, name, arguments);
        void Print(uint font, uint x, uint y, uint text) => Call("AddTextPrinterParameterized3", MenuWindow, font, x, y, TextColors(), SkipDraw, text);
        uint Width(uint font, uint text) => (uint)_game.Functions.Call(ctx, "GetStringWidth", font, text, 0).AsInt32();

        Call("DrawStdFrameWithCustomTileAndPalette", MenuWindow, 0, 1, 13);
        Call("FillWindowPixelBuffer", MenuWindow, 0x11);
        for (int i = 0; i < VisibleRows && first + i < rows.Count; i++)
        {
            byte id = rows[first + i];
            bool isWings = id == wingsRow && first + i == rows.Count - 4; // the stand-in is never shown as itself too
            int at = first + i;
            bool isCostume = at == p.CostumeRow, isTrail = at == p.TrailRow;
            uint y = (uint)i * 16, right = 116, name = isWings ? Text("BACK") : isCostume ? Text("COSTUME") : isTrail ? Text("TRAIL") : ctx.Read32(_rows + id * 8u), color = ctx.Read8(_rows + id * 8u + 5);
            uint value = isWings ? Text(Wings[p.EditWings]?.Name ?? "NONE")
                : isCostume ? Text(p.EditCostume == 0 ? "NONE" : Costumes[p.EditCostume - 1].Name)
                : isTrail ? Text(p.EditTrail == 0 ? "NONE" : Trails[p.EditTrail - 1].Name) : id switch
            {
                RowLook => Text(!isOriginal ? "CUSTOM" : isGirl ? "MAY" : "BRENDAN"),
                RowEyes => Find(Glasses, GameEyes, C(Eyes)) is { } glasses ? Text(glasses.Name) : ctx.Read32(_eyeNames + C(Eyes) * 4),
                RowHair when hair < Bald => ctx.Read32(_hairStyles + hair * 8),
                RowHat => Find(Hats, GameHats, hat) is { } mine ? Text(mine.Name) : ctx.Read32(HatNames(p) + hat * 8),
                RowTop => Text(clothes == 0 ? "T-SHIRT" : clothes == 1 ? "GI" : isGirl ? "DRESS" : "APRON"),
                RowBottom => Text("PANTS"),
                RowShoes => Text("SIMPLE"),
                _ => 0,
            };
            Print(NormalFont, 7, y, name);
            if (color != NoChoice && (id != RowHat || (hat != 0 && Find(Hats, GameHats, hat) is not { HasColor: false })) && (!isWings || Wings[p.EditWings] is { HasColor: true }))
            {
                uint rgb = isWings && p.EditWingsColor == OriginalColor ? p.EditWings == Cape ? _game.Functions.Call(ctx, "ADMG_GetCharacterColor", color, 0).AsUInt32() : WingsColors[4] : _game.Functions.Call(ctx, "ADMG_GetCharacterColor", color, C(color)).AsUInt32();
                Write(p.Standing + 796, BitConverter.GetBytes(rgb));
                Call("LoadPalette", p.Standing + 796, 160 + 6 + (uint)i, 2);
                Call("FillWindowPixelRect", MenuWindow, 0x44, right - 11, y + 3, 10, 11);
                Call("FillWindowPixelRect", MenuWindow, (uint)(6 + i) * 0x11, right - 10, y + 4, 8, 9);
                right -= 14;
            }
            if (value == 0) continue;
            uint font = _game.Functions.Call(ctx, "GetFontIdToFit", value, NormalFont, 0, right - 11 - Width(NormalFont, name)).AsUInt32();
            Print(font, right - Width(font, value), y, value);
        }
        Print(NormalFont, 0, (uint)(row - first) * 16, _game.Symbols.Address("gText_SelectorArrow2"));
        Call("CopyWindowToVram", MenuWindow, 3);
        Call("DrawArrow", 4, first != 0 ? 1u : 0u, 4);
        Call("DrawArrow", 5, first + VisibleRows < rows.Count ? 1u : 0u, 12);
    }

    private uint HatNames(Player p)
    {
        Prepare(p);
        return p.HatNames;
    }
}
