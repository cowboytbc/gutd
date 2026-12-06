begin;

alter table public.band_messages
    add column if not exists attachment_name text,
    add column if not exists attachment_kind text;

do $$
begin
    if not exists (
        select 1 from pg_constraint
        where conrelid = 'public.band_messages'::regclass
          and conname = 'band_messages_attachment_metadata_check'
    ) then
        alter table public.band_messages add constraint band_messages_attachment_metadata_check
        check (
            (attachment_name is null and attachment_kind is null)
            or (
                image_path is not null
                and attachment_name is not null
                and char_length(btrim(attachment_name)) between 1 and 255
                and attachment_kind is not null
                and attachment_kind in ('photo', 'video', 'audio', 'document')
            )
        );
    end if;

    update storage.buckets
    set allowed_mime_types = array[
        'image/jpeg', 'image/png', 'image/gif', 'image/webp', 'image/bmp', 'image/heic', 'image/heif',
        'video/mp4', 'video/quicktime', 'video/webm',
        'audio/mpeg', 'audio/mp4', 'audio/wav', 'audio/aac', 'audio/flac', 'audio/ogg',
        'application/pdf', 'text/plain', 'text/csv', 'application/rtf', 'application/msword',
        'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
        'application/vnd.ms-excel',
        'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
        'application/vnd.ms-powerpoint',
        'application/vnd.openxmlformats-officedocument.presentationml.presentation'
    ]
    where id = 'chat-photos';
    if not found then
        raise exception 'Run chat_photos_setup.sql before chat_attachments_setup.sql';
    end if;
end;
$$;

commit;
