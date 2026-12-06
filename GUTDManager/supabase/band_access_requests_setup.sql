-- Run after schema.sql and profile_setup.sql. Access is granted only by an existing member.
begin;

do $$
declare
    workspace_count integer;
begin
    select count(*) into workspace_count from public.band_spaces;
    if workspace_count <> 1 then
        raise exception 'Expected exactly one existing band workspace; found %. No changes were made.', workspace_count;
    end if;
    if not exists (select 1 from public.band_members) then
        raise exception 'The existing band has no members to review requests. No changes were made.';
    end if;
end;
$$;

create table if not exists public.band_access_settings (
    singleton boolean primary key default true check (singleton),
    band_id uuid not null references public.band_spaces(id)
);

insert into public.band_access_settings (singleton, band_id)
select true, id from public.band_spaces
on conflict (singleton) do nothing;

do $$
begin
    if not exists (
        select 1 from public.band_access_settings settings
        join public.band_spaces band on band.id = settings.band_id
        where settings.singleton
    ) then
        raise exception 'The configured band workspace does not match the existing workspace.';
    end if;
end;
$$;

revoke all on public.band_access_settings from public, anon, authenticated;

create table if not exists public.band_access_requests (
    user_id uuid primary key references auth.users(id) on delete cascade,
    band_id uuid not null references public.band_spaces(id),
    display_name text not null,
    email text not null,
    status text not null check (status in ('pending', 'approved', 'declined')),
    requested_at timestamptz not null default now()
);

alter table public.band_access_requests enable row level security;
revoke all on public.band_access_requests from public, anon, authenticated;
grant select on public.band_access_requests to authenticated;

drop policy if exists "Applicants and members can read access requests" on public.band_access_requests;
create policy "Applicants and members can read access requests"
on public.band_access_requests for select to authenticated
using (user_id = auth.uid() or public.is_band_member(band_id));

-- Existing members stay members; new memberships can only be added by the review function.
drop policy if exists "Users can create a band" on public.band_spaces;
drop policy if exists "Managers can add members" on public.band_members;
drop policy if exists "Managers can update members" on public.band_members;
revoke insert on public.band_spaces from public, anon, authenticated;
revoke insert, update on public.band_members from public, anon, authenticated;
revoke all on function public.create_band_with_owner(text) from public, anon, authenticated;
revoke all on function public.join_band_with_invite(text) from public, anon, authenticated;

create or replace function public.request_band_access(p_retry boolean default false)
returns void
language plpgsql
security definer
set search_path = public, pg_temp
as $$
declare
    applicant_id uuid := auth.uid();
    target_band_id uuid;
    applicant_email text;
    applicant_name text;
begin
    if applicant_id is null then
        raise exception 'Sign in before requesting access.' using errcode = '42501';
    end if;

    select band_id into strict target_band_id from public.band_access_settings where singleton;
    perform 1 from public.band_access_requests where user_id = applicant_id for update;
    if exists (select 1 from public.band_members where band_id = target_band_id and user_id = applicant_id) then
        return;
    end if;

    select u.email, coalesce(p.display_name, nullif(split_part(u.email, '@', 1), ''), 'Band member')
    into applicant_email, applicant_name
    from auth.users u
    left join public.band_profiles p on p.user_id = u.id
    where u.id = applicant_id and u.email is not null;
    if applicant_email is null then
        raise exception 'An email address is required to request access.' using errcode = '42501';
    end if;

    insert into public.band_access_requests (user_id, band_id, display_name, email, status)
    values (applicant_id, target_band_id, applicant_name, applicant_email, 'pending')
    on conflict (user_id) do update
    set band_id = excluded.band_id,
        display_name = excluded.display_name,
        email = excluded.email,
        status = 'pending',
        requested_at = now()
    where band_access_requests.status = 'approved'
       or (band_access_requests.status = 'declined' and p_retry)
       or (band_access_requests.status = 'pending'
           and (band_access_requests.email is distinct from excluded.email
                or band_access_requests.display_name is distinct from excluded.display_name));
end;
$$;

create or replace function public.review_band_access(p_user_id uuid, p_approve boolean)
returns void
language plpgsql
security definer
set search_path = public, pg_temp
as $$
declare
    target public.band_access_requests%rowtype;
    desired_status text;
begin
    if auth.uid() is null or p_user_id is null or p_approve is null then
        raise exception 'A signed-in member and a decision are required.' using errcode = '42501';
    end if;
    select * into target from public.band_access_requests where user_id = p_user_id for update;
    if not found or not public.is_band_member(target.band_id) then
        raise exception 'Only band members can review access requests.' using errcode = '42501';
    end if;

    desired_status := case when p_approve then 'approved' else 'declined' end;
    if target.status = desired_status then
        if p_approve and not exists (
            select 1 from public.band_members where band_id = target.band_id and user_id = target.user_id
        ) then
            raise exception 'This account is no longer a member. Refresh the list.';
        end if;
        return;
    end if;
    if target.status <> 'pending' then
        raise exception 'This request has already been reviewed. Refresh the list.';
    end if;
    if p_approve then
        if not exists (
            select 1 from auth.users
            where id = target.user_id and email = target.email
        ) then
            raise exception 'The applicant''s email has changed. Ask them to check access again before approval.';
        end if;
        insert into public.band_members (band_id, user_id, role)
        values (target.band_id, target.user_id, 'member')
        on conflict (band_id, user_id) do nothing;
    end if;
    update public.band_access_requests set status = desired_status where user_id = target.user_id;
end;
$$;

revoke all on function public.request_band_access(boolean) from public, anon;
revoke all on function public.review_band_access(uuid, boolean) from public, anon;
grant execute on function public.request_band_access(boolean) to authenticated;
grant execute on function public.review_band_access(uuid, boolean) to authenticated;

commit;
