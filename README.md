# GazyavaDLC API

Deploy this folder to Railway as a Docker service. Railway will build the included Dockerfile. Add secrets only in Railway **Variables**, never to GitHub:

- `B2_KEY_ID`
- `B2_APPLICATION_KEY`
- `B2_BUCKET_NAME`
- `TURSO_DATABASE_URL`
- `TURSO_AUTH_TOKEN`

Health check: `GET /health`.

Avatar upload route reserves a 25 MiB limit. B2 upload and authentication/profile storage still need implementation and database schema before these routes can serve users; the placeholder routes intentionally return HTTP 503. Rotate any credentials previously pasted into chat before configuring Railway.
