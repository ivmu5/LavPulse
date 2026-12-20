# Working on LavPulse

- Start from modules.json (incremental catalog; unlisted areas remain in the existing projects).
- For a listed module, read its MODULE.md, selected source and tests first. Expand only for a dependency, public contract change, cross-module regression or ambiguous diagnosis. Do not feed the entire repo to the model for routine local work.
- Use independent module checks, then affected consumer checks. For cross-platform changes verify affected native targets; report unrun checks explicitly.
- Keep reusable module projects under Laveyana.*; avoid circular references. Preserve existing source/binary contracts and persisted data unless migration is intentional and tested.
- Do not publish packages or releases or change version numbers as part of ordinary fixes. Respect the existing license.
