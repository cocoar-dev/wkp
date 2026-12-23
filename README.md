# WKP

Weather data management platform: a store for forecasts and typical weather from exchangeable sources.

It is at its beginning. The service, its database, the sign-in and the checks are there. It has no weather data yet.

## Build

Needs the .NET SDK of [global.json](global.json), Docker for the integration tests and Node.js 22 for the test of the image. The commands are in [AGENTS.md](AGENTS.md).

## Run

The service needs PostgreSQL with PostGIS. It reads its settings from `data/configuration.json` next to it and then from the environment, for example `ConnectionStrings__Weather`. For development, put them into `app/Wkp.Platform/data/configuration.local.json`, which Git ignores:

```json
{ "ConnectionStrings": { "Weather": "Host=…" } }
```

| Setting | Meaning |
|---|---|
| `ConnectionStrings__Weather` | The database |
| `Auth__Authority` | The issuer of the OpenID Connect provider. Only the environment `Development` runs without one, and then serves this computer only. |
| `Auth__Audience` | What tokens for the API must be issued for |
| `Auth__ClientId`, `Auth__ClientSecret`, `Auth__Scope` | For the sign-in with a browser. Without them the API takes bearer tokens only. |
| `Auth__Agents__Address` | The address of `/mcp` as agents reach it, such as `https://weather.example/mcp`. A token issued for it opens `/mcp` and nothing else. Without this setting agents need a token for `Auth__Audience`. |
| `Auth__Agents__Scope` | The scopes for agents. Without it those of `Auth__Scope`. |
| `Load__Parallel` (16), `Load__Waiting` (100), `Load__TimeoutSeconds` (10) | How much the service does at the same time. It refuses the rest with `503` and `Retry-After`. |

The permissions are `wkp:read`, `wkp:edit` and `wkp:publish`. Behind a proxy that ends TLS, the service needs `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` to name its own address correctly.

## Addresses

| Address | Answer |
|---|---|
| `/api/v1/me` | Who is signed in, with which permissions |
| `/api/v1/reference` | The sources with their licenses |
| `/api/v1/openapi.json` | The description of the API |
| `/mcp` | Tools for agents through the [Model Context Protocol](https://modelcontextprotocol.io): `get_coverage` tells the sources and how old their data are |
| `/health/live`, `/health/ready` | Whether the process runs, and whether it can answer |
| `/health/data` | How old the data of each source are. An overdue source is a warning, the status stays `200`. |

`/mcp` takes bearer tokens only, never the session of a browser. A client without a token learns from the answer where to sign in. In development without a provider, it needs the header `X-WKP-Request: 1`:

```sh
npx @modelcontextprotocol/inspector --cli http://localhost:5190/mcp --transport http --header "X-WKP-Request: 1" --method tools/list
```

## License

Copyright © 2026 COCOAR e.U. All rights reserved. This is not open source software: see [LICENSE](LICENSE).
