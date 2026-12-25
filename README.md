# WKP

WKP, the Weather Knowledge Platform, stores forecasts, typical weather and measured days from several sources. It answers what the weather will be at a place for the next ten days, what is typical there for the time beyond, and how the same days were in each of the last ten years.

<p>
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/img/look-dark.webp">
  <img src="docs/img/look-light.webp" alt="The weather in Eichberg: ten days of forecast, and beside them what is typical for the days after">
</picture>
</p>

- **Look up a place**: a forecast for each day, the typical year, and for every value the station it is from.
- **Compare the last years**: whether February was ever as warm as this one, and what it is usually like at Christmas.
- **Search by weather**: where a month is typically warm, dry or sunny.
- **Correct it**: people enter values where a source is wrong or knows nothing. Their entries go before every import.
- **Decide what counts**: the service checks new data before anybody sees them.
- **Ask from anywhere**: an HTTP API, and tools for AI assistants.

Everything runs on your own server with PostgreSQL. It answers from its own store and never asks a weather service while somebody waits.

## Documentation

- [Look up weather](docs/weather.md)
- [Look after the data](docs/care.md)
- [API](docs/api.md) and [assistants](docs/assistants.md)
- [Operation](docs/operation.md) and [import](docs/import.md)
- [Development](docs/development.md)

## License

Copyright © 2026 COCOAR e.U. All rights reserved. This is not open source software, and using it needs permission: see [LICENSE](LICENSE).
