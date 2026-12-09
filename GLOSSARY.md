# SSD Watchdog

A Windows tray app that catches programs writing excessive data to SSDs while they run, and quantifies drive wear against endurance ratings.

## Language

**Advanced view**:
The toggleable power-user presentation of the main window: full **Self-footprint**, wear figures, writers leaderboard, incident timeline, and exposure scan.
_Avoid_: expert mode, detail mode

**Allowlist**:
The user-curated list of known-normal writers. An allowlisted writer's activity is never flagged as a **Runaway writer** and never raises an **Incident**, but it stays visible in the app - suppressed, not hidden.
_Avoid_: whitelist, exclusion list, trusted list

**Anomaly**:
The generic kind of **Incident** - a sustained idle write or a daily budget overrun - that no **Signature** confirms. The Advanced view's timeline labels it with an amber "Anomaly" chip; a Signature-confirmed problem shows red as a known problem instead.
_Avoid_: rule (an incident's cause is its **kind**; "rule" belongs to **Signature** vocabulary)

**Deep scan**:
An opt-in attribution tier that pins a process's writes to the exact files and volumes they land on, as opposed to the always-on approximate rate tier.
_Avoid_: ETW mode, full scan, trace mode

**Exposure scan**:
An early-warning check that matches installed software versions against a **Signature**'s affected range, surfacing risk before any runaway writes are observed.
_Avoid_: compatibility check, vulnerability scan

**Incident**:
A detected problem - excessive writing, or a **Runaway writer** confirmed by a **Signature** - that notifies exactly once and persists until the user dismisses it. A condition that recurs after dismissal is a new **Incident**.
_Avoid_: alert, notification (each names the one-off notice, not the persistent problem)

**Runaway writer**:
A process, service, or extension that writes to an SSD continuously and in volumes far beyond its intended purpose, accelerating drive wear.
_Avoid_: disk hog, write spammer

**Self-footprint**:
The disk writes SSD Watchdog itself causes, measured with the same counters it watches and shown to the user.
_Avoid_: overhead, bloat

**Signature**:
A curated record describing one known **Runaway writer**: affected software and version ranges, write-behaviour pattern, artifact paths, observed rate bands, and fix pointers.
_Avoid_: rule, detection profile

**Simple view**:
The default presentation of the main window: per-drive status in plain language ("Healthy" / "Writing too much"), problems with one fix action each, and no jargon.
_Avoid_: normal mode, lite mode
