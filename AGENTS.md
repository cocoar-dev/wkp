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
| `tools/Wkp.Import` | The import tools. They compute typical weather and the days of forecasts, collect measured days, and write into the schema `intake`. |
| `tests` | .NET tests and the smoke test of the container image |
| `docs` | The documentation for users, callers and operators, with its pictures |
| `.alta/factory` | The workflow that makes a release |

## Rules

- The service runs with nothing but PostgreSQL with PostGIS. It answers from its own store: a request never asks a source. Only the search for a place by its name also asks a place catalog, if the settings name one.
- `Wkp.Platform` is the only writer of the schema `weather`. An import tool never writes there: the service takes a delivery out of `intake` and checks it. A person publishes typical weather and the first measured days of a source, and the service itself forecasts and the further measured days.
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
| `./check` | Everything CI checks. `./check dotnet` runs one part: `scripts` (with the links of the documentation), `dotnet`, `ui` (with the pictures) or `image`. Needs `shellcheck`, `actionlint`, Node.js 22 and Docker. |
| `dotnet build Wkp.slnx` | Builds the .NET projects |
| `dotnet test --solution Wkp.slnx` | .NET tests. The integration tests start PostGIS in Docker. |

## Documentation and pictures

- **The pull request that changes what somebody sees, sets or calls also changes `docs/`, pictures included.** A feature or a fix without it is not finished. When nothing has to change there, the pull request says so.
- Edit the page that has the topic, and rewrite the sentence that is no longer true instead of adding one after it. A fact stands in one place, other pages link to it.
- Write in English, short, and for what the reader wants to do. A new page gets a row in `docs/README.md`.
- When a picture shows something else than before, take it anew with `pnpm pictures -g <name>` in `app/ui` and look at it, light and dark. A new view gets an entry in `app/ui/pictures/pictures.spec.ts` and stands in the section that explains it. Commit only pictures that look different.
- The pictures show sample data, never a real installation. When a sample is missing for what a picture should show, add it to the samples. Generated photos show no real place, no person and no writing.
- The text for those who cannot see a picture says what it shows.

## Commits and pull requests

The title of a pull request becomes one line in the notes of the release, and its first word decides under which heading:

| Title begins with | Heading |
|---|---|
| `Breaking Change` | Breaking Changes |
| `Add` | New Features |
| `Fix` | Bug Fixes |
| `Enhance`, `Refactor` | Enhancements |
| `Update dependencies`, `Bump <name>` | Dependencies |
| `Add`, `Fix` or `Update`, then `ci` | Maintenance |
| `Add`, `Fix` or `Update`, then `doc…`, `test…`, `example…`, `translation…` | Documentation, Tests, Examples, Translation |
| anything else | Misc, so avoid it |

- Write a plain sentence in the imperative, in English: `Fix the date fields in English, which put the month first`. Commit subjects have the same form.
- Choose the word for the user, not for the diff. Something new is `Add`, something that was wrong is `Fix`, something that got better is `Enhance`. `Breaking Change` is for what users or operators have to act on.
- A pull request has one purpose. Its text says why, what the user notices, and which pages of `docs/` changed.
- The label `skip-release-notes` keeps a pull request out of the notes.

## Releases

- Only the Factory workflow `release` makes a release. It collects the changes, writes the tour with pictures of `docs/img`, asks a person, pushes the tag `v<version>` and waits for `release.yml`. The tag is the version, nothing in the repository stores it.
- Never create or push a release tag by hand, and never start the workflow without an explicit request.
