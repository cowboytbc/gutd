# GIVE US THIS DAY website

The website uses the same Supabase band membership, chat, calendar, and private storage as the Windows app. The existing project must have the desktop app's Supabase migrations installed, including the access-request, chat-attachment, and Backblaze storage migrations, and the `backblaze-storage` Edge Function must be deployed. Email sign-in and signup must be enabled in Supabase; leave **Confirm email** off for the in-app approval flow.

New users request access after creating an account. Any existing member can approve or decline a request. Names and email addresses are not verified; confirm applicants another way before approving.

Vault images, supported audio and video, text files, and PDFs open in the site. Browser codecs and PDF support vary by device; other file types must be downloaded. After the large-upload setup is installed, files up to 10 TB can be uploaded, subject to Backblaze's limits and charges. The site needs an internet connection and does not cache private band data for offline use.

In Recording Sessions, **Upload folder** preserves the relative paths of files in the chosen folder, including nested files. Empty directories are not retained. If the upload stops, files already uploaded remain in the Vault; check before retrying. Folder selection requires browser support for directory uploads.

Files over 50 MiB use multipart uploads to Backblaze B2. Smaller uploads use Supabase until its configured threshold is reached, then use Backblaze. Existing files remain in their original storage. The website uses short-lived signed URLs; the B2 bucket must remain private. Browsers supporting the File System Access API stream Backblaze downloads to a selected file; other browsers open the file link and may require **Save As**.

For browser uploads, downloads, and text previews, configure the B2 bucket's **S3-compatible API CORS** to allow the site's origin (currently `https://cowboytbc.github.io`), methods `GET`, `HEAD`, and `PUT`, and the `Content-Type` and `Range` request headers. Add any separate development origin explicitly if needed. CORS does not make the bucket public. See [Backblaze CORS rules](https://www.backblaze.com/docs/cloud-storage-cross-origin-resource-sharing-rules); configuring them may require bucket-management permissions.

## Local development

From `web`, run `npm ci`, `npm test`, and `npm run dev`. The Supabase URL and publishable client key are public by design; never add a service-role key or other secret to the website.

## GitHub Pages

The `band-website` branch deploys via `.github/workflows/deploy-website.yml` when its website files change. In the repository settings, Pages must use **GitHub Actions** as its source. After deployment, open the Pages URL on a phone and use the browser's **Add to Home Screen** option.
