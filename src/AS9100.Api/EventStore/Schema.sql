-- Single append-only write-model events table (spec §2.5).
-- The event stream IS the audit trail (spec §1); nothing here is ever updated or deleted.

create table if not exists events (
  event_sequence  bigserial   primary key,
  event_id        uuid        not null unique,
  stream_id       uuid        not null,
  stream_version  int         not null,
  event_type      text        not null,
  occurred_utc    timestamptz not null,
  user_id         text        not null,
  payload         jsonb       not null,
  blob            bytea       null,
  constraint uq_events_stream_version unique (stream_id, stream_version)
);

create index if not exists ix_events_stream on events (stream_id, stream_version);
create index if not exists ix_events_type   on events (event_type);
