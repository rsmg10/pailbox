# Pailbox

*A pail is a bucket.* Pailbox is a desktop file explorer for object storage.

A desktop explorer for **AWS S3 and any S3-compatible storage** — MinIO, Cloudflare R2, Wasabi,
Backblaze B2, DigitalOcean Spaces, Hetzner, regional providers — with custom endpoints and
custom domains. Built for Linux first (where Cyberduck has no GUI), and runs on Windows and macOS.

## Features

- **Connections**: presets for common providers, path-style or virtual-hosted addressing, region,
  custom endpoint, optional public base URL (custom domain / CDN). Secret keys live in the OS keyring
  (libsecret on Linux, Keychain on macOS, DPAPI on Windows), never in the profiles file.
  Import from `~/.aws/credentials` + `~/.aws/config` and `rclone.conf`.
- **Feature probe**: checks what an endpoint really supports (16 S3 features) and hides what it doesn't.
  Safe on production buckets: object checks use throwaway objects under `.pailbox-probe/`; bucket settings
  are only read unless you opt into write checks, which restore the original settings. Features that
  fail as unsupported in normal use are also remembered.
- **Browse**: breadcrumbs, quick filter, recursive name search, paging for huge folders.
- **Files**: upload files/folders (drag and drop), download files/folders, new folder, rename, delete
  (recursive, batched), copy/cut/paste across folders and buckets (server-side, multipart above 5 GB).
- **Transfers**: parallel queue, multipart uploads, progress and speed, pause/resume, cancel, retry,
  bandwidth limit, conflict handling (overwrite / skip / rename / only-if-different). Downloads never
  leave half-written files.
- **Share**: presigned GET links (up to 7 days, optional download file name), presigned PUT upload links,
  copy S3 URI / URL / custom-domain URL / `aws s3 cp` command.
- **Inspector**: size, ETag, storage class, version, encryption; edit Content-Type, Cache-Control,
  Content-Disposition, Content-Encoding, storage class and custom metadata; tags; ACL grants and canned
  ACLs; version history with restore, download and permanent delete.
- **Bucket settings**: bucket policy editor with validation and templates, versioning, lifecycle rules
  (rules the editor can't represent are kept as they are), CORS, bucket ACL, ACL on every object in a folder.
  Create and delete buckets (force-delete empties all versions first).
- **Versioned buckets**: show deleted files and restore them.
- **Sync**: local folder ↔ bucket prefix in either direction, compare by size+time / size / MD5,
  optional deletes, with a dry-run preview before anything changes.
- **Edit in place**: opens an object in your default app and uploads it again every time you save.
- **`pail` CLI** (installed alongside the app) sharing the same connections: `probe`, `ls`, `presign`, `profile add|list`.

## Install (Linux)

```bash
./packaging/build-linux.sh 0.1.0
sudo apt install ./dist/pailbox_0.1.0_amd64.deb      # or: tar xzf dist/*.tar.gz && ./pailbox-*/install.sh
```

Install `libsecret-tools` to keep secret keys in the system keyring; without it they go in
`~/.config/pailbox/secrets.json` (mode 600) and the app shows a warning.

## Layout

```
src/Pailbox.Core          S3 operations, transfers, sync, probe, profiles, secrets (no UI)
src/Pailbox.Desktop       Avalonia 11 app (MVVM: ViewModels/ are UI-free and tested)
src/Pailbox.Cli           pail command line
tests/Pailbox.Tests       Core: unit + integration against real MinIO and LocalStack containers
tests/Pailbox.Desktop.Tests  view models against MinIO + headless UI tests that save screenshots
packaging/                   Linux tarball/.deb build, desktop entry
```

## Development

```bash
dotnet test                       # needs Docker
dotnet run --project src/Pailbox.Desktop
```

Integration tests start MinIO and LocalStack (LocalStack covers ACLs and CORS, which MinIO lacks).
`minio/minio` is no longer pullable from Docker Hub, and newer LocalStack tags need an auth token, so the
tests default to locally cached `minio/minio:latest` and `localstack/localstack:4.14`. Override with
`PAILBOX_TEST_MINIO_IMAGE` / `PAILBOX_TEST_LOCALSTACK_IMAGE`.

UI tests render real windows headlessly; screenshots land in
`tests/Pailbox.Desktop.Tests/bin/Debug/net8.0/screenshots/` (or `$PAILBOX_SCREENSHOTS`).

## Known limitations

- Pause/resume restarts the file from the beginning.
- Managing IAM users and access keys is out of scope (it isn't part of the S3 API).
- Not yet tested on Windows/macOS hardware; the macOS keychain and Windows DPAPI stores are untested.
