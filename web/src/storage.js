const SUPABASE_HOST = 'pibgazoibrdhwnotdazd.supabase.co';

function trustedUrl(value, provider, bucket) {
  let url;
  try {
    url = new URL(value);
  } catch {
    throw new Error('The storage service returned an invalid file link.');
  }
  const trusted = provider === 'supabase'
    ? url.hostname === SUPABASE_HOST && url.pathname.startsWith(`/storage/v1/object/sign/${bucket}/`)
    : provider === 'backblaze' && url.hostname.endsWith('.backblazeb2.com');
  if (url.protocol !== 'https:' || url.username || url.password || !trusted)
    throw new Error('The storage service returned an invalid file link.');
  return url.href;
}

function isQuotaError(error) {
  return [error?.code, error?.error, error?.message].some(value =>
    typeof value === 'string' && /exceed_storage_size_quota|storage quota exceeded|exceeded the storage quota|quota exceeded/i.test(value));
}

export function createStorage(supabase, fetchFile = fetch) {
  async function invoke(body) {
    const { data, error } = await supabase.functions.invoke('backblaze-storage', { body });
    if (error) {
      if (error.context instanceof Response) {
        const responseBody = await error.context.text();
        try {
          const parsed = JSON.parse(responseBody);
          if (typeof parsed.error === 'string') throw new Error(parsed.error);
        } catch (parseError) {
          if (!(parseError instanceof SyntaxError)) throw parseError;
        }
        throw new Error(`Storage service request failed (${error.context.status}): ${responseBody || error.message}`);
      }
      throw new Error(error.message);
    }
    if (!data || typeof data !== 'object') throw new Error('The storage service returned an invalid response.');
    return data;
  }

  async function prepare(kind, path, file, contentType, forceBackblaze = false) {
    const result = await invoke({ action: 'prepare-upload', kind, path, contentType, sizeBytes: file.size, forceBackblaze });
    if (result.provider === 'supabase') return result;
    if (result.provider === 'backblaze' && result.multipart === true
      && typeof result.sessionId === 'string' && Number.isSafeInteger(result.partSize) && result.partSize >= 5000000)
      return result;
    if (result.provider !== 'backblaze' || typeof result.uploadUrl !== 'string')
      throw new Error('The storage service returned an invalid upload target.');
    return { provider: 'backblaze', uploadUrl: trustedUrl(result.uploadUrl, 'backblaze') };
  }

  function put(url, headers, body, onBytes) {
    if (!onBytes || typeof XMLHttpRequest === 'undefined') return fetchFile(url, { method: 'PUT', headers, body });
    return new Promise((resolve, reject) => {
      const request = new XMLHttpRequest();
      request.open('PUT', url);
      for (const [name, value] of Object.entries(headers || {})) request.setRequestHeader(name, value);
      request.upload.onprogress = event => onBytes(event.loaded);
      request.onerror = () => reject(new Error('Network error during upload.'));
      request.onabort = () => reject(new Error('The upload was cancelled.'));
      request.onload = () => resolve({
        ok: request.status >= 200 && request.status < 300, status: request.status, text: async () => request.responseText
      });
      request.send(body);
    });
  }

  async function uploadMultipart(target, file, onProgress) {
    try {
      for (let offset = 0, partNumber = 1; offset < file.size; offset += target.partSize, partNumber++) {
        const part = await invoke({ action: 'multipart-part', sessionId: target.sessionId, partNumber });
        const url = trustedUrl(part.url, 'backblaze');
        const response = await put(url, undefined, file.slice(offset, offset + target.partSize),
          onProgress && (loaded => onProgress(offset + loaded)));
        onProgress?.(Math.min(file.size, offset + target.partSize));
        if (!response.ok) throw new Error(`Backblaze part upload failed (${response.status}): ${await response.text()}`);
      }
    } catch (error) {
      try {
        const result = await invoke({ action: 'multipart-abort', sessionId: target.sessionId });
        if (result.aborted !== true) throw new Error('Backblaze did not confirm cancellation.');
      } catch (abortError) {
        throw new Error(`Upload failed: ${error.message}. Could not cancel the unfinished upload: ${abortError.message}`);
      }
      throw error;
    }
    let result;
    try {
      result = await invoke({ action: 'multipart-complete', sessionId: target.sessionId });
    } catch (error) {
      throw new Error(`The upload could not be confirmed; a stored copy may remain. Contact a manager before retrying: ${error.message}`);
    }
    if (result.completed !== true) throw new Error('The large upload could not be confirmed. Check before trying again.');
    return 'backblaze';
  }

  async function uploadBackblaze(target, file, contentType, onProgress) {
    let response;
    try {
      response = await put(target.uploadUrl, { 'Content-Type': contentType }, file, onProgress);
    } catch (error) {
      throw new Error(`Could not upload to Backblaze. Check the bucket's browser access (CORS) settings: ${error.message}`);
    }
    if (!response.ok) throw new Error(`Backblaze upload failed (${response.status}): ${await response.text()}`);
    return 'backblaze';
  }

  async function removeBackblaze(body) {
    const result = await invoke(body);
    if (result.deleted !== true) throw new Error('Backblaze did not confirm the file was removed.');
  }

  return {
    async upload(bucket, kind, path, file, contentType, onProgress) {
      let target = await prepare(kind, path, file, contentType);
      if (target.multipart) return uploadMultipart(target, file, onProgress);
      if (target.provider === 'backblaze') return uploadBackblaze(target, file, contentType, onProgress);
      const { error } = await supabase.storage.from(bucket).upload(path, file, { contentType });
      if (!error) { onProgress?.(file.size); return 'supabase'; }
      if (!isQuotaError(error)) throw new Error(error.message);
      target = await prepare(kind, path, file, contentType, true);
      if (target.provider !== 'backblaze') throw new Error('The storage service did not activate Backblaze.');
      if (target.multipart) return uploadMultipart(target, file, onProgress);
      return uploadBackblaze(target, file, contentType, onProgress);
    },

    async removeUnregistered(bucket, kind, path, provider) {
      if (provider === 'backblaze') {
        await removeBackblaze({ action: 'delete-unregistered-object', kind, path });
      } else if (provider === 'supabase') {
        const { error } = await supabase.storage.from(bucket).remove([path]);
        if (error) throw new Error(error.message);
      } else throw new Error('The saved storage provider is invalid.');
    },

    async removeRegistered(bucket, path, provider, id) {
      if (provider === 'backblaze') {
        await removeBackblaze({ action: 'delete-object', ...id });
      } else if (provider === 'supabase') {
        const { error } = await supabase.storage.from(bucket).remove([path]);
        if (error) throw new Error(error.message);
      } else throw new Error('The saved storage provider is invalid.');
    },

    async signedUrl(bucket, path, provider, download = false) {
      if (provider === 'backblaze') {
        const kind = bucket === 'band-files' ? 'vault' : bucket === 'chat-photos' ? 'chat' : null;
        if (!kind) throw new Error('The storage bucket is invalid.');
        const result = await invoke({ action: 'create-download-url', kind, path });
        return trustedUrl(result.url, provider, bucket);
      }
      if (provider !== 'supabase') throw new Error('The saved storage provider is invalid.');
      const { data, error } = await supabase.storage.from(bucket).createSignedUrl(path, 3600, download ? { download } : undefined);
      if (error) throw new Error(error.message);
      return trustedUrl(data.signedUrl, provider, bucket);
    }
  };
}
