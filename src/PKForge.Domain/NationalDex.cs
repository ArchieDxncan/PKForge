namespace PKForge.Domain;

/// <summary>
/// What one reading of a save says about its Pokédex, small enough to ride in the scan cache:
/// the seen and caught flags as national-dex bitsets (base64, bit n = species n) and the
/// alternate forms of the Pokémon it holds (species | form &lt;&lt; 16, form &gt; 0 only: the base
/// form is the species itself). A held Pokémon counts as caught, so a game whose dex PKForge
/// cannot read (most ROM hacks) still tells what it holds; caught always implies seen.
/// <paramref name="Trainers"/>: for each original trainer (see <see cref="NationalDex.TrainerKey"/>), the
/// species held with that OT, as a bitset like <paramref name="Caught"/>. Null in a reading made before
/// PKForge kept them.
/// </summary>
public sealed record SaveDexDigest(string Seen, string Caught, int[] Forms, IReadOnlyDictionary<string, string>? Trainers = null)
{
    public const int MaxSpecies = CollectionDex.MaxSpecies;

    public static SaveDexDigest Empty { get; } = From([], [], []);

    /// <summary>Builds a digest; species outside 1..<see cref="MaxSpecies"/> are left out.</summary>
    public static SaveDexDigest From(IEnumerable<int> seen, IEnumerable<int> caught, IEnumerable<(int Species, int Form)> held)
    {
        var seenBits = new byte[MaxSpecies / 8 + 1];
        var caughtBits = new byte[MaxSpecies / 8 + 1];
        var forms = new SortedSet<int>();
        foreach (var species in seen) Set(seenBits, species);
        foreach (var species in caught)
        {
            Set(seenBits, species);
            Set(caughtBits, species);
        }
        foreach (var (species, form) in held)
        {
            if (!Valid(species)) continue;
            Set(seenBits, species);
            Set(caughtBits, species);
            if (form is > 0 and < 0x8000) forms.Add(FormKey(species, form));
        }
        return new SaveDexDigest(Convert.ToBase64String(seenBits), Convert.ToBase64String(caughtBits), [.. forms]);
    }

