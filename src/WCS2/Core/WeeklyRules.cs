using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using WCS2.Config;
using WCS2.Skills;

namespace WCS2.Core;

internal sealed record WeeklyReward(int Xp = 0, int Rested = 0, int Bank = 0, int Points = 0)
{
    internal string HudLabel => "(" + string.Join(" + ", new[] {
        Xp > 0 ? FormattableString.Invariant($"{Xp:N0} XP") : null,
        Rested > 0 ? FormattableString.Invariant($"{Rested:N0} RXP") : null,
        Bank > 0 ? $"{Bank} Bank Lv." : null,
        Points > 0 ? FormattableString.Invariant($"{Points:N0} CP") : null
    }.Where(x => x != null)) + ")";

    internal string Label => string.Join(" + ", new[] {
        Xp > 0 ? $"{Xp:N0} Race XP" : null, Rested > 0 ? $"{Rested:N0} Rested XP" : null,
        Bank > 0 ? $"{Bank} Bank Level{(Bank == 1 ? "" : "s")}" : null,
        Points > 0 ? $"{Points} Challenge Points" : null }.Where(x => x != null));

    internal bool Valid => Xp is >= 0 and <= 100000 && Rested is >= 0 and <= 100000 &&
        Bank is >= 0 and <= 100 && Points is >= 0 and <= 100000 && Xp + Rested + Bank + Points > 0;
}

internal sealed record WeeklyTask(string Id, string Event, int Goal, string Label, string Icon,
    WeeklyReward Reward, string? Race = null, string? HudLabel = null)
{
    internal bool IsSkill => Event?.StartsWith("skill:", StringComparison.Ordinal) == true;

    internal bool Eligible(RaceDefinition race) =>
        (Race == null || Race == race.Key) && (!IsSkill || race.Skills.Any(s =>
            s.Key == Event[6..] && s.Trigger is SkillTrigger.PlayerAttacker or SkillTrigger.PlayerVictim
                or SkillTrigger.PlayerKill or SkillTrigger.PlayerDeath or SkillTrigger.PlayerAbility or SkillTrigger.PlayerUltimate));

    internal string ShortName => !string.IsNullOrWhiteSpace(HudLabel) ? HudLabel : Event switch
    {
        "double" => "Double kill", "triple" => "Triple kill", "quad" => "Quad kill",
        "mvp" => "MVP", "grenade" => "HE kills", "knife" => "Knife kills",
        _ => char.ToUpperInvariant(Event[0]) + Event[1..]
    };
}
internal sealed record WeeklyOverride(string Race, string Title, string[] Tasks, bool? CountBots = null);
internal sealed record WeeklyPlan(DateOnly Start, string Race, string Title, bool CountBots, int Required,
    int WindowSeconds, WeeklyReward Bonus, WeeklyTask[] Tasks, WeeklyTask[] Reserves, DateTimeOffset End, int Revision)
{
    public int Week => ISOWeek.GetWeekOfYear(Start.ToDateTime(TimeOnly.MinValue));
}

