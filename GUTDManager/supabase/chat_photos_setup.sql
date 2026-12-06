begin;

alter table public.band_messages
    add column if not exists image_path text,
    add column if not exists image_storage_provider text not null default 'supabase';

do $$
begin
    if not exists (
        select 1 from pg_constraint
        where conrelid = 'public.band_messages'::regclass
          and conname = 'band_messages_image_path_check'
    ) then
        alter table public.band_messages add constraint band_messages_image_path_check
        check (
            image_path is null
            or (
                sender_id is not null
                and split_part(image_path, '/', 1) = band_id::text
                and split_part(image_path, '/', 2) = sender_id::text
                and split_part(image_path, '/', 3) <> ''
                and split_part(image_path, '/', 4) = ''
            )
        );
    end if;
end;
$$;

create unique index if not exists band_messages_image_path_unique
on public.band_messages (image_path) where image_path is not null;

drop policy if exists "Members can delete their own messages" on public.band_messages;
create policy "Members can delete their own messages"
on public.band_messages for delete to authenticated
using (
    public.is_band_member(band_id)
    and sender_id = auth.uid()
    and image_path is null
);

insert into storage.buckets (id, name, public, file_size_limit, allowed_mime_types)
values (
    'chat-photos', 'chat-photos', false, 52428800,
    array['image/jpeg', 'image/png', 'image/gif', 'image/webp', 'image/bmp', 'image/heic', 'image/heif']
)
on conflict (id) do update set
    public = false,
    file_size_limit = excluded.file_size_limit,
    allowed_mime_types = case
        when exists (
            select 1 from information_schema.columns
            where table_schema = 'public' and table_name = 'band_messages'
              and column_name = 'attachment_kind'
        ) then buckets.allowed_mime_types
        else excluded.allowed_mime_types
    end;

drop policy if exists "Band members can view chat photos" on storage.objects;
create policy "Band members can view chat photos"
on storage.objects for select to authenticated
using (
    bucket_id = 'chat-photos'
    and public.is_band_member((storage.foldername(name))[1]::uuid)
);

drop policy if exists "Members can upload their own chat photos" on storage.objects;
create policy "Members can upload their own chat photos"
on storage.objects for insert to authenticated
with check (
    bucket_id = 'chat-photos'
    and public.is_band_member((storage.foldername(name))[1]::uuid)
    and (storage.foldername(name))[2] = auth.uid()::text
    and array_length(storage.foldername(name), 1) = 2
);

drop policy if exists "Members can delete their own chat photos" on storage.objects;
create policy "Members can delete their own chat photos"
on storage.objects for delete to authenticated
using (
    bucket_id = 'chat-photos'
    and public.is_band_member((storage.foldername(name))[1]::uuid)
    and (storage.foldername(name))[2] = auth.uid()::text
);

create or replace function public.finalize_chat_photo_delete(p_message_id bigint, p_check_only boolean)
returns void
language plpgsql
security definer
set search_path = public, pg_temp
as $$
declare
    target_message public.band_messages%rowtype;
begin
    select * into target_message from public.band_messages where id = p_message_id for update;
    if not found or target_message.sender_id is distinct from auth.uid()
       or not public.is_band_member(target_message.band_id)
       or target_message.image_path is null then
        raise exception 'Photo message not found or access denied';
    end if;
    if p_check_only then
        return;
    end if;
    if target_message.image_storage_provider = 'supabase' and exists (
        select 1 from storage.objects
        where bucket_id = 'chat-photos' and name = target_message.image_path
    ) then
        raise exception 'The stored photo still exists; check chat photo storage permissions';
    end if;
    delete from public.band_messages where id = p_message_id;
end;
$$;

revoke all on function public.finalize_chat_photo_delete(bigint, boolean) from public, anon;
grant execute on function public.finalize_chat_photo_delete(bigint, boolean) to authenticated;

commit;
