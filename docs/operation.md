# Operation

WKP is one container for `linux/amd64` with the API and the pages for the browser. It needs PostgreSQL with PostGIS and, outside of development, an OpenID Connect provider.

> [!IMPORTANT]
> WKP is not open source software. Running it needs the permission of the owner, see [LICENSE](../LICENSE).

## Start

Each release publishes `ghcr.io/cocoar-dev/wkp:<version>`. `latest` is the newest release, `staging` the newest pre-release. The image is private: you need an account of GitHub with access to it, and `docker login ghcr.io` before the first start.

```sh
docker run -d --name wkp -p 127.0.0.1:8080:8080 --env-file wkp.env ghcr.io/cocoar-dev/wkp:<version>
```

with `wkp.env`:

```sh
ConnectionStrings__Weather=Host=db.example;Database=wkp;Username=wkp;Password=…
Auth__Authority=https://identity.example
Auth__Audience=wkp
Auth__ClientId=wkp
Auth__ClientSecret=…
Auth__Scope=openid profile offline_access
ASPNETCORE_FORWARDEDHEADERS_ENABLED=true
```

- The service creates its schema at the start and updates it with each new version. Its role has to own the database, and the extension `postgis` has to be there or the role has to be allowed to create it.
- It is tested with PostgreSQL 18 and PostGIS 3.6.
- It listens on port 8080 without TLS. Put a proxy in front of it that ends TLS: the sign-in works with HTTPS only.
- With `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` it trusts the headers of the proxy, which it needs to name its own address. Then nobody may reach it past the proxy.

The store comes without data. [Import](import.md) fills it.

## Settings

Environment variables are read last and win. Before them the service reads `configuration.json` and `configuration.local.json` in the folder `/app/data`, with the same names as nested objects:

```json
{ "Load": { "Parallel": 8 } }
```

Changes count after a restart. The service refuses to start with settings that would leave it unprotected.

