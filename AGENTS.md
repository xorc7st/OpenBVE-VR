# Notes for coding agents

Read **[DESIGN.md](DESIGN.md)** first: how this project is built, its ground rules, status, what's next, and tricks.
The full history is [docs/DESIGN-LOG.md](docs/DESIGN-LOG.md); code comments refer to its sections as `DESIGN §n`.

Rules that matter most:
- Never edit a train's files. Per-train VR data goes in `assets/VrKit/<exact train folder name>/vr.xml`.
- Keep changes to upstream OpenBVE small, and mark each one with an `OpenBVE VR` comment.
- After a change, build, then run the desktop self-test (`/vrselftest=1`, or `vr-dev/tools/selftest.sh`) one train at
  a time. Add a self-test check for every bug you fix.
- Update DESIGN.md (status, next steps) and add a dated entry at the end of docs/DESIGN-LOG.md §17 when you finish a
  piece of work.

Skill: `.claude/skills/panel-from-photo/` turns a picture of a cab panel into a clickable 3D panel for a kit.
