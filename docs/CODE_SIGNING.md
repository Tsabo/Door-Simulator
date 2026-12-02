# Code Signing

Windows releases are signed with the same Certum code signing certificate as ClipMate (Jeremy Brown, issued by Certum Code Signing 2021 CA). The private key lives in Certum's cloud, so it is reached through **SimplySign Desktop**. Once SimplySign Desktop is logged in, the certificate appears in the Windows certificate store and `signtool` can select it by thumbprint.

## What gets signed

Only the Windows package (`doorsim-<version>-win-x64.zip`) is signed. When `scripts/package.sh win-x64 ...` runs with `CERTUM_KEY_ID` set, it calls `scripts/windows/sign.ps1` on the staged package folder before zipping it. That script signs:

1. Every `DoorSim*` exe and dll, such as `DoorSim.exe`.
2. Any other exe or dll that has no valid signature. Third-party files that are already signed, such as the .NET runtime, keep their own signature.
3. The service scripts `install-service.ps1` and `uninstall-service.ps1`, so they run under `AllSigned` or `RemoteSigned` execution policies without unblocking.

It then fails the build if `DoorSim.exe` is not validly signed.

Every signature uses SHA-256 and an RFC 3161 timestamp from `http://time.certum.pl`, so it stays valid after the certificate expires.

Signing only runs when the `CERTUM_KEY_ID` environment variable holds the certificate's SHA1 thumbprint. Without it the package is unsigned exactly as before. The Linux, macOS and Docker builds are not affected.

## Signing locally

1. Install [SimplySign Desktop](https://www.certum.eu/en/simplysign-desktop/) and log in with the code from the SimplySign mobile app.
2. From Git Bash, run the packaging script with the thumbprint set:

```bash
CERTUM_KEY_ID=372659B4402149D52D013F4F3B1403A61534C17A scripts/package.sh win-x64 0.0.0-signtest
```

To sign an existing folder directly from PowerShell:

```powershell
$env:CERTUM_KEY_ID = '372659B4402149D52D013F4F3B1403A61534C17A'
.\scripts\windows\sign.ps1 -Path dist\stage\doorsim-0.0.0-signtest-win-x64
```

`signtool.exe` comes from the Windows 10/11 SDK. The script uses the newest x64 copy under `C:\Program Files (x86)\Windows Kits\10\bin`.

## Signing in GitHub Actions

In `release.yml`, the `package-windows` job runs on `windows-latest` in the `signing` environment. It runs `dismine/windows-app-signing-setup-action`, which installs SimplySign Desktop, logs in with a TOTP generated from the token's seed and checks that the certificate is in the store. Then `package.sh` signs as above. The setup steps are skipped when `CERTUM_KEY_ID` is empty, so releases stay unsigned until the secrets exist.

Manual (`workflow_dispatch`) dry runs don't use the `signing` environment, so they build an unsigned package without waiting for approval.

### One-time setup

The secrets are the same values ClipMate uses. GitHub doesn't share environment secrets between repositories, so add them again here.

1. **Find the TOTP seed.** Use the `otpauth://totp/...?secret=...` URI you saved when setting up ClipMate. If you no longer have it, follow step 1 of ClipMate's `build/CODE_SIGNING.md` to make a new activation, and use the new URI in both repositories.
2. **Create the `signing` environment** under this repository's *Settings → Environments* and add these **environment secrets**:

   | Secret | Value |
   |--------|-------|
   | `CERTUM_USERNAME` | SimplySign login e-mail |
   | `CERTUM_OTP_URI` | The `otpauth://` URI from step 1 |
   | `CERTUM_KEY_ID` | `372659B4402149D52D013F4F3B1403A61534C17A` (certificate SHA1 thumbprint) |

   To make a job wait for your approval before it can read these secrets, add yourself as a required reviewer on the environment, and limit deployment branches/tags to `v*` tags.

### Testing it

Push a pre-release tag such as `v0.1.0-signtest`. Check the "Set up Certum SimplySign" and "Package" step logs of the `package-windows` job, then download the zip and look at `DoorSim.exe` under *Properties → Digital Signatures*, or run:

```powershell
signtool verify /pa /v DoorSim.exe
```

## Renewing the certificate

The current certificate is valid until **1 February 2028**. After renewing:

1. Read the new certificate's SHA1 thumbprint, for example from the `.cer` file's *Details* tab or with `certutil -dump <file>.cer`.
2. Update `CERTUM_KEY_ID` in the `signing` environment and in this document.
3. If Certum issues a new token, update `CERTUM_OTP_URI`.

To update SimplySign Desktop in CI, change `SIMPLYSIGN_URL` in `release.yml`. The download is cached by that URL.
