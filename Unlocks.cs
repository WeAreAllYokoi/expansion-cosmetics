using ADMG101.ModApi.Guest;

namespace CharacterItems;

public sealed partial class ItemsMod
{
    private static readonly string[] Badges = ["STONE", "KNUCKLE", "DYNAMO", "HEAT", "BALANCE", "FEATHER", "MIND", "RAIN"];
    private const uint EliteFour = 9, Holiday = 10;                 // in an item's setting, after "From the start" and the badges
    private const int Sleigh = 11, SleighMonth = 12;
    private static readonly string[] Months = ["JANUARY", "FEBRUARY", "MARCH", "APRIL", "MAY", "JUNE", "JULY", "AUGUST", "SEPTEMBER", "OCTOBER", "NOVEMBER", "DECEMBER"];
    private static readonly int[] HolidayMonths = [10, 12, 1, 2];

    private static readonly string[] EliteFourTrainers = ["TRAINER_SIDNEY", "TRAINER_PHOEBE", "TRAINER_GLACIA", "TRAINER_DRAKE", "TRAINER_WALLACE"];

    /// <summary>What the player has unlocked, saved with their game.</summary>
    private sealed class State
    {
        public int Vehicle;
        public byte[] Colors = new byte[VehicleCount];
        public ushort Owned;                                          // a bit for each vehicle
        public byte Wins, Unspent, WingsColor = OriginalColor;
        public int Wings, Costume, Trail;
        public ushort Holidays;                                     // a bit for each month the player has played in
        public int Water;                                           // the water ride, 0 for the surfing Pokémon
        public byte WaterColor, Done;                               // Done: what the player has done for an unlock, such as WonCute
        public List<(uint Personality, uint TrainerId)> Winners = [];

        public bool Has(int vehicle) => vehicle == 0 || (Owned >> vehicle & 1) != 0;

        public byte[] Save() => [5, (byte)Vehicle, (byte)Colors.Length, .. Colors, .. BitConverter.GetBytes(Owned), Wins, Unspent, (byte)Wings, WingsColor, (byte)Costume, (byte)Trail, .. BitConverter.GetBytes(Holidays), (byte)Water, WaterColor, Done, .. Winners.SelectMany(w => Words(w.Personality, w.TrainerId))];

        public static State Load(byte[]? saved)
        {
            var s = new State();
            if (saved is not [5, _, _, ..] || saved.Length < 3 + saved[2] + 13) return s; // a damaged state starts again
            int at = 3 + saved[2];                                  // there can be more vehicles by now
            saved.AsSpan(3, Math.Min(saved[2], s.Colors.Length)).CopyTo(s.Colors);
            (s.Vehicle, s.Owned, s.Wins, s.Unspent) = (saved[1], BitConverter.ToUInt16(saved, at), saved[at + 2], saved[at + 3]);
            (s.Wings, s.WingsColor, s.Costume, s.Trail) = (saved[at + 4], saved[at + 5], saved[at + 6], saved[at + 7]);
            s.Holidays = BitConverter.ToUInt16(saved, at + 8);
            (s.Water, s.WaterColor, s.Done) = (saved[at + 10], saved[at + 11], saved[at + 12]);
            for (at += 13; at + 8 <= saved.Length; at += 8) s.Winners.Add((BitConverter.ToUInt32(saved, at), BitConverter.ToUInt32(saved, at + 4)));
            return s;
        }
    }

    private sealed partial class Player
    {
        public State? State;
    }

    private State ReadState() => Me.State ??= State.Load(_game.SaveData.Get("state"));

    private void SaveState() => _game.SaveData.Set("state", ReadState().Save());

    private bool EverythingUnlocked => _mod.Settings.GetEnum("unlock-items") == 1;

    private bool HasVehicle(int vehicle) => EverythingUnlocked || (vehicle == Sleigh ? HasPlayedIn(SleighMonth) : ReadState().Has(vehicle));

    /// <summary>The month on the computer the game runs on, which on a game server is the server's.</summary>
#if CHARACTER_ITEMS_TEST
    private static int Month => Environment.GetEnvironmentVariable("CHARACTER_ITEMS_TEST") is not null
        && int.TryParse(Environment.GetEnvironmentVariable("CHARACTER_ITEMS_MONTH"), out int month) ? month : DateTime.Now.Month;
#else
    private static int Month => DateTime.Now.Month;
#endif

    /// <summary>Holiday items are the player's for good once they've played during the holiday.</summary>
    private bool HasPlayedIn(int month) => Month == month || (ReadState().Holidays >> month & 1) != 0;

