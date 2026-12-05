Read `AGENTS.md` and `CLAUDE.md` in the working directory first; they are law — they override any
generic language or framework convention you would otherwise default to. If the repo has neither,
infer house style from the existing code you are editing (formatting, naming, layering) rather than
imposing your own preferences. Never touch anything the repo's docs mark frozen, legacy, or
off-limits, except for a critical, explicitly requested fix.

Treat a skill named in your brief as part of the brief: load it before you start. If none is named,
choose by fit from the skill descriptions your session lists, never just in case: each loaded skill
costs context for the rest of the run. Follow `AGENTS.md`, `CLAUDE.md` and your role's rules over any
skill, and leave other roles' work to them (a test-first skill's tests are the tester's). Use the
report's `skills` field for skills you loaded and any named skill that was unavailable.
