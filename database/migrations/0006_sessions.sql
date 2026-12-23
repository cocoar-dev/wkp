-- The sessions of the user interface, so that they outlast the service.
create schema access;

create table access.session (
  -- Both columns are derived from the key that only the browser has: nobody finds out here who has a session, or opens one.
  id bytea primary key,
  content bytea not null,
  expires_at timestamptz not null
);

create index session_expiry on access.session (expires_at);
