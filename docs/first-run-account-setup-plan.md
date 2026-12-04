# Elf First-Run Administrator Setup Plan and Progress

Last updated December 4, 2026 (Asia/Taipei). B0 is awaiting acceptance. B1–B3 are pending.

## Required behavior

- Elf has one local administrator. Both an empty database and a database with a pre-existing administrator must go through browser setup once for this change. The previous password, TOTP enrollment, and account sessions cannot authorize requests on the new version. The administrator chooses the new username and password.
- Keep the existing behavior of `/` and `/health`. Before setup completes, redirect Admin page visits, including `/admin`, `/admin/`, and `/admin/auth/signin`, to `/admin/auth/setup-account`. Serve the setup page and its assets. Return an uncached HTTP 503 for public `/fw/*` and `/aka/*`, Admin APIs, and OIDC callbacks. Requests refused by the setup gate do not execute their business handlers. Preserve the existing routing and authentication rules after setup.
- Follow Moonglade's deployment model. The operator restricts access through an internal network or reverse proxy until setup is complete. Anyone who can reach the setup page during that window can create the administrator. There is no application setup token or initial password in deployment configuration.
- When `Authentication:Totp:Enabled` is true, show the authenticator QR code and validate a code before committing the account. This is the current default. When disabled, completing the credentials form suffices. After the commit, issue an Admin session and open `/admin`. An expired or abandoned setup can be restarted. A later or competing request cannot overwrite a completed setup.
- Retire `Authentication:Local:BootstrapUsername`, `Authentication:Local:BootstrapPassword`, their environment bindings, and the Compose aliases `ELF_ADMIN_USERNAME` and `ELF_ADMIN_PASSWORD`. The old configuration must not create an account or bypass setup.
- Preserve links, aliases, tags, and tracking records. Keep the OIDC provider display name, authority, client ID, protected client secret, and Data Protection keys when the existing storage supports this. Clear the old identity binding and invalidate old OIDC sessions and callbacks. After completing local setup, the administrator uses the existing Account flow to bind an external identity again. OIDC sign-in becomes available only after the new binding is confirmed.
- Existing installations with the current schema can run the same setup as empty databases. Legacy authentication data compatibility and upgrades from older schemas are outside scope. Use the existing tables. No upgrade or migration script is planned.

## Operator flow

1. Restrict Admin access to the operator through the deployment network or proxy. Start a single Elf instance with a configured database. On an empty database, the host creates the current schema.
2. Open `/admin` in the browser. Enter and confirm the new credentials. Complete the authenticator step when required. Until this succeeds, health checks still respond and public links return HTTP 503.
3. Enter Admin with the newly issued session. Verify that a known short link redirects again. If the service has an OIDC provider, review its retained settings and bind an external identity in Account before using third-party sign-in.
4. Open access through the proxy after setup. Subsequent visits and host restarts use the saved administrator with the normal login flow.

## Repository context

- Elf is a single-instance ASP.NET Core 10 application. Read [AGENTS.md](../AGENTS.md) and inspect the current branch and working tree before starting. The starting checkout when this plan was written was `master` at `7a68684d` (`Release v11.0.0`).
- [Program.cs](../src/Elf.App/Program.cs) builds the request pipeline, preserves `/admin` as the path base, and serves health checks at `/` and `/health`. Place the setup gate where the selected endpoint and path base are available and before protected business handlers execute. Keep HTTPS, forwarded-header handling, static assets, and normal Admin authorization in the pipeline.
- [LocalAccountStore.cs](../src/Elf.App/Auth/LocalAccountStore.cs) currently creates an account from configuration during a login POST. It stores the account as JSON in `ElfConfiguration` under the `LocalAccount` key. A persisted setup marker in that JSON lets the application distinguish a completed new setup from a pre-existing record. Verify that a database error never presents the setup form as if the account were absent.
- [OidcProviderEntity.cs](../src/Elf.Data/OidcProviderEntity.cs) associates the provider with `ElfConfiguration.LocalAccountId` via a cascading foreign key. Retain the account row and its ID when resetting an existing installation to preserve the provider. Protect replacement of that row against concurrent submissions as well as insertion on an empty database. Current [session matching](../src/Elf.App/Auth/LocalAccountPrincipalFactory.cs) uses the account ID. Invalidate old session and pending-authentication tickets even if the new username and database account ID match their old values.
- Reuse the local password hasher, authenticator service, QR code helper, Admin session issuance, and Fluent Razor Page patterns. Keep the pending setup state time-limited and protected. Persist a password hash and the confirmed authenticator enrollment in the same commit that marks setup complete.
- Moonglade reference checkout is `E:/GitHub/ediwang/Moonglade` at `2c07a3d57`. Read `src/Moonglade.Web/Pages/SetupAccount.cshtml.cs`, `src/Moonglade.Web/Services/LocalAccountSetupGateMiddleware.cs`, `src/Moonglade.Auth/OwnerAccountStore.cs`, and `src/Tests/Moonglade.Web.Tests/Hosting/LocalAccountSetupHttpTests.cs`. The required behavior above is sufficient when that checkout is unavailable.
- The previous [OIDC plan](oidc-login-redesign-plan.md) describes the current implementation. This file governs first-run setup and the retirement of bootstrap credentials.

