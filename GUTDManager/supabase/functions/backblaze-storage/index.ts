import {
  DeleteObjectCommand,
  AbortMultipartUploadCommand,
  CompleteMultipartUploadCommand,
  CreateMultipartUploadCommand,
  GetObjectCommand,
  ListPartsCommand,
  PutObjectCommand,
  UploadPartCommand,
  S3Client,
} from "npm:@aws-sdk/client-s3@3";
import { getSignedUrl } from "npm:@aws-sdk/s3-request-presigner@3";
import { createClient, type SupabaseClient, type User } from "npm:@supabase/supabase-js@2";
import { multipartPartSize, validPart } from "./multipart.ts";

const corsHeaders = {
  "Access-Control-Allow-Origin": "*",
  "Access-Control-Allow-Headers": "authorization, apikey, content-type",
  "Access-Control-Allow-Methods": "POST, OPTIONS",
};
const SUPABASE_FILE_SIZE_LIMIT = 50 * 1024 * 1024;
const MAX_FILE_SIZE = 10_000_000_000_000;
const DEFAULT_STORAGE_LIMIT_BYTES = 1_000_000_000;
const CHAT_CONTENT_TYPES = new Set([
  "image/jpeg", "image/png", "image/gif", "image/webp", "image/bmp", "image/heic", "image/heif",
  "video/mp4", "video/quicktime", "video/webm",
  "audio/mpeg", "audio/mp4", "audio/wav", "audio/aac", "audio/flac", "audio/ogg",
  "application/pdf", "text/plain", "text/csv", "application/rtf", "application/msword",
  "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
  "application/vnd.ms-excel",
  "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
  "application/vnd.ms-powerpoint",
  "application/vnd.openxmlformats-officedocument.presentationml.presentation",
]);

type UploadKind = "vault" | "chat" | "avatar";
type DownloadKind = "vault" | "chat" | "avatar";
type RequestPayload = {
  action?: unknown;
  kind?: unknown;
  path?: unknown;
  contentType?: unknown;
  sizeBytes?: unknown;
  forceBackblaze?: unknown;
  fileId?: unknown;
  messageId?: unknown;
  userId?: unknown;
  sessionId?: unknown;
  partNumber?: unknown;
};

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { ...corsHeaders, "Content-Type": "application/json" },
  });
}

