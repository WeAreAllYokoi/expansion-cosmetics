// aislop-ignore-file ai-slop/csharp-sync-over-async -- ctx.Result and call.Result are the hooked function's return value, not a Task
using ADMG101.ModApi.Guest;

namespace CharacterItems;

// The game's tables of parts have a fixed length, so an item of this mod borrows an entry while the game draws a head, and the
// entry is put back afterwards.
public sealed partial class ItemsMod
{
    private const uint GameHats = 13, GameEyes = 8, Bald = 30;      // the first number after the game's own styles
    private const uint SheetWidth = 104, EyesWidth = 80, TopRow = SheetWidth / 8 * 32, PartSize = 12;

    /// <summary>HasColor: the player picks its color. HidesFrontHair: for hair that would be drawn over the hat. Month: the holiday's, for holiday items. Use: what the player does with it. KeepsBackHair: the hair behind the head shows too, which the game hides under a hat.</summary>
    private sealed record Item(string Name, string Setting, bool HasTrim = false, bool HidesHair = false, bool HasColor = true, bool KeepsBackHair = false, bool HidesFrontHair = false, int Month = 0, string Use = "wear");

    private static readonly Item[] Hats =
    [
        new("WIZARD HAT", "wizard-hat", HasTrim: true), new("MOTO HELMET", "moto-helmet", HasTrim: true, HidesHair: true),
        new("FROG HOOD", "frog-hood", HidesHair: true), new("SPACE HELMET", "space-helmet", HidesFrontHair: true),
        new("MINER HELMET", "miner-helmet", HasTrim: true, KeepsBackHair: true),
        new("FLOWER CROWN", "flower-crown", HasColor: false, KeepsBackHair: true),
    ];
    private static readonly Item[] Glasses = [new("VISOR", "visor"), new("GOGGLES", "goggles"), new("DIVE MASK", "dive-mask")];

    private sealed partial class Player
    {
        public bool IsBorrowing;
        public bool IsHatless;                                      // the game is loading the hair as if there were no hat
        public readonly List<(uint Address, byte[] Bytes)> Borrowed = [];
        public uint HatTable, HatNames;                             // two tables are named sHats, so they're found by what's in them
        public readonly Dictionary<Item, (uint Palette, uint Tiles, uint Mask)> Art = [];
    }

    private uint _eyesTable, _eyeNames;

    private static Item? Find(Item[] items, uint first, uint value) => value >= first && value - first < items.Length ? items[value - first] : null;

    private void AddItems()
    {
        _eyesTable = _game.Symbols.Address("sEyes");
        _eyeNames = _game.Symbols.Address("sEyeNames");

        _game.Functions.Wrap("ADMG_GetCharacterChoiceCount", (ctx, next) =>
        {
            uint choice = ctx.Argument(0);
            next();
            if (choice == Hat) ctx.Result += (uint)Hats.Length;
            else if (choice == Eyes) ctx.Result += (uint)Glasses.Length;
            else if (choice == IsOriginal && Me.InGarage) ctx.Result = VehicleCount;
        });
        _game.Functions.Wrap("ADMG_GetCharacterChoice", (ctx, next) =>
        {
            uint look = ctx.Argument(0), choice = ctx.Argument(1);
            next();
            if (choice is not (Hat or Eyes or Hair or IsOriginal)) return;
            var p = Me;
            uint value = ctx.Read8(look + choice);
            if (choice == Hat && p.IsHatless) ctx.Result = 0;
            else if (choice == IsOriginal)
            {
                if ((p.InGarage || p.InBooth) && look == ctx.Read32(_booth) + BoothLook) ctx.Result = value & ~(uint)Edited;
            }
            else if (choice == Hat && p.IsBorrowing && p.Hood is { } hood) ctx.Result = Borrow(p, hood);
            else if (choice == Hat && Find(Hats, GameHats, value) is { } hat)
                ctx.Result = !p.IsBorrowing ? value : Borrow(p, hat);
            else if (choice == Eyes && Find(Glasses, GameEyes, value) is { } glasses)
                ctx.Result = !p.IsBorrowing ? value : Borrow(p, glasses);
            else if (choice == Hair && p.IsBorrowing && Find(Hats, GameHats, ctx.Read8(look + Hat)) is { HidesHair: true })
                ctx.Result = Bald;
        });
        _game.Functions.Wrap("LoadHead", (ctx, next) =>
        {
            var p = Me;
            uint drawing = ctx.Argument(0);
            if (p.IsHatless) { next(); return; }
            // Loading the head without a hat first leaves the hair behind the head loaded
            int costume = CurrentCostume(p);
            p.Hood = costume != 0 && !p.IsPicture && !p.InGarage && !p.IsOriginalRider ? Costumes[costume - 1] : null;
            var hat = p.Hood ?? Find(Hats, GameHats, ctx.Read8(ctx.Read32(drawing) + Hat));
            if (hat is { KeepsBackHair: true })
            {
                p.IsHatless = true;
                try { _game.Functions.CallUnvalidated(ctx, "LoadHead", drawing); } finally { p.IsHatless = false; }
            }
            Borrowing(next);
            if (hat is { HidesFrontHair: true }) ctx.Write32(drawing + DrawingFrontHair, 0);
            p.Hood = null;
        });

        // The game draws 20 rows of a hat. The mod's have 8 more above them.
        _game.Functions.Wrap("DrawPart", (ctx, next) =>
        {
            uint part = ctx.Argument(2), tiles = part == 0 ? 0 : ctx.Read32(part);
            var p = Me;
            if (tiles == 0 || !p.Art.Any(a => a.Value.Mask != 0 && a.Value.Tiles + TopRow == tiles)) { next(); return; }
            uint dest = ctx.Argument(0), size = ctx.Argument(1), left = ctx.Argument(4), width = ctx.Argument(6), x = ctx.Argument(8), y = ctx.Argument(9);
            next();
            ctx.Write32(part, tiles - TopRow);
            try { _game.Functions.CallUnvalidated(ctx, "DrawPart", dest, size, part, 0, left, 0, width, 8, x, y - 8); }
            finally { ctx.Write32(part, tiles); }
        });
    }