internal sealed class WeeklyRules
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };
    public bool Enabled { get; init; } = true;
    public string TimeZone { get; init; } = "Europe/Berlin";
    [JsonConverter(typeof(JsonStringEnumConverter<DayOfWeek>))]
    public DayOfWeek ResetDay { get; init; } = DayOfWeek.Monday;
    public int Seed { get; init; } = 390;
    public int Required { get; init; } = 5;
    public int TaskCount { get; init; } = 6;
    public int WindowSeconds { get; init; } = 10;
    public bool CountBots { get; init; } = true;
    public bool Reroll { get; init; } = true;
    public string[] Races { get; init; } = [];
    public string Title { get; init; } = "{race}";
    public WeeklyReward Bonus { get; init; } = new(Bank: 5, Points: 250);
    public WeeklyTask[] Pool { get; set; } = [];
    public Dictionary<DateOnly, WeeklyOverride> Overrides { get; init; } = [];
    internal static readonly string[] Events = ["rounds","wins","survived","kills","damage","headshots",
        "bomb","win_alive","assists","mvp","plants","defuses","double","triple","quad","leech","knife","grenade"];

    internal static WeeklyRules Read(string dir)
    {
        string path = Path.Combine(dir, "weekly.json");
        if (!File.Exists(path)) return new() { Enabled = false };
        var rules = JsonSerializer.Deserialize<WeeklyRules>(
            ConfigFileReader.ReadAllTextCapped(path, ConfigFileReader.MaxWeeklyConfigBytes), Json)
            ?? throw new InvalidDataException("Empty weekly.json");
        // Seeded separately so upgrades can add objectives without replacing weekly.json.
        var extra = Path.Combine(dir, "weekly-objectives.json");
        if (rules.Enabled && rules.Pool != null && File.Exists(extra))
        {
            var tasks = JsonSerializer.Deserialize<WeeklyTask[]>(
                ConfigFileReader.ReadAllTextCapped(extra, ConfigFileReader.MaxWeeklyConfigBytes), Json)
                ?? throw new InvalidDataException("Empty weekly-objectives.json");
            var existing = rules.Pool.Select(t => t?.Id).ToHashSet();
            rules.Pool = [.. rules.Pool, .. tasks.Where(t => !existing.Contains(t?.Id))];
        }
        rules.Validate();
        return rules;
    }

    internal void Validate()
    {
        if (!Enabled) return;
        _ = TimeZoneInfo.FindSystemTimeZoneById(TimeZone);
        if (!Enum.IsDefined(ResetDay) || TaskCount is < 1 or > 6 || Required < 1 || Required > TaskCount ||
            WindowSeconds is < 1 or > 120 || Bonus?.Valid != true || string.IsNullOrWhiteSpace(Title) ||
            Title.Length > 60 || Races == null || Races.Any(string.IsNullOrWhiteSpace) ||
            Races.Distinct().Count() != Races.Length || Pool == null || Overrides == null)
            throw new InvalidDataException("Invalid weekly settings, race pool, reset day or bonus.");
        var ids = new HashSet<string>();
        foreach (var t in Pool)
            if (t == null || string.IsNullOrWhiteSpace(t.Id) || !ids.Add(t.Id) || (!Events.Contains(t.Event) && !t.IsSkill) ||
                (t.IsSkill && (string.IsNullOrWhiteSpace(t.Race) || string.IsNullOrWhiteSpace(t.Event[6..]) ||
                    string.IsNullOrWhiteSpace(t.HudLabel))) ||
                string.IsNullOrWhiteSpace(t.Label) || t.Label.Length > 48 || t.HudLabel?.Length > 16 || t.Goal is < 1 or > 10000000 ||
                t.Reward?.Valid != true || t.Icon == null || !Menus.MenuIcons.Keys.Contains(t.Icon) ||
                (t.Event == "leech" && string.IsNullOrWhiteSpace(t.Race)))
                throw new InvalidDataException($"Invalid weekly task or duplicate id: {t?.Id}");
        if (Pool.Where(t => t.Race == null).Select(t => t.Event).Distinct().Count() < TaskCount + (Reroll ? 1 : 0))
            throw new InvalidDataException("Provide distinct general objectives for all tasks and a reroll.");
        foreach (var (start, o) in Overrides)
            if (start.DayOfWeek != ResetDay || o == null || string.IsNullOrWhiteSpace(o.Race) ||
                string.IsNullOrWhiteSpace(o.Title) || o.Title.Length > 60 || o.Tasks?.Length != TaskCount ||
                o.Tasks.Any(id => !Pool.Any(t => t.Id == id && (t.Race == null || t.Race == o.Race))) ||
                Pool.Where(t => o.Tasks.Contains(t.Id)).Select(t => t.Event).Distinct().Count() != TaskCount)
                throw new InvalidDataException($"Invalid weekly override for {start:yyyy-MM-dd}");
    }

    internal WeeklyPlan Generate(DateTimeOffset now, IReadOnlyList<RaceDefinition> races, int revision = 0, string? previous = null)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(TimeZone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var start = today.AddDays(-((7 + (int)today.DayOfWeek - (int)ResetDay) % 7));
        var end = TimeZoneInfo.ConvertTimeToUtc(start.AddDays(7).ToDateTime(TimeOnly.MinValue), zone);
        var candidates = races.Where(r => r.Enabled && (Races.Length == 0
            ? r.RequiredLevel == 0 && r.RestrictTeam == 0 : Races.Contains(r.Key))).OrderBy(r => r.Key, StringComparer.Ordinal).ToArray();
        if (candidates.Length == 0) throw new InvalidDataException("No eligible weekly races.");
        // Fixed permutation prevents repeats until the pool cycles. Tasks shuffle independently every week.
        new Random(Seed).Shuffle(candidates);
        Overrides.TryGetValue(start, out var o);
        int week = start.DayNumber / 7;
        var pick = (int)(((long)week + revision) % candidates.Length);
        if (revision > 0 && candidates[pick].Key == previous) pick = (pick + 1) % candidates.Length;
        var race = o == null || revision > 0 ? candidates[pick] :
            races.FirstOrDefault(r => r.Enabled && r.Key == o.Race) ?? throw new InvalidDataException("Inactive weekly override race.");
        var pool = Pool.Where(t => t.Eligible(race)).ToArray();
        new Random(unchecked(Seed + week * 7919 + revision * 104729)).Shuffle(pool);
        var picks = o == null || revision > 0 ? pool.OrderByDescending(t => t.Race != null).DistinctBy(t => t.Event).Take(TaskCount).ToArray()
            : o.Tasks.Select(id => pool.Single(t => t.Id == id)).ToArray();
        var reserves = pool.Where(t => picks.All(p => p.Event != t.Event)).DistinctBy(t => t.Event).ToArray();
        return new(start, race.Key, revision == 0 && o != null ? o.Title : Title.Replace("{race}", race.Name), o?.CountBots ?? CountBots,
            Required, WindowSeconds, Bonus, picks, Reroll ? reserves : [], end, revision);
    }
}
