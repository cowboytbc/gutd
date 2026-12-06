do $$
begin
    update storage.buckets
    set file_size_limit = 52428800
    where id = 'profile-avatars';

    if not found then
        raise exception 'Profile avatar bucket is missing. Run profile_setup.sql first.';
    end if;
end;
$$;
