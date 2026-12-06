# Identity document storage

Admins create student accounts with `POST /api/admin/students` (multipart form). Each student has at least one identity
document: the National ID (number + photo) and/or the college ID (number + photo).

## What is stored and where

| Data | Where | Protection |
|---|---|---|
| Document number | `IdentityDocuments.ProtectedNumber` | Encrypted with ASP.NET Core Data Protection (purpose `Examora.IdentityDocuments.v1`). |
| Photo | A file `IdentityDocuments:RootPath/<2 chars>/<key>.bin` | Encrypted with the same keys before it is written. The key is a random 32-character id chosen by the server; the upload file name is never used. |
| Content type, size, upload time, uploader | `IdentityDocuments` row | Not sensitive. |

The encryption keys are kept in `IdentityDocuments:KeysPath`. **Losing the key folder makes every stored document
unreadable; back it up together with the database and the document folder, and keep all three private.**

| Key | Default |
|---|---|
| `IdentityDocuments:RootPath` | `App_Data/identity-documents` (relative to the API content root) |
| `IdentityDocuments:KeysPath` | `App_Data/keys` |

Both folders are outside `wwwroot` (the API serves no static files) and `App_Data/` is in `.gitignore`. On a server, point
both settings to a folder readable only by the API's service account, for example:

```bash
IdentityDocuments__RootPath=/var/lib/examora/identity-documents
IdentityDocuments__KeysPath=/var/lib/examora/keys
```

On Windows/IIS, grant the application pool identity Modify on the folders and nobody else. For more than one API
instance, all instances must share the same key folder (or a shared key store such as Azure Blob + Key Vault).

## Upload checks

- Each photo: at most 5 MB, at least 64 bytes, and its **content** must be a complete JPEG (FFD8FF … FFD9), PNG (signature,
  IHDR, IEND) or WebP (RIFF/WEBP with a VP8/VP8L/VP8X chunk and a consistent size). The file name and the declared
  `Content-Type` are ignored, so a renamed script or a truncated file is rejected.
- A number and its photo must be given together; at least one complete document is required (error key `identity`).
- Numbers: at most 30 characters, no control or invisible formatting characters.
- Account, role, files and rows are created in one transaction; if anything fails, files already written are deleted.
- Duplicate document numbers across students are **not** detected, because the numbers are encrypted with a random IV
  (a deterministic hash for duplicate detection can be added later if required).

## Reading documents (Admins only, audited)

- `GET /api/admin/accounts/{id}/identity-documents` → `[{ id, kind, number, contentType, sizeBytes, uploadedAt }]`
- `GET /api/admin/accounts/{id}/identity-documents/{documentId}/image` → the image bytes, with
  `Cache-Control: no-store`, `X-Content-Type-Options: nosniff` and a sandboxing `Content-Security-Policy`.

Every read writes an `AuditLog` row (`identity_document.list` / `identity_document.view_image`) with the admin's id and the
account. No other response (account list, account details, create-student response) contains numbers, paths, storage keys or
image URLs, and numbers are never written to logs (`CreateStudentRequest.ToString()` and `UploadedFile.ToString()` hide them).

## The React page

`frontend/src/api/admin.ts` → `createStudent` sends exactly the fields this endpoint reads (`fullName`, `email`,
`nationalIdNumber`, `nationalIdImage`, `collegeStudentId`, `collegeIdImage`) and shows `errors.identity`. Enable the page
with `VITE_ADMIN_CREATE_STUDENT=true` in the React `.env` once the migration is applied (see `BACKEND_IMPLEMENTATION_STATUS.md`).
