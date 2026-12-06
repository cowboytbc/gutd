# GIVE US THIS DAY

A .NET MAUI app for a band's shared chat, calendar, and file vault. New accounts request access and an existing band member must approve them. Supabase provides the backend.

After creating an account and signing in, applicants see their request status on the Chat screen. Any approved member can review pending requests using **Requests** in chat; declined applicants may request again. Names and email addresses are not verified, so confirm the person's identity another way before approving. Run the access-request migration described in [Supabase setup](GUTDManager/supabase/README.md) before using this flow.

The navigation focuses on these three features. Other workspace features, including the AI Manager, remain in the code and their existing data is preserved, but they are hidden from the menu. Existing notification preferences are unchanged.

Chat uses live updates when available and checks for changes every 15 seconds while the chat page is open. If a check fails, retries slow down; a server-provided retry delay is honored.
Web links beginning with `http://`, `https://`, or `www.` can be opened from chat messages.
Use the paperclip in chat to send a photo, video, audio file, or document, optionally with a caption. Audio and video play inside the app when supported by the device. Chat attachments are private to the band and separate from the Vault; deleting the message also removes its stored file. After the storage setup below is installed, files over 50 MiB upload to Backblaze in parts, up to Backblaze's 10 TB file limit. Backblaze storage charges may apply.

In the Windows app or website, select **Recording Sessions** in the Vault and use **Upload folder** to upload a folder and its nested files. Folder paths are shared with the band and can be filtered in the Vault. Empty directories are not retained; Windows folder imports reject symbolic links. An interrupted folder import may have uploaded some files already; check the Vault before retrying.

Any approved band member can delete calendar events and MANAGER calendar-reminder messages after the calendar deletion migration is installed. Deleting an event cancels its pending shared reminders, but previously posted reminders must be deleted separately. Devices refresh their locally scheduled reminders when they sync.

The Rajdhani font is distributed under the [SIL Open Font License](GUTDManager/Resources/Raw/Rajdhani-OFL.txt).

## Deploying the AI Manager

The GitHub Actions workflow deploys `band-manager` to Supabase when its function files change on `main`. It can also be started manually from the repository's **Actions** tab.

Before deploying, add a `SUPABASE_ACCESS_TOKEN` Actions secret in the repository's **Settings → Secrets and variables → Actions**. Create the token in your Supabase account and enter it directly in GitHub; do not commit or share it.

The Gemini API key belongs in Supabase Edge Function Secrets as `GEMINI_API_KEY`. It is not needed in GitHub. See [Supabase setup](GUTDManager/supabase/README.md) for backend setup details.
