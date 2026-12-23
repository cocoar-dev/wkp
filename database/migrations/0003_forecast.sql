-- Forecasts, from the delivery of an import tool to the published values. The service publishes them itself after its checks.

-- How often the source computes a new forecast. Null for typical weather.
alter table weather.source add issued_every_hours int check (issued_every_hours > 0);

insert into weather.source
  (key, name, kind, license, license_url, attribution, modification, license_checked_on, overdue_after_hours, issued_every_hours) values
  ('dwd-mosmix', 'DWD MOSMIX', 'forecast', 'CC-BY-4.0', 'https://creativecommons.org/licenses/by/4.0/', 'Data basis: Deutscher Wetterdienst',
   'Hourly values combined into days', '2026-12-23', 12, 6),
  ('ecmwf-open-data', 'ECMWF Open Data', 'forecast', 'CC-BY-4.0', 'https://creativecommons.org/licenses/by/4.0/',
   'This service is based on data and products of the European Centre for Medium-Range Weather Forecasts (ECMWF). Source: www.ecmwf.int. '
   'ECMWF does not accept any liability whatsoever for any error or omission in the data, their availability, or for any loss or damage arising from their use.',
   'Values of several hours combined into days, and temperatures adjusted to the elevation of the place', '2026-12-23', 24, 12);

alter table intake.delivery add issued_at timestamptz;

create table intake.forecast (
  delivery_id bigint not null,
  external_id text not null,
  -- At the point. The first element of each array is for it, and every further one for the next day. Null is not known.
  first_day date not null,
  condition text[] not null,
  temperature_max real[] not null,
  temperature_min real[] not null,
  rain_probability real[] not null,
  rain_amount real[] not null,
  gust_max real[] not null,
  primary key (delivery_id, external_id),
  foreign key (delivery_id, external_id) references intake.point on delete cascade
);

-- So that an import tool, which cannot read the published weather, does not fetch a forecast twice.
-- The service publishes a forecast itself, or refuses it when its checks forbid it. Nobody can publish it later: a newer one comes soon.
alter table weather.delivery add refused boolean not null default false check (not refused or status = 'rejected');

create view intake.seen as
  select source_key, issued_at from intake.delivery where issued_at is not null
  union all
  select source_key, issued_at from weather.delivery where issued_at is not null;

-- The published forecast of each point, always of the newest delivery. Degrees Celsius, shares from 0 to 1, millimetres and metres per second.
create table weather.forecast (
  point_id bigint primary key references weather.point,
  delivery_id bigint not null references weather.delivery,
  first_day date not null,
  condition text[] not null,
  temperature_max real[] not null,
  temperature_min real[] not null,
  rain_probability real[] not null,
  rain_amount real[] not null,
  gust_max real[] not null
);
create index forecast_delivery on weather.forecast (delivery_id);
