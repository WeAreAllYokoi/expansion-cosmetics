using System.Runtime.CompilerServices;
using ADMG101.ModApi;
using ADMG101.ModApi.Descriptors;
using ADMG101.ModApi.Guest;
using EmeraldExpansion.Sdk;

namespace CharacterItems;

/// <summary>More hats, glasses and vehicles for created characters, a garage to choose vehicles in, and what unlocks them.</summary>
public sealed partial class ItemsMod : IMod
{
    // CharacterChoice
    private const uint Eyes = 2, Hair = 4, Hat = 6, BagColor = 16, IsOriginal = 17;
    private const int LookSize = 18;

    // struct CharacterBooth, CharacterGraphics and Drawing in build 45, which have no published layout
    private const uint BoothLook = 4, BoothState = 24, BoothIsNewGame = 25, BoothRows = 26, BoothRowCount = 40, BoothRow = 41, BoothFirstRow = 42,
        BoothFacing = 43, BoothSprites = 46, BoothTiles = 76;
    private const uint GraphicsIsDrawn = 20, DrawingFrontHair = 196, DrawingColors = 292, DrawingColorCount = 548;

    /// <summary>What the mod keeps for one player's game: a game server runs many at once.</summary>
    private sealed partial class Player
    {
        public readonly Dictionary<string, uint> Texts = [];
    }

    /// <summary>Where struct Sprite's fields are, from the game's layout: its size changes between builds.</summary>
    private sealed class SpriteFields(StructLayout sprite)
    {
        public readonly uint Size = (uint)sprite.Size, Anims = At(sprite, "anims"), Images = At(sprite, "images"), Template = At(sprite, "template"),
            X = At(sprite, "x"), Y = At(sprite, "y"), X2 = At(sprite, "x2"), Y2 = At(sprite, "y2"), AnimNum = At(sprite, "animNum"),
            AnimCmd = At(sprite, "animCmdIndex"), SheetStart = At(sprite, "sheetTileStart");
        public readonly (uint At, byte Mask) InUse = Bit(sprite, "inUse"), OffsetEnabled = Bit(sprite, "coordOffsetEnabled"),
            AnimBeginning = Bit(sprite, "animBeginning");

        private static uint At(StructLayout sprite, string field) => (uint)sprite[field].Offset;
        // The byte that holds the bit, however wide the load the layout gives it in
        private static (uint, byte) Bit(StructLayout sprite, string field) =>
            ((uint)(sprite[field].Offset + sprite[field].BitShift / 8), (byte)(1 << sprite[field].BitShift % 8));
    }

    // struct SpriteTemplate, which has no published layout: seven words, then the flags and freeFunction since build 45
    private const int SpriteTemplateSize = 36;

    /// <summary>Keys for scripted test runs, in a test build only (Test.cs).</summary>
    partial void AddTests();

    private readonly ConditionalWeakTable<object, Player> _players = [];
    // aislop-ignore-next-line ai-slop/csharp-null-forgiving -- set in Load, before the game runs any of the mod's hooks
    private ExpansionGame _game = null!;
    // aislop-ignore-next-line ai-slop/csharp-null-forgiving -- set in Load, before the game runs any of the mod's hooks
    private Mod _mod = null!;
    // aislop-ignore-next-line ai-slop/csharp-null-forgiving -- set in Load, before the game runs any of the mod's hooks
    private SpriteFields _sprite = null!;
    private uint _booth, _main, _keys, _repeatedKeys, _block2, _look, _gender;

    // While a player's picture is being made again, Remote.cs's inputs stand in for the player: that's a picture for a
    // character this game isn't playing
    private Player Me => t_inputs ?? _players.GetValue(Guest.Machine.Current, _ => new Player());

    public void Load(Mod mod)
    {
        _mod = mod;
        var game = _game = ExpansionSdk.Attach(mod);
        game.Config.ConfigureNamed("OW_CHARACTER_CREATION", "TRUE");
        _booth = game.Symbols.Address("sBooth");
        _main = game.Symbols.Address("gMain");
        _keys = (uint)game.Layout.Struct("Main")["newKeys"].Offset;
        _repeatedKeys = (uint)game.Layout.Struct("Main")["newAndRepeatedKeys"].Offset;
        _block2 = game.Symbols.Address("gSaveBlock2Ptr");
        _look = (uint)game.Layout.Struct("SaveBlock2")["characterLook"].Offset;
        _gender = (uint)game.Layout.Struct("SaveBlock2")["playerGender"].Offset;
        _sprite = new SpriteFields(game.Layout.Struct("Sprite"));

        AddItems();
        AddVehicles();
        AddRides();
        AddCostumes();
        AddTrails();
        AddWings();
        AddBooth();
        AddGarage();
        AddEliteFour();
        AddWater();
        AddRemote();
        AddTests();
    }

    private uint SavedLook => Guest.Memory.Read32(_block2) + _look;
    private byte Gender => t_inputs is { } inputs ? inputs.GenderChoice : Guest.Memory.Read8(Guest.Memory.Read32(_block2) + _gender);

    private static byte[] Resource(string name)
    {
        using var stream = typeof(ItemsMod).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"{name} isn't in the mod.");
        byte[] all = new byte[stream.Length];
        stream.ReadExactly(all);
        return all;
    }

    private static byte[] Words(params uint[] values) => [.. values.SelectMany(BitConverter.GetBytes)];

    /// <summary>Memory of the mod's own that the game can read.</summary>
    private static uint Store(ReadOnlySpan<byte> bytes)
    {
        uint at = Guest.Machine.NativeMemory.Allocate(bytes.Length, "character-items");
        Write(at, bytes);
        return at;
    }

    /// <summary>Writes to the game's data or the mod's own memory. Each player's game has its own copy of both.</summary>
    private static void Write(uint address, ReadOnlySpan<byte> bytes) => bytes.CopyTo(At(address, bytes.Length));

    private static Span<byte> At(uint address, int length) =>
        Guest.Machine.NativeMemory.TryGetSpan(address, length, out var span) || Guest.Memory.TryGetGameData(address, length, out span)
            ? span : throw new InvalidOperationException($"0x{address:X8} can't be written.");

    private uint Text(string text)
    {
        var texts = Me.Texts;
        if (texts.TryGetValue(text, out uint at)) return at;
        static byte Letter(char c) => c switch
        {
            >= 'A' and <= 'Z' => (byte)(c - 'A' + 0xBB), >= 'a' and <= 'z' => (byte)(c - 'a' + 0xD5),
            'é' => 0x1B, '\'' => 0xB4, '-' => 0xAE, ' ' => 0x00, '\n' => 0xFE, '.' => 0xAD, '?' => 0xAC, ':' => 0xF0, _ => throw new ArgumentException($"No letter for '{c}'."),
        };
        return texts[text] = Store([.. text.Select(Letter), 0xFF]);
    }

    /// <summary>Changes data while <paramref name="action"/> runs.</summary>
    private static void With(uint address, byte[] bytes, Action action)
    {
        byte[] before = At(address, bytes.Length).ToArray();
        Write(address, bytes);
        try { action(); }
        finally { Write(address, before); }
    }
}
