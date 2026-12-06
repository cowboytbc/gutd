alter table public.band_profiles
    add column if not exists time_zone text not null default 'UTC',
    add column if not exists notifications_enabled boolean not null default false,
    add column if not exists notify_event_reminders boolean not null default true,
    add column if not exists notify_chat_messages boolean not null default true,
    add column if not exists notify_task_updates boolean not null default true;

create table if not exists public.band_push_tokens (
    id uuid primary key default gen_random_uuid(),
    user_id uuid not null references auth.users(id) on delete cascade,
    token text not null,
    platform text not null check (platform in ('android', 'ios', 'windows', 'maccatalyst')),
    updated_at timestamptz not null default now(),
    unique (user_id, token)
);

alter table public.band_push_tokens enable row level security;
revoke all on public.band_push_tokens from public, anon;
grant select, insert, update, delete on public.band_push_tokens to authenticated;

drop policy if exists "Users can read their own push tokens" on public.band_push_tokens;
create policy "Users can read their own push tokens"
on public.band_push_tokens for select to authenticated
using (user_id = auth.uid());

drop policy if exists "Users can register their own push tokens" on public.band_push_tokens;
create policy "Users can register their own push tokens"
on public.band_push_tokens for insert to authenticated
with check (user_id = auth.uid());

drop policy if exists "Users can update their own push tokens" on public.band_push_tokens;
create policy "Users can update their own push tokens"
on public.band_push_tokens for update to authenticated
using (user_id = auth.uid())
with check (user_id = auth.uid());

drop policy if exists "Users can remove their own push tokens" on public.band_push_tokens;
create policy "Users can remove their own push tokens"
on public.band_push_tokens for delete to authenticated
using (user_id = auth.uid());
