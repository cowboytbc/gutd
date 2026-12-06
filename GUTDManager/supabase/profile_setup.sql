create table if not exists public.band_profiles (
    user_id uuid primary key references auth.users(id) on delete cascade,
    display_name text not null check (char_length(btrim(display_name)) between 1 and 80),
    avatar_path text check (
        avatar_path is null
        or avatar_path = user_id::text || '/avatar'
    ),
    avatar_storage_provider text not null default 'supabase'
        check (avatar_storage_provider in ('supabase', 'backblaze')),
    updated_at timestamptz not null default now()
);

alter table public.band_profiles enable row level security;
grant select, insert, update on public.band_profiles to authenticated;

drop policy if exists "Users can read band member profiles" on public.band_profiles;
create policy "Users can read band member profiles"
on public.band_profiles for select to authenticated
using (
    user_id = auth.uid()
    or exists (
        select 1
        from public.band_members member
        where member.user_id = band_profiles.user_id
          and public.is_band_member(member.band_id)
    )
);

drop policy if exists "Users can create their own profile" on public.band_profiles;
create policy "Users can create their own profile"
on public.band_profiles for insert to authenticated
with check (user_id = auth.uid());

drop policy if exists "Users can update their own profile" on public.band_profiles;
create policy "Users can update their own profile"
on public.band_profiles for update to authenticated
using (user_id = auth.uid())
with check (user_id = auth.uid());

create or replace function public.create_band_profile_for_new_user()
returns trigger
language plpgsql
security definer
set search_path = public, pg_temp
as $$
declare
    requested_name text;
begin
    requested_name := nullif(btrim(new.raw_user_meta_data ->> 'display_name'), '');
    insert into public.band_profiles (user_id, display_name)
    values (
        new.id,
        coalesce(requested_name, nullif(split_part(coalesce(new.email, ''), '@', 1), ''), 'Band member')
    )
    on conflict (user_id) do nothing;
    return new;
end;
$$;

drop trigger if exists create_band_profile_after_signup on auth.users;
create trigger create_band_profile_after_signup
after insert on auth.users
for each row execute function public.create_band_profile_for_new_user();

insert into public.band_profiles (user_id, display_name)
select
    id,
    coalesce(
        nullif(btrim(raw_user_meta_data ->> 'display_name'), ''),
        nullif(split_part(coalesce(email, ''), '@', 1), ''),
        'Band member'
    )
from auth.users
on conflict (user_id) do nothing;

create or replace function public.create_band_with_owner(p_name text)
returns uuid
language plpgsql
security definer
set search_path = public, pg_temp
as $$
declare
    creator_id uuid := auth.uid();
    created_band_id uuid;
begin
    if creator_id is null then
        raise exception 'Sign in before creating a band.' using errcode = '42501';
    end if;

    if nullif(btrim(p_name), '') is null then
        raise exception 'A band name is required.' using errcode = '22023';
    end if;

    insert into public.band_spaces (name, created_by)
    values (btrim(p_name), creator_id)
    returning id into created_band_id;

    return created_band_id;
end;
$$;

revoke all on function public.create_band_with_owner(text) from public, anon;
grant execute on function public.create_band_with_owner(text) to authenticated;

insert into storage.buckets (id, name, public, file_size_limit, allowed_mime_types)
values (
    'profile-avatars',
    'profile-avatars',
    false,
    52428800,
    array['image/jpeg', 'image/png', 'image/webp']
)
on conflict (id) do update
set public = excluded.public,
    file_size_limit = excluded.file_size_limit,
    allowed_mime_types = excluded.allowed_mime_types;

drop policy if exists "Band members can view profile pictures" on storage.objects;
create policy "Band members can view profile pictures"
on storage.objects for select to authenticated
using (
    bucket_id = 'profile-avatars'
    and (
        (storage.foldername(name))[1] = auth.uid()::text
        or exists (
            select 1
            from public.band_members member
            where member.user_id::text = (storage.foldername(name))[1]
              and public.is_band_member(member.band_id)
        )
    )
);

drop policy if exists "Users can upload their own profile picture" on storage.objects;
create policy "Users can upload their own profile picture"
on storage.objects for insert to authenticated
with check (
    bucket_id = 'profile-avatars'
    and (storage.foldername(name))[1] = auth.uid()::text
);

drop policy if exists "Users can update their own profile picture" on storage.objects;
create policy "Users can update their own profile picture"
on storage.objects for update to authenticated
using (
    bucket_id = 'profile-avatars'
    and (storage.foldername(name))[1] = auth.uid()::text
)
with check (
    bucket_id = 'profile-avatars'
    and (storage.foldername(name))[1] = auth.uid()::text
);

drop policy if exists "Users can delete their own profile picture" on storage.objects;
create policy "Users can delete their own profile picture"
on storage.objects for delete to authenticated
using (
    bucket_id = 'profile-avatars'
    and (storage.foldername(name))[1] = auth.uid()::text
);
