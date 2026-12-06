alter table public.band_events
    add column if not exists event_type text not null default 'event',
    add column if not exists booking_status text not null default 'planned',
    add column if not exists promoter_contact_id uuid
        references public.band_contacts(id) on delete set null,
    add column if not exists ticket_url text not null default '';

do $$
begin
    if not exists (
        select 1
        from pg_constraint
        where conrelid = 'public.band_events'::regclass
          and conname = 'band_events_event_type_check'
    ) then
        alter table public.band_events
            add constraint band_events_event_type_check
            check (event_type in ('event', 'show'));
    end if;

    if not exists (
        select 1
        from pg_constraint
        where conrelid = 'public.band_events'::regclass
          and conname = 'band_events_booking_status_check'
    ) then
        alter table public.band_events
            add constraint band_events_booking_status_check
            check (booking_status in ('planned', 'hold', 'confirmed', 'completed', 'cancelled'));
    end if;
end;
$$;