    private void Borrowing(Action next)
    {
        var p = Me;
        p.IsBorrowing = true;
        try { next(); }
        finally
        {
            for (int i = p.Borrowed.Count - 1; i >= 0; i--) Write(p.Borrowed[i].Address, p.Borrowed[i].Bytes);
            p.Borrowed.Clear();
            p.IsBorrowing = false;
        }
    }

    private static void Put(Player p, uint address, byte[] bytes)
    {
        p.Borrowed.Add((address, At(address, bytes.Length).ToArray()));
        Write(address, bytes);
    }

    /// <summary>Puts the item in an entry of the game's tables, and returns the entry's number.</summary>
    private uint Borrow(Player p, Item item)
    {
        Prepare(p);
        var (palette, tiles, mask) = p.Art[item];
        if (mask == 0)
        {
            Put(p, _eyesTable + 7u * PartSize, Words(tiles, palette, EyesWidth));
            return 7;
        }
        Put(p, p.HatTable, Words(mask, palette, SheetWidth, tiles + TopRow, palette, SheetWidth));
        return 1;
    }

    private void Prepare(Player p)
    {
        if (p.Art.Count != 0) return;
        uint firstMask = _game.Symbols.Address("sHatMaskYakyuCapGfx"), hair = _game.Symbols.Address("sHair"), hairNames = _game.Symbols.Address("sHairStyles");
        for (uint at = hair - 0x400; at < hair; at += 4)
            if (Guest.Memory.Read32(at) == firstMask) { p.HatTable = at; break; }
        byte[] none = [0xC8, 0xC9, 0xC8, 0xBF, 0xFF];               // the first hat's name
        for (uint at = hairNames - 0x800; at < hairNames && p.HatNames == 0; at += 4)
        {
            uint text = Guest.Memory.Read32(at);
            if (Guest.Memory.IsGameData(text, 5) && Enumerable.Range(0, 5).All(i => Guest.Memory.Read8(text + (uint)i) == none[i])) p.HatNames = at;
        }
        if (p.HatTable == 0 || p.HatNames == 0) throw new InvalidOperationException("The game's hats weren't found.");

        byte[] all = Resource("items.bin");
        int next = 0;
        uint Take(uint size) { uint at = Store(all.AsSpan(next, (int)size)); next += (int)size; return at; }
        foreach (var hat in Hats) p.Art[hat] = (Take(32), Take(SheetWidth * 32 / 2), StoreHidden(all.AsSpan(next, (int)SheetWidth * 24 / 2), ref next));
        foreach (var glasses in Glasses) p.Art[glasses] = (Take(32), Take(EyesWidth * 24 / 2), 0);
        for (int i = 0; i < Costumes.Length; i++)
        {
            int at = i * CostumeSize;
            p.Art[Costumes[i]] = (Store(CostumeArt.AsSpan(at, 32)), Store(CostumeArt.AsSpan(at + 32, (int)SheetWidth * 16)), StoreHidden(CostumeArt.AsSpan(at + 32 + (int)SheetWidth * 16, (int)SheetWidth * 12)));
        }
    }

    // The art marks where the hair shows around a hat; the game wants the hair it hides
    private static uint StoreHidden(ReadOnlySpan<byte> shown)
    {
        var hidden = new byte[shown.Length];
        // aislop-ignore-next-line ai-slop/csharp-index-loop -- each byte of hidden comes from the same byte of shown
        for (int i = 0; i < shown.Length; i++)
            hidden[i] = (byte)(((shown[i] & 0x0F) == 0 ? 0x01 : 0) | ((shown[i] & 0xF0) == 0 ? 0x10 : 0));
        return Store(hidden);
    }

    private static uint StoreHidden(ReadOnlySpan<byte> shown, ref int next)
    {
        next += shown.Length;
        return StoreHidden(shown);
    }
}
