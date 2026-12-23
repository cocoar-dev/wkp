# WKP

Weather data management platform: a store for forecasts and typical weather from exchangeable sources.

It answers what the weather will be at a place for today and the nine days after it, and what is typical there for the time beyond, from the measurements of weather stations.

## Build

Needs the .NET SDK of [global.json](global.json), Docker for the integration tests and Node.js 22 for the user interface and the test of the image. The commands are in [AGENTS.md](AGENTS.md).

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
| `Auth__OwnPage` | `true` lets people sign in on a page of the user interface, see [Sign-in](#sign-in). |
| `Auth__Agents__Address` | The address of `/mcp` as agents reach it, such as `https://weather.example/mcp`. A token issued for it opens `/mcp` and nothing else. Without this setting agents need a token for `Auth__Audience`. |
| `Auth__Agents__Scope` | The scopes for agents. Without it those of `Auth__Scope`. |
| `Load__Parallel` (16), `Load__Waiting` (100), `Load__TimeoutSeconds` (10) | How much the service does at the same time. It refuses the rest with `503` and `Retry-After`. |
| `Map__TilesUrl`, `Map__GlyphsUrl` | Where the browser gets the map from. By default [OpenFreeMap](https://openfreemap.org), with vector tiles in the [schema of OpenMapTiles](https://openmaptiles.org/schema/). |
| `Places__Address` | A place catalog, to find places by their name. It answers `/api/v1/places?q=&limit=` with `items` that have a `name`, a `position` with `lat` and `lon`, and maybe an `address` with `locality` and `country`. Without it the names of stations and of the places in forecasts are known. |
| `Places__TokenAddress`, `Places__ClientId`, `Places__ClientSecret`, `Places__Scope` | Where the service gets its own token for the place catalog, with the grant `client_credentials` |

Behind a proxy that ends TLS, the service needs `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` to name its own address correctly.

## Sign-in

`Auth__ClientId` and `Auth__ClientSecret` name the client with which people sign in to the user interface. They do so on the page of the identity provider, which leads back to `/auth/callback`.

With [Modgud](https://github.com/cocoar-dev/modgud) as the provider and `Auth__OwnPage=true`, the user interface asks for a code by e-mail or a passkey itself. Its page still leads to the one of the provider, for a password and everything else. The service passes the code or the passkey on, and the browser never gets a token. In Modgud this needs the native passwordless grants of the realm, and for the client:

- the grants `authorization_code`, `refresh_token`, `urn:cocoar:otp` and `urn:cocoar:passkey`,
- the capability `cap:trusted-forwarder`. Modgud limits the attempts of each address, and the service tells it which one the browser has. Behind a proxy it knows that only with `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`. It also limits the attempts itself, so that a flood of them does not use up what the client may ask.
- the host name of the user interface as the RP ID for passkeys.

A session ends when nobody has used it for 30 days, or after 8 hours when the provider gives no refresh token (`offline_access` in `Auth__Scope`). It survives a restart: the database keeps it, sealed with a key that only the cookie of the browser holds. A passkey can be set up in the first 15 minutes after signing in.

## Permissions

They are `wkp:read`, `wkp:edit` and `wkp:publish`, and the identity provider grants them. A change there holds with the next token. For the user interface that takes a minute at most when `Auth__Scope` contains `offline_access` and the provider gives refresh tokens: while somebody works, the service asks once a minute what that person may do, and ends the session of a locked account. While the provider does not answer, the last permissions hold, for 8 hours at most. Without refresh tokens they hold until the session ends.

## User interface

The service serves it at `/`. It looks up a place, searches for places, and lets people enter values and decide about deliveries, as far as their permissions allow. It speaks German and English.

To work on it, run one of these in `app/ui` after `corepack enable` and `pnpm install`:

| Command | Purpose |
|---|---|
| `pnpm dev` | With made-up data and no service. The cookie `mock-user` with `reader`, `editor` or `publisher` chooses who is signed in, and `nobody` leads to the sign-in page. Every code there is `123456`. |
| `pnpm dev:api` | With the service on `http://localhost:5190` |
| `pnpm theme` | With the Theme Editor, which writes `src/theme.json` and the styles for it |

## Data

The store comes without data. Import tools deliver into the schema `intake`, and the service checks each delivery. Until a new one is published, the one before stays visible.

### Typical weather

A person publishes it:

```sh
export WKP_IMPORT_CONNECTION="Host=…"
dotnet run --project tools/Wkp.Import -c Release -- dwd-climat
dotnet Wkp.Platform.dll publish --source dwd-climat
```

When the checks forbid it, `--force "<reason>"` publishes it nevertheless and keeps the reason.

| Source | Content | License |
|---|---|---|
| `dwd-climat` | Monthly values of the Deutscher Wetterdienst from about 3,000 stations. Takes a few minutes. | CC BY 4.0 |
| `ghcn-daily` | Daily values of NOAA from many more stations. Reads about 6 GB in about 10 minutes. | CC0 1.0 |

Once a year is enough, when the values of December are there. Typical is the average of the last ten complete years. A station with fewer than eight of them falls back to at least ten years since 1991, and the answer says so.

### Forecasts

The service publishes them itself, a few minutes after they arrive at the latest, when they pass its checks. A forecast that does not pass is refused, and `/health/data` says so.

```sh
dotnet run --project tools/Wkp.Import -c Release -- dwd-mosmix
dotnet run --project tools/Wkp.Import -c Release -- ecmwf-open-data
```

| Source | Content | License |
|---|---|---|
| `dwd-mosmix` | About 5,600 places of the world, from the Deutscher Wetterdienst. New every 6 hours, about 85 MB. | CC BY 4.0 |
| `ecmwf-open-data` | A grid of 25 km for the whole world, from ECMWF. New every 12 hours, about 200 MB. | CC BY 4.0 |

Start both every hour, with a scheduler of your choice. A tool ends at once when its source has nothing newer. A place within 50 km and 300 m of height answers first, and the grid answers where there is none. One source answers for all days of a value, whatever period is asked, so a day has the same value in every answer. Its temperatures are converted to the `elevation` of the question. A forecast that is older than 24 hours is not used any more: the answer says so and tells what is typical.

### Entries

People with `wkp:edit` enter, correct and retract values, also where no source knows anything. Each entry has a reason and an origin, and goes before every import. It holds at a station, or within a radius of up to 50 km at a similar height. The nearest entry counts, then the newest. A value for a day expires with the day.

An entry never changes: a new one takes its place, and the old one stays in the history. When a new import says something that is far from what it said at the time of the entry, the entry still counts and becomes visible for a review.

### Rights

An import tool needs a login role of its own with nothing but the rights of [importer-role.sql](database/importer-role.sql).

## Addresses

| Address | Answer |
|---|---|
| `/api/v1/me` | Who is signed in, with which permissions |
| `/api/v1/weather?lat=&lon=&elevation=&from=&until=&lang=` | The weather at a place for a period of up to 62 days: `forecast` for each day that has one, and `typical` for the days after them |
| `POST /api/v1/weather/query` | The same for up to 50 questions at once: `{"questions": [{"lat": 48.2, "lon": 16.4, "elevation": 180, "from": "2027-05-01", "until": "2027-05-08"}], "lang": "en"}`. Each one has its own answer or error, in the same order, and counts for the load on its own. |
| `/api/v1/climate?lat=&lon=&elevation=&lang=` | What is typical at a place for each month |
| `/api/v1/climate/search?month=&…` | Where the weather of a month is typically as wanted. See below. |
| `/api/v1/values?lat=&lon=&elevation=&field=&month=` or `&date=` | One value with everything about it: what counts, what the source says, what people entered, and what other stations nearby measured |
| `/api/v1/entries?past=` | What people entered, with what the sources say now. With `past=true` what is retracted or expired |
| `POST /api/v1/entries`, `/api/v1/entries/{id}/retract`, `/api/v1/entries/{id}/keep` | Enters a value, takes it back, or confirms it after the import changed. Needs `wkp:edit`. |
| `/api/v1/sources` | What each source delivered last, when the next delivery should come, and what was decided about the last ones |
| `/api/v1/places?q=` | Places, stations and places of forecasts by a part of their name |
| `/api/v1/reference` | The sources with their licenses, and the limits behind words such as `warm` |
| `/api/v1/intake`, `/api/v1/deliveries` | What import tools delivered, with the results of the checks. Seal, compare, publish or reject it here. Needs `wkp:publish`. |
| `/api/v1/openapi.json` | The description of the API |
| `/mcp` | Tools for agents through the [Model Context Protocol](https://modelcontextprotocol.io): `get_weather`, `get_climate`, `find_climate` and `get_coverage` ask the same as the API |
| `/health/live`, `/health/ready` | Whether the process runs, and whether it can answer |
| `/health/data` | How old the data of each source are, and whether the newest forecast was refused. Both are warnings, the status stays `200`. |

Every value comes with its station or place, its distance, and its years or the time of the forecast, or it is in `entries` when a person entered it, and every answer with the attribution that the licenses ask for. A value nobody knows is missing. Give the `elevation` where you know it: without it, a station on a mountain can speak for the valley.

### Search

`/api/v1/climate/search?month=9&lat=48.2&lon=16.4&radiusKm=1500&minTemperatureMax=25&maxRainDayShare=0.25` finds stations up to 1,500 km away with at least 25 °C and rain on at most a quarter of the days in September.

| Parameter | Meaning |
|---|---|
| `month` | 1 to 12 |
| `lat`, `lon`, `radiusKm` or `bbox=west,south,east,north` | The area. Without one the search is for the whole world. |
| `min…` and `max…` with `TemperatureMax`, `TemperatureMin`, `RainDayShare`, `RainAmount`, `SunshineHours`, `DayLength` | Limits for the values. The limits themselves are allowed. |
| `temperature`, `sun`, `rain`, `heavyRain` | The same in words, such as `temperature=warm,hot`. `/api/v1/reference` lists them. |
| `sort`, `limit` | `distance` or the name of a value, with `-` before it for the greatest first. Up to 50 results, 20 by default. |
| `positions` | With `true` the answer has the positions of all stations that fit, and of those that lack a value, for a map. Up to 5,000 of each, spread over the area. |

A result is a weather station with its own values, and no destination. Stations within 25 km and at a similar height share one result. A station that lacks a value of the search is no result, and the answer says how many of them there are.

### Agents

`/mcp` takes bearer tokens only, never the session of a browser. A client without a token learns from the answer where to sign in. In development without a provider, it needs the header `X-WKP-Request: 1`:

```sh
npx @modelcontextprotocol/inspector --cli http://localhost:5190/mcp --transport http --header "X-WKP-Request: 1" --method tools/list
```

## License

Copyright © 2026 COCOAR e.U. All rights reserved. This is not open source software: see [LICENSE](LICENSE).
