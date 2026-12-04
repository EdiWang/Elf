# Elf Forwarder and Admin Consolidation Plan and Progress

> Batches 0–6 were completed. Last updated September 26, 2026.
>
> **Update this file in every batch commit.** Check off completed items and record tests, acceptance, the commit description, outstanding issues, and the next step. Keep a batch in progress until it passes acceptance. When resuming in a new session, read this file and root `AGENTS.md`, then check `git status` before continuing.

## Goals and confirmed decisions

- Consolidate public forwarding and administration into one ASP.NET Core 10 Web project named `Elf.App`, published as one image and run as one process. Preserve the existing business logic and database.
- Keep the public URLs `https://go.edi.wang/fw/{token}` and `https://go.edi.wang/aka/{akaName}` so existing links continue to work.
- Move Admin to `https://go.edi.wang/admin`. Put every Admin page, API, sign-in endpoint, OIDC callback, and static asset under `/admin`. Close the corresponding root paths.
- Retire `admin.go.edi.wang` after cutover. Prepare recovery of the previous entry point and service before switching. The approved cutover omitted a redirect and parallel service period.
- At the time of consolidation, retain Local, OpenIdConnect, and External authentication. External requires upstream protection for exact `/admin` and all descendants, with the application port inaccessible directly from outside. Leave `/fw/*` and `/aka/*` public.
- Execute in batches with tests, commits, and user acceptance. The user authorized the single production cutover, accepted the downtime risk, and authorized Batch 5 cleanup after Batch 4 verification.

## Repository state at completion

- The solution is `src/Elf.slnx`. `src/Elf.App/Elf.App.csproj` is the Web host and contains both public and Admin code. Shared projects are `Elf.Data`, `Elf.Shared`, and `Elf.TokenGenerator`.
- `/` and `/health` are health endpoints. Admin uses `/admin`. Public links retain `/fw/{token}` and `/aka/{akaName}`.
- Forwarding and Admin share `ElfDbContext`, EF Core, process-local `IMemoryCache`, and application settings. SQL Server and PostgreSQL are supported. Deploy one Elf application instance. The forwarder controller, handlers, background services, and schema initialization belong to `Elf.App`.
- `src/Elf.App/Controllers/ForwardController.cs` serves token and aka routes, `fixed-ip` rate limiting, destination validation, disabled links, fallback, caching, optional tracking, and uncached responses. Admin controllers use authorization policies and antiforgery.
- `/admin` is the path base for Admin pages, APIs, OIDC callbacks, and assets. At cutover, Admin used a configured base URL to generate public links.
- Local `compose.yaml` runs PostgreSQL and one Elf application container. Production connects the application to existing PostgreSQL. `.github/workflows/docker-elf.yml` publishes `ediwang/elf`.
- `src/Tests/Elf.App.Tests` covers host integration, Admin, and forwarding. The shared helper and token generator test projects remain separate.

## Progress summary

| Batch | Status | Test and acceptance evidence | Commit record |
| --- | --- | --- | --- |
| 0. Baseline | Complete | 204 passed, 0 failed, 0 skipped. Read-only verification of public entry points, image, and Caddy routes. Backup owner was still due before cutover. | Batch 0 baseline |
| 1. Move Admin under `/admin` | Complete | 100 host tests and 217 full-suite tests passed. Browser regression passed with disposable LocalDB. | Batch 1 Admin path migration |
| 2. Consolidate the host | Complete | 100 Admin host tests and 217 full-suite tests passed. Verified public and protected routes and root health in one host. | Batch 2 Forwarder integration |
| 3. Regression and security | Complete | 230 passed, 0 failed, 0 skipped. Verified SQL Server and PostgreSQL startup and I/O, browser CRUD, cache, asynchronous tracking, and cleanup. | Batch 3 regression and security. External proxy acceptance was a cutover gate. |
| 4. Prepare and cut over | Complete | User manually accepted OIDC sign-in and sign-out. Production switched to the single application container and entry point. Rollback materials were removed on September 26 at the user's request. | Production cutover record |
| 5. Remove the old API host | Complete | 230 tests passed. Single-image build passed. Disposable PostgreSQL verified new-schema initialization and forwarding after restart with an existing database. | Batch 5 cleanup and progress |
| 6. Unify project structure and naming | Complete | 232 passed, 0 failed, 0 skipped. The sole `Elf.App` image built successfully. | Batch 6 project consolidation |

