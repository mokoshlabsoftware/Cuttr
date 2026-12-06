# Selling Cuttr with Meta SAM 3: licensing and release checklist

> **Status:** practical compliance checklist, reviewed against Meta's SAM License
> dated November 19, 2025. Last checked: September 8, 2026.
>
> **Not legal advice:** the SAM License contains an indemnity, trade-control
> restrictions, a patent/IP-litigation termination clause, and California venue.
> Have counsel for the company that will sell Cuttr approve the final package,
> EULA, privacy disclosures, and sales territories before release.

## Short answer

Meta's published SAM License already grants a **royalty-free license to use,
modify, and redistribute** SAM Materials. The license does not describe a
separate commercial application, fee, royalty, or approval that must be obtained
merely because Cuttr will be sold.

Two separate things still have to happen:

1. The person or company selling Cuttr must become the licensee and comply with
   the SAM License.
2. An authorized account must request and receive access to Meta's gated SAM 3
   checkpoint on Hugging Face before downloading it.

Gated checkpoint access is an access step; it is not a substitute for complying
with the license. Conversely, the broad license grant does not bypass the gated
access process.

## What the current Cuttr project distributes

Cuttr currently loads `Sam3Model` and `Sam3Processor` from Hugging Face
Transformers and reads the checkpoint, configuration, and tokenizer from the
local `sam3/` directory. It operates offline at runtime. The repository ignores
`sam3/`, but an installer that contains that directory would distribute SAM
Materials even though Git does not track them.

The repository now contains the SAM License, copies it to build/publish output,
requires per-user acceptance on first launch, and exposes it through **File →
About & licenses…**. There is not yet an installer project, and the other
third-party dependency notices remain incomplete, so the repository is still not
ready for a commercial installer without the remaining release checks below.

## Step-by-step release process

### 1. Choose the legal licensee before downloading or selling

- Decide whether the seller is an individual or a company.
- Use an account controlled by that same party, or have a person with authority
  accept on that party's behalf.
- Record the legal name, principal place of business, accepting person's name and
  authority, account used, acceptance date, and the license version accepted.
- If a company will sell Cuttr, do not rely only on access accepted earlier in a
  founder's personal capacity. The grant is expressly non-transferable, while the
  definition of “Licensee” allows an authorized person to accept for an employer
  or other entity.

**Release evidence to retain:** a PDF or screenshot of the accepted terms and
gated-access approval, plus the complete license text as accepted.

### 2. Read and approve the commercial constraints

The seller's decision-maker and counsel should review the complete license. At a
minimum, formally confirm that the business can accept these terms:

- The grant is non-exclusive, worldwide, non-transferable, limited, and
  royalty-free.
- SAM Materials and their derivative works may be given to third parties only
  under the SAM License, with a copy of that license.
- Use must comply with applicable law, including sanctions, export/import
  controls, privacy law, and data-protection law.
- Neither Cuttr's use nor its messaging may involve or encourage reverse
  engineering, decompilation, or discovery of underlying SAM components.
- Prohibited end uses include activities governed by ITAR and prohibited
  trade-control end uses, including military or warfare, nuclear applications,
  espionage, and guns or illegal weapons.
- The license terminates if the licensee brings the IP-infringement proceedings
  described in section 5(b), and the licensee indemnifies Meta against third-party
  claims arising from its use or distribution.
- Meta provides the materials without warranty or support, limits its liability,
  and selects California law and courts.
- Meta says it may change the license immediately, with continued use constituting
  acceptance of the changed version.

If any of these terms is unacceptable, stop. Obtain a separately signed agreement
from an authorized Meta representative or use a differently licensed model.

### 3. Obtain the official checkpoint legitimately

1. Sign in to Hugging Face using the approved individual or company-controlled
   account.
2. Open Meta's official [`facebook/sam3` model page](https://huggingface.co/facebook/sam3).
3. Submit the gated-access request and accept the presented terms.
4. Wait for approval; authenticate using a properly scoped Hugging Face token.
5. Download only from Meta's official repository or another source whose chain of
   rights and file integrity has been verified.