## Batch workflow and progress

B0 is complete and awaits user acceptance. Before each batch, verify the checkout, the previous acceptance, and the current authorization. Preserve other working tree changes. Ask before resolving a product decision, changing a confirmed behavior, or expanding the batch scope.

Run `dotnet test src/Elf.slnx` from the repository root for each batch and run the targeted checks below. Use disposable databases and a test OIDC provider. Record commands, pass and failure counts or concrete observations, remaining limitations, the batch commit, and the current acceptance state in this file. Keep the latest evidence for each batch and omit transcripts, superseded decisions, credentials, and raw authentication data.

Include this file in the same local commit as each completed batch, marked **Awaiting acceptance**. Identify that commit by subject in the batch commit and add its SHA or link when recording acceptance. Mark the batch **Accepted** only after explicit user approval, commit the tracker update, and wait for authorization for the next batch. Record pending decisions or blockers in the current row and keep unaffected work within the authorized batch. Pushing to a publishing branch, releasing an image, deploying, and changing production data or configuration require separate authorization.

| Batch | Status | Current verification | Commit | Acceptance |
|---|---|---|---|---|
| B0 Baseline and test fixtures | Awaiting acceptance | 281 passed, 0 failed, 0 skipped. Disposable PostgreSQL and SQL Server HTTP checks passed. | `docs: record first-run account setup B0 baseline` | Awaiting user acceptance |
| B1 Setup persistence and credential reset | Pending | Pending | Pending | Pending |
| B2 Setup page, request gate, and bootstrap retirement | Pending | Pending | Pending | Pending |
| B3 Deployment instructions and release rehearsal | Pending | Pending | Pending | Pending |

### B0 Establish the baseline

- Record the checkout and run the full solution tests. Identify existing coverage for login, TOTP, OIDC, health, and forwarding. Note any pre-existing failures with reproduction commands.
- Identify disposable PostgreSQL and SQL Server fixtures for an empty database and a current-schema database with an existing administrator, a seeded link and alias, and an OIDC provider with a binding. Use synthetic credentials. Identify the normal HTTP responses before making changes, including those for health, Admin, and forwarding.
- **Batch commit.** Record baseline evidence and how to repeat the checks in this tracker.
- **Acceptance.** The baseline and availability of representative fixtures are recorded. Any gap in verification has an owner or a user decision before the affected batch.

#### B0 evidence

- Tested the unchanged application at `7a68684d` (`Release v11.0.0`) on the local feature branch `codex/first-run-account-setup`. `dotnet --version` reported SDK `11.0.100`. The application and test projects target .NET 10.
- From the repository root, `dotnet test src/Elf.slnx` exited successfully with 281 passed, 0 failed, and 0 skipped. `Elf.App.Tests` passed 173, `Elf.Shared.Tests` passed 84, and `Elf.TokenGenerator.Tests` passed 24. No pre-existing test failures were observed.
- The real HTTP checks used PostgreSQL 18.7 in `postgres:18-alpine` and an isolated SQL Server Express LocalDB 17.0.4025.3 instance. Against each empty database, Elf initialized the embedded schema. Loopback HTTPS Kestrel returned 200 from `/` and `/health`, 302 to local sign-in from `/admin` and `/admin/`, 200 from the sign-in form, 401 from the anonymous Admin API, 404 from the future setup route, and 302 with `no-store` for an unknown token with a configured fallback. A bootstrap sign-in required TOTP enrollment. The pending session could not access the Admin API. A valid TOTP code granted access to Admin and its API.
- Seeded one enabled link with an alias and one bound OIDC provider using synthetic values in each database. After restarting with the bootstrap password removed, health stayed at 200, anonymous Admin navigation returned 302, and the anonymous Admin API returned 401. The token and alias returned the configured destination with 302 and `no-store`. The sign-in page showed the configured provider button. Local password and TOTP verification opened the Admin API. The provider binding and Data Protection key rows were present.
- [AdminAuthorizationIntegrationTests](../src/Tests/Elf.App.Tests/AdminAuthorizationIntegrationTests.cs) covers HTTP authorization, health, local TOTP, forwarding, fallback, and rate limiting. [AuthPageModelTests](../src/Tests/Elf.App.Tests/AuthPageModelTests.cs) and [LocalAccountStoreTests](../src/Tests/Elf.App.Tests/LocalAccountStoreTests.cs) cover bootstrap, sign-in, and TOTP. [OidcBindingIntegrationTests](../src/Tests/Elf.App.Tests/OidcBindingIntegrationTests.cs) exercises OIDC against a controlled provider, including callback validation and session revocation. The real-database HTTP baseline verified provider persistence and visibility of the OIDC button. The proxied OIDC round trip against real databases is scheduled for B3.
- To reproduce the fixtures, start a disposable `postgres:18-alpine` container bound to loopback with a new database, or create a named LocalDB instance using `sqllocaldb create` and `sqllocaldb start`, then create an empty database with `sqlcmd`. Run the built `Elf.App.dll` from `src/Elf.App` over loopback HTTPS with `Database__Provider` set to `PostgreSQL` or `SqlServer`, a connection string for the disposable database, synthetic bootstrap credentials, TOTP enabled, tracking disabled, and a distinct fallback URL. Verify the empty-state HTTP responses before logging in. Enroll TOTP through the current sign-in flow, create a link with an alias, and use `OidcProviderStore.SaveAsync` and `BindAsync` against the disposable database to create a bound provider with a protected test secret. Restart with the same database and no bootstrap password. Repeat health, authorization, redirect, and local login checks. The temporary Kestrel processes, databases, and fixture files were removed.

