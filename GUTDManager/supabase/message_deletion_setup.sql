drop policy if exists "Members can delete their own messages" on public.band_messages;

do $$
begin
    if exists (
        select 1 from information_schema.columns
        where table_schema = 'public' and table_name = 'band_messages' and column_name = 'image_path'
    ) then
        execute 'create policy "Members can delete their own messages"
            on public.band_messages for delete to authenticated
            using (public.is_band_member(band_id) and sender_id = auth.uid() and image_path is null)';
    else
        execute 'create policy "Members can delete their own messages"
            on public.band_messages for delete to authenticated
            using (public.is_band_member(band_id) and sender_id = auth.uid())';
    end if;
end;
$$;

grant delete on public.band_messages to authenticated;
