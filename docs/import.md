# Import

The service never asks a source itself. Import tools fetch the data and deliver them into the schema `intake`, and the service checks each delivery before it counts. Until then the one before stays visible.

## Sources

| Source | Content | Reads | License |
|---|---|---|---|
| `dwd-mosmix` | Forecasts for about 5,600 places of the world, from the Deutscher Wetterdienst. New every 6 hours. | about 85 MB | CC BY 4.0 |
| `ecmwf-open-data` | Forecasts on a grid of 25 km for the whole world, from ECMWF. New every 12 hours. | about 200 MB | CC BY 4.0 |
| `dwd-climat` | Typical weather of about 3,000 stations, from the Deutscher Wetterdienst | a few minutes | CC BY 4.0 |
| `ghcn-daily` | Typical weather of many more stations, from NOAA | about 6 GB in about 10 minutes | CC0 1.0 |
| `ghcn-days` | What about 66,000 stations measured on each day of the last ten years, from NOAA | about 2 GB the first time, then about 300 MB | CC0 1.0 |

The tools need the .NET SDK of [global.json](../global.json), this repository, the database, and HTTPS to `opendata.dwd.de`, `storage.googleapis.com` or `noaa-ghcn-pds.s3.amazonaws.com`. They are not part of the container image.

## A role for the tools

Give them a login role with nothing but the rights they need, after the service has started once:

```sh
psql -d wkp -c "create role wkp_importer login password '…'"
psql -d wkp -v importer=wkp_importer -f database/importer-role.sql
```

Run the second command again when a new version brings another table. The one with the measured days did.

## Forecasts

Start both every hour, with a scheduler of your choice:

```sh
export WKP_IMPORT_CONNECTION="Host=…;Database=wkp;Username=wkp_importer;Password=…"
dotnet run --project tools/Wkp.Import -c Release -- dwd-mosmix
dotnet run --project tools/Wkp.Import -c Release -- ecmwf-open-data
```

A tool ends at once when its source has nothing newer. The service looks for new deliveries every 30 seconds and publishes a forecast itself when it passes the checks. It refuses one that

- has no usable value or does not say when it was computed,
- is not newer than the published one,
- has less than 80 % of the points before, or
- is more than 15 °C away from the forecast before at more than 5 % of the points.

The last two count only while the published forecast is at most 24 hours old. A forecast that is older than that is not used any more: answers then have what is typical, and say so.

A forecast place within 50 km and 300 m of height answers first, and the grid where there is none. One source answers for all days of a value, whatever period is asked, so a day has the same value in every answer.

## Typical weather

Once a year is enough, when the values of December are there:

```sh
dotnet run --project tools/Wkp.Import -c Release -- dwd-climat
```

Typical is the average of the last ten complete years. A station needs values for at least eight of them. Otherwise at least ten years since 1991 count, and the answers say so.

A person publishes it, [in the browser](care.md#new-data) or on the server:

```sh
docker exec wkp dotnet Wkp.Platform.dll publish --source dwd-climat
```

This takes the latest delivery that is complete, checks it and publishes it. When the checks forbid it, `--force "<reason>"` publishes it nevertheless and keeps the reason. The exit code is 0 when it is published, 1 when not, and 2 when the arguments are wrong.

## Measured days

Once a month, with the same scheduler:

```sh
dotnet run --project tools/Wkp.Import -c Release -- ghcn-days
```

The first run fetches the last ten years and the running one. Each further one fetches the last two years only, because stations deliver late and the source corrects values, and what is missing. The first run needs 1.5 GB of memory, a further one less than half of it.

A person publishes the first delivery, as typical weather above. The service publishes the next ones itself, unless the [checks](care.md#new-data) stop one. The store keeps ten complete years and the running one, with about 600 MB in the database.

## A tool of your own

Any program that can write to PostgreSQL can deliver. The source has to be in the table `weather.source`, with its license: a migration adds it. In one transaction:

1. Insert a row into `intake.delivery` with `source_key`, `release`, `tool` and `retrieved_at`, for a forecast also `issued_at`. Keep its `id`.
2. Insert the points into `intake.point`. `external_id` is the identifier at the source, `kind` is `station`, `forecast_place` or `grid_cell`, and `elevation` is in metres.
3. Insert the values:
   - typical weather into `intake.typical`, one row for each point and `quantity`, with twelve `months`, the first and the last year, and how many `years` the month with the fewest of them has
   - forecasts into `intake.forecast`, one row for each point, with `first_day` at the point and one element for each day in every array, `null` where nothing is known
   - measured days into `intake.daily`, one row for each station and `year`. The first element of each array is for 1 January, and `null` is for a day that nobody knows. A delivery replaces the years it has.
4. Set `completed_at`, `point_count` and `value_count` in `intake.delivery`. For forecasts and measured days, `value_count` is the number of the rows.

| `quantity` or column | Unit | In |
|---|---|---|
| `temperature_max`, `temperature_min` | °C | both |
| `rain_amount` | mm, a month or a day | both |
| `rain_day_share` | 0 to 1, days with at least 1 mm | typical weather |
| `sunshine_hours` | hours a day | typical weather |
| `rain_probability` | 0 to 1 | forecasts |
| `gust_max` | m/s | forecasts |
| `condition` | `clear`, `partly_cloudy`, `cloudy`, `fog`, `rain`, `sleet`, `snow`, `thunderstorm` | forecasts |

`intake.daily` has whole numbers: `temperature_max` and `temperature_min` in tenths of a degree, `rain_amount` in tenths of a millimetre, and `snow_depth` in centimetres. A year of a station with an impossible value is left out.

`intake.known_year` says which years of measured days are published. `intake.seen` says which forecasts the store has seen already, by `source_key` and `issued_at`.
