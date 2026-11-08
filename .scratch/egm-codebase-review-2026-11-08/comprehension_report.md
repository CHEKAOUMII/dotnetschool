# Comprehension — source review adaptation

## Feature-Spec Paraphrase

The application manages school records, attendance, grades, staff, and schedules within the session school year and actor context. Historical academic edits need explicit confirmed correction authorization. Imports validate and preview inputs before committing approved data. Timetable changes are made in a draft workspace and then saved or printed.

This is a source-backed system paraphrase, not a claim that an unspecified design document passed a self-containment test.

## Detailed-Implementation-Plan Paraphrase

The host composes application services and EF adapters. Production contexts have a calendar snapshot accessor; SaveChanges enforces the year backstop. EfUnitOfWork publishes one context/transaction through AmbientDbScope, and repositories borrow it. Teacher/section mapping correction entry points use that unit before their savepoint wrapper.

Import execution creates durable attempt metadata separately, performs accepted writes and successful outcomes together, and may leave Started unresolved when safe recovery cannot be proved. The general batch UI creates a linked cancellation source but forwards the outer token to the active commit.

Staff reports group absences by teacher identity, then derive rows and lost sessions. The blank-name group skip contradicts the accepted ID-only shape. Timetable workspace preview replaces the moved activity before validation; the teacher-grid wrapper separately checks occupancy and can mistakenly count the original span.

## Findings

The main model conflicts are C01 (trusted conversion meets an ordinary-write guard), C03 (ID-based inclusion followed by name-based exclusion), and C04 (candidate-state validation meets old-grid occupancy). C02 is a cancellation-boundary inconsistency. No formal implementation plan or feature/document line ranges were supplied.

