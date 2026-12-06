alter table public.band_files
    add column if not exists storage_provider text not null default 'supabase';

drop policy if exists "Managers can delete band files" on public.band_files;
create policy "Managers can delete band files"
on public.band_files for delete to authenticated
using (public.is_band_manager(band_id));

grant delete on public.band_files to authenticated;

drop policy if exists "Members can update band files" on public.band_files;
drop policy if exists "Managers can update band files" on public.band_files;
create policy "Managers can update band files"
on public.band_files for update to authenticated
using (public.is_band_manager(band_id))
with check (public.is_band_manager(band_id));

drop policy if exists "Members can delete their own uploaded files" on storage.objects;
drop policy if exists "Managers can delete stored band files" on storage.objects;
drop policy if exists "Members can clean up unregistered uploads" on storage.objects;

create policy "Managers can delete stored band files"
on storage.objects for delete to authenticated
using (
    bucket_id = 'band-files'
    and public.is_band_manager((storage.foldername(name))[1]::uuid)
);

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
