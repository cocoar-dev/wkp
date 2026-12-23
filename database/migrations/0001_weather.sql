-- The published weather and what people enter by hand. Only the service writes here, never an import tool.
create extension if not exists postgis;

create schema weather;

-- Every change gets one revision, which says who made it.
create table weather.revision (
  id bigint generated always as identity primary key,
  created_at timestamptz not null default now(),
  actor text not null check (actor <> ''),
  action text not null,
  note text
);

-- A new source is a row here and an import tool. Nothing else depends on which sources there are.
create table weather.source (
  key text primary key check (key ~ '^[a-z][a-z0-9_-]{1,30}$'),
  name text not null,
  -- What it delivers: values of single days ahead, or what is typical for a month.
  kind text not null check (kind in ('forecast', 'typical')),
  license text not null,
  license_url text not null,
  -- The wording that the license asks for. It goes into every answer with a value of this source.
  attribution text,
  -- When somebody last read that the license allows to store, change and hand on the data, also commercially.
  license_checked_on date not null,
  -- Beyond this age a newer delivery should have come.
  overdue_after_hours int not null check (overdue_after_hours > 0)
);

-- A state of the data of a source. It becomes visible completely or not at all.
create table weather.delivery (
  id bigint generated always as identity primary key,
  source_key text not null references weather.source,
  -- The name the source gives this state, such as the run of a model.
  release text not null,
  -- When the source computed its forecast.
  issued_at timestamptz,
  retrieved_at timestamptz not null,
  published_revision bigint references weather.revision
);

create index delivery_published on weather.delivery (source_key, published_revision desc) where published_revision is not null;

-- Where a source has values for: a station, a place of a forecast or a cell of a grid.
create table weather.point (
  id bigint generated always as identity primary key,
  source_key text not null references weather.source,
  external_id text not null,
  kind text not null check (kind in ('station', 'forecast_place', 'grid_cell')),
  name text,
  position geography(point, 4326) not null,
  -- In metres. Null when the source does not say it, which is not the same as sea level.
  elevation real,
  unique (source_key, external_id)
);

create index point_position on weather.point using gist (position);

-- One value that a person entered. It takes precedence over every import.
create table weather.entry (
  id uuid primary key,
  -- Where it holds: at a point of a source, or within a radius. The position is kept in both cases, so that an entry
  -- outlives the point when its source is removed. A new entry has one of the two, which the trigger below checks.
  point_id bigint references weather.point on delete set null,
  position geography(point, 4326) not null,
  radius_metres int check (radius_metres between 1 and 50000),
  check (point_id is null or radius_metres is null),
  -- When it holds: in a month of every year, or on one day.
  month int check (month between 1 and 12),
  day date,
  check ((month is null) <> (day is null)),
  -- The last day on which the entry counts. For a day only, and never after it.
  valid_until date,
  check ((day is null) = (valid_until is null)),
  check (valid_until <= day),
  -- Degrees Celsius, shares from 0 to 1, millimetres, hours per day and metres per second.
  quantity text not null,
  check (case when month is not null
    then quantity in ('temperature_max', 'temperature_min', 'rain_day_share', 'rain_amount', 'sunshine_hours')
    else quantity in ('condition', 'temperature_max', 'temperature_min', 'rain_probability', 'rain_amount', 'gust_max') end),
  value jsonb not null,
  check (jsonb_typeof(value) = case quantity when 'condition' then 'string' else 'number' end),
  -- What the sources said when the person decided. An import that says something else later becomes visible for a review.
  known jsonb,
  reason text not null check (reason <> ''),
  -- Where the person has the value from. The rules for rights hold for it as well.
  origin text not null check (origin <> ''),
  recorded_by text not null check (recorded_by <> ''),
  recorded_revision bigint not null references weather.revision,
  retracted_by text,
  retracted_revision bigint references weather.revision,
  check ((retracted_by is null) = (retracted_revision is null))
);

-- At a point one value counts. Entries with a radius may overlap.
create unique index entry_current on weather.entry (point_id, quantity, month, day) nulls not distinct
  where retracted_revision is null and point_id is not null;
create index entry_position on weather.entry using gist (position) where retracted_revision is null;

-- An entry is never changed or deleted: it is retracted, and another one takes its place. That is its history.
create function weather.keep_entry() returns trigger language plpgsql as $$
begin
  if tg_op = 'INSERT' then
    if new.point_id is null and new.radius_metres is null then
      raise exception 'An entry needs a point or a radius.' using errcode = 'check_violation';
    end if;
    return new;
  end if;
  if tg_op = 'UPDATE' then
    -- The source of its point is removed.
    if new.point_id is null and to_jsonb(new) - 'point_id' = to_jsonb(old) - 'point_id' then
      return new;
    end if;
    if old.retracted_revision is null and new.retracted_revision is not null
      and to_jsonb(new) - '{retracted_by,retracted_revision}'::text[] = to_jsonb(old) - '{retracted_by,retracted_revision}'::text[] then
      return new;
    end if;
  end if;
  raise exception 'An entry is only retracted, never changed or deleted.' using errcode = 'restrict_violation';
end $$;

create trigger entry_is_kept before insert or update or delete on weather.entry for each row execute function weather.keep_entry();
create trigger entries_are_kept before truncate on weather.entry for each statement execute function weather.keep_entry();
