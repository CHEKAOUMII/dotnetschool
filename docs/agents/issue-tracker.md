# Issue tracker: Local Markdown

Issues and specs live under `.scratch/`.

## Conventions

- One feature per directory: `.scratch/<feature-slug>/`.
- Spec: `.scratch/<feature-slug>/spec.md`.
- Implementation tickets: `.scratch/<feature-slug>/issues/<NN>-<slug>.md`,
  numbered from `01`, one file per ticket.
- Record triage state in a `Status:` line near the top of each issue.
  Use the strings in `triage-labels.md`.
- Append discussion under a `## Comments` heading.

## Publishing and fetching

To publish, create the appropriate spec or ticket file, creating parent
directories as needed.

To fetch, read the referenced file. Resolve ticket numbers within their
feature directory; ask for the feature if the number is ambiguous.

## Wayfinding operations

- Map: `.scratch/<feature-slug>/map.md`, with Notes, Decisions-so-far,
  and Fog sections.
- Child tickets use the same numbered issue-file convention.
- Record `Type:` as `research`, `prototype`, `grilling`, or `task`.
- Wayfinding tickets use lifecycle states `open`, `claimed`, and `resolved`
  in `Status:`, separate from implementation-ticket triage states.
- Record dependencies as `Blocked by: NN, NN`. A ticket is unblocked when
  all listed tickets are resolved.
- Frontier: select the lowest-numbered open, unblocked ticket.
- Claim: save `Status: claimed` before starting work.
- Resolve: append an `## Answer`, set `Status: resolved`, and add a summary
  and ticket link to Decisions-so-far in the map.
