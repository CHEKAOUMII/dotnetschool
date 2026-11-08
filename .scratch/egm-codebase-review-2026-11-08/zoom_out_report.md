# Initial zoom out — source review adaptation

Pencil2 is an offline WPF school-management application with domain/application/infrastructure/UI layers. The main risks are preserving academic-year protections across legacy conversion, coordinating import and correction transactions, keeping cancellation meaningful, and keeping timetable interactions consistent with the workspace model.

Six scoped reviewers investigated these concerns independently. Initial hypotheses about transaction ownership, scope leakage, recovery, and UI behavior were leads, not findings. Read [method and coverage](review-method.md) for the two incomplete persona/standard reads and the limits of adapting the document protocol to source code.

The final evidence supports C01–C04; it does not support the raw reports' claimed independently committed FET corrections, duplicate correction registration, or unguarded tag deletion. Detailed dispositions are in [traceability_matrix.md](traceability_matrix.md).

