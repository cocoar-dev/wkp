# Development

## Start

You need the .NET SDK of [global.json](../global.json), Docker, and Node.js 22 with `corepack enable`.

The service needs a database:

```sh
docker run -d --name wkp-db -p 127.0.0.1:5432:5432 -e POSTGRES_PASSWORD=wkp -e POSTGRES_DB=wkp imresamu/postgis:18-3.6.1-alpine3.23
```

Name it in `app/Wkp.Platform/data/configuration.local.json`, which Git ignores:

```json
{ "ConnectionStrings": { "Weather": "Host=localhost;Database=wkp;Username=postgres;Password=wkp" } }
```

`dotnet run --project app/Wkp.Platform` then serves `http://localhost:5190`. Without an identity provider everybody at this computer is signed in with all permissions. [Import](import.md) fills the store.

The user interface needs neither service nor database. In `app/ui`, after `pnpm install`:

| Command | Purpose |
|---|---|
| `pnpm dev` | With made-up data. The cookie `mock-user` with `reader`, `editor` or `publisher` chooses who is signed in, and `nobody` leads to the sign-in page. Every code there is `123456`. |
| `pnpm dev:api` | With the service on `http://localhost:5190` |
| `pnpm theme` | With the Theme Editor, which writes `src/theme.json` and the styles for it |

## Test

`./check` runs everything the CI runs, and `./check ui` one part of it. [AGENTS.md](../AGENTS.md) has the parts, the structure of the repository and its rules.

## Documentation

What a user sees or can set is described here in the pull request that changes it, with its pictures. [AGENTS.md](../AGENTS.md#documentation-and-pictures) has the rules.

`node docs/check.mjs` finds links to pages, headings and pictures that do not exist, and pictures that no page shows.

The pictures show the made-up data of `app/ui/mock` at a fixed time. In `app/ui`:

```sh
pnpm pictures                       # all of them, light and dark
pnpm pictures -g "look|search"      # those with one of these names
```

They go to `docs/img`, and Git shows which ones changed. `PICTURES_OUT` names another folder. The list of the pictures is in `app/ui/pictures/pictures.spec.ts`.

## Release

The workflow `release` of the [CodeAlta Factory](https://github.com/cocoar-dev/codealta-factory) makes a release. Nothing in the repository stores the version: the tag is the version.

```mermaid
flowchart LR
  A[CI passed on main] --> B[Collect the changes]
  B --> C[Write the tour]
  C --> D[Check it]
  D -->|rework| C
  D --> E{A person decides}
  E -->|rework| C
  E -->|release| F[Push the tag]
  F --> G[Build, test and publish]
  G --> H[Publish the notes with the tour]
```

```sh
alta factory start --workflow release --input version=0.1.0 --stdin <<< "What this release is about"
```

A version with a suffix, such as `0.2.0-beta.1`, is a pre-release.

The notes of a release have one line for each merged pull request, sorted by how its title begins. That is why [titles have a form](../AGENTS.md#commits-and-pull-requests).
