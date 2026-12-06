drop policy if exists "Members can delete calendar events" on public.band_events;
create policy "Members can delete calendar events"
on public.band_events for delete to authenticated
using (public.is_band_member(band_id) and event_type = 'event');

drop policy if exists "Members can delete calendar reminders" on public.band_messages;
create policy "Members can delete calendar reminders"
on public.band_messages for delete to authenticated
using (
    public.is_band_member(band_id)
    and sender_id is null
    and sender_email = 'MANAGER'
    and body like 'Calendar reminder: %'
    and image_path is null
);

grant delete on public.band_events, public.band_messages to authenticated;
