begin;

alter table public.band_files
    add column if not exists storage_provider text not null default 'supabase';

alter table public.band_messages
    add column if not exists image_storage_provider text not null default 'supabase';

alter table public.band_profiles
    add column if not exists avatar_storage_provider text not null default 'supabase';

do $$
begin
    if not exists (
        select 1 from pg_constraint
        where conrelid = 'public.band_files'::regclass
          and conname = 'band_files_storage_provider_check'
    ) then
        alter table public.band_files
            add constraint band_files_storage_provider_check
            check (storage_provider in ('supabase', 'backblaze'));
    end if;

    if not exists (
        select 1 from pg_constraint
        where conrelid = 'public.band_messages'::regclass
          and conname = 'band_messages_image_storage_provider_check'
    ) then
        alter table public.band_messages
            add constraint band_messages_image_storage_provider_check
            check (image_storage_provider in ('supabase', 'backblaze'));
    end if;

    if not exists (
        select 1 from pg_constraint
        where conrelid = 'public.band_profiles'::regclass
          and conname = 'band_profiles_avatar_storage_provider_check'
    ) then
        alter table public.band_profiles
            add constraint band_profiles_avatar_storage_provider_check
            check (avatar_storage_provider in ('supabase', 'backblaze'));
    end if;
end;
$$;

create table if not exists public.backblaze_storage_fallback_state (
    singleton boolean primary key default true check (singleton),
    use_backblaze boolean not null default false,
    activated_at timestamptz
);

alter table public.backblaze_storage_fallback_state enable row level security;
revoke all on public.backblaze_storage_fallback_state from public, anon, authenticated;
insert into public.backblaze_storage_fallback_state (singleton)
values (true)
on conflict (singleton) do nothing;

create or replace function public.should_use_backblaze_storage(
    p_file_size_bytes bigint,
    p_storage_limit_bytes bigint,
    p_force_backblaze boolean default false
)
returns boolean
language plpgsql
volatile
security definer
set search_path = public, pg_temp
as $$
declare
    fallback_enabled boolean;
    used_bytes bigint;
begin
    if p_file_size_bytes < 0 or p_storage_limit_bytes < 1 then
        raise exception 'Storage sizes must be positive.';
    end if;

    insert into public.backblaze_storage_fallback_state (singleton)
    values (true)
    on conflict (singleton) do nothing;

    select use_backblaze
    into fallback_enabled
    from public.backblaze_storage_fallback_state
    where singleton
    for update;

    if fallback_enabled then
        return true;
    end if;

    if p_force_backblaze then
        update public.backblaze_storage_fallback_state
        set use_backblaze = true,
            activated_at = coalesce(activated_at, now())
        where singleton;
        return true;
    end if;

    select coalesce(sum((metadata ->> 'size')::bigint), 0)
    into used_bytes
    from storage.objects
    where (metadata ->> 'size') ~ '^[0-9]+$';

    if used_bytes + p_file_size_bytes > p_storage_limit_bytes then
        update public.backblaze_storage_fallback_state
        set use_backblaze = true,
            activated_at = coalesce(activated_at, now())
        where singleton;
        return true;
    end if;

    return false;
end;
$$;

revoke all on function public.should_use_backblaze_storage(bigint, bigint, boolean) from public, anon, authenticated;
grant execute on function public.should_use_backblaze_storage(bigint, bigint, boolean) to service_role;

create or replace function public.finalize_band_file_delete(p_file_id uuid, p_check_only boolean)
returns void
language plpgsql
security definer
set search_path = public, pg_temp
as $$
declare
    target_file public.band_files%rowtype;
begin
    select * into target_file from public.band_files where id = p_file_id for update;
    if not found or not public.is_band_manager(target_file.band_id) then
        raise exception 'File not found or manager access required';
    end if;
    if p_check_only then
        return;
    end if;
    if target_file.storage_provider = 'supabase' and exists (
        select 1 from storage.objects
        where bucket_id = 'band-files' and name = target_file.storage_path
    ) then
        raise exception 'The stored file still exists; check manager storage permissions';
    end if;
    delete from public.band_files where id = p_file_id;
end;
$$;

revoke all on function public.finalize_band_file_delete(uuid, boolean) from public, anon;
grant execute on function public.finalize_band_file_delete(uuid, boolean) to authenticated;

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
