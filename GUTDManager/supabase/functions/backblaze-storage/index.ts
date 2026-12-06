import {
  DeleteObjectCommand,
  GetObjectCommand,
  PutObjectCommand,
  S3Client,
} from "npm:@aws-sdk/client-s3@3";
import { getSignedUrl } from "npm:@aws-sdk/s3-request-presigner@3";
import { createClient, type SupabaseClient, type User } from "npm:@supabase/supabase-js@2";

const corsHeaders = {
  "Access-Control-Allow-Origin": "*",
  "Access-Control-Allow-Headers": "authorization, apikey, content-type",
  "Access-Control-Allow-Methods": "POST, OPTIONS",
};
const MAX_FILE_SIZE = 50 * 1024 * 1024;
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
  if (!safePath(path) || !Number.isSafeInteger(sizeBytes) || sizeBytes < 1 || sizeBytes > MAX_FILE_SIZE) {
    throw new RequestError("Choose a valid file no larger than 50 MB.", 400);
  }

  const parts = path.split("/");
  const normalizedContentType = contentType.split(";")[0].trim().toLowerCase();
  if (kind === "avatar") {
    if (path !== `${user.id}/avatar`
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