| Setting | Default | Meaning |
|---|---|---|
| `ConnectionStrings__Weather` | | The database. Required. |
| `Auth__Authority` | | The issuer of the OpenID Connect provider, with `https://`. Only the environment `Development` runs without one, and then serves this computer only. |
| `Auth__Audience` | | What tokens for the API must be issued for. Required with a provider. |
| `Auth__ClientId`, `Auth__ClientSecret` | | For the [sign-in](#sign-in) with a browser. Without them the API takes bearer tokens only. |
| `Auth__Scope` | `openid profile` | The scopes to ask for at the sign-in. Add `offline_access` for sessions that last. |
| `Auth__OwnPage` | `false` | `true` lets people sign in on a page of WKP. Needs Modgud. |
| `Auth__PermissionClaim` | `permission` | The claim with the [permissions](#permissions) |
| `Auth__Permissions__Read`, `…__Edit`, `…__Publish` | `wkp:read`, `wkp:edit`, `wkp:publish` | The values of this claim |
| `Auth__Agents__Address` | | The address of `/mcp` for [assistants](#assistants) |
| `Auth__Agents__Scope` | those of `Auth__Scope` | The scopes for assistants |
| `Load__Parallel` | 16 | How many questions the service answers at the same time. One caller gets three quarters of it at most. |
| `Load__Waiting` | 100 | How many more wait for their turn, half of them from one caller at most. The rest gets `503`. |
| `Load__TimeoutSeconds` | 10 | How long an answer may take, the wait included |
| `Map__TilesUrl` | [OpenFreeMap](https://openfreemap.org) | Where the browser gets the map from: a TileJSON with vector tiles in the [schema of OpenMapTiles](https://openmaptiles.org/schema/), and its tiles on the same host |
| `Map__GlyphsUrl` | OpenFreeMap | The letters of the map, with `{fontstack}` and `{range}`. Needs Noto Sans in regular and bold. |
| `Places__Address` | | A [place catalog](#place-catalog) |
| `Places__TokenAddress`, `Places__ClientId`, `Places__ClientSecret`, `Places__Scope` | | Where the service gets its own token for the place catalog, with the grant `client_credentials` |
| `Logging__LogLevel__Default` | `Information` | The least level to log. A namespace in place of `Default` sets it for that part. |
| `ASPNETCORE_HTTP_PORTS` | 8080 | The port |

The service opens up to `Load__Parallel` + 14 connections to the database.

## Sign-in

`Auth__ClientId` and `Auth__ClientSecret` name the client with which people sign in. They do so on the page of the identity provider, which leads back to `/auth/callback`.

A session ends when nobody has used it for 30 days, or after 8 hours when the provider gives no refresh token. It survives a restart: the database keeps it, sealed with a key that only the cookie of the browser holds.

With [Modgud](https://github.com/cocoar-dev/modgud) as the provider and `Auth__OwnPage=true`, WKP asks for a code by e-mail or a passkey itself, and still links to the page of the provider for everything else. The browser never gets a token. In Modgud this needs the native passwordless grants of the realm, and for the client:

- the grants `authorization_code`, `refresh_token`, `urn:cocoar:otp` and `urn:cocoar:passkey`
- the capability `cap:trusted-forwarder`, because the service tells Modgud the address of the browser and Modgud limits the attempts of each
- the host name of WKP as the RP ID for passkeys

## Permissions

| Value | Allows |
|---|---|
| `wkp:read` | To ask for weather and to see the sources |
| `wkp:edit` | Also to enter and retract values, and to see who did |
| `wkp:publish` | Also to read, and to decide about new typical weather |

The identity provider puts them into the claim `permission`, or into `resource_access` below the audience: `{"wkp": {"permissions": ["wkp:read"]}}`. `wkp:edit` and `wkp:publish` do not include each other.

A change holds with the next token. In the browser that takes a minute at most when there are refresh tokens: while somebody works, the service asks the provider once a minute what that person may do, and ends the session of a locked account. While the provider does not answer, the last permissions hold for up to 8 hours. Without refresh tokens they hold until the session ends.

A program signs in with an account of its own at the provider, gets a token for `Auth__Audience` with the permissions it needs, and sends it as a bearer token.

## Assistants

`/mcp` takes bearer tokens only, never the session of a browser. Assistants find the provider through `/.well-known/oauth-protected-resource/mcp`.

Set `Auth__Agents__Address` to the address as assistants reach it, such as `https://weather.example/mcp`, when the provider issues tokens for one address (RFC 8707). Such a token opens `/mcp` and nothing else. Without this setting they need a token for `Auth__Audience`, which works at `/mcp` in any case.

## Place catalog

Without one, people find stations and forecast places by name. A place catalog adds all the others. It is a service that answers `/api/v1/places?q=&limit=` like this:

```json
{ "items": [{ "name": "Eichberg", "position": { "lat": 47.5, "lon": 13.4 }, "address": { "locality": "Mitte", "country": "AT" } }] }
```

`address` may be missing. The catalog gets what people type into the field. When it does not answer within 3 seconds, the search goes on without it.

## Watch

| Address | Meaning |
|---|---|
| `/health/live` | The process runs |
| `/health/ready` | It can answer: the database is there and has the right schema. Otherwise `503`. |
| `/health/data` | How old the data of each source are. `status` is `current`, `overdue`, `refused` or `empty`, and the HTTP status stays `200`. Needs `wkp:read`. |

A forecast is overdue 12 hours after it was computed for `dwd-mosmix` and 24 hours for `ecmwf-open-data`. Typical weather is overdue after 400 days. A source without data counts as overdue too.

The container has a health check of its own that asks `/health/ready`. The log goes to the console and has no coordinates, periods or tokens.

## Backup and update

Everything is in the database. Back up all of it, for example with `pg_dump -Fc`. Imports can be repeated, but the entries of people cannot.

A new version updates the schema when it starts, completely or not at all. An older version refuses to start with a newer schema, so make a backup before an update: it is the way back.