6. Never embed a personal or organization Hugging Face access token in Cuttr or
   its installer.
7. Record the model repository, revision/commit, filenames, SHA-256 hashes,
   download date, and license text shipped with that revision.

Meta's official SAM 3 README confirms that checkpoint access must be requested
and that authentication is required after approval.

### 4. Select and document the distribution design

Choose one design and have counsel approve it:

| Design | Practical result | SAM-specific action |
| --- | --- | --- |
| Bundle the checkpoint | Cuttr works offline immediately; installer is several GB larger | Cuttr is redistributing SAM Materials. Include the complete SAM License and place the bundled SAM files under it. |
| User downloads from Meta | Smaller installer; setup requires a Hugging Face account and approval | Direct the user to Meta's official gated repository and never proxy credentials. Any SAM configuration, tokenizer, code, or weights that Cuttr still bundles remain subject to the redistribution rules. |
| Seller-hosted download | Smaller initial installer, but the seller still redistributes the files | Treat it exactly like bundled redistribution; include the license and protect the download against tampering. Confirm that any hosting platform terms permit it. |

Cuttr's present offline design is most naturally the **bundled checkpoint** design.
Changing where the weights are downloaded from does not remove obligations for
any SAM Materials that the seller supplies.

### 5. Add the required pass-through license materials

For a release that bundles any SAM Materials:

1. Download the exact `LICENSE` file from the same official model or source
   revision as the files being shipped.
2. Preserve it verbatim as, for example, `licenses/SAM_LICENSE.txt` in the
   installer and installed application directory.
3. Make it accessible from an in-app **About → Third-party licenses** screen or a
   clearly documented local path.
4. Identify the SAM-covered files in `THIRD_PARTY_NOTICES.md`, for example:
   `sam3/model.safetensors`, the SAM configuration files, and tokenizer assets.
5. State clearly that those SAM Materials are provided under the SAM License and
   are excluded from Cuttr's proprietary EULA to the extent the EULA conflicts
   with that license.
6. Do not place additional restrictions on the recipient's rights in the SAM
   Materials. The proprietary Cuttr UI and original code may have separate terms,
   but the boundary must be clear.
7. Verify the packaged installer and installed directory, not just the source
   tree, to ensure the license copy is actually present.

The license text does not impose a general “Powered by Meta” product-attribution
requirement. It does require research publications using SAM Materials to
acknowledge their use. Including Meta logos or implying endorsement is unnecessary
and should be avoided unless separately authorized.

### 6. Make the customer terms compatible

In the Cuttr EULA or license notice:

- Define Cuttr's proprietary components separately from third-party components.
- Say that SAM Materials are licensed directly under the included SAM License and
  that its terms control for those materials.
- Put the SAM License before the user during installation or first run and obtain
  affirmative acceptance. This click-through is a recommended evidentiary measure;
  the SAM License itself says use or distribution constitutes agreement.
- Do not promise that Meta supports, endorses, or warrants Cuttr.
- Do not grant rights to the SAM Materials that Cuttr does not have.
- Reflect the prohibited-use and reverse-engineering restrictions in the product
  terms and acceptable-use policy without contradicting mandatory consumer law.
- Include a termination process that can disable future SAM use and remove the
  bundled SAM Materials if the seller's SAM rights terminate.

Have local counsel check the warranty, liability, refund, and consumer-language
requirements for every country where Cuttr will be sold. Meta's disclaimer does
not automatically replace Cuttr's obligations to its own customers.

### 7. Complete trade-control, privacy, and product checks

- Screen the seller, distributors, payment partners, and supported territories
  against applicable sanctions and export controls.
- Exclude and enforce the prohibited end uses listed in section 1(b)(v).
- Document Cuttr's intended creative-image-segmentation use and ensure marketing,
  presets, examples, and customer support do not encourage prohibited uses.