## Batch 0 – Establish the baseline

- [x] Verify `git status`, the branch, deployment, and existing production settings. Preserve user work.
- [x] Run `dotnet test src/Elf.slnx` and record results and environment limits.
- [x] Record baseline behavior for health, public token and aka routes, Admin sign-in, link changes, tags, reporting, and cache invalidation. Identify actual validation environments for Local, OIDC, and External.
- [x] Record rollback images, proxy settings, and database backup and restore responsibility. Verify image digests and Caddy routes and track the open ownership issue before cutover.

**Acceptance gate.** Baseline and known failures are reproducible. Earlier issues remain identifiable. Update this file before Batch 1.

### Batch 0 record, September 24, 2026

- Initial branch `master` was clean at `7c2f1abe`. Local Compose used PostgreSQL, `ediwang/elf:latest`, and `ediwang/elf-admin:latest`. The two GitHub Actions workflows published the API and Admin `latest` images on pushes to `master`.
- `dotnet test src/Elf.slnx` passed 204 tests across four assemblies, with 0 failures or skips, in approximately 2.8 seconds.
- Read-only probes disabled redirect following and used no login or writes. `GET https://go.edi.wang/` returned 200. `/fw/baseline-invalid` and `/aka/baseline-invalid` returned 400. `GET https://admin.go.edi.wang/` returned 302 to `login.microsoftonline.com`. The probes established entry-point and invalid-input behavior.
- The public forwarder already handled throttling, validation, self-reference rejection, uncached responses, and optional tracking. Admin supported link CRUD and enablement, search and paging, tag queries and management, and reporting. Edits, enablement changes, and deletions cleared the token cache. Tests covered enablement invalidation, Local anonymous access and sign-in, External host authorization and antiforgery, and OIDC scheme and policy registration. Compose used Local. External had automated coverage. Production probes showed a Microsoft login challenge and used no credentials, leaving valid links, Admin writes, tags, reports, and cache behavior for non-production verification.
- The production DNS target was Azure VM `rg-ediwangapps-eastasia/spirit`. Caddy listened on 80 and 443. `/etc/caddy/Caddyfile` sent `go.edi.wang` to `127.0.0.1:8002` and `admin.go.edi.wang` to `127.0.0.1:8003`. The runtime images were `ediwang/elf:latest` at `sha256:66f342bd3df9c7aa6c2270b2bc1ce54fa983216b45caea2cfbe12bde99e21991` and `ediwang/elf-admin:latest` at `sha256:ebbd5abb3955b3f960552cf8be0baa739eb503f169ca06af883cc8c31ceada40`. PostgreSQL used `postgres:18` at `sha256:86c951e05bf56c93d95d397747fb8820ac76cc3bedb78f43abd83eedbe3666ae`, port `5432`, and host data directory `/data/pgdata`. The backup and restore owner, latest restorable backup, and restore procedure remained cutover prerequisites.
- Baseline checks passed. The backup responsibility gap was tracked for deployment and did not block source batches.

## Batch 1 – Move Admin under `/admin`

- [x] Keep the API host running separately while moving Admin pages, APIs, auth routes, OIDC callbacks, assets, and JavaScript API requests under `/admin`. Handle both `/admin` and `/admin/`.
- [x] Update Cookie sign-in and access-denied redirects and OIDC redirect URLs. Verify `/admin/signin-oidc` and `/admin/signout-callback-oidc`. Treat the previous hostname's cookies independently.
- [x] Close root Admin routes and callbacks. In External mode, protect the entire Admin prefix.
- [x] Extend tests and verify sign-in, TOTP, navigation, link and tag management, reports, assets, and accessibility in the browser.
- [x] Run the full suite and commit the batch and progress.

**Deployment prerequisite.** Register the two new callbacks with the provider in Batch 4 before switching production sign-in.

**Acceptance gate.** Standalone Admin works under `/admin`. Root management routes are closed. The existing standalone API keeps working.

### Batch 1 record, September 24, 2026

