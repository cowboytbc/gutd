import { corsHeaders as supabaseCorsHeaders } from "npm:@supabase/supabase-js@2/cors";

export const corsHeaders: Record<string, string> = {
  ...supabaseCorsHeaders,
  "Access-Control-Allow-Methods": "POST, OPTIONS",
};
