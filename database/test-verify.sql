-- Run AFTER samples/run-tests.sh. One row per check: PASS or FAIL.
WITH Expected (Test, RegistrationId, Expected) AS (
    SELECT * FROM (VALUES
    ('T1',  'REG-1001', 'APPROVED / SENT | SE4458-01 APPROVED, SE3355-02 APPROVED, SE4402-01 APPROVED'),
    ('T2a', 'REG-1002', 'REJECTED / SENT | SE2001-01 STUDENT_NOT_ACTIVE (INACTIVE)'),
    ('T2b', 'REG-1003', 'REJECTED / SENT | SE2001-01 STUDENT_NOT_FOUND'),
    ('T2c', 'REG-1004', 'REJECTED / SENT | no courses (SEMESTER_NOT_OPEN, NO_COURSES)'),
    ('T3',  'REG-1005', 'REJECTED / SENT | SE2001-01 TUITION_OUTSTANDING'),
    ('T4',  'REG-1006', 'PARTIALLY_APPROVED / SENT | SE4458-01 PREREQUISITE_NOT_MET, SE3355-02 APPROVED'),
    ('T5',  'REG-1007', 'PARTIALLY_APPROVED / SENT | SE4420-01 CAPACITY_FULL, SE4458-01 APPROVED'),
    ('T6',  'REG-1008', 'PARTIALLY_APPROVED / SENT | SE4402-01 APPROVED, SE4458-01 PREREQUISITE_NOT_MET, SE3355-02 ALREADY_COMPLETED, SE4420-01 CAPACITY_FULL'),
    ('T7',  'REG-1009', 'PARTIALLY_APPROVED / SENT | SE4458-01 APPROVED, SE4490-01 TIMETABLE_CONFLICT, SE4402-02 TIMETABLE_CONFLICT'),
    ('T8',  'REG-1010', 'PARTIALLY_APPROVED / SENT | SE4471-01 APPROVED, SE4490-01 APPROVED, SE3355-02 CREDIT_LIMIT_EXCEEDED, SE4001-01 APPROVED'),
    ('T9',  'REG-1011', 'APPROVED / SENT | SE4458-01 APPROVED, SE3355-02 APPROVED'),
    ('T10', 'REG-1012', 'FAILED / PENDING | no courses'),
    ('T11b','REG-1013', 'REJECTED / SENT | SE4458-01 ALREADY_ENROLLED, SE3355-02 ALREADY_ENROLLED, SE4402-01 ALREADY_ENROLLED'),
    ('E1',  'REG-1014', 'APPROVED / FAILED | SE4402-01 APPROVED')
    ) v (Test, RegistrationId, Expected)
),
Items AS (
    SELECT RegistrationId,
           STRING_AGG(CONCAT(CourseId, '-', SectionId, ' ', COALESCE(RejectionReason, Status)), ', ')
               WITHIN GROUP (ORDER BY ItemNo) AS Summary
      FROM RegistrationItems
     GROUP BY RegistrationId
),
Checks (Test, Subject, Expected, Actual) AS (
    -- Final result of each request
    SELECT x.Test, x.RegistrationId, x.Expected,
           CASE WHEN r.RegistrationId IS NULL THEN 'not processed'
                ELSE CONCAT(r.Status, ' / ', r.NotificationStatus, ' | ',
                     COALESCE(i.Summary, CONCAT('no courses',
                         CASE WHEN r.Status = 'REJECTED' THEN CONCAT(' (', r.RejectionReason, ')') END)))
           END
      FROM Expected x
      LEFT JOIN RegistrationRequests r ON r.RegistrationId = x.RegistrationId
      LEFT JOIN Items i ON i.RegistrationId = x.RegistrationId

    UNION ALL
    -- T9: both simulated failures were used up, so the call really was retried
    SELECT 'T9', 'Simulated failures left', '0',
           CAST((SELECT RemainingFailures FROM FaultInjection WHERE RegistrationId = 'REG-1011') AS VARCHAR(10))

    UNION ALL
    SELECT 'T10', 'Enrolments of STU-109', '0',
           CAST((SELECT COUNT(*) FROM Enrollments WHERE StudentId = 'STU-109') AS VARCHAR(10))

    UNION ALL
    -- T11: the same request was uploaded twice and again with a new ID
    SELECT 'T11', 'Enrolments of STU-101', '3',
           CAST((SELECT COUNT(*) FROM Enrollments WHERE StudentId = 'STU-101') AS VARCHAR(10))

    UNION ALL
    -- T12: seat counts after all tests
    SELECT 'T12', CONCAT('Seats taken ', s.CourseId, '-', s.SectionId), CAST(v.Seats AS VARCHAR(10)),
           CAST(s.EnrolledCount AS VARCHAR(10))
      FROM (VALUES ('SE4458','01',4), ('SE3355','02',3), ('SE4402','01',3), ('SE4402','02',0),
                   ('SE4420','01',2), ('SE4471','01',2), ('SE4490','01',1), ('SE4001','01',1),
                   ('SE2001','01',0)) v (CourseId, SectionId, Seats)
      JOIN CourseSections s
        ON s.CourseId = v.CourseId AND s.SectionId = v.SectionId AND s.Semester = '2026-FALL'

    UNION ALL
    SELECT 'T12', 'Sections where stored count differs from enrolments', '0',
           CAST((SELECT COUNT(*) FROM CourseSections s
                  WHERE s.EnrolledCount <> (SELECT COUNT(*) FROM Enrollments e
                                             WHERE e.CourseId = s.CourseId AND e.SectionId = s.SectionId
                                               AND e.Semester = s.Semester)) AS VARCHAR(10))

    UNION ALL
    -- E2: two students, one seat - exactly one wins (either of them)
    SELECT 'E2', 'Last seat of SE4480-01', '1 APPROVED, 1 CAPACITY_FULL',
           CONCAT(SUM(CASE WHEN Status = 'APPROVED' THEN 1 ELSE 0 END), ' APPROVED, ',
                  SUM(CASE WHEN RejectionReason = 'CAPACITY_FULL' THEN 1 ELSE 0 END), ' CAPACITY_FULL')
      FROM RegistrationItems
     WHERE RegistrationId IN ('REG-1015', 'REG-1016')
)
SELECT Test, CASE WHEN Actual = Expected THEN 'PASS' ELSE 'FAIL' END AS Result, Subject, Expected, Actual
  FROM Checks
 ORDER BY CASE WHEN LEFT(Test, 1) = 'T' THEN 0 ELSE 1 END, LEN(REPLACE(REPLACE(REPLACE(Test,'a',''),'b',''),'c','')), Test, Subject;
