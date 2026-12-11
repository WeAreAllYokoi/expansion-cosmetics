using ADMG101.ModApi.Guest;

namespace CharacterItems;

public sealed partial class ItemsMod
{
    /// <summary>Keys for the scripted tests, when CHARACTER_ITEMS_TEST is set: L counts a Hall of Fame win, R makes the Elite Four's teams, B rides.</summary>
    private sealed class Keys { public int Last, Ride; public uint Direction = 1; public bool HoldsB, WasHolding, IsStepping; }

    partial void AddTests() => Test.Add(this);

    private static class Test
    {
        public static void Add(ItemsMod m)
        {
            if (Environment.GetEnvironmentVariable("CHARACTER_ITEMS_TEST") is null) return;
            m._game.Config.ConfigureNamed("OW_ENABLE_DNS", "FALSE");
            var players = new System.Runtime.CompilerServices.ConditionalWeakTable<object, Keys>();
            m._game.Functions.Wrap("PlayerStep", (ctx, next) =>
            {
                var k = players.GetValue(Guest.Machine.Current, _ => new Keys());
                if (k.IsStepping || !k.HoldsB) { k.WasHolding = k.HoldsB; next(); return; }
                k.IsStepping = true;
                try { m._game.Functions.Call(ctx, "PlayerStep", ctx.Argument(0), ctx.Argument(1) | (k.WasHolding ? 0u : 2u), ctx.Argument(2) | 2u); } finally { (k.IsStepping, k.WasHolding) = (false, true); }
            });
            uint parties = m._game.Symbols.Address("gParties");
            m._game.Functions.HookReturn("CB2_Overworld", ctx =>
            {
                var k = players.GetValue(Guest.Machine.Current, _ => new Keys());
                int now = Guest.Memory.Read16(m._main + m._keys), pressed = now & ~k.Last;
                k.Last = now;
                if (Environment.GetEnvironmentVariable("CHARACTER_ITEMS_TEST") == "2")
                {
                    if ((pressed & 0x200) != 0)
                    {
                        (m.ReadState().Vehicle, m.ReadState().Owned) = (m.ReadState().Vehicle % 3 + 1, 14);
                        m.SaveState();
                        m._game.Functions.Call(ctx, "SetPlayerAvatarTransitionFlags", 1);
                        m._game.Functions.Call(ctx, "SetPlayerAvatarTransitionFlags", 4);
                    }
                    if ((pressed & 0x30) != 0) k.Direction = (pressed & 0x20) != 0 ? 3u : 4u;
                    if ((pressed & 0xC0) != 0) k.Direction = (pressed & 0x40) != 0 ? 2u : 1u;
                    if ((pressed & 0x100) != 0) m._game.Functions.Call(ctx, "PlayerIdleWheelie", k.Direction);
                    if ((pressed & 2) != 0) m._game.Functions.Call(ctx, "PlayerStandingHoppingWheelie", k.Direction);
                    return;
                }
                if (Environment.GetEnvironmentVariable("CHARACTER_ITEMS_TEST") == "5")
                {
                    // R puts on the next of CHARACTER_ITEMS_LOOKS, such as "hat=16 back=3|vehicle=5 ride=4". Numbers are the look's choices.
                    if ((pressed & 0x200) != 0) k.HoldsB = !k.HoldsB;   // L holds B down, or lets it go
                    if ((pressed & 0x104) == 0) return;
                    string[] looks = (Environment.GetEnvironmentVariable("CHARACTER_ITEMS_LOOKS") ?? throw new InvalidOperationException("Test mode 5 needs CHARACTER_ITEMS_LOOKS.")).Split('|');
                    var state = m.ReadState();
                    foreach (string part in looks[k.Ride++ % looks.Length].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                        PutOn(m, ctx, state, part.Split('=')[0], int.Parse(part.Split('=')[1]));
                    // The test's look goes into the mod's data, as the booth and the garage save theirs,
                    // so the game's next save keeps it
                    m.SaveState();
                    return;
                }
                if (Environment.GetEnvironmentVariable("CHARACTER_ITEMS_TEST") == "4")
                {
                    // Every other pose: surfing, fishing, watering, and throwing a Poké Ball
                    if ((pressed & 0xF0) != 0) k.Direction = (pressed & 0x80) != 0 ? 1u : (pressed & 0x40) != 0 ? 2u : (pressed & 0x20) != 0 ? 3u : 4u;
                    if ((pressed & 0x200) == 0) return;
                    // The game stops the player's steps before it throws a ball
                    var (call, argument) = new (string, uint)[] { ("SetPlayerAvatarFieldMove", 0), ("SetPlayerAvatarTransitionFlags", 1), ("SetPlayerAvatarFishing", k.Direction), ("SetPlayerAvatarTransitionFlags", 1), ("SetPlayerAvatarWatering", k.Direction), ("SetPlayerAvatarTransitionFlags", 1), ("SetPlayerAvatarTransitionFlags", 8), ("SetPlayerAvatarTransitionFlags", 1) }[k.Ride++ % 8];
                    ctx.Write8(m._game.Symbols.Address("gPlayerAvatar") + (uint)m._game.Layout.Struct("PlayerAvatar")["preventStep"].Offset, (byte)(call == "SetPlayerAvatarFieldMove" ? 1 : 0));
                    if (call == "SetPlayerAvatarFieldMove") m._game.Functions.Call(ctx, call); else m._game.Functions.Call(ctx, call, argument);
                    return;
                }
                if (Environment.GetEnvironmentVariable("CHARACTER_ITEMS_TEST") == "3")
                {
                    if ((pressed & 0x200) != 0) m._game.Functions.Call(ctx, "GameClear");
                    return;
                }
                if ((pressed & 0x200) != 0) { m.CountWin(); m._mod.Log.Info($"wins {m.ReadState().Wins}, unspent {m.ReadState().Unspent}, winners {m.ReadState().Winners.Count}"); }
                if ((pressed & 2) != 0) m._game.Functions.Call(ctx, "SetPlayerAvatarTransitionFlags", k.Ride++ % 2 == 0 ? 2u : 1u);
                if ((pressed & 0x100) != 0)
                    foreach (string t in EliteFourTrainers)
                    {
                        uint enemy = m._game.EnemyParty.Address;
                        m._game.Functions.Call(ctx, "CreateNPCTrainerParty", enemy, (uint)m._game.Ids.Trainers[t]);
                        m._mod.Log.Info($"{t} levels {string.Join(" ", Enumerable.Range(0, 6).Select(i => m._game.EnemyParty.Read(i)).Where(q => q.HasSpecies).Select(q => q.Level))}");
                    }
            });
        }

        /// <summary>One key of a test look: an item, a vehicle or water ride, an action, or one of the look's choices by number.</summary>
        private static void PutOn(ItemsMod m, GuestContext ctx, State state, string name, int value)
        {
            uint avatar = m._game.Symbols.Address("gPlayerAvatar"), preventStep = avatar + (uint)m._game.Layout.Struct("PlayerAvatar")["preventStep"].Offset;
            switch (name)
            {
                case "back": (state.Wings, state.WingsColor) = (value, OriginalColor); break;
                case "backcolor": state.WingsColor = (byte)value; break;
                case "costume": state.Costume = value; break;
                case "trail": state.Trail = value; break;
                case "water": state.Water = value; break;
                case "watercolor": state.WaterColor = (byte)value; break;
                case "vehicle": (state.Vehicle, state.Owned) = (value, 0xFF); break;
                case "body": state.Colors[state.Vehicle] = (byte)value; break;
                case "cute":                                        // the game giving a contest's ribbon: value 1 is a Cute Master Rank win
                    var sym = m._game.Symbols;
                    ctx.Write8(sym.Address("gContestPlayerMonIndex"), 0);
                    ctx.Write8(sym.Address("gContestFinalStandings"), 0);
                    ctx.Write16(sym.Address("gSpecialVar_ContestCategory"), (ushort)(value == 1 ? 2 : 0));
                    ctx.Write16(sym.Address("gSpecialVar_ContestRank"), 3);
                    m._game.Functions.Call(ctx, "GiveMonContestRibbon");
                    m._mod.Log.Info($"contest ribbon given, won cute: {(m.ReadState().Done & WonCute) != 0}");
                    break;
                case "act":
                    ctx.Write8(preventStep, (byte)(value == 3 ? 1 : 0));
                    if (value == 1) m._game.Functions.Call(ctx, "SetPlayerAvatarFishing", 1);
                    else if (value == 2) m._game.Functions.Call(ctx, "SetPlayerAvatarWatering", 2);
                    else m._game.Functions.Call(ctx, "SetPlayerAvatarFieldMove");
                    break;
                case "ride" when (ctx.Read8(avatar) & Surfing) != 0:
                    // already surfing: the ride's picture is made again, as surfing from the shore would
                    var objectEvent = m._game.Layout.Struct("ObjectEvent");
                    uint holder = m._game.Symbols.Address("gObjectEvents") + ctx.Read8(avatar + (uint)m._game.Layout.Struct("PlayerAvatar")["objectEventId"].Offset) * (uint)objectEvent.Size;
                    m._game.Functions.Call(ctx, "DestroySprite", m._game.Symbols.Address("gSprites") + ctx.Read8(holder + (uint)objectEvent["fieldEffectSpriteId"].Offset) * m._sprite.Size);
                    m._game.Functions.Call(ctx, "SetPlayerAvatarTransitionFlags", 1);
                    m._game.Functions.Call(ctx, "SetPlayerAvatarTransitionFlags", (uint)value);
                    break;
                case "ride":
                    ctx.Write8(preventStep, 0);
                    m._game.Functions.Call(ctx, "SetPlayerAvatarTransitionFlags", 1);
                    if (value != 1) m._game.Functions.Call(ctx, "SetPlayerAvatarTransitionFlags", (uint)value);
                    break;
                default:
                    ctx.Write8(m.SavedLook + (name switch { "hat" => Hat, "eyes" => Eyes, "hair" => Hair, "original" => IsOriginal, _ => uint.Parse(name) }), (byte)value);
                    break;
            }
        }
    }
}
