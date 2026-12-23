# Instructions for agents

## Public repository

Everything here counts as published: code, commits, pull requests, issues, workflow logs, release notes and test data. Never add credentials, imported datasets, personal data or internal planning. Test data is synthetic.

## Structure

| Path | Content |
|---|---|
| `app/Wkp.Platform` | The only service process: HTTP API, tools for agents, authorization, persistence |
| `app/ui` | Vue UI with `@cocoar/vue-*`. Uses the HTTP API like any other client. |
| `app/docker` | The container image |
| `database/migrations` | The schema. The service applies it at the start. |
| `tools/Wkp.Import` | The import tools. They compute typical weather and the days of forecasts, and write into the schema `intake`. |
| `tests` | .NET tests and the smoke test of the container image |

## Rules

- The service runs with nothing but PostgreSQL with PostGIS. It answers from its own store: a request never asks a source. Only the search for a place by its name also asks a place catalog, if the settings name one.
- `Wkp.Platform` is the only writer of the schema `weather`. An import tool never writes there: the service takes a delivery out of `intake` and checks it. A person publishes typical weather, and the service itself a forecast.
- A new source is data and an import tool. API, tools and schema stay the same.
- An answer reads one state of the store: one repeatable-read transaction of `WeatherReader`.
- What is not known stays unknown. A missing value is left out and never 0, and typical weather is never a forecast.
- An entry of a person goes before every import. It is retracted, never changed or deleted.
- The names of people who maintain the data are only for those who may edit.
- Coordinates, periods, criteria and tokens appear in no log and in no error message.
- Tests need no network but Docker, and no clock but `TestClock`.
- Never edit a migration that is on `main`: add another one.

## Commands

| Command | Purpose |
|---|---|
| `./check` | Everything CI checks. `./check dotnet` runs one part: `scripts`, `dotnet`, `ui` or `image`. Needs `shellcheck`, `actionlint`, Node.js 22 and Docker. |
| `dotnet build Wkp.slnx` | Builds the .NET projects |
| `dotnet test --solution Wkp.slnx` | .NET tests. The integration tests start PostGIS in Docker. |

## Commits and pull requests

- Write commit subjects and pull request titles in imperative English and start with the effect of the change: `Add`, `Fix`, `Enhance`, `Refactor`, `Update` or `Breaking Change`. The release notes group by this word.
- Never create or push a release tag without an explicit request.
