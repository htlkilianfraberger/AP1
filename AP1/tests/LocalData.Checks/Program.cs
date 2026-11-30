using AP1.Services;
using Microsoft.Extensions.Caching.Memory;

// Integration check: run while docker compose is up.
using var memory = new MemoryCache(new MemoryCacheOptions());
var cache = new ApiResultCache(memory);
using var archiveHttp = new HttpClient { BaseAddress = new Uri("http://localhost:8000/ergast/f1/") };
using var openF1Http = new HttpClient { BaseAddress = new Uri("http://localhost:8000/v1/") };
var archive = new JolpicaArchiveService(archiveHttp, cache);
var weekends = new RaceWeekendService(openF1Http, cache, archive);
var standings = new OpenF1Service(openF1Http, cache, archive);

var oldSeason = await weekends.GetSeasonAsync(1950);
if (oldSeason.Count != 7) throw new Exception("1950 race calendar was not loaded through the local gateway.");
var oldResults = await weekends.GetResultsAsync(oldSeason[0]);
if (oldResults.All(x => x.Results.Count == 0)) throw new Exception("1950 race results are missing.");
var oldDrivers = await standings.GetCurrentDriverChampionshipAsync(1950);
if (oldDrivers.Standings.Count == 0) throw new Exception("1950 driver standings are missing.");
var oldCircuit = await weekends.GetHistoryAsync(oldSeason[0]);
if (oldCircuit.Wins.Count == 0 || oldCircuit.Poles.Count == 0
    || oldCircuit.FastestLap is null || oldCircuit.FastestRaceLap is null)
    throw new Exception("Historic circuit statistics are missing from the local cache.");

var oldTeams = await standings.GetCurrentTeamChampionshipAsync(2022);
if (oldTeams.Standings.Count == 0) throw new Exception("2022 constructor standings are missing.");
var currentTeams = await standings.GetCurrentTeamChampionshipAsync(DateTime.UtcNow.Year);
if (currentTeams.Standings.Count == 0)
    throw new Exception("Current team standings are missing from both local OpenF1 and Jolpica cache.");
var currentRaces = await weekends.GetSeasonAsync(DateTime.UtcNow.Year);
var australianGrandPrix = currentRaces.FirstOrDefault(race => race.CircuitId == "albert_park");
if (australianGrandPrix is not null && australianGrandPrix.IsPast(DateTimeOffset.UtcNow))
{
    var currentCircuit = await weekends.GetHistoryAsync(australianGrandPrix);
    if (currentCircuit.Wins.Count == 0 || currentCircuit.Poles.Count == 0
        || currentCircuit.FastestLap is null || currentCircuit.FastestRaceLap is null)
        throw new Exception("Current OpenF1 meeting does not show all four circuit statistics.");
}

Console.WriteLine($"PASS: 1950 calendar ({oldSeason.Count}), results and driver standings; " +
                  $"circuit statistics; " +
                  $"2022 team standings ({oldTeams.Standings.Count}); " +
                  $"{DateTime.UtcNow.Year} team standings ({currentTeams.Standings.Count}).");
