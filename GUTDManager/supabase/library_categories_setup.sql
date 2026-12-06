alter table public.band_files
    add column if not exists category text not null default 'music';

update public.band_files
set category = case
    when lower(file_name) ~ '\.(jpg|jpeg|png|gif|webp|heic|bmp)$' then 'photos'
    when lower(file_name) ~ '\.(mp4|mov|m4v|avi|mkv|webm|mpeg|mpg)$' then 'videos'
    else category
end
where category = 'music';

do $$
begin
    if not exists (
        select 1
        from pg_constraint
        where conrelid = 'public.band_files'::regclass
          and conname = 'band_files_category_check'
    ) then
        alter table public.band_files
            add constraint band_files_category_check
            check (category in ('photos', 'videos', 'music', 'recording_sessions', 'backing_tracks'));
    end if;
end;
$$;
