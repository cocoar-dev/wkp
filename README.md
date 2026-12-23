# WKP

Weather data management platform: a store for forecasts and typical weather from exchangeable sources.

It is at its beginning. It answers what is typical for a place and a time of the year, from the measurements of weather stations. Forecasts do not exist yet.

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

## Data

The store comes without data. Import tools deliver into the schema `intake`. The service checks a delivery, and a person publishes it. Until then the one before stays visible.

```sh
export WKP_IMPORT_CONNECTION="Host=…"
dotnet run --project tools/Wkp.Import -c Release -- dwd-climat
dotnet Wkp.Platform.dll publish --source dwd-climat
```

| Source | Content | License |
|---|---|---|
| `dwd-climat` | Monthly values of the Deutscher Wetterdienst from about 3,000 stations. Takes a few minutes. | CC BY 4.0 |
| `ghcn-daily` | Daily values of NOAA from many more stations. Reads about 6 GB in about 10 minutes. | CC0 1.0 |

Once a year is enough, when the values of December are there. Typical is the average of the last ten complete years. A station with fewer than eight of them falls back to at least ten years since 1991, and the answer says so.

An import tool needs a login role of its own with nothing but the rights of [importer-role.sql](database/importer-role.sql).

## Addresses

| Address | Answer |
|---|---|
| `/api/v1/me` | Who is signed in, with which permissions |
| `/api/v1/weather?lat=&lon=&elevation=&from=&until=&lang=` | What is typical at a place for a period of up to 62 days |
| `/api/v1/climate?lat=&lon=&elevation=&lang=` | What is typical at a place for each month |
| `/api/v1/reference` | The sources with their licenses, and the limits behind words such as `warm` |
| `/api/v1/intake`, `/api/v1/deliveries` | What import tools delivered, with the results of the checks. Seal, publish or reject it here. Needs `wkp:publish`. |
| `/api/v1/openapi.json` | The description of the API |
| `/mcp` | Tools for agents through the [Model Context Protocol](https://modelcontextprotocol.io): `get_coverage` tells the sources and how old their data are |
| `/health/live`, `/health/ready` | Whether the process runs, and whether it can answer |
| `/health/data` | How old the data of each source are. An overdue source is a warning, the status stays `200`. |

Every value comes with its station, distance and years, and every answer with the attribution that the licenses ask for. A value nobody knows is missing. Give the `elevation` where you know it: without it, a station on a mountain can speak for the valley.

`/mcp` takes bearer tokens only, never the session of a browser. A client without a token learns from the answer where to sign in. In development without a provider, it needs the header `X-WKP-Request: 1`:

```sh
npx @modelcontextprotocol/inspector --cli http://localhost:5190/mcp --transport http --header "X-WKP-Request: 1" --method tools/list
```

## License

Copyright © 2026 COCOAR e.U. All rights reserved. This is not open source software: see [LICENSE](LICENSE).
