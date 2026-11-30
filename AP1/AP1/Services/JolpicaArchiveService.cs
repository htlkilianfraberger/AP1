using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;

namespace AP1.Services;

/// <summary>Reads historical F1 data through the local Mongo-backed API gateway.</summary>
public sealed class JolpicaArchiveService(HttpClient http, ApiResultCache cache)
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public Task<IReadOnlyList<RaceWeekend>> GetSeasonAsync(int year, bool refresh = false) =>
        Cached($"jolpica-season:{year}", year, refresh, async token =>
        {
            using var document = await ReadAsync($"{year}.json?limit=100", token);
            var races = Items(Path(document.RootElement, "MRData", "RaceTable", "Races"));
            return (IReadOnlyList<RaceWeekend>)races.Select(race =>
            {
                var circuit = Path(race, "Circuit");
                var location = Path(circuit, "Location");
                var date = DateOnly.Parse(Text(race, "date"), Invariant);
                var start = Start(race);
                var sessions = new List<WeekendSession>();
                foreach (var key in new[] { "FirstPractice", "SecondPractice", "ThirdPractice", "SprintQualifying", "Qualifying", "Sprint" })
                {
                    var item = Path(race, key);
                    if (item.ValueKind == JsonValueKind.Undefined) continue;
                    var sessionDate = DateOnly.Parse(Text(item, "date"), Invariant);
                    sessions.Add(new WeekendSession(key, key switch
                    {
                        "FirstPractice" => "Freies Training 1", "SecondPractice" => "Freies Training 2",
                        "ThirdPractice" => "Freies Training 3", "SprintQualifying" => "Sprint-Qualifying",
                        _ => key
                    }, sessionDate, Start(item)));
                }
                sessions.Add(new WeekendSession("Race", "Rennen", date, start));
                var circuitId = Text(circuit, "circuitId");
                return new RaceWeekend(year, Number(race, "round"), Text(race, "raceName"), circuitId,
                    Text(circuit, "circuitName"), Text(location, "locality"), Text(location, "country"),
                    date, start, sessions.OrderBy(s => s.Date).ToList());
            }).ToList();
        });

    public Task<IReadOnlyList<WeekendClassification>> GetResultsAsync(RaceWeekend race, bool refresh = false) =>
        Cached($"jolpica-results:{race.Year}:{race.Round}", race.Year, refresh, async token =>
        {
            var tables = new List<WeekendClassification>();
            foreach (var (resource, label, qualifying) in new[] {
                ("qualifying", "Qualifying", true), ("sprint", "Sprint", false), ("results", "Rennen", false) })
            {
                using var document = await ReadAsync($"{race.Year}/{race.Round}/{resource}.json?limit=100", token);
                var firstRace = Items(Path(document.RootElement, "MRData", "RaceTable", "Races")).FirstOrDefault();
                if (firstRace.ValueKind == JsonValueKind.Undefined) continue;
                var rows = Items(Path(firstRace, resource switch {
                    "qualifying" => "QualifyingResults", "sprint" => "SprintResults", _ => "Results" }))
                    .Select(row =>
                    {
                        var driver = Path(row, "Driver");
                        var team = Path(row, "Constructor");
                        var fastest = Path(row, "FastestLap");
                        return new WeekendResult(Number(row, "position"), Text(row, "positionText"),
                            (Text(driver, "givenName") + " " + Text(driver, "familyName")).Trim(),
                            Text(team, "name"), Text(row, "grid"), Text(row, "laps"),
                            Text(row, "points"), Text(Path(row, "Time"), "time"), Text(row, "status"),
                            Text(row, "Q1"), Text(row, "Q2"), Text(row, "Q3"),
                            Text(Path(fastest, "Time"), "time"), Text(fastest, "rank") == "1");
                    }).ToList();
                if (rows.Count > 0) tables.Add(new WeekendClassification(label, qualifying, rows));
            }
            return (IReadOnlyList<WeekendClassification>)tables;
        });

    public Task<DriverChampionshipStandingResult> GetDriverStandingsAsync(int year, bool refresh = false) =>
        Cached($"jolpica-driver-standings:{year}", year, refresh, async token =>
        {
            using var document = await ReadAsync($"{year}/driverStandings.json?limit=100", token);
            var list = Items(Path(document.RootElement, "MRData", "StandingsTable", "StandingsLists")).FirstOrDefault();
            if (list.ValueKind == JsonValueKind.Undefined) return new DriverChampionshipStandingResult(null, []);
            var races = await GetSeasonAsync(year);
            var completed = Number(list, "round");
            var standings = Items(Path(list, "DriverStandings")).Select(row =>
            {
                var driver = Path(row, "Driver");
                var team = Items(Path(row, "Constructors")).FirstOrDefault();
                var name = Text(team, "name");
                return new DriverChampionshipStanding(Number(row, "position"), Number(driver, "permanentNumber"),
                    (Text(driver, "givenName") + " " + Text(driver, "familyName")).Trim(),
                    Text(driver, "code"), name, TeamIdentity.Colour(name), Decimal(row, "points"),
                    0, 0, null, Number(row, "wins"), null, []);
            }).ToList();
            return new DriverChampionshipStandingResult(Session(races, completed), standings, completed,
                races.Count, Session(races, completed + 1), false);
        });

    public Task<TeamChampionshipStandingResult> GetTeamStandingsAsync(int year, bool refresh = false) =>
        Cached($"jolpica-team-standings:{year}", year, refresh, async token =>
        {
            using var document = await ReadAsync($"{year}/constructorStandings.json?limit=100", token);
            var list = Items(Path(document.RootElement, "MRData", "StandingsTable", "StandingsLists")).FirstOrDefault();
            if (list.ValueKind == JsonValueKind.Undefined) return new TeamChampionshipStandingResult(null, []);
            var races = await GetSeasonAsync(year);
            var completed = Number(list, "round");
            var standings = Items(Path(list, "ConstructorStandings")).Select(row =>
            {
                var team = Text(Path(row, "Constructor"), "name");
                return new TeamChampionshipStanding(Number(row, "position"), team, TeamIdentity.Colour(team),
                    Decimal(row, "points"), 0, 0, Number(row, "wins"), null, [], "");
            }).ToList();
            return new TeamChampionshipStandingResult(Session(races, completed), standings, completed,
                races.Count, Session(races, completed + 1), false);
        });

    public Task<CircuitHistory> GetCircuitHistoryAsync(string circuitId, bool refresh = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(circuitId);
        return refresh
            ? cache.RefreshAsync($"jolpica-circuit-history:{circuitId}", TimeSpan.FromHours(6),
                token => LoadCircuitHistoryAsync(circuitId, token))
            : cache.GetOrLoadAsync($"jolpica-circuit-history:{circuitId}", TimeSpan.FromHours(6),
                token => LoadCircuitHistoryAsync(circuitId, token));
    }

    private async Task<CircuitHistory> LoadCircuitHistoryAsync(string circuitId, CancellationToken token)
    {
        var circuit = Uri.EscapeDataString(circuitId);
        var basePath = $"circuits/{circuit}";
        var winners = await ReadRaceRowsAsync($"{basePath}/results/1.json", "Results", token);
        var poleStarters = await ReadRaceRowsAsync($"{basePath}/grid/1/results.json", "Results", token);
        var fastestRaceRows = await ReadRaceRowsAsync($"{basePath}/fastest/1/results.json", "Results", token);
        var qualifying = await ReadRaceRowsAsync($"{basePath}/qualifying.json", "QualifyingResults", token);

        var raceLaps = fastestRaceRows.Select(item => Lap(item.Race, item.Row,
                Text(Path(item.Row, "FastestLap", "Time"), "time"), "Rennen"))
            .Where(lap => lap is not null).Select(lap => lap!).ToList();
        var qualifyingLaps = qualifying.SelectMany(item => new[] { "Q1", "Q2", "Q3" }
                .Select(key => Lap(item.Race, item.Row, Text(item.Row, key), "Qualifying")))
            .Where(lap => lap is not null).Select(lap => lap!).ToList();
        var fastestRace = raceLaps.OrderBy(lap => lap.Seconds).FirstOrDefault();
        var fastest = raceLaps.Concat(qualifyingLaps).OrderBy(lap => lap.Seconds).FirstOrDefault();
        var firstYear = winners.Select(item => Number(item.Race, "season")).Where(year => year > 0)
            .DefaultIfEmpty().Min();
        return new CircuitHistory(fastest, fastestRace, Leaders(winners), Leaders(poleStarters),
            firstYear > 0 ? firstYear.ToString(Invariant) : null);
    }

    private async Task<List<(JsonElement Race, JsonElement Row)>> ReadRaceRowsAsync(
        string path, string rowName, CancellationToken token)
    {
        var rows = new List<(JsonElement Race, JsonElement Row)>();
        const int pageSize = 100; // Jolpica currently caps a response at 100 rows.
        for (var offset = 0; ; offset += pageSize)
        {
            using var document = await ReadAsync($"{path}?limit={pageSize}&offset={offset}", token);
            var root = document.RootElement;
            foreach (var race in Items(Path(root, "MRData", "RaceTable", "Races")))
                foreach (var row in Items(Path(race, rowName)))
                    rows.Add((race.Clone(), row.Clone()));
            var total = Number(Path(root, "MRData"), "total");
            if (offset + pageSize >= total) break;
        }
        return rows;
    }

    private static IReadOnlyList<CircuitLeader> Leaders(
        IEnumerable<(JsonElement Race, JsonElement Row)> rows) => rows
        .GroupBy(item => Text(Path(item.Row, "Driver"), "driverId"))
        .Where(group => group.Key.Length > 0)
        .Select(group => new CircuitLeader(DriverName(Path(group.First().Row, "Driver")), group.Count(),
            string.Join(", ", group.Select(item => Number(item.Race, "season"))
                .Where(year => year > 0).Distinct().Order())))
        .OrderByDescending(leader => leader.Count).ThenBy(leader => leader.Driver).ToList();

    private static CircuitLap? Lap(JsonElement race, JsonElement row, string time, string session)
    {
        var seconds = LapSeconds(time);
        return seconds is null ? null : new CircuitLap(DriverName(Path(row, "Driver")),
            Text(race, "season"), time, seconds.Value, session);
    }

    private static double? LapSeconds(string value)
    {
        var parts = value.Split(':');
        if (parts.Length is < 2 or > 3) return null;
        double total = 0;
        foreach (var part in parts)
        {
            if (!double.TryParse(part, NumberStyles.AllowDecimalPoint, Invariant, out var number)) return null;
            total = total * 60 + number;
        }
        return total > 0 ? total : null;
    }

    private static string DriverName(JsonElement driver) =>
        (Text(driver, "givenName") + " " + Text(driver, "familyName")).Trim();

    private async Task<JsonDocument> ReadAsync(string path, CancellationToken token)
    {
        using var response = await http.GetAsync(path, token);
        response.EnsureSuccessStatusCode();
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), cancellationToken: token);
    }

    private Task<T> Cached<T>(string key, int year, bool refresh, Func<CancellationToken, Task<T>> load) where T : notnull =>
        refresh ? cache.RefreshAsync(key, ApiResultCache.LifetimeForSeason(year), load)
            : cache.GetOrLoadAsync(key, ApiResultCache.LifetimeForSeason(year), load);

    private static OpenF1Session? Session(IReadOnlyList<RaceWeekend> races, int round)
    {
        var race = races.FirstOrDefault(r => r.Round == round);
        return race is null ? null : new OpenF1Session {
            Year = race.Year, Location = race.Location, CountryName = race.Country,
            SessionName = "Race", DateStart = race.Start ?? new DateTimeOffset(race.Date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)
        };
    }

    private static DateTimeOffset? Start(JsonElement value)
    {
        var date = Text(value, "date");
        if (date.Length == 0) return null;
        return DateTimeOffset.TryParse(date + "T" + Text(value, "time"), Invariant,
            DateTimeStyles.AssumeUniversal, out var result) ? result : null;
    }

    private static JsonElement Path(JsonElement value, params string[] names)
    {
        foreach (var name in names)
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(name, out value)) return default;
        return value;
    }
    private static IEnumerable<JsonElement> Items(JsonElement value) => value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
    private static string Text(JsonElement value, string name)
    {
        var item = Path(value, name);
        return item.ValueKind is JsonValueKind.String or JsonValueKind.Number ? item.ToString() : "";
    }
    private static int Number(JsonElement value, string name) => int.TryParse(Text(value, name), Invariant, out var n) ? n : 0;
    private static decimal Decimal(JsonElement value, string name) => decimal.TryParse(Text(value, name), NumberStyles.Any, Invariant, out var n) ? n : 0;
}
