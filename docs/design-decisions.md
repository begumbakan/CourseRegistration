# Design Decisions (draft)

| # | Topic | Decision |
|---|---|---|
| 1 | Database | Azure SQL Database (serverless free offer) |
| 2 | Partial approval | Courses evaluated independently. Request-level checks (validity, eligibility, tuition) reject the whole request. Final status: APPROVED / PARTIALLY_APPROVED / REJECTED |
| 3 | Timetable conflict in same request | Earlier course in the list wins; later one rejected (TIMETABLE_CONFLICT) |
| 4 | Credit limit | Accept in list order; skip a course that would exceed the limit, keep checking later ones (CREDIT_LIMIT_EXCEEDED) |
| 5 | Duplicates | Same registrationId returns stored result, no changes. UNIQUE(StudentId, CourseId, Semester) blocks double enrolment |
| 6 | Already completed course | Rejected (ALREADY_COMPLETED) |
| 7 | Prerequisite | Satisfied only if academic history status = PASSED |
| 8 | Notification failure | Retried; then NotificationStatus = FAILED, registration kept, workflow succeeds, no re-commit |
| 9 | Report period | Active semester, cumulative; empty data still produces a report with zeros |
| 10 | Stored vs calculated | Capacity stored (EnrolledCount, atomic update); credits calculated from enrolments |
| 11 | Retries | Up to 3 retries, exponential backoff starting at 5s (the Logic Apps minimum), capped at 1 minute, for transient errors |
| 12 | Drops / changes | Out of scope (known limitation) |