### B1 Implement setup persistence and reset behavior

- Add the durable setup state and a dedicated one-time create or reset operation. Prepare credentials and any authenticator enrollment without activating the account. Commit completion and removal of the old OIDC identity binding in the same transaction. Leave the HTTP cutover for B2.
- Preserve the existing account ID and provider settings on the reset path. Prepare session invalidation for the Admin cookie, pending local authentication, and OIDC. Clear the old issuer, subject, account label, and OIDC session revision. Preserve unrelated data. Verify the new storage and session rules directly in this batch. B2 exercises them through the application HTTP entry points.
- **Checks.** Verify empty and pre-existing current-schema databases, TOTP required and disabled, invalid proof, abandoned setup, two concurrent attempts on each database, and existing OIDC settings and keys. Simulate a failed write and verify the setup and provider state stay consistent.
- **Acceptance.** Only one completion persists. Old credentials and session tickets cannot authenticate against the reset account. OIDC settings and keys survive, and the provider is unbound. Storage and tests are committed together with the tracker.

### B2 Deliver the page, request gate, and bootstrap retirement

- Add a Fluent Razor setup page under `/admin/auth/setup-account`. Wire the form, antiforgery, rate limiting, protected pending setup, optional TOTP step, and automatic Admin login. Use the new setup state for local login, authorization, and OIDC. Remove configuration-based account creation in the same batch that makes the page the normal entry point.
- Apply the redirect and HTTP 503 behavior in the table below. After setup, return to the existing response behavior without adding a database round trip to the public redirect path on every request. Keep existing redirect validation, cache invalidation, no-store responses, rate limiting, and tracking.
- Remove the retired settings from the app settings, Compose, and `.env.example`, and update the affected fixture configuration. Adjust the quick-start instructions in the same commit.
- **Checks.** Exercise real HTTP routing before and after setup, including path base, setup assets, form and TOTP validation, missing antiforgery, rate limiting, expired and replayed attempts, and immediate recovery of seeded redirects. Check that old environment values cannot create an account and pre-existing tickets or callbacks cannot regain access. Verify that local sign-in works while the provider is unbound and that OIDC sign-in is available only after a new binding is confirmed. Check keyboard use, focus, labels, and validation errors in a browser.
- **Acceptance.** The full browser flow and configured route behavior work. Normal local sign-in and Account management pass after completion. The solution tests pass and the batch is committed with the tracker.

| Request while setup is pending | Expected result |
|---|---|
| `GET /`, `GET /health` | Existing health behavior |
| `GET /admin`, `GET /admin/`, `GET /admin/auth/signin` and other Admin page navigation | Redirect to `/admin/auth/setup-account` |
| Setup page, its submissions, and required assets | Available with the applicable form protections |
| `/fw/*`, `/aka/*`, Admin APIs, and OIDC callbacks | HTTP 503 with `Cache-Control: no-store` |

### B3 Rehearse both deployment paths and finish documentation

- Walk through Compose and standalone instructions. Complete README and operator documentation for restricted first access, the web setup sequence, required reconfiguration on existing installations, retirement of the old variables, and how to rebind using the retained OIDC provider settings. Update any active runbook instructions that still depend on bootstrap credentials.
- Rehearse on disposable PostgreSQL and SQL Server databases, using both a fresh database and one with the current schema and existing data. Verify health throughout, Admin and forwarding before and after setup, normal operation after a host restart, and preservation of OIDC provider settings through local setup and identity rebinding. Use a disposable HTTPS proxy and controlled OIDC provider to exercise the real callback path. Check that the release candidate's Compose health check remains healthy while waiting for setup.
- **Checks.** Run the solution tests, validate Compose with example configuration, and record observed HTTP responses and browser outcomes for both scenarios. Verify that seed links, aliases, tags, and tracking records survive and that disabled links, fallback redirects, and rate limits retain their behavior after setup.
- **Acceptance.** Both deployment paths and the operator instructions work in isolation. The final tracker records test results, the commit, and any unverified live-environment behavior. Production release remains a separate decision.
