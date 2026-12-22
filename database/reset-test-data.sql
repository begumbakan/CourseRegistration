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