function isUuid(value: string): boolean {
  return /^[0-9a-f]{8}-[0-9a-f]{4}-[1-8][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i.test(value);
}

function safePath(path: string): boolean {
  return path.length > 0
    && path.length <= 1024
    && !path.startsWith("/")
    && !path.includes("\\")
    && path.split("/").every((part) => part.length > 0 && part !== "." && part !== "..");
}

function requireString(value: unknown, label: string): string {
  if (typeof value !== "string" || value.trim().length === 0) {
    throw new RequestError(`${label} is required.`, 400);
  }
  return value;
}

function parseUploadKind(value: unknown): UploadKind {
  if (value === "vault" || value === "chat" || value === "avatar") return value;
  throw new RequestError("The upload type is invalid.", 400);
}

function parseDownloadKind(value: unknown): DownloadKind {
  if (value === "vault" || value === "chat" || value === "avatar") return value;
  throw new RequestError("The download type is invalid.", 400);
}

class RequestError extends Error {
  constructor(message: string, readonly status: number) {
    super(message);
  }
}

let cachedS3Client: S3Client | null = null;

function getB2Configuration(): { client: S3Client; bucket: string } {
  if (cachedS3Client) {
    const bucket = Deno.env.get("B2_BUCKET_NAME");
    if (!bucket) throw new RequestError("Backblaze storage is not configured.", 503);
    return { client: cachedS3Client, bucket };
  }

  const endpoint = Deno.env.get("B2_ENDPOINT");
  const region = Deno.env.get("B2_REGION");
  const bucket = Deno.env.get("B2_BUCKET_NAME");
  const accessKeyId = Deno.env.get("B2_APPLICATION_KEY_ID");
  const secretAccessKey = Deno.env.get("B2_APPLICATION_KEY");
  if (!endpoint || !region || !bucket || !accessKeyId || !secretAccessKey) {
    throw new RequestError("Backblaze storage is not configured.", 503);
  }
  if (new URL(endpoint).protocol !== "https:") {
    throw new RequestError("Backblaze requires an HTTPS endpoint.", 503);
  }

  cachedS3Client = new S3Client({
    endpoint,
    region,
    forcePathStyle: true,
    requestChecksumCalculation: "WHEN_REQUIRED",
    responseChecksumValidation: "WHEN_REQUIRED",
    credentials: { accessKeyId, secretAccessKey },
  });
  return { client: cachedS3Client, bucket };
}

async function requireBandMembership(
  supabase: SupabaseClient,
  user: User,
  bandId: string,
): Promise<{ role: string }> {
  if (!isUuid(bandId)) throw new RequestError("The band file path is invalid.", 400);
  const { data, error } = await supabase
    .from("band_members")
    .select("role")
    .eq("band_id", bandId)
    .eq("user_id", user.id)
    .maybeSingle();
  if (error) {
    console.error("Could not verify band membership:", error.message);
    throw new RequestError("Could not verify band membership.", 500);
  }
  if (!data) throw new RequestError("You do not have access to this band's files.", 403);
  return data;
}

async function validateUpload(
  supabase: SupabaseClient,
  user: User,
  kind: UploadKind,
  path: string,
  contentType: string,
  sizeBytes: number,
): Promise<void> {
  if (!safePath(path) || !Number.isSafeInteger(sizeBytes) || sizeBytes < 0 || sizeBytes > MAX_FILE_SIZE) {
    throw new RequestError("Choose a valid file no larger than 10 TB.", 400);
  }

  const parts = path.split("/");
  const normalizedContentType = contentType.split(";")[0].trim().toLowerCase();
  if (kind === "avatar") {
    if (sizeBytes < 1 || sizeBytes > SUPABASE_FILE_SIZE_LIMIT || path !== `${user.id}/avatar`
      || !["image/jpeg", "image/png", "image/webp"].includes(normalizedContentType)) {
      throw new RequestError("The profile picture upload is invalid.", 400);
    }
    return;
  }

  if (parts[1] !== user.id) {
    throw new RequestError("You can only upload files for your own account.", 403);
  }
  await requireBandMembership(supabase, user, parts[0]);

  if (kind === "chat") {
    if (parts.length !== 3 || !CHAT_CONTENT_TYPES.has(normalizedContentType)) {
      throw new RequestError("The chat attachment upload is invalid.", 400);
    }
    return;
  }

  if (parts.length !== 4 || parts[2].length > 100 || parts[3].length > 255) {
    throw new RequestError("The Vault file upload is invalid.", 400);
  }
}

async function createUploadUrl(
  path: string,
  contentType: string,
  sizeBytes: number,
): Promise<string> {
  const { client, bucket } = getB2Configuration();
  return await getSignedUrl(
    client,
    new PutObjectCommand({
      Bucket: bucket,
      Key: path,
      ContentType: contentType,
      ContentLength: sizeBytes,
    }),
    { expiresIn: 300 },
  );
}

async function createDownloadUrl(path: string, expiresIn: number): Promise<string> {
  const { client, bucket } = getB2Configuration();
  return await getSignedUrl(
    client,
    new GetObjectCommand({ Bucket: bucket, Key: path }),
    { expiresIn },
  );
}

async function deleteObject(path: string): Promise<void> {
  const { client, bucket } = getB2Configuration();
  await client.send(new DeleteObjectCommand({ Bucket: bucket, Key: path }));
}

async function prepareUpload(
  supabase: SupabaseClient,
  admin: SupabaseClient,
  user: User,
  payload: RequestPayload,
): Promise<Response> {
  const kind = parseUploadKind(payload.kind);
  const path = requireString(payload.path, "A storage path");
  const contentType = requireString(payload.contentType, "A content type").trim();
  const sizeBytes = typeof payload.sizeBytes === "number" ? payload.sizeBytes : Number.NaN;
  await validateUpload(supabase, user, kind, path, contentType, sizeBytes);

  if (sizeBytes > SUPABASE_FILE_SIZE_LIMIT) {
    const { client, bucket } = getB2Configuration();
    const partSize = multipartPartSize(sizeBytes);
    const { UploadId } = await client.send(new CreateMultipartUploadCommand({
      Bucket: bucket, Key: path, ContentType: contentType,
    }));
    if (!UploadId) throw new RequestError("Backblaze did not start the upload.", 503);
    const sessionId = crypto.randomUUID();
    const { error } = await admin.from("band_multipart_uploads").insert({
      id: sessionId, user_id: user.id, band_id: path.split("/")[0],
      object_path: path, upload_id: UploadId, size_bytes: sizeBytes, part_size: partSize,
    });
    if (error) {
      try {
        await client.send(new AbortMultipartUploadCommand({ Bucket: bucket, Key: path, UploadId }));
      } catch (abortError) {
        console.error("Could not abort unregistered multipart upload:", abortError);
      }
      console.error("Could not register multipart upload:", error.message);
      throw new RequestError("Could not start the large upload. Check the storage setup.", 503);
    }
    return jsonResponse({ provider: "backblaze", multipart: true, sessionId, partSize });
  }

  const storageLimit = Number(Deno.env.get("SUPABASE_STORAGE_LIMIT_BYTES") ?? DEFAULT_STORAGE_LIMIT_BYTES);
  if (!Number.isSafeInteger(storageLimit) || storageLimit < 1) {
    throw new RequestError("The Supabase storage limit is not configured correctly.", 503);
  }
  const { data: shouldUseBackblaze, error } = await admin.rpc("should_use_backblaze_storage", {
    p_file_size_bytes: sizeBytes,
    p_storage_limit_bytes: storageLimit,
    p_force_backblaze: payload.forceBackblaze === true,
  });
  if (error || typeof shouldUseBackblaze !== "boolean") {
    console.error("Could not select the storage provider:", error?.message ?? "Invalid database response.");
    throw new RequestError("Could not check Supabase storage usage.", 503);
  }
  if (!shouldUseBackblaze) {
    return jsonResponse({ provider: "supabase" });
  }

  return jsonResponse({
    provider: "backblaze",
    uploadUrl: await createUploadUrl(path, contentType, sizeBytes),
    expiresIn: 300,
  });
}

async function multipartSession(admin: SupabaseClient, supabase: SupabaseClient, user: User, payload: RequestPayload) {
  const sessionId = requireString(payload.sessionId, "An upload session");
  if (!isUuid(sessionId)) throw new RequestError("The upload session is invalid.", 400);
  const { data, error } = await admin.from("band_multipart_uploads")
    .select("id,user_id,band_id,object_path,upload_id,size_bytes,part_size")
    .eq("id", sessionId).eq("user_id", user.id).maybeSingle();
  if (error) throw new RequestError("Could not verify the upload session.", 503);
  if (!data) throw new RequestError("The upload session is unavailable.", 404);
  await requireBandMembership(supabase, user, data.band_id);
  return data;
}

async function multipartAction(admin: SupabaseClient, supabase: SupabaseClient, user: User, payload: RequestPayload): Promise<Response> {
  const session = await multipartSession(admin, supabase, user, payload);
  const { client, bucket } = getB2Configuration();
  const size = Number(session.size_bytes);
  const partSize = Number(session.part_size);
  const partCount = Math.ceil(size / partSize);
  if (payload.action === "multipart-part") {
    const partNumber = payload.partNumber;
    if (typeof partNumber !== "number" || !Number.isInteger(partNumber) || partNumber < 1 || partNumber > partCount) {
      throw new RequestError("The upload part is invalid.", 400);
    }
    const length = Math.min(partSize, size - (partNumber - 1) * partSize);
    const url = await getSignedUrl(client, new UploadPartCommand({
      Bucket: bucket, Key: session.object_path, UploadId: session.upload_id,
      PartNumber: partNumber, ContentLength: length,
    }), { expiresIn: 3600 });
    return jsonResponse({ url });
  }
  if (payload.action === "multipart-abort") {
    await client.send(new AbortMultipartUploadCommand({
      Bucket: bucket, Key: session.object_path, UploadId: session.upload_id,
    }));
  } else {
    const parts: { ETag: string; PartNumber: number }[] = [];
    let marker: string | undefined;
    do {
      const page = await client.send(new ListPartsCommand({
        Bucket: bucket, Key: session.object_path, UploadId: session.upload_id, PartNumberMarker: marker,
      }));
      for (const part of page.Parts ?? []) {
        const number = parts.length + 1;
        if (!validPart(size, partSize, number, part) || !part.ETag) {
          throw new RequestError("The uploaded parts are incomplete or have invalid sizes.", 400);
        }
        parts.push({ ETag: part.ETag, PartNumber: number });
      }
      marker = page.IsTruncated ? page.NextPartNumberMarker : undefined;
      if (page.IsTruncated && !marker) throw new RequestError("Could not list all upload parts.", 503);
    } while (marker);
    if (parts.length !== partCount) throw new RequestError("The uploaded parts are incomplete.", 400);
    await client.send(new CompleteMultipartUploadCommand({
      Bucket: bucket, Key: session.object_path, UploadId: session.upload_id, MultipartUpload: { Parts: parts },
    }));
  }
  const { error } = await admin.from("band_multipart_uploads").delete().eq("id", session.id);
  if (error) console.error("Could not remove finished multipart session:", error.message);
  return jsonResponse(payload.action === "multipart-abort" ? { aborted: true } : { completed: true });
}

async function createAuthorizedDownloadUrl(
  supabase: SupabaseClient,
  payload: RequestPayload,
): Promise<Response> {
  const kind = parseDownloadKind(payload.kind);
  const path = requireString(payload.path, "A storage path");
  if (!safePath(path)) throw new RequestError("The storage path is invalid.", 400);

  if (kind === "avatar") {
    const parts = path.split("/");
    if (parts.length !== 2 || !isUuid(parts[0]) || parts[1] !== "avatar") {
      throw new RequestError("The profile picture path is invalid.", 400);
    }
    const { data, error } = await supabase
      .from("band_profiles")
      .select("avatar_path, avatar_storage_provider")
      .eq("user_id", parts[0])
      .maybeSingle();
    if (error) throw new RequestError("Could not verify profile picture access.", 500);
    if (data?.avatar_path !== path || data.avatar_storage_provider !== "backblaze") {
      throw new RequestError("The profile picture is unavailable.", 404);
    }
  } else if (kind === "chat") {
    const { data, error } = await supabase
      .from("band_messages")
      .select("image_path, image_storage_provider")
      .eq("image_path", path)
      .maybeSingle();
    if (error) throw new RequestError("Could not verify chat attachment access.", 500);
    if (data?.image_path !== path || data.image_storage_provider !== "backblaze") {
      throw new RequestError("The chat attachment is unavailable.", 404);
    }
  } else {
    const { data, error } = await supabase
      .from("band_files")
      .select("storage_path, storage_provider")
      .eq("storage_path", path)
      .maybeSingle();
    if (error) throw new RequestError("Could not verify Vault file access.", 500);
    if (data?.storage_path !== path || data.storage_provider !== "backblaze") {
      throw new RequestError("The Vault file is unavailable.", 404);
    }
  }

  const expiresIn = kind === "avatar" ? 86400 : 3600;
  return jsonResponse({ url: await createDownloadUrl(path, expiresIn), expiresIn });
}

async function deleteRegisteredObject(
  supabase: SupabaseClient,
  user: User,
  payload: RequestPayload,
): Promise<Response> {
  if (typeof payload.fileId === "string" && isUuid(payload.fileId)) {
    const { data, error } = await supabase
      .from("band_files")
      .select("id, band_id, storage_path, storage_provider")
      .eq("id", payload.fileId)
      .maybeSingle();
    if (error) throw new RequestError("Could not verify Vault file access.", 500);
    if (!data || data.storage_provider !== "backblaze") {
      throw new RequestError("The Vault file is unavailable.", 404);
    }
    const membership = await requireBandMembership(supabase, user, data.band_id);
    if (membership.role !== "owner" && membership.role !== "manager") {
      throw new RequestError("Only a band manager can delete Vault files.", 403);
    }
    await deleteObject(data.storage_path);
    return jsonResponse({ deleted: true });
  }

  if (typeof payload.messageId === "number" && Number.isSafeInteger(payload.messageId)) {
    const { data, error } = await supabase
      .from("band_messages")
      .select("id, sender_id, image_path, image_storage_provider")
      .eq("id", payload.messageId)
      .maybeSingle();
    if (error) throw new RequestError("Could not verify chat attachment access.", 500);
    if (!data || data.sender_id !== user.id || data.image_storage_provider !== "backblaze" || !data.image_path) {
      throw new RequestError("The chat attachment is unavailable.", 404);
    }
    await deleteObject(data.image_path);
    return jsonResponse({ deleted: true });
  }

  throw new RequestError("A valid file or message ID is required.", 400);
}

async function deleteUnregisteredObject(
  supabase: SupabaseClient,
  user: User,
  payload: RequestPayload,
): Promise<Response> {
  const kind = payload.kind;
  if (kind !== "vault" && kind !== "chat") {
    throw new RequestError("The upload type is invalid.", 400);
  }
  const path = requireString(payload.path, "A storage path");
  if (!safePath(path)) throw new RequestError("The storage path is invalid.", 400);
  const parts = path.split("/");
  if (parts[1] !== user.id) {
    throw new RequestError("You can only clean up your own upload.", 403);
  }
  await requireBandMembership(supabase, user, parts[0]);

  const query = kind === "vault"
    ? supabase.from("band_files").select("id").eq("storage_path", path).limit(1)
    : supabase.from("band_messages").select("id").eq("image_path", path).limit(1);
  const { data, error } = await query;
  if (error) throw new RequestError("Could not verify the upload state.", 500);
  if (data && data.length > 0) {
    throw new RequestError("The uploaded file is already registered and cannot be cleaned up.", 409);
  }

  await deleteObject(path);
  return jsonResponse({ deleted: true });
}

Deno.serve(async (request: Request) => {
  if (request.method === "OPTIONS") {
    return new Response("ok", { headers: corsHeaders });
  }
  if (request.method !== "POST") {
    return jsonResponse({ error: "Use POST for storage requests." }, 405);
  }

  const supabaseUrl = Deno.env.get("SUPABASE_URL");
  const supabaseAnonKey = Deno.env.get("SUPABASE_ANON_KEY");
  const serviceRoleKey = Deno.env.get("SUPABASE_SERVICE_ROLE_KEY");
  const authorization = request.headers.get("Authorization");
  if (!supabaseUrl || !supabaseAnonKey || !serviceRoleKey) {
    console.error("Backblaze storage function is missing Supabase configuration.");
    return jsonResponse({ error: "Storage fallback is not configured yet." }, 503);
  }
  if (!authorization?.startsWith("Bearer ")) {
    return jsonResponse({ error: "Sign in before accessing files." }, 401);
  }

  let payload: RequestPayload;
  try {
    payload = await request.json();
  } catch {
    return jsonResponse({ error: "Request body must be valid JSON." }, 400);
  }

  try {
    const supabase = createClient(supabaseUrl, supabaseAnonKey, {
      auth: { autoRefreshToken: false, persistSession: false },
      global: { headers: { Authorization: authorization } },
    });
    const { data: userResult, error: userError } = await supabase.auth.getUser();
    if (userError || !userResult.user) {
      return jsonResponse({ error: "Your session is invalid or expired. Sign in again." }, 401);
    }

    const admin = createClient(supabaseUrl, serviceRoleKey, {
      auth: { autoRefreshToken: false, persistSession: false },
    });
    switch (payload.action) {
      case "prepare-upload":
        return await prepareUpload(supabase, admin, userResult.user, payload);
      case "multipart-part":
      case "multipart-complete":
      case "multipart-abort":
        return await multipartAction(admin, supabase, userResult.user, payload);
      case "create-download-url":
        return await createAuthorizedDownloadUrl(supabase, payload);
      case "delete-object":
        return await deleteRegisteredObject(supabase, userResult.user, payload);
      case "delete-unregistered-object":
        return await deleteUnregisteredObject(supabase, userResult.user, payload);
      default:
        return jsonResponse({ error: "The storage action is invalid." }, 400);
    }
  } catch (error) {
    if (error instanceof RequestError) {
      return jsonResponse({ error: error.message }, error.status);
    }
    console.error("Backblaze storage request failed:", error);
    return jsonResponse({ error: "The storage request failed. Please try again." }, 500);
  }
});
