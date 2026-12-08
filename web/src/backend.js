import { createClient } from '@supabase/supabase-js';
import { attachmentType, validateFile } from './utils.js';
import { createStorage } from './storage.js';

const supabase = createClient(
  'https://pibgazoibrdhwnotdazd.supabase.co',
  'sb_publishable_JLSX4s9PMX1fDjh_XDLNrQ_Bg9LIsWH'
);
const storage = createStorage(supabase);

function checked({ data, error }) {
  if (error) throw new Error(error.message);
  return data;
}

export const auth = {
  session: async () => checked(await supabase.auth.getSession()).session,
  signIn: async (email, password) => checked(await supabase.auth.signInWithPassword({ email, password })),
  signUp: async (email, password, name) => checked(await supabase.auth.signUp({ email, password, options: { data: { display_name: name } } })),
  signOut: async () => checked(await supabase.auth.signOut())
};

export async function membership(userId) {
  return checked(await supabase.from('band_members').select('band_id,role').eq('user_id', userId).limit(1).maybeSingle());
}

export async function requestAccess(userId, retry = false) {
  checked(await supabase.rpc('request_band_access', { p_retry: retry }));
  return checked(await supabase.from('band_access_requests').select('status').eq('user_id', userId).maybeSingle());
}

export async function requests(bandId) {
  return checked(await supabase.from('band_access_requests').select('user_id,display_name,email').eq('band_id', bandId).eq('status', 'pending').order('requested_at'));
}

export async function reviewRequest(userId, approve) {
  checked(await supabase.rpc('review_band_access', { p_user_id: userId, p_approve: approve }));
}

export async function profiles() {
  return checked(await supabase.from('band_profiles').select('user_id,display_name'));
}

export async function messages(bandId) {
  const rows = checked(await supabase.from('band_messages')
    .select('id,sender_id,sender_email,body,created_at,is_pinned,image_path,image_storage_provider,attachment_name,attachment_kind')
    .eq('band_id', bandId).order('created_at', { ascending: false }).order('id', { ascending: false }).limit(100));
  return rows.reverse();
}

async function insertWithCleanup(table, column, record, bucket, kind, path, provider) {
  const result = await supabase.from(table).insert(record);
  if (!result.error) return;
  let existing;
  try {
    existing = checked(await supabase.from(table).select(column).eq(column, path).limit(1).maybeSingle());
  } catch (error) {
    throw new Error(`The upload could not be confirmed. Check before trying again: ${error.message}`);
  }
  if (existing) throw new Error('The upload may have succeeded. Check before trying again.');
  try {
    await storage.removeUnregistered(bucket, kind, path, provider);
  } catch (error) {
    throw new Error(`Saving failed and the uploaded copy could not be removed: ${error.message}`);
  }
  throw new Error(`Saving failed; the uploaded copy was removed: ${result.error.message}`);
}

export async function sendMessage(user, bandId, text, file, onProgress) {
  const body = text.trim();
  if (body.length > 4000) throw new Error('Messages must be 4000 characters or fewer.');
  if (!file) {
    if (!body) throw new Error('Enter a message or choose a file.');
    checked(await supabase.from('band_messages').insert({ band_id: bandId, sender_id: user.id, sender_email: user.email || 'Band member', body }));
    return;
  }
  validateFile(file);
  const type = attachmentType(file.name);
  const path = `${bandId}/${user.id}/${crypto.randomUUID().replaceAll('-', '')}.${type.extension}`;
  const provider = await storage.upload('chat-photos', 'chat', path, file, type.contentType, onProgress);
  await insertWithCleanup('band_messages', 'image_path', {
    band_id: bandId, sender_id: user.id, sender_email: user.email || 'Band member',
    body: body || (type.kind === 'photo' ? 'Photo' : 'Attachment'),
    image_path: path, image_storage_provider: provider, attachment_name: file.name, attachment_kind: type.kind
  }, 'chat-photos', 'chat', path, provider);
}

export async function pinMessage(id, pinned) {
  checked(await supabase.rpc('set_band_message_pinned', { p_message_id: id, p_is_pinned: pinned }));
}

export async function deleteMessage(message, bandId) {
  if (message.image_path) {
    checked(await supabase.rpc('finalize_chat_photo_delete', { p_message_id: message.id, p_check_only: true }));
    await storage.removeRegistered('chat-photos', message.image_path, message.image_storage_provider, { messageId: message.id });
    checked(await supabase.rpc('finalize_chat_photo_delete', { p_message_id: message.id, p_check_only: false }));
  } else {
    const rows = checked(await supabase.from('band_messages').delete().eq('id', message.id).eq('band_id', bandId).select('id'));
    if (rows.length !== 1) throw new Error('The message was not deleted; it may no longer exist.');
  }
}

export async function events(bandId) {
  return checked(await supabase.from('band_events').select('id,title,starts_at,location,event_type')
    .eq('band_id', bandId).eq('event_type', 'event').order('starts_at').limit(1000));
}

export async function addEvent(bandId, title, startsAt, location) {
  checked(await supabase.from('band_events').insert({
    band_id: bandId, title: title.trim(), starts_at: startsAt.toISOString(),
    location: location.trim(), time_zone: Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC', event_type: 'event'
  }));
}

export async function deleteEvent(bandId, id) {
  const rows = checked(await supabase.from('band_events').delete().eq('band_id', bandId).eq('id', id).eq('event_type', 'event').select('id'));
  if (rows.length !== 1) throw new Error('The event was not deleted; it may no longer exist.');
}

export async function files(bandId, category) {
  const rows = [];
  const pageSize = 200;
  while (true) {
    const page = checked(await supabase.from('band_files').select('id,storage_path,storage_provider,file_name,category,folder_path,created_at')
      .eq('band_id', bandId).eq('category', category).order('created_at', { ascending: false })
      .order('id', { ascending: false }).range(rows.length, rows.length + pageSize - 1));
    rows.push(...page);
    if (page.length < pageSize) return rows;
  }
}

export async function uploadFile(user, bandId, category, file, folderPath = '', onProgress) {
  validateFile(file);
  if (folderPath && (category !== 'recording_sessions' || folderPath.length > 1024
    || folderPath.includes('\\') || folderPath.split('/').some(part => !part || part === '.' || part === '..')))
    throw new Error('The recording folder path is invalid.');
  const path = `${bandId}/${user.id}/${crypto.randomUUID().replaceAll('-', '')}/${file.name}`;
  const provider = await storage.upload('band-files', 'vault', path, file, file.type || 'application/octet-stream', onProgress);
  await insertWithCleanup('band_files', 'storage_path', {
    band_id: bandId, storage_path: path, storage_provider: provider, file_name: file.name, category, folder_path: folderPath, uploaded_by: user.id
  }, 'band-files', 'vault', path, provider);
}

export async function deleteFile(file) {
  checked(await supabase.rpc('finalize_band_file_delete', { p_file_id: file.id, p_check_only: true }));
  await storage.removeRegistered('band-files', file.storage_path, file.storage_provider, { fileId: file.id });
  checked(await supabase.rpc('finalize_band_file_delete', { p_file_id: file.id, p_check_only: false }));
}

export const signedUrl = (bucket, path, provider, download = false) => storage.signedUrl(bucket, path, provider, download);
