# GazyavaDLC API

ASP.NET Core API for launcher accounts and profile avatars. Deploy this repository on Railway using the included Dockerfile.

Set these Railway Variables; never put their secret values in GitHub or the launcher:

- `TURSO_DATABASE_URL` — Turso database URL (`libsql://...`).
- `TURSO_AUTH_TOKEN` — database auth token.
- `B2_KEY_ID` — Backblaze application key ID.
- `B2_APPLICATION_KEY` — Backblaze application key.
- `B2_BUCKET_NAME` — private bucket name.
- `MARKET_ADMIN_KEY` — password for the launcher Market admin panel. Set it in Railway Variables; do not put it in source or the launcher.

Routes:

- `GET /health`
- `POST /api/auth/register` JSON `{ "username": "name", "password": "at-least-10-chars" }`
- `POST /api/auth/login` with the same JSON; returns a bearer session token.
- `GET /api/profile/{username}`
- `POST /api/avatar` multipart form field `image`, with `Authorization: Bearer <token>`. PNG, JPEG, and WebP files up to 25 MiB are accepted.
- `GET /api/avatar/{username}` streams the stored avatar.

The API creates its `gazyava_users` and `gazyava_sessions` tables on first use. Passwords are stored as PBKDF2 hashes; session tokens are stored as SHA-256 hashes. Avatar uploads require a valid session.

Market controls and votes:

- `GET /api/market/sections` returns the current `configs`, `scripts`, and `cosmetics` switches.
- `POST /api/market/admin/verify` checks the password and bearer session for the `tirvox` or `admin` account.
- `PUT /api/market/sections/{kind}` with `Authorization: Bearer <session>`, `X-Market-Admin-Key: <MARKET_ADMIN_KEY>`, and JSON `{ "enabled": false }` closes one section; use `true` to reopen it. Only `tirvox` and `admin` accounts can use it. The launcher settings page provides this control after password entry.
- `GET /api/market/item/{id}/votes` returns likes, dislikes, and the current user's vote (when authenticated).
- `PUT /api/market/item/{id}/vote` with a bearer session and JSON `{ "value": 1 }` likes, `-1` dislikes, and `0` removes the vote. Each account has one vote per item.
