import test from 'node:test';
import assert from 'node:assert/strict';
import { createStorage } from '../src/storage.js';

function fakeStorage({ targets = [], uploadError = null, signedUrl } = {}) {
  const calls = [];
  const supabase = {
    functions: {
      async invoke(name, { body }) {
        calls.push({ name, ...body });
        if (body.action === 'prepare-upload') return { data: targets.shift(), error: null };
        if (body.action === 'create-download-url') return { data: { url: signedUrl }, error: null };
        if (body.action === 'multipart-part') return { data: { url: b2Url }, error: null };
        if (body.action === 'multipart-complete') return { data: { completed: true }, error: null };
        if (body.action === 'multipart-abort') return { data: { aborted: true }, error: null };
        return { data: { deleted: true }, error: null };
      }
    },
    storage: {
      from(bucket) {
        return {
          async upload(path) { calls.push({ action: 'supabase-upload', bucket, path }); return { error: uploadError }; },
          async remove(paths) { calls.push({ action: 'supabase-remove', bucket, paths }); return { error: null }; },
          async createSignedUrl(path) { calls.push({ action: 'supabase-sign', bucket, path }); return { data: { signedUrl }, error: null }; }
        };
      }
    }
  };
  const fetchFile = async (url, options) => {
    calls.push({ action: 'b2-upload', url, ...options });
    return { ok: true };
  };
  return { storage: createStorage(supabase, fetchFile), calls };
}

const file = { name: 'song.mp3', size: 12 };
const path = 'band/user/song.mp3';
const b2Url = 'https://s3.us-east-005.backblazeb2.com/bucket/object?signature=test';

test('uploads to Supabase until the storage service chooses Backblaze', async () => {
  const { storage, calls } = fakeStorage({ targets: [{ provider: 'supabase' }] });
  assert.equal(await storage.upload('chat-photos', 'chat', path, file, 'audio/mpeg'), 'supabase');
  assert.equal(calls[0].action, 'prepare-upload');
  assert.equal(calls[0].sizeBytes, file.size);
  assert.equal(calls[1].action, 'supabase-upload');
});

test('uploads a file larger than 5 GiB in individually signed parts', async () => {
  const bigFile = {
    size: 5 * 1024 ** 3 + 1,
    slice: (start, end) => ({ start, end: Math.min(end, 5 * 1024 ** 3 + 1) })
  };
  const { storage, calls } = fakeStorage({ targets: [{ provider: 'backblaze', multipart: true, sessionId: 'session', partSize: 1024 ** 3 }] });
  assert.equal(await storage.upload('band-files', 'vault', path, bigFile, 'audio/wav'), 'backblaze');
  const uploads = calls.filter(call => call.action === 'b2-upload');
  assert.equal(uploads.length, 6);
  assert.deepEqual(uploads[5].body, { start: 5 * 1024 ** 3, end: 5 * 1024 ** 3 + 1 });
  assert.equal(calls.at(-1).action, 'multipart-complete');
});

test('aborts multipart uploads after a failed part', async () => {
  const calls = [];
  const supabase = { functions: { async invoke(_name, { body }) {
    calls.push(body.action);
    if (body.action === 'prepare-upload') return { data: { provider: 'backblaze', multipart: true, sessionId: 'session', partSize: 5000000 } };
    if (body.action === 'multipart-part') return { data: { url: b2Url } };
    if (body.action === 'multipart-abort') return { data: { aborted: true } };
    throw new Error('Unexpected request');
  } } };
  const storage = createStorage(supabase, async () => ({ ok: false, status: 500, text: async () => 'failed' }));
  await assert.rejects(storage.upload('band-files', 'vault', path, { size: 6000000, slice: () => ({}) }, 'application/octet-stream'), /part upload failed/);
  assert.deepEqual(calls, ['prepare-upload', 'multipart-part', 'multipart-abort']);
});

test('reports uncertain completion without deleting a potentially completed object', async () => {
  const calls = [];
  const supabase = { functions: { async invoke(_name, { body }) {
    calls.push(body.action);
    if (body.action === 'prepare-upload') return { data: { provider: 'backblaze', multipart: true, sessionId: 'session', partSize: 5000000 } };
    if (body.action === 'multipart-part') return { data: { url: b2Url } };
    if (body.action === 'multipart-complete') return { error: { message: 'connection lost' } };
    throw new Error('Unexpected request');
  } } };
  const storage = createStorage(supabase, async () => ({ ok: true }));
  await assert.rejects(storage.upload('band-files', 'vault', path, { size: 6000000, slice: () => ({}) }, 'application/octet-stream'), /stored copy may remain/);
  assert.equal(calls.at(-1), 'multipart-complete');
  assert.equal(calls.includes('multipart-abort'), false);
});

test('uploads to Backblaze when the threshold is reached or Supabase reports its quota', async () => {
  for (const options of [
    { targets: [{ provider: 'backblaze', uploadUrl: b2Url }] },
    { targets: [{ provider: 'supabase' }, { provider: 'backblaze', uploadUrl: b2Url }], uploadError: { message: 'exceed_storage_size_quota' } }
  ]) {
    const { storage, calls } = fakeStorage(options);
    assert.equal(await storage.upload('chat-photos', 'chat', path, file, 'audio/mpeg'), 'backblaze');
    const upload = calls.find(call => call.action === 'b2-upload');
    assert.equal(upload.url, b2Url);
    assert.equal(upload.method, 'PUT');
    assert.equal(upload.body, file);
    if (options.uploadError) assert.equal(calls.find(call => call.forceBackblaze)?.action, 'prepare-upload');
  }
});

test('does not send non-quota errors or untrusted upload URLs to Backblaze', async () => {
  const denied = fakeStorage({ targets: [{ provider: 'supabase' }], uploadError: { message: 'Access denied' } });
  await assert.rejects(denied.storage.upload('chat-photos', 'chat', path, file, 'audio/mpeg'), /Access denied/);
  assert.equal(denied.calls.filter(call => call.action === 'prepare-upload').length, 1);
  const invalid = fakeStorage({ targets: [{ provider: 'backblaze', uploadUrl: 'https://example.com/upload' }] });
  await assert.rejects(invalid.storage.upload('chat-photos', 'chat', path, file, 'audio/mpeg'), /invalid file link/);
  assert.equal(invalid.calls.some(call => call.action === 'b2-upload'), false);
});

test('opens and deletes files with their recorded provider', async () => {
  const b2 = fakeStorage({ signedUrl: b2Url });
  assert.equal(await b2.storage.signedUrl('band-files', path, 'backblaze'), b2Url);
  await b2.storage.removeRegistered('band-files', path, 'backblaze', { fileId: 'file-id' });
  await b2.storage.removeUnregistered('chat-photos', 'chat', path, 'backblaze');
  assert.deepEqual(b2.calls.map(call => call.action), ['create-download-url', 'delete-object', 'delete-unregistered-object']);
  assert.equal(b2.calls[1].fileId, 'file-id');

  const url = 'https://pibgazoibrdhwnotdazd.supabase.co/storage/v1/object/sign/band-files/file?token=test';
  const legacy = fakeStorage({ signedUrl: url });
  assert.equal(await legacy.storage.signedUrl('band-files', path, 'supabase'), url);
  await legacy.storage.removeRegistered('band-files', path, 'supabase', { fileId: 'file-id' });
  assert.deepEqual(legacy.calls.map(call => call.action), ['supabase-sign', 'supabase-remove']);
  await assert.rejects(legacy.storage.signedUrl('band-files', path, 'unknown'), /invalid/);
});
