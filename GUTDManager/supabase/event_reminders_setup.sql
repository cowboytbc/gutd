create extension if not exists pg_cron with schema pg_catalog;

alter table public.band_events
    add column if not exists time_zone text not null default 'UTC';

alter table public.band_messages
    alter column sender_id drop not null;

create table if not exists public.band_event_reminders (
    event_id uuid not null references public.band_events(id) on delete cascade,
    days_before smallint not null check (days_before in (7, 4, 1, 0)),
    scheduled_for timestamptz not null,
    sent_at timestamptz,
    primary key (event_id, days_before)
);

alter table public.band_event_reminders enable row level security;
revoke all on public.band_event_reminders from public, anon, authenticated;

create index if not exists band_event_reminders_due_idx
    on public.band_event_reminders (scheduled_for)
    where sent_at is null;

create or replace function public.process_band_event_reminders()
returns void
language plpgsql
security definer
set search_path = public, pg_temp
as $$
declare
    due_reminder record;
    countdown text;
    reminder_body text;
begin
    insert into public.band_event_reminders (event_id, days_before, scheduled_for)
    select
        e.id,
        offsets.days_before,
        schedule.scheduled_for
    from public.band_events e
    cross join (values (7::smallint), (4::smallint), (1::smallint), (0::smallint)) offsets(days_before)
    join pg_timezone_names zones on zones.name = e.time_zone
    cross join lateral (
        select (
            (
                (e.starts_at at time zone e.time_zone)::date - offsets.days_before
            ) + case
                when offsets.days_before = 0
                    then least(time '09:00', (e.starts_at at time zone e.time_zone)::time)
                else time '09:00'
            end
        ) at time zone e.time_zone as scheduled_for
    ) schedule
    where e.starts_at > now()
      and e.booking_status not in ('cancelled', 'completed')
      and schedule.scheduled_for > now()
    on conflict (event_id, days_before) do update
        set scheduled_for = excluded.scheduled_for
        where band_event_reminders.sent_at is null
          and band_event_reminders.scheduled_for is distinct from excluded.scheduled_for;

    for due_reminder in
        select
            reminder.event_id,
            reminder.days_before,
            event.band_id,
            event.title,
            event.location,
            event.event_type
        from public.band_event_reminders reminder
        join public.band_events event on event.id = reminder.event_id
        where reminder.sent_at is null
          and reminder.scheduled_for <= now()
          and event.booking_status not in ('cancelled', 'completed')
        order by reminder.scheduled_for, reminder.event_id, reminder.days_before
        for update of reminder skip locked
    loop
        countdown := case due_reminder.days_before
            when 7 then 'in 7 days'
            when 4 then 'in 4 days'
            when 1 then 'tomorrow'
            else 'today'
        end;

        reminder_body := format(
            'Calendar reminder: %s "%s" is %s.%s',
            case due_reminder.event_type when 'show' then 'Show' else 'Event' end,
            left(due_reminder.title, 300),
            countdown,
            case
                when nullif(btrim(due_reminder.location), '') is null then ''
                else format(' Location: %s', left(btrim(due_reminder.location), 300))
            end
        );

        insert into public.band_messages (band_id, sender_id, sender_email, body)
        values (due_reminder.band_id, null, 'MANAGER', reminder_body);

        update public.band_event_reminders
        set sent_at = clock_timestamp()
        where event_id = due_reminder.event_id
          and days_before = due_reminder.days_before;
    end loop;
end;
$$;

revoke all on function public.process_band_event_reminders() from public, anon, authenticated;

do $$
declare
    existing_job record;
begin
    for existing_job in
        select jobid
        from cron.job
        where jobname = 'stagefolio-event-reminders'
    loop
        perform cron.unschedule(existing_job.jobid);
    end loop;

    perform cron.schedule(
        'stagefolio-event-reminders',
        '* * * * *',
        'select public.process_band_event_reminders();'
    );
end;
$$;