    /// <summary>A digest that also records whose Pokémon it holds: each held species with its OT's key.</summary>
    public static SaveDexDigest From(IEnumerable<int> seen, IEnumerable<int> caught, IEnumerable<(int Species, int Form)> held,
        IEnumerable<(int Species, string Trainer)> owned)
    {
        ArgumentNullException.ThrowIfNull(owned);
        var bits = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (species, trainer) in owned)
        {
            if (!Valid(species) || string.IsNullOrEmpty(trainer)) continue;
            if (!bits.TryGetValue(trainer, out var set)) bits[trainer] = set = new byte[MaxSpecies / 8 + 1];
            Set(set, species);
        }
        return From(seen, caught, held) with { Trainers = bits.ToDictionary(p => p.Key, p => Convert.ToBase64String(p.Value), StringComparer.Ordinal) };
    }

    /// <summary>Each OT this reading saw, with the species held with it.</summary>
    public IEnumerable<(string Trainer, IEnumerable<int> Species)> TrainerSpecies() =>
        (Trainers ?? new Dictionary<string, string>()).Select(p => (p.Key, Members(p.Value)));

    /// <summary>What an open save holds: its dex flags where the game keeps them, and every Pokémon
    /// in its party and boxes (eggs left out). Read-only; a dex the session cannot read counts as empty.</summary>
    public static SaveDexDigest Read(ISaveEngineSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var seen = new List<int>();
        var caught = new List<int>();
        var last = Math.Min(session.MaxSpeciesId, MaxSpecies);
        for (var species = 1; species <= last; species++)
        {
            DexEntryState entry;
            try { entry = session.GetDexEntry(species); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException or IndexOutOfRangeException)
            {
                break; // a dex shorter than the species range: what was read stands
            }
            if (entry.Seen) seen.Add(species);
            if (entry.Caught) caught.Add(species);
        }
        // In a retail game a species past the game's own range is a slot that does not decode, never
        // a catch (the scan's reading, NationalDexReader, leaves it out the same way). A ROM hack's
        // slots are already national numbers beyond its base game's range (Gen IV-IX in a FireRed
        // hack): there only the national dex bounds them. Retail sessions are the ones with legality.
        var heldMax = session.SupportsLegalityAnalysis ? session.MaxSpeciesId : MaxSpecies;
        var slots = session.Snapshot.Slots
            .Where(slot => slot.Species is > 0 && slot.Species <= heldMax && !slot.IsEgg)
            .ToList();
        var owned = new List<(int, string)>();
        foreach (var slot in slots)
            if (TrainerOf(session, slot.Box, slot.Slot) is { } trainer) owned.Add((slot.Species!.Value, trainer));
        return From(seen, caught, slots.Select(slot => (slot.Species!.Value, slot.Form)), owned);
    }

    /// <summary>A slot's OT key: from the session's own quick reader when it has one, else from what the editor shows.</summary>
    private static string? TrainerOf(ISaveEngineSession session, int box, int slot)
    {
        try
        {
            if (session is IOriginalTrainerSource quick)
                return quick.OriginalTrainerOf(box, slot) is { } ot ? NationalDex.TrainerKey(ot.Name, ot.Tid, ot.Sid) : null;
            var name = session.ReadEntity(box, slot).OriginalTrainer;
            if (string.IsNullOrWhiteSpace(name)) return null;
            var met = session.GetMetInfo(box, slot);
            return NationalDex.TrainerKey(name, met.TID, met.SID);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException or IndexOutOfRangeException)
        {
            return null; // a slot whose OT does not read is still counted in the total
        }
    }

    public static int FormKey(int species, int form) => species | (form << 16);
    public static int SpeciesOfKey(int key) => key & 0xFFFF;
    public static int FormOfKey(int key) => key >>> 16;

    public IEnumerable<int> SeenSpecies() => Members(Seen);
    public IEnumerable<int> CaughtSpecies() => Members(Caught);

    private static bool Valid(int species) => species is >= 1 and <= MaxSpecies;

    private static void Set(byte[] bits, int species)
    {
        if (Valid(species)) bits[species >> 3] |= (byte)(1 << (species & 7));
    }

    private static IEnumerable<int> Members(string base64)
    {
        byte[] bits;
        try { bits = Convert.FromBase64String(base64 ?? ""); }
        catch (FormatException) { yield break; }
        for (var species = 1; species <= MaxSpecies && (species >> 3) < bits.Length; species++)
            if ((bits[species >> 3] & (1 << (species & 7))) != 0) yield return species;
    }
}

/// <summary>A session that can tell a slot's original trainer quickly (the National Pokédex asks for every slot).</summary>
public interface IOriginalTrainerSource
{
    /// <summary>The OT's name, trainer ID and secret ID; null for an empty slot or one without an OT.</summary>
    (string Name, int Tid, int Sid)? OriginalTrainerOf(int box, int slot);
}

/// <summary>Who told the National Pokédex about a species: one playthrough, or the Bank.</summary>
/// <param name="Id">The playthrough's key (see <see cref="NationalDex.GameKey"/>), or <see cref="NationalDex.BankId"/>.</param>
/// <param name="Label">The game as the shelf names it ("HeartGold").</param>
/// <param name="Trainer">The trainer's name, to tell two playthroughs of one game apart.</param>
public sealed record NationalDexSource(string Id, string Label, int Generation, string Trainer = "");

/// <summary>
/// One playthrough as the National Pokédex remembers it: when each species was first recorded
/// as seen or caught in it (unix seconds), and the alternate forms it was first seen holding.
/// Mutable on purpose: the store changes it under its own lock.
/// </summary>
public sealed class NationalDexGame
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Trainer { get; set; } = "";
    public int Generation { get; set; }
    public long FirstRead { get; set; }
    public long LastRead { get; set; }
    public Dictionary<int, long> Seen { get; set; } = [];
    public Dictionary<int, long> Caught { get; set; } = [];
    public Dictionary<int, long> Forms { get; set; } = [];

    /// <summary>For each original trainer (<see cref="NationalDex.TrainerKey"/>), when each species was first held with that OT.</summary>
    public Dictionary<string, Dictionary<int, long>> Trainers { get; set; } = [];

    public bool IsBank => Id == NationalDex.BankId;

    /// <summary>Pokémon HOME: like the Bank, a place Pokémon are kept, not a game played.</summary>
    public bool IsHome => Id == NationalDex.HomeId;

    /// <summary>The Bank or HOME: it counts what it holds as caught, but is not one of "your games".</summary>
    public bool IsStorage => IsBank || IsHome;
}

