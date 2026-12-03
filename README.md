# Elf

[![Elf Single Image](https://github.com/EdiWang/Elf/actions/workflows/docker-elf.yml/badge.svg)](https://github.com/EdiWang/Elf/actions/workflows/docker-elf.yml)


The link forward service used by https://go.edi.wang. It generates static URLs for redirecting third party URLs. It's similar to, but **NOT a URL shorter**. 

- Use a static token to adapt changes to origin url.
- Track user click to generate report.

e.g.:

```
https://www.somewebsite.com/a-very-long-and-complicated-link-that-can-also-change?with=parameters
```

will be translate to `https://yourdomain/fw/token` or `https://yourdomain/aka/name`

![image](./docs/screenshot.png)

## Development

Run the full test suite from the repository root:

```bash
dotnet test src/Elf.slnx
```

## Forwarder Logic

```mermaid
flowchart TD
    A[Request] --> B[Token]
    B --> C{Request Rate Limit}
    C -->|Allow| D{Parse}
    C -->|Rejected| E[Too Many Requests 429]
    D -->|Valid| F{Cache Lookup}
    D -->|Invalid| G[Bad Request 400]
    F -->|Found| H{Verify Origin URL}
    F -->|Not Found| I[Search Link Repository]
    I --> J{Link Exists}
    J -->|Yes| K{Link Enabled}
    J -->|No| L[Get Default Redirection URL]
    K --> M[Add to Cache]
    M --> H
    L --> N{URL Present}
    N -->|Yes| O{Verify Default URL}
    N -->|No| P[Not Found 404]
    H -->|Safe| Q[Track Redirection<br/>IP / User Agent]
    H -->|Unsafe| G
    Q --> R[Redirect to Origin URL]
    O -->|Valid| S[Redirect to Default URL]
    O -->|Invalid| T[Not Found 404]
    
    %% Style the terminal nodes
    E:::error
    G:::error
    P:::error
    T:::error
    R:::success
    S:::success
    
    classDef error fill:#ff6b35
    classDef success fill:#4CAF50
```
## Deployment

### Local Deployment with Docker Compose (Recommended)

This starts PostgreSQL and one Elf application image. The same application serves public `/fw/*` and `/aka/*` redirects and the Admin UI under `/admin`.

Prerequisites:

- [Docker](https://www.docker.com/) with Docker Compose v2
- Local ports `5432` and `8080` available

Create the local environment file and replace both placeholder passwords with strong values:

```powershell
Copy-Item .env.example .env
```

Set `ELF_POSTGRES_PASSWORD` to a strong value containing only letters, digits, `_`, or `-`; Compose embeds it in the PostgreSQL connection string. Keep production passwords and OIDC client secrets in the deployment secret store.

The Compose file uses `postgres:18-alpine` and `ediwang/elf:latest`. It configures PostgreSQL and the merged application with the `PostgreSql` provider and built-in `Local` Admin authentication. The application port is published only on `127.0.0.1`; a reverse proxy on the same host can reach it, while remote clients cannot bypass that proxy.

Pull the Docker Hub images and start all services:

```powershell
docker compose pull
docker compose up -d
docker compose ps
```

Elf initializes an empty database schema during startup. Open the application at:

- Health: <http://localhost:8080/health>
- Admin UI: <http://localhost:8080/admin>
- Public redirects: <http://localhost:8080/fw/{token}> and <http://localhost:8080/aka/{akaName}>

Sign in to Admin with `ELF_ADMIN_USERNAME` and `ELF_ADMIN_PASSWORD` from `.env`, then complete the required TOTP setup. `ELF_FORWARDER_BASE_URL` controls the public base URL used by Admin when it generates forward links.

PostgreSQL data is stored in the named Docker volume `elf-postgres-data`. Stop the services while keeping the data with:

```powershell
docker compose down
```

The CI workflow tests the solution, then publishes the merged image as `ediwang/elf:latest` and `ediwang/elf:<commit-sha>`; it does not deploy or change production traffic. To pin a tested build, set `ELF_IMAGE` in `.env` to its commit tag or registry digest before `docker compose pull`.

To remove the database volume and start over, run the following only when you intentionally want to delete the local database:

```powershell
docker compose down -v
```

### Setup Authentication

Elf protects Admin with a single local administrator account. Sign-in uses a password and, by default, a TOTP authenticator. The public `/fw/*` and `/aka/*` routes are accessible without signing in.

#### Local Account

Set the initial credentials through the deployment environment.

```bash
Authentication__Local__BootstrapUsername=admin
Authentication__Local__BootstrapPassword=<Your Strong Admin Password>
Authentication__Totp__Issuer=Elf
```

For Docker Compose, set `ELF_ADMIN_USERNAME` and `ELF_ADMIN_PASSWORD` in the deployment environment file. Elf uses the bootstrap password to create the account when the `LocalAccount` record in `ElfConfiguration` is absent. After the first sign-in and TOTP setup, manage credentials from the Admin Account page and clear the bootstrap password from the deployment.

#### Upgrading from a Legacy Authentication Mode

Remove the old `Authentication:Provider` setting and `Authentication:OpenIdConnect` section, or their environment variable equivalents. Remove `ELF_AUTH_PROVIDER` and `ELF_OIDC_*` from Compose environment files. These settings no longer affect Admin access.

Use the existing local account if one is present. For installations that previously relied on an identity provider or an upstream proxy for authentication, prepare the bootstrap credentials before the upgrade if a local account has never been initialized. Verify that you can open `/admin/auth/signin` and complete password and TOTP sign-in. Sign in again after upgrading because this version uses a new Admin cookie scheme.

#### Reverse Proxy and Forwarded Headers

When TLS terminates at a reverse proxy, enable `ForwardedHeaders:Enabled` to process headers from trusted proxies. Configure each proxy hop with its address as seen by the application or container.

```bash
ForwardedHeaders__Enabled=true
ForwardedHeaders__KnownProxies__0=203.0.113.10
```

Keep the `/admin` path prefix when proxying. Bind the application port to loopback if Caddy or another host-local proxy fronts it. The proxy forwards requests to Elf, which enforces its own Admin sign-in.

#### TOTP Recovery

If you still have a valid Admin session, use the Account page to reset the authenticator. This signs out the current session and forces TOTP setup on the next password login.

If all authenticator access is lost, stop Elf and back up the database. Configure a temporary strong `Authentication__Local__BootstrapPassword` and remove the `LocalAccount` row from `ElfConfiguration`. This also removes any OIDC provider settings and binding associated with that account. Restart Elf, sign in with the bootstrap credentials, and complete TOTP setup for the replacement account.

#### Authentication Storage Upgrade

Before starting this version against an existing database, stop Elf, back up its database, and run the script for your provider. The scripts are repeatable. New installations initialize the schema on first startup.

- [SQL Server upgrade](docs/upgrade-oidc-storage.sql)
- [PostgreSQL upgrade](docs/upgrade-oidc-storage.postgresql.sql)

The upgrade adds a stable account ID to `ElfConfiguration` and leaves the stored password hash and TOTP settings intact. Sign in again after the first upgrade from a host-local key ring.

Keep `DataProtectionKeys` and `OidcProvider` with the database when backing up or restoring Elf. The key ring protects sign-in cookies, antiforgery tokens, and OIDC client secrets. Restrict access to the database and its backups and use encryption at rest for both. The same backup should include both the encrypted credentials and their keys. If the keys are lost, restore the matching key ring if available. With a replacement key ring, sign in with the local password and TOTP again, then save the provider's client secret again in Account.

#### Bind an OpenID Connect Provider

In **Account → Manage third-party sign-in**, copy the HTTPS callback URL and register it with the provider. For example, register `https://elf.example.com/admin/signin-oidc`. Use a public HTTPS provider that supports authorization code flow with PKCE.

Save the provider's display name, authority, client ID, and client secret. On **Bind account**, enter the local password and applicable authenticator code, then select **Start binding**. After authenticating at the provider, check the external identity and select **Confirm binding**.

Editing an already bound provider or rotating its client secret requires the local password and applicable authenticator code. To change the authority or client ID, first unbind the external account. Unbinding and deletion require an authenticator code when the local account has TOTP configured. Accounts without TOTP use the local password for these two actions. Unbinding retains the provider configuration. Deleting the provider requires explicit confirmation and removes both its settings and binding.

### Deployment Topology

Run Elf as a single application instance. Elf uses ASP.NET Core's process-local `IMemoryCache`; do not deploy multiple instances or replicas behind a load balancer. Cache invalidation from link edits, enable/disable changes, and deletes only affects the instance handling the Admin request, so another instance could continue serving a cached link until its TTL expires. Multi-instance deployment is unsupported.

Only links with a positive TTL are cached. A TTL of `0` disables caching for that link.