- Document what images, prompts, telemetry, crash reports, and account information
  are processed. For the current local/offline inference path, state accurately
  what remains on the device; do not claim the whole app is offline if another
  component transmits data.
- Publish the required privacy notice and implement consent, retention, deletion,
  security, and data-subject processes for the chosen sales regions.
- Check other applicable product rules separately. Compliance with the SAM License
  is not an app-store approval, privacy-law clearance, export authorization, or
  general license to operate a software business.

### 8. Audit every other shipped component

The SAM License covers SAM Materials only. Before selling Cuttr, generate a
software bill of materials and review the licenses for all shipped components,
including .NET, Python, PyTorch/CUDA components, Transformers, Accelerate, Pillow,
SciPy, psd-tools, and every transitive dependency in the packaged environment.

For each component, record:

- exact name, version, source, and hash;
- copyright notices and license;
- whether the component is linked, copied, modified, or merely downloaded;
- required license/notice/source-offer obligations; and
- any redistribution restrictions in NVIDIA, Microsoft, Python, or app-store
  terms that apply to the actual binaries being shipped.

Do not assume that satisfying the SAM License satisfies these independent
licenses.

### 9. Build a release evidence pack

Keep the following with each released Cuttr version:

- SAM access approval and acceptance record;
- exact SAM License accepted and exact copy shipped;
- model repository revision and hashes;
- final EULA, privacy notice, acceptable-use policy, and third-party notices;
- dependency/SBOM and license audit;
- sanctions/export review and supported-territory decision;
- a manifest or screenshots proving where notices appear in the installer and app;
- counsel approval and the name/date of the internal release approver; and
- a copy of the exact signed installer that was released.

### 10. Add a release gate and monitor changes

Before every release, verify all of the following:

- [ ] The selling entity is the recorded licensee.
- [ ] Gated checkpoint access remains valid.
- [ ] The current official SAM License has been compared with the approved version.
- [ ] Counsel has reviewed any license change before continued use or distribution.
- [ ] The model revision and hashes match the approved evidence record.
- [ ] The installer contains the verbatim SAM License.
- [ ] The EULA preserves the SAM License for SAM Materials.
- [ ] The installer contains all other required third-party notices.
- [ ] No secret Hugging Face token or other credential is embedded.
- [ ] Marketing does not imply Meta endorsement or encourage prohibited use.
- [ ] Sales territories and use cases pass the current trade-control review.
- [ ] Privacy disclosures match the released build's actual behavior.
- [ ] Installation and uninstallation tests confirm the promised license and
      termination behavior.

Because section 8 allows Meta to modify the agreement and treats continued use as
acceptance, assign an owner to check the official license on a regular schedule
and immediately before each release. Preserve the old and new texts and obtain
legal approval before shipping or continuing use after a change.

## Minimum files expected in a bundled commercial release

```text
Cuttr/
├── Cuttr executable and proprietary files
├── sam3/
│   ├── model.safetensors
│   ├── config.json
│   ├── processor_config.json
│   └── tokenizer files
├── licenses/
│   └── SAM_LICENSE.txt        # verbatim license from the approved revision
└── THIRD_PARTY_NOTICES.md     # SAM file mapping plus all other dependencies
```

This is a minimum layout example, not a conclusion that the remaining dependency
notices are complete.

## Official sources

- [Meta SAM 3 repository](https://github.com/facebookresearch/sam3)
- [Current official SAM License](https://github.com/facebookresearch/sam3/blob/main/LICENSE)
- [Raw official SAM License](https://raw.githubusercontent.com/facebookresearch/sam3/main/LICENSE)
- [Official gated `facebook/sam3` model repository](https://huggingface.co/facebook/sam3)
- [Official SAM 3 README checkpoint-access instructions](https://github.com/facebookresearch/sam3/blob/main/README.md#getting-started)

The official license is the controlling text. This checklist intentionally labels
extra safeguards—such as click-through acceptance, an evidence pack, and routine
license monitoring—as recommended compliance controls rather than pretending they
are quoted license requirements.