/// <summary>The persisted National Pokédex: every playthrough read so far, and the ones the player left out.</summary>
public sealed class NationalDexBook
{
    public int Version { get; set; } = 1;
    public List<NationalDexGame> Games { get; set; } = [];
    public List<string> Excluded { get; set; } = [];

    /// <summary>The OTs the player said are theirs (<see cref="NationalDex.TrainerKey"/>); null until they choose
    /// (until then <see cref="NationalDex.MyTrainers"/> takes the trainers of their own games).</summary>
    public List<string>? MyTrainers { get; set; }

    /// <summary>When <see cref="MyTrainers"/> was chosen (unix seconds): the latest choice wins between devices.</summary>
    public long MyTrainersChosen { get; set; }
}

/// <summary>One original trainer found in the National Pokédex, for the "your OTs" list.</summary>
/// <param name="Key">See <see cref="NationalDex.TrainerKey"/>.</param>
/// <param name="Species">How many species were held with this OT.</param>
public sealed record NationalDexTrainer(string Key, string Name, int Tid, int Sid, int Species, bool Mine)
{
    /// <summary>"ASH · 12345", with the six-digit ID of the newer games beside it when the trainer has a secret ID.</summary>
    public string Label => Sid == 0 ? $"{Name} · {Tid:00000}" : $"{Name} · {Tid:00000} ({((uint)(Sid << 16 | Tid)) % 1_000_000:000000})";
}

public enum NationalDexState { Missing, Seen, Caught }

/// <summary>When and where a species was first recorded.</summary>
public sealed record NationalDexFirst(NationalDexGame Game, DateTimeOffset At);

/// <summary>One playthrough's word on one species.</summary>
public sealed record NationalDexSighting(NationalDexGame Game, bool Caught, DateTimeOffset At);

/// <summary>One species of the National Pokédex.</summary>
/// <param name="Sightings">Every playthrough that saw or caught it, caught first then oldest first.</param>
/// <param name="Forms">Alternate forms (form numbers &gt; 0) any of your games or the Bank ever held.</param>
public sealed record NationalDexEntry(
    int Species,
    int Generation,
    NationalDexState State,
    NationalDexFirst? FirstSeen,
    NationalDexFirst? FirstCaught,
    IReadOnlyList<NationalDexSighting> Sightings,
    IReadOnlyList<int> Forms,
    bool EverInBank,
    bool EverInHome = false);

/// <summary>One generation's count.</summary>
public sealed record NationalDexSegment(int Generation, int Seen, int Caught, int Total);

public sealed record NationalDexReport(IReadOnlyList<NationalDexEntry> Entries, IReadOnlyList<NationalDexSegment> Segments)
{
    public int Total => Entries.Count;
    public int Seen => Entries.Count(e => e.State != NationalDexState.Missing);
    public int Caught => Entries.Count(e => e.State == NationalDexState.Caught);
}

/// <summary>
/// The National Pokédex: the union of every Pokédex you ever had. Each time a save is read
/// (scanned, opened) its seen and caught flags are merged in per playthrough, with the moment
/// each species was first recorded. It only grows: a later reading never takes a species back,
/// even when the save itself lost it (a new game on the same cartridge is another playthrough).
/// The only ways down are the player's own: leave one game out, or start over.
/// </summary>
public static class NationalDex
{
    public const string BankId = "bank";

    /// <summary>The id of Pokémon HOME's Pokémon, as PKForge last read them.</summary>
    public const string HomeId = "home";

    /// <summary>
    /// The key of a playthrough: the generation, trainer name and ID, so the same game read from
    /// a linked folder, a single file or a backup copy is one playthrough, and a new game on the
    /// same cartridge is another. Without a trainer name the file itself is the key.
    /// </summary>
    public static string GameKey(int generation, string? trainer, int trainerId, string documentId) =>
        string.IsNullOrWhiteSpace(trainer)
            ? "file:" + documentId
            : $"g{generation}|{trainer.Trim()}|{trainerId}";