- Admin used the `/admin` path base. Root health stayed at `/health`. Unprefixed Admin pages, APIs, callbacks, and assets returned 404. Razor resources, module imports, APIs, account redirects, and report popups used the Admin base URL. README documented the local entry and public callbacks.
- Local sign-in, initial TOTP enrollment, and logout passed with disposable SQL Server LocalDB. Host tests checked the Admin cookie redirects and both OIDC callback paths. Provider registration was scheduled for Batch 4.
- Browser QA covered link and tag CRUD, Tags, Report and Account navigation, report charts, and a 200 response from the tracking API. CSS, Fluent UI, Alpine, Admin modules, and the favicon loaded under `/admin`. The accessibility tree included named navigation, main content, headers, and form labels. Temporary data and Playwright outputs were cleaned up.
- Corrected the Report toolbar URL to resolve to `/admin/Report`. Fixed a link-detail 500 caused by serializing an EF lazy-loading proxy after disposal by preloading tags and returning the edit model. Browser editing and deletion passed. Escaped the hyphen in the aka input pattern. The browser console showed no errors.
- `dotnet test src/Elf.Admin.Tests/Elf.Admin.Tests.csproj --no-restore` passed 100 tests. `dotnet test src/Elf.slnx` passed 217 tests with 0 failures or skips. Host tests covered root 404s, prefixed assets, and health. Accepted without changes to `Elf.Api`, production, the proxy, or the provider.

## Batch 2 – Consolidate the Web host

- [x] Load the forwarder controllers, LiteBus handlers, cache, tracking queue, and schema initialization in the Admin host. Keep the previous API project and image temporarily for comparison and rollback.
- [x] Share `ElfDbContext`, Redis or memory cache, feature flags, limiters, auth, antiforgery, forwarded headers, security headers, and compression. Verify middleware order and scope.
- [x] Keep `GET /fw/*`, `GET /aka/*`, and root health. Verify the base URL used by Admin when generating public links.
- [x] Add host tests for public forwarding, authorized management, and clean route registration. Run the suite and commit.

**Acceptance gate.** One process serves forwarding and Admin, and the previous deployment is still runnable before traffic cutover.

### Batch 2 record, September 24, 2026

- `Elf.Admin` discovered the Forwarder controllers and LiteBus handlers from the old API assembly. Both features shared Admin's database context, existing Redis or memory cache, background tracking, IP-location client, schema runner, and startup initializer. The standalone `Elf.Api` was available for rollback.
- Shared settings included fallback, feature flags, fixed-IP limits, one `IDistributedCache`, and one database context. The pipeline combined limits, auth, antiforgery, optional forwarded headers, security headers, HTTPS/HSTS, and compression. Root health short-circuited after path-base handling. `/health` stayed available.
- Host tests confirmed public token and aka routes, 400 for `/fw/not-a-token`, 401 or sign-in redirect for anonymous Admin API requests, 200 for root and `/health`, and `X-Frame-Options: DENY` on root health. The Admin page used `https://go.edi.wang` as its forwarder base. Old root Admin URLs returned 404. The test fixture replaced startup initialization. Real database checks were scheduled for Batch 3.
- The Admin project passed 100 tests and the full solution passed 217 with 0 failures or skips. Accepted. The batch changed source and tests without deploying or changing production entry points, Caddy, the provider, or traffic.

## Batch 3 – Regression and security verification

- [x] Verify token and aka constraints, missing and disabled links, fallback, `InvalidFormat`, `InvalidLocal`, `InvalidSelfReference`, uncached redirects, IPv6 `/64` limits, and tracking.
- [x] Verify cache invalidation and asynchronous tracking and cleanup. At this stage the test matrix covered both single-instance memory and the then-supported Redis configuration.
- [x] Reject Admin attempts to create self-referential `go.edi.wang/fw/*` and `/aka/*` targets.
- [x] Test Local, OIDC, and External app-side policies, anonymous Admin API behavior, antiforgery, rate limits, and retired root paths. Schedule live OIDC for the new callbacks in Batch 4.
- [x] Check External proxy coverage and loopback binding through local Caddy and Batch 4 entry-point testing.
- [x] Run the suite, check real SQL Server LocalDB and PostgreSQL startup and I/O, and exercise Admin CRUD, enablement, and cache in the browser. Fix regressions and commit.

