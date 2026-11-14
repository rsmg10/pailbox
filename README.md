# S3 Explorer

A cross-platform (Linux first) desktop explorer for AWS S3 and S3-compatible storage
(MinIO, Cloudflare R2, Wasabi, Backblaze B2, DigitalOcean Spaces, regional providers)
with custom endpoints.

Status: early. `S3Explorer.Core` + a dev CLI exist; the Avalonia desktop app is next.

## Layout

```
src/S3Explorer.Core     S3 operations, connection profiles, capability probe (no UI)
src/S3Explorer.Cli      `s3x` dev CLI over Core
tests/S3Explorer.Tests  unit tests + integration tests against a real MinIO (Testcontainers)
```

## Capability probe

S3-compatible providers implement different subsets of the S3 API, and some accept a call
and silently ignore it. The probe tries each operation and reports Supported / Unsupported /
Denied / Failed, so the UI can disable what an endpoint can't do.

It's safe on production buckets: object-level checks use throwaway objects under
`.s3x-probe/<id>/` that are deleted afterwards, and bucket-level settings (policy,
versioning, lifecycle, CORS, ACL) are only read, never changed.

```bash
s3x profile add mystore --endpoint https://s3.example.com --access-key AKIA...
S3X_SECRET_KEY=... s3x probe mystore my-bucket
```

## Development

```bash
dotnet test        # needs Docker; integration tests start MinIO
```

`minio/minio` is no longer pullable from Docker Hub. Tests use a locally cached
`minio/minio:latest`; set `S3X_TEST_MINIO_IMAGE` to use another image.
