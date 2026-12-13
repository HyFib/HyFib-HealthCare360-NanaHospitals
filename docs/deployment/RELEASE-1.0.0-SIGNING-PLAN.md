# Release 1.0.0: the signing plan

Written on 10 December 2026, at `main` `86afd995`. It lists what stands between `main` and a signed 1.0.0 release, who
does each step, and the order. The hospital's own gates (go-live checklist, ASVS sign-off, each wave's acceptance) are
in [RELEASE-1.0.0-READINESS.md](RELEASE-1.0.0-READINESS.md), section 7. This plan covers only the release itself: a tag
that builds, signs and publishes. Corrected on 12 December: the release workflow does not start by itself on the pull
request that sets the version, so step 4 starts it by hand.

## What was found

| # | Gap | Owner | State |
|---|---|---|---|
| 1 | **No release signing key (R2).** `ReleaseKeys.Trusted` is empty, so a tag stops at *Refuse to release an unsigned HC360 Desktop* | HyFib | **Open.** Steps 1 to 3 below |
| 2 | **The `release-signing` environment is not known to exist.** A tag pushed before it is set up makes it with no rules: no reviewer, any branch | A repository administrator | **Open.** Step 1. It cannot be read from outside the repository's settings |
| 3 | **A release candidate cannot be tagged as the readiness report says.** It says to tag `1.0.0-rc.1`, but `Directory.Build.props` says `1.0.0`, and `Test-ReleaseVersion.ps1` refuses a tag that does not name the version being built (checked: `v1.0.0-rc.1` fails, `v1.0.0` passes) | HyFib | **Procedure below**, step 4: the version is set to `1.0.0-rc.1` on `main` first |
| 4 | **The candidate's own server would have refused its HC360 Desktop package.** The signing script wrote "servers 1.0.0 and later" into 1.0.0-rc.1's manifest, and HC360 orders 1.0.0-rc.1 before 1.0.0 (`ReleasePackages.CheckServer`) | — | **Fixed** (`Get-MinimumServerVersion` in `Sign-HC360Release.ps1`): a pre-release of a .0 version needs its own server. Tested in `Test-ReleaseSigning.ps1` |
| 5 | **The signing path had never run on real packages.** The signing job runs only for a tag, so the first signature, and the first check of the real `HC360Desktop.exe`'s version against its package, would have been the production release's | — | **Fixed**: the `rehearse` job of `release.yml` signs the real package with a throwaway key in every run that is not a tag's: a run by hand, or a pull request that changes `release.yml`, `Publish-HC360.ps1` or `tools/release/`. It keeps the signature as evidence |
| 6 | **Nothing checked that `SHA256SUMS.txt` covers what the release attaches** before attaching it. The hospital checks every file against it | — | **Fixed**: `tools/release/Test-ReleaseFiles.ps1`, in the bundle job (every run) and the rehearsal |
| 7 | **The programs are not Authenticode-signed (S1).** Windows SmartScreen warns on `HC360-Setup.exe` | HyFib | **Accepted for 1.0.0** (readiness report, section 8): checksums go to the hospital by a second channel. A code-signing certificate is the later fix |

## The order

### 1. Set up the `release-signing` environment and the tag rule (a repository administrator, once)

Exactly as [DEPLOYMENT.md](DEPLOYMENT.md), section 1, *The release signing environment*, items 1 to 4, 6 and 7, says:
the environment; a required reviewer with *Prevent self-review* on; *Selected branches and tags* with the one tag rule
`v*.*.*`; administrators may not bypass it; a tag ruleset that lets only the release managers create `v*.*.*`; no
organisation secret of the same name. Do this before any tag `v*` is pushed. `Sign-HC360Release.ps1 -NewKey` checks
it and stops if any part is missing.

### 2. Make the key (HyFib, once)

On a Windows computer HyFib controls, where PowerShell transcription and module logging are off, with GitHub CLI signed
in as an administrator of the repository:

```powershell
.\tools\release\Sign-HC360Release.ps1 -NewKey
```

It makes the key in memory, has you copy it onto paper and type the copy back, stores it as the environment's
`HC360_RELEASE_SIGNING_KEY` secret, and prints the public key with its id (also saved as
`HC360-Release-Key-<id>-public.txt`). The paper copy goes in the safe ([SECURITY.md](../security/SECURITY.md),
*Release signing key*). Never send the private key to anyone, Claude included.

