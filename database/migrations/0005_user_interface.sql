-- What the user interface needs to maintain entries.

-- The name of the place as the person knew it. The store itself knows no places.
alter table weather.entry add place text check (place <> '');
-- Of the place, in metres. An entry does not hold at another height, just as the values of a station do not.
alter table weather.entry add elevation real check (elevation between -500 and 9000);

-- Somebody looked at an entry again after the import had changed, and the entry stays. The newest row replaces what the entry says about
-- the import, so that the entry itself never changes.
create table weather.entry_review (
  id bigint generated always as identity primary key,
  entry_id uuid not null references weather.entry,
  known jsonb,
  reviewed_by text not null check (reviewed_by <> ''),
  reviewed_revision bigint not null references weather.revision
);
create index entry_review_entry on weather.entry_review (entry_id, id desc);

create function weather.keep_entry_review() returns trigger language plpgsql as $$
begin
  raise exception 'A review of an entry is never changed or deleted.' using errcode = 'restrict_violation';
end $$;
create trigger review_is_kept before update or delete on weather.entry_review for each row execute function weather.keep_entry_review();

create index entry_current_month on weather.entry (month) where retracted_revision is null and month is not null;

-- When somebody or the service itself decided about a delivery.
alter table weather.delivery add decided_at timestamptz;
update weather.delivery d set decided_at = coalesce((select r.created_at from weather.revision r where r.id = d.published_revision), d.sealed_at)
where d.decided_by is not null;

-- To find a station or a place of a forecast by its name. The cells of a grid have none.
create index point_name on weather.point (lower(name)) where name is not null;