    /// <summary>
    /// Merges one reading into the book. Returns whether anything was added (the store writes only then).
    /// A left-out game is never merged; flags already recorded keep their first date.
    /// </summary>
    public static bool Merge(NationalDexBook book, NationalDexSource source, SaveDexDigest digest, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(digest);
        if (string.IsNullOrWhiteSpace(source.Id) || book.Excluded.Contains(source.Id, StringComparer.Ordinal)) return false;
        var at = now.ToUnixTimeSeconds();
        var changed = false;
        var game = book.Games.FirstOrDefault(g => g.Id == source.Id);
        if (game is null)
        {
            game = new NationalDexGame { Id = source.Id, FirstRead = at };
            book.Games.Add(game);
            changed = true;
        }
        // A name, trainer and generation the game has kept: each PC's shelf may name one save its own
        // way, and a reading that renamed it each time would be sent back and forth between them forever.
        if (source.Label.Length > 0 && game.Label.Length == 0) { game.Label = source.Label; changed = true; }
        if (source.Trainer.Length > 0 && game.Trainer.Length == 0) { game.Trainer = source.Trainer; changed = true; }
        if (source.Generation > 0 && game.Generation == 0) { game.Generation = source.Generation; changed = true; }
        foreach (var species in digest.SeenSpecies()) changed |= game.Seen.TryAdd(species, at);
        foreach (var species in digest.CaughtSpecies())
        {
            changed |= game.Seen.TryAdd(species, at);
            changed |= game.Caught.TryAdd(species, at);
        }
        foreach (var key in digest.Forms) changed |= game.Forms.TryAdd(key, at);
        foreach (var (trainer, held) in digest.TrainerSpecies())
        {
            if (!game.Trainers.TryGetValue(trainer, out var species)) game.Trainers[trainer] = species = [];
            foreach (var id in held) changed |= species.TryAdd(id, at);
        }
        if (changed) game.LastRead = at;
        return changed;
    }

    /// <summary>Leaves a game out: what it brought is forgotten and it is never merged again (until counted back).</summary>
    public static bool Exclude(NationalDexBook book, string id)
    {
        ArgumentNullException.ThrowIfNull(book);
        var removed = book.Games.RemoveAll(g => g.Id == id) > 0;
        if (book.Excluded.Contains(id, StringComparer.Ordinal)) return removed;
        book.Excluded.Add(id);
        return true;
    }

    /// <summary>Counts a left-out game again from its next reading on.</summary>
    public static bool Include(NationalDexBook book, string id)
    {
        ArgumentNullException.ThrowIfNull(book);
        return book.Excluded.RemoveAll(e => e == id) > 0;
    }

    /// <summary>
    /// Two books as one (another device's copy, an imported archive): every game of both, each
    /// species with the earlier of its two dates, and a game left out on either side stays out.
    /// Returns whether <paramref name="into"/> changed.
    /// </summary>
    public static bool Union(NationalDexBook into, NationalDexBook other)
    {
        ArgumentNullException.ThrowIfNull(into);
        ArgumentNullException.ThrowIfNull(other);
        var changed = false;
        foreach (var id in other.Excluded ?? [])
            if (id is not null && !into.Excluded.Contains(id, StringComparer.Ordinal)) changed |= Exclude(into, id);
        foreach (var theirs in other.Games ?? [])
        {
            if (theirs is null || string.IsNullOrWhiteSpace(theirs.Id) || into.Excluded.Contains(theirs.Id, StringComparer.Ordinal)) continue;
            var mine = into.Games.FirstOrDefault(g => g.Id == theirs.Id);
            if (mine is null)
            {
                mine = new NationalDexGame { Id = theirs.Id, Label = theirs.Label ?? "", Trainer = theirs.Trainer ?? "", Generation = theirs.Generation, FirstRead = theirs.FirstRead, LastRead = theirs.LastRead };
                into.Games.Add(mine);
                changed = true;
            }
            // Where the two copies name the game differently, both settle on the same one (the first in
            // ordinal order), so neither copy keeps sending its own back.
            if (Settles(mine.Label, theirs.Label)) { mine.Label = theirs.Label!; changed = true; }
            if (Settles(mine.Trainer, theirs.Trainer)) { mine.Trainer = theirs.Trainer!; changed = true; }
            if (theirs.Generation > mine.Generation) { mine.Generation = theirs.Generation; changed = true; }
            changed |= Earliest(mine.Seen, theirs.Seen);
            changed |= Earliest(mine.Caught, theirs.Caught);
            changed |= Earliest(mine.Forms, theirs.Forms);
            foreach (var (trainer, held) in theirs.Trainers ?? [])
            {
                if (string.IsNullOrEmpty(trainer)) continue;
                if (!mine.Trainers.TryGetValue(trainer, out var species)) mine.Trainers[trainer] = species = [];
                changed |= Earliest(species, held);
            }
            foreach (var species in mine.Caught.Keys) changed |= mine.Seen.TryAdd(species, mine.Caught[species]);
            if (theirs.FirstRead > 0 && (mine.FirstRead == 0 || theirs.FirstRead < mine.FirstRead)) { mine.FirstRead = theirs.FirstRead; changed = true; }
            if (theirs.LastRead > mine.LastRead) { mine.LastRead = theirs.LastRead; changed = true; }
        }
        // The OTs chosen last, on whichever device; a tie settles on the same list both ways.
        if (other.MyTrainers is { } chosen && (other.MyTrainersChosen > into.MyTrainersChosen
            || (other.MyTrainersChosen == into.MyTrainersChosen && into.MyTrainers is { } mineChosen
                && string.CompareOrdinal(string.Join('\n', chosen.Order(StringComparer.Ordinal)), string.Join('\n', mineChosen.Order(StringComparer.Ordinal))) < 0)))
        {
            into.MyTrainers = [.. chosen];
            into.MyTrainersChosen = other.MyTrainersChosen;
            changed = true;
        }
        return changed;
    }

