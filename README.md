# AP1
Entwicklung einer F1-Webanwendung zur Anzeige von Rennkalendern, Live-Daten, Ergebnissen und WM-Ständen. Mithilfe von KI werden Gewinnwahrscheinlichkeiten für Fahrer und Teams berechnet und mit Polymarket-Prognosen verglichen.

## Lokal mit OpenF1 und MongoDB starten

Das [OpenF1-Repository](https://github.com/br-g/openf1) ist als Git-Submodul eingebunden. AP1 fragt in Docker ausschließlich den lokalen API-Gateway ab. Er leitet OpenF1-Abfragen an die lokale OpenF1-Instanz weiter und speichert benötigte Jolpica-Antworten in MongoDB. Die lokale API ist unter `http://localhost:8000/v1/` und `http://localhost:8000/ergast/f1/`, AP1 unter `http://localhost:8081` erreichbar. MongoDB wird nicht auf einen Host-Port veröffentlicht. Der AP1-Port lässt sich bei Bedarf über `AP1_PORT` ändern.

```powershell
git submodule update --init
docker compose up -d --build
```

Der öffentliche OpenF1-Server wird im laufenden AP1-Stack nicht angefragt. Die lokale OpenF1-API ist im Docker-Image ohne das Upstream-Limit von 30 Anfragen pro 10 Sekunden gebaut. Für fehlende Kalender- und Ergebnisdaten fragt der lokale Gateway Jolpica ab; dessen öffentliche Limits gelten nur für noch nicht gespeicherte Antworten. Wiederholte Abfragen kommen aus MongoDB. Hardware und MongoDB bleiben die praktischen Grenzen für lokale Abfragen.

Auf einem neuen Gerät startet `openf1-schedule` automatisch mit Docker Compose. Er importiert die kleinen FOM-Kalender- und Session-Datensätze für 2023 bis zur aktuellen Saison und prüft den aktuellen Kalender täglich erneut. Es werden keine großen Telemetrie-Archive automatisch geladen. Die Saisonen 1950–2022 sowie fehlende Ergebnisse, WM-Stände und Streckenstatistiken werden beim ersten Aufruf über den lokalen Gateway von Jolpica geholt und in MongoDB gespeichert. Antworten zu abgeschlossenen Saisonen bleiben gespeichert; streckenweite Statistiken und Antworten der laufenden Saison werden nach sechs Stunden erneuert. Das Datenvolumen wächst daher mit den tatsächlich verwendeten Seiten. Das MongoDB-Volume ist gerätegebunden: Auf einem anderen Gerät beginnt der Cache leer und füllt sich dort automatisch bei Nutzung.

### Daten gezielt von Formel1.com importieren

Der automatische Kalenderimport reicht normalerweise aus. Der folgende Befehl kann eine Saison bei Bedarf sofort erneut von Formel1.com übernehmen. Der Import ist wiederholbar und aktualisiert vorhandene Einträge.

```powershell
.\scripts\Import-FomData.ps1 -Year 2026
```

Für ein bestimmtes Rennwochenende können zusätzlich die bereits veröffentlichten Ergebnislisten von Formel1.com importiert werden. Den `meeting_key` findest du in `http://localhost:8000/v1/meetings?year=2026`.

```powershell
.\scripts\Import-FomData.ps1 -Year 2026 -MeetingKey <MEETING_KEY>
```

Die öffentlichen F1-Ergebnisseiten zeigen auch alte Rennergebnisse ohne Abo, liefern aber keine stabile API für AP1. Der lokale Jolpica-Cache deckt Kalender, Ergebnisse und WM-Stände ab. Für detaillierte Rundenzeiten, Telemetrie und historische Replay-Daten braucht die lokale Datenbank weitere Daten. OpenF1s direkter FOM-Archivimport erfordert einen F1-TV-Sitzungstoken (`F1_TOKEN`); ohne ihn antwortet der FOM-Archiv-Endpunkt mit HTTP 401. Ob F1 TV Access für genau diesen Import genügt, ist noch nicht bestätigt. Ein solcher Import sollte nur für benötigte Rennen gestartet werden und kann viele Daten speichern. Ein Token gehört ausschließlich in eine lokale Umgebungsvariable, nie ins Repository.

Falls später ein gültiger Token vorhanden ist, lässt sich eine einzelne historische Session direkt von FOM übernehmen (Jahr, Meeting-Key und Session-Key aus der lokalen `/v1/sessions`-Antwort):

```powershell
$env:F1_TOKEN = Read-Host 'F1TV-Token' -MaskInput
docker compose run --rm -e F1_TOKEN openf1-tools -m openf1.services.ingestor_livetiming.historical.main ingest-session 2025 <MEETING_KEY> <SESSION_KEY>
Remove-Item Env:F1_TOKEN
```

Aktuelle Live-Daten können mit `docker compose --profile live up -d openf1-live` direkt aufgezeichnet werden. OpenF1 empfiehlt, den Recorder mindestens eine Stunde vor einem Rennen beziehungsweise 15 Minuten vor Training oder Qualifying zu starten. Ohne F1-TV-Token können einzelne Telemetriekanäle fehlen. Details stehen in der [OpenF1-Anleitung](https://github.com/br-g/openf1/blob/main/src/openf1/services/ingestor_livetiming/real_time/README.md).

Zum Stoppen: `docker compose down`. Das benannte MongoDB-Volume bleibt dabei erhalten; `docker compose down -v` würde den importierten Datenbestand löschen.
