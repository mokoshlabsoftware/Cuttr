# License acceptance and installer requirements

This document defines the acceptance behavior that every distributable Cuttr
installer must preserve. It supplements the broader
[commercial release checklist](sam3-commercial-release.md).

## Implemented in the application

Cuttr now includes these controls:

1. The official SAM License is stored at `licenses/SAM_LICENSE.txt`.
2. The project file copies that license and `THIRD_PARTY_NOTICES.md` into build
   and publish outputs.
3. Before the normal application window opens, Cuttr displays the complete SAM
   License and requires the user to select **I have read and agree to the Meta
   SAM License**.
4. **Accept and continue** remains disabled until that checkbox is selected.
   Declining or closing the window exits Cuttr before any model use.
5. Acceptance is saved in
   `%LOCALAPPDATA%\Cuttr\license-acceptance.json` with the license identifier,
   exact file SHA-256, acceptance time in UTC, and application version.
6. A changed license file has a different SHA-256 and forces acceptance again.
7. The full license remains available from **Help → About & licenses…**, together
   with its SHA-256 and an option to open the installed text file.

Automated test runs skip the interactive prompt so unattended repository tests
do not hang. Production launches do not skip it.

## Mandatory behavior for a future installer

There is no MSI, WiX, Inno Setup, MSIX, or other installer project in this
repository yet. When one is added, its license page must:

- load the exact packaged `licenses/SAM_LICENSE.txt`, not a manually shortened
  summary;
- appear before file installation begins;
- require an affirmative **I accept** selection;
- keep **Install/Next** disabled until acceptance;
- cancel installation without installing SAM Materials when acceptance is
  declined;
- install the license alongside the SAM files and install
  `THIRD_PARTY_NOTICES.md` in an obvious location;
- never preselect the acceptance option;
- record the accepted license identifier and SHA-256 in the installer log or
  installation metadata; and
- leave the application's first-run check enabled as a second control unless
  the installer securely writes the exact same per-user acceptance record.

For per-machine installations, installer acceptance by an administrator does
not necessarily prove that each application user accepted the terms. Keeping
the per-user first-run check avoids that ambiguity.

## Packaging verification

Run these checks against the final signed installer and a clean installation:

- [ ] Setup cannot continue without affirmative acceptance.
- [ ] Declining leaves no SAM model files installed.
- [ ] `licenses/SAM_LICENSE.txt` is present after installation.
- [ ] The installed license matches the approved official file byte-for-byte.
      Packaging must preserve its UTF-8 bytes and LF line endings because Cuttr
      validates the approved SHA-256 before opening.
- [ ] The application refuses to start if the license file is absent or invalid.
- [ ] First launch requires acceptance for a fresh Windows user.
- [ ] Closing or declining the first-launch agreement exits Cuttr.
- [ ] Acceptance allows Cuttr to start and creates the local acceptance record.
- [ ] Changing one byte of the installed license forces re-acceptance.
- [ ] **About & licenses…** displays the complete installed license.
- [ ] Uninstall removes installed SAM files; user-generated projects remain
      subject to the installer's stated data-retention behavior.

## Updating the license

Do not edit the license text manually. For an approved update:

1. Download `LICENSE` from the official Meta SAM repository revision being used.
2. Replace `licenses/SAM_LICENSE.txt` verbatim.
3. Record the source revision, download date, and SHA-256 in the release evidence
   pack.
4. Update `LicenseDocuments.SamLicenseId` and the expected heading/version.
5. Obtain legal approval for the changed terms.
6. Rebuild the app and installer and repeat the packaging checks above.

The current normalized SHA-256 for the license retrieved on September 8, 2026 is
`4dea99bfaa016e21bc860d73f344236bd1e5c4977d1a9a8fd32f822b500ae1be`.