    /// <summary>True when <paramref name="theirs"/> replaces <paramref name="mine"/>: mine is empty, or both
    /// are known and theirs comes first. The same rule on both sides makes every copy agree.</summary>
    private static bool Settles(string mine, string? theirs) =>
        !string.IsNullOrEmpty(theirs) && (mine.Length == 0 || string.CompareOrdinal(theirs, mine) < 0);

    /// <summary>
    /// The book in one order: games by id, the left-out ids, and every species and form by number. Two
    /// copies holding the same Pokédex are then the same bytes, wherever each was merged, so a sync has
    /// nothing to send back.
    /// </summary>
    public static NationalDexBook Canonical(NationalDexBook book)
    {
        ArgumentNullException.ThrowIfNull(book);
        static Dictionary<int, long> Sorted(Dictionary<int, long> map) => map.OrderBy(p => p.Key).ToDictionary(p => p.Key, p => p.Value);
        return new NationalDexBook
        {
            Version = book.Version,
            Excluded = [.. book.Excluded.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            MyTrainers = book.MyTrainers is { } mine ? [.. mine.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)] : null,
            MyTrainersChosen = book.MyTrainersChosen,
            Games = [.. book.Games.OrderBy(g => g.Id, StringComparer.Ordinal).Select(g => new NationalDexGame
            {
                Id = g.Id, Label = g.Label, Trainer = g.Trainer, Generation = g.Generation,
                FirstRead = g.FirstRead, LastRead = g.LastRead,
                Seen = Sorted(g.Seen), Caught = Sorted(g.Caught), Forms = Sorted(g.Forms),
                Trainers = g.Trainers.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => Sorted(p.Value), StringComparer.Ordinal),
            })],
        };
    }

    private static bool Earliest(Dictionary<int, long> mine, Dictionary<int, long>? theirs)
    {
        var changed = false;
        foreach (var (key, at) in theirs ?? [])
        {
            if (mine.TryGetValue(key, out var known) && known <= at) continue;
            mine[key] = at;
            changed = true;
        }
        return changed;
    }

    /// <summary>
    /// The National Pokédex over <paramref name="species"/> (the national dex numbers in scope).
    /// "First" is the earliest recording; games recorded at the same moment (the first scan reads
    /// them all at once) are ordered oldest generation first, as a Gen I to IX challenge plays them.
    /// </summary>
    /// <remarks>
    /// With <paramref name="yoursOnly"/>, a species counts as caught only where a Pokémon of it was held
    /// with one of your OTs (<see cref="MyTrainers"/>); what the games saw still counts as seen.
    /// </remarks>
    public static NationalDexReport Compute(NationalDexBook book, IEnumerable<int> species, bool yoursOnly = false)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(species);
        var games = book.Games.Where(g => !book.Excluded.Contains(g.Id, StringComparer.Ordinal)).ToList();
        if (yoursOnly)
        {
            var mine = MyTrainers(book);
            games = [.. games.Select(g => YoursOnly(g, mine))];
        }
        var formsOf = games.SelectMany(g => g.Forms.Keys).Distinct()
            .ToLookup(SaveDexDigest.SpeciesOfKey, SaveDexDigest.FormOfKey);
        var entries = new List<NationalDexEntry>();
        foreach (var id in species.Distinct().Order())
        {
            var sightings = new List<NationalDexSighting>();
            NationalDexFirst? firstSeen = null, firstCaught = null;
            var forms = new SortedSet<int>(formsOf[id]);
            bool inBank = false, inHome = false;
            foreach (var game in games)
            {
                var caught = game.Caught.TryGetValue(id, out var caughtAt);
                var seen = game.Seen.TryGetValue(id, out var seenAt) || caught;
                if (!seen) continue;
                if (!game.Seen.ContainsKey(id)) seenAt = caughtAt;
                if (game.IsBank) inBank = true;
                if (game.IsHome) inHome = true;
                sightings.Add(new NationalDexSighting(game, caught, DateTimeOffset.FromUnixTimeSeconds(caught ? caughtAt : seenAt)));
                if (Earlier(seenAt, game, firstSeen)) firstSeen = new NationalDexFirst(game, DateTimeOffset.FromUnixTimeSeconds(seenAt));
                if (caught && Earlier(caughtAt, game, firstCaught)) firstCaught = new NationalDexFirst(game, DateTimeOffset.FromUnixTimeSeconds(caughtAt));
            }
            var state = firstCaught is not null ? NationalDexState.Caught : firstSeen is not null ? NationalDexState.Seen : NationalDexState.Missing;
            entries.Add(new NationalDexEntry(id, OriginDex.IntroGeneration(id), state, firstSeen, firstCaught,
                [.. sightings.OrderByDescending(s => s.Caught).ThenBy(s => s.At).ThenBy(s => Order(s.Game))], [.. forms], inBank, inHome));
        }
        var segments = entries.GroupBy(e => e.Generation).OrderBy(g => g.Key)
            .Select(g => new NationalDexSegment(g.Key, g.Count(e => e.State != NationalDexState.Missing), g.Count(e => e.State == NationalDexState.Caught), g.Count()))
            .ToList();
        return new NationalDexReport(entries, segments);
    }

    /// <summary>A game's record with only what your OTs caught counted as caught (seen stays as the game saw it).</summary>
    private static NationalDexGame YoursOnly(NationalDexGame game, IReadOnlySet<string> mine)
    {
        var caught = new Dictionary<int, long>();
        foreach (var (trainer, held) in game.Trainers)
        {
            if (!mine.Contains(trainer)) continue;
            foreach (var (id, at) in held)
                if (!caught.TryGetValue(id, out var known) || at < known) caught[id] = at;
        }
        var seen = new Dictionary<int, long>(game.Seen);
        foreach (var (id, at) in caught) seen.TryAdd(id, at);
        return new NationalDexGame
        {
            Id = game.Id, Label = game.Label, Trainer = game.Trainer, Generation = game.Generation,
            FirstRead = game.FirstRead, LastRead = game.LastRead, Seen = seen, Caught = caught, Forms = game.Forms, Trainers = game.Trainers,
        };
    }

    /// <summary>The key of an original trainer: their name, trainer ID and secret ID (0 where the game has none).</summary>
    public static string TrainerKey(string name, int tid, int sid) => $"{name.Trim()}|{tid}|{sid}";

    /// <summary>A <see cref="TrainerKey"/> in its parts; null when it is not one.</summary>
    public static (string Name, int Tid, int Sid)? TrainerParts(string key)
    {
        var last = key.LastIndexOf('|');
        var middle = last > 0 ? key.LastIndexOf('|', last - 1) : -1;
        if (middle < 0 || !int.TryParse(key.AsSpan(middle + 1, last - middle - 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var tid)
            || !int.TryParse(key.AsSpan(last + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var sid)) return null;
        return (key[..middle], tid, sid);
    }

    /// <summary>
    /// The OTs that count as yours: the ones you chose, or until you choose, every OT whose name and
    /// trainer ID are those of one of your games' trainers.
    /// </summary>
    public static IReadOnlySet<string> MyTrainers(NationalDexBook book)
    {
        ArgumentNullException.ThrowIfNull(book);
        if (book.MyTrainers is { } chosen) return new HashSet<string>(chosen, StringComparer.Ordinal);
        var players = book.Games.Where(g => !g.IsStorage && g.Trainer.Length > 0 && GameTid(g.Id) is not null)
            .Select(g => (Name: g.Trainer.Trim(), Tid: GameTid(g.Id)!.Value)).ToHashSet();
        return book.Games.SelectMany(g => g.Trainers.Keys).Distinct(StringComparer.Ordinal)
            .Where(key => TrainerParts(key) is { } ot && players.Contains((ot.Name, ot.Tid)))
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The trainer ID in a game's key ("g4|Lyra|42"); null for a game keyed by its file.</summary>
    private static int? GameTid(string id) =>
        id.StartsWith('g') && id.LastIndexOf('|') is var at and > 0
        && int.TryParse(id.AsSpan(at + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var tid) ? tid : null;

    /// <summary>Every OT the dex has seen a Pokémon of, most species first, each marked when it is yours.</summary>
    public static IReadOnlyList<NationalDexTrainer> Trainers(NationalDexBook book)
    {
        ArgumentNullException.ThrowIfNull(book);
        var mine = MyTrainers(book);
        return [.. book.Games.Where(g => !book.Excluded.Contains(g.Id, StringComparer.Ordinal))
            .SelectMany(g => g.Trainers)
            .GroupBy(p => p.Key, StringComparer.Ordinal)
            .Select(group => (Key: group.Key, Parts: TrainerParts(group.Key), Count: group.SelectMany(p => p.Value.Keys).Distinct().Count()))
            .Where(t => t.Parts is not null)
            .Select(t => new NationalDexTrainer(t.Key, t.Parts!.Value.Name, t.Parts.Value.Tid, t.Parts.Value.Sid, t.Count, mine.Contains(t.Key)))
            .OrderByDescending(t => t.Mine).ThenByDescending(t => t.Species).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Marks one OT as yours or not (the list then stands as chosen, on every device).</summary>
    public static bool SetMine(NationalDexBook book, string key, bool mine, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(book);
        var chosen = MyTrainers(book).ToHashSet(StringComparer.Ordinal);
        var changed = mine ? chosen.Add(key) : chosen.Remove(key);
        if (!changed && book.MyTrainers is not null) return false;
        book.MyTrainers = [.. chosen.Order(StringComparer.Ordinal)];
        book.MyTrainersChosen = Math.Max(now.ToUnixTimeSeconds(), book.MyTrainersChosen + 1);
        return true;
    }

    private static bool Earlier(long at, NationalDexGame game, NationalDexFirst? best)
    {
        if (best is null) return true;
        var bestAt = best.At.ToUnixTimeSeconds();
        if (at != bestAt) return at < bestAt;
        var order = Order(game).CompareTo(Order(best.Game));
        // The same moment and generation: by name, so the answer never depends on reading order.
        return order != 0 ? order < 0 : string.CompareOrdinal(game.Label, best.Game.Label) < 0;
    }

    /// <summary>Games before the Bank, older generations first.</summary>
    private static int Order(NationalDexGame game) => game.IsBank ? 100 : game.IsHome ? 99 : game.Generation <= 0 ? 50 : game.Generation;

    /// <summary>How many species a game brought (seen, caught), for the games list.</summary>
    public static (int Seen, int Caught) Tally(NationalDexGame game) =>
        (game.Seen.Keys.Union(game.Caught.Keys).Count(), game.Caught.Count);

    /// <summary>"HeartGold · Lyra", "Bank".</summary>
    public static string Describe(NationalDexGame game) =>
        game.IsBank ? "Bank" : game.IsHome ? "HOME" : game.Trainer.Length > 0 ? $"{(game.Label.Length > 0 ? game.Label : "A game")} · {game.Trainer}" : game.Label.Length > 0 ? game.Label : "A game";
}
