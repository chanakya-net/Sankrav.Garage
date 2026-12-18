# Garage dev boundaries

The public web application terminates the phone and browser routes. Its Node server forwards API requests and public document, approval and health routes to internal HTTPS ingress. One API replica runs the background workers. Startup and liveness check the process, readiness opens a PostgreSQL connection, and the deployment check validates the JSON returned through the public proxy. The network trust list is bounded to private proxies and two hops.

The bootstrap root looks up the shared resource group and storage account by ARM ID without retrieving storage keys. It owns two private containers and three GitHub identities. The dev root reads the shared PostgreSQL server and Container Apps environment. Only Retail manages their lifetime and firewall. Garage checks the egress of both apps and the migration job. It fails closed when the firewall does not cover an advertised IP.

| Identity | Authority |
| --- | --- |
| Plan | Group Reader and Garage dev state Blob Data Reader. Same-repository PRs and main only |
| Infrastructure | Reviewed `dev-infra` jobs. Group Contributor, RBAC Administrator and Garage dev state Blob Data Contributor |
| Deployment | Reviewed `dev` jobs. Custom role scoped to Garage API, web and migration job, without secret listing or deletion |
| Migrator | Owns the public schema inside `sankrav_garage_dev` and applies migrations and grants |
| Runtime | Restricted DML with forced row security, private container blob operations, account delegation, Garage vault secret reads and four named Retail SMTP secrets |

The group-wide infrastructure grants are privileged across the shared group, including the ability to change role assignments. Separate state and scoped data roles prevent accidental ownership collisions. They do not isolate the estate from a compromised infrastructure approver. Protect workflow edits, environment rules and operator access. App update permission also implies the ability to execute code under the app identity.

The public PR comment contains resource types, labels and actions only. The reviewed apply re-plans without provider refresh, compares a digest of sorted managed changes, rejects deletes and checks live settings before applying the new saved plan. This avoids privileged secret-list operations from the plan identity. Periodic operator refresh is still necessary to detect unrelated drift. The Garage-only image lookup preserves ready revisions. For a future custom domain, verify DNS and managed TLS manually, import the existing binding into `azurerm_container_app_custom_domain.garage[0]` and refresh state before setting the hostname variable.

No database passwords, vault values or Firebase JSON are inputs to OpenTofu. Both Npgsql paths renew Entra tokens with the selected managed identity and verify the server certificate. Bootstrap rejects conflicting Entra mappings and cross-database access. The migration reconciles grants in a transaction and checks the frozen table policies, history permissions and tenant isolation. Review the catalog checks when changing the tenant policy manifest.
