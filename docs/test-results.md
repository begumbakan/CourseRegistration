# Test Scenarios and Results

**Run on:** 27 December 2026, on the deployed Azure system. All 28 automated checks passed ([test-results.csv](test-results.csv)).

Every registration test was started by uploading a JSON file to the `incoming` container. No workflow was started by hand.

## How to repeat the tests

1. Run `database/test-prepare.sql`. It resets the test data and sets up the simulated failures. Expected output: `Ready, 3`.
2. Run `samples/run-tests.sh`. It uploads all test files.
3. Run `database/test-verify.sql`. It compares the database with the expected results and shows PASS or FAIL.

## Mandatory scenarios

| Test | Input (`samples/`) | Expected result | Actual result | Status |
|---|---|---|---|---|
| **T1** Valid registration | `T1-valid-registration.json` | All 3 courses approved and saved | `APPROVED`, 3 of 3 courses | PASS |
| **T2** Invalid or ineligible student | `T2a-inactive-student.json` | Request rejected | `REJECTED`, `STUDENT_NOT_ACTIVE (INACTIVE)` | PASS |
| | `T2b-unknown-student.json` | Request rejected | `REJECTED`, `STUDENT_NOT_FOUND` | PASS |
| | `T2c-invalid-request.json` | Request rejected | `REJECTED`, `SEMESTER_NOT_OPEN, NO_COURSES` | PASS |
| **T3** Outstanding tuition | `T3-outstanding-tuition.json` | Request rejected | `REJECTED`, `TUITION_OUTSTANDING` | PASS |
| **T4** Prerequisite not satisfied | `T4-prerequisite-not-met.json` | SE4458 rejected, SE3355 approved | `PARTIALLY_APPROVED`, SE4458 `PREREQUISITE_NOT_MET` | PASS |
| **T5** No available capacity | `T5-section-full.json` | SE4420 rejected, SE4458 approved | `PARTIALLY_APPROVED`, SE4420 `CAPACITY_FULL` | PASS |
| **T6** Multiple courses | `T6-multiple-courses.json` | All 4 courses evaluated separately | SE4402 approved, SE4458 `PREREQUISITE_NOT_MET`, SE3355 `ALREADY_COMPLETED`, SE4420 `CAPACITY_FULL` | PASS |
| **T7** Timetable conflict | `T7-timetable-conflict.json` | Conflicting courses rejected, first listed course kept | SE4458 approved; SE4490 (clash inside the request) and SE4402 (clash with an existing enrolment) `TIMETABLE_CONFLICT` | PASS |
| **T8** Credit limit exceeded | `T8-credit-limit.json` | Total stays within 10 credits | 9 credits approved, SE3355 `CREDIT_LIMIT_EXCEEDED` | PASS |
| **T9** Temporary failure | `T9-temporary-failure.json` | Retry, then recovery | `CheckTuition` failed twice (HTTP 503) and succeeded on the 3rd attempt; `APPROVED` | PASS |
| **T10** Permanent failure | `T10-permanent-failure.json` | Failure handled, no enrolment | `CommitRegistration` failed (HTTP 422), request marked `FAILED`, 0 enrolments, workflow run ended as Failed | PASS |
| **T11** Duplicate request | `T11a-duplicate-same-id.json` | Same registration ID changes nothing | Student still has 3 enrolments | PASS |
| | `T11b-duplicate-new-id.json` | Same courses under a new ID rejected | `REJECTED`, all 3 courses `ALREADY_ENROLLED` | PASS |
| **T12** Enrolment and capacity updated | All files above | Seat counts match the approved courses | All 9 checked sections correct; stored counts equal real enrolments in every section | PASS |
| **T13** Scheduled workflow | None (runs every 5 minutes) | Report generated automatically | Automatic runs at 11:04, 11:09 and 11:29, each saved a report | PASS |

The schedule was switched off between 11:09 and 11:29 to save database compute time.

## Additional scenarios

| Test | Input | Expected result | Actual result | Status |
|---|---|---|---|---|
| **E1** Notification failure | `E1-notification-failure.json` | Registration kept, only the notification marked as failed | `APPROVED`, notification `FAILED` | PASS |
| **E2** Two students, one seat | `E2a-last-seat.json`, `E2b-last-seat.json` | Exactly one student gets the seat | 1 approved, 1 `CAPACITY_FULL` | PASS |

## Report check (T13)

The 11:29 report was compared with the test list:

| Report field | Value | Tests |
|---|---|---|
| Fully approved | 4 | T1, T9, E1, one of E2 |
| Partially approved | 5 | T4, T5, T6, T7, T8 |
| Rejected | 5 | T2a, T2b, T3, T11b, one of E2 |
| **Total processed** | **14** | |
| Failed | 1 | T10 |
| Failed notifications | 1 | E1 |
| Rejected outside the active semester | 1 | T2c |

## Evidence

**Run history.** The failed run is T10, and the 16-second run is T9 with its retries.
![Registration run history](screenshots/registration-run-history.png)

**T9: retry history of `CheckTuition`.** Two attempts failed before the successful one.
![T9 retry history](screenshots/t9-retry-history.png)

**T10: permanent failure.** Processing failed, the catch branch recorded it and ended the run.
![T10 permanent failure](screenshots/t10-permanent-failure.png)

**T13: automatic runs of the reporting workflow.**
![Reporting run history](screenshots/reporting-run-history.png)

**T13: generated report.**
![Report content](screenshots/report-content.png)
