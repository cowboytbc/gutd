import { corsHeaders } from "./cors.ts";

Deno.test("storage preflight permits the Supabase browser client headers", () => {
  const allowed = corsHeaders["Access-Control-Allow-Headers"].toLowerCase().split(",").map((header) => header.trim());
  for (const header of ["authorization", "apikey", "content-type", "x-client-info"]) {
    if (!allowed.includes(header)) throw new Error(`Missing CORS header: ${header}`);
  }
  if (!corsHeaders["Access-Control-Allow-Methods"].includes("POST"))
    throw new Error("Storage POST requests are not allowed");
});
