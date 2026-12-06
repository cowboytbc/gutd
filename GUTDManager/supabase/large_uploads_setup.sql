create table if not exists public.band_multipart_uploads (
    id uuid primary key,
    user_id uuid not null references auth.users(id) on delete cascade,
    band_id uuid not null references public.band_spaces(id) on delete cascade,
    object_path text not null,
    upload_id text not null,
    size_bytes bigint not null check (size_bytes > 0),
    part_size bigint not null check (part_size >= 5000000),
    created_at timestamptz not null default now()
);

alter table public.band_multipart_uploads enable row level security;
revoke all on public.band_multipart_uploads from public, anon, authenticated;
grant select, insert, delete on public.band_multipart_uploads to service_role;
