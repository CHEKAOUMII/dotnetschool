# NEON-04 Confirmed correction reason

Status: ready-for-agent

Require a nonblank reason when preparing a confirmed correction and bind that reason at consumption. Preserve valid correction callers, scope and single-use behavior.

## Comments

Implemented. The coordinator's shared-tree correction filters passed ten server tests and 133 WPF tests with warnings as errors. Solution-wide verification is pending integration of the remaining slices.
