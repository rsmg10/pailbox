# Pailbox

*A pail is a bucket.* Pailbox is a desktop file explorer for **Amazon S3 and any S3-compatible storage**:
MinIO, Cloudflare R2, Wasabi, Backblaze B2, DigitalOcean Spaces, Hetzner, or your own provider's endpoint.

Browse your buckets like folders, drag files in and out, share links, and change permissions without
touching the command line. It was built Linux-first (Cyberduck has no Linux app) and also builds for Windows and macOS.

![Pailbox browsing a bucket](docs/browser.png)

---

## Install

### Linux (one line, no sudo)

```bash
curl -fsSL https://raw.githubusercontent.com/rsmg10/pailbox/main/install.sh | bash
```

That's it. Open **Pailbox** from your app menu, or run `pailbox`.
You don't need .NET or anything else, because the download includes everything it needs.

<details>
<summary>Prefer a .deb or a tarball?</summary>

Download from the [Releases page](https://github.com/rsmg10/pailbox/releases):

```bash
sudo apt install ./pailbox_*_amd64.deb
```
or
```bash
tar xzf pailbox-*-linux-x64.tar.gz && ./pailbox-*-linux-x64/install.sh
```
</details>

### Windows / macOS

Download the `.zip` for your system from the [Releases page](https://github.com/rsmg10/pailbox/releases),
unzip it, and run `pailbox` (`pailbox.exe` on Windows).

- **macOS** says the app "can't be opened" because it isn't signed. Right-click it → **Open**, or run
  `xattr -dr com.apple.quarantine <unzipped folder>` once.
- **Windows** SmartScreen may warn about an unknown publisher. Click **More info → Run anyway**.

> Windows and macOS builds are new and less tested than Linux.

---

## Get started in 1 minute

1. **Add a connection.** Click **New connection** and pick your provider from the list.
   It fills in the endpoint and settings for you.
2. **Paste your access key and secret key**, then click **Test connection**. Save.
3. **Click a bucket.** You're in.

![New connection dialog](docs/new-connection.png)

Already use the AWS CLI or rclone? Click **Import from AWS CLI / rclone** instead and your existing
connections come straight in.

**Using another provider?** Choose **Other S3-compatible** and paste the endpoint URL your provider gave you
(for example `https://s3.your-provider.com`). If buckets don't list, untick **Path-style** and try again.

---

## How do I…

| I want to… | Do this |
|---|---|
| Upload | Drag files or folders onto the window, or click **Upload** |
| Download | Select files or folders → **Download** |
| Share a file for a few days | Select it → **Share → Presigned link…** and choose how long the link works (up to 7 days) |
| Let someone upload without keys | **Upload ▾ → Create an upload link for someone else…** |
| Make a file public or private | Select it → **ℹ Info → Permissions** → pick `public-read` or `private` → **Apply** |
| Change permissions on a folder or many files | Select one folder, or several items (Ctrl/Shift-click) → **ℹ Info** → pick the ACL → **Apply**. Folders include everything inside them. |
| Edit a file's content | Select it → **Edit**. It opens in your usual app and uploads again every time you save. |
| Change Content-Type, cache headers, tags | **ℹ Info → Metadata** / **Tags** |
| Get back a deleted file | Turn on **Show deleted** (versioned buckets), right-click the file → **Restore deleted file** |
| Keep a local folder and a bucket in sync | **Sync**: shows a preview of every change before anything happens |
| Bucket policy, CORS, lifecycle, versioning | Click **⚙** next to the bucket list |
| See what my provider supports | Click **✓** next to the bucket list. Features your provider lacks are hidden automatically. |

Right-clicking a file shows all of these too.

![Changing permissions on several items](docs/permissions.png)

---

## Command line (optional)

The Linux installer also adds `pail`, which uses the same connections as the app:

```bash
pail profile list                                    # your connections
pail ls myconn /                                     # list buckets
pail ls myconn my-bucket/photos/                     # list a folder
pail presign myconn my-bucket/report.pdf --hours 24  # shareable link
pail acl get myconn my-bucket/logo.png               # who can read it
pail acl set myconn my-bucket/logo.png public-read   # make it public
pail acl set myconn my-bucket/images/ private --recursive   # a whole folder
```

ACL names: `private`, `public-read`, `public-read-write`, `authenticated-read`, `bucket-owner-read`,
`bucket-owner-full-control`.

---

## Good to know

- **Your secret keys stay on your computer.** They're kept in the system keyring (Keychain on macOS,
  Windows' protected storage, libsecret on Linux), never in the connections file. On Linux without
  `libsecret-tools`, they go in `~/.config/pailbox/secrets.json`, readable only by you.
- **Some providers don't support every S3 feature** (for example ACLs or versioning). Pailbox detects this
  and hides what won't work rather than showing errors.
- **Changes are live.** Delete, permissions and sync act on the real bucket straight away. Deleting and
  changing permissions on a folder or selection ask first, and sync shows a preview.

### Update or uninstall (Linux)

Run the install line again to update. To uninstall:

```bash
curl -fsSL https://raw.githubusercontent.com/rsmg10/pailbox/main/install.sh | bash -s -- --uninstall
```

### Troubleshooting

| Problem | Fix |
|---|---|
| `pailbox: command not found` after installing | `~/.local/bin` isn't on your PATH. Open it from the app menu, or add `export PATH="$HOME/.local/bin:$PATH"` to `~/.bashrc` |
| "Access denied" | The keys work but aren't allowed to do that action. Check their permissions with your provider. |
| Buckets don't list / signature errors | Check the endpoint and region, and toggle **Path-style** in the connection |
| A feature is missing for one bucket | Your provider doesn't support it. Click **✓** to see the full list. |

---

## Features

<details>
<summary>Full feature list</summary>

- **Connections**: presets for common providers, path-style or virtual-hosted addressing, region, custom
  endpoint, optional public base URL (custom domain / CDN). Import from `~/.aws/credentials` + `~/.aws/config`
  and `rclone.conf`.
- **Feature probe**: checks 16 S3 features and hides unsupported ones. Object checks use throwaway objects
  under `.pailbox-probe/` (deleted afterwards); bucket settings are only read unless you opt in to write
  checks, which restore the original settings.
- **Browse**: breadcrumbs, quick filter, recursive name search, paging for huge folders.
- **Files**: upload/download files and folders (drag and drop), new folder, rename, delete (recursive, batched),
  copy/cut/paste across folders and buckets (server-side, multipart above 5 GB).
- **Transfers**: parallel queue, multipart uploads, progress and speed, pause/resume, cancel, retry,
  bandwidth limit, conflict handling (overwrite / skip / rename / only-if-different). Downloads never leave
  half-written files.
- **Share**: presigned GET links (up to 7 days, optional download file name), presigned PUT upload links,
  copy S3 URI / URL / custom-domain URL / `aws s3 cp` command.
- **Inspector**: size, ETag, storage class, version, encryption; edit Content-Type, Cache-Control,
  Content-Disposition, Content-Encoding, storage class and custom metadata; tags; ACL grants and canned ACLs;
  version history with restore, download and permanent delete.
- **Permissions in bulk**: one canned ACL for a folder (everything inside it) or a multi-selection.
- **Bucket settings**: bucket policy editor with validation and templates, versioning, lifecycle rules,
  CORS, bucket ACL. Create and delete buckets (force-delete empties all versions first).
- **Versioned buckets**: show deleted files and restore them.
- **Sync**: local folder ↔ bucket prefix in either direction, compare by size+time / size / MD5, optional
  deletes, dry-run preview first.
- **Edit in place**: opens an object in your default app and uploads it again on every save.
- **`pail` CLI**: `profile add|list`, `ls`, `presign`, `probe`, `acl get|set`.

</details>

### Known limitations

- Pause/resume restarts a file from the beginning.
- Managing IAM users and access keys is out of scope (it isn't part of the S3 API).

---

## Build from source

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```bash
dotnet run --project src/Pailbox.Desktop       # run the app
./packaging/build-linux.sh 0.1.0               # build dist/*.tar.gz and .deb
PAILBOX_TARBALL=dist/pailbox-0.1.0-linux-x64.tar.gz ./install.sh   # install your build
dotnet test                                    # tests (need Docker)
```

<details>
<summary>Project layout and test notes</summary>

```
src/Pailbox.Core             S3 operations, transfers, sync, probe, profiles, secrets (no UI)
src/Pailbox.Desktop          Avalonia 11 app (MVVM: ViewModels/ are UI-free and tested)
src/Pailbox.Cli              pail command line
tests/Pailbox.Tests          Core: unit + integration against real MinIO and LocalStack containers
tests/Pailbox.Desktop.Tests  view models against MinIO + headless UI tests that save screenshots
packaging/                   Linux tarball/.deb build, desktop entry
install.sh                   one-line Linux installer (downloads the latest release)
```

Integration tests start MinIO and LocalStack (LocalStack covers ACLs and CORS, which MinIO lacks). The tests
default to `cgr.dev/chainguard/minio:latest` and `localstack/localstack:4.14`; override with `PAILBOX_TEST_MINIO_IMAGE` /
`PAILBOX_TEST_LOCALSTACK_IMAGE`. UI test screenshots land in
`tests/Pailbox.Desktop.Tests/bin/Debug/net8.0/screenshots/` (or `$PAILBOX_SCREENSHOTS`).

Releases: push a tag like `v0.2.0` and GitHub Actions builds the Linux, Windows and macOS downloads.

</details>

---

## License

[MIT](LICENSE): free to use, change and share.