**Acceptance gate.** Source and local checks pass. Proxy coverage and application port isolation are cutover gates to verify before production switches.

### Batch 3 record, September 24, 2026

- Host coverage included token and aka handling, fallback, all destination validation outcomes, `no-store`, self-reference rejection, and IPv6 rate limits. Tests checked queue and response-header behavior for enabled tracking and an empty queue when disabled.
- Controller tests covered edit, enablement, and delete cache invalidation. Local reads used the new target immediately after edits and fell back after disablement or deletion. A PostgreSQL and Redis test with two hosts confirmed that editing on one invalidated the key read by the other. Both databases received asynchronous tracking writes. SQL Server cleanup removed test rows beyond the 365-day retention threshold.
- LocalDB created all five required tables and handled real `/fw` and `/aka` requests. PostgreSQL passed empty and existing database startups. Playwright passed link create, edit, disable, and delete and verified the corresponding redirects. Temporary database, container, browser, and harness materials were cleaned up.
- Kestrel previously returned `Server: Kestrel`. After disabling it in the host, live test responses kept `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`, and uncached behavior.
- `dotnet test src/Elf.slnx` passed 230 tests with 0 failures or skips, including app-side Local, OIDC, and External auth, anonymous and antiforgery rejection, throttling, and root 404s. Production proxy isolation, live provider registration, and database backup and restore responsibilities still required Batch 4 checks. Production traffic and the proxy were untouched in this batch.

## Batch 4 – Prepare deployment and switch production

- [x] Prepare one image, Compose service, CI path, and README. Document the then-supported authentication modes, `/admin` proxy rules, and Redis requirements for the then-supported multi-instance configuration.
- [x] Check local empty and existing databases, local sign-in, and Caddy. With production authorization, check the live hostname, HTTPS, forwarding, database connection, and the new OIDC callback URL.
- [x] Run the single Elf container on `go.edi.wang` with the port bound to loopback. Retire the old Admin container and Caddy entry.
- [x] Verify health, forwarding, challenge, and callback after the switch. Save the database backup and previous images, Compose, and Caddy configuration for rollback.
- [x] The user confirmed interactive OIDC sign-in and sign-out on September 26 and accepted the batch. Record cutover and rollback evidence.

### Batch 4 record, September 25, 2026

