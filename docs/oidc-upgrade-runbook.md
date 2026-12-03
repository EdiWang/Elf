# Elf OIDC upgrade and rollback

Use this runbook for SQL Server or PostgreSQL. Elf runs as one application instance and serves Admin under `/admin`. Local Admin sign-in is available independently of the optional OIDC binding.

## Prepare

1. Pin the current image by registry digest or commit tag. Record the candidate image identifier and save the current application settings, deployment files, and reverse proxy configuration in the deployment's secret store. Retain the old image, any mounted files, and the old Data Protection key storage if the deployment uses it.
2. Rehearse on a restored copy of the database and a separate HTTPS hostname. Keep only one Elf instance connected to that copy at a time.
3. Determine whether `ElfConfiguration` contains the `LocalAccount` record. The record contains credentials and should stay out of the rehearsal notes.
   - If the account exists, verify its password and applicable TOTP. For a deployment that used OpenID Connect or External, use the restored copy with the old image in Local mode to verify the credentials before cutover.
   - If the account is absent, prepare a temporary bootstrap username and strong password. Use `ELF_ADMIN_USERNAME` and `ELF_ADMIN_PASSWORD` with the supplied Compose file, or `Authentication__Local__BootstrapUsername` and `Authentication__Local__BootstrapPassword` for a standalone deployment.
   - If the existing credentials are unavailable, resolve account access with the administrator before cutover. See [TOTP recovery](../README.md#totp-recovery) for authenticator recovery.
4. Choose a maintenance window and a rollback owner. The backup taken after writes have stopped is the rollback point. Agree how to handle any changes made after the upgrade before restoring that backup.

## Back up and upgrade

1. Stop the Elf application and leave its database available. With Compose, use `docker compose stop elf`.
2. Take a native backup and verify that you can restore it to a separate empty database. Use a client and credentials appropriate for the target server.
   - PostgreSQL supports a custom-format backup with `pg_dump --format=custom --file=elf-before-oidc.dump --dbname=elf`. Review the archive with `pg_restore --list elf-before-oidc.dump` and test it with `pg_restore --exit-on-error --dbname=elf_restore_check elf-before-oidc.dump`. Create the restore database before running `pg_restore`. [PostgreSQL backup](https://www.postgresql.org/docs/18/app-pgdump.html) and [restore documentation](https://www.postgresql.org/docs/18/app-pgrestore.html)
   - SQL Server supports a native full backup with `BACKUP DATABASE [Elf] TO DISK = N'<server backup path>' WITH COPY_ONLY, CHECKSUM`. Check the backup with `RESTORE VERIFYONLY FROM DISK = N'<server backup path>' WITH CHECKSUM`. Restore to a separate database to exercise recovery. Use `RESTORE FILELISTONLY` and `WITH MOVE` when the restored files need separate paths. [SQL Server backup and restore documentation](https://learn.microsoft.com/en-us/sql/relational-databases/backup-restore/back-up-and-restore-of-sql-server-databases)
3. Apply the script from the candidate release against the existing Elf database while Elf is stopped. Use [the PostgreSQL script](upgrade-oidc-storage.postgresql.sql) with `psql -v ON_ERROR_STOP=1`, or [the SQL Server script](upgrade-oidc-storage.sql) with `sqlcmd -b`. These scripts can be run again if necessary. For a fresh installation, create an empty database and let Elf initialize its schema on startup.
4. Remove the legacy `Authentication:Provider` and `Authentication:OpenIdConnect` settings and their environment variable equivalents. Remove `ELF_AUTH_PROVIDER` and `ELF_OIDC_*` from Compose inputs. Existing local credentials are preserved. Configure the OIDC provider and bind its identity manually after local sign-in succeeds.
5. Start the pinned candidate image. With the supplied Compose file, set `ELF_IMAGE` to the candidate reference and use `docker compose pull elf` followed by `docker compose up -d --no-deps elf`. Check `/health` and the startup log. The candidate stops at startup if an existing database still needs the OIDC storage upgrade.

## Verify behind HTTPS

1. Keep the application port accessible only to your reverse proxy. Preserve the original host and the `/admin` path. Have the proxy supply the forwarded scheme and client address. Enable `ForwardedHeaders__Enabled` and configure `ForwardedHeaders__KnownProxies__0` with the proxy address as seen by Elf. Add an indexed entry for each trusted proxy in the path when applicable. [ASP.NET Core forwarded headers documentation](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-10.0)
2. Sign in at `/admin/auth/signin` and complete password and applicable TOTP verification. Complete TOTP setup if bootstrapping a new account. Remove the temporary bootstrap password and replace the container once the account works. Verify local sign-in again. Existing sessions from the former authentication scheme require a fresh sign-in.
3. Verify that Admin pages and APIs require authentication. Test links, tags, and reports. For report API requests, use UTC timestamps with a `Z` suffix as the Admin page does. Check a token and an alias for a successful, uncached redirect. Check disabled and missing links, the configured fallback, cache invalidation after editing, rate limiting, and tracking when enabled.
4. In **Account → Manage third-party sign-in**, copy the callback URL and register it at the provider. Verify that the authorization request's `redirect_uri` is exactly the public HTTPS origin followed by `/admin/signin-oidc`, including the port if it is part of the public origin.
5. Save the provider settings, continue to **Bind account**, complete local verification, authenticate at the provider, and confirm the displayed identity. Sign out of Elf and start third-party sign-in. Check that the provider requires reauthentication and that successful sign-in reaches the same Elf administrator. Verify local sign-in is available as a fallback. Keep real provider credentials and external identity values out of the rehearsal evidence.

## Restore and roll back

1. Stop the candidate and keep its database separately available for diagnosis or recovery. Restore the pre-upgrade backup to a separate database using the provider's native tool.
2. Point the pinned old image and the saved configuration at the restored database. Restore the prior proxy routing and authentication configuration where applicable. Keep the old image connected only to the restored database.
3. Verify health, the original Admin sign-in mode, a representative public redirect, and existing data before returning traffic.
4. For backups after the upgrade, retain the `DataProtectionKeys` and `OidcProvider` tables with the account and application data. The key ring is needed to recover the protected client secret and validate existing cookies. Encrypt backups at rest and restrict access to them. If the matching keys are unavailable, sign in locally and save the provider's client secret again.
