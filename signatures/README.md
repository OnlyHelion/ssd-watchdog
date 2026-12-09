# Signature feed

Curated records of known **runaway writers** (see `GLOSSARY.md`). Static,
PR-able JSON - no auto-scraping, by design: a false or malicious entry can
only land through a reviewed pull request (spec: Signature system).

- Feed file: `known-runaway-writers.json` (embedded into the app at build
  time; the loader reads every `signatures/*.json` it finds).
- Proposing a new Signature: open the **New Signature** issue first
  (`.github/ISSUE_TEMPLATE/signature_proposal.md`), then submit the JSON as a
  pull request.
- `feedVersion` must stay `1`; bump it (and the loader) only for breaking
  schema changes.

## On-disk signatures (local overrides)

Without waiting for a new build, signatures can be added or fixed locally:
drop `*.json` files (same schema) into
`%LOCALAPPDATA%\SSD Watchdog\signatures\`. The app merges them onto the
embedded feed at load:

- An entry whose `id` matches an embedded one **replaces** it (the embedded
  feed's order is kept).
- A new `id` is **appended** after the embedded entries (file-name order).
- Malformed files, newer `feedVersion`s, and id-less entries are skipped
  (with a debug log) - never fatal, exactly like the embedded loader.

This folder is the local override/extension point; this repo stays the
PR-able source of truth. Propose anything worth keeping as a pull request
above, so every machine gets it through a reviewed change.

## Schema

```jsonc
{
  "feedVersion": 1,
  "signatures": [
    {
      "id": "stable-slug",                    // required, unique across the feed
      "software": "NVIDIA graphics driver",   // plain-language name
      "problem": "what goes wrong",           // plain-language behaviour pattern
      "confidence": "vendorConfirmed",        // or "reportBased" (wording differs)
      "processes": [ "NVDisplay.Container" ], // watched process names; ".exe"/"#N" ignored when matching
      "requireArtifactEvidence": false,       // true for shared-host writers (e.g. a browser)
      "artifacts": [                          // path templates; "*" matches one segment;
        "%ProgramData%\\..."                  //   %VARS% are expanded
      ],
      "observedRates": "about 3 GB per hour", // plain language, from the research
      "affectedVersions": [                   // any-of; empty = no confirmed range
        { "min": "621.14", "max": "621.24", "minInclusive": true, "maxInclusive": true },
        { "floatPrefix": "26.10." }           // wildcard line form ("26.10.x")
      ],
      "versionNames": [ "NVIDIA Graphics Driver" ], // installed-software names the ranges apply to
      "fix": {
        "version": "621.40",                  // optional
        "action": "Update your NVIDIA driver to 621.40 or newer." // the ONE fix action
      },
      "sources": [ "https://..." ]            // primary sources, for reviewers
    }
  ]
}
```

Rules that reviewers enforce:

- **Plain language** in `software`, `problem`, and `fix.action` - no jargon.
  Version numbers are allowed inside the fix instruction only.
- Version strings use NuGet-style semantics: missing segments count as zero
  (`621.14` == `621.14.0`). Two-part versions like `621.14` are valid; strict
  SemVer (which rejects them) is not used.
- `fix.action` is exactly one clear action per Signature.
- Report-based Signatures (no vendor confirmation) leave `affectedVersions`
  empty and match on process/artifact evidence instead.