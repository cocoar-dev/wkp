# API

All addresses begin with `/api/v1` and answer in JSON. `/api/v1/openapi.json` describes every field. [Operation](operation.md) says how to get a token.

```sh
curl -H "Authorization: Bearer $TOKEN" \
  "https://weather.example/api/v1/weather?lat=48.2&lon=16.4&elevation=180&from=2027-05-01&until=2027-05-20&lang=en"
```

## Rules

- **What nobody knows is missing.** It is never 0 and never `null`.
- `forecast` is for single days. `typical` is an average and says nothing about a single day: never show it as a forecast.
- Give the `elevation` in metres where you know it. Without it, a station on a mountain can speak for the valley.
- Read `notes`. Each has a fixed `code` for programs and a `text` for people, in the language of `lang` (`en` or `de`, `en` by default).
- Show the `attribution` of the `sources` in an answer. The licenses ask for it, and `modification` says how the values differ from the original.
- Every value says where it is from: `origins` has the station, forecast place or grid cell by the name of the value, and `entries` has what people entered.
- Numbers have a point for the decimals. A parameter that is unknown is an error.

## Weather

| Address | Answer |
|---|---|
| `GET /weather?lat=&lon=&elevation=&from=&until=&lang=` | The weather at a place for a period of up to 62 days |
| `POST /weather/query` | The same for 1 to 50 questions at once |
| `GET /climate?lat=&lon=&elevation=&lang=` | What is typical at a place in each of the twelve months |
| `GET /history?lat=&lon=&elevation=&from=&until=&days=&lang=` | [What was measured on the same days in the last years](#the-last-years) |
| `GET /climate/search?month=&…` | [Where a month is typically as wanted](#search) |
| `GET /values?lat=&lon=&elevation=&field=&month=` or `&date=` | One value with everything about it: what the source says, what people entered, and what stations nearby measured |
| `GET /places?q=` | Places, stations and forecast places by a part of their name, from 2 letters on |
| `GET /reference` | The sources with their licenses, and the limits behind words such as `warm` |

`from` and `until` are days at the place. `forecast.days` has today and the nine days after it, as far as somebody forecasts them, and `typical` covers the days after the forecast in one set of values. Days that are over are left out, and a note says so.

Several questions in one request:

```json
{
  "questions": [
    { "lat": 48.2, "lon": 16.4, "elevation": 180, "from": "2027-05-01", "until": "2027-05-08" },
    { "lat": 47.1, "lon": 12.0, "elevation": 2400, "from": "2027-05-01", "until": "2027-05-08" }
  ],
  "lang": "en"
}
```

`results` has either an `answer` or an `error` for each one, in the same order. One that fails does not concern the others.

## Values

| Field | Unit | Forecast | Typical |
|---|---|---|---|
| `temperatureMax`, `temperatureMin` | °C | of the day | average of the days |
| `rainAmount` | mm | of the day, snow as the water it melts to | a month |
| `rainProbability` | 0 to 1 | for at least 1 mm on the day | |
| `rainDayShare` | 0 to 1 | | share of the days with at least 1 mm |
| `gustMax` | m/s | strongest gust | |
| `sunshineHours` | hours | | a day |
| `condition` | word | `clear`, `partly_cloudy`, `cloudy`, `fog`, `rain`, `sleet`, `snow`, `thunderstorm` | |
| `sunrise`, `sunset` | time | of the day | |
| `dayLength` | hours | | from sunrise to sunset |
| `traits`, `text` | words | | the values as keys such as `warm`, and as a short sentence |

## The last years

```
/api/v1/history?lat=48.2&lon=16.4&elevation=180&from=02-01&until=02-29
```

says how each February of the last ten complete years was. `from` and `until` are a month and a day, at most 92 days. When `until` is before `from`, it is in the next year. 29 February is left out where a year has none.

| Field | Content |
|---|---|
| `years` | One for each year, the earliest first. `year` is the one of the first day. |
| `runningYear` | The year that is not over yet, as soon as something was measured. It is in neither `average` nor `extremes`. |
| `temperatureMax`, `temperatureMin` | The average of the days in °C. Missing when more than one of ten days is, and with fewer than ten days when any is. |
| `rainAmount`, `rainDays` | The sum in mm, and the days with at least 1 mm. Missing in the same cases. |
| `snowDepth` | The deepest snow on the ground in cm. Many stations tell of snow only while it lies, so a missing value is not 0. |
| `warmest`, `coldest`, `wettest` | The day and its value, also of a year without enough days |
| `days` | The values of each day, with `days=true` |
| `average`, `extremes` | Of all the `years` |
| `origins` | The station of each value, in how many `completeYears` it measured enough days, and up to when |

Nothing before `firstYear` is known: say "in the last ten years", not "ever". A station needs three complete years.

## Search

```
/api/v1/climate/search?month=9&lat=48.2&lon=16.4&radiusKm=1500&minTemperatureMax=25&maxRainDayShare=0.25
```

finds stations up to 1,500 km away with at least 25 °C and rain on at most a quarter of the days in September.

| Parameter | Meaning |
|---|---|
| `month` | 1 to 12 |
| `lat`, `lon`, `radiusKm` or `bbox=west,south,east,north` | The area. Without one the search is for the whole world. |
| `min…` and `max…` with `TemperatureMax`, `TemperatureMin`, `RainDayShare`, `RainAmount`, `SunshineHours`, `DayLength` | Limits for the values. The limits themselves are allowed. |
| `temperature`, `sun`, `rain`, `heavyRain` | The same in words, such as `temperature=warm,hot`. `/reference` lists them. `heavyRain` is `true` or `false`. |
| `sort` | `distance` or the name of a value, with `-` before it for the greatest first. By default the nearest first, and without a center the warmest. |
| `limit` | Up to 50 results, 20 by default |
| `positions` | With `true` the answer has the positions of all stations that fit, and of those that lack a value, for a map. Up to 5,000 of each, spread over the area. |
| `lang` | `en` or `de` |

A result is a weather station with its own values, and no destination. Stations within 25 km and at a similar height share one result, and `nearby` counts them. A station that lacks a value of the search is no result: `unknown` counts them.

## Entries

| Address | Purpose |
|---|---|
| `GET /entries` | What people entered and counts, with what the sources say now. With `past=true` what is retracted or expired. The newest 200. |
| `POST /entries` | Enters a value. Needs `wkp:edit`, as the two below. |
| `POST /entries/{id}/retract` | Takes it back. The body is `{}`, or has a `note`. |
| `POST /entries/{id}/keep` | Confirms it after the import changed |

```json
{
  "field": "temperatureMax", "month": 7, "value": 23.8,
  "lat": 47.2, "lon": 12.1, "elevation": 600, "radiusKm": 8, "place": "Seetal",
  "reason": "The nearest station is much higher up.", "origin": "Records of the municipality"
}
```

- `month` is for typical weather, `date` for today or one of the nine days after it.
- `station` with `source` and `id` takes the place of `lat`, `lon`, `elevation` and `radiusKm`: a station for a month, a forecast place for a day.
- The field `condition` takes `condition` in place of `value`.
- When there is an entry for the same already, the answer is `409`. Name it in `replaces` to put yours in its place.

[Look after the data](care.md) explains what an entry does.

## Sources and deliveries

`GET /sources` says what each source delivered last, when the next forecast should come, and what was decided about the last 30 deliveries. Everything else needs `wkp:publish`:

| Address | Purpose |
|---|---|
| `GET /intake` | What import tools delivered and nobody has had checked yet |
| `POST /intake/{id}/seal` | Takes it over and checks it. Not for forecasts: the service takes them itself. |
| `GET /deliveries`, `/deliveries/{id}` | The last 100 checked deliveries, or one, with its findings |
| `GET /deliveries/{id}/changes?field=` | How it compares with what is published, until somebody decides |
| `POST /deliveries/{id}/publish` | Publishes it. Against the findings it needs `"force": true` and a `note`. |
| `POST /deliveries/{id}/reject` | Rejects it. The body is `{}`, or has a `note`. |

## Who asks

Send a bearer token of the identity provider. `GET /me` says who that is and with which permissions. In the browser the session does it: then every request that changes something, and every other `POST`, needs the header `X-WKP-Request: 1`.

## Errors

Errors are `application/problem+json` with a `code` and a `detail`:

| Status | `code` | Meaning |
|---|---|---|
| 400 | `invalid` | The question is wrong, `detail` says how |
| 400 | `period_past` | The whole period is over. `/history` answers for past years. |
| 401 | `unauthenticated` | No token, or one that is not valid |
| 403 | `forbidden` | The permission or the header is missing |
| 404 | `not_found` | There is no such address, entry or delivery |
| 409 | `conflict` | Somebody was faster, or it is decided already |
| 500 | `failed` | A fault. The log of the service says why. |
| 503 | `unavailable` | Too much to do, or the database or the identity provider is away. Try again after `Retry-After` seconds. |

A request may have at most 1 MB.
