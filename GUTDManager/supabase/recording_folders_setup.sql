alter table public.band_files
    add column if not exists folder_path text not null default '';

alter table public.band_files drop constraint if exists band_files_folder_path_check;
alter table public.band_files add constraint band_files_folder_path_check check (
    folder_path = '' or (
        category = 'recording_sessions'
        and length(folder_path) <= 1024
        and folder_path !~ '(^/|/$|//|\\|(^|/)\.{1,2}(/|$))'
    )
);