- The single image used `Elf.Admin/Dockerfile`. Compose ran the application and PostgreSQL and exposed the application port on `127.0.0.1`. CI tested pull requests and pushes, built and pushed `latest` and commit tags on pushes or manual invocation, and left deployment separate. Retiring the old Admin workflow was scheduled for Batch 5.
- The environment example covered database, ports, all three authentication modes, forwarding, feature switches, and Redis. The README documented callbacks, Caddy protection for exact `/admin` and descendants, loopback binding, caching, and rollback. The rollback Compose pinned both previous image digests and kept the `elf-postgres-data` volume.
- Built local `elf:batch4-check` at `sha256:0c8c6da7bd7d1d957a5804d9bfde999ff946fd78b8e42ee18c8a1064a8f9237d` and kept it local. Standalone `dotnet publish src/Elf.Api/Elf.Api.csproj -c Release` kept API appsettings. The combined output excluded the duplicate settings. Full tests passed 230 with 0 failures or skips. Main and rollback Compose files parsed.
- An isolated new PostgreSQL schema initialized and passed health. Application recreation with a seeded link returned 302 and `no-store` for `/fw/b4a10001` and `/aka/b4check`. `/health` returned 200. Local mode redirected to the sign-in page, which returned 200. With External and Caddy, anonymous `/admin`, `/admin/`, `/admin/api/tag/list`, `/Admin`, and `/ADMIN` returned 401. Test credentials accessed Admin and its API. Public forwarding worked. Host binding was `127.0.0.1`. Production network isolation and HTTPS required their own evidence.
- The user explicitly authorized the single production cutover and its downtime risk. Deployed `ediwang/elf:1be3ed50c8d897c530715ace24dc61670b3a0e49` at image ID `sha256:e94a62d295fed7547d3e4b3b200535ab5148ae185ab93e413af340db6124e542`. The `elf` container used `127.0.0.1:8002`, `shared-db-net`, and existing PostgreSQL. The former `elf-admin` and `elf-forwarder` containers were disabled. [Successful GitHub Actions run](https://github.com/EdiWang/Elf/actions/runs/36108545057)
- Caddy forwarded `go.edi.wang` to `127.0.0.1:8002` and removed `admin.go.edi.wang`. Public health returned 200, an invalid token returned 400, and Admin sign-in returned 302 with `redirect_uri=https://go.edi.wang/admin/signin-oidc`. Registered the new sign-in and sign-out callbacks, rotated the database password and OIDC client secret, and revoked the former client secret. The replacement secret was expected to expire on September 25, 2027. Secret values stayed out of the repository.
- The database export passed `pg_restore --list`. The pinned rollback Compose and former Caddy configuration were available at cutover. A restore was not rehearsed. On September 26 the user requested removal of these Elf production backup and rollback artifacts, and they were removed.
- The user confirmed verification and push on September 25, then interactive OIDC sign-in and sign-out on September 26 and closed Batch 4. Production error rate, latency, tracking, cache invalidation after Admin writes, and restore rehearsal remained unverified. The deployment artifacts were committed earlier. This record captured the actual switch and rollback state.

**Acceptance gate.** The new image works at the live entry point, existing links continue to work, the former Admin entry is retired as agreed, and rollback is executable at cutover. Wait for the user's production decision.

## Batch 5 – Remove the standalone API host

- [x] Begin cleanup after the user's Batch 4 verification. At this stage retain the pinned rollback Compose, backup, and former Caddy config.
- [x] Remove the independent API Web host and obsolete Docker, CI, and documentation. Keep the Forwarder implementation as an `Elf.Api` library and keep its tests.
- [x] Run tests, build the sole image, check new and existing PostgreSQL schemas and both public routes, and verify the solution and docs. Commit the work.

**Acceptance gate.** One Web project and one image publishing path remain, functional and deployment checks pass, and the user confirms the migration.

### Batch 5 record, September 25, 2026

- Converted `Elf.Api` to a library with the existing controllers, LiteBus handlers, services, schema runner, and tests. Removed its standalone `Program.cs`, launch settings, Dockerfile, and `.dockerignore`, the old `docker-admin.yml`, and the `ElfAdminHost` conditional build. `Elf.Admin` was the sole Web host.
- Kept `.github/workflows/docker-elf.yml` and `Elf.Admin/Dockerfile`, and updated the solution, README, and `AGENTS.md`. The pinned production rollback materials were still retained at that stage.
- `dotnet test src/Elf.slnx` passed 230 tests with 0 failures or skips. `docker build -f src/Elf.Admin/Dockerfile -t elf:batch5-check src` passed. In disposable PostgreSQL, the image initialized five tables, returned 200 from health, and returned 302 from token and aka after a restart with existing data. Cleaned up the temporary containers and network. Production was not involved.
- Acceptance used the user's Batch 4 sign-off and verified that only `Elf.Admin` used the Web SDK and that the sole publishing path built. The batch commit recorded cleanup and progress. Database restoration remained unrehearsed.

## Batch 6 – Unify project structure and naming

- [x] Move Admin and forwarding code, settings, and assets to `src/Elf.App/Elf.App.csproj`. Remove the old project boundary and adopt the `Elf.App` namespace.
- [x] Combine tests in `Elf.App.Tests`. Update the solution, Docker entry point, resources, and documentation. Remove duplicate handler and controller assembly registrations.
- [x] Run the suite, build the image, verify routes and publish output, and commit.

**Acceptance gate.** One Web project named `Elf.App` remains. The source, namespace, and tests use the unified structure, with one published image.

### Batch 6 record, September 26, 2026

- `src/Elf.App` now contained both features, schema assets, settings, and static resources. The assembly and namespace were unified and old project paths removed. The previous names remain in the historical records.
- Admin and forwarding tests moved to `src/Tests/Elf.App.Tests`. Shared and token generator suites remained separate. `dotnet test src/Elf.slnx` passed 232 tests with 0 failures or skips and no duplicate using warnings.
- `src/Dockerfile`, the solution, and the only Docker workflow used `Elf.App/Elf.App.csproj`. The image starts `Elf.App.dll`. `docker build -f src/Dockerfile -t elf:app-unified-check src` passed. Host tests covered both route groups.
- Accepted one Web host, shared database and cache, and a single image. The live release is recorded below. Ignored legacy `bin/obj` output was outside source and commits. The consolidation and tracker update were committed.

## September 26, 2026 – Production deployment and rollback cleanup

- Deployed `ediwang/elf:dd3bd12f44ca705590ef9e36bd7e888a37a611a1` at digest `sha256:5c02c5edb9dce1234f947219c16ba1e284aebe31e2bec32cf87d5b8a908c893b`. The `elf` container returned 200 from `/health`, 400 for an invalid token, 404 for an invalid aka, and 302 from Admin sign-in with callback `/admin/signin-oidc`. Only the Elf application container was recreated. PostgreSQL and its volume were left in place.
- At the user's request, removed Elf production backups, former and predeployment Compose copies, the former Caddy config copy, and unused old Elf images. Kept the live image, production Compose, database volume, and other apps.
- Removed `compose.rollback.yaml` and old local Visual Studio document-layout backup files and removed the README references to the deleted rollback configuration. The repository and Elf production directory retained no backup or rollback files.

## Post-batch fix

- September 25, 2026. Public forwarding's production exception handler was changed to return an uncached HTTP 500 without exception details for routes such as `/fw/*` and `/aka/*`. Admin retained its error page. Host tests simulated a cache failure in the forwarder and a query failure in Admin. The source fix was complete and still required verification after a production release.

## Progress update format

Update the summary and the batch checklist when work starts or completes, then append a record.

| Date | Batch | Status | Test and acceptance evidence | Commit record | Follow-up |
| --- | --- | --- | --- | --- | --- |
| 2026-09-24 | Plan | Created, all batches pending | Tests pending | Add this plan | Wait for authorization and track each batch |
| 2026-09-24 | 0 | Complete | 204 passed. Read-only live probes and verification of Azure VM, Caddy, image digests, and PostgreSQL data path. | Baseline and previous-image identifiers | Verify database backup and restore ownership and procedure before cutover |
| 2026-09-24 | 1 | Complete | 100 host and 217 full tests passed. LocalDB browser checks covered login, TOTP, CRUD, tags, navigation, reports, and assets. Root Admin URLs returned 404. | Admin path migration and browser regression fixes | Register new callbacks and confirm backup and restore responsibility in Batch 4 |
| 2026-09-24 | 2 | Complete | 217 passed. Verified shared-host routes, authorization, health, and security headers. | Add Forwarder to Admin host | Verify real initialization and I/O and run security regression in Batch 3 |
| 2026-09-24 | 3 | Complete | 230 passed. Verified SQL Server, PostgreSQL, cache invalidation, tracking and cleanup, self-reference rejection, and Admin browser CRUD. | Regression and header fix | Check External proxy and port isolation, callback registration, and backup arrangements before cutover |
| 2026-09-25 | 4 | Complete | Image build passed. Single production container, public entry point, OIDC callback, and retired Admin host verified. User confirmed verification and push. | Production cutover and rollback | Retain rollback materials at that stage. Restore rehearsal remained open. |
| 2026-09-25 | 5 | Complete | 230 passed. One image built. Verified fresh and existing PostgreSQL and public forwarding. | Remove the standalone Web host and obsolete publishing configuration | Database restore rehearsal remained open. Rollback materials were still retained. |
| 2026-09-26 | 4 | Complete | User manually verified OIDC sign-in and sign-out and closed the batch. | Update Batch 4 acceptance | Production error rate, latency, tracking, cache invalidation after Admin writes, and restore rehearsal remained open |
| 2026-09-26 | 6 | Complete | 232 passed. Sole `Elf.App` image built and host routes passed. | Consolidate projects, namespaces, tests, and publication | Production deployment was tracked separately. Restore rehearsal remained open. |

Use Pending, In progress, Complete, or Blocked. Record undecided product and deployment choices for user confirmation and include a recommendation. Obtain authorization before modifying production or removing rollback materials.
