-- Run BEFORE samples/run-tests.sh. Resets test data and arms the simulated failures.
-- Removes all registration activity and restores the seed state.
-- Students, courses, sections, schedule and history are NOT touched.
DELETE FROM FaultInjection;
DELETE FROM Enrollments WHERE RegistrationId IS NOT NULL;   -- keeps the 3 seed enrolments
DELETE FROM RegistrationItems;
DELETE FROM RegistrationRequests;

-- Recalculate stored seat counts from the remaining enrolments
UPDATE s
   SET EnrolledCount = (SELECT COUNT(*) FROM Enrollments e
                         WHERE e.CourseId = s.CourseId AND e.SectionId = s.SectionId AND e.Semester = s.Semester)
  FROM CourseSections s;

-- T9:  CheckTuition fails twice, then works on the 3rd attempt
-- T10: CommitRegistration fails permanently (HTTP 422, not retried)
-- E1:  the notification fails permanently after the registration was saved
INSERT INTO FaultInjection (RegistrationId, OperationName, FaultType, RemainingFailures) VALUES
('REG-1011', 'CheckTuition',       'TRANSIENT', 2),
('REG-1012', 'CommitRegistration', 'PERMANENT', 1),
('REG-1014', 'SendNotification',   'PERMANENT', 1);

SELECT 'Ready' AS Result, COUNT(*) AS ArmedFailures FROM FaultInjection;
