-- Single append-only write-model events table (spec §2.5), one database file per tenant.
-- The event stream IS the audit trail (spec §1); nothing here is ever updated or deleted.

create table if not exists events (
  event_sequence  integer primary key autoincrement,
  event_id        text    not null unique,
  stream_id       text    not null,
  stream_version  integer not null,
  event_type      text    not null,
  occurred_utc    text    not null,
  user_id         text    not null,
  payload         text    not null,
  blob            blob,
  unique (stream_id, stream_version)
);

create index if not exists ix_events_stream on events (stream_id, stream_version);
create index if not exists ix_events_type   on events (event_type);
