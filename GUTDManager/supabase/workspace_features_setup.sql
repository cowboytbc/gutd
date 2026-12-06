alter table public.band_messages
    add column if not exists is_pinned boolean not null default false;

create or replace function public.set_band_message_pinned(
    p_message_id bigint,
    p_is_pinned boolean
)
returns void
language plpgsql
security definer
set search_path = public, pg_temp
as $$
declare
    message_band_id uuid;
begin
    select band_id into message_band_id
    from public.band_messages
    where id = p_message_id;

    if message_band_id is null or not public.is_band_member(message_band_id) then
        raise exception 'Message not found or access denied';
    end if;

    update public.band_messages
    set is_pinned = p_is_pinned
    where id = p_message_id;
end;
$$;

revoke all on function public.set_band_message_pinned(bigint, boolean) from public, anon;
grant execute on function public.set_band_message_pinned(bigint, boolean) to authenticated;

drop policy if exists "Members can delete their own uploaded files" on storage.objects;
drop policy if exists "Members can clean up unregistered uploads" on storage.objects;
create policy "Members can clean up unregistered uploads"
on storage.objects for delete to authenticated
using (
    bucket_id = 'band-files'
    and public.is_band_member((storage.foldername(name))[1]::uuid)
    and (storage.foldername(name))[2] = auth.uid()::text
    and not exists (
        select 1 from public.band_files
        where band_files.storage_path = storage.objects.name
    )
);
