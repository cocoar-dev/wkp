-- What is typical for a month, from the delivery of an import tool to the published values.
--
-- intake   Written by import tools. Nothing in it is published.
-- weather  Written by the service only. A sealed delivery is a copy that the tool cannot change any more.

create schema intake;

create table intake.delivery (
  id bigint generated always as identity primary key,
  source_key text not null,
  release text not null,
  tool text not null,
  retrieved_at timestamptz not null,
  -- Set last. Without it the delivery is incomplete.
  completed_at timestamptz,
  point_count int,
  value_count int,
  check ((completed_at is null) = (point_count is null) and (completed_at is null) = (value_count is null))
);

create table intake.point (
  delivery_id bigint not null references intake.delivery on delete cascade,
  external_id text not null,
  kind text not null,
  name text,
  lat double precision not null,
  lon double precision not null,
  elevation real,
  primary key (delivery_id, external_id)
);

create table intake.typical (
  delivery_id bigint not null,
  external_id text not null,
  quantity text not null,
  -- January to December.
  months real[] not null,
  from_year int not null,
  until_year int not null,
  -- How many years the month with the fewest of them has.
  years int not null,
  primary key (delivery_id, external_id, quantity),
  foreign key (delivery_id, external_id) references intake.point on delete cascade
);

-- How the values differ from what the source publishes. Licenses ask to say so.
alter table weather.source add modification text;

insert into weather.source (key, name, kind, license, license_url, attribution, modification, license_checked_on, overdue_after_hours) values
  ('dwd-climat', 'DWD CLIMAT', 'typical', 'CC-BY-4.0', 'https://creativecommons.org/licenses/by/4.0/', 'Data basis: Deutscher Wetterdienst',
   'Monthly values averaged over several years', '2026-12-23', 9600),
  ('ghcn-daily', 'GHCN-Daily', 'typical', 'CC0-1.0', 'https://registry.opendata.aws/noaa-ghcn/',
   'NOAA National Centers for Environmental Information, Global Historical Climatology Network daily',
   'Daily values averaged over several years', '2026-12-23', 9600);

alter table weather.delivery
  add intake_id bigint unique,
  add tool text,
  add sealed_at timestamptz not null default now(),
  add sealed_by text,
  add point_count int not null default 0,
  add value_count int not null default 0,
  add status text not null default 'checked' check (status in ('checked', 'blocked', 'published', 'rejected')),
  -- What the checks found, compared with the delivery that was published at that time.
  add findings jsonb not null default '[]',
  add compared_with bigint references weather.delivery,
  add decided_by text,
  add decision_note text,
  add constraint delivery_is_published check ((status = 'published') = (published_revision is not null));

create table weather.delivered_point (
  delivery_id bigint not null references weather.delivery on delete cascade,
  external_id text not null,
  kind text not null,
  name text,
  position geography(point, 4326) not null,
  elevation real,
  primary key (delivery_id, external_id)
);

create table weather.delivered_typical (
  delivery_id bigint not null,
  external_id text not null,
  quantity text not null,
  months real[] not null,
  from_year int not null,
  until_year int not null,
  years int not null,
  primary key (delivery_id, external_id, quantity),
  foreign key (delivery_id, external_id) references weather.delivered_point on delete cascade
);

-- The published values. Temperatures in degrees Celsius, shares from 0 to 1, rain in millimetres per month, sunshine in hours per day.
create table weather.typical (
  point_id bigint not null references weather.point,
  quantity text not null check (quantity in ('temperature_max', 'temperature_min', 'rain_day_share', 'rain_amount', 'sunshine_hours')),
  delivery_id bigint not null references weather.delivery,
  months real[] not null check (cardinality(months) = 12 and array_position(months, null) is null),
  from_year int not null,
  until_year int not null,
  years int not null,
  primary key (point_id, quantity)
);
