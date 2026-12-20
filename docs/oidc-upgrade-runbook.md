# Elf Administrator Setup and OIDC Runbook

Elf runs as one application instance. New installations and installations with a current-schema database use the same first-run page. A current-schema database from before browser setup needs a new local administrator. Keep its links and other application data in place.

## Prepare access

1. Restrict Admin traffic at the reverse proxy or private network to the operator before starting Elf. Anyone who can reach `/auth/setup-account` before completion can create the administrator.
2. Keep the application port private. If TLS terminates at a reverse proxy, preserve the original request path, host, and public port. Update any access rules scoped to `/admin` to protect management routes at the site root. Forward the original scheme and client address. Set `ForwardedHeaders__Enabled=true` and `ForwardedHeaders__KnownProxies__0` to the proxy address as seen by Elf. Use additional indexed entries only for other trusted proxies in the request path.
3. For an existing installation, retain the database and its `DataProtectionKeys` and `OidcProvider` records. The key ring is required to decrypt the provider's saved client secret. Store database backups and configuration in restricted storage.
4. Remove `ELF_ADMIN_USERNAME`, `ELF_ADMIN_PASSWORD`, `Authentication__Local__BootstrapUsername`, and `Authentication__Local__BootstrapPassword` from deployment inputs. Administrator credentials are entered in the browser.

## Start Elf

### Docker Compose

1. Copy `.env.example` to `.env`. Set `ELF_POSTGRES_PASSWORD` and pin `ELF_IMAGE` to the image reviewed for deployment. Use a new PostgreSQL volume for a fresh installation. An existing installation uses its existing database and volume.
2. Run `docker compose pull` and `docker compose up -d --wait`. Locally built candidates can be started against the same Compose configuration with `docker compose up -d --wait --pull never`.
3. Check `docker compose ps` and `/health`. Compose can report Elf as healthy while administrator setup is pending. Move any health probes from `/` to `/health`.

### Standalone

1. Point `ConnectionStrings__ElfDatabase` at the database and set `Database__Provider` to `PostgreSql` or `SqlServer`. Use an empty database for a fresh installation or the existing database with the current schema.
2. Start the published application with `dotnet Elf.App.dll`. Set `ASPNETCORE_URLS` to the internal listen address. For a proxy on the same host, a loopback HTTP listener such as `http://127.0.0.1:8080` leaves TLS termination at the proxy.
3. Verify `/` and `/health` respond. Elf initializes its schema when the database is empty.

## Set up the administrator

1. With access still restricted, open `/`. Elf sends Admin page visits to `/auth/setup-account`. Public token and alias routes, Admin APIs, and OIDC callbacks return HTTP 503 during setup.
2. Enter the username, password, and confirmation. When `Authentication__Totp__Enabled` is true, scan the QR code with the authenticator app and enter a current code. Setup saves the account after verification and signs the operator in automatically.
3. Check Admin, an enabled token and alias, and the configured fallback. Verify normal local-password sign-in and applicable TOTP after signing out. Health checks remain available throughout.
4. On an existing installation, the previous credentials and sessions lose access. The OIDC provider settings are retained and the previous identity binding is removed. Follow the binding steps below if third-party sign-in is in use.

## Bind an OIDC identity over HTTPS

1. From Admin, open **Account → Manage third-party sign-in**. Copy the callback URL from the provider configuration screen and register that exact HTTPS URL with the provider. If a retained provider opens at **Bind account**, select **Back to provider settings** to see the callback URL. Replace any previous `/admin/signin-oidc` registration. The URL ends in `/signin-oidc` and uses the public host and port.
2. For a new provider, save its display name, authority, client ID, and secret. For a retained provider, review the existing settings and proceed to **Bind account**.
3. Use the current local password and applicable TOTP to start binding. Authenticate with the provider, review the returned identity, and select **Confirm binding**.
4. Sign out of Elf and test third-party sign-in. Check that the provider receives the correct callback URL and that sign-in reaches the same administrator. Keep the local login available for provider outages.
5. Reopen Admin access only after the administrator setup is complete. Keep provider credentials, TOTP seeds, session cookies, and raw OIDC messages out of deployment evidence.