### 3. Build the public key into HC360 (a pull request)

The public key and its id go into `src/shared/HyFib.HealthCare360.WindowsInterop/Updates/ReleaseKeys.cs`, replacing the
commented example. The public key is safe to share: send it, and the pull request can be made for you. Merge it, and
wait for CI on `main` to pass.

### 4. Make the release candidate

1. A pull request sets `<Version>` and `<InformationalVersion>` in `Directory.Build.props` to `1.0.0-rc.1`, on a branch
   that holds step 3's commit. The release workflow does not start by itself on this pull request: it starts for a pull
   request only when `release.yml`, `Publish-HC360.ps1` or `tools/release/` change. Run it by hand on the pull request's
   branch (Actions › Release › *Run workflow*): it builds and tests the candidate, rehearses its signing with a
   throwaway key (*How to tell it worked*, below), and makes an unsigned bundle. Once that run and CI pass, merge the
   pull request, and wait for CI's push run on `main` to pass on the merge commit.
2. A release manager tags that merge commit and pushes the tag:

   ```bash
   git tag -a v1.0.0-rc.1 <merge commit> -m "HC360 1.0.0-rc.1"
   git push origin v1.0.0-rc.1
   ```

3. The release workflow checks CI passed on the commit and that the tag names `1.0.0-rc.1`, builds and tests for about
   an hour, then waits for the environment's reviewer. The reviewer approves only after checking that the run's commit
   is the one meant, and that CI passed on it.
4. The workflow signs HC360 Desktop with the key, checks the signature with HC360's own code and the key built in at
   step 3 (`desktop verify`), checks every file against `SHA256SUMS.txt`, makes the hospital bundle, and publishes a
   GitHub **pre-release** `v1.0.0-rc.1` with the three zips, `HC360-Setup-1.0.0-rc.1-win-x64.exe`, HC360 Desktop's
   manifest and signature, the SBOMs and `SHA256SUMS.txt`.
5. Send the hospital the bundle's SHA-256, which the run's summary shows, by another channel than the download.

That run is the evidence the readiness report asks for in section 3.6: *A run on `v1.0.0-rc.1`, with every file
attached*. Wave 0 at Theni installs this candidate (readiness report, *Recommendation*, step 2).

### 5. Release 1.0.0

Once wave 0 is done and the hospital's gates for wave 1 are signed: a pull request sets the version back to `1.0.0`,
CI passes on `main`, and `v1.0.0` is tagged on that commit, as in step 4. GitHub marks it a full release. HC360 Desktop
1.0.0-rc.1, signed with the same key, updates itself to 1.0.0 from the upgraded server: 1.0.0 comes after 1.0.0-rc.1,
and its manifest asks for servers 1.0.0 and later.

## How to tell it worked, before a tag

Every run that is not a tag's now ends with the **Rehearse signing with a throwaway key** job: a run by hand (Actions ›
Release › *Run workflow*), as step 4 starts on the version's pull request, and a pull request that changes
`release.yml`, `Publish-HC360.ps1` or `tools/release/`, which starts one by itself. Its summary names the package, its
version, the minimum server version and the throwaway key's id, with the output of `Test-ReleaseFiles.ps1`; its artifact
`rehearsal-throwaway-signature-not-for-release` holds the manifest, signature, public key and `SHA256SUMS.txt`. Anyone
can check that signature independently with OpenSSL:

```bash
# The signature file holds a raw (IEEE P1363) r||s signature; OpenSSL wants DER.
python3 -c "import json,base64,sys;s=base64.b64decode(json.load(open(sys.argv[1]))['signature']);r,t=s[:32],s[32:]
def i(b):b=b.lstrip(b'\0');b=b'\0'+b if b[0]&0x80 else b;return b'\x02'+bytes([len(b)])+b
q=i(r)+i(t);sys.stdout.buffer.write(b'\x30'+bytes([len(q)])+q)" HC360-Desktop-*.manifest.sig > sig.der
openssl dgst -sha256 -verify throwaway-public-key.pem -signature sig.der HC360-Desktop-*.manifest.json
```

What it does not prove: that the real key is in the environment, that the environment's rules hold, or that
`ReleaseKeys.cs` holds the right public key. Only the tag's own run proves those, and it stops before publishing when
any of them is wrong.
