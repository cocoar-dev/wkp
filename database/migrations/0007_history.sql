-- What stations measured on each day of the last years, from the delivery of an import tool to the published values.

alter table weather.source drop constraint source_kind_check, add constraint source_kind_check check (kind in ('forecast', 'typical', 'history'));

insert into weather.source (key, name, kind, license, license_url, attribution, modification, license_checked_on, overdue_after_hours) values
  ('ghcn-days', 'GHCN-Daily, single days', 'history', 'CC0-1.0', 'https://registry.opendata.aws/noaa-ghcn/',
   'NOAA National Centers for Environmental Information, Global Historical Climatology Network daily',
   'Values that failed a check of the source are left out, and the days are combined', '2026-12-23', 960);

-- One row for each station and year. The first element of each array is for 1 January, and what comes after the last one is not known.
-- Null is not known either, which is not the same as 0. Arrays of small numbers, because there are hundreds of millions of them.
create table intake.daily (
  delivery_id bigint not null,
  external_id text not null,
  year int not null check (year between 1700 and 2200),
  -- Tenths of a degree Celsius.
  temperature_max smallint[] not null,
  temperature_min smallint[] not null,
  -- Tenths of a millimetre.
  rain_amount smallint[] not null,
  -- Centimetres.
  snow_depth smallint[] not null,
  primary key (delivery_id, external_id, year),
  foreign key (delivery_id, external_id) references intake.point on delete cascade
);

-- The same for sealed deliveries. What counts is in daily_year: publishing changes only that, whatever the number of values.
create table weather.daily (
  external_id text not null,
  year int not null,
  delivery_id bigint not null references weather.delivery on delete cascade,
  temperature_max smallint[] not null,
  temperature_min smallint[] not null,
  rain_amount smallint[] not null,
  snow_depth smallint[] not null,
  primary key (external_id, year, delivery_id)
);
create index daily_delivery on weather.daily (delivery_id, year);

-- Which delivery has the values of a year. A delivery replaces the years it has, and the others stay.
create table weather.daily_year (
  source_key text not null references weather.source,
  year int not null,
  delivery_id bigint not null references weather.delivery,
  primary key (source_key, year)
);

-- So that an import tool, which cannot read the published weather, fetches only the years that are missing or can still change.
create view intake.known_year as select source_key, year from weather.daily_year;
