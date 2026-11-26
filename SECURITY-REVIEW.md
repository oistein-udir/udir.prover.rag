# Deployment security review

Reviewed: 2026-11-26. Repository revision: `22bf3fe`.

## Scope and status

This report covers `infra/Provision-Azure.ps1`, with application startup code,
the previous authenticated implementation, and `infra/README.md` consulted for
deployment context. It records the review findings only; no vulnerabilities
have been remediated by this document.

The review was read-only. No Azure resources were deployed or inspected, and
the provisioning script was not executed. The findings describe the checked-in
configuration, not a verified live deployment.

## Findings

| # | Severity | File | Lines | Vulnerability | Confidence |
|---|----------|------|-------|---------------|------------|
| 1 | 🟠 HIGH | `infra/Provision-Azure.ps1` | 42-51, 804-805 | Storage and Log Analytics credentials are printed to terminal/CI logs. | 10/10 |
| 2 | 🟠 HIGH | `infra/Provision-Azure.ps1` | 599-603, 655 | Public, unauthenticated Qdrant permits database access and modification; the VM allows all inbound ports. | 10/10 |
| 3 | 🟡 MEDIUM | `infra/Provision-Azure.ps1` | 480, 494-497, 665, 730 | HTTP is deliberately preferred, exposing frontend code and application/data traffic to interception or modification. | 9/10 |

### 1. Credentials exposed in deployment output

`Invoke-Az` logs command arguments and returned output without redaction. This
includes commands that retrieve credentials and commands that pass storage or
workspace keys as arguments. The final summary explicitly prints both keys.

Anyone with access to captured terminal output, transcripts, or CI logs can
obtain these credentials. The storage account key permits reading and modifying
documents, model files, and frontend assets in that account. The Log Analytics
shared key permits forged log ingestion; it is not a log-query credential.

Recommended remediation: redact sensitive arguments, including command text in
exceptions; suppress secret-bearing command output; and remove explicit key
printing. Rotate any credentials already exposed, or delete the disposable
resources when the demo ends. This report contains no credential values.

### 2. Public, unauthenticated database and unrestricted VM ingress

The script assigns Qdrant a public IP, configures an allow-all inbound NSG rule,
and publishes port 6333 without a Qdrant API key. An internet client can read,
modify, or delete the vector database, including indexed document contents, and
poison retrieval results. Opening every inbound port also exposes any other
listening services; SSH still requires its configured credentials.

Recommended remediation: keep Qdrant private and restrict network access to
application callers. Allow only necessary ports and management sources. If
public database access is unavoidable, require authentication and TLS rather
than exposing the raw unauthenticated endpoint.

### 3. Plain HTTP deliberately preferred

The storage account has secure transfer disabled and a configured minimum TLS
version of 1.0. The frontend endpoint is rewritten to HTTP, Container Apps permit
insecure ingress, and backend URLs use HTTP.

An attacker on the network path can intercept or modify chat/document traffic,
or replace the HTTP-served frontend JavaScript. This requires traffic to follow
the configured HTTP endpoints.

Recommended remediation: retain HTTPS enforcement and HTTPS frontend/API URLs,
use TLS 1.2 or newer for storage, and keep service-to-service traffic private and
encrypted. Removing demo sign-in does not require disabling transport security.

## Demo authentication coverage

The script disables Container Apps Easy Auth, removes ingress IP restrictions,
ignores client certificates, and configures wildcard CORS without credentials
at lines 234-276. These settings are applied to Ollama, the API, and ingestion.
Ingestion and Ollama are publicly accessible too, allowing untrusted callers to
submit work and consume demo capacity. Anonymous ACR image pulls are enabled.

Removing application sign-in is distinct from eliminating vulnerabilities.
Azure management authentication/RBAC, authenticated image pushes/builds, SSH
keys, Azure Files storage credentials, and platform encryption remain necessary
and should not be removed for a demo. `infra/main.bicep` is an inactive legacy
template and is not invoked by this provisioning script.

## Migration and deployment caveats

At lines 732-753, the script removes authentication environment variables while
preserving an existing API image. An older image can still enforce JWT
authentication; removing its configuration does not remove authentication code.
Existing ingestion images are also preserved at lines 758-775. Rebuild and deploy
the current application images as described in `infra/README.md`; rerunning
provisioning alone does not guarantee an anonymous application deployment.

Old Microsoft Entra application registrations are not discovered or deleted by
the script and require manual cleanup if no longer needed. Initial application
images, Ollama model loading, and frontend publication are separate deployment
steps documented in `infra/README.md`.

## Recommended demo baseline

Keep anonymous application access if needed, but retain HTTPS, avoid printing
credentials, and keep database/model administration private. Use only disposable
demo data and dedicated resources, and tear down the deployment after use.