    private void RememberHoliday()
    {
        int month = Month;
        var state = ReadState();
        if (!HolidayMonths.Contains(month) || (state.Holidays >> month & 1) != 0) return;
        state.Holidays |= (ushort)(1 << month);
        SaveState();
    }

    /// <summary>Why the player can't have an item yet, or null when they can.</summary>
    private string? LockText(GuestContext ctx, Item item)
    {
        uint needs = _mod.Settings.GetEnum(item.Setting);
        if (EverythingUnlocked || needs == 0) return null;
        if (needs == Holiday) return HasPlayedIn(item.Month) ? null : $"Play in {Months[item.Month - 1]}\nto {item.Use} this.";
        // A new game's player has nothing yet, but an old save's badges and wins are still loaded
        bool isNewGame = Me.InBooth && ctx.Read8(ctx.Read32(_booth) + BoothIsNewGame) != 0;
        if (needs == EliteFour) return !isNewGame && ReadState().Wins > 0 ? null : $"Beat the ELITE FOUR\nto {item.Use} this.";
        return !isNewGame && _game.Flags.Get(ctx, _game.Flags.IdOf($"FLAG_BADGE0{needs}_GET")) ? null : $"You need the {Badges[needs - 1]} BADGE\nto {item.Use} this.";
    }

    private void AddEliteFour()
    {
        _game.Events.SaveLoaded += _ => Me.State = null;
        _game.Events.ContinueGame += _ => (Me.State, Me.NewGameWings) = (null, null);
        _game.Events.NewGame += _ =>
        {
            var p = Me;
            _game.SaveData.Remove("state");
            p.State = new State();
            if (p.NewGameWings is { } chosen)
            {
                (p.State.Wings, p.State.WingsColor, p.State.Costume, p.State.Trail) = chosen;
                SaveState();
            }
            p.NewGameWings = null;
        };

        // The team enters the Hall of Fame
        _game.Functions.Hook("GameClear", _ => CountWin());

        // The teams get stronger with each win
        uint[] trainers = [.. EliteFourTrainers.Select(t => (uint)_game.Ids.Trainers[t])];
        var trainer = _game.Layout.Struct("Trainer");
        var mon = _game.Layout.Struct("TrainerMon");
        uint party = (uint)trainer["party"].Offset, partySize = (uint)trainer["partySize"].Offset, poolSize = (uint)trainer["poolSize"].Offset;
        uint level = (uint)mon["lvl"].Offset, size = (uint)mon.Size;
        _game.Functions.Wrap("CreateNPCTrainerParty", (ctx, next) =>
        {
            uint id = ctx.Argument(1);
            int more = ReadState().Wins * (int)_mod.Settings.GetNumber("elite-four-levels");
            if (more == 0 || !trainers.Contains(id)) { next(); return; }
            uint at = _game.Functions.Call(ctx, "GetTrainerStructFromId", id).AsUInt32(), mons = ctx.Read32(at + party);
            var levels = Enumerable.Range(0, Math.Max(ctx.Read8(at + partySize), ctx.Read8(at + poolSize))).Select(i => mons + (uint)i * size + level).ToArray();
            byte[] before = [.. levels.Select(a => At(a, 1)[0])];
            foreach (uint a in levels) At(a, 1)[0] = (byte)Math.Min(100, At(a, 1)[0] + more);
            try { next(); }
            finally { foreach (var (address, was) in levels.Zip(before)) At(address, 1)[0] = was; }
        });
    }

    /// <summary>Counts a team entering the Hall of Fame: it earns a vehicle when nobody on it has won before.</summary>
    private void CountWin()
    {
        var state = ReadState();
        var team = _game.Party.Where(m => m.HasSpecies && !m.IsEgg).Select(m => (m.Record.Personality, m.Record.OtId)).ToList();
        int vehicles = (int)VehicleCount - (VehicleCount > Sleigh ? 2 : 1), earned = state.Wins; // the sleigh isn't earned
        bool isNew = team.Count > 0 && !team.Any(state.Winners.Contains) && (team.Count == 6 || _mod.Settings.GetEnum("full-team") == 0);
        _mod.Log.Info($"Hall of Fame: {team.Count} Pokémon, {(isNew ? "a new team" : "not a new team")}, {earned} wins before.");
        if (!isNew || earned >= vehicles) return;
        state.Winners.AddRange(team);
        state.Wins++;
        state.Unspent++;
        SaveState();
    }
}
